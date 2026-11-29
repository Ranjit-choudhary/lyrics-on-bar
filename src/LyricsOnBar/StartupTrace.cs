using System.Diagnostics;

namespace LyricsOnBar;

/// <summary>Startup timing, written only when LYRICSONBAR_TRACE names a file. Costs nothing otherwise.</summary>
internal static class StartupTrace
{
    private static readonly string? Path = Environment.GetEnvironmentVariable("LYRICSONBAR_TRACE");

    public static void Mark(string step)
    {
        if (Path is null) return;
        try
        {
            var since = DateTime.Now - Process.GetCurrentProcess().StartTime;
            System.IO.File.AppendAllText(Path, $"{since.TotalMilliseconds,7:0} ms  {step}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
