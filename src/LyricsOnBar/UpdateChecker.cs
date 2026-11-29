using System.Net.Http;
using System.Text.Json;

namespace LyricsOnBar;

public sealed record UpdateInfo(string Version, string PageUrl, bool IsNewer);

/// <summary>Asks GitHub for the latest published release of this app.</summary>
internal static class UpdateChecker
{
    public const string Repository = "Ranjit-choudhary/lyrics-on-bar";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases";

    private static readonly HttpClient Http = CreateClient();

    public static Version CurrentVersion => typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0);

    public static async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var tag = json.RootElement.GetProperty("tag_name").GetString() ?? string.Empty;
            var page = json.RootElement.TryGetProperty("html_url", out var url) ? url.GetString() ?? ReleasesPage : ReleasesPage;
            // Only follow links back to this project's own GitHub pages.
            if (!page.StartsWith($"https://github.com/{Repository}/", StringComparison.OrdinalIgnoreCase)) page = ReleasesPage;
            var text = tag.TrimStart('v', 'V');
            if (!Version.TryParse(text, out var latest)) return null;
            var current = CurrentVersion;
            var isNewer = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build)) >
                          new Version(current.Major, current.Minor, Math.Max(0, current.Build));
            return new UpdateInfo(text, page, isNewer);
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LyricsOnBar-UpdateCheck");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
