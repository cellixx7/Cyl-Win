using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CylWin;

/// <summary>
/// Esconde a barra de tarefas do Windows enquanto o Cyl Win roda (a dock de baixo toma o lugar)
/// e devolve tudo ao sair: a barra volta a aparecer e a área de trabalho volta a descontar a barra.
///   - "hideWindowsTaskbar": false no config.json desliga.
///   - Se o Explorer reiniciar ou a barra reaparecer, esconde de novo.
///   - Um vigia mínimo (cmd escondido) devolve a barra se o Cyl Win morrer sem conseguir devolver
///     (finalizado no Gerenciador de Tarefas, por exemplo). Emergência: scripts\restaurar-barra-windows.ps1.
/// </summary>
internal static class TaskbarHider
{
    private static bool _active;
    private static Process? _watch;

    public static bool Active => _active;

    /// <summary>Pixels reservados embaixo (dock fixada): as janelas maximizadas param acima dela.</summary>
    public static int BottomReserve { get; set; }

    /// <summary>
    /// Conferência periódica (1 s): a barra voltou? esconde de novo — menos com o Iniciar ou a pesquisa
    /// abertos (a tecla Win), para não atrapalhar o menu.
    /// </summary>
    public static void Check()
    {
        if (!_active) return;
        bool visible = false;
        foreach (var h in Bars()) visible |= IsWindowVisible(h);
        if (visible && StartOpen()) return;
        EnsureHidden();
    }

    private static readonly string[] StartHosts = { "StartMenuExperienceHost", "ShellExperienceHost", "SearchApp", "SearchUI", "SearchHost" };

    private static bool StartOpen()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid == 0) return false;
            using var p = Process.GetProcessById((int)pid);
            return StartHosts.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static void Hide()
    {
        if (!Config.HideWindowsTaskbar) return;
        if (!_active)
        {
            _active = true;
            StartWatch();
        }
        EnsureHidden();
    }

    /// <summary>Confere e esconde de novo se a barra apareceu (Explorer reiniciou, tecla Win, etc.).</summary>
    public static void EnsureHidden()
    {
        if (!_active) return;
        foreach (var h in Bars())
            if (IsWindowVisible(h)) ShowWindow(h, 0 /*SW_HIDE*/);

        // a tela toda vira área de trabalho (janelas maximizadas vão até embaixo; a dock se esconde sozinha)
        var full = Screen();
        full.Bottom -= BottomReserve;
        var cur = new RECT();
        SystemParametersInfo(0x0030 /*SPI_GETWORKAREA*/, 0, ref cur, 0);
        if (!cur.Equals(full)) SystemParametersInfo(0x002F /*SPI_SETWORKAREA*/, 0, ref full, 0x02 /*SPIF_SENDCHANGE*/);
    }

    /// <summary>Devolve a barra e a área de trabalho. Pode ser chamado mais de uma vez.</summary>
    public static void Restore()
    {
        if (!_active) return;
        _active = false;
        try
        {
            foreach (var h in Bars()) ShowWindow(h, 5 /*SW_SHOW*/);
            var work = ExplorerWorkArea();
            SystemParametersInfo(0x002F, 0, ref work, 0x02);
        }
        catch { }
        StopWatch();
    }

    private static RECT Screen() => new() { Left = 0, Top = 0, Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };

    /// <summary>A área de trabalho como o Explorer deixa: a tela menos a barra (ou a tela toda se ela se oculta sozinha).</summary>
    private static RECT ExplorerWorkArea()
    {
        var s = Screen();
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        bool autoHide = (SHAppBarMessage(0x04 /*ABM_GETSTATE*/, ref data).ToInt64() & 0x1 /*ABS_AUTOHIDE*/) != 0;
        var main = FindWindow("Shell_TrayWnd", null);
        if (autoHide || main == IntPtr.Zero || !GetWindowRect(main, out var t)) return s;
        // a barra encostada numa das bordas: tira a espessura dela daquele lado
        if (t.Top > s.Top && t.Bottom >= s.Bottom && t.Right - t.Left >= t.Bottom - t.Top) s.Bottom = t.Top;
        else if (t.Top <= s.Top && t.Right - t.Left >= t.Bottom - t.Top) s.Top = t.Bottom;
        else if (t.Left <= s.Left) s.Left = t.Right;
        else s.Right = t.Left;
        return s;
    }

    private static IEnumerable<IntPtr> Bars()
    {
        var main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return h;
    }

    // ---------------- vigia ----------------

    /// <summary>
    /// Um cmd escondido que espera o Cyl Win sair e roda o script que devolve a barra (o script não
    /// faz nada se a barra já estiver à vista ou se um Cyl Win novo já tiver aberto). Gasta quase
    /// nada: um cmd parado com um "ping" de espera a cada 3 s.
    /// </summary>
    private static void StartWatch()
    {
        try
        {
            string dir = Config.Folder;
            Directory.CreateDirectory(dir);
            string ps1 = Path.Combine(dir, "restaurar-barra-windows.ps1");
            File.WriteAllText(ps1, RestoreScript, new UTF8Encoding(true));
            string cmd = Path.Combine(dir, "vigia-barra.cmd");
            int pid = Environment.ProcessId;
            File.WriteAllText(cmd,
                "@echo off\r\n" +
                ":loop\r\n" +
                "ping -n 4 127.0.0.1 >nul\r\n" +
                $"tasklist /fi \"PID eq {pid}\" /nh 2>nul | find \"{pid}\" >nul && goto loop\r\n" +
                $"powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{ps1}\" -Vigia\r\n",
                Encoding.ASCII);
            _watch = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmd}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch { }
    }

    private static void StopWatch()
    {
        // saída limpa: a barra já voltou, o vigia não precisa fazer nada
        try { if (_watch is { HasExited: false }) _watch.Kill(entireProcessTree: true); } catch { }
        _watch = null;
    }

    /// <summary>O mesmo de scripts\restaurar-barra-windows.ps1.</summary>
    public const string RestoreScript = """
        # Devolve a barra de tarefas do Windows escondida pelo Cyl Win.
        # Emergência: clique com o botão direito > Executar com o PowerShell (ou: powershell -File restaurar-barra-windows.ps1).
        param([switch]$Vigia)
        if ($Vigia) {
            # chamado pelo vigia: dá tempo para uma versão nova (atualização) abrir; se abriu, ela cuida da barra
            Start-Sleep -Seconds 6
            if (Get-Process CylWin -ErrorAction SilentlyContinue) { exit }
        }
        Add-Type -Namespace CylWin -Name Bar -MemberDefinition @'
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern IntPtr FindWindow(string c, string w);
        [DllImport("user32.dll")] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string w);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint p, ref RECT r, uint f);
        '@
        $main = [CylWin.Bar]::FindWindow('Shell_TrayWnd', $null)
        if ($main -eq [IntPtr]::Zero) { Start-Process explorer.exe; exit }
        if ([CylWin.Bar]::IsWindowVisible($main) -and $Vigia) { exit }
        [CylWin.Bar]::ShowWindow($main, 5) | Out-Null
        $h = [IntPtr]::Zero
        while (($h = [CylWin.Bar]::FindWindowEx([IntPtr]::Zero, $h, 'Shell_SecondaryTrayWnd', $null)) -ne [IntPtr]::Zero) {
            [CylWin.Bar]::ShowWindow($h, 5) | Out-Null
        }
        # área de trabalho: a tela menos a barra (barra embaixo, que é o padrão)
        $s = New-Object CylWin.Bar+RECT
        $s.Right = [CylWin.Bar]::GetSystemMetrics(0); $s.Bottom = [CylWin.Bar]::GetSystemMetrics(1)
        $t = New-Object CylWin.Bar+RECT
        if ([CylWin.Bar]::GetWindowRect($main, [ref]$t) -and $t.Top -gt 0 -and $t.Bottom -ge $s.Bottom) { $s.Bottom = $t.Top }
        [CylWin.Bar]::SystemParametersInfo(0x2F, 0, [ref]$s, 2) | Out-Null
        Write-Host 'Barra de tarefas do Windows de volta.'
        """;

    // ---------------- Win32 ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT r, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
}
