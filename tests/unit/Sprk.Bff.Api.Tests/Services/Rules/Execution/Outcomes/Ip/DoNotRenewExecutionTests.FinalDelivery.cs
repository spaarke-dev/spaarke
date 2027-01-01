using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;
using FactResolution = Sprk.Bff.Api.Services.Rules.Facts.FactResolution;
using ServedFacts = Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405c (uac-r2 2026-12-22): a period IP could not take on the last delivery is never dropped. The whole path: the real
/// <see cref="EvaluateActionJobHandler"/> and <see cref="RunRecorder"/> over the run rows, the real evaluator over the committed release, and
/// this class's world (the real executor, claims, W3 and W5), with another rule's Task and two notices (the real <see cref="NotifyHandler"/>
/// and <see cref="OutboxService"/>) added to the plan, one before the period and one after it.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string OtherMember = "other-task";

    [Theory(DisplayName = "405c must-fire (uac-r2 2026-12-22): IP unavailable on all five deliveries leaves the run Failed with IP's code and the rest of the plan done; a re-drive resumes the stored plan and gives one renewal row and one set of Tasks, and doubles nothing")]
    [InlineData("ordinary", "writes", DueMember)]
    [InlineData("do-not-renew", "writes", RecordMember)]
    [InlineData("do-not-renew", "standing", RecordMember)]
    [InlineData("do-not-renew, withdrawn before the re-drive", "writes", DueMember)]
    [InlineData("do-not-renew, withdrawn before the re-drive", "standing", DueMember)]
    public async Task IpUnavailableToTheEnd_FailsTheRun_AndARedriveFinishesIt(string plan, string outage, string expected)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: plan != "ordinary");
        if (plan == "ordinary")
            _world.SetInstruction(Ask); // else W3 abandons the period, and an ordinary plan creates nothing for it
        var code = outage == "writes" ? IpRenewalPeriodRules.UnavailableCode : IpRenewalPeriodRules.StandingPendingCode;
        SetOutage(true);

        for (var delivery = 1; delivery <= 4; delivery++)
        {
            (await path.DeliverAsync(delivery)).Outcome.Status.Should().Be(JobStatus.Failed);
            path.RunStatus.Should().NotBe((int)ProcessingJobStatus.Failed, "a retry follows");
            Members().Should().BeEmpty();
        }

        var (last, final) = await path.DeliverAsync(5);

        // ServiceBusJobProcessor dead-letters a delivery that did not complete and is the final one.
        (last.Status, final).Should().Be((JobStatus.Failed, true));
        path.RunStatus.Should().Be((int)ProcessingJobStatus.Failed);
        path.RunErrorCode.Should().Be(code);
        Members().Should().BeEmpty("neither the period's own Task nor either alternative is created");
        OtherTasks().Should().Be(1, "the rest of the plan ran");
        path.Notices.Rows.Should().HaveCount(2);

        // What the run holds with its Failed status: every intent's outcome.
        var stored = path.State;
        stored.Status.Should().Be(RulesRunStatus.Failed);
        stored.Execution!.State.Should().Be(nameof(PlanExecutionState.Failed));
        stored.Execution.Code.Should().Be(code);
        var outcomes = stored.Execution.Intents!.ToDictionary(i => i.IntentId);
        outcomes.Should().HaveCount(path.Executed!.Intents.Count);
        foreach (var intent in path.Executed.Intents)
        {
            var outcome = outcomes[intent.IntentId];
            (outcome.State, outcome.Code).Should().Be(
                intent is RaiseRenewalIntent ? (nameof(IntentState.Failed), code)
                : intent.MemberKey.StartsWith("period:1/", StringComparison.Ordinal) ? (nameof(IntentState.NotReached), code)
                : (nameof(IntentState.Applied), null));
        }

        // The dead letter is sent again once IP answers.
        SetOutage(false);
        if (plan.Contains("withdrawn", StringComparison.Ordinal))
            _world.SetInstruction(Ask);
        var others = _world.Rows.Values.Where(r => MemberOf(r) == OtherMember).Select(r => r.Id).ToList();
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.Evaluations.Should().Be(1, "the stored plan is resumed, never evaluated again");
        path.RunStatus.Should().Be((int)ProcessingJobStatus.Completed);
        path.State.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        _world.Renewals.Should().Be(1);
        Members().Should().Equal(expected);
        _world.Rows.Values.Where(r => MemberOf(r) == OtherMember).Select(r => r.Id).Should().Equal(others);
        path.Notices.Rows.Should().HaveCount(2);
        path.Notices.Pings.Should().Be(2, "a delivered notice is not sent again");

        // And once more: nothing is left to do.
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        _world.Renewals.Should().Be(1);
        Members().Should().Equal(expected);

        void SetOutage(bool on)
        {
            _world.WritesFault = on && outage == "writes";
            _world.Standing.FaultBeforeCreate = on && outage == "standing";
        }
    }

    [Theory(DisplayName = "405c must-not-fire: a period IP refuses for good on the final delivery still completes the run, with its Tasks refused and the rest done")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusalOnTheFinalDelivery_CompletesTheRun(bool doNotRenew)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew);
        _world.ScopeOff();

        (await path.DeliverAsync(5)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.RunStatus.Should().Be((int)ProcessingJobStatus.Completed);
        path.RunErrorCode.Should().BeNull();
        Members().Should().BeEmpty();
        OtherTasks().Should().Be(1);
        path.State.Execution!.Intents!.Where(i => i.State == nameof(IntentState.Refused)).Should()
            .HaveCount(doNotRenew ? 3 : 2).And.OnlyContain(i => i.Code == IpRenewalPeriodRules.ScopeOffCode);
    }

    [Theory(DisplayName = "405c must-fire: a do-not-renew plan on the final delivery with IP unavailable creates neither side; also when another run holds the period's claim, which stays")]
    [InlineData("writes", false)]
    [InlineData("standing", false)]
    [InlineData("standing", true)]
    public async Task TheFinalDelivery_WithIpUnavailable_CreatesNeitherSide(string outage, bool raisedByAnotherRun)
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        var code = outage == "writes" ? IpRenewalPeriodRules.UnavailableCode : IpRenewalPeriodRules.StandingPendingCode;
        if (raisedByAnotherRun)
            await ExecuteAsync(plan, LaterRun, new OwedRenewal(code) { Applies = true });
        _world.WritesFault = outage == "writes";
        _world.Standing.FaultBeforeCreate = outage == "standing";

        var result = await ExecuteAsync(plan, Run, raisedByAnotherRun ? new OwedRenewal(code) : null, finalDelivery: true);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(code);
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.Failed), code), (nameof(IntentState.NotReached), code), (nameof(IntentState.NotReached), code), (nameof(IntentState.NotReached), code));
        Members().Should().BeEmpty();
        _world.Rows.Should().HaveCount(raisedByAnotherRun ? 1 : 0, "this run releases its own claim, never another run's");
    }

    [Fact(DisplayName = "405c: a still-owed period whose claim cannot be released is recorded with its row, and the execution still fails with IP's code; the re-drive applies it under that claim")]
    public async Task AStillOwedPeriod_WhoseClaimIsNotReleased_IsFinishedByTheRedrive()
    {
        var plan = Plan(await ContentAsync());
        const string Code = IpRenewalPeriodRules.StandingPendingCode;

        var result = await ExecuteAsync(plan, Run, new OwedRenewal(Code) { CompensationFaults = true }, finalDelivery: true);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, Code));
        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.CompensationFault && i.EventId != null);
        result.Intents[1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotReached) && i.Code == Code);
        Members().Should().BeEmpty();

        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Renewals.Should().Be(1);
        Members().Should().Equal(RecordMember);
    }

    [Fact(DisplayName = "405c: a fault after a still-owed period stops the plan as before, and the execution keeps IP's code, the first thing that went wrong")]
    public async Task AFaultAfterAStillOwedPeriod_KeepsIpsCode()
    {
        var plan = Plan(await ContentAsync());
        var due = plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == DueMember);
        plan = plan with
        {
            Intents = [.. plan.Intents, due with { MemberKey = OtherMember, IntentId = IntentId.Compute(Action.ToString("D"), due.Rule, IntentKind.CreateTask, OtherMember), Alternative = null }],
        };
        _world.WritesFault = true;
        _world.FaultCreateOf = OtherMember;

        var result = await ExecuteAsync(plan, Run, finalDelivery: true);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, IpRenewalPeriodRules.UnavailableCode));
        result.Intents!.Last().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.ClaimFault);
    }

    // ── Helpers ──

    private int OtherTasks() => _world.Rows.Values.Count(r => MemberOf(r) == OtherMember);

    /// <summary>A RaiseRenewal stand-in whose period is still owed on the final delivery, or (<see cref="Applies"/>) applied and settled.</summary>
    private sealed class OwedRenewal(string code) : IOutcomeHandler
    {
        public bool Applies { get; init; }

        public bool CompensationFaults { get; init; }

        public IntentKind Kind => IntentKind.RaiseRenewal;

        public bool CanDraft => false;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) =>
            new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = "Renewal" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) =>
            Task.FromResult(Applies ? OutcomeApplyResult.Done with { PeriodStanding = IpRenewalPeriodStanding.Settled } : OutcomeApplyResult.StillOwed(code));

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) =>
            CompensationFaults ? Task.FromException(new TimeoutException("dataverse")) : Task.CompletedTask;
    }

    /// <summary>The evaluation job over the committed release and this class's world.</summary>
    private sealed class JobPath : IPlanExecutor
    {
        private readonly EvaluationRig _rig;
        private readonly World _world;
        private readonly PlanExecutor _executor;
        private readonly StubFactResolver _facts;
        private readonly RenewalInputsReader _inputs;
        private EvaluateActionPayload _payload = new(EvaluationRig.ActionId, Right);

        private JobPath(EvaluationRig rig, World world, StubFactResolver facts, bool realInputs, bool switchedOn, Sprk.Bff.Api.Services.Rules.Facts.IFactResolver? source)
        {
            _rig = rig;
            _world = world;
            _facts = facts;
            rig.Facts = source ?? facts;
            _inputs = realInputs ? RealInputs(rig, world, switchedOn) : new RenewalInputsDouble(world.Entities.Object, switchedOn);
            _executor = RenewalGuards.Executor(
                new OutcomeHandlerRegistry(
                [
                    Handler(world, switchedOn), new CreateTaskHandler(), Notices.Handler(),
                ]),
                world, GateSettings.None, null, world.Entities.Object, _inputs, tasks: world.Entities.Object);
        }

        /// <summary>Task 405n: the real reader, over the rig's Action, release and facts, and the world's renewal rows.</summary>
        private static RenewalInputsReader RealInputs(EvaluationRig rig, World world, bool switchedOn)
        {
            var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
            entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken ct) => world.Entities.Object.RetrieveMultipleAsync(q, ct));
            entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(async (string table, Guid id, string[] columns, CancellationToken ct) =>
                {
                    // The rig and the world each have an application of their own: a row the rig's one created is this reader's own.
                    var row = await rig.Rows.Service.RetrieveAsync(table, id, columns, ct);
                    if (row.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id == RunRowsFake.AppIdentity)
                        row[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App);
                    return row;
                });
            return new RenewalInputsReader(entities.Object, new ServiceCollection().AddSingleton(rig.Store.Store).AddSingleton(rig.Facts).BuildServiceProvider(),
                rig.Time, RenewalGuards.Switch(switchedOn), NullLogger<RenewalInputsReader>.Instance);
        }

        /// <summary>The evaluation rig: its Action, runs and release (task 405n's tests change the first two).</summary>
        public EvaluationRig Rig => _rig;

        /// <summary>Changes the facts from the given read on: 1 is the evaluation's own, the later ones are the guard's.</summary>
        public Action<int, Dictionary<string, FactValue>>? ChangeFacts { get; set; }

        /// <summary>Whether the right's instruction is "do not renew"; else nobody instructed anything.</summary>
        public bool DoNotRenew { get; private set; }

        public Guid RunId => EvaluationRig.RunId(_payload);

        public NoticeWorld Notices { get; } = new();

        /// <summary>The plan the executor was last given, the other rule's intents included.</summary>
        public OutcomePlan? Executed { get; private set; }

        /// <summary>The request the executor was last given by the job.</summary>
        public PlanExecutionRequest? Requested { get; private set; }

        /// <summary>Forgets <see cref="Requested"/>.</summary>
        public void Clear() => Requested = null;

        public int Evaluations => _facts.Requests.Count;

        /// <summary>Who each fact read ran as; the first is the evaluation's own.</summary>
        public IReadOnlyList<Sprk.Bff.Api.Services.Rules.Facts.FactCaller> FactCallers => _facts.Requests.Select(r => r.Caller).ToList();

        /// <summary>What a test changes about the request the executor gets.</summary>
        public Func<PlanExecutionRequest, PlanExecutionRequest> Request { get; set; } = r => r;

        /// <summary>What a test leaves of the plan the executor gets, the other rule's intents included.</summary>
        public Func<PlanIntent, bool> Keeps { get; set; } = _ => true;

        public RulesRunState State => _rig.StoredState(EvaluationRig.RunId(_payload));

        public int RunStatus => _rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value;

        public string? RunErrorCode => _rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ErrorCodeColumn);

        /// <param name="source">Reads the facts, of the evaluation and of the guard alike, in place of this path's own; <see cref="ChangeFacts"/> then changes nothing.</param>
        /// <param name="family">The family the job's payload names.</param>
        public static async Task<JobPath> CreateAsync(
            DoNotRenewExecutionTests test, bool doNotRenew, bool realInputs = false, bool switchedOn = true, (byte[] Bundle, byte[] Manifest)? release = null,
            Sprk.Bff.Api.Services.Rules.Facts.IFactResolver? source = null, Guid? family = null)
        {
            var rig = await EvaluationRig.CreateAsync(release: release);
            rig.Rows.AddAction(EvaluationRig.ActionId, "US.PAT.GRANTED", new DateTime(Grant.Year, Grant.Month, Grant.Day));
            var served = (await rig.Facts.ResolveAsync(RulesFactTestSupport.Request(
                RulesFactTestSupport.RightIdOf(RulesFactTestSupport.FixtureNames().First()), Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun()))).Snapshot!;
            JobPath? path = null;
            var reads = 0;
            var facts = new StubFactResolver(_ => FactResolution.Found(new ServedFacts
            {
                RightId = Right,
                FamilyId = Family,
                ContractVersion = served.ContractVersion,
                ReferenceRelease = served.ReferenceRelease,
                AsOf = served.AsOf,
                ActionId = served.ActionId,
                Source = realInputs ? Sprk.Bff.Api.Services.Rules.Facts.FactSource.Ip : served.Source,
                Facts = FactSnapshot.Create(Changed(++reads)),
                NullFacts = [],
            }));
            if (!doNotRenew)
                test._world.SetInstruction(Ask);
            path = new JobPath(rig, test._world, facts, realInputs, switchedOn, source);
            path._payload = path._payload with { FamilyId = family };
            path.DoNotRenew = doNotRenew;
            return path;

            Dictionary<string, FactValue> Changed(int read)
            {
                var now = Spaarke.Rules.Evaluation.Cycles.RenewalInputsFingerprint.Facts.Where(f => f.Value.IsInput).ToDictionary(f => f.Key, _ => FactValue.Null);
                foreach (var (name, value) in FactsOf(doNotRenew))
                    now[name] = value;
                path?.ChangeFacts?.Invoke(read, now);
                return now;
            }
        }

        public static List<KeyValuePair<string, FactValue>> FactsOf(bool doNotRenew) =>
        [
            new("asset.ipType", FactValue.OfText("PATENT")),
            new("asset.office.st3Code", FactValue.OfText("US")),
            new("asset.filingType.code", FactValue.OfText("US-PAT-UTIL")),
            new("asset.status.stageCode", FactValue.OfText("GRANTED")),
            new("asset.entitySize", FactValue.OfText("LARGE")),
            new("asset.dates.grant", FactValue.OfDate(Grant)),
            new("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")),
            new("asset.renewalInstruction.code", FactValue.OfText(doNotRenew ? "DO_NOT_RENEW" : "ASK")),
            new("asset.renewalInstruction.fromPeriod", FactValue.Null),
            new("asset.renewalInstruction.source", FactValue.OfText(doNotRenew ? "RIGHT" : "DEFAULT")),
            new("asset.renewal", FactValue.Null),
        ];

        /// <summary>One delivery of the job, and whether it is the final one. <paramref name="submitted"/>: a job another service submitted; it is this path's job from here on.</summary>
        public async Task<(JobOutcome Outcome, bool Final)> DeliverAsync(int deliveryCount, JobContract? submitted = null)
        {
            if (submitted is not null)
                _payload = RenewalReleaseTestData.PayloadOf(submitted);
            var services = new ServiceCollection()
                .AddSingleton(_rig.Rows.Service).AddSingleton(_rig.Recorder).AddSingleton(_rig.Store.Store)
                .AddSingleton(_rig.Facts).AddSingleton<IPlanExecutor>(this).AddSingleton(_inputs)
                .BuildServiceProvider();
            var job = submitted ?? _rig.JobFor(_payload, deliveryCount);
            job.DeliveryCount = deliveryCount;
            return (await _rig.Handler(services).ProcessAsync(job, CancellationToken.None), job.IsFinalDelivery);
        }

        /// <summary>
        /// One check pass for the first period, in the steps its start (task 405o) will take: the facts read now, the pass's facts of them, the evaluator over the release in force and the
        /// right's open blocks, the inputs recorded with the facts as they were read, and the executor. No plan and no result: it could not be told what the period would get.
        /// </summary>
        public async Task<(OutcomePlan? Plan, PlanExecutionResult? Result)> CheckAsync(Guid run, Action? beforeExecution = null)
        {
            _rig.Rows.LinkRight(EvaluationRig.ActionId, Right);
            var caller = Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun();
            var snapshot = await FactsNowAsync();
            if (await _inputs.CheckPassFactsAsync(snapshot, Right, 1, CancellationToken.None) is not { } facts)
                return (null, null);
            var index = (await _rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None)).Index!;
            var content = index.Content;
            var blocks = await new EngineOpenBlockReader(_world.Entities.Object, NullLogger<EngineOpenBlockReader>.Instance)
                .ReadAsync([Right], EvaluationRig.ActionId, createdBefore: null, CancellationToken.None);
            const string Trigger = "US.PAT.GRANTED";
            var plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = new EvaluationAction { ActionId = EvaluationRig.ActionId.ToString("D"), TypeCode = Trigger, BaseDate = Grant },
                Facts = facts,
                Rules = index.RulesForAction(Trigger, blocks.Blocks, []),
                Calendars = content.Calendars,
                Parameters = content.Parameters,
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
                AsOf = LocalDate.FromDateTime(_rig.Time.GetUtcNow().UtcDateTime),
                CalendarKnownAt = Instant.FromDateTimeOffset(_rig.Time.GetUtcNow()),
                OpenBlocks = blocks.Blocks,
            });
            var inputs = await _inputs.RecordAsync(plan, content, index.Key.ContentHash, snapshot, Trigger, Grant, Right, CancellationToken.None);
            beforeExecution?.Invoke();
            var result = await _executor.ExecuteAsync(new PlanExecutionRequest(run, EvaluationRig.ActionId, Right, Family, plan.Release!, "settings-1", "corr-405ap", plan,
                OfficeZones: PlanExecutionRequest.OfficeZonesOf(content.Calendars), RenewalInputs: inputs, Caller: caller)
            { CheckPeriod = First }, CancellationToken.None);
            return (plan, result);
        }

        /// <summary>The right's facts as a background run reads them now.</summary>
        public async Task<Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot> FactsNowAsync() =>
            (await _rig.Facts.ResolveAsync(new Sprk.Bff.Api.Services.Rules.Facts.FactRequest
            {
                RightId = Right,
                AsOf = Instant.FromDateTimeOffset(_rig.Time.GetUtcNow()),
                Caller = Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun(),
                ActionId = EvaluationRig.ActionId.ToString("D"),
            })).Snapshot!;

        /// <summary>
        /// Task 405o: the job reads the right's renewal rows itself, so its application is this world's, and so are the rows it gets. Its Action is about the right.
        /// </summary>
        public void JobReadsTheRenewalRows()
        {
            _rig.Rows.Identity = App;
            _rig.Rows.LinkRight(EvaluationRig.ActionId, Right);
            _rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken ct) => _world.Entities.Object.RetrieveMultipleAsync(q, ct));
        }

        /// <summary>What the daily check finds for the right now: its one renewal period and the fingerprint of it, or the one of <paramref name="slotName"/>.</summary>
        public async Task<(int Period, string Fingerprint)> DailyCheckAsync(string? slotName = null)
        {
            var plan = await _inputs.PlanRightAsync(Right, _world.TrustedRenewals(), await ReleaseAsync(), Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun(), CancellationToken.None);
            var slot = plan.Slots.Single(s => s.Fingerprint is not null && (slotName is null || s.Expected.Slot == slotName));
            return (slot.Expected.Period!.Value, slot.Fingerprint!);
        }

        /// <summary>The fingerprint of any period of the right now, by the reader's own computation: also of one the daily check plans nothing for.</summary>
        public async Task<string> FingerprintAsync(int period)
        {
            var index = await ReleaseAsync();
            var read = new RenewalInputsRead("US.PAT.GRANTED", Grant, Right, index.Key.ContentHash, (await FactsNowAsync()).Facts, _world.TrustedRenewals());
            var plan = new OutcomePlan
            {
                SchemaVersion = OutcomePlan.SupportedSchemaVersion,
                Source = Executed!.Source,
                AsOf = Executed.AsOf,
                EngineVersion = "test",
                CalendarVersions = [],
                Intents = [Executed.Intents.OfType<CreateTaskIntent>().First() with { MemberKey = $"period:{period}/due" }],
                Diagnostics = [],
            };
            return RenewalInputsReader.Of(plan, recordedFact: null, read, _ => SlotOf(index), (_, _) => null)!.Periods.Single().Fingerprint!;
        }

        /// <summary>The slot of the rule that plans the right's periods.</summary>
        public static string SlotOf(Spaarke.Rules.Bundles.CompiledRuleIndex index) => index.Content.Rules.First(r => r.Document.RuleKey == RuleKey).Document.Slot;

        /// <summary>The release in force.</summary>
        public async Task<Spaarke.Rules.Bundles.CompiledRuleIndex> ReleaseAsync() =>
            (await _rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None)).Index!;

        /// <summary>What a check pass of <paramref name="period"/> is planned from.</summary>
        public Task<FactSnapshot?> CheckPassFactsAsync(Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot facts, int period = 1) =>
            _inputs.CheckPassFactsAsync(facts, Right, period, CancellationToken.None);

        /// <summary>The real executor over the run's plan with another rule's intents around it: a notice before the period, a Task and a notice after.</summary>
        public Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
        {
            request = Request(request);
            Requested = request;
            if (request.Plan.Intents.Count == 0)
                return _executor.ExecuteAsync(request, ct); // no intent to take the other rule's from
            var due = request.Plan.Intents.OfType<CreateTaskIntent>().First(i => i.MemberKey is DueMember or SecondDueMember or ThirdDueMember);
            var rule = due.Rule with { RuleKey = "OTHER-RULE" };
            var trace = due.Trace with { Rule = rule };
            var action = request.ActionEventId.ToString("D");
            NotifyIntent Notice(string member) => new()
            {
                IntentId = IntentId.Compute(action, rule, IntentKind.Notify, member),
                MemberKey = member,
                Gate = ContentGate.Auto,
                Trace = trace,
                Template = "NOTICE_FINAL",
                RecipientRole = NoticeWorld.Role,
                Channel = RuleNotifyChannel.InApp,
            };
            var task = due with
            {
                MemberKey = OtherMember,
                IntentId = IntentId.Compute(action, rule, IntentKind.CreateTask, OtherMember),
                Trace = trace,
                Alternative = null,
            };
            IReadOnlyList<PlanIntent> all = [Notice("notice-before"), .. request.Plan.Intents, task, Notice("notice-after")];
            Executed = request.Plan with { Intents = all.Where(Keeps).ToList() };
            return _executor.ExecuteAsync(request with { Plan = Executed }, ct);
        }
    }

    /// <summary>The Dataverse the real <see cref="NotifyHandler"/> sees: a matter with one person in the role, and the outbox.</summary>
    private sealed class NoticeWorld
    {
        public const string Role = "assignedAttorney1";
        private const string RoleColumn = "sprk_assignedattorney1";
        private static readonly Guid Matter = Guid.NewGuid();
        private static readonly Guid Contact = Guid.NewGuid();
        private static readonly Guid User = Guid.NewGuid();

        public List<Entity> Rows { get; } = [];

        public int Pings { get; private set; }

        public NotifyHandler Handler()
        {
            var links = new AssignedAccessTestDoubles.FakeAssignedAccessStore();
            links.UsersByLink[Contact] = [new AssignedLinkCandidate(User, Contact, null, false, 0, null, false)];
            var contacts = new Mock<IContactIdentityStore>();
            contacts.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) => ContactLookup.Of(new ContactBindingRow(id, 0, null, null)));
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

            var dataverse = new Mock<IGenericEntityService>();
            dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => table == "sprk_event"
                    ? new Entity(table, id) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter) }
                    : new Entity(table, id) { [RoleColumn] = new EntityReference("contact", Contact) });
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    var id = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_notificationoutboxid").Values.Single();
                    return new EntityCollection(Rows.Where(r => r.Id == id).ToList());
                });
            dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity e, CancellationToken _) =>
                {
                    Rows.Add(e);
                    return e.Id;
                });

            var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => new Allowing()).BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>();
            return new NotifyHandler(
                dataverse.Object, AssignedAccessTestDoubles.Representation(links, contacts.Object), identities.Object, scopes,
                new OutboxService(dataverse.Object, NullLogger<OutboxService>.Instance), new CountingDelivery(this), NullLogger<NotifyHandler>.Instance,
                GateSettings.None, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        }

        private sealed class Allowing() : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
        {
            public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
                Task.FromResult(NotificationRecipientDecision.Allowed);
        }

        private sealed class CountingDelivery(NoticeWorld world) : SignalRDeliveryService(null, NullLogger<SignalRDeliveryService>.Instance)
        {
            public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
            {
                world.Pings++;
                return Task.CompletedTask;
            }
        }
    }
}
