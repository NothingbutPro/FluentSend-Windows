using Microsoft.Win32;

namespace FluentSend.Desktop.Services;

internal sealed record BackgroundPreferences(bool CloseToTray = true, bool MinimizeToTray = true, bool ShowRestingBar = true)
{
    private const string KeyPath = @"Software\FluentSend\Windows";

    internal static BackgroundPreferences Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return new(Read(nameof(CloseToTray)), Read(nameof(MinimizeToTray)), Read(nameof(ShowRestingBar)));

            bool Read(string name) => key?.GetValue(name) is not 0;
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new();
        }
    }

    internal void Save()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(nameof(CloseToTray), CloseToTray ? 1 : 0);
            key.SetValue(nameof(MinimizeToTray), MinimizeToTray ? 1 : 0);
            key.SetValue(nameof(ShowRestingBar), ShowRestingBar ? 1 : 0);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }
}
