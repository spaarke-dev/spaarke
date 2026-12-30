using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>spaarke-rules-engine-r1 task 405n: the proof (one write, for one right, run, rule and period), and the look-up of a period's Tasks by member.</summary>
public sealed class RenewalGuardTests
{
    private static readonly Guid Run = Guid.Parse("405e0000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewRun = Guid.Parse("405e0000-0000-4000-8000-0000000000a2");
    private readonly RenewalWorld _world = new();

    // ── The proof ──

    [Fact(DisplayName = "405n proof must-fire: a proof serves one write; the second use faults, and each pass reads the row state again")]
    public async Task AProof_ServesOneWrite()
    {
        await using var session = _world.Guard().Begin(_world.RequestOf(_world.Make(), Run));
        var first = await PassAsync(session);

        await SpendAsync(first);
        await FluentActions.Awaiting(() => SpendAsync(first)).Should().ThrowAsync<InvalidOperationException>();

        await SpendAsync(await PassAsync(session));
        _world.Log.Count(l => l == "read state").Should().Be(2, "one state per pass, never a stored one");
    }

    [Theory(DisplayName = "405n proof must-fire: a proof for another right, run, rule or period is refused, and W3 is not called")]
    [InlineData("right")]
    [InlineData("run")]
    [InlineData("rule")]
    [InlineData("period")]
    public async Task AProof_IsForOneWriteOnly(string other)
    {
        var plan = _world.Make();
        await using var session = _world.Guard().Begin(_world.RequestOf(plan, Run));
        var proof = await PassAsync(session);
        var raise = plan.Plan.Intents.OfType<RaiseRenewalIntent>().Single();
        raise = other switch
        {
            "period" => raise with { PeriodNumber = 5, MemberKey = "period:5" },
            "rule" => raise with { Trace = raise.Trace with { Rule = RenewalWorld.RuleOf("OTHER-RULE", 3) } },
            _ => raise,
        };
        var request = _world.RequestOf(plan, other == "run" ? NewRun : Run) with { RightId = other == "right" ? RenewalWorld.OtherRight : RenewalWorld.RightId };

        await FluentActions.Awaiting(() => _world.Raise().RaiseAsync(ContextOf(request, raise), proof, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        _world.Log.Should().NotContain("read right", "W3 reads the right first");
        _world.Renewals.Should().BeEmpty();
    }

    [Fact(DisplayName = "405n lease must-fire: while another run holds the right's lease a pass gives no proof and reads nothing; when the lease is free again it gives one")]
    public async Task APass_NeedsTheLease()
    {
        var plan = _world.Make();
        await using var held = _world.Guard().Begin(_world.RequestOf(plan, Run));
        await PassAsync(held);
        _world.Log.Clear();
        await using var waiting = _world.Guard().Begin(_world.RequestOf(plan, NewRun));

        (await FluentActions.Awaiting(() => PassAsync(waiting)).Should().ThrowAsync<RenewalGuardUnavailableException>())
            .Which.Code.Should().Be(ExecutorCodes.RenewalLeaseUnavailable);
        _world.Log.Should().BeEmpty();

        await held.DisposeAsync();
        (await PassAsync(waiting)).Should().NotBeNull();
    }

    [Theory(DisplayName = "405n: the handler interface's ApplyAsync faults for a renewal, in every mode, whether the switch is on or off; W3 is not called")]
    [InlineData(nameof(OutcomeApplyMode.Apply), true)]
    [InlineData(nameof(OutcomeApplyMode.Draft), true)]
    [InlineData(nameof(OutcomeApplyMode.Apply), false)]
    public async Task ApplyAsync_FaultsForARenewal(string mode, bool switchedOn)
    {
        var plan = _world.Make();
        IOutcomeHandler handler = _world.Raise(switchedOn);

        await FluentActions.Awaiting(() => handler.ApplyAsync(ContextOf(_world.RequestOf(plan, Run), plan.Plan.Intents[0]), Enum.Parse<OutcomeApplyMode>(mode), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        _world.Log.Should().BeEmpty();
    }

    [Fact(DisplayName = "405n: a Task's date is written only at the version the guard read under the lease: a Task changed since is left, and the next pass writes; the run's own earlier write is no conflict")]
    public async Task ADateWrite_IsForTheVersionTheGuardRead()
    {
        var plan = _world.Make();
        await _world.RunAsync(plan, Run);
        var task = _world.TaskRow("period:4/due");
        await using var session = _world.Guard().Begin(_world.RequestOf(plan, Run));

        var stale = await PassAsync(session, task.Id);
        _world.Write(task, "sprk_description", "a person's note", RenewalWorld.Person);
        var before = task.RowVersion;
        (await WriteDateAsync(stale, task.Id, new DateOnly(2026, 9, 1))).Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        task.RowVersion.Should().Be(before, "nothing was written and nothing was tried again");

        (await WriteDateAsync(await PassAsync(session, task.Id), task.Id, new DateOnly(2026, 9, 1))).Outcome.Should().Be(EngineEventWriteOutcome.Written);
        EngineRowSeal.Verify(task, RenewalWorld.App).Verified!.BaseDate.Should().Be(new DateOnly(2026, 9, 1), "task 405h: the new seal is in the same write");
        (await WriteDateAsync(await PassAsync(session, task.Id), task.Id, new DateOnly(2026, 9, 1), final: true)).Outcome.Should().Be(EngineEventWriteOutcome.Written);

        var other = await PassAsync(session);
        FluentActions.Invoking(() => other.VersionOf(task.Id)).Should().Throw<InvalidOperationException>("the proof names no Task");
    }

    // ── The comparison ──

    [Theory(DisplayName = "405n: what the run's own writes leave on the period's row (none yet, open, the standing abandonment, paid by another channel at creation) is equal to its plan, on an active row and on an inactive one; what a person or IP decided since is not")]
    [InlineData("open", true)]
    [InlineData("standing abandonment", true)]
    [InlineData("paid by another channel at creation", true)]
    [InlineData("paid", false)]
    [InlineData("a person's Abandon", false)]
    [InlineData("paid by another channel, decided", false)]
    [InlineData("paid by another channel, the day it was decided", false)]
    [InlineData("paid by another channel, who decided it", false)]
    [InlineData("an outcome this build does not know", null)]
    public async Task TheRunsOwnWrites_AreNoChange(string row, bool? equal)
    {
        var plan = _world.Make();
        await _world.RunAsync(plan, Run);
        var renewal = _world.Renewals.Values.Single();
        var (outcome, decision, actor) = row switch
        {
            "open" => (null, null, null),
            "standing abandonment" => (IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding),
            "paid by another channel at creation" or "paid by another channel, the day it was decided" or "paid by another channel, who decided it" =>
                (IpFactCodes.OutcomePaidOtherChannel, null, null),
            "paid" => (IpFactCodes.OutcomePaid, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser),
            "a person's Abandon" => (IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser),
            "paid by another channel, decided" => (IpFactCodes.OutcomePaidOtherChannel, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser),
            _ => ((long?)1, (long?)null, (long?)null),
        };
        _world.Write(renewal, IpRenewalDecisionRules.OutcomeColumn, Option(outcome));
        _world.Write(renewal, IpRenewalDecisionRules.DecisionColumn, Option(decision));
        _world.Write(renewal, IpRenewalDecisionRules.DecisionActorColumn, Option(actor));
        if (row.EndsWith("the day it was decided", StringComparison.Ordinal))
            _world.Write(renewal, IpRenewalDecisionRules.DecidedOnColumn, new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        if (row.EndsWith("who decided it", StringComparison.Ordinal))
            _world.Write(renewal, IpRenewalDecisionRules.DecidedByColumn, new EntityReference("systemuser", RenewalWorld.Person));

        foreach (var state in new[] { 0, 1 })
        {
            _world.Write(renewal, "statecode", new OptionSetValue(state));
            var rows = await IpRenewalRowReader.ReadRightAsync(_world.Entities.Object, RenewalWorld.RightId, CancellationToken.None);
            rows.Should().ContainSingle(r => r.Period == RenewalWorld.Period);

            var now = RenewalInputsDouble.Now(RenewalWorld.RightId);
            RenewalInputsReader.Compare(RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId), RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, now with { Rows = rows }).Inputs
                .Should().Be(equal switch { true => RenewalInputsAnswer.Equal, false => RenewalInputsAnswer.Changed, null => RenewalInputsAnswer.NotComputable });
        }

        static OptionSetValue? Option(long? value) => value is { } v ? new OptionSetValue((int)v) : null;
    }

    [Fact(DisplayName = "405n: the right's renewal rows are the ones about it now: a row moved to another right is not one of them; read without the application's own id they are a failed read, never no rows")]
    public async Task TheRightsRows_AreItsOwn_OrAFailedRead()
    {
        await _world.RunAsync(_world.Make(), Run);
        (await ReadAsync()).Should().ContainSingle(r => r.Period == RenewalWorld.Period);

        _world.Write(_world.Renewal, IpRenewalPeriodWriter.RightColumn, new EntityReference(IpRenewalPeriodWriter.RightTable, RenewalWorld.OtherRight));
        (await ReadAsync()).Should().BeEmpty();

        _world.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);
        await FluentActions.Awaiting(ReadAsync).Should().ThrowAsync<InvalidOperationException>();

        Task<IReadOnlyList<(int Period, IpRenewalDecisionRow Row)>> ReadAsync() =>
            IpRenewalRowReader.ReadRightAsync(_world.Entities.Object, RenewalWorld.RightId, CancellationToken.None);
    }

    [Fact(DisplayName = "405n (uac-r2 2026-12-23): the comparison gives two answers, neither of which changes the other: what became of the inputs, and which planner made the plan")]
    public void TheComparison_GivesTwoAnswers()
    {
        var plan = _world.Make();
        var same = RenewalInputsDouble.Now(RenewalWorld.RightId);
        var recorded = RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId)!;
        foreach (var (offset, planner) in new[] { (0, RenewalPlannerAnswer.Same), (-1, RenewalPlannerAnswer.Earlier), (1, RenewalPlannerAnswer.Later) })
        {
            var stored = recorded with { PlannerNumber = recorded.PlannerNumber + offset };
            Ask(stored, same).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, planner));
            Ask(stored, same with { ReleaseContentHash = "sha256:" + new string('8', 64) }).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, planner));
            Ask(stored, null).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, planner));
            foreach (var text in new[] { 0, recorded.TextFormat + 1 })
            {
                Ask(stored with { TextFormat = text }, same).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.NotComparable, planner));
                Ask(stored with { TextFormat = text }, same with { ActionTypeCode = "ASSET.OTHER" }).Should()
                    .Be(new RenewalPlanComparison(RenewalInputsAnswer.NotComparable, planner), "never 'changed'");
            }
        }

        Ask(null, same).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, RenewalPlannerAnswer.Same));

        static RenewalPlanComparison Ask(RenewalInputs? stored, RenewalInputsRead? now) =>
            RenewalInputsReader.Compare(stored, RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, now);
    }

    [Fact(DisplayName = "405ah: a plan of planner 5 is another planner's to this one, whether or not its inputs are as they were")]
    public void APlanOfPlanner5_IsAnotherPlanners()
    {
        var now = RenewalInputsDouble.Now(RenewalWorld.RightId);
        var stored = RenewalInputsDouble.InputsOf(_world.Make().Plan, RenewalWorld.RightId)! with { PlannerNumber = 5 };

        Ask(now).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, RenewalPlannerAnswer.Earlier));
        Ask(now with { ReleaseContentHash = "sha256:" + new string('8', 64) }).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, RenewalPlannerAnswer.Earlier));

        RenewalPlanComparison Ask(RenewalInputsRead read) => RenewalInputsReader.Compare(stored, RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, read);
    }

    [Fact(DisplayName = "405am: a plan of planner 6 is another planner's to this one, whether or not its inputs are as they were")]
    public void APlanOfPlanner6_IsAnotherPlanners()
    {
        var now = RenewalInputsDouble.Now(RenewalWorld.RightId);
        var stored = RenewalInputsDouble.InputsOf(_world.Make().Plan, RenewalWorld.RightId)! with { PlannerNumber = 6 };

        Ask(now).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, RenewalPlannerAnswer.Earlier));
        Ask(now with { ReleaseContentHash = "sha256:" + new string('8', 64) }).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, RenewalPlannerAnswer.Earlier));

        RenewalPlanComparison Ask(RenewalInputsRead read) => RenewalInputsReader.Compare(stored, RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, read);
    }

    [Fact(DisplayName = "405ad: a not payable period beside the planned one counts for a plan of this planner; a plan of planner 3, which was made without it, is not told as a right that changed but as an earlier planner's")]
    public void ANotPayableNeighbour_IsComparedAsThePlannerCountedIt()
    {
        var plan = _world.Make();
        var none = RenewalInputsDouble.Now(RenewalWorld.RightId);
        IpRenewalDecisionRow Row(long? outcome) => new() { Id = Guid.NewGuid(), RightId = RenewalWorld.RightId, PeriodNumber = RenewalWorld.Period - 1, Outcome = outcome };
        var (notPayable, paid) = (none with { Rows = [(RenewalWorld.Period - 1, Row(IpRenewalDecisionRules.OutcomeNotPayable))] }, none with { Rows = [(RenewalWorld.Period - 1, Row(IpFactCodes.OutcomePaid))] });

        var before = RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId)!;
        Ask(before, notPayable).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, RenewalPlannerAnswer.Same));
        Ask(RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId, _ => notPayable)!, notPayable).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, RenewalPlannerAnswer.Same));

        // Planner 3 gave the same value with and without the not payable row.
        Ask(before with { PlannerNumber = 3 }, notPayable).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, RenewalPlannerAnswer.Earlier));
        Ask(before with { PlannerNumber = 3 }, paid).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, RenewalPlannerAnswer.Earlier));

        static RenewalPlanComparison Ask(RenewalInputs stored, RenewalInputsRead now) =>
            RenewalInputsReader.Compare(stored, RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, now);
    }

    [Fact(DisplayName = "405ah: a not paid period beside the planned one counts as recorded without a payment, never as an outcome this build does not know; on the planned period's own row the period is finished and the inputs changed")]
    public void ANotPaidNeighbour_CountsAsRecorded()
    {
        var plan = _world.Make();
        var none = RenewalInputsDouble.Now(RenewalWorld.RightId);
        RenewalInputsRead With(int period, long? outcome) => none with { Rows = [(period, new IpRenewalDecisionRow { Id = Guid.NewGuid(), RightId = RenewalWorld.RightId, PeriodNumber = period, Outcome = outcome })] };
        var (beside, own) = (With(RenewalWorld.Period - 1, IpFactCodes.OutcomeNotPaid), With(RenewalWorld.Period, IpFactCodes.OutcomeNotPaid));
        RenewalInputs PlannedFrom(RenewalInputsRead read) => RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId, _ => read)!;

        Ask(PlannedFrom(none), beside).Should().Be(RenewalInputsAnswer.Changed);
        Ask(PlannedFrom(beside), beside).Should().Be(RenewalInputsAnswer.Equal);
        Ask(PlannedFrom(beside), With(RenewalWorld.Period - 1, IpFactCodes.OutcomeAbandoned)).Should().Be(RenewalInputsAnswer.Equal, "on another period only that it is recorded and not paid counts");
        Ask(PlannedFrom(beside), With(RenewalWorld.Period - 1, IpFactCodes.OutcomePaid)).Should().Be(RenewalInputsAnswer.Changed);
        Ask(PlannedFrom(none), own).Should().Be(RenewalInputsAnswer.Changed);

        // Must not fire: a value this build does not know is no recorded period.
        Ask(PlannedFrom(none), With(RenewalWorld.Period - 1, 100000009)).Should().Be(RenewalInputsAnswer.NeighbourUnknown);

        static RenewalInputsAnswer Ask(RenewalInputs stored, RenewalInputsRead now) =>
            RenewalInputsReader.Compare(stored, RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, now).Inputs;
    }

    [Theory(DisplayName = "405ak: another filing date of the parent or of the first application makes a stored plan out of date; a plan of planner 4, which no rule could make from them, is told as an earlier planner's")]
    [InlineData("asset.parent.dates.filing")]
    [InlineData("asset.parentChain.firstApplication.filingDate")]
    public void AnotherFirstFilingDate_IsAChange(string fact)
    {
        var plan = _world.Make();
        static RenewalInputsRead At(string fact, LocalDate date) => RenewalInputsDouble.Now(RenewalWorld.RightId) with { Facts = RenewalInputsDouble.Facts((fact, Spaarke.Rules.Evaluation.FactValue.OfDate(date))) };
        var (then, now) = (At(fact, new LocalDate(2021, 6, 15)), At(fact, new LocalDate(2021, 6, 16)));

        var stored = RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId, _ => then)!;
        Ask(stored, then).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, RenewalPlannerAnswer.Same));
        Ask(stored, now).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Changed, RenewalPlannerAnswer.Same));

        var before = RenewalInputsDouble.InputsOf(plan.Plan, RenewalWorld.RightId)! with { PlannerNumber = 4 };
        Ask(before, now).Should().Be(new RenewalPlanComparison(RenewalInputsAnswer.Equal, RenewalPlannerAnswer.Earlier));

        static RenewalPlanComparison Ask(RenewalInputs stored, RenewalInputsRead now) =>
            RenewalInputsReader.Compare(stored, RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, now);
    }

    // ── The look-up ──

    [Theory(DisplayName = "405n G1 must-fire: each member of a period, open, closed or inactive under an older rule version, is the period's Task; a must-not-fire: it is no other member's")]
    [InlineData("instruction")]
    [InlineData("due")]
    [InlineData("grace")]
    [InlineData("do-not-pay")]
    public async Task EachMember_IsFoundUnderAnotherVersion(string part)
    {
        string[] parts = ["instruction", "due", "grace", "do-not-pay"];
        var request = _world.RequestOf(_world.Make(), NewRun);
        foreach (var state in new[] { "open", "closed", "inactive" })
        {
            _world.Events.Remove(_world.Events.Values.Where(r => r.Contains(EngineEventColumns.MemberKey)).Select(r => r.Id).SingleOrDefault());
            var existing = await SeedAsync(TaskOf(part, version: 3), state);

            foreach (var asked in parts)
            {
                var found = await new RenewalPeriodTaskGuard(_world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance).FindAsync(request, TaskOf(asked, version: 4), null, CancellationToken.None);
                found.Should().Be(new PeriodTaskLookup(asked == part ? existing : null, null), $"{state} {part}, asked for {asked}");
            }

            (await new RenewalPeriodTaskGuard(_world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance).FindAsync(request, TaskOf(part, version: 3), null, CancellationToken.None))
                .Should().Be(default(PeriodTaskLookup), "the same key is the claim's to answer");
        }
    }

    [Theory(DisplayName = "405n G1 must-fire: the same rule's Task for the member with another Task type is told apart, whatever its state, version and Action, also when its Action is about another right now (task 405ag); must-not-fire: another rule's, another member's, a row with no Task type, one whose key is not a Task's, and one beside the period's own Task")]
    [InlineData("an older version's", true)]
    [InlineData("closed", true)]
    [InlineData("inactive", true)]
    [InlineData("another Action's of the same right", true)]
    [InlineData("another rule's", false)]
    [InlineData("another member's", false)]
    [InlineData("it has no Task type", false)]
    [InlineData("its key is not a Task's", false)]
    [InlineData("its Action is about another right", true)]
    [InlineData("beside the period's Task", false)]
    public async Task ATaskOfAnotherType_IsToldApart(string what, bool found)
    {
        var source = what is "another Action's of the same right" or "its Action is about another right" ? RenewalWorld.OtherAction : RenewalWorld.ActionId;
        var rule = RenewalWorld.RuleOf(what == "another rule's" ? "ANOTHER-RULE" : RenewalWorld.RuleKey, 3);
        var trace = new DerivationTrace { Rule = rule, EffectiveDate = new LocalDate(2022, 6, 1), Steps = [], Facts = [], Authorities = [] };
        var other = await SeedAsync(RenewalWorld.TaskOf(source, trace, what == "another member's" ? "period:4/grace" : "period:4/due", "PAT.OLD.TYPE", new LocalDate(2026, 6, 1)),
            what is "closed" or "inactive" ? what : "open");
        _world.Events[other][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, source);
        if (what == "it has no Task type")
            _world.Events[other].Attributes.Remove(CreateTaskHandler.TypeCodeColumn);
        if (what == "its key is not a Task's")
            _world.Events[other][EngineEventColumns.IntentKey] = IntentId.Compute(source.ToString("D"), rule, IntentKind.UpdateField, "period:4/due");
        _world.Events[other].Sealed();
        if (what == "its Action is about another right")
            _world.Events[RenewalWorld.OtherAction][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
        Guid? existing = what == "beside the period's Task" ? await SeedAsync(TaskOf("due", version: 2), "closed") : null;

        var answer = await new RenewalPeriodTaskGuard(_world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance)
            .FindAsync(_world.RequestOf(_world.Make(), NewRun), TaskOf("due", version: 4), null, CancellationToken.None);

        answer.Should().Be(new PeriodTaskLookup(existing, null, null, found ? other : null));
    }

    [Fact(DisplayName = "405h with 405n G1: a row that is not verified is logged once by each look-up with its id and the reason, never with a stamp; another member's look-up skips it and says so")]
    public async Task ARowThatIsNotVerified_IsLoggedByIdAndReason()
    {
        var existing = await SeedAsync(TaskOf("due", version: 3), "open");
        _world.Events[existing][EngineEventColumns.ReleaseId] = "another-release";
        var logger = new Mock<ILogger<RenewalPeriodTaskGuard>>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var guard = new RenewalPeriodTaskGuard(_world.Entities.Object, logger.Object);
        var request = _world.RequestOf(_world.Make(), NewRun);

        (await guard.FindAsync(request, TaskOf("grace", version: 4), null, CancellationToken.None)).Should().Be(default(PeriodTaskLookup));
        var skipped = logger.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log)).Should().ContainSingle().Subject.Arguments[2].ToString();
        skipped.Should().Contain("another member").And.Contain(existing.ToString()).And.Contain(EngineRowSeal.SealMismatch).And.NotContain("another-release");
        logger.Invocations.Clear();

        (await guard.FindAsync(request, TaskOf("due", version: 4), null, CancellationToken.None)).Should().Be(new PeriodTaskLookup(null, null, existing));
        var line = logger.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log)).Should().ContainSingle().Subject.Arguments[2].ToString();
        line.Should().Contain(existing.ToString()).And.Contain(EngineRowSeal.SealMismatch).And.NotContain("another-release");
    }

    [Theory(DisplayName = "405n G1 (uac-r2 2026-12-24): asked for a held item, the look-up leaves out that one row by its id: the Task with the plan's own key is the period's Task; must-not-fire: the item itself, another held item with that key and a row that holds only the claim, none of which has a Task type")]
    [InlineData("the plan's own Task", true)]
    [InlineData("the item itself", false)]
    [InlineData("another held item", false)]
    [InlineData("a claim", false)]
    public async Task ForAHeldItem_OnlyItsOwnRowIsLeftOut(string what, bool found)
    {
        var plans = TaskOf("due", version: 4);
        var row = await SeedAsync(plans, "open");
        if (what != "the plan's own Task")
        {
            _world.Events[row].Attributes.Remove(CreateTaskHandler.TypeCodeColumn);
            _world.Events[row][EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
        }

        if (what == "a claim")
            _world.Events[row].Attributes.Remove(EngineEventColumns.MemberKey);
        _world.Events[row].Sealed();

        var answer = await new RenewalPeriodTaskGuard(_world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance)
            .FindAsync(_world.RequestOf(_world.Make(), NewRun), plans, what == "the item itself" ? row : Guid.NewGuid(), CancellationToken.None);

        answer.Should().Be(new PeriodTaskLookup(found ? row : null, null));
    }

    [Fact(DisplayName = "405h must-fire: a source Action that is not verified is logged once with its id and the reason, by the look-up of a period's Task and by the reading of an item's stored plan")]
    public async Task ASourceActionThatIsNotVerified_IsLogged()
    {
        var app = await _world.Entities.Object.GetCurrentIdentityIdAsync(CancellationToken.None);
        var action = Outcomes.Events.EventOutcomeTestData.EngineRow(RenewalWorld.OtherAction, ("createdby", new EntityReference("systemuser", app)));
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.RightId);
        _world.Events[RenewalWorld.OtherAction] = action.Sealed();
        action[EngineEventColumns.ReleaseId] = "another-release";
        var trace = new DerivationTrace { Rule = RenewalWorld.RuleOf(RenewalWorld.RuleKey, 3), EffectiveDate = new LocalDate(2022, 6, 1), Steps = [], Facts = [], Authorities = [] };
        var task = await SeedAsync(RenewalWorld.TaskOf(RenewalWorld.OtherAction, trace, "period:4/due", "PAT.RENEWAL", new LocalDate(2026, 6, 1)), "open");
        _world.Events[task][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, RenewalWorld.OtherAction);
        _world.Events[task][CreateTaskHandler.TypeCodeColumn] = TaskOf("due", version: 4).TypeCode;
        var item = EngineRowSeal.Verify(_world.Events[task].Sealed(), app).Verified!;
        var guardLog = new Admin.CapturingLogger<RenewalPeriodTaskGuard>();
        var recorderLog = new Admin.CapturingLogger<RunRecorder>();

        await new RenewalPeriodTaskGuard(_world.Entities.Object, guardLog).FindAsync(_world.RequestOf(_world.Make(), NewRun), TaskOf("due", version: 4), null, CancellationToken.None);
        (await new RunRecorder(_world.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, recorderLog)
            .ReadPlanOfItemAsync(item, RenewalWorld.RightId, RenewalWorld.ActionId, CancellationToken.None)).Trusted.Should().BeFalse();

        foreach (var entries in new[] { guardLog.Entries, recorderLog.Entries })
        {
            // The look-up reads the Action itself too, as a row of the right, and logs that check under its own path.
            entries.Where(e => e.Event == RulesExecutionEvents.EngineSealRefused && e.Message.Contains("] Action of", StringComparison.Ordinal)).Should().ContainSingle()
                .Which.Message.Should().Contain(RenewalWorld.OtherAction.ToString()).And.Contain(EngineRowSeal.SealMismatch).And.NotContain("another-release");
        }
    }

    /// <summary>A docket candidate of the right as the store leaves it, then with <paramref name="change"/>.</summary>
    private Guid SeedCandidate(int daysBack, Action<Entity>? change = null)
    {
        var candidate = Cand.Candidate(Cand.Signal(right: RenewalWorld.RightId, officeDate: Cand.OfficeDate.AddDays(-daysBack)));
        var body = CandidateEventCreator.BodyOf(candidate);
        body[EngineEventColumns.EngineSeal] = EngineRowSeal.ForCreate(candidate.Id, body);
        var row = CandidateWorld.RowOf(candidate.Id, body);
        row.Attributes.Remove(EngineEventColumns.CandidatePayload); // the look-up does not read the candidate's own columns
        row.Attributes.Remove(EngineEventColumns.CandidateFinished);
        row["createdby"] = new EntityReference("systemuser", RenewalWorld.App);
        row.RowVersion = "7";
        change?.Invoke(row);
        _world.Events[candidate.Id] = row;
        return candidate.Id;
    }

    [Fact(DisplayName = "500b must-fire: docket candidates of the right, with their own stamps unchanged, are not refused rows: the look-up logs and counts none and makes no read for them")]
    public async Task DocketCandidatesOfTheRight_AreNotRefusedRows()
    {
        for (var i = 0; i < 12; i++)
            SeedCandidate(i);
        var log = new Admin.CapturingLogger<RenewalPeriodTaskGuard>();
        var request = _world.RequestOf(_world.Make(), NewRun);
        var asked = 0;
        using var refusals = EngineSealRefusals.Begin((_, _) =>
        {
            asked++;
            return Task.FromResult(new HeldSecureAnswer(null, []));
        });
        _world.Log.Clear();

        (await new RenewalPeriodTaskGuard(_world.Entities.Object, log).FindAsync(request, TaskOf("due", version: 4), null, CancellationToken.None))
            .Should().Be(default(PeriodTaskLookup));

        log.Entries.Should().BeEmpty();
        (await CountedAsync()).Should().BeEmpty();
        asked.Should().Be(0);
        _world.Log.Should().ContainSingle("the one read of the right's rows");
        _world.Entities.Verify(e => e.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "500b must-fire: a row without a docket candidate's own unchanged stamps is logged and counted; one that names the period is too, whatever it is called, and still stops the second Task")]
    [InlineData("a Task given the type, without its rule stamps", false)]
    [InlineData("a damaged seal", false)]
    [InlineData("a key of another right", false)]
    [InlineData("its member is the period's", true)]
    [InlineData("its member is the period's, sealed again", true)]
    public async Task ARowThatIsNoProvenCandidate_IsLoggedAndCounted(string what, bool concerns)
    {
        Guid row;
        if (what.StartsWith("a Task", StringComparison.Ordinal))
        {
            row = await SeedAsync(TaskOf("grace", version: 3), "open");
            var stored = _world.Events[row];
            foreach (var column in new[] { EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash, EngineEventColumns.MemberKey, EngineEventColumns.SourceAction })
                stored.Attributes.Remove(column);
            stored[CreateTaskHandler.TypeCodeColumn] = DocketCandidate.TypeCode;
        }
        else
        {
            row = SeedCandidate(0, r =>
            {
                if (what == "a damaged seal")
                    r[EngineEventColumns.EngineSeal] = "v1:sha256:" + new string('0', 64);
                else if (what == "a key of another right")
                    r[EngineEventColumns.IntentKey] = "cand:" + Guid.NewGuid().ToString("N") + ":X:20260101";
                else
                    r[EngineEventColumns.MemberKey] = TaskOf("due", version: 4).MemberKey;
            });
            if (what.EndsWith("sealed again", StringComparison.Ordinal))
                _world.Events[row].Sealed();
        }

        var log = new Admin.CapturingLogger<RenewalPeriodTaskGuard>();
        var request = _world.RequestOf(_world.Make(), NewRun);
        using var refusals = EngineSealRefusals.Begin((_, _) => Task.FromResult(new HeldSecureAnswer(null, [])));

        var answer = await new RenewalPeriodTaskGuard(_world.Entities.Object, log).FindAsync(request, TaskOf("due", version: 4), null, CancellationToken.None);

        answer.Should().Be(new PeriodTaskLookup(null, null, concerns ? row : null));
        log.Entries.Should().ContainSingle().Which.Message.Should().Contain(row.ToString()).And.Contain(EngineRowSeal.NotEngine);
        (await CountedAsync()).Should().Equal(row);
    }

    [Fact(DisplayName = "500b must-not-fire: the look-up reads the seal check's columns and the row's state only, so it does not need the candidate's own columns to exist")]
    public async Task TheLookUp_ReadsNoColumnOfTheCandidate()
    {
        Microsoft.Xrm.Sdk.Query.QueryExpression? asked = null;
        _world.BeforeRead = q =>
        {
            asked ??= q;
            return Task.CompletedTask;
        };
        await new RenewalPeriodTaskGuard(_world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance)
            .FindAsync(_world.RequestOf(_world.Make(), NewRun), TaskOf("due", version: 4), null, CancellationToken.None);

        asked!.ColumnSet.Columns.Should().BeEquivalentTo(EngineRowSeal.With(EngineEventColumns.ConfirmationState, EventStateColumns.StateCode, EventStateColumns.StatusCode));
        asked.ColumnSet.Columns.Should().NotContain(["sprk_candidatepayload", "sprk_candidatefinished"]);
    }

    /// <summary>The rows a run's result would count as refused.</summary>
    private static async Task<IEnumerable<Guid>> CountedAsync()
    {
        var state = new RulesRunState { RunId = NewRun };
        await EngineSealRefusals.CountAsync(state, NullLogger.Instance, CancellationToken.None);
        return state.RefusedRows?.RowIds ?? [];
    }

    [Fact(DisplayName = "405n G1: an answer that is not whole is a fault, never 'none'")]
    public async Task APartialAnswer_IsAFault()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection { MoreRecords = true });

        await FluentActions.Awaiting(() => new RenewalPeriodTaskGuard(entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance).FindAsync(_world.RequestOf(_world.Make(), Run), TaskOf("due", 3), null, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    // ── Helpers ──

    private static CreateTaskIntent TaskOf(string part, int version)
    {
        var trace = new DerivationTrace { Rule = RenewalWorld.RuleOf(RenewalWorld.RuleKey, version), EffectiveDate = RenewalWorld.OldGrant, Steps = [], Facts = [], Authorities = [] };
        // One type for all four: only the member tells them apart.
        return RenewalWorld.TaskOf(RenewalWorld.ActionId, trace, "period:4/" + part, RenewalWorld.DeadlineType, new NodaTime.LocalDate(2026, 6, 1));
    }

    private async Task<Guid> SeedAsync(CreateTaskIntent intent, string state)
    {
        var request = _world.RequestOf(_world.Make(), Run);
        var route = new EngineRunRoute(EngineRunKind.Evaluation, Run);
        var create = PlanExecutor.ClaimOf(request, intent, ContentGate.Auto, OutcomeApplyMode.Apply,
            new CreateTaskHandler().ClaimColumns(ContextOf(request, intent)), GateSettings.None, decidedOn: null);
        var id = (await _world.CreateAsync(route, create, null, CancellationToken.None)).EventId!.Value;
        if (state != "open")
        {
            _world.Write(_world.Events[id], EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Closed));
            _world.Write(_world.Events[id], EventStateColumns.StateCode, new OptionSetValue(state == "inactive" ? 1 : 0));
        }

        return id;
    }

    private static OutcomeContext ContextOf(PlanExecutionRequest request, PlanIntent intent) =>
        new(request, intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, request.RunId));

    private static async Task<RenewalWriteProof> PassAsync(RenewalRightGuard.Session session, params Guid[] tasks) =>
        (await session.PassAsync(RenewalWorld.RuleKey, RenewalWorld.Period, tasks, raises: false, CancellationToken.None)).Proof!;

    private static Task<IpRenewalExpectedRow?> SpendAsync(RenewalWriteProof proof) =>
        proof.SpendAsync(RenewalWorld.RightId, Run, RenewalWorld.RuleKey, RenewalWorld.Period, CancellationToken.None);

    private async Task<EngineEventWriteResult> WriteDateAsync(RenewalWriteProof proof, Guid task, DateOnly due, bool final = false)
    {
        await SpendAsync(proof);
        var rule = RenewalWorld.RuleOf(RenewalWorld.RuleKey, 3);
        return await new EngineEventWriter(_world.Entities.Object, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance).UpdateAsync(
            new EngineRunRoute(EngineRunKind.Recalculation, Run),
            new EngineEventUpdate(task, new EngineEventStamp(rule.RuleKey, "3", "2027.Q1-full-draft", rule.ContentHash))
            {
                BaseDate = final ? null : due,
                FinalDueDate = final ? due : null,
                ExpectedRowVersion = proof.VersionOf(task),
            },
            CancellationToken.None);
    }
}
