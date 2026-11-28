using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CylWin;

// Componentes do design system "Obsidiana roxa". Todos tiram cor, raio, tamanho e tempo dos
// tokens (Theme\Tokens.xaml + Theme.cs); nenhum tem cor própria.

/// <summary>
/// Ícone de traço da família do app (Theme\Icons.xaml, grade 24×24). A cor vem do Foreground
/// herdado, como texto. Filled = preenchido (play, pausa).
/// </summary>
public class LineIcon : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(LineIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(LineIcon),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(nameof(Filled), typeof(bool), typeof(LineIcon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(LineIcon),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Espessura do traço na grade de 24 (2,2 ≈ 1,5px em 16px e 1,9px em 21px).</summary>
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(double), typeof(LineIcon),
        new FrameworkPropertyMetadata(2.2, FrameworkPropertyMetadataOptions.AffectsRender));

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public bool Filled { get => (bool)GetValue(FilledProperty); set => SetValue(FilledProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Stroke { get => (double)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    public LineIcon()
    {
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        SnapsToDevicePixels = false;
    }

    /// <summary>Ícone pelo nome (sem o "I."): LineIcon.Of("Bell", 16).</summary>
    public static LineIcon Of(string name, double size = 16, bool filled = false) =>
        new() { Data = Geometry(name), Size = size, Filled = filled };

    public static Geometry? Geometry(string name) => Application.Current.TryFindResource("I." + name) as Geometry;

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (Data is null) return;
        var brush = Foreground;
        double s = Size / 24.0;
        dc.PushTransform(new ScaleTransform(s, s));
        var pen = new Pen(brush, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(Filled ? brush : null, pen, Data);
        dc.Pop();
    }
}

/// <summary>Ilha da barra: superfície obsidiana com o raio de superfície e respiro lateral.</summary>
public class Island : GlassBorder
{
    public Island() { Padding = new Thickness(Theme.Space1, 0, Theme.Space1, 0); }
}

/// <summary>Cartão dentro de um modal: fundo 7%, raio de item, respiro de 12.</summary>
public class Card : Border
{
    public Card()
    {
        Background = Theme.Brush("Fill");
        CornerRadius = new CornerRadius(Theme.RadiusItem);
        Padding = new Thickness(Theme.Space3);
    }
}

/// <summary>Nível de um selo de status.</summary>
public enum Level { Normal, Atencao, Critico }

/// <summary>Selo de status (Normal / Atenção / Crítico): texto 11/600 sobre o fundo da cor a 16%, raio 5.</summary>
public class Badge : Border
{
    private readonly TextBlock _text = new() { FontSize = Theme.TextCaption, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private Level? _level;

    public Badge()
    {
        CornerRadius = new CornerRadius(Theme.RadiusBadge);
        Padding = new Thickness(6, 1, 6, 2);
        VerticalAlignment = VerticalAlignment.Center;
        Child = _text;
        Set(Level.Normal);
    }

    public void Set(Level level)
    {
        if (_level == level) return;
        _level = level;
        (string bg, string fg, string label) = level switch
        {
            Level.Critico => ("CritBg", "CritText", "Crítico"),
            Level.Atencao => ("WarnBg", "WarnText", "Atenção"),
            _ => ("OkBg", "OkText", "Normal"),
        };
        Background = Theme.Brush(bg);
        _text.Foreground = Theme.Brush(fg);
        _text.Text = label;
    }
}

/// <summary>
/// Uma linha do modal "Desempenho do PC": nome 13/600 + subtítulo 11, selo de status,
/// valor em mono 14/600 e, embaixo, a barra segmentada de 20 células (roxa cheia, branca 10% vazia).
/// </summary>
public class StatRow : Grid
{
    public const int Cells = 20;
    private readonly TextBlock _value;
    private readonly Badge _badge = new() { Margin = new Thickness(0, 0, Theme.Space2, 0) };
    private readonly Border[] _cells = new Border[Cells];
    private int _filled = -1;

    public StatRow(string name, string subtitle)
    {
        Margin = new Thickness(0, 0, 0, Theme.Space3);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = name, FontSize = Theme.TextBody, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text") });
        title.Children.Add(new TextBlock { Text = subtitle, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis });
        Children.Add(title);

        SetColumn(_badge, 1);
        Children.Add(_badge);

        _value = new TextBlock
        {
            FontFamily = Theme.MonoFont, FontSize = Theme.TextStrong, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"),
            VerticalAlignment = VerticalAlignment.Center, MinWidth = 52, TextAlignment = TextAlignment.Right,
        };
        SetColumn(_value, 2);
        Children.Add(_value);

        var bar = new UniformGrid(Cells) { Margin = new Thickness(0, Theme.Space2, 0, 0), Height = 8 };
        for (int i = 0; i < Cells; i++)
        {
            _cells[i] = new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == Cells - 1 ? 0 : 1.5, 0), Background = Theme.Brush("FillEmpty") };
            bar.Children.Add(_cells[i]);
        }
        SetRow(bar, 1);
        SetColumnSpan(bar, 3);
        Children.Add(bar);
    }

    /// <summary>percent 0–100 (ou NaN = sem leitura).</summary>
    public void Update(double percent, string value, Level level)
    {
        _value.Text = value;
        _badge.Visibility = double.IsNaN(percent) ? Visibility.Hidden : Visibility.Visible;
        _badge.Set(level);
        int n = double.IsNaN(percent) ? 0 : (int)Math.Round(Math.Clamp(percent, 0, 100) / 100 * Cells);
        if (n == _filled) return;
        _filled = n;
        var on = Theme.Brush("Accent");
        var off = Theme.Brush("FillEmpty");
        for (int i = 0; i < Cells; i++) _cells[i].Background = i < n ? on : off;
    }

    // ---- limites do briefing ----
    public static Level ForLoad(double v) => v > 85 ? Level.Atencao : Level.Normal;           // CPU, GPU
    public static Level ForTemp(double c) => c > 85 ? Level.Critico : c > 75 ? Level.Atencao : Level.Normal;
    public static Level ForDisk(double v) => v > 92 ? Level.Critico : v > 80 ? Level.Atencao : Level.Normal;
    public static Level ForRam(double v) => v > 80 ? Level.Atencao : Level.Normal;

    /// <summary>Grade de colunas iguais numa linha só (sem depender de Primitives.UniformGrid no XAML).</summary>
    private sealed class UniformGrid : Grid
    {
        public UniformGrid(int columns)
        {
            for (int i = 0; i < columns; i++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        protected override void OnVisualChildrenChanged(DependencyObject added, DependencyObject removed)
        {
            base.OnVisualChildrenChanged(added, removed);
            for (int i = 0; i < Children.Count; i++) SetColumn(Children[i], i);
        }
    }
}

/// <summary>
/// Botão de ícone (estilo BarButton): ícone de traço, borda roxa que acende em 300ms no hover
/// e encolhe para 0,96 no clique.
/// </summary>
public class IconButton : Button
{
    public IconButton(string icon, double size = 16, string? tooltip = null)
    {
        Style = (Style)Application.Current.FindResource("BarButton");
        Content = LineIcon.Of(icon, size);
        if (tooltip is not null) ToolTip = tooltip;
    }

    public void SetIcon(string icon, bool filled = false)
    {
        if (Content is LineIcon li) { li.Data = LineIcon.Geometry(icon); li.Filled = filled; }
    }
}

/// <summary>
/// Janela-superfície (modal/diálogo): sem moldura, desfoque por trás recortado nos cantos de 12,
/// sombra de modal atrás e entrada com fade + subida de 6px (180ms, ease-out quint).
/// </summary>
public class GlassSurface : Window
{
    public GlassSurface()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = Theme.UiFont;
        FontSize = Theme.TextBody;
        Foreground = Theme.Brush("Text");
        SourceInitialized += (_, _) =>
        {
            Native.EnableBlur(new WindowInteropHelper(this).Handle);
            _ = new ShadowWindow(this, Theme.RadiusSurface, true);
        };
        SizeChanged += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            var dpi = VisualTreeHelper.GetDpi(this);
            if (h != IntPtr.Zero)
                Native.RoundCorners(h, (int)Math.Round(ActualWidth * dpi.DpiScaleX), (int)Math.Round(ActualHeight * dpi.DpiScaleY), (int)Math.Round(Theme.RadiusSurface * dpi.DpiScaleX));
        };
        Loaded += (_, _) => Motion.Enter(this.Content as UIElement);
    }
}

/// <summary>Os movimentos do app, num lugar só.</summary>
public static class Motion
{
    /// <summary>Entrada de modal/popup: fade 0→1 e sobe 6px, 180ms ease-out quint.</summary>
    public static void Enter(UIElement? e)
    {
        if (e is null) return;
        var t = new TranslateTransform(0, Theme.OpenShift);
        e.RenderTransform = t;
        e.Opacity = 0;
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Theme.Base) { EasingFunction = Theme.EaseOut });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Theme.Base) { EasingFunction = Theme.EaseOut });
    }
}

/// <summary>
/// Anel de progresso (consumo do plano): trilho branco 10% e arco a partir do topo, no sentido
/// horário. A cor do arco segue o nível: roxo (Normal), amarelo (Atenção), vermelho (Crítico).
/// Percent NaN = sem leitura (só o trilho). O texto do meio vai em Child.
/// </summary>
public class Ring : Decorator
{
    private readonly double _size, _thickness;
    private double _percent = double.NaN;
    private Level _level;

    public Ring(double size, double thickness = 4)
    {
        _size = size;
        _thickness = thickness;
        Width = Height = size;
        // a cor de destaque mudou (tela de configurações): redesenha com o pincel vivo do Theme.
        // Assina só enquanto está na tela, para o evento estático não segurar anéis antigos.
        Loaded += (_, _) => Theme.AccentChanged += InvalidateVisual;
        Unloaded += (_, _) => Theme.AccentChanged -= InvalidateVisual;
    }

    public void Set(double percent, Level level)
    {
        _percent = percent;
        _level = level;
        InvalidateVisual();
    }

    /// <summary>Os limites do consumo do plano: a partir de 75% atenção, de 90% crítico.</summary>
    public static Level ForUsage(double v) => v >= 90 ? Level.Critico : v >= 75 ? Level.Atencao : Level.Normal;

    public static Brush LevelBrush(Level l) => Theme.Brush(l switch { Level.Critico => "CritText", Level.Atencao => "WarnText", _ => "Accent" });

    protected override void OnRender(DrawingContext dc)
    {
        double r = (_size - _thickness) / 2;
        var c = new Point(_size / 2, _size / 2);
        dc.DrawEllipse(null, new Pen(Theme.Brush("FillEmpty"), _thickness), c, r, r);
        if (double.IsNaN(_percent) || _percent <= 0) return;
        var pen = new Pen(LevelBrush(_level), _thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        double p = Math.Clamp(_percent, 0, 100) / 100;
        if (p >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; }
        double a = Math.Max(p, 0.01) * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
            ctx.ArcTo(new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a)), new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}
