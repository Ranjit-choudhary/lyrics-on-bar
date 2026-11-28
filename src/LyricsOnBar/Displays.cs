using System.Runtime.InteropServices;

namespace LyricsOnBar;

/// <summary>A connected monitor, with the taskbar on it (if Windows shows one there).</summary>
public sealed record DisplayInfo(
    string Id,
    string GdiName,
    string FriendlyName,
    bool IsPrimary,
    bool IsBuiltIn,
    RECT Bounds,
    double Scale,
    TaskbarInfo? Taskbar)
{
    /// <summary>"Display 2 · SAMSUNG · 1920×1080 · main"</summary>
    public string Label(int number)
    {
        var name = IsBuiltIn ? "Built-in screen" : string.IsNullOrWhiteSpace(FriendlyName) ? "Monitor" : FriendlyName;
        var parts = new List<string> { $"Display {number}", name, $"{Bounds.Width}×{Bounds.Height}" };
        if (IsPrimary) parts.Add("main");
        return string.Join(" · ", parts);
    }
}

internal static class Displays
{
    /// <summary>All active monitors, left to right, each matched to its taskbar.</summary>
    public static List<DisplayInfo> Detect()
    {
        var names = ReadDisplayConfigNames();
        var taskbars = Native.GetTaskbars();
        var result = new List<DisplayInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var gdi = info.szDevice;
            names.TryGetValue(gdi, out var entry);
            var id = string.IsNullOrWhiteSpace(entry.Path) ? gdi : entry.Path;
            var taskbar = taskbars.FirstOrDefault(t => t.Monitor == monitor);
            result.Add(new DisplayInfo(
                id,
                gdi,
                entry.Friendly ?? string.Empty,
                (info.dwFlags & 1) != 0,
                entry.BuiltIn,
                info.rcMonitor,
                Native.ScaleOf(monitor),
                taskbar is null ? null : taskbar with { DisplayId = id }));
            return true;
        }, IntPtr.Zero);

        return result.OrderBy(d => d.Bounds.Left).ThenBy(d => d.Bounds.Top).ToList();
    }

    // ---------------- DisplayConfig: friendly monitor names + stable device paths ----------------

    private static Dictionary<string, (string? Friendly, string Path, bool BuiltIn)> ReadDisplayConfigNames()
    {
        var map = new Dictionary<string, (string?, string, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const uint QDC_ONLY_ACTIVE_PATHS = 2;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0) return map;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return map;

            for (var i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 1,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = path.sourceAdapterId,
                        id = path.sourceId
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0) continue;

                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 2,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetAdapterId,
                        id = path.targetId
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref target) != 0) continue;

                // Internal panels: eDP / LVDS / "internal" output technology.
                var builtIn = target.outputTechnology is 0x80000000 or 11 or 6;
                map[source.viewGdiDeviceName] = (target.monitorFriendlyDeviceName, target.monitorDevicePath, builtIn);
            }
        }
        catch
        {
            // Older drivers: fall back to GDI names only.
        }

        return map;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public LUID sourceAdapterId;
        public uint sourceId;
        public uint sourceModeInfoIdx;
        public uint sourceStatusFlags;
        public LUID targetAdapterId;
        public uint targetId;
        public uint targetModeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshNumerator;
        public uint refreshDenominator;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint targetStatusFlags;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths,
        ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topology);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME request);
}
