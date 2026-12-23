using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace FluentSend.Desktop.Services;

internal sealed record UserSettings(
    bool CloseToTray = true,
    bool MinimizeToTray = true,
    bool ShowRestingBar = true,
    FloatingVoiceBarLocation? FloatingBarPlacement = null,
    string PreferredLanguage = "Original")
{
    internal static UserSettings Default { get; } = new();
}

/// <summary>
/// Persists user preferences as atomic JSON under LocalAppData\FluentSend\settings.json.
/// Migrates legacy HKCU\Software\FluentSend\Windows values on first load.
/// </summary>
internal sealed class UserSettingsStore
{
    private const string LegacyKeyPath = @"Software\FluentSend\Windows";
    private const string LegacyBarValue = "FloatingVoiceBarPlacement";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;
    private readonly bool _migrateRegistry;
    private readonly Lock _gate = new();

    public UserSettingsStore(string? directory = null, bool migrateRegistry = true)
    {
        directory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentSend");
        _path = Path.Combine(directory, "settings.json");
        _migrateRegistry = migrateRegistry;
    }

    internal string FilePath => _path;

    public UserSettings Load()
    {
        lock (_gate) return LoadUnsafe();
    }

    public void Save(UserSettings settings)
    {
        lock (_gate) SaveUnsafe(Sanitize(settings));
    }

    public void Update(Func<UserSettings, UserSettings> transform)
    {
        lock (_gate)
        {
            var current = LoadUnsafe();
            SaveUnsafe(Sanitize(transform(current)));
        }
    }

    private UserSettings LoadUnsafe()
    {
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                var loaded = JsonSerializer.Deserialize<UserSettings>(json, JsonOptions);
                return Sanitize(loaded);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return UserSettings.Default;
        }

        if (!_migrateRegistry) return UserSettings.Default;

        var migrated = LoadLegacyRegistry();
        if (migrated != UserSettings.Default)
            SaveUnsafe(migrated);
        return migrated;
    }

    private void SaveUnsafe(UserSettings settings)
    {
        var pending = _path + ".new";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
            using (var stream = File.Create(pending))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(pending)) File.Delete(pending); } catch { }
        }
    }

    private static UserSettings Sanitize(UserSettings? settings)
    {
        if (settings is null) return UserSettings.Default;
        var placement = settings.FloatingBarPlacement is { } bar &&
                        Enum.IsDefined(bar.Dock) &&
                        bar.X is >= 0 and <= 1 && bar.Y is >= 0 and <= 1
            ? bar
            : null;
        var language = string.IsNullOrWhiteSpace(settings.PreferredLanguage) ? "Original" : settings.PreferredLanguage.Trim();
        return settings with { FloatingBarPlacement = placement, PreferredLanguage = language };
    }

    private static UserSettings LoadLegacyRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyKeyPath);
            if (key is null) return UserSettings.Default;
            var close = key.GetValue(nameof(BackgroundPreferences.CloseToTray)) is not 0;
            var minimize = key.GetValue(nameof(BackgroundPreferences.MinimizeToTray)) is not 0;
            var resting = key.GetValue(nameof(BackgroundPreferences.ShowRestingBar)) is not 0;
            var bar = FloatingVoiceBarLocation.Parse(key.GetValue(LegacyBarValue) as string);
            return new(close, minimize, resting, bar == FloatingVoiceBarLocation.Default ? null : bar);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return UserSettings.Default;
        }
    }
}
