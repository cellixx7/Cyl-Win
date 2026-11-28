using System.Windows;

namespace CylWin;

/// <summary>
/// A engrenagem da ilha da direita (antes da data e hora) e o item "Configurações do Cyl Win" do
/// menu abrem a tela de configurações. Aqui ficam também os ganchos que a tela usa para aplicar
/// cada mudança na hora, sem reiniciar.
/// </summary>
public partial class TopBar
{
    private IconButton? _settingsButton;

    private void SetupSettings()
    {
        _settingsButton = new IconButton("Engrenagem", 16, "Configurações do Cyl Win");
        _settingsButton.Click += (_, _) => OpenSettings();
        RightPanel.Children.Insert(RightPanel.Children.IndexOf(ClockButton), _settingsButton);
        // o brilho do topo guarda a cor de quando foi criado: com outra cor de destaque, refaz
        Theme.AccentChanged += () =>
        {
            if (_glow is null) return;
            bool held = _shown;
            _glow.Close();
            _glow = null;
            if (held && IsLoaded) GlowHold();
        };
    }

    private void OpenSettings()
    {
        foreach (var hp in _popups) if (hp.Popup.IsOpen) Close(hp);
        SettingsWindow.Open(this);
    }

    private void CylSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    // ---------------- o que a tela de configurações aplica ----------------

    internal const double BarDefaultWidth = DefaultWidth;
    internal static double BarMinWidth => MinBarWidth;
    internal static double BarMaxWidth => MaxBarWidth;
    internal TaskDock? DockWindow => _dock;
    internal bool IsPinned => _pinned;

    /// <summary>Largura da barra (null = padrão). Grava e aplica na hora.</summary>
    internal void ApplyBarWidth(double? width, bool save = true)
    {
        SetBarWidth(width ?? DefaultWidth);
        if (save) Config.BarWidth = width is null ? null : Width;
    }

    internal void ApplyPinned(bool pinned) => SetPinned(pinned, save: true);

    /// <summary>Tempo (ms) com o mouse no topo antes de a barra descer (vale para a dock também).</summary>
    internal void ApplyRevealDelay(int ms)
    {
        _revealDelayMs = ms;
        Config.Put("revealDelayMs", ms);
        Config.Put("revealDelayMs300", true); // marca de que o valor já foi migrado: não volta a 300
    }

    /// <summary>Tempo (ms) com o mouse parado num item antes de o painel dele abrir.</summary>
    internal void ApplyHoverDelay(int ms)
    {
        _hoverDelayMs = ms;
        Config.Put("hoverDelayMs", ms);
        Config.Put("hoverDelayMs300", true);
    }

    internal void ApplyNetworkIcon(bool show)
    {
        Config.Put("showNetworkIcon", show);
        NetButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FitBar();
    }

    /// <summary>Lugar do clima (null = o padrão). Busca a previsão nova na hora.</summary>
    internal void ApplyWeatherPlace(string? name, double? lat, double? lon)
    {
        Config.Put("weatherPlace", name);
        Config.Put("weatherLat", lat);
        Config.Put("weatherLon", lon);
        _ = RefreshWeatherAsync(force: true);
    }
}
