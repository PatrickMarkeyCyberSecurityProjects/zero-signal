using System.Diagnostics;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace ZeroSignal.Music;

public sealed record NowPlaying(
    bool Connected, bool AppRunning, string Status, string Title, string Artist, string Album,
    double PositionSec, double DurationSec, long PositionStampMs, bool CanNext, bool CanPrevious,
    bool CanSeek, bool? Shuffle, string? Repeat, int ArtVersion);

/// <summary>
/// Talks to the official Apple Music app for Windows through the System Media Transport
/// Controls: the same supported channel the Windows volume flyout and media keys use.
/// It reads what is playing and sends transport commands. It never touches the audio stream.
/// </summary>
public sealed class AppleMusicSession : IDisposable
{
    public const string ProcessName = "AppleMusic";
    private const string AppIdFragment = "AppleMusic";

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _artVersion;

    public NowPlaying Current { get; private set; } = Empty(false);
    public byte[]? Artwork { get; private set; }
    public event Action? Changed;
    public event Action? ArtworkChanged;

    private static NowPlaying Empty(bool running) =>
        new(false, running, "offline", "", "", "", 0, 0, 0, false, false, false, null, null, 0);

    public static int? FindProcessId()
    {
        var procs = Process.GetProcessesByName(ProcessName);
        try { return procs.Length > 0 ? procs[0].Id : null; }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += (_, _) => _ = RebindAsync();
        await RebindAsync();
    }

    /// <summary>App ids of every media session Windows currently knows about (diagnostics).</summary>
    public IReadOnlyList<string> SessionIds() =>
        _manager?.GetSessions().Select(s => s.SourceAppUserModelId).ToList() ?? new List<string>();

    private async Task RebindAsync()
    {
        if (_manager == null) return;
        var next = _manager.GetSessions().FirstOrDefault(s =>
            s.SourceAppUserModelId.Contains(AppIdFragment, StringComparison.OrdinalIgnoreCase));
        // Apple Music drops its session when playback stops and creates a new one later, so always
        // rebind to the object Windows currently reports rather than trusting the app id alone.
        if (!ReferenceEquals(next, _session))
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnMediaChanged;
                _session.PlaybackInfoChanged -= OnPlaybackChanged;
                _session.TimelinePropertiesChanged -= OnTimelineChanged;
            }
            _session = next;
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnMediaChanged;
                _session.PlaybackInfoChanged += OnPlaybackChanged;
                _session.TimelinePropertiesChanged += OnTimelineChanged;
            }
        }
        await RefreshAsync(true);
    }

    private void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync(true);
    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync(false);
    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => _ = RefreshAsync(false);

    public async Task RefreshAsync(bool media)
    {
        await _gate.WaitAsync();
        try
        {
            var s = _session;
            if (s == null)
            {
                bool running = FindProcessId() != null;
                if (Current.Connected || Current.AppRunning != running) { Current = Empty(running); Artwork = null; Changed?.Invoke(); ArtworkChanged?.Invoke(); }
                return;
            }

            string title = Current.Title, artist = Current.Artist, album = Current.Album;
            if (media || !Current.Connected)
            {
                try
                {
                    var props = await s.TryGetMediaPropertiesAsync();
                    title = props.Title ?? "";
                    artist = props.Artist ?? "";
                    album = props.AlbumTitle ?? "";
                    // Apple Music for Windows reports "Artist — Album" in the artist field.
                    int dash = artist.IndexOf(" \u2014 ", StringComparison.Ordinal);
                    if (dash > 0)
                    {
                        if (album.Length == 0) album = artist[(dash + 3)..];
                        artist = artist[..dash];
                    }
                    bool trackChanged = title != Current.Title || artist != Current.Artist || album != Current.Album;
                    var art = await ReadThumbnailAsync(props.Thumbnail);
                    if (trackChanged || !SameBytes(art, Artwork))
                    {
                        Artwork = art;
                        _artVersion++;
                        ArtworkChanged?.Invoke();
                    }
                }
                catch { /* the session can vanish between events */ }
            }

            var info = s.GetPlaybackInfo();
            var tl = s.GetTimelineProperties();
            var c = info.Controls;
            string status = info.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "playing",
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "paused",
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "stopped",
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => "changing",
                _ => "idle",
            };
            double dur = (tl.EndTime - tl.StartTime).TotalSeconds;
            Current = new NowPlaying(true, true, status, title, artist, album,
                tl.Position.TotalSeconds, dur, tl.LastUpdatedTime.ToUnixTimeMilliseconds(),
                c.IsNextEnabled, c.IsPreviousEnabled, c.IsPlaybackPositionEnabled && dur > 0,
                info.IsShuffleActive,
                info.AutoRepeatMode switch
                {
                    Windows.Media.MediaPlaybackAutoRepeatMode.Track => "one",
                    Windows.Media.MediaPlaybackAutoRepeatMode.List => "all",
                    Windows.Media.MediaPlaybackAutoRepeatMode.None => "off",
                    _ => null,
                },
                _artVersion);
            Changed?.Invoke();
        }
        catch { }
        finally { _gate.Release(); }
    }

    private static bool SameBytes(byte[]? a, byte[]? b) =>
        ReferenceEquals(a, b) || (a != null && b != null && a.AsSpan().SequenceEqual(b));

    private static async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 8_000_000) return null;
            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[stream.Size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch { return null; }
    }

    public async Task<bool> CommandAsync(string command, double value = 0)
    {
        var s = _session;
        if (s == null) return false;
        try
        {
            return command switch
            {
                "toggle" => await s.TryTogglePlayPauseAsync(),
                "play" => await s.TryPlayAsync(),
                "pause" => await s.TryPauseAsync(),
                "next" => await s.TrySkipNextAsync(),
                "previous" => await s.TrySkipPreviousAsync(),
                "seek" => await s.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(value).Ticks),
                "shuffle" => await s.TryChangeShuffleActiveAsync(!(s.GetPlaybackInfo().IsShuffleActive ?? false)),
                "repeat" => await s.TryChangeAutoRepeatModeAsync(s.GetPlaybackInfo().AutoRepeatMode switch
                {
                    Windows.Media.MediaPlaybackAutoRepeatMode.None => Windows.Media.MediaPlaybackAutoRepeatMode.List,
                    Windows.Media.MediaPlaybackAutoRepeatMode.List => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
                    _ => Windows.Media.MediaPlaybackAutoRepeatMode.None,
                }),
                _ => false,
            };
        }
        catch { return false; }
    }

    public void Dispose() => _gate.Dispose();
}
