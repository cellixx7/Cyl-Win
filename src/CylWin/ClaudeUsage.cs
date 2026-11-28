using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace CylWin;

/// <summary>Um limite do plano do Claude: quanto já foi usado (0–100) e quando zera.</summary>
internal readonly record struct UsageLimit(double Percent, DateTime ResetsAt)
{
    /// <summary>Já passou da hora de zerar (o valor guardado ficou velho: conta como 0%).</summary>
    public bool Expired => DateTime.Now >= ResetsAt;
    public double Now => Expired ? 0 : Math.Clamp(Percent, 0, 100);
}

/// <summary>A última leitura do consumo (as duas janelas) e quando ela foi feita.</summary>
internal sealed record UsageSnapshot(UsageLimit? FiveHour, UsageLimit? Week, DateTime At);

/// <summary>
/// Consumo do plano do Claude (o mesmo do /usage do Claude Code e do app): últimas 5 horas e
/// semana. A fonte é o endpoint que o próprio Claude Code usa (api.anthropic.com/api/oauth/usage),
/// com o token de login de ~/.claude/.credentials.json.
///   - O token é segredo: é lido do arquivo só na hora do pedido, fica numa variável local e
///     nunca vai para log, cache ou tela. Se ele venceu, não renova: mostra "sem dados".
///   - Atualiza a cada 5 min enquanto alguém pediu (<see cref="Start"/>, o widget fixado) e quando
///     o monitor aparece (<see cref="Poke"/>, com um intervalo mínimo para não insistir).
///   - O último valor fica em %APPDATA%\CylWin\uso-claude.json (só números e horários) para
///     aparecer na hora depois de uma atualização do app.
///   - "claudeUsage": false no config.json desliga tudo.
/// </summary>
internal static class ClaudeUsage
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5), MinGap = TimeSpan.FromSeconds(90), Backoff = TimeSpan.FromMinutes(10);
    private static readonly string CachePath = Path.Combine(Config.Folder, "uso-claude.json");

    public static bool Enabled => Config.Bool("claudeUsage") != false;
    public static UsageSnapshot? Last { get; private set; }
    /// <summary>Por que não há dados novos (null = tudo certo). Texto para a pessoa, sem detalhes técnicos.</summary>
    public static string? Problem { get; private set; }
    public static event Action? Changed;

    private static HttpClient? _http;
    private static DispatcherTimer? _timer;
    private static int _users;
    private static bool _busy, _loaded;
    private static DateTime _lastTry = DateTime.MinValue, _quietUntil = DateTime.MinValue;

    /// <summary>Alguém vai mostrar o consumo continuamente: liga o relógio de 5 min.</summary>
    public static void Start(Dispatcher ui)
    {
        if (!Enabled) return;
        _users++;
        _timer ??= new DispatcherTimer(Every, DispatcherPriority.Background, (_, _) => Poke(), ui) { IsEnabled = false };
        _timer.Start();
        Poke();
    }

    public static void Stop()
    {
        if (_users > 0) _users--;
        if (_users == 0) _timer?.Stop();
    }

    /// <summary>O monitor apareceu: busca de novo se a última tentativa já tem um tempinho.</summary>
    public static void Poke()
    {
        if (!Enabled || _offline) return;
        LoadCache();
        var now = DateTime.Now;
        if (_busy || now - _lastTry < MinGap || now < _quietUntil) return;
        _busy = true;
        _lastTry = now;
        var ui = Dispatcher.CurrentDispatcher;
        _ = Task.Run(FetchAsync).ContinueWith(t => ui.BeginInvoke(() =>
        {
            _busy = false;
            var (snap, problem, quiet) = t.IsCompletedSuccessfully ? t.Result : (null, "Não deu para ler o consumo agora", false);
            if (quiet) _quietUntil = DateTime.Now + Backoff;
            if (snap is not null) { Last = snap; SaveCache(snap); }
            Problem = problem;
            Changed?.Invoke();
        }));
    }

    /// <summary>Valores fixos para o autoteste (sem rede).</summary>
    public static void UseSample(UsageSnapshot s) { _loaded = _offline = true; Last = s; Problem = null; }
    private static bool _offline;

    // ---------------- busca ----------------

    private static async Task<(UsageSnapshot? snap, string? problem, bool quiet)> FetchAsync()
    {
        string? token = ReadToken(out string? why);
        if (token is null) return (null, why, false);
        try
        {
            _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
            req.Headers.TryAddWithoutValidation("User-Agent", "CylWin");
            token = null;
            using var res = await _http.SendAsync(req).ConfigureAwait(false);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (null, "O login do Claude Code venceu. Abra o Claude Code para entrar de novo.", true);
            if ((int)res.StatusCode == 429) return (null, "O Claude pediu um tempo; tento de novo daqui a pouco.", true);
            if (!res.IsSuccessStatusCode) return (null, "Não deu para ler o consumo agora", false);
            var json = JsonNode.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            var snap = new UsageSnapshot(Limit(json?["five_hour"]), Limit(json?["seven_day"]), DateTime.Now);
            return snap.FiveHour is null && snap.Week is null ? (null, "O plano não informou limites", false) : (snap, null, false);
        }
        catch (TaskCanceledException) { return (null, "Sem resposta do Claude (internet?)", false); }
        catch (HttpRequestException) { return (null, "Sem internet para ler o consumo", false); }
        catch { return (null, "Não deu para ler o consumo agora", false); }
    }

    private static UsageLimit? Limit(JsonNode? n)
    {
        try
        {
            if (n?["utilization"] is not JsonValue u || !u.TryGetValue(out double pct)) return null;
            if (n["resets_at"] is not JsonValue r || !r.TryGetValue(out string? s) || !DateTimeOffset.TryParse(s, out var at)) return null;
            return new UsageLimit(pct, at.LocalDateTime);
        }
        catch { return null; }
    }

    /// <summary>O token de acesso do login do Claude Code, ou null (com o motivo em linguagem simples).</summary>
    private static string? ReadToken(out string? why)
    {
        why = "Entre no Claude Code para ver o consumo do plano";
        try
        {
            string dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } d ? d
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            string file = Path.Combine(dir, ".credentials.json");
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o)) return null;
            if (o.TryGetProperty("expiresAt", out var exp) && exp.TryGetInt64(out long ms) && DateTimeOffset.FromUnixTimeMilliseconds(ms) <= DateTimeOffset.UtcNow)
            {
                why = "O login do Claude Code venceu. Abra o Claude Code para entrar de novo.";
                return null;
            }
            return o.TryGetProperty("accessToken", out var t) && t.GetString() is { Length: > 0 } s ? s : null;
        }
        catch { return null; }
    }

    // ---------------- cache (sem segredo) ----------------

    private static void LoadCache()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(CachePath)) return;
            var j = JsonNode.Parse(File.ReadAllText(CachePath));
            UsageLimit? L(string k) => j?[k] is JsonObject o && o["pct"] is JsonValue p && p.TryGetValue(out double v) && o["reset"] is JsonValue r && r.TryGetValue(out DateTime at)
                ? new UsageLimit(v, at) : null;
            var at = j?["at"] is JsonValue a && a.TryGetValue(out DateTime t) ? t : DateTime.MinValue;
            UsageLimit? f = L("fiveHour"), w = L("week");
            if (f is not null || w is not null) Last = new UsageSnapshot(f, w, at);
        }
        catch { }
    }

    private static void SaveCache(UsageSnapshot s)
    {
        try
        {
            JsonObject? O(UsageLimit? l) => l is { } v ? new JsonObject { ["pct"] = v.Percent, ["reset"] = v.ResetsAt } : null;
            var j = new JsonObject { ["at"] = s.At, ["fiveHour"] = O(s.FiveHour), ["week"] = O(s.Week) };
            File.WriteAllText(CachePath, j.ToJsonString());
        }
        catch { }
    }
}
