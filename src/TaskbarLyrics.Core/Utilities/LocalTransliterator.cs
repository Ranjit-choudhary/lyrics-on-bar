using System.Text;

namespace TaskbarLyrics.Core.Utilities;

/// <summary>
/// Offline, rule-based romanization for phonetic scripts: Indic (Devanagari, Gurmukhi, Gujarati, Bengali, Odia,
/// Tamil, Telugu, Kannada, Malayalam), Hangul, Cyrillic and Japanese kana. Output follows the casual spelling people
/// use when typing lyrics ("tum hi ho", "saranghae"), not academic transliteration.
/// Returns false when the text contains a script it cannot handle (kanji, hanzi, Arabic, Thai, ...).
/// </summary>
public static class LocalTransliterator
{
    public static bool TryTransliterate(string text, out string result)
    {
        result = text;
        if (string.IsNullOrEmpty(text)) return true;
        foreach (var c in text)
        {
            if (!IsSupported(c)) return false;
        }

        var sb = new StringBuilder(text.Length * 2);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (IsIndic(c))
            {
                var start = i;
                while (i < text.Length && (IsIndic(text[i]) || text[i] == '‌' || text[i] == '‍')) i++;
                sb.Append(Indic(text[start..i]));
            }
            else if (IsHangul(c))
            {
                var start = i;
                while (i < text.Length && IsHangul(text[i])) i++;
                sb.Append(Hangul(text[start..i]));
            }
            else if (IsKana(c))
            {
                var start = i;
                while (i < text.Length && IsKana(text[i])) i++;
                sb.Append(Kana(text[start..i]));
            }
            else if (c is >= 'Ѐ' and <= 'ӿ')
            {
                sb.Append(Cyrillic(c, i + 1 < text.Length ? text[i + 1] : '\0', i == 0 || !char.IsLetter(text[i - 1])));
                i++;
            }
            else
            {
                sb.Append(c switch { '।' or '॥' => '.', '、' => ',', '。' => '.', '「' or '」' or '『' or '』' => '"', '～' => '~', _ => c });
                i++;
            }
        }

        result = Tidy(sb.ToString());
        return true;
    }

    private static bool IsSupported(char c) =>
        c < 'ɐ' || // Latin, digits, punctuation
        char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c) && c < '⸀' ||
        IsIndic(c) || IsHangul(c) || IsKana(c) || c is >= 'Ѐ' and <= 'ӿ' ||
        c is '‌' or '‍' or '﻿' or '、' or '。' or '「' or '」' or '『' or '』' or '～' or '　';

    private static bool IsIndic(char c) => c is >= 'ऀ' and <= 'ൿ';
    private static bool IsHangul(char c) => c is >= '가' and <= '힣' or >= 'ㄱ' and <= 'ㆎ';
    private static bool IsKana(char c) => c is >= 'ぁ' and <= 'ヿ' and not '・';

    private static string Tidy(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == ' ' && sb.Length > 0 && sb[^1] == ' ') continue;
            sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    // ------------------------------------------------------------------ Indic
    // Unicode lays out every Indic block in the same (ISCII) order, so one table of offsets covers them all.

    private enum K { None, Vowel, Consonant, Matra, Virama, Nasal, Visarga, Nukta, Other }

    private static readonly Dictionary<int, (string Latin, K Kind)> IndicTable = BuildIndicTable();

    private static Dictionary<int, (string, K)> BuildIndicTable()
    {
        var t = new Dictionary<int, (string, K)>();
        void V(int o, string s) => t[o] = (s, K.Vowel);
        void C(int o, string s) => t[o] = (s, K.Consonant);
        void M(int o, string s) => t[o] = (s, K.Matra);
        t[0x01] = ("n", K.Nasal); t[0x02] = ("n", K.Nasal); t[0x03] = ("h", K.Visarga);
        V(0x04, "a"); V(0x05, "a"); V(0x06, "aa"); V(0x07, "i"); V(0x08, "ee"); V(0x09, "u"); V(0x0A, "oo");
        V(0x0B, "ri"); V(0x0C, "lri"); V(0x0D, "e"); V(0x0E, "e"); V(0x0F, "e"); V(0x10, "ai"); V(0x11, "o"); V(0x12, "o");
        V(0x13, "o"); V(0x14, "au");
        C(0x15, "k"); C(0x16, "kh"); C(0x17, "g"); C(0x18, "gh"); C(0x19, "n");
        C(0x1A, "ch"); C(0x1B, "chh"); C(0x1C, "j"); C(0x1D, "jh"); C(0x1E, "n");
        C(0x1F, "t"); C(0x20, "th"); C(0x21, "d"); C(0x22, "dh"); C(0x23, "n");
        C(0x24, "t"); C(0x25, "th"); C(0x26, "d"); C(0x27, "dh"); C(0x28, "n"); C(0x29, "n");
        C(0x2A, "p"); C(0x2B, "ph"); C(0x2C, "b"); C(0x2D, "bh"); C(0x2E, "m");
        C(0x2F, "y"); C(0x30, "r"); C(0x31, "r"); C(0x32, "l"); C(0x33, "l"); C(0x34, "zh"); C(0x35, "v");
        C(0x36, "sh"); C(0x37, "sh"); C(0x38, "s"); C(0x39, "h");
        t[0x3C] = ("", K.Nukta); t[0x3D] = ("", K.Other);
        M(0x3E, "aa"); M(0x3F, "i"); M(0x40, "ee"); M(0x41, "u"); M(0x42, "oo"); M(0x43, "ri"); M(0x44, "ri");
        M(0x45, "e"); M(0x46, "e"); M(0x47, "e"); M(0x48, "ai"); M(0x49, "o"); M(0x4A, "o"); M(0x4B, "o"); M(0x4C, "au");
        t[0x4D] = ("", K.Virama);
        t[0x50] = ("om", K.Vowel);
        C(0x58, "q"); C(0x59, "kh"); C(0x5A, "gh"); C(0x5B, "z"); C(0x5C, "d"); C(0x5D, "dh"); C(0x5E, "f"); C(0x5F, "y");
        V(0x60, "ri"); V(0x61, "lri"); M(0x62, "lri"); M(0x63, "lri");
        for (var d = 0; d < 10; d++) t[0x66 + d] = (((char)('0' + d)).ToString(), K.Other);
        // Gurmukhi extras (only meaningful in the 0x0A00 block): tippi/addak/bindi handled specially below.
        t[0x70] = ("n", K.Nasal); t[0x71] = ("", K.Other);
        t[0x64] = (".", K.Other); t[0x65] = (".", K.Other);
        return t;
    }

    private sealed class Syllable
    {
        public string Consonant = "";
        public string Vowel = "";
        public bool Inherent; // carries an implicit "a" that may be dropped
        public string Coda = "";
        public bool IsIndependentVowel;
    }

    private static string Indic(string word)
    {
        var block = word.Length > 0 ? (word[0] & 0xFF80) : 0x0900;
        // Hindi-belt scripts drop the inherent "a" (schwa) in speech; Dravidian/Bengali/Odia mostly keep it.
        var dropsSchwa = block is 0x0900 or 0x0A00 or 0x0A80;
        var words = new StringBuilder();
        var syllables = new List<Syllable>();
        var gemination = false;

        void Flush()
        {
            if (syllables.Count == 0) return;
            if (dropsSchwa) DeleteSchwa(syllables);
            var sb = new StringBuilder();
            for (var k = 0; k < syllables.Count; k++)
            {
                var s = syllables[k];
                var vowel = s.Inherent ? "a" : s.Vowel;
                var last = k == syllables.Count - 1;
                // Casual spelling: final long vowels are written short (mera, teri, tu), medial ones doubled.
                if (last && s.Coda.Length == 0)
                {
                    vowel = vowel switch { "aa" => "a", "ee" => "i", "oo" => "u", _ => vowel };
                }
                else if (last && s.Coda == "n")
                {
                    vowel = vowel switch { "ee" => "i", "aa" => "a", _ => vowel };
                }

                sb.Append(s.Consonant).Append(vowel).Append(s.Coda);
            }

            words.Append(sb);
            syllables.Clear();
        }

        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            if (c is '‌' or '‍') continue;
            var offset = c - block;
            if (!IndicTable.TryGetValue(offset, out var entry))
            {
                Flush();
                words.Append(c);
                continue;
            }

            var (latin, kind) = entry;
            // Nukta modifies the previous consonant: ज़→z, फ़→f, ड़→d, क़→q, ख़→kh, ग़→gh
            if (kind == K.Nukta)
            {
                if (syllables.Count > 0)
                {
                    var s = syllables[^1];
                    s.Consonant = s.Consonant switch { "j" => "z", "ph" => "f", "k" => "q", "dh" => "dh", _ => s.Consonant };
                }

                continue;
            }

            if (block == 0x0A00 && offset == 0x71)
            {
                gemination = true; // Gurmukhi addak doubles the next consonant
                continue;
            }

            switch (kind)
            {
                case K.Consonant:
                    var consonant = latin;
                    if (gemination)
                    {
                        consonant = consonant[..1] + consonant;
                        gemination = false;
                    }

                    syllables.Add(new Syllable { Consonant = consonant, Inherent = true });
                    break;
                case K.Vowel:
                    syllables.Add(new Syllable { Vowel = latin, IsIndependentVowel = true });
                    break;
                case K.Matra:
                    if (syllables.Count > 0 && syllables[^1].Inherent)
                    {
                        syllables[^1].Inherent = false;
                        syllables[^1].Vowel = latin;
                    }
                    else
                    {
                        syllables.Add(new Syllable { Vowel = latin, IsIndependentVowel = true });
                    }

                    break;
                case K.Virama:
                    if (syllables.Count > 0)
                    {
                        syllables[^1].Inherent = false;
                        syllables[^1].Vowel = "";
                    }

                    break;
                case K.Nasal:
                    if (syllables.Count > 0)
                    {
                        // Anusvara before p/b/m sounds like "m".
                        var next = i + 1 < word.Length ? word[i + 1] - block : -1;
                        syllables[^1].Coda = next is 0x2A or 0x2B or 0x2C or 0x2D or 0x2E ? "m" : "n";
                    }

                    break;
                case K.Visarga:
                    if (syllables.Count > 0) syllables[^1].Coda = "h";
                    break;
                default:
                    Flush();
                    words.Append(latin);
                    break;
            }
        }

        Flush();
        return words.ToString();
    }

    /// <summary>
    /// Hindi schwa deletion: drop the word-final inherent "a", and a medial one in a V–C(a)–CV context
    /// (धड़कन → dhadkan, समझना → samajhna, कमरा → kamra), scanning right to left.
    /// </summary>
    private static void DeleteSchwa(List<Syllable> syllables)
    {
        if (syllables.Count == 0) return;
        var lastIdx = syllables.Count - 1;
        if (syllables[lastIdx].Inherent && syllables[lastIdx].Coda.Length == 0 && syllables.Count > 1)
        {
            syllables[lastIdx].Inherent = false;
            syllables[lastIdx].Vowel = "";
        }

        for (var k = syllables.Count - 2; k >= 1; k--)
        {
            var s = syllables[k];
            if (!s.Inherent || s.Coda.Length > 0 || s.Consonant.Length == 0) continue;
            var prevHasVowel = syllables[k - 1].Inherent || syllables[k - 1].Vowel.Length > 0;
            var next = syllables[k + 1];
            var nextIsConsonantWithVowel = next.Consonant.Length > 0 && (next.Inherent || next.Vowel.Length > 0);
            if (prevHasVowel && nextIsConsonantWithVowel)
            {
                s.Inherent = false;
                s.Vowel = "";
                k--; // never delete two schwas in a row
            }
        }
    }

    // ----------------------------------------------------------------- Hangul (Revised Romanization, casual)

    private static readonly string[] Initials = ["g", "kk", "n", "d", "tt", "r", "m", "b", "pp", "s", "ss", "", "j", "jj", "ch", "k", "t", "p", "h"];
    private static readonly string[] Medials = ["a", "ae", "ya", "yae", "eo", "e", "yeo", "ye", "o", "wa", "wae", "oe", "yo", "u", "wo", "we", "wi", "yu", "eu", "ui", "i"];
    private static readonly string[] Finals = ["", "k", "k", "k", "n", "n", "n", "t", "l", "k", "m", "l", "l", "l", "p", "l", "m", "p", "p", "t", "t", "ng", "t", "t", "k", "t", "p", "t"];
    // Final consonant re-read as the next syllable's initial when followed by ㅇ (liaison): 있어 → isseo.
    private static readonly string[] FinalAsInitial = ["", "g", "kk", "ks", "n", "nj", "nh", "d", "r", "lg", "lm", "lb", "ls", "lt", "lp", "lh", "m", "b", "bs", "s", "ss", "ng", "j", "ch", "k", "t", "p", "h"];

    private static string Hangul(string text)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is < '가' or > '힣')
            {
                sb.Append(c);
                continue;
            }

            var index = c - 0xAC00;
            var initial = index / (21 * 28);
            var medial = index % (21 * 28) / 28;
            var final = index % 28;
            var nextInitialIsSilent = i + 1 < text.Length && text[i + 1] is >= '가' and <= '힣' &&
                                      (text[i + 1] - 0xAC00) / (21 * 28) == 11;
            var nextInitialIsR = i + 1 < text.Length && text[i + 1] is >= '가' and <= '힣' &&
                                 (text[i + 1] - 0xAC00) / (21 * 28) == 5;

            // ㄹ at the start of a syllable after a vowel sounds like "r", after ㄹ like "l".
            var init = Initials[initial];
            if (initial == 5 && sb.Length > 0 && sb[^1] == 'l') init = "l";
            sb.Append(init).Append(Medials[medial]);
            if (final == 0) continue;
            if (nextInitialIsSilent && final != 21)
            {
                sb.Append(FinalAsInitial[final] == "h" ? "" : FinalAsInitial[final]);
            }
            else
            {
                sb.Append(final == 8 && nextInitialIsR ? "l" : Finals[final]);
            }
        }

        return sb.ToString();
    }

    // ----------------------------------------------------------------- Cyrillic

    private static string Cyrillic(char c, char next, bool wordStart)
    {
        var lower = char.ToLowerInvariant(c);
        var latin = lower switch
        {
            'а' => "a", 'б' => "b", 'в' => "v", 'г' => "g", 'д' => "d", 'е' => wordStart ? "ye" : "e", 'ё' => "yo",
            'ж' => "zh", 'з' => "z", 'и' => "i", 'й' => "y", 'к' => "k", 'л' => "l", 'м' => "m", 'н' => "n",
            'о' => "o", 'п' => "p", 'р' => "r", 'с' => "s", 'т' => "t", 'у' => "u", 'ф' => "f", 'х' => "kh",
            'ц' => "ts", 'ч' => "ch", 'ш' => "sh", 'щ' => "shch", 'ъ' => "", 'ы' => "y", 'ь' => "", 'э' => "e",
            'ю' => "yu", 'я' => "ya", 'і' => "i", 'ї' => "yi", 'є' => "ye", 'ґ' => "g", 'ў' => "w", 'ђ' => "dj",
            'ј' => "j", 'љ' => "lj", 'њ' => "nj", 'ћ' => "c", 'џ' => "dz",
            _ => lower.ToString()
        };
        if (char.IsUpper(c) && latin.Length > 0)
        {
            latin = char.IsUpper(next) ? latin.ToUpperInvariant() : char.ToUpperInvariant(latin[0]) + latin[1..];
        }

        return latin;
    }

    // ----------------------------------------------------------------- Kana (Hepburn)

    private static readonly Dictionary<char, string> KanaTable = BuildKana();

    private static Dictionary<char, string> BuildKana()
    {
        const string hira = "ぁあぃいぅうぇえぉおかがきぎくぐけげこごさざしじすずせぜそぞただちぢっつづてでとどなにぬねのはばぱひびぴふぶぷへべぺほぼぽまみむめもゃやゅゆょよらりるれろゎわゐゑをんゔ";
        string[] roma =
        [
            "a", "a", "i", "i", "u", "u", "e", "e", "o", "o", "ka", "ga", "ki", "gi", "ku", "gu", "ke", "ge", "ko", "go",
            "sa", "za", "shi", "ji", "su", "zu", "se", "ze", "so", "zo", "ta", "da", "chi", "ji", "", "tsu", "zu", "te", "de", "to", "do",
            "na", "ni", "nu", "ne", "no", "ha", "ba", "pa", "hi", "bi", "pi", "fu", "bu", "pu", "he", "be", "pe", "ho", "bo", "po",
            "ma", "mi", "mu", "me", "mo", "ya", "ya", "yu", "yu", "yo", "yo", "ra", "ri", "ru", "re", "ro", "wa", "wa", "i", "e", "o", "n", "vu"
        ];
        var map = new Dictionary<char, string>();
        for (var i = 0; i < hira.Length && i < roma.Length; i++)
        {
            map[hira[i]] = roma[i];
            map[(char)(hira[i] + 0x60)] = roma[i]; // katakana is hiragana + 0x60
        }

        map['ー'] = "-";
        return map;
    }

    private static string Kana(string text)
    {
        var sb = new StringBuilder();
        var doubleNext = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is 'っ' or 'ッ')
            {
                doubleNext = true;
                continue;
            }

            if (c == 'ー')
            {
                if (sb.Length > 0) sb.Append(sb[^1]); // long vowel: repeat it
                continue;
            }

            if (!KanaTable.TryGetValue(c, out var r))
            {
                sb.Append(c);
                continue;
            }

            // Small ya/yu/yo merge with the previous i-syllable: きゃ → kya, しゃ → sha, ちゃ → cha.
            var nextChar = i + 1 < text.Length ? text[i + 1] : '\0';
            if (nextChar is 'ゃ' or 'ゅ' or 'ょ' or 'ャ' or 'ュ' or 'ョ' && r.EndsWith('i'))
            {
                var glide = KanaTable[nextChar];
                r = r is "shi" or "chi" or "ji" ? r[..^1] + glide[1..] : r[..^1] + glide;
                i++;
            }
            else if (nextChar is 'ぁ' or 'ぃ' or 'ぇ' or 'ぉ' or 'ァ' or 'ィ' or 'ェ' or 'ォ' && r.Length > 1)
            {
                r = r[..^1] + KanaTable[nextChar]; // ティ → ti, ファ → fa
                i++;
            }

            if (doubleNext && r.Length > 0)
            {
                sb.Append(r.StartsWith("ch", StringComparison.Ordinal) ? 't' : r[0]);
                doubleNext = false;
            }

            sb.Append(r);
        }

        return sb.ToString();
    }
}
