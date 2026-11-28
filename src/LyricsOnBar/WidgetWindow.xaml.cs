using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace LyricsOnBar;

/// <summary>What the bar shows right now.</summary>
public sealed record LyricView(string Main, string Sub, BitmapSource? Cover, bool IsStatus, bool IsPaused = false);

/// <summary>The small lyrics bar that sits on one monitor's taskbar.</summary>
public partial class WidgetWindow : Window
{
    private static readonly BitmapImage FallbackCover = LoadFallbackCover();
    private IntPtr _hwnd;
    private TaskbarInfo? _bar;
    private string _shownMain = string.Empty;
    private BitmapSource? _shownCover;
    private bool _hiddenForFullscreen;
    private bool _hasContent;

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
            HoverStarted?.Invoke(this);
        };
        Root.MouseLeave += (_, _) =>
        {
            Root.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            HoverEnded?.Invoke(this);
        };
        Root.MouseLeftButtonUp += (_, _) => Clicked?.Invoke(this);
        Root.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            MenuRequested?.Invoke(this);
        };
        ApplyStyle(SettingsStore.Current);
    }

    public event Action<WidgetWindow>? HoverStarted;
    public event Action<WidgetWindow>? HoverEnded;
    public event Action<WidgetWindow>? Clicked;
    public event Action<WidgetWindow>? MenuRequested;

    public TaskbarInfo? Bar => _bar;
    public IntPtr Handle => _hwnd;
    public bool IsMouseInside => Root.IsMouseOver;

    public void Attach(TaskbarInfo bar)
    {
        _bar = bar;
        Reposition();
    }

    /// <summary>Places the bar on its taskbar (physical pixels) according to Position/Offset/Width.</summary>
    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero || _bar is null) return;
        var bar = _bar;
        var s = SettingsStore.Current.LayoutFor(bar.DisplayId) ?? new DisplayLayout();
        var scale = bar.Scale;
        var tb = bar.TaskbarRect;
        var height = tb.Height;
        var width = (int)Math.Min(s.Width * scale, tb.Width * 0.6);
        var margin = (int)(8 * scale);

        // Keep clear of the notification area/clock on the right.
        var rightLimit = bar.TrayRect is { } tray && tray.Left > tb.Left
            ? tray.Left
            : tb.Right - (int)((bar.IsPrimary ? 260 : 150) * scale);
        var leftLimit = tb.Left;
        var offset = (int)(s.Offset * scale);
        var x = s.Anchor switch
        {
            TaskbarAnchor.Left => leftLimit + margin + offset,
            TaskbarAnchor.Center => tb.Left + (tb.Width - width) / 2 + offset,
            _ => rightLimit - margin - width + offset
        };
        x = Math.Clamp(x, tb.Left, Math.Max(tb.Left, tb.Right - width));
        Native.PlaceTopmost(_hwnd, x, tb.Top, width, height);
    }

    public void BringToFront()
    {
        if (_hwnd != IntPtr.Zero && IsVisible) Native.BringTopmost(_hwnd);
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
        var fg = ForegroundForTaskbar();
        MainText.Foreground = fg;
        SubText.Foreground = fg;
        Reposition();
    }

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
                if (SettingsStore.Current.AnimateLines && !view.IsStatus) PlayLineChange();
            }

            if (!string.Equals(SubText.Text, view.Sub, StringComparison.Ordinal))
            {
                SubText.Text = view.Sub;
                SubText.Visibility = string.IsNullOrEmpty(view.Sub) ? Visibility.Collapsed : Visibility.Visible;
            }

            var targetOpacity = view.IsPaused && SettingsStore.Current.DimWhenPaused ? 0.5 : 1.0;
            if (Math.Abs(Root.Opacity - targetOpacity) > 0.01)
            {
                Root.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, new Duration(TimeSpan.FromMilliseconds(250))));
            }

            var cover = view.Cover ?? FallbackCover;
            if (!ReferenceEquals(cover, _shownCover))
            {
                _shownCover = cover;
                CoverBrush.ImageSource = cover;
            }
        }

        UpdateVisibility();
    }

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
        var duration = new Duration(TimeSpan.FromMilliseconds(220));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TextStack.BeginAnimation(OpacityProperty, new DoubleAnimation(0.15, 1, duration) { EasingFunction = ease });
        TextShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, duration) { EasingFunction = ease });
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
