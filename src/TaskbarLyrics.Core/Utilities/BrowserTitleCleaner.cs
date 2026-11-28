using System.Text.RegularExpressions;

namespace TaskbarLyrics.Core.Utilities;

/// <summary>
/// Turns browser media titles (YouTube, YouTube Music, etc.) into clean song title / artist pairs
/// that lyric providers can match, e.g. "Artist - Song (Official Video) [4K]" by "ArtistVEVO"
/// becomes Title="Song", Artist="Artist".
/// </summary>
public static partial class BrowserTitleCleaner
{
    private static readonly string[] NoiseWords =
    [
        "official", "video", "audio", "lyric", "lyrics", "lyrical", "visualizer", "visualiser", "hd", "hq",
        "4k", "8k", "1080p", "720p", "mv", "m/v", "full song", "full video", "video song", "audio song",
        "music video", "remaster", "remastered", "explicit", "clean", "color coded", "eng sub", "english sub",
        "sub español", "letra", "with lyrics", "performance", "live", "teaser", "trailer", "out now",
        "new song", "latest", "song", "topic", "vevo", "jukebox", "romanized", "rom/eng", "han/rom/eng"
    ];

    // Big label / aggregator channels whose name is not the performer.
    private static readonly string[] LabelChannels =
    [
        "t-series", "tseries", "sony music", "zee music", "saregama", "tips official", "tips music", "yrf",
        "speed records", "white hill", "desi music factory", "eros now", "venus", "shemaroo", "times music",
        "aditya music", "lahari", "think music", "hybe labels", "smtown", "jyp entertainment", "1thek",
        "stone music", "mnet", "kbs", "sbs", "mbc", "the k-pop", "ultra music", "spinnin", "proximity",
        "trap nation", "chill nation", "mrsuicidesheep", "7clouds", "lyrical lemonade", "genius", "colors",
        "a colors show", "dance bar", "nhạc", "music", "records"
    ];

    public static (string Title, string Artist) Clean(string? rawTitle, string? rawArtist)
    {
        var title = (rawTitle ?? string.Empty).Trim();
        var artist = CleanChannel(rawArtist);

        title = SiteSuffix().Replace(title, string.Empty);
        title = StripNoiseBrackets(title);

        // Indian/label style: "Song Name | Movie | Singer | Label" -> first segment is the song.
        var pipeParts = title.Split(['|', '｜'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (pipeParts.Length > 1)
        {
            title = pipeParts[0];
            // "Song - Movie | Singer | Label": the left side of the dash is the song.
            var pipeDash = DashSeparator().Match(title);
            if (pipeDash.Success) title = title[..pipeDash.Index].Trim();
            if (IsLabel(rawArtist ?? string.Empty) || IsLabel(artist))
            {
                var singer = pipeParts.Skip(1).FirstOrDefault(LooksLikePersonCredit);
                if (singer is not null) artist = StripCreditPrefix(singer);
            }
        }

        // "Artist - Song" (most common on YouTube). Only split when the channel doesn't already
        // appear as the right-hand side, which would mean "Song - Artist".
        var dash = DashSeparator().Match(title);
        if (dash.Success)
        {
            var left = title[..dash.Index].Trim();
            var right = title[(dash.Index + dash.Length)..].Trim();
            if (left.Length > 0 && right.Length > 0)
            {
                if (!string.IsNullOrEmpty(artist) && Normalize(right).Contains(Normalize(artist)) &&
                    !Normalize(left).Contains(Normalize(artist)))
                {
                    title = left;
                    artist = right;
                }
                else
                {
                    title = right;
                    artist = left;
                }
            }
        }

        // Quoted song name: 'Artist "Song" MV'
        var quoted = QuotedTitle().Match(title);
        if (quoted.Success)
        {
            var before = title[..quoted.Index].Trim();
            title = quoted.Groups[1].Value.Trim();
            if (before.Length > 0) artist = before;
        }

        title = FeaturingSuffix().Replace(title, string.Empty);
        title = StripNoiseBrackets(title);
        artist = FeaturingSuffix().Replace(artist, string.Empty);
        title = TrailingNoise().Replace(title, string.Empty).Trim(' ', '-', '–', '—', ':', '·', '/');
        artist = artist.Trim(' ', '-', '–', '—', ':', '·', '/');

        if (title.Length == 0) title = (rawTitle ?? string.Empty).Trim();
        return (title, artist);
    }

    private static string CleanChannel(string? channel)
    {
        var value = (channel ?? string.Empty).Trim();
        value = TopicSuffix().Replace(value, string.Empty);
        value = VevoSuffix().Replace(value, string.Empty);
        value = OfficialSuffix().Replace(value, string.Empty);
        return value.Trim();
    }

    private static string StripNoiseBrackets(string text) =>
        Brackets().Replace(text, match =>
        {
            var inner = match.Groups["inner"].Value.ToLowerInvariant();
            return NoiseWords.Any(word => inner.Contains(word)) || FeatInner().IsMatch(inner)
                ? " "
                : match.Value;
        }).Replace("  ", " ").Trim();

    private static bool IsLabel(string artist)
    {
        var normalized = artist.ToLowerInvariant();
        return normalized.Length == 0 || LabelChannels.Any(label => normalized.Contains(label));
    }

    private static bool LooksLikePersonCredit(string segment)
    {
        var lower = segment.ToLowerInvariant();
        if (LabelChannels.Any(label => lower.Contains(label))) return false;
        if (NoiseWords.Any(word => lower == word)) return false;
        if (lower.StartsWith("singer", StringComparison.Ordinal) || lower.StartsWith("vocals", StringComparison.Ordinal) ||
            lower.StartsWith("sung by", StringComparison.Ordinal))
        {
            return true;
        }

        // Person names: 2-4 capitalized words, no digits (movie titles like "Aashiqui 2" are skipped).
        var words = segment.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 2 and <= 4 && !segment.Any(char.IsDigit) &&
               words.All(word => char.IsUpper(word[0]));
    }

    private static string StripCreditPrefix(string segment) =>
        CreditPrefix().Replace(segment, string.Empty).Trim();

    private static string Normalize(string text) =>
        new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    [GeneratedRegex(@"\s*[-–—|]\s*(YouTube|YouTube Music|SoundCloud|Spotify)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SiteSuffix();

    [GeneratedRegex(@"[\(\[【「『](?<inner>[^\)\]】」』]*)[\)\]】」』]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"\s+[-–—]\s+")]
    private static partial Regex DashSeparator();

    [GeneratedRegex(@"[""“「『]([^""”」』]{2,})[""”」』]")]
    private static partial Regex QuotedTitle();

    [GeneratedRegex(@"\s+(ft\.?|feat\.?|featuring|prod\.?(\s+by)?|x\s+)\s+.*$", RegexOptions.IgnoreCase)]
    private static partial Regex FeaturingSuffix();

    [GeneratedRegex(@"^(ft\.?|feat\.?|featuring|prod)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FeatInner();

    [GeneratedRegex(@"\s*\b(official\s+(music\s+)?(video|audio|lyric video|visualizer)|lyrics?|lyric video|full video( song)?|video song|mv|m/v)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingNoise();

    [GeneratedRegex(@"\s*-\s*Topic\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TopicSuffix();

    [GeneratedRegex(@"VEVO\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex VevoSuffix();

    [GeneratedRegex(@"\s*(Official|Music|Official Music|Official Channel)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex OfficialSuffix();

    [GeneratedRegex(@"^(singers?|vocals?|sung by|artist)\s*[:\-–]?\s*", RegexOptions.IgnoreCase)]
    private static partial Regex CreditPrefix();
}
