using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CylWin;

/// <summary>
/// O lado "sistema" dos botões do Claude na barra:
///   - app Claude (Microsoft Store): traz a janela para a frente se já estiver aberto, senão abre;
///   - Claude Code (claude.exe): pastas (base, favoritas e recentes), abrir uma sessão no
///     Windows Terminal (ou PowerShell) com as opções escolhidas, e listar as sessões abertas
///     com a pasta de cada uma e a janela do terminal, para trazer para a frente.
/// </summary>
internal static class ClaudeCode
{
    private const string Aumid = "Claude_pzs8sxrjxfjjc!Claude";
    private const string PackageFamily = "Claude_pzs8sxrjxfjjc";

    // ---------------- app Claude ----------------

    private static bool IsDesktopPath(string? path) =>
        path is not null && path.Contains("\\WindowsApps\\Claude_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Caminho do Claude.exe do app (pelo processo aberto ou pelo pacote instalado).</summary>
    public static string? DesktopExe()
    {
        foreach (var p in Process.GetProcessesByName("claude"))
        {
            using (p)
            {
                var path = Native.ProcessPath((uint)p.Id);
                if (IsDesktopPath(path)) return path;
            }
        }
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var pkg = pm.FindPackagesForUser(string.Empty, PackageFamily).FirstOrDefault();
            if (pkg is not null)
            {
                string exe = Path.Combine(pkg.InstalledLocation.Path, "app", "claude.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Já aberto: traz a janela principal para a frente (restaura se minimizada). Senão abre.</summary>
    public static void FocusOrOpenApp()
    {
        IntPtr main = IntPtr.Zero;
        foreach (var p in Process.GetProcessesByName("claude"))
        {
            using (p)
            {
                if (main != IntPtr.Zero) continue;
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && IsDesktopPath(Native.ProcessPath((uint)p.Id))) main = p.MainWindowHandle;
                }
                catch { }
            }
        }
        if (main != IntPtr.Zero) { FocusWindow(main); return; }

        // fechado (ou só na bandeja): abrir pelo id do app mostra a janela
        try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + Aumid) { UseShellExecute = true }); }
        catch { }
    }

    // ---------------- Cyl Code Hub ----------------

    /// <summary>O Cyl Code Hub (vários Claude Code numa janela, com orquestrador), se estiver compilado.</summary>
    public static string? HubExe()
    {
        string p = Path.Combine(Config.ClaudeCodeRoot, "Cyl-Code-Hub", "publish", "CylCodeHub.exe");
        if (File.Exists(p)) return p;
        p = @"D:\Projetos\Cyl-Code-Hub\publish\CylCodeHub.exe";
        return File.Exists(p) ? p : null;
    }

    /// <summary>Abre o Hub (ou traz para a frente, se já estiver aberto), já no projeto da pasta.</summary>
    public static bool OpenHub(string? folder)
    {
        if (HubExe() is not { } exe) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            if (folder is not null) { psi.ArgumentList.Add("--pasta"); psi.ArgumentList.Add(folder); Remember(folder); }
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    // ---------------- Claude Code ----------------

    /// <summary>Caminho do claude.exe do Claude Code (instalação nativa em ~\.local\bin, ou no PATH).</summary>
    public static string? Exe()
    {
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try
            {
                foreach (var name in new[] { "claude.exe", "claude.cmd" })
                {
                    string p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
        }
        return null;
    }

    public static string? WindowsTerminal()
    {
        string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        return File.Exists(wt) ? wt : null;
    }

    /// <summary>As subpastas da pasta base (D:\Projetos), da usada/mexida mais recentemente para a mais antiga.</summary>
    public static List<string> RootFolders()
    {
        try
        {
            var root = new DirectoryInfo(Config.ClaudeCodeRoot);
            if (!root.Exists) return new();
            return root.GetDirectories()
                .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !d.Name.StartsWith('.'))
                .OrderByDescending(d => d.LastWriteTime)
                .Select(d => d.FullName)
                .ToList();
        }
        catch { return new(); }
    }

    private static readonly Regex CwdRx = new("\"cwd\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);

    /// <summary>Recentes: as abertas pelo painel; se forem poucas, completa com as do histórico do Claude Code.</summary>
    public static List<string> RecentFolders(int max = 5)
    {
        var list = new List<string>();
        void Add(string? f)
        {
            if (string.IsNullOrWhiteSpace(f) || list.Count >= max) return;
            f = Normalize(f);
            if (list.Any(x => Same(x, f))) return;
            if (Directory.Exists(f)) list.Add(f);
        }
        foreach (var f in Config.ClaudeFolders) Add(f);
        if (list.Count < max)
        {
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
                if (Directory.Exists(root))
                    foreach (var dir in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.LastWriteTime).Take(12))
                        Add(CwdOf(dir));
            }
            catch { }
        }
        return list;
    }

    private static string? CwdOf(DirectoryInfo dir)
    {
        try
        {
            var file = dir.GetFiles("*.jsonl").OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
            if (file is null) return null;
            using var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            for (int i = 0; i < 40 && reader.ReadLine() is { } line; i++)
            {
                var m = CwdRx.Match(line);
                if (m.Success) return Regex.Unescape(m.Groups[1].Value);
            }
        }
        catch { }
        return null;
    }

    public static string Normalize(string f)
    {
        f = f.TrimEnd('\\');
        return f.Length == 2 && f[1] == ':' ? f + "\\" : f;
    }

    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    public static string Name(string folder)
    {
        string n = Path.GetFileName(Normalize(folder).TrimEnd('\\'));
        return n.Length == 0 ? folder : n;
    }

    public static void Remember(string folder)
    {
        var list = Config.ClaudeFolders;
        list.RemoveAll(f => Same(f, folder));
        list.Insert(0, Normalize(folder));
        Config.ClaudeFolders = list.Take(10).ToList();
    }

    public static bool IsFavorite(string folder) => Config.ClaudeFavorites.Any(f => Same(f, folder));

    public static void ToggleFavorite(string folder)
    {
        var list = Config.ClaudeFavorites;
        if (list.RemoveAll(f => Same(f, folder)) == 0) list.Add(Normalize(folder));
        Config.ClaudeFavorites = list;
    }

    /// <summary>
    /// Abre o Claude Code na pasta. Com Windows Terminal: wt -d pasta --title "Claude · nome" powershell ...;
    /// sem ele, um PowerShell na pasta. O PowerShell continua aberto quando o Claude sai.
    /// </summary>
    public static bool Launch(string folder, string start, string model, string permission)
    {
        string? exe = Exe();
        folder = Normalize(folder);
        if (exe is null || !Directory.Exists(folder)) return false;

        var args = new List<string>();
        if (start == "continue") args.Add("--continue");
        else if (start == "resume") args.Add("--resume");
        if (model is "opus" or "sonnet" or "haiku") { args.Add("--model"); args.Add(model); }
        if (permission is "acceptEdits" or "plan") { args.Add("--permission-mode"); args.Add(permission); }

        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        string title = "Claude · " + Name(folder);
        string ps = $"& {Q(exe)} {string.Join(' ', args)}".TrimEnd();
        try
        {
            if (WindowsTerminal() is { } wt)
            {
                Process.Start(new ProcessStartInfo(wt)
                {
                    UseShellExecute = true,
                    Arguments = $"-d \"{folder.TrimEnd('\\')}{(folder.EndsWith(":\\") ? "\\" : "")}\" --title \"{title}\" powershell.exe -NoLogo -NoExit -Command \"{ps}\"",
                });
            }
            else
            {
                string cmd = $"$Host.UI.RawUI.WindowTitle = {Q(title)}; Set-Location -LiteralPath {Q(folder)}; {ps}";
                Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = true,
                    WorkingDirectory = folder,
                    Arguments = $"-NoLogo -NoExit -Command \"{cmd}\"",
                });
            }
            Remember(folder);
            return true;
        }
        catch { return false; }
    }

    // ---------------- sessões abertas ----------------

    public sealed record Session(int Pid, string Folder, IntPtr Window, string Title);

    /// <summary>
    /// Os Claude Code rodando num terminal: processos claude.exe que não são do app Claude, com a
    /// pasta (lida do próprio processo) e a janela do terminal (subindo pelos processos pais até
    /// achar o dono de uma janela: o PowerShell no console comum, ou o Windows Terminal).
    /// </summary>
    public static List<Session> Sessions()
    {
        var result = new List<Session>();
        var windows = TopWindows();
        foreach (var p in Process.GetProcessesByName("claude"))
        {
            using (p)
            {
                try
                {
                    string? path = Native.ProcessPath((uint)p.Id);
                    // o app Claude e as sessões que ele mesmo roda (aba Code) não são de terminal
                    if (path is null || IsDesktopPath(path) || path.Contains("\\Claude-Data\\", StringComparison.OrdinalIgnoreCase)) continue;

                    IntPtr win = IntPtr.Zero;
                    int pid = p.Id;
                    for (int i = 0; i < 8 && pid > 4; i++)
                    {
                        if (windows.TryGetValue(pid, out win)) break;
                        win = IntPtr.Zero;
                        pid = ParentOf(pid);
                    }
                    if (win == IntPtr.Zero) continue;
                    string folder = CurrentDirectory(p.Id) ?? "";
                    result.Add(new Session(p.Id, folder, win, WindowTitle(win)));
                }
                catch { }
            }
        }
        return result.OrderBy(s => s.Pid).ToList();
    }

    private static Dictionary<int, IntPtr> TopWindows()
    {
        var map = new Dictionary<int, IntPtr>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindow(h, 4 /*GW_OWNER*/) == IntPtr.Zero && GetWindowTextLength(h) > 0)
            {
                GetWindowThreadProcessId(h, out uint pid);
                map.TryAdd((int)pid, h);
            }
            return true;
        }, IntPtr.Zero);
        return map;
    }

    public static string WindowTitle(IntPtr h)
    {
        int len = GetWindowTextLength(h);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
    }

    private static int ParentOf(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, (uint)pid);
        if (h == IntPtr.Zero) return 0;
        try
        {
            var pbi = new PROCESS_BASIC_INFORMATION();
            return NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf(pbi), out _) == 0 ? (int)pbi.InheritedFromUniqueProcessId : 0;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>A pasta atual de outro processo (64 bits): PEB → ProcessParameters → CurrentDirectory.</summary>
    private static string? CurrentDirectory(int pid)
    {
        IntPtr h = OpenProcess(0x0400 /*QUERY_INFORMATION*/ | 0x0010 /*VM_READ*/, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var pbi = new PROCESS_BASIC_INFORMATION();
            if (NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf(pbi), out _) != 0) return null;
            var buf = new byte[16];
            if (!ReadProcessMemory(h, pbi.PebBaseAddress + 0x20, buf, (IntPtr)8, out _)) return null;
            IntPtr parameters = (IntPtr)BitConverter.ToInt64(buf, 0);
            // RTL_USER_PROCESS_PARAMETERS.CurrentDirectory.DosPath (UNICODE_STRING) fica em +0x38
            if (!ReadProcessMemory(h, parameters + 0x38, buf, (IntPtr)16, out _)) return null;
            int length = BitConverter.ToUInt16(buf, 0);
            IntPtr text = (IntPtr)BitConverter.ToInt64(buf, 8);
            if (length <= 0 || length > 2048) return null;
            var chars = new byte[length];
            if (!ReadProcessMemory(h, text, chars, (IntPtr)length, out _)) return null;
            return Normalize(Encoding.Unicode.GetString(chars));
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    // ---------------- trazer janela para a frente ----------------

    /// <summary>
    /// Traz a janela para a frente (restaura se minimizada). A barra não é a janela da frente e o
    /// Windows só deixa a da frente passar o foco: liga a fila de entrada à dela por um instante.
    /// </summary>
    public static void FocusWindow(IntPtr h)
    {
        try
        {
            if (h == IntPtr.Zero) return;
            if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            GetWindowThreadProcessId(h, out uint pid);
            AllowSetForegroundWindow((int)pid);
            SetForegroundWindow(h);
            BringWindowToTop(h);
            if (attached) AttachThreadInput(me, fgThread, false);
        }
        catch { }
    }

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte[] buffer, IntPtr size, out IntPtr read);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int size, out int len);
}
