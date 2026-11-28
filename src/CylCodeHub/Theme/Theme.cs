using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace CylCodeHub;

/// <summary>
/// Acesso aos tokens do design system "Obsidiana roxa" (o mesmo do Cyl Win). As cores moram SÓ em
/// Theme\Tokens.xaml; aqui ficam os números (raios, espaços, tamanhos de texto) e os atalhos para
/// pegar pincéis e cores pelo nome.
/// </summary>
internal static class Theme
{
    // ---- raios: só três ----
    public const double RadiusBadge = 5, RadiusItem = 7, RadiusSurface = 12;
    // ---- espaços ----
    public const double Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16, Space6 = 24;
    // ---- texto: 11 / 12 / 13 / 14 / 16 / 22 ----
    public const double TextCaption = 11, TextSmall = 12, TextBody = 13, TextStrong = 14, TextTitle = 16, TextDisplay = 22;
    // ---- movimento ----
    public static readonly Duration Slow = new(TimeSpan.FromMilliseconds(300));

    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    public static Color Color(string key) => (Color)Application.Current.FindResource("C." + key);
    public static FontFamily UiFont => (FontFamily)Application.Current.FindResource("Font.Ui");
    public static FontFamily MonoFont => (FontFamily)Application.Current.FindResource("Font.Mono");
    public static FontFamily TerminalFont => (FontFamily)Application.Current.FindResource("Font.Terminal");
}

/// <summary>
/// Ícone de traço da família do app (Theme\Icons.xaml, grade 24×24), copiado do Cyl Win. A cor vem
/// do Foreground herdado, como texto. Filled = preenchido (o "retomar").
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
    /// <summary>Espessura do traço na grade de 24 (2,2 ≈ 1,5px em 16px).</summary>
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

    /// <summary>Ícone pelo nome (sem o "I."): LineIcon.Of("Plus", 14).</summary>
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
