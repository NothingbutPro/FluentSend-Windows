using Microsoft.Win32;

namespace FluentSend.Desktop.Services;

/// <summary>
/// Manages optional Windows startup via HKCU Run registry key. Disabled by default.
/// </summary>
public static class WindowsStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "FluentSend";
    private const string LegacyAppValueName = "Voxora";

    public static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppValueName) is not null || key?.GetValue(LegacyAppValueName) is not null;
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
