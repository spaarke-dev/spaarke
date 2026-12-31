using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.DurableRuns;

/// <summary>
/// Task 063d: the order and the outcomes of one delivery (<see cref="DurableRunDelivery"/>), for a caller that is not intake. Intake's own
/// delivery tests pin the same rules through its handler.
/// </summary>
public class DurableRunDeliveryTests
{
    private sealed record Row(string Name, bool Terminal = false, bool Foreign = false, bool Claimed = false, bool Versioned = true);

    private sealed class LostException : Exception;

    /// <summary>A caller that records what it was asked for. Reads and claims are answered in turn; the last answer repeats.</summary>
    private sealed class Caller
    {
        public List<string> Log { get; } = [];
        public Queue<Row?> Rows { get; init; } = new();
        public Queue<string?> Claims { get; init; } = new();
        public Func<string, CancellationToken, Task<string>> Work { get; init; } = (_, _) => Task.FromResult("ran");
        public Exception? HoldFault { get; init; }
        public Exception? ReleaseFault { get; init; }

        private JobOutcome Out(string step)
        {
            Log.Add(step);
            return JobOutcome.Success(Guid.Empty, step, TimeSpan.Zero);
        }

        public async Task<string> ProcessAsync(bool final = false, CancellationToken ct = default) =>
            (await DurableRunDelivery.ProcessAsync(new DurableRunDeliverySteps<Row, string>
            {
                Read = _ => { Log.Add("read"); return Task.FromResult(Rows.Count > 1 ? Rows.Dequeue() : Rows.Peek()); },
                RefuseRow = row => row.Foreign ? Out("refused") : null,
                IsTerminal = row => row.Terminal,
                HasRowVersion = row => row.Versioned,
                IsClaimedByAnother = row => row.Claimed,
                TryClaim = (row, _) => { Log.Add($"claim {row.Name}"); return Task.FromResult(Claims.Count > 1 ? Claims.Dequeue() : Claims.Peek()); },
                Run = async (state, token) => { Log.Add($"run {state}"); return Out(await Work(state, token)); },
                Release = () => { Log.Add("release"); return ReleaseFault is null ? Task.CompletedTask : Task.FromException(ReleaseFault); },
                IsClaimLost = ex => ex is LostException,
                FaultCode = ex => ex.GetType().Name,
                Hold = (code, _) => HoldFault is null ? Task.FromResult(Out($"held {code}")) : Task.FromException<JobOutcome>(HoldFault),
                Gone = () => Out("gone"),
                AlreadyTerminal = _ => Out("terminal"),
                Busy = reason => Out($"busy: {reason}"),
                TryAgain = code => Out($"again {code}"),
                HoldNotWritten = ex => Out($"not held {ex.GetType().Name}"),
                ClaimedOnReread = () => Log.Add("claimed on re-read"),
                ReleaseFailed = ex => Log.Add($"release failed {ex.GetType().Name}"),
            }, final, ct)).JobType;
    }

    private static Queue<T> Q<T>(params T[] items) => new(items);

    [Fact]
    public async Task AClaimedRun_RunsItsSteps_AndIsReleased()
    {
        var caller = new Caller { Rows = Q<Row?>(new Row("a")), Claims = Q<string?>("s") };
        (await caller.ProcessAsync()).Should().Be("ran");
        caller.Log.Should().Equal("read", "claim a", "run s", "ran", "release");
    }

    [Fact]
    public async Task NoRun_AForeignRow_AndAFinishedRun_EndBeforeTheClaim()
    {
        (await new Caller { Rows = Q<Row?>((Row?)null) }.ProcessAsync()).Should().Be("gone");

        // Foreign before terminal: a row of another kind is refused whatever its status.
        var foreign = new Caller { Rows = Q<Row?>(new Row("a", Terminal: true, Foreign: true)) };
        (await foreign.ProcessAsync()).Should().Be("refused");
        foreign.Log.Should().Equal("read", "refused");

        var terminal = new Caller { Rows = Q<Row?>(new Row("a", Terminal: true, Claimed: true)) };
        (await terminal.ProcessAsync()).Should().Be("terminal");
        terminal.Log.Should().Equal("read", "terminal");
    }

    [Theory]
    [InlineData(true, true, DurableRunDelivery.NotClaimed.LiveClaim)]
    [InlineData(true, false, DurableRunDelivery.NotClaimed.LiveClaim)]
    [InlineData(false, false, DurableRunDelivery.NotClaimed.NoRowVersion)]
    public async Task ARefusal_ThatIsNotOnTheRowVersion_IsBusy_WithNoReread(bool claimed, bool versioned, string reason)
    {
        var caller = new Caller { Rows = Q<Row?>(new Row("a", Claimed: claimed, Versioned: versioned)), Claims = Q<string?>((string?)null) };
        (await caller.ProcessAsync()).Should().Be($"busy: {reason}");
        caller.Log.Should().Equal("read", "claim a", $"busy: {reason}");
    }

    [Fact]
    public async Task ARefusalOnTheRowVersion_IsReadAgain_AndClaimedOnce()
    {
        var caller = new Caller { Rows = Q<Row?>(new Row("a"), new Row("b")), Claims = Q<string?>(null, "s") };
        (await caller.ProcessAsync()).Should().Be("ran");
        caller.Log.Should().Equal("read", "claim a", "read", "claim b", "claimed on re-read", "run s", "ran", "release");
    }

    [Fact]
    public async Task ASecondRefusal_IsBusy_NeverALoop()
    {
        var caller = new Caller { Rows = Q<Row?>(new Row("a"), new Row("b")), Claims = Q<string?>((string?)null) };
        (await caller.ProcessAsync()).Should().Be($"busy: {DurableRunDelivery.NotClaimed.ChangedOnReread}");
        caller.Log.Count(l => l.StartsWith("claim ")).Should().Be(2);
        caller.Log.Should().NotContain("release");
    }

    [Fact]
    public async Task OnTheReread_AGoneAFinishedOrAClaimedRun_IsNotClaimed()
    {
        async Task Ends(Row? fresh, string outcome)
        {
            var caller = new Caller { Rows = Q(new Row("a"), fresh), Claims = Q<string?>((string?)null) };
            (await caller.ProcessAsync()).Should().Be(outcome);
            caller.Log.Should().Equal("read", "claim a", "read", outcome);
        }

        await Ends(null, "gone");
        await Ends(new Row("b", Terminal: true, Claimed: true), "terminal");
        await Ends(new Row("b", Claimed: true), $"busy: {DurableRunDelivery.NotClaimed.LiveClaimOnReread}");
    }

    [Theory]
    [InlineData(false, "again InvalidOperationException")]
    [InlineData(true, "held InvalidOperationException")]
    public async Task AFault_IsTriedAgain_AndHeldOnTheFinalDelivery(bool final, string outcome)
    {
        var caller = new Caller
        {
            Rows = Q<Row?>(new Row("a")),
            Claims = Q<string?>("s"),
            Work = (_, _) => throw new InvalidOperationException(),
        };
        (await caller.ProcessAsync(final)).Should().Be(outcome);
        caller.Log.Should().EndWith(["run s", outcome, "release"]);
    }

    [Theory]
    [InlineData(false, "again TaskCanceledException")]
    [InlineData(true, "held TaskCanceledException")]
    public async Task ATimeout_WhileTheDeliveryIsNotCancelled_IsAFault_NotACancellation(bool final, string outcome)
    {
        var caller = new Caller
        {
            Rows = Q<Row?>(new Row("a")),
            Claims = Q<string?>("s"),
            Work = (_, _) => throw new TaskCanceledException(),
        };
        (await caller.ProcessAsync(final)).Should().Be(outcome);
        caller.Log.Should().EndWith(["run s", outcome, "release"]);
    }

    [Fact]
    public async Task ADeliveryCancelledWhileItHolds_Throws_AndReleasesItsClaim()
    {
        using var cts = new CancellationTokenSource();
        var caller = new Caller
        {
            Rows = Q<Row?>(new Row("a")),
            Claims = Q<string?>("s"),
            HoldFault = new OperationCanceledException(),
            Work = async (_, _) => { await cts.CancelAsync(); throw new InvalidOperationException(); },
        };
        await caller.Invoking(c => c.ProcessAsync(final: true, cts.Token)).Should().ThrowAsync<OperationCanceledException>();
        caller.Log.Should().Equal("read", "claim a", "run s", "release");
    }

    [Fact]
    public async Task AHoldThatIsNotWritten_HasItsOwnOutcome_AndTheClaimIsReleased()
    {
        var caller = new Caller
        {
            Rows = Q<Row?>(new Row("a")),
            Claims = Q<string?>("s"),
            Work = (_, _) => throw new InvalidOperationException(),
            HoldFault = new TimeoutException(),
            ReleaseFault = new IOException(),
        };
        (await caller.ProcessAsync(final: true)).Should().Be("not held TimeoutException");
        caller.Log.Should().EndWith(["not held TimeoutException", "release", "release failed IOException"]);
    }

    [Fact]
    public async Task ALostClaim_IsBusy_AndWritesNothingMore_EvenOnTheFinalDelivery()
    {
        var caller = new Caller { Rows = Q<Row?>(new Row("a")), Claims = Q<string?>("s"), Work = (_, _) => throw new LostException() };
        (await caller.ProcessAsync(final: true)).Should().Be($"busy: {DurableRunDelivery.NotClaimed.TakenOver}");
        caller.Log.Should().NotContain("release");
    }

    [Fact]
    public async Task ACancelledDelivery_Throws_AndReleasesItsClaim()
    {
        using var cts = new CancellationTokenSource();
        var caller = new Caller
        {
            Rows = Q<Row?>(new Row("a")),
            Claims = Q<string?>("s"),
            Work = async (_, token) => { await cts.CancelAsync(); token.ThrowIfCancellationRequested(); return "ran"; },
        };
        await caller.Invoking(c => c.ProcessAsync(final: true, cts.Token)).Should().ThrowAsync<OperationCanceledException>();
        caller.Log.Should().Equal("read", "claim a", "run s", "release");
    }

    [Fact]
    public async Task AFaultBeforeTheClaim_IsTriedAgain_EvenOnTheFinalDelivery()
    {
        // Peek on an empty queue faults the read itself: nothing was claimed, so nothing is held or released.
        var caller = new Caller();
        (await caller.ProcessAsync(final: true)).Should().Be("again InvalidOperationException");
        caller.Log.Should().Equal("read", "again InvalidOperationException");
    }
}
