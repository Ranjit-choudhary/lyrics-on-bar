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
        Hero.MouseEnter += (_, _) => { if (!_touchShown) SetHeroHot(true); };
        Hero.MouseLeave += (_, _) => { if (!_touchShown) SetHeroHot(false); };
        // Touch screens and pens can't hover: a tap on the cover shows the controls for a few seconds.
        Hero.PreviewStylusDown += (_, e) =>
        {
            var wasShown = _heroHot || _forceHot;
            _touchShown = true;
            SetHeroHot(true);
            _touchHide.Stop();
            _touchHide.Start();
            if (!wasShown) e.Handled = true; // first tap only reveals; it doesn't press a button underneath
        };
        _touchHide.Tick += (_, _) =>
        {
            _touchHide.Stop();
            _touchShown = false;
            SetHeroHot(Hero.IsMouseOver && !IsTouchMouse());
        };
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
        // Glass edge: a little brighter along the top, like light catching the rim.
        Card.BorderBrush = _light
            ? new SolidColorBrush(Color.FromArgb(0x1E, 0, 0, 0))
            : new LinearGradientBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 90);
        Foreground = new SolidColorBrush(_light ? Color.FromRgb(0x18, 0x18, 0x1C) : Color.FromRgb(0xF4, 0xF4, 0xF6));
        Resources["HoverFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        Resources["PressFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
        Resources["SubtleFill"] = new SolidColorBrush(_light ? Color.FromArgb(0x0C, 0, 0, 0) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
        _accent = SettingsStore.Current.Accent == "album" && _tintColor is { } album ? AlbumAccent(album, _light) : Accent(_light);
        Resources["AccentFill"] = _accent;
        ProgressBack.Background = new SolidColorBrush(_light ? Color.FromArgb(0x20, 0, 0, 0) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        ProgressFill.Background = AccentGradient(_accent);
        // Soft glow under the played part of the seek bar.
        ProgressFill.Effect = _accent is SolidColorBrush glow
            ? new System.Windows.Media.Effects.DropShadowEffect { Color = glow.Color, BlurRadius = 10, ShadowDepth = 0, Opacity = _light ? 0.35 : 0.7 }
            : null;
        var hairline = new SolidColorBrush(_light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        LinesDivider.Background = hairline;
        HeroBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        SeekTipBox.Background = new SolidColorBrush(_light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x2C, 0x2C, 0x33));
        SeekTipBox.BorderBrush = new SolidColorBrush(_light ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        SeekTipText.Foreground = Foreground;
        // Shade over the blurred cover: keeps text readable whatever the artwork.
        BackdropShade.Background = new SolidColorBrush(_light ? Color.FromArgb(0xC8, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xA8, 0x1A, 0x1A, 0x20));
        Backdrop.Opacity = _light ? 0.55 : 0.9;
        PaintTint();
        _shownIndex = int.MinValue;
        if (_shownDocument is not null) RenderLines(_shownDocument, _lastIndex, false);
    }

    /// <summary>
    /// Player on top (cover, seek bar, then lyrics) or at the bottom (lyrics, then cover and seek bar), so the
    /// controls are always nearest the taskbar. Sync buttons shown or hidden.
    /// </summary>
    public void ApplyLayout(Settings s)
    {
        var top = s.PanelControls == PanelControls.Top;
        Layout.Children.Clear();
        UIElement[] order = top
            ? [Hero, ControlsBlock, LinesDivider, LinesPanel]
            : [LinesPanel, LinesDivider, Hero, ControlsBlock];
        foreach (var child in order) Layout.Children.Add(child);
        LinesDivider.Margin = top ? new Thickness(4, 12, 4, 8) : new Thickness(4, 10, 4, 12);
        LinesPanel.Margin = top ? new Thickness(6, 0, 6, 0) : new Thickness(6, 4, 6, 0);
        SyncGroup.Visibility = s.ShowSyncControls ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Cover hover: controls fade in over the artwork ----------
    private bool _heroHot;
    private bool _forceHot;
    private bool _touchShown;
    private readonly System.Windows.Threading.DispatcherTimer _touchHide = new() { Interval = TimeSpan.FromSeconds(6) };

    /// <summary>True when the "mouse" is really a finger or pen (Windows promotes touch to mouse messages).</summary>
    private static bool IsTouchMouse() => Stylus.CurrentStylusDevice is not null;

    /// <summary>Keeps the controls shown regardless of the pointer (snapshots, keyboard users).</summary>
    public void ShowControls(bool always)
    {
        _forceHot = always;
        SetHeroHot(_heroHot, animate: false);
    }

    private void SetHeroHot(bool hot, bool animate = true)
    {
        _heroHot = hot;
        var on = hot || _forceHot;
        var duration = new Duration(TimeSpan.FromMilliseconds(animate ? 160 : 0));
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        void Fade(UIElement e, double to) =>
            e.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(to, duration) { EasingFunction = ease });
        Fade(HoverShade, on ? 1 : 0);
        Fade(CornerButtons, on ? 1 : 0);
        Fade(TransportRow, on ? 1 : 0);
        // The transport row slides the title up as it opens.
        TransportRow.BeginAnimation(HeightProperty,
            new System.Windows.Media.Animation.DoubleAnimation(on ? 60 : 0, duration) { EasingFunction = ease });
        CornerButtons.IsHitTestVisible = on;
        TransportRow.IsHitTestVisible = on;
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
        if (SettingsStore.Current.Accent == "album") ApplyTheme(); // accent follows the cover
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
        ProgressTrack.SizeChanged += (_, _) => PlaceFill();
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

    private void SetFraction(double fraction, bool glide = false)
    {
        if (Math.Abs(fraction - _fraction) < 0.0005) return;
        // Glide only for normal forward progress; seeks, song changes and drags jump straight there.
        glide = glide && AnimationsEnabled && fraction > _fraction && fraction - _fraction < 0.03;
        _fraction = fraction;
        PlaceFill(glide);
    }

    private void PlaceFill(bool glide = false)
    {
        var width = Math.Max(0, Math.Clamp(_fraction, 0, 1) * ProgressTrack.ActualWidth);
        var knob = Math.Clamp(_fraction, 0, 1) * SeekArea.ActualWidth - Knob.Width / 2;
        if (glide)
        {
            // Ticks arrive every 100 ms; a slightly longer linear glide keeps the motion continuous.
            var duration = TimeSpan.FromMilliseconds(220);
            ProgressFill.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(width, duration));
            Knob.BeginAnimation(Canvas.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(knob, duration));
        }
        else
        {
            ProgressFill.BeginAnimation(WidthProperty, null);
            Knob.BeginAnimation(Canvas.LeftProperty, null);
            ProgressFill.Width = width;
            Canvas.SetLeft(Knob, knob);
        }
    }

    private void PlaceKnob() => PlaceFill();

    /// <summary>Off in snapshots, so pictures show a still frame.</summary>
    public static bool AnimationsEnabled { get; set; } = true;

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
            if (IsLoaded && AnimationsEnabled && SettingsStore.Current.AnimateLines)
            {
                // New song: the cover fades in and settles instead of snapping.
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                var time = new Duration(TimeSpan.FromMilliseconds(360));
                CoverFrame.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.25, 1, time) { EasingFunction = ease });
                Backdrop.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, _light ? 0.55 : 0.9, time) { EasingFunction = ease, FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
            }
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

            SetFraction(_duration > TimeSpan.Zero ? Math.Clamp(position / _duration, 0, 1) : 0, glide: playing.IsPlaying);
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

        if (document.IsPureMusic)
        {
            // Sources mark instrumentals with a note like "此歌曲为没有填词的纯音乐" (pure music, no lyrics); say it in English.
            LinesPanel.Children.Add(Line("♪  Instrumental, no lyrics to show", 0.7, 12.5, false, null, null));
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
            Foreground = current ? _accent : Foreground,
            // The line being sung glows faintly in the accent colour.
            Effect = current && !_light && _accent is SolidColorBrush glow
                ? new System.Windows.Media.Effects.DropShadowEffect { Color = glow.Color, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.45 }
                : null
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

    /// <summary>The colour choices in Settings (code, name, colour on dark, colour on light).</summary>
    public static readonly (string Code, string Name, Color Dark, Color Light)[] AccentChoices =
    [
        ("violet", "Violet", Color.FromRgb(0x9D, 0x7B, 0xFA), Color.FromRgb(0x7C, 0x3A, 0xED)),
        ("rose", "Rose", Color.FromRgb(0xFB, 0x71, 0x85), Color.FromRgb(0xE1, 0x1D, 0x48)),
        ("amber", "Amber", Color.FromRgb(0xFB, 0xBF, 0x24), Color.FromRgb(0xD9, 0x77, 0x06)),
        ("emerald", "Emerald", Color.FromRgb(0x34, 0xD3, 0x99), Color.FromRgb(0x05, 0x96, 0x69)),
        ("sky", "Sky", Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0x02, 0x84, 0xC7)),
        ("album", "From the album cover", Color.FromRgb(0x9D, 0x7B, 0xFA), Color.FromRgb(0x7C, 0x3A, 0xED))
    ];

    /// <summary>The accent picked in Settings. "From the album cover" falls back to violet where there's no cover.</summary>
    public static Brush Accent(bool light)
    {
        var code = SettingsStore.Current.Accent;
        var choice = AccentChoices.FirstOrDefault(c => c.Code == code);
        if (choice.Code is null) choice = AccentChoices[0];
        var brush = new SolidColorBrush(light ? choice.Light : choice.Dark);
        brush.Freeze();
        return brush;
    }

    /// <summary>The accent, a touch lighter at its start, for filled bars.</summary>
    private static Brush AccentGradient(Brush accent)
    {
        if (accent is not SolidColorBrush solid) return accent;
        var c = solid.Color;
        var start = Color.FromRgb((byte)(c.R + (255 - c.R) * 0.35), (byte)(c.G + (255 - c.G) * 0.35), (byte)(c.B + (255 - c.B) * 0.35));
        var brush = new LinearGradientBrush(start, c, 0);
        brush.Freeze();
        return brush;
    }

    /// <summary>A readable accent made from the cover's colour: saturated, and bright enough on dark (dark enough on light).</summary>
    private static Brush AlbumAccent(Color c, bool light)
    {
        var d = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
        var hue = d.GetHue();
        var sat = Math.Max(0.55, d.GetSaturation());
        var lum = light ? 0.42 : 0.66;
        var color = FromHsl(hue, sat, lum);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color FromHsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    public static bool IsAppsLight()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
    }
}
