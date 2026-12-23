using Microsoft.Win32;

namespace FluentSend.Desktop.Services;

/// <summary>
/// Manages optional Windows startup via HKCU Run registry key. Disabled by default.
/// </summary>
public static class WindowsStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppValueName = "FluentSend";
    private const string LegacyAppValueName = "Voxora";

    internal static bool IsApprovedFlag(byte[]? raw) => raw is not { Length: > 0 } || (raw[0] & 0x01) == 0;

    public static bool IsStartupEnabled()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var hasCurrent = runKey?.GetValue(AppValueName) is not null;
            var hasLegacy = runKey?.GetValue(LegacyAppValueName) is not null;
            if (!hasCurrent && !hasLegacy) return false;

            using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, false);
            var entryName = hasCurrent ? AppValueName : LegacyAppValueName;
            var approvedBytes = approvedKey?.GetValue(entryName) as byte[];
            return IsApprovedFlag(approvedBytes);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (enabled)
            {
                var exePath = Environment.ProcessPath ?? Environment.GetCommandLineArgs()[0];
                key.SetValue(AppValueName, $"\"{exePath}\" --background");
                using var approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedKeyPath);
                approvedKey.DeleteValue(AppValueName, false);
                approvedKey.DeleteValue(LegacyAppValueName, false);
            }
            else
            {
                key.DeleteValue(AppValueName, false);
            }
            key.DeleteValue(LegacyAppValueName, false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
