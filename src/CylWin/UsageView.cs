using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// O consumo do plano do Claude desenhado no padrão do app: um anel para as últimas 5 horas e
/// outro para a semana, com quanto falta e a que horas zera. Montado na hora a partir de
/// <see cref="ClaudeUsage.Last"/>; usado no widget fixado (ao lado dos projetos) e no painel da barra.
/// </summary>
internal static class UsageView
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    // ---------------- textos ----------------

    /// <summary>"zera em 2 h 10 min", "zera em 45 min", "zera em 5 d 17 h".</summary>
    public static string ResetIn(DateTime at)
    {
        var d = at - DateTime.Now;
        if (d <= TimeSpan.Zero) return "já zerou";
        if (d.TotalMinutes < 1) return "zera em menos de 1 min";
        if (d.TotalHours < 1) return $"zera em {(int)Math.Ceiling(d.TotalMinutes)} min";
        if (d.TotalDays < 1) return d.Minutes == 0 ? $"zera em {(int)d.TotalHours} h" : $"zera em {(int)d.TotalHours} h {d.Minutes} min";
        return d.Hours == 0 ? $"zera em {(int)d.TotalDays} d" : $"zera em {(int)d.TotalDays} d {d.Hours} h";
    }

    /// <summary>"às 17:40", "amanhã às 13:00", "quinta às 10:00".</summary>
    public static string ResetAt(DateTime at, bool brief = false)
    {
        string hour = at.ToString("HH:mm", PtBr);
        var days = (at.Date - DateTime.Today).Days;
        if (days <= 0) return $"às {hour}";
        if (days == 1) return $"amanhã às {hour}";
        if (days < 7) return $"{(brief ? at.ToString("ddd", PtBr) + "." : at.ToString("dddd", PtBr).Split('-')[0])} às {hour}";
        return $"{at.ToString("dd/MM", PtBr)} às {hour}";
    }

    private static string Updated(DateTime at)
    {
        var d = DateTime.Now - at;
        if (at == DateTime.MinValue) return "";
        if (d.TotalMinutes < 1) return "atualizado agora";
        if (d.TotalMinutes < 60) return $"atualizado há {(int)d.TotalMinutes} min";
        return $"atualizado {HubView.Ago(at)}";
    }

    private static string? Tip()
    {
        var parts = new List<string>();
        if (ClaudeUsage.Problem is { } p) parts.Add(p);
        if (ClaudeUsage.Last is { } s && Updated(s.At) is { Length: > 0 } u) parts.Add("Consumo " + u);
        parts.Add("Os mesmos limites do /usage do Claude Code e do app do Claude.");
        return string.Join("\n", parts);
    }

    // ---------------- peças ----------------

    private static Ring MakeRing(UsageLimit? l, double size, double thickness, double fontSize)
    {
        var ring = new Ring(size, thickness);
        double pct = l?.Now ?? double.NaN;
        ring.Set(pct, double.IsNaN(pct) ? Level.Normal : Ring.ForUsage(pct));
        ring.Child = new TextBlock
        {
            Text = double.IsNaN(pct) ? "—" : $"{pct:0}%", FontFamily = Theme.MonoFont, FontSize = fontSize, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Brush(double.IsNaN(pct) ? "TextFaint" : "Text"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        return ring;
    }

    private static TextBlock Text(string text, string brush, double size = Theme.TextCaption, bool strong = false) => new()
    {
        Text = text, FontSize = size, Foreground = Theme.Brush(brush), FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>Um limite com o anel à esquerda e os textos ao lado.</summary>
    private static UIElement Beside(string label, UsageLimit? l, double ring, bool countdown)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(MakeRing(l, ring, ring >= 40 ? 4 : 3, ring >= 40 ? Theme.TextSmall : 10));
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Theme.Space2, 0, 0, 0) };
        texts.Children.Add(Text(label, countdown ? "Text" : "TextSoft", countdown ? Theme.TextBody : Theme.TextCaption, countdown));
        if (l is not { } v) texts.Children.Add(Text("sem dados", "TextFaint"));
        else if (v.Expired) texts.Children.Add(Text("já zerou", "TextSoft"));
        else
        {
            if (countdown) texts.Children.Add(Text(ResetIn(v.ResetsAt), "TextSoft"));
            texts.Children.Add(Text(countdown ? ResetAt(v.ResetsAt) : "zera " + ResetAt(v.ResetsAt, true), "TextSoft"));
        }
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);
        return g;
    }

    /// <summary>Um limite com o anel grande em cima e os textos embaixo, centralizados.</summary>
    private static UIElement Below(string label, UsageLimit? l)
    {
        var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        var ring = MakeRing(l, 64, 5, Theme.TextStrong);
        ring.HorizontalAlignment = HorizontalAlignment.Center;
        ring.Margin = new Thickness(0, 0, 0, Theme.Space2);
        box.Children.Add(ring);
        void Add(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; box.Children.Add(t); }
        Add(Text(label, "Text", Theme.TextSmall, true));
        if (l is not { } v) Add(Text("sem dados", "TextFaint"));
        else if (v.Expired) Add(Text("já zerou", "TextSoft"));
        else { Add(Text(ResetIn(v.ResetsAt), "TextSoft")); Add(Text(ResetAt(v.ResetsAt), "TextSoft")); }
        return box;
    }

    // ---------------- montagens ----------------

    /// <summary>A coluna ao lado dos projetos no widget fixado (compacta ou aberta).</summary>
    public static UIElement Column(bool expanded)
    {
        var s = ClaudeUsage.Last;
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        if (expanded)
        {
            col.Width = 132;
            col.Children.Add(new TextBlock { Text = "Seu plano", Style = (Style)Application.Current.FindResource("RowKey"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, Theme.Space2) });
            col.Children.Add(Below("Últimas 5 horas", s?.FiveHour));
            var week = Below("Semana", s?.Week);
            ((FrameworkElement)week).Margin = new Thickness(0, Theme.Space4, 0, 0);
            col.Children.Add(week);
            string foot = ClaudeUsage.Problem ?? (s is not null ? Updated(s.At) : "");
            if (foot.Length > 0)
                col.Children.Add(new TextBlock
                {
                    Text = foot, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextFaint"), TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, Margin = new Thickness(0, Theme.Space3, 0, 0),
                });
        }
        else
        {
            col.Width = 136;
            col.Children.Add(Beside("5 horas", s?.FiveHour, 34, false));
            var week = Beside("Semana", s?.Week, 34, false);
            ((FrameworkElement)week).Margin = new Thickness(0, Theme.Space2, 0, 0);
            col.Children.Add(week);
        }
        return new Border
        {
            Child = col, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(Theme.Space3, 0, 0, 0), Margin = new Thickness(Theme.Space3, 0, 0, 0),
            Background = Brushes.Transparent, ToolTip = Tip(),
        };
    }

    /// <summary>O cartão do topo do painel da barra: os dois limites lado a lado.</summary>
    public static UIElement Card()
    {
        var s = ClaudeUsage.Last;
        var root = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, Theme.Space2) };
        string right = ClaudeUsage.Problem is not null ? "sem dados novos" : s is not null ? Updated(s.At) : "";
        var upd = new TextBlock { Text = right, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextFaint"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(upd, Dock.Right);
        head.Children.Add(upd);
        head.Children.Add(new TextBlock { Text = "Consumo do seu plano", Style = (Style)Application.Current.FindResource("RowKey") });
        root.Children.Add(head);

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Beside("Últimas 5 horas", s?.FiveHour, 44, true));
        var week = Beside("Semana", s?.Week, 44, true);
        Grid.SetColumn(week, 1);
        ((FrameworkElement)week).Margin = new Thickness(Theme.Space2, 0, 0, 0);
        g.Children.Add(week);
        root.Children.Add(g);
        return new Card { Child = root, Margin = new Thickness(0, 0, 0, Theme.Space2), ToolTip = Tip() };
    }
}
