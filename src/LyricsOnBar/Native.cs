using System.Runtime.InteropServices;
using System.Text;

namespace LyricsOnBar;

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
    public override readonly string ToString() => $"{Left},{Top},{Right},{Bottom}";
}

/// <summary>One monitor and the taskbar on it (in physical pixels).</summary>
public sealed record TaskbarInfo(
    IntPtr Monitor,
    bool IsPrimary,
    RECT MonitorRect,
    RECT TaskbarRect,
    RECT? TrayRect,
    double Scale,
    string DisplayId = "")
{
    public bool IsHorizontal => TaskbarRect.Width >= TaskbarRect.Height;
    public string Key => $"{MonitorRect.Left},{MonitorRect.Top},{MonitorRect.Width}x{MonitorRect.Height}";
}

internal static partial class Native
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x80;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_TOPMOST = 0x8;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT = 0;

    public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindow(string? className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll")]
    public static partial short GetAsyncKeyState(int key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(IntPtr hwnd);

    public struct POINT { public int X, Y; }

    /// <summary>True while the left, right or middle mouse button is held.</summary>
    public static bool AnyMouseButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetShellWindow();

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnhookWinEvent(IntPtr hook);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(IntPtr hwnd, int id);

    public static void MakeToolWindow(IntPtr hwnd)
    {
        var style = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        style |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    public static void PlaceTopmost(IntPtr hwnd, int x, int y, int width, int height) =>
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER);

    public static void BringTopmost(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

    public static string ClassOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static double ScaleOf(IntPtr monitor) =>
        GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;

    /// <summary>All visible taskbars, primary first.</summary>
    public static List<TaskbarInfo> GetTaskbars()
    {
        var bars = new List<TaskbarInfo>();
        var primary = FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            RECT? tray = null;
            var notify = FindWindowEx(primary, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero && GetWindowRect(notify, out var trayRect) && trayRect.Width > 0)
            {
                tray = trayRect;
            }

            if (Describe(primary, tray, isPrimary: true) is { } info) bars.Add(info);
        }

        EnumWindows((hwnd, _) =>
        {
            if (ClassOf(hwnd) == "Shell_SecondaryTrayWnd" && Describe(hwnd, null, isPrimary: false) is { } info)
            {
                bars.Add(info);
            }

            return true;
        }, IntPtr.Zero);
        return bars;
    }

    private static TaskbarInfo? Describe(IntPtr taskbar, RECT? tray, bool isPrimary)
    {
        if (!GetWindowRect(taskbar, out var rect) || rect.Width <= 0 || rect.Height <= 0) return null;
        var monitor = MonitorFromWindow(taskbar, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return null;

        // Clip to the monitor: an auto-hidden taskbar may sit partly off-screen.
        var clipped = new RECT
        {
            Left = Math.Max(rect.Left, info.rcMonitor.Left),
            Top = Math.Max(rect.Top, info.rcMonitor.Top),
            Right = Math.Min(rect.Right, info.rcMonitor.Right),
            Bottom = Math.Min(rect.Bottom, info.rcMonitor.Bottom)
        };
        if (clipped.Width <= 0 || clipped.Height <= 0) return null;
        return new TaskbarInfo(monitor, isPrimary, info.rcMonitor, clipped, tray, ScaleOf(monitor));
    }

    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr hwnd, uint cmd);
    private const uint GW_HWNDPREV = 3;

    /// <summary>True when a taskbar window sits above <paramref name="hwnd"/> in the z-order (it would hide us).</summary>
    public static bool IsBelowTaskbar(IntPtr hwnd)
    {
        var h = hwnd;
        for (var i = 0; i < 64; i++) // only the few topmost windows lie above us; cap the walk anyway
        {
            h = GetWindow(h, GW_HWNDPREV);
            if (h == IntPtr.Zero) return false;
            if (ClassOf(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
        }
        return false;
    }

    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
        "TextInputHost", "LockApp", "Widgets", "WidgetBoard", "PeopleExperienceHost"
    };

    private static bool IsShellProcess(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;
            if (pid == Environment.ProcessId) return true;
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return ShellProcesses.Contains(p.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when the foreground window covers its whole monitor (games, videos, presentations).</summary>
    public static bool IsFullscreenOn(IntPtr monitor)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow() || fg == GetDesktopWindow()) return false;
        var cls = ClassOf(fg);
        if (cls is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        // Windows' own flyouts (quick settings, notifications, Start, search, Alt+Tab, emoji panel) sit on
        // invisible full-screen windows; they are not fullscreen apps.
        if (IsShellProcess(fg)) return false;
        if (((long)GetWindowLongPtr(fg, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return false;
        if (MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST) != monitor) return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info) || !GetWindowRect(fg, out var r)) return false;
        return r.Left <= info.rcMonitor.Left && r.Top <= info.rcMonitor.Top &&
               r.Right >= info.rcMonitor.Right && r.Bottom >= info.rcMonitor.Bottom;
    }
}
