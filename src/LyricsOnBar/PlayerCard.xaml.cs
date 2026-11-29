using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>What the heart button shows.</summary>
public enum LikeState { Hidden, NeedsAccount, Checking, Liked, NotLiked, Unavailable }

/// <summary>
/// The player card: one row of controls (transport, sync, settings), progress, track info and nearby lines.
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
        SettingsButton.Click += (_, _) => Command?.Invoke("settings");
        // Show the new state at once; the player confirms it on a later update.
        ShuffleButton.Click += (_, _) =>
        {
            if (_modes?.Shuffle is { } on) ApplyModes(_modes with { Shuffle = !on }, hold: true);
            Command?.Invoke("shuffle");
        };
        LikeButton.Click += (_, _) =>
        {
            switch (_like)
            {
                case LikeState.NeedsAccount: Command?.Invoke("spotify-connect"); break;
                case LikeState.Liked or LikeState.NotLiked:
                    SetLike(_like == LikeState.Liked ? LikeState.NotLiked : LikeState.Liked, hold: true);
                    Command?.Invoke("like");
                    break;
            }
        };
        RepeatButton.Click += (_, _) =>
        {
            if (_modes?.Repeat is { } mode) ApplyModes(_modes with { Repeat = MediaWatcher.NextRepeat(mode) }, hold: true);
            Command?.Invoke("repeat");
        };
        PinButton.Click += (_, _) => Command?.Invoke("pin");
        // Round the blurred backdrop to the card's corners.
        BackdropHost.SizeChanged += (_, e) =>
            BackdropHost.Clip = new RectangleGeometry(new Rect(e.NewSize), Card.CornerRadius.TopLeft - 1, Card.CornerRadius.TopLeft - 1);
        WireSeekBar();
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
        var hairline = new SolidColorBrush(_light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        LinesDivider.Background = hairline;
        CoverFrame.BorderBrush = hairline;
        SeekTipBox.Background = new SolidColorBrush(_light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x2C, 0x2C, 0x33));
        SeekTipBox.BorderBrush = Card.BorderBrush;
        SeekTipText.Foreground = Foreground;
        // Shade over the blurred cover: keeps text readable whatever the artwork.
        BackdropShade.Background = new SolidColorBrush(_light ? Color.FromArgb(0xC8, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xA8, 0x1A, 0x1A, 0x20));
        Backdrop.Opacity = _light ? 0.55 : 0.9;
        PaintTint();
        _shownIndex = int.MinValue;
        if (_shownDocument is not null) RenderLines(_shownDocument, _lastIndex, false);
    }

    /// <summary>Controls on top or at the bottom, sync buttons shown or hidden.</summary>
    public void ApplyLayout(Settings s)
    {
        // The song is always on top. "Top" puts the player right under it, "bottom" puts it after the lyrics.
        var top = s.PanelControls == PanelControls.Top;
        Layout.Children.Remove(ControlsBlock);
        Layout.Children.Insert(top ? 1 : Layout.Children.Count, ControlsBlock);
        ControlsBlock.Margin = top ? new Thickness(0, 14, 0, 0) : new Thickness(0, 12, 0, 0);
        LinesDivider.Margin = top ? new Thickness(0, 14, 0, 8) : new Thickness(0, 12, 0, 8);
        SyncGroup.Visibility = s.ShowSyncControls ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Floating ----------
    /// <summary>Pin glyph: "keep open" on the hover panel, "close" on the floating player.</summary>
    public void SetPinned(bool pinned)
    {
        PinButton.Content = pinned ? "" : ""; // unpin / pin
        var tip = pinned ? "Close the floating player" : "Keep open as a floating player";
        PinButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(PinButton, tip);
        Cursor = pinned ? Cursors.SizeAll : null;
    }

    /// <summary>True when <paramref name="source"/> is a button, the seek bar or a lyric line (not a place to drag from).</summary>
    public bool IsInteractive(DependencyObject? source)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, this); d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase || ReferenceEquals(d, SeekArea)) return true;
            if (d is FrameworkElement { Cursor: var c } && c == Cursors.Hand) return true;
        }

        return false;
    }

    // ---------- Like ----------
    private LikeState _like = LikeState.Hidden;
    private DateTime _holdLikeUntil;

    private void SetLike(LikeState like, bool hold = false)
    {
        if (hold) _holdLikeUntil = DateTime.UtcNow.AddMilliseconds(1500);
        else if (DateTime.UtcNow < _holdLikeUntil) return;
        if (like == _like && !hold) return;
        _like = like;

        LikeButton.Visibility = like == LikeState.Hidden ? Visibility.Collapsed : Visibility.Visible;
        LikeButton.Content = like == LikeState.Liked ? "" : ""; // filled / outline heart
        LikeButton.Tag = like == LikeState.Liked ? "liked" : null;
        LikeButton.IsEnabled = like is LikeState.Liked or LikeState.NotLiked or LikeState.NeedsAccount;
        LikeButton.Opacity = like == LikeState.NeedsAccount ? 0.55 : 1;
        LikeButton.ToolTip = like switch
        {
            LikeState.Liked => "In your Liked Songs · click to remove",
            LikeState.NotLiked => "Add to Liked Songs",
            LikeState.NeedsAccount => "Connect your Spotify account in Settings to like songs",
            LikeState.Checking => "Checking Liked Songs…",
            _ => "Couldn't reach Spotify for this song"
        };
        System.Windows.Automation.AutomationProperties.SetName(LikeButton, like == LikeState.Liked ? "Remove from Liked Songs" : "Add to Liked Songs");
    }

    // ---------- Shuffle / repeat ----------
    private PlayerModes? _modes;
    private DateTime _holdModesUntil;

    /// <summary>Lights shuffle / repeat when on, and dims them when the player doesn't let other apps change them.</summary>
    private void ApplyModes(PlayerModes? modes, bool hold = false)
    {
        if (hold) _holdModesUntil = DateTime.UtcNow.AddMilliseconds(1500);
        else if (DateTime.UtcNow < _holdModesUntil) return;
        if (Equals(modes, _modes) && !hold) return;
        _modes = modes;

        ShuffleButton.IsEnabled = modes?.Shuffle is not null;
        ShuffleButton.Tag = modes?.Shuffle == true ? "on" : null;
        ShuffleButton.ToolTip = modes?.Shuffle switch
        {
            true => "Shuffle: on",
            false => "Shuffle: off",
            _ => "This player doesn't let other apps change shuffle"
        };

        var mode = modes?.Repeat;
        RepeatButton.IsEnabled = mode is not null;
        RepeatButton.Tag = mode is null or global::Windows.Media.MediaPlaybackAutoRepeatMode.None ? null : "on";
        RepeatButton.Content = mode == global::Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "" : ""; // repeat one / all
        RepeatButton.ToolTip = mode switch
        {
            global::Windows.Media.MediaPlaybackAutoRepeatMode.List => "Repeat: all",
            global::Windows.Media.MediaPlaybackAutoRepeatMode.Track => "Repeat: this song",
            global::Windows.Media.MediaPlaybackAutoRepeatMode.None => "Repeat: off",
            _ => "This player doesn't let other apps change repeat"
        };
    }

    private int _lastIndex = -1;

    // ---------- Album tint ----------
    private Color? _tintColor;

    private void ApplyTint(BitmapSource cover)
    {
        _tintColor = DominantColor(cover);
        PaintTint();
    }

    private void PaintTint()
    {
        if (_tintColor is not { } c)
        {
            Tint.Background = null;
            return;
        }

        var top = Color.FromArgb(_light ? (byte)0x40 : (byte)0x70, c.R, c.G, c.B);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(top, 0),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.85)
            }
        };
        brush.Freeze();
        Tint.Background = brush;
    }

    /// <summary>
    /// The cover's most vivid typical colour: averaged over an 8×8 thumbnail, weighting saturated pixels so a
    /// colourful subject wins over a grey background. A few dozen pixels, so it costs nothing.
    /// </summary>
    internal static Color? DominantColor(BitmapSource source)
    {
        try
        {
            var small = new TransformedBitmap(source, new ScaleTransform(8.0 / source.PixelWidth, 8.0 / source.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);
            double r = 0, g = 0, b = 0, total = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                int pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
                var max = Math.Max(pr, Math.Max(pg, pb));
                var min = Math.Min(pr, Math.Min(pg, pb));
                var weight = 0.15 + (max - min) / 255.0 * (max / 255.0) * 3; // vivid and not too dark
                r += pr * weight; g += pg * weight; b += pb * weight; total += weight;
            }

            if (total <= 0) return null;
            // Lift very dark results so the wash is visible on a dark card.
            var (cr, cg, cb) = (r / total, g / total, b / total);
            var peak = Math.Max(cr, Math.Max(cg, cb));
            if (peak < 140 && peak > 0)
            {
                var k = 140 / peak;
                (cr, cg, cb) = (cr * k, cg * k, cb * k);
            }

            return Color.FromRgb((byte)Math.Min(255, cr), (byte)Math.Min(255, cg), (byte)Math.Min(255, cb));
        }
        catch
        {
            return null;
        }
    }

    // ---------- Seek bar ----------
    private TimeSpan _duration;
    private bool _dragging;
    private double _fraction = -1;
    private DateTime _holdSeekUntil;

    private void WireSeekBar()
    {
        SeekArea.MouseEnter += (_, _) => SetSeekHot(true);
        SeekArea.MouseLeave += (_, _) => { if (!_dragging) { SetSeekHot(false); SeekTip.IsOpen = false; } };
        SeekArea.MouseLeftButtonDown += (_, e) =>
        {
            if (_duration <= TimeSpan.Zero) return;
            _dragging = true;
            SeekArea.CaptureMouse();
            Preview(FractionAt(e));
            e.Handled = true;
        };
        SeekArea.MouseMove += (_, e) =>
        {
            if (_dragging) Preview(FractionAt(e));
            if (_duration > TimeSpan.Zero) ShowTip(FractionAt(e));
        };
        SeekArea.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            Commit(FractionAt(e));
            SeekArea.ReleaseMouseCapture();
        };
        // Capture lost mid-drag (panel closed, window switch): still seek to where it was dragged.
        SeekArea.LostMouseCapture += (_, _) => { if (_dragging) Commit(_fraction); };
        SeekArea.SizeChanged += (_, _) => PlaceKnob();
        // The label is its own little window: close it with the panel.
        IsVisibleChanged += (_, _) => { if (!IsVisible) { SeekTip.IsOpen = false; SetSeekHot(false); } };
    }

    /// <summary>Shows the time for <paramref name="fraction"/> in a small label centred over that point of the bar.</summary>
    private void ShowTip(double fraction)
    {
        SeekTipText.Text = Format(_duration * fraction);
        SeekTipBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SeekTip.HorizontalOffset = fraction * SeekArea.ActualWidth - SeekTipBox.DesiredSize.Width / 2;
        if (!SeekTip.IsOpen) SeekTip.IsOpen = true;
    }

    private double FractionAt(MouseEventArgs e) =>
        SeekArea.ActualWidth > 0 ? Math.Clamp(e.GetPosition(SeekArea).X / SeekArea.ActualWidth, 0, 1) : 0;

    private void Preview(double fraction)
    {
        SetFraction(fraction);
        ElapsedText.Text = Format(_duration * fraction);
    }

    private void Commit(double fraction)
    {
        _dragging = false;
        Preview(fraction);
        _shownSecond = -1;
        _holdSeekUntil = DateTime.UtcNow.AddMilliseconds(900);
        if (!SeekArea.IsMouseOver) { SetSeekHot(false); SeekTip.IsOpen = false; }
        Command?.Invoke($"seekto:{(long)(_duration * fraction).TotalMilliseconds}");
    }

    private void SetSeekHot(bool hot)
    {
        ProgressTrack.Height = hot ? 6 : 4;
        Knob.Opacity = hot ? 1 : 0;
    }

    private void SetFraction(double fraction)
    {
        if (Math.Abs(fraction - _fraction) < 0.001) return;
        _fraction = fraction;
        // Star columns: correct even before the first layout pass.
        var cols = ProgressTrack.ColumnDefinitions;
        cols[0].Width = new GridLength(fraction, GridUnitType.Star);
        cols[1].Width = new GridLength(1 - fraction, GridUnitType.Star);
        PlaceKnob();
    }

    private void PlaceKnob() =>
        Canvas.SetLeft(Knob, Math.Clamp(_fraction, 0, 1) * SeekArea.ActualWidth - Knob.Width / 2);

    public void Update(NowPlaying? playing, LyricDocument? document, int currentIndex, string? lyricSource, int offsetMs, bool searching,
        PlayerModes? modes = null, LikeState like = LikeState.Hidden)
    {
        if (playing is null) return;
        ApplyModes(modes);
        SetLike(like);
        var track = playing.Track;
        if (TitleText.Text != track.Title) TitleText.Text = track.Title;
        if (ArtistText.Text != track.Artist) ArtistText.Text = track.Artist;
        var lyricsFrom = searching ? "searching lyrics…" : lyricSource is null ? "no synced lyrics" : lyricSource;
        var source = $"{playing.AppName} · {lyricsFrom}";
        if (SourceText.Text != source)
        {
            SourceText.Text = source;
            SourceText.ToolTip = lyricSource is null ? null : $"Playing in {playing.AppName} · lyrics from {lyricSource}";
        }
        if (!_coverSet || !ReferenceEquals(playing.Cover, _shownCover))
        {
            _coverSet = true;
            _shownCover = playing.Cover;
            Cover.ImageSource = playing.Cover ?? FallbackCover.Value;
            BackdropBrush.ImageSource = playing.Cover ?? FallbackCover.Value;
            ApplyTint(playing.Cover ?? FallbackCover.Value);
        }

        var glyph = playing.IsPlaying ? "\uE769" : "\uE768"; // Segoe Fluent: pause / play
        if (!Equals(PlayButton.Content, glyph)) PlayButton.Content = glyph;
        var offset = offsetMs == 0 ? "0.00 s" : $"{offsetMs / 1000.0:+0.00;-0.00} s";
        if (OffsetText.Text != offset) OffsetText.Text = offset;

        _duration = track.Duration;
        SeekArea.IsEnabled = _duration > TimeSpan.Zero;
        // While dragging, or just after a seek (until the player confirms it), show where the user put it.
        if (!_dragging && DateTime.UtcNow >= _holdSeekUntil)
        {
            var position = playing.CurrentPosition;
            var second = (int)position.TotalSeconds;
            if (second != _shownSecond)
            {
                _shownSecond = second;
                ElapsedText.Text = Format(position);
                DurationText.Text = Format(track.Duration);
            }

            SetFraction(_duration > TimeSpan.Zero ? Math.Clamp(position / _duration, 0, 1) : 0);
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
            // Fade with distance from the current line.
            var distance = Math.Abs(i - currentIndex);
            var opacity = isCurrent ? 1 : distance == 1 ? 0.62 : 0.38;
            LinesPanel.Children.Add(Line(text, opacity, isCurrent ? 14.5 : 12.5, isCurrent, line.Translation, line.Timestamp));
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

        // The current line gets a short accent marker on its left edge.
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.Children.Add(new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 7, 2),
            Background = current ? _accent : Brushes.Transparent
        });
        Grid.SetColumn(stack, 1);
        content.Children.Add(stack);

        var row = new Border
        {
            Child = content,
            Padding = new Thickness(6, 3, 8, 3),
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
