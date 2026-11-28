using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace CylWin;

/// <summary>
/// Os pedaços visuais do monitor do Claude Code (usados no painel da barra e no widget fixado):
/// um cartão por projeto com o estado do orquestrador, o consumo e os trabalhadores.
/// Tudo montado na hora a partir de <see cref="HubStatus"/>; nada fica guardado.
/// </summary>
internal static class HubView
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    // ---------------- estados ----------------

    public static string StateText(string state) => state switch
    {
        "Working" => "Trabalhando",
        "NeedsYou" => "Esperando você",
        "Done" => "Terminou",
        "Idle" => "Pronto",
        "Starting" => "Iniciando",
        _ => "Parado",
    };

    /// <summary>(fundo do selo, cor do texto, cor do ponto)</summary>
    private static (string bg, string fg, string dot) StateColors(string state) => state switch
    {
        "Working" => ("AccentTint", "AccentSoft", "Accent"),
        "NeedsYou" => ("WarnBg", "WarnText", "WarnText"),
        "Done" => ("OkBg", "OkText", "OkText"),
        "Idle" or "Starting" => ("Fill", "TextSoft", "TextSoft"),
        _ => ("Fill", "TextFaint", "TextFaint"),
    };

    public static Border Pill(string state)
    {
        var (bg, fg, _) = StateColors(state);
        return new Border
        {
            Background = Theme.Brush(bg), CornerRadius = new CornerRadius(Theme.RadiusBadge), Padding = new Thickness(6, 1, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = StateText(state), FontSize = Theme.TextCaption, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush(fg) },
        };
    }

    public static Ellipse Dot(string state, double size = 8)
    {
        var (_, _, dot) = StateColors(state);
        return new Ellipse { Width = size, Height = size, Fill = Theme.Brush(dot), VerticalAlignment = VerticalAlignment.Center };
    }

    // ---------------- números em português ----------------

    public static string TokensText(long n) => n switch
    {
        < 1_000 => $"{n} tokens",
        < 1_000_000 => $"{(n / 1000.0).ToString(n < 10_000 ? "0.0" : "0", PtBr)} mil tokens",
        _ => $"{(n / 1_000_000.0).ToString("0.0", PtBr)} mi tokens",
    };

    public static string Ago(DateTime since)
    {
        var d = DateTime.Now - since;
        if (d.TotalSeconds < 60) return "agora";
        if (d.TotalMinutes < 60) return $"há {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24) return $"há {(int)d.TotalHours} h {d.Minutes:00} min";
        return $"há {(int)d.TotalDays} d";
    }

    // ---------------- cartões ----------------

    /// <summary>Mensagem quando não há nada para mostrar.</summary>
    public static UIElement Empty() => new TextBlock
    {
        Text = HubStatus.HubOpen
            ? "Nenhum Claude rodando no Cyl Code Hub agora."
            : "O Cyl Code Hub está fechado. Quando você abrir um projeto nele, o orquestrador e os trabalhadores aparecem aqui.",
        TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("TextSoft"), FontSize = Theme.TextBody, Margin = new Thickness(0, 4, 0, 4),
    };

    /// <summary>Uma linha curta por projeto (widget fechado): ponto, nome, estado e consumo.</summary>
    public static UIElement CompactRow(HubProject p, Action<HubProject> open)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = Dot(p.State);
        dot.Margin = new Thickness(0, 0, 8, 0);
        g.Children.Add(dot);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        int workers = p.Workers.Count();
        string sub = StateText(p.State) + (workers > 0 ? $" · {workers} {(workers == 1 ? "trabalhador" : "trabalhadores")}" : "");
        texts.Children.Add(new TextBlock { Text = sub, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var tokens = new TextBlock
        {
            Text = TokensText(p.Tokens), FontFamily = Theme.MonoFont, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextLabel"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(tokens, 2);
        g.Children.Add(tokens);

        return Clickable(g, p, open, new Thickness(8, 6, 8, 6));
    }

    /// <summary>O cartão completo de um projeto: cabeçalho, consumo e trabalhadores.</summary>
    public static UIElement Card(HubProject p, Action<HubProject> open)
    {
        var root = new StackPanel();
        var orq = p.Orchestrator;

        // nome + selo
        var head = new DockPanel();
        var pill = Pill(p.State);
        DockPanel.SetDock(pill, Dock.Right);
        head.Children.Add(pill);
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(new LineIcon { Data = LineIcon.Geometry("Folder"), Size = 15, Foreground = Theme.Brush("AccentSoft"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        name.Children.Add(new TextBlock { Text = p.Name, FontSize = Theme.TextStrong, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(name);
        root.Children.Add(head);

        // pasta · desde quando
        string when = orq is not null ? $"{(orq.Busy ? "trabalhando" : StateText(orq.State).ToLowerInvariant())} {Ago(orq.Since)}" : "sem orquestrador";
        root.Children.Add(new TextBlock
        {
            Text = $"{ShortFolder(p.Folder)} · {when}", FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(23, 2, 0, 0), ToolTip = p.Folder,
        });

        // o que o orquestrador está fazendo agora
        if (orq is not null && orq.Activity.Length > 0 && orq.State is "Working" or "NeedsYou")
            root.Children.Add(Line("Orquestrador: " + Friendly(orq.Activity), "TextLabel", new Thickness(23, 6, 0, 0)));

        // consumo
        var use = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        use.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        use.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        use.Children.Add(new TextBlock { Text = "Consumo do projeto", Style = (Style)Application.Current.FindResource("RowKey") });
        var total = new TextBlock { Text = TokensText(p.Tokens), FontFamily = Theme.MonoFont, FontSize = Theme.TextBody, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text") };
        Grid.SetColumn(total, 1);
        use.Children.Add(total);
        root.Children.Add(use);
        if (orq is not null && orq.Context > 0)
        {
            double pct = Math.Clamp(orq.Context * 100.0 / orq.ContextMax, 0, 100);
            root.Children.Add(Cells((int)Math.Round(pct / 5), 20, Theme.Brush(pct > 80 ? "WarnText" : "Accent"), new Thickness(0, 6, 0, 0)));
            root.Children.Add(new TextBlock
            {
                Text = $"Memória da conversa do orquestrador: {pct:0}% usada" + (pct > 80 ? " (ele vai resumir em breve)" : ""),
                FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), Margin = new Thickness(0, 4, 0, 0),
            });
        }

        // trabalhadores
        var workers = p.Workers.ToList();
        root.Children.Add(new TextBlock
        {
            Text = workers.Count == 0 ? "Ainda sem trabalhadores" : $"Trabalhadores ({workers.Count})",
            Style = (Style)Application.Current.FindResource("RowKey"), Margin = new Thickness(0, 12, 0, 2),
        });
        foreach (var w in workers) root.Children.Add(WorkerRow(w));

        var card = new Card { Child = root, Margin = new Thickness(0, 0, 0, Theme.Space2) };
        return Clickable(card, p, open, null);
    }

    private static UIElement WorkerRow(HubAgent w)
    {
        var box = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var head = new DockPanel();
        var pill = Pill(w.State);
        DockPanel.SetDock(pill, Dock.Right);
        head.Children.Add(pill);
        var dot = Dot(w.State, 7);
        dot.Margin = new Thickness(2, 0, 9, 0);
        DockPanel.SetDock(dot, Dock.Left);
        head.Children.Add(dot);
        head.Children.Add(new TextBlock { Text = w.Name, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(head);

        // agora: o que está fazendo; parado: a tarefa que recebeu
        string now = w.State is "Working" or "NeedsYou" && w.Activity.Length > 0 ? Friendly(w.Activity) : (w.Task ?? StateText(w.State));
        var meta = $" · {Ago(w.Since)} · {TokensText(w.Tokens)}";
        box.Children.Add(Line(now + meta, "TextSoft", new Thickness(18, 2, 0, 0)));

        // etapas (a lista de tarefas que ele mesmo montou)
        if (w.Todos.Count > 0)
        {
            int done = w.Todos.Count(t => t.Status == "completed");
            var current = w.Todos.FirstOrDefault(t => t.Status == "in_progress").Text;
            int n = Math.Min(w.Todos.Count, 20);
            var bar = new Grid { Height = 6, Margin = new Thickness(18, 6, 0, 0) };
            for (int i = 0; i < n; i++)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                string st = w.Todos[(int)((long)i * w.Todos.Count / n)].Status;
                var cell = new Border
                {
                    CornerRadius = new CornerRadius(2), Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == n - 1 ? 0 : 1.5, 0),
                    Background = Theme.Brush(st == "completed" ? "Accent" : st == "in_progress" ? "AccentLine" : "FillEmpty"),
                };
                Grid.SetColumn(cell, i);
                bar.Children.Add(cell);
            }
            box.Children.Add(bar);
            box.Children.Add(Line($"{done} de {w.Todos.Count} etapas" + (current is { Length: > 0 } ? $" · agora: {current}" : ""), "TextLabel", new Thickness(18, 3, 0, 0)));
        }
        return box;
    }

    // ---------------- peças ----------------

    private static TextBlock Line(string text, string brush, Thickness margin) => new()
    {
        Text = text, FontSize = Theme.TextCaption, Foreground = Theme.Brush(brush), TextTrimming = TextTrimming.CharacterEllipsis, Margin = margin,
    };

    private static Grid Cells(int filled, int count, Brush on, Thickness margin)
    {
        var g = new Grid { Height = 6, Margin = margin };
        var off = Theme.Brush("FillEmpty");
        for (int i = 0; i < count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var c = new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == count - 1 ? 0 : 1.5, 0), Background = i < filled ? on : off };
            Grid.SetColumn(c, i);
            g.Children.Add(c);
        }
        return g;
    }

    private static UIElement Clickable(UIElement content, HubProject p, Action<HubProject> open, Thickness? padding)
    {
        var b = new Border
        {
            Child = content, Background = Brushes.Transparent, CornerRadius = new CornerRadius(Theme.RadiusItem), Cursor = Cursors.Hand,
            ToolTip = "Clique para abrir este projeto no Cyl Code Hub",
        };
        if (padding is { } pad) { b.Padding = pad; b.Margin = new Thickness(-8, 0, -8, 0); }
        var hover = Theme.Brush("FillHover");
        b.MouseEnter += (_, _) => { if (padding is not null) b.Background = hover; else if (content is Border c) c.Background = hover; };
        b.MouseLeave += (_, _) => { if (padding is not null) b.Background = Brushes.Transparent; else if (content is Border c) c.Background = Theme.Brush("Fill"); };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; open(p); };
        return b;
    }

    private static string ShortFolder(string folder)
    {
        try
        {
            var parent = Path.GetFileName(Path.GetDirectoryName(folder) ?? "");
            return parent.Length > 0 ? $"{parent}\\{Path.GetFileName(folder)}" : folder;
        }
        catch { return folder; }
    }

    /// <summary>Traduz o que vem do Hub ("Edit TopBar.xaml", "mcp__cylhub__aguardar") para algo legível.</summary>
    public static string Friendly(string activity)
    {
        string a = activity.Trim();
        if (a.StartsWith("mcp__cylhub__"))
            return a[13..] switch
            {
                var s when s.StartsWith("criar_trabalhador") => "criando um trabalhador",
                var s when s.StartsWith("aguardar") => "esperando os trabalhadores",
                var s when s.StartsWith("ler_resultado") => "lendo o resultado de um trabalhador",
                var s when s.StartsWith("enviar_mensagem") => "mandando instruções a um trabalhador",
                var s when s.StartsWith("listar_trabalhadores") => "conferindo os trabalhadores",
                var s when s.StartsWith("encerrar_trabalhador") => "encerrando um trabalhador",
                var s => s.Replace('_', ' '),
            };
        int sp = a.IndexOf(' ');
        string tool = sp < 0 ? a : a[..sp], rest = sp < 0 ? "" : a[(sp + 1)..];
        string verb = tool switch
        {
            "Edit" or "MultiEdit" => "editando",
            "Write" => "criando",
            "Read" => "lendo",
            "Bash" or "PowerShell" => "rodando",
            "Grep" or "Glob" => "procurando",
            "WebFetch" or "WebSearch" => "pesquisando na web",
            "TodoWrite" => "organizando as etapas",
            "Task" or "Agent" => "chamando um ajudante",
            _ => "",
        };
        if (verb.Length == 0) return a;
        return rest.Length > 0 && tool != "TodoWrite" ? $"{verb} {rest}" : verb;
    }
}
