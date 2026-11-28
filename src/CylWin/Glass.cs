using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CylWin;

/// <summary>
/// A superfície do Cyl Win, igual em todo lugar: fundo obsidiana (token Surface, ou SurfaceModal
/// quando <see cref="Elevated"/>) e um contorno de 1px em branco 10% (token Line). Nada de brilho,
/// granulado ou degradê. Usa como um Border comum (Child, Padding, CornerRadius).
/// </summary>
public class GlassBorder : Border
{
    public static readonly DependencyProperty ElevatedProperty =
        DependencyProperty.Register(nameof(Elevated), typeof(bool), typeof(GlassBorder),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>true = popup, menu ou modal (fundo um pouco mais opaco).</summary>
    public bool Elevated
    {
        get => (bool)GetValue(ElevatedProperty);
        set => SetValue(ElevatedProperty, value);
    }

    private static Pen? _line;

    public GlassBorder()
    {
        CornerRadius = new CornerRadius(Theme.RadiusSurface);
        SnapsToDevicePixels = true;
    }

    // a ilha muda de largura sem o WPF redesenhar o fundo sozinho (Border só redesenha no arranjo dele)
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(RenderSize);
        if (r.Width < 4 || r.Height < 4) return;
        double rad = Math.Min(CornerRadius.TopLeft, Math.Min(r.Width, r.Height) / 2);
        dc.DrawRoundedRectangle(Theme.Brush(Elevated ? "SurfaceModal" : "Surface"), null, r, rad, rad);
        _line ??= Theme.Freeze(new Pen(Theme.Brush("Line"), 1));
        var o = r; o.Inflate(-0.5, -0.5);
        dc.DrawRoundedRectangle(null, _line, o, Math.Max(0, rad - 0.5), Math.Max(0, rad - 0.5));
    }

    /// <summary>
    /// Para popups: o painel com a sombra de modal por baixo, dentro de uma margem
    /// (<see cref="Theme.ShadowPad"/>). O popup precisa compensar a margem no deslocamento.
    /// </summary>
    public static Grid WithShadow(FrameworkElement panel, double radius = Theme.RadiusSurface)
    {
        var shadow = new Border
        {
            CornerRadius = new CornerRadius(radius), Background = Theme.Brush("ShadowInk"), Opacity = Theme.ModalShadowOpacity,
            Margin = new Thickness(Theme.ShadowPad + 4, Theme.ShadowPad + Theme.ModalShadowY, Theme.ShadowPad + 4, Theme.ShadowPad - Theme.ModalShadowY / 2),
            Effect = new BlurEffect { Radius = Theme.ModalShadowBlur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
            IsHitTestVisible = false,
        };
        panel.Margin = new Thickness(Theme.ShadowPad);
        var g = new Grid();
        g.Children.Add(shadow);
        g.Children.Add(panel);
        return g;
    }
}

/// <summary>
/// A sombra de uma janela (barra, dock, diálogo): uma janela transparente atrás dela, que não
/// recebe clique, segue posição, tamanho e visibilidade, e some quando a dona sai da tela.
/// (A janela em si é recortada nos cantos para o desfoque, então a sombra não cabe nela.)
/// modal = sombra de modal (0 24 60 .65); senão, de superfície (0 8 24 .55).
/// </summary>
internal sealed class ShadowWindow : Window
{
    private const double Pad = 64;
    private readonly Window _owner;
    private readonly double _offsetY;
    private readonly Func<IEnumerable<Rect>>? _parts;
    private readonly Canvas? _canvas;
    private readonly double _radius;
    private readonly bool _modal;

    /// <summary>
    /// parts: as peças da dona que têm sombra (retângulos relativos à janela dona, em DIP),
    /// para janelas com mais de uma superfície (a barra de 3 ilhas). Sem parts, a janela inteira.
    /// </summary>
    public ShadowWindow(Window owner, double radius, bool modal = false, Func<IEnumerable<Rect>>? parts = null)
        : this(owner, radius, modal)
    {
        if (parts is null) return;
        _parts = parts;
        _canvas = new Canvas();
        Content = _canvas;
    }

    private Border Piece() => new()
    {
        CornerRadius = new CornerRadius(_radius), Background = Theme.Brush("ShadowInk"),
        Opacity = _modal ? Theme.ModalShadowOpacity : Theme.ShadowOpacity,
        Effect = new BlurEffect { Radius = _modal ? Theme.ModalShadowBlur : Theme.ShadowBlur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
    };

    private ShadowWindow(Window owner, double radius, bool modal)
    {
        _owner = owner;
        _radius = radius;
        _modal = modal;
        _offsetY = modal ? Theme.ModalShadowY : Theme.ShadowY;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Content = new Border
        {
            CornerRadius = new CornerRadius(radius), Background = Theme.Brush("ShadowInk"),
            Opacity = modal ? Theme.ModalShadowOpacity : Theme.ShadowOpacity,
            Margin = new Thickness(Pad + 2, Pad + 2, Pad + 2, Pad + 2),
            Effect = new BlurEffect { Radius = modal ? Theme.ModalShadowBlur : Theme.ShadowBlur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
        };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(h);
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            SetWindowLongPtr(h, -20, new IntPtr(ex | 0x20 /*TRANSPARENT: o clique passa*/ | 0x08000000 /*NOACTIVATE*/));
        };
        owner.LocationChanged += (_, _) => Sync();
        owner.SizeChanged += (_, _) => Sync();
        owner.IsVisibleChanged += (_, _) => Sync();
        owner.Closed += (_, _) => Close();
    }

    public void Sync()
    {
        double sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight;
        double l = _owner.Left, t = _owner.Top, w = _owner.ActualWidth, h = _owner.ActualHeight;
        bool onScreen = _owner.IsVisible && w > 0 && h > 0 && t + h > 1 && t < sh - 1 && l + w > 0 && l < sw;
        if (!onScreen) { if (IsVisible) Hide(); return; }
        Left = l - Pad;
        Top = t - Pad + _offsetY;
        Width = w + Pad * 2;
        Height = h + Pad * 2;
        if (_parts is not null && _canvas is not null)
        {
            var rects = _parts().Where(r => r.Width > 1 && r.Height > 1).ToList();
            while (_canvas.Children.Count < rects.Count) _canvas.Children.Add(Piece());
            for (int i = 0; i < _canvas.Children.Count; i++)
            {
                var b = (Border)_canvas.Children[i];
                if (i >= rects.Count) { b.Visibility = Visibility.Collapsed; continue; }
                var r = rects[i];
                b.Visibility = Visibility.Visible;
                Canvas.SetLeft(b, Pad + r.X + 2);
                Canvas.SetTop(b, Pad + r.Y + 2);
                b.Width = Math.Max(0, r.Width - 4);
                b.Height = Math.Max(0, r.Height - 4);
            }
        }
        if (!IsVisible) Show();
        // logo atrás da dona
        var me = new WindowInteropHelper(this).Handle;
        var owner = new WindowInteropHelper(_owner).Handle;
        if (me != IntPtr.Zero && owner != IntPtr.Zero)
            SetWindowPos(me, owner, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /*NOSIZE|NOMOVE|NOACTIVATE*/);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
