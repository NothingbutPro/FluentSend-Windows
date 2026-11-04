using FluentSend.Core.Authentication;
using FluentSend.Core.Configuration;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class ServiceBoundaryTests
{
    private static MockRewriteService Mock(bool fail = false) => new(new() { Delay = TimeSpan.Zero, SimulateFailure = fail });

    [Fact]
    public async Task Mock_preserves_subject_and_marks_output_as_mock()
    {
        var result = await Mock().RewriteAsync(new("  hey,   can you send the draft  ", RewriteTone.Professional));
        Assert.True(result.IsMock);
        Assert.Equal("Hello, could you send the draft.", result.Text);
    }

    [Theory]
    [InlineData(RewriteTone.Neutral, "Can you send the draft.")]
    [InlineData(RewriteTone.Friendly, "Hi! Could you send the draft.")]
    [InlineData(RewriteTone.Concise, "Please send the draft.")]
    public async Task Mock_applies_selected_tone(RewriteTone tone, string expected)
    {
        var result = await Mock().RewriteAsync(new("can you send the draft", tone));
        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public async Task Mock_preserves_paragraph_boundaries()
    {
        var result = await Mock().RewriteAsync(new("first paragraph\n\nsecond paragraph", RewriteTone.Neutral));
        Assert.Equal("First paragraph\n\nsecond paragraph.", result.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    public async Task Mock_rejects_empty_input(string text)
        => await Assert.ThrowsAsync<ArgumentException>(() => Mock().RewriteAsync(new(text, RewriteTone.Neutral)));

    [Fact]
    public async Task Mock_rejects_oversize_input()
        => await Assert.ThrowsAsync<ArgumentException>(() => Mock().RewriteAsync(new(new('a', 10_001), RewriteTone.Neutral)));

    [Fact]
    public async Task Mock_rejects_unknown_tone()
        => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Mock().RewriteAsync(new("text", (RewriteTone)900)));

    [Fact]
    public async Task Mock_honors_cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Mock().RewriteAsync(new("text", RewriteTone.Neutral), cancellation.Token));
    }

    [Fact]
    public async Task Mock_failure_is_recoverable()
    {
        var settings = new MockRewriteOptions { Delay = TimeSpan.Zero, SimulateFailure = true };
        var service = new MockRewriteService(settings);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RewriteAsync(new("draft", RewriteTone.Neutral)));
        settings.SimulateFailure = false;
        Assert.Equal("Draft.", (await service.RewriteAsync(new("draft", RewriteTone.Neutral))).Text);
    }

    [Fact]
    public async Task Live_client_fails_closed_even_for_valid_input()
    {
        var client = new DisabledLiveRewriteApiClient();
        Assert.False(client.IsEnabled);
        await Assert.ThrowsAsync<NotSupportedException>(() => client.RewriteAsync(new("private text", RewriteTone.Neutral)));
    }

    [Fact]
    public void Pairing_is_unavailable_without_contract()
    {
        var availability = new UnavailableAuthenticationService().GetPairingAvailability();
        Assert.False(availability.CanPair);
        Assert.Contains("contract", availability.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("https://dev.example.test", true)]
    [InlineData("http://localhost:5080", true)]
    [InlineData("http://127.0.0.1:5080", true)]
    [InlineData("http://[::1]:5080", true)]
    [InlineData("http://dev.example.test", false)]
    [InlineData("https://user:secret@example.test", false)]
    [InlineData("https://example.test/?token=secret", false)]
    [InlineData("https://example.test/#secret", false)]
    [InlineData("file:///C:/temp", false)]
    [InlineData("not a url", false)]
    public void Config_validates_transport_and_rejects_embedded_credentials(string url, bool valid)
    {
        var config = BackendSettings.Load(System.Text.Json.JsonSerializer.Serialize(new { DevelopmentBackendUrl = url }));
        Assert.Equal(valid, config.DevelopmentUrl is not null);
        Assert.Equal(valid, config.Error is null);
        if (!valid) Assert.DoesNotContain("secret", config.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Invalid_json_is_recoverable_and_override_takes_precedence()
    {
        Assert.NotNull(BackendSettings.Load("{").Error);
        var settings = BackendSettings.Load("{\"DevelopmentBackendUrl\":\"http://localhost:5080\"}", "https://override.example.test");
        Assert.Equal("https://override.example.test/", settings.DevelopmentUrl?.AbsoluteUri);
    }

    [Fact]
    public async Task Selection_adapter_never_captures_or_replaces()
    {
        var bridge = new DisabledSelectionBridge();
        Assert.False(bridge.IsEnabled);
        await Assert.ThrowsAsync<NotSupportedException>(() => bridge.CaptureOnExplicitInvocationAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => bridge.ReplaceReviewedSelectionAsync(Snapshot(), "new text"));
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);
    private static SelectionSnapshot Snapshot() => new(new(42, "editor", FieldSafety.PlainText, true), "selected", Now);

    [Fact]
    public void Selection_policy_requires_explicit_capture_into_known_editable_plain_text()
    {
        var target = Snapshot().Target;
        Assert.True(SelectionSafetyPolicy.MayCapture(target, true));
        Assert.False(SelectionSafetyPolicy.MayCapture(target, false));
        Assert.False(SelectionSafetyPolicy.MayCapture(target with { Safety = FieldSafety.Password }, true));
        Assert.False(SelectionSafetyPolicy.MayCapture(target with { Safety = FieldSafety.Unknown }, true));
        Assert.False(SelectionSafetyPolicy.MayCapture(target with { IsEditable = false }, true));
    }

    [Fact]
    public void Replacement_requires_review_fresh_capture_and_same_target_and_text()
    {
        var original = Snapshot();
        Assert.True(SelectionSafetyPolicy.MayReplace(original, original, true, true, Now));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original, false, true, Now));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original, true, false, Now));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original, true, true, Now.AddMinutes(3)));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original with { Text = "different" }, true, true, Now));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original with { Target = original.Target with { ProcessId = 43 } }, true, true, Now));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original with { Target = original.Target with { Safety = FieldSafety.Password } }, true, true, Now));
        Assert.False(SelectionSafetyPolicy.MayReplace(original, original, true, true, Now.AddSeconds(-1)));
    }
}
