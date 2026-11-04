using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class RewriteViewModelTests
{
    private sealed class Clipboard : IClipboardService
    {
        public List<string> Writes { get; } = [];
        public bool Fail { get; set; }
        public void SetText(string text)
        {
            if (Fail) throw new System.Runtime.InteropServices.ExternalException("Clipboard unavailable");
            Writes.Add(text);
        }
    }

    // Only the asynchronous service boundary is controlled; the real presentation state is exercised.
    private sealed class PendingService : IRewriteService
    {
        public TaskCompletionSource<RewriteResult> Completion { get; } = new();
        public int Calls { get; private set; }
        public Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Completion.Task; // Deliberately ignores cancellation to exercise stale-response safety.
        }
    }

    [Fact]
    public async Task Rewrite_cannot_submit_empty_or_oversized_input()
    {
        var service = new PendingService();
        var vm = new RewriteViewModel(service, new Clipboard());
        await vm.RewriteAsync();
        Assert.Equal(0, service.Calls);
        Assert.False(vm.CanRewrite);
        vm.InputText = new('a', 10_001);
        Assert.False(vm.CanRewrite);
        await vm.RewriteAsync();
        Assert.Equal(0, service.Calls);
        Assert.Equal(RewriteState.Error, vm.State);
    }

    [Fact]
    public async Task Busy_prevents_duplicate_requests_and_copy_requires_explicit_action()
    {
        var service = new PendingService();
        var clipboard = new Clipboard();
        var vm = new RewriteViewModel(service, clipboard) { InputText = "hello" };
        var running = vm.RewriteAsync();
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanRewrite);
        Assert.False(vm.CanCopy);
        await vm.RewriteAsync();
        Assert.Equal(1, service.Calls);
        service.Completion.SetResult(new("Hello.", true));
        await running;
        Assert.Equal(RewriteState.Success, vm.State);
        Assert.True(vm.CanCopy);
        Assert.Equal("Hello.", vm.OutputText);
        Assert.Empty(clipboard.Writes);
        vm.Copy();
        Assert.Equal(new[] { "Hello." }, clipboard.Writes);
    }

    [Fact]
    public async Task Edits_during_request_invalidate_late_response()
    {
        var service = new PendingService();
        var vm = new RewriteViewModel(service, new Clipboard()) { InputText = "old" };
        var running = vm.RewriteAsync();
        vm.InputText = "new";
        service.Completion.SetResult(new("Old.", true));
        await running;
        Assert.Empty(vm.OutputText);
        Assert.False(vm.CanCopy);
        Assert.False(vm.IsBusy);
        Assert.True(vm.CanRewrite);
    }

    [Fact]
    public async Task Tone_change_invalidates_a_previously_successful_result()
    {
        var clipboard = new Clipboard();
        var vm = new RewriteViewModel(new MockRewriteService(new() { Delay = TimeSpan.Zero }), clipboard) { InputText = "hello" };
        await vm.RewriteAsync();
        vm.SelectedTone = RewriteTone.Friendly;
        vm.Copy();
        Assert.Empty(vm.OutputText);
        Assert.Empty(clipboard.Writes);
        Assert.False(vm.CanCopy);
    }

    [Fact]
    public async Task Cancel_discards_even_uncancellable_service_results()
    {
        var service = new PendingService();
        var vm = new RewriteViewModel(service, new Clipboard()) { InputText = "draft" };
        var running = vm.RewriteAsync();
        vm.Cancel();
        Assert.False(vm.IsBusy);
        Assert.Equal(RewriteState.Cancelled, vm.State);
        service.Completion.SetResult(new("Late output.", true));
        await running;
        Assert.Empty(vm.OutputText);
        Assert.False(vm.CanCopy);
    }

    [Fact]
    public async Task Errors_preserve_input_and_allow_recovery()
    {
        var options = new MockRewriteOptions { Delay = TimeSpan.Zero, SimulateFailure = true };
        var vm = new RewriteViewModel(new MockRewriteService(options), new Clipboard()) { InputText = "draft" };
        await vm.RewriteAsync();
        Assert.Equal(RewriteState.Error, vm.State);
        Assert.Equal("draft", vm.InputText);
        Assert.True(vm.CanRewrite);
        options.SimulateFailure = false;
        await vm.RewriteAsync();
        Assert.Equal(RewriteState.Success, vm.State);
    }

    [Fact]
    public async Task Clipboard_failure_preserves_result_and_can_be_retried()
    {
        var clipboard = new Clipboard { Fail = true };
        var vm = new RewriteViewModel(new MockRewriteService(new() { Delay = TimeSpan.Zero }), clipboard) { InputText = "hello" };
        await vm.RewriteAsync();
        vm.Copy();
        Assert.Equal("Hello.", vm.OutputText);
        Assert.True(vm.CanCopy);
        Assert.Contains("clipboard", vm.Message, StringComparison.OrdinalIgnoreCase);
        clipboard.Fail = false;
        vm.Copy();
        Assert.Single(clipboard.Writes);
    }

    [Fact]
    public async Task Clear_erases_result_without_touching_clipboard()
    {
        var clipboard = new Clipboard();
        var vm = new RewriteViewModel(new MockRewriteService(new() { Delay = TimeSpan.Zero }), clipboard) { InputText = "hello" };
        await vm.RewriteAsync();
        vm.Clear();
        Assert.Empty(vm.InputText);
        Assert.Empty(vm.OutputText);
        Assert.False(vm.CanCopy);
        Assert.Empty(clipboard.Writes);
    }
}
