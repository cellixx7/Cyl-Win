using System.Windows;
using System.Windows.Controls;

namespace CylWin;

/// <summary>
/// Barra estreita: as três ilhas dividem a largura. "Sistema", a setinha de mais ícones e a
/// hora ficam sempre. O resto sai por etapas quando não cabe: a engrenagem das configurações e a Limpeza
/// (as duas também ficam no menu do botão direito) → a palavra do clima ("Nublado") →
/// ícones fixados da bandeja → o progresso da música → o "62%" do volume → Claude e Claude Code
/// → a música e o artista encolhem → anterior/próxima → a data → notificações → volume → o clima
/// → no limite o Spotify fica só com a capa e o tocar/pausar.
/// </summary>
public partial class TopBar
{
    private bool _fitting;
    private const double TextMax = 200, TextMin = 70, IslandGap = 8;

    private void FitBar()
    {
        if (!IsLoaded || _fitting) return;
        _fitting = true;
        try
        {
            bool player = Player.Visibility == Visibility.Visible;

            // começa com tudo no lugar
            foreach (var el in new FrameworkElement?[] { _settingsButton, _cleanButton, PrevButton, NextButton, TrayPinnedPanel, ClaudeButton, CodeButton, BellButton, VolButton, VolText, DateText, Progress, WeatherDesc })
                if (el is not null) el.Visibility = Visibility.Visible;
            SongTexts.Visibility = Visibility.Visible;
            SongText.MaxWidth = ArtistText.MaxWidth = TextMax;
            bool weather = _weather?.HasData == true;
            WeatherButton.Visibility = WeatherDivider.Visibility = weather ? Visibility.Visible : Visibility.Collapsed;

            double Natural(FrameworkElement e)
            {
                if (e.Visibility != Visibility.Visible) return 0;
                e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return e.DesiredSize.Width;
            }
            // um item sumiu lá dentro, mas o Measure da ilha devolve o tamanho guardado: invalida a árvore toda antes de medir
            static void Dirty(DependencyObject d)
            {
                if (d is UIElement u) u.InvalidateMeasure();
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++) Dirty(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
            }
            double Over()
            {
                Dirty(IslandSys); Dirty(RightIsland); Dirty(Player);
                return Natural(IslandSys) + IslandGap + Natural(RightIsland) + (player ? Natural(Player) + IslandGap : 0) - Bar.ActualWidth;
            }

            var steps = new List<Action>
            {
                () => { if (_settingsButton is not null) _settingsButton.Visibility = Visibility.Collapsed; }, // a engrenagem: também está no menu do botão direito
                () => { if (_cleanButton is not null && _cleanPop?.Popup.IsOpen != true) _cleanButton.Visibility = Visibility.Collapsed; }, // a Limpeza: também está no menu do botão direito
                () => WeatherDesc.Visibility = Visibility.Collapsed,
                () => TrayPinnedPanel.Visibility = Visibility.Collapsed,
            };
            if (player) steps.Add(() => ShrinkSongText(Over()));
            steps.Add(() => VolText.Visibility = Visibility.Collapsed);
            if (player) steps.Add(() => Progress.Visibility = Visibility.Collapsed);
            steps.Add(() => { if (!CodeOpen && _hubPop?.Popup.IsOpen != true) ClaudeButton.Visibility = CodeButton.Visibility = Visibility.Collapsed; });
            if (player) steps.Add(() => PrevButton.Visibility = NextButton.Visibility = Visibility.Collapsed);
            steps.Add(() => DateText.Visibility = Visibility.Collapsed);
            steps.Add(() => BellButton.Visibility = Visibility.Collapsed);
            steps.Add(() => VolButton.Visibility = Visibility.Collapsed);
            if (weather) steps.Add(() => WeatherButton.Visibility = WeatherDivider.Visibility = Visibility.Collapsed);
            if (player) steps.Add(() => SongTexts.Visibility = Visibility.Collapsed);

            foreach (var step in steps)
            {
                if (Over() <= 0) break;
                step();
            }

            UpdateLayout();
            UpdateProgress();
            _shadow?.Sync();
            if (_trayGrid is not null && _tray?.Popup.IsOpen == true) RefreshTray(force: true);
        }
        finally { _fitting = false; }
    }

    /// <summary>Para o autoteste: as larguras naturais das ilhas.</summary>
    internal string FitDebug()
    {
        Player.Visibility = Visibility.Visible;
        SongText.Text = "Savory - 2005 Remaster"; ArtistText.Text = "Deftones";
        string W(FrameworkElement e) { e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return $"{e.GetType().Name}:{e.DesiredSize.Width:0}"; }
        return string.Join(" ", W(IslandSys), W(Player), W(RightIsland), W(SongButton), W(Progress), W(PlayerButtons), W(ClockButton), W(VolButton), W(BellButton), W(WeatherButton), W(TrayButton));
    }

    /// <summary>Encolhe música e artista juntos (cada um em sua linha, com reticências) para caber.</summary>
    private void ShrinkSongText(double over)
    {
        if (over <= 0) return;
        double Natural(TextBlock tb)
        {
            tb.MaxWidth = double.PositiveInfinity;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return tb.DesiredSize.Width;
        }
        double width = Math.Max(Math.Min(Natural(SongText), TextMax), ArtistText.Visibility == Visibility.Visible ? Math.Min(Natural(ArtistText), TextMax) : 0);
        double target = Math.Max(TextMin, width - over);
        SongText.MaxWidth = ArtistText.MaxWidth = target;
    }
}
