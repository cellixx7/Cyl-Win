using System.Runtime.InteropServices;

namespace CylWin;

/// <summary>
/// Lê os sensores pela ADL, a biblioteca que vem junto com o driver de vídeo da AMD
/// (atiadlxx.dll). No Ryzen 5600GT a CPU e a GPU estão no mesmo chip, então o driver
/// de vídeo enxerga a temperatura da CPU. Não precisa de administrador nem de driver extra.
/// </summary>
public sealed class AmdSensors : IDisposable
{
    // Índices de ADL_PMLOG_SENSORS (adl_defines.h).
    private const int TempEdge = 8;
    private const int TempSoc = 29;
    private const int TempCpu = 32;
    private const int ActivityGfx = 19;
    private const int MaxSensors = 256;

    private delegate IntPtr MallocCallback(int size);
    private static readonly MallocCallback Malloc = size => Marshal.AllocHGlobal(size);

    private IntPtr _ctx;
    private int _adapter = -1;
    private readonly int[] _buf = new int[1 + MaxSensors * 2];

    public AmdSensors()
    {
        try
        {
            if (ADL2_Main_Control_Create(Malloc, 1, out _ctx) != 0) { _ctx = IntPtr.Zero; return; }
            if (ADL2_Adapter_NumberOfAdapters_Get(_ctx, out int n) != 0) return;

            // Várias entradas costumam ser o mesmo chip; fica com a primeira que tem temperatura.
            for (int i = 0; i < n && _adapter < 0; i++)
                if (Query(i) && (Supported(TempCpu) || Supported(TempSoc) || Supported(TempEdge)))
                    _adapter = i;
        }
        catch
        {
            // Sem driver AMD (DllNotFoundException) ou versão antiga: fica sem temperatura.
            _ctx = IntPtr.Zero;
        }
    }

    public bool Available => _ctx != IntPtr.Zero && _adapter >= 0;

    /// <summary>Temperatura da CPU em °C, ou null se o driver não entregar.</summary>
    public double? CpuTemperature()
    {
        if (!Available) return null;
        try
        {
            if (!Query(_adapter)) return null;
            foreach (int s in new[] { TempCpu, TempSoc, TempEdge })
                if (Supported(s) && Value(s) is > 0 and < 125) return Value(s);
        }
        catch { }
        return null;
    }

    /// <summary>Atividade gráfica da GPU (0 a 100), ou null se o driver não entregar.</summary>
    public double? GpuActivity()
    {
        if (!Available) return null;
        try
        {
            if (!Query(_adapter) || !Supported(ActivityGfx)) return null;
            return Math.Clamp(Value(ActivityGfx), 0, 100);
        }
        catch { return null; }
    }

    private bool Query(int adapter)
    {
        Array.Clear(_buf);
        _buf[0] = _buf.Length * sizeof(int);
        return ADL2_New_QueryPMLogData_Get(_ctx, adapter, _buf) == 0;
    }

    private bool Supported(int sensor) => _buf[1 + sensor * 2] != 0;
    private int Value(int sensor) => _buf[2 + sensor * 2];

    public void Dispose()
    {
        if (_ctx == IntPtr.Zero) return;
        try { ADL2_Main_Control_Destroy(_ctx); } catch { }
        _ctx = IntPtr.Zero;
    }

    [DllImport("atiadlxx.dll")]
    private static extern int ADL2_Main_Control_Create(MallocCallback callback, int enumConnectedAdapters, out IntPtr context);

    [DllImport("atiadlxx.dll")]
    private static extern int ADL2_Main_Control_Destroy(IntPtr context);

    [DllImport("atiadlxx.dll")]
    private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);

    // ADLPMLogDataOutput: int size + 256 x { int supported; int value; }
    [DllImport("atiadlxx.dll")]
    private static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapterIndex, [In, Out] int[] data);
}
