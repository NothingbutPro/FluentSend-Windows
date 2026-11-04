using System.IO;
using FluentSend.Core.Configuration;

namespace FluentSend.Desktop.Services;

internal static class ConfigurationLoader
{
    public static BackendSettings Load()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            var json = File.Exists(path) ? File.ReadAllText(path) : "{}";
            return BackendSettings.Load(json, Environment.GetEnvironmentVariable("FLUENTSEND_DEV_BACKEND_URL"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(null, "Development configuration could not be read. Mock rewriting is still available.");
        }
    }
}
