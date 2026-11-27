using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CylWin;

/// <summary>
/// A caixinha do clima: uma janela de vidro própria, igual à barra (blur, cantos, altura),
/// colada do lado direito dela. Quem decide onde ela fica e quando desce é a barra.
/// </summary>
internal sealed class WeatherBox : Window
{
    public const double Gap = 8;

    public Button Button { get; }
    private readonly TextBlock _icon, _temp;

    public WeatherBox(double height)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Height = height;
        SizeToContent = SizeToContent.Width;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Foreground = (Brush)FindResource("Ink");

        _icon = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        _temp = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Button = new Button
        {
            Style = (Style)FindResource("BarButton"),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _icon, _temp } },
        };
        Content = new Border
        {
            CornerRadius = new CornerRadius(12), Background = (Brush)FindResource("Glass"),
            BorderBrush = (Brush)FindResource("Edge"), BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 0), Child = Button,
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.EnableBlur(hwnd);
        };
        SizeChanged += (_, _) => Shape();
    }

    private void Shape()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        Native.RoundCorners(hwnd,
            (int)Math.Round(ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(ActualHeight * dpi.DpiScaleY),
            (int)Math.Round(12 * dpi.DpiScaleX));
    }

    public void SetWeather(string icon, string temp)
    {
        _icon.Text = icon;
        _temp.Text = temp;
    }

    /// <summary>Desce ou sobe junto com a barra, com a mesma animação.</summary>
    public void Slide(double to, bool show)
    {
        BeginAnimation(TopProperty, new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
        });
    }

    /// <summary>Para no lugar sem animação (o Top animado não deixa mudar direto).</summary>
    public void SetTop(double top)
    {
        BeginAnimation(TopProperty, null);
        Top = top;
    }
}
