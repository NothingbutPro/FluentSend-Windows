using FluentSend.Core.Configuration;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.ViewModels;

/// <summary>
/// Presentation logic for Settings status strings, backend summary, and shortcut collision reporting.
/// </summary>
internal sealed class SettingsViewModel(
    BackendSettings settings,
    SelectionShortcut? selectionShortcut,
    VoiceDesktopOptions? voiceOptions)
{
    public string BackendUrlDisplay => settings.DevelopmentUrl?.AbsoluteUri ?? "Not configured";
    public string ConfigurationMessageText => settings.Error ?? "Pairing and live rewriting use this backend.";
    public bool HasConfigurationError => settings.Error is not null;

    public string FormatSelectionStatus(GlobalSelectionShortcut? hotkey)
    {
        if (hotkey is null || selectionShortcut is null)
            return "Global shortcut unavailable. Use Quick rewrite to open a draft and paste manually.";
        if (hotkey.IsPaused)
            return $"Global shortcut paused · {hotkey.ActiveShortcut?.DisplayName ?? selectionShortcut.DisplayName}";
        if (hotkey.HasCollision)
            return $"Shortcut conflict on {hotkey.RequestedShortcut.DisplayName}. Fell back to {hotkey.ActiveShortcut?.DisplayName}.";
        if (hotkey.IsRegistered)
            return $"Shortcut active · {hotkey.ActiveShortcut?.DisplayName}";
        return $"Could not register {selectionShortcut.DisplayName}. Use Quick rewrite or configure another shortcut.";
    }

    public string FormatVoiceShortcutStatus(GlobalSelectionShortcut? voiceHotkey)
    {
        var shortcut = voiceOptions?.Shortcut;
        if (shortcut is null)
            return "Voice shortcut disabled or invalid.";
        if (shortcut == selectionShortcut)
            return $"Voice shortcut conflicts with Quick Rewrite · {shortcut.DisplayName}";
        if (voiceHotkey?.IsPaused == true)
            return $"Voice shortcut paused · {shortcut.DisplayName}";
        if (voiceHotkey?.HasCollision == true)
            return $"Voice shortcut conflict on {shortcut.DisplayName}. Another app is using it.";
        if (voiceHotkey?.IsRegistered == true)
            return $"Voice shortcut active · {shortcut.DisplayName}";
        return $"Could not register the voice shortcut · {shortcut.DisplayName}. Choose a different shortcut.";
    }
}
