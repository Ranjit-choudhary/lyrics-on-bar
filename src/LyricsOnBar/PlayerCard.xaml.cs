using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>
/// The player card: one row of controls (transport, sync, copy, settings), progress, track info and nearby lines.
/// Hosted by the hover panel and, scaled down, by the settings preview.
/// </summary>
public partial class PlayerCard : UserControl
{
    private static readonly Lazy<BitmapImage> FallbackCover = new(() =>
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Assets/LyricsOnBar.png");
        image.DecodePixelWidth = 96;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    });

    private int _shownIndex = int.MinValue;
    private LyricDocument? _shownDocument;
    private int _shownSecond = -1;
    private BitmapSource? _shownCover;
    private bool _coverSet;
    private bool _light;
    private Brush _accent = Brushes.MediumPurple;

    public PlayerCard()
    {
        InitializeComponent();
        PrevButton.Click += (_, _) => Command?.Invoke("prev");
        PlayButton.Click += (_, _) => Command?.Invoke("playpause");
        NextButton.Click += (_, _) => Command?.Invoke("next");
        EarlierButton.Click += (_, _) => Command?.Invoke("earlier");
        LaterButton.Click += (_, _) => Command?.Invoke("later");
        OffsetText.MouseLeftButtonUp += (_, _) => Command?.Invoke("resetoffset");
        CopyButton.Click += (_, _) => Command?.Invoke("copy");
        SettingsButton.Click += (_, _) => Command?.Invoke("settings");
        ApplyTheme();
        ApplyLayout(SettingsStore.Current);
    }

    public event Action<string>? Command;

    /// <summary>Card without its background, for the drop-shadow shape behind it.</summary>
    public CornerRadius CornerRadius => Card.CornerRadius;

    public void ApplyTheme()
    {
        _light = IsAppsLight();
        Card.Background = new SolidColorBrush(_light ? Color.FromArgb(0xFA, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xF8, 0x1F, 0x1F, 0x25));
        Card.BorderBrush = new SolidColorBrush(_light ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        Foreground = new SolidColorBrush(_light ? Color.FromRgb(0x18, 0x18, 0x1C) : Color.FromRgb(0xF4, 0xF4, 0xF6));
        Resources["HoverFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        Resources["PressFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
        Resources["SubtleFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x0C, 0, 0, 0) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
        _accent = Accent(_light);
        Resources["AccentFill"] = _accent;
        ProgressBack.Background = new SolidColorBrush(_light ? Color.FromArgb(0x20, 0, 0, 0) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        ProgressFill.Background = _accent;
        _shownIndex = int.MinValue;
        if (_shownDocument is not null) RenderLines(_shownDocument, _lastIndex, false);
    }

    /// <summary>Controls on top or at the bottom, sync buttons shown or hidden.</summary>
    public void ApplyLayout(Settings s)
    {
        var top = s.PanelControls == PanelControls.Top;
        DockPanel.SetDock(ControlsBlock, top ? Dock.Top : Dock.Bottom);
        InfoBlock.Margin = top ? new Thickness(0, 12, 0, 0) : new Thickness(0, 0, 0, 10);
        // At the bottom, progress sits above the buttons; on top, below them.
        ControlsBlock.Children.Remove(ProgressRow);
        ControlsBlock.Children.Insert(top ? 1 : 0, ProgressRow);
        ProgressRow.Margin = top ? new Thickness(0, 8, 0, 0) : new Thickness(0, 2, 0, 8);
        SyncGroup.Visibility = s.ShowSyncControls ? Visibility.Visible : Visibility.Collapsed;
        Card.Width = s.ShowSyncControls ? 344 : 300;
    }

    private int _lastIndex = -1;

    public void Update(NowPlaying? playing, LyricDocument? document, int currentIndex, string? lyricSource, int offsetMs, bool searching)
    {
        if (playing is null) return;
        var track = playing.Track;
        if (TitleText.Text != track.Title) TitleText.Text = track.Title;
        if (ArtistText.Text != track.Artist) ArtistText.Text = track.Artist;
        var lyricsFrom = searching ? "searching lyrics…" : lyricSource is null ? "no synced lyrics found" : $"lyrics from {lyricSource}";
        var source = $"{playing.AppName}  ·  {lyricsFrom}";
        if (SourceText.Text != source) SourceText.Text = source;
        if (!_coverSet || !ReferenceEquals(playing.Cover, _shownCover))
        {
            _coverSet = true;
            _shownCover = playing.Cover;
            Cover.ImageSource = playing.Cover ?? FallbackCover.Value;
        }

        var glyph = playing.IsPlaying ? "" : "";
        if (!Equals(PlayButton.Content, glyph)) PlayButton.Content = glyph;
        var offset = offsetMs == 0 ? "0.00 s" : $"{offsetMs / 1000.0:+0.00;-0.00} s";
        if (OffsetText.Text != offset) OffsetText.Text = offset;
        CopyButton.IsEnabled = document is { Lines.Count: > 0 };

        var position = playing.CurrentPosition;
        var second = (int)position.TotalSeconds;
        if (second != _shownSecond)
        {
            _shownSecond = second;
            ElapsedText.Text = Format(position);
            DurationText.Text = Format(track.Duration);
            var fraction = track.Duration > TimeSpan.Zero ? Math.Clamp(position / track.Duration, 0, 1) : 0;
            // Star columns: correct even before the first layout pass.
            var cols = ProgressTrack.ColumnDefinitions;
            cols[0].Width = new GridLength(fraction, GridUnitType.Star);
            cols[1].Width = new GridLength(1 - fraction, GridUnitType.Star);
        }

        if (!ReferenceEquals(document, _shownDocument) || currentIndex != _shownIndex)
        {
            _shownDocument = document;
            _shownIndex = currentIndex;
            _lastIndex = currentIndex;
            RenderLines(document, currentIndex, searching);
        }
    }

    private void RenderLines(LyricDocument? document, int currentIndex, bool searching)
    {
        LinesPanel.Children.Clear();
        if (document is null || document.Lines.Count == 0)
        {
            LinesPanel.Children.Add(Line(searching ? "Looking for synced lyrics…" : "No synced lyrics found for this song.", 0.6, 12.5, false, null, null));
            return;
        }

        var start = Math.Max(0, currentIndex - 1);
        var end = Math.Min(document.Lines.Count - 1, Math.Max(currentIndex, 0) + 2);
        for (var i = start; i <= end; i++)
        {
            var line = document.Lines[i];
            var isCurrent = i == currentIndex;
            var text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text;
            LinesPanel.Children.Add(Line(text, isCurrent ? 1 : 0.5, isCurrent ? 14.5 : 12.5, isCurrent, line.Translation, line.Timestamp));
        }
    }

    private Border Line(string text, double opacity, double size, bool current, string? second, TimeSpan? timestamp)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = current ? _accent : Foreground
        });
        if (!string.IsNullOrWhiteSpace(second))
        {
            stack.Children.Add(new TextBlock { Text = second, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        }

        var row = new Border
        {
            Child = stack,
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(-8, 0, -8, 0),
            CornerRadius = new CornerRadius(6),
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

    /// <summary>The system accent, or the app's violet → pink when the accent is too dark or grey to read.</summary>
    public static Brush Accent(bool light)
    {
        var accent = SystemParameters.WindowGlassColor;
        var lum = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
        var saturation = Math.Max(accent.R, Math.Max(accent.G, accent.B)) - Math.Min(accent.R, Math.Min(accent.G, accent.B));
        Brush brush;
        if (lum < 0.25 || saturation < 40)
        {
            brush = new LinearGradientBrush(Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0xF4, 0x3F, 0x8C), 0);
        }
        else
        {
            if (!light && lum < 0.45)
            {
                accent = Color.FromRgb((byte)Math.Min(255, accent.R + 70), (byte)Math.Min(255, accent.G + 70), (byte)Math.Min(255, accent.B + 70));
            }

            brush = new SolidColorBrush(accent);
        }

        brush.Freeze();
        return brush;
    }

    public static bool IsAppsLight()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
    }
}
