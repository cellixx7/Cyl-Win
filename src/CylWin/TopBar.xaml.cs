using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// A barra de vidro do topo. Fica escondida acima da tela e desce quando o
/// mouse encosta na borda de cima. Passando o mouse em "Cyl" abre o modal do PC;
/// no ícone de som abre o volume, e clicando nele abre o mixer por app.
/// </summary>
public partial class TopBar : Window
{
    private const double ShownTop = 6;      // distância da borda quando visível
    private const double HideDelayMs = 500; // espera antes de esconder
    private const double Slack = 30;        // folga em volta da barra antes de esconder

    private static readonly CultureInfo PtBr = new("pt-BR");

    // Tudo que pesa é criado só quando é usado pela primeira vez.
    private SystemStats? _stats;
    private AudioCore? _audio;
    private SpotifyMedia? _media;

    private readonly DispatcherTimer _mouseTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private readonly DispatcherTimer _fullTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _fullscreen;
    private int _hoverDelayMs = 300;
    private int _revealDelayMs = 300;
    private DateTime? _revealStart;
    private RevealGlow? _glow;

    private bool _shown = true;
    private bool _pinned;
    private TaskDock? _dock;
    private DateTime _leftAt = DateTime.MaxValue;
    private int _ticks;

    private (TextBlock value, ScaleTransform fill) _cpu, _temp, _gpu, _ram, _diskC, _diskD;

    private readonly List<HoverPopup> _popups = new();
    private HoverPopup? _pc, _vol, _mixer;

    public TopBar()
    {
        InitializeComponent();

        PcPopup.Child = null;
        PcPopup.Child = GlassBorder.WithShadow(PcPanel); // sombra suave por baixo
        PcPopup.VerticalOffset -= Theme.ShadowPad;
        _pc = new HoverPopup(PcPopup, PcButton, PcPanel, 300);
        _popups.Add(_pc);
        HoverOpen(PcButton, OpenPcPopup);
        HoverOpen(VolButton, () => { if (_mixer?.Popup.IsOpen != true) OpenVolumePopup(); });
        SetupSpotifyPopup();
        VolButton.MouseWheel += (_, e) => NudgeVolume(e.Delta > 0 ? 2 : -2);

        _mouseTimer.Tick += (_, _) => CheckMouse();
        _clockTimer.Tick += (_, _) => Tick();

        SourceInitialized += OnSourceInitialized;
        Loaded += async (_, _) =>
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = ShownTop;
            _audio = new AudioCore(); // leve: só o ícone de som usa no começo
            Config.EnsureFile();
            SetPinned(Config.Pinned, save: false);
            if (Config.BarWidth is { } w) SetBarWidth(w);
            SetupResize();
            // a agenda só roda em segundo plano se o usuário colou um link do Google Agenda
            if (GoogleCalendar.LoggedIn || GoogleCalendar.Expired || Config.GoogleIcsUrls.Count > 0) { _agenda = new Agenda(); _ = RefreshAgendaAsync(); }
            // internet voltou: sincroniza a agenda na hora
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, e) =>
            {
                if (e.IsAvailable) Dispatcher.BeginInvoke(() =>
                {
                    if (_agenda?.Configured == true) _ = RefreshAgendaAsync(force: true);
                    _ = RefreshWeatherAsync(force: true);
                });
            };
            SetupTray();
            _notifs = new WinNotifications();
            _ = UpdateBellAsync();
            Tick();
            _hoverDelayMs = Config.HoverDelayMs;
            NetButton.Visibility = Config.ShowNetworkIcon ? Visibility.Visible : Visibility.Collapsed;
            _revealDelayMs = Config.RevealDelayMs;
            _fullTimer.Tick += (_, _) => _fullscreen = Native.ForegroundIsFullscreen(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            _fullTimer.Start();
            _mouseTimer.Start();
            _clockTimer.Start();
            // começa visível por 3 s (para dar para ver que abriu) e depois some se o mouse não estiver nela
            _leftAt = DateTime.Now.AddMilliseconds(3000 - HideDelayMs);
            if (Config.WeatherEnabled) SetupWeather();
            SetupMenu();
            SetupClaude();
            _dock = new TaskDock(this); // a dock de baixo (e esconde a barra do Windows)
            _dock.Start();
            TaskbarHider.StartHeartbeat(); // sinal de vida: travou por 10 s, o vigia devolve a barra do Windows
            _dock.SetPinned(_pinned);
            TaskbarItem.IsChecked = Config.HideWindowsTaskbar;
            GlowHold(); // a barra começa à vista
            if (Environment.GetCommandLineArgs().Contains(SelfUpdate.UpdatedArg))
                ShowStatus($"Atualizado para {SelfUpdate.Version}", 3);

            _media = new SpotifyMedia();
            _media.Changed += () => Dispatcher.BeginInvoke(UpdatePlayer);
            await _media.StartAsync();
            UpdatePlayer();

            // depois que tudo carregou, devolve ao Windows a memória da inicialização
            var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            // (forçado: a barra escondendo logo no começo já gastou a vez dos 30 s, e aí essa era pulada)
            once.Tick += (_, _) => { once.Stop(); Native.TrimMemory(force: true); };
            once.Start();
            var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            later.Tick += (_, _) => { later.Stop(); Native.TrimMemory(force: true); MemoryReport.Write(); };
            later.Start();
        };
        Closed += (_, _) => _stats?.Dispose();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(hwnd);
        Native.EnableBlur(hwnd);

        ApplyShape();
        // a sombra suave por baixo da barra (janela à parte, segue a barra)
        var shadow = new ShadowWindow(this, Theme.RadiusSurface);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, shadow.Sync);
    }

    private void ApplyShape()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        Native.RoundCorners(hwnd,
            (int)Math.Round(Width * dpi.DpiScaleX),
            (int)Math.Round(Height * dpi.DpiScaleY),
            (int)Math.Round(Theme.RadiusSurface * dpi.DpiScaleX));
    }

    // ---------------- largura da barra (você estica pelas bordas) ----------------

    private const double DefaultWidth = 760;
    private const double MinBarWidth = 300;  // Cyl + capinha do Spotify + setinha + data e hora
    private const double EdgeGrip = 6;     // largura da "pega" nas bordas
    private bool _resizing;

    private double MaxBarWidth => SystemParameters.PrimaryScreenWidth - 8 - 2 * BoxSpace; // sobra lugar para a caixinha do clima

    /// <summary>Muda a largura mantendo a barra centralizada (cresce igual para os dois lados).</summary>
    private void SetBarWidth(double width)
    {
        Width = Math.Clamp(Math.Round(width), MinBarWidth, MaxBarWidth);
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        ApplyShape();
        if (_glow is not null) { _glow.Width = Width; _glow.Left = Left; }
        PlaceBox();
        FitBar();
    }

    private void SetupResize()
    {
        bool OnEdge(Point p) => p.X <= EdgeGrip || p.X >= ActualWidth - EdgeGrip;

        PreviewMouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (_resizing)
            {
                // a distância do mouse até o centro da tela é metade da largura
                Native.GetCursorPos(out var c);
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                double center = SystemParameters.PrimaryScreenWidth / 2;
                SetBarWidth(2 * Math.Abs(c.X / scale - center));
                e.Handled = true;
                return;
            }
            Cursor = OnEdge(p) ? Cursors.SizeWE : null;
        };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!OnEdge(e.GetPosition(this))) return;
            _resizing = true;
            foreach (var hp in _popups) if (hp.Popup.IsOpen) Close(hp);
            CaptureMouse();
            e.Handled = true;
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_resizing) return;
            _resizing = false;
            ReleaseMouseCapture();
            Config.BarWidth = Width;
            e.Handled = true;
        };
        MouseLeave += (_, _) => { if (!_resizing) Cursor = null; };
    }

    private void ResetWidth_Click(object sender, RoutedEventArgs e)
    {
        SetBarWidth(DefaultWidth);
        Config.BarWidth = null;
    }

    // ---------------- mostrar / esconder ----------------

    private void CheckMouse()
    {
        if (_trayDragging) { _leftAt = DateTime.MaxValue; return; } // arrastando um ícone da bandeja: nada fecha

        // jogo ou vídeo em tela cheia: a barra some e não desce, nem fixada
        if (_fullscreen)
        {
            if (_revealStart is not null) { _revealStart = null; GlowFadeOut(); }
            if (_shown) SlideTo(false);
            _dock?.CheckMouse(0, 0, true, false, _pinned);
            return;
        }
        if (!Native.GetCursorPos(out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double x = p.X / dpi.DpiScaleX;
        double y = p.Y / dpi.DpiScaleY;

        bool nearBar = x >= Left - Slack && x <= Left + Width + BoxSpace + Slack && y <= ShownTop + Height + Slack;
        bool dockNear = _dock?.MouseNear(x, y) == true;

        if (!_shown)
        {
            _dock?.CheckMouse(x, y, false, false, _pinned);
            if (_pinned) { SlideTo(true); return; } // fixada (por exemplo, ao sair da tela cheia)

            // encostou na borda de cima: o brilho "carrega" e, completando, a barra desce
            if (y <= 1)
            {
                if (_revealDelayMs <= 0) { SlideTo(true); return; }
                if (_revealStart is null)
                {
                    _revealStart = DateTime.Now;
                    GlowCharge();
                }
                else if ((DateTime.Now - _revealStart.Value).TotalMilliseconds >= _revealDelayMs)
                    SlideTo(true);
            }
            else if (_revealStart is not null)
            {
                _revealStart = null;
                GlowFadeOut();
            }
            return;
        }

        // popups: fecham quando o mouse sai do botão e do próprio popup
        bool overPopup = false;
        foreach (var hp in _popups)
        {
            if (!hp.Popup.IsOpen) continue;
            bool over = hp.Anchor.IsMouseOver || hp.Panel.IsMouseOver || hp.Panel.IsMouseCaptureWithin;
            overPopup |= hp.Panel.IsMouseOver || hp.Panel.IsMouseCaptureWithin;
            if (over) hp.LeftAt = DateTime.MaxValue;
            else if (hp.LeftAt == DateTime.MaxValue) hp.LeftAt = DateTime.Now;
            else if ((DateTime.Now - hp.LeftAt).TotalMilliseconds > hp.CloseMs) Close(hp);
        }

        bool topNear = nearBar || overPopup || Bar.ContextMenu.IsOpen || CodeOpen;
        _dock?.CheckMouse(x, y, false, topNear, _pinned);
        // as duas barras andam juntas: a de cima fica enquanto o mouse estiver na dock
        if (_pinned || topNear || dockNear)
        {
            _leftAt = DateTime.MaxValue;
            return;
        }

        if (_leftAt == DateTime.MaxValue) _leftAt = DateTime.Now;
        else if ((DateTime.Now - _leftAt).TotalMilliseconds > HideDelayMs) SlideTo(false);
    }

    /// <summary>A dock de baixo apareceu pelo mouse: a de cima desce junto.</summary>
    internal void RevealFromDock()
    {
        if (_fullscreen) return;
        if (!_shown) SlideTo(true);
        _leftAt = DateTime.MaxValue;
    }

    /// <summary>Mostra a barra por 3 s (usado quando o .exe é aberto de novo).</summary>
    public void ShowForAWhile()
    {
        if (_fullscreen) return;
        if (!_shown) SlideTo(true);
        _leftAt = DateTime.Now.AddMilliseconds(3000 - HideDelayMs);
    }

    private void SlideTo(bool show)
    {
        _shown = show;
        _revealStart = null;
        // o brilho do topo fica aceso enquanto a barra está à vista e some junto com ela
        if (show) GlowHold();
        else GlowFadeOut();
        _leftAt = DateTime.MaxValue;
        if (!show)
        {
            foreach (var hp in _popups) if (hp.Popup.IsOpen) hp.Popup.IsOpen = false;
            CloseCode();
            Native.TrimMemory();
        }

        var anim = new DoubleAnimation
        {
            To = show ? ShownTop : -Height - 4,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
        };
        BeginAnimation(TopProperty, anim);
        if (BoxOn) _box!.Slide(anim.To!.Value, show);
    }

    private static void Open(HoverPopup hp)
    {
        hp.LeftAt = DateTime.MaxValue;
        // centraliza o popup embaixo do botão
        hp.Popup.HorizontalOffset = (hp.Anchor.ActualWidth - hp.Panel.Width) / 2 - Theme.ShadowPad;
        hp.Popup.IsOpen = true;
    }

    private static void Close(HoverPopup hp)
    {
        hp.Popup.IsOpen = false;
        Native.TrimMemory();
    }

    // ---------------- relógio e números ----------------

    private void Tick()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm", PtBr);
        DateText.Text = now.ToString("ddd d MMM", PtBr).Replace(".", "");

        if (_ticks++ % 5 == 0 && NetButton.Visibility == Visibility.Visible) // a rede muda pouco: confere a cada 5 s
        {
            NetIcon.Text = SystemStats.IsWifi() ? "" : "";
            NetIcon.Opacity = SystemStats.IsOnline() ? 1 : 0.4;
        }

        UpdateVolumeIcon();

        // só mede o hardware quando o modal está aberto: o Cyl Win fica leve
        if (PcPopup.IsOpen) RefreshStats();

        if (_cal?.Popup.IsOpen == true) UpdateCalendarClock();
        if (_ticks % 2 == 0 && !_updating && SelfUpdate.Ready()) BeginSelfUpdate();
        if (_statusUntil != default && DateTime.Now > _statusUntil) { _statusUntil = default; DateText.Foreground = Brush("InkSoft"); }
        else if (_statusUntil != default) DateText.Text = _statusText;
        if (_ticks % 2 == 0) FitBar(); // o que cabe na barra (música mudou, ícones mudaram)
        if (_ticks % 15 == 0) _ = UpdateBellAsync();
        // bandeja: com a gaveta aberta, a cada 2 s; fechada, só os fixados, a cada 10 s
        if (_tray?.Popup.IsOpen == true ? _ticks % 2 == 0 : _ticks % 10 == 0 && TrayPinnedPanel.Children.Count + Config.TrayPinned.Count > 0)
            RefreshTray();
        if (_agenda is not null && _ticks % 60 == 0) _ = RefreshAgendaAsync();
        TaskbarHider.Check(); // a barra do Windows voltou sozinha? esconde de novo
        if (_ticks % 60 == 30) _ = RefreshWeatherAsync(); // ela mesma só busca de 15 em 15 min
        UpdateEventHighlight();

        // acerta o próximo tique para logo depois da virada do segundo (os segundos não "pulam")
        _clockTimer.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 15);
    }

    private void OpenPcPopup()
    {
        if (PcPopup.IsOpen) return;
        if (_stats is null)
        {
            _stats = new SystemStats();
            _cpu = BuildRow(RowCpu, "CPU", _stats.CpuName, "Accent");
            _temp = BuildRow(RowTemp, "TEMP", "CPU", "Warm");
            _gpu = BuildRow(RowGpu, "GPU", _stats.GpuName, "Accent");
            _ram = BuildRow(RowRam, "RAM", $"{_stats.TotalRamGb:0} GB", "Accent");
            _diskC = BuildRow(RowDiskC, "DISCO", DiskName("C"), "Accent");
            _diskD = BuildRow(RowDiskD, "DISCO", DiskName("D"), "Accent");
            if (SystemStats.Disk("D") is null) RowDiskD.Visibility = Visibility.Collapsed;
        }
        CloseOthers(_pc!);
        RefreshStats();
        PcPopup.IsOpen = true;
        _pc!.LeftAt = DateTime.MaxValue;
    }

    private void CloseOthers(HoverPopup keep)
    {
        foreach (var hp in _popups) if (hp != keep && hp.Popup.IsOpen) hp.Popup.IsOpen = false;
    }

    private void RefreshStats()
    {
        if (_stats is null) return;
        double cpu = _stats.Cpu();
        Set(_cpu, $"{cpu:0}%", cpu / 100);

        double? t = _stats.Temperature();
        Set(_temp, t is null ? "—" : $"{t:0}°C", t is null ? 0 : Math.Clamp((t.Value - 30) / 60, 0, 1));

        double gpu = _stats.Gpu();
        Set(_gpu, $"{gpu:0}%", gpu / 100);

        var (used, total) = _stats.Ram();
        Set(_ram, $"{used.ToString("0.0", PtBr)} de {total:0} GB", total > 0 ? used / total : 0);

        SetDisk(_diskC, "C");
        if (RowDiskD.Visibility == Visibility.Visible) SetDisk(_diskD, "D");

        var upt = SystemStats.Uptime();
        InfoText.Text = $"Ligado há {(int)upt.TotalHours} h {upt.Minutes} min";
    }

    private static void SetDisk((TextBlock value, ScaleTransform fill) row, string drive)
    {
        var disk = SystemStats.Disk(drive);
        if (disk is null) { Set(row, "—", 0); return; }
        var (used, total) = disk.Value;
        Set(row, $"{FormatGb(total - used)} livres", total > 0 ? used / total : 0);
    }

    /// <summary>"C: · 476 GB" (nome da linha do disco).</summary>
    private static string DiskName(string drive) =>
        SystemStats.Disk(drive) is { } d ? $"{drive}: · {FormatGb(d.total)}" : $"{drive}:";

    /// <summary>"85 GB" ou "1,2 TB".</summary>
    private static string FormatGb(double gb) =>
        gb >= 1000 ? $"{(gb / 1024).ToString("0.0", PtBr)} TB" : $"{gb:0} GB";

    private static void Set((TextBlock value, ScaleTransform fill) row, string text, double pct)
    {
        row.value.Text = text;
        row.fill.ScaleX = Math.Clamp(pct, 0, 1);
    }

    /// <summary>Monta uma linha: CHAVE  nome ........ valor, com a barrinha embaixo.</summary>
    private (TextBlock, ScaleTransform) BuildRow(Grid g, string key, string name, string brushKey)
    {
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(9) });

        var k = new TextBlock { Text = key, Style = (Style)FindResource("RowKey") };
        var n = new TextBlock { Text = name, Style = (Style)FindResource("RowName") };
        var v = new TextBlock { Text = "…", Style = (Style)FindResource("RowValue") };
        Grid.SetColumn(n, 1);
        Grid.SetColumn(v, 2);

        var scale = new ScaleTransform(0, 1);
        var track = new Border
        {
            Height = 5, CornerRadius = new CornerRadius(2.5), VerticalAlignment = VerticalAlignment.Bottom,
            Background = (Brush)FindResource("Track"),
            Child = new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = (Brush)FindResource(brushKey),
                RenderTransform = scale,
                RenderTransformOrigin = new Point(0, 0.5),
            },
        };
        Grid.SetRow(track, 1);
        Grid.SetColumn(track, 1);
        Grid.SetColumnSpan(track, 2);

        g.Children.Add(k);
        g.Children.Add(n);
        g.Children.Add(v);
        g.Children.Add(track);
        return (v, scale);
    }

    // ---------------- Spotify ----------------

    private void UpdatePlayer()
    {
        if (_media is null || !_media.Available || _media.Title.Length == 0)
        {
            Player.Visibility = Visibility.Collapsed;
            FitBar();
            return;
        }
        Player.Visibility = Visibility.Visible;
        SongText.Text = _media.Title;
        ArtistText.Text = _media.Artist;
        ArtistSep.Visibility = ArtistText.Visibility = _media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FitBar();
        PlayIcon.Text = _media.Playing ? "" : "";

        if (_media.Cover is { } img)
        {
            Cover.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            CoverIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            Cover.Background = null;
            CoverIcon.Visibility = Visibility.Visible;
        }
        if (_spot?.Popup.IsOpen == true) UpdateSpotifyPopup();
    }

    private void PlayerOpen_Click(object sender, RoutedEventArgs e) => Run("spotify:");
    private void PlayerPrev_Click(object sender, RoutedEventArgs e) => _media?.Previous();
    private void PlayerPlay_Click(object sender, RoutedEventArgs e) => _media?.PlayPause();
    private void PlayerNext_Click(object sender, RoutedEventArgs e) => _media?.Next();

    // ---------------- volume e mixer ----------------

    private bool _syncing; // evita que a atualização dos sliders mude o volume de volta
    private Slider? _volSlider, _mixMaster;
    private TextBlock? _volText, _volMuteIcon, _mixMasterText, _mixMasterIcon;
    private StackPanel? _mixApps;

    private static string VolumeGlyph(int vol, bool muted) =>
        muted ? "" : vol == 0 ? "" : vol < 34 ? "" : vol < 67 ? "" : "";

    private void UpdateVolumeIcon()
    {
        int? vol = _audio?.MasterVolume;
        bool muted = _audio?.Muted ?? false;
        VolIcon.Text = vol is null ? "" : VolumeGlyph(vol.Value, muted);
        VolIcon.Opacity = vol is null ? 0.4 : 1;
        VolButton.ToolTip = _vol?.Popup.IsOpen == true || _mixer?.Popup.IsOpen == true ? null
            : vol is null ? "Sem saída de som" : muted ? "Mudo" : $"Volume {vol}%";

        if (_syncing) return;
        _syncing = true;
        if (_vol?.Popup.IsOpen == true && _volSlider is not null && !_volSlider.IsMouseCaptureWithin)
        {
            _volSlider.Value = vol ?? 0;
            _volText!.Text = $"{vol ?? 0}%";
            _volMuteIcon!.Text = VolumeGlyph(vol ?? 0, muted);
        }
        if (_mixer?.Popup.IsOpen == true && _mixMaster is not null && !_mixMaster.IsMouseCaptureWithin)
        {
            _mixMaster.Value = vol ?? 0;
            _mixMasterText!.Text = $"{vol ?? 0}%";
            _mixMasterIcon!.Text = VolumeGlyph(vol ?? 0, muted);
        }
        _syncing = false;
    }

    private void NudgeVolume(int delta)
    {
        if (_audio?.MasterVolume is not int v) return;
        _audio.MasterVolume = Math.Clamp(v + delta, 0, 100);
        if (_audio.Muted && delta > 0) _audio.Muted = false;
        UpdateVolumeIcon();
    }

    /// <summary>Linha "ícone · slider · %" usada no volume e no mixer.</summary>
    private Grid VolumeRow(out Slider slider, out TextBlock text, out TextBlock icon, Action onMute)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

        icon = new TextBlock { Style = (Style)FindResource("Icon") };
        var mute = new Button { Style = (Style)FindResource("SmallButton"), Content = icon, ToolTip = "Mudo", Margin = new Thickness(-6, 0, 6, 0) };
        mute.Click += (_, _) => onMute();

        slider = new Slider { Style = (Style)FindResource("CylSlider"), VerticalAlignment = VerticalAlignment.Center };
        text = new TextBlock
        {
            FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Ink"),
        };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(text, 2);
        g.Children.Add(mute);
        g.Children.Add(slider);
        g.Children.Add(text);
        return g;
    }

    private Border PopupPanel(double width, UIElement content)
    {
        var b = new GlassBorder
        {
            Width = width,
            Elevated = true, // popup: vidro sem desfoque por trás, quase opaco
            Padding = new Thickness(16, 12, 16, 12),
            Child = content,
        };
        // o popup não herda nada da barra: fonte e cor vão explícitas
        TextElement.SetFontFamily(b, Theme.UiFont);
        TextElement.SetFontSize(b, 13);
        TextElement.SetForeground(b, (Brush)FindResource("Ink"));
        return b;
    }

    private HoverPopup MakePopup(FrameworkElement anchor, Border panel, double closeMs)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 12 - Theme.ShadowPad,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, StaysOpen = true, Child = GlassBorder.WithShadow(panel),
        };
        var hp = new HoverPopup(popup, anchor, panel, closeMs);
        _popups.Add(hp);
        return hp;
    }

    /// <summary>Passar o mouse no ícone de som: só o volume geral, de 0 a 100%.</summary>
    private void OpenVolumePopup()
    {
        if (_audio is null) return;
        if (_vol is null)
        {
            var row = VolumeRow(out _volSlider, out _volText, out _volMuteIcon, () =>
            {
                _audio.Muted = !_audio.Muted;
                UpdateVolumeIcon();
            });
            _volSlider.ValueChanged += (_, e) =>
            {
                if (_syncing) return;
                _audio.MasterVolume = (int)Math.Round(e.NewValue);
                _volText!.Text = $"{(int)Math.Round(e.NewValue)}%";
                UpdateVolumeIcon();
            };
            _vol = MakePopup(VolButton, PopupPanel(260, row), 300);
        }
        if (_vol.Popup.IsOpen) return;
        CloseOthers(_vol);
        Open(_vol);
        UpdateVolumeIcon();
    }

    /// <summary>Clicar no ícone de som: o mixer, com o volume geral e um slider por app.</summary>
    private void OpenMixer()
    {
        if (_audio is null) return;
        if (_mixer is null)
        {
            var root = new StackPanel();
            root.Children.Add(new TextBlock
            {
                Text = "Mixer", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 6),
                Foreground = (Brush)FindResource("Ink"),
            });
            root.Children.Add(Caption("GERAL"));
            var master = VolumeRow(out _mixMaster, out _mixMasterText, out _mixMasterIcon, () =>
            {
                _audio.Muted = !_audio.Muted;
                UpdateVolumeIcon();
            });
            _mixMaster.ValueChanged += (_, e) =>
            {
                if (_syncing) return;
                _audio.MasterVolume = (int)Math.Round(e.NewValue);
                _mixMasterText!.Text = $"{(int)Math.Round(e.NewValue)}%";
                UpdateVolumeIcon();
            };
            root.Children.Add(master);
            root.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Edge"), Margin = new Thickness(0, 10, 0, 4) });
            _mixApps = new StackPanel();
            root.Children.Add(_mixApps);
            _mixer = MakePopup(VolButton, PopupPanel(330, root), 500);
        }

        FillMixerApps();
        CloseOthers(_mixer);
        Open(_mixer);
        UpdateVolumeIcon();
    }

    private TextBlock Caption(string text) => new()
    {
        Text = text, Style = (Style)FindResource("RowKey"), Margin = new Thickness(0, 4, 0, 0),
    };

    private void FillMixerApps()
    {
        _mixApps!.Children.Clear();
        var apps = _audio!.Apps();
        if (apps.Count == 0)
        {
            _mixApps.Children.Add(new TextBlock
            {
                Text = "Nenhum app tocando som agora.", Margin = new Thickness(0, 6, 0, 2),
                Foreground = (Brush)FindResource("InkSoft"),
            });
            return;
        }

        foreach (var app in apps)
        {
            var head = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            ImageSource? img = app.Path is null ? null : Native.SmallIcon(app.Path);
            UIElement pic = img is not null
                ? new Image { Source = img, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) }
                : new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 13, Text = app.IsSystem ? "" : "", Margin = new Thickness(0, 0, 8, 0), Foreground = (Brush)FindResource("InkSoft") };
            DockPanel.SetDock(pic, Dock.Left);
            head.Children.Add(pic);
            head.Children.Add(new TextBlock
            {
                Text = app.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource(app.Active ? "Ink" : "InkSoft"),
            });
            _mixApps.Children.Add(head);

            var row = VolumeRow(out var slider, out var text, out var icon, () => { });
            void Refresh()
            {
                int v = app.Volume;
                text.Text = $"{v}%";
                icon.Text = VolumeGlyph(v, app.Muted);
            }
            // o botão de mudo de cada app
            ((Button)row.Children[0]).Click += (_, _) => { app.Muted = !app.Muted; Refresh(); };
            slider.Value = app.Volume;
            slider.ValueChanged += (_, e) =>
            {
                app.Volume = (int)Math.Round(e.NewValue);
                Refresh();
            };
            Refresh();
            _mixApps.Children.Add(row);
        }
    }

    // ---------------- cliques ----------------

    private static void Run(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { /* se o Windows não tiver o atalho, ignora */ }
    }

    private void PcButton_Click(object sender, RoutedEventArgs e) => Run("taskmgr.exe");
    private void Net_Click(object sender, RoutedEventArgs e) => Run("ms-settings:network-status");
    private void Volume_Click(object sender, RoutedEventArgs e) => OpenMixer();
    private void Notifications_Click(object sender, RoutedEventArgs e) => OpenNotifications();
    private void Clock_Click(object sender, RoutedEventArgs e) => OpenCalendar();

    private void Pin_Click(object sender, RoutedEventArgs e) => SetPinned(PinItem.IsChecked, save: true);
    private void PinButton_Click(object sender, RoutedEventArgs e) => SetPinned(!_pinned, save: true);

    /// <summary>Fixa ou solta a barra; o botão de alfinete e o menu ficam iguais e o estado vai pro config.json.</summary>
    private void SetPinned(bool pinned, bool save)
    {
        _pinned = pinned;
        PinItem.IsChecked = pinned;
        PinIcon.Text = pinned ? "" : "";
        PinIcon.Opacity = pinned ? 1 : 0.55;
        PinIcon.Foreground = (Brush)FindResource(pinned ? "Accent" : "Ink");
        PinButton.ToolTip = pinned ? "Barra fixa (clique para soltar)" : "Fixar a barra";
        if (save) Config.Pinned = pinned;
        if (_pinned && !_shown) SlideTo(true);
        _dock?.SetPinned(pinned);
    }

    private void Taskbar_Click(object sender, RoutedEventArgs e)
    {
        Config.HideWindowsTaskbar = TaskbarItem.IsChecked;
        if (TaskbarItem.IsChecked) TaskbarHider.Hide(); else TaskbarHider.Restore();
    }

    private void ResetDockWidth_Click(object sender, RoutedEventArgs e) => _dock?.ResetWidth();

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        SelfUpdate.Restart();
        Application.Current.Shutdown();
    }

    // ---------------- atualização automática ----------------

    private bool _updating;
    private DateTime _statusUntil;
    private string _statusText = "";

    /// <summary>Um recado curto no lugar da data, por alguns segundos.</summary>
    private void ShowStatus(string text, double seconds)
    {
        _statusText = text;
        _statusUntil = DateTime.Now.AddSeconds(seconds);
        DateText.Text = text;
        DateText.Foreground = Brush("Accent");
        ShowForAWhile();
        _leftAt = DateTime.Now.AddMilliseconds(seconds * 1000 - HideDelayMs);
    }

    private async void BeginSelfUpdate()
    {
        _updating = true;
        ShowStatus("Atualizando Cyl Win…", 5);
        await Task.Delay(900);
        try { SelfUpdate.Apply(); } catch { _updating = false; return; }
        Application.Current.Shutdown();
    }

    /// <summary>Um popup que abre no hover e fecha quando o mouse sai dele e do botão.</summary>
    private sealed class HoverPopup
    {
        public HoverPopup(Popup popup, FrameworkElement anchor, Border panel, double closeMs)
        {
            Popup = popup; Anchor = anchor; Panel = panel; CloseMs = closeMs;
        }

        public Popup Popup { get; }
        public FrameworkElement Anchor { get; }
        public Border Panel { get; }
        public double CloseMs { get; }
        public DateTime LeftAt { get; set; } = DateTime.MaxValue;
    }
}
