using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace CylCodeHub;

/// <summary>Nível do anel de consumo: a partir de 75% atenção, de 90% crítico (igual ao Cyl Win).</summary>
internal enum Level { Normal, Atencao, Critico }

/// <summary>
/// Anel de progresso (o do consumo do plano), copiado do Cyl Win: trilho em FillEmpty e o arco na cor
/// do nível, começando no topo e girando no sentido horário. O conteúdo (o "45%") fica no meio.
/// </summary>
internal sealed class Ring : Decorator
{
    private readonly double _size, _thickness;
    private double _percent = double.NaN;
    private Level _level;

    public Ring(double size, double thickness = 4)
    {
        _size = size;
        _thickness = thickness;
        Width = Height = size;
    }

    /// <summary>O que o anel mostra, em texto (para comparar se mudou).</summary>
    public string Key => $"{_percent:0.#}:{_level}";

    public void Set(double percent, Level level)
    {
        _percent = percent;
        _level = level;
        InvalidateVisual();
    }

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

/// <summary>
/// As peças visuais do consumo: os anéis do plano (5 horas e semana), o total de tokens de um projeto
/// e os cartões de projeto do painel fixado. Porte do UsageView e do HubView do Cyl Win, mas lendo
/// direto das sessões do Hub (o Cyl Win lê o status.json, que o Hub grava a partir desses mesmos dados).
/// </summary>
internal static class UsageView
{
    private static readonly CultureInfo PtBr = new("pt-BR");
    private const string FiveHourLabel = "Últimas 5 horas", WeekLabel = "Semana";

    // ---------------- textos ----------------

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

    /// <summary>"às 17:40", "amanhã às 13:00", "qui. às 10:00".</summary>
    public static string ResetAt(DateTime at)
    {
        string hour = at.ToString("HH:mm", PtBr);
        var days = (at.Date - DateTime.Today).Days;
        if (days <= 0) return $"às {hour}";
        if (days == 1) return $"amanhã às {hour}";
        if (days < 7) return $"{at.ToString("ddd", PtBr).TrimEnd('.')}. às {hour}";
        return $"{at.ToString("dd/MM", PtBr)} às {hour}";
    }

    private static string Updated(DateTime at)
    {
        if (at == DateTime.MinValue) return "";
        var d = DateTime.Now - at;
        if (d.TotalMinutes < 1) return "atualizado agora";
        if (d.TotalMinutes < 60) return $"atualizado há {(int)d.TotalMinutes} min";
        return $"atualizado {Ago(at)}";
    }

    public static string? PlanTip()
    {
        var parts = new List<string>();
        if (PlanUsage.Problem is { } p) parts.Add(p);
        if (PlanUsage.Last is { } s && Updated(s.At) is { Length: > 0 } u) parts.Add("Consumo " + u);
        parts.Add("Os mesmos limites do /usage do Claude Code e do app do Claude.");
        return string.Join("\n", parts);
    }

    // ---------------- estados ----------------

    public static string StateText(AgentState s) => s switch
    {
        AgentState.Working => "Trabalhando",
        AgentState.NeedsYou => "Esperando você",
        AgentState.Done => "Terminou",
        AgentState.Idle => "Pronto",
        AgentState.Starting => "Iniciando",
        _ => "Parado",
    };

    /// <summary>(fundo do selo, cor do texto, cor do ponto)</summary>
    private static (string bg, string fg, string dot) StateColors(AgentState s) => s switch
    {
        AgentState.Working => ("AccentTint", "AccentSoft", "Accent"),
        AgentState.NeedsYou => ("WarnBg", "WarnText", "WarnText"),
        AgentState.Done => ("OkBg", "OkText", "OkText"),
        AgentState.Idle or AgentState.Starting => ("Fill", "TextSoft", "TextSoft"),
        _ => ("Fill", "TextFaint", "TextFaint"),
    };

    /// <summary>O estado do projeto como um todo: alguém esperando você vence; senão, quem trabalha; senão, o do orquestrador.</summary>
    public static AgentState ProjectState(IReadOnlyList<AgentSession> agents) =>
        agents.Any(a => a.State == AgentState.NeedsYou) ? AgentState.NeedsYou :
        agents.Any(a => a.State == AgentState.Working) ? AgentState.Working :
        (agents.FirstOrDefault(a => a.Info.Orchestrator) ?? agents.FirstOrDefault())?.State ?? AgentState.Stopped;

    public static Border Pill(AgentState s)
    {
        var (bg, fg, _) = StateColors(s);
        return new Border
        {
            Background = Theme.Brush(bg), CornerRadius = new CornerRadius(Theme.RadiusBadge), Padding = new Thickness(6, 1, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = StateText(s), FontSize = Theme.TextCaption, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush(fg) },
        };
    }

    public static Ellipse Dot(AgentState s, double size = 8)
    {
        var (_, _, dot) = StateColors(s);
        return new Ellipse { Width = size, Height = size, Fill = Theme.Brush(dot), VerticalAlignment = VerticalAlignment.Center };
    }

    // ---------------- anéis do plano ----------------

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

    /// <summary>Um limite com o anel à esquerda e os textos ao lado (widget fechado).</summary>
    private static UIElement Beside(string label, UsageLimit? l, double ring)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(MakeRing(l, ring, 3, 10));
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Theme.Space2, 0, 0, 0) };
        texts.Children.Add(Text(label, "TextSoft"));
        if (l is not { } v) texts.Children.Add(Text("sem dados", "TextFaint"));
        else if (v.Expired) texts.Children.Add(Text("já zerou", "TextSoft"));
        else texts.Children.Add(Text("zera " + ResetAt(v.ResetsAt), "TextSoft"));
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);
        return g;
    }

    /// <summary>Um limite com o anel em cima e os textos embaixo, centralizados.</summary>
    private static UIElement Below(string label, UsageLimit? l, double ring, double thickness, double font)
    {
        var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        var r = MakeRing(l, ring, thickness, font);
        r.HorizontalAlignment = HorizontalAlignment.Center;
        r.Margin = new Thickness(0, 0, 0, Theme.Space2);
        box.Children.Add(r);
        void Add(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; box.Children.Add(t); }
        Add(Text(label, "Text", Theme.TextSmall, true));
        if (l is not { } v) Add(Text("sem dados", "TextFaint"));
        else if (v.Expired) Add(Text("já zerou", "TextSoft"));
        else { Add(Text(ResetIn(v.ResetsAt), "TextSoft")); Add(Text(ResetAt(v.ResetsAt), "TextSoft")); }
        return box;
    }

    /// <summary>Os dois anéis lado a lado, para a lateral do Hub.</summary>
    public static UIElement SidebarRings()
    {
        var s = PlanUsage.Last;
        var g = new Grid { Background = Brushes.Transparent, ToolTip = PlanTip() };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Below(FiveHourLabel, s?.FiveHour, 52, 4, Theme.TextSmall));
        var week = Below(WeekLabel, s?.Week, 52, 4, Theme.TextSmall);
        Grid.SetColumn(week, 1);
        g.Children.Add(week);
        return g;
    }

    /// <summary>A coluna do plano ao lado dos projetos no painel fixado (compacta ou aberta).</summary>
    public static UIElement Column(bool expanded)
    {
        var s = PlanUsage.Last;
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        if (expanded)
        {
            col.Width = 132;
            col.Children.Add(new TextBlock { Text = "Seu plano", Style = (Style)Application.Current.FindResource("Label"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, Theme.Space2) });
            col.Children.Add(Below(FiveHourLabel, s?.FiveHour, 64, 5, Theme.TextStrong));
            var week = (FrameworkElement)Below(WeekLabel, s?.Week, 64, 5, Theme.TextStrong);
            week.Margin = new Thickness(0, Theme.Space4, 0, 0);
            col.Children.Add(week);
            string foot = PlanUsage.Problem ?? (s is not null ? Updated(s.At) : "");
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
            col.Children.Add(Beside(FiveHourLabel, s?.FiveHour, 34));
            var week = (FrameworkElement)Beside(WeekLabel, s?.Week, 34);
            week.Margin = new Thickness(0, Theme.Space2, 0, 0);
            col.Children.Add(week);
        }
        return new Border
        {
            Child = col, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(Theme.Space3, 0, 0, 0), Margin = new Thickness(Theme.Space3, 0, 0, 0),
            Background = Brushes.Transparent, ToolTip = PlanTip(),
        };
    }

    // ---------------- projetos (painel fixado) ----------------

    /// <summary>Mensagem quando nenhum projeto tem Claude rodando.</summary>
    public static UIElement Empty() => new TextBlock
    {
        Text = "Nenhum Claude rodando agora. Quando você abrir o orquestrador ou um trabalhador, ele aparece aqui.",
        TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("TextSoft"), FontSize = Theme.TextBody, Margin = new Thickness(0, 4, 0, 4),
    };

    /// <summary>Uma linha curta por projeto (painel fechado): ponto, nome, estado e consumo.</summary>
    public static UIElement CompactRow(ProjectInfo p, IReadOnlyList<AgentSession> agents, Action<ProjectInfo> open)
    {
        var state = ProjectState(agents);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = Dot(state);
        dot.Margin = new Thickness(0, 0, 8, 0);
        g.Children.Add(dot);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        int workers = agents.Count(a => !a.Info.Orchestrator);
        string sub = StateText(state) + (workers > 0 ? $" · {workers} {(workers == 1 ? "trabalhador" : "trabalhadores")}" : "");
        texts.Children.Add(new TextBlock { Text = sub, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var tokens = new TextBlock
        {
            Text = TokensText(agents.Sum(a => a.Tokens)), FontFamily = Theme.MonoFont, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextLabel"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(tokens, 2);
        g.Children.Add(tokens);

        return Clickable(g, p, open, new Thickness(8, 6, 8, 6));
    }

    /// <summary>O cartão completo de um projeto: cabeçalho, consumo e trabalhadores.</summary>
    public static UIElement Card(ProjectInfo p, IReadOnlyList<AgentSession> agents, Action<ProjectInfo> open)
    {
        var root = new StackPanel();
        var orq = agents.FirstOrDefault(a => a.Info.Orchestrator);
        var state = ProjectState(agents);

        var head = new DockPanel();
        var pill = Pill(state);
        DockPanel.SetDock(pill, Dock.Right);
        head.Children.Add(pill);
        var name = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, Theme.Space2, 0) };
        var folder = new LineIcon { Data = LineIcon.Geometry("Folder"), Size = 15, Foreground = Theme.Brush("AccentSoft"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(folder, Dock.Left);
        name.Children.Add(folder);
        name.Children.Add(new TextBlock { Text = p.Name, FontSize = Theme.TextStrong, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = p.Name });
        head.Children.Add(name);
        root.Children.Add(head);

        string when = orq is not null ? $"{StateText(orq.State).ToLowerInvariant()} {Ago(orq.StateSince)}" : "sem orquestrador";
        root.Children.Add(new TextBlock
        {
            Text = $"{ShortFolder(p.Folder)} · {when}", FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(23, 2, 0, 0), ToolTip = p.Folder,
        });

        if (orq is not null && orq.Activity.Length > 0 && orq.State is AgentState.Working or AgentState.NeedsYou)
            root.Children.Add(Line("Orquestrador: " + Friendly(orq.Activity), "TextLabel", new Thickness(23, 6, 0, 0)));

        var use = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        use.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        use.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        use.Children.Add(new TextBlock { Text = "Consumo do projeto", Style = (Style)Application.Current.FindResource("Label"), Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Bottom });
        var total = new TextBlock { Text = TokensText(agents.Sum(a => a.Tokens)), FontFamily = Theme.MonoFont, FontSize = Theme.TextBody, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text") };
        Grid.SetColumn(total, 1);
        use.Children.Add(total);
        root.Children.Add(use);
        if (orq is not null && orq.ContextTokens > 0)
        {
            double pct = Math.Clamp(orq.ContextTokens * 100.0 / Hub.ContextMax(orq), 0, 100);
            root.Children.Add(Cells((int)Math.Round(pct / 5), 20, Theme.Brush(pct > 80 ? "WarnText" : "Accent"), new Thickness(0, 6, 0, 0)));
            root.Children.Add(new TextBlock
            {
                Text = $"Memória da conversa do orquestrador: {pct:0}% usada" + (pct > 80 ? " (ele vai resumir em breve)" : ""),
                FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
        }

        var workers = agents.Where(a => !a.Info.Orchestrator).ToList();
        root.Children.Add(new TextBlock
        {
            Text = workers.Count == 0 ? "Ainda sem trabalhadores" : $"Trabalhadores ({workers.Count})",
            Style = (Style)Application.Current.FindResource("Label"), Margin = new Thickness(0, 12, 0, 2),
        });
        foreach (var w in workers) root.Children.Add(WorkerRow(w));

        var card = new Border { Background = Theme.Brush("Fill"), CornerRadius = new CornerRadius(Theme.RadiusItem), Padding = new Thickness(Theme.Space3), Child = root, Margin = new Thickness(0, 0, 0, Theme.Space2) };
        return Clickable(card, p, open, null);
    }

    private static UIElement WorkerRow(AgentSession w)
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
        head.Children.Add(new TextBlock { Text = w.Info.Name, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(head);

        string now = w.State is AgentState.Working or AgentState.NeedsYou && w.Activity.Length > 0 ? Friendly(w.Activity) : (w.Info.Task ?? StateText(w.State));
        box.Children.Add(Line($"{now} · {Ago(w.StateSince)} · {TokensText(w.Tokens)}", "TextSoft", new Thickness(18, 2, 0, 0)));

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

    // ---------------- troca sem piscar ----------------

    /// <summary>
    /// Põe <paramref name="items"/> no lugar do conteúdo de <paramref name="panel"/>, mas só se o que
    /// aparece na tela mudou. Trocando, a rolagem fica onde estava.
    /// </summary>
    public static void Replace(Panel panel, IReadOnlyList<UIElement> items, ScrollViewer? scroll)
    {
        string sig = Signature(items);
        if (panel.Tag as string == sig && panel.Children.Count == items.Count) return;
        panel.Tag = sig;
        double offset = scroll?.VerticalOffset ?? 0;
        panel.Children.Clear();
        foreach (var i in items) panel.Children.Add(i);
        scroll?.ScrollToVerticalOffset(offset);
        panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Mouse.Synchronize);
    }

    /// <summary>Um resumo do que os elementos mostram, para saber se vale trocar.</summary>
    public static string Signature(IEnumerable<object?> items)
    {
        var sb = new System.Text.StringBuilder();
        void Color(Brush? b) => sb.Append(b is SolidColorBrush s ? s.Color.ToString() : b?.GetType().Name).Append('|');
        void Walk(object? o)
        {
            switch (o)
            {
                case null: return;
                case string s: sb.Append(s).Append('|'); return;
                case TextBlock t: sb.Append("T:").Append(t.Text).Append('|'); Color(t.Foreground); break;
                case Border b: sb.Append("B:"); Color(b.Background); break;
                case System.Windows.Shapes.Shape sh: sb.Append("S:"); Color(sh.Fill); break;
                case Ring r: sb.Append("R:").Append(r.Key).Append('|'); break;
            }
            if (o is FrameworkElement fe)
            {
                sb.Append((int)fe.Visibility);
                if (fe.ToolTip is string tip) sb.Append("?:").Append(tip).Append('|');
            }
            if (o is DependencyObject d and not TextBlock)
                foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        foreach (var i in items) { Walk(i); sb.Append('#'); }
        return sb.ToString();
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

    private static UIElement Clickable(UIElement content, ProjectInfo p, Action<ProjectInfo> open, Thickness? padding)
    {
        var b = new Border
        {
            Child = content, Background = Brushes.Transparent, CornerRadius = new CornerRadius(Theme.RadiusItem), Cursor = Cursors.Hand,
            ToolTip = "Clique para abrir este projeto no Hub",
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

    /// <summary>Traduz a atividade ("Edit TopBar.xaml", "mcp__cylhub__aguardar") para algo legível.</summary>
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
