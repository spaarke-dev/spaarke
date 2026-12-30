using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;
using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionKey;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip.RenewalReleaseTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rule 22a): a recalculation, its apply and its rollback when the outcome of a renewal period was changed afterwards. Period 3
/// has the completion Action Paid, which made period 4's due Task (and <c>m1</c>, a Task of no period), and the completion Action Not payable.
/// </summary>
public class RecalculationCorrectionTests
{
    private const string Member = "period:4/due";
    private const string DueDate = EventStateColumns.DueDate;
    private static readonly Guid Third = Guid.Parse("405ad500-0000-4000-8000-0000000000a3");
    private static readonly Guid Evaluation = Guid.Parse("405ad500-0000-4000-8000-0000000e0001");
    private static readonly Guid Evaluation2 = Guid.Parse("405ad500-0000-4000-8000-0000000e0002");
    private static readonly Guid Run = Guid.Parse("405ad500-0000-4000-8000-0000000f0001");
    private static readonly Guid RollbackRun = Guid.Parse("405ad500-0000-4000-8000-0000000f0002");
    private static readonly LocalDate Due = new(2026, 6, 1);
    private static readonly LocalDate NewDue = new(2026, 6, 15);

    private static CreateTaskIntent Intent(Guid action, string member = Member, LocalDate? due = null, int version = 2) =>
        W.TaskIntent(member, version, due ?? NewDue, action: action);

    /// <summary>The world, with both Actions and, unless <paramref name="corrected"/> is false, the correction of Paid to Not payable.</summary>
    private static async Task<W> WorldAsync(bool corrected = true, bool switchedOn = true)
    {
        var world = new W { SwitchedOn = switchedOn };
        world.AddCompletion(W.Action, PaidAction, 3);
        world.AddCompletion(W.OtherAction, NotPayableAction, 3);
        world.AddPeriod(4);
        (await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(Member, 1, Due), W.TaskIntent("m1", 1, Due)), Evaluation, W.Release1))
            .State.Should().Be(PlanExecutionState.Executed);
        if (corrected)
            world.Mistakes.Settle(W.Right, 3, OutcomePaid, OutcomeNotPayable);
        return world;
    }

    /// <summary>What the job does with <paramref name="affected"/>: each Action to evaluate gives period 4's due Task, unless <paramref name="plans"/> says something else.</summary>
    private static Task<RecalculationChangeSet> ComputeAsync(W world, Func<Guid, PlanIntent[]?>? plans = null, params Guid[] affected) =>
        ComputeAsync(world, plans, _ => ActionEvaluationCodes.RightNoRun, affected);

    /// <summary>The same, with the code the job's evaluation gave an Action without a plan.</summary>
    private static async Task<RecalculationChangeSet> ComputeAsync(W world, Func<Guid, PlanIntent[]?>? plans, Func<Guid, string> code, Guid[] affected)
    {
        IReadOnlyList<Guid> actions = affected.Length == 0 ? [W.Action] : affected;
        var corrections = (await RecalculationCorrections.ReadAsync(world.Dataverse, world.Judge, actions, CancellationToken.None))!;
        var inputs = new List<RecalculationInput>();
        var unevaluated = new List<UnevaluatedAction>();
        foreach (var id in corrections.ToEvaluate(actions))
        {
            if ((plans is null ? [Intent(id)] : plans(id)) is not { } intents)
            {
                unevaluated.Add(new UnevaluatedAction(id, code(id)));
                continue;
            }

            var plan = W.PlanFor(id, W.Release2, intents);
            inputs.Add(new RecalculationInput(id, plan, W.Release2, world.Rows[id].GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id ?? W.Right)
            {
                Renewal = world.RenewalOf(plan),
            });
        }

        var set = await world.Service().ComputeAsync(Run, W.Release2, ChangeSetOrigin.Release, inputs, unevaluated, CancellationToken.None, corrections);
        set.Problem().Should().BeNull();
        return set;
    }

    private static Task<RecalculationWriteResult> ApplyAsync(W world, RecalculationChangeSet set) =>
        world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

    private static Task<RecalculationWriteResult> RollbackAsync(W world, RecalculationChangeSet set) =>
        world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

    private static DateOnly? DueOf(W world) => W.DateOf(world.TaskOf(Member), DueDate);

    /// <summary>The set says nothing about period 4's Task, and lists none to come for it.</summary>
    private static void SaysNothing(RecalculationChangeSet set) => set.Items.Should().NotContain(i => i.Key.MemberKey == Member);

    // ── Compute ──

    [Theory(DisplayName = "405ad: the later Action's plan updates the next period's Task: its source Action, key and right stay, there is one Task, and the guard asks about the later Action")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recalculation_TheLaterActionUpdatesTheNextPeriodsTask(bool laterIsAffected)
    {
        var world = await WorldAsync();
        var task = world.TaskOf(Member);
        string[] kept = [EngineEventColumns.MemberKey, EngineEventColumns.IntentKey, EngineEventColumns.RuleKey];
        var before = kept.Select(c => task.GetAttributeValue<string>(c)).ToList();

        var set = await ComputeAsync(world, affected: laterIsAffected ? [W.Action, W.OtherAction] : [W.Action]);

        var item = set.Items.Should().ContainSingle("the later Action lists no Task to come for the period, and m1 is not superseded").Subject;
        (item.Kind, item.Key.SourceActionId, item.AnsweringActionId, item.After).Should().Be((ChangeSetItemKind.Changed, W.Action, (Guid?)W.OtherAction, NewDue.ToDateOnly()));
        set.Renewals.Should().ContainSingle().Which.ActionId.Should().Be(W.OtherAction);
        (set.ErrorCount, set.UnchangedCount).Should().Be((1, 0), "m1 has no plan: it is counted as not evaluated");
        world.Log.Text.Should().Contain(RecalculationCodes.ActionUnevaluated);

        world.Asked.Clear();
        var applied = await ApplyAsync(world, set);

        applied.Items.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.Written);
        applied.Claims.Should().BeEmpty();
        world.Asked.Should().NotBeEmpty().And.OnlyContain(a => a == W.OtherAction);
        DueOf(world).Should().Be(NewDue.ToDateOnly());
        world.Members().Should().Equal(Member, "m1");
        task = world.TaskOf(Member);
        kept.Select(c => task.GetAttributeValue<string>(c)).Should().Equal(before);
        task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(W.Action);
        task.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(W.Right);
        task.GetAttributeValue<string>(EngineEventColumns.ReleaseId).Should().Be(W.Release2);
    }

    [Fact]
    public async Task Recalculation_LeavesTheCorrectedActionOut()
    {
        var world = await WorldAsync();

        var corrections = (await RecalculationCorrections.ReadAsync(world.Dataverse, world.Judge, [W.Action], CancellationToken.None))!;

        corrections.ToEvaluate([W.Action]).Should().Equal(W.OtherAction);
        corrections.Corrected.Should().Equal(new CorrectedSource(W.Action, 3, W.OtherAction));
    }

    [Fact]
    public async Task Recalculation_NoLaterAction_LeavesTheTask()
    {
        var world = await WorldAsync();
        world.Rows.Remove(W.OtherAction);

        var set = await ComputeAsync(world);

        set.Items.Should().BeEmpty();
        set.Omitted.Should().BeEmpty();
        set.ErrorCount.Should().Be(1, "m1");
    }

    [Fact]
    public async Task Recalculation_TheLaterActionCannotBeEvaluated_LeavesTheTask()
    {
        var set = await ComputeAsync(await WorldAsync(), _ => null);

        set.Items.Should().BeEmpty();
        set.ErrorCount.Should().Be(2, "the later Action, and m1");
    }

    [Fact]
    public async Task Recalculation_TrueOutcomeAbandoned_PlansNothing()
    {
        var world = await WorldAsync(corrected: false);
        world.Mistakes.Settle(W.Right, 3, OutcomePaid, OutcomeAbandoned);

        (await ComputeAsync(world)).Items.Should().BeEmpty("no Action answers, also not the Not payable one that is there");
    }

    [Fact]
    public async Task Recalculation_CorrectedTwice_TheLastSettlementAnswers()
    {
        var world = await WorldAsync(corrected: false);
        world.AddCompletion(Third, LapseAction, 3);
        world.Mistakes.Settle(W.Right, 3, OutcomePaid, OutcomeAbandoned);
        world.Mistakes.Settle(W.Right, 3, OutcomeAbandoned, OutcomeNotPayable);

        var set = await ComputeAsync(world, affected: [W.Action, W.OtherAction, Third]);

        set.Items.Should().ContainSingle().Which.AnsweringActionId.Should().Be(W.OtherAction);
    }

    [Theory]
    [InlineData("not verified")]
    [InlineData("closed")]
    [InlineData("another right")]
    public async Task Recalculation_NotVerified_Closed_OrSealedElsewhere_IsNotUpdated(string what)
    {
        var world = await WorldAsync();
        var task = world.TaskOf(Member);
        switch (what)
        {
            case "not verified":
                task[EngineEventColumns.EngineSeal] = "v1:" + new string('0', 64);
                break;
            case "closed":
                task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
                break;
            default:
                task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
                task.Sealed();
                break;
        }

        SaysNothing(await ComputeAsync(world, affected: [W.Action, W.OtherAction]));
    }

    [Theory(DisplayName = "405ad: no Task of the same rule, member and type in the later plan: not superseded and not made again, but counted for a person")]
    [InlineData("none", RecalculationCodes.AnsweringPlanDiffers)]
    [InlineData("rule", RecalculationCodes.AnsweringPlanDiffers)]
    [InlineData("type", RecalculationCodes.TaskOtherType)]
    public async Task ALaterPlanWithoutTheTask_IsListedForAPerson(string what, string code)
    {
        var world = await WorldAsync();
        var intent = Intent(W.OtherAction);
        var rule = W.Rule(2) with { RuleKey = "ANOTHER-RULE" };
        PlanIntent[] plan = what switch
        {
            "none" => [],
            "rule" => [intent with { Trace = intent.Trace with { Rule = rule }, IntentId = IntentId.Compute(W.OtherAction.ToString("D"), rule, IntentKind.CreateTask, Member) }],
            _ => [intent with { TypeCode = "PAT.OTHER" }],
        };

        var set = await ComputeAsync(world, _ => plan);

        set.Items.Should().BeEmpty();
        set.ErrorCount.Should().Be(2, "the period's Task, and m1");
        world.Log.Text.Should().Contain(code);
    }

    [Fact(DisplayName = "405ad must-fire: a Task of the next period that no Action has made is listed as one to come, beside the one the later Action answers for")]
    public async Task ATaskOfThePeriodThatIsNotThere_IsOneToCome()
    {
        var world = await WorldAsync();

        var set = await ComputeAsync(world, id => [Intent(id), Intent(id, "period:4/grace")]);

        set.Items.Select(i => (i.Kind, i.Key.SourceActionId, i.Key.MemberKey)).Should().BeEquivalentTo(
            [(ChangeSetItemKind.Changed, W.Action, Member), (ChangeSetItemKind.Created, W.OtherAction, "period:4/grace")]);
    }

    [Fact(DisplayName = "405ad: the later plan has two alternatives for the period: the corrected Action's Task is one side, so the other is not a Task to come")]
    public async Task TheOtherAlternativeOfThePeriod_IsNotOneToCome()
    {
        var world = await WorldAsync();

        var set = await ComputeAsync(world, id =>
        [
            Intent(id, "period:4/do-not-pay") with { Alternative = PlanAlternative.DoNotPayRecord, ClosedOutcome = ContentCompletionOutcome.Abandoned },
            Intent(id) with { Alternative = PlanAlternative.OpenTasks },
        ]);

        set.Items.Should().ContainSingle().Which.Kind.Should().Be(ChangeSetItemKind.Changed);
    }

    [Theory(DisplayName = "405ad must-fire: a record that does not say its period stops every renewal period of the right, also when no completion Action is calculated: nothing is listed for the period, the Action is named once, its other Tasks go on")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordWithoutAPeriod_StopsAnActionThatIsNoCompletion(bool hasTask)
    {
        var (world, set) = await FirstPeriodAsync(hasTask, hasTask ? ["m2"] : [Member, "m2"], withoutAPeriod: true);

        set.Items.Should().ContainSingle("neither a date, nor a Task to come, nor a superseded one of the period").Which.Key.MemberKey.Should().Be("m2");
        set.Omitted.Should().Equal(new OmittedAction(Third, ActionCorrectionCodes.RecordNotTrusted));
        set.ErrorCount.Should().Be(1);
        world.Mistakes.Reads.Should().BePositive();
    }

    [Fact(DisplayName = "405ad must-not-fire: a record of another period, one that is trusted, or an Action with nothing of a renewal period: the calculation is the same")]
    public async Task OtherRecords_DoNotStopAnActionThatIsNoCompletion()
    {
        var (_, set) = await FirstPeriodAsync(hasTask: true, [Member, "m2"], withoutAPeriod: false);
        set.Items.Should().HaveCount(2);
        set.Omitted.Should().BeEmpty();

        var world = await WorldAsync(corrected: false);
        world.Mistakes.InForce.Add(new IpClosedByMistake(W.Right, Guid.NewGuid(), null) { NotTrustedCode = "ip_record.changed" });
        world.Rows[Third] = new Entity(EngineEventColumns.Table, Third) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };
        set = await ComputeAsync(world, id => [Intent(id, "m2")], Third);
        set.Items.Should().ContainSingle();
        set.Omitted.Should().BeEmpty();
        world.Mistakes.Reads.Should().Be(0);
    }

    [Fact(DisplayName = "405ad must-fire: whether such a record is there cannot be read: the calculation answers nothing at all, with the code for another try")]
    public async Task WhetherARecordHasNoPeriod_CannotBeRead_FailsTheCalculation()
    {
        Func<Task> compute = () => FirstPeriodAsync(hasTask: false, [Member], withoutAPeriod: false, world => world.Mistakes.Fault = new TimeoutException());

        (await compute.Should().ThrowAsync<RenewalGuardUnavailableException>()).Which.Code.Should().Be(ActionCorrectionCodes.NotRead);
    }

    /// <summary>An Action that is no completion Action, with or without a Task of the period, calculated with <paramref name="planned"/>.</summary>
    private static async Task<(W World, RecalculationChangeSet Set)> FirstPeriodAsync(bool hasTask, string[] planned, bool withoutAPeriod, Action<W>? then = null)
    {
        var world = new W();
        world.AddPeriod(4);
        world.Rows[Third] = new Entity(EngineEventColumns.Table, Third) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };
        PlanIntent[] first = hasTask ? [Intent(Third, Member, Due, 1), Intent(Third, "m2", Due, 1)] : [Intent(Third, "m2", Due, 1)];
        (await world.EvaluateAsync(W.PlanFor(Third, W.Release1, first), Evaluation, W.Release1, Third)).State.Should().Be(PlanExecutionState.Executed);
        world.Mistakes.InForce.Add(new IpClosedByMistake(W.Right, Guid.NewGuid(), null)
        {
            RenewalId = withoutAPeriod ? null : Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(W.Right, null, 9),
            NotTrustedCode = "ip_record.changed",
        });
        then?.Invoke(world);
        return (world, await ComputeAsync(world, id => [.. planned.Select(m => Intent(id, m))], Third));
    }

    [Theory(DisplayName = "405ad must-fire: such a record that arrives after the calculation stops the period's date at the write and at the acceptance, whichever Action planned it; a Task of no period goes on")]
    [InlineData("apply")]
    [InlineData("rollback")]
    [InlineData("accept")]
    public async Task ARecordWithoutAPeriod_AfterTheCalculation_StopsTheWrite(string how)
    {
        var (world, set) = await FirstPeriodAsync(hasTask: true, [Member, "m2"], withoutAPeriod: false);
        world.Mistakes.InForce.Clear();
        if (how == "accept")
            world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var applied = how == "apply" ? null : await ApplyAsync(world, set);
        if (how == "rollback")
            world.InForce = W.Release1;
        var date = DueOf(world);
        world.Mistakes.InForce.Add(new IpClosedByMistake(W.Right, Guid.NewGuid(), null) { NotTrustedCode = "ip_record.changed" });

        if (how == "accept")
        {
            var held = applied!.Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;
            (await AcceptAsync(world, held)).Should().Match<FieldWriteResult>(r => r.Outcome == FieldWriteOutcome.Refused && r.Code == RenewalItemCodes.CannotTell);
        }
        else
        {
            var result = how == "rollback" ? await RollbackAsync(world, set) : await ApplyAsync(world, set);
            var item = result.Items.Single(i => i.TaskId == world.TaskOf(Member).Id);
            (item.State, item.Code).Should().Be((RecalculationItemState.Refused, ActionCorrectionCodes.RecordNotTrusted));
            result.Items.Single(i => i.TaskId == world.TaskOf("m2").Id).State.Should().Be(RecalculationItemState.Written);
        }

        DueOf(world).Should().Be(date);
    }

    [Fact]
    public async Task TwoActionsWithTheSameMember_DecideNothing()
    {
        var world = await WorldAsync();
        (await world.EvaluateAsync(W.PlanFor(W.OtherAction, W.Release1, Intent(W.OtherAction, due: Due, version: 1)), Evaluation2, W.Release1, W.OtherAction))
            .State.Should().Be(PlanExecutionState.Executed);
        world.Members().Count(m => m == Member).Should().Be(2);

        SaysNothing(await ComputeAsync(world, affected: [W.Action, W.OtherAction]));
        world.Log.Text.Should().Contain(RecalculationCodes.DuplicateTasks);
    }

    [Theory(DisplayName = "405ad: either Action held as secure: the date waits, with no item and nothing in the counts")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecureAction_OnlyWaits(bool later)
    {
        var world = await WorldAsync();
        world.Rows[later ? W.OtherAction : W.Action]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);

        var set = await ComputeAsync(world);

        set.Items.Should().BeEmpty();
        set.ErrorCount.Should().Be(0);
        set.SecureWaiting!.Items.Should().Be(2);
    }

    [Theory(DisplayName = "405ad: what cannot be told is left out for both Actions; every other item is the same, one by one, as without the case")]
    [InlineData("answers")]
    [InlineData("not trusted")]
    [InlineData("later Action")]
    [InlineData("one Action only")]
    public async Task Recalculation_AnotherAction_IsEvaluated(string cause)
    {
        var otherRight = Guid.NewGuid();
        async Task<RecalculationChangeSet> SetAsync(bool withTheCase)
        {
            var world = await WorldAsync(corrected: withTheCase);
            world.IpRights[otherRight] = new Entity("sprk_ipright", otherRight) { ["owningteam"] = new EntityReference("team", W.OrdinaryTeam) };
            if (withTheCase && cause == "answers")
                world.Mistakes.Settle(W.Right, 3, OutcomeNotPayable, null);
            if (withTheCase && cause == "not trusted")
                world.Mistakes.NotTrusted.Add(new IpSettledMistake(W.Right, Guid.NewGuid(), Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(W.Right, null, 3), null, 3) { NotTrustedCode = "a_later_code" });
            if (withTheCase && cause == "later Action")
                world.Rows[W.OtherAction]["createdby"] = new EntityReference("systemuser", W.Person);

            if (withTheCase && cause == "one Action only")
            {
                // Its rule is not in the release, so it cannot be told what it records; of the later Action it can.
                world.Rows[W.Action][EngineEventColumns.RuleVersion] = "9";
                world.Rows[W.Action].Sealed();
            }

            // Another period of the right, and the same period of another right.
            world.AddCompletion(Third, PaidAction, 5);
            await world.EvaluateAsync(W.PlanFor(Third, W.Release1, Intent(Third, "period:6/due", Due, 1), Intent(Third, "m2", Due, 1)), Evaluation2, W.Release1, Third);
            var ofOther = Guid.Parse("405ad500-0000-4000-8000-0000000000a4");
            world.AddCompletion(ofOther, PaidAction, 3, otherRight);
            var plan = W.PlanFor(ofOther, W.Release1, Intent(ofOther, Member, Due, 1));
            await world.Executor().ExecuteAsync(new PlanExecutionRequest(Evaluation2, ofOther, otherRight, null, W.Release1, "settings-1", "corr", plan,
                RenewalInputs: RenewalInputsDoubleOf(plan, otherRight), Caller: FactCaller.ForBackgroundRun()), CancellationToken.None);
            return await ComputeAsync(world, id => id == Third ? [Intent(id, "period:6/due"), Intent(id, "m2")] : [Intent(id)], W.Action, W.OtherAction, Third, ofOther);
        }

        var without = await SetAsync(false);
        var with = await SetAsync(true);

        without.Omitted.Should().BeEmpty();
        with.Omitted.Select(o => o.ActionId).Should().BeEquivalentTo(cause == "later Action" ? [W.Action] : new[] { W.Action, W.OtherAction });
        with.ErrorCount.Should().Be(with.Omitted.Count, "nothing else is an error");
        with.Items.Should().NotContain(i => i.Key.SourceActionId == W.Action || i.Key.SourceActionId == W.OtherAction);
        static IEnumerable<object?> Of(RecalculationChangeSet set) => set.Items.Where(i => i.Key.SourceActionId != W.Action && i.Key.SourceActionId != W.OtherAction)
            .Select(i => (object?)(i.Kind, i.Key, i.Column, i.Before, i.After, i.AnsweringActionId, i.ActionRightId));
        Of(with).Should().HaveCount(3).And.Equal(Of(without));
    }

    private static RenewalInputs? RenewalInputsDoubleOf(OutcomePlan plan, Guid right) => Execution.Core.RenewalInputsDouble.InputsOf(plan, right);

    [Fact(DisplayName = "405ad: a record that does not say its period leaves out every renewal period of the right, whichever Action planned it; Tasks of no period go on")]
    public async Task ARecordWithoutAPeriod_LeavesOutEveryPeriodOfTheRight()
    {
        var world = await WorldAsync(corrected: false);
        world.Rows[Third] = new Entity(EngineEventColumns.Table, Third) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };
        await world.EvaluateAsync(W.PlanFor(Third, W.Release1, Intent(Third, "period:9/due", Due, 1), Intent(Third, "m2", Due, 1)), Evaluation2, W.Release1, Third);
        world.Mistakes.InForce.Add(new IpClosedByMistake(W.Right, Guid.NewGuid(), null) { NotTrustedCode = "ip_record.changed" });

        var set = await ComputeAsync(world, id => [Intent(id, "period:9/due"), Intent(id, "period:10/due"), Intent(id, "m2")], W.Action, Third);

        set.Items.Should().ContainSingle().Which.Key.MemberKey.Should().Be("m2");
        set.Omitted.Should().Equal(new OmittedAction(W.Action, ActionCorrectionCodes.RecordNotTrusted));
    }

    // ── The set ──

    [Fact(DisplayName = "405ad: a stored set keeps both Actions of a date and the Actions left out, says that it is incomplete, and applying it does not settle them")]
    public async Task TheStoredSet_KeepsBothActions_AndSaysItIsIncomplete()
    {
        var world = await WorldAsync();
        world.AddCompletion(Third, PaidAction, 5);
        world.Mistakes.Settle(W.Right, 5, OutcomePaid, null);
        var set = await ComputeAsync(world, affected: [W.Action, Third]);
        set.Omitted.Should().Equal(new OmittedAction(Third, ActionCorrectionCodes.AnswersDiffer));

        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var stored = (await world.ChangeSets.Store.LoadAsync(Run, CancellationToken.None)).ChangeSet!;

        stored.Items.Should().Equal(set.Items);
        stored.Omitted.Should().Equal(set.Omitted);
        var applied = await ApplyAsync(world, stored);
        applied.Omitted.Should().Equal(set.Omitted);
        applied.IncompleteText.Should().Be(
            "This recalculation is incomplete: for some renewal periods it could not be checked which outcome holds, so their Tasks are not in it.");
        (await RollbackAsync(world, stored)).IncompleteText.Should().NotBeNull();
        (await ApplyAsync(world, set with { Omitted = [] })).IncompleteText.Should().BeNull();
    }

    [Fact]
    public async Task OnlyADateOfAPeriodsTask_NamesAnAnsweringAction()
    {
        var set = await ComputeAsync(await WorldAsync());
        var item = set.Items.Single();

        item.AnsweredBy(Guid.Empty).Problem().Should().NotBeNull();
        item.AnsweredBy(W.Action).Problem().Should().NotBeNull("it is the source Action itself");
        ChangeSetItem.Superseded(Guid.NewGuid(), item.Key).AnsweredBy(W.OtherAction).Problem().Should().NotBeNull();
        (set with { ErrorCount = 0, Omitted = [new OmittedAction(Third, "code")] }).Problem().Should().NotBeNull("an omitted Action is part of the error count");
        (set with { Omitted = [new OmittedAction(Third, "code"), new OmittedAction(Third, "code")], ErrorCount = 5 }).Problem().Should().NotBeNull();
    }

    // ── Apply and rollback ──

    /// <summary>Something that happens between the calculation and the write.</summary>
    private static void Happens(W world, string what)
    {
        switch (what)
        {
            case "corrected back":
                world.Mistakes.Settle(W.Right, 3, OutcomeNotPayable, OutcomePaid);
                break;
            case "corrected to nothing":
                world.Mistakes.Settle(W.Right, 3, OutcomeNotPayable, OutcomeAbandoned);
                break;
            case "cannot tell":
                world.Mistakes.Settle(W.Right, 3, OutcomeNotPayable, null);
                break;
            case "the later Action is another right's":
                var another = Guid.NewGuid();
                world.IpRights[another] = new Entity("sprk_ipright", another) { ["owningteam"] = new EntityReference("team", W.OrdinaryTeam) };
                world.Rows[W.OtherAction][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, another);
                world.Rows[W.OtherAction].Sealed();
                break;
            case "the source Action is not verified":
                world.Rows[W.Action][EngineEventColumns.RuleVersion] = "9";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(what));
        }
    }

    public static TheoryData<string, bool, bool> Changes()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var what in new[] { "corrected back", "corrected to nothing", "cannot tell", "the later Action is another right's", "the source Action is not verified" })
        {
            foreach (var switchedOn in new[] { true, false })
            {
                data.Add(what, switchedOn, false);
                data.Add(what, switchedOn, true);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405ad: the pair of Actions is asked again at the write, an apply's and a rollback's: not the same any more, nothing is written and the date is listed")]
    [MemberData(nameof(Changes))]
    public async Task ThePairChangedSince_IsNotWritten(string what, bool switchedOn, bool rollback)
    {
        var world = await WorldAsync(switchedOn: switchedOn);
        var set = await ComputeAsync(world);
        if (rollback)
        {
            (await ApplyAsync(world, set)).Items.Single().State.Should().Be(RecalculationItemState.Written);
            world.InForce = W.Release1;
        }

        var date = DueOf(world);
        Happens(world, what);

        var result = rollback ? await RollbackAsync(world, set) : await ApplyAsync(world, set);

        var item = result.Items.Should().ContainSingle().Subject;
        item.State.Should().Be(RecalculationItemState.Refused);
        item.Code.Should().BeOneOf(RecalculationCodes.AnsweringActionChanged, ActionCorrectionCodes.AnswersDiffer, ActionCorrectionCodes.AnswerNotVerified,
            ExecutorCodes.SealRefused);
        DueOf(world).Should().Be(date);
    }

    [Theory(DisplayName = "405ad must-fire: the source Action's row is there, says that it is the engine's and is not verified: the date it planned itself is not written either; a person's Action is as before")]
    [InlineData("apply", true)]
    [InlineData("rollback", true)]
    [InlineData("accept", true)]
    [InlineData("apply", false)]
    public async Task ASourceActionThatIsNotVerified_StopsItsOwnDate(string how, bool claims)
    {
        var world = await WorldAsync(corrected: false);
        if (how == "accept")
            world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var set = await ComputeAsync(world);
        set.Items.Single(i => i.Key.MemberKey == Member).AnsweringActionId.Should().BeNull();
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var applied = how == "apply" ? null : await ApplyAsync(world, set);
        if (how == "rollback")
            world.InForce = W.Release1;
        var date = DueOf(world);
        if (claims)
            world.Rows[W.Action][EngineEventColumns.RuleVersion] = "9";
        else
            world.Rows[W.Action] = new Entity(EngineEventColumns.Table, W.Action) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };

        if (how == "accept")
        {
            var held = applied!.Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;
            (await AcceptAsync(world, held)).Should().Match<FieldWriteResult>(r => r.Outcome == FieldWriteOutcome.Refused && r.Code == RenewalItemCodes.CannotTell);
        }
        else
        {
            var item = (how == "rollback" ? await RollbackAsync(world, set) : await ApplyAsync(world, set)).Items.Single(i => i.TaskId == world.TaskOf(Member).Id);
            (item.State, item.Code).Should().Be(claims ? (RecalculationItemState.Refused, ExecutorCodes.SealRefused) : (RecalculationItemState.Written, item.Code));
        }

        DueOf(world).Should().Be(claims ? date : NewDue.ToDateOnly());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePairCannotBeReadAtTheWrite_IsUnavailable(bool rollback)
    {
        var world = await WorldAsync();
        var set = await ComputeAsync(world);
        if (rollback)
        {
            await ApplyAsync(world, set);
            world.InForce = W.Release1;
        }

        world.Mistakes.Fault = new TimeoutException();
        var result = rollback ? await RollbackAsync(world, set) : await ApplyAsync(world, set);

        result.Items.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.Unavailable);
        result.RetryCode.Should().Be(ActionCorrectionCodes.NotRead);
    }

    [Fact(DisplayName = "405ad: a correction that arrives after the calculation: the source Action's own date is not written either")]
    public async Task ACorrectionAfterTheCalculation_StopsTheSourceActionsOwnDate()
    {
        var world = await WorldAsync(corrected: false);
        var set = await ComputeAsync(world, id => [Intent(id), Intent(id, "m1")]);
        set.Items.Should().OnlyContain(i => i.AnsweringActionId == null);
        world.Mistakes.Settle(W.Right, 3, OutcomePaid, OutcomeNotPayable);

        var applied = await ApplyAsync(world, set);

        applied.Items.Single(i => i.TaskId == world.TaskOf(Member).Id).Code.Should().Be(RecalculationCodes.AnsweringActionChanged);
        applied.Items.Single(i => i.TaskId == world.TaskOf("m1").Id).State.Should().Be(RecalculationItemState.Written, "a Task of no period is not asked about");
        DueOf(world).Should().Be(Due.ToDateOnly());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLaterActionBecameSecure_WaitsAtTheWrite(bool rollback)
    {
        var world = await WorldAsync();
        var set = await ComputeAsync(world);
        if (rollback)
        {
            await ApplyAsync(world, set);
            world.InForce = W.Release1;
        }

        var date = DueOf(world);
        world.Rows[W.OtherAction]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);

        var result = rollback ? await RollbackAsync(world, set) : await ApplyAsync(world, set);

        result.Items.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.HeldSecureWaiting);
        DueOf(world).Should().Be(date);
    }

    [Fact]
    public async Task Rollback_RestoresTheDate_WhenThePairIsTheSame()
    {
        var world = await WorldAsync();
        var set = await ComputeAsync(world);
        await ApplyAsync(world, set);
        world.InForce = W.Release1;

        (await world.Rollback().PreviewAsync(set, FactCaller.ForBackgroundRun(), CancellationToken.None)).Items.Single().State.Should().Be(RecalculationItemState.WouldBeWritten);
        (await RollbackAsync(world, set)).Items.Single().State.Should().Be(RecalculationItemState.Written);

        DueOf(world).Should().Be(Due.ToDateOnly());
    }

    [Theory(DisplayName = "405ad: a date a person changed is held as in any recalculation, and is accepted only while the same Action answers")]
    [InlineData(null)]
    [InlineData("corrected back")]
    [InlineData("fault")]
    public async Task APersonsDate_IsHeld_AndAcceptedWhileThePairIsTheSame(string? since)
    {
        var world = await WorldAsync();
        world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var set = await ComputeAsync(world);
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var held = (await ApplyAsync(world, set)).Items.Single();
        held.State.Should().Be(RecalculationItemState.Held);
        if (since == "fault")
            world.Mistakes.Fault = new TimeoutException();
        else if (since is not null)
            Happens(world, since);

        var accepted = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, world.TaskOf(Member).Id, W.Person, world.Rows[held.HeldChangeId!.Value].RowVersion, CancellationToken.None);

        (accepted.Outcome, accepted.Code).Should().Be(since switch
        {
            null => (FieldWriteOutcome.Written, null),
            "fault" => (FieldWriteOutcome.Refused, RenewalItemCodes.Unavailable),
            _ => (FieldWriteOutcome.Refused, RenewalItemCodes.OutOfDate),
        });
        DueOf(world).Should().Be(since is null ? NewDue.ToDateOnly() : new DateOnly(2026, 6, 20));
    }

    /// <summary>A person's date on the Task, and the later Action's date held for it and stored.</summary>
    private static async Task<(W World, Guid Held)> HeldAsync(bool switchedOn = true)
    {
        var world = await WorldAsync(switchedOn: switchedOn);
        world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var set = await ComputeAsync(world);
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var held = (await ApplyAsync(world, set)).Items.Single();
        held.State.Should().Be(RecalculationItemState.Held);
        // The Task is filed under no Action here, so its own check reads neither of the two.
        world.TaskOf(Member)[EngineEventCreator.RegardingEventColumn] = null;
        world.Log.Clear();
        return (world, held.HeldChangeId!.Value);
    }

    private static Task<FieldWriteResult> AcceptAsync(W world, Guid held) =>
        world.Accept().AcceptAsync(held, world.TaskOf(Member).Id, W.Person, world.Rows[held].RowVersion, CancellationToken.None);

    public static TheoryData<string, string, bool> HeldSecure()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var row in new[] { "the Task", "the source Action", "the answering Action" })
        {
            foreach (var how in new[] { "secure", "restricted", "undetermined", "secure while it is accepted" })
            {
                data.Add(row, how, true);
                data.Add(row, how, false);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405ad must-fire: a held date is accepted only while its Task, its source Action and the Action that answers are none of them secure, Restricted or undetermined, asked under the lease; otherwise it waits, and the answer and the log name no Action")]
    [MemberData(nameof(HeldSecure))]
    public async Task AnAcceptance_AsksTheTaskAndBothActions(string which, string how, bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);
        var row = which switch { "the Task" => world.TaskOf(Member), "the source Action" => world.Rows[W.Action], _ => world.Rows[W.OtherAction] };
        void Becomes()
        {
            if (how == "restricted")
                row[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
            else
                row["sprk_regardingmatter"] = new EntityReference("sprk_matter", how == "undetermined" ? Guid.NewGuid() : W.SecureMatter);
        }

        if (how == "secure while it is accepted")
            world.AfterFacts = Becomes;
        else
            Becomes();
        world.Updates.Clear();

        var result = await AcceptAsync(world, held);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode, DueDate));
        world.Updates.Should().BeEmpty();
        DueOf(world).Should().Be(new DateOnly(2026, 6, 20));
        EventStatusCode.IsOpenWork(world.Rows[held].GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value).Should().BeTrue();
        world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right)).Should().BeFalse("the lease is given back");
        foreach (var action in new[] { W.Action, W.OtherAction })
            world.Log.Text.Should().NotContain(action.ToString("D"));
    }

    // ── The right an engine Action is about (slice 5c) ──

    /// <summary>What the right becomes: owned as a secure record, under a secure family, Restricted, or not there.</summary>
    private static void TheRightBecomes(W world, string how)
    {
        var right = world.IpRights[W.Right];
        switch (how)
        {
            case "secure":
                right["owningteam"] = new EntityReference("team", W.SecureTeam);
                break;
            case "of a secure family":
                right["sprk_familyid"] = new EntityReference("sprk_ipfamily", W.Family);
                world.IpFamilies[W.Family]["owningteam"] = new EntityReference("team", W.SecureTeam);
                world.IpFamilies[W.Family]["sprk_issecure"] = true;
                right["owningteam"] = new EntityReference("team", W.SecureTeam);
                break;
            case "restricted":
                right[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
                break;
            case "undetermined":
                world.IpRights.Remove(W.Right);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(how));
        }
    }

    /// <summary>The Action's own source Action is deleted: Dataverse empties both links to it, so the row is not verified any more.</summary>
    private static void ItsSourceIsDeleted(W world, Guid action)
    {
        var row = world.Rows[action];
        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Third);
        row.Sealed();
        row.Attributes.Remove(EngineEventColumns.SourceAction);
        row.Attributes.Remove(EngineEventCreator.RegardingEventColumn);
    }

    public static TheoryData<string, string, bool> RightHeldSecure()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var when in new[] { "compute", "apply", "rollback", "accept" })
        {
            foreach (var how in new[] { "secure", "of a secure family", "restricted", "undetermined" })
            {
                data.Add(when, how, false);
                data.Add(when, how, true);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405ad must-fire: an engine Action's own right is secure, Restricted or undetermined: its dates wait at the calculation, the apply, the rollback and the acceptance, also when the Action's source Action was deleted")]
    [MemberData(nameof(RightHeldSecure))]
    public async Task TheRightOfAnEngineAction_IsAskedAboutToo(string when, string how, bool sourceDeleted)
    {
        var world = await WorldAsync(corrected: false);
        if (when == "accept")
            world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var set = when == "compute" ? null : await ComputeAsync(world);
        if (set is not null)
            (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var applied = when is "rollback" or "accept" ? await ApplyAsync(world, set!) : null;
        if (when == "rollback")
            world.InForce = W.Release1;
        var date = DueOf(world);
        if (sourceDeleted)
            ItsSourceIsDeleted(world, W.Action);
        TheRightBecomes(world, how);
        world.Updates.Clear();

        switch (when)
        {
            case "compute":
                // With its source Action deleted the job does not evaluate the Action and its right cannot be told: it is counted apart, by its reason only.
                set = await ComputeAsync(world, id => sourceDeleted ? null : [Intent(id), Intent(id, "m1")]);
                set.Items.Should().BeEmpty();
                (set.ErrorCount, set.UnchangedCount).Should().Be((0, 0));
                (set.SecureWaiting!.Items > 0).Should().Be(!sourceDeleted);
                set.NotCalculated.Should().Equal(sourceDeleted ? [new NotCalculatedActions(ExecutorCodes.SealRefused, 1)] : []);
                break;
            case "accept":
                var held = applied!.Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;
                (await AcceptAsync(world, held)).Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode, DueDate));
                break;
            default:
                (when == "apply" ? await ApplyAsync(world, set!) : await RollbackAsync(world, set!)).Items
                    .Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting);
                break;
        }

        world.Updates.Should().BeEmpty();
        DueOf(world).Should().Be(date);
    }

    [Theory(DisplayName = "405ad must-not-fire: the right is ordinary: an engine Action that is not verified keeps its own code at the write, and one whose source Action's own source was deleted is as before")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOrdinaryRight_LeavesTheOtherCodesAsTheyAre(bool sourceDeleted)
    {
        var world = await WorldAsync(corrected: false);
        var set = await ComputeAsync(world);
        if (sourceDeleted)
            ItsSourceIsDeleted(world, W.Action);

        var item = (await ApplyAsync(world, set)).Items.Single(i => i.TaskId == world.TaskOf(Member).Id);

        (item.State, item.Code).Should().Be(sourceDeleted ? (RecalculationItemState.Refused, ExecutorCodes.SealRefused) : (RecalculationItemState.Written, item.Code));
    }

    /// <summary>Makes <paramref name="action"/> one the job does not evaluate for the reason <paramref name="code"/>, and answers the code.</summary>
    private static string NotEvaluated(W world, Guid action, string code)
    {
        var row = world.Rows[action];
        if (code == ExecutorCodes.SealRefused)
        {
            row[EngineEventColumns.RuleVersion] = "9";
        }
        else if (code == EvaluateActionJobHandler.EngineActionUntrustedCode)
        {
            row["createdby"] = new EntityReference("systemuser", W.Person);
        }
        else if (code == EvaluateActionJobHandler.EngineRightMissingCode)
        {
            row.Attributes.Remove(EngineEventColumns.EngineRight);
            row.Sealed();
        }

        return code;
    }

    private const string NotCalculatedStart =
        "Some Actions were not calculated, because it could not be checked which right they are about. Somebody has to look at them. ";

    [Theory(DisplayName = "405ad must-fire: an engine Action whose right cannot be told, or that names two, has a count of its own by its reason: no error, not waiting, not nothing to change; the person who looks reads it, before and after an apply, and no id is in it")]
    [InlineData(EvaluateActionJobHandler.EngineActionUntrustedCode, "not recorded by the rules engine's own account: 1.")]
    [InlineData(ExecutorCodes.SealRefused, "changed after the rules engine recorded it, or its source Action cannot be confirmed: 1.")]
    [InlineData(EvaluateActionJobHandler.EngineRightMissingCode, "no right recorded: 1.")]
    [InlineData(ActionEvaluationCodes.RightLinkMismatch, "different rights recorded: 1.")]
    public async Task AnEngineActionWithoutAKnownRight_HasACountOfItsOwn(string code, string text)
    {
        var world = await WorldAsync(corrected: false);
        NotEvaluated(world, W.Action, code);
        world.Log.Clear();

        var set = await ComputeAsync(world, _ => null, _ => code, [W.Action]);

        set.NotCalculated.Should().Equal(new NotCalculatedActions(code, 1));
        set.NotCalculatedText.Should().Be(NotCalculatedStart + text);
        (set.Items.Count, set.ErrorCount, set.UnchangedCount, set.SecureWaiting!.Items).Should().Be((0, 0, 0, 0));
        world.Log.Text.Should().Contain($"{code}=1").And.NotContain(W.Action.ToString("D"));

        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        string.Join("|", world.ChangeSets.BlobTexts()).Should().Contain($"\"notCalculated\":[{{\"code\":\"{code}\",\"count\":1}}]").And.NotContain(W.Action.ToString("D"));
        var stored = (await world.ChangeSets.Store.LoadAsync(Run, CancellationToken.None)).ChangeSet!;
        stored.NotCalculated.Should().Equal(set.NotCalculated);
        foreach (var result in new[] { await ApplyAsync(world, stored), await RollbackAsync(world, stored) })
        {
            result.NotCalculated.Should().Equal(set.NotCalculated);
            result.NotCalculatedText.Should().Be(set.NotCalculatedText);
        }
    }

    // ── An Action whose source Action was deleted, and whose own right is proven ──

    /// <summary><see cref="ItsSourceIsDeleted"/>, for an Action recorded with the id of its source Action, as every completion Action is.</summary>
    private static void ItsSourceIsDeletedAndNamed(W world, Guid action, string? key = null)
    {
        var row = world.Rows[action];
        row["sprk_basedate"] = new DateTime(2026, 5, 4);
        row[EngineEventColumns.IntentKey] = key ?? row[EngineEventColumns.IntentKey];
        row[EngineEventColumns.FieldProvenance] =
            $"{{\"v\":1,\"fields\":{{\"sprk_sourceaction\":{{\"source\":\"Engine\",\"hash\":\"sha256:x\",\"sourceAction\":\"{Third:D}\"}}}}}}";
        world.Rows.Remove(Third);
        ItsSourceIsDeleted(world, action);
    }

    private static Dictionary<Guid, Dictionary<string, object>> RowsOf(W world) =>
        world.Rows.ToDictionary(r => r.Key, r => r.Value.Attributes.ToDictionary(a => a.Key, a => a.Value));

    private const string SourceDeletedText = "Actions not calculated, because the Action they came from was deleted: 1. The dates of their Tasks stay as they are.";

    [Theory(DisplayName = "405ad must-fire: an Action whose source Action was deleted and whose own right is proven is a case of its own: not one whose right cannot be told, no error, not waiting; the text says so; nothing is evaluated or written for it")]
    [InlineData(null)]
    [InlineData("an-action-that-completes-no-renewal-period")]
    public async Task AnActionWhoseSourceWasDeleted_IsACaseOfItsOwn(string? key)
    {
        var world = await WorldAsync(corrected: false);
        ItsSourceIsDeletedAndNamed(world, W.Action, key);
        world.Log.Clear();
        world.Asked.Clear();
        world.Updates.Clear();
        var before = RowsOf(world);

        var set = await ComputeAsync(world, _ => null, _ => ExecutorCodes.SealRefused, [W.Action]);

        set.NotCalculated.Should().Equal(new NotCalculatedActions(RecalculationCodes.SourceActionDeleted, 1));
        set.NotCalculatedText.Should().Be(SourceDeletedText);
        (set.Items.Count, set.ErrorCount, set.UnchangedCount, set.SecureWaiting!.Items).Should().Be((0, 0, 0, 0));
        world.Log.Text.Should().Contain($"{RecalculationCodes.SourceActionDeleted}=1").And.NotContain(W.Action.ToString("D")).And.NotContain(W.Right.ToString("D"));

        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        string.Join("|", world.ChangeSets.BlobTexts()).Should().NotContain(W.Action.ToString("D")).And.NotContain(W.Right.ToString("D"));
        var stored = (await world.ChangeSets.Store.LoadAsync(Run, CancellationToken.None)).ChangeSet!;
        stored.NotCalculated.Should().Equal(set.NotCalculated);
        foreach (var result in new[] { await ApplyAsync(world, stored), await RollbackAsync(world, stored) })
        {
            result.Items.Should().BeEmpty();
            result.NotCalculatedText.Should().Be(SourceDeletedText);
        }

        world.Updates.Should().BeEmpty("the answer writes no field");
        world.Asked.Should().BeEmpty("nothing is planned from it");
        RowsOf(world).Should().BeEquivalentTo(before, "no row is changed, linked or made");
    }

    [Theory(DisplayName = "405an must-fire: such an Action that is filed under its own sealed right since is the same case, at the calculation and at an apply; nothing is written")]
    [InlineData("compute")]
    [InlineData("apply")]
    public async Task ADeletedSource_AndAFilingUnderItsOwnRight_IsTheSameCase(string when)
    {
        var world = await WorldAsync(corrected: false);
        var set = await ComputeAsync(world);
        ItsSourceIsDeletedAndNamed(world, W.Action);
        var row = world.Rows[W.Action];
        row[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", row.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id);
        world.Updates.Clear();
        var before = RowsOf(world);

        if (when == "compute")
            (await ComputeAsync(world, _ => null, _ => ExecutorCodes.SealRefused, [W.Action])).NotCalculated.Should().Equal(new NotCalculatedActions(RecalculationCodes.SourceActionDeleted, 1));
        else
            (await ApplyAsync(world, set)).Items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.SourceActionDeleted);

        world.Updates.Should().BeEmpty();
        RowsOf(world).Should().BeEquivalentTo(before);
    }

    public static TheoryData<string, string> DeletedSourceAtAWrite()
    {
        var data = new TheoryData<string, string>();
        foreach (var when in new[] { "compute", "apply", "rollback", "accept" })
        {
            foreach (var how in new[] { "ordinary", "secure", "of a secure family", "restricted", "undetermined" })
                data.Add(when, how);
        }

        return data;
    }

    [Theory(DisplayName = "405ad must-fire: the source Action was deleted after the calculation: an ordinary right is no permission to write, the apply, the rollback and the acceptance refuse by the name of the case; a secure, Restricted or undetermined one waits, and the name is not shown")]
    [MemberData(nameof(DeletedSourceAtAWrite))]
    public async Task ADeletedSource_IsNoPermissionToWrite(string when, string how)
    {
        var world = await WorldAsync(corrected: false);
        if (when == "accept")
            world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var set = await ComputeAsync(world);
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var applied = when is "rollback" or "accept" ? await ApplyAsync(world, set) : null;
        if (when == "rollback")
            world.InForce = W.Release1;
        ItsSourceIsDeletedAndNamed(world, W.Action);
        if (how != "ordinary")
            TheRightBecomes(world, how);
        world.Updates.Clear();
        var before = RowsOf(world);

        switch (when)
        {
            case "compute":
                set = await ComputeAsync(world, id => [Intent(id), Intent(id, "m1")]);
                set.Items.Should().BeEmpty();
                set.NotCalculated.Should().Equal(how == "ordinary" ? [new NotCalculatedActions(RecalculationCodes.SourceActionDeleted, 1)] : []);
                (set.SecureWaiting!.Items > 0).Should().Be(how != "ordinary");
                break;
            case "accept":
                var held = applied!.Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;
                var accepted = await AcceptAsync(world, held);
                (accepted.Outcome, accepted.Code, accepted.Now?.Id).Should().Be(how == "ordinary"
                    ? (FieldWriteOutcome.Refused, RenewalItemCodes.SourceActionDeleted, held) : (FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode, (Guid?)null));
                break;
            default:
                var result = when == "apply" ? await ApplyAsync(world, set) : await RollbackAsync(world, set);
                result.Items.Should().NotBeEmpty().And.OnlyContain(i => how == "ordinary"
                    ? i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.SourceActionDeleted
                    : i.State == RecalculationItemState.HeldSecureWaiting && i.Code == UpdateFieldHandler.HeldSecureWaitingCode);
                result.Claims.Should().BeEmpty("no row is made for it");
                break;
        }

        world.Updates.Should().BeEmpty("the answer writes no field");
        RowsOf(world).Should().BeEquivalentTo(before, "no row is changed, linked or made");
    }

    [Fact(DisplayName = "405ad must-fire: a secure Task of such an Action waits, whatever is said of the Action")]
    public async Task ASecureTask_OfAnActionWhoseSourceWasDeleted_Waits()
    {
        var world = await WorldAsync(corrected: false);
        var set = await ComputeAsync(world);
        ItsSourceIsDeletedAndNamed(world, W.Action);
        var task = world.TaskOf(Member);
        task["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);

        (await ApplyAsync(world, set)).Items.Where(i => i.TaskId == task.Id).Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting);
    }

    [Fact(DisplayName = "405ad must-fire: the claim of a Task whose dates stand is refused by the name of the case")]
    public async Task AClaimOnlyItem_OfAnActionWhoseSourceWasDeleted_IsRefused()
    {
        var world = await WorldAsync(corrected: false);
        var set = await ComputeAsync(world);
        var item = ChangeSetItem.ClaimOnly(ChangeSets.TaskId(1), new ChangeSetMatchKey(W.Action, "R-1", "m1"), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, null, null, W.Right);
        ItsSourceIsDeletedAndNamed(world, W.Action);

        (await ApplyAsync(world, set with { Items = [item] })).Claims.Should().Equal(
            new RecalculationClaimOutcome(item.TaskId!.Value, EngineEventCreateOutcome.Refused, null, RecalculationCodes.SourceActionDeleted));
    }

    [Theory(DisplayName = "405ad must-fire: two Actions decide a date, one lost its source Action and the other is secure: it waits, and the name is not shown")]
    [InlineData("apply")]
    [InlineData("accept")]
    public async Task OfTwoActions_WaitingGoesFirst(string when)
    {
        var (world, held) = await HeldAsync();
        var set = await ComputeAsync(world);
        ItsSourceIsDeletedAndNamed(world, W.Action);
        world.Rows[W.OtherAction]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
        world.Updates.Clear();

        if (when == "accept")
            (await AcceptAsync(world, held)).Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode, DueDate));
        else
            (await ApplyAsync(world, set)).Items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting);
        world.Updates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ad must-not-fire: an Action with an empty source link that is not proven stays one whose right cannot be told")]
    [InlineData("the source Action exists")]
    [InlineData("no id of it")]
    [InlineData("the id of another")]
    [InlineData("another value changed")]
    [InlineData("a link to another right")]
    public async Task AnEmptySourceLink_ThatIsNotProven_CannotBeTold(string how)
    {
        var world = await WorldAsync(corrected: false);
        ItsSourceIsDeletedAndNamed(world, W.Action);
        var row = world.Rows[W.Action];
        switch (how)
        {
            case "the source Action exists":
                world.Rows[Third] = new Entity(EngineEventColumns.Table, Third) { RowVersion = "1" };
                break;
            case "no id of it":
                row.Attributes.Remove(EngineEventColumns.FieldProvenance);
                break;
            case "the id of another":
                row[EngineEventColumns.FieldProvenance] =
                    row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Replace(Third.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
                break;
            case "another value changed":
                row[EngineEventColumns.RuleVersion] = "9";
                break;
            default:
                var another = Guid.NewGuid();
                world.IpRights[another] = new Entity("sprk_ipright", another) { ["owningteam"] = new EntityReference("team", W.OrdinaryTeam) };
                row[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", another);
                break;
        }

        var set = await ComputeAsync(world, _ => null, _ => ExecutorCodes.SealRefused, [W.Action]);

        set.NotCalculated.Should().Equal(new NotCalculatedActions(ExecutorCodes.SealRefused, 1));
        set.NotCalculatedText.Should().StartWith(NotCalculatedStart).And.NotContain("was deleted");
    }

    [Theory(DisplayName = "405ad must-fire: whether the source Action exists cannot be read: a fault, tried again, never a right that cannot be told; the next try answers")]
    [InlineData("compute")]
    [InlineData("apply")]
    [InlineData("accept")]
    public async Task WhetherTheSourceExists_CannotBeRead_IsAFault(string when)
    {
        var world = await WorldAsync(corrected: false);
        if (when == "accept")
            world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var set = await ComputeAsync(world);
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        var held = when == "accept" ? (await ApplyAsync(world, set)).Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value : Guid.Empty;
        ItsSourceIsDeletedAndNamed(world, W.Action);
        world.Updates.Clear();
        world.BeforeSource = () => throw new TimeoutException("throttled");

        if (when == "accept")
        {
            (await AcceptAsync(world, held)).Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, RenewalItemCodes.Unavailable, DueDate));
            world.BeforeSource = null;
            (await AcceptAsync(world, held)).Code.Should().Be(RenewalItemCodes.SourceActionDeleted);
        }
        else
        {
            async Task<string?> Answer() => when == "apply"
                ? (await ApplyAsync(world, set)).Items.First().Code
                : (await ComputeAsync(world, _ => null, _ => ExecutorCodes.SealRefused, [W.Action])).NotCalculated.Single().Code;
            (await FluentActions.Awaiting(Answer).Should().ThrowAsync<RenewalGuardUnavailableException>()).Which.Code.Should().Be(EvaluateActionJobHandler.SourceActionUnreadableCode);
            world.BeforeSource = null;
            (await Answer()).Should().Be(RecalculationCodes.SourceActionDeleted);
        }

        world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad: beside one whose right cannot be told, each has its own sentence")]
    public void TheTwoTexts_StandBesideEachOther() =>
        NotCalculatedActions.TextOf([new(EvaluateActionJobHandler.EngineRightMissingCode, 2), new(RecalculationCodes.SourceActionDeleted, 1)]).Should().Be(
            NotCalculatedStart + "no right recorded: 2. " + SourceDeletedText);

    [Fact(DisplayName = "405ad must-fire: several of them beside one that waits, one with an error and one that is calculated: each has its own count")]
    public async Task ActionsWithoutAKnownRight_BesideOthers_EachHasItsOwnCount()
    {
        var world = await WorldAsync(corrected: false);
        Guid Added(int n, Guid? right = null)
        {
            var id = Guid.Parse($"405ad500-0000-4000-8000-0000000001{n:x2}");
            world.AddCompletion(id, PaidAction, 20 + n, right);
            return id;
        }

        var secureRight = Guid.NewGuid();
        world.IpRights[secureRight] = new Entity("sprk_ipright", secureRight) { ["owningteam"] = new EntityReference("team", W.SecureTeam) };
        var codes = new Dictionary<Guid, string>();
        foreach (var (n, code) in new[] { (1, ExecutorCodes.SealRefused), (2, ExecutorCodes.SealRefused), (3, EvaluateActionJobHandler.EngineRightMissingCode),
                     (4, EvaluateActionJobHandler.EngineActionUntrustedCode), (5, ActionEvaluationCodes.RightLinkMismatch) })
        {
            var id = Added(n);
            codes[id] = NotEvaluated(world, id, code);
        }

        codes[Added(6, secureRight)] = ActionEvaluationCodes.RightLinkMismatch; // two rights, the sealed one secure: it waits
        codes[Added(7)] = ActionEvaluationCodes.RightNoRun;
        world.Log.Clear();

        var set = await ComputeAsync(world, id => codes.ContainsKey(id) ? null : [Intent(id), Intent(id, "m1")], id => codes[id], [W.Action, .. codes.Keys]);

        set.NotCalculated.Should().BeEquivalentTo([
            new NotCalculatedActions(EvaluateActionJobHandler.EngineActionUntrustedCode, 1), new NotCalculatedActions(EvaluateActionJobHandler.EngineRightMissingCode, 1),
            new NotCalculatedActions(ActionEvaluationCodes.RightLinkMismatch, 1), new NotCalculatedActions(ExecutorCodes.SealRefused, 2)]);
        set.NotCalculated.Select(n => n.Code).Should().BeInAscendingOrder(StringComparer.Ordinal);
        set.NotCalculatedText.Should().StartWith(NotCalculatedStart).And.Contain("cannot be confirmed: 2").And.Contain("no right recorded: 1").And.Contain("; ").And.EndWith(".");
        (set.ErrorCount, set.SecureWaiting!.Items).Should().Be((1, 1));
        set.Items.Should().NotBeEmpty().And.OnlyContain(i => i.Key.SourceActionId == W.Action);
        foreach (var id in codes.Keys)
            world.Log.Text.Should().NotContain(id.ToString("D"));
    }

    // ── An engine Action that is not verified now, whatever date or claim it is about ──

    public static TheoryData<string, string, bool> NotVerifiedAtAWrite()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var when in new[] { "apply", "rollback", "claim" })
        {
            foreach (var code in new[] { ExecutorCodes.SealRefused, EvaluateActionJobHandler.EngineActionUntrustedCode, EvaluateActionJobHandler.EngineRightMissingCode })
            {
                data.Add(when, code, false);
                data.Add(when, code, true);
            }
        }

        return data;
    }

    /// <summary>A stored set with a date to move of <c>m1</c>, a Task of no renewal period, or with <paramref name="claim"/> only its claim.</summary>
    private static async Task<RecalculationChangeSet> OfNoPeriodAsync(W world, bool claim)
    {
        var set = await ComputeAsync(world, id => [Intent(id), Intent(id, "m1", claim ? Due : NewDue)]);
        set.Items.Where(i => i.Key.MemberKey == "m1").Should().ContainSingle().Which.Kind.Should().Be(claim ? ChangeSetItemKind.ClaimOnly : ChangeSetItemKind.Changed);
        (await world.ChangeSets.SaveAsync(set)).IsStored.Should().BeTrue();
        return set;
    }

    [Theory(DisplayName = "405ad must-fire: an engine Action that is not verified at the write: no date of its Tasks is written and nothing is claimed, whether or not the Task is of a renewal period, by the Action's own code; while the recorded right is secure it waits")]
    [MemberData(nameof(NotVerifiedAtAWrite))]
    public async Task AnActionThatIsNotVerifiedNow_WritesNoDateAndNoClaim(string when, string code, bool secure)
    {
        var world = await WorldAsync(corrected: false);
        var set = await OfNoPeriodAsync(world, claim: when == "claim");
        if (when == "rollback")
        {
            (await ApplyAsync(world, set)).Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written);
            world.InForce = W.Release1;
        }

        NotEvaluated(world, W.Action, code);
        if (secure)
            TheRightBecomes(world, "secure");
        world.Updates.Clear();
        var before = RowsOf(world);

        var result = when == "rollback" ? await RollbackAsync(world, set) : await ApplyAsync(world, set);

        var tasks = when == "claim" ? new[] { world.TaskOf(Member).Id } : [world.TaskOf(Member).Id, world.TaskOf("m1").Id];
        result.Items.Select(i => i.TaskId).Distinct().Should().BeEquivalentTo(tasks);
        result.Items.Should().OnlyContain(i => secure
            ? i.State == RecalculationItemState.HeldSecureWaiting && i.Code == UpdateFieldHandler.HeldSecureWaitingCode
            : i.State == RecalculationItemState.Refused && i.Code == code);
        result.Claims.Should().Equal(when == "claim" && !secure
            ? [new RecalculationClaimOutcome(world.TaskOf("m1").Id, EngineEventCreateOutcome.Refused, null, code)] : []);
        world.Updates.Should().BeEmpty();
        RowsOf(world).Should().BeEquivalentTo(before, "no row is changed or made");
    }

    [Theory(DisplayName = "405ad must-fire: the Action that answers for a corrected one is not verified at the write: the date it gave is refused by its own code")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnsweringActionThatIsNotVerifiedNow_WritesNoDate(bool rollback)
    {
        var world = await WorldAsync();
        var set = await ComputeAsync(world);
        if (rollback)
        {
            (await ApplyAsync(world, set)).Items.Single().State.Should().Be(RecalculationItemState.Written);
            world.InForce = W.Release1;
        }

        NotEvaluated(world, W.OtherAction, EvaluateActionJobHandler.EngineActionUntrustedCode);
        world.Updates.Clear();

        var item = (rollback ? await RollbackAsync(world, set) : await ApplyAsync(world, set)).Items.Should().ContainSingle().Subject;

        (item.State, item.Code).Should().Be((RecalculationItemState.Refused, EvaluateActionJobHandler.EngineActionUntrustedCode));
        world.Updates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ad must-not-fire: a verified Action's and a person's: the dates are written, restored and claimed as before")]
    [InlineData("apply", false)]
    [InlineData("rollback", false)]
    [InlineData("claim", false)]
    [InlineData("apply", true)]
    [InlineData("rollback", true)]
    [InlineData("claim", true)]
    public async Task AVerifiedActionsAndAPersonsDates_AreWrittenAsBefore(string when, bool persons)
    {
        var world = await WorldAsync(corrected: false);
        var set = await OfNoPeriodAsync(world, claim: when == "claim");
        if (when == "rollback")
        {
            await ApplyAsync(world, set);
            world.InForce = W.Release1;
        }

        if (persons)
            world.Rows[W.Action] = new Entity(EngineEventColumns.Table, W.Action) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };

        var result = when == "rollback" ? await RollbackAsync(world, set) : await ApplyAsync(world, set);

        var task = world.TaskOf("m1");
        if (when == "claim")
            result.Claims.Single(c => c.TaskId == task.Id).Outcome.Should().Be(EngineEventCreateOutcome.Created);
        else
            result.Items.Single(i => i.TaskId == task.Id).State.Should().Be(RecalculationItemState.Written);
        W.DateOf(task, DueDate).Should().Be((when == "apply" ? NewDue : Due).ToDateOnly());
    }

    [Theory(DisplayName = "405ad must-fire: an Action whose right is not known any more while the set is calculated is counted once and by its own code, whether it is calculated, left out too, or answers for another")]
    [InlineData("calculated")]
    [InlineData("left out too")]
    [InlineData("answers for another")]
    [InlineData("both of a pair")]
    [InlineData("both of a pair, and the one that answers plans nothing else")]
    public async Task AnActionNotVerifiedWhileItIsCalculated_IsCountedOnce(string which)
    {
        var both = which.StartsWith("both of a pair", StringComparison.Ordinal);
        var pair = both || which == "answers for another";
        var world = await WorldAsync(corrected: pair);
        if (which == "left out too")
            world.Mistakes.InForce.Add(new IpClosedByMistake(W.Right, Guid.NewGuid(), null) { NotTrustedCode = "ip_record.changed" });
        world.BeforeAction = id =>
        {
            if (id == (pair ? W.OtherAction : W.Action))
                NotEvaluated(world, id, ExecutorCodes.SealRefused);
            else if (both)
                NotEvaluated(world, id, EvaluateActionJobHandler.EngineActionUntrustedCode);
        };

        var set = await ComputeAsync(world, id => which.EndsWith("nothing else", StringComparison.Ordinal) ? [Intent(id)] : [Intent(id), Intent(id, "m1")]);

        set.NotCalculated.Should().BeEquivalentTo(both
            ? [new NotCalculatedActions(ExecutorCodes.SealRefused, 1), new NotCalculatedActions(EvaluateActionJobHandler.EngineActionUntrustedCode, 1)]
            : new[] { new NotCalculatedActions(ExecutorCodes.SealRefused, 1) });
        (set.Items.Count, set.Omitted.Count, set.SecureWaiting!.Items).Should().Be((0, 0, 0));
    }

    [Theory(DisplayName = "405ad must-not-fire: an Action that could not be evaluated for another reason, or a person's with a changed link, is counted in the error count as before; one held by its own links waits, whatever its right")]
    [InlineData("verified", ActionEvaluationCodes.RightNoRun)]
    [InlineData("a person's", ActionEvaluationCodes.RightLinkMismatch)]
    [InlineData("held by its links", ExecutorCodes.SealRefused)]
    public async Task AnotherUnevaluatedAction_IsCountedAsBefore(string which, string code)
    {
        var world = await WorldAsync(corrected: false);
        if (which == "a person's")
            world.Rows[W.Action] = new Entity(EngineEventColumns.Table, W.Action) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };
        else if (which == "held by its links")
            world.Rows[W.Action]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
        world.Log.Clear();

        var set = await ComputeAsync(world, _ => null, _ => code, [W.Action]);

        set.NotCalculated.Should().BeEmpty();
        set.NotCalculatedText.Should().BeNull();
        (set.ErrorCount, set.SecureWaiting!.Items).Should().Be(which == "held by its links" ? (0, 1) : (1, 0));
        world.Log.Text.Should().NotContain(W.Action.ToString("D"));
    }

    [Theory(DisplayName = "405ad must-fire: an Action that is changed while the set is calculated, so that its right is not known any more: counted apart, neither named nor listed")]
    [InlineData("left out")]
    [InlineData("corrected, and nothing answers")]
    public async Task AnActionChangedMeanwhile_IsCountedApart(string which)
    {
        var world = await WorldAsync(corrected: which != "left out");
        if (which == "left out")
            world.Mistakes.NotTrusted.Add(new IpSettledMistake(W.Right, Guid.NewGuid(), Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(W.Right, null, 3), null, 3) { NotTrustedCode = "a_later_code" });
        else
            world.Rows.Remove(W.OtherAction);
        world.BeforeAction = id => world.Rows[id][EngineEventColumns.RuleVersion] = "9";

        var set = await ComputeAsync(world);

        set.NotCalculated.Should().Equal(new NotCalculatedActions(ExecutorCodes.SealRefused, 1));
        (set.Items.Count, set.Omitted.Count, set.ErrorCount, set.SecureWaiting!.Items).Should().Be((0, 0, 0, 0));
    }

    [Fact]
    public async Task TheCountsOfTheSet_AreOfKnownReasons_OnceEach()
    {
        var set = await ComputeAsync(await WorldAsync());
        var count = new NotCalculatedActions(ExecutorCodes.SealRefused, 1);

        (set with { NotCalculated = [count] }).Problem().Should().BeNull();
        (set with { NotCalculated = [count, count] }).Problem().Should().NotBeNull();
        (set with { NotCalculated = [count with { Count = 0 }] }).Problem().Should().NotBeNull();
        (set with { NotCalculated = [count with { Code = "another" }] }).Problem().Should().NotBeNull();
    }

    [Theory(DisplayName = "405ad must-fire: an Action left out of the calculation whose own right is secure is counted as waiting and not named; with an ordinary right it is named")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOmittedAction_IsNamed_OnlyWhenItsRightIsOrdinary(bool secure)
    {
        var world = await WorldAsync(corrected: false);
        world.Mistakes.InForce.Add(new IpClosedByMistake(W.Right, Guid.NewGuid(), null) { NotTrustedCode = "ip_record.changed" });
        if (secure)
            TheRightBecomes(world, "secure");

        var set = await ComputeAsync(world, id => [Intent(id)]);

        set.Items.Should().BeEmpty();
        set.Omitted.Select(o => o.ActionId).Should().Equal(secure ? [] : [W.Action]);
        (set.ErrorCount, set.SecureWaiting!.Items > 0).Should().Be((secure ? 0 : 1, secure));
    }

    [Fact(DisplayName = "405ad must-fire: an Action that is gone when its right is asked for is not taken for an ordinary one")]
    public async Task AnActionThatIsGone_IsUndetermined()
    {
        var world = await WorldAsync(corrected: false);
        world.BeforeAction = id => world.Rows.Remove(id);

        var set = await ComputeAsync(world, _ => null);

        (set.ErrorCount, set.SecureWaiting?.Items ?? 0).Should().Be((0, 1));
    }

    [Fact(DisplayName = "405ad must-not-fire: a person's Action is asked about by its own links only")]
    public async Task APersonsAction_IsAskedAboutByItsLinks()
    {
        var world = await WorldAsync(corrected: false);
        world.Rows[W.Action] = new Entity(EngineEventColumns.Table, W.Action) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };
        TheRightBecomes(world, "secure");

        var set = await ComputeAsync(world, id => [Intent(id), Intent(id, "m1")]);

        set.Items.Should().NotBeEmpty("no link of the Action names the right, as before");
    }

    [Theory(DisplayName = "405ad must-fire: the Action cannot be read for its right: the calculation and the apply answer nothing, and the acceptance is unavailable")]
    [InlineData("compute")]
    [InlineData("apply")]
    [InlineData("accept")]
    public async Task TheActionCannotBeRead_IsNoAnswer(string when)
    {
        var (world, held) = await HeldAsync();
        var set = await ComputeAsync(world);
        world.Updates.Clear();
        world.BeforeAction = _ => throw new TimeoutException("throttled");

        if (when == "accept")
            (await AcceptAsync(world, held)).Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, RenewalItemCodes.Unavailable, DueDate));
        else if (when == "apply")
            await FluentActions.Awaiting(() => ApplyAsync(world, set)).Should().ThrowAsync<TimeoutException>();
        else
            await FluentActions.Awaiting(() => ComputeAsync(world)).Should().ThrowAsync<TimeoutException>();
        world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad must-fire: whether a held date's records are secure cannot be read: unavailable, nothing written; the next try accepts")]
    public async Task AnAcceptance_WhoseSecureCheckFaults_IsUnavailable()
    {
        var (world, held) = await HeldAsync();
        world.AfterFacts = () => world.BeforeQuery = table =>
        {
            if (table == "businessunit")
                throw new TimeoutException("throttled");
        };

        var first = await AcceptAsync(world, held);

        first.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, RenewalItemCodes.Unavailable, DueDate));
        DueOf(world).Should().Be(new DateOnly(2026, 6, 20));

        (world.AfterFacts, world.BeforeQuery) = (null, null);
        (await AcceptAsync(world, held)).Outcome.Should().Be(FieldWriteOutcome.Written);
    }

    [Fact(DisplayName = "405ad: the next period's Task is closed and the later Action is evaluated again: no second Task and no other row")]
    public async Task AClosedTask_GetsNoSecondOne_WhenTheLaterActionIsEvaluatedAgain()
    {
        var world = await WorldAsync();
        world.Edit(world.TaskOf(Member).Id, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed));
        var rows = world.Rows.Count;

        await world.RunAsync(W.PlanFor(W.OtherAction, W.Release2, Intent(W.OtherAction)), Evaluation2, action: W.OtherAction);

        world.Members().Should().Equal(Member, "m1");
        world.Rows.Should().HaveCount(rows);
        world.Renewals.Should().HaveCount(1);
    }
}
