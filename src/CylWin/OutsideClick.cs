using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// "Clicar fora fecha", igual aos menus da barra de tarefas, para janelas que não pegam o foco
/// (a barra é WS_EX_NOACTIVATE, então o menu nunca recebe a perda de foco). Enquanto está ligado
/// instala ganchos globais de mouse e teclado de baixo nível e fecha quando:
///   - qualquer botão do mouse é apertado fora das áreas informadas;
///   - Esc é apertado;
///   - outra janela vem para a frente (Alt+Tab, clique na barra de tarefas, etc.).
/// Os ganchos só existem enquanto o menu/diálogo está aberto e saem no Stop().
/// </summary>
internal sealed class OutsideClick
{
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private readonly Func<Native.POINT, bool> _inside;
    private readonly Action _close;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly HookProc _mouseProc, _keyProc; // guardados para o GC não recolher
    private IntPtr _mouseHook, _keyHook;
    private DispatcherTimer? _focusTimer;
    private IntPtr _foreground;
    private DateTime _startedAt;

    /// <param name="inside">o ponto (pixels físicos da tela) está dentro do menu/diálogo?</param>
    /// <param name="close">fecha (chamado na thread da interface, uma vez só)</param>
    public OutsideClick(Func<Native.POINT, bool> inside, Action close)
    {
        _inside = inside;
        _close = close;
        _mouseProc = MouseHook;
        _keyProc = KeyHook;
    }

    public bool Running => _mouseHook != IntPtr.Zero;

    public void Start()
    {
        if (Running) return;
        _startedAt = DateTime.UtcNow;
        IntPtr module = GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName);
        _mouseHook = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, _mouseProc, module, 0);
        _keyHook = SetWindowsHookEx(13 /*WH_KEYBOARD_LL*/, _keyProc, module, 0);

        _foreground = GetForegroundWindow();
        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _focusTimer.Tick += (_, _) =>
        {
            var fg = GetForegroundWindow();
            if (fg == _foreground) return;
            // a própria janela do diálogo pode vir para a frente: isso não é "outra janela"
            if (GetWindowThreadProcessId(fg, out uint pid) != 0 && pid == Environment.ProcessId) { _foreground = fg; return; }
            Fire();
        };
        _focusTimer.Start();
    }

    public void Stop()
    {
        if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        if (_keyHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
        _focusTimer?.Stop();
        _focusTimer = null;
    }

    private void Fire()
    {
        if (!Running) return;
        Stop();
        _close();
    }

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = wParam.ToInt32();
            // botão esquerdo, direito, do meio e laterais
            if (msg is 0x0201 or 0x0204 or 0x0207 or 0x020B or 0x00A1 or 0x00A4)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                var pt = info.pt;
                // decide na thread da interface, sem segurar o mouse do Windows
                _dispatcher.BeginInvoke(() =>
                {
                    if (!Running || (DateTime.UtcNow - _startedAt).TotalMilliseconds < 120) return;
                    if (!_inside(pt)) Fire();
                });
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr KeyHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam.ToInt32() is 0x0100 or 0x0104 /*KEYDOWN / SYSKEYDOWN*/)
        {
            int vk = Marshal.ReadInt32(lParam);
            if (vk == 0x1B /*Esc*/ || vk is 0x5B or 0x5C /*Win*/) _dispatcher.BeginInvoke(Fire);
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public Native.POINT pt; public uint mouseData, flags, time; public IntPtr extra; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
