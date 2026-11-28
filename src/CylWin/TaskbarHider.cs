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
///   - Um vigia (o próprio CylWin.exe com --vigia, ~2 MB, sem consultar nada) devolve a barra se o Cyl Win
///     morrer sem devolver ou TRAVAR (sinal de vida parado por 10 s). Emergência: scripts\restaurar-barra-windows.ps1.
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
        Listen();
        EnsureHidden();
    }

    private static System.Windows.Interop.HwndSource? _listener;
    private static uint _taskbarCreated;

    /// <summary>
    /// Uma janela invisível (de primeiro nível, para receber os avisos que o Windows manda a todas)
    /// que esconde a barra de novo na hora em que: o Explorer reinicia (TaskbarCreated), a resolução
    /// ou o monitor muda (WM_DISPLAYCHANGE) ou alguém mexe na área de trabalho (WM_SETTINGCHANGE).
    /// A conferência de 1 s (Check) continua como rede de segurança.
    /// </summary>
    private static void Listen()
    {
        if (_listener is not null) return;
        try
        {
            _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            _listener = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("CylWin.TaskbarListener")
            {
                WindowStyle = unchecked((int)0x80000000) /*WS_POPUP, nunca mostrada*/, Width = 0, Height = 0,
                ExtendedWindowStyle = 0x00000080 /*WS_EX_TOOLWINDOW*/,
            });
            _listener.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                bool again = (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
                             || msg == 0x007E /*WM_DISPLAYCHANGE*/
                             || (msg == 0x001A /*WM_SETTINGCHANGE*/ && w.ToInt64() == 0x002F /*SPI_SETWORKAREA*/);
                if (again) Soon();
                return IntPtr.Zero;
            });
        }
        catch { }
    }

    /// <summary>Esconde agora e de novo daqui a pouco (o Explorer às vezes mostra a barra depois do aviso).</summary>
    private static void Soon()
    {
        var d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        d.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, EnsureHidden);
        var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        later.Tick += (_, _) => { later.Stop(); EnsureHidden(); };
        later.Start();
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
        ShowBars();
        StopWatch();
    }

    /// <summary>Mostra a barra do Windows e devolve a área de trabalho de antes (sem mexer no estado).</summary>
    private static void ShowBars()
    {
        try
        {
            if (FindWindow("Shell_TrayWnd", null) == IntPtr.Zero)
            {
                // o Explorer não está rodando: abre ele (a barra vem junto)
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
                return;
            }
            foreach (var h in Bars()) ShowWindow(h, 5 /*SW_SHOW*/);
            var work = ExplorerWorkArea();
            SystemParametersInfo(0x002F, 0, ref work, 0x02);
        }
        catch { }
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

    // ---------------- sinal de vida (heartbeat) ----------------

    private const string BeatName = @"Local\CylWin.Heartbeat";
    private static System.IO.MemoryMappedFiles.MemoryMappedFile? _beatFile;
    private static System.IO.MemoryMappedFiles.MemoryMappedViewAccessor? _beat;
    private static System.Windows.Threading.DispatcherTimer? _beatTimer;

    /// <summary>
    /// O sinal de vida: a thread da tela grava a hora (relógio do Windows) numa memória
    /// compartilhada a cada 2 s. Se o Cyl Win travar, o sinal para e o vigia devolve a barra.
    /// </summary>
    public static void StartHeartbeat()
    {
        try
        {
            _beatFile = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen(BeatName, 8);
            _beat = _beatFile.CreateViewAccessor(0, 8);
            _beat.Write(0, Environment.TickCount64);
            _beatTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _beatTimer.Tick += (_, _) => _beat?.Write(0, Environment.TickCount64);
            _beatTimer.Start();
        }
        catch { }
    }

    // ---------------- vigia ----------------

    public const string WatchArg = "--vigia";

    /// <summary>
    /// Abre o próprio CylWin.exe em modo vigia (sem janela, sem WPF, ~2 MB). Ele devolve a barra do
    /// Windows se o Cyl Win morrer sem devolver (finalizado à força) ou TRAVAR (sinal de vida parado
    /// por 10 s); destravando, o Cyl Win esconde a barra de novo. Saída normal: é encerrado antes.
    /// </summary>
    private static void StartWatch()
    {
        try
        {
            // cópia do script de emergência, sempre à mão em %APPDATA%\CylWin
            string dir = Config.Folder;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "restaurar-barra-windows.ps1"), RestoreScript, new UTF8Encoding(true));
            try { File.Delete(Path.Combine(dir, "vigia-barra.cmd")); } catch { } // o vigia antigo (0.10.0)

            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0) return;
            _watch = Process.Start(new ProcessStartInfo(exe, $"{WatchArg} {Environment.ProcessId}")
            {
                UseShellExecute = false, CreateNoWindow = true,
            });
        }
        catch { }
    }

    private static void StopWatch()
    {
        // saída limpa: a barra já voltou, o vigia não precisa fazer nada
        try { if (_watch is { HasExited: false }) _watch.Kill(); } catch { }
        _watch = null;
    }

    /// <summary>
    /// O processo vigia. Acorda a cada 2 s (ou na hora em que o Cyl Win termina — o Windows avisa):
    /// sinal de vida parado há mais de 10 s = travado → mostra a barra do Windows; processo terminou
    /// e nenhum Cyl Win novo abriu em 6 s → devolve a barra. Suspensão do PC não conta como travamento.
    /// </summary>
    public static int RunWatch(int pid)
    {
        IntPtr h = OpenProcess(0x00100000 /*SYNCHRONIZE*/, false, (uint)pid);
        if (h == IntPtr.Zero) return 1;
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1); // parado: quase nada de memória

        System.IO.MemoryMappedFiles.MemoryMappedViewAccessor? beat = null;
        bool shownForHang = false;
        long last = Environment.TickCount64;
        while (WaitForSingleObject(h, 2000) == 0x102 /*WAIT_TIMEOUT*/)
        {
            long now = Environment.TickCount64;
            bool slept = now - last > 6000; // a espera demorou demais: o PC dormiu
            last = now;
            if (beat is null)
            {
                try { beat = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(BeatName).CreateViewAccessor(0, 8); SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1); }
                catch { continue; } // o Cyl Win ainda não criou o sinal
            }
            long age = now - beat.ReadInt64(0);
            if (age > 10000 && !slept && !shownForHang)
            {
                var tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero || !IsWindowVisible(tray)) { ShowBars(); shownForHang = true; }
            }
            else if (age < 4000) shownForHang = false; // destravou: o Cyl Win esconde de novo sozinho
        }
        CloseHandle(h);

        // dá tempo para uma versão nova (atualização/reinício) abrir; se abriu, ela cuida da barra
        Thread.Sleep(6000);
        try { using var m = Mutex.OpenExisting("CylWin.SingleInstance"); return 0; } catch { } // há um Cyl Win aberto
        var main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero && IsWindowVisible(main)) return 0;
        ShowBars();
        return 0;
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
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr p, nint min, nint max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
}
