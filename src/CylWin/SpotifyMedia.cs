using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace CylWin;

/// <summary>
/// Acompanha o Spotify pelos controles de mídia do próprio Windows (os mesmos que aparecem
/// no aviso de volume). Funciona por eventos: não fica perguntando de tempos em tempos.
/// </summary>
public sealed class SpotifyMedia
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;

    /// <summary>Disparado (em outra thread) quando música, capa ou play/pause mudam.</summary>
    public event Action? Changed;

    public bool Available => _session is not null;
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public bool Playing { get; private set; }
    public ImageSource? Cover { get; private set; }
    /// <summary>Capa grande (240 px) para o modal do Spotify.</summary>
    public ImageSource? CoverLarge { get; private set; }
    public string Album { get; private set; } = "";

    // linha do tempo da música (o Spotify avisa quando muda; entre avisos, o tempo é calculado)
    private TimeSpan _position, _duration;
    private DateTimeOffset _positionAt;

    public TimeSpan Duration => _duration;

    /// <summary>Onde a música está agora.</summary>
    public TimeSpan Position
    {
        get
        {
            var p = _position + (Playing ? DateTimeOffset.Now - _positionAt : TimeSpan.Zero);
            return p < TimeSpan.Zero ? TimeSpan.Zero : p > _duration && _duration > TimeSpan.Zero ? _duration : p;
        }
    }

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.SessionsChanged += (_, _) => _ = PickSessionAsync();
            await PickSessionAsync();
        }
        catch
        {
            _manager = null; // Windows sem a API: o miniplayer só não aparece
        }
    }

    private async Task PickSessionAsync()
    {
        var spotify = _manager?.GetSessions().FirstOrDefault(s =>
            s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase));

        if (!ReferenceEquals(spotify, _session))
        {
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnProps;
                _session.PlaybackInfoChanged -= OnPlayback;
                _session.TimelinePropertiesChanged -= OnTimeline;
            }
            _session = spotify;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnProps;
                _session.PlaybackInfoChanged += OnPlayback;
                _session.TimelinePropertiesChanged += OnTimeline;
            }
            else
            {
                Title = Artist = Album = "";
                Cover = CoverLarge = null;
                _position = _duration = TimeSpan.Zero;
                Playing = false;
            }
        }

        ReadPlayback();
        ReadTimeline();
        await ReadPropsAsync();
        Changed?.Invoke();
    }

    private void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => ReadTimeline();

    private void ReadTimeline()
    {
        try
        {
            var t = _session?.GetTimelineProperties();
            if (t is null) return;
            _duration = t.EndTime - t.StartTime;
            _position = t.Position - t.StartTime;
            _positionAt = t.LastUpdatedTime;
            if (_positionAt.Year < 2000 || _positionAt > DateTimeOffset.Now) _positionAt = DateTimeOffset.Now;
        }
        catch { }
    }

    /// <summary>Pula para um ponto da música.</summary>
    public async Task SeekAsync(TimeSpan to)
    {
        if (_session is null) return;
        try
        {
            if (await _session.TryChangePlaybackPositionAsync(to.Ticks))
            {
                _position = to;
                _positionAt = DateTimeOffset.Now;
            }
        }
        catch { }
    }

    private async void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e)
    {
        await ReadPropsAsync();
        Changed?.Invoke();
    }

    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e)
    {
        ReadPlayback();
        ReadTimeline(); // pausar/tocar congela/solta o relógio da música
        Changed?.Invoke();
    }

    private void ReadPlayback()
    {
        try
        {
            Playing = _session?.GetPlaybackInfo().PlaybackStatus ==
                      GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch { Playing = false; }
    }

    private async Task ReadPropsAsync()
    {
        if (_session is null) return;
        try
        {
            var p = await _session.TryGetMediaPropertiesAsync();
            bool same = p.Title == Title && p.Artist == Artist && Cover is not null;
            Title = p.Title ?? "";
            Artist = p.Artist ?? "";
            Album = p.AlbumTitle ?? "";
            if (!same) (Cover, CoverLarge) = await LoadCoverAsync(p.Thumbnail);
            ReadTimeline();
        }
        catch { }
    }

    /// <summary>Capa em 40 px (o miniplayer mostra em 20 px) e em 240 px (modal): pouca memória.</summary>
    private static async Task<(ImageSource?, ImageSource?)> LoadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
    {
        if (thumb is null) return (null, null);
        try
        {
            using var ras = await thumb.OpenReadAsync();
            using var stream = ras.AsStreamForRead();
            var mem = new MemoryStream();
            await stream.CopyToAsync(mem);
            var bytes = mem.ToArray();
            return (Decode(bytes, 40), Decode(bytes, 240));
        }
        catch { return (null, null); }
    }

    private static ImageSource? Decode(byte[] bytes, int width)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = width;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public void PlayPause() => _ = _session?.TryTogglePlayPauseAsync();
    public void Next() => _ = _session?.TrySkipNextAsync();
    public void Previous() => _ = _session?.TrySkipPreviousAsync();
}
