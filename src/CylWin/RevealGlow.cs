using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CylWin;

/// <summary>
/// O brilho ciano no topo da tela que "carrega" antes de a barra descer: um halo suave que
/// acende, uma linha fina que cresce do centro e um reflexo que passa por ela. Janela própria,
/// minúscula, transparente e que deixa o clique passar. Só existe na tela durante a carga.
/// </summary>
internal sealed class RevealGlow : Window
{
    private static Color Cyan => Theme.Accent; // a cor de destaque do tema

    private readonly Border _halo, _line, _shine;
    private readonly ScaleTransform _lineScale = new(0.05, 1), _haloScale = new(0.3, 0.6);
    private readonly TranslateTransform _shineMove = new();

    /// <param name="bottom">brilho na borda de baixo da tela (o da dock): o mesmo desenho, de cabeça para baixo</param>
    public RevealGlow(double width, bool bottom = false)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = width;
        Height = 30;
        Top = bottom ? SystemParameters.PrimaryScreenHeight - 30 : 0;
        Opacity = 0;

        // halo: uma névoa ciano bem suave, mais forte no centro e sumindo nas bordas
        var halo = new RadialGradientBrush { Center = new Point(0.5, 0), GradientOrigin = new Point(0.5, 0), RadiusX = 0.5, RadiusY = 1 };
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(110, Cyan.R, Cyan.G, Cyan.B), 0));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(40, Cyan.R, Cyan.G, Cyan.B), 0.45));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, Cyan.R, Cyan.G, Cyan.B), 1));
        _halo = new Border
        {
            Height = 30, VerticalAlignment = VerticalAlignment.Top, Background = halo, Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0), RenderTransform = _haloScale,
        };

        // linha: fina, com as pontas se desfazendo
        _line = new Border
        {
            Height = 2, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _lineScale,
            Background = Fade(Cyan, 230),
        };

        // reflexo: um trecho quase branco que atravessa a linha
        _shine = new Border
        {
            Width = 90, Height = 2, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center,
            Background = Fade(Theme.Mix(Theme.Accent, Theme.Color("Text"), 0.8), 255), RenderTransform = _shineMove, Opacity = 0,
        };

        Content = new Grid
        {
            Children = { _halo, _line, _shine }, ClipToBounds = true,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, bottom ? -1 : 1),
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            ex |= 0x00080000 /*LAYERED*/ | 0x00000020 /*TRANSPARENT*/ | 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
            SetWindowLongPtr(hwnd, -20, new IntPtr(ex));
        };
    }

    private static LinearGradientBrush Fade(Color c, byte peak) => new(new GradientStopCollection
    {
        new(Color.FromArgb(0, c.R, c.G, c.B), 0),
        new(Color.FromArgb(peak, c.R, c.G, c.B), 0.5),
        new(Color.FromArgb(0, c.R, c.G, c.B), 1),
    }, 0);

    /// <summary>Começa a carga: tudo acende e cresce do centro em <paramref name="ms"/>, com o reflexo passando.</summary>
    public void Charge(double left, double ms)
    {
        Left = left;
        if (!IsVisible) Show();
        var d = new Duration(TimeSpan.FromMilliseconds(Math.Max(1, ms)));
        var ease = new SineEase { EasingMode = EasingMode.EaseOut };

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
        _lineScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.05, 1, d) { EasingFunction = ease });
        _halo.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
        _haloScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.3, 1, d) { EasingFunction = ease });
        _haloScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 1, d) { EasingFunction = ease });

        // o reflexo cruza da esquerda para a direita e some
        _shineMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-Width / 2, Width / 2, d));
        var shine = new DoubleAnimationUsingKeyFrames { Duration = d };
        shine.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        shine.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.4)));
        shine.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        _shine.BeginAnimation(OpacityProperty, shine);
    }

    /// <summary>
    /// A barra desceu: o brilho fica aceso embaixo dela. Se a carga ainda está terminando, deixa
    /// terminar (as animações param no aceso); se não havia brilho, acende rapidinho.
    /// </summary>
    public void Hold(double left, IntPtr bar)
    {
        Left = left;
        if (!IsVisible || Opacity < 0.05)
        {
            // não houve carga (barra aberta pelo .exe, fixada, saindo da tela cheia): acende já em repouso
            if (!IsVisible) Show();
            _lineScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _lineScale.ScaleX = 1;
            _halo.BeginAnimation(OpacityProperty, null);
            _halo.Opacity = 1;
            _haloScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _haloScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _haloScale.ScaleX = _haloScale.ScaleY = 1;
        }
        // repouso: um pouco mais apagado, sem o reflexo
        BeginAnimation(OpacityProperty, new DoubleAnimation(0.7, new Duration(TimeSpan.FromMilliseconds(350))) { EasingFunction = new SineEase() });

        // fica atrás da barra
        var me = new WindowInteropHelper(this).Handle;
        if (me != IntPtr.Zero && bar != IntPtr.Zero)
            SetWindowPos(me, bar, 0, 0, 0, 0, 0x0001 /*NOSIZE*/ | 0x0002 /*NOMOVE*/ | 0x0010 /*NOACTIVATE*/);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>Apaga suave e some da tela.</summary>
    public void FadeOut()
    {
        if (!IsVisible) return;
        var a = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(160))) { EasingFunction = new SineEase() };
        a.Completed += (_, _) => { if (Opacity < 0.01) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
