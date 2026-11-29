using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Utilities;
using Windows.Media.Control;
using Windows.Storage.Streams;
using MediaManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace LyricsOnBar;

/// <summary>Snapshot of what is playing right now.</summary>
public sealed record NowPlaying(
    TrackInfo Track,
    bool IsPlaying,
    TimeSpan Position,
    DateTimeOffset PositionTakenAt,
    BitmapSource? Cover,
    string AppName)
{
    /// <summary>Playback position extrapolated to "now" (Spotify only reports position on seek/pause).</summary>
    public TimeSpan CurrentPosition
    {
        get
        {
            if (!IsPlaying) return Position;
            var estimate = Position + (DateTimeOffset.UtcNow - PositionTakenAt);
            return Track.Duration > TimeSpan.Zero && estimate > Track.Duration ? Track.Duration : estimate;
        }
    }
}

/// <summary>Shuffle on/off and repeat mode; null where the player doesn't support that control.</summary>
public sealed record PlayerModes(bool? Shuffle, Windows.Media.MediaPlaybackAutoRepeatMode? Repeat);

/// <summary>
/// Event-driven watcher over Windows' media sessions (the same source the volume flyout uses).
/// Prefers Spotify, then other music apps, then browsers (YouTube). No polling of the player.
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private MediaManager? _manager;
    private readonly HashSet<MediaSession> _hooked = [];
    private MediaSession? _session;
    private string? _coverTrackId;
    private BitmapSource? _cover;
    // Spotify first reports its own logo as the picture, then the album art a moment later: re-read on every update.
    private volatile bool _coverDirty;
    private string? _coverHash;      // bytes of the shown cover, to spot a stale picture after a skip
    private string? _previousHash;   // the previous song's cover
    private BitmapSource? _staleCover; // a picture identical to the previous song's: used only if nothing better arrives
    private bool _disposed;

    public MediaWatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await RefreshAsync();
        };
        // Some players (Spotify after a shuffle change, for one) switch songs without telling Windows.
        // While music plays, read the session again every few seconds so a missed change is caught.
        _poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(3) };
        _poll.Tick += (_, _) => { if (Current is { IsPlaying: true }) Schedule(); };
        _poll.Start();
    }

    private readonly DispatcherTimer _poll;

    /// <summary>After a button press the player changes state a moment later, often without an event: look again.</summary>
    private async void RecheckSoon()
    {
        foreach (var delay in new[] { 350, 900, 2000 })
        {
            await Task.Delay(delay);
            if (_disposed) return;
            _coverDirty = true;
            Schedule();
        }
    }

    public NowPlaying? Current { get; private set; }

    /// <summary>Raised on the UI thread when track, play state, position or cover changes.</summary>
    public event Action<NowPlaying?>? Changed;

    public async Task StartAsync()
    {
        _manager = await MediaManager.RequestAsync();
        _manager.SessionsChanged += (_, _) => Schedule();
        _manager.CurrentSessionChanged += (_, _) => Schedule();
        await RefreshAsync();
    }

    public void Schedule()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            _debounce.Stop();
            _debounce.Start();
        });
    }

    public async Task TogglePlayPauseAsync() { if (_session is { } s) await s.TryTogglePlayPauseAsync(); RecheckSoon(); }
    public async Task NextAsync() { if (_session is { } s) await s.TrySkipNextAsync(); RecheckSoon(); }
    public async Task PreviousAsync() { if (_session is { } s) await s.TrySkipPreviousAsync(); RecheckSoon(); }

    /// <summary>Shuffle / repeat state of the current player, or null when it doesn't report them.</summary>
    public PlayerModes? Modes
    {
        get
        {
            try
            {
                if (_session?.GetPlaybackInfo() is not { } info) return null;
                return new PlayerModes(
                    info.Controls.IsShuffleEnabled ? info.IsShuffleActive == true : null,
                    info.Controls.IsRepeatEnabled ? info.AutoRepeatMode ?? Windows.Media.MediaPlaybackAutoRepeatMode.None : null);
            }
            catch
            {
                return null;
            }
        }
    }

    public async Task ToggleShuffleAsync()
    {
        if (_session is { } s && Modes?.Shuffle is { } on) await s.TryChangeShuffleActiveAsync(!on);
        RecheckSoon();
    }

    /// <summary>Off → repeat all → repeat one → off, like the players' own button.</summary>
    public async Task CycleRepeatAsync()
    {
        if (_session is not { } s || Modes?.Repeat is not { } mode) return;
        await s.TryChangeAutoRepeatModeAsync(NextRepeat(mode));
        RecheckSoon();
    }

    public static Windows.Media.MediaPlaybackAutoRepeatMode NextRepeat(Windows.Media.MediaPlaybackAutoRepeatMode mode) => mode switch
    {
        Windows.Media.MediaPlaybackAutoRepeatMode.None => Windows.Media.MediaPlaybackAutoRepeatMode.List,
        Windows.Media.MediaPlaybackAutoRepeatMode.List => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
        _ => Windows.Media.MediaPlaybackAutoRepeatMode.None
    };

    public async Task SeekAsync(TimeSpan position)
    {
        if (_session is not { } s) return;
        if (await s.TryChangePlaybackPositionAsync(position.Ticks) && Current is { } now)
        {
            // Players confirm the new position a moment later; move lyrics and progress right away.
            Current = now with { Position = position, PositionTakenAt = DateTimeOffset.UtcNow };
            Changed?.Invoke(Current);
        }
    }

    private async Task RefreshAsync()
    {
        if (_manager is null || _disposed) return;
        try
        {
            var sessions = _manager.GetSessions();
            foreach (var session in sessions)
            {
                if (_hooked.Add(session))
                {
                    session.PlaybackInfoChanged += (_, _) => Schedule();
                    session.MediaPropertiesChanged += (_, _) =>
                    {
                        _coverDirty = true;
                        Schedule();
                    };
                    session.TimelinePropertiesChanged += (_, _) => Schedule();
                }
            }

            _hooked.RemoveWhere(s => !sessions.Contains(s));
            _session = PickSession(sessions);
            Current = _session is null ? null : await ReadAsync(_session);
        }
        catch
        {
            // Sessions vanish when players close; the next event re-scans.
            Current = null;
        }

        Changed?.Invoke(Current);
    }

    private static MediaSession? PickSession(IReadOnlyList<MediaSession> sessions)
    {
        var includeBrowsers = SettingsStore.Current.IncludeBrowsers;
        return sessions
            .Select(session => (session, info: SafePlayback(session)))
            .Where(x => includeBrowsers || !IsBrowser(x.session.SourceAppUserModelId))
            .OrderByDescending(x => x.info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            .ThenByDescending(x => IsSpotify(x.session.SourceAppUserModelId))
            .ThenBy(x => IsBrowser(x.session.SourceAppUserModelId))
            .Select(x => x.session)
            .FirstOrDefault();
    }

    private static GlobalSystemMediaTransportControlsSessionPlaybackInfo? SafePlayback(MediaSession session)
    {
        try { return session.GetPlaybackInfo(); } catch { return null; }
    }

    private async Task<NowPlaying?> ReadAsync(MediaSession session)
    {
        var props = await session.TryGetMediaPropertiesAsync();
        if (props is null || string.IsNullOrWhiteSpace(props.Title)) return null;

        var aumid = session.SourceAppUserModelId ?? string.Empty;
        var appName = FriendlyAppName(aumid);
        var title = props.Title.Trim();
        var artist = (props.Artist ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(artist)) artist = (props.AlbumArtist ?? string.Empty).Trim();
        if (appName == "Browser")
        {
            (title, artist) = BrowserTitleCleaner.Clean(title, artist);
        }

        // Spotify tags Bollywood/OST songs as 'Song [From "Movie"]'; lyric sites list them as just 'Song'.
        title = StripSoundtrackTag(title);

        var timeline = session.GetTimelineProperties();
        var playback = session.GetPlaybackInfo();
        var duration = timeline.EndTime - timeline.StartTime;
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        var isPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        var position = timeline.Position - timeline.StartTime;
        var takenAt = timeline.LastUpdatedTime;
        if (takenAt == default || takenAt > DateTimeOffset.UtcNow) takenAt = DateTimeOffset.UtcNow;

        var trackId = $"{appName}|{title}|{artist}";
        var track = new TrackInfo(trackId, title, artist, (props.AlbumTitle ?? string.Empty).Trim(), appName, duration);

        if (_coverTrackId != trackId)
        {
            _coverTrackId = trackId;
            _coverDirty = false;
            if (_coverHash is not null) _previousHash = _coverHash;
            _cover = null;
            _coverHash = null;
            _staleCover = null;
            await LoadCoverAsync(props.Thumbnail);
            _ = RecheckCoverAsync(trackId, title, artist);
        }
        else if (_coverDirty || (_cover is null && props.Thumbnail is not null))
        {
            _coverDirty = false;
            await LoadCoverAsync(props.Thumbnail);
        }

        return new NowPlaying(track, isPlaying, position, takenAt, _cover, appName);
    }

    /// <summary>
    /// Reads the player's picture. A picture identical to the previous song's is held back: after a skip, players often
    /// report the new title with the old cover for a moment.
    /// </summary>
    private async Task LoadCoverAsync(IRandomAccessStreamReference? thumbnail)
    {
        var (image, hash) = await ReadCoverAsync(thumbnail);
        if (image is null) return;
        if (hash == _previousHash && _cover is null)
        {
            _staleCover = image;
            return;
        }

        _cover = image;
        _coverHash = hash;
    }

    /// <summary>
    /// Players don't always send an update once the real cover is ready, and some never send one. Look again for
    /// about six seconds; then use a same-as-before picture (same album) or, failing that, look the cover up online.
    /// </summary>
    private async Task RecheckCoverAsync(string trackId, string title, string artist)
    {
        foreach (var delay in new[] { 800, 1500, 2500, 3000 })
        {
            await Task.Delay(delay);
            if (_disposed || _coverTrackId != trackId) return;
            _coverDirty = true;
            Schedule();
        }

        await Task.Delay(400);
        if (_disposed || _coverTrackId != trackId || _cover is not null) return;
        if (_staleCover is not null)
        {
            _cover = _staleCover; // the next song is from the same album
            _coverHash = _previousHash;
            Schedule();
            return;
        }

        Log.Info($"No cover from the player for '{title}'; looking it up online.");
        var found = await CoverLookup.FindAsync(title, artist);
        if (found is null || _disposed || _coverTrackId != trackId || _cover is not null) return;
        _cover = found;
        _coverHash = null;
        Schedule();
    }

    private static async Task<(BitmapSource? Image, string? Hash)> ReadCoverAsync(IRandomAccessStreamReference? reference)
    {
        if (reference is null) return (null, null);
        // The picture can be half-written while the player swaps it: try a few times.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(250);
            try
            {
                using var stream = await reference.OpenReadAsync();
                using var managed = stream.AsStreamForRead();
                using var copy = new MemoryStream();
                await managed.CopyToAsync(copy);
                if (copy.Length == 0) continue;
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(copy.GetBuffer().AsSpan(0, (int)copy.Length)));
                copy.Position = 0;
                return (CoverLookup.Decode(copy), hash);
            }
            catch
            {
                // retry
            }
        }

        return (null, null);
    }

    private static readonly System.Text.RegularExpressions.Regex SoundtrackTag = new(
        @"\s*(?:[\(\[]\s*From\s+[""“'][^""”']+[""”']\s*[\)\]]|-\s*From\s+[""“'][^""”']+[""”'])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static string StripSoundtrackTag(string title)
    {
        var cleaned = SoundtrackTag.Replace(title, string.Empty).Trim();
        return cleaned.Length > 0 ? cleaned : title;
    }

    public static bool IsSpotify(string? aumid) =>
        aumid?.Contains("spotify", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsBrowser(string? aumid) =>
        aumid is not null &&
        (aumid.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
         aumid.Contains("msedge", StringComparison.OrdinalIgnoreCase) ||
         aumid.Contains("firefox", StringComparison.OrdinalIgnoreCase) ||
         aumid.Contains("brave", StringComparison.OrdinalIgnoreCase) ||
         aumid.Contains("opera", StringComparison.OrdinalIgnoreCase) ||
         aumid.Contains("vivaldi", StringComparison.OrdinalIgnoreCase));

    private static string FriendlyAppName(string aumid)
    {
        if (IsSpotify(aumid)) return "Spotify";
        if (IsBrowser(aumid)) return "Browser";
        if (aumid.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)) return "AppleMusic";
        if (aumid.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase)) return "Media Player";
        var name = aumid.Split('!')[0];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public void Dispose()
    {
        _disposed = true;
        _debounce.Stop();
        _poll.Stop();
    }
}
