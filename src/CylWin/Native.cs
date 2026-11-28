using System.Runtime.InteropServices;

namespace CylWin;

/// <summary>Chamadas diretas ao Windows (Win32) usadas pelo Cyl Win.</summary>
internal static class Native
{
    // ---------- Vidro (blur atrás da janela) ----------
    private enum AccentState
    {
        Disabled = 0,
        EnableBlurBehind = 3,
        EnableAcrylicBlurBehind = 4,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    private const int WCA_ACCENT_POLICY = 19;

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    /// <summary>Liga o desfoque do Windows 10 atrás da janela (o "vidro").</summary>
    public static void EnableBlur(IntPtr hwnd)
    {
        var accent = new AccentPolicy { AccentState = AccentState.EnableBlurBehind };
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size,
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    // ---------- Estilo da janela ----------
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>Esconde a janela do Alt+Tab e impede que ela roube o foco.</summary>
    public static void MakeToolWindow(IntPtr hwnd)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    // ---------- Cantos arredondados ----------
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr hrgn, bool redraw);

    /// <summary>Recorta a janela com cantos arredondados (em pixels físicos).</summary>
    public static void RoundCorners(IntPtr hwnd, int width, int height, int radius)
    {
        IntPtr rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
        SetWindowRgn(hwnd, rgn, true); // o Windows passa a ser dono da região
    }

    // ---------- Mouse ----------
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT p);

    // ---------- Memória ----------
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    private static DateTime _lastTrim = DateTime.MinValue;

    /// <summary>
    /// Devolve ao Windows a memória que o Cyl Win não está usando agora (no máximo a cada 30 s).
    /// O que for preciso de novo volta sozinho da memória do sistema.
    /// </summary>
    public static void TrimMemory(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastTrim).TotalSeconds < 30) return;
        _lastTrim = DateTime.UtcNow;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    // ---------- Tela cheia ----------
    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder cls, int max);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    /// <summary>
    /// Tem um jogo/vídeo em tela cheia na frente? A janela da frente precisa cobrir o monitor
    /// inteiro e NÃO estar maximizada (com a barra do Windows escondida, uma janela maximizada
    /// também ocupa a tela toda, mas não é tela cheia: navegadores, jogos e players saem do
    /// "maximizado" ao entrar em tela cheia). Jogo em D3D exclusivo / modo apresentação, que o
    /// Windows informa, conta sempre. Ignora a área de trabalho, janelas escondidas (cloaked),
    /// o próprio Cyl Win e os programas em "fullscreenIgnore" no config.json.
    /// </summary>
    public static bool ForegroundIsFullscreen(IntPtr self)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == self) return false;
        var cls = new System.Text.StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (DwmGetWindowAttribute(fg, 14 /*DWMWA_CLOAKED*/, out int cloaked, 4) == 0 && cloaked != 0) return false;
        if (IsZoomed(fg)) return false;

        bool exclusive = SHQueryUserNotificationState(out int state) == 0 && state is 3 /*D3D*/ or 4 /*apresentação*/;
        if (!exclusive)
        {
            if (!GetWindowRect(fg, out var w)) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(fg, 2 /*MONITOR_DEFAULTTONEAREST*/), ref mi)) return false;
            var m = mi.rcMonitor;
            if (!(w.Left <= m.Left && w.Top <= m.Top && w.Right >= m.Right && w.Bottom >= m.Bottom)) return false;
        }
        return !Ignored(fg);
    }

    private static uint _ignoredPid;
    private static bool _ignoredAnswer;

    /// <summary>Programa da lista "fullscreenIgnore" (nome do .exe, sem extensão)? Guarda a última resposta.</summary>
    private static bool Ignored(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ignoredPid) return _ignoredAnswer;
        _ignoredPid = pid;
        _ignoredAnswer = false;
        try
        {
            var list = Config.FullscreenIgnore;
            if (list.Count > 0)
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                _ignoredAnswer = list.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return _ignoredAnswer;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    // ---------- CPU ----------
    [DllImport("kernel32.dll")]
    public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    // ---------- Processos e ícones ----------
    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder path, ref int size);

    /// <summary>Caminho do .exe de um processo (funciona até para a maioria dos processos de outros usuários).</summary>
    public static string? ProcessPath(uint pid)
    {
        IntPtr h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>Ícone pequeno de um .exe, já como imagem do WPF. Null se não der.</summary>
    public static System.Windows.Media.ImageSource? SmallIcon(string path)
    {
        var info = new SHFILEINFO();
        SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 /*SHGFI_ICON*/ | 0x1 /*SHGFI_SMALLICON*/);
        if (info.hIcon == IntPtr.Zero) return null;
        try
        {
            var img = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(info.hIcon,
                System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            img.Freeze();
            return img;
        }
        catch { return null; }
        finally { DestroyIcon(info.hIcon); }
    }
}
