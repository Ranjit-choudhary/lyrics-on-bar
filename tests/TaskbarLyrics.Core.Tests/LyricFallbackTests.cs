using System.Text.Json;
using TaskbarLyrics.Core.Abstractions;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Services;
using Xunit;

namespace TaskbarLyrics.Core.Tests;

public sealed class LyricFallbackTests
{
    [Theory]
    [InlineData("AA23 Theme (Cover Stuck in the middle)", "AA23 Theme")]
    [InlineData("Kesariya - Lofi Flip", "Kesariya")]
    [InlineData("Tum Hi Ho [Official Video] feat. Someone", "Tum Hi Ho")]
    public void CleanTitle_keeps_only_the_song_name(string raw, string expected) =>
        Assert.Equal(expected, LrcLibTitleFallback.CleanTitle(raw));

    [Fact]
    public void Pick_accepts_original_of_a_cover_and_rejects_unrelated_titles()
    {
        var json = JsonDocument.Parse("""
        [
          {"trackName":"Different Song","albumName":"X","duration":200,"syncedLyrics":"[00:01.00]nope"},
          {"trackName":"23 Theme (From \"Aa23\")","albumName":"23 Theme","duration":47,"syncedLyrics":"[00:02.50]ay ay\n[00:04.00]step aside"},
          {"trackName":"AA23 Theme","albumName":"","duration":47,"instrumental":true,"syncedLyrics":null}
        ]
        """);
        var pick = LrcLibTitleFallback.Pick(json.RootElement, new HashSet<string> { "aa23", "theme" }, TimeSpan.FromSeconds(60));
        Assert.NotNull(pick);
        Assert.StartsWith("23 Theme", pick!.Value.Name);

        var none = LrcLibTitleFallback.Pick(json.RootElement, new HashSet<string> { "totally", "other" }, TimeSpan.Zero);
        Assert.Null(none);
    }

    [Fact]
    public void ParseLrc_reads_repeated_tags_in_order()
    {
        var doc = LrcLibTitleFallback.ParseLrc("[00:05.00][00:01.50]hello\n[00:03.00]world\nnot a line");
        Assert.Equal(["hello", "world", "hello"], doc.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromSeconds(1.5), doc.Lines[0].Timestamp);
    }

    [Fact]
    public async Task Resilient_source_skips_after_repeated_failures_and_reports_empty()
    {
        var flaky = new FlakySource();
        var source = new ResilientLyricSource(flaky, TimeSpan.FromMilliseconds(200), failuresBeforeSkip: 2, skipFor: TimeSpan.FromMinutes(1));
        var plan = LyricSearchPlanner.CreatePlan(TrackIdentity.FromTrackInfo(new TrackInfo("id", "Song", "Artist", "", "Spotify", TimeSpan.FromSeconds(100))));

        Assert.Empty(await source.SearchAsync(plan));
        Assert.Empty(await source.SearchAsync(plan));
        Assert.True(source.IsSkipping);
        Assert.Empty(await source.SearchAsync(plan));
        Assert.Equal(2, flaky.Calls); // third call skipped without touching the network
    }

    private sealed class FlakySource : ILyricSource
    {
        public int Calls;
        public LyricProviderId ProviderId => KnownLyricProviders.Netease;

        public async Task<IReadOnlyList<SourceTrackCandidate>> SearchAsync(LyricSearchPlan plan, CancellationToken cancellationToken = default)
        {
            Calls++;
            await Task.Delay(Timeout.Infinite, cancellationToken); // hangs until the wrapper's timeout
            return [];
        }

        public Task<RawLyricPayload?> FetchAsync(SourceTrackCandidate candidate, CancellationToken cancellationToken = default) =>
            Task.FromResult<RawLyricPayload?>(null);
    }
}
