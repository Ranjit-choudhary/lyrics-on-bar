using TaskbarLyrics.Core.Abstractions;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Services;

namespace LyricsOnBar;

/// <summary>
/// Thin wrapper over the TaskbarLyrics lyric engine: finds synced lyrics (LRCLIB → QQ Music → NetEase → Kugou,
/// synced beats plain; then a title-only match and JioSaavn as last resorts), keeps them in sync with playback,
/// and writes them in English letters.
/// </summary>
public sealed class LyricEngine : IDisposable
{
    private readonly LyricSyncService _sync;
    private readonly EnglishReadabilityEnricher _readability;
    private readonly TrackLyricOffsetStore _offsets = new();
    private ReadabilityOptions _options = SettingsStore.Current.Readability;
    private readonly JsonResolvedLyricCache _resolvedCache;

    public LyricEngine()
    {
        // A source that keeps timing out from this network is skipped for a few minutes, so one slow
        // provider can't hold "Searching lyrics…" for its full timeout (plus retries) on every song.
        var sources = new ILyricSource[]
        {
            new ResilientLyricSource(new LrcLibLyricSource(), TimeSpan.FromSeconds(6)),
            new ResilientLyricSource(new QqMusicLyricSource(), TimeSpan.FromSeconds(4)),
            new ResilientLyricSource(new NeteaseLyricSource(), TimeSpan.FromSeconds(4)),
            new ResilientLyricSource(new KugouLyricSource(), TimeSpan.FromSeconds(4))
        };
        _resolvedCache = JsonResolvedLyricCache.CreateDefault();
        var coordinator = new LyricResolutionCoordinator(
            sources,
            [new LyricifyPayloadDecoder()],
            [new LyricifyPayloadParser()],
            LyricPipelineCache.CreateDefault(),
            resolvedLyricCache: _resolvedCache);
        _readability = new EnglishReadabilityEnricher(
            () => _options,
            System.IO.Path.Combine(SettingsStore.Folder, "readability-cache.json"));
        _sync = new LyricSyncService(
            coordinator,
            getTrackLeadTime: (track, source) => TimeSpan.FromMilliseconds(_offsets.GetOffsetMilliseconds(track, source)),
            enricher: _readability,
            fallback: new LyricFallbackChain(new SettingsGatedFallback(_titleFallback), _jioSaavn));
    }

    private readonly LrcLibTitleFallback _titleFallback = new();
    private readonly JioSaavnFallback _jioSaavn = new();

    /// <summary>Title-only LRCLIB match (covers, re-uploads), used only when the setting is on.</summary>
    private sealed class SettingsGatedFallback(ILyricFallback inner) : ILyricFallback
    {
        public Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken) =>
            SettingsStore.Current.TitleMatchFallback
                ? inner.FindAsync(track, cancellationToken)
                : Task.FromResult<(LyricDocument, string)?>(null);
    }

    public string? LyricSource => _sync.CurrentLyricSourceApp;
    public bool IsSearching => _sync.IsSearching;
    public LyricDocument? Document => _sync.CurrentDocument;

    public Task<LyricDisplayFrame> GetFrameAsync(NowPlaying? playing) =>
        _sync.GetDisplayFrameAsync(playing is null
            ? new PlaybackSnapshot(false, TimeSpan.Zero, null)
            : new PlaybackSnapshot(playing.IsPlaying, playing.CurrentPosition, playing.Track));

    public void ApplyReadability(ReadabilityOptions options)
    {
        if (options == _options) return;
        _options = options;
        _sync.RefreshReadability();
    }

    public int GetOffsetMs(TrackInfo track) =>
        LyricSource is { } source ? _offsets.GetOffsetMilliseconds(track, source) : 0;

    public async Task NudgeOffsetAsync(TrackInfo track, int deltaMs)
    {
        if (LyricSource is not { } source) return;
        var next = Math.Clamp(_offsets.GetOffsetMilliseconds(track, source) + deltaMs, -10_000, 10_000);
        await _offsets.SetOffsetAsync(track, source, next);
    }

    public async Task ResetOffsetAsync(TrackInfo track)
    {
        if (LyricSource is { } source) await _offsets.SetOffsetAsync(track, source, 0);
    }

    /// <summary>Forgets cached lyrics so the current song is searched again.</summary>
    public void ClearCache()
    {
        LyricPipelineCache.ClearDefault();
        _resolvedCache.Clear();
        _sync.Reset();
    }

    public void Dispose()
    {
        _sync.Dispose();
        _readability.Dispose();
        _offsets.Dispose();
        _titleFallback.Dispose();
        _jioSaavn.Dispose();
    }
}
