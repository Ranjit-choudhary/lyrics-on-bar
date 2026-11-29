using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Utilities;

namespace TaskbarLyrics.Core.Services;

/// <summary>Tries each fallback in turn and returns the first hit.</summary>
public sealed class LyricFallbackChain(params ILyricFallback[] fallbacks) : ILyricFallback
{
    public async Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken)
    {
        foreach (var fallback in fallbacks)
        {
            try
            {
                if (await fallback.FindAsync(track, cancellationToken).ConfigureAwait(false) is { } hit) return hit;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Warn($"Lyric fallback {fallback.GetType().Name} failed: {exception.Message}");
            }
        }

        return null;
    }
}

/// <summary>
/// JioSaavn, India's big music service, has lyrics for many Hindi, Punjabi, Tamil, Telugu and other Indian songs that
/// the synced-lyric databases lack. Its lyrics are plain text, so lines are spread across the song (longer lines get
/// more time) and the source is labelled "timing estimated"; the user can nudge the sync. Tried only when every other
/// source found nothing. Accepts a result only when the title words, an artist and (when known) the length all match.
/// </summary>
public sealed class JioSaavnFallback : ILyricFallback, IDisposable
{
    private const string Api = "https://www.jiosaavn.com/api.php?_format=json&_marker=0&api_version=4&ctx=web6dot0";
    private readonly HttpClient _http;

    public JioSaavnFallback(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1024 * 1024 };
        if (http is null) _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) LyricsOnBar");
    }

    public async Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken)
    {
        var title = LrcLibTitleFallback.CleanTitle(track.Title);
        var artist = track.Artist.Split([',', '&'], 2)[0].Trim();
        if (title.Length == 0) return null;

        var query = Uri.EscapeDataString($"{title} {artist}".Trim());
        var search = await GetJsonAsync($"{Api}&__call=search.getResults&n=8&q={query}", cancellationToken).ConfigureAwait(false);
        if (search is null) return null;
        string? id;
        TimeSpan length;
        using (search)
        {
            (id, length) = Pick(search.RootElement, title, track.Artist, track.Duration);
        }

        if (id is null) return null;
        using var lyrics = await GetJsonAsync($"{Api}&__call=lyrics.getLyrics&lyrics_id={Uri.EscapeDataString(id)}", cancellationToken)
            .ConfigureAwait(false);
        if (lyrics is null || !lyrics.RootElement.TryGetProperty("lyrics", out var text) || text.ValueKind != JsonValueKind.String) return null;

        var duration = track.Duration > TimeSpan.Zero ? track.Duration : length;
        var document = Spread(SplitLines(text.GetString()!), duration);
        return document.Lines.Count == 0 ? null : (document, "JioSaavn · timing estimated");
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try { return JsonDocument.Parse(body); } catch (JsonException) { return null; }
    }

    /// <summary>The best search result that has lyrics and matches the song, or null.</summary>
    internal static (string? Id, TimeSpan Length) Pick(JsonElement root, string cleanTitle, string artists, TimeSpan duration)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return (null, TimeSpan.Zero);
        var titleWords = Words(cleanTitle);
        var artistWords = Words(artists);
        if (titleWords.Count == 0) return (null, TimeSpan.Zero);

        foreach (var item in results.EnumerateArray())
        {
            if (!item.TryGetProperty("more_info", out var info) || info.ValueKind != JsonValueKind.Object) continue;
            if (Text(info, "has_lyrics") != "true") continue;
            var id = Text(item, "id");
            if (string.IsNullOrEmpty(id)) continue;

            // Every word of the song's name must be in the result's name (covers "Tum Hi Ho (From "Aashiqui 2")").
            var name = WebUtility.HtmlDecode(Text(item, "title"));
            var nameWords = Words(LrcLibTitleFallback.CleanTitle(name));
            if (!titleWords.All(nameWords.Contains) || nameWords.Count > titleWords.Count + 3) continue;

            // At least one artist must match, when the player told us any.
            if (artistWords.Count > 0)
            {
                var resultArtists = new List<string> { WebUtility.HtmlDecode(Text(item, "subtitle")) };
                if (info.TryGetProperty("artistMap", out var map) && map.TryGetProperty("primary_artists", out var primary) &&
                    primary.ValueKind == JsonValueKind.Array)
                {
                    resultArtists.AddRange(primary.EnumerateArray().Select(a => WebUtility.HtmlDecode(Text(a, "name"))));
                }

                var resultWords = Words(string.Join(" ", resultArtists));
                if (!artistWords.Any(resultWords.Contains)) continue;
            }

            // Same recording: within 20 seconds of the playing song's length.
            var seconds = int.TryParse(Text(info, "duration"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
            if (duration > TimeSpan.Zero && seconds > 0 && Math.Abs(duration.TotalSeconds - seconds) > 20) continue;
            return (id, TimeSpan.FromSeconds(seconds));
        }

        return (null, TimeSpan.Zero);
    }

    internal static List<string> SplitLines(string lyrics) =>
        WebUtility.HtmlDecode(lyrics.Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase).Replace("<br/>", "\n", StringComparison.OrdinalIgnoreCase))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0)
            .ToList();

    /// <summary>
    /// Gives plain lines rough timestamps: skips a short intro and outro and shares the rest by line length, so the
    /// bar moves through the song at about the right pace.
    /// </summary>
    internal static LyricDocument Spread(IReadOnlyList<string> lines, TimeSpan duration)
    {
        if (lines.Count == 0) return new LyricDocument([]);
        if (duration <= TimeSpan.Zero) duration = TimeSpan.FromSeconds(Math.Max(120, lines.Count * 4));
        var start = Math.Max(5, duration.TotalSeconds * 0.06);
        var end = duration.TotalSeconds - Math.Max(8, duration.TotalSeconds * 0.08);
        if (end <= start) (start, end) = (0, duration.TotalSeconds);

        var weights = lines.Select(line => 4.0 + line.Length).ToArray();
        var total = weights.Sum();
        var at = start;
        var result = new List<LyricLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            result.Add(new LyricLine(TimeSpan.FromSeconds(at), lines[i]));
            at += (end - start) * weights[i] / total;
        }

        return new LyricDocument(result);
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString()
            : string.Empty;

    private static HashSet<string> Words(string text) =>
        text.ToLowerInvariant()
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new string(word.Where(char.IsLetterOrDigit).ToArray()))
            .Where(word => word.Length > 1 || (word.Length == 1 && char.IsDigit(word[0])))
            .ToHashSet(StringComparer.Ordinal);

    private static readonly char[] Separators = [' ', ',', '&', '-', '/', '(', ')', '[', ']', '.', '\'', '"', ':'];

    public void Dispose() => _http.Dispose();
}
