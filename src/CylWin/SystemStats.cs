using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace CylWin;

/// <summary>
/// Lê o uso de CPU, GPU, RAM, disco e a temperatura da CPU.
/// Tudo vem de contadores e APIs do próprio Windows.
/// </summary>
public sealed class SystemStats : IDisposable
{
    private readonly PerformanceCounter? _cpu;
    private readonly Dictionary<string, PerformanceCounter> _gpu = new();
    private readonly AmdSensors _amd = new();
    private bool _acpiUnavailable;

    public string CpuName { get; }
    public string GpuName { get; }
    public double TotalRamGb { get; }

    public SystemStats()
    {
        // "% Processor Utility" é o mesmo número que o Gerenciador de Tarefas mostra.
        _cpu = TryCounter("Processor Information", "% Processor Utility", "_Total")
            ?? TryCounter("Processor", "% Processor Time", "_Total");
        _cpu?.NextValue();

        CpuName = ReadCpuName();
        GpuName = ReadGpuName(CpuName);
        TotalRamGb = ReadMemory().total;
    }

    public double Cpu() => Math.Clamp(Safe(() => _cpu?.NextValue() ?? 0), 0, 100);

    /// <summary>Soma do uso 3D de todos os processos, como no Gerenciador de Tarefas.</summary>
    public double Gpu()
    {
        try
        {
            var cat = new PerformanceCounterCategory("GPU Engine");
            var names = cat.GetInstanceNames().Where(n => n.EndsWith("engtype_3D")).ToHashSet();

            foreach (var gone in _gpu.Keys.Where(k => !names.Contains(k)).ToList())
            {
                _gpu[gone].Dispose();
                _gpu.Remove(gone);
            }

            double total = 0;
            foreach (var name in names)
            {
                if (!_gpu.TryGetValue(name, out var c))
                {
                    c = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                    c.NextValue(); // contador de taxa: a primeira leitura é sempre 0
                    _gpu[name] = c;
                    continue;
                }
                total += Safe(() => c.NextValue());
            }
            return Math.Clamp(total, 0, 100);
        }
        catch
        {
            return 0;
        }
    }

    public (double used, double total) Ram()
    {
        var (total, avail) = ReadMemory();
        return (total - avail, total);
    }

    /// <summary>
    /// Temperatura da CPU. Primeiro pelo driver de vídeo da AMD (no 5600GT a CPU e a
    /// GPU são o mesmo chip); se não der, pela zona térmica ACPI. Sem nenhuma das duas,
    /// devolve null e o Cyl Win mostra "—".
    /// </summary>
    public double? Temperature()
    {
        var amd = _amd.CpuTemperature();
        if (amd is not null) return amd;
        if (_acpiUnavailable) return null;
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (ManagementObject o in s.Get())
            {
                double kelvin10 = Convert.ToDouble(o["CurrentTemperature"]);
                double c = kelvin10 / 10.0 - 273.15;
                // Muitas placas devolvem um valor fixo falso (ex.: 16,9 °C); abaixo de 20 é descartado.
                if (c > 20 && c < 120) return c;
            }
        }
        catch { }
        _acpiUnavailable = true;
        return null;
    }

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

    private static PerformanceCounter? TryCounter(string cat, string counter, string instance)
    {
        try { return new PerformanceCounter(cat, counter, instance, true); }
        catch { return null; }
    }

    private static double Safe(Func<double> f)
    {
        try { return f(); } catch { return 0; }
    }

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

    private static string ReadGpuName(string cpuName)
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (ManagementObject o in s.Get())
            {
                var name = (o["Name"] as string ?? "").Replace("(TM)", "").Replace("AMD ", "").Trim();
                if (name.Length == 0) continue;
                // O 5600G/5600GT aparece só como "Radeon Graphics"; a GPU dele é a Vega 7.
                return name == "Radeon Graphics" && cpuName.Contains("5600G") ? "Radeon Vega 7" : name;
            }
        }
        catch { }
        return "GPU";
    }

    public void Dispose()
    {
        _cpu?.Dispose();
        _amd.Dispose();
        foreach (var c in _gpu.Values) c.Dispose();
        _gpu.Clear();
    }
}
