using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion.DeletionDocket;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;

/// <summary>spaarke-rules-engine-r1 task 405an: the marks "deleted by a person", as a delete prepares them and as they are read.</summary>
public sealed class ActionDeletionMarkTests
{
    private readonly DeletionDocket _docket = new DeletionDocket().ThreePeriods();

    private async Task<(ActionDeletionRead Read, ActionDeletionPreparation Prepared)> PrepareAsync(
        ActionDeletionChoice choice = ActionDeletionChoice.ThisAction, Guid? action = null)
    {
        var read = await _docket.ReadAsync(action);
        return (read, await _docket.Deletion().PrepareAsync(read, choice, Person, CancellationToken.None));
    }

    private async Task DeleteAsync(ActionDeletionChoice choice = ActionDeletionChoice.ThisAction)
    {
        var (read, prepared) = await PrepareAsync(choice);
        _docket.Apply(read, prepared);
    }

    private async Task<ActionDeletedAnswer> MarkOfAsync(Guid action) =>
        (await RunRecorder.ReadDeletedActionsAsync(_docket.Dataverse.Object, [action], CancellationToken.None))[action];

    private Task<ActionDeletedAnswer> MarkOfOutcomeAsync(ActionDeletionOutcome outcome) =>
        RunRecorder.ReadDeletedOutcomeAsync(_docket.Dataverse.Object, outcome, CancellationToken.None);

    /// <summary>The ids of the two marks of what an Action recorded, in the order of its part.</summary>
    private static Guid[] OutcomeMarks(ActionDeletionOutcome outcome) =>
        [RunRecorder.DeletedOutcomeMarkIdOf(outcome with { RunId = null }), RunRecorder.DeletedOutcomeMarkIdOf(outcome)];

    private Task<ActionDeletedAnswer> MarkOfPeriodAsync(int period) => RunRecorder.ReadDeletedPeriodAsync(_docket.Dataverse.Object, Right, period, CancellationToken.None);

    // ── What a delete prepares ──

    [Fact(DisplayName = "405an: this Action alone: one part, with its own mark and one for each period whose claim goes, owned by the Secure Record owner team; nothing is written")]
    public async Task ThisActionAlone_HasOnePart()
    {
        var (_, prepared) = await PrepareAsync();

        prepared.Code.Should().BeNull();
        var part = prepared.Parts.Should().ContainSingle().Subject;
        part.ActionId.Should().Be(First);
        part.Requests.Select(r => r.Target.Id).Should().Equal(RunRecorder.DeletedActionMarkIdOf(First), RunRecorder.DeletedPeriodMarkIdOf(Right, 1));
        part.Requests.Should().OnlyContain(r => r.Target.GetAttributeValue<EntityReference>("ownerid").Id == Team && r.Target.LogicalName == RunRecorder.RunEntity
            && r.Target.GetAttributeValue<OptionSetValue>(RunRecorder.JobTypeColumn).Value == (int)ProcessingJobType.RulesEvaluation);
        _docket.Dataverse.Invocations.Select(i => i.Method.Name).Distinct().Should().BeSubsetOf(
            [nameof(IGenericEntityService.GetCurrentIdentityIdAsync), nameof(IGenericEntityService.RetrieveAsync), nameof(IGenericEntityService.RetrieveMultipleAsync)]);
    }

    [Fact(DisplayName = "405an: all Actions: one part for each, the farthest first and the chosen one last; afterwards each Action and each period has its mark")]
    public async Task AllActions_HaveTheirParts_LastFirst()
    {
        var (read, prepared) = await PrepareAsync(ActionDeletionChoice.AllActions);

        prepared.Parts!.Select(p => p.ActionId).Should().Equal(Third, Second, First);
        _docket.Apply(read, prepared);
        var at = NodaTime.Instant.FromUtc(2026, 12, 26, 9, 0);
        foreach (var (action, period) in new (Guid, int?)[] { (First, null), (Second, 1), (Third, 2) })
            (await MarkOfAsync(action)).Mark.Should().BeEquivalentTo(new ActionDeletionMark(action, Right, period, [], Person, at));
        foreach (var (period, action) in new[] { (1, First), (2, Second), (3, Third) })
            (await MarkOfPeriodAsync(period)).Mark.Should().BeEquivalentTo(new ActionDeletionMark(action, Right, period, [], Person, at));
        (await MarkOfPeriodAsync(4)).State.Should().Be(ActionDeletedState.NotFound);
    }

    [Fact(DisplayName = "405an: the kept Actions are in the mark; without the person the mark is as whole as with it")]
    public async Task TheMark_NamesTheKeptActions_AndCanLeaveThePersonOut()
    {
        var read = await _docket.ReadAsync();
        _docket.Apply(read, await _docket.Deletion().PrepareAsync(read, ActionDeletionChoice.ThisAction, deletedBy: null, CancellationToken.None));

        var answer = await MarkOfAsync(First);

        answer.State.Should().Be(ActionDeletedState.Found);
        answer.Mark!.KeptActionIds.Should().Equal(Second, Third);
        answer.Mark.DeletedBy.Should().BeNull();
    }

    [Theory(DisplayName = "405an (uac-r2 2026-12-26): without exactly one Secure Record owner team nothing is prepared, and it may be tried again")]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    public async Task WithoutOneOwner_NothingIsPrepared(int units, int teams)
    {
        (_docket.BusinessUnits, _docket.Teams) = (units, teams);
        (await PrepareAsync()).Prepared.Should().Be(new ActionDeletionPreparation(null, ActionDeletionCodes.OwnerUnresolved));

        (_docket.BusinessUnits, _docket.Teams) = (1, 1);
        (await PrepareAsync()).Prepared.Parts.Should().NotBeNull();
    }

    [Fact(DisplayName = "405an: a fault while the marks are prepared prepares nothing; the caller's own cancellation is thrown; what was not read whole cannot be prepared")]
    public async Task AFault_PreparesNothing()
    {
        var read = await _docket.ReadAsync();
        _docket.QueryFault = new TimeoutException("dataverse");
        (await _docket.Deletion().PrepareAsync(read, ActionDeletionChoice.ThisAction, Person, CancellationToken.None))
            .Should().Be(new ActionDeletionPreparation(null, ActionDeletionCodes.Unavailable));

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        _docket.QueryFault = new OperationCanceledException(stopped.Token);
        await _docket.Deletion().Invoking(d => d.PrepareAsync(read, ActionDeletionChoice.ThisAction, Person, stopped.Token)).Should().ThrowAsync<OperationCanceledException>();

        await _docket.Deletion().Invoking(d => d.PrepareAsync(ActionDeletionRead.CannotTell("x"), ActionDeletionChoice.ThisAction, Person, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact(DisplayName = "405an: when two Actions that go hold a claim of the same period, its mark is written once, in the part that comes first")]
    public async Task APeriodClaimedTwice_HasOneMark()
    {
        _docket.AddClaim(Third, 2);

        var (read, prepared) = await PrepareAsync(ActionDeletionChoice.AllActions);

        var periodMark = RunRecorder.DeletedPeriodMarkIdOf(Right, 2);
        prepared.Parts!.Where(p => p.Requests.Any(r => r.Target.Id == periodMark)).Select(p => p.ActionId).Should().Equal(Third);
        prepared.Parts!.SelectMany(p => p.Requests).Select(r => r.Target.Id).Should().OnlyHaveUniqueItems();
        _docket.Apply(read, prepared);
        (await MarkOfPeriodAsync(2)).Mark!.ActionId.Should().Be(Third);
    }

    [Fact(DisplayName = "405an: a period that is deleted, raised again by another Action and deleted again keeps its first mark, and the second delete does not write it again")]
    public async Task APeriodDeletedTwice_KeepsItsMark()
    {
        await DeleteAsync();
        var periodMark = RunRecorder.DeletedPeriodMarkIdOf(Right, 1);
        var before = (string)_docket.Rows[periodMark][RunRecorder.ResultColumn];
        var again = Guid.Parse("405a4000-0000-4000-8000-0000000000a9");
        _docket.Rows[again] = new Entity("sprk_event", again) { ["versionnumber"] = 1L, ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right) };
        _docket.AddPeriod(again, 1, paid: false);

        var (second, prepared) = await PrepareAsync(action: again);

        prepared.Parts!.Single().Requests.Select(r => r.Target.Id).Should().Equal(RunRecorder.DeletedActionMarkIdOf(again));
        _docket.Apply(second, prepared);
        (await MarkOfAsync(again)).State.Should().Be(ActionDeletedState.Found);
        _docket.Rows[periodMark][RunRecorder.ResultColumn].Should().Be(before);
    }

    public static TheoryData<bool, string> ChangedMarksOfBoth()
    {
        var data = new TheoryData<bool, string>();
        foreach (var why in Changes.Keys)
        {
            data.Add(true, why);
            data.Add(false, why);
        }

        return data;
    }

    [Theory(DisplayName = "405an (uac-r2 2026-12-26): a mark that is there, the Action's or a period's, is used only when it is intact and of its own job type; any other stops the delete")]
    [MemberData(nameof(ChangedMarksOfBoth))]
    public async Task AMarkThatIsThere_IsUsedOnlyWhenIntact(bool ofTheAction, string why)
    {
        foreach (var request in (await PrepareAsync()).Prepared.Parts!.Single().Requests)
            _docket.Rows.Add(request.Target.Id, Written(request.Target));
        (await PrepareAsync()).Prepared.Parts!.Single().Requests.Should().BeEmpty("the premise: both marks are there, intact, and are not written again");
        Changes[why].Change(_docket.Rows[ofTheAction ? RunRecorder.DeletedActionMarkIdOf(First) : RunRecorder.DeletedPeriodMarkIdOf(Right, 1)]);

        (await PrepareAsync()).Prepared.Should().Be(new ActionDeletionPreparation(null, ActionDeletionCodes.MarkUnreadable));
    }

    [Theory(DisplayName = "405an: a mark that cannot be read stops the delete of every Action, whichever of them it is about")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task AMarkThatCannotBeRead_StopsTheWholeDelete(int period)
    {
        var read = await _docket.ReadAsync();
        _docket.Dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, RunRecorder.DeletedPeriodMarkIdOf(Right, period), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));

        (await _docket.Deletion().PrepareAsync(read, ActionDeletionChoice.AllActions, Person, CancellationToken.None))
            .Should().Be(new ActionDeletionPreparation(null, ActionDeletionCodes.MarkUnreadable));
    }

    [Fact(DisplayName = "405an: a mark belongs to the transaction of the Action it is about: each part holds the marks of its own Action and of the periods whose claims go with it, and no other")]
    public async Task EachPart_HoldsTheMarksOfItsOwnAction()
    {
        var (_, prepared) = await PrepareAsync(ActionDeletionChoice.AllActions);

        foreach (var (action, period, outcome) in new (Guid, int, ActionDeletionOutcome?)[] { (Third, 3, OutcomeOf(Second, 2)), (Second, 2, OutcomeOf(First, 1)), (First, 1, null) })
        {
            var marks = prepared.Parts!.Single(p => p.ActionId == action).Requests.Select(r => r.Target).ToList();
            marks.Select(m => m.Id).Should().Equal(
                [RunRecorder.DeletedActionMarkIdOf(action), .. outcome is null ? [] : OutcomeMarks(outcome), RunRecorder.DeletedPeriodMarkIdOf(Right, period)]);
            marks.Should().OnlyContain(m => Text(m).Contains($"\"action\":\"{action:D}\"", StringComparison.Ordinal));
        }
    }

    // ── The marks of a recorded outcome ──

    [Fact(DisplayName = "405an must-fire: an Action the engine recorded leaves two marks of what it recorded, with and without its run, each with the Action, the key and the source Action; another source Action, key or run finds none")]
    public async Task ARecordedOutcome_LeavesItsTwoMarks()
    {
        await DeleteAsync(ActionDeletionChoice.AllActions);
        var outcome = OutcomeOf(First, 1);

        foreach (var asked in new[] { outcome, outcome with { RunId = null } })
        {
            var answer = await MarkOfOutcomeAsync(asked);
            (answer.State, answer.Mark!.ActionId, answer.Mark.RightId, answer.Mark.Period, answer.Mark.Outcome).Should().Be((ActionDeletedState.Found, Second, Right, 1, asked));
        }

        foreach (var other in new[]
                 {
                     outcome with { SourceActionId = Third }, outcome with { SourceActionId = Third, RunId = null }, outcome with { IntentKey = OutcomeOf(First, 3).IntentKey },
                     outcome with { RunId = Guid.NewGuid() },
                 })
            (await MarkOfOutcomeAsync(other)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.NotFound));
    }

    [Fact(DisplayName = "405an: an Action that was kept and is deleted later leaves the same marks of its outcome, under the source Action it had")]
    public async Task AKeptAction_LeavesTheMarksOfItsOutcome()
    {
        await DeleteAsync();

        var (_, prepared) = await PrepareAsync(action: Second);

        prepared.Parts!.Single().Requests.Select(r => r.Target.Id).Should().Equal(
            [RunRecorder.DeletedActionMarkIdOf(Second), .. OutcomeMarks(OutcomeOf(First, 1)), RunRecorder.DeletedPeriodMarkIdOf(Right, 2)]);
    }

    [Fact(DisplayName = "405an: an Action recorded beside a held key leaves the marks of the key it was recorded for")]
    public async Task AnActionBesideAHeldKey_LeavesTheMarksOfTheAskedKey()
    {
        _docket.AddCompletion(Second, First, 1, key: "sha256:asked~0011");

        var outcome = (await _docket.ReadAsync(Second)).Chosen!.Outcome!;

        (outcome.IntentKey, outcome.SourceActionId).Should().Be(("sha256:asked", First));
    }

    [Theory(DisplayName = "405an must-fire: two Actions that go recorded the same outcome under the same source Action, by one run or by two: each mark is written once, in the part that comes first, so no transaction holds an id twice")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOutcomeRecordedTwice_HasItsMarksOnce(bool byOneRun)
    {
        var beside = Guid.Parse("405a4000-0000-4000-8000-0000000000a8");
        var run = OutcomeOf(First, 1).RunId!.Value;
        var other = byOneRun ? run : Guid.NewGuid();
        var row = _docket.AddCompletion(beside, First, 1, key: OutcomeOf(First, 1).IntentKey + "~0011");
        row[Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.RunId] = other.ToString("D");

        var (read, prepared) = await PrepareAsync(ActionDeletionChoice.AllActions);

        var ids = prepared.Parts!.SelectMany(p => p.Requests).Select(r => r.Target.Id).ToList();
        ids.Should().OnlyHaveUniqueItems().And.Contain(new[] { run, other }.Select(r => RunRecorder.DeletedOutcomeMarkIdOf(OutcomeOf(First, 1) with { RunId = r })))
            .And.Contain(RunRecorder.DeletedOutcomeMarkIdOf(OutcomeOf(First, 1) with { RunId = null }));
        prepared.Parts!.Select(p => p.ActionId).Should().Contain([beside, Second, First]);
        _docket.Apply(read, prepared);
        (await MarkOfOutcomeAsync(OutcomeOf(First, 1))).State.Should().Be(ActionDeletedState.Found);
    }

    [Theory(DisplayName = "405an must-fire: a mark of an outcome that is there and is not intact is never \"found\" and never \"not found\", and stops the delete; an intact one is not written again")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOutcomeMarkThatIsThere_IsUsedOnlyWhenIntact(bool withTheRun)
    {
        foreach (var request in (await PrepareAsync(action: Second)).Prepared.Parts!.Single().Requests)
            _docket.Rows.Add(request.Target.Id, Written(request.Target));
        (await PrepareAsync(action: Second)).Prepared.Parts!.Single().Requests.Should().BeEmpty("the premise");
        var asked = withTheRun ? OutcomeOf(First, 1) : OutcomeOf(First, 1) with { RunId = null };
        var mark = _docket.Rows[RunRecorder.DeletedOutcomeMarkIdOf(asked)];
        var text = Text(mark);

        foreach (var (change, reason) in new (Action<Entity>, string)[]
                 {
                     (m => m["modifiedby"] = new EntityReference("systemuser", Person), "not_this_applications"),
                     (m => Replace(m, First, Team), "document"),
                     (m => m[RunRecorder.ResultColumn] = text.Replace(asked.IntentKey, "sha256:other", StringComparison.Ordinal), "document"),
                     (m => m[RunRecorder.ResultColumn] = Text(_docket.Rows[RunRecorder.DeletedActionMarkIdOf(Second)]), "document"),
                     (m => m[RunRecorder.ResultColumn] = Text(_docket.Rows[RunRecorder.DeletedOutcomeMarkIdOf(withTheRun ? asked with { RunId = null } : OutcomeOf(First, 1))]), "another_subject"),
                 })
        {
            Written(mark)[RunRecorder.ResultColumn] = text;
            (await MarkOfOutcomeAsync(asked)).State.Should().Be(ActionDeletedState.Found, "the premise");
            change(mark);

            (await MarkOfOutcomeAsync(asked)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: reason));
            (await PrepareAsync(action: Second)).Prepared.Should().Be(new ActionDeletionPreparation(null, ActionDeletionCodes.MarkUnreadable));
        }
    }

    [Fact(DisplayName = "405an: the marks of an Action and of a period are the text they were before a mark could be of an outcome, character for character")]
    public void TheEarlierMarks_KeepTheirText()
    {
        var mark = new ActionDeletionMark(First, Right, 2, [Second], Person, NodaTime.Instant.FromUtc(2026, 12, 26, 9, 0));

        foreach (var (ofPeriod, of, hash) in new[] { (false, "action", "e67812e690817d5f3d311458c76680066277ff8e6eb8a4f4b68ef314be0295f8"), (true, "period", "231c538bc34146ffede7ab9cd32ce5eb0c23dc7af963ea5035e2491fabfa6dde") })
        {
            Text(RunRecorder.DeletionMarkRequest(mark, ofPeriod, Team).Target).Should().Be(
                $"{{\"contract\":\"rules-deleted/1\",\"kind\":\"ActionDeleted\",\"of\":\"{of}\",\"action\":\"{First:D}\",\"right\":\"{Right:D}\",\"period\":2,"
                + $"\"kept\":[\"{Second:D}\"],\"deletedBy\":\"{Person:D}\",\"deletedAt\":\"2026-12-26T09:00:00Z\",\"hash\":\"sha256:{hash}\"}}");
        }
    }

    // ── What is found ──

    private static readonly Dictionary<string, (Action<Entity> Change, string Reason)> Changes = new()
    {
        ["created by a person"] = (m => m["createdby"] = new EntityReference("systemuser", Person), "not_this_applications"),
        ["modified by a person"] = (m => m["modifiedby"] = new EntityReference("systemuser", Person), "not_this_applications"),
        ["created on behalf of a person"] = (m => m["createdonbehalfby"] = new EntityReference("systemuser", Person), "not_this_applications"),
        ["another job type"] = (m => m[RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.IntakeRun), "not_the_mark"),
        ["another status"] = (m => m["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.InProgress), "not_the_mark"),
        ["another name"] = (m => m["sprk_name"] = $"{RunRecorder.DeletedActionNamePrefix}{Second:N}", "not_the_mark"),
        ["another key"] = (m => m["sprk_idempotencykey"] = "x", "not_the_mark"),
        ["a changed right"] = (m => Replace(m, Right, Team), "document"),
        ["a changed kept Action"] = (m => Replace(m, Second, Team), "document"),
        ["a changed person"] = (m => Replace(m, Person, Team), "document"),
        ["another Action"] = (m => Replace(m, First, Team), "document"),
        ["a changed moment"] = (m => m[RunRecorder.ResultColumn] = Text(m).Replace("2026-12-26", "2026-12-25", StringComparison.Ordinal), "document"),
        ["another field"] = (m => m[RunRecorder.ResultColumn] = Text(m).Insert(1, "\"more\":1,"), "document"),
        ["no hash"] = (m => m[RunRecorder.ResultColumn] = Text(m)[..Text(m).IndexOf(",\"hash\"", StringComparison.Ordinal)] + "}", "document"),
        ["no document"] = (m => m[RunRecorder.ResultColumn] = null, "document"),
        ["no JSON"] = (m => m[RunRecorder.ResultColumn] = "{", "document"),
    };

    private static string Text(Entity mark) => mark.GetAttributeValue<string>(RunRecorder.ResultColumn);

    private static void Replace(Entity mark, Guid from, Guid to)
    {
        Text(mark).Should().Contain(from.ToString("D"));
        mark[RunRecorder.ResultColumn] = Text(mark).Replace(from.ToString("D"), to.ToString("D"), StringComparison.Ordinal);
    }

    public static TheoryData<string> ChangedMarks() => new(Changes.Keys);

    [Theory(DisplayName = "405an criterion 4: a mark a person made or changed, or that names something else, is never \"found\" and never \"not found\"")]
    [MemberData(nameof(ChangedMarks))]
    public async Task AMarkThatIsNotIntact_IsCannotTell(string why)
    {
        await DeleteAsync();
        (await MarkOfAsync(First)).State.Should().Be(ActionDeletedState.Found, "the premise");
        var (change, reason) = Changes[why];
        change(_docket.Rows[RunRecorder.DeletedActionMarkIdOf(First)]);

        (await MarkOfAsync(First)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: reason));
    }

    [Fact(DisplayName = "405an criterion 4: a whole mark of another Action under this one's id, and a mark of an Action under a period's id, are not taken")]
    public async Task AnotherSubjectsMark_IsCannotTell()
    {
        await DeleteAsync(ActionDeletionChoice.AllActions);
        var first = _docket.Rows[RunRecorder.DeletedActionMarkIdOf(First)];
        first[RunRecorder.ResultColumn] = _docket.Rows[RunRecorder.DeletedActionMarkIdOf(Second)][RunRecorder.ResultColumn];
        _docket.Rows[RunRecorder.DeletedPeriodMarkIdOf(Right, 1)][RunRecorder.ResultColumn] = first[RunRecorder.ResultColumn];

        (await MarkOfAsync(First)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: "another_subject"));
        (await MarkOfPeriodAsync(1)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: "document"));
    }

    [Fact(DisplayName = "405an: several ids in one call: an answer for each, found, not found and can't tell side by side; a repeated id once")]
    public async Task SeveralIds_EachHaveAnAnswer()
    {
        await DeleteAsync(ActionDeletionChoice.AllActions);
        _docket.Dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, RunRecorder.DeletedActionMarkIdOf(Second), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));
        var never = Guid.NewGuid();

        var answers = await RunRecorder.ReadDeletedActionsAsync(_docket.Dataverse.Object, [First, Second, never, First, Guid.Empty], CancellationToken.None);

        answers.Should().HaveCount(4);
        answers[Guid.Empty].Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: "no_subject"), "an empty id does not take the other answers away");
        answers[First].State.Should().Be(ActionDeletedState.Found);
        answers[Second].Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: nameof(TimeoutException)));
        answers[never].Should().Be(new ActionDeletedAnswer(ActionDeletedState.NotFound));
    }

    [Fact(DisplayName = "405an: without the application's own id, and for an answer with no row, it cannot be told")]
    public async Task NoIdentityOrNoRow_IsCannotTell()
    {
        _docket.Dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync((Entity)null!);
        (await MarkOfAsync(First)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: "no_row_in_the_answer"));

        _docket.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);
        (await MarkOfAsync(First)).Should().Be(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: "no_application_identity"));
        default(ActionDeletedAnswer).State.Should().Be(ActionDeletedState.CannotTell);
    }

    [Fact(DisplayName = "405an (uac-r2 2026-12-26): no reconciler takes a mark: its table is no secure record, no child of one and no filing parent, and only its writer writes it")]
    public void NoReconciler_TakesAMark()
    {
        SecureChildLineage.IsRoot(RunRecorder.RunEntity).Should().BeFalse();
        SecureChildLineage.IsChild(RunRecorder.RunEntity).Should().BeFalse();
        RecordOwnershipResolver.IsReparentableChild(RunRecorder.RunEntity).Should().BeFalse();
        InheritedAccessPermission.Tables.Should().NotContain(RunRecorder.RunEntity);
        SecureChildReconciler.OrdinaryReownTables.Should().NotContain(RunRecorder.RunEntity);
        SecureChildReconciler.FiledRootReownTables.Should().NotContain(RunRecorder.RunEntity);
        RecordRepairPassJob.ExcludedTables.Should().Contain(RunRecorder.RunEntity);
        RecordTableRules.All.Single(r => r.Table == RunRecorder.RunEntity).CreatedOnlyByItsWriter.Should().BeTrue("the repair pass skips such a table");
        SecureRecordOwnerRoleSet.Embedded.Tables.Should().Contain(t => t.LogicalName == RunRecorder.RunEntity, "the team can own a row of it");
    }

    [Fact(DisplayName = "405an: the ids of the marks are the stored ones (never change a value to fit the code), and an id or period that cannot be one is refused")]
    public void TheIds_AreFixed()
    {
        RunRecorder.DeletedActionMarkIdOf(First).Should().Be(Guid.Parse("8c3e6758-4b30-5949-b453-42bfbc8e51eb"));
        RunRecorder.DeletedPeriodMarkIdOf(Right, 11).Should().Be(Guid.Parse("bd68a64f-c105-527f-9e1f-a69d66ab181e"));

        var outcome = new ActionDeletionOutcome("sha256:key", First, null);
        RunRecorder.DeletedOutcomeMarkIdOf(outcome).Should().Be(Guid.Parse("bcb3aa0f-4d11-503a-9ee2-647343a110bf"));
        RunRecorder.DeletedOutcomeMarkIdOf(outcome with { RunId = Right }).Should().Be(Guid.Parse("d77a7f47-7a4d-56fb-b4e2-a931e74b3767"));

        ((Action)(() => RunRecorder.DeletedOutcomeMarkIdOf(outcome with { SourceActionId = Guid.Empty }))).Should().Throw<ArgumentException>();
        ((Action)(() => RunRecorder.DeletedActionMarkIdOf(Guid.Empty))).Should().Throw<ArgumentException>();
        ((Action)(() => RunRecorder.DeletedPeriodMarkIdOf(Right, 0))).Should().Throw<ArgumentException>();
    }
}
