using System.Reflection;

namespace FluentSend.Desktop.Services;

internal static class BuildInfo
{
    private static readonly Assembly Assembly = typeof(BuildInfo).Assembly;
    internal static string Version { get; } = Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    internal static string InformationalVersion { get; } =
        Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Version;
}
