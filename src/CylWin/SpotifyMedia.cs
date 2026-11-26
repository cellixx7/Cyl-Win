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
            }
            _session = spotify;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnProps;
                _session.PlaybackInfoChanged += OnPlayback;
            }
            else
            {
                Title = Artist = "";
                Cover = null;
                Playing = false;
            }
        }

        ReadPlayback();
        await ReadPropsAsync();
        Changed?.Invoke();
    }

    private async void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e)
    {
        await ReadPropsAsync();
        Changed?.Invoke();
    }

    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e)
    {
        ReadPlayback();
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
            if (!same) Cover = await LoadCoverAsync(p.Thumbnail);
        }
        catch { }
    }

    /// <summary>Capa reduzida para 40 px (o miniplayer mostra em 20 px): quase nada de memória.</summary>
    private static async Task<ImageSource?> LoadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
    {
        if (thumb is null) return null;
        try
        {
            using var ras = await thumb.OpenReadAsync();
            using var stream = ras.AsStreamForRead();
            var mem = new MemoryStream();
            await stream.CopyToAsync(mem);
            mem.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 40;
            bmp.StreamSource = mem;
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
