using FluentSend.Core.Authentication;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.ViewModels;

/// <summary>
/// Presentation logic for account pairing status, shared credits, and redacted error formatting.
/// </summary>
internal sealed class AccountViewModel(WindowsSessionClient? session, string? sessionError)
{
    public string InitialPairingReason => sessionError ?? (session switch
    {
        null => "Configure the backend URL in Settings before pairing.",
        { HasSession: true } => "This PC is paired. Live rewrites use your account’s shared credits.",
        _ => "Scan from the signed-in app on your primary Android device."
    });

    public static string HeadingFor(WindowsSessionStatus status, bool checkingAccount, bool disconnected)
        => checkingAccount && !disconnected ? "Checking account…" : status switch
        {
            WindowsSessionStatus.Active => "Connected",
            WindowsSessionStatus.PendingValidation => "Account status unknown",
            WindowsSessionStatus.Unavailable => "Can’t verify connection",
            WindowsSessionStatus.RePairRequired => "Disconnected",
            _ => "Pair this PC"
        };

    public static string? ReasonFor(WindowsSessionStatus status, bool isPairing)
        => isPairing || status == WindowsSessionStatus.Unpaired ? null : status switch
        {
            WindowsSessionStatus.Active => "This PC is connected. Live rewrites use your account’s shared credits.",
            WindowsSessionStatus.PendingValidation => "This PC has a protected credential. Checking with the server confirms its status.",
            WindowsSessionStatus.Unavailable => "The server could not confirm your session. Your saved session is still available. Check your connection and try again.",
            WindowsSessionStatus.RePairRequired => "The server disconnected this PC or its session expired. Pair again to use live features.",
            _ => null
        };

    public static string CreditsLabel(int? credits)
        => credits is int value ? $"Shared credits remaining at last request: {value:N0}" : "";

    public static string PairingProgressMessage(PairingProgress progress) => progress switch
    {
        PairingProgress.Connecting => "Connecting to backend…",
        PairingProgress.WaitingForApproval => "Waiting for Android approval. Scan the QR and compare the confirmation codes.",
        PairingProgress.ConnectionLost => "Connection lost. Reconnecting while this QR is valid…",
        PairingProgress.Approved => "Approved on Android. Saving this PC’s session…",
        _ => ""
    };

    public static string FormatDiagnostic(BackendFailure failure)
    {
        var status = failure.HttpStatus is int code ? $"HTTP {code}" : "No HTTP response";
        return $"Last backend error · {failure.Method} {failure.EndpointPath} · {status} · {failure.ErrorCode} · {failure.ElapsedMilliseconds} ms";
    }
}
