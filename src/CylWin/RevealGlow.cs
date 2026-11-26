using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace CylWin;

/// <summary>
/// O brilho ciano no topo da tela que "carrega" antes de a barra descer. Janela própria,
/// minúscula, transparente e que deixa o clique passar (não atrapalha nada embaixo dela).
/// Só existe na tela durante a carga.
/// </summary>
internal sealed class RevealGlow : Window
{
    private readonly Border _line;
    private readonly ScaleTransform _scale = new(0.08, 1);

    public RevealGlow(double width)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = width;
        Height = 18;
        Top = 0;
        Opacity = 0;

        var cyan = Color.FromRgb(0x22, 0xD3, 0xEE);
        _line = new Border
        {
            Height = 3,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(0, 0, 2, 2),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _scale,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, cyan.R, cyan.G, cyan.B), 0),
                new(cyan, 0.5),
                new(Color.FromArgb(0, cyan.R, cyan.G, cyan.B), 1),
            }, 0),
            Effect = new DropShadowEffect { Color = cyan, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.9 },
        };
        Content = new Grid { Children = { _line } };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            ex |= 0x00080000 /*LAYERED*/ | 0x00000020 /*TRANSPARENT*/ | 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
            SetWindowLongPtr(hwnd, -20, new IntPtr(ex));
        };
    }

    /// <summary>Começa a carga: acende e cresce do centro até a largura toda em <paramref name="ms"/>.</summary>
    public void Charge(double left, double ms)
    {
        Left = left;
        if (!IsVisible) Show();
        var d = new Duration(TimeSpan.FromMilliseconds(Math.Max(1, ms)));
        BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, d));
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.08, 1, d) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
    }

    /// <summary>Apaga suave e some da tela.</summary>
    public void FadeOut()
    {
        if (!IsVisible) return;
        var a = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(180)));
        a.Completed += (_, _) => { if (Opacity < 0.01) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
