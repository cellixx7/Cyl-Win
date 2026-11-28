using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Spotify: a ilha do meio tem capa, música e artista, o progresso (clique ou arraste para
/// pular) e os botões. Com o mouse parado na capa/música abre o modal (capa grande e botões).
/// </summary>
public partial class TopBar
{
    private HoverPopup? _spot;
    private Border? _spotCover;
    private TextBlock? _spotTitle, _spotArtist, _spotAlbum;
    private LineIcon? _spotPlayIcon;

    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _seekDragging;

    private void SetupSpotifyPopup()
    {
        HoverOpen(SongButton, OpenSpotifyPopup); // só a capa/música: o progresso e os botões não abrem o modal
        SetupSeek();
        _progressTimer.Tick += (_, _) => UpdateProgress();
    }

    // ---------------- modal ----------------

    private void OpenSpotifyPopup()
    {
        if (_media is null || !_media.Available) return;
        if (_spot is null)
        {
            var root = new StackPanel();
            _spotCover = new Border { Width = 268, Height = 268, CornerRadius = new CornerRadius(Theme.RadiusItem), Background = Brush("Fill"), Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(_spotCover);

            _spotTitle = new TextBlock { FontSize = Theme.TextTitle, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
            _spotArtist = new TextBlock { Foreground = Brush("TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            _spotAlbum = new TextBlock { Foreground = Brush("TextSoft"), FontSize = Theme.TextCaption, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            root.Children.Add(_spotTitle);
            root.Children.Add(_spotArtist);
            root.Children.Add(_spotAlbum);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(IconButton("SkipBack", "Música anterior", () => _media?.Previous(), filled: true));
            _spotPlayIcon = LineIcon.Of("Pause", 14, filled: true);
            _spotPlayIcon.Stroke = 1.2;
            var play = new Button { Style = (Style)FindResource("PlayButton"), Content = _spotPlayIcon, ToolTip = "Tocar ou pausar", Margin = new Thickness(10, 0, 10, 0) };
            play.Click += (_, _) => _media?.PlayPause();
            buttons.Children.Add(play);
            buttons.Children.Add(IconButton("SkipForward", "Próxima música", () => _media?.Next(), filled: true));
            root.Children.Add(buttons);

            _spot = MakePopup(SongButton, PopupPanel(300, root), 400);
        }
        foreach (var hp in _popups) if (hp != _spot && hp.Popup.IsOpen) Close(hp);
        UpdateSpotifyPopup();
        Open(_spot);
    }

    /// <summary>Atualiza capa, textos e botões (chamado também quando a música muda).</summary>
    private void UpdateSpotifyPopup()
    {
        if (_spot is null || _media is null) return;
        if (!_media.Available) { if (_spot.Popup.IsOpen) Close(_spot); return; }
        _spotCover!.Background = _media.CoverLarge is { } img
            ? new ImageBrush(img) { Stretch = Stretch.UniformToFill }
            : Brush("Fill");
        _spotTitle!.Text = _media.Title;
        _spotArtist!.Text = _media.Artist;
        _spotAlbum!.Text = _media.Album;
        _spotAlbum.Visibility = _media.Album.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _spotPlayIcon!.Data = LineIcon.Geometry(_media.Playing ? "Pause" : "Play");
    }

    // ---------------- progresso na ilha ----------------

    private void SetupSeek()
    {
        // clique pula na hora; arrastando, o traço acompanha e pula ao soltar
        double Fraction(MouseEventArgs e) => Math.Clamp(e.GetPosition(Seek).X / Math.Max(1, Seek.ActualWidth), 0, 1);
        void Preview(double f)
        {
            SeekFill.ScaleX = f;
            if (_media is not null) TimeNow.Text = Clock(TimeSpan.FromTicks((long)(_media.Duration.Ticks * f)));
        }
        Seek.MouseLeftButtonDown += (_, e) =>
        {
            if (_media is null || _media.Duration <= TimeSpan.Zero) return;
            _seekDragging = true;
            Seek.CaptureMouse();
            Preview(Fraction(e));
            e.Handled = true;
        };
        Seek.MouseMove += (_, e) => { if (_seekDragging) Preview(Fraction(e)); };
        Seek.MouseLeftButtonUp += async (_, e) =>
        {
            if (!_seekDragging || _media is null) return;
            _seekDragging = false;
            Seek.ReleaseMouseCapture();
            await _media.SeekAsync(TimeSpan.FromTicks((long)(_media.Duration.Ticks * Fraction(e))));
            UpdateProgress();
        };
    }

    /// <summary>Anda com a música enquanto o progresso está à vista; sem ele, o relógio dele para.</summary>
    private void UpdateProgress()
    {
        bool on = _media is { Available: true } && Player.Visibility == Visibility.Visible && Progress.Visibility == Visibility.Visible
                  && _media.Duration > TimeSpan.Zero && _shown;
        if (!on)
        {
            _progressTimer.Stop();
            if (_media is null || _media.Duration <= TimeSpan.Zero) { TimeNow.Text = TimeTotal.Text = ""; SeekFill.ScaleX = 0; }
            return;
        }
        if (!_progressTimer.IsEnabled) _progressTimer.Start();
        if (_seekDragging) return;
        var total = _media!.Duration;
        var now = _media.Position;
        SeekFill.ScaleX = Math.Clamp(now / total, 0, 1);
        TimeNow.Text = Clock(now);
        TimeTotal.Text = Clock(total);
    }

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
