using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CylWin;

/// <summary>
/// O que a dock precisa do Windows: as janelas que apareceriam na barra de tarefas (com o .exe e o
/// AppUserModelID de cada uma), os atalhos fixados, os ícones em 32 px e as ações (trazer para a
/// frente, minimizar, fechar, abrir de novo).
/// </summary>
internal static class AppWindows
{
    public sealed record Win(IntPtr Handle, string Title, string? Exe, string? Aumid, bool Minimized);

    /// <summary>Um fixado: o que abrir (lnk/exe/aumid) e como reconhecer as janelas dele.</summary>
    public sealed record Pin(string Spec, string Name, string? Exe, string? Aumid)
    {
        public bool Matches(Win w)
        {
            // os dois têm ID de app: vale o ID (o Chrome, por exemplo, tem um por perfil)
            if (Aumid is not null && w.Aumid is not null) return string.Equals(Aumid, w.Aumid, StringComparison.OrdinalIgnoreCase);
            // senão, o mesmo .exe
            return Exe is not null && w.Exe is not null && string.Equals(Exe, w.Exe, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static readonly int SelfPid = Environment.ProcessId;

    // ---------------- janelas ----------------

    /// <summary>As janelas "de barra de tarefas", na ordem do Windows (a da frente primeiro).</summary>
    public static List<Win> List()
    {
        var list = new List<Win>();
        EnumWindows((h, _) =>
        {
            try { if (IsTaskbarWindow(h) && Describe(h) is { } w) list.Add(w); } catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static bool IsTaskbarWindow(IntPtr h)
    {
        if (!IsWindowVisible(h)) return false;
        long ex = GetWindowLongPtr(h, -20).ToInt64();
        bool appWindow = (ex & 0x00040000 /*WS_EX_APPWINDOW*/) != 0;
        if (!appWindow)
        {
            if (GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return false;
            if ((ex & 0x00000080 /*WS_EX_TOOLWINDOW*/) != 0) return false;
            if ((ex & 0x08000000 /*WS_EX_NOACTIVATE*/) != 0) return false;
        }
        if (GetWindowTextLength(h) == 0) return false;
        if (DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out int cloaked, 4) == 0 && cloaked != 0) return false;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == SelfPid) return false;
        var cls = ClassName(h);
        return cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW");
    }

    private static Win? Describe(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        string? exe = Native.ProcessPath(pid);
        string? aumid = WindowAumid(h);

        // apps da Store moram dentro do ApplicationFrameHost: o app de verdade é a janela filha
        if (exe is not null && exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            uint real = 0;
            EnumChildWindows(h, (c, _) =>
            {
                GetWindowThreadProcessId(c, out uint cp);
                if (cp != pid) { real = cp; return false; }
                return true;
            }, IntPtr.Zero);
            if (real != 0)
            {
                exe = Native.ProcessPath(real) ?? exe;
                aumid ??= PackageAumid(real);
            }
            if (aumid is null) return null; // janela de app da Store ainda carregando/suspenso
        }
        else aumid ??= PackageAumid(pid);

        return new Win(h, WindowText(h), exe, aumid, IsIconic(h));
    }

    public static string WindowText(IntPtr h)
    {
        int len = GetWindowTextLength(h);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(128);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static IntPtr Foreground() => GetForegroundWindow();

    // ---------------- AppUserModelID ----------------

    private static readonly Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static PROPERTYKEY PKEY_AppUserModel_ID = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    private static string? WindowAumid(IntPtr h)
    {
        try
        {
            if (SHGetPropertyStoreForWindow(h, IID_IPropertyStore, out var store) != 0 || store is null) return null;
            try { return ReadString(store, PKEY_AppUserModel_ID); }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { return null; }
    }

    private static string? PackageAumid(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            int len = 256;
            var sb = new StringBuilder(len);
            return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : null;
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    private static string? ReadString(IPropertyStore store, PROPERTYKEY key)
    {
        var pv = new PROPVARIANT();
        if (store.GetValue(ref key, out pv) != 0) return null;
        try
        {
            if (pv.vt == 31 /*VT_LPWSTR*/ && pv.p != IntPtr.Zero)
            {
                var s = Marshal.PtrToStringUni(pv.p);
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }
            return null;
        }
        finally { PropVariantClear(ref pv); }
    }

    // ---------------- fixados ----------------

    /// <summary>Os fixados da barra do Windows (para a primeira vez da dock).</summary>
    public static List<string> WindowsPinned()
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
            if (!Directory.Exists(dir)) return new();
            // a ordem da barra fica no registro (Taskband\Favorites, binário); por nome é o mais estável aqui
            return Directory.GetFiles(dir, "*.lnk").OrderBy(f => File.GetCreationTime(f)).ToList();
        }
        catch { return new(); }
    }

    /// <summary>Monta o fixado: nome, .exe de destino e AppUserModelID (do .lnk, se tiver).</summary>
    public static Pin ResolvePin(string spec)
    {
        if (spec.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
        {
            string id = spec[6..];
            return new Pin(spec, DisplayName("shell:AppsFolder\\" + id) ?? id, null, id);
        }
        if (spec.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string name = Path.GetFileNameWithoutExtension(spec);
            string? target = null, aumid = null;
            try
            {
                var link = (IShellLinkW)new ShellLink();
                try
                {
                    ((IPersistFile)link).Load(spec, 0);
                    var sb = new StringBuilder(1024);
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    target = sb.Length > 0 ? sb.ToString() : null;
                    if (link is IPropertyStore store) aumid = ReadString(store, PKEY_AppUserModel_ID);
                }
                finally { Marshal.ReleaseComObject(link); }
            }
            catch { }
            // atalhos como o do Explorador de Arquivos apontam para pasta especial, não para um .exe
            if (target is not null && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) target = null;
            if (aumid is null && name is "File Explorer" or "Explorador de Arquivos") aumid = "Microsoft.Windows.Explorer";
            return new Pin(spec, name, target, aumid);
        }
        return new Pin(spec, FileVersionInfo.GetVersionInfo(spec).FileDescription is { Length: > 0 } d ? d : Path.GetFileNameWithoutExtension(spec), spec, null);
    }

    /// <summary>O que gravar para fixar um app que está aberto.</summary>
    public static string? SpecFor(Win w)
    {
        if (w.Exe is not null && !w.Exe.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase)
            && !w.Exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
            && !w.Exe.EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase))
            return w.Exe;
        return w.Aumid is not null ? "aumid:" + w.Aumid : w.Exe;
    }

    public static string NameFor(Win w)
    {
        try
        {
            if (w.Aumid is not null && DisplayName("shell:AppsFolder\\" + w.Aumid) is { } n) return n;
            if (w.Exe is not null && FileVersionInfo.GetVersionInfo(w.Exe).FileDescription is { Length: > 0 } d) return d;
        }
        catch { }
        return w.Exe is not null ? Path.GetFileNameWithoutExtension(w.Exe) : w.Title;
    }

    private static string? DisplayName(string parsing)
    {
        try
        {
            if (SHCreateItemFromParsingName(parsing, IntPtr.Zero, typeof(IShellItem).GUID, out var obj) != 0) return null;
            var item = (IShellItem)obj;
            try
            {
                item.GetDisplayName(0 /*SIGDN_NORMALDISPLAY*/, out IntPtr p);
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch { return null; }
    }

    // ---------------- abrir ----------------

    /// <summary>Abre (ou abre outra janela de) um fixado ou de um app aberto.</summary>
    public static void Launch(string spec)
    {
        try
        {
            if (spec.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + spec[6..]) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(spec) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(spec) ?? "" });
        }
        catch { }
    }

    // ---------------- janelas: frente, minimizar, fechar ----------------

    public static void Activate(IntPtr h) => ClaudeCode.FocusWindow(h);

    public static void Minimize(IntPtr h) => ShowWindow(h, 6 /*SW_MINIMIZE*/);

    public static void Close(IntPtr h) => PostMessage(h, 0x0112 /*WM_SYSCOMMAND*/, (IntPtr)0xF060 /*SC_CLOSE*/, IntPtr.Zero);

    // ---------------- ícones ----------------

    private static readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ícone de 32 px de um .lnk, .exe ou "aumid:ID" (guardado na memória; até 80 ícones).</summary>
    public static ImageSource? Icon(string spec)
    {
        if (_icons.TryGetValue(spec, out var cached)) return cached;
        string parsing = spec.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase) ? "shell:AppsFolder\\" + spec[6..] : spec;
        // em alta (64 px) e sem a borda transparente: todos ficam com o mesmo peso visual na dock
        var img = Trim(ShellImage(parsing, 64));
        if (_icons.Count >= 80) _icons.Clear();
        _icons[spec] = img;
        return img;
    }

    private static ImageSource? ShellImage(string parsing, int size)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            if (SHCreateItemFromParsingName(parsing, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var obj) != 0) return null;
            factory = (IShellItemImageFactory)obj;
            if (factory.GetImage(new SIZE { cx = size, cy = size }, 0x1 /*BIGGERSIZEOK*/ | 0x4 /*ICONONLY*/, out hbmp) != 0) return null;
            return FromHBitmap(hbmp);
        }
        catch { return null; }
        finally
        {
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>
    /// Corta a margem transparente do ícone e devolve um quadrado (o desenho centralizado), para
    /// que um ícone pequeno no meio de uma tela grande não pareça menor que os outros.
    /// </summary>
    private static ImageSource? Trim(ImageSource? img)
    {
        if (img is not BitmapSource src || src.PixelWidth < 8) return img;
        try
        {
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            var bgra = src.Format == PixelFormats.Pbgra32 || src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            bgra.CopyPixels(px, w * 4, 0);
            int l = w, t = h, r = -1, b = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[(y * w + x) * 4 + 3] > 10) { if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; if (y > b) b = y; }
            if (r < l || b < t) return img;
            int cw = r - l + 1, ch = b - t + 1, side = Math.Max(cw, ch);
            if (side >= w - 2 && side >= h - 2) return img; // já ocupa tudo
            // quadrado centrado no desenho, sem sair da imagem
            int sx = Math.Clamp(l - (side - cw) / 2, 0, Math.Max(0, w - side)), sy = Math.Clamp(t - (side - ch) / 2, 0, Math.Max(0, h - side));
            side = Math.Min(side, Math.Min(w - sx, h - sy));
            var crop = new CroppedBitmap(bgra, new System.Windows.Int32Rect(sx, sy, side, side));
            crop.Freeze();
            return crop;
        }
        catch { return img; }
    }

    /// <summary>HBITMAP com alfa (32 bits, pré-multiplicado) → imagem do WPF sem perder a transparência.</summary>
    private static BitmapSource? FromHBitmap(IntPtr hbmp)
    {
        if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        var bmi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var pixels = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, hbmp, 0, (uint)h, pixels, ref bmi, 0) == 0) return null;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        src.Freeze();
        return src;
    }

    // ---------------- Win32 / COM ----------------

    private delegate bool EnumProc(IntPtr h, IntPtr l);

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint i, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr fd, uint flags);
        // (os outros métodos não são usados, e por isso não estão declarados: GetPath é o primeiro da tabela)
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }

    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IPropertyStore? store);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
