using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405n over the whole job path: what the plan was made from is recorded by the real <c>RenewalInputsReader</c> with the plan, and read and compared
/// by it before each renewal write. The Action, the run and the release are the rig's; the renewal rows, claims, W3 and W5 are this class's world.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string SecondDueMember = "period:2/due";
    private const string FeePaid = "US.PAT.MAINT.FEE.PAID";

    [Theory(DisplayName = "405n must-fire: a first evaluation whose facts, Action type or base date changed after its own read writes no renewal row and no Task of the period; the rest of its plan runs, and the run is completed with diagnostics")]
    [InlineData("a fact")]
    [InlineData("the Action's type")]
    [InlineData("the Action's base date")]
    public async Task AFirstEvaluation_ThatIsOutOfDate_WritesNoRenewalPart(string changed)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        path.ChangeFacts = (read, facts) =>
        {
            if (read != 1)
            {
                if (changed == "a fact")
                    facts["asset.entitySize"] = FactValue.OfText("SMALL");
                return;
            }

            // The evaluation has read its Action and now reads its facts; the Action changes here.
            var action = new Dictionary<string, object>();
            if (changed == "the Action's type")
                action["sprk_eventtypecode"] = "US.PAT.OTHER";
            if (changed == "the Action's base date")
                action["sprk_basedate"] = new DateTime(2023, 6, 20);
            if (action.Count > 0)
                path.Rig.Rows.PersonWrite(EvaluationRig.ActionId, action);
        };

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        AssertOnlyTheRestRan(path);
    }

    [Fact(DisplayName = "405n: before a renewal write the facts are read again as the background run the job names")]
    public async Task TheFactsAreReadAgain_AsTheBackgroundRun()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.FactCallers.Skip(1).Should().NotBeEmpty().And.OnlyContain(c => c.Kind == Sprk.Bff.Api.Services.Rules.Facts.FactCallerKind.BackgroundSystem);
        _world.Renewals.Should().Be(1);
    }

    [Theory(DisplayName = "405n must-fire: a request that names no caller, or a signed-in user, reads no facts and writes nothing of the period; the delivery is tried again")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARequestWithoutABackgroundCaller_WritesNoRenewalPart(bool user)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        path.Request = r => r with
        {
            Caller = user ? Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForUser(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test"))) : null,
        };

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);

        path.FactCallers.Should().ContainSingle("only the evaluation read the facts");
        _world.Renewals.Should().Be(0);
        Members().Should().BeEmpty();
    }

    [Theory(DisplayName = "405n must-not-fire: a redelivery after the run wrote its own row, and the standing instruction's abandonment on it, is equal to its plan and finishes")]
    [InlineData(false, DueMember)]
    [InlineData(true, RecordMember)]
    public async Task ARedelivery_AfterTheRunsOwnWrites_Finishes(bool doNotRenew, string member)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew, realInputs: true);
        _world.FaultCreateOf = member;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        _world.Renewals.Should().Be(1, "the test's premise: the period was written");
        _world.RenewalOutcome().HasValue.Should().Be(doNotRenew);

        _world.FaultCreateOf = null;
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.Evaluations.Should().BeGreaterThan(0);
        path.State.Status.Should().Be(RulesRunStatus.Completed);
        Members().Should().Equal(member);
        OtherTasks().Should().Be(1);
        _world.Renewals.Should().Be(1);
    }

    [Theory(DisplayName = "405n: a run that stopped at its renewal and is taken up after a fact changed, or that has no recorded inputs, gets the rest of its plan and no renewal row, and is completed with diagnostics")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStaleRedrive_GetsTheRestOfItsPlan(bool noRecordedInputs)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        _world.WritesFault = true;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        OtherTasks().Should().Be(0, "the test's premise: the run stopped before the other Task");
        path.State.RenewalInputs.Should().NotBeNull();

        _world.WritesFault = false;
        if (noRecordedInputs)
        {
            var stored = path.State;
            stored.RenewalInputs = null;
            path.Rig.Rows.ForeignWrite(path.RunId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = stored.Serialize() });
        }
        else
        {
            path.ChangeFacts = (_, facts) => facts["asset.entitySize"] = FactValue.OfText("SMALL");
        }

        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        AssertOnlyTheRestRan(path);
    }

    [Fact(DisplayName = "405n: the run stores what its plan was made from, with the Action beside it, and never IP's row state or the row")]
    public async Task TheRun_StoresWhatItsPlanWasMadeFrom()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        var inputs = path.State.RenewalInputs!;
        (inputs.ActionTypeCode, inputs.ActionBaseDate, inputs.ActionRightId).Should().Be(("US.PAT.GRANTED", "2023-06-13", Right));
        (inputs.TextFormat, inputs.PlannerNumber).Should().Be((RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber),
            "read before the fingerprints are compared, and never inside them");
        inputs.Periods.Should().ContainSingle().Which.Should().Match<RenewalPeriodInput>(p =>
            p.RuleKey == RuleKey && p.Period == 1 && p.Slot.Length > 0 && p.Fingerprint!.Length > 0);
        var stored = path.Rig.Rows.Rows[path.RunId].GetAttributeValue<string>(RunRecorder.ResultColumn);
        stored.Should().NotContain(IpRenewalRowId.RowIdOf(Right, null, 1).ToString("D")).And.NotContain("rowVersion").And.NotContain("rowState");
        path.Executed!.Should().NotBeNull();
        System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(path.Executed!)).Should().NotContain(inputs.Periods[0].Fingerprint!, "not in the plan or its hash");
    }

    [Fact(DisplayName = "405n: facts that cannot be read again are retried with nothing of the period written, and the retry finishes")]
    public async Task FactsThatCannotBeReadAgain_AreRetried()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        path.ChangeFacts = (read, _) =>
        {
            if (read > 1)
                throw new TimeoutException("facts");
        };

        var (first, _) = await path.DeliverAsync(1);

        first.Status.Should().Be(JobStatus.Failed);
        path.State.Execution!.Code.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        (_world.Renewals, OtherTasks()).Should().Be((0, 0));

        path.ChangeFacts = null;
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);
        path.State.Status.Should().Be(RulesRunStatus.Completed);
        Members().Should().Equal(DueMember);
        _world.Renewals.Should().Be(1);
    }

    [Theory(DisplayName = "405n: IP has no stored date for the milestone the Action records, before the write or still at it: the plan counts from the Action's own date both times, so the period and its Task are written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheRecordedDate_IsTheActionsOwn(bool arrivesBeforeTheWrite)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        path.ChangeFacts = (read, facts) => facts["asset.dates.grant"] = read > 1 && arrivesBeforeTheWrite ? FactValue.OfDate(Grant) : FactValue.Null;

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.Status.Should().Be(RulesRunStatus.Completed);
        _world.Renewals.Should().Be(1);
        Members().Should().Equal(DueMember);
    }

    /// <summary>What keeps the comparison of a renewal plan from answering "equal", on the whole job path.</summary>
    private async Task<JobPath> NotEqualAsync(string why, bool switchedOn, bool doNotRenew = false)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew, realInputs: true, switchedOn);
        if (why == "not recorded")
        {
            // The period's row is open, and the plan's facts were read before it was there.
            await RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
            path.ChangeFacts = (_, facts) => NoRenewalYet(facts);
            return path;
        }

        path.ChangeFacts = (read, facts) =>
        {
            if (read == 1)
                return;
            if (why == "not read again")
                throw new TimeoutException("facts");
            facts["asset.entitySize"] = FactValue.OfText("SMALL");
        };
        return path;
    }

    private static void NoRenewalYet(Dictionary<string, FactValue> facts)
    {
        facts["asset.renewal.lastRecordedPeriod"] = FactValue.Null;
        facts["asset.renewal.lastPaidPeriod"] = FactValue.Null;
        facts["asset.renewal.openPeriodNumber"] = FactValue.Null;
        facts.Remove("asset.renewal");
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-23): while the renewal switch is off the comparison holds back no Task and asks for no retry: one delivery creates the period's Tasks and the rest, and the run is shown for review with what the comparison answered")]
    [InlineData("a changed fact", false, ExecutorCodes.RenewalSuperseded)]
    [InlineData("a changed fact", true, ExecutorCodes.RenewalSuperseded)]
    [InlineData("not read again", false, ExecutorCodes.RenewalInputsUnavailable)]
    [InlineData("not recorded", false, ExecutorCodes.RenewalInputsUnavailable)]
    public async Task WhileTheSwitchIsOff_TheTasksAreCreated(string why, bool doNotRenew, string code)
    {
        var path = await NotEqualAsync(why, switchedOn: false, doNotRenew);
        var renewals = _world.Renewals;

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        Members().Should().Equal(DueMember);
        (OtherTasks(), _world.Renewals).Should().Be((1, renewals));
        path.State.RenewalInputs.Should().Match<RenewalInputs>(i => (i == null) == (why == "not recorded"));
        path.State.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        path.State.Diagnostics.Should().ContainSingle().Which.Should().Match<RunDiagnostic>(d =>
            d.Kind == RunDiagnostics.RenewalInputsReviewKind && d.Severity == RunDiagnosticSeverity.Review && d.RuleKey == RuleKey && d.MemberKey == "period:1" && d.Code == code);
    }

    [Fact(DisplayName = "405n must-not-fire: while the renewal switch is off, a plan whose inputs are equal creates its Tasks and shows nothing")]
    public async Task WhileTheSwitchIsOff_EqualInputs_ShowNothing()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: false);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        Members().Should().Equal(DueMember);
        KindsOf(path).Should().BeEmpty();
        path.State.Status.Should().Be(RulesRunStatus.Completed);
    }

    [Fact(DisplayName = "405n: while the renewal switch is on, a plan whose facts name no open period although the period's row is open is not executed; the delivery is retried")]
    public async Task AnOpenRowTheFactsDoNotName_IsRetried()
    {
        var path = await NotEqualAsync("not recorded", switchedOn: true);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);

        path.State.ErrorCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        path.Executed.Should().BeNull();
        Members().Should().BeEmpty();

        path.ChangeFacts = (_, facts) =>
        {
            NoRenewalYet(facts);
            facts["asset.renewal.openPeriodNumber"] = FactValue.OfInteger(1);
        };
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);
        Members().Should().Equal(DueMember);
    }

    [Fact(DisplayName = "405n: a plan whose facts count other renewal rows than the ones there now is not executed; the delivery is retried")]
    public async Task RowsThatChangedAfterTheFacts_AreRetried()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        await RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
        Finish("paid"); // the facts below were read before it
        path.ChangeFacts = (_, facts) => NoRenewalYet(facts);
        var (rows, version) = (_world.Rows.Count, _world.Renewal.RowVersion);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);

        path.State.ErrorCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        path.Executed.Should().BeNull("a plan is never executed without its recorded inputs");
        (_world.Rows.Count, _world.Renewal.RowVersion).Should().Be((rows, version));
    }

    [Theory(DisplayName = "405ad: a plan whose facts name another last not payable period than the rows give is not executed and the delivery is retried; a fact that is left out is none; when both say the same the period after it is planned and written")]
    [InlineData("the row is not payable", null, false)]
    [InlineData("the row is not payable", 0, false)]
    [InlineData("the row is not payable", 2, false)]
    [InlineData("the row is not payable", 1, true)]
    [InlineData("the row is not payable, for two periods", 1, false)]
    [InlineData("there is no row", 1, false)]
    [InlineData("there is no row", null, true)]
    [InlineData("there is no row", 0, true)]
    public async Task Agrees_DifferentLastNotPayable_IsNotTheSame(string rows, int? fact, bool same)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        var notPayable = rows != "there is no row";
        if (notPayable)
        {
            await RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
            Finish("not payable");
            if (rows.EndsWith("for two periods", StringComparison.Ordinal))
                _world.Renewal[IpRenewalPeriodWriter.PeriodsCoveredColumn] = 2;
        }

        path.ChangeFacts = (_, facts) =>
        {
            NoRenewalYet(facts);
            if (fact is { } period)
                facts["asset.renewal.lastNotPayablePeriod"] = period == 0 ? FactValue.Null : FactValue.OfInteger(period);
        };
        var before = _world.Rows.Count;

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(same ? JobStatus.Completed : JobStatus.Failed);

        if (same)
        {
            path.State.Status.Should().Be(RulesRunStatus.Completed);
            _world.Rows.Values.Select(r => MemberOf(r)!).Where(m => m.EndsWith("/due", StringComparison.Ordinal)).Should().Equal(notPayable ? SecondDueMember : DueMember);
            return;
        }

        path.State.ErrorCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        path.Executed.Should().BeNull();
        _world.Rows.Should().HaveCount(before, "nothing of the plan ran");
    }

    [Theory(DisplayName = "405n with 405b: the completion Action of a paid period plans and writes the next one, also when its source Action was deleted; when the completion Action itself is gone, nothing of the period is written")]
    [InlineData("the source Action is there")]
    [InlineData("the source Action was deleted")]
    [InlineData("the completion Action was deleted after the facts were read")]
    public async Task ACompletionAction_WritesTheNextPeriod(string kind)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        await RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
        Finish("paid");
        var action = PaidAction(path);
        TheSourceAction(action, deleted: kind == "the source Action was deleted", keepsItsId: true);
        path.ChangeFacts = (read, facts) =>
        {
            PeriodOneIsPaid(facts);
            if (read == 1 && kind.StartsWith("the completion Action", StringComparison.Ordinal))
                path.Rig.Rows.Rows.TryRemove(EvaluationRig.ActionId, out _);
        };

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.Executed!.Intents.Select(i => i.MemberKey).Should().Contain(["period:2", SecondDueMember]);
        var gone = kind.StartsWith("the completion Action", StringComparison.Ordinal);
        _world.Renewals.Should().Be(gone ? 1 : 2);
        _world.Rows.Values.Select(r => MemberOf(r)!).Where(m => m.StartsWith("period:", StringComparison.Ordinal)).Should()
            .Equal(gone ? ["period:1"] : ["period:1", "period:2", SecondDueMember]);
        OtherTasks().Should().Be(1);
        path.State.Status.Should().Be(gone ? RulesRunStatus.CompletedWithDiagnostics : RulesRunStatus.Completed);
        (path.State.Diagnostics ?? []).Any(d => d.Kind == RunDiagnostics.RenewalSupersededKind).Should().Be(gone);
    }

    /// <summary>Gives <paramref name="action"/> its source Action and its seal; when that was deleted, Dataverse emptied both links and the provenance is as it was.</summary>
    private static void TheSourceAction(Entity action, bool deleted, bool keepsItsId)
    {
        var source = new EntityReference(EngineEventColumns.Table, Guid.NewGuid());
        action[EngineEventColumns.SourceAction] = action[EngineEventCreator.RegardingEventColumn] = source;
        if (keepsItsId)
        {
            action[EngineEventColumns.FieldProvenance] = FieldProvenance.With(null, [(EngineEventColumns.SourceAction,
                FieldProvenanceEntry.For(FieldValueSource.Engine, source.Id.ToString("D"), Run) with { SourceAction = source.Id.ToString("D") })]);
        }

        action.Sealed();
        if (deleted)
            action[EngineEventColumns.SourceAction] = action[EngineEventCreator.RegardingEventColumn] = null;
    }

    private static void PeriodOneIsPaid(Dictionary<string, FactValue> facts)
    {
        facts.Remove("asset.renewal");
        facts["asset.renewal.lastRecordedPeriod"] = FactValue.OfInteger(1);
        facts["asset.renewal.lastPaidPeriod"] = FactValue.OfInteger(1);
        facts["asset.renewal.openPeriodNumber"] = FactValue.Null;
    }

    [Fact(DisplayName = "405h with 405b: a completion Action whose source Action was deleted, and whose provenance does not name it, is refused: nothing of the next period is written and the right gets a review item")]
    public async Task ACompletionAction_WhoseDeletedSourceActionIsNotNamed_IsRefused()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        await RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
        Finish("paid");
        var action = PaidAction(path);
        TheSourceAction(action, deleted: true, keepsItsId: false);
        path.ChangeFacts = (_, facts) => PeriodOneIsPaid(facts);

        var outcome = (await path.DeliverAsync(1)).Outcome;

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, ExecutorCodes.SealRefused));
        path.Executed.Should().BeNull();
        _world.Renewals.Should().Be(1);
        path.State.Status.Should().Be(RulesRunStatus.Failed);
        path.State.Diagnostics.Should().ContainSingle().Which.Should().Match<RunDiagnostic>(d =>
            d.Kind == RunDiagnostics.CompletionActionUnprovenKind && d.Severity == RunDiagnosticSeverity.Review && d.Code == SourceDeletedAction.NoId && d.RightUnproven == true);
    }

    [Fact(DisplayName = "405h with #4382: a begun run of a source-deleted completion Action that is refused in between keeps its plan beside the review item; the delivery that has the Action verified finishes that plan and removes the item")]
    public async Task ABegunRun_RefusedInBetween_IsFinishedOnItsPlan_WithoutTheItem()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        await RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
        Finish("paid");
        var action = PaidAction(path);
        TheSourceAction(action, deleted: true, keepsItsId: true);
        path.ChangeFacts = (_, facts) => PeriodOneIsPaid(facts);
        _world.FaultCreateOf = SecondDueMember;
        await path.DeliverAsync(1);
        path.State.Execution.Should().NotBeNull("the test's premise: the plan began");
        var plan = path.State.PlanHash;

        var text = action[EngineEventColumns.FieldProvenance];
        action[EngineEventColumns.FieldProvenance] = null;
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Poisoned);
        path.State.PlanHash.Should().Be(plan);
        KindsOf(path).Should().Contain(RunDiagnostics.CompletionActionUnprovenKind);

        action[EngineEventColumns.FieldProvenance] = text;
        _world.FaultCreateOf = null;
        (await path.DeliverAsync(3)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.PlanHash.Should().Be(plan);
        KindsOf(path).Should().NotContain(RunDiagnostics.CompletionActionUnprovenKind);
        _world.Rows.Values.Select(r => MemberOf(r)!).Where(m => m.StartsWith("period:", StringComparison.Ordinal)).Should().BeEquivalentTo("period:1", "period:2", SecondDueMember);
    }

    /// <summary>The right these tests' renewal periods belong to.</summary>
    internal static Guid RenewalRight => Right;

    /// <summary>
    /// Task 405h: evaluates <paramref name="completion"/>, the completion Action of paid period 1 as a create stored it, from the job that create
    /// submitted: the real handler, input reader and executor over this class's world. The members of the renewal rows and Tasks there are then.
    /// </summary>
    internal static async Task<(JobOutcome Outcome, IReadOnlyList<string> Members)> EvaluateThePaidPeriodAsync(Entity completion, JobContract submitted)
    {
        var test = new DoNotRenewExecutionTests();
        var path = await JobPath.CreateAsync(test, doNotRenew: false, realInputs: true);
        await test.RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
        test.Finish("paid");
        completion[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        path.Rig.Rows.Rows[completion.Id] = completion;
        path.Rig.Rows.Versions[completion.Id] = 1;
        path.ChangeFacts = (_, facts) => PeriodOneIsPaid(facts);

        var outcome = (await path.DeliverAsync(1, submitted)).Outcome;
        return (outcome, test._world.Rows.Values.Select(r => MemberOf(r)!).Where(m => m.StartsWith("period:", StringComparison.Ordinal)).ToList());
    }

    /// <summary>The rig's Action as the engine's record that period 1 was paid.</summary>
    private static Entity PaidAction(JobPath path)
    {
        var action = path.Rig.Rows.Rows[EvaluationRig.ActionId];
        action["sprk_eventtypecode"] = FeePaid;
        action["sprk_basedate"] = new DateTime(2026, 12, 8);
        action[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        action[EngineEventColumns.RuleKey] = RuleKey;
        action[EngineEventColumns.RuleVersion] = "1";
        action[EngineEventColumns.ReleaseId] = "2027.Q1-draft2";
        action[EngineEventColumns.ContentHash] = "sha256:abc";
        action[EngineEventColumns.IntentKey] = CompletionActionKey.For(Right, FeePaid, 1);
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right);
        action[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        return action;
    }

    [Fact(DisplayName = "405n (uac-r2 2026-12-23) must-fire: with the renewal switch off a due Task closed as Completed gets no second Task: the evaluation of its completion Action plans the same period again and finds the closed Task")]
    public async Task WhileTheSwitchIsOff_ACompletedDueTask_GetsNoSecondTask()
    {
        await ExecuteAsync(Ordinary(Plan(await ContentAsync())), Run, switchedOn: false);
        var due = _world.Rows.Values.Single(r => MemberOf(r) == DueMember);
        due[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: false);
        var completion = PaidAction(path);
        completion[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Action);
        completion.Sealed();
        Action.Should().NotBe(EvaluationRig.ActionId, "the test's premise: another Action made the Task");
        _world.Entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(EngineEventColumns.Table, Action) { [EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, Right) });

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.Executed!.Intents.Select(i => i.MemberKey).Should().Contain(DueMember, "the test's premise: IP was not told, so the same period is planned again");
        _world.Renewals.Should().Be(0, "the switch is off");
        Members().Should().Equal(DueMember);
        _world.Rows.Values.Single(r => MemberOf(r) == DueMember).Should().BeSameAs(due);
        path.State.Execution!.Intents!.Single(i => i.IntentId == path.Executed.Intents.Single(p => p.MemberKey == DueMember).IntentId).Should().Match<IntentOutcome>(i =>
            i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == due.Id);
        OtherTasks().Should().Be(1, "the rest of the plan runs");
    }

    // ── Another planner, another text (uac-r2 2026-12-23): #4382 stands above a new plan ──

    /// <summary>
    /// What another version left on the run: its planner's number, the fingerprint that planner gives the same inputs (task 405ap), the number of its fingerprints' text, and
    /// another due date than this version plans.
    /// </summary>
    private static string StoreAsAnotherVersion(JobPath path, int plannerOffset, int textFormat, LocalDate? due = null, bool begun = true)
    {
        var state = path.State;
        var recorded = state.RenewalInputs!;
        recorded.Periods.Single().Fingerprint.Should().Be(FingerprintUnder(RenewalInputsFingerprint.PlannerNumber), "the helper's premise: the inputs of the run");
        var planner = RenewalInputsFingerprint.PlannerNumber + plannerOffset;
        state.RenewalInputs = recorded with { PlannerNumber = planner, TextFormat = textFormat, Periods = [recorded.Periods.Single() with { Fingerprint = FingerprintUnder(planner) }] };
        if (due is { } date)
        {
            var plan = EvaluateActionJobHandler.StoredPlanOf(state)!;
            plan = plan with { Intents = plan.Intents.Select(i => i is CreateTaskIntent { MemberKey: DueMember } task ? task with { DueDate = date } : i).ToList() };
            using var json = System.Text.Json.JsonDocument.Parse(PlanJson.Canonical(plan));
            (state.Plan, state.PlanHash) = (json.RootElement.Clone(), PlanJson.Hash(plan));
        }

        if (!begun)
            state.Execution = null;
        path.Rig.Rows.ForeignWrite(path.RunId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = state.Serialize() });
        return state.PlanHash!;

        string? FingerprintUnder(int number) => RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = recorded.Periods.Single().Slot,
            ReleaseContentHash = state.ReleaseContentHash!,
            Facts = FactSnapshot.Create(RenewalInputsFingerprint.Facts.Where(f => f.Value.IsInput).Select(f => KeyValuePair.Create(f.Key, FactValue.Null))
                .Concat(JobPath.FactsOf(path.DoNotRenew)).GroupBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Last())),
            RecordedDate = new RenewalMilestoneDate(recorded.RecordedFact!, Grant),
            Period = recorded.Periods.Single().Period,
            PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
            History = RenewalHistory.Of([]),
            ParentHistoryUnreadable = false,
            PlannerNumber = number,
        }).Value;
    }

    private static readonly LocalDate OtherDue = new(2026, 11, 30);

    private static string[] KindsOf(JobPath path) => (path.State.Diagnostics ?? []).Select(d => d.Kind).ToArray();

    private static string[] PlannedBy(int plannerOffset) => plannerOffset switch
    {
        < 0 => [RunDiagnostics.PlannedByEarlierVersionKind],
        > 0 => [RunDiagnostics.PlannedByLaterVersionKind],
        _ => [],
    };

    [Theory(DisplayName = "405n (#4382): a begun run is finished on the plan it began with, whichever planner made it: one set of Tasks, the stored plan's dates, and the run says when the planner was an earlier or a later one")]
    [InlineData(0, DueMember)]
    [InlineData(-1, DueMember)]
    [InlineData(1, DueMember)]
    [InlineData(0, OtherMember)]
    [InlineData(-1, OtherMember)]
    [InlineData(1, OtherMember)]
    public async Task ABegunRun_IsFinishedOnItsOwnPlan(int plannerOffset, string stoppedAt)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        _world.FaultCreateOf = stoppedAt;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var made = Members();
        made.Should().Equal(stoppedAt == DueMember ? [] : [DueMember], "the test's premise: how far the run came");
        var hash = StoreAsAnotherVersion(path, plannerOffset, RenewalInputsFingerprint.TextFormat, stoppedAt == DueMember ? OtherDue : null);

        _world.FaultCreateOf = null;
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        Members().Should().Equal(DueMember);
        OtherTasks().Should().Be(1);
        _world.Renewals.Should().Be(1);
        path.Rig.Rows.Runs.Should().ContainSingle("no run beside it");
        var state = path.State;
        state.PlanHash.Should().Be(hash, "no new plan over a begun run");
        if (stoppedAt == DueMember)
            _world.Row(DueMember)[EventStateColumns.DueDate].Should().Be("2026-11-30", "the stored plan's date, not this version's");
        state.RenewalInputs!.PlannerNumber.Should().Be(RenewalInputsFingerprint.PlannerNumber + plannerOffset, "the run keeps who planned");
        KindsOf(path).Should().Equal(PlannedBy(plannerOffset));
        state.Status.Should().Be(RulesRunStatus.Completed, "who planned is information: there is nothing for a person to do");
    }

    [Theory(DisplayName = "405ah: a begun run whose plan and claims were stored under planner 5 is another planner's: it is finished on its own plan, with the note of an earlier planner")]
    [InlineData(DueMember)]
    [InlineData(OtherMember)]
    public Task ABegunRunOfPlanner5_IsAnEarlierPlanners(string stoppedAt)
    {
        const int Offset = 5 - RenewalInputsFingerprint.PlannerNumber;
        PlannedBy(Offset).Should().Equal(RunDiagnostics.PlannedByEarlierVersionKind);
        return ABegunRun_IsFinishedOnItsOwnPlan(Offset, stoppedAt);
    }

    [Theory(DisplayName = "405am: a begun run whose plan and claims were stored under planner 6 is another planner's: it is finished on its own plan, with the note of an earlier planner")]
    [InlineData(DueMember)]
    [InlineData(OtherMember)]
    public Task ABegunRunOfPlanner6_IsAnEarlierPlanners(string stoppedAt)
    {
        const int Offset = 6 - RenewalInputsFingerprint.PlannerNumber;
        PlannedBy(Offset).Should().Equal(RunDiagnostics.PlannedByEarlierVersionKind);
        return ABegunRun_IsFinishedOnItsOwnPlan(Offset, stoppedAt);
    }

    [Theory(DisplayName = "405ap must-fire: a begun run of an earlier planner whose plan has the two alternatives gets neither side: IP is not asked again, the period is shown, a Task the run made stays as it is, and the rest of its plan runs")]
    [InlineData(6, RecordMember)]
    [InlineData(7, RecordMember)]
    [InlineData(7, OtherMember)]
    public async Task ABegunRunOfAnEarlierPlanner_WithTwoAlternatives_GetsNeitherSide(int planner, string stoppedAt)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: true, realInputs: true);
        var handed = new List<IReadOnlyList<IntentOutcome>?>();
        path.Request = request =>
        {
            handed.Add(request.EarlierIntents);
            return request;
        };
        _world.FaultCreateOf = stoppedAt;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var made = _world.Rows.Values.Where(r => MemberOf(r) is RecordMember or DueMember).Select(r => (r.Id, r.RowVersion, Columns: r.Attributes.ToDictionary(a => a.Key, a => a.Value))).ToList();
        made.Should().HaveCount(stoppedAt == RecordMember ? 0 : 1, "the test's premise: how far the run came");
        var ip = (_world.Renewals, _world.Renewal.RowVersion, _world.Transactions.Count, _world.Standing.Creates);
        var hash = StoreAsAnotherVersion(path, planner - RenewalInputsFingerprint.PlannerNumber, RenewalInputsFingerprint.TextFormat);

        _world.FaultCreateOf = null;
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        var raise = path.Executed!.Intents.OfType<RaiseRenewalIntent>().Single();
        handed.Should().HaveCount(2);
        handed[0].Should().BeNull("nothing went before");
        handed[1].Should().ContainSingle(i => i.IntentId == raise.IntentId && i.State == nameof(IntentState.Applied), "the run stored how its first delivery left the raise");
        var state = path.State;
        state.PlanHash.Should().Be(hash);
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        KindsOf(path).Should().BeEquivalentTo([RunDiagnostics.RenewalPeriodReviewKind, .. PlannedBy(-1)]);
        var period = path.Executed.Intents.Where(i => i.MemberKey.StartsWith("period:1", StringComparison.Ordinal)).Select(i => i.IntentId).ToList();
        state.Execution!.Intents!.Where(i => period.Contains(i.IntentId)).Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.AlreadyApplied), null),
            (nameof(IntentState.NotChosen), ExecutorCodes.RenewalPlannerTooOld),
            (nameof(IntentState.NotChosen), ExecutorCodes.RenewalPlannerTooOld));
        (_world.Renewals, _world.Renewal.RowVersion, _world.Transactions.Count, _world.Standing.Creates).Should().Be(ip, "IP is not asked");
        _world.Rows.Values.Where(r => MemberOf(r) is RecordMember or DueMember).Should().HaveCount(made.Count);
        foreach (var (id, version, columns) in made)
        {
            _world.Rows[id].RowVersion.Should().Be(version);
            _world.Rows[id].Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(columns);
        }

        OtherTasks().Should().Be(1);
    }

    [Fact(DisplayName = "405n: what the execution adds to a run that already holds as many review items as it keeps comes first, and the run says that something was left out")]
    public async Task AFullRun_SaysWhatWasLeftOut()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        _world.FaultCreateOf = DueMember;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var stored = path.State;
        stored.DiagnosticsTruncated.Should().BeFalse("the test's premise");
        stored.Diagnostics = Enumerable.Range(0, RulesRunState.MaxDiagnostics).Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: "R" + i)).ToList();
        path.Rig.Rows.ForeignWrite(path.RunId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = stored.Serialize() });

        _world.FaultCreateOf = null;
        path.ChangeFacts = (_, facts) => facts["asset.entitySize"] = FactValue.OfText("SMALL");
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.DiagnosticsTruncated.Should().BeTrue();
        KindsOf(path).Should().HaveCount(RulesRunState.MaxDiagnostics).And.StartWith(RunDiagnostics.RenewalSupersededKind);
    }

    [Theory(DisplayName = "405n (#4382): a begun run whose inputs changed gets nothing more of the period, whichever planner made its plan: superseded by name, the Tasks it made stay as they are, no new plan, and the rest of its plan runs")]
    [InlineData(0, DueMember)]
    [InlineData(-1, DueMember)]
    [InlineData(1, DueMember)]
    [InlineData(-1, OtherMember)]
    [InlineData(1, OtherMember)]
    public async Task ABegunRun_WhoseInputsChanged_IsSuperseded(int plannerOffset, string stoppedAt)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        _world.FaultCreateOf = stoppedAt;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var made = _world.Rows.Values.Where(r => MemberOf(r) == DueMember).Select(r => (r.Id, Columns: r.Attributes.ToDictionary(a => a.Key, a => a.Value))).ToList();
        made.Should().HaveCount(stoppedAt == DueMember ? 0 : 1);
        var version = _world.Renewal.RowVersion;
        var hash = StoreAsAnotherVersion(path, plannerOffset, RenewalInputsFingerprint.TextFormat);

        _world.FaultCreateOf = null;
        path.ChangeFacts = (_, facts) => facts["asset.entitySize"] = FactValue.OfText("SMALL");
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        var state = path.State;
        state.PlanHash.Should().Be(hash);
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        KindsOf(path).Should().BeEquivalentTo([RunDiagnostics.RenewalSupersededKind, .. PlannedBy(plannerOffset)]);
        PeriodCodes(path).Should().Equal(ExecutorCodes.RenewalSuperseded, ExecutorCodes.RenewalSuperseded);
        Members().Should().HaveCount(made.Count);
        foreach (var (id, columns) in made)
            _world.Rows[id].Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(columns);
        (_world.Renewals, _world.Renewal.RowVersion, OtherTasks()).Should().Be((1, version, 1));
        path.Rig.Rows.Runs.Should().ContainSingle();
    }

    [Theory(DisplayName = "405n: a begun run whose inputs are stored in another text gets nothing of the period, with a code of its own for a person, never 'changed' and never taken for equal; nothing is read for it, and the rest of its plan runs")]
    [InlineData(0, 1, false)]
    [InlineData(-1, 1, false)]
    [InlineData(1, 1, false)]
    [InlineData(0, 1, true)]
    [InlineData(-1, 1, true)]
    [InlineData(-1, -1, false)] // the text before this one
    [InlineData(RenewalInputsFingerprint.InstructionSourcePlanner - 1 - RenewalInputsFingerprint.PlannerNumber, 1, false)] // the last planner no renewal is raised from any more
    [InlineData(-RenewalInputsFingerprint.PlannerNumber, -RenewalInputsFingerprint.TextFormat, false)] // a run that recorded no number reads as 0
    public async Task ABegunRun_InAnotherText_WritesNothingOfThePeriod(int plannerOffset, int textOffset, bool factsChangedToo)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        _world.WritesFault = true;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var hash = StoreAsAnotherVersion(path, plannerOffset, RenewalInputsFingerprint.TextFormat + textOffset);
        var reads = path.Evaluations;

        _world.WritesFault = false;
        if (factsChangedToo)
            path.ChangeFacts = (_, facts) => facts["asset.entitySize"] = FactValue.OfText("SMALL");
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.Evaluations.Should().Be(reads, "no read makes the two comparable");
        var state = path.State;
        state.PlanHash.Should().Be(hash);
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        KindsOf(path).Should().BeEquivalentTo([RunDiagnostics.RenewalPeriodReviewKind, .. PlannedBy(plannerOffset)]);
        // Task 405ap: that no renewal is raised from the plan of a planner before InstructionSourcePlanner comes before every other answer about it.
        var code = RenewalInputsFingerprint.PlannerNumber + plannerOffset < RenewalInputsFingerprint.InstructionSourcePlanner ? ExecutorCodes.RenewalPlannerTooOld : ExecutorCodes.RenewalInputsNotComparable;
        PeriodCodes(path).Should().Equal(code, code);
        (_world.Renewals, OtherTasks()).Should().Be((0, 1));
        Members().Should().BeEmpty();
    }

    [Theory(DisplayName = "405n: a run whose execution has not begun is planned again by this version, whatever planner, inputs or text it stored: this version's plan, one set of Tasks, and nothing about another planner")]
    [InlineData(0, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(-1, 0, false)]
    [InlineData(1, 0, false)]
    [InlineData(-1, 0, true)]
    [InlineData(-1, 1, false)]
    public async Task ARunThatHasNotBegun_IsPlannedAgain(int plannerOffset, int textOffset, bool factsChanged)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        _world.WritesFault = true;
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var earlier = StoreAsAnotherVersion(path, plannerOffset, RenewalInputsFingerprint.TextFormat + textOffset, OtherDue, begun: false);

        _world.WritesFault = false;
        if (factsChanged)
            path.ChangeFacts = (_, facts) => facts["asset.entitySize"] = FactValue.OfText("SMALL");
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        var state = path.State;
        state.PlanHash.Should().NotBe(earlier);
        (state.RenewalInputs!.PlannerNumber, state.RenewalInputs.TextFormat).Should().Be((RenewalInputsFingerprint.PlannerNumber, RenewalInputsFingerprint.TextFormat));
        Members().Should().Equal(DueMember);
        _world.Row(DueMember)[EventStateColumns.DueDate].Should().NotBe("2026-11-30", "the due date is this version's");
        (_world.Renewals, OtherTasks()).Should().Be((1, 1));
        KindsOf(path).Should().BeEmpty();
        state.Status.Should().Be(RulesRunStatus.Completed);
    }

    /// <summary>The codes of the period's intents, all of them not chosen.</summary>
    private static IReadOnlyList<string?> PeriodCodes(JobPath path)
    {
        var period = path.Executed!.Intents.Where(i => i.MemberKey.StartsWith("period:1", StringComparison.Ordinal)).Select(i => i.IntentId).ToHashSet();
        var outcomes = path.State.Execution!.Intents!.Where(i => period.Contains(i.IntentId)).ToList();
        outcomes.Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen));
        return outcomes.Select(i => i.Code).ToList();
    }

    private void AssertOnlyTheRestRan(JobPath path)
    {
        var state = path.State;
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        state.Diagnostics.Should().ContainSingle(d => d.Kind == RunDiagnostics.RenewalSupersededKind);
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        var renewal = path.Executed!.Intents.Where(i => i.MemberKey.StartsWith("period:1", StringComparison.Ordinal)).Select(i => i.IntentId).ToHashSet();
        renewal.Should().HaveCount(2);
        state.Execution.Intents!.Where(i => renewal.Contains(i.IntentId)).Should()
            .OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
        state.Execution.Intents!.Where(i => !renewal.Contains(i.IntentId)).Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.Applied));
        (_world.Renewals, OtherTasks()).Should().Be((0, 1));
        Members().Should().BeEmpty();
        path.Notices.Rows.Should().HaveCount(2);
    }
}
