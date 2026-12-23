using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.ViewModels;

/// <summary>
/// Shell presentation metadata (active shortcut copy for Home/sidebar, build labels).
/// </summary>
internal sealed class MainShellViewModel(SelectionShortcut? selectionShortcut, VoiceDesktopOptions? voiceOptions)
{
    public string BuildLabel => $"FluentSend Windows {BuildInfo.Version}";
    public string BuildDetails => $"Build {BuildInfo.InformationalVersion}";

    public string QuickRewriteButtonText(string? activeDisplayName = null)
    {
        var name = activeDisplayName ?? selectionShortcut?.DisplayName;
        return string.IsNullOrWhiteSpace(name) ? "Quick Rewrite" : $"Quick Rewrite ({name})";
    }

    public string BackgroundCardDescription(string? activeDisplayName = null)
    {
        var name = activeDisplayName ?? selectionShortcut?.DisplayName;
        return string.IsNullOrWhiteSpace(name)
            ? "Runs quietly in the tray. Open Quick Rewrite from the sidebar or tray menu."
            : $"Runs quietly in the tray. Press {name} in any editor for instant rewrite.";
    }

    public string VoiceShortcutHint => voiceOptions?.Shortcut is { } s
        ? $"Press {s.DisplayName} to start or stop dictation from any editor."
        : "Configure VoiceShortcut in appsettings.json to enable global dictation.";
}
