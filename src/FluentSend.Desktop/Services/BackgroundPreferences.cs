namespace FluentSend.Desktop.Services;

internal sealed record BackgroundPreferences(bool CloseToTray = true, bool MinimizeToTray = true, bool ShowRestingBar = true)
{
    internal static BackgroundPreferences Load(UserSettingsStore? store = null)
    {
        var settings = (store ?? new UserSettingsStore()).Load();
        return new(settings.CloseToTray, settings.MinimizeToTray, settings.ShowRestingBar);
    }

    internal void Save(UserSettingsStore? store = null)
    {
        (store ?? new UserSettingsStore()).Update(current => current with
        {
            CloseToTray = CloseToTray,
            MinimizeToTray = MinimizeToTray,
            ShowRestingBar = ShowRestingBar
        });
    }
}
