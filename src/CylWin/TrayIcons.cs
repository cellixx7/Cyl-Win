using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

namespace CylWin;

/// <summary>Um ícone da bandeja do Windows (Discord, Steam, OneDrive…).</summary>
public sealed record TrayIcon(string Key, string Tip, string ExeName, IntPtr Owner, uint Id, uint CallbackMessage, IntPtr HIcon);

/// <summary>
/// Lê os ícones da área de notificação do Explorer (os visíveis e os da setinha "mostrar ícones
/// ocultos") e repassa cliques para os apps donos, do mesmo jeito que a bandeja faz.
///
/// No Windows 10 cada ícone é um botão de uma barra de ferramentas (ToolbarWindow32) do Explorer.
/// O dado de cada botão (TRAYDATA) fica na memória do Explorer, então é lido com
/// ReadProcessMemory: janela dona, ID, mensagem de retorno e o ícone (HICON, que vale em
/// qualquer processo da sessão). Só leitura: nada é alterado no Explorer.
/// </summary>
public static class TrayIcons
{
    private const uint TB_GETBUTTON = 0x0417, TB_BUTTONCOUNT = 0x0418, TB_GETBUTTONTEXTW = 0x044B;
    private const byte TBSTATE_HIDDEN = 0x08;
    private const uint PROCESS_VM_OPERATION = 0x0008, PROCESS_VM_READ = 0x0010, PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint MEM_COMMIT = 0x1000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

    private const uint WM_CONTEXTMENU = 0x007B, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203,
                       WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, NIN_SELECT = 0x0400;

    private static readonly Dictionary<IntPtr, ImageSource?> IconCache = new();

    /// <summary>Todos os ícones da bandeja, na ordem: visíveis e depois os ocultos.</summary>
    public static List<TrayIcon> List()
    {
        var result = new List<TrayIcon>();
        foreach (var toolbar in Toolbars())
            try { ReadToolbar(toolbar, result); } catch { }

        // chave estável por app: nome do .exe (e o ID, se o mesmo app tiver mais de um ícone)
        var dup = result.GroupBy(i => i.ExeName).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return result.Select(i => dup.Contains(i.ExeName) ? i with { Key = $"{i.ExeName}#{i.Id}" } : i).ToList();
    }

    private static IEnumerable<IntPtr> Toolbars()
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        var notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        var pager = FindWindowEx(notify, IntPtr.Zero, "SysPager", null);
        var visible = FindWindowEx(pager, IntPtr.Zero, "ToolbarWindow32", null);
        if (visible == IntPtr.Zero && notify != IntPtr.Zero)
        {
            // algumas builds põem a barra em outro nível: procura qualquer ToolbarWindow32 dentro da área de notificação
            EnumChildWindows(notify, (h, _) =>
            {
                var cls = new StringBuilder(32);
                GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() == "ToolbarWindow32") { visible = h; return false; }
                return true;
            }, IntPtr.Zero);
        }
        if (visible != IntPtr.Zero) yield return visible;

        var overflow = FindWindow("NotifyIconOverflowWindow", null);
        var hidden = FindWindowEx(overflow, IntPtr.Zero, "ToolbarWindow32", null);
        if (hidden != IntPtr.Zero) yield return hidden;
    }

    private static void ReadToolbar(IntPtr toolbar, List<TrayIcon> into)
    {
        int count = (int)SendMessage(toolbar, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0) return;
        GetWindowThreadProcessId(toolbar, out uint explorerPid);
        IntPtr proc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, explorerPid);
        if (proc == IntPtr.Zero) return;
        const int bufSize = 1024;
        IntPtr remote = VirtualAllocEx(proc, IntPtr.Zero, (IntPtr)bufSize, MEM_COMMIT, PAGE_READWRITE);
        try
        {
            if (remote == IntPtr.Zero) return;
            var buf = new byte[bufSize];
            for (int i = 0; i < count; i++)
            {
                // TBBUTTON (64 bits): iBitmap(4) idCommand(4) fsState(1) fsStyle(1) reservado(6) dwData(8) iString(8)
                if (SendMessage(toolbar, TB_GETBUTTON, (IntPtr)i, remote) == IntPtr.Zero) continue;
                if (!ReadProcessMemory(proc, remote, buf, (IntPtr)32, out _)) continue;
                int idCommand = BitConverter.ToInt32(buf, 4);
                byte state = buf[8];
                long dwData = BitConverter.ToInt64(buf, 16);
                if ((state & TBSTATE_HIDDEN) != 0 || dwData == 0) continue;

                // TRAYDATA: hwnd(8) uID(4) uCallbackMessage(4) reservado(8) hIcon(8)
                if (!ReadProcessMemory(proc, (IntPtr)dwData, buf, (IntPtr)32, out _)) continue;
                var owner = (IntPtr)BitConverter.ToInt64(buf, 0);
                uint id = BitConverter.ToUInt32(buf, 8);
                uint callback = BitConverter.ToUInt32(buf, 12);
                var hIcon = (IntPtr)BitConverter.ToInt64(buf, 24);
                if (owner == IntPtr.Zero || !IsWindow(owner)) continue;

                // texto do botão = dica (tooltip) do ícone
                string tip = "";
                int len = (int)SendMessage(toolbar, TB_GETBUTTONTEXTW, (IntPtr)idCommand, remote);
                if (len > 0 && ReadProcessMemory(proc, remote, buf, (IntPtr)Math.Min(bufSize, (len + 1) * 2), out _))
                    tip = Encoding.Unicode.GetString(buf, 0, Math.Min(bufSize, len * 2)).TrimEnd('\0');

                GetWindowThreadProcessId(owner, out uint pid);
                string exe = Path.GetFileName(Native.ProcessPath(pid) ?? "").ToLowerInvariant();
                if (exe.Length == 0) exe = "pid" + pid;
                into.Add(new TrayIcon(exe, tip.Trim(), exe, owner, id, callback, hIcon));
            }
        }
        finally
        {
            if (remote != IntPtr.Zero) VirtualFreeEx(proc, remote, IntPtr.Zero, MEM_RELEASE);
            CloseHandle(proc);
        }
    }

    /// <summary>O ícone como imagem do WPF (guardada enquanto o app não trocar o ícone).</summary>
    public static ImageSource? Image(TrayIcon icon)
    {
        if (icon.HIcon == IntPtr.Zero) return null;
        if (IconCache.TryGetValue(icon.HIcon, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.HIcon, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(16, 16));
            b.Freeze();
            img = b;
        }
        catch { }
        if (IconCache.Count > 200) IconCache.Clear();
        IconCache[icon.HIcon] = img;
        return img;
    }

    // ---------------- cliques ----------------

    /// <summary>
    /// Repassa o clique para o app como a bandeja faria. Vai no formato clássico (wParam = ID,
    /// lParam = mensagem do mouse), que muitos apps comparam exatamente (Discord/Chromium, por
    /// exemplo); os apps no formato novo (NOTIFYICON_VERSION_4) leem a mensagem do mesmo lugar.
    /// Para estes vão também as mensagens extras da bandeja (NIN_SELECT, WM_CONTEXTMENU).
    /// </summary>
    public static void Click(TrayIcon icon, bool right, bool doubleClick = false)
    {
        GetWindowThreadProcessId(icon.Owner, out uint pid);
        AllowSetForegroundWindow(pid); // para o menu do app poder aparecer na frente
        void Post(uint mouseMsg) => PostMessage(icon.Owner, icon.CallbackMessage, (IntPtr)icon.Id, (IntPtr)mouseMsg);

        if (right)
        {
            Post(WM_RBUTTONDOWN);
            Post(WM_RBUTTONUP);
            Post(WM_CONTEXTMENU);
        }
        else if (doubleClick)
        {
            Post(WM_LBUTTONDBLCLK);
            Post(WM_LBUTTONUP);
        }
        else
        {
            Post(WM_LBUTTONDOWN);
            Post(WM_LBUTTONUP);
            Post(NIN_SELECT);
        }
    }

    // ---------------- Win32 ----------------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? cls, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder cls, int max);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint pid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll")]
    private static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, IntPtr size, uint type, uint protect);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, IntPtr size, uint type);

    [DllImport("kernel32.dll")]
    private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte[] buffer, IntPtr size, out IntPtr read);
}
