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
    private static async Task<RecalculationChangeSet> ComputeAsync(W world, Func<Guid, PlanIntent[]?>? plans = null, params Guid[] affected)
    {
        IReadOnlyList<Guid> actions = affected.Length == 0 ? [W.Action] : affected;
        var corrections = (await RecalculationCorrections.ReadAsync(world.Dataverse, world.Judge, actions, CancellationToken.None))!;
        var inputs = new List<RecalculationInput>();
        var unevaluated = new List<Guid>();
        foreach (var id in corrections.ToEvaluate(actions))
        {
            if ((plans is null ? [Intent(id)] : plans(id)) is not { } intents)
            {
                unevaluated.Add(id);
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
                world.Rows[W.OtherAction][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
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
            ActionCorrectionCodes.SourceNotVerified);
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
            (item.State, item.Code).Should().Be(claims ? (RecalculationItemState.Refused, ActionCorrectionCodes.SourceNotVerified) : (RecalculationItemState.Written, item.Code));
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
