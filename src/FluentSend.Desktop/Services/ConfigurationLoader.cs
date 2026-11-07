using System.IO;
using System.Text.Json;
using FluentSend.Core.Configuration;

namespace FluentSend.Desktop.Services;

internal sealed record VoiceDesktopOptions(SelectionShortcut? Shortcut, bool StopToTranscribe, bool EnableAccuracyQa);

internal static class ConfigurationLoader
{
    public static (BackendSettings Backend, SelectionShortcut? Shortcut, VoiceDesktopOptions Voice) Load()
        => Load(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("FLUENTSEND_DEV_BACKEND_URL"));

    internal static (BackendSettings Backend, SelectionShortcut? Shortcut, VoiceDesktopOptions Voice) Load(
        string directory, string? environmentOverride)
    {
        try
        {
            var path = Path.Combine(directory, "appsettings.json");
            string json;
            try { json = File.ReadAllText(path); }
            catch (FileNotFoundException) { json = ReadDefaults(); }
            catch (DirectoryNotFoundException) { json = ReadDefaults(); }
            var backend = BackendSettings.Load(json, environmentOverride);
            var (rewrite, voice) = ParseOptions(json);
            return (backend, rewrite, voice);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (new(null, "Development configuration could not be read. Mock rewriting is still available."),
                null, new(null, false, false));
        }
    }

    private static string ReadDefaults()
    {
        using var stream = typeof(ConfigurationLoader).Assembly.GetManifestResourceStream("FluentSend.DefaultAppSettings.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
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
