using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskbarLyrics.Core.Models;

namespace LyricsOnBar;

/// <summary>Developer aid: `LyricsOnBar.exe --snapshot <folder>` renders the UI off-screen to PNGs and exits.</summary>
internal static class Snapshot
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        ((App)Application.Current).DetectDisplaysOnly();
        var track = new TrackInfo("Spotify|Tum Hi Ho|Arijit Singh", "Tum Hi Ho", "Arijit Singh", "Aashiqui 2", "Spotify", TimeSpan.FromSeconds(262));
        var playing = new NowPlaying(track, true, TimeSpan.FromSeconds(83), DateTimeOffset.UtcNow, null, "Spotify");
        var doc = new LyricDocument(
        [
            new LyricLine(TimeSpan.FromSeconds(70), "hum tere bin ab reh nahin sakte"),
            new LyricLine(TimeSpan.FromSeconds(78), "tere bina kya wajood mera"),
            new LyricLine(TimeSpan.FromSeconds(86), "tujhse juda gar ho jaayenge"),
            new LyricLine(TimeSpan.FromSeconds(93), "to khud se hi ho jaayenge judaa"),
            new LyricLine(TimeSpan.FromSeconds(100), "kyunki tum hi ho")
        ]);

        var hover = new HoverPanel { Left = -20000, Top = -20000 };
        hover.Show();
        hover.Update(playing, doc, 1, "LRCLIB", 250, searching: false);
        Save(hover, Path.Combine(folder, "hover.png"));
        hover.Close();

        var widget = new WidgetWindow { Left = -20000, Top = -20000 };
        widget.Show(new LyricView("tere bina kya wajood mera", "tujhse juda gar ho jaayenge", null, false));
        Save(widget, Path.Combine(folder, "widget.png"), background: Color.FromRgb(0x20, 0x20, 0x24));
        widget.Close();

        var settings = new SettingsWindow { Left = -20000, Top = -20000, Height = 2600 };
        settings.Show();
        settings.SetNowPlaying(playing, "LRCLIB", false);
        Save(settings, Path.Combine(folder, "settings.png"));
        settings.Close();
    }

    private static void Save(Window window, string path, Color? background = null)
    {
        window.UpdateLayout();
        var element = (FrameworkElement)window.Content;
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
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
