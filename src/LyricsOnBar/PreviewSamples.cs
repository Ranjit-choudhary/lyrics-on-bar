using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>Sample song used by the settings previews and the --snapshot renderer.</summary>
internal static class PreviewSamples
{
    public static readonly TrackInfo Track =
        new("Spotify|Monsoon Lights|Tara & The Tides", "Monsoon Lights", "Tara & The Tides", "City in the Rain", "Spotify", TimeSpan.FromSeconds(214));

    public static readonly PlayerModes Modes = new(true, global::Windows.Media.MediaPlaybackAutoRepeatMode.None);

    public static NowPlaying Playing => new(Track, true, TimeSpan.FromSeconds(83), DateTimeOffset.UtcNow, SampleCover.Value, "Spotify");

    /// <summary>Original artwork made for this app (a rainy city at night), so previews look like a real song.</summary>
    private static readonly Lazy<System.Windows.Media.Imaging.BitmapSource> SampleCover = new(() =>
    {
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Assets/SampleCover.jpg");
        image.DecodePixelWidth = 320;
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    });

    public static System.Windows.Media.Imaging.BitmapSource Cover => SampleCover.Value;

    public static readonly LyricDocument Document = new(
    [
        // Made-up lines for previews; not from any real song.
        new LyricLine(TimeSpan.FromSeconds(70), "shehar ki galiyon mein baarish"),
        new LyricLine(TimeSpan.FromSeconds(78), "baarish mein chalte hain hum"),
        new LyricLine(TimeSpan.FromSeconds(86), "roshni bikhri hai har taraf"),
        new LyricLine(TimeSpan.FromSeconds(93), "dil ki baatein keh do aaj"),
        new LyricLine(TimeSpan.FromSeconds(100), "yeh raat bhi kuch kehti hai")
    ]);

    /// <summary>A card showing the sample song with <paramref name="controls"/> layout and the user's other settings.</summary>
    public static PlayerCard Card(PanelControls controls, Settings settings)
    {
        var card = new PlayerCard { IsHitTestVisible = false, Focusable = false };
        Apply(card, controls, settings);
        card.Update(Playing, Document, 1, "LRCLIB", 250, searching: false, Modes);
        return card;
    }

    public static void Apply(PlayerCard card, PanelControls controls, Settings settings)
    {
        var copy = settings.Clone();
        copy.PanelControls = controls;
        card.ApplyLayout(copy);
    }
}
