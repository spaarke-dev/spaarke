using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.DurableRuns;

/// <summary>
/// The runner core's heartbeat wrapper (spaarke-ai-platform-consolidation-r1 task 063b; design notes/task-063-design.md §1 "Fenced write",
/// review F1): the rules of intake's <c>WhileHeartbeatingAsync</c>, which task 063c makes delegate here. Time is a
/// <see cref="FakeTimeProvider"/>; each beat is observed through the refresh callback, never through a delay.
/// </summary>
public sealed class DurableRunHeartbeatTests
{
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
    private readonly SemaphoreSlim _beats = new(0);
    private readonly List<string> _log = [];

    private DurableRunHeartbeatCallbacks Callbacks => new(
        () => new ClaimLostForTest(),
        ex => ex is ClaimLostForTest,
        () => _log.Add("taken-over"),
        ex => _log.Add($"beat-failed:{ex.Message}"));

    [Fact(DisplayName = "063b heartbeat: the claim is refreshed every interval while the work runs, and never after it returned")]
    public async Task RefreshesEveryInterval_StopsWhenWorkReturns()
    {
        var refreshes = 0;
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat, _ => Refresh(() => { refreshes++; return true; }),
            _ => release.Task, Callbacks, default);

        for (var beat = 1; beat <= 3; beat++)
        {
            _time.Advance(Beat);
            (await _beats.WaitAsync(Wait)).Should().BeTrue($"beat {beat} refreshes the claim");
        }

        release.SetResult("done");
        (await call).Should().Be("done");
        refreshes.Should().Be(3);

        _time.Advance(Beat * 3);
        (await _beats.WaitAsync(TimeSpan.FromMilliseconds(200))).Should().BeFalse("the heartbeat is stopped and awaited before the call returns");
        _log.Should().BeEmpty();
    }

    [Fact(DisplayName = "063b heartbeat: a beat that finds the claim taken over cancels the work and the call ends as claim lost")]
    public async Task TakenOver_CancelsWork_EndsAsClaimLost()
    {
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat, _ => Refresh(() => false),
            async t =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, t);
                return "never";
            }, Callbacks, default);

        _time.Advance(Beat);

        await FluentActions.Awaiting(() => call).Should().ThrowAsync<ClaimLostForTest>();
        _log.Should().Equal("taken-over");
    }

    [Fact(DisplayName = "063b heartbeat: work that finishes after its claim was taken over still ends as claim lost (its result is not used)")]
    public async Task TakenOver_WorkReturnsAnyway_StillClaimLost()
    {
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat, _ => Refresh(() => false),
            async t =>
            {
                await t.WhenCancelledForTest();
                return "late result";
            }, Callbacks, default);

        _time.Advance(Beat);

        await FluentActions.Awaiting(() => call).Should().ThrowAsync<ClaimLostForTest>();
    }

    [Fact(DisplayName = "063b heartbeat: a refresh that throws the caller's claim-lost exception counts as taken over")]
    public async Task RefreshThrowsClaimLost_IsTakenOver()
    {
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat, _ => Refresh(() => throw new ClaimLostForTest()),
            async t =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, t);
                return 0;
            }, Callbacks, default);

        _time.Advance(Beat);

        await FluentActions.Awaiting(() => call).Should().ThrowAsync<ClaimLostForTest>();
        _log.Should().Equal("taken-over");
    }

    [Fact(DisplayName = "063b heartbeat: a beat that fails for another reason is reported and retried at the next beat; the work is untouched")]
    public async Task TransientBeatFailure_RetriedNextBeat()
    {
        var attempt = 0;
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat,
            _ => Refresh(() => ++attempt == 1 ? throw new InvalidOperationException("throttled") : true),
            t => release.Task, Callbacks, default);

        _time.Advance(Beat);
        (await _beats.WaitAsync(Wait)).Should().BeTrue();
        _time.Advance(Beat);
        (await _beats.WaitAsync(Wait)).Should().BeTrue();

        release.SetResult(42);
        (await call).Should().Be(42);
        attempt.Should().Be(2);
        _log.Should().Equal("beat-failed:throttled");
    }

    [Fact(DisplayName = "063b heartbeat: the caller's cancellation is a cancellation, never claim lost, and no beat reports it")]
    public async Task CallerCancelled_IsNotClaimLost()
    {
        using var caller = new CancellationTokenSource();
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat, _ => Refresh(() => true),
            async t =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, t);
                return 0;
            }, Callbacks, caller.Token);

        await caller.CancelAsync();

        await FluentActions.Awaiting(() => call).Should().ThrowAsync<OperationCanceledException>();
        _log.Should().BeEmpty();
    }

    [Fact(DisplayName = "063b heartbeat: work's own exception passes through unchanged while the claim is held")]
    public async Task WorkFails_ExceptionPassesThrough()
    {
        var call = new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(Beat, _ => Refresh(() => true),
            Task (CancellationToken _) => throw new FormatException("bad output"), Callbacks, default);

        await FluentActions.Awaiting(() => call).Should().ThrowAsync<FormatException>().WithMessage("bad output");
    }

    [Fact(DisplayName = "063b heartbeat negative: a zero or negative interval is refused")]
    public async Task NonPositiveInterval_Refused() =>
        await FluentActions.Awaiting(() => new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(TimeSpan.Zero, _ => Task.FromResult(true),
            _ => Task.FromResult(0), Callbacks, default)).Should().ThrowAsync<ArgumentOutOfRangeException>();

    private Task<bool> Refresh(Func<bool> outcome)
    {
        try
        {
            return Task.FromResult(outcome());
        }
        finally
        {
            _beats.Release();
        }
    }

    private sealed class ClaimLostForTest() : Exception("claim lost");
}

internal static class CancellationTokenTestExtensions
{
    public static Task WhenCancelledForTest(this CancellationToken token)
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        token.Register(() => cancelled.TrySetResult());
        return cancelled.Task;
    }
}
