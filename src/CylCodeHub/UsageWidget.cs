using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace CylCodeHub;

/// <summary>
/// O painel de consumo fixado (o pin da seção "Consumo"): uma janelinha sem borda, sempre por cima,
/// arrastável pelo título, que reproduz o widget do Claude Code que o Cyl Win mostra ao fixar.
/// Uma linha por projeto com Claude rodando e, ao lado, os anéis do plano. Passando o mouse por
/// 0,3 s ela abre o detalhe (orquestrador, consumo, trabalhadores e etapas); saiu, volta a ser compacta.
/// Não pega o foco de ninguém. A posição fica no config.json do Hub.
/// </summary>
internal sealed class UsageWidget : Window
{
    private const double CompactWidth = 280, WideWidth = 380, UsageCompact = 161, UsageWide = 157;
    /// <summary>Espaço transparente em volta do painel, onde a sombra é desenhada.</summary>
    private const double ShadowPad = 14;

    private readonly Hub _hub;
    private readonly Action<ProjectInfo> _open;
    private readonly Border _panel;
    private readonly StackPanel _body = new();
    private readonly Decorator _usage = new();
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _soon, _clock;
    private bool _expanded;
    private string _usageSig = "";
    private Point? _home;

    public UsageWidget(Hub hub, Action<ProjectInfo> open, Action unpin)
    {
        _hub = hub;
        _open = open;
        _scroll = new ScrollViewer
        {
            Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
        };
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Consumo do Claude Code";
        TextElement.SetFontFamily(this, Theme.UiFont);
        TextElement.SetFontSize(this, Theme.TextBody);
        TextElement.SetForeground(this, Theme.Brush("Text"));

        // título: arrasta a janela; à direita, desafixar
        var head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Margin = new Thickness(0, 0, 0, 6) };
        var close = new Button { Style = (Style)Application.Current.FindResource("SmallButton"), ToolTip = "Desafixar (o consumo continua na lateral do Hub)", Content = LineIcon.Of("X", 13), Cursor = Cursors.Hand };
        close.Click += (_, _) => unpin();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new System.Windows.Shapes.Path
        {
            Data = (Geometry)Application.Current.FindResource("CrabGeometry"), Fill = Theme.Brush("Crab"), Width = 16, Height = 10, Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0),
        });
        title.Children.Add(new TextBlock { Text = "Claude Code", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(title);
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch { }
            SavePosition();
            if (_expanded) _home = new Point(Left, Top); // arrastou aberto: o lugar novo é a casa dele
        };

        // os projetos à esquerda; o consumo do plano ao lado
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.Children.Add(_body);
        Grid.SetColumn(_usage, 1);
        main.Children.Add(_usage);

        var root = new StackPanel();
        root.Children.Add(head);
        root.Children.Add(main);
        _panel = new Border
        {
            Background = Theme.Brush("SurfaceModal"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Theme.RadiusSurface), Padding = new Thickness(Theme.Space3, Theme.Space2, Theme.Space3, Theme.Space3),
            Child = root, Width = PanelWidth,
        };
        // sombra de superfície (como a dos menus do Hub): um borrão escuro atrás do painel
        var shadow = new Border
        {
            Background = Theme.Brush("ShadowInk"), CornerRadius = new CornerRadius(Theme.RadiusSurface), Opacity = 0.5, IsHitTestVisible = false,
            Margin = new Thickness(ShadowPad, ShadowPad + 4, ShadowPad, ShadowPad - 4),
            Effect = new BlurEffect { Radius = 18, RenderingBias = RenderingBias.Performance },
        };
        _panel.Margin = new Thickness(ShadowPad);
        Content = new Grid { Children = { shadow, _panel } };

        _hover.Tick += (_, _) => { _hover.Stop(); SetExpanded(true); };
        _leave.Tick += (_, _) => { _leave.Stop(); if (!_panel.IsMouseOver) SetExpanded(false); };
        _panel.MouseEnter += (_, _) => { _leave.Stop(); if (!_expanded) _hover.Start(); };
        _panel.MouseLeave += (_, _) => { _hover.Stop(); if (_expanded) _leave.Start(); };

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            // TOOLWINDOW: fora do Alt+Tab; NOACTIVATE: não rouba o foco de quem está digitando
            SetWindowLongPtr(h, -20, new IntPtr(ex | 0x80 | 0x08000000));
        };
        Loaded += (_, _) => PlaceSaved();

        // os hooks chegam várias vezes por segundo com vários Claudes: junta e remonta no máximo a cada 0,7 s
        _soon = new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (_, _) => { _soon!.Stop(); Refresh(); }, Dispatcher) { IsEnabled = false };
        // o "há X min" e o "zera em" andam sozinhos
        _clock = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher);
        _hub.SessionChanged += OnSession;
        _hub.SessionRemoved += OnSession;
        PlanUsage.Changed += RefreshSoon;
        Closed += (_, _) =>
        {
            _soon.Stop(); _clock.Stop(); _hover.Stop(); _leave.Stop();
            _hub.SessionChanged -= OnSession;
            _hub.SessionRemoved -= OnSession;
            PlanUsage.Changed -= RefreshSoon;
        };
        PlanUsage.Poke();
        Refresh();
    }

    private void OnSession(AgentSession _) => Dispatcher.BeginInvoke(RefreshSoon);
    private void RefreshSoon() { if (!_soon.IsEnabled) _soon.Start(); }

    private double PanelWidth => (_expanded ? WideWidth : CompactWidth) + (_expanded ? UsageWide : UsageCompact);

    /// <summary>Abre ou fecha o detalhe (o autoteste chama direto, sem passar o mouse).</summary>
    internal void SetExpanded(bool on)
    {
        if (_expanded == on) return;
        _expanded = on;
        if (on) _home = new Point(Left, Top); // a posição de antes de abrir: é para lá que ele volta
        _panel.Width = PanelWidth;
        Refresh();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            // perto da borda direita, abrir empurra a janela para a esquerda; fechando, ela volta
            if (!on && _home is { } h) { Left = h.X; Top = h.Y; _home = null; }
            KeepOnScreen();
        });
    }

    /// <summary>Remonta o conteúdo; só troca o que mudou de fato, e a rolagem do detalhe fica onde estava.</summary>
    public void Refresh()
    {
        var usage = UsageView.Column(_expanded);
        string usageSig = UsageView.Signature(new object[] { usage });
        if (usageSig != _usageSig) { _usage.Child = usage; _usageSig = usageSig; }

        // os mesmos projetos que vão para o status.json: os que têm algum Claude rodando
        var projects = Config.Current.Projects
            .Select(p => (p, agents: (IReadOnlyList<AgentSession>)_hub.Of(p).Where(a => a.Running).OrderByDescending(a => a.Info.Orchestrator).ThenBy(a => a.Info.Created).ToList()))
            .Where(x => x.agents.Count > 0).ToList();
        if (projects.Count == 0) { Show(null, new[] { UsageView.Empty() }); return; }
        if (_expanded)
        {
            _scroll.MaxHeight = SystemParameters.WorkArea.Height * 0.7;
            Show(_scroll, projects.Select(x => UsageView.Card(x.p, x.agents, _open)).ToList());
        }
        else Show(null, projects.Select(x => UsageView.CompactRow(x.p, x.agents, _open)).ToList());
    }

    /// <summary>Com rolagem (detalhe): os cartões vão para a lista dentro dela. Sem: direto no corpo.</summary>
    private void Show(ScrollViewer? scroll, IReadOnlyList<UIElement> items)
    {
        if (scroll is not null)
        {
            if (_body.Children.Count != 1 || _body.Children[0] != scroll) { _body.Children.Clear(); _body.Tag = null; _body.Children.Add(scroll); _list.Tag = null; }
            UsageView.Replace(_list, items, scroll);
        }
        else
        {
            if (_body.Children.Count == 1 && _body.Children[0] == _scroll) { _body.Children.Clear(); _body.Tag = null; }
            UsageView.Replace(_body, items, null);
        }
    }

    // ---------------- posição ----------------

    private void PlaceSaved()
    {
        var s = Config.Current;
        Left = s.UsageWidgetLeft ?? SystemParameters.WorkArea.Right - CompactWidth - UsageCompact - 2 * ShadowPad - 16;
        Top = s.UsageWidgetTop ?? SystemParameters.WorkArea.Top + 48;
        KeepOnScreen();
    }

    private void KeepOnScreen()
    {
        double sw = SystemParameters.VirtualScreenWidth + SystemParameters.VirtualScreenLeft;
        double sh = SystemParameters.VirtualScreenHeight + SystemParameters.VirtualScreenTop;
        double w = ActualWidth > 0 ? ActualWidth : PanelWidth, h = ActualHeight > 0 ? ActualHeight : 80;
        Left = Math.Clamp(Left, SystemParameters.VirtualScreenLeft - ShadowPad, Math.Max(SystemParameters.VirtualScreenLeft, sw - w + ShadowPad));
        Top = Math.Clamp(Top, SystemParameters.VirtualScreenTop - ShadowPad, Math.Max(SystemParameters.VirtualScreenTop, sh - h + ShadowPad));
    }

    private void SavePosition()
    {
        Config.Current.UsageWidgetLeft = Math.Round(Left);
        Config.Current.UsageWidgetTop = Math.Round(Top);
        Config.Save();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
}
