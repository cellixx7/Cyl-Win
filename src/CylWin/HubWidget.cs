using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// O monitor do Claude Code fixado na tela: uma janelinha que fica por cima das outras (some em
/// tela cheia e jogos), arrastável pelo título, com uma linha por projeto. Passando o mouse por
/// 0,3 s ela abre o detalhe (orquestrador, consumo e trabalhadores); saiu, volta a ser compacta.
/// Não pega o foco de ninguém. A posição fica salva no config.json.
/// </summary>
internal sealed class HubWidget : Window
{
    private const double CompactWidth = 280, WideWidth = 380, UsageCompact = 161, UsageWide = 157;
    private readonly GlassBorder _panel;
    private readonly StackPanel _body = new();
    private readonly Decorator _usage = new();
    private readonly Action<HubProject> _open;
    private readonly Action _unpin;
    private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private bool _expanded, _hiddenForFullscreen;

    public HubWidget(Action<HubProject> open, Action unpin)
    {
        _open = open;
        _unpin = unpin;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Monitor do Claude Code";
        TextElement.SetFontFamily(this, Theme.UiFont);
        TextElement.SetFontSize(this, Theme.TextBody);
        TextElement.SetForeground(this, Theme.Brush("Text"));

        // título: arrasta a janela; à direita, desafixar
        var head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Margin = new Thickness(0, 0, 0, 6) };
        var unpinButton = new IconButton("X", 13, "Desafixar (o monitor volta a ficar só na barra)") { Width = 26, Height = 26, Padding = new Thickness(0) };
        unpinButton.Click += (_, _) => _unpin();
        DockPanel.SetDock(unpinButton, Dock.Right);
        head.Children.Add(unpinButton);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Mascot());
        title.Children.Add(new TextBlock { Text = "Claude Code", FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Text"), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(title);
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch { }
            SavePosition();
        };

        // os projetos à esquerda; o consumo do plano ao lado (se ligado)
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.Children.Add(_body);
        Grid.SetColumn(_usage, 1);
        main.Children.Add(_usage);

        var root = new StackPanel();
        root.Children.Add(head);
        root.Children.Add(main);
        _panel = new GlassBorder { Elevated = true, Padding = new Thickness(Theme.Space3, Theme.Space2, Theme.Space3, Theme.Space3), Child = root, Width = PanelWidth };
        Content = _panel;

        _hover.Tick += (_, _) => { _hover.Stop(); SetExpanded(true); };
        _leave.Tick += (_, _) => { _leave.Stop(); if (!IsMouseOver) SetExpanded(false); };
        MouseEnter += (_, _) => { _leave.Stop(); if (!_expanded) _hover.Start(); };
        MouseLeave += (_, _) => { _hover.Stop(); if (_expanded) _leave.Start(); };

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(h);
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            SetWindowLongPtr(h, -20, new IntPtr(ex | 0x08000000 /*NOACTIVATE: não rouba o foco*/));
            _ = new ShadowWindow(this, Theme.RadiusSurface);
        };
        Loaded += (_, _) => PlaceSaved();

        HubStatus.Changed += Refresh;
        ClaudeUsage.Changed += Refresh;
        Closed += (_, _) => { HubStatus.Changed -= Refresh; ClaudeUsage.Changed -= Refresh; ClaudeUsage.Stop(); };
        ClaudeUsage.Start(Dispatcher); // a cada 5 min enquanto o widget existir (e já agora)
        Refresh();
    }

    private double PanelWidth => (_expanded ? WideWidth : CompactWidth) + (ClaudeUsage.Enabled ? (_expanded ? UsageWide : UsageCompact) : 0);

    private static UIElement Mascot() => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse("F0 M2,0 H14 V8 H2 Z M4,2 H5 V4 H4 Z M11,2 H12 V4 H11 Z M0,4 H2 V6 H0 Z M14,4 H16 V6 H14 Z M3,8 H4 V10 H3 Z M5,8 H6 V10 H5 Z M10,8 H11 V10 H10 Z M12,8 H13 V10 H12 Z"),
        Fill = Theme.Brush("Claude"), Width = 16, Height = 10, Stretch = Stretch.Uniform, SnapsToDevicePixels = true,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0),
    };

    private void SetExpanded(bool on)
    {
        if (_expanded == on) return;
        _expanded = on;
        _panel.Width = PanelWidth;
        Refresh();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, KeepOnScreen);
    }

    /// <summary>Remonta o conteúdo (chamado quando o status.json muda e de 30 em 30 s para o "há X min").</summary>
    public void Refresh()
    {
        _usage.Child = ClaudeUsage.Enabled ? UsageView.Column(_expanded) : null;
        _body.Children.Clear();
        var projects = HubStatus.Projects;
        if (projects.Count == 0) { _body.Children.Add(HubView.Empty()); return; }
        if (_expanded)
        {
            var list = new StackPanel();
            foreach (var p in projects) list.Children.Add(HubView.Card(p, _open));
            _body.Children.Add(new ScrollViewer
            {
                Content = list, MaxHeight = SystemParameters.WorkArea.Height * 0.7,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
            });
        }
        else
            foreach (var p in projects) _body.Children.Add(HubView.CompactRow(p, _open));
    }

    /// <summary>Só para o autoteste: tira o painel da janela (para desenhar numa imagem).</summary>
    internal FrameworkElement TakePanel(bool expanded)
    {
        _expanded = expanded;
        _panel.Width = PanelWidth;
        Refresh();
        Content = null;
        return _panel;
    }

    /// <summary>Tela cheia ou jogo na frente: some; saiu, volta.</summary>
    public void SetFullscreen(bool fullscreen)
    {
        if (_hiddenForFullscreen == fullscreen) return;
        _hiddenForFullscreen = fullscreen;
        if (fullscreen) Hide();
        else { Show(); Topmost = false; Topmost = true; ClaudeUsage.Poke(); }
    }

    // ---------------- posição ----------------

    private void PlaceSaved()
    {
        double sw = SystemParameters.PrimaryScreenWidth;
        Left = Config.Num("hubWidgetLeft") ?? sw - CompactWidth - 24;
        Top = Config.Num("hubWidgetTop") ?? 64;
        KeepOnScreen();
    }

    private void KeepOnScreen()
    {
        double sw = SystemParameters.VirtualScreenWidth + SystemParameters.VirtualScreenLeft;
        double sh = SystemParameters.VirtualScreenHeight + SystemParameters.VirtualScreenTop;
        double w = ActualWidth > 0 ? ActualWidth : CompactWidth, h = ActualHeight > 0 ? ActualHeight : 80;
        Left = Math.Clamp(Left, SystemParameters.VirtualScreenLeft, Math.Max(SystemParameters.VirtualScreenLeft, sw - w));
        Top = Math.Clamp(Top, SystemParameters.VirtualScreenTop, Math.Max(SystemParameters.VirtualScreenTop, sh - h));
    }

    private void SavePosition()
    {
        Config.Put("hubWidgetLeft", Math.Round(Left));
        Config.Put("hubWidgetTop", Math.Round(Top));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
}
