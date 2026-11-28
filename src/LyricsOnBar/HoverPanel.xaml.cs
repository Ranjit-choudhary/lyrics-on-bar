using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>Card shown above the bar on hover: track info, nearby lyric lines (click to jump), controls, sync.</summary>
public partial class HoverPanel : Window
{
    private static readonly Lazy<BitmapImage> FallbackCover = new(() =>
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Assets/LyricsOnBar.png"));
        image.Freeze();
        return image;
    });

    private IntPtr _hwnd;
    private int _shownIndex = int.MinValue;
    private LyricDocument? _shownDocument;
    private int _shownSecond = -1;
    private BitmapSource? _shownCover;
    private bool _coverSet;
    private bool _light;

    public HoverPanel()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
        };
        PrevButton.Click += (_, _) => Command?.Invoke("prev");
        PlayButton.Click += (_, _) => Command?.Invoke("playpause");
        NextButton.Click += (_, _) => Command?.Invoke("next");
        EarlierButton.Click += (_, _) => Command?.Invoke("earlier");
        LaterButton.Click += (_, _) => Command?.Invoke("later");
        OffsetText.MouseLeftButtonUp += (_, _) => Command?.Invoke("resetoffset");
        CopyButton.Click += (_, _) => Command?.Invoke("copy");
        SettingsButton.Click += (_, _) => Command?.Invoke("settings");
        ApplyTheme();
    }

    public event Action<string>? Command;

    public bool IsMouseInside => IsVisible && IsMouseOver;

    public void ApplyTheme()
    {
        _light = IsAppsLight();
        Card.Background = new SolidColorBrush(_light ? Color.FromArgb(0xF8, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xF6, 0x1C, 0x1C, 0x22));
        Card.BorderBrush = new SolidColorBrush(_light ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        Foreground = new SolidColorBrush(_light ? Color.FromRgb(0x18, 0x18, 0x1C) : Color.FromRgb(0xF4, 0xF4, 0xF6));
        Resources["HoverFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        Resources["PressFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
        Resources["SubtleFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x0A, 0, 0, 0) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
        Resources["AccentFill"] = AccentGradient();
        ProgressTrack.Background = new SolidColorBrush(_light ? Color.FromArgb(0x20, 0, 0, 0) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        ProgressFill.Background = AccentGradient();
        _shownIndex = int.MinValue;
    }

    /// <summary>Opens the panel next to <paramref name="anchor"/>'s bar (above a bottom taskbar, below a top one).</summary>
    public void ShowAbove(WidgetWindow anchor)
    {
        if (anchor.Bar is not { } bar || anchor.Handle == IntPtr.Zero) return;
        if (!IsVisible) Show();
        Native.GetWindowRect(anchor.Handle, out var widget);
        Native.GetWindowRect(_hwnd, out var self);
        var width = self.Width;
        var height = self.Height;
        var x = Math.Clamp(widget.Left + (widget.Width - width) / 2, bar.MonitorRect.Left, bar.MonitorRect.Right - width);
        var y = bar.TaskbarRect.Top - height;
        if (bar.TaskbarRect.Top <= bar.MonitorRect.Top) y = bar.TaskbarRect.Bottom; // top taskbar
        Native.PlaceTopmost(_hwnd, x, y, width, height);
    }

    public void Update(NowPlaying? playing, LyricDocument? document, int currentIndex, string? lyricSource, int offsetMs, bool searching)
    {
        if (playing is null) return;
        var track = playing.Track;
        if (TitleText.Text != track.Title) TitleText.Text = track.Title;
        if (ArtistText.Text != track.Artist) ArtistText.Text = track.Artist;
        var source = playing.AppName == "Browser" ? "Browser" : playing.AppName;
        var lyricsFrom = searching ? "searching lyrics…" : lyricSource is null ? "no synced lyrics found" : $"lyrics from {lyricSource}";
        SourceText.Text = $"{source}  ·  {lyricsFrom}";
        if (!_coverSet || !ReferenceEquals(playing.Cover, _shownCover))
        {
            _coverSet = true;
            _shownCover = playing.Cover;
            Cover.ImageSource = playing.Cover ?? FallbackCover.Value;
        }

        PlayButton.Content = playing.IsPlaying ? "" : "";
        OffsetText.Text = offsetMs == 0 ? "0.00 s" : $"{offsetMs / 1000.0:+0.00;-0.00} s";
        CopyButton.IsEnabled = document is { Lines.Count: > 0 };

        var position = playing.CurrentPosition;
        var second = (int)position.TotalSeconds;
        if (second != _shownSecond)
        {
            _shownSecond = second;
            ElapsedText.Text = Format(position);
            DurationText.Text = Format(track.Duration);
            var fraction = track.Duration > TimeSpan.Zero ? Math.Clamp(position / track.Duration, 0, 1) : 0;
            ProgressFill.Width = Math.Max(0, ProgressTrack.ActualWidth * fraction);
        }

        if (!ReferenceEquals(document, _shownDocument) || currentIndex != _shownIndex)
        {
            _shownDocument = document;
            _shownIndex = currentIndex;
            RenderLines(document, currentIndex, searching);
        }
    }

    private void RenderLines(LyricDocument? document, int currentIndex, bool searching)
    {
        LinesPanel.Children.Clear();
        if (document is null || document.Lines.Count == 0)
        {
            LinesPanel.Children.Add(Line(searching ? "Looking for synced lyrics…" : "No synced lyrics found for this song.", 0.6, 13, false, null, null));
            return;
        }

        var start = Math.Max(0, currentIndex - 1);
        var end = Math.Min(document.Lines.Count - 1, Math.Max(currentIndex, 0) + 3);
        for (var i = start; i <= end; i++)
        {
            var line = document.Lines[i];
            var isCurrent = i == currentIndex;
            var text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text;
            LinesPanel.Children.Add(Line(text, isCurrent ? 1 : 0.5, isCurrent ? 15.5 : 13, isCurrent, line.Translation, line.Timestamp));
        }
    }

    private UIElement Line(string text, double opacity, double size, bool current, string? second, TimeSpan? timestamp)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = current ? AccentGradient() : Foreground
        });
        if (!string.IsNullOrWhiteSpace(second))
        {
            stack.Children.Add(new TextBlock { Text = second, FontSize = 11.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        }

        var row = new Border
        {
            Child = stack,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(-8, 0, -8, 0),
            CornerRadius = new CornerRadius(8),
            Opacity = opacity,
            Background = Brushes.Transparent
        };
        if (timestamp is { } at)
        {
            // Click a line to jump the song there.
            row.Cursor = Cursors.Hand;
            row.ToolTip = $"Jump to {Format(at)}";
            row.MouseEnter += (_, _) => row.Background = (Brush)Resources["SubtleFill"];
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => Command?.Invoke($"seek:{(long)at.TotalMilliseconds}");
        }

        return row;
    }

    private static string Format(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private Brush AccentGradient()
    {
        var accent = SystemParameters.WindowGlassColor;
        var lum = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
        // Very dark or grey accents fall back to the app's violet → pink.
        var saturation = Math.Max(accent.R, Math.Max(accent.G, accent.B)) - Math.Min(accent.R, Math.Min(accent.G, accent.B));
        if (lum < 0.25 || saturation < 40)
        {
            return new LinearGradientBrush(Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0xF4, 0x3F, 0x8C), 0);
        }

        if (!_light && lum < 0.45)
        {
            accent = Color.FromRgb((byte)Math.Min(255, accent.R + 70), (byte)Math.Min(255, accent.G + 70), (byte)Math.Min(255, accent.B + 70));
        }

        return new SolidColorBrush(accent);
    }

    public static bool IsAppsLight()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
    }
}
