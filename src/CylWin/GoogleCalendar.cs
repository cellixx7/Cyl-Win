using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CylWin;

/// <summary>
/// Login com a conta Google (OAuth para apps de computador, com PKCE) e leitura dos eventos
/// pela API do Google Agenda. O login abre no navegador; o Cyl Win só recebe a autorização
/// de volta num endereço local (127.0.0.1). A chave de acesso fica em
/// %APPDATA%\CylWin\google-token.bin, protegida pelo Windows (DPAPI): só o seu usuário,
/// neste PC, consegue abrir.
///
/// Precisa de um "ID do cliente OAuth" do tipo "App para computador", criado uma vez no
/// Google Cloud Console e salvo como %APPDATA%CylWingoogle-client.json (fora do repositório).
/// </summary>
public sealed class GoogleCalendar
{
    private const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string Scopes = "openid email https://www.googleapis.com/auth/calendar.readonly https://www.googleapis.com/auth/calendar.events";

    private static readonly string TokenPath = Path.Combine(Config.Folder, "google-token.bin");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private string? _accessToken;
    private DateTime _accessExpires = DateTime.MinValue;

    public static bool HasClient => Config.GoogleClient is not null;
    public static bool LoggedIn => File.Exists(TokenPath);
    public static string? Account => Config.GoogleAccount;

    /// <summary>
    /// O login venceu (no modo "Testando" do Google, a cada 7 dias) ou foi cancelado: a conta
    /// continua lembrada, sem a chave. Os eventos da última cópia seguem na tela.
    /// </summary>
    public static bool Expired => !LoggedIn && Config.GoogleAccount is not null;

    private static (string id, string secret) Client => Config.GoogleClient ?? ("", "");

    // ---------------- login ----------------

    /// <summary>Abre o navegador para o login e espera a volta (até 5 min).</summary>
    public async Task<bool> LoginAsync()
    {
        if (!HasClient) return false;
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomNumberGenerator.GetBytes(16));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string redirect = $"http://127.0.0.1:{port}/";
        try
        {
            string url = AuthUrl +
                $"?client_id={Uri.EscapeDataString(Client.id)}" +
                $"&redirect_uri={Uri.EscapeDataString(redirect)}" +
                "&response_type=code" +
                $"&scope={Uri.EscapeDataString(Scopes)}" +
                $"&code_challenge={challenge}&code_challenge_method=S256" +
                $"&state={state}&access_type=offline&prompt=consent";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            string requestLine = await reader.ReadLineAsync(cts.Token) ?? "";

            // "GET /?state=...&code=... HTTP/1.1"
            var query = requestLine.Split(' ').ElementAtOrDefault(1) ?? "";
            var args = ParseQuery(query.Contains('?') ? query[(query.IndexOf('?') + 1)..] : "");
            bool ok = args.GetValueOrDefault("state") == state && args.ContainsKey("code");

            string page = ok
                ? "<h2>Pronto!</h2><p>O Cyl Win já está conectado ao Google Agenda. Pode fechar esta aba.</p>"
                : "<h2>Não deu certo</h2><p>O login foi cancelado ou expirou. Tente de novo pelo Cyl Win.</p>";
            byte[] body = Encoding.UTF8.GetBytes(
                "<html><head><meta charset='utf-8'><title>Cyl Win</title></head>" +
                "<body style='font-family:Segoe UI;background:" + Theme.Css("Surface") + ";color:" + Theme.Css("Text") + ";padding:40px'>" + page + "</body></html>");
            string head = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token);
            await stream.WriteAsync(body, cts.Token);

            if (!ok) return false;

            var token = await PostTokenAsync(new Dictionary<string, string>
            {
                ["client_id"] = Client.id,
                ["client_secret"] = Client.secret,
                ["code"] = args["code"],
                ["code_verifier"] = verifier,
                ["grant_type"] = "authorization_code",
                ["redirect_uri"] = redirect,
            });
            if (token is null || !token.Value.TryGetProperty("refresh_token", out var refresh)) return false;

            SaveRefreshToken(refresh.GetString()!);
            ReadAccess(token.Value);
            Config.GoogleAccount = await ReadEmailAsync();
            return true;
        }
        catch { return false; }
        finally { listener.Stop(); }
    }

    public void Logout()
    {
        try
        {
            var refresh = LoadRefreshToken();
            if (refresh is not null)
                _ = Http.PostAsync("https://oauth2.googleapis.com/revoke",
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refresh }));
        }
        catch { }
        try { File.Delete(TokenPath); } catch { }
        _accessToken = null;
        Config.GoogleAccount = null;
    }

    // ---------------- eventos ----------------

    public sealed record CalendarInfo(string Id, string Name, string? Color);

    /// <summary>As agendas da conta (da última sincronização), para escolher quais mostrar.</summary>
    public IReadOnlyList<CalendarInfo> Calendars { get; private set; } = Array.Empty<CalendarInfo>();

    /// <summary>
    /// Eventos das agendas que você vê no Google Agenda e que include(id) aceita, entre from e to.
    /// Devolve null se o login não vale mais (expirou ou foi cancelado).
    /// </summary>
    public async Task<List<AgendaEvent>?> EventsAsync(DateTime from, DateTime to, Func<string, bool> include)
    {
        var token = await AccessTokenAsync();
        if (token is null) return null;
        var list = new List<AgendaEvent>();
        var calendars = new List<CalendarInfo>();

        using var cals = await GetJsonAsync("https://www.googleapis.com/calendar/v3/users/me/calendarList?minAccessRole=reader", token);
        foreach (var cal in cals.RootElement.GetProperty("items").EnumerateArray())
        {
            if (cal.TryGetProperty("selected", out var sel) && !sel.GetBoolean()) continue;
            string id = cal.GetProperty("id").GetString()!;
            string? color = cal.TryGetProperty("backgroundColor", out var bg) ? bg.GetString() : null;
            string calName = cal.TryGetProperty("summaryOverride", out var so) ? so.GetString() ?? ""
                : cal.TryGetProperty("summary", out var sm) ? sm.GetString() ?? "" : "";
            calendars.Add(new CalendarInfo(id, calName.Length > 0 ? calName : id, color));
            if (!include(id)) continue;
            string? page = null;
            do
            {
                string url = $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(id)}/events" +
                    $"?singleEvents=true&orderBy=startTime&maxResults=250" +
                    $"&timeMin={Uri.EscapeDataString(from.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"))}" +
                    $"&timeMax={Uri.EscapeDataString(to.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"))}" +
                    (page is null ? "" : $"&pageToken={Uri.EscapeDataString(page)}");
                using var doc = await GetJsonAsync(url, token);
                foreach (var ev in doc.RootElement.GetProperty("items").EnumerateArray())
                    if (ToEvent(ev) is { } e) list.Add(e with { Color = color, Calendar = calName, FromGoogle = true });
                page = doc.RootElement.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
            } while (page is not null);
        }
        Calendars = calendars;
        return list;
    }

    private static AgendaEvent? ToEvent(JsonElement ev)
    {
        if (ev.TryGetProperty("status", out var st) && st.GetString() == "cancelled") return null;
        if (!ev.TryGetProperty("start", out var s) || !ev.TryGetProperty("end", out var e)) return null;

        bool allDay = s.TryGetProperty("date", out var sd);
        DateTime start, end;
        if (allDay)
        {
            start = DateTime.ParseExact(sd.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            end = e.TryGetProperty("date", out var ed) ? DateTime.ParseExact(ed.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture) : start.AddDays(1);
        }
        else
        {
            start = DateTimeOffset.Parse(s.GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture).LocalDateTime;
            end = DateTimeOffset.Parse(e.GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture).LocalDateTime;
        }
        string Str(string name) => ev.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
        string title = Str("summary");
        return new AgendaEvent(title.Length > 0 ? title : "(sem título)", start, end, allDay, Str("location"), Str("description"));
    }

    // ---------------- tokens ----------------

    private async Task<string?> AccessTokenAsync()
    {
        if (_accessToken is not null && DateTime.UtcNow < _accessExpires) return _accessToken;
        var refresh = LoadRefreshToken();
        if (refresh is null) return null;
        var token = await PostTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = Client.id,
            ["client_secret"] = Client.secret,
            ["refresh_token"] = refresh,
            ["grant_type"] = "refresh_token",
        });
        if (token is null) return null;
        ReadAccess(token.Value);
        return _accessToken;
    }

    private void ReadAccess(JsonElement token)
    {
        _accessToken = token.GetProperty("access_token").GetString();
        int secs = token.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600;
        _accessExpires = DateTime.UtcNow.AddSeconds(secs - 60);
    }

    private static async Task<JsonElement?> PostTokenAsync(Dictionary<string, string> form)
    {
        using var resp = await Http.PostAsync(TokenUrl, new FormUrlEncodedContent(form));
        string json = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            // o Google cancelou o acesso (senha trocada, acesso removido): pede login de novo
            if (json.Contains("invalid_grant")) { try { File.Delete(TokenPath); } catch { } }
            return null;
        }
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private async Task<string?> ReadEmailAsync()
    {
        try
        {
            using var doc = await GetJsonAsync("https://openidconnect.googleapis.com/v1/userinfo", _accessToken!);
            return doc.RootElement.TryGetProperty("email", out var e) ? e.GetString() : null;
        }
        catch { return null; }
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
    }

    private static void SaveRefreshToken(string token)
    {
        Directory.CreateDirectory(Config.Folder);
        File.WriteAllBytes(TokenPath, Dpapi.Protect(Encoding.UTF8.GetBytes(token)));
    }

    private static string? LoadRefreshToken()
    {
        try { return File.Exists(TokenPath) ? Encoding.UTF8.GetString(Dpapi.Unprotect(File.ReadAllBytes(TokenPath))) : null; }
        catch { return null; }
    }

    // ---------------- auxiliares ----------------

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static Dictionary<string, string> ParseQuery(string q) =>
        q.Split('&', StringSplitOptions.RemoveEmptyEntries)
         .Select(p => p.Split('=', 2))
         .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");

    /// <summary>Proteção de dados do Windows (o mesmo cofre que o Windows usa para senhas salvas).</summary>
    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Blob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref Blob input, string? desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref Blob input, IntPtr desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr p);

        public static byte[] Protect(byte[] data) => Run(data, true);
        public static byte[] Unprotect(byte[] data) => Run(data, false);

        private static byte[] Run(byte[] data, bool protect)
        {
            var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var input = new Blob { Size = data.Length, Data = handle.AddrOfPinnedObject() };
                bool ok = protect
                    ? CryptProtectData(ref input, "CylWin", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1 /*UI_FORBIDDEN*/, out var output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
                if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
                try
                {
                    var result = new byte[output.Size];
                    Marshal.Copy(output.Data, result, 0, output.Size);
                    return result;
                }
                finally { LocalFree(output.Data); }
            }
            finally { handle.Free(); }
        }
    }
}
