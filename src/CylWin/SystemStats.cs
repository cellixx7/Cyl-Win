using System.IO;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace CylWin;

/// <summary>
/// Lê o uso de CPU, GPU, RAM, disco e a temperatura da CPU.
/// CPU e RAM vêm direto do kernel do Windows; GPU e temperatura vêm do driver de vídeo
/// da AMD. Nada de WMI nem de contadores de desempenho, que pesam bem mais na memória.
/// É criado só na primeira vez que o modal do PC abre.
/// </summary>
public sealed class SystemStats : IDisposable
{
    private readonly AmdSensors _amd = new();
    private long _idle, _kernel, _user;

    public string CpuName { get; }
    public string GpuName { get; }
    public double TotalRamGb { get; }

    public SystemStats()
    {
        Native.GetSystemTimes(out _idle, out _kernel, out _user); // primeira amostra
        CpuName = ReadCpuName();
        GpuName = ReadGpuName(CpuName);
        TotalRamGb = ReadMemory().total;
    }

    /// <summary>Uso da CPU desde a última chamada, de 0 a 100.</summary>
    public double Cpu()
    {
        if (!Native.GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long dIdle = idle - _idle, dTotal = (kernel - _kernel) + (user - _user); // kernel já inclui o idle
        _idle = idle; _kernel = kernel; _user = user;
        return dTotal <= 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    /// <summary>Uso da GPU (atividade gráfica) pelo driver da AMD.</summary>
    public double Gpu() => _amd.GpuActivity() ?? 0;

    public (double used, double total) Ram()
    {
        var (total, avail) = ReadMemory();
        return (total - avail, total);
    }

    /// <summary>
    /// Temperatura da CPU pelo driver de vídeo da AMD (no 5600GT a CPU e a GPU são o
    /// mesmo chip). Sem o driver devolve null e o Cyl Win mostra "—". A zona térmica
    /// ACPI do Windows foi tirada: nesta placa ela só devolve um valor fixo falso.
    /// </summary>
    public double? Temperature() => _amd.CpuTemperature();

    public static TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Espaço usado e total do disco, em GB. Null se a unidade não existir.</summary>
    public static (double used, double total)? Disk(string drive)
    {
        try
        {
            var d = new DriveInfo(drive);
            if (!d.IsReady) return null;
            double total = d.TotalSize / 1_073_741_824d;
            return (total - d.AvailableFreeSpace / 1_073_741_824d, total);
        }
        catch { return null; }
    }

    public static bool IsWifi() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);

    public static bool IsOnline() => NetworkInterface.GetIsNetworkAvailable();

    // ---------- auxiliares ----------

    private static (double total, double avail) ReadMemory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (!Native.GlobalMemoryStatusEx(ref m)) return (0, 0);
        return (m.ullTotalPhys / 1_073_741_824d, m.ullAvailPhys / 1_073_741_824d);
    }

    private static string ReadCpuName()
    {
        var raw = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString", "CPU") as string ?? "CPU";
        // "AMD Ryzen 5 5600GT with Radeon Graphics" -> "Ryzen 5 5600GT"
        raw = raw.Replace("with Radeon Graphics", "").Replace("AMD ", "").Replace("(R)", "").Replace("(TM)", "");
        return string.Join(' ', raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Nome da placa de vídeo pelo registro (a classe "Display" dos drivers).</summary>
    private static string ReadGpuName(string cpuName)
    {
        const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(cls);
            foreach (var sub in key?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (sub.Length != 4 || !char.IsDigit(sub[0])) continue; // 0000, 0001...
                try
                {
                    using var k = key!.OpenSubKey(sub);
                    var name = (k?.GetValue("DriverDesc") as string ?? "").Replace("(TM)", "").Replace("AMD ", "").Trim();
                    if (name.Length == 0 || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) continue;
                    // O 5600G/5600GT aparece só como "Radeon Graphics"; a GPU dele é a Vega 7.
                    return name == "Radeon Graphics" && cpuName.Contains("5600G") ? "Radeon Vega 7" : name;
                }
                catch { /* subchave sem permissão */ }
            }
        }
        catch { }
        return "GPU";
    }

    public void Dispose() => _amd.Dispose();
}
