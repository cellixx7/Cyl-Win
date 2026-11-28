using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CylWin;

/// <summary>
/// Mini diálogo de confirmação (Cancelar / Confirmar), no meio da tela, na superfície de modal.
/// Esc ou clicar fora cancela; o foco começa em Cancelar, então um Enter sem querer não confirma.
/// </summary>
internal sealed class ConfirmDialog : GlassSurface
{
    private bool _answered;
    private readonly OutsideClick _outside;

    private ConfirmDialog(string title, string message, string confirm, string icon)
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var glyph = LineIcon.Of(icon, 18);
        glyph.Margin = new Thickness(0, 0, 10, 0);
        glyph.Foreground = Theme.Brush("Accent");
        head.Children.Add(glyph);
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = Theme.TextTitle, VerticalAlignment = VerticalAlignment.Center });

        var cancel = new Button { Style = (Style)FindResource("DialogButton"), Content = "Cancelar", IsCancel = true };
        var ok = new Button
        {
            Style = (Style)FindResource("DialogButton"), Content = confirm, Margin = new Thickness(Theme.Space2, 0, 0, 0),
            Background = Theme.Brush("Accent"), Foreground = Theme.Brush("AccentInk"), FontWeight = FontWeights.SemiBold,
        };
        cancel.Click += (_, _) => Answer(false);
        ok.Click += (_, _) => Answer(true);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, Theme.Space4, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, Margin = new Thickness(0, Theme.Space2, 0, 0),
            Foreground = Theme.Brush("TextSoft"),
        });
        body.Children.Add(buttons);

        var border = new GlassBorder { Elevated = true, Padding = new Thickness(Theme.Space4 + 4, Theme.Space4, Theme.Space4 + 4, Theme.Space4), MinWidth = 340, Child = body };
        Content = border;

        // a barra não pega o foco, então o diálogo pode abrir sem ele: clicar fora, Esc ou
        // outra janela na frente cancelam pelos ganchos, não só pelo Deactivated
        _outside = new OutsideClick(p => TopBar.Inside(border, p), () => Answer(false));

        Loaded += (_, _) => { Activate(); cancel.Focus(); _outside.Start(); };
        Deactivated += (_, _) => { if (!_answered) Answer(false); }; // clicou fora: cancela
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Answer(false); };
        Closed += (_, _) => _outside.Stop();
    }

    private void Answer(bool yes)
    {
        if (_answered) return;
        _answered = true;
        _outside.Stop();
        try { DialogResult = yes; } catch { Close(); }
    }

    /// <summary>Pergunta e espera a resposta. true = confirmou. icon = nome de um ícone de Theme\Icons.xaml.</summary>
    public static bool Ask(string title, string message, string confirm, string icon = "Alert")
    {
        try { return new ConfirmDialog(title, message, confirm, icon).ShowDialog() == true; }
        catch { return false; }
    }
}
