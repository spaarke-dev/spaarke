using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 405n (slice 2f): two writers of one renewal period at the same moment, over one store with row versions and one lease that ends by
/// its own clock (<see cref="RenewalWorld"/>). The first writer stops at a hook and the second runs there from start to end, so each order is the same on every run
/// and nothing waits for time. "The lease ends" moves the lease store's clock. Two ordinary runs, and an old and a new plan, are in
/// <see cref="RenewalExecutorGuardTests"/>; a recalculation's apply beside a check pass is in <c>RecalculationRenewalGuardTests</c>.
/// </summary>
public sealed class RenewalConcurrencyTests
{
    private const string Raise = "period:4";
    private const string Instruction = "period:4/instruction";
    private const string Due = "period:4/due";
    private const string Grace = "period:4/grace";
    private const string Lines = "The dates were updated on 1 January 2026. Due date: 1 June 2026, now 1 September 2026.";
    private static readonly RenewalCheckPeriod Four = new(Raise, [RenewalWorld.RuleKey]);
    private static readonly DateOnly OldDue = new(2026, 6, 1);
    private static readonly DateOnly NewDue = new(2026, 9, 1);

    private readonly RenewalWorld _world = new();

    // ── A check pass and an ordinary run ──

    [Theory(DisplayName = "405n: a check pass and an ordinary run of one right at the same moment, whichever comes first: the other writes nothing and is retried, and there is one set of Tasks and one row")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckPassBesideAnOrdinaryRun_GiveOneSetOfTasks(bool checkPassFirst)
    {
        var plan = _world.Make();
        PlanExecutionResult? second = null;
        _world.BeforeCreate = async _ =>
        {
            _world.BeforeCreate = null;
            second = await RunAsync(plan, checkPass: !checkPassFirst);
        };

        var first = await RunAsync(plan, checkPass: checkPassFirst);

        first.State.Should().Be(PlanExecutionState.Executed);
        (second!.State, second.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
        (await RunAsync(plan, checkPass: !checkPassFirst)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Instruction, Due, Grace);
        _world.Renewals.Should().ContainSingle();
    }

    [Theory(DisplayName = "405n must-fire: the first of a check pass and an ordinary run stops after its comparison until its lease has ended and the other has finished: it writes nothing more, and its retry adds nothing")]
    [InlineData(true, 1)] // before the period's row
    [InlineData(true, 3)] // before the due Task
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    public async Task ACheckPassAndAnOrdinaryRun_WhenTheLeaseEnds(bool checkPassFirst, int stopAt)
    {
        var plan = _world.Make();
        var created = 0;
        StopAfterTheComparison(stopAt, async () =>
        {
            _world.Lease.Advance(TimeSpan.FromMinutes(3));
            (await RunAsync(plan, checkPass: !checkPassFirst)).State.Should().Be(PlanExecutionState.Executed);
            created = _world.Events.Count;
        });

        var first = await RunAsync(plan, checkPass: checkPassFirst);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
        _world.Events.Should().HaveCount(created, "the one that lost its lease writes nothing");
        (await RunAsync(plan, checkPass: checkPassFirst)).State.Should().Be(PlanExecutionState.Executed);
        _world.Events.Should().HaveCount(created);
        _world.Members.Should().BeEquivalentTo(Instruction, Due, Grace);
        _world.Renewals.Should().ContainSingle();
    }

    // ── An evaluation that updates a held item, and its confirmation ──

    [Theory(DisplayName = "405n must-fire: an evaluation, ordinary or a check pass, is about to update a held item when a person confirms it: with the lease held the confirmation is refused for now; when the lease has ended it is out of date with the renewal switch on. Either way the item ends with the new dates, once, and only the new version confirms it")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AConfirmationDuringAnUpdate(bool leaseEnds, bool ordinary)
    {
        var item = await HoldAsync();
        var seen = item.RowVersion;
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        ConfirmResult? confirmed = null;
        StopAfterTheComparison(1, async () =>
        {
            if (leaseEnds)
                _world.Lease.Advance(TimeSpan.FromMinutes(3));
            confirmed = await ConfirmAsync(item, seen);
        });

        var pass = await PassAsync(plan, "check-1", ordinary);

        confirmed!.Value.Should().BeNull();
        (confirmed.Refusal!.Status, confirmed.Refusal.ErrorCode).Should().Be(leaseEnds
            ? (StatusCodes.Status409Conflict, RenewalItemCodes.OutOfDate) : (StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        if (leaseEnds)
        {
            (pass.State, pass.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
            item.RowVersion.Should().Be(seen, "neither wrote it");
            pass = await PassAsync(plan, "check-1", ordinary);
        }

        pass.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        item.GetAttributeValue<string>(PlanExecutor.DescriptionColumn).Should().Be(Lines);
        _world.Members.Should().BeEmpty();

        var old = await ConfirmAsync(item, seen);
        (old.Refusal!.Status, old.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, RenewalItemCodes.Updated));
        _world.Members.Should().BeEmpty();
        (await ConfirmAsync(item, item.RowVersion)).Refusal.Should().BeNull();
        OneTask(item, NewDue);
    }

    [Theory(DisplayName = "405n must-fire: a person is confirming a held item when an evaluation, ordinary or a check pass, wants to update it: with the lease held the pass is retried and finds the period's Task; when the lease has ended the pass updates the item and the confirmation writes nothing")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AnUpdateDuringAConfirmation(bool leaseEnds, bool ordinary)
    {
        var item = await HoldAsync();
        PlanExecutionResult? pass = null;
        RenewalWorld.MadePlan? plan = null;
        StopAfterTheComparison(1, async () =>
        {
            if (leaseEnds)
                _world.Lease.Advance(TimeSpan.FromMinutes(3));
            _world.Grant = RenewalWorld.NewGrant;
            plan = Held(_world.Make().Only(Due));
            pass = await PassAsync(plan, "check-1", ordinary);
        });

        var confirmed = await ConfirmAsync(item, item.RowVersion);

        if (!leaseEnds)
        {
            confirmed.Refusal.Should().BeNull("what it read is what the item was planned from");
            (pass!.State, pass.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
            OneTask(item, OldDue);
            var version = item.RowVersion;
            (await PassAsync(plan!, "check-1", ordinary)).Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.EventId == item.Id);
            item.RowVersion.Should().Be(version);
            OneTask(item, OldDue);
            return;
        }

        (confirmed.Refusal!.Status, confirmed.Refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        pass!.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        _world.Members.Should().BeEmpty("nothing was confirmed");
        (await ConfirmAsync(item, item.RowVersion)).Refusal.Should().BeNull();
        OneTask(item, NewDue);
    }

    // ── Two evaluations ──

    [Theory(DisplayName = "405n must-fire: two check passes, or a check pass and an ordinary run in both orders, on one held item: it is updated once and names the new dates once. The second waits while the first holds the lease; when the first has lost it, before it judges the item, before its last check or between that check and its write, the first writes nothing")]
    [InlineData("the lease is held", false, false)]
    [InlineData("the lease ends before the item is judged", false, false)]
    [InlineData("the lease ends before the last check", false, false)]
    [InlineData("the lease ends after the last check", false, false)]
    [InlineData("the lease is held", true, false)]
    [InlineData("the lease ends before the item is judged", true, false)]
    [InlineData("the lease ends before the last check", true, false)]
    [InlineData("the lease ends after the last check", true, false)]
    [InlineData("the lease is held", false, true)]
    [InlineData("the lease ends before the item is judged", false, true)]
    [InlineData("the lease ends before the last check", false, true)]
    [InlineData("the lease ends after the last check", false, true)]
    public async Task TwoEvaluations_UpdateAnItemOnce(string when, bool firstOrdinary, bool secondOrdinary)
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        PlanExecutionResult? second = null;
        async Task Second()
        {
            if (when != "the lease is held")
                _world.Lease.Advance(TimeSpan.FromMinutes(3));
            second = await PassAsync(plan, "check-2", secondOrdinary);
        }

        if (when == "the lease ends after the last check")
            BeforeTheWrite(Second);
        else
            StopAfterTheComparison(when == "the lease ends before the last check" ? 2 : 1, Second);

        var first = await PassAsync(plan, "check-1", firstOrdinary);

        var (done, waits, code) = when == "the lease is held" ? (first, second!, ExecutorCodes.RenewalLeaseUnavailable)
            : (second!, first, when == "the lease ends before the last check" ? ExecutorCodes.RenewalLeaseUnavailable : ExecutorCodes.HeldItemNotUpdated);
        done.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        if (when == "the lease ends before the item is judged")
            waits.Intents!.Single().State.Should().Be(nameof(IntentState.AlreadyApplied), "it reads the item as the other left it, and has nothing to write");
        else
            (waits.State, waits.Code).Should().Be((PlanExecutionState.Failed, code));
        var version = item.RowVersion;

        var retried = await (waits == first ? PassAsync(plan, "check-1", firstOrdinary) : PassAsync(plan, "check-2", secondOrdinary));

        retried.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.EventId == item.Id);
        item.RowVersion.Should().Be(version);
        item.GetAttributeValue<string>(PlanExecutor.DescriptionColumn).Should().Be(Lines, "one block of lines, not two");
        _world.Events.Values.Should().ContainSingle(r => r.Contains(EngineEventColumns.MemberKey), "there is no second item and no Task");
    }

    // ── A new plan that stops ──

    [Theory(DisplayName = "405n must-fire: the new plan stops after its comparison until its lease has ended, and the old plan runs there: the old one is superseded and writes nothing, the new one writes nothing with the lost lease, and its retry writes the newer dates")]
    [InlineData(1)] // before the period's row
    [InlineData(3)] // before the due Task
    public async Task ANewPlanStoppedAfterItsComparison_WritesOnItsRetry(int stopAt)
    {
        var old = _world.Make(version: 3);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = _world.Make(version: 4);
        PlanExecutionResult? older = null;
        StopAfterTheComparison(stopAt, async () =>
        {
            _world.Lease.Advance(TimeSpan.FromMinutes(3));
            older = await _world.RunAsync(old, Guid.NewGuid());
        });

        var first = await RunAsync(plan, checkPass: false);

        older!.Intents!.Should().OnlyContain(i => i.Code == ExecutorCodes.RenewalSuperseded);
        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
        _world.Members.Should().HaveCount(stopAt == 1 ? 0 : 1);
        (await RunAsync(plan, checkPass: false)).State.Should().Be(PlanExecutionState.Executed);
        _world.DueOnRow.Should().Be(NewDue.ToDateTime(TimeOnly.MinValue));
        _world.Members.Should().Equal(Instruction, Due, Grace);
        DueOf(_world.TaskRow(Due)).Should().Be(NewDue);
    }

    // ── Helpers ──

    /// <summary>Runs <paramref name="other"/> once, when the inputs were read for the <paramref name="pass"/>th time from now and before they are compared.</summary>
    private void StopAfterTheComparison(int pass, Func<Task> other)
    {
        var reads = 0;
        _world.AfterInputs = async () =>
        {
            if (++reads != pass)
                return;
            _world.AfterInputs = null;
            await other();
        };
    }

    /// <summary>Runs <paramref name="other"/> once, after the lease was confirmed for a write and before the row to write is read for it.</summary>
    private void BeforeTheWrite(Func<Task> other)
    {
        var confirmed = false;
        var renewed = _world.Lease.Renewed;
        _world.Lease.Renewed = id =>
        {
            renewed?.Invoke(id);
            confirmed |= id == RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);
        };
        _world.BeforeRead = async q =>
        {
            if (!confirmed || RenewalWorld.NameOf(q) != "tasks")
                return;
            _world.BeforeRead = null;
            await other();
        };
    }

    private async Task<PlanExecutionResult> RunAsync(RenewalWorld.MadePlan plan, bool checkPass) => checkPass
        ? await PassAsync(plan, "check-1")
        : await _world.RunAsync(plan, _world.Store(plan, "first"));

    private Task<PlanExecutionResult> PassAsync(RenewalWorld.MadePlan plan, string pass, bool ordinary = false) =>
        _world.Executor().ExecuteAsync(_world.RequestOf(plan, _world.Store(plan, pass)) with { CheckPeriod = ordinary ? null : Four }, CancellationToken.None);

    private static RenewalWorld.MadePlan Held(RenewalWorld.MadePlan plan) => plan with
    {
        Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => i is CreateTaskIntent task ? task with { Gate = ContentGate.Confirm } : i).ToList() },
    };

    /// <summary>The period's due Task, held for a person by an ordinary run that stored its plan.</summary>
    private async Task<Entity> HoldAsync()
    {
        var plan = Held(_world.Make().Only(Due));
        (await RunAsync(plan, checkPass: false)).Intents!.Single().State.Should().Be(nameof(IntentState.AwaitingConfirmation), "the test's premise");
        return _world.Events.Values.Single(r => r.Contains(EngineEventColumns.MemberKey));
    }

    private Task<ConfirmResult> ConfirmAsync(Entity item, string version) => _world.Closures().ConfirmAsync(
        item.Id, new TaskConfirmRequest(RenewalWorld.RightId, version),
        new ClosureCaller(RenewalWorld.Person, new DateOnly(2026, 1, 1), (_, _) => Task.FromResult(true)), CancellationToken.None);

    /// <summary>The due date, which a write sends as a date's text and a read gives as a time.</summary>
    private static DateOnly DueOf(Entity row) => row[EventStateColumns.DueDate] is DateTime time
        ? DateOnly.FromDateTime(time) : DateOnly.ParseExact((string)row[EventStateColumns.DueDate], "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The held item became the period's one Task, with this due date.</summary>
    private void OneTask(Entity item, DateOnly due)
    {
        _world.Members.Should().Equal(Due);
        _world.TaskRow(Due).Id.Should().Be(item.Id);
        DueOf(item).Should().Be(due);
        item.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Confirmed);
    }
}
