using System.IO;
using Microsoft.Win32;

namespace LyricsOnBar;

/// <summary>Start-with-Windows (per user, no admin) and the desktop shortcut.</summary>
internal static class SystemIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "LyricsOnBar";

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "LyricsOnBar.exe");

    public static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled) key.SetValue(RunValue, $"\"{ExePath}\" --startup");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
        catch
        {
            // Policy-locked machines: leave as is.
        }
    }

    public static bool IsStartWithWindowsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string value &&
               value.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes the startup entry and shortcut left by the app's earlier name ("LyricBar").</summary>
    public static void MigrateFromOldName()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key.GetValue("LyricBar") is not null)
            {
                key.DeleteValue("LyricBar", throwOnMissingValue: false);
                SettingsStore.Update(s => s.StartWithWindows = true);
            }

            var oldShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LyricBar.lnk");
            if (File.Exists(oldShortcut))
            {
                File.Delete(oldShortcut);
                SettingsStore.Update(s => s.CreatedDesktopShortcut = false);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Lyrics on Bar.lnk");

    /// <summary>If the desktop shortcut exists but points at an old copy of the app, point it here.</summary>
    public static void RepairDesktopShortcut()
    {
        try
        {
            if (!File.Exists(DesktopShortcutPath)) return;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(DesktopShortcutPath);
            if (!string.Equals((string)link.TargetPath, ExePath, StringComparison.OrdinalIgnoreCase)) CreateDesktopShortcut();
        }
        catch
        {
            // Best effort.
        }
    }

    public static bool CreateDesktopShortcut()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return false;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(DesktopShortcutPath);
            link.TargetPath = ExePath;
            link.WorkingDirectory = Path.GetDirectoryName(ExePath);
            link.IconLocation = $"{ExePath},0";
            link.Description = "Lyrics on Bar – synced lyrics in your taskbar";
            link.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
