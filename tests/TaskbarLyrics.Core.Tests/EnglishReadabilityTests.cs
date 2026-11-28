using System.Text.Json;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Services;
using TaskbarLyrics.Core.Utilities;
using Xunit;

namespace TaskbarLyrics.Core.Tests;

public sealed class BrowserTitleCleanerTests
{
    [Theory]
    [InlineData("Coldplay - Yellow (Official Video)", "ColdplayVEVO", "Yellow", "Coldplay")]
    [InlineData("The Weeknd - Blinding Lights (Official Audio)", "The Weeknd", "Blinding Lights", "The Weeknd")]
    [InlineData("Yellow", "Coldplay - Topic", "Yellow", "Coldplay")]
    [InlineData("Tum Hi Ho | Aashiqui 2 | Arijit Singh | Mithoon", "T-Series", "Tum Hi Ho", "Arijit Singh")]
    [InlineData("Kesariya - Brahmastra | Ranbir | Alia | Pritam | Arijit Singh", "Sony Music India", "Kesariya", "")]
    [InlineData("YOASOBI「アイドル」 Official Music Video", "Ayase / YOASOBI", "アイドル", "YOASOBI")]
    [InlineData("Shape of You - Ed Sheeran", "Ed Sheeran", "Shape of You", "Ed Sheeran")]
    [InlineData("Despacito ft. Daddy Yankee [Lyrics]", "Luis Fonsi", "Despacito", "Luis Fonsi")]
    [InlineData("Starboy - YouTube", "The Weeknd", "Starboy", "The Weeknd")]
    public void Clean_extracts_title_and_artist(string rawTitle, string rawArtist, string title, string artist)
    {
        var result = BrowserTitleCleaner.Clean(rawTitle, rawArtist);

        Assert.Equal(title, result.Title);
        if (artist.Length > 0)
        {
            Assert.Equal(artist, result.Artist);
        }
    }

    [Fact]
    public void Clean_never_returns_empty_title()
    {
        Assert.Equal("(Official Video)", BrowserTitleCleaner.Clean("(Official Video)", "x").Title);
    }
}

public sealed class ScriptDetectorTests
{
    [Theory]
    [InlineData("Look at the stars", false, null)]
    [InlineData("無敵の笑顔で荒らすメディア", true, "ja")]
    [InlineData("世界", true, "ja")]
    [InlineData("我爱你", false, "zh-CN")]
    [InlineData("사랑해요", false, "ko")]
    [InlineData("तुम ही हो", false, "hi")]
    [InlineData("ਤੇਰੇ ਬਿਨਾ", false, "pa")]
    [InlineData("Мы будем жить", false, "auto:cyrillic")]
    [InlineData("دل دیاں گلاں", false, "auto:arabic")]
    [InlineData("Baby 사랑해 forever", false, "ko")]
    public void DetectLanguage_maps_scripts(string text, bool documentHasKana, string? expected)
    {
        Assert.Equal(expected, ScriptDetector.DetectLanguage(text, documentHasKana));
    }
}

public sealed class EnglishReadabilityEnricherTests
{
    [Fact]
    public void ParseResponse_reads_translation_romanization_and_language()
    {
        using var json = JsonDocument.Parse(
            """[[["I love you\n•\nHow are you","我爱你\n•\n你好吗",null,null,3],[null,null,null,"Wǒ ài nǐ\n•\nnǐ hǎo ma"]],null,"zh-CN"]""");

        var (romanization, translation, detected) = EnglishReadabilityEnricher.ParseResponse(json.RootElement);

        Assert.Equal("Wǒ ài nǐ\n•\nnǐ hǎo ma", romanization);
        Assert.Equal("I love you\n•\nHow are you", translation);
        Assert.Equal("zh-CN", detected);
    }

    [Fact]
    public async Task English_lyrics_without_second_line_are_left_untouched_offline()
    {
        using var enricher = new EnglishReadabilityEnricher(
            () => new ReadabilityOptions(Romanize: true, SecondLine: SecondLineMode.None));
        var document = new LyricDocument(
        [
            new LyricLine(TimeSpan.Zero, "Look at the stars"),
            new LyricLine(TimeSpan.FromSeconds(3), "Look how they shine for you")
        ]);

        Assert.Null(await enricher.EnrichAsync(document, CancellationToken.None));
    }

    [Fact]
    public async Task Provider_chinese_translation_is_dropped_when_second_line_is_none()
    {
        using var enricher = new EnglishReadabilityEnricher(
            () => new ReadabilityOptions(Romanize: false, SecondLine: SecondLineMode.None));
        var document = new LyricDocument([new LyricLine(TimeSpan.Zero, "Hello", "你好")]);

        var enriched = await enricher.EnrichAsync(document, CancellationToken.None);

        Assert.NotNull(enriched);
        Assert.Null(enriched!.Lines[0].Translation);
    }

    /// <summary>Hits the real free endpoint; run with TASKBARLYRICS_LIVE=1.</summary>
    [Fact]
    public async Task Live_romanizes_japanese_korean_and_keeps_hindi()
    {
        if (Environment.GetEnvironmentVariable("TASKBARLYRICS_LIVE") != "1")
        {
            return;
        }

        using var enricher = new EnglishReadabilityEnricher(() => ReadabilityOptions.Default);
        var document = new LyricDocument(
        [
            new LyricLine(TimeSpan.FromSeconds(1), "無敵の笑顔で荒らすメディア"),
            new LyricLine(TimeSpan.FromSeconds(2), "知りたいその秘密ミステリアス"),
            new LyricLine(TimeSpan.FromSeconds(3), "사랑해요"),
            new LyricLine(TimeSpan.FromSeconds(4), "तुम ही हो"),
            new LyricLine(TimeSpan.FromSeconds(5), "Look at the stars")
        ]);

        var enriched = await enricher.EnrichAsync(document, CancellationToken.None);

        Assert.NotNull(enriched);
        var lines = enriched!.Lines;
        foreach (var line in lines)
        {
            Console.WriteLine($"{line.Text}  ||  {line.Translation}");
        }

        Assert.StartsWith("Muteki no egao", lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("himitsu", lines[1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(lines[2].Text, c => c is >= '가' and <= '힯');
        Assert.Equal("तुम ही हो", lines[3].Text);
        Assert.False(string.IsNullOrWhiteSpace(lines[0].Translation));
        Assert.Null(lines[4].Translation);
    }
}

public sealed class LocalTransliteratorTests
{
    [Theory]
    [InlineData("तुम ही हो", "tum hi ho")]
    [InlineData("मैं तेरा", "main tera")]
    [InlineData("नहीं", "nahin")]
    [InlineData("हूँ", "hoon")]
    [InlineData("ज़िन्दगी", "zindagi")]
    [InlineData("धड़कन", "dhadkan")]
    [InlineData("प्यार", "pyaar")]
    [InlineData("दिल", "dil")]
    [InlineData("लटक मटक", "latak matak")]
    [InlineData("ਤੇਰੇ ਬਿਨਾ", "tere bina")]
    [InlineData("வணக்கம்", "vanakkam")]
    [InlineData("사랑해요", "saranghaeyo")]
    [InlineData("있어", "isseo")]
    [InlineData("Мы будем жить", "My budem zhit")]
    [InlineData("ありがとう", "arigatou")]
    [InlineData("Baby 사랑해 forever", "Baby saranghae forever")]
    public void Romanizes_phonetic_scripts_offline(string input, string expected)
    {
        Assert.True(LocalTransliterator.TryTransliterate(input, out var result));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("無敵の笑顔")]
    [InlineData("我爱你")]
    [InlineData("دل دیاں گلاں")]
    public void Leaves_dictionary_scripts_to_the_online_service(string input)
    {
        Assert.False(LocalTransliterator.TryTransliterate(input, out _));
    }
}

public sealed class ReadableScriptsTests
{
    [Fact]
    public async Task Scripts_the_user_reads_are_kept_while_others_are_romanized()
    {
        using var enricher = new EnglishReadabilityEnricher(
            () => new ReadabilityOptions(Romanize: true, SecondLine: SecondLineMode.None, KeepScripts: ["hi"]));
        var document = new LyricDocument(
        [
            new LyricLine(TimeSpan.Zero, "तुम ही हो"),
            new LyricLine(TimeSpan.FromSeconds(2), "사랑해요")
        ]);

        var enriched = await enricher.EnrichAsync(document, CancellationToken.None);

        Assert.NotNull(enriched);
        Assert.Equal("तुम ही हो", enriched!.Lines[0].Text);
        Assert.Equal("saranghaeyo", enriched.Lines[1].Text);
    }

    [Fact]
    public void Options_compare_by_value_so_unrelated_changes_do_not_rerun_romanization()
    {
        var a = new ReadabilityOptions(KeepScripts: ["hi", "pa"]);
        var b = new ReadabilityOptions(KeepScripts: ["pa", "hi"]);
        Assert.Equal(a, b);
        Assert.NotEqual(a, new ReadabilityOptions(KeepScripts: ["hi"]));
    }
}
