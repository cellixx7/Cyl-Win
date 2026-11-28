using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Spotify: com o mouse parado no miniplayer abre o modal (capa grande, música, artista,
/// álbum e botões). A barra de progresso fica no próprio miniplayer, quando a largura que você
/// deu à barra deixa espaço para ela; clique ou arraste para pular.
/// </summary>
public partial class TopBar
{
    private HoverPopup? _spot;
    private Border? _spotCover;
    private TextBlock? _spotTitle, _spotArtist, _spotAlbum, _spotPlayIcon;

    // progresso no miniplayer
    private StackPanel? _inline;
    private Grid? _inlineSeek;
    private TextBlock? _inlineNow, _inlineTotal;
    private ScaleTransform? _inlineFill;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _seekDragging;

    private void SetupSpotifyPopup()
    {
        HoverOpen(SongButton, OpenSpotifyPopup); // só a capa/música: o progresso e os botões não abrem o modal
        BuildInlineProgress();
        _progressTimer.Tick += (_, _) => UpdateInlineProgress();
    }

    // ---------------- modal ----------------

    private void OpenSpotifyPopup()
    {
        if (_media is null || !_media.Available) return;
        if (_spot is null)
        {
            var root = new StackPanel();
            _spotCover = new Border { Width = 268, Height = 268, CornerRadius = new CornerRadius(Theme.RadiusItem), Background = Brush("Track"), Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(_spotCover);

            _spotTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _spotArtist = new TextBlock { Foreground = Brush("InkSoft"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            _spotAlbum = new TextBlock { Foreground = Brush("InkSoft"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), Opacity = 0.8 };
            root.Children.Add(_spotTitle);
            root.Children.Add(_spotArtist);
            root.Children.Add(_spotAlbum);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(IconButton("", "Anterior", () => _media?.Previous()));
            _spotPlayIcon = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 18 };
            var play = new Button { Style = (Style)FindResource("SmallButton"), Content = _spotPlayIcon, ToolTip = "Tocar / pausar", Margin = new Thickness(10, 0, 10, 0) };
            play.Click += (_, _) => _media?.PlayPause();
            buttons.Children.Add(play);
            buttons.Children.Add(IconButton("", "Próxima", () => _media?.Next()));
            root.Children.Add(buttons);

            _spot = MakePopup(Player, PopupPanel(300, root), 400);
        }
        foreach (var hp in _popups) if (hp != _spot && hp.Popup.IsOpen) Close(hp);
        UpdateSpotifyPopup();
        Open(_spot);
    }

    /// <summary>Atualiza capa, textos e botões (chamado também quando a música muda).</summary>
    private void UpdateSpotifyPopup()
    {
        UpdateInlineProgress();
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
    }

    // ---------------- progresso no miniplayer ----------------

    private void BuildInlineProgress()
    {
        _inline = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 4, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        _inlineNow = new TextBlock { FontSize = 11, Foreground = Brush("InkSoft"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 30, TextAlignment = TextAlignment.Right };
        _inlineTotal = new TextBlock { FontSize = 11, Foreground = Brush("InkSoft"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 30 };

        _inlineSeek = new Grid { Height = 18, Margin = new Thickness(8, 0, 8, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        _inlineSeek.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Brush("Track"), VerticalAlignment = VerticalAlignment.Center });
        _inlineFill = new ScaleTransform(0, 1);
        _inlineSeek.Children.Add(new Border
        {
            Height = 3, CornerRadius = new CornerRadius(1.5), Background = Brush("Accent"), VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _inlineFill, RenderTransformOrigin = new Point(0, 0.5),
        });

        // clique pula na hora; arrastando, o traço acompanha e pula ao soltar
        double Fraction(MouseEventArgs e) => Math.Clamp(e.GetPosition(_inlineSeek).X / Math.Max(1, _inlineSeek.ActualWidth), 0, 1);
        void Preview(double f)
        {
            _inlineFill.ScaleX = f;
            if (_media is not null) _inlineNow.Text = Clock(TimeSpan.FromTicks((long)(_media.Duration.Ticks * f)));
        }
        _inlineSeek.MouseLeftButtonDown += (_, e) =>
        {
            if (_media is null || _media.Duration <= TimeSpan.Zero) return;
            _seekDragging = true;
            _inlineSeek.CaptureMouse();
            Preview(Fraction(e));
            e.Handled = true;
        };
        _inlineSeek.MouseMove += (_, e) => { if (_seekDragging) Preview(Fraction(e)); };
        _inlineSeek.MouseLeftButtonUp += async (_, e) =>
        {
            if (!_seekDragging || _media is null) return;
            _seekDragging = false;
            _inlineSeek.ReleaseMouseCapture();
            await _media.SeekAsync(TimeSpan.FromTicks((long)(_media.Duration.Ticks * Fraction(e))));
            UpdateInlineProgress();
        };

        _inline.Children.Add(_inlineNow);
        _inline.Children.Add(_inlineSeek);
        _inline.Children.Add(_inlineTotal);
        Player.Children.Add(_inline);
    }

    /// <summary>
    /// Mostra o progresso só se sobrar espaço na barra (depende da largura que você escolheu)
    /// e anda com a música. Sem espaço, some e o relógio dele para.
    /// </summary>
    private void UpdateInlineProgress()
    {
        if (_inline is null || _inlineSeek is null) return;
        bool playerOn = _media is { Available: true } && Player.Visibility == Visibility.Visible && _media.Duration > TimeSpan.Zero;

        // espaço livre = barra − (Cyl + miniplayer sem o progresso + lado direito)
        double inlineNow = _inline.Visibility == Visibility.Visible ? _inline.ActualWidth + _inline.Margin.Left + _inline.Margin.Right : 0;
        double used = PcButton.ActualWidth + (Player.ActualWidth - inlineNow) + Player.Margin.Left + RightPanel.ActualWidth + Bar.Padding.Left + Bar.Padding.Right;
        double free = Bar.ActualWidth - used - 24;
        const double times = 30 + 30 + 16 + 12; // textos de tempo e margens
        bool fits = playerOn && free >= times + 80;

        if (!fits)
        {
            _inline.Visibility = Visibility.Collapsed;
            _progressTimer.Stop();
            return;
        }
        _inlineSeek.Width = Math.Min(300, free - times);
        _inline.Visibility = Visibility.Visible;
        if (!_progressTimer.IsEnabled) _progressTimer.Start();

        if (_seekDragging) return;
        var total = _media!.Duration;
        var now = _media.Position;
        _inlineFill!.ScaleX = Math.Clamp(now / total, 0, 1);
        _inlineNow!.Text = Clock(now);
        _inlineTotal!.Text = Clock(total);
    }

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
