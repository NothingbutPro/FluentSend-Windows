namespace FluentSend.Core.Selection;

public enum FieldSafety { Unknown, PlainText, Password }
public sealed record SelectionTarget(int ProcessId, string ControlIdentity, FieldSafety Safety, bool IsEditable);
public sealed record SelectionSnapshot(SelectionTarget Target, string Text, DateTimeOffset CapturedAt);

/// <summary>
/// Future adapters must check metadata before reading text and revalidate target/selection
/// atomically before replacement. Never implement this via clipboard backup, copy or paste.
/// </summary>
public interface ISelectionBridge
{
    bool IsEnabled { get; }
    Task<SelectionSnapshot> CaptureOnExplicitInvocationAsync(CancellationToken cancellationToken = default);
    Task ReplaceReviewedSelectionAsync(SelectionSnapshot original, string reviewedText, CancellationToken cancellationToken = default);
}

public sealed class DisabledSelectionBridge : ISelectionBridge
{
    public bool IsEnabled => false;
    public Task<SelectionSnapshot> CaptureOnExplicitInvocationAsync(CancellationToken cancellationToken = default)
        => Task.FromException<SelectionSnapshot>(new NotSupportedException("Cross-app selection capture is not enabled in this MVP."));
    public Task ReplaceReviewedSelectionAsync(SelectionSnapshot original, string reviewedText, CancellationToken cancellationToken = default)
        => Task.FromException(new NotSupportedException("Cross-app replacement is not enabled in this MVP."));
}

public static class SelectionSafetyPolicy
{
    public static bool MayCapture(SelectionTarget target, bool explicitlyInvoked)
        => explicitlyInvoked && target.Safety == FieldSafety.PlainText && target.IsEditable
           && target.ProcessId > 0 && !string.IsNullOrWhiteSpace(target.ControlIdentity);

    public static bool MayReplace(SelectionSnapshot original, SelectionSnapshot current, bool reviewApproved, bool explicitlyRequested, DateTimeOffset now)
        => reviewApproved && explicitlyRequested
           && MayCapture(original.Target, true) && MayCapture(current.Target, true)
           && original.Target == current.Target && !string.IsNullOrEmpty(original.Text)
           && string.Equals(original.Text, current.Text, StringComparison.Ordinal)
           && now >= original.CapturedAt && now - original.CapturedAt <= TimeSpan.FromMinutes(2)
           && now >= current.CapturedAt && now - current.CapturedAt <= TimeSpan.FromMinutes(2);
}
