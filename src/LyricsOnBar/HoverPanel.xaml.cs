using System.Windows;
using System.Windows.Interop;
using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>Popup window that shows the <see cref="PlayerCard"/> next to the bar on hover.</summary>
public partial class HoverPanel : Window
{
    private IntPtr _hwnd;
    private WidgetWindow? _anchor;

    public HoverPanel()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
        };
        Card.Command += c => Command?.Invoke(c);
        // The shadow shape must have the card's exact corners, or its dark edges show at the corners.
        ShadowShape.CornerRadius = Card.CornerRadius;
        // Lines wrap and the layout can change while open: stay glued to the taskbar.
        SizeChanged += (_, _) => { if (IsVisible && _anchor is not null) Place(_anchor); };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragFrom = IsFloating && !Card.IsInteractive(e.OriginalSource as DependencyObject) ? e.GetPosition(this) : null;
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_dragFrom is not { } from || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - from.X) < 4 && Math.Abs(now.Y - from.Y) < 4) return;
            _dragFrom = null;
            try { DragMove(); } catch (InvalidOperationException) { }
            Native.GetWindowRect(_hwnd, out var r);
            Moved?.Invoke(r.Left, r.Top);
        };
    }

    private Point? _dragFrom;

    /// <summary>A floating player: stays open where the user put it and can be dragged anywhere.</summary>
    public bool IsFloating { get; private set; }

    /// <summary>Raised after the floating player is dragged, with its new top-left corner in screen pixels.</summary>
    public event Action<int, int>? Moved;

    public void MakeFloating()
    {
        IsFloating = true;
        Card.SetPinned(true);
        Title = "Lyrics on Bar player";
    }

    /// <summary>Shows the floating player with its top-left corner at (<paramref name="x"/>, <paramref name="y"/>) screen pixels.</summary>
    public void ShowFloatingAt(int x, int y)
    {
        _anchor = null;
        if (!IsVisible) Show();
        var (width, height) = PixelSize();
        Native.PlaceTopmost(_hwnd, x, y, width, height);
    }

    /// <summary>Top-left corner of the window in screen pixels.</summary>
    public (int X, int Y) ScreenPosition
    {
        get
        {
            Native.GetWindowRect(_hwnd, out var r);
            return (r.Left, r.Top);
        }
    }

    public event Action<string>? Command;

    public bool IsMouseInside => IsVisible && IsMouseOver;

    public void ApplyTheme() => Card.ApplyTheme();

    /// <summary>Keep the controls over the cover shown (snapshots).</summary>
    public void ShowControls(bool always) => Card.ShowControls(always);

    public void ApplyLayout(Settings s) => Card.ApplyLayout(s);

    /// <summary>Opens the panel next to <paramref name="anchor"/>'s bar (above a bottom taskbar, below a top one).</summary>
    public void ShowAbove(WidgetWindow anchor)
    {
        _anchor = anchor;
        if (!IsVisible) Show();
        Place(anchor);
    }

    private void Place(WidgetWindow anchor)
    {
        if (anchor.Bar is not { } bar || anchor.Handle == IntPtr.Zero || _hwnd == IntPtr.Zero) return;
        var pill = anchor.ContentScreenRect();
        // Size from WPF's layout, not the window rectangle: when a new song changes the panel's height, this runs
        // before Windows has resized the window, and the old height would leave a gap (or an overlap) at the bar.
        var (width, height) = PixelSize();
        if (!bar.IsHorizontal)
        {
            // Side taskbar: open beside the bar, bottom-aligned with it, on the desktop side.
            var leftTaskbar = bar.TaskbarRect.Left <= bar.MonitorRect.Left;
            var sx = leftTaskbar ? pill.Left - (int)(8 * bar.Scale) : pill.Right - width + (int)(8 * bar.Scale);
            var sy = Math.Clamp(pill.Top - height + (int)(8 * bar.Scale), bar.MonitorRect.Top, bar.MonitorRect.Bottom - height);
            Native.PlaceTopmost(_hwnd, sx, sy, width, height);
            return;
        }

        var x = Math.Clamp(pill.Left + (pill.Width - width) / 2, bar.MonitorRect.Left, bar.MonitorRect.Right - width);
        var topTaskbar = bar.TaskbarRect.Top <= bar.MonitorRect.Top;
        // The 12 DIP shadow margin overlaps the taskbar edge so the card itself touches it.
        var shadow = (int)(8 * bar.Scale);
        var y = topTaskbar ? bar.TaskbarRect.Bottom - shadow : bar.TaskbarRect.Top - height + shadow;
        Native.PlaceTopmost(_hwnd, x, y, width, height);
    }

    private (int Width, int Height) PixelSize()
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        if (ActualWidth > 0 && ActualHeight > 0)
            return ((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        Native.GetWindowRect(_hwnd, out var self);
        return (self.Width, self.Height);
    }

    public new void Hide()
    {
        _anchor = null;
        base.Hide();
    }

    public void Update(NowPlaying? playing, LyricDocument? document, int currentIndex, string? lyricSource, int offsetMs, bool searching,
        PlayerModes? modes = null, LikeState like = LikeState.Hidden) =>
        Card.Update(playing, document, currentIndex, lyricSource, offsetMs, searching, modes, like);
}
