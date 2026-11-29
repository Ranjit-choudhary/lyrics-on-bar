using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using TaskbarLyrics.Core.Abstractions;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Utilities;

namespace TaskbarLyrics.Core.Services;

/// <summary>A last-resort lyric lookup, tried only after every normal source found nothing.</summary>
public interface ILyricFallback
{
    /// <summary>Returns synced lyrics and a short source label, or null.</summary>
    Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken);
}

/// <summary>
/// Wraps a source so one that keeps timing out (blocked or slow from the user's network) is skipped for a while
/// instead of holding every search for its full timeout, and so its failure reads as "not found", not "retry".
/// </summary>
public sealed class ResilientLyricSource(ILyricSource inner, TimeSpan timeout, int failuresBeforeSkip = 2, TimeSpan? skipFor = null)
    : ILyricSource, IDisposable
{
    private readonly TimeSpan _skipFor = skipFor ?? TimeSpan.FromMinutes(3);
    private int _failures;
    private long _skipUntilTicks;

    public LyricProviderId ProviderId => inner.ProviderId;

    public bool IsSkipping => Environment.TickCount64 < Interlocked.Read(ref _skipUntilTicks);

    public async Task<IReadOnlyList<SourceTrackCandidate>> SearchAsync(LyricSearchPlan plan, CancellationToken cancellationToken = default)
    {
        if (IsSkipping) return [];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            var result = await inner.SearchAsync(plan, cts.Token).ConfigureAwait(false);
            Interlocked.Exchange(ref _failures, 0);
            return result;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (Interlocked.Increment(ref _failures) >= failuresBeforeSkip)
            {
                Interlocked.Exchange(ref _skipUntilTicks, Environment.TickCount64 + (long)_skipFor.TotalMilliseconds);
                Interlocked.Exchange(ref _failures, 0);
                Log.Warn($"Lyric source {inner.ProviderId.Value} keeps failing; skipping it for {_skipFor.TotalMinutes:0} min.");
            }

            return [];
        }
    }

    public Task<RawLyricPayload?> FetchAsync(SourceTrackCandidate candidate, CancellationToken cancellationToken = default) =>
        inner.FetchAsync(candidate, cancellationToken);

    public void Dispose() => (inner as IDisposable)?.Dispose();
}

/// <summary>
/// Free-text LRCLIB search on the song title alone. Finds covers, remixes and re-uploads whose artist differs from
/// the original's (e.g. "AA23 Theme (Cover …)" → "23 Theme (From "Aa23")"). Only accepts a hit whose title contains
/// every word of the cleaned title, so generic one-word titles don't pick random songs.
/// </summary>
public sealed partial class LrcLibTitleFallback : ILyricFallback, IDisposable
{
    private readonly HttpClient _http;

    public LrcLibTitleFallback(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        if (http is null) _http.DefaultRequestHeaders.UserAgent.ParseAdd("LyricsOnBar/1.2 (+https://github.com/Ranjit-choudhary/lyrics-on-bar)");
    }

    public async Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken)
    {
        var query = CleanTitle(track.Title);
        var words = Words(query);
        if (words.Count == 0 || (words.Count < 2 && query.Length < 6)) return null;

        var url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query);
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var pick = Pick(json.RootElement, words, track.Duration);
        if (pick is null) return null;
        var document = ParseLrc(pick.Value.Synced);
        return document.Lines.Count == 0 ? null : (document, "LRCLIB · title match");
    }

    internal static (string Synced, string Name)? Pick(JsonElement results, IReadOnlyCollection<string> words, TimeSpan duration)
    {
        if (results.ValueKind != JsonValueKind.Array) return null;
        (string Synced, string Name, double Score)? best = null;
        foreach (var item in results.EnumerateArray())
        {
            if (item.TryGetProperty("instrumental", out var instrumental) && instrumental.ValueKind == JsonValueKind.True) continue;
            var synced = item.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            if (string.IsNullOrWhiteSpace(synced)) continue;
            var name = item.TryGetProperty("trackName", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var album = item.TryGetProperty("albumName", out var a) ? a.GetString() ?? string.Empty : string.Empty;
            var candidateWords = Words(name + " " + album);
            if (!words.All(w => candidateWords.Contains(w) || candidateWords.Any(c => c.Length > 2 && w.EndsWith(c, StringComparison.Ordinal) && w.Length - c.Length <= 2)))
                continue;

            var titleWords = Words(CleanTitle(name));
            var overlap = titleWords.Count == 0 ? 0 : titleWords.Count(words.Contains) / (double)Math.Max(titleWords.Count, words.Count);
            var seconds = item.TryGetProperty("duration", out var d) && d.TryGetDouble(out var value) ? value : 0;
            var durationScore = duration > TimeSpan.Zero && seconds > 0 ? 1 - Math.Min(1, Math.Abs(seconds - duration.TotalSeconds) / 60) : 0;
            var score = overlap * 2 + durationScore;
            if (best is null || score > best.Value.Score) best = (synced!, name, score);
        }

        return best is { } b ? (b.Synced, b.Name) : null;
    }

    /// <summary>Drops bracketed parts, "feat.", "cover", "lyrics" and similar so only the song's own name is left.</summary>
    public static string CleanTitle(string title)
    {
        var t = BracketRegex().Replace(title, " ");
        t = DashTailRegex().Replace(t, string.Empty);
        t = FeatTailRegex().Replace(t, string.Empty);
        t = NoiseRegex().Replace(t, " ");
        return SpaceRegex().Replace(t, " ").Trim();
    }

    private static HashSet<string> Words(string text) =>
        WordRegex().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length > 1 || char.IsDigit(w[0])).ToHashSet(StringComparer.Ordinal);

    public static LyricDocument ParseLrc(string lrc)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var matches = TimeTagRegex().Matches(raw);
            if (matches.Count == 0) continue;
            var text = raw[(matches[^1].Index + matches[^1].Length)..].Trim();
            foreach (Match m in matches)
            {
                var minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var seconds = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                lines.Add(new LyricLine(TimeSpan.FromSeconds(minutes * 60 + seconds), text));
            }
        }

        return new LyricDocument(lines.OrderBy(l => l.Timestamp).ToList());
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"[\(\[\{「【][^\)\]\}」】]*[\)\]\}」】]")]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\s+[-–—|]\s+.*$")]
    private static partial Regex DashTailRegex();

    [GeneratedRegex(@"\b(cover|lyrics?|lyrical|official|video|audio|remix|version|lofi|lo-fi|slowed|reverb)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseRegex();

    [GeneratedRegex(@"\s(feat|ft)\.?\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex FeatTailRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2}(?:\.\d{1,3})?)\]")]
    private static partial Regex TimeTagRegex();
}
