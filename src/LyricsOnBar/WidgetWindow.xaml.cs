using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace LyricsOnBar;

/// <summary>What the bar shows right now.</summary>
/// <param name="Track">"Song · Artist", shown in place of the second line while the mouse is over the bar.</param>
public sealed record LyricView(string Main, string Sub, BitmapSource? Cover, bool IsStatus, bool IsPaused = false, string Track = "");

/// <summary>The small lyrics bar that sits on one monitor's taskbar.</summary>
public partial class WidgetWindow : Window
{
    private static readonly BitmapImage FallbackCover = LoadFallbackCover();
    private static readonly Brush ClearHitBrush = Freeze(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));
    private bool _onDesktop;

    /// <summary>On the taskbar the pill is see-through; beside a side taskbar it sits on the wallpaper, so it gets a solid background.</summary>
    private Brush RestBrush() => _onDesktop
        ? Freeze(new SolidColorBrush(IsTaskbarLight() ? Color.FromArgb(0xF0, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0xF0, 0x20, 0x20, 0x24)))
        : ClearHitBrush;
    private IntPtr _hwnd;
    private TaskbarInfo? _bar;
    private string _shownMain = string.Empty;
    private BitmapSource? _shownCover;
    private bool _hiddenForFullscreen;
    private bool _hasContent;
    private bool _showProgress;
    private double _shownProgress = -1;
    private long _lastWheelTicks;
    /// <summary>Natural widths of this song's lines so far, for <see cref="FitWidth"/>.</summary>
    private readonly List<double> _lineWidths = [];
    private string _sub = string.Empty;
    private string _track = string.Empty;
    private bool _hovered;

    public WidgetWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
            Reposition();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition);
        Root.MouseEnter += (_, _) =>
        {
            Root.Background = HoverBrush();
            _hovered = true;
            RenderSub();
            HoverStarted?.Invoke(this);
        };
        Root.MouseLeave += (_, _) =>
        {
            Root.Background = RestBrush();
            _hovered = false;
            RenderSub();
            HoverEnded?.Invoke(this);
        };
        Root.MouseLeftButtonUp += (_, _) => Clicked?.Invoke(this);
        Root.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            MenuRequested?.Invoke(this);
        };
        Root.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && SettingsStore.Current.BarGestures)
            {
                e.Handled = true;
                Gesture?.Invoke("playpause");
            }
        };
        Root.MouseWheel += (_, e) =>
        {
            if (!SettingsStore.Current.BarGestures) return;
            e.Handled = true;
            // Touchpads send bursts of small deltas: one jump per flick.
            var now = Environment.TickCount64;
            if (now - _lastWheelTicks < 220) return;
            _lastWheelTicks = now;
            Gesture?.Invoke(e.Delta > 0 ? "line-prev" : "line-next");
        };
        NextButton.Click += (_, _) => Gesture?.Invoke("next");
        PrevButton.Click += (_, _) => Gesture?.Invoke("prev");
        ApplyStyle(SettingsStore.Current);
    }

    public event Action<WidgetWindow>? HoverStarted;
    public event Action<WidgetWindow>? HoverEnded;
    public event Action<WidgetWindow>? Clicked;
    public event Action<WidgetWindow>? MenuRequested;
    /// <summary>"playpause", "line-prev" or "line-next" from the mouse on the bar.</summary>
    public event Action<string>? Gesture;

    public TaskbarInfo? Bar => _bar;
    public IntPtr Handle => _hwnd;
    public bool IsMouseInside => Root.IsMouseOver;
    /// <summary>Pointer is on the previous / next-song buttons: don't pop the player open over them.</summary>
    public bool IsMouseOnButtons => Controls.IsMouseOver;
    /// <summary>The visible pill, for placing the menu and hover panel against it.</summary>
    public FrameworkElement Pill => Root;

    public void Attach(TaskbarInfo bar)
    {
        _bar = bar;
        Reposition();
    }

    /// <summary>The visible pill's rectangle in physical screen pixels.</summary>
    public RECT ContentScreenRect()
    {
        if (_hwnd == IntPtr.Zero || !Root.IsVisible || Root.ActualWidth <= 0)
        {
            Native.GetWindowRect(_hwnd, out var window);
            return window;
        }

        var topLeft = Root.PointToScreen(new Point(0, 0));
        var bottomRight = Root.PointToScreen(new Point(Root.ActualWidth, Root.ActualHeight));
        return new RECT { Left = (int)topLeft.X, Top = (int)topLeft.Y, Right = (int)bottomRight.X, Bottom = (int)bottomRight.Y };
    }

    /// <summary>
    /// Places the window on its taskbar (physical pixels). The window is as wide as the user's maximum width,
    /// but transparent and click-through: only the pill, sized to the lyric and aligned to the chosen side, shows.
    /// </summary>
    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero || _bar is null) return;
        var bar = _bar;
        var s = SettingsStore.Current.LayoutFor(bar.DisplayId) ?? new DisplayLayout();
        var scale = bar.Scale;
        var tb = bar.TaskbarRect;
        if (!bar.IsHorizontal)
        {
            PlaceBesideSideTaskbar(bar, s);
            return;
        }

        if (_onDesktop)
        {
            _onDesktop = false;
            if (!_hovered) Root.Background = RestBrush();
        }

        var height = tb.Height;
        var width = (int)Math.Min(s.Width * scale, tb.Width * 0.6);
        var margin = (int)(8 * scale);

        // Keep clear of the notification area/clock on the right.
        var rightLimit = bar.TrayRect is { } tray && tray.Left > tb.Left
            ? tray.Left
            : tb.Right - (int)((bar.IsPrimary ? 260 : 150) * scale);
        var offset = (int)(s.Offset * scale);
        var x = s.Anchor switch
        {
            TaskbarAnchor.Left => tb.Left + margin + offset,
            TaskbarAnchor.Center => tb.Left + (tb.Width - width) / 2 + offset,
            _ => rightLimit - margin - width + offset
        };
        x = Math.Clamp(x, tb.Left, Math.Max(tb.Left, tb.Right - width));
        Root.HorizontalAlignment = s.Anchor switch
        {
            TaskbarAnchor.Left => HorizontalAlignment.Left,
            TaskbarAnchor.Center => HorizontalAlignment.Center,
            _ => HorizontalAlignment.Right
        };
        Native.PlaceTopmost(_hwnd, x, tb.Top, width, height);
    }

    /// <summary>
    /// Windows 10 lets the taskbar sit on the left or right, too narrow for a lyric. Then the bar sits just beside
    /// it, near the clock at the bottom, on the desktop side.
    /// </summary>
    private void PlaceBesideSideTaskbar(TaskbarInfo bar, DisplayLayout s)
    {
        var scale = bar.Scale;
        var tb = bar.TaskbarRect;
        var leftTaskbar = tb.Left <= bar.MonitorRect.Left;
        var width = (int)Math.Min(s.Width * scale, bar.MonitorRect.Width * 0.5);
        var height = (int)(46 * scale);
        var gap = (int)(6 * scale);
        var x = leftTaskbar ? tb.Right + gap : tb.Left - gap - width;
        var bottom = bar.TrayRect is { } tray && tray.Top > tb.Top ? tray.Bottom : tb.Bottom;
        var y = Math.Clamp(bottom - height - gap + (int)(s.Offset * scale), tb.Top, tb.Bottom - height);
        Root.HorizontalAlignment = leftTaskbar ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        if (!_onDesktop)
        {
            _onDesktop = true;
            if (!_hovered) Root.Background = RestBrush();
        }

        Native.PlaceTopmost(_hwnd, x, y, width, height);
    }

    public void BringToFront()
    {
        if (_hwnd != IntPtr.Zero && IsVisible) Native.BringTopmost(_hwnd);
    }

    /// <summary>Cheap check: re-raise only if the taskbar has been put above us (it happens when shell flyouts close).</summary>
    public void KeepAboveTaskbar()
    {
        if (_hwnd != IntPtr.Zero && IsVisible && Native.IsBelowTaskbar(_hwnd)) Native.BringTopmost(_hwnd);
    }

    public void ApplyStyle(Settings s)
    {
        var family = new FontFamily(string.IsNullOrWhiteSpace(s.FontFamily) ? "Segoe UI" : s.FontFamily);
        MainText.FontFamily = family;
        SubText.FontFamily = family;
        MainText.FontSize = s.FontSize;
        SubText.FontSize = Math.Max(9, s.FontSize - 2.5);
        MainText.FontWeight = s.BoldLyrics ? FontWeights.SemiBold : FontWeights.Normal;
        CoverHost.Visibility = s.ShowAlbumArt ? Visibility.Visible : Visibility.Collapsed;
        CoverHost.Width = CoverHost.Height = s.ShowSecondLineOnBar ? 33 : 26;
        var fg = ForegroundForTaskbar();
        MainText.Foreground = fg;
        SubText.Foreground = fg;
        NextButton.Visibility = s.BarButtons ? Visibility.Visible : Visibility.Collapsed;
        Controls.Visibility = s.BarButtons || s.BarPrevButton ? Visibility.Visible : Visibility.Collapsed; // no gap when both are off
        PrevButton.Visibility = s.BarPrevButton ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Foreground = PrevButton.Foreground = fg;
        LineProgress.Fill = Glow(PlayerCard.Accent(WidgetWindow.IsTaskbarLight()));
        _showProgress = s.LineProgressStrip;
        LineProgress.Visibility = _showProgress ? Visibility.Visible : Visibility.Collapsed;
        UpdateSubVisibility();
        ResetWidth();
        Reposition();
    }

    /// <summary>How far through the current line playback is (0…1); negative hides the strip.</summary>
    public void SetProgress(double progress)
    {
        if (!_showProgress) return;
        // Quantise so the window only repaints when the strip visibly moves (~1/120 of its width).
        var q = progress < 0 ? 0 : Math.Round(Math.Clamp(progress, 0, 1) * 120) / 120;
        if (Math.Abs(q - _shownProgress) < 0.0001) return;
        _shownProgress = q;
        LineProgressScale.ScaleX = q;
    }

    public bool IsFullscreenHidden => _hiddenForFullscreen;

    public void SetFullscreenHidden(bool hidden)
    {
        _hiddenForFullscreen = hidden;
        UpdateVisibility();
    }

    public void Show(LyricView? view)
    {
        _hasContent = view is not null;
        if (view is not null)
        {
            var mainChanged = !string.Equals(view.Main, _shownMain, StringComparison.Ordinal);
            if (mainChanged)
            {
                _shownMain = view.Main;
                MainText.Text = view.Main;
                SetProgress(0);
                if (SettingsStore.Current.AnimateLines && !view.IsStatus) PlayLineChange();
            }

            var subChanged = !string.Equals(view.Sub, _sub, StringComparison.Ordinal);
            _sub = view.Sub;
            _track = view.Track;
            RenderSub();

            var targetOpacity = view.IsPaused && SettingsStore.Current.DimWhenPaused ? 0.5 : 1.0;
            if (Math.Abs(Root.Opacity - targetOpacity) > 0.01)
            {
                Root.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, new Duration(TimeSpan.FromMilliseconds(250))));
            }

            var cover = view.Cover ?? FallbackCover;
            if (view.IsStatus && mainChanged) ResetWidth(); // new song: heading shows while searching
            if (!ReferenceEquals(cover, _shownCover))
            {
                ResetWidth();
                var crossfade = _shownCover is not null;
                _shownCover = cover;
                CoverBrush.ImageSource = cover;
                if (crossfade && SettingsStore.Current.AnimateLines)
                {
                    CoverImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, new Duration(TimeSpan.FromMilliseconds(320)))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
            }

            if (mainChanged || subChanged) FitWidth();
        }

        UpdateVisibility();
    }

    private void ResetWidth()
    {
        _lineWidths.Clear();
        Root.MinWidth = 120;
    }

    /// <summary>
    /// Keeps the pill (and the buttons beside it) steady within a song without letting one long line stretch it for good:
    /// the pill is at least as wide as most of the song's lines so far (70th percentile), and a much longer line widens it
    /// only while that line is showing.
    /// </summary>
    private void FitWidth()
    {
        Root.MinWidth = 120;
        Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = Root.DesiredSize.Width;
        if (natural <= 0) return;
        _lineWidths.Add(natural);
        if (_lineWidths.Count > 200) _lineWidths.RemoveAt(0);
        var sorted = _lineWidths.OrderBy(w => w).ToList();
        var typical = sorted[(int)Math.Floor(0.7 * (sorted.Count - 1))];
        Root.MinWidth = Math.Max(120, typical);
    }

    /// <summary>Second line: the next lyric normally; "Song · Artist" while the mouse is over the bar.</summary>
    private void RenderSub()
    {
        var showTrack = _hovered && _track.Length > 0;
        var text = showTrack ? _track : _sub;
        if (!string.Equals(SubText.Text, text, StringComparison.Ordinal)) SubText.Text = text;
        UpdateSubVisibility();
    }

    private void UpdateSubVisibility() =>
        SubText.Visibility = string.IsNullOrEmpty(SubText.Text) || (!SettingsStore.Current.ShowSecondLineOnBar && !(_hovered && _track.Length > 0))
            ? Visibility.Collapsed
            : Visibility.Visible;

    private void UpdateVisibility()
    {
        var shouldShow = _hasContent && !_hiddenForFullscreen;
        if (shouldShow && !IsVisible)
        {
            base.Show();
            Reposition();
        }
        else if (!shouldShow && IsVisible)
        {
            Hide();
        }
    }

    private void PlayLineChange()
    {
        // The new line rises into place and the second line follows a beat later.
        var duration = new Duration(TimeSpan.FromMilliseconds(300));
        var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
        TextStack.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        TextShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, duration) { EasingFunction = ease });
        var later = TimeSpan.FromMilliseconds(70);
        SubShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, duration) { EasingFunction = ease, BeginTime = later, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>The accent fading in from the left, so the progress strip reads as light rather than a flat bar.</summary>
    private static Brush Glow(Brush accent)
    {
        if (accent is not SolidColorBrush solid) return accent;
        var c = solid.Color;
        var brush = new LinearGradientBrush(Color.FromArgb(0x55, c.R, c.G, c.B), c, 0);
        brush.Freeze();
        return brush;
    }

    public static bool IsTaskbarLight()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
    }

    private static Brush ForegroundForTaskbar() =>
        IsTaskbarLight() ? new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)) : Brushes.White;

    private static Brush HoverBrush() =>
        IsTaskbarLight()
            ? new SolidColorBrush(Color.FromArgb(0x16, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static BitmapImage LoadFallbackCover()
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Assets/LyricsOnBar.png");
        image.DecodePixelWidth = 96;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        e.Handled = true;
    }
}
