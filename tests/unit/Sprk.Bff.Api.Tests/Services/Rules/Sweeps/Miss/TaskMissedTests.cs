using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411c-2 (owner decision W1; uac-r2 R3 rulings): the miss sweep records the TaskMissed Action ("Task date passed",
/// <c>SYS.TASK.MISSED</c>) of a passed DEADLINE once per (Task, due date), filed under the Task's source Action, about the Task's own K3-checked
/// <c>sprk_engineright</c>, and enqueues its evaluation once. A Watch rule's item records nothing (until Q-404-1); the class comes from the
/// release by the stamped rule key and the creating version, never a column a person writes. A Task with no trusted right is refused with a
/// coded log and no fallback; a forged row never passes for the Action and never holds the miss back. Synthetic ids only.
/// </summary>
public sealed class TaskMissedTests
{
    // 2027-03-10 00:05 in New York (UTC-5): a Task due 2027-03-09 has passed there.
    private static readonly DateTimeOffset JustAfterMidnightNewYork = new(2027, 3, 10, 5, 5, 0, TimeSpan.Zero);
    private static readonly DateOnly Yesterday = new(2027, 3, 9);
    private static readonly Guid OtherRight = Guid.Parse("41100000-0000-4000-8000-0000000f0bad");

    private readonly MissWorld _world = new();

    private Entity DeadlineTask(string member = "ssp") =>
        _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: member);

    private Task<MissSweepRun> SweepAsync() => _world.Sweep(JustAfterMidnightNewYork).RunAsync("corr-411c2", CancellationToken.None);

    // ── A deadline emits; the right is the Task's own stamp ──

    [Fact(DisplayName = "411c-2: a passed deadline records one TaskMissed Action about the Task's own right, under its source Action, and enqueues its evaluation")]
    public async Task APassedDeadline_RecordsItsTaskMissedAction_AndEnqueuesItsEvaluation()
    {
        var task = DeadlineTask();
        // A person's filing right on the Task: never the TaskMissed Action's right (uac-r2 R3, no fallback, no mix).
        task[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();

        var run = await SweepAsync();

        run.Marked.Should().Be(1, "the miss itself is marked as before");
        var action = _world.MissedActions.Should().ContainSingle().Subject;
        action.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(MissWorld.Right, "the right is the missed Task's own sprk_engineright");
        action.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(MissWorld.SourceAction, "filed under the Task's source Action (C4)");
        action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(TaskMissedAction.KeyFor(task.Id, Yesterday), "one claim per (Task, due date)");
        action.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(MissRunId.For(task.Id, Yesterday).ToString("D"), "the miss's own run");
        action.GetAttributeValue<string>(CreateTaskHandler.NameColumn).Should().Be("Task date passed", "nothing a user sees says missed (owner 2026-12-14)");
        action.GetAttributeValue<DateTime?>(EngineEventColumns.BaseDate).Should().Be(new DateTime(2027, 3, 9), "the date that passed");
        action.GetAttributeValue<string>(EngineEventColumns.RuleKey).Should().Be(MissWorld.DeadlineRule, "the missed Task's rule stamps");
        _world.Creator.Creates.Should().ContainSingle().Which.IsTask.Should().BeFalse("an Action, never assigned");
        _world.Creator.Creates.Single().KeepsSourceActionId.Should().BeTrue("task 405af: as a completion Action");
        FieldProvenance.SourceActionIdOf(action.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)).Should().Be(MissWorld.SourceAction, "the same value as the link");

        var job = _world.Submitted.Should().ContainSingle().Subject;
        job.JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        var payload = job.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        payload.ActionEventId.Should().Be(action.Id);
        payload.RightId.Should().Be(MissWorld.Right, "the evaluation is about the Task's own right");
        _world.ReleaseReads.Should().Equal([RulesReleaseFiles.ReleaseId], "the class is read from the Task's stamped release");
    }

    [Fact(DisplayName = "411c-2: the right is each Task's own stamp (two Tasks, two rights, two Actions)")]
    public async Task EachTasksAction_IsAboutThatTasksOwnRight()
    {
        var first = DeadlineTask("ssp");
        var second = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "bar", right: OtherRight);

        await SweepAsync();

        RightOf(ActionOf(first)).Should().Be(MissWorld.Right);
        RightOf(ActionOf(second)).Should().Be(OtherRight);
        _world.Submitted.Select(j => j.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!.RightId)
            .Should().BeEquivalentTo([MissWorld.Right, OtherRight]);
    }

    // ── A watch does not emit (W1) ──

    [Fact(DisplayName = "411c-2 W1: a Watch rule's item records no TaskMissed Action, from the release's rule type, not the member key")]
    public async Task AWatchRulesItem_RecordsNothing()
    {
        // Member key not "watch", so neither the query nor MissDecision holds it back: only the release says it is a Watch.
        _world.AddTask(Yesterday, ruleKey: MissWorld.WatchRule, version: 1, member: "refusal");

        var run = await SweepAsync();

        _world.MissedActions.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
        run.Counts.Should().Contain(TaskMissedCodes.WatchHeld, 1);
        run.Marked.Should().Be(1, "the miss itself is still marked (toward alerting); only the Action is held");
    }

    [Fact(DisplayName = "411c-2 W1: the class is the CREATING version's (from the intent key), not the version a recalculation re-stamped")]
    public async Task TheClass_IsTheCreatingVersions()
    {
        // Created by Watch rule version 1 (its intent key), re-stamped to version 2 (a version the release does not hold).
        var task = _world.AddTask(Yesterday, ruleKey: MissWorld.WatchRule, version: 1, member: "refusal");
        task[EngineEventColumns.RuleVersion] = "2";
        task.Sealed();

        var run = await SweepAsync();

        _world.MissedActions.Should().BeEmpty("version 1, the creating version, is a Watch");
        run.Counts.Should().Contain(TaskMissedCodes.WatchHeld, 1);
    }

    [Fact(DisplayName = "411c-2 W1: a watch item (member key watch) is not read, so nothing is recorded and no release is read")]
    public async Task AWatchItem_IsNotRead()
    {
        _world.AddTask(Yesterday, ruleKey: MissWorld.WatchRule, version: 1, member: EngineEventWriter.WatchMemberKey);

        var run = await SweepAsync();

        run.Read.Should().Be(0, "the W1 filter stays until Q-404-1");
        _world.MissedActions.Should().BeEmpty();
        _world.ReleaseReads.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-2: a Task re-stamped since its create (release and version moved together) records, logged at Information, not as a missing rule")]
    public async Task AReStampedTask_Records_WithoutAWarning()
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        // Created by version 1 (its intent key), re-stamped by a recalculation to version 2 of a later release, which no longer holds version 1:
        // the real state (release and version move together, one version per rule key in a release).
        const string Later = "docketing/us/2027.Q2-draft";
        var task = DeadlineTask();
        task[EngineEventColumns.RuleVersion] = "2";
        task[EngineEventColumns.ReleaseId] = Later;
        task.Sealed();
        var committed = MissWorld.Release.Value;
        var later = new ReleaseBundleContent
        {
            ReleaseId = Later,
            VersionLabel = committed.VersionLabel,
            Rules = committed.Rules.Where(r => r.Document.RuleKey != MissWorld.DeadlineRule).ToList(),
            Calendars = committed.Calendars,
            Parameters = committed.Parameters,
            Catalog = committed.Catalog,
            SignalMaps = committed.SignalMaps,
        };
        _world.ReleaseRead = id => id == Later ? new ReleaseContentRead(ReleaseContentState.Found, later) : new ReleaseContentRead(ReleaseContentState.NotFound);

        var run = await SweepAsync();

        _world.MissedActions.Should().ContainSingle();
        run.Marked.Should().Be(1);
        _world.ReleaseReads.Should().Equal([Later], "the stamped release is the one read");
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information && e.Message.Contains(TaskMissedCodes.RuleRestamped));
    }

    // ── No stamp, or a failed K3: refused, with no fallback ──

    [Fact(DisplayName = "411c-2 R3: a Task with no engine right is refused with a coded log, never the filing right instead; the miss is still marked")]
    public async Task NoEngineRight_IsRefused_WithNoFallback()
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        var task = DeadlineTask();
        task.Attributes.Remove(EngineEventColumns.EngineRight);
        task[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();

        var run = await SweepAsync();

        _world.MissedActions.Should().BeEmpty();
        _world.Creator.Creates.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty("no fallback to sprk_regardingipright");
        run.Counts.Should().Contain(TaskMissedCodes.EngineRightUntrusted, 1);
        run.Marked.Should().Be(1, "fail toward alerting: the miss is marked and noticed anyway");
        var entry = logger.Entries.Should().ContainSingle(e => e.Message.Contains(TaskMissedCodes.EngineRightUntrusted)).Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain(task.Id.ToString()).And.Contain(EngineEventColumns.EngineRightMissingCode).And.NotContain(OtherRight.ToString());
    }

    [Theory(DisplayName = "411c-2 R3: a Task that fails K3 (made by a person, on behalf of one, or for one) is refused, with no fallback")]
    [InlineData("person")]
    [InlineData("onBehalf")]
    [InlineData("forPerson")]
    [InlineData("unstamped")]
    public async Task AFailedK3_IsRefused(string how)
    {
        var task = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp",
            creator: how == "person" ? MissWorld.Person : null, onBehalf: how == "onBehalf", forPerson: how == "forPerson");
        if (how == "unstamped")
            task.Attributes.Remove(EngineEventColumns.ContentHash);
        task[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();

        var result = await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-411c2", null, CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.Refused);
        result.Code.Should().Be(TaskMissedCodes.EngineRightUntrusted);
        _world.Creator.Creates.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: the record of a passed date never asks for a close with a list: it records and submits as before, although the Task was closed with one and opened again")]
    public async Task APassedDate_AsksForNoCloseRecord()
    {
        var task = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp");
        task[EngineEventColumns.FieldProvenance] = $"{{\"{EngineEventColumns.CompletionOutcome}\":{{\"source\":\"Human\",\"closedBy\":\"{MissWorld.Person:D}\",\"closeId\":\"{Guid.NewGuid():D}\"}}}}";
        task.Sealed();
        _world.CompletionRuns = new Closures.NoCloseRecords(_world.Dataverse.Object);

        var result = await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-408b", null, CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.Enqueued);
        _world.Creator.Creates.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-2: a malformed stamp is a deterministic refusal, never a retried fault")]
    public async Task AMalformedStamp_IsRefused_NotRetried()
    {
        var task = DeadlineTask();
        task[EngineEventColumns.ContentHash] = "sha256:not-a-hash";
        task.Sealed();

        var result = await RecordAsync(task.Id);

        result.State.Should().Be(CompletionRecordState.Refused);
        result.Code.Should().Be(TaskMissedCodes.StampMismatch);
        _world.Creator.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-2: a due date moved since the sweep's read is no longer this miss: refused, nothing created")]
    public async Task AMovedDueDate_IsNoLongerThisMiss()
    {
        var task = DeadlineTask();

        var result = await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday.AddDays(-1), MissRunId.For(task.Id, Yesterday.AddDays(-1))), "corr-411c2", null, CancellationToken.None);

        result.Code.Should().Be(TaskMissedCodes.NoLongerMissed);
        _world.Creator.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-2: the create refused is a counted refusal and the Task is marked; the create unavailable leaves it open")]
    public async Task TheCreatorsAnswer_RefusedMarks_UnavailableRetries()
    {
        var refused = DeadlineTask("ssp");
        _world.Creator.Answer = EngineEventCreateOutcome.Refused;
        var first = await SweepAsync();
        first.Counts.Should().Contain("creator.answer", 1);
        first.Marked.Should().Be(1);
        _world.Status(refused.Id).Should().Be(EventStatusCode.Closed);

        var unavailable = DeadlineTask("bar");
        _world.Creator.Answer = EngineEventCreateOutcome.Unavailable;
        var second = await SweepAsync();
        second.Counts.Should().Contain(MissSweepService.TaskMissedRetryCode, 1);
        _world.Status(unavailable.Id).Should().Be(EventStatusCode.Open);
        _world.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b must-fire (uac-r2): a miss's claim whose holder is gone when it is read is a claim fault: nothing is recorded or evaluated, and the caller retries")]
    public async Task AHeldClaimWithNoHolder_IsAClaimFault()
    {
        var task = DeadlineTask();
        _world.Creator.Answer = EngineEventCreateOutcome.ClaimHeld;

        var result = await RecordAsync(task.Id);

        (result.State, result.Code).Should().Be((CompletionRecordState.Unavailable, ExecutorCodes.ClaimFault));
        _world.Submitted.Should().BeEmpty();

        _world.Creator.Answer = null;
        (await RecordAsync(task.Id)).State.Should().Be(CompletionRecordState.Enqueued);
        _world.Creator.Creates.Should().ContainSingle().Which.IntentKey.Should().Be(TaskMissedAction.KeyFor(task.Id, Yesterday), "the retry records under the miss's own key");
    }

    [Fact(DisplayName = "405b must-fire (uac-r2): a miss's holder that is found and is gone when it is read again is a claim fault too: nothing is recorded beside the key, and the caller retries")]
    public async Task AHolderGoneBeforeItsReread_IsAClaimFault()
    {
        var task = DeadlineTask();
        var first = await RecordAsync(task.Id);
        first.State.Should().Be(CompletionRecordState.Enqueued);
        _world.Creator.AfterFind = () => _world.Rows.TryRemove(first.ActionEventId!.Value, out _);

        var held = await RecordAsync(task.Id);

        (held.State, held.Code).Should().Be((CompletionRecordState.Unavailable, ExecutorCodes.ClaimFault));
        _world.Creator.Creates.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();

        _world.Creator.AfterFind = null;
        (await RecordAsync(task.Id)).State.Should().Be(CompletionRecordState.Enqueued);
        _world.Creator.Creates.Select(c => c.IntentKey).Should().Equal(TaskMissedAction.KeyFor(task.Id, Yesterday), TaskMissedAction.KeyFor(task.Id, Yesterday));
    }

    private Task<CompletionRecordResult> RecordAsync(Guid taskId) =>
        _world.Actions().RecordMissAsync(new MissedTask(taskId, Yesterday, MissRunId.For(taskId, Yesterday)), "corr-411c2", null, CancellationToken.None);

    // ── The id of its source Action (task 405af) ──

    [Theory(DisplayName = "405af must-fire: an Action that records that a Task's date has passed, under its own key or beside a held one, is recognised by the wider question through the id of its create once its source Action was deleted; the period's question does not take it, and with a different or no id it is refused with the existing reason")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItsDeletedSource_IsRecognisedThroughTheIdOfTheCreate(bool besideAHeldKey)
    {
        var task = DeadlineTask();
        if (besideAHeldKey)
            Squat(task, "person");
        var action = _world.Rows[(await RecordAsync(task.Id)).ActionEventId!.Value];
        action[EngineEventColumns.SourceAction] = null;
        _world.Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, MissWorld.SourceAction, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).Returns(SourceDeletedTestData.NotFound);
        var kept = action[EngineEventColumns.FieldProvenance];

        var answer = await SourceDeletedAction.AskToCompareRightsAsync(_world.Dataverse.Object, action, CancellationToken.None);

        answer.Action!.RightId.Should().Be(MissWorld.Right);
        answer.Action.EventId.Should().Be(action.Id);
        (await SourceDeletedAction.AskOfPeriodActionAsync(_world.Dataverse.Object, action, CancellationToken.None)).Reason.Should().Be("source_link_empty");
        action[EngineEventColumns.FieldProvenance] = SourceDeletedTestData.Provenance(SourceDeletedTestData.AnotherSource);
        (await SourceDeletedAction.AskToCompareRightsAsync(_world.Dataverse.Object, action, CancellationToken.None)).Should().Be(new SourceDeletedAnswer(null, "source_id_no_match"));
        action[EngineEventColumns.FieldProvenance] = null;
        (await SourceDeletedAction.AskToCompareRightsAsync(_world.Dataverse.Object, action, CancellationToken.None)).Should().Be(new SourceDeletedAnswer(null, "source_id_missing"));
        kept.Should().NotBeNull();
    }

    [Fact(DisplayName = "405af must-not-fire: an Action recorded without the id stays without it: a re-run of the same date resumes it and writes nothing on it")]
    public async Task AnActionWithoutTheId_IsNeverGivenOne()
    {
        var task = DeadlineTask();
        var first = await RecordAsync(task.Id);
        var action = _world.Rows[first.ActionEventId!.Value];
        action[EngineEventColumns.FieldProvenance] = null;
        var before = action.Attributes.ToDictionary(a => a.Key, a => a.Value);
        _world.Dataverse.Invocations.Clear();

        var again = await RecordAsync(task.Id);

        (again.State, again.ActionEventId).Should().Be((CompletionRecordState.Enqueued, first.ActionEventId));
        _world.Rows[action.Id].Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(before);
        _world.Dataverse.Invocations.Select(i => i.Method.Name).Should().NotBeEmpty().And.NotContain(n => n.Contains("Update") || n.Contains("Create"), "it is read, never written");
        _world.Creator.Creates.Should().ContainSingle();
    }

    // ── Redelivery gives one ──

    [Fact(DisplayName = "411c-2: a re-run of the same miss (the mark conflicted) resumes its claim: one Action, one evaluation run")]
    public async Task ARerun_ResumesItsClaim_OneActionOneRun()
    {
        var task = DeadlineTask();
        _world.ChangeBeforeWrite = task.Id; // a person's edit just before the first mark: the mark conflicts, the Task stays open

        var first = await SweepAsync();
        var second = await SweepAsync();
        var third = await SweepAsync();

        first.Marked.Should().Be(0);
        second.Marked.Should().Be(1);
        third.Read.Should().Be(0, "a marked Task leaves the query");
        _world.MissedActions.Should().ContainSingle("one TaskMissed Action per Task per miss");
        _world.Creator.Creates.Should().ContainSingle();
        _world.Submitted.Should().HaveCount(2, "the resumed claim enqueues again");
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("both name one run: the job evaluates it once");
    }

    [Fact(DisplayName = "411c-2: a queue fault leaves the Task open; the next run resumes the claim and enqueues once more (still one Action)")]
    public async Task ASubmitFault_IsRetried_WithOneAction()
    {
        var task = DeadlineTask();
        _world.FailSubmit = true;

        var first = await SweepAsync();
        var afterFirst = _world.Status(task.Id);
        _world.FailSubmit = false;
        var second = await SweepAsync();

        first.Marked.Should().Be(0);
        first.Counts.Should().Contain(MissSweepService.TaskMissedRetryCode, 1);
        afterFirst.Should().Be(EventStatusCode.Open, "left open by the first run");
        second.Marked.Should().Be(1);
        _world.MissedActions.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-2: a due date that moved and passed again is a new miss (a new key)")]
    public void TheKey_IsPerTaskAndDueDate()
    {
        var task = Guid.Parse("41100000-0000-4000-8000-0000000000a1");
        var key = TaskMissedAction.KeyFor(task, Yesterday);

        key.Should().MatchRegex("^sha256:[0-9a-f]{64}$");
        TaskMissedAction.KeyFor(task, Yesterday).Should().Be(key);
        TaskMissedAction.KeyFor(task, Yesterday.AddDays(7)).Should().NotBe(key);
        TaskMissedAction.KeyFor(Guid.Parse("41100000-0000-4000-8000-0000000000a2"), Yesterday).Should().NotBe(key);
    }

    // ── Forged rows never suppress ──

    [Theory(DisplayName = "411c-2 (E-1): a forged holder of the miss's key never passes for its Action and never suppresses it: coded, counted, and the miss's own Action is recorded beside it once")]
    [InlineData("person")]
    [InlineData("otherType")]
    [InlineData("otherParent")]
    [InlineData("otherRun")]
    [InlineData("no seal")] // task 405h: every column as the engine's own Action, and no seal
    public async Task AForgedClaim_NeverPassesForTheAction_NorSuppressesIt(string forgery)
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        var task = DeadlineTask();
        Squat(task, forgery);

        var run = await SweepAsync();

        run.Counts.Should().Contain(TaskMissedCodes.ClaimUntrusted, 1);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(TaskMissedCodes.ClaimUntrusted));
        var own = OwnActions(task).Should().ContainSingle("the miss's own Action is recorded beside the squatted key").Subject;
        own.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().StartWith(TaskMissedAction.KeyFor(task.Id, Yesterday) + "~");
        RightOf(own).Should().Be(MissWorld.Right);
        var payload = _world.Submitted.Should().ContainSingle().Subject.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        payload.ActionEventId.Should().Be(own.Id, "the forged row is never evaluated as the Action");
        run.Marked.Should().Be(1, "the forged row does not hold the miss back");
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411c-2 (E-1): a re-run after recording beside a squatted key finds that trusted Action by its run: no duplicate")]
    public async Task ARerunBesideASquattedKey_FindsItsOwnAction_NoDuplicate()
    {
        var task = DeadlineTask();
        Squat(task, "person");
        _world.ChangeBeforeWrite = task.Id; // the first mark conflicts, so the second run records again

        var first = await SweepAsync();
        var second = await SweepAsync();

        first.Marked.Should().Be(0);
        second.Marked.Should().Be(1);
        OwnActions(task).Should().ContainSingle("one TaskMissed Action per miss, even beside a squatted key");
        _world.Creator.Creates.Should().ContainSingle();
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("both runs enqueue the one Action");
    }

    [Fact(DisplayName = "411c-2 (E-1): a forged row beside the squatted key (a person's, carrying the suffix form) is not trusted; the miss's own Action is recorded")]
    public async Task AForgedRowBesideTheKey_IsNotTrusted()
    {
        var task = DeadlineTask();
        Squat(task, "person");
        var forgedBeside = Guid.Parse("41100000-0000-4000-8000-0000000f0f01");
        _world.Rows[forgedBeside] = ForgedRow(task, forgedBeside, TaskMissedAction.KeyFor(task.Id, Yesterday) + "~00000000000000000000000000000000", "person");

        await SweepAsync();

        var own = OwnActions(task).Should().ContainSingle().Subject;
        own.Id.Should().NotBe(forgedBeside);
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-2 (pass 2): the engine's own Action of this miss about another right (the Task's right changed) is refused, never a second Action")]
    public async Task TheOwnActionAboutAnotherRight_IsRefused_NotDuplicated()
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        var task = DeadlineTask();
        Squat(task, "otherRight"); // app-created, K3-intact, this run, parent and type: the engine's own row, about another right

        var run = await SweepAsync();

        run.Counts.Should().Contain(TaskMissedCodes.RightChanged, 1);
        run.Counts.Should().NotContainKey(TaskMissedCodes.ClaimUntrusted);
        _world.Creator.Creates.Should().BeEmpty("never a second Action beside the engine's own");
        _world.Submitted.Should().BeEmpty();
        run.Marked.Should().Be(1, "the miss itself is still marked");
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(TaskMissedCodes.RightChanged));
    }

    [Fact(DisplayName = "411c-2 (pass 2): run 1 records under R1, the Task is re-pointed to R2, run 2 is refused right_changed: still one Action")]
    public async Task ARePointedRight_IsRefused_StillOneAction()
    {
        var task = DeadlineTask();
        _world.ChangeBeforeWrite = task.Id; // run 1's mark conflicts: the Task stays open

        var first = await SweepAsync();
        task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();
        var second = await SweepAsync();

        first.Marked.Should().Be(0);
        second.Counts.Should().Contain(TaskMissedCodes.RightChanged, 1);
        second.Marked.Should().Be(1);
        var only = OwnActions(task).Should().ContainSingle().Subject;
        RightOf(only).Should().Be(MissWorld.Right, "the Action keeps the right it was recorded about");
        _world.Submitted.Should().ContainSingle("only run 1 enqueued");
    }

    [Fact(DisplayName = "411c-2 (pass 2): recorded beside a squatted key under R1, re-pointed to R2: refused right_changed, no second Action")]
    public async Task ARePointedRightBesideASquattedKey_IsRefused()
    {
        var task = DeadlineTask();
        Squat(task, "person");
        _world.ChangeBeforeWrite = task.Id;

        await SweepAsync();
        task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();
        var second = await SweepAsync();

        second.Counts.Should().Contain(TaskMissedCodes.RightChanged, 1);
        OwnActions(task).Should().ContainSingle();
        _world.Creator.Creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-2 (pass 2): more than 50 forged rows beside the key (older, a person's) never push the own Action out: no duplicate")]
    public async Task ManyForgedRowsBesideTheKey_DoNotHideTheOwnAction()
    {
        var task = DeadlineTask();
        Squat(task, "person");
        _world.ChangeBeforeWrite = task.Id;
        await SweepAsync(); // records the own Action beside the key; the mark conflicts

        for (var n = 0; n < 60; n++)
        {
            var id = Guid.Parse($"41100000-0000-4000-8000-0000f0f1{n:x4}");
            var forged = ForgedRow(task, id, TaskMissedAction.KeyFor(task.Id, Yesterday) + "~" + n.ToString("x32", System.Globalization.CultureInfo.InvariantCulture), "person");
            forged["createdon"] = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(n); // older than the own Action
            _world.Rows[id] = forged;
        }

        var second = await SweepAsync();

        second.Marked.Should().Be(1);
        OwnActions(task).Should().ContainSingle("the own Action is still found");
        _world.Creator.Creates.Should().ContainSingle();
    }

    private void Squat(Entity task, string forgery)
    {
        var forged = Guid.Parse("41100000-0000-4000-8000-0000000f0f00");
        _world.Rows[forged] = ForgedRow(task, forged, TaskMissedAction.KeyFor(task.Id, Yesterday), forgery);
    }

    private static Entity ForgedRow(Entity task, Guid id, string intentKey, string forgery)
    {
        var row = new Entity(EngineEventColumns.Table, id)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = MissWorld.DeadlineRule,
            [EngineEventColumns.RuleVersion] = "1",
            [EngineEventColumns.ReleaseId] = RulesReleaseFiles.ReleaseId,
            [EngineEventColumns.ContentHash] = EventOutcomeTestData.ContentHash,
            [EngineEventColumns.IntentKey] = intentKey,
            [EngineEventColumns.RunId] = forgery == "otherRun" ? Guid.NewGuid().ToString("D") : MissRunId.For(task.Id, Yesterday).ToString("D"),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, forgery == "otherParent" ? id : MissWorld.SourceAction),
            [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, forgery == "otherRight" ? OtherRight : MissWorld.Right),
            [CreateTaskHandler.TypeCodeColumn] = forgery == "otherType" ? "US.PAT.OA.MAILED" : TaskMissedAction.TypeCode,
            ["createdby"] = new EntityReference("systemuser", forgery == "person" ? MissWorld.Person : MissWorld.App),
            ["modifiedby"] = new EntityReference("systemuser", forgery == "person" ? MissWorld.Person : MissWorld.App), // as Dataverse sets it on a create
        };
        return forgery == "no seal" ? row : row.Sealed(); // task 405h: each other case is refused by its own check
    }

    /// <summary>The TaskMissed Actions the engine created for <paramref name="task"/>'s miss (the creator's rows; forged rows excluded).</summary>
    private List<Entity> OwnActions(Entity task) => _world.Creator.Created
        .Select(id => _world.Rows[id])
        .Where(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey)!.StartsWith(TaskMissedAction.KeyFor(task.Id, Yesterday), StringComparison.Ordinal))
        .ToList();

    // ── The switch (uac-r2 pass 1 on 411c-2): RecordTaskMissed, default off ──

    [Fact(DisplayName = "411c-2: recording TaskMissed is OFF by default")]
    public void TheSwitch_IsOffByDefault() => new MissSweepOptions().RecordTaskMissed.Should().BeFalse();

    [Fact(DisplayName = "411c-2: with the switch off, nothing is recorded or read, the skip is counted, and the mark and the notice still run")]
    public async Task SwitchOff_RecordsNothing_MarksAndNotices()
    {
        _world.RecordTaskMissed = false;
        var task = DeadlineTask();
        _world.Assign(task, MissWorld.ContactA);

        var run = await SweepAsync();

        run.Counts.Should().Contain(MissSweepService.TaskMissedOffCode, 1);
        _world.MissedActions.Should().BeEmpty();
        _world.Creator.Creates.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
        _world.ReleaseReads.Should().BeEmpty();
        run.Marked.Should().Be(1);
        _world.Outbox.Should().ContainSingle("the notice still goes");
    }

    [Fact(DisplayName = "411c-2: with the switch on, the Action is recorded and the skip is not counted")]
    public async Task SwitchOn_Records()
    {
        _world.RecordTaskMissed = true;
        DeadlineTask();

        var run = await SweepAsync();

        run.Counts.Should().NotContainKey(MissSweepService.TaskMissedOffCode);
        _world.MissedActions.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-2 control: the Action this miss recorded itself is resumed as its own (must not fire)")]
    public async Task TheOwnClaim_IsResumed()
    {
        var task = DeadlineTask();
        await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-411c2", null, CancellationToken.None);

        var again = await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-411c2", null, CancellationToken.None);

        again.State.Should().Be(CompletionRecordState.Enqueued);
        again.ActionEventId.Should().Be(_world.MissedActions.Single().Id);
    }

    [Fact(DisplayName = "405a ruling on modifiedby (must not fire): the miss's own Action, changed by a person since, is AlreadyRecorded: never resumed, enqueued again or recorded beside")]
    public async Task TheOwnClaim_ChangedByAPerson_IsAlreadyRecorded()
    {
        var task = DeadlineTask();
        await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-411c2", null, CancellationToken.None);
        var own = _world.MissedActions.Single();
        own["modifiedby"] = new EntityReference("systemuser", MissWorld.Person);
        var submitted = _world.Submitted.Count;

        var again = await _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-411c2", null, CancellationToken.None);

        again.State.Should().Be(CompletionRecordState.AlreadyRecorded);
        again.ActionEventId.Should().Be(own.Id);
        _world.Submitted.Should().HaveCount(submitted, "a changed Action is never resumed");
        _world.MissedActions.Should().ContainSingle("nothing is recorded beside it");
    }

    [Theory(DisplayName = "411c-2: a stamped release that cannot name the rule does not hold a TaskMissed back (recorded, toward alerting)")]
    [InlineData("notFound")]
    [InlineData("broken")]
    [InlineData("versionAbsent")]
    public async Task AnUnresolvedRule_StillRecords(string how)
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        var task = how == "versionAbsent"
            ? _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 9, member: "ssp")
            : DeadlineTask();
        if (how != "versionAbsent")
            _world.ReleaseRead = _ => new ReleaseContentRead(how == "notFound" ? ReleaseContentState.NotFound : ReleaseContentState.Broken);

        var run = await SweepAsync();

        _world.MissedActions.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
        run.Marked.Should().Be(1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(TaskMissedCodes.RuleUnresolved));
    }

    // ── A release that cannot be read now: retried, then the owner's 2-day window ──

    [Theory(DisplayName = "411c-2: a release read that is pending or faults leaves the Task open for the next run")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableRelease_IsRetried(bool fault)
    {
        var task = DeadlineTask();
        _world.ReleaseRead = _ => fault ? throw new TimeoutException("Simulated store fault") : new ReleaseContentRead(ReleaseContentState.Pending);

        var run = await SweepAsync();

        run.Marked.Should().Be(0);
        run.Counts.Should().Contain(MissSweepService.TaskMissedRetryCode, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        _world.MissedActions.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-2, E-3: on the final delivery (2 office-local days after the first attempt) a fault is a counted drop and the Task is marked")]
    public async Task OnTheFinalDelivery_AFaultIsACountedDrop()
    {
        var task = DeadlineTask();
        _world.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Pending);

        _world.FirstAttemptOn(task.Id, Yesterday, new DateOnly(2027, 3, 10));

        var run = await _world.Sweep(JustAfterMidnightNewYork.AddDays(2)).RunAsync("corr-411c2", CancellationToken.None);

        run.Counts.Should().Contain(MissSweepService.TaskMissedDroppedCode, 1);
        run.Marked.Should().Be(1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    // ── The class, from the release ──

    [Theory(DisplayName = "411c-2: the class of a rule is the release's rule type (Watch holds; DeadlineFamily and CycleSchedule record)")]
    [InlineData(MissWorld.DeadlineRule, 1, nameof(TaskMissedClass.Deadline))]
    [InlineData("US-TM-RENEWAL", 1, nameof(TaskMissedClass.Deadline))]
    [InlineData(MissWorld.WatchRule, 1, nameof(TaskMissedClass.Watch))]
    [InlineData(MissWorld.WatchRule, 2, nameof(TaskMissedClass.Unresolved))]
    [InlineData("NO-SUCH-RULE", 1, nameof(TaskMissedClass.Unresolved))]
    public void TheClass_IsTheReleasesRuleType(string ruleKey, int version, string expected)
    {
        var found = new ReleaseContentRead(ReleaseContentState.Found, MissWorld.Release.Value);

        TaskMissedAction.ClassOf(found, ruleKey, version).ToString().Should().Be(expected);
    }

    [Theory(DisplayName = "411c-2: a release that is not there or broken is unresolved; a pending scan is unavailable")]
    [InlineData(ReleaseContentState.NotFound, nameof(TaskMissedClass.Unresolved))]
    [InlineData(ReleaseContentState.Broken, nameof(TaskMissedClass.Unresolved))]
    [InlineData(ReleaseContentState.Pending, nameof(TaskMissedClass.Unavailable))]
    public void TheClass_OfAReleaseWithoutContent(ReleaseContentState state, string expected) =>
        TaskMissedAction.ClassOf(new ReleaseContentRead(state), MissWorld.DeadlineRule, 1).ToString().Should().Be(expected);

    // ── 411c-3 (the K-1 residual): the source Action's CONFIRMED right is held against the Task's ──

    /// <summary>Makes the source Action an engine row (K3-trusted unless <paramref name="creator"/> is a person) about <paramref name="right"/>.</summary>
    private void EngineSourceAction(Guid right, Guid? creator = null, Guid? id = null)
    {
        var actionId = id ?? MissWorld.SourceAction;
        var action = EventOutcomeTestData.EngineRow(actionId, ("createdby", new EntityReference("systemuser", creator ?? MissWorld.App)));
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
        _world.Rows[actionId] = action.Sealed();
    }

    private Task<CompletionRecordResult> RecordDeadlineMissAsync(Entity task) =>
        _world.Actions().RecordMissAsync(new MissedTask(task.Id, Yesterday, MissRunId.For(task.Id, Yesterday)), "corr-411c3", null, CancellationToken.None);

    [Fact(DisplayName = "411c-3 K-1 (must fire): an engine source Action whose trusted right is another right refuses the TaskMissed, coded, ids only")]
    public async Task AnEngineSourceAction_OnAnotherRight_Refuses()
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        EngineSourceAction(OtherRight);
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.State.Should().Be(CompletionRecordState.Refused);
        result.Code.Should().Be(TaskMissedCodes.SourceRightMismatch);
        _world.Creator.Creates.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
        var entry = logger.Entries.Should().ContainSingle(e => e.Message.Contains(TaskMissedCodes.SourceRightMismatch)).Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain(task.Id.ToString()).And.Contain(MissWorld.SourceAction.ToString());
    }

    [Fact(DisplayName = "405h must-fire: a source Action that is not verified is logged once with its id and the reason when a miss asks for its right")]
    public async Task ASourceActionThatIsNotVerified_IsLogged()
    {
        var logger = new CapturingLogger<CompletionActionEnqueuer>();
        _world.ActionsLogger = logger;
        EngineSourceAction(MissWorld.Right);
        _world.Rows[MissWorld.SourceAction][EngineEventColumns.RuleVersion] = "9";

        await RecordDeadlineMissAsync(DeadlineTask());

        logger.Entries.Where(e => e.Event == Sprk.Bff.Api.Services.Rules.Execution.Core.RulesExecutionEvents.EngineSealRefused).Should().ContainSingle()
            .Which.Message.Should().Contain(MissWorld.SourceAction.ToString()).And.Contain(EngineRowSeal.SealMismatch);
    }

    [Fact(DisplayName = "411c-3 K-1 (must fire): through the sweep, the refusal is counted and the miss is still marked (toward alerting)")]
    public async Task AnEngineSourceAction_OnAnotherRight_IsCounted_AndTheMissMarked()
    {
        EngineSourceAction(OtherRight);
        DeadlineTask();

        var run = await SweepAsync();

        _world.MissedActions.Should().BeEmpty();
        run.Counts.Should().Contain(TaskMissedCodes.SourceRightMismatch, 1);
        run.Marked.Should().Be(1);
    }

    [Fact(DisplayName = "411c-3 K-1 (must not fire): an engine source Action on the Task's own right records")]
    public async Task AnEngineSourceAction_OnTheSameRight_Records()
    {
        EngineSourceAction(MissWorld.Right);
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.State.Should().Be(CompletionRecordState.Enqueued);
        _world.MissedActions.Should().ContainSingle();
    }

    [Fact(DisplayName = "405h must-fire: a missed Task that does not match its seal is refused with the seal code; nothing is recorded")]
    public async Task ATaskThatIsNotVerified_IsRefused()
    {
        var task = DeadlineTask();
        task[EngineEventColumns.ReleaseId] = "another-release";

        var result = await RecordAsync(task.Id);

        (result.State, result.Code).Should().Be((CompletionRecordState.Refused, ExecutorCodes.SealRefused));
        _world.Creator.Creates.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405h must-fire: a holder of the miss's key that no longer matches its seal is not resumed as its Action")]
    public async Task AHolderThatIsNotVerified_IsNotResumed()
    {
        var task = DeadlineTask();
        var first = await RecordAsync(task.Id);
        _world.Rows[first.ActionEventId!.Value][EngineEventColumns.ReleaseId] = "another-release";

        var second = await RecordAsync(task.Id);

        second.ActionEventId.Should().NotBe(first.ActionEventId!.Value);
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().HaveCount(_world.Submitted.Count, "the changed row's evaluation is not enqueued again");
    }

    [Fact(DisplayName = "405h: an engine source Action that does not match its seal confirms no right, as one that fails K3")]
    public async Task ASourceActionThatIsNotVerified_ConfirmsNoRight()
    {
        EngineSourceAction(MissWorld.Right);
        _world.Rows[MissWorld.SourceAction][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        var task = DeadlineTask();

        (await RecordDeadlineMissAsync(task)).State.Should().Be(CompletionRecordState.Enqueued);
    }

    [Fact(DisplayName = "411c-3 K-1 (must not fire, ruling 3): an engine-claiming source Action that fails K3 confirms no right: still recorded")]
    public async Task AnUntrustedEngineSourceAction_DoesNotSuppress()
    {
        EngineSourceAction(OtherRight, creator: MissWorld.Person);
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.State.Should().Be(CompletionRecordState.Enqueued);
        _world.MissedActions.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-3 K-1 (must not fire, ruling 3): a person's source Action with no evaluate run (the real trusted-right path) confirms no right: recorded")]
    public async Task APersonsSourceAction_WithNoRun_DoesNotSuppress()
    {
        _world.Rows[MissWorld.SourceAction][EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.State.Should().Be(CompletionRecordState.Enqueued, "a link alone, with no intact evaluate run, confirms nothing");
        _world.MissedActions.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-3 K-1 (must fire): a person's source Action whose intact run confirms another right refuses")]
    public async Task APersonsSourceAction_ConfirmedOnAnotherRight_Refuses()
    {
        var asked = new List<Guid>();
        _world.TrustedRight = (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult(new ActionTrustedRight(OtherRight, null, null, "SOME.TYPE", null, null));
        };
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.Code.Should().Be(TaskMissedCodes.SourceRightMismatch);
        asked.Should().Equal([MissWorld.SourceAction]);
        _world.Creator.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-3 K-1 (must not fire): a person's source Action whose intact run confirms the Task's own right records")]
    public async Task APersonsSourceAction_ConfirmedOnTheSameRight_Records()
    {
        _world.TrustedRight = (_, _) => Task.FromResult(new ActionTrustedRight(MissWorld.Right, null, null, "SOME.TYPE", null, null));
        var task = DeadlineTask();

        (await RecordDeadlineMissAsync(task)).State.Should().Be(CompletionRecordState.Enqueued);
    }

    [Theory(DisplayName = "411c-3 K-1 (must not fire, ruling 3): a person's source Action with no confirmed right (re-filed, no run) records")]
    [InlineData(ActionEvaluationCodes.RightLinkMismatch)]
    [InlineData(ActionEvaluationCodes.RightNoRun)]
    public async Task APersonsSourceAction_WithNoConfirmedRight_Records(string code)
    {
        _world.TrustedRight = (_, _) => Task.FromResult(ActionTrustedRight.None(code));
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.State.Should().Be(CompletionRecordState.Enqueued);
    }

    [Fact(DisplayName = "411c-3 K-1: the source Action's right read faulting is Unavailable (retried), nothing recorded")]
    public async Task TheSourceRightRead_Faulting_IsUnavailable()
    {
        _world.TrustedRight = (_, _) => Task.FromException<ActionTrustedRight>(new TimeoutException("Simulated run read fault"));
        var task = DeadlineTask();

        var result = await RecordDeadlineMissAsync(task);

        result.State.Should().Be(CompletionRecordState.Unavailable);
        result.Code.Should().Be(TaskMissedCodes.SourceRightUnavailable);
        _world.Creator.Creates.Should().BeEmpty();
    }

    // ── 411c-4, K-10 (uac-r2 on 411c-3): the source Action's confirmed right is read once per source Action per sweep run ──

    /// <summary>The K-1 check's reads of the source Action's row (the columns <c>ClaimsEngine</c> and K3 read), by id.</summary>
    private int SourceActionRightReads(Guid? source = null) => _world.Queries.Count(q =>
        q.ColumnSet.Columns.SequenceEqual(EngineEventColumns.EngineRightReadColumns)
        && q.Criteria.Conditions.Any(c => c.Values.Contains(source ?? MissWorld.SourceAction)));

    [Fact(DisplayName = "411c-4 K-10 (must fire, uac-r2 F3-1): the memo is per source Action: two sources in one run, each read once, each Task judged by its own")]
    public async Task TwoSourceActions_OneRun_EachJudgedByItsOwn()
    {
        // Source A: an engine Action on another right (its Tasks refuse). Source B: a person's Action whose run confirms the Tasks' right (record).
        var engineSource = Guid.Parse("41100000-0000-4000-8000-0000000a00a1");
        var personSource = Guid.Parse("41100000-0000-4000-8000-0000000a00b2");
        EngineSourceAction(OtherRight, id: engineSource);
        _world.Rows[personSource] = new Entity(EngineEventColumns.Table, personSource);
        var asked = new List<Guid>();
        _world.TrustedRight = (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult(id == personSource
                ? new ActionTrustedRight(MissWorld.Right, null, null, "SOME.TYPE", null, null)
                : ActionTrustedRight.None(ActionEvaluationCodes.RightNoRun));
        };
        // Interleaved in the sweep's id order: A, B, A, B.
        var a1 = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp", source: engineSource);
        var b1 = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp", source: personSource);
        var a2 = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "bar", source: engineSource);
        var b2 = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "bar", source: personSource);

        var run = await SweepAsync();

        run.Marked.Should().Be(4);
        run.Counts.Should().Contain(TaskMissedCodes.SourceRightMismatch, 2, "both Tasks of the engine source on another right refuse");
        _world.MissedActions.Select(a => a.GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().BeEquivalentTo([TaskMissedAction.KeyFor(b1.Id, Yesterday), TaskMissedAction.KeyFor(b2.Id, Yesterday)],
                "only the person's source's Tasks record; neither source's answer is taken for the other's Tasks");
        _world.MissedActions.Select(a => a.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id).Should().OnlyContain(id => id == personSource);
        SourceActionRightReads(engineSource).Should().Be(1);
        SourceActionRightReads(personSource).Should().Be(1);
        asked.Should().Equal([personSource], "the person's run search once; never for the engine source");
        new[] { a1, a2 }.Should().OnlyContain(t => _world.Status(t.Id) == EventStatusCode.Closed);
    }

    [Theory(DisplayName = "411c-4 K-10 (must fire): two misses under one person's source Action in one run ask its trusted right once (a right or none)")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoMisses_OneSourceAction_OneRun_OneLookup(bool confirmed)
    {
        var asked = new List<Guid>();
        _world.TrustedRight = (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult(confirmed
                ? new ActionTrustedRight(MissWorld.Right, null, null, "SOME.TYPE", null, null)
                : ActionTrustedRight.None(ActionEvaluationCodes.RightNoRun));
        };
        DeadlineTask("ssp");
        DeadlineTask("bar");

        var run = await SweepAsync();

        run.Marked.Should().Be(2);
        _world.MissedActions.Should().HaveCount(2, "both misses are recorded");
        asked.Should().Equal([MissWorld.SourceAction], "one trusted-right lookup per source Action per run");
        SourceActionRightReads().Should().Be(1);
    }

    [Fact(DisplayName = "411c-4 K-10 (must fire): two misses under one engine source Action in one run read it once; a mismatch is refused for both")]
    public async Task TwoMisses_OneEngineSourceAction_OneRead_BothRefused()
    {
        EngineSourceAction(OtherRight);
        DeadlineTask("ssp");
        DeadlineTask("bar");

        var run = await SweepAsync();

        run.Counts.Should().Contain(TaskMissedCodes.SourceRightMismatch, 2, "the kept answer still refuses each miss");
        run.Marked.Should().Be(2);
        _world.MissedActions.Should().BeEmpty();
        SourceActionRightReads().Should().Be(1);
    }

    [Fact(DisplayName = "411c-4 K-10 (must not fire): a fault is not kept: the next miss under the same source Action in the run asks again")]
    public async Task AFault_IsNotKept()
    {
        var calls = 0;
        _world.TrustedRight = (_, _) => ++calls == 1
            ? Task.FromException<ActionTrustedRight>(new TimeoutException("Simulated run read fault"))
            : Task.FromResult(new ActionTrustedRight(MissWorld.Right, null, null, "SOME.TYPE", null, null));
        var first = DeadlineTask("ssp");
        var second = DeadlineTask("bar");

        var run = await SweepAsync();

        calls.Should().Be(2);
        run.Counts.Should().Contain(MissSweepService.TaskMissedRetryCode, 1);
        _world.Status(first.Id).Should().Be(EventStatusCode.Open, "the faulted miss is retried by the next run");
        _world.Status(second.Id).Should().Be(EventStatusCode.Closed);
        _world.MissedActions.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c-4 K-10 (must not fire): a new run asks again (nothing is kept across runs: a right can change between them)")]
    public async Task ANewRun_AsksAgain()
    {
        var asked = 0;
        _world.TrustedRight = (_, _) =>
        {
            asked++;
            return Task.FromResult(new ActionTrustedRight(MissWorld.Right, null, null, "SOME.TYPE", null, null));
        };
        DeadlineTask("ssp");
        DeadlineTask("bar");
        (await SweepAsync()).Marked.Should().Be(2);
        asked.Should().Be(1);

        DeadlineTask("baz");
        var second = await _world.Sweep(JustAfterMidnightNewYork.AddMinutes(15)).RunAsync("corr-411c4", CancellationToken.None);

        second.Marked.Should().Be(1);
        asked.Should().Be(2);
    }

    [Fact(DisplayName = "411c-4 K-10 (must not fire): without a run's memo (null) every miss asks")]
    public async Task WithoutAMemo_EveryMissAsks()
    {
        var asked = 0;
        _world.TrustedRight = (_, _) =>
        {
            asked++;
            return Task.FromResult(new ActionTrustedRight(MissWorld.Right, null, null, "SOME.TYPE", null, null));
        };
        var actions = _world.Actions();
        var first = DeadlineTask("ssp");
        var second = DeadlineTask("bar");

        (await actions.RecordMissAsync(new MissedTask(first.Id, Yesterday, MissRunId.For(first.Id, Yesterday)), "c", null, CancellationToken.None)).State
            .Should().Be(CompletionRecordState.Enqueued);
        (await actions.RecordMissAsync(new MissedTask(second.Id, Yesterday, MissRunId.For(second.Id, Yesterday)), "c", null, CancellationToken.None)).State
            .Should().Be(CompletionRecordState.Enqueued);

        asked.Should().Be(2);
    }

    [Fact(DisplayName = "411c-2: every TaskMissed code is distinct and fits sprk_errorcode (50)")]
    public void TheCodes_FitTheErrorColumn()
    {
        TaskMissedCodes.All.Should().OnlyHaveUniqueItems();
        TaskMissedCodes.All.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.task_missed.", StringComparison.Ordinal));
        new[] { MissSweepService.TaskMissedRetryCode, MissSweepService.TaskMissedDroppedCode, MissSweepService.TaskMissedRefusedCode }
            .Should().OnlyContain(c => c.Length <= 50);
    }

    private Entity ActionOf(Entity task) =>
        _world.MissedActions.Single(a => a.GetAttributeValue<string>(EngineEventColumns.IntentKey) == TaskMissedAction.KeyFor(task.Id, Yesterday));

    private static Guid RightOf(Entity row) => row.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id;
}
