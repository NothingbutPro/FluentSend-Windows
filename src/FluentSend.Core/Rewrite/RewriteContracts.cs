namespace FluentSend.Core.Rewrite;

public enum RewriteTone { Neutral, Professional, Friendly, Concise }
public sealed record RewriteRequest(string Text, RewriteTone Tone);
public sealed record RewriteResult(string Text, bool IsMock);

public interface IRewriteService
{
    Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken cancellationToken = default);
}

public interface ILiveRewriteApiClient : IRewriteService
{
    bool IsEnabled { get; }
}

// Local demonstration controls. Never part of a backend request.
public sealed class MockRewriteOptions
{
    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(900);
    public bool SimulateFailure { get; set; }
}

public static class RewriteLimits
{
    public const int MaxInputLength = 10_000;
}
