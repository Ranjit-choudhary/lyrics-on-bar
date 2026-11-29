using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media.Imaging;
using TaskbarLyrics.Core.Utilities;

namespace LyricsOnBar;

/// <summary>
/// Finds album art online when the music app gives Windows no picture (some Spotify songs, most browser music).
/// Uses Apple's free iTunes Search API with the song's title and artist; results are kept for this session.
/// </summary>
internal static class CoverLookup
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    private static readonly Dictionary<string, BitmapSource?> Cache = new();

    public static async Task<BitmapSource?> FindAsync(string title, string artist)
    {
        var key = $"{title}|{artist}".ToLowerInvariant();
        if (Cache.TryGetValue(key, out var cached)) return cached;
        BitmapSource? result = null;
        try
        {
            var firstArtist = artist.Split([',', '&'], 2)[0].Trim();
            var term = Uri.EscapeDataString($"{title} {firstArtist}".Trim());
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://itunes.apple.com/search?media=music&entity=song&limit=5&term={term}"));
            string? url = null;
            foreach (var item in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                var name = item.TryGetProperty("trackName", out var n) ? n.GetString() : null;
                var by = item.TryGetProperty("artistName", out var a) ? a.GetString() : null;
                if (!Similar(name, title) || (firstArtist.Length > 0 && !Similar(by, firstArtist))) continue;
                url = item.TryGetProperty("artworkUrl100", out var art) ? art.GetString() : null;
                if (url is not null) break;
            }

            // Only download pictures from Apple's own image servers.
            if (url is not null && (!Uri.TryCreate(url, UriKind.Absolute, out var artUri) || artUri.Scheme != Uri.UriSchemeHttps ||
                                    !artUri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase)))
            {
                url = null;
            }

            if (url is not null)
            {
                // Same picture, larger: …/100x100bb.jpg → …/300x300bb.jpg
                url = url.Replace("100x100bb", "300x300bb", StringComparison.Ordinal);
                using var image = new MemoryStream(await Http.GetByteArrayAsync(url));
                result = Decode(image);
            }
            else
            {
                Log.Info($"No online cover found for '{title}'.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Online cover lookup failed: {ex.Message}");
        }

        Cache[key] = result;
        return result;
    }

    public static BitmapSource Decode(Stream stream)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 192;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Loose match: same letters and digits, or one contains the other ("Song" vs "Song - Remastered").</summary>
    private static bool Similar(string? a, string b)
    {
        static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (a is null) return false;
        var (x, y) = (Norm(a), Norm(b));
        return x.Length > 0 && y.Length > 0 && (x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal));
    }
}
