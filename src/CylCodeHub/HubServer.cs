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

    private const int MaxBody = 8 * 1024 * 1024;
    /// <summary>Conexão parada (keep-alive sem pedido novo, ou pedido pela metade) é fechada depois disso.</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    private async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                var conn = new Conn(client.GetStream());
                while (true)
                {
                    using var cts = new CancellationTokenSource(IdleTimeout);
                    conn.Token = cts.Token;
                    var req = await ReadRequest(conn);
                    if (req is null) return;
                    if (req.Value.rejected) { await Write(conn.Stream, 404, null); return; }
                    var (status, body) = await Route(req.Value.method, req.Value.path, req.Value.body);
                    await Write(conn.Stream, status, body);
                }
            }
            catch { }
        }
    }

    /// <summary>Leitura com buffer (antes era um byte por chamada) e com prazo.</summary>
    private sealed class Conn(NetworkStream stream)
    {
        public NetworkStream Stream { get; } = stream;
        public CancellationToken Token;
        private readonly byte[] _buf = new byte[8192];
        private int _pos, _len;

        private async Task<bool> Fill()
        {
            _pos = 0;
            _len = await Stream.ReadAsync(_buf, Token);
            return _len > 0;
        }

        /// <summary>Uma linha até o \n (sem o \r\n), ou null se a conexão fechou ou passou do limite.</summary>
        public async Task<string?> ReadLine(int max)
        {
            var line = new MemoryStream();
            while (true)
            {
                if (_pos >= _len && !await Fill()) return null;
                int i = Array.IndexOf(_buf, (byte)'\n', _pos, _len - _pos);
                int end = i < 0 ? _len : i;
                line.Write(_buf, _pos, end - _pos);
                _pos = i < 0 ? _len : i + 1;
                if (line.Length > max) return null;
                if (i >= 0)
                {
                    var s = Encoding.ASCII.GetString(line.GetBuffer(), 0, (int)line.Length);
                    return s.EndsWith('\r') ? s[..^1] : s;
                }
            }
        }

        public async Task<bool> ReadExactly(byte[] dest, int offset, int count)
        {
            while (count > 0)
            {
                if (_pos >= _len && !await Fill()) return false;
                int n = Math.Min(count, _len - _pos);
                Buffer.BlockCopy(_buf, _pos, dest, offset, n);
                _pos += n; offset += n; count -= n;
            }
            return true;
        }
    }

    private async Task<(string method, string path, string body, bool rejected)?> ReadRequest(Conn conn)
    {
        string? request = await conn.ReadLine(8 * 1024);
        if (request is null) return null;
        var first = request.Split(' ');
        if (first.Length < 2) return null;
        int length = 0, headBytes = 0;
        bool chunked = false;
        while (true) // cabeçalho até a linha em branco
        {
            string? l = await conn.ReadLine(8 * 1024);
            if (l is null) return null;
            if (l.Length == 0) break;
            if ((headBytes += l.Length) > 32 * 1024) return null;
            int i = l.IndexOf(':');
            if (i < 0) continue;
            string k = l[..i].Trim(), v = l[(i + 1)..].Trim();
            if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out length);
            if (k.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && v.Contains("chunked", StringComparison.OrdinalIgnoreCase)) chunked = true;
        }
        // sem o segredo no caminho: recusa antes de ler (e guardar na memória) o corpo
        if (!first[1].TrimStart('/').StartsWith(Token + "/", StringComparison.Ordinal) && first[1].Trim('/') != Token)
            return (first[0], first[1], "", true);
        byte[]? body;
        if (chunked) body = await ReadChunked(conn);
        else
        {
            if (length < 0 || length > MaxBody) return null;
            body = new byte[length];
            if (!await conn.ReadExactly(body, 0, length)) return null;
        }
        if (body is null) return null;
        return (first[0], first[1], Encoding.UTF8.GetString(body), false);
    }

    private static async Task<byte[]?> ReadChunked(Conn conn)
    {
        var ms = new MemoryStream();
        while (true)
        {
            string? line = await conn.ReadLine(1024);
            if (line is null) return null;
            if (!int.TryParse(line.Split(';')[0].Trim(), System.Globalization.NumberStyles.HexNumber, null, out int size) || size < 0) return null;
            if (ms.Length + size > MaxBody) return null; // limite também no total, não só por pedaço
            var buf = new byte[size + 2]; // o pedaço e o \r\n do fim dele
            if (!await conn.ReadExactly(buf, 0, buf.Length)) return null;
            if (size == 0) return ms.ToArray(); // (sem trailers: o curl não manda)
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
