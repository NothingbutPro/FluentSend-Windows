using System.Text.Json;

namespace FluentSend.Core.Configuration;

public sealed record BackendSettings(Uri? DevelopmentUrl, string? Error)
{
    public static BackendSettings Load(string json, string? environmentOverride = null)
    {
        string? value;
        try
        {
            using var document = JsonDocument.Parse(json);
            value = environmentOverride ?? (document.RootElement.TryGetProperty("DevelopmentBackendUrl", out var property)
                ? property.GetString() : null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new(null, "Development configuration is invalid. Check appsettings.json; mock mode is still available.");
        }
        if (string.IsNullOrWhiteSpace(value)) return new(null, null);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
            return new(null, "Use HTTPS, or HTTP on loopback, without credentials, query parameters or fragments. No backend connection was made.");
        return new(url, null);
    }
}
