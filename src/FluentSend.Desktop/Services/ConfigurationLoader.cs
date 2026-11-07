using System.IO;
using System.Text.Json;
using FluentSend.Core.Configuration;

namespace FluentSend.Desktop.Services;

internal sealed record VoiceDesktopOptions(SelectionShortcut? Shortcut, bool StopToTranscribe, bool EnableAccuracyQa);

internal static class ConfigurationLoader
{
    public static (BackendSettings Backend, SelectionShortcut? Shortcut, VoiceDesktopOptions Voice) Load()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            var json = File.Exists(path) ? File.ReadAllText(path) : "{}";
            var backend = BackendSettings.Load(json, Environment.GetEnvironmentVariable("FLUENTSEND_DEV_BACKEND_URL"));
            var (rewrite, voice) = ParseOptions(json);
            return (backend, rewrite, voice);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (new(null, "Development configuration could not be read. Mock rewriting is still available."),
                null, new(null, false, false));
        }
    }

    internal static (SelectionShortcut? Rewrite, VoiceDesktopOptions Voice) ParseOptions(string json)
    {
        try
        {
            using var settings = JsonDocument.Parse(json);
            var root = settings.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, new(null, false, false));
            return (Shortcut("SelectionShortcut", null), new(Shortcut("VoiceShortcut", "Ctrl+Shift+F9"),
                Enabled("VoiceStopToTranscribe"), Enabled("EnableVoiceAccuracyQa")));

            SelectionShortcut? Shortcut(string key, string? fallback) =>
                root.TryGetProperty(key, out var value)
                    ? value.ValueKind == JsonValueKind.String ? SelectionShortcut.Parse(value.GetString()) : null
                    : SelectionShortcut.Parse(fallback);

            bool Enabled(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return (null, new(null, false, false));
        }
    }
}
