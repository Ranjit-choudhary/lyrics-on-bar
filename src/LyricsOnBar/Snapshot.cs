using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LyricsOnBar;

/// <summary>Developer aid: `LyricsOnBar.exe --snapshot <folder>` renders the UI off-screen to PNGs and exits.</summary>
internal static class Snapshot
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        PlayerCard.AnimationsEnabled = false; // still frames
        var app = (App)Application.Current;
        app.DetectDisplaysOnly();
        var s = SettingsStore.Current;

        foreach (var (name, controls, sync) in new[]
                 {
                     ("hover-top", PanelControls.Top, false),
                     ("hover-bottom", PanelControls.Bottom, false),
                     ("hover-top-sync", PanelControls.Top, true)
                 })
        {
            var copy = s.Clone();
            copy.PanelControls = controls;
            copy.ShowSyncControls = sync;
            var hover = new HoverPanel { Left = -20000, Top = -20000 };
            hover.ApplyLayout(copy);
            hover.ShowControls(name != "hover-bottom"); // one picture shows the cover without the pointer on it
            hover.Show();
            hover.Update(PreviewSamples.Playing, PreviewSamples.Document, 1, "LRCLIB", 250, searching: false, PreviewSamples.Modes);
            Save(hover, Path.Combine(folder, name + ".png"));
            if (name == "hover-top") Save(hover, Path.Combine(folder, "hover-top-clear.png"), Colors.Transparent, includeMargin: true);
            hover.Close();
        }

        // The pinned, floating player (same card, with the close-pin and drag cursor).
        var floating = new HoverPanel { Left = -20000, Top = -20000 };
        floating.MakeFloating();
        floating.ApplyLayout(s);
        floating.ShowControls(true);
        floating.Show();
        floating.Update(PreviewSamples.Playing, PreviewSamples.Document, 1, "LRCLIB", 250, searching: false, PreviewSamples.Modes);
        Save(floating, Path.Combine(folder, "floating-clear.png"), Colors.Transparent, includeMargin: true);
        floating.Close();

        foreach (var (name, main, sub) in new[]
                 {
                     ("widget-short", "baarish mein chalte hain hum", "roshni bikhri hai har taraf"),
                     ("widget-long", "shehar ki galiyon mein baarish, roshni bikhri hai har taraf", "dil ki baatein keh do aaj")
                 })
        {
            var widget = new WidgetWindow { Left = -20000, Top = -20000 };
            widget.Show(new LyricView(main, sub, PreviewSamples.Cover, false, Track: "Monsoon Lights · Tara & The Tides"));
            if (name == "widget-short")
            {
                // Same bar with the pointer over it: second line shows song · artist.
                widget.Pill.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                    { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
                Save(widget, Path.Combine(folder, "widget-hover.png"), background: Color.FromRgb(0x20, 0x20, 0x24));
                widget.Pill.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                    { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
            }
            widget.SetProgress(0.45);
            Save(widget, Path.Combine(folder, name + ".png"), background: Color.FromRgb(0x20, 0x20, 0x24));
            Save(widget, Path.Combine(folder, name + "-clear.png"), Colors.Transparent);
            widget.Close();
        }

        // Right-click menu: same items and templates, hosted in a plain window so it can be rendered off-screen.
        var menu = app.BuildMenu();
        var items = menu.Items.Cast<object>().ToList();
        menu.Items.Clear();
        var list = new StackPanel();
        foreach (var item in items) list.Children.Add((UIElement)item);
        var frame = new Border
        {
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MinWidth = 230,
            Child = list
        };
        App.ApplyMenuTheme(frame.Resources);
        frame.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        frame.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");
        var menuWindow = new Window
        {
            Left = -20000, Top = -20000, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight, Content = frame, FontSize = 13
        };
        menuWindow.Show();
        Save(menuWindow, Path.Combine(folder, "menu.png"));
        menuWindow.Close();

        var settings = new SettingsWindow { Left = -20000, Top = -20000, Width = 900, Height = 820 };
        settings.Show();
        settings.SetNowPlaying(PreviewSamples.Playing, "LRCLIB", false);
        foreach (var page in new[] { "General", "Appearance", "Lyrics", "Advanced", "About" })
        {
            settings.ShowPage(page);
            Save(settings, Path.Combine(folder, $"settings-{page.ToLowerInvariant()}.png"));
        }

        settings.Close();
    }

    private static void Save(Window window, string path, Color? background = null, bool includeMargin = false)
    {
        window.UpdateLayout();
        var element = (FrameworkElement)window.Content;
        // Scrolling windows: render the whole page, not just the part that fits on screen.
        if (element is System.Windows.Controls.ScrollViewer { Content: FrameworkElement page }) element = page;
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        if (includeMargin)
        {
            // Render the whole window (margin + drop shadow) instead of just the content.
            var root = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetChild(window, 0);
            element = root;
            width = (int)Math.Ceiling(root.ActualWidth);
            height = (int)Math.Ceiling(root.ActualHeight);
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (background != Colors.Transparent)
                dc.DrawRectangle(new SolidColorBrush(background ?? Color.FromRgb(0x2B, 0x2B, 0x30)), null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
