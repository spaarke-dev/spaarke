using System.ServiceModel;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 412: the engine-owned entry point IP calls after it writes a creating Action (<see cref="IpActionEntry"/>). Over
/// the evaluation rig's in-memory rows (the real <see cref="RunRecorder"/> and, for the repeat, the real evaluate job): every refusal has its
/// own code and enqueues nothing; a read fault is Unavailable; a good raise enqueues the default-pass evaluate job once.
/// </summary>
public class IpActionEntryTests
{
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = RulesFactTestSupport.RightIdOf("renewal-due-trademark-us");
    private static readonly Guid FilingType = Guid.Parse("f1100000-0000-4000-8000-000000000412");
    private static readonly Guid Family = Guid.Parse("fa000000-0000-4000-8000-000000000412");
    private static readonly Guid ActingUser = Guid.Parse("acd00000-0000-4000-8000-000000000412");
    private static readonly Guid ActionId = EvaluationRig.ActionId;
    private const string Filing = "ASSET.FILING.RECORDED";
    private const string NationalPhase = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";
    private static readonly DateTime BaseDate = new(2026, 11, 2);

    // ── Happy paths ──

    [Fact(DisplayName = "412: a Created FILING raise enqueues the default-pass evaluate job (no pass key, no as-of from IP)")]
    public async Task ACreatedFilingRaise_EnqueuesTheEvaluateJob()
    {
        var rig = await Rig.CreateAsync(Filing);

        var result = await rig.RaiseAsync(IpActionTrigger.Created);

        var runId = RunRecorder.RunIdFor(ActionId, Right, EvaluateActionJobHandler.DefaultPassKey);
        result.Should().Be(IpActionEntryResult.Enqueued(runId));
        var job = rig.Submitted.Should().ContainSingle().Subject;
        job.JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        job.IdempotencyKey.Should().Be(RunRecorder.KeyFor(runId));
        var payload = job.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        payload.Should().Be(new EvaluateActionPayload(ActionId, Right, Family));
        payload.PassKey.Should().BeNull("ruling 2: the default pass, so the run is the one recalculation trusts");
        payload.AsOfDate.Should().BeNull();
    }

    [Fact(DisplayName = "412: a Confirmed NATIONAL_PHASE_ENTRY raise (no family) is enqueued")]
    public async Task AConfirmedNationalPhaseRaise_IsEnqueued()
    {
        var rig = await Rig.CreateAsync(NationalPhase);

        var result = await rig.RaiseAsync(IpActionTrigger.Confirmed, withFamily: false);

        result.State.Should().Be(IpActionEntryState.Enqueued);
        rig.Submitted.Should().ContainSingle().Which.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .Should().Be(new EvaluateActionPayload(ActionId, Right));
    }

    [Fact(DisplayName = "412: a repeat raise after the job ran is AlreadyEnqueued and submits no second job; the job evaluated the IP Action as a person's on its link")]
    public async Task ARepeatRaise_IsAlreadyEnqueued()
    {
        var rig = await Rig.CreateAsync(Filing);
        var first = await rig.RaiseAsync(IpActionTrigger.Created);
        (await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        rig.Eval.StoredState(first.RunId!.Value).RightId.Should().Be(Right);

        var again = await rig.RaiseAsync(IpActionTrigger.Confirmed);

        again.Should().Be(IpActionEntryResult.AlreadyEnqueued(first.RunId.Value));
        rig.Submitted.Should().ContainSingle("no second job once the run exists");
    }

    [Fact(DisplayName = "412 (known limit): a repeat raise before the first delivery submits the same run's message again (same idempotency key); only one delivery starts executing a plan (#4382), and the sprk_event_intentkey claim stops the same plan creating Tasks twice")]
    public async Task ARepeatRaiseBeforeTheFirstDelivery_SubmitsTheSameRun()
    {
        var rig = await Rig.CreateAsync(Filing);

        await rig.RaiseAsync(IpActionTrigger.Created);
        await rig.RaiseAsync(IpActionTrigger.Created);

        rig.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    // ── Refusals (must-fire): each its own code, nothing enqueued ──

    [Fact(DisplayName = "412 refusal: the Action does not exist")]
    public async Task NotFound() => await RefusedAsync(rig => rig.Eval.Rows.Rows.TryRemove(ActionId, out _), IpActionEntryCodes.ActionNotFound);

    [Fact(DisplayName = "412 refusal: the Action is inactive")]
    public async Task Inactive() => await RefusedAsync(rig => rig.Action[EventStateColumns.StateCode] = new OptionSetValue(1), IpActionEntryCodes.ActionInactive);

    [Fact(DisplayName = "412 refusal: an Action with no state read is not active (fail closed)")]
    public async Task NoState() => await RefusedAsync(rig => rig.Action.Attributes.Remove(EventStateColumns.StateCode), IpActionEntryCodes.ActionInactive);

    [Fact(DisplayName = "412 refusal (ruling 1d): a person-created Action with IP's id, type and right")]
    public async Task PersonCreated() =>
        await RefusedAsync(rig => rig.Action["createdby"] = new EntityReference("systemuser", RunRowsFake.Person), IpActionEntryCodes.ActionNotAppCreated);

    [Fact(DisplayName = "412 refusal (ruling 1d): an Action the application created on a person's behalf")]
    public async Task OnBehalf() =>
        await RefusedAsync(rig => rig.Action["createdonbehalfby"] = new EntityReference("systemuser", RunRowsFake.Person), IpActionEntryCodes.ActionNotAppCreated);

    [Fact(DisplayName = "412 refusal: an Action with no creator read is not app-created (fail closed)")]
    public async Task NoCreator() => await RefusedAsync(rig => rig.Action.Attributes.Remove("createdby"), IpActionEntryCodes.ActionNotAppCreated);

    [Fact(DisplayName = "412 refusal: an engine-stamped Action (origin Engine and the stamps)")]
    public async Task EngineStamped() => await RefusedAsync(rig =>
    {
        rig.Action[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        foreach (var stamp in EngineEventColumns.RequiredStamps)
            rig.Action[stamp] = "x";
    }, IpActionEntryCodes.ActionEngineRow);

    [Fact(DisplayName = "412 refusal: an Action carrying an engine right alone claims to be the engine's")]
    public async Task EngineRightAlone() =>
        await RefusedAsync(rig => rig.Action[EngineEventColumns.EngineRight] = new EntityReference("sprk_ipright", Right), IpActionEntryCodes.ActionEngineRow);

    [Fact(DisplayName = "412 refusal: the Action is about another right")]
    public async Task RightMismatch() =>
        await RefusedAsync(rig => rig.Action[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", OtherRight), IpActionEntryCodes.RightMismatch);

    [Fact(DisplayName = "412 refusal: the Action is about no right")]
    public async Task NoRight() => await RefusedAsync(rig => rig.Action.Attributes.Remove(EngineEventRegardingLock.RightColumn), IpActionEntryCodes.RightMismatch);

    [Fact(DisplayName = "412 refusal: the Action has no base date")]
    public async Task NoBaseDate() => await RefusedAsync(rig => rig.Action.Attributes.Remove(EngineEventColumns.BaseDate), IpActionEntryCodes.NoBaseDate);

    [Fact(DisplayName = "412 refusal: the Action's type code is blank")]
    public async Task EmptyCode() => await RefusedAsync(rig => rig.Action["sprk_eventtypecode"] = "  ", IpActionEntryCodes.NoTypeCode);

    [Fact(DisplayName = "412 refusal: the right does not exist")]
    public async Task RightNotFound() => await RefusedAsync(rig => rig.Eval.Rows.Rows.TryRemove(Right, out _), IpActionEntryCodes.RightNotFound);

    [Fact(DisplayName = "412 refusal: the right names no filing type")]
    public async Task NoFilingType() =>
        await RefusedAsync(rig => rig.Eval.Rows.Rows[Right].Attributes.Remove(IpCreatingActionColumns.RightFilingType), IpActionEntryCodes.NoFilingType);

    [Fact(DisplayName = "412 refusal: the right's filing type does not exist")]
    public async Task FilingTypeNotFound() => await RefusedAsync(rig => rig.Eval.Rows.Rows.TryRemove(FilingType, out _), IpActionEntryCodes.FilingTypeNotFound);

    [Theory(DisplayName = "412 refusal: a filing type with an empty creating code (EP-PAT-UP) raises nothing")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyCreatingCode(string? code) => await RefusedAsync(rig =>
    {
        if (code is null)
            rig.Eval.Rows.Rows[FilingType].Attributes.Remove(IpCreatingActionColumns.CreatingActionCode);
        else
            rig.Eval.Rows.Rows[FilingType][IpCreatingActionColumns.CreatingActionCode] = code;
    }, IpActionEntryCodes.CreatingCodeEmpty);

    [Theory(DisplayName = "412 refusal: the Action's code is not its filing type's creating code (ordinal)")]
    [InlineData(NationalPhase)]
    [InlineData("asset.filing.recorded")]
    [InlineData("ASSET.REGISTRATION.RECORDED")]
    public async Task CodeMismatch(string actionCode) => await RefusedAsync(rig => rig.Action["sprk_eventtypecode"] = actionCode, IpActionEntryCodes.CodeMismatch);

    [Fact(DisplayName = "412 (must-not-fire): the codes are compared trimmed")]
    public async Task CodesAreTrimmed()
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Action["sprk_eventtypecode"] = $" {Filing} ";
        rig.Eval.Rows.Rows[FilingType][IpCreatingActionColumns.CreatingActionCode] = $"{Filing}  ";

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Enqueued);
    }

    [Fact(DisplayName = "412 refusal: a person's row at the evaluate run id is never 'already enqueued'")]
    public async Task AnUntrustedRunRow_IsRefused()
    {
        var rig = await Rig.CreateAsync(Filing);
        var runId = RunRecorder.RunIdFor(ActionId, Right, EvaluateActionJobHandler.DefaultPassKey);
        rig.Eval.Rows.PersonCreate(new Entity(RunRecorder.RunEntity, runId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation),
            [RunRecorder.StatusColumn] = new OptionSetValue(2),
        });

        var result = await rig.RaiseAsync(IpActionTrigger.Created);

        result.State.Should().Be(IpActionEntryState.Refused);
        result.Code.Should().Be(IpActionEntryCodes.RunUntrusted);
        rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 refusal: a person's row of another job type at the evaluate run id (the recorder refuses it) is run_untrusted")]
    public async Task AForeignRowOfAnotherJobType_IsRefused()
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Eval.Rows.PersonCreate(new Entity(RunRecorder.RunEntity, RunIdOf())
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue(1),
        });

        (await rig.RaiseAsync(IpActionTrigger.Created)).Should().Be(new IpActionEntryResult(IpActionEntryState.Refused, IpActionEntryCodes.RunUntrusted, RunIdOf()));
        rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 refusal: the Action's own run, marked tampered, is run_untrusted (never 'already enqueued', never resubmitted)")]
    public async Task ARunMarkedTampered_IsRefused()
    {
        var rig = await Rig.CreateAsync(Filing);
        await rig.Eval.Recorder.StartAsync(RunSeed(), "corr-412", CancellationToken.None);
        await rig.Eval.Recorder.MarkTamperedAsync(RunSeed(), CancellationToken.None);

        (await rig.RaiseAsync(IpActionTrigger.Created)).Code.Should().Be(IpActionEntryCodes.RunUntrusted);
        rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 (adversarial F1): the Action's own Failed run (deliveries ran out) is submitted again, never 'already enqueued'")]
    public async Task AFailedRun_IsSubmittedAgain()
    {
        var rig = await Rig.CreateAsync(Filing);
        var start = await rig.Eval.Recorder.StartAsync(RunSeed(), "corr-412", CancellationToken.None);
        start.State.Status = RulesRunStatus.Failed;
        start.State.ErrorCode = "rules.release.pending";
        await rig.Eval.Recorder.FinishAsync(start.State, CancellationToken.None);

        (await rig.RaiseAsync(IpActionTrigger.Confirmed)).Should().Be(IpActionEntryResult.Enqueued(RunIdOf()));
        rig.Submitted.Should().ContainSingle().Which.IdempotencyKey.Should().Be(RunRecorder.KeyFor(RunIdOf()));

        // The job takes the Failed run up again and completes it; a raise after that is AlreadyEnqueued.
        (await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        (await rig.RaiseAsync(IpActionTrigger.Confirmed)).State.Should().Be(IpActionEntryState.AlreadyEnqueued);
        rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "412 (uac-r2 F2-1, pass 2): the stale-after window is derived from the job's retry policy: 15 minutes of back-off plus 5 deliveries each holding the message 10 + 5 minutes")]
    public void TheStaleWindow_IsDerivedFromTheRetryPolicy()
    {
        IpActionEntry.DeliveryBound.Should().Be(IpActionEntry.ProcessorLockRenewal + IpActionEntry.QueueLockDuration);
        IpActionEntry.ProcessorLockRenewal.Should().Be(TimeSpan.FromMinutes(10));
        IpActionEntry.QueueLockDuration.Should().Be(TimeSpan.FromMinutes(5));
        IpActionEntry.InProgressStaleAfter.Should().Be(JobContract.RetryWindow + (JobContract.MaxDeliveryCount * IpActionEntry.DeliveryBound));
        IpActionEntry.InProgressStaleAfter.Should().Be(TimeSpan.FromMinutes(90));
    }

    [Fact(DisplayName = "412 (uac-r2 pass 2 F3): the Action is retrieved with every column a check reads (the fake answers every column, so a dropped one would pass open)")]
    public async Task TheRaise_RetrievesTheActionWithEveryCheckedColumn()
    {
        // GetAttributeValue on a column not read is null: a dropped createdonbehalfby would pass ruling 1d, a dropped stamp ClaimsEngine.
        var rig = await Rig.CreateAsync(Filing);

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Enqueued);

        rig.Eval.Rows.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == RunRecorder.ActionEntity)
            .Should().ContainSingle().Which.Arguments[2].Should().BeAssignableTo<string[]>()
            .Which.Should().Contain([
                "createdby", "createdonbehalfby", "statecode", "sprk_basedate", "sprk_regardingipright", "sprk_eventtypecode", "sprk_engineright",
                .. EngineEventColumns.EngineRightReadColumns,
            ]);
    }

    [Fact(DisplayName = "412 (uac-r2 F2-1): an InProgress run last written inside the window (a delivery may be live) is not submitted again, though its first delivery is old")]
    public async Task ALiveInProgressRun_IsNotSubmittedAgain()
    {
        var rig = await Rig.CreateAsync(Filing);
        await rig.Eval.Recorder.StartAsync(RunSeed(), "corr-412", CancellationToken.None);
        rig.LastWrite(rig.Now - IpActionEntry.InProgressStaleAfter + TimeSpan.FromMinutes(1));

        (await rig.RaiseAsync(IpActionTrigger.Created)).Should().Be(IpActionEntryResult.AlreadyEnqueued(RunIdOf()));
        rig.Submitted.Should().BeEmpty();

        // The run's last write is read (the fake answers every column, so the request is what is checked).
        rig.Eval.Rows.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == RunRecorder.RunEntity)
            .Should().NotBeEmpty().And.AllSatisfy(i => ((string[])i.Arguments[2]).Should().Contain(RunRecorder.ModifiedOnColumn));
    }

    [Theory(DisplayName = "412 (uac-r2 F2-1): an InProgress run last written the window or more ago (its message dead-lettered) is submitted again")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(600)]
    public async Task AStaleInProgressRun_IsSubmittedAgain(int minutesPastTheWindow)
    {
        var rig = await Rig.CreateAsync(Filing);
        await rig.Eval.Recorder.StartAsync(RunSeed(), "corr-412", CancellationToken.None);
        rig.LastWrite(rig.Now - IpActionEntry.InProgressStaleAfter - TimeSpan.FromMinutes(minutesPastTheWindow));

        (await rig.RaiseAsync(IpActionTrigger.Created)).Should().Be(IpActionEntryResult.Enqueued(RunIdOf()));
        rig.Submitted.Should().ContainSingle().Which.IdempotencyKey.Should().Be(RunRecorder.KeyFor(RunIdOf()));
    }

    [Fact(DisplayName = "412 (uac-r2 F2-1): an InProgress run whose last write cannot be read is not submitted again (no double execution)")]
    public async Task AnInProgressRun_WithNoReadableLastWrite_IsNotSubmittedAgain()
    {
        var rig = await Rig.CreateAsync(Filing);
        await rig.Eval.Recorder.StartAsync(RunSeed(), "corr-412", CancellationToken.None);
        rig.Eval.Rows.Rows[RunIdOf()].Attributes.Remove(RunRecorder.ModifiedOnColumn);

        (await rig.RaiseAsync(IpActionTrigger.Created)).Should().Be(IpActionEntryResult.AlreadyEnqueued(RunIdOf()));
        rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 (uac-r2 F2-1): an InProgress run whose first delivery is inside the window is not stale, whatever modifiedon says")]
    public async Task AnInProgressRun_WithARecentFirstDelivery_IsNotStale()
    {
        var rig = await Rig.CreateAsync(Filing);
        var recent = rig.Now - TimeSpan.FromMinutes(5);
        await rig.Eval.Recorder.StartAsync(
            RunSeed(RulesRunState.FormatInstant(NodaTime.Instant.FromDateTimeOffset(recent))), "corr-412", CancellationToken.None);
        rig.LastWrite(rig.Now - IpActionEntry.InProgressStaleAfter - TimeSpan.FromMinutes(1));

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.AlreadyEnqueued);
        rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 (must-not-fire): an IP Action carrying the acting person in sprk_createdbyperson is still app-created (ruling 1d reads createdby and createdonbehalfby only)")]
    public async Task ACreatorPersonStamp_IsNotARefusal()
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Action[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", ActingUser);

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Enqueued);
    }

    private static Guid RunIdOf() => RunRecorder.RunIdFor(ActionId, Right, EvaluateActionJobHandler.DefaultPassKey);

    /// <summary>The Action's own default-pass run, as the evaluate job seeds it.</summary>
    private static RulesRunState RunSeed(string evaluatedAt = "2026-12-09T09:00:00Z") => new()
    {
        RunId = RunIdOf(),
        ActionEventId = ActionId,
        RightId = Right,
        PassKey = EvaluateActionJobHandler.DefaultPassKey,
        ActionTypeCode = Filing,
        AsOf = "2026-12-01",
        EvaluatedAt = evaluatedAt,
    };

    [Fact(DisplayName = "412 refusal: an empty id, an empty acting user or an undefined trigger is an invalid request; nothing is read")]
    public async Task InvalidRequests()
    {
        var rig = await Rig.CreateAsync(Filing);
        var entry = rig.Entry;

        foreach (var call in new Func<Task<IpActionEntryResult>>[]
                 {
                     () => entry.RaiseAsync(Guid.Empty, Right, null, IpActionTrigger.Created, ActingUser, CancellationToken.None),
                     () => entry.RaiseAsync(ActionId, Guid.Empty, null, IpActionTrigger.Created, ActingUser, CancellationToken.None),
                     () => entry.RaiseAsync(ActionId, Right, Guid.Empty, IpActionTrigger.Created, ActingUser, CancellationToken.None),
                     () => entry.RaiseAsync(ActionId, Right, null, IpActionTrigger.Created, Guid.Empty, CancellationToken.None),
                     () => entry.RaiseAsync(ActionId, Right, null, (IpActionTrigger)7, ActingUser, CancellationToken.None),
                 })
        {
            (await call()).Should().Be(IpActionEntryResult.Refused(IpActionEntryCodes.InvalidRequest));
        }

        rig.Eval.Rows.Calls.Should().BeEmpty();
        rig.Submitted.Should().BeEmpty();
    }

    // ── Faults: Unavailable (retryable) ──

    [Theory(DisplayName = "412: a read fault (a missing IP column or table, a timeout) is Unavailable and retryable; nothing enqueued")]
    [InlineData(IpCreatingActionColumns.RightTable)]
    [InlineData(IpCreatingActionColumns.FilingTypeTable)]
    [InlineData(RunRecorder.ActionEntity)]
    [InlineData(RunRecorder.RunEntity)]
    public async Task AReadFault_IsUnavailable(string table)
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Eval.Rows.Mock.Setup(e => e.RetrieveAsync(table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
            {
                ErrorCode = -2147217149, // the attribute (or table) does not exist: a schema fault, never "not found"
                Message = "does not contain attribute",
            }));

        var result = await rig.RaiseAsync(IpActionTrigger.Created);

        result.Should().Be(IpActionEntryResult.Unavailable(IpActionEntryCodes.Unavailable));
        result.Retryable.Should().BeTrue();
        rig.Submitted.Should().BeEmpty();
        rig.Log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpActionEntryCodes.Unavailable)
                                              && e.Message.Contains(nameof(FaultException)) && !e.Message.Contains("does not contain attribute"));
    }

    [Fact(DisplayName = "412: a submit fault is Unavailable")]
    public async Task ASubmitFault_IsUnavailable()
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>())).ThrowsAsync(new ServiceBusException("down", ServiceBusFailureReason.ServiceTimeout));

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Unavailable);
    }

    [Fact(DisplayName = "412: the caller's cancellation propagates")]
    public async Task Cancellation_Propagates()
    {
        var rig = await Rig.CreateAsync(Filing);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        rig.Eval.Rows.Mock.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        await FluentActions.Awaiting(() => rig.Entry.RaiseAsync(ActionId, Right, Family, IpActionTrigger.Created, ActingUser, cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    // ── The acting user: logged, never used for access ──

    [Fact(DisplayName = "412: actingUserId is logged (ids only) and never passed to a read, a write or the job; the answer does not depend on it")]
    public async Task TheActingUser_IsLoggedAndNeverUsed()
    {
        var rig = await Rig.CreateAsync(Filing);

        var result = await rig.RaiseAsync(IpActionTrigger.Created);

        result.State.Should().Be(IpActionEntryState.Enqueued);
        rig.Log.Entries.Should().Contain(e => e.Message.Contains(ActingUser.ToString("D")) && e.Message.Contains(ActionId.ToString("D")));
        rig.Eval.Rows.Mock.Invocations.SelectMany(i => i.Arguments).Should().NotContain(a => ArgumentNames(a, ActingUser),
            "no Dataverse call names the acting user: no impersonation, no as-user check");
        rig.Submitted.Single().Payload!.RootElement.GetRawText().Should().NotContain(ActingUser.ToString("D"));

        // Another acting user, or none, gets the same answer.
        var other = await Rig.CreateAsync(Filing);
        (await other.Entry.RaiseAsync(ActionId, Right, Family, IpActionTrigger.Created, RunRowsFake.Person, CancellationToken.None)).Should().Be(result);
    }

    [Fact(DisplayName = "412: a null acting user is the re-raise sweep, logged as 'sweep'")]
    public async Task ANullActingUser_IsLoggedAsTheSweep()
    {
        var rig = await Rig.CreateAsync(Filing);

        var result = await rig.Entry.RaiseAsync(ActionId, Right, Family, IpActionTrigger.Created, null, CancellationToken.None);

        result.State.Should().Be(IpActionEntryState.Enqueued);
        rig.Log.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("actor sweep"));
    }

    // ── uac-r2 IP 062 pass 2 F2: the base date is the right's own date for the code, at the raise and again in the job ──

    [Theory(DisplayName = "F2 refusal: the Action's base date is not the right's date for its code (a person's edit, or the right's date changed)")]
    [InlineData(Filing, "action")]
    [InlineData(Filing, "right")]
    [InlineData(NationalPhase, "action")]
    [InlineData(NationalPhase, "right")]
    public async Task ABaseDateThatIsNotTheRightsDate_IsRefused(string code, string edited)
    {
        var rig = await Rig.CreateAsync(code);
        if (edited == "action")
            rig.Action[EngineEventColumns.BaseDate] = BaseDate.AddDays(-30);
        else
            rig.RightRow[IpCreatingActionBaseDate.RightDateColumnOf(code)!] = BaseDate.AddYears(-1);

        await AssertRefusedAsync(rig, IpActionEntryCodes.BaseDateMismatch);
    }

    [Theory(DisplayName = "F2 refusal: the right's date for the code is empty or not read (fail closed)")]
    [InlineData(Filing)]
    [InlineData(NationalPhase)]
    public async Task AnEmptyRightDate_IsRefused(string code)
    {
        var rig = await Rig.CreateAsync(code);
        rig.RightRow.Attributes.Remove(IpCreatingActionBaseDate.RightDateColumnOf(code)!);

        await AssertRefusedAsync(rig, IpActionEntryCodes.BaseDateMismatch);
    }

    [Theory(DisplayName = "F2: each code is checked against its own column only (the other column's date neither passes nor refuses it)")]
    [InlineData(Filing, IpCreatingActionColumns.RightNationalPhaseEntryDate, IpCreatingActionColumns.RightFilingDate)]
    [InlineData(NationalPhase, IpCreatingActionColumns.RightFilingDate, IpCreatingActionColumns.RightNationalPhaseEntryDate)]
    public async Task EachCode_IsCheckedAgainstItsOwnColumn(string code, string otherColumn, string ownColumn)
    {
        // Must-not-fire: the other column differs, the own one matches.
        var rig = await Rig.CreateAsync(code);
        rig.RightRow[otherColumn] = BaseDate.AddYears(-3);
        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Enqueued);

        // Must-fire: the other column matches, the own one differs.
        var refused = await Rig.CreateAsync(code);
        refused.RightRow[ownColumn] = BaseDate.AddYears(-3);
        await AssertRefusedAsync(refused, IpActionEntryCodes.BaseDateMismatch);
    }

    [Theory(DisplayName = "F2 refusal: a code IP maps to no right date (even when it is the filing type's creating code, NONE included) is never exempt")]
    [InlineData("ASSET.REGISTRATION.RECORDED")]
    [InlineData("NONE")]
    public async Task AnUnmappedCode_IsRefused(string code) => await AssertRefusedAsync(await Rig.CreateAsync(code), IpActionEntryCodes.BaseDateUnmapped);

    [Fact(DisplayName = "F2 (must-not-fire): the same calendar date stored with a time or as UTC is the same date (compared as stored, never converted)")]
    public async Task TheSameCalendarDate_WithATimeOrKind_Matches()
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Action[EngineEventColumns.BaseDate] = DateTime.SpecifyKind(BaseDate.AddHours(23), DateTimeKind.Utc);
        rig.RightRow[IpCreatingActionColumns.RightFilingDate] = DateTime.SpecifyKind(BaseDate, DateTimeKind.Unspecified);

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Enqueued);
    }

    [Fact(DisplayName = "F2: the right is retrieved with both date columns (the fake answers every column, so the request is what is checked)")]
    public async Task TheRight_IsRetrievedWithItsDateColumns()
    {
        var rig = await Rig.CreateAsync(Filing);

        (await rig.RaiseAsync(IpActionTrigger.Created)).State.Should().Be(IpActionEntryState.Enqueued);

        rig.Eval.Rows.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == IpCreatingActionColumns.RightTable)
            .Should().ContainSingle().Which.Arguments[2].Should().BeAssignableTo<string[]>()
            .Which.Should().Contain([IpCreatingActionColumns.RightFilingType, IpCreatingActionColumns.RightFilingDate, IpCreatingActionColumns.RightNationalPhaseEntryDate]);
    }

    [Theory(DisplayName = "F2 (job): a base date edited, or a right date changed, after the raise fails the run (not retried) and evaluates nothing")]
    [InlineData("action")]
    [InlineData("right")]
    [InlineData("right-cleared")]
    public async Task TheJob_RefusesABaseDateChangedAfterTheRaise(string edited)
    {
        var rig = await Rig.CreateAsync(Filing);
        var raised = await rig.RaiseAsync(IpActionTrigger.Created);
        raised.State.Should().Be(IpActionEntryState.Enqueued);
        switch (edited)
        {
            case "action": rig.Action[EngineEventColumns.BaseDate] = BaseDate.AddDays(1); break;
            case "right": rig.RightRow[IpCreatingActionColumns.RightFilingDate] = BaseDate.AddDays(1); break;
            default: rig.RightRow.Attributes.Remove(IpCreatingActionColumns.RightFilingDate); break;
        }

        var outcome = await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None);

        outcome.Status.Should().NotBe(JobStatus.Completed);
        var state = rig.Eval.StoredState(raised.RunId!.Value);
        state.Status.Should().Be(RulesRunStatus.Failed, "a mismatch is final on the first delivery");
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.BaseDateMismatchCode);
        rig.Eval.Executor.Requests.Should().BeEmpty("nothing is planned from a date the person wrote");
    }

    [Fact(DisplayName = "F2 (job): the right deleted after the raise is a mismatch, not 'not IP's'")]
    public async Task TheJob_RefusesWhenTheRightIsGone()
    {
        var rig = await Rig.CreateAsync(Filing);
        var raised = await rig.RaiseAsync(IpActionTrigger.Created);
        rig.Eval.Rows.Rows.TryRemove(Right, out _);

        await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None);

        rig.Eval.StoredState(raised.RunId!.Value).ErrorCode.Should().Be(EvaluateActionJobHandler.BaseDateMismatchCode);
        rig.Eval.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "F2 (job): a fault reading the right's date is retryable (base_date_unavailable), never a pass")]
    public async Task TheJob_ARightReadFault_IsRetryable()
    {
        var rig = await Rig.CreateAsync(Filing);
        var raised = await rig.RaiseAsync(IpActionTrigger.Created);
        // Task 405a: the job reads the right's lifecycle first (Q-IP-4043, its own retryable code); the fault here is the base-date read's.
        rig.Eval.Rows.Mock.Setup(e => e.RetrieveAsync(IpCreatingActionColumns.RightTable, It.IsAny<Guid>(), It.Is<string[]>(c => !c.Contains(IpStatus.LifecycleColumn)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        var outcome = await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        var state = rig.Eval.StoredState(raised.RunId!.Value);
        state.Status.Should().Be(RulesRunStatus.InProgress, "a retryable failure keeps the run open for the next delivery");
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.BaseDateUnavailableCode);
        rig.Eval.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "F2 (job, must-not-fire): an unchanged IP Action evaluates and completes, though the other column differs; the job re-reads the right's filing type and the filing type's creating code")]
    public async Task TheJob_AnUnchangedAction_Completes()
    {
        var rig = await Rig.CreateAsync(NationalPhase);
        rig.RightRow[IpCreatingActionColumns.RightFilingDate] = BaseDate.AddYears(-2);
        await rig.RaiseAsync(IpActionTrigger.Created);

        (await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        // Task 405a: the job also reads the right's lifecycle once (Q-IP-4043, the Closed skip), a separate read before this check; it is
        // counted apart so the base-date reads are still exactly two.
        var rightReads = rig.Eval.Rows.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == IpCreatingActionColumns.RightTable)
            .ToList();
        rightReads.Where(i => !((string[])i.Arguments[2]).Contains(IpStatus.LifecycleColumn)).Should().HaveCount(2, "once at the raise, once in the job");
        rightReads.Where(i => ((string[])i.Arguments[2]).SequenceEqual([IpStatus.LifecycleColumn])).Should().ContainSingle("the job's Closed check");
        rig.Eval.Rows.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == IpCreatingActionColumns.FilingTypeTable)
            .Should().HaveCount(2, "the creating code is re-read in the job (review F1), never taken from the Action");
    }

    [Fact(DisplayName = "F2 (job, must-not-fire): an Action this application did not create (a person's, from any other producer) is outside the check")]
    public async Task TheJob_APersonsAction_IsNotChecked()
    {
        var rig = await Rig.CreateAsync(Filing);
        await rig.RaiseAsync(IpActionTrigger.Created);
        rig.Action["createdby"] = new EntityReference("systemuser", RunRowsFake.Person);
        rig.RightRow.Attributes.Remove(IpCreatingActionColumns.RightFilingDate);

        (await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
    }

    [Theory(DisplayName = "F2 review F1 (job): a person who edits the code after the raise (to an unmapped code, a case variant, or the other mapped code; with the date edited, set to the other column's, or unchanged) is refused, never evaluated")]
    [InlineData("ASSET.REGISTRATION.RECORDED", "edited")]
    [InlineData("asset.filing.recorded", "edited")]
    [InlineData(NationalPhase, "otherColumn")]
    [InlineData("ASSET.REGISTRATION.RECORDED", "unchanged")]
    [InlineData("asset.filing.recorded", "unchanged")]
    [InlineData(NationalPhase, "unchanged")]
    public async Task TheJob_RefusesACodeEditedAfterTheRaise(string editedCode, string date)
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.RightRow[IpCreatingActionColumns.RightNationalPhaseEntryDate] = BaseDate.AddYears(2);
        var raised = await rig.RaiseAsync(IpActionTrigger.Created);
        raised.State.Should().Be(IpActionEntryState.Enqueued);
        rig.Action["sprk_eventtypecode"] = editedCode;
        // "unchanged": the code alone is edited and the date still is the right's filing date (only the creating-code check refuses it).
        rig.Action[EngineEventColumns.BaseDate] = date switch { "otherColumn" => BaseDate.AddYears(2), "edited" => BaseDate.AddDays(-9), _ => BaseDate };

        await rig.Eval.Handler().ProcessAsync(rig.Submitted.Single(), CancellationToken.None);

        var state = rig.Eval.StoredState(raised.RunId!.Value);
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.BaseDateMismatchCode);
        rig.Eval.Executor.Requests.Should().BeEmpty("nothing is planned from a code or date the person wrote");
    }

    [Fact(DisplayName = "F2 review F2 (job): a mismatch and a fault are logged apart, each with its own event id; the fault carries its type name, never its message")]
    public async Task TheJob_LogsAMismatchAndAFaultApart()
    {
        var mismatch = await Rig.CreateAsync(Filing);
        await mismatch.RaiseAsync(IpActionTrigger.Created);
        mismatch.Action[EngineEventColumns.BaseDate] = BaseDate.AddDays(1);
        var mismatchLog = new CapturingLogger<EvaluateActionJobHandler>();
        await mismatch.Eval.Handler(logger: mismatchLog).ProcessAsync(mismatch.Submitted.Single(), CancellationToken.None);
        mismatchLog.Entries.Should().ContainSingle(e => e.Event == RulesEvaluationEvents.BaseDateRefused)
            .Which.Message.Should().Contain(EvaluateActionJobHandler.BaseDateMismatchCode);
        mismatchLog.Entries.Should().NotContain(e => e.Event == RulesEvaluationEvents.BaseDateUnavailable);

        var fault = await Rig.CreateAsync(Filing);
        await fault.RaiseAsync(IpActionTrigger.Created);
        // Task 405a: the base-date read faults, not the lifecycle read before it (Q-IP-4043).
        fault.Eval.Rows.Mock.Setup(e => e.RetrieveAsync(IpCreatingActionColumns.RightTable, It.IsAny<Guid>(), It.Is<string[]>(c => !c.Contains(IpStatus.LifecycleColumn)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("secret detail"));
        var faultLog = new CapturingLogger<EvaluateActionJobHandler>();
        await fault.Eval.Handler(logger: faultLog).ProcessAsync(fault.Submitted.Single(), CancellationToken.None);
        var entry = faultLog.Entries.Should().ContainSingle(e => e.Event == RulesEvaluationEvents.BaseDateUnavailable).Subject;
        entry.Message.Should().Contain(nameof(TimeoutException)).And.Contain(EvaluateActionJobHandler.BaseDateUnavailableCode).And.NotContain("secret detail");
        faultLog.Entries.Should().NotContain(e => e.Event == RulesEvaluationEvents.BaseDateRefused);
    }

    [Fact(DisplayName = "F2 review F3: an unknown application identity is Unavailable (retryable), never 'not IP's' (fail closed)")]
    public async Task TheCheck_AnEmptyApplicationIdentity_IsUnavailable()
    {
        var rig = await Rig.CreateAsync(Filing);
        rig.Eval.Rows.Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);

        var result = await CheckAsync(rig, Filing);

        result.Check.Should().Be(IpBaseDateCheck.Unavailable);
        result.FaultType.Should().NotBeNullOrEmpty();
    }

    [Theory(DisplayName = "F2 review known limit: an engine row carrying an IP code is a mismatch; an engine row with any other code is not checked (must-not-fire)")]
    [InlineData(Filing, true)]
    [InlineData(NationalPhase, true)]
    [InlineData("US.PAT.MAINT.FEE.PAID", false)]
    public async Task TheCheck_AnEngineRow(string code, bool refused)
    {
        var expected = refused ? IpBaseDateCheck.Mismatch : IpBaseDateCheck.NotIpAction;
        var rig = await Rig.CreateAsync(Filing);
        rig.Action[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);

        (await CheckAsync(rig, code)).Check.Should().Be(expected);
    }

    [Fact(DisplayName = "F2 review F1 (must-not-fire): an unchanged IP Action matches; an Action this application did not create is not IP's whatever its code")]
    public async Task TheCheck_Scope()
    {
        var rig = await Rig.CreateAsync(Filing);
        (await CheckAsync(rig, Filing)).Check.Should().Be(IpBaseDateCheck.Matches);

        rig.Action["createdby"] = new EntityReference("systemuser", RunRowsFake.Person);
        (await CheckAsync(rig, Filing)).Check.Should().Be(IpBaseDateCheck.NotIpAction);
    }

    [Theory(DisplayName = "500b: an Action that is not a docket candidate's costs the check what it did: no query and no metadata, and for IP's the right and its filing type")]
    [InlineData("IP's", 2)]
    [InlineData("a person's", 0)]
    [InlineData("the engine's", 0)]
    public async Task TheCheck_CostsNoMoreForAnyOtherAction(string whose, int reads)
    {
        var rig = await Rig.CreateAsync(Filing);
        if (whose == "a person's")
            rig.Action["createdby"] = new EntityReference("systemuser", RunRowsFake.Person);
        if (whose == "the engine's")
            rig.Action[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        rig.Eval.Rows.Mock.Invocations.Clear();

        await IpActionEntry.CheckBaseDateAsync(rig.Eval.Rows.Service, ActionId, rig.Action, Filing, Right, new NodaTime.LocalDate(BaseDate.Year, BaseDate.Month, BaseDate.Day),
            CancellationToken.None, EvaluateActionJobHandler.ClaimsEngineReadColumns, CandidateActionCheck.ReaderOver(rig.Eval.Rows.Service, NullLogger.Instance));

        rig.Eval.Rows.Mock.Invocations.Select(i => i.Method.Name).Where(name => name != "GetCurrentIdentityIdAsync").Should().Equal(Enumerable.Repeat("RetrieveAsync", reads));
    }

    private static Task<IpBaseDateResult> CheckAsync(Rig rig, string code) =>
        IpActionEntry.CheckBaseDateAsync(rig.Eval.Rows.Service, ActionId, null, code, Right, new NodaTime.LocalDate(BaseDate.Year, BaseDate.Month, BaseDate.Day), CancellationToken.None);

    [Fact(DisplayName = "F2: the job's codes are distinct and fit sprk_errorcode (50)")]
    public void TheJobBaseDateCodes_FitTheColumn() =>
        EvaluateActionJobHandler.BaseDateCodes.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.evaluate.", StringComparison.Ordinal)).And.OnlyHaveUniqueItems();

    private static async Task AssertRefusedAsync(Rig rig, string code)
    {
        var result = await rig.RaiseAsync(IpActionTrigger.Created);

        result.State.Should().Be(IpActionEntryState.Refused);
        result.Code.Should().Be(code);
        rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "412: every code is distinct and fits sprk_errorcode (50)")]
    public void TheCodes_FitTheColumn()
    {
        IpActionEntryCodes.All.Should().OnlyHaveUniqueItems();
        IpActionEntryCodes.All.Should().AllSatisfy(c => (c.Length <= 50 && c.StartsWith("rules.ip_entry.", StringComparison.Ordinal)).Should().BeTrue(c));
    }

    private static bool ArgumentNames(object? argument, Guid id) => argument switch
    {
        Guid g => g == id,
        Entity e => e.Id == id || e.Attributes.Values.Any(v => v is EntityReference r && r.Id == id),
        Microsoft.Xrm.Sdk.Query.QueryExpression q => q.Criteria.Conditions.Any(c => c.Values.Contains(id)),
        Dictionary<string, object> d => d.Values.Any(v => Equals(v, id) || (v is EntityReference r && r.Id == id)),
        _ => false,
    };

    private static async Task RefusedAsync(Action<Rig> breakIt, string code)
    {
        var rig = await Rig.CreateAsync(Filing);
        breakIt(rig);

        var result = await rig.RaiseAsync(IpActionTrigger.Created);

        result.State.Should().Be(IpActionEntryState.Refused);
        result.Code.Should().Be(code);
        rig.Submitted.Should().BeEmpty();
        rig.Log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(code) && e.Message.Contains(ActingUser.ToString("D")));
    }

    /// <summary>
    /// An IP-shaped creating Action (app-created for nobody, active, unstamped, about <see cref="Right"/>, a base date and a dotted code), its
    /// right and its filing type (whose creating code matches), over <see cref="EvaluationRig"/>'s rows.
    /// </summary>
    private sealed class Rig
    {
        private Rig(EvaluationRig eval)
        {
            Eval = eval;
            var options = new Mock<IOptions<ServiceBusOptions>>();
            options.Setup(o => o.Value).Returns(new ServiceBusOptions
            {
                QueueName = "test-jobs",
                CommunicationQueueName = "test-comms",
                ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
            });
            Jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
            Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Callback<JobContract, CancellationToken>((job, _) => Submitted.Add(job))
                .Returns(Task.CompletedTask);
        }

        public EvaluationRig Eval { get; }

        public Mock<JobSubmissionService> Jobs { get; }

        public List<JobContract> Submitted { get; } = [];

        public CapturingLogger<IpActionEntry> Log { get; } = new();

        public Entity Action => Eval.Rows.Rows[ActionId];

        public Entity RightRow => Eval.Rows.Rows[Right];

        public IpActionEntry Entry => new(Eval.Rows.Service, Eval.Recorder, Jobs.Object, Eval.Time, Log);

        public DateTimeOffset Now => Eval.Time.GetUtcNow();

        /// <summary>Sets the run row's <c>modifiedon</c> (the fake does not stamp it), as Dataverse returns it: UTC.</summary>
        public void LastWrite(DateTimeOffset at) => Eval.Rows.Rows[RunIdOf()][RunRecorder.ModifiedOnColumn] = at.UtcDateTime;

        public Task<IpActionEntryResult> RaiseAsync(IpActionTrigger trigger, bool withFamily = true) =>
            Entry.RaiseAsync(ActionId, Right, withFamily ? Family : null, trigger, ActingUser, CancellationToken.None);

        public static async Task<Rig> CreateAsync(string code)
        {
            var rig = new Rig(await EvaluationRig.CreateAsync());
            var action = rig.Eval.Rows.AddAction(ActionId, code, BaseDate);
            action[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive);
            action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
            action["modifiedby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
            action[EngineEventRegardingLock.RightColumn] = new EntityReference(IpCreatingActionColumns.RightTable, Right);
            rig.Eval.Rows.Rows[Right] = new Entity(IpCreatingActionColumns.RightTable, Right)
            {
                [IpCreatingActionColumns.RightFilingType] = new EntityReference(IpCreatingActionColumns.FilingTypeTable, FilingType),
                [IpCreatingActionColumns.RightFilingDate] = BaseDate,
                [IpCreatingActionColumns.RightNationalPhaseEntryDate] = BaseDate,
            };
            rig.Eval.Rows.Rows[FilingType] = new Entity(IpCreatingActionColumns.FilingTypeTable, FilingType)
            {
                [IpCreatingActionColumns.CreatingActionCode] = code,
            };
            return rig;
        }
    }
}
