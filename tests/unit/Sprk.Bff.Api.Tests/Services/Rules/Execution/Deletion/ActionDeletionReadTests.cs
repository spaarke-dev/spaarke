using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion.DeletionDocket;
using Kind = Sprk.Bff.Api.Services.Rules.Execution.Deletion.ActionDeletionRowKind;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;

/// <summary>spaarke-rules-engine-r1 task 405an: the read "what hangs on this Action". The real class over a docket in memory.</summary>
public sealed class ActionDeletionReadTests
{
    private readonly DeletionDocket _docket = new();

    private static string[] Shape(ActionDeletionNode node) => [.. node.Rows.Select(r => $"{r.Kind} {r.Period} {(r.IsOpen ? "open" : "closed")}").Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "405an criterion 1: three periods in a chain: the rows of the first and the two later Actions, nearest first, with paid and closed Tasks marked, each with its id and version")]
    public async Task AChainOfThreePeriods_IsListedInOrder()
    {
        _docket.ThreePeriods();

        var read = await _docket.ReadAsync();

        read.State.Should().Be(ActionDeletionReadState.Read);
        read.Code.Should().BeNull();
        var first = read.Chosen!;
        (first.Id, first.RowVersion, first.SourceActionId, first.RightId, first.TypeCode, first.Period, first.BaseDate)
            .Should().Be((First, 11L, null, Right, "US.PAT.GRANTED", null, new DateOnly(2022, 1, 15)));
        Shape(first).Should().Equal("ClosedTask 1 closed", "PaidTask 1 closed", "PeriodClaim 1 open");
        read.Later.Select(a => (a.Id, a.SourceActionId, a.RightId, a.TypeCode, a.Period, a.BaseDate, a.WhenKept)).Should().Equal(
            (Second, First, Right, FeePaid, 1, new DateOnly(2026, 1, 15), ActionWhenKept.GoesOn),
            (Third, Second, Right, FeePaid, 2, new DateOnly(2030, 1, 15), ActionWhenKept.GoesOn));
        Shape(read.Later[0]).Should().Equal("ClosedTask 2 closed", "PaidTask 2 closed", "PeriodClaim 2 open");
        Shape(read.Later[1]).Should().Equal("OpenTask 3 open", "OpenTask 3 open", "PeriodClaim 3 open");

        var rows = read.Later.SelectMany(a => a.Rows).Concat(first.Rows).ToList();
        rows.Should().OnlyContain(r => r.RightId == Right && r.RowVersion == (long)_docket.Rows[r.Id]["versionnumber"]);
        rows.Select(r => r.Id).Concat([First, Second, Third]).Should().BeEquivalentTo(_docket.Rows.Keys, "nothing is left out");
    }

    [Fact(DisplayName = "405an: asked of the middle Action, the earlier one is not in the answer")]
    public async Task AskedOfTheMiddleAction_TheEarlierOneIsNotListed()
    {
        _docket.ThreePeriods();

        var read = await _docket.ReadAsync(Second);

        (read.Chosen!.Id, read.Chosen.Period, read.Chosen.RightId).Should().Be((Second, 1, Right));
        read.Later.Select(a => a.Id).Should().Equal(Third);
    }

    [Fact(DisplayName = "405an: every other kind of row is named for what it is")]
    public async Task EachKindOfRow_IsNamed()
    {
        _docket.ThreePeriods();
        var ids = new Dictionary<Guid, Kind>
        {
            [_docket.AddTask(Third, CycleMemberKeys.Of(4, CycleMemberKeys.DoNotPayPart), EventStatusCode.Closed, ContentCompletionOutcome.NotApplicable).Id] = Kind.DoNotRenewRecord,
            [_docket.AddTask(Third, "respond/final").Id] = Kind.OpenTask,
            [_docket.AddTask(Third, "respond/first", EventStatusCode.Completed, ContentCompletionOutcome.Completed).Id] = Kind.ClosedTask,
            [_docket.AddTask(Third, CycleMemberKeys.Of(4, "grace"), EventStatusCode.Closed, ContentCompletionOutcome.Abandoned).Id] = Kind.ClosedTask,
            [_docket.Add(EventOutcomeTestData.EngineRow(_docket.NextId(), (EngineEventColumns.IntentKey, "sha256:held"),
                (CreateTaskHandler.TypeCodeColumn, HeldFieldChange.TypeCode)), Third).Id] = Kind.HeldItem,
            [_docket.Add(EventOutcomeTestData.EngineRow(_docket.NextId(), (EngineEventColumns.IntentKey, "sha256:claim")), Third).Id] = Kind.Claim,
            [_docket.AddTask(Third, "respond/notice").AsNotice(RightNoticeSamples.Open).Id] = Kind.Notice,
            [_docket.AddTask(Third, "respond/mistake").AsNotice(RightNoticeKinds.ClosedByMistake, "s1").Id] = Kind.MistakeToCorrect,
            [_docket.AddTask(Third, "respond/settled", EventStatusCode.Completed, ContentCompletionOutcome.Completed).AsNotice(RightNoticeKinds.ClosedByMistake, "s2").Id] = Kind.Notice,
        };
        var held = _docket.AddTask(Third, "respond/held");
        held[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
        ids[held.Id] = Kind.HeldItem;

        var read = await _docket.ReadAsync(Third);

        foreach (var (id, kind) in ids)
            read.Chosen!.Rows.Single(r => r.Id == id).Kind.Should().Be(kind);
        read.Later.Should().BeEmpty();
    }

    [Theory(DisplayName = "405an: an open Task to correct a period that was closed by mistake is listed as what it is, with the period its name gives; a name a person changed gives none")]
    [InlineData("Renewal period 12: closed by mistake, record the true outcome", 12)]
    [InlineData("Renewal period 1: closed by mistake, record the true outcome", 1)]
    [InlineData("Renewal period 012: closed by mistake, record the true outcome", null)]
    [InlineData("Renewal period -1: closed by mistake, record the true outcome", null)]
    [InlineData("Renewal period : closed by mistake, record the true outcome", null)]
    [InlineData("Renewal period 12: closed by mistake", null)]
    [InlineData("Call the client", null)]
    [InlineData(null, null)]
    public async Task AMistakeToCorrect_IsListedWithItsPeriod(string? name, int? period)
    {
        _docket.ThreePeriods();
        var task = _docket.AddTask(First, "respond/mistake").AsNotice(RightNoticeKinds.ClosedByMistake, "s1");
        task[CreateTaskHandler.NameColumn] = name;

        var row = (await _docket.ReadAsync()).Chosen!.Rows.Single(r => r.Id == task.Id);

        (row.Kind, row.Period, row.IsOpen, row.RightId).Should().Be((Kind.MistakeToCorrect, period, true, Right));
    }

    // ── An evaluation that is running ──

    [Theory(DisplayName = "405an must-fire: while an evaluation of the Action or of a later one is running, the answer is \"can't tell\"; when it has ended the same read answers")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARunningEvaluation_IsCannotTell(bool ofTheChosen)
    {
        _docket.ThreePeriods();
        var run = _docket.AddRun(ofTheChosen ? First : Third, ProcessingJobStatus.InProgress, minutesAgo: 1);

        (await _docket.ReadAsync()).Should().BeEquivalentTo(ActionDeletionRead.CannotTell("rules.action_delete.evaluation_running"));

        run[RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        (await _docket.ReadAsync()).State.Should().Be(ActionDeletionReadState.Read);
    }

    [Theory(DisplayName = "405an must-fire: an evaluation that is running when the read begins, and makes a Task and ends while the rows are read, is \"can't tell\", of the Action and of a later one; the next read lists its Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEvaluationThatEndsWhileTheRowsAreRead_IsCannotTell(bool ofTheChosen)
    {
        _docket.ThreePeriods();
        var action = ofTheChosen ? First : Third;
        var run = _docket.AddRun(action, ProcessingJobStatus.InProgress, minutesAgo: 1);
        Entity? made = null;
        _docket.AfterRowsOf = actions =>
        {
            if (!actions.Contains(action) || made is not null)
                return;
            made = _docket.AddTask(action, "respond/final");
            run[RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        };

        (await _docket.ReadAsync()).Should().BeEquivalentTo(ActionDeletionRead.CannotTell("rules.action_delete.evaluation_running"));

        made ??= _docket.AddTask(action, "respond/final");
        run[RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        var read = await _docket.ReadAsync();
        read.Later.Append(read.Chosen!).Single(n => n.Id == action).Rows.Should().Contain(r => r.Id == made.Id);
    }

    [Theory(DisplayName = "405an must-fire: an evaluation that begins while the rows are read, after its Action was asked about, and is still running, is \"can't tell\", of the Action and of a later one; once it has ended the read answers")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEvaluationThatBeginsWhileTheRowsAreRead_IsCannotTell(bool ofTheChosen)
    {
        _docket.ThreePeriods();
        var action = ofTheChosen ? First : Third;
        Entity? run = null;
        _docket.AfterRowsOf = actions =>
        {
            if (actions.Contains(action))
                run ??= _docket.AddRun(action, ProcessingJobStatus.InProgress, minutesAgo: 0);
        };

        (await _docket.ReadAsync()).Should().BeEquivalentTo(ActionDeletionRead.CannotTell("rules.action_delete.evaluation_running"));

        run![RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        (await _docket.ReadAsync()).State.Should().Be(ActionDeletionReadState.Read);
    }

    [Theory(DisplayName = "405an: the record of a close or of a confirmation under the Action that is not completed counts as running, for up to 90 minutes, because that close can still record an Action; a completed one does not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOpenCloseOrConfirmation_CountsAsRunning(bool close)
    {
        _docket.ThreePeriods();
        var task = _docket.Rows.Values.First(r => SourceOf(r) == First).Id;
        var row = await OpenedAsync(close, task);

        await AnswersAsync(ActionDeletionReadState.CannotTell, ProcessingJobStatus.InProgress, minutesAgo: 89);
        await AnswersAsync(ActionDeletionReadState.Read, ProcessingJobStatus.InProgress, minutesAgo: 91);
        await AnswersAsync(ActionDeletionReadState.Read, ProcessingJobStatus.Completed, minutesAgo: 1);

        async Task AnswersAsync(ActionDeletionReadState state, ProcessingJobStatus status, int minutesAgo)
        {
            row[RunRecorder.StatusColumn] = new OptionSetValue((int)status);
            row[RunRecorder.ModifiedOnColumn] = Now.UtcDateTime.AddMinutes(-minutesAgo);
            (await _docket.ReadAsync()).State.Should().Be(state);
        }
    }

    /// <summary>The row the real recorder creates for a close of <paramref name="task"/>, or for the confirmation of an intent on it.</summary>
    private async Task<Entity> OpenedAsync(bool close, Guid task)
    {
        Entity? created = null;
        _docket.Dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                row["versionnumber"] = 1L;
                _docket.Rows[row.Id] = created = Written(row);
                return row.Id;
            });
        var recorder = new RunRecorder(_docket.Dataverse.Object, new RecordOwnershipResolverDouble(), new FakeTimeProvider(Now), NullLogger<RunRecorder>.Instance);
        if (close)
            await recorder.OpenClosureAsync(First, Right, new RunClosure(task, CycleMemberKeys.Of(1, "due"), "Completed", "2026-12-26", Person), CancellationToken.None);
        else
            await recorder.BeginConfirmationAsync(First, Right, new RunConfirmation(Person, "sha256:intent", task, EventOutcomeTestData.RuleKey, "3", null), CancellationToken.None);
        return created!;
    }

    [Theory(DisplayName = "405an must-not-fire: a run that stopped without an end counts for 90 minutes after its last write; an ended run, another Action's and another kind of job never stop the read")]
    [InlineData("a run that stopped", 91, false)]
    [InlineData("a run that stopped", 89, true)]
    [InlineData("an ended run", 1, false)]
    [InlineData("another Action's run", 1, false)]
    [InlineData("another kind of job", 1, false)]
    public async Task OtherRuns_DoNotStopTheRead(string what, double minutesAgo, bool stops)
    {
        _docket.ThreePeriods();
        _docket.AddRun(what == "another Action's run" ? Guid.NewGuid() : First, what == "an ended run" ? ProcessingJobStatus.Failed : ProcessingJobStatus.InProgress, minutesAgo,
            what == "another kind of job" ? ProcessingJobType.IntakeRun : ProcessingJobType.RulesEvaluation);

        (await _docket.ReadAsync()).State.Should().Be(stops ? ActionDeletionReadState.CannotTell : ActionDeletionReadState.Read);
    }

    [Fact(DisplayName = "405an: an evaluation that begins after the read stops the preparation of what goes, and one of an Action that is kept does not")]
    public async Task ARunThatBeginsAfterTheRead_StopsThePreparation()
    {
        _docket.ThreePeriods();
        var read = await _docket.ReadAsync();
        var run = _docket.AddRun(Second, ProcessingJobStatus.InProgress, minutesAgo: 0);

        (await PrepareAsync(ActionDeletionChoice.AllActions)).Should().Be(new ActionDeletionPreparation(null, ActionDeletionCodes.EvaluationRunning));
        (await PrepareAsync(ActionDeletionChoice.ThisAction)).Parts.Should().ContainSingle();

        run[RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        (await PrepareAsync(ActionDeletionChoice.AllActions)).Parts.Should().HaveCount(3);

        Task<ActionDeletionPreparation> PrepareAsync(ActionDeletionChoice choice) => _docket.Deletion().PrepareAsync(read, choice, Person, CancellationToken.None);
    }

    [Fact(DisplayName = "405an: an Action with nothing on it is read, with no rows; an id with no row is not found; a Task is no Action")]
    public async Task TheOtherAnswers()
    {
        _docket.ThreePeriods();
        foreach (var id in _docket.Rows.Keys.Where(k => k != First).ToList())
            _docket.Rows.Remove(id);

        var alone = await _docket.ReadAsync();
        (alone.State, alone.Chosen!.Rows.Count, alone.Later.Count).Should().Be((ActionDeletionReadState.Read, 0, 0));

        (await _docket.ReadAsync(Third)).State.Should().Be(ActionDeletionReadState.NotFound);
        (await _docket.ReadAsync(_docket.AddTask(First, "respond/final").Id)).State.Should().Be(ActionDeletionReadState.NotAnAction);
    }

    [Fact(DisplayName = "405an: a person's Action that names no right is read, with none")]
    public async Task AnActionWithoutARight_IsRead()
    {
        _docket.ThreePeriods();
        _docket.Rows[First].Attributes.Remove(EngineEventRegardingLock.RightColumn);

        var read = await _docket.ReadAsync();

        (read.State, read.Chosen!.RightId, read.Later.Count).Should().Be((ActionDeletionReadState.Read, null, 2));
    }

    private static readonly Dictionary<string, (Action<DeletionDocket> Change, string Code)> Unclear = new()
    {
        ["a Task that was changed"] = (d => TaskOf(d, First)[EngineEventColumns.RuleVersion] = "4", ActionDeletionCodes.RowUnproven),
        ["a row a person created"] = (d => TaskOf(d, First)["createdby"] = new EntityReference("systemuser", Person), ActionDeletionCodes.RowUnproven),
        ["a row with no stamps"] = (d => d.Rows[Guid.Empty] = new Entity(EngineEventColumns.Table, Guid.NewGuid())
        {
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, First),
        }, ActionDeletionCodes.RowUnproven),
        ["an unproven row two levels down"] = (d => TaskOf(d, Third)[EngineEventColumns.EngineSeal] = null, ActionDeletionCodes.RowUnproven),
        ["a later Action that was changed"] = (d => d.Rows[Second][EngineEventColumns.BaseDate] = new DateTime(2026, 1, 16), ActionDeletionCodes.RowUnproven),
        ["a later Action that does not say its run"] = (d => d.Rows[Second][EngineEventColumns.RunId] = null, ActionDeletionCodes.RowUnproven),
        ["a read that faults"] = (d => d.QueryFault = new TimeoutException("dataverse"), ActionDeletionCodes.Unavailable),
        ["a read of the Action that faults"] = (d => d.ReadFault = new TimeoutException("dataverse"), ActionDeletionCodes.Unavailable),
        ["an answer that says there is more"] = (d => d.MoreRecords = true, ActionDeletionCodes.TooManyRows),
        ["a row without its version"] = (d => TaskOf(d, First).Attributes.Remove("versionnumber"), ActionDeletionCodes.Unavailable),
    };

    private static Entity TaskOf(DeletionDocket docket, Guid source) => docket.Rows.Values.First(r =>
        SourceOf(r) == source && r.GetAttributeValue<string>(EngineEventColumns.MemberKey) is { } member && member.EndsWith("/due", StringComparison.Ordinal));

    public static TheoryData<string> UnclearDockets() => new(Unclear.Keys);

    [Theory(DisplayName = "405an criterion 2: an unproven row, a fault or a part answer is \"can't tell\", with nothing listed, never \"nothing hangs on it\"")]
    [MemberData(nameof(UnclearDockets))]
    public async Task WhatCannotBeRead_IsCannotTell(string why)
    {
        var (change, code) = Unclear[why];
        _docket.ThreePeriods();
        change(_docket);

        (await _docket.ReadAsync()).Should().BeEquivalentTo(ActionDeletionRead.CannotTell(code));
    }

    [Theory(DisplayName = "405an criterion 2: as many rows as the limit are read; one more, on the first level or a later one, is \"can't tell\"")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneRowAboveTheLimit_IsCannotTell(bool onTheLastLevel)
    {
        _docket.ThreePeriods();
        var source = onTheLastLevel ? Third : First;
        while (_docket.Rows.Count - 1 < ActionDeletion.MaxRows)
            _docket.AddTask(source, $"respond/n{_docket.Rows.Count}");

        var full = await _docket.ReadAsync();
        (full.State, full.Chosen!.Rows.Count + full.Later.Sum(a => a.Rows.Count + 1)).Should().Be((ActionDeletionReadState.Read, ActionDeletion.MaxRows));

        _docket.AddTask(source, "respond/last");
        (await _docket.ReadAsync()).Should().BeEquivalentTo(ActionDeletionRead.CannotTell(ActionDeletionCodes.TooManyRows));
    }

    [Fact(DisplayName = "405an: Actions that hang on each other in a circle are \"can't tell\", and the read ends")]
    public async Task ACircle_IsCannotTell()
    {
        _docket.ThreePeriods();
        _docket.AddCompletion(First, Third, 3);

        (await _docket.ReadAsync()).Should().BeEquivalentTo(ActionDeletionRead.CannotTell(ActionDeletionCodes.RowUnproven));
    }

    // ── What happens to a later Action when it is kept ──

    [Theory(DisplayName = "405an criterion 5: what the read says of a kept Action is what the engine answers of it once its source Action is gone")]
    [InlineData("a renewal period's", nameof(ActionWhenKept.GoesOn))]
    [InlineData("another completion Action", nameof(ActionWhenKept.PlansNothingMore))]
    [InlineData("without an entry", nameof(ActionWhenKept.CannotGoOn))]
    [InlineData("with another Action's entry", nameof(ActionWhenKept.CannotGoOn))]
    public async Task WhenKept_IsWhatTheProofAnswersAfterwards(string which, string said)
    {
        _docket.ThreePeriods();
        var kept = which switch
        {
            "a renewal period's" => _docket.Rows[Second],
            "another completion Action" => _docket.AddCompletion(Second, First, 1, key: "sha256:another"),
            "without an entry" => _docket.AddCompletion(Second, First, 1, provenance: null),
            _ => _docket.AddCompletion(Second, First, 1, provenance: SourceDeletedTestData.Provenance(Third)),
        };

        var read = await _docket.ReadAsync();
        read.Later[0].WhenKept.ToString().Should().Be(said);
        read.Later[1].WhenKept.Should().Be(ActionWhenKept.GoesOn, "its own source Action stays");
        await DeleteTheFirstAsync(read);

        SourceOf(kept).Should().BeNull();
        var evaluation = await SourceDeletedAction.AskOfPeriodActionAsync(_docket.Dataverse.Object, kept, CancellationToken.None);
        var close = await SourceDeletedAction.AskToCompareRightsAsync(_docket.Dataverse.Object, kept, CancellationToken.None);
        (evaluation.Action is not null).Should().Be(said == nameof(ActionWhenKept.GoesOn));
        (close.Action is not null).Should().Be(said != nameof(ActionWhenKept.CannotGoOn));
    }

    [Fact(DisplayName = "405an: an Action that was kept before is read for its own delete, with its right, period and rows; one that cannot be proven is \"can't tell\"")]
    public async Task AKeptAction_CanBeDeletedLater()
    {
        _docket.ThreePeriods();
        await DeleteTheFirstAsync(await _docket.ReadAsync());

        var again = await _docket.ReadAsync(Second);
        (again.State, again.Chosen!.RightId, again.Chosen.Period, again.Chosen.BaseDate, again.Chosen.Rows.Count).Should()
            .Be((ActionDeletionReadState.Read, Right, 1, new DateOnly(2026, 1, 15), 3));
        again.Later.Select(a => a.Id).Should().Equal(Third);
        again.Chosen.Outcome.Should().Be(OutcomeOf(First, 1), "its proof gives the source Action it had");

        _docket.Rows[Second][EngineEventColumns.BaseDate] = new DateTime(2026, 1, 16);
        (await _docket.ReadAsync(Second)).Code.Should().Be(ActionDeletionCodes.RowUnproven);
    }

    private async Task DeleteTheFirstAsync(ActionDeletionRead read) =>
        _docket.Apply(read, await _docket.Deletion().PrepareAsync(read, ActionDeletionChoice.ThisAction, Person, CancellationToken.None));
}
