using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>Sample song used by the settings previews and the --snapshot renderer.</summary>
internal static class PreviewSamples
{
    public static readonly TrackInfo Track =
        new("Spotify|Tum Hi Ho|Arijit Singh", "Tum Hi Ho", "Arijit Singh", "Aashiqui 2", "Spotify", TimeSpan.FromSeconds(262));

    public static readonly PlayerModes Modes = new(true, global::Windows.Media.MediaPlaybackAutoRepeatMode.None);

    public static NowPlaying Playing => new(Track, true, TimeSpan.FromSeconds(83), DateTimeOffset.UtcNow, SampleCover.Value, "Spotify");

    /// <summary>An abstract, made-up cover (a sunset gradient with soft circles) so previews look like a real song.</summary>
    private static readonly Lazy<System.Windows.Media.Imaging.BitmapSource> SampleCover = new(() =>
    {
        const int size = 320;
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var sky = new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromRgb(0x2B, 0x1B, 0x5E), System.Windows.Media.Color.FromRgb(0xF0, 0x6A, 0x6A), 90);
            dc.DrawRectangle(sky, null, new System.Windows.Rect(0, 0, size, size));
            var sun = new System.Windows.Media.RadialGradientBrush(
                System.Windows.Media.Color.FromArgb(0xFF, 0xFF, 0xD1, 0x80), System.Windows.Media.Color.FromArgb(0x00, 0xFF, 0x9A, 0x60));
            dc.DrawEllipse(sun, null, new System.Windows.Point(size * 0.62, size * 0.58), 120, 120);
            dc.DrawEllipse(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xFF, 0xFF, 0xC4, 0x7A)), null,
                new System.Windows.Point(size * 0.62, size * 0.58), 46, 46);
            var hills = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x12, 0x3A));
            dc.DrawEllipse(hills, null, new System.Windows.Point(size * 0.2, size * 1.05), 220, 110);
            dc.DrawEllipse(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x17, 0x4A)), null,
                new System.Windows.Point(size * 0.95, size * 1.1), 200, 120);
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    });

    public static readonly LyricDocument Document = new(
    [
        new LyricLine(TimeSpan.FromSeconds(70), "hum tere bin ab reh nahin sakte"),
        new LyricLine(TimeSpan.FromSeconds(78), "tere bina kya wajood mera"),
        new LyricLine(TimeSpan.FromSeconds(86), "tujhse juda gar ho jaayenge"),
        new LyricLine(TimeSpan.FromSeconds(93), "to khud se hi ho jaayenge judaa"),
        new LyricLine(TimeSpan.FromSeconds(100), "kyunki tum hi ho")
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
