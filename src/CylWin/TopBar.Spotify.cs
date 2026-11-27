using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Modal do Spotify: com o mouse parado no miniplayer abre a capa grande, música, artista,
/// álbum, a barra de progresso (clique para pular) e os botões.
/// </summary>
public partial class TopBar
{
    private HoverPopup? _spot;
    private Border? _spotCover;
    private TextBlock? _spotTitle, _spotArtist, _spotAlbum, _spotNow, _spotTotal, _spotPlayIcon;
    private ScaleTransform? _spotFill;
    private DispatcherTimer? _spotTimer;

    private void SetupSpotifyPopup() => HoverOpen(Player, OpenSpotifyPopup);

    private void OpenSpotifyPopup()
    {
        if (_media is null || !_media.Available) return;
        if (_spot is null)
        {
            var root = new StackPanel();

            _spotCover = new Border { Width = 268, Height = 268, CornerRadius = new CornerRadius(10), Background = Brush("Track"), Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(_spotCover);

            _spotTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _spotArtist = new TextBlock { Foreground = Brush("InkSoft"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            _spotAlbum = new TextBlock { Foreground = Brush("InkSoft"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), Opacity = 0.8 };
            root.Children.Add(_spotTitle);
            root.Children.Add(_spotArtist);
            root.Children.Add(_spotAlbum);

            // barra de progresso: a área de clique é mais alta que o traço, para acertar fácil
            var seek = new Grid { Height = 16, Margin = new Thickness(0, 12, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            seek.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Brush("Track"), VerticalAlignment = VerticalAlignment.Center });
            _spotFill = new ScaleTransform(0, 1);
            seek.Children.Add(new Border
            {
                Height = 4, CornerRadius = new CornerRadius(2), Background = Brush("Accent"), VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _spotFill, RenderTransformOrigin = new Point(0, 0.5),
            });
            // clique pula na hora; arrastando, o traço acompanha e pula ao soltar
            double Fraction(MouseEventArgs e) => Math.Clamp(e.GetPosition(seek).X / Math.Max(1, seek.ActualWidth), 0, 1);
            seek.MouseLeftButtonDown += (_, e) =>
            {
                if (_media is null || _media.Duration <= TimeSpan.Zero) return;
                _spotDragging = true;
                seek.CaptureMouse();
                PreviewSeek(Fraction(e));
                e.Handled = true;
            };
            seek.MouseMove += (_, e) => { if (_spotDragging) PreviewSeek(Fraction(e)); };
            seek.MouseLeftButtonUp += async (_, e) =>
            {
                if (!_spotDragging || _media is null) return;
                _spotDragging = false;
                seek.ReleaseMouseCapture();
                await _media.SeekAsync(TimeSpan.FromTicks((long)(_media.Duration.Ticks * Fraction(e))));
                UpdateSpotifyPopup();
            };
            root.Children.Add(seek);

            var times = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            _spotTotal = new TextBlock { FontSize = 11, Foreground = Brush("InkSoft") };
            DockPanel.SetDock(_spotTotal, Dock.Right);
            _spotNow = new TextBlock { FontSize = 11, Foreground = Brush("InkSoft") };
            times.Children.Add(_spotTotal);
            times.Children.Add(_spotNow);
            root.Children.Add(times);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(IconButton("", "Anterior", () => _media?.Previous()));
            _spotPlayIcon = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 18 };
            var play = new Button { Style = (Style)FindResource("SmallButton"), Content = _spotPlayIcon, ToolTip = "Tocar / pausar", Margin = new Thickness(10, 0, 10, 0) };
            play.Click += (_, _) => _media?.PlayPause();
            buttons.Children.Add(play);
            buttons.Children.Add(IconButton("", "Próxima", () => _media?.Next()));
            root.Children.Add(buttons);

            _spot = MakePopup(Player, PopupPanel(300, root), 400);

            // enquanto o modal está aberto, o progresso anda 4 vezes por segundo
            _spotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _spotTimer.Tick += (_, _) =>
            {
                if (_spot.Popup.IsOpen) UpdateSpotifyProgress();
                else _spotTimer.Stop();
            };
        }
        foreach (var hp in _popups) if (hp != _spot && hp.Popup.IsOpen) Close(hp);
        UpdateSpotifyPopup();
        Open(_spot);
        _spotTimer!.Start();
    }

    /// <summary>Atualiza capa, textos e botões (chamado também quando a música muda).</summary>
    private void UpdateSpotifyPopup()
    {
        if (_spot is null || _media is null) return;
        if (!_media.Available) { if (_spot.Popup.IsOpen) Close(_spot); return; }
        _spotCover!.Background = _media.CoverLarge is { } img
            ? new ImageBrush(img) { Stretch = Stretch.UniformToFill }
            : Brush("Track");
        _spotTitle!.Text = _media.Title;
        _spotArtist!.Text = _media.Artist;
        _spotAlbum!.Text = _media.Album;
        _spotAlbum.Visibility = _media.Album.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _spotPlayIcon!.Text = _media.Playing ? "" : "";
        UpdateSpotifyProgress();
    }

    private bool _spotDragging;

    private void PreviewSeek(double f)
    {
        if (_media is null || _spotFill is null) return;
        _spotFill.ScaleX = f;
        _spotNow!.Text = Clock(TimeSpan.FromTicks((long)(_media.Duration.Ticks * f)));
    }

    private void UpdateSpotifyProgress()
    {
        if (_media is null || _spotFill is null || _spotDragging) return;
        var total = _media.Duration;
        var now = _media.Position;
        _spotFill.ScaleX = total > TimeSpan.Zero ? Math.Clamp(now / total, 0, 1) : 0;
        _spotNow!.Text = Clock(now);
        _spotTotal!.Text = total > TimeSpan.Zero ? Clock(total) : "";
    }

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
