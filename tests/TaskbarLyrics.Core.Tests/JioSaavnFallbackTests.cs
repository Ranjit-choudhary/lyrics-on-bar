using System.Text.Json;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Services;
using Xunit;

namespace TaskbarLyrics.Core.Tests;

/// <summary>JioSaavn matching and timing, with made-up search results and lines (no real songs or lyrics).</summary>
public sealed class JioSaavnFallbackTests
{
    private static JsonElement Results(string json) => JsonDocument.Parse(json).RootElement;

    private const string Search = """
    { "results": [
        { "id": "noLyrics1", "title": "Monsoon Lights", "subtitle": "Tara",
          "more_info": { "has_lyrics": "false", "duration": "214", "artistMap": { "primary_artists": [ { "name": "Tara" } ] } } },
        { "id": "otherArtist", "title": "Monsoon Lights", "subtitle": "Someone Else",
          "more_info": { "has_lyrics": "true", "duration": "214", "artistMap": { "primary_artists": [ { "name": "Someone Else" } ] } } },
        { "id": "wrongLength", "title": "Monsoon Lights", "subtitle": "Tara",
          "more_info": { "has_lyrics": "true", "duration": "400", "artistMap": { "primary_artists": [ { "name": "Tara" } ] } } },
        { "id": "good", "title": "Monsoon Lights (From &quot;City in the Rain&quot;)", "subtitle": "Tara &amp; The Tides",
          "more_info": { "has_lyrics": "true", "duration": "216", "artistMap": { "primary_artists": [ { "name": "Tara" } ] } } }
    ] }
    """;

    [Fact]
    public void Pick_takes_the_result_with_lyrics_the_same_artist_and_length()
    {
        var (id, length) = JioSaavnFallback.Pick(Results(Search), "Monsoon Lights", "Tara & The Tides", TimeSpan.FromSeconds(214));
        Assert.Equal("good", id);
        Assert.Equal(TimeSpan.FromSeconds(216), length);
    }

    [Fact]
    public void Pick_rejects_a_different_song()
    {
        var (id, _) = JioSaavnFallback.Pick(Results(Search), "Desert Sun", "Tara", TimeSpan.FromSeconds(214));
        Assert.Null(id);
    }

    [Fact]
    public void Pick_ignores_length_when_the_player_reports_none()
    {
        var (id, _) = JioSaavnFallback.Pick(Results(Search), "Monsoon Lights", "Tara", TimeSpan.Zero);
        Assert.Equal("wrongLength", id); // first match with lyrics from a matching artist
    }

    [Fact]
    public void SplitLines_breaks_on_br_and_decodes_entities()
    {
        var lines = JioSaavnFallback.SplitLines("first line<br>second &amp; third<br><br>last");
        Assert.Equal(["first line", "second & third", "last"], lines);
    }

    [Fact]
    public void Spread_places_lines_in_order_inside_the_song()
    {
        var doc = JioSaavnFallback.Spread(["one", "a much longer line here", "three"], TimeSpan.FromSeconds(200));
        Assert.Equal(3, doc.Lines.Count);
        Assert.True(doc.Lines[0].Timestamp >= TimeSpan.FromSeconds(5));
        Assert.True(doc.Lines[0].Timestamp < doc.Lines[1].Timestamp && doc.Lines[1].Timestamp < doc.Lines[2].Timestamp);
        Assert.True(doc.Lines[2].Timestamp < TimeSpan.FromSeconds(200));
        // The long line gets more time than the short one before it.
        Assert.True(doc.Lines[2].Timestamp - doc.Lines[1].Timestamp > doc.Lines[1].Timestamp - doc.Lines[0].Timestamp);
    }

    [Fact]
    public async Task Chain_returns_the_first_hit_and_survives_a_failing_fallback()
    {
        var hit = (new LyricDocument([new LyricLine(TimeSpan.Zero, "x")]), "second");
        var chain = new LyricFallbackChain(new Throwing(), new Fixed(null), new Fixed(hit));
        var track = new TrackInfo("id", "Song", "Artist", "Album", "Spotify", TimeSpan.FromSeconds(100));
        var result = await chain.FindAsync(track, CancellationToken.None);
        Assert.Equal("second", result?.Source);
    }

    private sealed class Throwing : ILyricFallback
    {
        public Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("offline");
    }

    private sealed class Fixed((LyricDocument Document, string Source)? value) : ILyricFallback
    {
        public Task<(LyricDocument Document, string Source)?> FindAsync(TrackInfo track, CancellationToken cancellationToken) =>
            Task.FromResult(value);
    }
}
