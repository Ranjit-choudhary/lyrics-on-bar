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
        // Lines wrap and the layout can change while open: stay glued to the taskbar.
        SizeChanged += (_, _) => { if (IsVisible && _anchor is not null) Place(_anchor); };
    }

    public event Action<string>? Command;

    public bool IsMouseInside => IsVisible && IsMouseOver;

    public void ApplyTheme() => Card.ApplyTheme();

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
        Native.GetWindowRect(_hwnd, out var self);
        var pill = anchor.ContentScreenRect();
        var width = self.Width;
        var height = self.Height;
        var x = Math.Clamp(pill.Left + (pill.Width - width) / 2, bar.MonitorRect.Left, bar.MonitorRect.Right - width);
        var topTaskbar = bar.TaskbarRect.Top <= bar.MonitorRect.Top;
        // The 12 DIP shadow margin overlaps the taskbar edge so the card itself touches it.
        var shadow = (int)(8 * bar.Scale);
        var y = topTaskbar ? bar.TaskbarRect.Bottom - shadow : bar.TaskbarRect.Top - height + shadow;
        Native.PlaceTopmost(_hwnd, x, y, width, height);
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
