using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace CylWin;

/// <summary>
/// O lado do app na limpeza com administrador: grava o pedido, liga o processo elevado e espera o
/// resultado pelo arquivo (FileSystemWatcher; só enquanto a limpeza roda, sem consulta constante).
///   1. Tarefa Agendada "Cyl Win Limpeza" instalada (scripts\instalar-limpeza.ps1): schtasks /run, sem UAC;
///   2. senão (ou se ela não começar em 20 s): pede permissão uma vez (runas);
///   3. permissão negada: devolve null e quem chamou marca os itens como pulados.
/// </summary>
internal static class CleanupElevation
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    /// <summary>A tarefa de administrador está instalada? (Para o aviso no painel.)</summary>
    public static async Task<bool> TaskInstalledAsync() => await RunHiddenAsync("schtasks.exe", $"/query /tn \"{Cleanup.TaskName}\"") == 0;

    /// <summary>
    /// Limpa os itens com administrador. progress(atual, liberadoNoAtual, feitos) vem na thread de
    /// quem chamou se ela tiver contexto (a da interface). Devolve os resultados, ou null e o motivo.
    /// </summary>
    public static async Task<(List<CleanResult>? results, string? why)> RunAsync(IReadOnlyList<CleanItem> items,
        Action<string?, long, List<CleanResult>> progress)
    {
        string id;
        try { id = Cleanup.WriteRequest(items.Select(i => i.Id)); }
        catch { return (null, "não deu para preparar a limpeza"); }

        using var signal = new SemaphoreSlim(0);
        using var watcher = new FileSystemWatcher(Cleanup.Folder, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        void Poke(object? s, FileSystemEventArgs e) { try { signal.Release(); } catch { } }
        watcher.Created += Poke; watcher.Changed += Poke; watcher.Renamed += (s, e) => Poke(s, e);
        watcher.EnableRaisingEvents = true;

        bool started = false;
        Process? elevated = null;
        if (await TaskInstalledAsync() && await RunHiddenAsync("schtasks.exe", $"/run /tn \"{Cleanup.TaskName}\"") == 0)
        {
            var until = DateTime.UtcNow + StartTimeout;
            while (!started && DateTime.UtcNow < until)
            {
                await Task.WhenAny(signal.WaitAsync(), Task.Delay(1000));
                started = Cleanup.ReadFor(Cleanup.ProgressPath, id) is not null || Cleanup.ReadFor(Cleanup.ResultPath, id) is not null;
            }
        }
        if (!started)
        {
            try
            {
                elevated = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{Cleanup.ElevatedArg} \"{Cleanup.RequestPath}\"")
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch (Win32Exception) { return (null, "precisa de permissão de administrador"); }
            catch { return (null, "não deu para pedir permissão de administrador"); }
            if (elevated is null) return (null, "não deu para pedir permissão de administrador");
        }

        try
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (DateTime.UtcNow < deadline)
            {
                await Task.WhenAny(signal.WaitAsync(), Task.Delay(2000));
                if (Cleanup.ReadFor(Cleanup.ResultPath, id) is { } res)
                    return (Parse(res["resultados"]), null);
                if (Cleanup.ReadFor(Cleanup.ProgressPath, id) is { } prog)
                    progress(prog["atual"]?.GetValue<string>(), prog["liberado"]?.GetValue<long>() ?? 0, Parse(prog["feitos"]));
                if (elevated is { HasExited: true })
                {
                    // terminou sem resultado: dá uma última olhada (o arquivo pode ter chegado agora)
                    await Task.Delay(300);
                    return Cleanup.ReadFor(Cleanup.ResultPath, id) is { } last ? (Parse(last["resultados"]), null) : (null, "a limpeza do Windows parou no meio");
                }
            }
            return (null, "a limpeza do Windows demorou demais");
        }
        finally { elevated?.Dispose(); }
    }

    private static List<CleanResult> Parse(JsonNode? arr) =>
        (arr as JsonArray ?? new JsonArray()).Select(Cleanup.FromJson).Where(r => r is not null).Select(r => r!).ToList();

    private static async Task<int> RunHiddenAsync(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p is null) return -1;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            await Task.WhenAll(o, e);
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
