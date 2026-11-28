using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace CylWin;

/// <summary>
/// O cantinho "Mostrar a área de trabalho", como o da barra do Windows: uma faixa fininha colada
/// no canto de baixo à direita, sempre lá (mesmo com a dock escondida) e quase invisível; acende
/// de leve com o mouse em cima. Um clique minimiza tudo; outro devolve as janelas.
/// A zona de clique é um pouco mais larga que a faixa, para acertar sem mirar.
/// Some em tela cheia (jogo, vídeo). "showDesktopCorner": false no config.json desliga.
/// </summary>
internal sealed class DesktopCorner : Window
{
    private const double StripWidth = 5, HitWidth = 12, CornerHeight = 44;

    private readonly Border _strip;
    private bool _hiddenForFullscreen;

    public DesktopCorner()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Theme.Brush("HitClear"); // quase 0%: invisível, mas recebe o clique
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = HitWidth;
        Height = CornerHeight;
        ToolTip = "Mostrar a área de trabalho (clique de novo para voltar as janelas)";

        _strip = new Border
        {
            Width = StripWidth, HorizontalAlignment = HorizontalAlignment.Right,
            Background = Theme.Brush("CornerIdle"),
        };
        Content = _strip;

        MouseEnter += (_, _) => _strip.SetResourceReference(Border.BackgroundProperty, "AccentLine");
        MouseLeave += (_, _) => _strip.Background = Theme.Brush("CornerIdle");
        MouseLeftButtonUp += (_, e) => { e.Handled = true; ToggleDesktop(); };

        SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
    }

    public void Start()
    {
        Place();
        Show();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Place);

    /// <summary>No canto de baixo à direita da tela principal (a resolução pode ter mudado).</summary>
    private void Place()
    {
        Left = SystemParameters.PrimaryScreenWidth - HitWidth;
        Top = SystemParameters.PrimaryScreenHeight - CornerHeight;
    }

    /// <summary>Jogo ou vídeo em tela cheia: some; saiu da tela cheia: volta.</summary>
    public void SetFullscreen(bool fullscreen)
    {
        if (_hiddenForFullscreen == fullscreen) return;
        _hiddenForFullscreen = fullscreen;
        if (fullscreen) Hide();
        else { Place(); Show(); }
    }

    /// <summary>Alterna mostrar a área de trabalho / devolver as janelas (o mesmo do Win+D).</summary>
    public static void ToggleDesktop()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is not null)
            {
                object? shell = Activator.CreateInstance(type);
                if (shell is not null)
                {
                    type.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
                    Marshal.ReleaseComObject(shell);
                    return;
                }
            }
        }
        catch { }
        // sem o Shell: aperta Win+D
        keybd_event(0x5B /*VK_LWIN*/, 0, 0, UIntPtr.Zero);
        keybd_event(0x44 /*D*/, 0, 0, UIntPtr.Zero);
        keybd_event(0x44, 0, 2 /*KEYUP*/, UIntPtr.Zero);
        keybd_event(0x5B, 0, 2, UIntPtr.Zero);
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
