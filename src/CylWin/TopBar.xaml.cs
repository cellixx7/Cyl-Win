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

    private StatRow? _cpu, _temp, _gpu, _ram, _diskC, _diskD;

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
        SetupSettings();
        SetupCleanup();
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
            // 1.0.0: as três ilhas precisam de mais espaço; a largura salva de antes volta ao padrão uma vez
            if ((Config.Num("layoutVersion") ?? 0) < 1) { Config.BarWidth = null; Config.Put("layoutVersion", 1); }
            SetBarWidth(Config.BarWidth ?? DefaultWidth);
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
            SetupHubMonitor();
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

    private ShadowWindow? _shadow;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(hwnd);
        // as ilhas são quase opacas (94%): sem desfoque por trás, e o espaço entre elas fica livre

        // a sombra de cada ilha (janela à parte, segue a barra)
        _shadow = new ShadowWindow(this, Theme.RadiusSurface, parts: IslandRects);
        foreach (var island in new FrameworkElement[] { IslandSys, Player, RightIsland })
        {
            island.SizeChanged += (_, _) => _shadow.Sync();
            island.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, _shadow.Sync);
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, _shadow.Sync);
    }

    /// <summary>Onde estão as ilhas visíveis, relativas à barra.</summary>
    private IEnumerable<Rect> IslandRects()
    {
        foreach (var island in new FrameworkElement[] { IslandSys, Player, RightIsland })
        {
            if (!island.IsVisible || island.ActualWidth < 2) continue;
            var p = island.TranslatePoint(new Point(0, 0), this);
            yield return new Rect(p, new Size(island.ActualWidth, island.ActualHeight));
        }
    }

    private void ApplyShape() => _shadow?.Sync();

    // ---------------- largura da barra (você estica pelas bordas) ----------------

    private const double DefaultWidth = 1120;
    private const double MinBarWidth = 360;  // Sistema + capinha do Spotify + setinha + hora
    private const double EdgeGrip = 6;     // largura da "pega" nas bordas
    private bool _resizing;

    private static double MaxBarWidth => SystemParameters.PrimaryScreenWidth - 16;

    /// <summary>Muda a largura mantendo a barra centralizada (cresce igual para os dois lados).</summary>
    private void SetBarWidth(double width)
    {
        Width = Math.Clamp(Math.Round(width), MinBarWidth, MaxBarWidth);
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        ApplyShape();
        if (_glow is not null) { _glow.Width = Width; _glow.Left = Left; }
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

        bool nearBar = x >= Left - Slack && x <= Left + Width + Slack && y <= ShownTop + Height + Slack;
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
        UpdateProgress(); // o progresso da música só anda com a barra à vista
    }

    private static void Open(HoverPopup hp)
    {
        hp.LeftAt = DateTime.MaxValue;
        // centraliza o popup embaixo do botão
        hp.Popup.HorizontalOffset = (hp.Anchor.ActualWidth - hp.Panel.Width) / 2 - Theme.ShadowPad;
        hp.Popup.IsOpen = true;
        Motion.Enter(hp.Panel);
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
        DateText.Text = now.ToString("ddd, d 'de' MMM", PtBr).Replace(".", "");

        if (_ticks++ % 5 == 0 && NetButton.Visibility == Visibility.Visible) // a rede muda pouco: confere a cada 5 s
        {
            NetIcon.Data = LineIcon.Geometry(SystemStats.IsWifi() ? "Wifi" : "Globe");
            NetIcon.Opacity = SystemStats.IsOnline() ? 1 : 0.4;
        }

        UpdateVolumeIcon();

        // só mede o hardware quando o modal está aberto: o Cyl Win fica leve
        if (PcPopup.IsOpen) RefreshStats();

        if (_cal?.Popup.IsOpen == true) UpdateCalendarClock();
        if (_ticks % 2 == 0 && !_updating && SelfUpdate.Ready()) BeginSelfUpdate();
        if (_statusUntil != default && DateTime.Now > _statusUntil) { _statusUntil = default; DateText.Foreground = Brush("TextSoft"); }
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
        HubTick();

        // acerta o próximo tique para logo depois da virada do segundo (os segundos não "pulam")
        _clockTimer.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 15);
    }

    private void OpenPcPopup()
    {
        if (PcPopup.IsOpen) return;
        if (_stats is null)
        {
            _stats = new SystemStats();
            var cpuName = ShortCpu(_stats.CpuName);
            StatsHost.Children.Add(_cpu = new StatRow("Processador", cpuName));
            StatsHost.Children.Add(_temp = new StatRow("Temperatura", "do processador"));
            StatsHost.Children.Add(_gpu = new StatRow("Placa de vídeo", ShortGpu(_stats.GpuName, cpuName)));
            StatsHost.Children.Add(_ram = new StatRow("Memória", "RAM em uso"));
            StatsHost.Children.Add(_diskC = new StatRow("Disco C:", "sistema"));
            if (SystemStats.Disk("D") is not null)
                StatsHost.Children.Add(_diskD = new StatRow("Disco D:", "projetos e jogos"));
        }
        CloseOthers(_pc!);
        RefreshStats();
        PcPopup.IsOpen = true;
        Motion.Enter(PcPanel);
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
        _cpu!.Update(cpu, $"{cpu:0}%", StatRow.ForLoad(cpu));

        double? t = _stats.Temperature();
        _temp!.Update(t is null ? double.NaN : Math.Clamp((t.Value - 30) / 60 * 100, 0, 100),
            t is null ? "—" : $"{t:0}°C", t is null ? Level.Normal : StatRow.ForTemp(t.Value));

        double gpu = _stats.Gpu();
        _gpu!.Update(gpu, $"{gpu:0}%", StatRow.ForLoad(gpu));

        var (used, total) = _stats.Ram();
        double ram = total > 0 ? used / total * 100 : 0;
        _ram!.Update(ram, $"{used.ToString("0.0", PtBr)} GB", StatRow.ForRam(ram));

        SetDisk(_diskC!, "C");
        if (_diskD is not null) SetDisk(_diskD, "D");

        var upt = SystemStats.Uptime();
        InfoText.Text = $"ligado há {(int)upt.TotalHours} h {upt.Minutes} min";
    }

    private static void SetDisk(StatRow row, string drive)
    {
        var disk = SystemStats.Disk(drive);
        if (disk is null) { row.Update(double.NaN, "—", Level.Normal); return; }
        var (used, total) = disk.Value;
        double pct = total > 0 ? used / total * 100 : 0;
        row.Update(pct, $"{pct:0}%", StatRow.ForDisk(pct));
        row.ToolTip = $"{FormatGb(total - used)} livres de {FormatGb(total)}";
    }

    /// <summary>"85 GB" ou "1,2 TB".</summary>
    private static string FormatGb(double gb) =>
        gb >= 1000 ? $"{(gb / 1024).ToString("0.0", PtBr)} TB" : $"{gb:0} GB";

    /// <summary>"AMD Ryzen 5 5600GT with Radeon Graphics" → "Ryzen 5 5600GT".</summary>
    private static string ShortCpu(string name)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(name, @"\((R|TM)\)|\bCPU\b|\bProcessor\b|\bwith Radeon.*$|@.*$|\d+-Core", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^(AMD|Intel)\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 0 ? s : name;
    }

    /// <summary>"AMD Radeon(TM) Graphics" de um 5600G/GT vira "Radeon Vega 7" (o nome que o Windows não diz).</summary>
    private static string ShortGpu(string name, string cpu)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(name, @"\((R|TM)\)|^(AMD|NVIDIA|Intel\(R\))\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        if (s.Equals("Radeon Graphics", StringComparison.OrdinalIgnoreCase))
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(cpu, @"\b(5600G|5600GT|5500|5600GE|4600G)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Radeon Vega 7";
            if (System.Text.RegularExpressions.Regex.IsMatch(cpu, @"\b(5700G|5700GE|4700G)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Radeon Vega 8";
        }
        return s.Length > 0 ? s : name;
    }

    // ---------------- Spotify ----------------

    private void UpdatePlayer()
    {
        if (_media is null || !_media.Available || _media.Title.Length == 0)
        {
            Player.Visibility = Visibility.Collapsed;
            _progressTimer.Stop();
            FitBar();
            return;
        }
        Player.Visibility = Visibility.Visible;
        SongText.Text = _media.Title;
        ArtistText.Text = _media.Artist;
        ArtistText.Visibility = _media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FitBar();
        PlayIcon.Data = LineIcon.Geometry(_media.Playing ? "Pause" : "Play");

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
        UpdateProgress();
        if (_spot?.Popup.IsOpen == true) UpdateSpotifyPopup();
    }

    private void PlayerOpen_Click(object sender, RoutedEventArgs e) => Run("spotify:");
    private void PlayerPrev_Click(object sender, RoutedEventArgs e) => _media?.Previous();
    private void PlayerPlay_Click(object sender, RoutedEventArgs e) => _media?.PlayPause();
    private void PlayerNext_Click(object sender, RoutedEventArgs e) => _media?.Next();

    // ---------------- volume e mixer ----------------

    private bool _syncing; // evita que a atualização dos sliders mude o volume de volta
    private Slider? _volSlider, _mixMaster;
    private TextBlock? _volText, _mixMasterText;
    private LineIcon? _volMuteIcon, _mixMasterIcon;
    private StackPanel? _mixApps;

    /// <summary>O ícone de som certo para o volume (nome em Theme\Icons.xaml).</summary>
    private static string VolumeIconName(int vol, bool muted) =>
        muted || vol == 0 ? "VolumeOff" : vol < 50 ? "VolumeLow" : "Volume";

    private void UpdateVolumeIcon()
    {
        int? vol = _audio?.MasterVolume;
        bool muted = _audio?.Muted ?? false;
        VolIcon.Data = LineIcon.Geometry(vol is null ? "VolumeOff" : VolumeIconName(vol.Value, muted));
        VolIcon.Opacity = vol is null ? 0.4 : 1;
        VolText.Text = vol is null ? "" : muted ? "mudo" : $"{vol}%";
        VolButton.ToolTip = _vol?.Popup.IsOpen == true || _mixer?.Popup.IsOpen == true ? null
            : vol is null ? "Sem saída de som" : muted ? "Som no mudo (clique para o mixer)" : "Volume (clique para o mixer de cada app)";

        if (_syncing) return;
        _syncing = true;
        if (_vol?.Popup.IsOpen == true && _volSlider is not null && !_volSlider.IsMouseCaptureWithin)
        {
            _volSlider.Value = vol ?? 0;
            _volText!.Text = $"{vol ?? 0}%";
            _volMuteIcon!.Data = LineIcon.Geometry(VolumeIconName(vol ?? 0, muted));
        }
        if (_mixer?.Popup.IsOpen == true && _mixMaster is not null && !_mixMaster.IsMouseCaptureWithin)
        {
            _mixMaster.Value = vol ?? 0;
            _mixMasterText!.Text = $"{vol ?? 0}%";
            _mixMasterIcon!.Data = LineIcon.Geometry(VolumeIconName(vol ?? 0, muted));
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
    private Grid VolumeRow(out Slider slider, out TextBlock text, out LineIcon icon, Action onMute)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

        icon = LineIcon.Of("Volume", 16);
        var mute = new Button { Style = (Style)FindResource("SmallButton"), Content = icon, ToolTip = "Mudo", Margin = new Thickness(-6, 0, 6, 0) };
        mute.Click += (_, _) => onMute();

        slider = new Slider { Style = (Style)FindResource("CylSlider"), VerticalAlignment = VerticalAlignment.Center };
        text = new TextBlock
        {
            FontFamily = Theme.MonoFont, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("Text"),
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
            Padding = new Thickness(Theme.Space4),
            Child = content,
        };
        // o popup não herda nada da barra: fonte e cor vão explícitas
        TextElement.SetFontFamily(b, Theme.UiFont);
        TextElement.SetFontSize(b, Theme.TextBody);
        TextElement.SetForeground(b, (Brush)FindResource("Ink"));
        return b;
    }

    private HoverPopup MakePopup(FrameworkElement anchor, Border panel, double closeMs)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 12 - Theme.ShadowPad,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.None, StaysOpen = true, Child = GlassBorder.WithShadow(panel),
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
                Text = "Volume de cada app", FontWeight = FontWeights.Bold, FontSize = Theme.TextTitle, Margin = new Thickness(0, 0, 0, 6),
                Foreground = (Brush)FindResource("Ink"),
            });
            root.Children.Add(Section("Som geral"));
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
                : WithMargin(LineIcon.Of(app.IsSystem ? "Monitor" : "Music", 15), new Thickness(0, 0, 8, 0));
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
                icon.Data = LineIcon.Geometry(VolumeIconName(v, app.Muted));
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

    private static T WithMargin<T>(T e, Thickness m) where T : FrameworkElement { e.Margin = m; return e; }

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

    /// <summary>Fixa ou solta a barra; o botão de alfinete e o menu ficam iguais e o estado vai pro config.json.</summary>
    private void SetPinned(bool pinned, bool save)
    {
        _pinned = pinned;
        PinItem.IsChecked = pinned;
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
