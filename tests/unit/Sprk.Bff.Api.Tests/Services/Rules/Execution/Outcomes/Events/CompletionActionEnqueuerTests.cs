using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Collections.Concurrent;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 403: a recorded Task outcome records its completion Action once, under the key (right, completion Action type
/// code, period), and enqueues <c>rules.evaluate</c> for it; a later record of the same key (the IP module's <c>IpRenewalCompletion</c> raise)
/// records nothing new.
/// </summary>
public sealed class CompletionActionEnqueuerTests
{
    private static readonly Guid Right = Guid.Parse("40300000-0000-4000-8000-0000000000f1");
    private static readonly Guid RenewalTask = Guid.Parse("40300000-0000-4000-8000-000000000101");
    private static readonly Guid SourceAction = Guid.Parse("40300000-0000-4000-8000-000000000100");

    private readonly ClaimStore _claims = new();
    private readonly Mock<IGenericEntityService> _dataverse = new();
    private readonly List<JobContract> _submitted = [];
    private readonly Mock<JobSubmissionService> _jobs;

    public CompletionActionEnqueuerTests()
    {
        var options = new Mock<IOptions<ServiceBusOptions>>();
        options.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        _jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        _jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => _submitted.Add(job))
            .Returns(Task.CompletedTask);
        _dataverse.WithNoMarks();
        TheStoredTask(RenewalTask);
    }

    [Fact]
    public async Task CompletingARenewal_EnqueuesItsCompletionEvaluationExactlyOnce_AndALaterRaiseOfTheKeyRecordsNothingNew()
    {
        var first = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        first.State.Should().Be(CompletionRecordState.Enqueued);
        _claims.Rows.Should().ContainSingle();
        var (key, row) = _claims.Rows.Single();
        key.Should().Be(CompletionActionKey.For(Right, EventOutcomeTestData.RenewalFiled, 2), "the claim is keyed (right, completion Action type code, period)");
        row.Create.Columns[CreateTaskHandler.TypeCodeColumn].Should().Be(EventOutcomeTestData.RenewalFiled);
        row.Create.Columns[EngineEventColumns.BaseDate].Should().Be("2027-01-15");
        row.Create.SourceActionId.Should().Be(SourceAction, "filed under the completed Task's source Action (C4)");
        row.Create.Stamp.RuleKey.Should().Be(EventOutcomeTestData.RuleKey);
        var job = _submitted.Should().ContainSingle().Subject;
        job.JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        var payload = job.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        payload.ActionEventId.Should().Be(first.ActionEventId!.Value);
        payload.RightId.Should().Be(Right);

        // The IP raise of period 2 computes the same key under its own recorder: the claim is held, nothing new is recorded or enqueued.
        var held = await _claims.CreateAsync(new EngineRunRoute(EngineRunKind.Evaluation, CompletionActionKey.RunIdFor(key, "ip-raise")), row.Create, null, CancellationToken.None);
        held.Outcome.Should().Be(EngineEventCreateOutcome.ClaimHeld);
        _submitted.Should().ContainSingle("nothing new is enqueued");
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-24): every completion Action keeps its source Action's id, from the value of the link: from a Task close, of a renewal period or not, and from a period's own record")]
    [InlineData("a Task close of a period")]
    [InlineData("a period's own record")]
    [InlineData("a Task close of no period")]
    public async Task EveryCompletionAction_KeepsItsSourceActionsId(string how)
    {
        var result = how == "a period's own record"
            ? await Enqueuer().RecordPeriodAsync(new RenewalPeriodCompletion(SourceAction, Right, 2, EventOutcomeTestData.RenewalFiled, new LocalDate(2027, 1, 15),
                new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1", EventOutcomeTestData.ContentHash), "ip-raise"), "corr-405h", CancellationToken.None)
            : await Enqueuer().RecordAsync(Completed(RenewalTask, period: how == "a Task close of a period" ? 2 : null), EventOutcomeTestData.Catalog(), "corr-405h", CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.Enqueued);
        var (_, run, create) = _claims.Rows.Values.Should().ContainSingle().Subject;
        create.KeepsSourceActionId.Should().BeTrue();
        var body = EngineEventCreator.BodyOf(new EngineRunRoute(EngineRunKind.Evaluation, run), create);
        FieldProvenance.SourceActionIdOf(body.GetValueOrDefault(EngineEventColumns.FieldProvenance) as string).Should().Be(SourceAction);
        body["sprk_SourceAction@odata.bind"].Should().Be($"/sprk_events({SourceAction:D})");
    }

    [Fact]
    public async Task AnotherRecorderOfTheSameKey_RecordsNothingNew_AndEnqueuesNothing()
    {
        var other = Guid.Parse("40300000-0000-4000-8000-000000000102");
        TheStoredTask(other);
        await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        var second = await Enqueuer().RecordAsync(Completed(other, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        second.State.Should().Be(CompletionRecordState.AlreadyRecorded);
        _claims.Creates.Should().Be(1);
        _submitted.Should().ContainSingle();
    }

    [Fact]
    public async Task ARepeatedDeliveryOfTheSameClose_ResumesItsClaim_AndEvaluatesOneRun()
    {
        var first = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);
        var again = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        again.State.Should().Be(CompletionRecordState.Enqueued, "a delivery that died before its enqueue must not lose the evaluation");
        again.ActionEventId.Should().Be(first.ActionEventId);
        _claims.Creates.Should().Be(1, "one completion Action");
        _submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("both messages name one run: the job evaluates it once");
    }

    [Fact(DisplayName = "405b must-fire (uac-r2): a completion claim whose holder is gone when it is read is a claim fault, never already recorded; the same close again records the Action once")]
    public async Task AHolderThatIsGone_IsAClaimFault_AndTheRepeatRecords()
    {
        await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-405b", CancellationToken.None);
        _submitted.Clear();
        var reads = 0;
        _claims.BeforeFind = () =>
        {
            if (++reads == 2)
                _claims.Rows.Clear(); // deleted between the answer that the claim is held and the holder's read
        };

        var held = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-405b", CancellationToken.None);

        (held.State, held.Code, held.ActionEventId).Should().Be((CompletionRecordState.Unavailable, ExecutorCodes.ClaimFault, (Guid?)null));
        _submitted.Should().BeEmpty();

        _claims.BeforeFind = null;
        var again = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-405b", CancellationToken.None);
        again.State.Should().Be(CompletionRecordState.Enqueued);
        _claims.Rows.Should().ContainSingle();
        _submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b must-not-fire: a completion claim whose holder is another recorder's Action, there when it is read, is already recorded, with that Action's id")]
    public async Task AHolderThatIsThere_IsAlreadyRecorded()
    {
        var other = Guid.Parse("40300000-0000-4000-8000-000000000102");
        TheStoredTask(other);
        var first = await Enqueuer().RecordAsync(Completed(other, period: 2), EventOutcomeTestData.Catalog(), "corr-405b", CancellationToken.None);

        var held = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-405b", CancellationToken.None);

        (held.State, held.Code, held.ActionEventId).Should().Be((CompletionRecordState.AlreadyRecorded, (string?)null, first.ActionEventId));
        _submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405b must-fire (uac-r2, 2026-12-23): a completion Action whose create was refused (a record number collision, an owner that is not resolved) is Unavailable with the create's code, from a Task close and from a period alike; the caller's retry records it once")]
    [InlineData("record_number_unavailable", true)]
    [InlineData("record_number_unavailable", false)]
    [InlineData("owner_unresolved", true)]
    [InlineData("owner_unresolved", false)]
    public async Task ARefusedCreate_IsUnavailable_AndTheRetryRecords(string code, bool taskClose)
    {
        Task<CompletionRecordResult> RecordAsync() => taskClose
            ? Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-405b", CancellationToken.None)
            : Enqueuer().RecordPeriodAsync(new RenewalPeriodCompletion(Guid.NewGuid(), Right, 2, EventOutcomeTestData.RenewalFiled, new LocalDate(2027, 1, 15),
                new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash), "recorder"), "corr-405b", CancellationToken.None);
        _claims.RefuseCreatesWith = code;

        var refused = await RecordAsync();
        (refused.State, refused.Code, refused.ActionEventId).Should().Be((CompletionRecordState.Unavailable, code, (Guid?)null));
        _submitted.Should().BeEmpty();

        _claims.RefuseCreatesWith = null;
        (await RecordAsync()).State.Should().Be(CompletionRecordState.Enqueued);
        _claims.Rows.Should().ContainSingle();
        _submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405ad: another recorder's completion Action of the period is evaluated by a record that settles a mistake, and by no other; one that is not verified is refused in both cases")]
    [InlineData(true, "as recorded", nameof(CompletionRecordState.AlreadyRecorded), 1)]
    [InlineData(true, "changed since", nameof(CompletionRecordState.AlreadyRecorded), 1)]
    [InlineData(true, "not verified", nameof(CompletionRecordState.Refused), 0)]
    [InlineData(false, "as recorded", nameof(CompletionRecordState.AlreadyRecorded), 0)]
    [InlineData(false, "changed since", nameof(CompletionRecordState.AlreadyRecorded), 0)]
    [InlineData(false, "not verified", nameof(CompletionRecordState.Refused), 0)]
    public async Task AnotherRecordersAction_IsEvaluatedByTheOutcomeThatSettlesAMistake(bool settles, string holder, string state, int submitted)
    {
        RenewalPeriodCompletion By(string recorder) => new(Guid.NewGuid(), Right, 2, EventOutcomeTestData.RenewalFiled, new LocalDate(2027, 1, 15),
            new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1", EventOutcomeTestData.ContentHash), recorder);
        var first = await Enqueuer().RecordPeriodAsync(By("the close"), "corr-405ad", CancellationToken.None);
        var run = _submitted.Should().ContainSingle().Subject.IdempotencyKey;
        _submitted.Clear();
        if (holder == "changed since")
            _claims.Changed.Add(_claims.Rows.Single().Key);
        if (holder == "not verified")
            _claims.Unverified.Add(_claims.Rows.Single().Key);

        var result = await Enqueuer().RecordPeriodAsync(By("the true outcome") with { SettlesMistake = settles }, "corr-405ad", CancellationToken.None);

        (result.State.ToString(), result.ActionEventId).Should().Be((state, state == nameof(CompletionRecordState.Refused) ? null : first.ActionEventId));
        _submitted.Select(j => j.IdempotencyKey).Should().Equal(Enumerable.Repeat(run, submitted));
        _claims.Creates.Should().Be(1);
    }

    [Fact(DisplayName = "405a must-fire (uac-r2): a completion claim held by a row a person created is refused claim_holder_unverified; its id is never reused and nothing is enqueued")]
    public async Task AnUnverifiedCompletionHolder_IsRefused_AndItsIdIsNeverReused()
    {
        var first = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);
        _claims.Unverified.Add(_claims.Rows.Single().Key);

        var again = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        again.State.Should().Be(CompletionRecordState.Refused);
        again.Code.Should().Be(ExecutorCodes.ClaimHolderUnverified);
        again.ActionEventId.Should().BeNull("the holder's id is never reused or reported as the Action");
        _submitted.Should().ContainSingle("only the first, genuine delivery enqueued an evaluation").Which.Payload!
            .Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!.ActionEventId.Should().Be(first.ActionEventId!.Value);
    }

    [Fact(DisplayName = "405a ruling on modifiedby (must not fire): this run's completion Action, changed by a person since, is AlreadyRecorded: not refused, never resumed or enqueued again")]
    public async Task APersonChangedCompletionAction_IsAlreadyRecorded_NotResumed()
    {
        var first = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);
        _claims.Changed.Add(_claims.Rows.Single().Key);

        var again = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        again.State.Should().Be(CompletionRecordState.AlreadyRecorded);
        again.ActionEventId.Should().Be(first.ActionEventId);
        _submitted.Should().ContainSingle("a changed Action is never resumed");
    }

    [Theory]
    [InlineData(CompletionCause.ClosureGroup, ContentCompletionOutcome.Completed)]
    [InlineData(CompletionCause.Action, ContentCompletionOutcome.Completed)]
    [InlineData(CompletionCause.Person, ContentCompletionOutcome.NotApplicable)]
    public async Task AnOutcomeThatRecordsNoCompletionAction_WritesAndEnqueuesNothing(CompletionCause cause, ContentCompletionOutcome outcome)
    {
        var result = await Enqueuer().RecordAsync(
            new RecordedTaskOutcome(Right, RenewalTask, outcome, new LocalDate(2027, 1, 15), cause, 2) { ExpectedSourceAction = null }, EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.NothingToRecord);
        _claims.Rows.Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Fact]
    public async Task ATaskThatIsNotAnEngineTask_IsRefused()
    {
        var person = Guid.Parse("40300000-0000-4000-8000-000000000103");
        _rows[person] = new Entity(EngineEventColumns.Table, person) { [CreateTaskHandler.TypeCodeColumn] = EventOutcomeTestData.RenewalTaskType };

        var result = await Enqueuer().RecordAsync(Completed(person, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NotEngineTask));
        _claims.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEngineTaskWhoseTypeCodeWasCleared_IsRefused_NeverAnException()
    {
        _rows[RenewalTask] = EventOutcomeTestData.EngineRow(RenewalTask,
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, SourceAction)),
            (EngineTaskOrigin.CreatedByColumn, new EntityReference("systemuser", App)));

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NoTaskType));
        _claims.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a pass 2 K2: a Task filed under an Action only by its regarding lookup (no sprk_sourceaction) is refused NoSourceAction; nothing claimed")]
    public async Task ATaskWithOnlyARegardingAction_IsRefused_NoFallback()
    {
        TheStoredTask(RenewalTask);
        _rows[RenewalTask] = EventOutcomeTestData.EngineRow(RenewalTask,
            (CreateTaskHandler.TypeCodeColumn, EventOutcomeTestData.RenewalTaskType),
            (EngineEventCreator.RegardingEventColumn, new EntityReference(EngineEventColumns.Table, SourceAction)),
            (EngineTaskOrigin.CreatedByColumn, new EntityReference("systemuser", App)));

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NoSourceAction));
        _claims.Rows.Should().BeEmpty();
    }

    // ── uac-r2 409a K3: the stamps are writer-only on BFF paths only; the link to the Action is re-derived from what a person cannot set ──

    [Fact(DisplayName = "409a K3: a Task whose sprk_sourceaction was natively re-pointed at another engine Action is refused stamp_mismatch; nothing is filed under either Action")]
    public async Task ATaskRepointedAtAnotherEngineAction_IsRefused()
    {
        var other = Guid.Parse("40300000-0000-4000-8000-000000000199");
        _rows[other] = ActionRow(other, App);
        _rows[RenewalTask][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, other);
        _rows[RenewalTask].Sealed();

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch));
        _claims.Rows.Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "409c review F1: an expected source Action that is not the Task's own is refused stamp_mismatch (nothing claimed); the Task's own records")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpectedSourceAction_MustBeTheTasksOwn(bool matches)
    {
        var expected = matches ? SourceAction : Guid.Parse("40300000-0000-4000-8000-0000000009a2");

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2) with { ExpectedSourceAction = expected }, EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        if (matches)
        {
            result.State.Should().Be(CompletionRecordState.Enqueued);
            _claims.Rows.Should().ContainSingle();
        }
        else
        {
            result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch));
            _claims.Rows.Should().BeEmpty();
            _submitted.Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "409a K3: a Task whose source Action does not exist is refused stamp_mismatch; nothing claimed")]
    public async Task ATaskWhoseSourceActionIsGone_IsRefused()
    {
        _rows.TryRemove(SourceAction, out _);

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch));
        _claims.Rows.Should().BeEmpty();
    }

    [Theory(DisplayName = "409a K3 must-NOT-fire (coordinator correction): a Task under a person-recorded source Action records its completion Action")]
    [InlineData("person")]
    [InlineData("on-behalf")]
    [InlineData("not-engine")]
    public async Task ATaskUnderAPersonRecordedAction_IsRecorded(string how)
    {
        switch (how)
        {
            case "person":
                _rows[SourceAction] = ActionRow(SourceAction, Person);
                break;
            case "on-behalf":
                _rows[SourceAction]["createdonbehalfby"] = new EntityReference("systemuser", Person);
                break;
            default:
                _rows[SourceAction] = new Entity(EngineEventColumns.Table, SourceAction) { [EngineTaskOrigin.CreatedByColumn] = new EntityReference("systemuser", Person) };
                break;
        }

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.Enqueued);
        _claims.Rows.Should().ContainSingle().Which.Value.Create.SourceActionId.Should().Be(SourceAction);
    }

    [Theory(DisplayName = "409a K3: a stamped Task the application did not create, or whose intent key is not its own member's, is refused stamp_mismatch")]
    [InlineData("person-created")]
    [InlineData("member-changed")]
    [InlineData("no-intent-key")]
    public async Task ATaskTheEngineDidNotCreateAsStamped_IsRefused(string how)
    {
        switch (how)
        {
            case "person-created":
                _rows[RenewalTask][EngineTaskOrigin.CreatedByColumn] = new EntityReference("systemuser", Person);
                break;
            case "member-changed":
                _rows[RenewalTask][EngineEventColumns.MemberKey] = "member-other";
                break;
            default:
                _rows[RenewalTask].Attributes.Remove(EngineEventColumns.IntentKey);
                break;
        }

        _rows[RenewalTask].Sealed();

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch));
        _claims.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a K3: a Task the BFF created app-only FOR a person (createdby the app, sprk_createdbyperson set) is refused stamp_mismatch; nothing claimed")]
    public async Task ATaskTheAppCreatedForAPerson_IsRefused()
    {
        _rows[RenewalTask][Spaarke.Dataverse.RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Person);

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch));
        _claims.Rows.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h must-fire: a completed Task whose stamps do not match its seal, or that has none, records nothing: refused, nothing claimed or enqueued")]
    [InlineData("right")]
    [InlineData("source Action")]
    [InlineData("member key")]
    [InlineData("intent key")]
    [InlineData("rule version")]
    [InlineData("block id")]
    [InlineData("type code")]
    [InlineData("seal")]
    public async Task ATaskThatIsNotVerified_RecordsNothing(string which)
    {
        var row = _rows[RenewalTask];
        switch (which)
        {
            case "right": row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid()); break;
            case "source Action": row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, RenewalTask); break;
            case "member key": row[EngineEventColumns.MemberKey] = "another"; break;
            case "intent key": row[EngineEventColumns.IntentKey] = "sha256:" + new string('0', 64); break;
            case "rule version": row[EngineEventColumns.RuleVersion] = "9"; break;
            case "block id": row[EngineEventColumns.BlockId] = "another"; break;
            case "type code": row[CreateTaskHandler.TypeCodeColumn] = "US.TM.ANOTHER"; break;
            default: row.Attributes.Remove(EngineEventColumns.EngineSeal); break;
        }

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-405h", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, ExecutorCodes.SealRefused));
        _claims.Rows.Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a K3: the intent key of an earlier rule version (the key is the creating version's) still matches; a later one does not")]
    public void TheIntentKey_MatchesTheStampedVersionOrAnEarlierOne()
    {
        var v2 = Spaarke.Rules.Plans.IntentId.Compute(SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, 2, Spaarke.Rules.Plans.IntentKind.CreateTask, "m");
        var v4 = Spaarke.Rules.Plans.IntentId.Compute(SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, 4, Spaarke.Rules.Plans.IntentKind.CreateTask, "m");

        EngineTaskOrigin.IsCreateTaskIntentOf(v2, SourceAction, EventOutcomeTestData.RuleKey, 3, "m").Should().BeTrue();
        EngineTaskOrigin.IsCreateTaskIntentOf(v4, SourceAction, EventOutcomeTestData.RuleKey, 3, "m").Should().BeFalse();
        EngineTaskOrigin.IsCreateTaskIntentOf(v2, Guid.NewGuid(), EventOutcomeTestData.RuleKey, 3, "m").Should().BeFalse("another Action");
        EngineTaskOrigin.IsCreateTaskIntentOf(v2, SourceAction, EventOutcomeTestData.RuleKey, EngineTaskOrigin.MaxRuleVersion + 1, "m").Should().BeFalse();
    }

    // ── Task 411c R3, uac-r2 ruling C (condition 6): the completion Action is about the completed Task's own engine right ──

    [Fact(DisplayName = "411c condition 6 must-fire: a caller's right that is not the completed Task's engine right is refused right_mismatch; nothing claimed or enqueued")]
    public async Task ACallersRight_ThatIsNotTheTasksEngineRight_IsRefused()
    {
        _rows[RenewalTask][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.Parse("40300000-0000-4000-8000-0000000000f2"));
        _rows[RenewalTask].Sealed();

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.RightMismatch));
        _claims.Rows.Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c condition 6 must-fire: a completed Task with no engine right is refused engine_right_untrusted; nothing claimed or enqueued (no other lookup)")]
    public async Task ATaskWithNoEngineRight_IsRefused_WithNoFallback()
    {
        _rows[RenewalTask].Attributes.Remove(EngineEventColumns.EngineRight);
        _rows[RenewalTask][EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, Right);
        _rows[RenewalTask].Sealed();

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.EngineRightUntrusted));
        _claims.Rows.Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c condition 6 must-not-fire: the Task read selects the engine right; the completion Action is stamped with it and evaluated for it")]
    public async Task TheCompletionAction_IsStampedWithTheTasksEngineRight()
    {
        // Answer only the columns the read asks for, so a read that forgot the engine right would be refused.
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
                if (!_rows.TryGetValue(id, out var row))
                    return new EntityCollection();
                var copy = new Entity(row.LogicalName, row.Id);
                foreach (var (column, value) in row.Attributes.Where(a => q.ColumnSet.AllColumns || q.ColumnSet.Columns.Contains(a.Key)))
                    copy[column] = value;
                return new EntityCollection([copy]);
            });

        var result = await Enqueuer().RecordAsync(Completed(RenewalTask, period: 2), EventOutcomeTestData.Catalog(), "corr-403", CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.Enqueued, result.Code);
        _claims.Rows.Values.Should().ContainSingle().Which.Create.EngineRightId.Should().Be(Right);
        _submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405ad: the Action a period records for an outcome is the outcome's own; Not applicable has none, also where the due Task type has a notPayableAction")]
    [InlineData(ContentCompletionOutcome.Completed, RenewalReleaseTestData.PaidAction)]
    [InlineData(ContentCompletionOutcome.Abandoned, RenewalReleaseTestData.LapseAction)]
    [InlineData(ContentCompletionOutcome.NotApplicable, null)]
    public async Task ThePeriodAction_IsTheOutcomes(ContentCompletionOutcome outcome, string? expected)
    {
        var release = RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3, RenewalReleaseTestData.CatalogWithNotPayable());
        var enqueuer = new CompletionActionEnqueuer(_dataverse.Object, _claims, _jobs.Object,
            new Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader(null!, null!, NullLogger<Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader>.Instance),
            Evaluation.TrustedRightTestSupport.Over(_dataverse.Object), new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(_dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance)
        {
            ReleaseSource = (_, _) => Task.FromResult(release),
        };

        var action = await enqueuer.ResolvePeriodActionAsync("2027.Q1", EventOutcomeTestData.RuleKey, 3, outcome, CancellationToken.None);

        action.Should().Be(new RenewalPeriodAction(expected, expected is null ? RenewalPeriodCodes.ActionUnresolved : null, Retry: false));
    }

    [Fact]
    public void TheKey_IsDeterministic_AndDiffersByRightCodeAndPeriod()
    {
        var key = CompletionActionKey.For(Right, "US.TM.RENEWAL.FILED", 2);

        key.Should().Be(CompletionActionKey.For(Right, "US.TM.RENEWAL.FILED", 2)).And.StartWith("sha256:").And.HaveLength(71);
        key.Should().NotBe(CompletionActionKey.For(Right, "US.TM.RENEWAL.FILED", 3));
        key.Should().NotBe(CompletionActionKey.For(Right, "US.TM.RENEWAL.LAPSE.INSTRUCTED", 2));
        key.Should().NotBe(CompletionActionKey.For(Guid.NewGuid(), "US.TM.RENEWAL.FILED", 2));
        CompletionActionKey.RunIdFor(key, "a").Should().NotBe(CompletionActionKey.RunIdFor(key, "b"));
    }

    private readonly ConcurrentDictionary<Guid, Entity> _rows = new();

    /// <summary>The application's own Dataverse identity: the creator of every engine row (uac-r2 409a K3).</summary>
    private static readonly Guid App = Guid.Parse("40300000-0000-4000-8000-0000000000ee");

    private static readonly Guid Person = Guid.Parse("40300000-0000-4000-8000-0000000000ef");

    /// <summary>The member key the rig gives a Task (one per Task, as the executor's intent keys are unique).</summary>
    private static string MemberOf(Guid task) => "member-" + task.ToString("N")[^4..];

    /// <summary>The CreateTask intent id of <paramref name="task"/>'s member under <paramref name="action"/>, rule version 3.</summary>
    private static string IntentKeyOf(Guid task, Guid? action = null) =>
        Spaarke.Rules.Plans.IntentId.Compute((action ?? SourceAction).ToString("D"), EventOutcomeTestData.RuleKey, 3, Spaarke.Rules.Plans.IntentKind.CreateTask, MemberOf(task));

    /// <summary>An engine Task the executor created: its member key, its CreateTask intent key, filed under the source Action, created by the application.</summary>
    private static Entity StoredTask(Guid id) => EventOutcomeTestData.EngineRow(id,
        (CreateTaskHandler.TypeCodeColumn, EventOutcomeTestData.RenewalTaskType),
        (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, SourceAction)),
        (EngineEventColumns.MemberKey, MemberOf(id)),
        (EngineEventColumns.IntentKey, IntentKeyOf(id)),
        (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, Right)), // task 411c R3: the creator's stamp
        (EngineTaskOrigin.CreatedByColumn, new EntityReference("systemuser", App)));

    /// <summary>An engine Action row created by <paramref name="creator"/>.</summary>
    private static Entity ActionRow(Guid id, Guid creator) => EventOutcomeTestData.EngineRow(id,
        (CreateTaskHandler.TypeCodeColumn, EventOutcomeTestData.RenewalFiled),
        (EngineTaskOrigin.CreatedByColumn, new EntityReference("systemuser", creator)));

    private void TheStoredTask(Guid id)
    {
        _rows[id] = StoredTask(id);
        _rows.TryAdd(SourceAction, ActionRow(SourceAction, App));
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
                return new EntityCollection(_rows.TryGetValue(id, out var row) ? [row] : []);
            });
    }

    [Fact(DisplayName = "408b-2: a period's own record never asks for a close with a list: it records and submits as before, although the Task's provenance names one")]
    public async Task APeriodsOwnRecord_AsksForNoCloseRecord()
    {
        _rows[RenewalTask][EngineEventColumns.FieldProvenance] =
            $"{{\"{EngineEventColumns.CompletionOutcome}\":{{\"source\":\"Human\",\"closedBy\":\"{Guid.NewGuid():D}\",\"closeId\":\"{Guid.NewGuid():D}\"}}}}";
        var period = new RenewalPeriodCompletion(SourceAction, Right, 2, EventOutcomeTestData.RenewalFiled, new LocalDate(2027, 1, 15),
            new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1", EventOutcomeTestData.ContentHash), "the close");

        foreach (var _ in new[] { "first", "repeat" })
            (await Enqueuer(new Closures.NoCloseRecords(_dataverse.Object)).RecordPeriodAsync(period, "corr-408b", CancellationToken.None)).State.Should().Be(CompletionRecordState.Enqueued);

        _claims.Creates.Should().Be(1);
        _submitted.Select(j => j.IdempotencyKey).Should().HaveCount(2).And.OnlyContain(key => key == _submitted[0].IdempotencyKey);
    }

    private CompletionActionEnqueuer Enqueuer(RunRecorder? runs = null) => new(_dataverse.Object, _claims, _jobs.Object,
        new Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader(null!, null!, NullLogger<Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader>.Instance),
        Evaluation.TrustedRightTestSupport.Over(_dataverse.Object), // the source Action's right is read only by the TaskMissed path (task 411c-3)
        runs ?? new RunRecorder(_dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance),
        NullLogger<CompletionActionEnqueuer>.Instance); // the release is read only by the TaskMissed path (task 411c-2)

    private static RecordedTaskOutcome Completed(Guid task, int? period) =>
        new(Right, task, ContentCompletionOutcome.Completed, new LocalDate(2027, 1, 15), CompletionCause.Person, period) { ExpectedSourceAction = null };

    /// <summary>The <c>sprk_event_intentkey</c> alternate key in memory.</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        private int _creates;

        public ConcurrentDictionary<string, (Guid Id, Guid Run, EngineEventCreate Create)> Rows { get; } = new();

        public int Creates => _creates;

        /// <summary>While set, the create is refused with this code before any claim.</summary>
        public string? RefuseCreatesWith { get; set; }

        /// <summary>Runs before the holder is read (a row deleted since the create's answer).</summary>
        public Action? BeforeFind { get; set; }

        /// <summary>Intent keys whose holder is not verified (a person created it): FindClaimAsync's verdict, set per test.</summary>
        public HashSet<string> Unverified { get; } = new(StringComparer.Ordinal);

        /// <summary>Intent keys whose verified holder a person has changed since (not resumable).</summary>
        public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            EngineEventCreator.BodyOf(route, create); // the real body: a column the creator owns, or a bad stamp, throws here
            if (RefuseCreatesWith is { } code)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Refused, null, code));
            var id = Guid.NewGuid();
            if (!Rows.TryAdd(create.IntentKey, (id, route.RunId, create)))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
            Interlocked.Increment(ref _creates);
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
        {
            BeforeFind?.Invoke();
            return Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = !Unverified.Contains(intentKey), Resumable = !Unverified.Contains(intentKey) && !Changed.Contains(intentKey) } : null);
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) => Task.FromResult(false);
    }
}
