using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-23): the evaluation of a renewal period's completion Action whose source Action was deleted. It runs only
/// when the seal is the seal of the row's own values with the one id its provenance keeps, and Dataverse answers that this Action does not exist. Any other
/// such Action stays refused, and the right gets one review item. The real handler and run recorder over the rig's rows.
/// </summary>
public sealed class EvaluateActionJobHandlerSourceDeletedTests
{
    private const string FeePaid = "US.PAT.MAINT.FEE.PAID";
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = Guid.Parse("405a0000-0000-4000-8000-0000000000b2");
    private static readonly Guid Source = Guid.Parse("405a0000-0000-4000-8000-0000000000a1");
    private static readonly Guid AnotherAction = Guid.Parse("405a0000-0000-4000-8000-0000000000a2");
    private static readonly EvaluateActionPayload Payload = new(EvaluationRig.ActionId, Right);
    private static readonly Guid RunId = EvaluationRig.RunId(Payload);

    private static string Entry(Guid id) => $$"""{"source":"Engine","hash":"sha256:x","sourceAction":"{{id:D}}"}""";

    private static string Text(string entries) => "{\"v\":1,\"fields\":{" + entries + "}}";

    /// <summary>The Action as the engine made it, sealed with its source Action's id, after that Action was deleted: both links are empty, the text is kept.</summary>
    private static Entity CompletionAction(EvaluationRig rig)
    {
        var row = rig.Rows.AddAction(EvaluationRig.ActionId, FeePaid, new DateTime(2026, 12, 8));
        row[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        row[EngineEventColumns.RuleKey] = "US-PAT-MAINT-FEE";
        row[EngineEventColumns.RuleVersion] = "3";
        row[EngineEventColumns.ReleaseId] = "2027.Q1-full-draft";
        row[EngineEventColumns.ContentHash] = "sha256:" + new string('a', 64);
        row[EngineEventColumns.IntentKey] = CompletionActionKey.For(Right, FeePaid, 1);
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right);
        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Source);
        row[EngineEventColumns.FieldProvenance] = Text($"\"sprk_sourceaction\":{Entry(Source)}");
        row["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        row.Sealed();
        row[EngineEventColumns.SourceAction] = null;
        return row;
    }

    private static Task<JobOutcome> DeliverAsync(EvaluationRig rig, int deliveryCount = 1, ILogger<EvaluateActionJobHandler>? logger = null, EvaluateActionPayload? payload = null) =>
        rig.Handler(logger: logger).ProcessAsync(EvaluationRig.Job(payload ?? Payload, deliveryCount), CancellationToken.None);

    private static int ReadsOf(EvaluationRig rig, Guid id) =>
        rig.Rows.Mock.Invocations.Count(i => i.Method.Name == "RetrieveAsync" && (Guid)i.Arguments[1] == id);

    /// <summary>The right's one review item: on the Action's own run, which is Failed, with the reason, the Action's id and the mark on the right.</summary>
    private static void HasOneItem(EvaluationRig rig, string reason, string code)
    {
        var run = rig.Rows.Runs.Should().ContainSingle().Subject;
        run.Id.Should().Be(RunId);
        run.GetAttributeValue<string>(RunRecorder.ErrorCodeColumn).Should().Be(code);
        var state = rig.StoredState(RunId);
        (state.Status, state.RightId, state.Plan).Should().Be((RulesRunStatus.Failed, Right, null));
        state.Diagnostics.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new RunDiagnostic(RunDiagnostics.CompletionActionUnprovenKind, RunDiagnosticSeverity.Review, Code: reason, RowIds: [EvaluationRig.ActionId], RightUnproven: true));
        rig.Executor.Requests.Should().BeEmpty();
    }

    // ── Verified, source deleted ──

    [Fact(DisplayName = "405h must-fire: a completion Action whose source Action was deleted is evaluated for its own right; the Action is not changed, linked or sealed; one log entry with ids only")]
    public async Task ASourceDeletedAction_IsEvaluated_AndLeftAsItIs()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = CompletionAction(rig);
        var before = action.Attributes.ToDictionary(a => a.Key, a => a.Value);
        var log = new LogEntries();

        var outcome = await DeliverAsync(rig, logger: log);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        var state = rig.StoredState(RunId);
        state.RightId.Should().Be(Right);
        state.Plan.Should().NotBeNull();
        (state.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.CompletionActionUnprovenKind);
        ReadsOf(rig, Source).Should().Be(1, "whether it exists is asked once, by its id");
        rig.Rows.Rows[EvaluationRig.ActionId].Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(before);
        rig.Rows.Calls.Should().NotContain(["update sprk_event", "conditional sprk_event", "create sprk_event"]);

        var entry = log.Entries.Where(e => e.Id == RulesExecutionEvents.SourceActionDeleted).Should().ContainSingle().Subject;
        entry.Id.Id.Should().Be(50535);
        log.Entries.Should().NotContain(e => e.Id == RulesExecutionEvents.EngineSealRefused, "the Action is verified");
        entry.Text.Should().Contain(EvaluationRig.ActionId.ToString()).And.Contain(Right.ToString()).And.NotContain((string)action[EngineEventColumns.EngineSeal]);
    }

    [Fact(DisplayName = "405h must-fire: the right of a verified, source-deleted Action is still compared with the payload's: another one is refused right_mismatch, no run row")]
    public async Task ASourceDeletedAction_AboutAnotherRight_IsRefused()
    {
        var rig = await EvaluationRig.CreateAsync();
        CompletionAction(rig);

        var outcome = await DeliverAsync(rig, payload: Payload with { RightId = OtherRight });

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, EvaluateActionJobHandler.RightMismatchCode));
        rig.Rows.Runs.Should().BeEmpty();
    }

    [Fact(DisplayName = "405an must-fire: such an Action that was filed under its own right since is evaluated for that right as before, and left as it is")]
    public async Task ASourceDeletedAction_FiledUnderItsOwnRight_IsEvaluated()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = CompletionAction(rig);
        action[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, Right);
        var before = action.Attributes.ToDictionary(a => a.Key, a => a.Value);

        var outcome = await DeliverAsync(rig);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        var state = rig.StoredState(RunId);
        state.RightId.Should().Be(Right);
        state.Plan.Should().NotBeNull();
        rig.Rows.Rows[EvaluationRig.ActionId].Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(before);
    }

    // ── Refused, with one review item ──

    private static readonly Dictionary<string, (Action<EvaluationRig, Entity> Change, string Reason)> Refusals = new()
    {
        ["the source Action exists"] = ((rig, _) => rig.Rows.AddAction(Source, "US.PAT.GRANTED", null), SourceDeletedAction.SourceExists),
        ["the base date changed as well"] = ((_, row) => row[EngineEventColumns.BaseDate] = new DateTime(2026, 12, 9), SourceDeletedAction.NoMatch),
        ["the rule version changed as well"] = ((_, row) => row[EngineEventColumns.RuleVersion] = "4", SourceDeletedAction.NoMatch),
        ["the engine right changed as well"] = ((_, row) => row[EngineEventColumns.EngineRight] = new EntityReference("sprk_ipright", OtherRight), SourceDeletedAction.NoMatch),
        ["it was filed under another right"] = ((_, row) => row[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", OtherRight), SourceDeletedAction.NoMatch),
        ["the seal is gone as well"] = ((_, row) => row[EngineEventColumns.EngineSeal] = null, SourceDeletedAction.NoMatch),
        ["the entry names another Action"] = ((_, row) => row[EngineEventColumns.FieldProvenance] = Text($"\"sprk_sourceaction\":{Entry(AnotherAction)}"), SourceDeletedAction.NoMatch),
        ["there is no text"] = ((_, row) => row[EngineEventColumns.FieldProvenance] = null, SourceDeletedAction.NoId),
        ["there is no entry"] = ((_, row) => row[EngineEventColumns.FieldProvenance] = Text(string.Empty), SourceDeletedAction.NoId),
        ["the entry has no id"] = ((_, row) => row[EngineEventColumns.FieldProvenance] = Text("\"sprk_sourceaction\":{\"source\":\"Engine\",\"hash\":\"x\"}"), SourceDeletedAction.NoId),
        ["the entry has an empty id"] = ((_, row) => row[EngineEventColumns.FieldProvenance] = Text($"\"sprk_sourceaction\":{Entry(Guid.Empty)}"), SourceDeletedAction.NoId),
        ["the text cannot be read"] = ((_, row) => row[EngineEventColumns.FieldProvenance] = Text($"\"sprk_sourceaction\":{Entry(Source)}")[..^3], SourceDeletedAction.NoId),
        ["the entry is there twice"] = ((_, row) => row[EngineEventColumns.FieldProvenance] =
            Text($"\"sprk_sourceaction\":{Entry(AnotherAction)},\"sprk_sourceaction\":{Entry(Source)}"), SourceDeletedAction.NoId),
    };

    public static TheoryData<string> RefusedActions() => new(Refusals.Keys);

    [Theory(DisplayName = "405h must-fire: a completion Action whose source link is empty and that is not verified is refused; nothing is evaluated and the right gets one review item; a repeat adds none and does not close it")]
    [MemberData(nameof(RefusedActions))]
    public async Task ARefusedAction_LeavesOneReviewItem(string why)
    {
        var rig = await EvaluationRig.CreateAsync();
        var (change, reason) = Refusals[why];
        change(rig, CompletionAction(rig));

        var outcome = await DeliverAsync(rig);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, ExecutorCodes.SealRefused));
        HasOneItem(rig, reason, ExecutorCodes.SealRefused);
        ReadsOf(rig, Source).Should().Be(reason == SourceDeletedAction.SourceExists ? 1 : 0, "existence is asked last, and only about the id the seal agrees with");
        ReadsOf(rig, AnotherAction).Should().Be(0);

        var version = rig.Rows.Versions[RunId];
        foreach (var delivery in new[] { 2, JobContract.MaxDeliveryCount })
            (await DeliverAsync(rig, delivery)).Status.Should().Be(JobStatus.Poisoned);
        HasOneItem(rig, reason, ExecutorCodes.SealRefused);
        rig.Rows.Versions[RunId].Should().Be(version, "the item is there: nothing is written again");
    }

    [Fact(DisplayName = "405h: an Action refused for another reason later has one item still, with the reason it has now")]
    public async Task AnotherReasonLater_ReplacesTheItem()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = CompletionAction(rig);
        rig.Rows.AddAction(Source, "US.PAT.GRANTED", null);
        await DeliverAsync(rig);
        HasOneItem(rig, SourceDeletedAction.SourceExists, ExecutorCodes.SealRefused);

        action[EngineEventColumns.FieldProvenance] = null;
        await DeliverAsync(rig, 2);

        HasOneItem(rig, SourceDeletedAction.NoId, ExecutorCodes.SealRefused);
    }

    // ── Not readable ──

    private static readonly Dictionary<string, Func<Task<Entity>>> Unreadable = new()
    {
        ["access denied"] = () => Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220960, Message = "Principal user is missing prvReadsprk_Event privilege" })),
        ["a time-out"] = () => Task.FromException<Entity>(new TimeoutException("dataverse")),
        ["no row in the answer"] = () => Task.FromResult<Entity>(null!),
        ["another row in the answer"] = () => Task.FromResult(new Entity("sprk_event", AnotherAction)),
    };

    public static TheoryData<string> UnreadableSources() => new(Unreadable.Keys);

    [Theory(DisplayName = "405h must-fire: the inputs of a renewal plan are not read as \"different\" when the source Action cannot be read: that is a fault, and the run is tried again")]
    [MemberData(nameof(UnreadableSources))]
    public async Task TheInputsReader_ThrowsForASourceThatCannotBeRead(string why)
    {
        var rows = new RunRowsFake();
        var rig = await EvaluationRig.CreateAsync();
        rows.Rows[EvaluationRig.ActionId] = CompletionAction(rig);
        rows.Versions[EvaluationRig.ActionId] = 1;
        var log = new Admin.CapturingLogger<RenewalInputsReader>();
        var reader = new RenewalInputsReader(rows.Service, new ServiceCollection().BuildServiceProvider(), TimeProvider.System, RenewalGuards.Switch(true), log);
        var request = new PlanExecutionRequest(RunId, EvaluationRig.ActionId, Right, null, null!, "settings-1", "corr-1", null!, Caller: FactCaller.ForBackgroundRun());
        Func<Task<Entity>> answer = () => Task.FromResult(new Entity("sprk_event", Source));
        rows.Mock.Setup(e => e.RetrieveAsync("sprk_event", Source, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).Returns(() => answer());

        (await reader.ReadAsync(request, CancellationToken.None)).Should().BeNull("a source Action that exists is an answer: the Action's right cannot be trusted");

        answer = Unreadable[why];
        await FluentActions.Awaiting(() => reader.ReadAsync(request, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Whether the Action's source Action exists cannot be read.");
        log.Entries.Should().ContainSingle(e => e.Event == RulesExecutionEvents.EngineSealRefused, "the first answer refuses the Action; a fault refuses nothing")
            .Which.Message.Should().Contain(EvaluationRig.ActionId.ToString()).And.Contain(EngineRowSeal.SealMismatch);
    }

    [Theory(DisplayName = "405h must-fire: a source Action that cannot be read is never taken for deleted: retried with nothing written; the last delivery leaves the review item; once it is read as deleted the Action is evaluated and the item is gone")]
    [MemberData(nameof(UnreadableSources))]
    public async Task ASourceThatCannotBeRead_IsRetried_ThenShown(string why)
    {
        var rig = await EvaluationRig.CreateAsync();
        CompletionAction(rig);
        var readable = false;
        rig.Rows.Mock.Setup(e => e.RetrieveAsync("sprk_event", Source, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => readable
                ? Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" }))
                : Unreadable[why]());

        var first = await DeliverAsync(rig);

        (first.Status, first.ErrorMessage).Should().Be((JobStatus.Failed, EvaluateActionJobHandler.SourceActionUnreadableCode));
        rig.Rows.Runs.Should().BeEmpty("the next delivery asks again");

        var last = await DeliverAsync(rig, JobContract.MaxDeliveryCount);
        (last.Status, last.ErrorMessage).Should().Be((JobStatus.Failed, EvaluateActionJobHandler.SourceActionUnreadableCode));
        HasOneItem(rig, SourceDeletedAction.Unreadable, EvaluateActionJobHandler.SourceActionUnreadableCode);

        readable = true;
        (await DeliverAsync(rig)).Status.Should().Be(JobStatus.Completed);
        var state = rig.StoredState(RunId);
        state.Plan.Should().NotBeNull();
        (state.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.CompletionActionUnprovenKind);
    }

    [Fact(DisplayName = "405h: a delivery that has the Action verified and then fails for another reason leaves its own code on the run, not the item of the earlier one")]
    public async Task AVerifiedDeliveryThatFails_RemovesTheItem()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = CompletionAction(rig);
        var text = action[EngineEventColumns.FieldProvenance];
        action[EngineEventColumns.FieldProvenance] = null;
        await DeliverAsync(rig);
        HasOneItem(rig, SourceDeletedAction.NoId, ExecutorCodes.SealRefused);

        action[EngineEventColumns.FieldProvenance] = text;
        rig.Facts = new StubFactResolver(_ => throw new TimeoutException("facts"));
        (await DeliverAsync(rig, JobContract.MaxDeliveryCount)).Status.Should().NotBe(JobStatus.Completed);

        var state = rig.StoredState(RunId);
        state.ErrorCode.Should().NotBeNull().And.NotBe(ExecutorCodes.SealRefused);
        (state.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.CompletionActionUnprovenKind);
    }

    [Fact(DisplayName = "405h must-fire: a refusal whose item cannot be written is not final: the delivery is retried, and the next one leaves the item")]
    public async Task AnItemThatCannotBeWritten_IsRetried()
    {
        var rig = await EvaluationRig.CreateAsync();
        CompletionAction(rig)[EngineEventColumns.FieldProvenance] = null;
        rig.OwnerAnswer = null!;

        var first = await DeliverAsync(rig);
        (first.Status, first.ErrorMessage).Should().Be((JobStatus.Failed, ExecutorCodes.SealRefused));

        rig.OwnerAnswer = Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(EvaluationRig.TeamId);
        (await DeliverAsync(rig, 2)).Status.Should().Be(JobStatus.Poisoned);
        HasOneItem(rig, SourceDeletedAction.NoId, ExecutorCodes.SealRefused);
    }

    [Fact(DisplayName = "405h must-not-fire: a run that is already complete is left as it is when its Action is refused later")]
    public async Task ACompleteRun_IsLeftAsItIs()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = CompletionAction(rig);
        (await DeliverAsync(rig)).Status.Should().Be(JobStatus.Completed);
        var version = rig.Rows.Versions[RunId];

        action[EngineEventColumns.FieldProvenance] = null;
        (await DeliverAsync(rig, 2)).Status.Should().Be(JobStatus.Completed);

        rig.Rows.Versions[RunId].Should().Be(version);
    }

    // ── Which Actions the question is about, and who gets the answer ──

    private static readonly Dictionary<string, (Action<Entity> Change, string Code)> NotAsked = new()
    {
        ["its source link is set"] = (row =>
        {
            row[EngineEventColumns.SourceAction] = new EntityReference("sprk_event", Source);
            row[EngineEventColumns.RuleVersion] = "4";
        }, ExecutorCodes.SealRefused),
        ["it is no period's Action and has no entry"] = (row =>
        {
            row[EngineEventColumns.IntentKey] = "sha256:another";
            row[EngineEventColumns.FieldProvenance] = null;
        }, ExecutorCodes.SealRefused),
        ["a person made it"] = (row => row["createdby"] = new EntityReference("systemuser", RunRowsFake.Person), EvaluateActionJobHandler.EngineActionUntrustedCode),
    };

    public static TheoryData<string> OtherRefusedActions() => new(NotAsked.Keys);

    [Theory(DisplayName = "405h must-not-fire: any other Action that is not verified is refused as before: the source Action is not asked for, and there is no run row")]
    [MemberData(nameof(OtherRefusedActions))]
    public async Task AnyOtherAction_IsRefusedAsBefore(string why)
    {
        var rig = await EvaluationRig.CreateAsync();
        var (change, code) = NotAsked[why];
        change(CompletionAction(rig));

        var outcome = await DeliverAsync(rig);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, code));
        rig.Rows.Runs.Should().BeEmpty();
        ReadsOf(rig, Source).Should().Be(0);
    }

    /// <summary>A completion Action of no renewal period, as the engine made it, whose source link is empty.</summary>
    private static Entity ActionOfNoPeriod(EvaluationRig rig)
    {
        var row = CompletionAction(rig);
        row[EngineEventColumns.SourceAction] = new EntityReference("sprk_event", Source);
        row[EngineEventColumns.IntentKey] = "sha256:another";
        row.Sealed();
        row[EngineEventColumns.SourceAction] = null;
        return row;
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-24) must-fire: a completion Action of no renewal period whose source link is empty plans nothing and has one lasting review item with a code of its own, whether or not its source Action exists, which is not read; a redelivery adds none")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActionOfNoPeriod_PlansNothing_AndHasOneItemOfItsOwn(bool sourceExists)
    {
        var rig = await EvaluationRig.CreateAsync();
        ActionOfNoPeriod(rig);
        if (sourceExists)
            rig.Rows.AddAction(Source, "US.PAT.GRANTED", null);

        var outcome = await DeliverAsync(rig);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, ExecutorCodes.SealRefused));
        HasOneItem(rig, "source_link_empty", ExecutorCodes.SealRefused);
        var version = rig.Rows.Versions[RunId];

        foreach (var delivery in new[] { 1, 2, JobContract.MaxDeliveryCount })
            (await DeliverAsync(rig, delivery)).Status.Should().Be(JobStatus.Poisoned);
        HasOneItem(rig, "source_link_empty", ExecutorCodes.SealRefused);
        rig.Rows.Versions[RunId].Should().Be(version, "the item is there: nothing is written again");
        ReadsOf(rig, Source).Should().Be(0);
    }

    [Fact(DisplayName = "405af: an Action that records that a Task's date has passed and whose source link is empty stays refused by its evaluation, plans nothing, and has that same item; without the id it is refused as before, with no run row")]
    public async Task AnActionOfAPassedDate_PlansNothing_AndHasThatItem()
    {
        var rig = await EvaluationRig.CreateAsync();
        SourceDeletedTestData.MakeDatePassed(CompletionAction(rig))[EngineEventColumns.FieldProvenance] = SourceDeletedTestData.Provenance(SourceDeletedTestData.Source);

        (await DeliverAsync(rig)).ErrorMessage.Should().Be(ExecutorCodes.SealRefused);

        HasOneItem(rig, "source_link_empty", ExecutorCodes.SealRefused);
        ReadsOf(rig, SourceDeletedTestData.Source).Should().Be(0);

        var without = await EvaluationRig.CreateAsync();
        SourceDeletedTestData.MakeDatePassed(CompletionAction(without))[EngineEventColumns.FieldProvenance] = null;
        (await DeliverAsync(without)).ErrorMessage.Should().Be(ExecutorCodes.SealRefused);
        without.Rows.Runs.Should().BeEmpty();
    }

    [Fact(DisplayName = "405h (uac-r2 2026-12-24) must-fire: that item is there once also after a delivery that could not write it was retried")]
    public async Task TheItemOfAnActionOfNoPeriod_IsThereOnceAfterARetry()
    {
        var rig = await EvaluationRig.CreateAsync();
        ActionOfNoPeriod(rig);
        rig.OwnerAnswer = null!;
        (await DeliverAsync(rig)).Status.Should().Be(JobStatus.Failed, "the delivery is retried");

        rig.OwnerAnswer = Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(EvaluationRig.TeamId);
        foreach (var delivery in new[] { 2, 3 })
            (await DeliverAsync(rig, delivery)).Status.Should().Be(JobStatus.Poisoned);

        HasOneItem(rig, "source_link_empty", ExecutorCodes.SealRefused);
    }

    [Fact(DisplayName = "405h (uac-r2 2026-12-24): the item of an Action of no renewal period is gone once its link is back and it is evaluated")]
    public async Task TheItemOfAnActionOfNoPeriod_IsSettledByItsLink()
    {
        var rig = await EvaluationRig.CreateAsync();
        var row = ActionOfNoPeriod(rig);
        await DeliverAsync(rig);

        row[EngineEventColumns.SourceAction] = new EntityReference("sprk_event", Source);
        await DeliverAsync(rig, 2);

        (rig.StoredState(RunId).Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.CompletionActionUnprovenKind);
    }

    [Fact(DisplayName = "405h (uac-r2 2026-12-24): the words of that item say what is known from the row alone, what happened and what to do, and name no code")]
    public void TheWordsOfTheItem()
    {
        SourceDeletedAction.SourceLinkEmpty.Should().Be("source_link_empty");
        SourceDeletedAction.SourceLinkEmptyDetail.Should().Be(
            "The earlier Action this one came from was deleted, or its link was removed, so nothing was planned from this one. " +
            "Check the matter or right this one is about, and create the Tasks that are still needed by hand.");
    }

    [Fact(DisplayName = "405h must-not-fire: every other reader refuses the very Action the evaluation takes: the check, the Action's right, a reader with a right of its own, undo; the right check of a close compares its right only")]
    public async Task EveryOtherReader_RefusesIt()
    {
        var rig = await EvaluationRig.CreateAsync();
        var row = CompletionAction(rig);
        var app = RunRowsFake.AppIdentity;
        (await SourceDeletedAction.AskOfPeriodActionAsync(rig.Rows.Service, row, CancellationToken.None)).Action.Should().NotBeNull("the test's premise");

        EngineRowSeal.Verify(row, app).Should().Be(new EngineSealVerdict(null, EngineRowSeal.SealMismatch));
        (await EvaluateActionJobHandler.ActionRightOfAsync(rig.Rows.Service, row, CancellationToken.None)).Should().Be(new EvaluateActionJobHandler.ActionRight(null, ExecutorCodes.SealRefused, EngineRowSeal.SealMismatch));
        (await EvaluateActionJobHandler.EngineActionRefusalAsync(rig.Rows.Service, row, NullLogger.Instance, "test", CancellationToken.None)).Should().Be(ExecutorCodes.SealRefused);
        EngineEventColumns.ReadEngineRight(row, app).RightId.Should().BeNull();
        UndoService.IsUntouched(row, app).Should().BeFalse();

        // A Task the next period's plan made: its source Action is this one.
        var task = new Entity("sprk_event", Guid.NewGuid());
        foreach (var column in EngineEventColumns.RequiredStamps.Append(EngineEventColumns.Source).Append(EngineEventColumns.EngineRight).Append("createdby"))
            task[column] = row[column];
        task[EngineEventColumns.SourceAction] = new EntityReference("sprk_event", row.Id);
        task.Sealed();
        rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection([row]));
        (await ClosureRight.Over(rig.Rows.Service, NullLogger.Instance)(task, row.Id, Right, app, CancellationToken.None)).Should().Be(ClosureRightCheck.Matches);
    }

    [Fact(DisplayName = "405h: the reasons and the code fit their columns, and the job's read of the Action selects its provenance")]
    public async Task CodesFit_AndTheReadSelectsTheProvenance()
    {
        SourceDeletedAction.Reasons.Should().OnlyHaveUniqueItems();
        EvaluateActionJobHandler.SourceActionUnreadableCode.Length.Should().BeLessThanOrEqualTo(50);

        var rig = await EvaluationRig.CreateAsync();
        CompletionAction(rig);
        await DeliverAsync(rig);
        rig.Rows.Mock.Invocations.Where(i => i.Method.Name == "RetrieveAsync" && (Guid)i.Arguments[1] == EvaluationRig.ActionId)
            .Should().OnlyContain(i => ((string[])i.Arguments[2]).Contains(EngineEventColumns.FieldProvenance));
    }

    private sealed class LogEntries : ILogger<EvaluateActionJobHandler>
    {
        public List<(EventId Id, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((eventId, formatter(state, exception)));
    }
}
