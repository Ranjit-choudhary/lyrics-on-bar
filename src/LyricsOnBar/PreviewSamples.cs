using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>Sample song used by the settings previews and the --snapshot renderer.</summary>
internal static class PreviewSamples
{
    public static readonly TrackInfo Track =
        new("Spotify|Tum Hi Ho|Arijit Singh", "Tum Hi Ho", "Arijit Singh", "Aashiqui 2", "Spotify", TimeSpan.FromSeconds(262));

    public static readonly PlayerModes Modes = new(true, global::Windows.Media.MediaPlaybackAutoRepeatMode.None);

    public static NowPlaying Playing => new(Track, true, TimeSpan.FromSeconds(83), DateTimeOffset.UtcNow, null, "Spotify");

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
