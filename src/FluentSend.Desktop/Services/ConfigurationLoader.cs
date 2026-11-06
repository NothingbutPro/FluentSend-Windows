using System.IO;
using System.Text.Json;
using FluentSend.Core.Configuration;

namespace FluentSend.Desktop.Services;

internal static class ConfigurationLoader
{
    public static (BackendSettings Backend, SelectionShortcut? Shortcut) Load()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            var json = File.Exists(path) ? File.ReadAllText(path) : "{}";
            var backend = BackendSettings.Load(json, Environment.GetEnvironmentVariable("FLUENTSEND_DEV_BACKEND_URL"));
            return (backend, LoadShortcut(json));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (new(null, "Development configuration could not be read. Mock rewriting is still available."), null);
        }
    }

    private static SelectionShortcut? LoadShortcut(string json)
    {
        try
        {
            using var settings = JsonDocument.Parse(json);
            if (settings.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!settings.RootElement.TryGetProperty("SelectionShortcut", out var shortcut))
                return SelectionShortcut.Parse(null);
            return shortcut.ValueKind == JsonValueKind.String ? SelectionShortcut.Parse(shortcut.GetString()) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
