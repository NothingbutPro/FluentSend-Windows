namespace FluentSend.Core.Rewrite;

/// <summary>No transport exists until a reviewed secure pairing contract is available.</summary>
public sealed class DisabledLiveRewriteApiClient : ILiveRewriteApiClient
{
    public bool IsEnabled => false;
    public Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken cancellationToken = default)
        => Task.FromException<RewriteResult>(new NotSupportedException("Live rewrite is disabled until the secure pairing contract is available."));
}
