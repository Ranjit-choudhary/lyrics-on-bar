using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarLyrics.Core.Services;

namespace LyricsOnBar;

public enum TaskbarAnchor { Left, Center, Right }

/// <summary>Legacy (v1.0) display choice; migrated into <see cref="Settings.DisplayLayouts"/>.</summary>
public enum DisplayChoice { Main, Other, Both, None }

public enum SecondLine { EnglishMeaning, Original, None }

/// <summary>Where the bar sits on one monitor's taskbar.</summary>
public sealed class DisplayLayout
{
    public string Id { get; set; } = string.Empty;
    public string LastKnownName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public TaskbarAnchor Anchor { get; set; } = TaskbarAnchor.Right;
    /// <summary>Horizontal nudge in DIPs (negative = left).</summary>
    public double Offset { get; set; }
    public double Width { get; set; } = 380;

    public DisplayLayout Clone() => (DisplayLayout)MemberwiseClone();
}

/// <summary>A script the user can read, so it is shown as-is instead of written in English letters.</summary>
public sealed record ReadableScript(string Code, string Name, string Sample);

public sealed class Settings
{
    public static readonly ReadableScript[] Scripts =
    [
        new("hi", "Hindi / Marathi / Nepali", "हिन्दी"),
        new("pa", "Punjabi (Gurmukhi)", "ਪੰਜਾਬੀ"),
        new("bn", "Bengali / Assamese", "বাংলা"),
        new("gu", "Gujarati", "ગુજરાતી"),
        new("ta", "Tamil", "தமிழ்"),
        new("te", "Telugu", "తెలుగు"),
        new("kn", "Kannada", "ಕನ್ನಡ"),
        new("ml", "Malayalam", "മലയാളം"),
        new("auto:arabic", "Urdu / Arabic / Persian", "اردو"),
        new("auto:cyrillic", "Russian / Ukrainian", "Русский"),
        new("ko", "Korean", "한국어"),
        new("ja", "Japanese", "日本語"),
        new("zh-CN", "Chinese", "中文")
    ];

    public List<DisplayLayout> DisplayLayouts { get; set; } = [];

    // v1.0 single-layout fields: read once to seed DisplayLayouts for newly detected displays.
    public TaskbarAnchor Anchor { get; set; } = TaskbarAnchor.Right;
    public double Offset { get; set; }
    public double Width { get; set; } = 380;
    public DisplayChoice Displays { get; set; } = DisplayChoice.Main;

    public string FontFamily { get; set; } = "Segoe UI Variable Text";
    public double FontSize { get; set; } = 13;
    public bool BoldLyrics { get; set; } = true;
    public bool ShowAlbumArt { get; set; } = true;
    public bool AnimateLines { get; set; } = true;
    public bool DimWhenPaused { get; set; } = true;

    public bool Romanize { get; set; } = true;
    /// <summary>Script codes (see <see cref="Scripts"/>) the user reads natively; kept in their own script.</summary>
    public List<string> ReadableScripts { get; set; } = [];
    public SecondLine SecondLine { get; set; } = SecondLine.None;

    public bool StartWithWindows { get; set; }
    public bool HideWhenPaused { get; set; }
    public bool HideInFullscreen { get; set; } = true;
    public bool IncludeBrowsers { get; set; } = true;
    public bool HotkeyEnabled { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset LastUpdateCheck { get; set; }
    public bool CreatedDesktopShortcut { get; set; }

    /// <summary>Legacy v1.0 flag: false meant "keep Hindi in Devanagari".</summary>
    public bool? RomanizeHindi { get; set; }

    [JsonIgnore]
    public ReadabilityOptions Readability => new(
        Romanize,
        RomanizeDevanagari: true,
        SecondLine switch
        {
            SecondLine.EnglishMeaning => SecondLineMode.EnglishMeaning,
            SecondLine.Original => SecondLineMode.Original,
            _ => SecondLineMode.None
        },
        KeepScripts: ReadableScripts.ToArray());

    public DisplayLayout? LayoutFor(string displayId) =>
        DisplayLayouts.FirstOrDefault(l => string.Equals(l.Id, displayId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds a layout entry for any display seen for the first time.</summary>
    public bool EnsureLayouts(IReadOnlyList<DisplayInfo> displays)
    {
        var changed = false;
        foreach (var display in displays)
        {
            var existing = LayoutFor(display.Id);
            if (existing is not null)
            {
                var name = display.Label(displays.ToList().IndexOf(display) + 1);
                if (existing.LastKnownName != name)
                {
                    existing.LastKnownName = name;
                    changed = true;
                }

                continue;
            }

            var enabled = Displays switch
            {
                DisplayChoice.Both => true,
                DisplayChoice.None => false,
                DisplayChoice.Other => !display.IsPrimary,
                _ => display.IsPrimary
            };
            DisplayLayouts.Add(new DisplayLayout
            {
                Id = display.Id,
                LastKnownName = display.Label(displays.ToList().IndexOf(display) + 1),
                Enabled = enabled,
                Anchor = Anchor,
                Offset = Offset,
                Width = Width
            });
            changed = true;
        }

        return changed;
    }

    public Settings Clone()
    {
        var copy = (Settings)MemberwiseClone();
        copy.DisplayLayouts = DisplayLayouts.Select(l => l.Clone()).ToList();
        copy.ReadableScripts = [.. ReadableScripts];
        return copy;
    }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LyricsOnBar");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Current { get; private set; } = Load();

    /// <summary>Raised on the UI thread after any setting changes (old, new).</summary>
    public static event Action<Settings, Settings>? Changed;

    public static void Update(Action<Settings> change)
    {
        var previous = Current.Clone();
        var next = Current.Clone();
        change(next);
        Current = next;
        Save(next);
        Changed?.Invoke(previous, next);
    }

    private static Settings Load()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path))
            {
                // Carry settings over from the app's earlier name.
                var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LyricBar", "settings.json");
                if (File.Exists(legacy)) path = legacy;
            }

            if (File.Exists(path))
            {
                var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new Settings();
                if (settings.RomanizeHindi == false && !settings.ReadableScripts.Contains("hi")) settings.ReadableScripts.Add("hi");
                settings.RomanizeHindi = null;
                return settings;
            }
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }

        return new Settings();
    }

    private static void Save(Settings settings)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch
        {
            // Settings are best-effort; the app keeps running with in-memory values.
        }
    }
}
