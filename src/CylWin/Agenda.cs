using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CylWin;

/// <summary>Um compromisso da agenda.</summary>
public sealed record AgendaEvent(string Title, DateTime Start, DateTime End, bool AllDay, string Location, string Description)
{
    /// <summary>Cor da agenda no Google (ex.: "#9fe1e7"); null para eventos do link iCal.</summary>
    public string? Color { get; init; }
    public string Calendar { get; init; } = "";
    /// <summary>Veio pelo login (e não por link iCal): fica no cache se o login expirar.</summary>
    public bool FromGoogle { get; init; }
}

/// <summary>
/// A agenda do Cyl Win. Caminho principal: login com a conta Google (GoogleCalendar).
/// Alternativa: links iCal em "googleIcsUrls" no config.json. Sincroniza a cada 5 min e
/// quando a internet volta; o último resultado fica em agenda-cache.json, para funcionar
/// sem internet. Sem login e sem link, nada é baixado.
/// </summary>
public sealed class Agenda
{
    private static readonly string CachePath = Path.Combine(Config.Folder, "agenda-cache.json");
    // Com login, 5 min. Só com iCal, 15 min: o próprio Google só renova o link secreto de
    // tempos em tempos, então baixar mais vezes não traz nada novo.
    private static TimeSpan SyncEvery => GoogleCalendar.LoggedIn ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(15);

    /// <summary>Baixa um link iCal para conferir antes de salvar. Devolve (eventos na janela, erro).</summary>
    public static async Task<(int count, string? error)> TestIcsAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            string ics = await http.GetStringAsync(url.Replace("webcal://", "https://"));
            if (!ics.Contains("BEGIN:VCALENDAR")) return (0, "Esse link não devolveu uma agenda iCal.");
            return (IcsParser.Parse(ics, DateTime.Today.AddDays(-30), DateTime.Today.AddDays(90)).Count, null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
        {
            return (0, url.Contains("/public/")
                ? "Essa agenda não é pública. Peça ao dono para torná-la pública ou te dar acesso de gerenciar."
                : "O Google recusou o link. Copie o endereço SECRETO de novo.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return (0, "Sem internet agora. Tente de novo."); }
        catch { return (0, "Não consegui ler esse link."); }
    }
    private DateTime _loadedAt = DateTime.MinValue;
    private bool _loading;

    public GoogleCalendar Google { get; } = new();
    public IReadOnlyList<AgendaEvent> Events { get; private set; } = Array.Empty<AgendaEvent>();
    public bool Configured => GoogleCalendar.LoggedIn || GoogleCalendar.Expired || Config.GoogleIcsUrls.Count > 0;

    /// <summary>
    /// IDs das agendas que já chegam por link iCal. O link do Google tem o ID no caminho:
    /// .../calendar/ical/&lt;ID&gt;/private-xxx/basic.ics (o ID da agenda principal é o e-mail).
    /// </summary>
    public static HashSet<string> IcsCalendarIds()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in Config.GoogleIcsUrls)
        {
            var m = System.Text.RegularExpressions.Regex.Match(url, "/calendar/ical/([^/]+)/");
            if (m.Success) set.Add(Uri.UnescapeDataString(m.Groups[1].Value));
        }
        return set;
    }
    public bool Offline { get; private set; }
    public DateTime? LastSync { get; private set; }
    public string? Error { get; private set; }

    private sealed record Cache(DateTime Synced, List<AgendaEvent> Events);

    public Agenda()
    {
        if (!Configured) return;
        try
        {
            if (File.Exists(CachePath) && JsonSerializer.Deserialize<Cache>(File.ReadAllText(CachePath)) is { } c)
            {
                Events = c.Events;
                LastSync = c.Synced;
            }
        }
        catch { }
    }

    /// <summary>Sincroniza se passaram 5 min (ou se force). Devolve true se algo mudou na tela.</summary>
    public async Task<bool> RefreshAsync(bool force = false)
    {
        if (_loading || (!force && DateTime.Now - _loadedAt < SyncEvery)) return false;
        _loading = true;
        try
        {
            if (!Configured) { Events = Array.Empty<AgendaEvent>(); Error = null; Offline = false; _loadedAt = DateTime.Now; return true; }

            var from = DateTime.Today.AddDays(-30);
            var to = DateTime.Today.AddDays(90);
            var all = new List<AgendaEvent>();

            // Os links iCal vêm primeiro e não dependem do login: se o Google cair, eles seguem.
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
            {
                foreach (var url in Config.GoogleIcsUrls)
                {
                    string ics = await http.GetStringAsync(url.Replace("webcal://", "https://"));
                    all.AddRange(IcsParser.Parse(ics, from, to));
                }
            }

            if (GoogleCalendar.LoggedIn)
            {
                // O Google já expande as repetições (singleEvents). Baixar a janela toda a cada
                // 5 min dá poucos KB; o syncToken do Google não aceita janela de datas.
                // Agendas que já vêm por link iCal ficam de fora para não duplicar.
                var viaIcs = IcsCalendarIds();
                var hidden = Config.GoogleHiddenCalendars;
                var google = await Google.EventsAsync(from, to, id => !viaIcs.Contains(id) && !hidden.Contains(id));
                if (google is null) all.AddRange(Events.Where(e => e.FromGoogle)); // login expirou agora: fica a última cópia
                else all.AddRange(google);
            }
            else if (GoogleCalendar.Expired)
                all.AddRange(Events.Where(e => e.FromGoogle)); // expirado: mostra a última cópia até entrar de novo

            Events = all.OrderBy(e => e.Start).ToList();
            Error = null;
            Offline = false;
            LastSync = DateTime.Now;
            _loadedAt = DateTime.Now;
            try { File.WriteAllText(CachePath, JsonSerializer.Serialize(new Cache(LastSync.Value, Events.ToList()))); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            bool network = ex is HttpRequestException or TaskCanceledException or System.Net.Sockets.SocketException;
            Offline = network;
            // sem internet não é erro: o calendário só mostra "offline · atualizado às ..."
            Error = network ? null : "Não consegui sincronizar a agenda agora.";
            _loadedAt = DateTime.Now - SyncEvery + TimeSpan.FromMinutes(1); // tenta de novo em 1 min
            return true;
        }
        finally { _loading = false; }
    }

    /// <summary>Apaga a cópia local (ao sair da conta).</summary>
    public void ClearCache()
    {
        Events = Array.Empty<AgendaEvent>();
        LastSync = null;
        try { File.Delete(CachePath); } catch { }
    }

    public IEnumerable<AgendaEvent> OnDay(DateTime day) =>
        Events.Where(e => e.Start.Date <= day.Date && (e.AllDay ? e.End.Date > day.Date : e.End.Date >= day.Date));

    /// <summary>Eventos de hoje e amanhã que ainda não acabaram.</summary>
    public IEnumerable<AgendaEvent> Upcoming(int max) =>
        Events.Where(e => e.End > DateTime.Now && e.Start.Date <= DateTime.Today.AddDays(1)).Take(max);

    /// <summary>O próximo evento com hora que começa nos próximos minutos (para o destaque na barra).</summary>
    public AgendaEvent? StartingWithin(TimeSpan window) =>
        Events.FirstOrDefault(e => !e.AllDay && e.Start > DateTime.Now && e.Start - DateTime.Now <= window);
}

/// <summary>Leitor simples de .ics (VEVENT com DTSTART/DTEND, eventos de dia inteiro e repetições comuns).</summary>
internal static class IcsParser
{
    public static List<AgendaEvent> Parse(string ics, DateTime from, DateTime to)
    {
        var result = new List<AgendaEvent>();
        var lines = Unfold(ics);
        Dictionary<string, (string param, string value)>? ev = null;
        var exdates = new List<(string, string)>();

        foreach (var line in lines)
        {
            if (line == "BEGIN:VEVENT") { ev = new(); exdates.Clear(); continue; }
            if (line == "END:VEVENT")
            {
                if (ev is not null) Expand(ev, exdates, from, to, result);
                ev = null;
                continue;
            }
            if (ev is null) continue;

            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string head = line[..colon], value = line[(colon + 1)..];
            int semi = head.IndexOf(';');
            string name = semi < 0 ? head : head[..semi];
            string param = semi < 0 ? "" : head[(semi + 1)..];
            if (name == "EXDATE") exdates.Add((param, value));
            else ev[name] = (param, value);
        }
        return result;
    }

    private static void Expand(Dictionary<string, (string param, string value)> ev, List<(string, string)> exdates,
        DateTime from, DateTime to, List<AgendaEvent> result)
    {
        if (!ev.TryGetValue("DTSTART", out var ds)) return;
        if (ev.TryGetValue("STATUS", out var st) && st.value == "CANCELLED") return;

        var (start, allDay) = ParseDate(ds.param, ds.value);
        DateTime end;
        if (ev.TryGetValue("DTEND", out var de)) end = ParseDate(de.param, de.value).date;
        else end = allDay ? start.AddDays(1) : start;
        var length = end - start;

        string title = Unescape(ev.GetValueOrDefault("SUMMARY").value ?? "(sem título)");
        string location = Unescape(ev.GetValueOrDefault("LOCATION").value ?? "");
        string description = Unescape(ev.GetValueOrDefault("DESCRIPTION").value ?? "");

        var skip = new HashSet<DateTime>();
        foreach (var (p, v) in exdates)
            foreach (var part in v.Split(','))
                skip.Add(ParseDate(p, part).date);

        void Add(DateTime s)
        {
            if (skip.Contains(s)) return;
            if (s + length < from || s > to) return;
            result.Add(new AgendaEvent(title, s, s + length, allDay, location, description));
        }

        if (!ev.TryGetValue("RRULE", out var rr)) { Add(start); return; }

        var rule = rr.value.Split(';').Select(p => p.Split('=')).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1]);
        string freq = rule.GetValueOrDefault("FREQ", "");
        int interval = int.TryParse(rule.GetValueOrDefault("INTERVAL"), out var iv) && iv > 0 ? iv : 1;
        int count = int.TryParse(rule.GetValueOrDefault("COUNT"), out var c) ? c : int.MaxValue;
        DateTime until = rule.TryGetValue("UNTIL", out var u) ? ParseDate("", u).date : DateTime.MaxValue;
        var byDay = rule.TryGetValue("BYDAY", out var bd)
            ? bd.Split(',').Select(d => DayOf(d[^2..])).Where(d => d is not null).Select(d => d!.Value).ToHashSet()
            : null;

        int made = 0;
        for (int step = 0; step < 2000 && made < count; step++)
        {
            DateTime baseDate = freq switch
            {
                "DAILY" => start.AddDays(step * interval),
                "WEEKLY" => start.AddDays(7 * step * interval),
                "MONTHLY" => start.AddMonths(step * interval),
                "YEARLY" => start.AddYears(step * interval),
                _ => start,
            };
            if (baseDate > until || baseDate > to) break;

            if (freq == "WEEKLY" && byDay is { Count: > 0 })
            {
                // semana que começa no domingo da data-base
                var sunday = baseDate.AddDays(-(int)baseDate.DayOfWeek);
                for (int d = 0; d < 7 && made < count; d++)
                {
                    var day = sunday.AddDays(d).Date + start.TimeOfDay;
                    if (!byDay.Contains(day.DayOfWeek) || day < start || day > until) continue;
                    made++;
                    Add(day);
                }
            }
            else
            {
                made++;
                Add(baseDate);
            }
            if (freq is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY")) break;
        }
    }

    private static DayOfWeek? DayOf(string d) => d switch
    {
        "SU" => DayOfWeek.Sunday, "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday,
        "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => null,
    };

    /// <summary>Converte uma data do .ics para a hora local do PC.</summary>
    private static (DateTime date, bool allDay) ParseDate(string param, string value)
    {
        value = value.Trim();
        if (param.Contains("VALUE=DATE") && !param.Contains("DATE-TIME") || value.Length == 8)
            return (DateTime.ParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture), true);

        bool utc = value.EndsWith('Z');
        var dt = DateTime.ParseExact(value.TrimEnd('Z')[..15], "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        if (utc) return (DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime(), false);

        var tzid = param.Split(';').FirstOrDefault(p => p.StartsWith("TZID="))?[5..].Trim('"');
        if (tzid is not null)
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(tzid);
                return (TimeZoneInfo.ConvertTime(dt, tz, TimeZoneInfo.Local), false);
            }
            catch { /* fuso desconhecido: usa como hora local */ }
        }
        return (dt, false);
    }

    private static List<string> Unfold(string ics)
    {
        var list = new List<string>();
        foreach (var raw in ics.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && list.Count > 0) list[^1] += raw[1..];
            else list.Add(raw);
        }
        return list;
    }

    private static string Unescape(string s) =>
        s.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\").Trim();
}
