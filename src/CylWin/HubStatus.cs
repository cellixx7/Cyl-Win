using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace CylWin;

/// <summary>Um Claude dentro do Cyl Code Hub (o orquestrador ou um trabalhador), como o Hub publica.</summary>
internal sealed record HubAgent(
    string Name, bool Orchestrator, string State, string Activity, DateTime Since, string? Task,
    string? Model, long Tokens, long Context, long ContextMax, List<(string Text, string Status)> Todos)
{
    public bool Busy => State is "Working" or "Starting";
    public bool NeedsYou => State == "NeedsYou";
}

/// <summary>Um projeto aberto no Hub com algum Claude rodando.</summary>
internal sealed record HubProject(string Id, string Name, string Folder, List<HubAgent> Agents)
{
    public HubAgent? Orchestrator => Agents.FirstOrDefault(a => a.Orchestrator);
    public IEnumerable<HubAgent> Workers => Agents.Where(a => !a.Orchestrator);
    public long Tokens => Agents.Sum(a => a.Tokens);

    /// <summary>
    /// O estado do projeto como um todo: alguém esperando você vence; senão, se alguém trabalha,
    /// "Working"; senão, o do orquestrador (ou do primeiro Claude).
    /// </summary>
    public string State =>
        Agents.Any(a => a.NeedsYou) ? "NeedsYou" :
        Agents.Any(a => a.State == "Working") ? "Working" :
        (Orchestrator ?? Agents.FirstOrDefault())?.State ?? "Stopped";
}

/// <summary>
/// Lê o run\status.json que o Cyl Code Hub grava (%APPDATA%\CylCodeHub). Sem polling: um
/// FileSystemWatcher avisa quando o arquivo muda e só então ele é lido de novo.
/// Se o Hub fechar sem apagar o arquivo (travou), o pid dele não existe mais e a lista fica vazia.
/// </summary>
internal static class HubStatus
{
    public static readonly string RunDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CylCodeHub", "run");
    private static string FilePath => Path.Combine(RunDir, "status.json");

    public static List<HubProject> Projects { get; private set; } = new();
    /// <summary>O Hub está aberto (achou o status.json de um processo vivo).</summary>
    public static bool HubOpen { get; private set; }
    public static event Action? Changed;

    private static FileSystemWatcher? _watcher;
    private static DispatcherTimer? _debounce;
    private static int _pid;

    /// <summary>Só para o autoteste: projetos de exemplo.</summary>
    internal static void UseSample(List<HubProject> projects) { Projects = projects; HubOpen = true; }

    public static bool AnyBusy => Projects.Any(p => p.Agents.Any(a => a.Busy));
    public static bool AnyNeedsYou => Projects.Any(p => p.Agents.Any(a => a.NeedsYou));

    /// <summary>Começa a acompanhar (chamado de novo de tempos em tempos: a pasta pode ainda não existir).</summary>
    public static void EnsureWatching(Dispatcher ui)
    {
        _debounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); Reload(); }, ui) { IsEnabled = false };
        if (_watcher is not null) return;
        if (!Directory.Exists(RunDir)) { if (Projects.Count > 0 || HubOpen) Reload(); return; }
        try
        {
            var w = new FileSystemWatcher(RunDir, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            void Poke(object? s, FileSystemEventArgs e)
            {
                if (!e.Name?.StartsWith("status", StringComparison.OrdinalIgnoreCase) ?? true) return;
                ui.BeginInvoke(() => { _debounce!.Stop(); _debounce.Start(); });
            }
            w.Changed += Poke;
            w.Created += Poke;
            w.Deleted += Poke;
            w.Renamed += (s, e) => Poke(s, e);
            w.Error += (_, _) => ui.BeginInvoke(() => { _watcher?.Dispose(); _watcher = null; });
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { _watcher = null; }
        Reload();
    }

    /// <summary>O Hub ainda está vivo? (barato: só confere o pid; chamado a cada 10 s quando há algo na tela)</summary>
    public static void CheckAlive()
    {
        if (_pid == 0 || Alive(_pid)) return;
        Reload();
    }

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    public static void Reload()
    {
        var list = new List<HubProject>();
        bool open = false;
        int pid = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(FilePath)) break;
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                var root = doc.RootElement;
                pid = root.TryGetProperty("pid", out var pv) && pv.TryGetInt32(out var pi) ? pi : 0;
                if (pid == 0 || !Alive(pid)) { pid = 0; break; }
                open = true;
                foreach (var p in root.GetProperty("projects").EnumerateArray())
                {
                    var agents = new List<HubAgent>();
                    foreach (var a in p.GetProperty("agents").EnumerateArray())
                    {
                        var todos = new List<(string, string)>();
                        if (a.TryGetProperty("todos", out var ts) && ts.ValueKind == JsonValueKind.Array)
                            foreach (var t in ts.EnumerateArray())
                                todos.Add((S(t, "text") ?? "", S(t, "status") ?? "pending"));
                        agents.Add(new HubAgent(
                            S(a, "name") ?? "?", a.TryGetProperty("orchestrator", out var o) && o.ValueKind == JsonValueKind.True,
                            S(a, "state") ?? "Stopped", S(a, "activity") ?? "",
                            DateTime.TryParse(S(a, "since"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var since) ? since.ToLocalTime() : DateTime.Now,
                            S(a, "task"), S(a, "model"), L(a, "tokens"), L(a, "context"), Math.Max(1, L(a, "contextMax")), todos));
                    }
                    list.Add(new HubProject(S(p, "id") ?? "", S(p, "name") ?? "", S(p, "folder") ?? "", agents));
                }
                break;
            }
            catch (IOException) { Thread.Sleep(30); } // o Hub está trocando o arquivo neste instante
            catch { list.Clear(); break; }
        }
        _pid = pid;
        HubOpen = open;
        Projects = list;
        Changed?.Invoke();
    }

    private static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static long L(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.TryGetInt64(out var n) ? n : 0;
}
