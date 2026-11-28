using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TaskbarLyrics.Core.Models;
using TaskbarLyrics.Core.Utilities;

namespace TaskbarLyrics.Core.Services;

/// <summary>What the small second lyric line shows.</summary>
public enum SecondLineMode
{
    /// <summary>English meaning of each line (only when the line is not already English).</summary>
    EnglishMeaning = 0,
    /// <summary>The original-script line, shown under its romanization.</summary>
    Original = 1,
    /// <summary>Whatever translation the lyric provider supplied (often Chinese).</summary>
    ProviderTranslation = 2,
    /// <summary>No second line.</summary>
    None = 3
}

public sealed record ReadabilityOptions(
    bool Romanize = true,
    bool RomanizeDevanagari = true,
    SecondLineMode SecondLine = SecondLineMode.None,
    IReadOnlyCollection<string>? KeepScripts = null)
{
    public static ReadabilityOptions Default { get; } = new();

    /// <summary>True when lines detected as <paramref name="language"/> should stay in their own script.</summary>
    public bool Keeps(string language) =>
        KeepScripts is { Count: > 0 } keep && keep.Contains(language, StringComparer.OrdinalIgnoreCase);

    public bool Equals(ReadabilityOptions? other) =>
        other is not null &&
        Romanize == other.Romanize &&
        RomanizeDevanagari == other.RomanizeDevanagari &&
        SecondLine == other.SecondLine &&
        (KeepScripts ?? []).OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual((other.KeepScripts ?? []).OrderBy(x => x, StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(Romanize, RomanizeDevanagari, SecondLine, KeepScripts?.Count ?? 0);
}

public interface ILyricDocumentEnricher
{
    /// <summary>Returns an enriched copy of <paramref name="document"/>, or null when nothing changes.</summary>
    Task<LyricDocument?> EnrichAsync(LyricDocument document, CancellationToken cancellationToken);
}

/// <summary>
/// Makes lyrics readable for someone who reads English (and optionally Hindi): lines in other scripts are
/// romanized (Japanese → romaji, Korean → romaja, Chinese → pinyin, Russian → Latin, …) and an English
/// meaning can be shown underneath. Uses Google's free translate endpoint (no key) with a disk cache.
/// </summary>
public sealed class EnglishReadabilityEnricher : ILyricDocumentEnricher, IDisposable
{
    private const string Endpoint = "https://translate.googleapis.com/translate_a/single";
    private const string BatchSeparator = "\n•\n";
    private const int MaxBatchChars = 3500;
    private const int MaxCacheEntries = 40_000;

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly Func<ReadabilityOptions> _options;
    private readonly string? _cachePath;
    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _requestGate = new(2, 2);
    private static DateTimeOffset _blockedUntil;
    private int _cacheDirty;
    private Timer? _saveTimer;

    public EnglishReadabilityEnricher(Func<ReadabilityOptions> options, string? cachePath = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _cachePath = cachePath;
        LoadCache();
    }

    public static string DefaultCachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TaskbarLyrics",
        "readability-cache.json");

    public async Task<LyricDocument?> EnrichAsync(LyricDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        var options = _options();
        if (document.Lines.Count == 0 || document.IsPureMusic)
        {
            return null;
        }

        var texts = document.Lines
            .Select(line => line.Text?.Trim() ?? string.Empty)
            .Where(text => text.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var hasKana = texts.Any(ScriptDetector.ContainsKana);

        // Plan per unique line: source language for the request, whether it needs romanization.
        var plans = texts.ToDictionary(
            text => text,
            text =>
            {
                var language = ScriptDetector.DetectLanguage(text, hasKana);
                var needsRoman = options.Romanize && language is not null && !options.Keeps(language) &&
                                 (options.RomanizeDevanagari || !ScriptDetector.IsDevanagariLanguage(language));
                return (Language: language ?? "auto", NeedsRoman: needsRoman);
            },
            StringComparer.Ordinal);

        // Phonetic scripts (Hindi & other Indic, Korean, Russian, kana) are romanized offline: instant, no rate limits.
        var localRoman = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (text, plan) in plans)
        {
            if (plan.NeedsRoman && LocalTransliterator.TryTransliterate(text, out var local) && local.Length > 0)
            {
                localRoman[text] = local;
            }
        }

        var wantMeaning = options.SecondLine == SecondLineMode.EnglishMeaning;
        var anyRoman = plans.Values.Any(plan => plan.NeedsRoman);
        var replaceProviderTranslation = options.SecondLine != SecondLineMode.ProviderTranslation &&
                                         document.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Translation));
        if (!anyRoman && !wantMeaning && !replaceProviderTranslation)
        {
            return null;
        }

        var romanized = new Dictionary<string, string>(StringComparer.Ordinal);
        var meanings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (anyRoman || wantMeaning)
        {
            foreach (var group in plans.GroupBy(pair => pair.Value.Language, StringComparer.Ordinal))
            {
                var groupTexts = group
                    .Where(pair => (pair.Value.NeedsRoman && !localRoman.ContainsKey(pair.Key)) || wantMeaning)
                    .Select(pair => pair.Key)
                    .ToArray();
                if (groupTexts.Length == 0)
                {
                    continue;
                }

                var groupNeedsRoman = group.Any(pair => pair.Value.NeedsRoman && !localRoman.ContainsKey(pair.Key));
                try
                {
                    await ResolveGroupAsync(
                        group.Key, groupTexts, groupNeedsRoman, wantMeaning, romanized, meanings, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Log.Warn($"Readability lookup failed for language '{group.Key}': {exception.Message}");
                }
            }

            ScheduleCacheSave();
        }

        foreach (var (text, local) in localRoman)
        {
            romanized[text] = local;
        }

        var changed = false;
        var lines = new List<LyricLine>(document.Lines.Count);
        foreach (var line in document.Lines)
        {
            var original = line.Text?.Trim() ?? string.Empty;
            var plan = plans.TryGetValue(original, out var found) ? found : (Language: "auto", NeedsRoman: false);
            var roman = plan.NeedsRoman && romanized.TryGetValue(original, out var r) && !string.IsNullOrWhiteSpace(r)
                ? CleanRomanization(r)
                : null;

            var text = roman ?? line.Text ?? string.Empty;
            string? second = options.SecondLine switch
            {
                SecondLineMode.EnglishMeaning => meanings.TryGetValue(original, out var meaning) &&
                                                 IsUsefulMeaning(meaning, original, roman)
                    ? meaning
                    : null,
                SecondLineMode.Original => roman is not null ? original : null,
                SecondLineMode.ProviderTranslation => line.Translation,
                _ => null
            };

            var updated = line with
            {
                Text = text,
                Translation = second,
                // Word-level timings belong to the original script and no longer line up with romanized text.
                Syllables = roman is not null ? null : line.Syllables
            };
            changed |= !Equals(updated.Text, line.Text) || !Equals(updated.Translation, line.Translation) ||
                       !ReferenceEquals(updated.Syllables, line.Syllables);
            lines.Add(updated);
        }

        return changed ? new LyricDocument(lines, 0, document.IsPureMusic) : null;
    }

    private async Task ResolveGroupAsync(
        string language,
        IReadOnlyList<string> texts,
        bool needsRoman,
        bool wantMeaning,
        Dictionary<string, string> romanized,
        Dictionary<string, string> meanings,
        CancellationToken cancellationToken)
    {
        var pending = new List<string>();
        foreach (var text in texts)
        {
            var romanHit = !needsRoman || _cache.ContainsKey(Key("rm", language, text));
            var meaningHit = !wantMeaning || _cache.ContainsKey(Key("tr", language, text));
            if (!romanHit || !meaningHit)
            {
                pending.Add(text);
            }
        }

        foreach (var chunk in Chunk(pending))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await RequestAsync(language, string.Join(BatchSeparator, chunk), needsRoman, wantMeaning, cancellationToken);
            if (!needsRoman && response.Detected == "en")
            {
                // Already English: remember that so the second line stays empty and we never ask again.
                foreach (var text in chunk) Remember(Key("tr", language, text), text);
                continue;
            }

            var romanParts = SplitBatch(response.Romanization);
            var meaningParts = SplitBatch(response.Translation);
            var romanOk = !needsRoman || romanParts.Length == chunk.Count;
            var meaningOk = !wantMeaning || meaningParts.Length == chunk.Count;
            if (romanOk && meaningOk)
            {
                for (var i = 0; i < chunk.Count; i++)
                {
                    if (needsRoman) Remember(Key("rm", language, chunk[i]), romanParts[i]);
                    if (wantMeaning) Remember(Key("tr", language, chunk[i]), meaningParts[i]);
                }

                continue;
            }

            // The service merged or split lines; fall back to one request per line.
            await Task.WhenAll(chunk.Select(async text =>
            {
                var single = await RequestAsync(language, text, needsRoman, wantMeaning, cancellationToken);
                if (needsRoman && !string.IsNullOrWhiteSpace(single.Romanization))
                    Remember(Key("rm", language, text), single.Romanization.Trim());
                if (wantMeaning && !string.IsNullOrWhiteSpace(single.Translation))
                    Remember(Key("tr", language, text), single.Translation.Trim());
            }));
        }

        foreach (var text in texts)
        {
            if (needsRoman && _cache.TryGetValue(Key("rm", language, text), out var roman)) romanized[text] = roman;
            if (wantMeaning && _cache.TryGetValue(Key("tr", language, text), out var meaning)) meanings[text] = meaning;
        }
    }

    /// <summary>Group keys like "auto:arabic" share a script but let the service detect the language (Urdu vs Arabic, …).</summary>
    private static string ToRequestLanguage(string language) =>
        language.StartsWith("auto", StringComparison.Ordinal) ? "auto" : language;

    private async Task<(string Romanization, string Translation, string Detected)> RequestAsync(
        string language,
        string text,
        bool romanization,
        bool translation,
        CancellationToken cancellationToken)
    {
        var url = new StringBuilder(Endpoint)
            .Append("?client=gtx&sl=").Append(Uri.EscapeDataString(ToRequestLanguage(language)))
            .Append("&tl=en&hl=en");
        if (translation) url.Append("&dt=t");
        if (romanization) url.Append("&dt=rm");

        if (DateTimeOffset.UtcNow < _blockedUntil)
        {
            throw new HttpRequestException("Translation service is rate-limiting; backing off.");
        }

        await _requestGate.WaitAsync(cancellationToken);
        try
        {
            using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", text)]);
            using var response = await Http.PostAsync(url.ToString(), content, cancellationToken);
            if ((int)response.StatusCode == 429)
            {
                // Too many requests: pause all lookups for a while instead of hammering the service.
                _blockedUntil = DateTimeOffset.UtcNow.AddMinutes(5);
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return ParseResponse(json.RootElement);
        }
        finally
        {
            _requestGate.Release();
        }
    }

    internal static (string Romanization, string Translation, string Detected) ParseResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 ||
            root[0].ValueKind != JsonValueKind.Array)
        {
            return (string.Empty, string.Empty, string.Empty);
        }

        var detected = root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String
            ? root[2].GetString() ?? string.Empty
            : string.Empty;

        var translation = new StringBuilder();
        var romanization = string.Empty;
        foreach (var segment in root[0].EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Array || segment.GetArrayLength() == 0) continue;
            if (segment[0].ValueKind == JsonValueKind.String)
            {
                translation.Append(segment[0].GetString());
            }
            else if (segment.GetArrayLength() > 3 && segment[3].ValueKind == JsonValueKind.String)
            {
                romanization = segment[3].GetString() ?? string.Empty;
            }
        }

        return (romanization, translation.ToString(), detected);
    }

    private static string[] SplitBatch(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split('•').Select(part => part.Trim()).ToArray();

    private static IEnumerable<List<string>> Chunk(IReadOnlyList<string> texts)
    {
        var current = new List<string>();
        var length = 0;
        foreach (var text in texts)
        {
            if (current.Count > 0 && length + text.Length + BatchSeparator.Length > MaxBatchChars)
            {
                yield return current;
                current = [];
                length = 0;
            }

            current.Add(text);
            length += text.Length + BatchSeparator.Length;
        }

        if (current.Count > 0) yield return current;
    }

    private static string CleanRomanization(string value)
    {
        var trimmed = value.Trim();
        // Google capitalizes the first letter of every request; lyric lines read better that way too,
        // but strip stray spaces before punctuation.
        return trimmed.Replace(" ,", ",").Replace(" .", ".").Replace(" ?", "?").Replace(" !", "!");
    }

    private static bool IsUsefulMeaning(string meaning, string original, string? roman)
    {
        var m = Normalize(meaning);
        return m.Length > 0 && m != Normalize(original) && (roman is null || m != Normalize(roman));
    }

    private static string Normalize(string text) =>
        new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string Key(string kind, string language, string text) => $"{kind}|{language}|{text}";

    private void Remember(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (_cache.Count >= MaxCacheEntries) _cache.Clear();
        _cache[key] = value;
        Interlocked.Exchange(ref _cacheDirty, 1);
    }

    private void LoadCache()
    {
        if (_cachePath is null || !File.Exists(_cachePath)) return;
        try
        {
            var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_cachePath));
            foreach (var (key, value) in entries ?? [])
            {
                _cache[key] = value;
            }
        }
        catch (Exception exception)
        {
            Log.Warn($"Readability cache could not be loaded: {exception.Message}");
        }
    }

    private void ScheduleCacheSave()
    {
        if (_cachePath is null || Volatile.Read(ref _cacheDirty) == 0) return;
        _saveTimer ??= new Timer(_ => SaveCache(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
    }

    private void SaveCache()
    {
        if (_cachePath is null || Interlocked.Exchange(ref _cacheDirty, 0) == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            var temp = _cachePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Dictionary<string, string>(_cache)));
            File.Move(temp, _cachePath, overwrite: true);
        }
        catch (Exception exception)
        {
            Log.Warn($"Readability cache could not be saved: {exception.Message}");
        }
    }

    public void Dispose()
    {
        _saveTimer?.Dispose();
        SaveCache();
        _requestGate.Dispose();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) TaskbarLyrics");
        return client;
    }
}

/// <summary>Unicode-script based language guess for romanization requests.</summary>
public static class ScriptDetector
{
    public static bool ContainsKana(string text) =>
        text.Any(c => c is >= '぀' and <= 'ヿ' or >= 'ㇰ' and <= 'ㇿ');

    public static bool IsDevanagariLanguage(string language) => language is "hi" or "mr" or "ne";

    /// <summary>
    /// Returns the Google language code for the dominant non-Latin script in <paramref name="text"/>,
    /// or null when the line is Latin/numeric only (already readable).
    /// </summary>
    public static string? DetectLanguage(string text, bool documentHasKana)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rune in text.EnumerateRunes())
        {
            var language = Classify(rune.Value, documentHasKana);
            if (language is null) continue;
            counts[language] = counts.TryGetValue(language, out var n) ? n + 1 : 1;
        }

        if (counts.Count == 0) return null;
        // Japanese lines mix kanji + kana; both map to "ja" when the song has kana anywhere.
        return counts.OrderByDescending(pair => pair.Value).First().Key;
    }

    private static string? Classify(int c, bool documentHasKana) => c switch
    {
        >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9F => "ja",
        >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0x20000 and <= 0x2A6DF =>
            documentHasKana ? "ja" : "zh-CN",
        >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F => "ko",
        >= 0x0900 and <= 0x097F => "hi",
        >= 0x0980 and <= 0x09FF => "bn",
        >= 0x0A00 and <= 0x0A7F => "pa",
        >= 0x0A80 and <= 0x0AFF => "gu",
        >= 0x0B00 and <= 0x0B7F => "or",
        >= 0x0B80 and <= 0x0BFF => "ta",
        >= 0x0C00 and <= 0x0C7F => "te",
        >= 0x0C80 and <= 0x0CFF => "kn",
        >= 0x0D00 and <= 0x0D7F => "ml",
        >= 0x0D80 and <= 0x0DFF => "si",
        >= 0x0E00 and <= 0x0E7F => "th",
        >= 0x0E80 and <= 0x0EFF => "lo",
        >= 0x1780 and <= 0x17FF => "km",
        >= 0x1000 and <= 0x109F => "my",
        >= 0x0600 and <= 0x06FF or >= 0x0750 and <= 0x077F or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF =>
            "auto:arabic",
        >= 0x0590 and <= 0x05FF => "iw",
        >= 0x0400 and <= 0x04FF => "auto:cyrillic",
        >= 0x0370 and <= 0x03FF => "el",
        >= 0x10A0 and <= 0x10FF => "ka",
        >= 0x0530 and <= 0x058F => "hy",
        >= 0x1200 and <= 0x137F => "am",
        _ => null
    };
}
