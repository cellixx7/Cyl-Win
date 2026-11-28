using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;

namespace CylCodeHub;

/// <summary>
/// Uma cópia só: se o Hub já estiver aberto, a nova repassa a pasta (--pasta "D:\...") para ele
/// pelo servidor local e fecha.
/// </summary>
public partial class App : Application
{
    private Mutex? _single;
    public static (string folder, string output)? TestArgs;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string? folder = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--autoteste" && i + 2 < e.Args.Length) { TestArgs = (e.Args[i + 1], e.Args[i + 2]); i += 2; }
            else if (e.Args[i] is "--pasta" or "--folder" && i + 1 < e.Args.Length) folder = e.Args[++i];
            else if (Directory.Exists(e.Args[i])) folder = e.Args[i];
        }

        // janela sem console: os Claudes não podem herdar entrada/saída de quem abriu o Hub,
        // senão eles ficam fora do pseudoconsole (rodam como se não houvesse terminal)
        SetStdHandle(-10, IntPtr.Zero); SetStdHandle(-11, IntPtr.Zero); SetStdHandle(-12, IntPtr.Zero);
        // se o Hub foi aberto de dentro de um Claude Code, não passa as marcas dele adiante
        foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
            if (v.Key is string k && (k.StartsWith("CLAUDE_CODE", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CLAUDE_AGENT_SDK", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CLAUDE_PREVIEW", StringComparison.OrdinalIgnoreCase) || k is "CLAUDECODE" or "CLAUDE_PID" or "CLAUDE_EFFORT"))
                Environment.SetEnvironmentVariable(k, null);

        // o controle do terminal manda o aviso de foco (ESC[I / ESC[O) para o processo mesmo quando o
        // Claude já fechou; a biblioteca lança "There is no writer attached" e derrubava o Hub inteiro
        // os outros erros na tela também não derrubam o Hub (fechar mataria todos os Claudes abertos):
        // ficam registrados em run\erros.log com a pilha. Só os que não têm conserto deixam cair.
        DispatcherUnhandledException += (_, ev) =>
        {
            bool terminal = ev.Exception is InvalidOperationException ex && ex.Source == "EasyWindowsTerminalControl" ||
                            ev.Exception.StackTrace?.Contains("EasyWindowsTerminalControl.TermPTY") == true;
            bool fatal = ev.Exception is OutOfMemoryException or StackOverflowException or AccessViolationException;
            LogError(terminal ? "ignorado (terminal)" : fatal ? "fatal (tela)" : "tela", ev.Exception, brief: terminal);
            if (!fatal) ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => LogError("fatal (thread)", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { LogError("tarefa", ev.Exception); ev.SetObserved(); };

        if (TestArgs is not null) Config.UseDir(Path.Combine(Path.GetTempPath(), "CylCodeHub-autoteste"));
        _single = new Mutex(true, "CylCodeHub.Unico", out bool first);
        Config.Load();
        if (!first && TestArgs is null) // o autoteste roda à parte, mesmo com o Hub aberto
        {
            ForwardToRunning(folder);
            Shutdown();
            return;
        }

        var w = new MainWindow(folder);
        MainWindow = w;
        w.Show();
    }

    private static void ForwardToRunning(string? folder)
    {
        try
        {
            var hub = JsonNode.Parse(File.ReadAllText(Path.Combine(Config.RunDir, "hub.json")));
            string url = $"http://127.0.0.1:{hub!["port"]}/{hub["token"]}/open";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            http.PostAsync(url, new StringContent(folder ?? "", Encoding.UTF8)).Wait(3000);
        }
        catch { }
    }

    /// <summary>Grava um erro em run\erros.log (o "brief" é só a mensagem, para os do terminal, que são muitos).</summary>
    public static void LogError(string kind, Exception? ex, bool brief = false)
    {
        try
        {
            Directory.CreateDirectory(Config.RunDir);
            string file = Path.Combine(Config.RunDir, "erros.log");
            if (File.Exists(file) && new FileInfo(file).Length > 2 * 1024 * 1024) File.Move(file, file + ".antigo", true);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{kind}] {(brief ? ex?.Message : ex?.ToString())}\n");
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool SetStdHandle(int which, IntPtr h);

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
