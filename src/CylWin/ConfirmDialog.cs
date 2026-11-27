using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// Mini diálogo de confirmação no vidro do Cyl Win (Cancelar / Confirmar), no meio da tela.
/// Esc ou clicar fora cancela; o foco começa em Cancelar, então um Enter sem querer não confirma.
/// </summary>
internal sealed class ConfirmDialog : Window
{
    private bool _answered;

    private ConfirmDialog(string title, string message, string confirm, string glyph)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Foreground = (Brush)FindResource("Ink");

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 18, Margin = new Thickness(0, 0, 10, 0),
            Foreground = (Brush)FindResource("Warm"),
        });
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });

        var cancel = new Button { Style = (Style)FindResource("DialogButton"), Content = "Cancelar", IsCancel = true };
        var ok = new Button
        {
            Style = (Style)FindResource("DialogButton"), Content = confirm, Margin = new Thickness(10, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x22, 0xD3, 0xEE)),
        };
        cancel.Click += (_, _) => Answer(false);
        ok.Click += (_, _) => Answer(true);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, Margin = new Thickness(0, 10, 0, 0),
            Foreground = (Brush)FindResource("InkSoft"),
        });
        body.Children.Add(buttons);

        Content = new Border
        {
            CornerRadius = new CornerRadius(14), Background = (Brush)FindResource("GlassStrong"),
            BorderBrush = (Brush)FindResource("Edge"), BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 16, 20, 16), MinWidth = 340, Child = body,
        };

        // a barra não pega o foco, então o diálogo pode abrir sem ele: clicar fora, Esc ou
        // outra janela na frente cancelam pelos ganchos, não só pelo Deactivated
        var border = (FrameworkElement)Content;
        _outside = new OutsideClick(p => TopBar.Inside(border, p), () => Answer(false));

        SourceInitialized += (_, _) => Native.EnableBlur(new WindowInteropHelper(this).Handle);
        Loaded += (_, _) => { Activate(); cancel.Focus(); _outside.Start(); };
        Deactivated += (_, _) => { if (!_answered) Answer(false); }; // clicou fora: cancela
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Answer(false); };
        Closed += (_, _) => _outside.Stop();
    }

    private readonly OutsideClick _outside;

    private void Answer(bool yes)
    {
        if (_answered) return;
        _answered = true;
        _outside.Stop();
        try { DialogResult = yes; } catch { Close(); }
    }

    /// <summary>Pergunta e espera a resposta. true = confirmou.</summary>
    public static bool Ask(string title, string message, string confirm, string glyph = "")
    {
        try { return new ConfirmDialog(title, message, confirm, glyph).ShowDialog() == true; }
        catch { return false; }
    }
}
