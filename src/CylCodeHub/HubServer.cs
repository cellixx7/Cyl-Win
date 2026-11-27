using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace CylCodeHub;

/// <summary>
/// Servidor HTTP mínimo, só em 127.0.0.1, com um segredo no caminho. Recebe:
///   POST /{segredo}/hook/{agente}  — os hooks do Claude Code (curl com o JSON do evento);
///   POST /{segredo}/mcp/{agente}   — o MCP do orquestrador (JSON-RPC, resposta em JSON);
///   POST /{segredo}/open           — uma segunda cópia do Hub pedindo para abrir uma pasta.
/// Escrito à mão para não carregar o ASP.NET (memória baixa).
/// </summary>
internal sealed class HubServer
{
    public int Port { get; private set; }
    public string Token { get; } = Guid.NewGuid().ToString("N");
    public string Base => $"http://127.0.0.1:{Port}/{Token}";

    /// <summary>(agente, JSON do hook). Chamado fora da thread da interface.</summary>
    public Action<string, JsonObject>? OnHook;
    /// <summary>(agente, método, parâmetros) → resultado. Chamado fora da thread da interface.</summary>
    public Func<string, string, JsonObject?, Task<JsonNode?>>? OnMcp;
    public Action<string>? OnOpen;

    private TcpListener? _listener;

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoop();
    }

    public void Stop()
    {
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private async Task AcceptLoop()
    {
        while (_listener is { } l)
        {
            TcpClient client;
            try { client = await l.AcceptTcpClientAsync(); }
            catch { return; }
            _ = Handle(client);
        }
    }

    private async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                while (true)
                {
                    var req = await ReadRequest(stream);
                    if (req is null) return;
                    var (status, body) = await Route(req.Value.method, req.Value.path, req.Value.body);
                    await Write(stream, status, body);
                }
            }
            catch { }
        }
    }

    private static async Task<(string method, string path, string body)?> ReadRequest(NetworkStream stream)
    {
        var head = new List<byte>(1024);
        var one = new byte[1];
        while (true) // cabeçalho até a linha em branco
        {
            int n = await stream.ReadAsync(one);
            if (n == 0) return null;
            head.Add(one[0]);
            int c = head.Count;
            if (c >= 4 && head[c - 4] == '\r' && head[c - 3] == '\n' && head[c - 2] == '\r' && head[c - 1] == '\n') break;
            if (c > 32 * 1024) return null;
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        int length = 0;
        bool chunked = false;
        foreach (var l in lines.Skip(1))
        {
            int i = l.IndexOf(':');
            if (i < 0) continue;
            string k = l[..i].Trim(), v = l[(i + 1)..].Trim();
            if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out length);
            if (k.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && v.Contains("chunked", StringComparison.OrdinalIgnoreCase)) chunked = true;
        }
        byte[] body;
        if (chunked) body = await ReadChunked(stream);
        else
        {
            if (length > 8 * 1024 * 1024) return null;
            body = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = await stream.ReadAsync(body.AsMemory(read));
                if (n == 0) return null;
                read += n;
            }
        }
        return (first[0], first[1], Encoding.UTF8.GetString(body));
    }

    private static async Task<byte[]> ReadChunked(NetworkStream stream)
    {
        var ms = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (await stream.ReadAsync(one) == 0) return ms.ToArray();
                if (one[0] == (byte)'\n') break;
                if (one[0] != (byte)'\r') line.Append((char)one[0]);
            }
            int size = Convert.ToInt32(line.ToString().Split(';')[0].Trim(), 16);
            var buf = new byte[size + 2];
            int read = 0;
            while (read < buf.Length)
            {
                int n = await stream.ReadAsync(buf.AsMemory(read));
                if (n == 0) return ms.ToArray();
                read += n;
            }
            if (size == 0) return ms.ToArray();
            ms.Write(buf, 0, size);
        }
    }

    private static async Task Write(NetworkStream stream, int status, string? body)
    {
        var bytes = body is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
        string reason = status switch { 200 => "OK", 202 => "Accepted", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Error" };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: keep-alive\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        if (bytes.Length > 0) await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }

    private async Task<(int, string?)> Route(string method, string path, string body)
    {
        var parts = path.Split('?')[0].Trim('/').Split('/');
        if (parts.Length < 2 || parts[0] != Token) return (404, null);
        if (method != "POST") return (405, null);

        switch (parts[1])
        {
            case "hook" when parts.Length >= 3:
                try { if (JsonNode.Parse(body) is JsonObject o) OnHook?.Invoke(parts[2], o); } catch { }
                return (200, null);

            case "open":
                OnOpen?.Invoke(body.Trim());
                return (200, null);

            case "mcp" when parts.Length >= 3:
                return await Mcp(parts[2], body);
        }
        return (404, null);
    }

    private async Task<(int, string?)> Mcp(string agent, string body)
    {
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(body); }
        catch { return (200, Error(null, -32700, "JSON inválido")); }

        if (parsed is JsonArray batch)
        {
            var outArr = new JsonArray();
            foreach (var item in batch)
                if (item is JsonObject o && await One(agent, o) is { } r) outArr.Add(JsonNode.Parse(r));
            return outArr.Count == 0 ? (202, null) : (200, outArr.ToJsonString());
        }
        if (parsed is not JsonObject msg) return (200, Error(null, -32600, "pedido inválido"));
        var res = await One(agent, msg);
        return res is null ? (202, null) : (200, res);
    }

    private async Task<string?> One(string agent, JsonObject msg)
    {
        var id = msg["id"]?.DeepClone();
        string method = msg["method"]?.GetValue<string>() ?? "";
        if (id is null) return null; // notificação: nada a responder
        try
        {
            JsonNode? result;
            if (method == "initialize")
            {
                string version = msg["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18";
                result = new JsonObject
                {
                    ["protocolVersion"] = version,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "cylhub", ["version"] = "0.1.0" },
                };
            }
            else if (method == "ping") result = new JsonObject();
            else if (OnMcp is not null) result = await OnMcp(agent, method, msg["params"] as JsonObject);
            else result = null;

            if (result is null) return Error(id, -32601, "método desconhecido: " + method);
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
        }
        catch (Exception ex)
        {
            return Error(id, -32603, ex.Message);
        }
    }

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();
}
