using System.Diagnostics;
using TaskbarLyrics.Core.Abstractions;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Services;
using Xunit;
using Xunit.Abstractions;

namespace TaskbarLyrics.Core.Tests;

/// <summary>Times each real source for a track; run with TASKBARLYRICS_LIVE=1 (and optional LIVE_TITLE/LIVE_ARTIST).</summary>
public sealed class LiveSearchTimingTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Live_times_each_source()
    {
        if (Environment.GetEnvironmentVariable("TASKBARLYRICS_LIVE") != "1") return;
        var title = Environment.GetEnvironmentVariable("LIVE_TITLE") ?? "Tum Hi Ho";
        var artist = Environment.GetEnvironmentVariable("LIVE_ARTIST") ?? "Arijit Singh";
        var seconds = double.TryParse(Environment.GetEnvironmentVariable("LIVE_SECONDS"), out var s) ? s : 0;
        var track = new TrackInfo($"Spotify|{title}|{artist}", title, artist, string.Empty, "Spotify", TimeSpan.FromSeconds(seconds));
        var plan = LyricSearchPlanner.CreatePlan(TrackIdentity.FromTrackInfo(track));
        output.WriteLine("variants: " + string.Join(" | ", plan.Variants.Select(v => $"{v.Title} / {string.Join(",", v.Artists)}")));
        ILyricSource[] sources = [new LrcLibLyricSource(), new QqMusicLyricSource(), new NeteaseLyricSource(), new KugouLyricSource()];
        await Task.WhenAll(sources.Select(async source =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var found = await source.SearchAsync(plan, cts.Token);
                output.WriteLine($"{source.ProviderId.Value}: {found.Count} candidates in {sw.ElapsedMilliseconds} ms; top: {string.Join(" ; ", found.Take(3).Select(c => $"{c.Title} - {string.Join(",", c.Artists)}"))}");
            }
            catch (Exception ex)
            {
                output.WriteLine($"{source.ProviderId.Value}: {ex.GetType().Name} after {sw.ElapsedMilliseconds} ms");
            }
        }));
        using var fallback = new LrcLibTitleFallback();
        var hit = await fallback.FindAsync(track, CancellationToken.None);
        output.WriteLine(hit is { } h ? $"title fallback: {h.Source}, {h.Document.Lines.Count} lines, first '{h.Document.Lines[0].Text}'" : "title fallback: nothing");
    }
}

