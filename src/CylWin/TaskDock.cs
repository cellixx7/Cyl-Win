using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// A dock de baixo, no lugar da barra de tarefas do Windows: vidro igual ao da barra de cima,
/// Iniciar na ponta esquerda e os apps no centro (fixados + abertos, agrupados por app).
/// Desce/sobe como a de cima (borda de baixo da tela, brilho de 0,3 s); quando ela aparece a
/// barra de cima aparece junto, e as duas somem quando o mouse sai das duas.
///   clique: abre / traz para a frente / minimiza (várias janelas: alterna)
///   botão do meio: nova janela · botão direito: menu · mouse parado: prévia ao vivo
///   arrastar um fixado: muda a ordem
/// A lista se atualiza por eventos do Windows (janela criada, fechada, foco), sem ficar consultando.
/// </summary>
internal sealed class TaskDock : Window
{
    private const double DockHeight = 58, Gap = 6, Slack = 30, HideDelayMs = 500, EdgeGrip = 6;
    private const double ItemSize = 44, IconSize = 26;

    private readonly TopBar _bar;
    private readonly Border _shell;
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _start;
    private readonly Dictionary<string, Item> _byKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _runOrder = new();
    private List<AppWindows.Pin> _pins = new();

    private bool _shown;
    private DateTime _leftAt = DateTime.MaxValue;
    private DateTime? _revealStart;
    private RevealGlow? _glow;
    private bool _dirty = true;
    private bool _resizing, _dragging;

    private ThumbPreview? _preview;
    private Item? _previewItem;
    private DateTime _previewLeftAt = DateTime.MaxValue;

    private ContextMenu? _menu;
    private OutsideClick? _menuOutside;

    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private WinEventProc? _hookProc;
    private readonly List<IntPtr> _hooks = new();
    private DesktopCorner? _corner; // o cantinho "Mostrar a área de trabalho"
    private bool _fullscreen;

    public bool Shown => _shown;

    private sealed class Item
    {
        public required string Key;
        public required Button Button;
        public required Image Icon;
        public required Border Dot;
        public required Border Plate;
        public AppWindows.Pin? Pin;
        public string Spec = "";
        public string Name = "";
        public List<AppWindows.Win> Windows = new();
        public Point? DragStart;
    }

    public TaskDock(TopBar bar)
    {
        _bar = bar;
        Theme.AccentChanged += () => { _glow?.Close(); _glow = null; }; // o brilho guarda a cor: refaz com a nova
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Height = DockHeight;
        Width = 300;
        FontFamily = Theme.UiFont;
        FontSize = Theme.TextBody;
        Foreground = Theme.Brush("Text");

        // Iniciar: botão roxo com o texto (e os quatro quadradinhos em traço)
        var startContent = new StackPanel { Orientation = Orientation.Horizontal };
        startContent.Children.Add(LineIcon.Of("Grid", 15));
        startContent.Children.Add(new TextBlock { Text = "Iniciar", FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        _start = new Button
        {
            Style = (Style)FindResource("PlayButton"), Content = startContent, Width = double.NaN, Height = 40,
            Padding = new Thickness(12, 0, 14, 0), ToolTip = "Abrir o menu Iniciar do Windows",
        };
        _start.Click += (_, _) => OpenStart();

        var sep = new Border { Width = 1, Height = 28, Background = Theme.Brush("Line"), Margin = new Thickness(8, 0, 6, 0) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(sep, 1);
        Grid.SetColumn(_items, 2);
        grid.Children.Add(_start);
        grid.Children.Add(sep);
        grid.Children.Add(_items);

        _shell = new GlassBorder { Padding = new Thickness(9, 0, 9, 0), Child = grid };
        Content = _shell;

        _items.AllowDrop = true;
        _items.Background = Brushes.Transparent;
        _items.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("CylDockPin") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        _items.Drop += Items_Drop;

        _debounce.Tick += (_, _) => { _debounce.Stop(); if (_shown) Refresh(); else _dirty = true; };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.EnableBlur(hwnd);
            _ = new ShadowWindow(this, Theme.RadiusSurface); // sombra suave, segue a dock
            // (Explorer reiniciado / resolução mudou: quem esconde a barra de novo é o TaskbarHider)
        };
        SizeChanged += (_, _) => Shape();
        SetupResize();
        Closed += (_, _) => { foreach (var h in _hooks) UnhookWinEvent(h); _hooks.Clear(); ClosePreview(); _corner?.Close(); };
    }

    // ---------------- começo ----------------

    public void Start()
    {
        // primeira vez: traz os fixados da barra do Windows
        if (Config.DockPinned is null) Config.DockPinned = AppWindows.WindowsPinned();
        LoadPins();
        Top = HiddenTop;
        Show();
        Refresh();
        HookEvents();
        TaskbarHider.Hide();
        ApplyDesktopCorner(Config.ShowDesktopCorner, save: false);
    }

    /// <summary>Liga ou desliga o cantinho "Mostrar a área de trabalho" (canto de baixo à direita).</summary>
    public void ApplyDesktopCorner(bool show, bool save = true)
    {
        if (save) Config.Put("showDesktopCorner", show);
        if (show && _corner is null)
        {
            _corner = new DesktopCorner();
            _corner.Start();
            if (_fullscreen) _corner.SetFullscreen(true);
        }
        else if (!show && _corner is not null)
        {
            _corner.Close();
            _corner = null;
        }
    }

    private double ScreenW => SystemParameters.PrimaryScreenWidth;
    private double ScreenH => SystemParameters.PrimaryScreenHeight;
    private double ShownTop => ScreenH - DockHeight - Gap;
    private double HiddenTop => ScreenH + 4;

    private void LoadPins()
    {
        _pins = (Config.DockPinned ?? new()).Where(s => s.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase) || System.IO.File.Exists(s))
            .Select(AppWindows.ResolvePin).ToList();
    }

    // ---------------- eventos do Windows ----------------

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    private void HookEvents()
    {
        _hookProc = OnWinEvent;
        foreach (var (min, max) in new (uint, uint)[] { (0x0003, 0x0003), (0x0016, 0x0017), (0x8000, 0x8003), (0x800C, 0x800C), (0x8017, 0x8018) })
        {
            var h = SetWinEventHook(min, max, IntPtr.Zero, _hookProc, 0, 0, 0x0000 /*OUTOFCONTEXT*/ | 0x0002 /*SKIPOWNPROCESS*/);
            if (h != IntPtr.Zero) _hooks.Add(h);
        }
    }

    private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        // criar/mostrar/esconder de janelas filhas não interessa
        if (ev is >= 0x8000 and <= 0x8003 or 0x800C && GetAncestor(hwnd, 2 /*GA_ROOT*/) is var root && root != IntPtr.Zero && root != hwnd) return;
        if (!_shown) { _dirty = true; return; }
        _debounce.Stop();
        _debounce.Start();
    }

    // ---------------- lista ----------------

    /// <summary>Monta a lista: fixados na ordem, depois os abertos (na ordem em que apareceram).</summary>
    private void Refresh()
    {
        _dirty = false;
        var wins = AppWindows.List();
        var fg = AppWindows.Foreground();
        var desired = new List<(string key, AppWindows.Pin? pin, List<AppWindows.Win> windows)>();

        var free = new List<AppWindows.Win>(wins);
        foreach (var pin in _pins)
        {
            var mine = free.Where(pin.Matches).ToList();
            foreach (var w in mine) free.Remove(w);
            desired.Add(("pin:" + pin.Spec, pin, mine));
        }
        foreach (var g in free.GroupBy(w => w.Aumid ?? w.Exe ?? w.Handle.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            string key = "run:" + g.Key;
            if (!_runOrder.Contains(key, StringComparer.OrdinalIgnoreCase)) _runOrder.Add(key);
        }
        var runKeys = free.Select(w => "run:" + (w.Aumid ?? w.Exe ?? w.Handle.ToString())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _runOrder.RemoveAll(k => !runKeys.Contains(k));
        foreach (var key in _runOrder)
            desired.Add((key, null, free.Where(w => string.Equals("run:" + (w.Aumid ?? w.Exe ?? w.Handle.ToString()), key, StringComparison.OrdinalIgnoreCase)).ToList()));

        // reaproveita os botões que já existem (não perde o hover) e põe na ordem certa
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < desired.Count; i++)
        {
            var (key, pin, windows) = desired[i];
            keep.Add(key);
            if (!_byKey.TryGetValue(key, out var item))
            {
                var first = windows.FirstOrDefault();
                string spec = pin?.Spec ?? (first is null ? "" : AppWindows.SpecFor(first) ?? "");
                item = NewItem(key, spec, pin?.Name ?? (first is null ? "" : AppWindows.NameFor(first)));
                item.Pin = pin;
                _byKey[key] = item;
            }
            item.Windows = windows;
            bool running = windows.Count > 0;
            bool active = windows.Any(w => w.Handle == fg);
            // ativo: placa 9% com borda 14% e traço roxo largo · aberto: traço curto branco 45% · fechado: ícone apagado
            item.Plate.Background = active ? Theme.Brush("FillHover") : Brushes.Transparent;
            item.Plate.BorderBrush = active ? Theme.Brush("LineStrong") : Brushes.Transparent;
            item.Dot.Visibility = running ? Visibility.Visible : Visibility.Hidden;
            item.Dot.Width = active ? 18 : windows.Count > 1 ? 10 : 6;
            item.Dot.Background = Theme.Brush(active ? "Accent" : "Running");
            item.Icon.Opacity = running ? 1 : 0.6;
            string name = item.Name.Length > 0 ? item.Name : "App";
            item.Button.ToolTip = running ? null : $"{name} · clique para abrir";

            int at = _items.Children.IndexOf(item.Button);
            if (at != i)
            {
                if (at >= 0) _items.Children.RemoveAt(at);
                _items.Children.Insert(Math.Min(i, _items.Children.Count), item.Button);
            }
        }
        foreach (var key in _byKey.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            _items.Children.Remove(_byKey[key].Button);
            if (_previewItem == _byKey[key]) ClosePreview();
            _byKey.Remove(key);
        }
        FitWidth();
    }

    private Item NewItem(string key, string spec, string name)
    {
        var icon = new Image { Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform, Source = spec.Length > 0 ? AppWindows.Icon(spec) : null };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var dot = new Border { Height = 3, Width = 6, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
        var plate = new Border { CornerRadius = new CornerRadius(Theme.RadiusItem), BorderThickness = new Thickness(1) };
        var grid = new Grid { Width = ItemSize, Height = ItemSize };
        grid.Children.Add(plate);
        grid.Children.Add(icon);
        grid.Children.Add(dot);
        var button = new Button { Style = (Style)FindResource("BarButton"), Content = grid, Height = ItemSize, Width = ItemSize, Padding = new Thickness(0), Margin = new Thickness(2, 0, 2, 0) };
        ToolTipService.SetPlacement(button, System.Windows.Controls.Primitives.PlacementMode.Top);
        ToolTipService.SetInitialShowDelay(button, 250);
        var item = new Item { Key = key, Button = button, Icon = icon, Dot = dot, Plate = plate, Spec = spec, Name = name };

        button.Click += (_, _) => ItemClick(item);
        button.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { if (item.Spec.Length > 0) AppWindows.Launch(item.Spec); e.Handled = true; } };
        button.MouseRightButtonUp += (_, e) => { ShowMenu(item); e.Handled = true; };
        // mouse parado: a prévia das janelas (fechado, só a dica com o nome)
        _bar.HoverOpen(button, () => { if (item.Windows.Count > 0) OpenPreview(item); });

        // arrastar um fixado muda a ordem
        button.PreviewMouseLeftButtonDown += (_, e) => item.DragStart = item.Pin is null ? null : e.GetPosition(this);
        button.PreviewMouseMove += (_, e) =>
        {
            if (item.DragStart is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
            if (Math.Abs(e.GetPosition(this).X - s.X) < 8) return;
            item.DragStart = null;
            ClosePreview();
            _dragging = true;
            try { DragDrop.DoDragDrop(button, new DataObject("CylDockPin", item.Key), DragDropEffects.Move); }
            finally { _dragging = false; }
        };
        return item;
    }

    private void Items_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("CylDockPin") is not string key || !_byKey.TryGetValue(key, out var item) || item.Pin is null) return;
        // a posição pelo X do mouse, entre os fixados
        double x = e.GetPosition(_items).X;
        var pinned = _pins.Select(p => _byKey.TryGetValue("pin:" + p.Spec, out var it) ? it : null).Where(it => it is not null).ToList();
        int target = pinned.Count(it => it != item && it!.Button.TranslatePoint(new Point(it.Button.ActualWidth / 2, 0), _items).X < x);
        var specs = _pins.Select(p => p.Spec).ToList();
        specs.Remove(item.Pin.Spec);
        specs.Insert(Math.Clamp(target, 0, specs.Count), item.Pin.Spec);
        Config.DockPinned = specs;
        LoadPins();
        Refresh();
    }

    // ---------------- ações ----------------

    private void ItemClick(Item item)
    {
        ClosePreview();
        var wins = item.Windows;
        if (wins.Count == 0) { if (item.Spec.Length > 0) AppWindows.Launch(item.Spec); return; }
        var fg = AppWindows.Foreground();
        int i = wins.FindIndex(w => w.Handle == fg);
        if (wins.Count == 1)
        {
            if (i == 0 && !wins[0].Minimized) AppWindows.Minimize(wins[0].Handle);
            else AppWindows.Activate(wins[0].Handle);
        }
        else AppWindows.Activate(wins[(i + 1) % wins.Count].Handle); // várias: vai para a próxima
        _debounce.Stop();
        _debounce.Start();
    }

    private void OpenStart()
    {
        ClosePreview();
        keybd_event(0x5B /*VK_LWIN*/, 0, 0, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x2 /*KEYUP*/, UIntPtr.Zero);
    }

    private void TogglePin(Item item)
    {
        var specs = (Config.DockPinned ?? new()).ToList();
        if (item.Pin is not null) specs.RemoveAll(s => string.Equals(s, item.Pin.Spec, StringComparison.OrdinalIgnoreCase));
        else if (item.Spec.Length > 0 && !specs.Contains(item.Spec, StringComparer.OrdinalIgnoreCase)) specs.Add(item.Spec);
        Config.DockPinned = specs;
        LoadPins();
        // a chave muda (pin:/run:): recria
        _items.Children.Remove(item.Button);
        _byKey.Remove(item.Key);
        Refresh();
    }

    private void ShowMenu(Item item)
    {
        ClosePreview();
        _menuOutside?.Stop();
        _menu = new ContextMenu { PlacementTarget = item.Button, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, VerticalOffset = Theme.MenuPad - 8 };
        MenuItem Entry(string text, string glyph, Action click)
        {
            var mi = new MenuItem { Header = text, Icon = LineIcon.Of(glyph, 16) };
            mi.Click += (_, _) => click();
            return mi;
        }

        foreach (var w in item.Windows.Take(10))
        {
            var win = w;
            var title = w.Title.Length > 60 ? w.Title[..57] + "…" : w.Title;
            _menu.Items.Add(Entry(title, w.Minimized ? "Minus" : "Window", () => AppWindows.Activate(win.Handle)));
        }
        if (item.Windows.Count > 0) _menu.Items.Add(new Separator());

        if (item.Spec.Length > 0)
            _menu.Items.Add(Entry(item.Windows.Count > 0 ? "Abrir nova janela" : $"Abrir {item.Name}", "Plus", () => AppWindows.Launch(item.Spec)));
        if (item.Spec.Length > 0)
            _menu.Items.Add(Entry(item.Pin is null ? "Fixar na dock" : "Desafixar da dock", item.Pin is null ? "Pin" : "X", () => TogglePin(item)));
        if (item.Windows.Count == 1)
            _menu.Items.Add(Entry("Fechar janela", "X", () => AppWindows.Close(item.Windows[0].Handle)));
        else if (item.Windows.Count > 1)
            _menu.Items.Add(Entry($"Fechar todas as janelas ({item.Windows.Count})", "X", () => { foreach (var w in item.Windows) AppWindows.Close(w.Handle); }));

        var menu = _menu;
        _menuOutside = new OutsideClick(p => TopBar.Inside(menu, p), () => menu.IsOpen = false);
        menu.Opened += (_, _) => _menuOutside.Start();
        menu.Closed += (_, _) => { _menuOutside?.Stop(); _menu = null; };
        menu.IsOpen = true;
    }

    // ---------------- prévia ----------------

    private void OpenPreview(Item item)
    {
        if (_dragging || _menu is not null) return;
        ClosePreview();
        var dpi = VisualTreeHelper.GetDpi(this);
        var p = item.Button.PointToScreen(new Point(0, 0));
        var anchor = new Rect(p.X / dpi.DpiScaleX, Top, item.Button.ActualWidth, item.Button.ActualHeight);
        _preview = new ThumbPreview(anchor, item.Name, item.Windows, item.Icon.Source,
            h => { ClosePreview(); AppWindows.Activate(h); },
            h =>
            {
                AppWindows.Close(h);
                // tira o cartão: reabre a prévia sem a janela que fechou
                var rest = item.Windows.Where(w => w.Handle != h).ToList();
                item.Windows = rest;
                if (rest.Count > 0) OpenPreview(item); else ClosePreview();
            });
        _previewItem = item;
        _previewLeftAt = DateTime.MaxValue;
        _preview.Show();
    }

    private void ClosePreview()
    {
        _preview?.Close();
        _preview = null;
        _previewItem = null;
    }

    // ---------------- mostrar / esconder ----------------

    /// <summary>O mouse está na dock (ou na prévia/menu dela)?</summary>
    public bool MouseNear(double x, double y) =>
        _shown && (x >= Left - Slack && x <= Left + Width + Slack && y >= ShownTop - Slack
                   || _preview?.IsMouseOver == true || _menu is not null || _dragging || _resizing);

    /// <summary>
    /// Chamado pela barra de cima a cada 80 ms. <paramref name="topNear"/>: o mouse está na barra
    /// de cima (as duas ficam enquanto o mouse estiver em qualquer uma).
    /// </summary>
    public void CheckMouse(double x, double y, bool fullscreen, bool topNear, bool pinned)
    {
        _fullscreen = fullscreen;
        _corner?.SetFullscreen(fullscreen);
        if (fullscreen)
        {
            if (_revealStart is not null) { _revealStart = null; _glow?.FadeOut(); }
            if (_shown) SlideTo(false);
            return;
        }
        if (_dirty && _shown) Refresh();

        if (!_shown)
        {
            if (pinned) { SlideTo(true); return; }
            int delay = Config.RevealDelayMs;
            if (y >= ScreenH - 1)
            {
                if (delay <= 0) { Reveal(); return; }
                if (_revealStart is null)
                {
                    _revealStart = DateTime.Now;
                    _glow ??= new RevealGlow(Width, bottom: true);
                    _glow.Width = Width;
                    _glow.Charge(Left, delay);
                }
                else if ((DateTime.Now - _revealStart.Value).TotalMilliseconds >= delay) Reveal();
            }
            else if (_revealStart is not null) { _revealStart = null; _glow?.FadeOut(); }
            return;
        }

        // prévia: fecha quando o mouse sai do ícone e dela
        if (_preview is not null)
        {
            bool over = _preview.IsMouseOver || _previewItem?.Button.IsMouseOver == true;
            if (over) _previewLeftAt = DateTime.MaxValue;
            else if (_previewLeftAt == DateTime.MaxValue) _previewLeftAt = DateTime.Now;
            else if ((DateTime.Now - _previewLeftAt).TotalMilliseconds > 300) ClosePreview();
        }

        if (pinned || MouseNear(x, y) || topNear) { _leftAt = DateTime.MaxValue; return; }
        if (_leftAt == DateTime.MaxValue) _leftAt = DateTime.Now;
        else if ((DateTime.Now - _leftAt).TotalMilliseconds > HideDelayMs) SlideTo(false);
    }

    /// <summary>A dock desceu pelo mouse: a barra de cima vem junto.</summary>
    private void Reveal()
    {
        SlideTo(true);
        _bar.RevealFromDock();
    }

    public void SlideTo(bool show)
    {
        if (_shown == show) return;
        _shown = show;
        _revealStart = null;
        _leftAt = DateTime.MaxValue;
        if (show)
        {
            if (_dirty) Refresh();
            _glow ??= new RevealGlow(Width, bottom: true);
            _glow.Width = Width;
            _glow.Hold(Left, new WindowInteropHelper(this).Handle);
        }
        else
        {
            _glow?.FadeOut();
            ClosePreview();
            if (_menu is not null) _menu.IsOpen = false;
        }
        BeginAnimation(TopProperty, new DoubleAnimation
        {
            To = show ? ShownTop : HiddenTop,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
        });
    }

    /// <summary>Fixada (alfinete da barra de cima): a dock fica e as janelas maximizadas param acima dela.</summary>
    public void SetPinned(bool pinned)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        TaskbarHider.BottomReserve = pinned ? (int)Math.Round((DockHeight + Gap * 2) * dpi.DpiScaleY) : 0;
        TaskbarHider.EnsureHidden();
        if (pinned) SlideTo(true);
    }

    // ---------------- largura ----------------

    /// <summary>Do tamanho do conteúdo, ou maior se você esticou pelas bordas (fica centralizada).</summary>
    private void FitWidth()
    {
        _shell.Measure(new Size(double.PositiveInfinity, DockHeight));
        double content = Math.Ceiling(_shell.DesiredSize.Width) + 2;
        double w = Math.Max(content, Config.DockWidth ?? 0);
        SetWidth(w);
    }

    private void SetWidth(double w)
    {
        Width = Math.Clamp(Math.Round(w), 120, ScreenW - 16);
        Left = (ScreenW - Width) / 2;
        Shape();
        if (_glow is not null) { _glow.Width = Width; _glow.Left = Left; }
    }

    private void Shape()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        Native.RoundCorners(hwnd, (int)Math.Round(Width * dpi.DpiScaleX), (int)Math.Round(Height * dpi.DpiScaleY), (int)Math.Round(Theme.RadiusSurface * dpi.DpiScaleX));
    }

    private void SetupResize()
    {
        bool OnEdge(Point p) => p.X <= EdgeGrip || p.X >= ActualWidth - EdgeGrip;
        PreviewMouseMove += (_, e) =>
        {
            if (_resizing)
            {
                Native.GetCursorPos(out var c);
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                _shell.Measure(new Size(double.PositiveInfinity, DockHeight));
                SetWidth(Math.Max(_shell.DesiredSize.Width + 2, 2 * Math.Abs(c.X / scale - ScreenW / 2)));
                e.Handled = true;
                return;
            }
            Cursor = OnEdge(e.GetPosition(this)) ? Cursors.SizeWE : null;
        };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!OnEdge(e.GetPosition(this))) return;
            _resizing = true;
            ClosePreview();
            CaptureMouse();
            e.Handled = true;
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_resizing) return;
            _resizing = false;
            ReleaseMouseCapture();
            _shell.Measure(new Size(double.PositiveInfinity, DockHeight));
            Config.DockWidth = Width <= _shell.DesiredSize.Width + 4 ? null : Width; // voltou ao mínimo: segue o conteúdo
            e.Handled = true;
        };
        MouseLeave += (_, _) => { if (!_resizing) Cursor = null; };
    }

    public void ResetWidth()
    {
        Config.DockWidth = null;
        FitWidth();
    }

    /// <summary>Largura escolhida na tela de configurações (null = do tamanho do conteúdo). Grava e aplica na hora.</summary>
    public void ApplyWidth(double? width, bool save = true)
    {
        if (save) Config.DockWidth = width;
        _shell.Measure(new Size(double.PositiveInfinity, DockHeight));
        SetWidth(Math.Max(Math.Ceiling(_shell.DesiredSize.Width) + 2, width ?? 0));
    }

    /// <summary>Para a tela de configurações: a menor largura (a do conteúdo) e a maior possível.</summary>
    public (double min, double max) WidthRange()
    {
        _shell.Measure(new Size(double.PositiveInfinity, DockHeight));
        return (Math.Ceiling(_shell.DesiredSize.Width) + 2, ScreenW - 16);
    }

    // ---------------- Win32 ----------------

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
