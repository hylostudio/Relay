using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace Relay.Manager.Services;

public sealed record MediaInfo(
    string Title, string Artist, string Album, string AppName, bool IsPlaying, bool IsPaused,
    bool CanPrevious, bool CanNext, bool CanPlayPause, ImageSource? Art,
    TimeSpan Position, TimeSpan Duration, DateTimeOffset PositionUpdated)
{
    public string Subtitle => string.IsNullOrWhiteSpace(Artist) ? AppName : Artist;

    /// <summary>Position now, extrapolated from the last timeline update while playing.</summary>
    public TimeSpan CurrentPosition
    {
        get
        {
            if (Duration <= TimeSpan.Zero) return TimeSpan.Zero;
            var p = Position;
            if (IsPlaying && PositionUpdated > DateTimeOffset.MinValue.AddYears(1)) p += DateTimeOffset.Now - PositionUpdated;
            return p < TimeSpan.Zero ? TimeSpan.Zero : p > Duration ? Duration : p;
        }
    }
}

/// <summary>
/// "Now playing" from Windows' media sessions (the same source as the Windows volume flyout):
/// Spotify, browsers, Media Player, VLC and anything else that reports to the system media controls.
/// </summary>
public sealed class MediaService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _artKey = "";
    private ImageSource? _art;
    private int _refreshing, _pending;
    private readonly SemaphoreSlim _attach = new(1, 1);

    public static MediaService Instance { get; } = new();

    public MediaInfo? Current { get; private set; }

    /// <summary>Raised on the UI thread whenever the song, playback state or session changes.</summary>
    public event EventHandler? Changed;

    public async Task StartAsync()
    {
        if (_manager != null) return;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => _ = AttachAsync();
            _manager.SessionsChanged += (_, _) => _ = AttachAsync();
            await AttachAsync();
        }
        catch (Exception)
        {
            _manager = null;  // media sessions unavailable (Windows N without the Media Feature Pack, policy...)
        }
    }

    private async Task AttachAsync()
    {
        await _attach.WaitAsync();
        try { AttachCore(); }
        catch (Exception) { }
        finally { _attach.Release(); }
        await RefreshAsync();
    }

    private void AttachCore()
    {
        var next = _manager?.GetCurrentSession();
        if (!ReferenceEquals(next, _session))
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }
            _session = next;
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
            }
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = RefreshAsync();
    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => _ = RefreshAsync();
    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        // Several change events arrive together for one song change: coalesce them, but never drop
        // the last one (a pending flag makes the running refresh read again).
        Interlocked.Exchange(ref _pending, 1);
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return;
        try
        {
            while (Interlocked.Exchange(ref _pending, 0) == 1)
            {
                await Task.Delay(120);
                await ReadAsync();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
        if (Volatile.Read(ref _pending) == 1) _ = RefreshAsync();
    }

    private async Task ReadAsync()
    {
        try
        {
            var session = _session;
            MediaInfo? info = null;
            if (session != null)
            {
                var props = await session.TryGetMediaPropertiesAsync();
                var playback = session.GetPlaybackInfo();
                var timeline = session.GetTimelineProperties();
                string title = props?.Title ?? "";
                string artist = props?.Artist ?? "";
                if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(artist))
                {
                    string key = session.SourceAppUserModelId + "|" + title + "|" + artist + "|" + (props?.AlbumTitle ?? "");
                    if (key != _artKey)
                    {
                        _artKey = key;
                        _art = props?.Thumbnail != null ? await LoadArtAsync(props.Thumbnail) : null;
                    }
                    var status = playback?.PlaybackStatus;
                    var controls = playback?.Controls;
                    info = new MediaInfo(
                        title, artist, props?.AlbumTitle ?? "", AppName(session.SourceAppUserModelId),
                        status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                        status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused,
                        controls?.IsPreviousEnabled ?? false, controls?.IsNextEnabled ?? false,
                        controls?.IsPlayPauseToggleEnabled ?? true, _art,
                        timeline?.Position ?? TimeSpan.Zero, timeline != null ? timeline.EndTime - timeline.StartTime : TimeSpan.Zero,
                        timeline?.LastUpdatedTime ?? DateTimeOffset.MinValue);
                }
            }
            Current = info;
            Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));
        }
        catch (Exception)
        {
            // The session ended while we were reading it; the next event refreshes again.
        }
    }

    private static async Task<ImageSource?> LoadArtAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var input = stream.AsStreamForRead();
            var buffer = new MemoryStream();
            await input.CopyToAsync(buffer);
            buffer.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 160;
            bmp.StreamSource = buffer;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string AppName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "Media";
        string s = id.ToLowerInvariant();
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("msedge")) return "Microsoft Edge";
        if (s.Contains("chrome")) return "Google Chrome";
        if (s.Contains("firefox")) return "Firefox";
        if (s.Contains("opera")) return "Opera";
        if (s.Contains("brave")) return "Brave";
        if (s.Contains("zunemusic") || s.Contains("media.player")) return "Media Player";
        if (s.Contains("vlc")) return "VLC";
        if (s.Contains("foobar")) return "foobar2000";
        if (s.Contains("musicbee")) return "MusicBee";
        if (s.Contains("tidal")) return "TIDAL";
        if (s.Contains("deezer")) return "Deezer";
        if (s.Contains("applemusic") || s.Contains("apple.music")) return "Apple Music";
        if (s.Contains("youtube")) return "YouTube Music";
        string name = id;
        int bang = name.IndexOf('!');
        if (bang > 0) name = name[(bang + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        int us = name.IndexOf('_');
        if (us > 0) name = name[..us];
        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name.Length == 0 ? "Media" : char.ToUpperInvariant(name[0]) + name[1..];
    }

    public Task PlayPauseAsync() => Run(s => s.TryTogglePlayPauseAsync());
    public Task NextAsync() => Run(s => s.TrySkipNextAsync());
    public Task PreviousAsync() => Run(s => s.TrySkipPreviousAsync());

    private async Task Run(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> action)
    {
        var s = _session;
        if (s == null) return;
        try { await action(s); }
        catch (Exception) { }
    }
}
