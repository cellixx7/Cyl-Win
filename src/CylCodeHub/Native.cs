using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CylCodeHub;

/// <summary>Chamadas diretas ao Windows usadas pelo Hub.</summary>
internal static class Native
{
    // ---------- Vidro (desfoque do Windows 10 atrás da janela) ----------
    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    public static void EnableBlur(IntPtr hwnd)
    {
        var accent = new AccentPolicy { AccentState = 3 /*blur behind*/ };
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    // ---------- Memória ----------
    private static DateTime _lastTrim;

    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    /// <summary>
    /// Recolhe o lixo (sem compactar, que congela a tela) e, com trimWorkingSet, devolve ao Windows as
    /// páginas que o Hub não está usando. Isso só com a janela minimizada (ou no início): com ela na
    /// frente, as páginas voltam por falta de página e a tela engasga.
    /// </summary>
    public static void TrimMemory(bool force = false, bool trimWorkingSet = false)
    {
        if (!force && (DateTime.UtcNow - _lastTrim).TotalSeconds < 30) return;
        _lastTrim = DateTime.UtcNow;
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
        if (!trimWorkingSet) return;
        using var me = Process.GetCurrentProcess();
        SetProcessWorkingSetSize(me.Handle, -1, -1);
    }

    // ---------- Trazer janela para a frente ----------
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);

    public static void Activate(IntPtr h)
    {
        if (h == IntPtr.Zero) return;
        if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
        SetForegroundWindow(h);
    }
}
