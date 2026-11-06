using System.Text.RegularExpressions;

namespace FluentSend.Core.Rewrite;

/// <summary>Deterministic local demo; no AI inference or network access.</summary>
public sealed class MockRewriteService(MockRewriteOptions options) : IRewriteService
{
    public async Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > RewriteLimits.MaxInputLength)
            throw new ArgumentException("Enter between 1 and 10,000 characters.", nameof(request));
        if (!Enum.IsDefined(request.Tone)) throw new ArgumentOutOfRangeException(nameof(request));

        // Snapshot the scenario so changing the demo switch cannot alter an in-flight request.
        var fail = options.SimulateFailure;
        await Task.Delay(options.Delay, cancellationToken);
        if (fail) throw new InvalidOperationException("Simulated mock failure.");

        var text = request.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        text = Regex.Replace(text, @"[^\S\n]+", " ");
        text = string.Join('\n', text.Split('\n').Select(line => line.Trim()));
        switch (request.Tone)
        {
            case RewriteTone.Professional:
                text = Regex.Replace(text, @"^(hey|hi)[,!]?\s+", "Hello, ", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"\bcan you\b", "could you", RegexOptions.IgnoreCase);
                break;
            case RewriteTone.Friendly:
                text = Regex.Replace(text, @"^(hey|hello|hi)[,!]?\s+", "", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"^can you\b", "Could you", RegexOptions.IgnoreCase);
                text = "Hi! " + text;
                break;
            case RewriteTone.Concise:
                text = Regex.Replace(text, @"^(hey|hello|hi)[,!]?\s+", "", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"^(can|could) you\s+", "Please ", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"^I just wanted to\s+", "", RegexOptions.IgnoreCase);
                break;
        }
        if (text.Length == 0) text = request.Text.Trim();
        text = char.ToUpperInvariant(text[0]) + text[1..];
        if (!".!?…".Contains(text[^1])) text += ".";
        if (!string.IsNullOrWhiteSpace(request.Language) && !request.Language.Equals("Original", StringComparison.OrdinalIgnoreCase) && !request.Language.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            text = $"[{request.Language}] " + text;
        }
        return new(text, IsMock: true);
    }
}
