using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarLyrics.Core.Services;

namespace LyricsOnBar;

public enum TaskbarAnchor { Left, Center, Right }

/// <summary>Legacy (v1.0) display choice; migrated into <see cref="Settings.DisplayLayouts"/>.</summary>
public enum DisplayChoice { Main, Other, Both, None }

public enum SecondLine { EnglishMeaning, Original, None }

/// <summary>Where the play/sync/copy/settings row sits in the hover panel.</summary>
public enum PanelControls { Top, Bottom }

/// <summary>Where the bar sits on one monitor's taskbar.</summary>
public sealed class DisplayLayout
{
    public string Id { get; set; } = string.Empty;
    public string LastKnownName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public TaskbarAnchor Anchor { get; set; } = TaskbarAnchor.Right;
    /// <summary>Horizontal nudge in DIPs (negative = left).</summary>
    public double Offset { get; set; }
    /// <summary>Maximum width in DIPs; the bar itself only grows as wide as the lyric needs.</summary>
    public double Width { get; set; } = 420;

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
    /// <summary>Show the smaller second line on the bar (off = single-line compact bar).</summary>
    public bool ShowSecondLineOnBar { get; set; } = true;
    /// <summary>Thin line under the lyric that fills as the line is sung.</summary>
    public bool LineProgressStrip { get; set; }
    /// <summary>Scroll over the bar to jump lines; middle-click to play/pause.</summary>
    public bool BarGestures { get; set; } = true;
    /// <summary>Next-song button to the right of the lyrics on the bar (off by default).</summary>
    public bool BarButtons { get; set; }
    /// <summary>Previous-song button, just left of the next-song button (off by default).</summary>
    public bool BarPrevButton { get; set; }

    /// <summary>Open the player panel when the pointer rests on the bar. Off = only a click on the bar opens it.</summary>
    public bool OpenPanelOnHover { get; set; } = true;
    public PanelControls PanelControls { get; set; } = PanelControls.Top;
    public bool ShowSyncControls { get; set; }
    /// <summary>Accent colour: violet, rose, amber, emerald, sky or album (see PlayerCard.AccentChoices).</summary>
    public string Accent { get; set; } = "violet";
    /// <summary>The hover panel is pinned as a floating player; its top-left corner in screen pixels.</summary>
    public bool FloatingPlayer { get; set; }
    public int? FloatingX { get; set; }
    public int? FloatingY { get; set; }

    public bool Romanize { get; set; } = true;
    /// <summary>Script codes (see <see cref="Scripts"/>) the user reads natively; kept in their own script.</summary>
    public List<string> ReadableScripts { get; set; } = [];
    public SecondLine SecondLine { get; set; } = SecondLine.None;
    /// <summary>When no source has the song, look it up by title alone (finds covers and re-uploads).</summary>
    public bool TitleMatchFallback { get; set; } = true;
    /// <summary>Very last resort: listen to the playing audio and write down the words on this PC (opt-in).</summary>
    public bool RecognizeVocals { get; set; }

    public bool StartWithWindows { get; set; }
    public bool HideWhenPaused { get; set; }
    public bool HideInFullscreen { get; set; } = true;
    public bool IncludeBrowsers { get; set; } = true;
    public bool HotkeyEnabled { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset LastUpdateCheck { get; set; }
    public bool CreatedDesktopShortcut { get; set; }
    /// <summary>The user's own Spotify developer Client ID, for the Like button (sign-in tokens are stored separately, encrypted).</summary>
    public string SpotifyClientId { get; set; } = string.Empty;
    /// <summary>Additional feature: the heart (Spotify Liked Songs) in the hover panel. Off = no heart at all.</summary>
    public bool LikeButton { get; set; }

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
        ScheduleSave();
        Changed?.Invoke(previous, next);
    }

    // Sliders fire many changes per second while dragged: write the file once things settle.
    private static readonly Timer SaveTimer = new(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    private static readonly object SaveLock = new();

    private static void ScheduleSave() => SaveTimer.Change(400, Timeout.Infinite);

    /// <summary>Writes pending changes now (also called on exit).</summary>
    public static void Flush()
    {
        lock (SaveLock) Save(Current);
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
