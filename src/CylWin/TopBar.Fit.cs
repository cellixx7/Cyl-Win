using System.Windows;
using System.Windows.Controls;

namespace CylWin;

/// <summary>
/// Barra estreita: "Cyl", a setinha da bandeja e data + hora ficam sempre. O resto vai saindo
/// por etapas quando não cabe: progresso da música → botões do player → ícones fixados da
/// bandeja (voltam para a gaveta) → alfinete → o texto da música encolhe ("Master of… | Metall…")
/// → notificações → volume → no limite o Spotify fica só com a capinha.
/// </summary>
public partial class TopBar
{
    private bool _fitting;
    private const double TitleMax = 200, ArtistMax = 120, TextMin = 70;

    private void FitBar()
    {
        if (!IsLoaded || _fitting) return;
        _fitting = true;
        try
        {
            bool player = Player.Visibility == Visibility.Visible;
            if (_inline is not null) _inline.Visibility = Visibility.Collapsed;

            // começa com tudo no lugar
            foreach (var el in new FrameworkElement[] { PrevButton, PlayButton, NextButton, TrayPinnedPanel, PinButton, ClaudeButton, CodeButton, BellButton, VolButton })
                el.Visibility = Visibility.Visible;
            SongTexts.Visibility = Visibility.Visible;
            SongText.MaxWidth = TitleMax;
            ArtistText.MaxWidth = ArtistMax;

            var dock = (FrameworkElement)Bar.Child;
            double available = Bar.ActualWidth - Bar.Padding.Left - Bar.Padding.Right - Bar.BorderThickness.Left * 2 - 6;
            double Over()
            {
                dock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return dock.DesiredSize.Width - available;
            }

            var steps = new List<Action>();
            if (player) steps.Add(() => PrevButton.Visibility = PlayButton.Visibility = NextButton.Visibility = Visibility.Collapsed);
            steps.Add(() => TrayPinnedPanel.Visibility = Visibility.Collapsed);
            steps.Add(() => PinButton.Visibility = Visibility.Collapsed);
            steps.Add(() => { if (!CodeOpen) ClaudeButton.Visibility = CodeButton.Visibility = Visibility.Collapsed; });
            if (player) steps.Add(() => ShrinkSongText(Over()));
            steps.Add(() => BellButton.Visibility = Visibility.Collapsed);
            steps.Add(() => VolButton.Visibility = Visibility.Collapsed);
            if (player) steps.Add(() => SongTexts.Visibility = Visibility.Collapsed);

            foreach (var step in steps)
            {
                if (Over() <= 0) break;
                step();
            }

            UpdateLayout();
            UpdateInlineProgress(); // só aparece se ainda sobrar espaço
            if (_trayGrid is not null && _tray?.Popup.IsOpen == true) RefreshTray(force: true);
        }
        finally { _fitting = false; }
    }

    /// <summary>Encolhe música e artista juntos, cada um com reticências, para caber.</summary>
    private void ShrinkSongText(double over)
    {
        if (over <= 0) return;
        double Natural(TextBlock tb)
        {
            tb.MaxWidth = double.PositiveInfinity;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return tb.DesiredSize.Width;
        }
        double title = Math.Min(Natural(SongText), TitleMax);
        double artist = ArtistText.Visibility == Visibility.Visible ? Math.Min(Natural(ArtistText), ArtistMax) : 0;
        double target = Math.Max(TextMin, title + artist - over);

        // a música fica com ~60% e o artista com o resto (sem dar a um o que o outro não usa)
        double t = Math.Min(title, Math.Max(target * 0.6, target - artist));
        double a = Math.Max(0, target - t);
        SongText.MaxWidth = Math.Max(36, t);
        ArtistText.MaxWidth = Math.Max(artist > 0 ? 30 : 0, a);
    }
}
