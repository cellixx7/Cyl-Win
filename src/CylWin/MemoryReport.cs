using System.Diagnostics;
using System.IO;
using System.Text;

namespace CylWin;

/// <summary>
/// Um retrato da memória 1 min depois de abrir, em %APPDATA%\CylWin\memoria.txt (sobrescrito a
/// cada abertura). Separa o que é do .NET (heap do GC) do resto (WPF nativo, DirectX, janelas).
/// </summary>
internal static class MemoryReport
{
    public static void Write()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            var gc = GC.GetGCMemoryInfo();
            static string Mb(long b) => $"{b / 1048576.0:0.0} MB";
            var sb = new StringBuilder();
            sb.AppendLine($"Cyl Win {SelfUpdate.Version} · {DateTime.Now:dd/MM/yyyy HH:mm:ss} · aberto há {(DateTime.Now - p.StartTime).TotalSeconds:0} s");
            sb.AppendLine($"Working set:        {Mb(p.WorkingSet64)}");
            sb.AppendLine($"Private bytes:      {Mb(p.PrivateMemorySize64)}");
            sb.AppendLine($"Pico working set:   {Mb(p.PeakWorkingSet64)}");
            sb.AppendLine($"Heap do GC (.NET):  {Mb(gc.HeapSizeBytes)} (reservado e em uso: {Mb(gc.TotalCommittedBytes)})");
            sb.AppendLine($"Objetos vivos:      {Mb(GC.GetTotalMemory(false))}");
            sb.AppendLine($"Assemblies:         {AppDomain.CurrentDomain.GetAssemblies().Length}");
            sb.AppendLine($"Threads / handles:  {p.Threads.Count} / {p.HandleCount}");
            sb.AppendLine($"Clima ligado:       {Config.WeatherEnabled}");
            File.WriteAllText(Path.Combine(Config.Folder, "memoria.txt"), sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }
}
