using Microsoft.Win32;

namespace FluentSend.Desktop.Services;

/// <summary>
/// Manages optional Windows startup via HKCU Run registry key. Disabled by default.
/// </summary>
public static class WindowsStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "Voxora";

    public static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppValueName) is not null;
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
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key is null) return false;

            if (enabled)
            {
                var exePath = Environment.ProcessPath ?? Environment.GetCommandLineArgs()[0];
                key.SetValue(AppValueName, $"\"{exePath}\" --background");
            }
            else
            {
                key.DeleteValue(AppValueName, false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
