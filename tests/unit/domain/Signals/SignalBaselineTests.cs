using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Domain.Dataverse;
using Xunit;
using Ownership = Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 041, part C2: <see cref="SignalBaseline"/>. A part of the job's test class because the pass runs the real
/// job, evaluator, planner and writer over its fakes.
/// </summary>
public partial class SignalReevaluationJobTests
{
    private const string LiveMatters = """{"name":"open-2026","when":[{"statusIn":["1"]},{"date":"sprk_opendate","onOrAfter":"2026-01-01"}]}""";
    private const string LiveCommunications = """{"name":"recent","when":[{"date":"sprk_receiveddate","onOrAfter":"2026-10-01"}]}""";
    private const string LiveEvents = """{"name":"open","when":[{"statusIn":["659490001"]}]}""";
    private const string NoLiveEvents = """{"name":"other","when":[{"statusIn":["5"]}]}""";
    private const string LiveTypes = """{"liveWhen":[{"name":"litigation","when":[{"code":"sprk_mattertype","in":["LIT","7"]}]}]}""";
    private const string StampedTypes = """{"dontMonitorWhen":[{"name":"watch","when":[{"code":"sprk_mattertype","notIn":["LIT"]}]}]}""";

    private static readonly DateTime Old = new(2026, 9, 20, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Recent = new(2026, 10, 5, 9, 0, 0, DateTimeKind.Utc);

    private static ImportTriggerPolicy TriggerPolicy(params (string Table, string LiveWhen, bool OpenFuture)[] tables) => ImportTriggerPolicy.Parse(
        """
        {"schemaVersion":1,"default":"baseline","columns":{
          "sprk_matter":{"sprk_matterstatus":"status","sprk_mattertype":"code","sprk_opendate":"date"},
          "sprk_communication":{"sprk_receiveddate":"date"},
          "sprk_event":{"statuscode":"status","sprk_duedate":"date"}},"tables":{
        """
        + string.Join(",", tables.Select(t => $$"""
            "{{t.Table}}":{"liveWhen":[{{t.LiveWhen}}]{{(t.OpenFuture ? "" : ",\"openFutureDoLaneLive\":false")}}}
            """)) + "}}");

    private static readonly ImportTriggerPolicy MattersAndCommunications =
        TriggerPolicy(("sprk_matter", LiveMatters, true), ("sprk_communication", LiveCommunications, true));

    private static SignalBaseline BaselineOf(Harness h, IScheduledJobLease? lease = null) => new(
        h.Job, h.Evaluator, h.Sysadmin, new ImportBatchStore(h.Sysadmin, h.Clock, NullLogger<ImportBatchStore>.Instance),
        lease ?? new ProcessLocalScheduledJobLease(), h.Clock, NullLogger<SignalBaseline>.Instance);

    private static Guid BaseliningBatch(Harness h, ImportTriggerPolicy policy, ImportBatchStatus status = ImportBatchStatus.Baselining, string? hash = null)
    {
        var batch = h.Sysadmin.Guard.Batch(status);
        h.Sysadmin.Stub(new Entity(ImportBatchStore.EntityName, batch)
        {
            [ImportBatchStore.StatusColumn] = new OptionSetValue((int)status),
            [ImportBatchStore.TriggerPolicyHashColumn] = hash ?? policy.Hash,
            ["versionnumber"] = 7L,
        });
        return batch;
    }

    /// <summary>One call, without the version and the time it states: <see cref="Baseline_ACall_SaysWhichVersionItRead_AndWhenItBegan"/> reads those.</summary>
    private static async Task<SignalBaselineResult> BatchPassAsync(
        Harness h, ImportTriggerPolicy policy, Guid batch, string? cursor = null, int cap = 100, IScheduledJobLease? lease = null) =>
        await BaselineOf(h, lease).BaselineBatchAsync(policy, policy.Hash, batch, cursor, cap) with { BatchVersion = null, StartedOn = null };

    /// <summary>The calls of one pass, from the start until one names no cursor.</summary>
    private static async Task<List<SignalBaselineResult>> WholePassAsync(Harness h, ImportTriggerPolicy policy, Guid batch, int cap)
    {
        var calls = new List<SignalBaselineResult>();
        do
        {
            calls.Add(await BatchPassAsync(h, policy, batch, calls.LastOrDefault()?.Cursor, cap));
        }
        while (calls[^1].Cursor is not null && calls.Count < 10);
        return calls;
    }

    private static int OpenSignals(Harness h) =>
        h.Org.Rows.Values.Count(r => r.GetAttributeValue<OptionSetValue>("sprk_signalstatus")!.Value == SignalWriter.SignalStatusOpen);

    /// <summary>A lease that expires by the test's clock, as the distributed one does, and that another holder can take.</summary>
    private sealed class ExpiringLease(TimeProvider clock) : IScheduledJobLease
    {
        private readonly object _gate = new();
        private (string Token, DateTimeOffset Until)? _held;
        private int _renewals;

        public bool IsDistributed => true;
        public bool Unavailable { get; set; }
        public int Renewals => Volatile.Read(ref _renewals);

        public void TakeOver() { lock (_gate) _held = ("another", DateTimeOffset.MaxValue); }

        public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken)
        {
            if (Unavailable) throw new ScheduledJobLeaseUnavailableException("The store is down.");
            lock (_gate)
            {
                if (_held is { } held && held.Until > clock.GetUtcNow()) return Task.FromResult(ScheduledJobLeaseGrant.Held);
                _held = (Guid.NewGuid().ToString("N"), clock.GetUtcNow() + duration);
                return Task.FromResult(ScheduledJobLeaseGrant.Granted(_held.Value.Token));
            }
        }

        public Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_held is not { } held || held.Token != token || held.Until <= clock.GetUtcNow()) return Task.FromResult(false);
                _held = (token, clock.GetUtcNow() + duration);
            }

            Interlocked.Increment(ref _renewals);
            return Task.FromResult(true);
        }

        public Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_held?.Token == token) _held = null;
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Moves the clock on by <paramref name="step"/> until <paramref name="reached"/>. The renewals run beside the pass, so each step
    /// gives them a moment.</summary>
    private static void AdvanceUntil(Harness h, TimeSpan step, Func<bool> reached)
    {
        for (var i = 0; i < 20; i++)
        {
            Thread.Sleep(10); // the next renewal is waiting for the clock by now
            h.Clock.Advance(step);
            if (SpinWait.SpinUntil(reached, TimeSpan.FromSeconds(1))) return;
        }

        throw new InvalidOperationException("The renewals did not do what the test waits for.");
    }

    private static readonly TimeSpan RenewalStep = SignalBaseline.LeaseDuration / 3;

    private static void LoseLease(Harness h, ExpiringLease lease)
    {
        lease.TakeOver();
        AdvanceUntil(h, RenewalStep, () => h.Sysadmin.LastFetchToken.IsCancellationRequested);
    }

    private static async Task ReleaseAndRunAsync(Harness h, Guid batch)
    {
        h.Sysadmin.Guard.SetStatus(batch, ImportBatchStatus.Released);
        h.Clock.Advance(TimeSpan.FromDays(1));
        (await h.RunAsync()).Success.Should().BeTrue();
    }

    /// <summary>A matter of the batch (live by the policy when <paramref name="live"/>) with the communications given.</summary>
    private static (Harness H, Guid Batch) WithBatchMatter(bool live, params (DateTime? Received, bool InBatch)[] communications)
    {
        var h = new Harness().WithPathBPolicy();
        var batch = BaseliningBatch(h, MattersAndCommunications);
        h.WithMatterHit(MatterId);
        InBatch(SubjectOf(h, MatterId), batch, live);
        h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        foreach (var (received, inBatch) in communications) AddCommunication(h, MatterId, received, inBatch ? batch : null);
        return (h, batch);
    }

    private static void InBatch(Entity matter, Guid batch, bool live)
    {
        matter[SignalGuardTerms.BatchColumn] = BatchRef(batch);
        matter["sprk_matterstatus"] = new OptionSetValue(live ? 1 : 2);
        matter["sprk_opendate"] = new DateTime(2026, 3, 1);
    }

    private static Entity AddCommunication(Harness h, Guid matter, DateTime? received, Guid? batch)
    {
        var row = new Entity("sprk_communication", Guid.NewGuid()) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter) };
        if (received is { } date) row["sprk_receiveddate"] = date;
        if (batch is { } id) row[SignalGuardTerms.BatchColumn] = BatchRef(id);
        h.Sysadmin.WitnessRows["sprk_communication"].Add(row);
        h.Sysadmin.Stub(row);
        return row;
    }

    /// <summary>An open event of the batch, evaluated by a Do policy.</summary>
    private static (Harness H, Guid Batch, ImportTriggerPolicy Policy) WithBatchEvent(DateTime? due, string liveWhen, bool openFuture = true)
    {
        var policy = TriggerPolicy(("sprk_event", liveWhen, openFuture));
        var h = WithEvent(source: null);
        var batch = BaseliningBatch(h, policy);
        SubjectOf(h, EventId)[SignalGuardTerms.BatchColumn] = BatchRef(batch);
        if (due is { } date) SubjectOf(h, EventId)["sprk_duedate"] = date;
        return (h, batch, policy);
    }

    // ── The batch during a call ───────────────────────────────────────

    /// <summary>Runs <paramref name="change"/> just before the <paramref name="read"/>-th read of the batch by its id.</summary>
    private static void AtRead(Harness h, int read, Func<Exception?> change)
    {
        var reads = 0;
        h.Sysadmin.RetrieveFaultFor = (table, _) => table == ImportBatchStore.EntityName && ++reads == read ? change() : null;
    }

    private static void ChangeBatch(Harness h, Guid batch, string what) => h.Sysadmin.Stub(new Entity(ImportBatchStore.EntityName, batch)
    {
        [ImportBatchStore.StatusColumn] = new OptionSetValue((int)(what == "status" ? ImportBatchStatus.Failed : ImportBatchStatus.Baselining)),
        [ImportBatchStore.TriggerPolicyHashColumn] = what == "hash" ? "another" : MattersAndCommunications.Hash,
        ["versionnumber"] = what == "version" ? 8L : 7L,
    });

    [Fact]
    public async Task Baseline_ACall_SaysWhichVersionItRead_AndWhenItBegan()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));

        var result = await BaselineOf(h).BaselineBatchAsync(MattersAndCommunications, MattersAndCommunications.Hash, batch, null, 100);

        (result.Outcome, result.BatchVersion, result.StartedOn).Should().Be((SignalBaselineOutcome.Completed, "7", RunAt.UtcDateTime));
    }

    [Theory]
    [InlineData(2, "status")] // before the policy
    [InlineData(2, "hash")]
    [InlineData(2, "version")]
    [InlineData(3, "status")] // before its first write
    [InlineData(3, "hash")]
    [InlineData(3, "version")]
    public async Task Baseline_ABatchThatChangesDuringTheCall_StopsIt_BeforeAnythingIsWritten(int read, string what)
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        AtRead(h, read, () =>
        {
            ChangeBatch(h, batch, what);
            return null;
        });

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Refused, SignalBaseline.BatchChanged) { Cursor = PolicyCode, PolicyCode = PolicyCode });
        ShouldHaveWrittenNothing(h);
    }

    [Fact]
    public async Task Baseline_ABatchThatChangesBetweenTwoGroupsOfWrites_StopsTheCall_WhichSaysHowManyItWrote()
    {
        var (h, batch) = WithNotLiveMatters(refused: [], count: SignalReevaluationJob.BaselineWritesPerCheck + 3);
        AtRead(h, 4, () => // the call, the policy, the first group; now the second
        {
            ChangeBatch(h, batch, "version");
            return null;
        });

        (await BatchPassAsync(h, MattersAndCommunications, batch, cap: 1000)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Refused, SignalBaseline.BatchChanged)
            {
                Baselined = SignalReevaluationJob.BaselineWritesPerCheck,
                Cursor = PolicyCode,
                PolicyCode = PolicyCode,
            });
        h.Org.Rows.Should().HaveCount(SignalReevaluationJob.BaselineWritesPerCheck);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Baseline_ABatchThatCannotBeReadDuringTheCall_IsAFailure_AndNoChange(int read)
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        AtRead(h, read, () => new TimeoutException("Dataverse timed out."));

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed) { Cursor = PolicyCode, PolicyCode = PolicyCode });
        ShouldHaveWrittenNothing(h);
    }

    [Fact]
    public async Task BaselineRecord_ReadsNoBatchToKnowWhetherItMayWrite()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        var reads = 0;
        h.Sysadmin.RetrieveFaultFor = (table, _) =>
        {
            if (table == ImportBatchStore.EntityName) reads++;
            return null;
        };

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Baselined.Should().Be(1);

        reads.Should().Be(0);
    }

    // ── Live hits that an earlier pass left baselined ─────────────────

    private static SignalBaselineItem Leftover(Guid id) => new(PolicyCode, "sprk_matter", id);

    /// <summary>A communication dated after the baseline, before the others, as the query orders them.</summary>
    private static void AddNewest(Harness h, Guid batch)
    {
        AddCommunication(h, MatterId, h.Clock.GetUtcNow().UtcDateTime, batch);
        h.Sysadmin.WitnessRows["sprk_communication"].Reverse();
    }

    /// <summary>A matter that was baselined, and is live for the next call.</summary>
    private static async Task<(Harness H, Guid Batch)> WithALeftoverAsync(params (DateTime? Received, bool InBatch)[] communications)
    {
        var (h, batch) = WithBatchMatter(live: false, communications);
        (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1);
        InBatch(SubjectOf(h, MatterId), batch, live: true);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        return (h, batch);
    }

    [Theory]
    [InlineData("subject of the batch", true)]
    [InlineData("evidence of the batch", true)]
    [InlineData("nothing of the batch", false)]
    public async Task Baseline_ALiveHitThatStandsAsBaselined_IsListed_WhenARowOfItIsOfTheBatch(string what, bool listed)
    {
        var (h, batch) = await WithALeftoverAsync((Recent, what != "nothing of the batch"));
        if (what != "subject of the batch") SubjectOf(h, MatterId).Attributes.Remove(SignalGuardTerms.BatchColumn);
        var written = h.Org.Rows.Count;

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Completed) { LiveButBaselined = listed ? [Leftover(MatterId)] : [] });

        h.Org.Rows.Should().HaveCount(written, "it is listed only");
        await ReleaseAndRunAsync(h, batch);
        OpenSignals(h).Should().Be(0, "nothing raises it");
    }

    [Fact]
    public async Task Baseline_ALiveHitThatRaisesAllTheSame_IsNotListed()
    {
        var (h, batch) = await WithALeftoverAsync((Recent, true));
        AddNewest(h, batch);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 1 });
    }

    [Fact]
    public async Task Baseline_AHitThatIsStillNotLive_IsNotListed()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        await BatchPassAsync(h, MattersAndCommunications, batch);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { StandsBaselined = 1 });
    }

    /// <summary>What the list does not hold: a row that is no hit now, and a row of a policy that is switched off. When it is a hit again later,
    /// the planner treats it as every baselined one: the old evidence raises nothing, evidence dated after the baseline does.</summary>
    [Theory]
    [InlineData("no hit now", false)]
    [InlineData("no hit now", true)]
    [InlineData("policy off", false)]
    [InlineData("policy off", true)]
    public async Task Baseline_ALeftoverThatIsNoHitNow_IsNotListed_AndRaisesLaterOnNewEvidenceOnly(string what, bool newEvidence)
    {
        var (h, batch) = await WithALeftoverAsync((Recent, true));
        var witnesses = h.Sysadmin.WitnessRows["sprk_communication"];
        var own = witnesses.ToList();
        if (what == "no hit now") witnesses.Clear();
        else h.Sysadmin.SetPolicyState(PolicyCode, false);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed));

        if (what == "no hit now") witnesses.AddRange(own);
        else h.Sysadmin.SetPolicyState(PolicyCode, true);
        if (newEvidence) AddNewest(h, batch);
        await ReleaseAndRunAsync(h, batch);
        OpenSignals(h).Should().Be(newEvidence ? 1 : 0);
    }

    // ── What may run ───────────────────────────────────────────────────

    [Theory]
    [InlineData(ImportBatchStatus.Loaded, null, SignalBaseline.BatchNotBaselining)]
    [InlineData(ImportBatchStatus.Released, null, SignalBaseline.BatchNotBaselining)]
    [InlineData(ImportBatchStatus.Baselining, "another", SignalBaseline.TriggerPolicyChanged)]
    [InlineData(ImportBatchStatus.Baselining, "", SignalBaseline.TriggerPolicyChanged)]
    public async Task Baseline_ABatchThatIsNotBaselining_OrHasAnotherPolicy_IsRefused(ImportBatchStatus status, string? stored, string reason)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        var batch = BaseliningBatch(h, MattersAndCommunications, status, stored);

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        result.Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Refused, reason));
        ShouldHaveWrittenNothing(h);
        h.Sysadmin.Fetches.Should().BeEmpty("nothing is evaluated");
    }

    [Fact]
    public async Task Baseline_AHashThatIsNotThePolicysOwn_OrAMissingBatch_IsRefused()
    {
        var h = new Harness();
        var batch = BaseliningBatch(h, MattersAndCommunications, hash: "abc");

        (await BaselineOf(h).BaselineBatchAsync(MattersAndCommunications, "abc", batch, null, 1)).Reason
            .Should().Be(SignalBaseline.TriggerPolicyChanged, "the caller's hash is the stored one, but not this policy's");
        (await BatchPassAsync(h, MattersAndCommunications, Guid.NewGuid())).Reason.Should().Be(SignalBaseline.BatchNotFound);
    }

    [Fact]
    public async Task Baseline_WhileTheNightlyHoldsItsLease_IsBusy_AndTheLeaseIsFreeAfterwards()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        var lease = new ProcessLocalScheduledJobLease();
        var nightly = await lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, null, TimeSpan.FromMinutes(1), default);

        (await BatchPassAsync(h, MattersAndCommunications, batch, lease: lease)).Outcome.Should().Be(SignalBaselineOutcome.Busy);
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        (await BaselineOf(h, lease).BaselineRecordAsync("sprk_matter", MatterId)).Outcome.Should().Be(SignalBaselineOutcome.Busy);
        ShouldHaveWrittenNothing(h);

        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = false;
        await lease.ReleaseAsync(SignalReevaluationJob.JobIdConstant, nightly.Token!, default);
        (await BatchPassAsync(h, MattersAndCommunications, batch, lease: lease)).Baselined.Should().Be(1, "control");
        (await lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, null, TimeSpan.FromMinutes(1), default)).Status
            .Should().Be(ScheduledJobLeaseStatus.Granted);
    }

    [Fact]
    public async Task Baseline_AnEvaluationLongerThanTheLease_KeepsItAndCompletes()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        var lease = new ExpiringLease(h.Clock);
        var others = new List<ScheduledJobLeaseStatus>();
        h.Sysadmin.FetchFaultOn = _ =>
        {
            for (var i = 0; i < 6; i++) // twice the lease's duration
            {
                var before = lease.Renewals;
                AdvanceUntil(h, RenewalStep, () => lease.Renewals > before);
                others.Add(lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, null, RenewalStep, default).Result.Status);
            }

            return null;
        };

        (await BatchPassAsync(h, MattersAndCommunications, batch, lease: lease)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1 });

        others.Should().NotBeEmpty().And.OnlyContain(s => s == ScheduledJobLeaseStatus.HeldElsewhere);
        (await lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, null, RenewalStep, default)).Status
            .Should().Be(ScheduledJobLeaseStatus.Granted, "it is given back");
    }

    [Fact]
    public async Task Baseline_ThatLosesItsLease_WritesNothingMore()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        var lease = new ExpiringLease(h.Clock);
        h.Sysadmin.FetchFaultOn = _ =>
        {
            if (!h.Sysadmin.LastFetchToken.IsCancellationRequested) LoseLease(h, lease);
            return null;
        };

        (await BatchPassAsync(h, MattersAndCommunications, batch, lease: lease)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Busy) { Cursor = PolicyCode, PolicyCode = PolicyCode });

        ShouldHaveWrittenNothing(h);
        (await lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, null, RenewalStep, default)).Status
            .Should().Be(ScheduledJobLeaseStatus.HeldElsewhere, "the lease of the other holder is not released");
    }

    [Fact]
    public async Task Baseline_ThatLosesItsLeaseBetweenTwoWrites_StopsThere_AndTheCallsAddUp()
    {
        var (h, batch) = WithNotLiveMatters(refused: [0], count: 3);
        var lease = new ExpiringLease(h.Clock);
        h.Org.CreateFaultFor = _ =>
        {
            LoseLease(h, lease); // while the first Signal is created
            return null;
        };

        var busy = await BatchPassAsync(h, MattersAndCommunications, batch, lease: lease);
        busy.Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Busy) { Baselined = 1, Cursor = PolicyCode, PolicyCode = PolicyCode },
            "the refused hit is met again, so it is not counted yet");
        h.Org.Rows.Should().ContainSingle();

        h.Org.CreateFaultFor = null;
        (await BatchPassAsync(h, MattersAndCommunications, batch, busy.Cursor)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 2, Refused = 1 });
    }

    [Fact]
    public async Task Baseline_ThatRunsTooLong_Fails()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.FetchFaultOn = _ =>
        {
            if (!h.Sysadmin.LastFetchToken.IsCancellationRequested)
                AdvanceUntil(h, SignalBaseline.MaxDuration, () => h.Sysadmin.LastFetchToken.IsCancellationRequested);
            return null;
        };

        (await BatchPassAsync(h, MattersAndCommunications, batch, lease: new ExpiringLease(h.Clock))).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.RanTooLong) { Cursor = PolicyCode, PolicyCode = PolicyCode });
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData("busy", SignalBaselineOutcome.Busy, null)]
    [InlineData("no lease store", SignalBaselineOutcome.Failed, SignalBaseline.LeaseUnavailable)]
    [InlineData("policies", SignalBaselineOutcome.Failed, SignalBaseline.PoliciesIncomplete)]
    [InlineData("lost first", SignalBaselineOutcome.Busy, null)]
    public async Task Baseline_ThatEndsBeforeItsFirstPolicy_ReturnsTheCursorItWasGiven(string what, SignalBaselineOutcome outcome, string? reason)
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        var lease = new ExpiringLease(h.Clock) { Unavailable = what == "no lease store" };
        if (what == "busy") lease.TakeOver();
        h.Sysadmin.FaultOn = query =>
        {
            if (query.EntityName != "sprk_policy") return null;
            if (what == "policies") return new TimeoutException("Dataverse timed out.");
            if (what != "lost first") return null;
            lease.TakeOver();
            AdvanceUntil(h, RenewalStep, () => h.Sysadmin.LastQueryToken.IsCancellationRequested);
            throw new OperationCanceledException(h.Sysadmin.LastQueryToken);
        };

        (await BatchPassAsync(h, MattersAndCommunications, batch, cursor: "B-RULE", lease: lease)).Should()
            .BeEquivalentTo(new SignalBaselineResult(outcome, reason) { Cursor = "B-RULE" });

        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData(1)] // at the start
    [InlineData(2)] // before the first write
    public async Task Baseline_WhoseReadsAreNotProven_ThrowsAndWritesNothing(int proof)
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.Guard.FlagNotGranted.Add("sprk_matter");
        h.Sysadmin.Guard.During = p => p == proof;

        await FluentActions.Awaiting(() => BatchPassAsync(h, MattersAndCommunications, batch)).Should().ThrowAsync<SignalEvaluationRefusedException>();

        ShouldHaveWrittenNothing(h);
    }

    // ── What it writes ──────────────────────────────────────────────────

    [Fact]
    public async Task Baseline_AHitThatIsNotLive_IsWrittenClosed_AndNeverRaises()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        result.Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1 });
        var signal = h.Org.CreatedPayloads.Should().ContainSingle().Subject;
        signal.LogicalName.Should().Be("sprk_signal", "no Work Item and no Decision Record");
        signal.GetAttributeValue<OptionSetValue>("sprk_signalstatus").Value.Should().Be(SignalWriter.SignalStatusResolved);
        signal.GetAttributeValue<OptionSetValue>("sprk_resolutiontype").Value.Should().Be(SignalWriter.ResolutionBaselined);
        signal.GetAttributeValue<DateTime>("sprk_resolvedon").Should().Be(RunAt.UtcDateTime)
            .And.Be(signal.GetAttributeValue<DateTime>("sprk_lastevaluated"), "a later evaluation would read as seen cleared");
        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
        h.Org.DecisionRecordRows.Should().BeEmpty();

        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Should().ContainSingle();

        AddCommunication(h, MatterId, h.Clock.GetUtcNow().UtcDateTime.AddHours(-1), batch: null);
        h.Sysadmin.WitnessRows["sprk_communication"].Reverse(); // the latest first, as the query orders them
        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.Rows.Should().HaveCount(2, "control: something new raises");
    }

    [Fact]
    public async Task Baseline_AHitThatIsLive_IsLeft_CountedAndRaisesAfterTheRelease()
    {
        var (h, batch) = WithBatchMatter(live: true, (Recent, true));

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        result.Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 1 });
        ShouldHaveWrittenNothing(h);

        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Values.Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("sprk_signalstatus")!.Value.Should().Be(SignalWriter.SignalStatusOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // it is newer than any baseline: written once, and it raises all the same
    public async Task Baseline_Repeated_WritesNothingMore_AlsoForEvidenceDatedInTheFuture(bool future)
    {
        var (h, batch) = WithBatchMatter(live: false, (future ? RunAt.UtcDateTime.AddDays(3) : Old, true));
        var willRaise = future ? 1 : 0;
        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1, WillRaise = willRaise });
        h.Clock.Advance(TimeSpan.FromMinutes(5));

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { StandsBaselined = 1, WillRaise = willRaise });

        h.Org.Rows.Should().ContainSingle();
        await ReleaseAndRunAsync(h, batch);
        OpenSignals(h).Should().Be(willRaise);
    }

    [Fact]
    public async Task Baseline_TheRowsOfAnotherOpenBatch_DoNotCount()
    {
        var (h, own) = WithBatchMatter(live: false, (Old, true));
        var other = BaseliningBatch(h, MattersAndCommunications);
        h.WithMatterHit(OtherMatterId);
        InBatch(SubjectOf(h, OtherMatterId), other, live: false);

        (await BatchPassAsync(h, MattersAndCommunications, own)).Baselined.Should().Be(1);

        h.Org.CreatedPayloads.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_dedupekey").Should().Contain(Lower(MatterId));
        (await BatchPassAsync(h, MattersAndCommunications, other)).Baselined.Should().Be(1, "control: its own pass counts them");
    }

    [Theory]
    [InlineData(21, 20)]  // muted
    [InlineData(3, null)] // in the quiet window after the dismissal
    public async Task Baseline_AMuteOrAQuietWindow_DoesNotHideWhatWouldRaiseLater(int dismissedDaysAgo, int? mutedForDays)
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionDismissed,
            resolvedOn: RunAt.UtcDateTime.AddDays(-dismissedDaysAgo), coreId: MatterId,
            suppressedUntil: mutedForDays is { } days ? RunAt.UtcDateTime.AddDays(days) : null,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1);

        h.Org.Updates.Should().BeEmpty("no stamp is changed");
        h.Org.ConditionalUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(21, 20)]
    [InlineData(3, null)]
    public async Task Baseline_ALiveHitThatIsMutedOrInItsQuietWindow_IsInTheUpperBound(int dismissedDaysAgo, int? mutedForDays)
    {
        var (h, batch) = WithBatchMatter(live: true, (Recent, true));
        h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionDismissed,
            resolvedOn: RunAt.UtcDateTime.AddDays(-dismissedDaysAgo), coreId: MatterId,
            suppressedUntil: mutedForDays is { } days ? RunAt.UtcDateTime.AddDays(days) : null,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 1 });
    }

    [Theory]
    [InlineData(LiveEvents, 1, 0)]   // live: it raises as soon as the writer accepts it
    [InlineData(NoLiveEvents, 0, 1)]
    public async Task Baseline_AHitWithoutAnOwner_IsRefused_OrInTheUpperBoundWhenItIsLive(string liveWhen, int willRaise, int refused)
    {
        var (h, batch, policy) = WithBatchEvent(due: null, liveWhen);
        h.Ownership.AnswerFor[EventId] = Ownership.RecordOwnerResolution.Refused(Ownership.RecordOwnerRefusal.NoOwnerSource, "test refusal");

        (await BatchPassAsync(h, policy, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = willRaise, Refused = refused });
        ShouldHaveWrittenNothing(h);
    }

    [Fact]
    public async Task Baseline_AnOpenSignalOfAnotherCoreRecord_GetsNoSecondEpisode()
    {
        var (h, batch, policy) = WithBatchEvent(due: null, NoLiveEvents);
        h.Org.SeedSignal(Key(EventPolicyCode, "sprk_event", EventId, 1), SignalWriter.SignalStatusOpen, coreId: OtherMatterId,
            policyId: h.Sysadmin.PolicyIdOf(EventPolicyCode), versionId: h.Sysadmin.CurrentVersionOf(EventPolicyCode));

        (await BatchPassAsync(h, policy, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 1 }, "the next run replaces the open one");

        ShouldHaveWrittenNothing(h);
        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Should().HaveCount(2);
        OpenSignals(h).Should().Be(1);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, false, 1, LiveEvents)]
    [InlineData(false, true, 1)] // of another core record as well: one replacement, counted once
    [InlineData(true, false, 0)]
    public async Task Baseline_AnOpenSignalOfAnotherPolicyVersion_IsCountedAsRaising_AndLeftOpen(
        bool currentVersion, bool otherCore, int willRaise, string liveWhen = NoLiveEvents)
    {
        var (h, batch, policy) = WithBatchEvent(due: null, liveWhen);
        var version = currentVersion ? h.Sysadmin.CurrentVersionOf(EventPolicyCode) : Guid.NewGuid();
        h.Org.SeedSignal(Key(EventPolicyCode, "sprk_event", EventId, 1), SignalWriter.SignalStatusOpen, coreId: otherCore ? OtherMatterId : null,
            policyId: h.Sysadmin.PolicyIdOf(EventPolicyCode), versionId: version);

        (await BatchPassAsync(h, policy, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = willRaise });

        ShouldHaveWrittenNothing(h);
        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Should().HaveCount(1 + willRaise, "the next run raises what was counted");
        OpenSignals(h).Should().Be(1);
    }

    [Fact]
    public async Task Baseline_TouchesNoOtherSignalOfThePolicy()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", OtherMatterId, 1), SignalWriter.SignalStatusOpen, coreId: OtherMatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: Guid.NewGuid()); // its condition is over, and its version too

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1);

        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Baseline_AnEpisodeThatAppearsAfterTheRead_IsNotTouched_AndStopsThePass()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Org.CreateFaultFor = _ =>
        {
            if (h.Org.Rows.Count == 0) // an event trigger wrote it meanwhile
            {
                h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusOpen, coreId: MatterId,
                    policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));
            }

            return new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060892), Message = "Duplicate key." });
        };

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        (result.Outcome, result.Baselined).Should().Be((SignalBaselineOutcome.Failed, 0));
        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
    }

    /// <summary>Matters of the batch, none of them live, in the order they are met; those at the places in <paramref name="refused"/> have no
    /// owner.</summary>
    private static (Harness H, Guid Batch) WithNotLiveMatters(int[] refused, int count)
    {
        var h = new Harness().WithPathBPolicy();
        var batch = BaseliningBatch(h, MattersAndCommunications);
        for (var i = 0; i < count; i++)
        {
            var matter = Guid.NewGuid();
            h.WithMatterHit(matter);
            h.Sysadmin.Stub(new Entity("sprk_matter", matter) { ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId) });
            InBatch(SubjectOf(h, matter), batch, live: false);
            if (refused.Contains(i))
            {
                h.Ownership.AnswerFor[matter] = Ownership.RecordOwnerResolution.Refused(Ownership.RecordOwnerRefusal.NoOwnerSource, "test refusal");
            }
        }

        return (h, batch);
    }

    [Theory]
    [InlineData(new[] { 0 }, 2, 1)]       // the refused hit is met first
    [InlineData(new[] { 0, 1, 2 }, 4, 1)] // more refused hits than the cap
    [InlineData(new[] { 1, 2, 3 }, 4, 2)]
    [InlineData(new[] { 0, 1, 2 }, 3, 1)] // nothing else
    public async Task Baseline_HitsTheWriterRefuses_AreCounted_AndDoNotUseUpTheCap(int[] refused, int count, int expectedCalls)
    {
        var (h, batch) = WithNotLiveMatters(refused, count);

        var calls = await WholePassAsync(h, MattersAndCommunications, batch, cap: 1);

        calls.Should().HaveCount(expectedCalls);
        calls[^1].Outcome.Should().Be(SignalBaselineOutcome.Completed);
        (calls.Sum(c => c.Baselined), calls.Sum(c => c.Refused)).Should().Be((count - refused.Length, refused.Length));
        h.Org.Rows.Should().HaveCount(count - refused.Length);
    }

    [Theory]
    [InlineData(LiveEvents)]
    [InlineData(NoLiveEvents)]
    public async Task Baseline_ACoreRecordThatCannotBeRead_IsAFailure_AndNothingIsPlanned(string liveWhen)
    {
        var (h, batch, policy) = WithBatchEvent(due: null, liveWhen);
        h.Sysadmin.RetrieveFaultFor = (table, _) => table == "sprk_event" ? new TimeoutException("Dataverse timed out.") : null;

        (await BatchPassAsync(h, policy, batch)).Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed)
        {
            PolicyCode = EventPolicyCode,
            Cursor = EventPolicyCode,
        });
        h.Org.CreateCalls.Should().Be(0);

        h.Sysadmin.RetrieveFaultFor = null;
        var again = await BatchPassAsync(h, policy, batch);
        (again.Outcome, again.Baselined + again.WillRaise).Should().Be((SignalBaselineOutcome.Completed, 1), "control: the read is answered");
    }

    [Fact]
    public async Task Baseline_ACoreRecordThatCannotBeReadWhenItIsWritten_IsAFailure()
    {
        var (h, batch, policy) = WithBatchEvent(due: null, NoLiveEvents);
        h.Sysadmin.FaultOn = query =>
        {
            // The facts are read after the evaluation and before the first write.
            if (query.ColumnSet.Columns.Contains(SignalGuardTerms.BatchColumn) && !query.ColumnSet.Columns.Contains(SignalGuardTerms.FlagColumn))
                h.Sysadmin.RetrieveFaultFor = (table, _) => table == "sprk_event" ? new TimeoutException("Dataverse timed out.") : null;
            return null;
        };

        (await BatchPassAsync(h, policy, batch)).Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed)
        {
            PolicyCode = EventPolicyCode,
            Cursor = EventPolicyCode,
        });
        h.Sysadmin.FactReads.Should().NotBeEmpty("precondition: it was planned");
        h.Org.CreateCalls.Should().Be(0);
    }

    [Fact]
    public async Task Baseline_ASignalWhoseOwnerCannotBeReadBack_IsCounted_AndThePassStops()
    {
        var (h, batch) = WithNotLiveMatters(refused: [0], count: 3);
        h.Org.RetrieveFault = new TimeoutException("Dataverse timed out.");

        var failed = await BatchPassAsync(h, MattersAndCommunications, batch);
        (failed.Outcome, failed.Baselined, failed.Refused).Should().Be((SignalBaselineOutcome.Failed, 1, 0));

        h.Org.RetrieveFault = null;
        (await BatchPassAsync(h, MattersAndCommunications, batch, failed.Cursor)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 2, Refused = 1 }, "the calls add up");
        h.Org.Rows.Should().HaveCount(2);
    }

    [Fact]
    public async Task Baseline_ASignalThatReadsBackWithAnotherOwner_IsCounted_AndThePassStops()
    {
        var (h, batch) = WithNotLiveMatters(refused: [], count: 3);
        h.Org.OwnerReadBack = new EntityReference("team", Guid.NewGuid());

        var failed = await BatchPassAsync(h, MattersAndCommunications, batch);

        (failed.Outcome, failed.Baselined, failed.Refused).Should().Be((SignalBaselineOutcome.Failed, 1, 0));
        h.Org.Rows.Should().HaveCount(1, "it stops at the first");

        h.Org.OwnerReadBack = null;
        (await BatchPassAsync(h, MattersAndCommunications, batch, failed.Cursor)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 2, StandsBaselined = 3 }, "the calls add up");
    }

    [Fact]
    public async Task Baseline_CancelledWhileAnOwnerIsReadBack_IsACancellation_AndNoFailure()
    {
        var (h, batch) = WithNotLiveMatters(refused: [], count: 3);
        using var caller = new CancellationTokenSource();
        h.Org.CreateFaultFor = _ =>
        {
            caller.Cancel();
            return null;
        };
        h.Org.RetrieveFault = new OperationCanceledException();

        var pass = () => BaselineOf(h, null).BaselineBatchAsync(
            MattersAndCommunications, MattersAndCommunications.Hash, batch, cursor: null, cap: 100, caller.Token);

        await pass.Should().ThrowAsync<OperationCanceledException>();
        h.Org.Rows.Should().HaveCount(1);
    }

    [Fact]
    public async Task Baseline_ReadsTheRecordTypeOfTheCoreRecordsOnce()
    {
        var (h, batch) = WithBatchMatter(live: true, (Recent, true));
        h.WithMatterHit(OtherMatterId);
        InBatch(SubjectOf(h, OtherMatterId), batch, live: true);
        var reads = 0;
        h.Sysadmin.FaultOn = query =>
        {
            if (query.EntityName == "sprk_recordtype_ref" && query.ColumnSet.Columns is ["sprk_recordtype_refid"]) reads++;
            return null;
        };

        (await BatchPassAsync(h, MattersAndCommunications, batch)).WillRaise.Should().Be(2);

        reads.Should().Be(1);
    }

    // ── Which policies ──────────────────────────────────────────────

    [Fact]
    public async Task Baseline_APolicyThisEnvironmentCannotEvaluate_IsPassedOver_AndAnInvalidOneIsNot()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.AddPolicy("A-TODO", SignalWriter.LaneDo, true, TodoOverdueBody, "This To Do is past its due date.");
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_duedate") : null;

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1, PassedOver = ["A-TODO"] });

        h.Sysadmin.AddPolicy("B-INVALID", SignalWriter.LaneDo, true, "{}", "x");
        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed)
            {
                PolicyCode = "B-INVALID",
                Cursor = "B-INVALID",
                PassedOver = ["A-TODO"],
            });
    }

    [Fact]
    public async Task Baseline_APolicyWhoseScopeNoPassEvaluates_IsPassedOver()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.AddPolicy("A-TENANT", SignalWriter.LaneDecide, true, PathBBody, PathBTemplate, tenant: "contoso");
        h.Sysadmin.AddPolicy("B-TODO", SignalWriter.LaneDo, true, TodoOverdueBody, "This To Do is past its due date.");
        h.Sysadmin.SetMatterScope("B-TODO", MatterId); // a matter scope on a rule that is not about matters

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1, PassedOver = ["A-TENANT", "B-TODO"] });
        h.Org.CreatedPayloads.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_dedupekey").Should().StartWith(PolicyCode + "|");
    }

    [Fact]
    public async Task Baseline_APolicyWithoutAVersionInForce_FailsThePass()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.SetCurrentVersionInForceTo(PolicyCode, RunAt.UtcDateTime.AddDays(-1));

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should().BeEquivalentTo(
            new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed) { PolicyCode = PolicyCode, Cursor = PolicyCode });
        ShouldHaveWrittenNothing(h);
    }

    [Fact]
    public async Task Baseline_APolicyLimitedToAMatter_IsBaselinedForThatMatterOnly()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.WithMatterHit(OtherMatterId);
        InBatch(SubjectOf(h, OtherMatterId), batch, live: false);
        h.Sysadmin.SetMatterScope(PolicyCode, MatterId);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1);
        h.Org.Rows.Values.Single().GetAttributeValue<string>("sprk_dedupekey").Should().Be(Key(PolicyCode, "sprk_matter", MatterId, 1));

        h.Sysadmin.SetMatterScope(PolicyCode, null);
        (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1, "control: without the scope the other matter is one too");
    }

    // ── Live ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, true, true, false)]    // one witness of the batch is live
    [InlineData(true, false, true, true)]    // the subject is live, no witness is
    [InlineData(true, false, false, false)]  // a witness outside the batch is live
    [InlineData(false, true, true, true)]    // the subject is not live
    public async Task Baseline_InTheDecideLane_NeedsALiveSubjectAndALiveWitness(bool subjectLive, bool secondRecent, bool secondInBatch, bool baselined)
    {
        var (h, batch) = WithBatchMatter(subjectLive, (Old, true), (secondRecent ? Recent : Old.AddDays(1), secondInBatch));

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        (result.Baselined, result.WillRaise).Should().Be(baselined ? (1, 0) : (0, 1));
    }

    [Fact]
    public async Task Baseline_ASubjectOutsideTheBatch_WhoseWitnessesAreAllOfTheBatchAndNotLive_IsBaselined()
    {
        var (h, batch) = WithBatchMatter(live: true, (Old, true));
        SubjectOf(h, MatterId).Attributes.Remove(SignalGuardTerms.BatchColumn);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1);
    }

    [Fact]
    public async Task Baseline_ReadsEveryPageOfTheWitnesses_ApartFromTheEvidence()
    {
        var (h, batch) = WithBatchMatter(live: true, (Old, true), (Old.AddDays(1), true), (Old.AddDays(2), true), (Recent, true));
        h.Sysadmin.WitnessPageSize = 1;

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 1 }, "the live one is on the last page");

        var run = await h.Evaluator.BeginRunAsync(alsoCounted: batch);
        var every = (await h.Evaluator.EvaluateWithWitnessesAsync(h.PathBPolicy(), null, run, default)).Hits.Should().ContainSingle().Subject;
        every.Witnesses.Should().HaveCount(4).And.OnlyContain(w => w.Table == "sprk_communication" && w.Clause == "all[0]");
        every.Evidence.Count(e => e.Clause == "all[0]").Should().Be(1);
        (await h.Evaluator.EvaluateAsync(h.PathBPolicy(), null, run)).Hits.Single().Witnesses.Should().BeEmpty("only a baseline pass asks for them");
    }

    [Fact]
    public async Task Baseline_AWitnessWithoutADate_IsListedWithNone_AndDecidesNothing()
    {
        const string body = """{"type":"Existence","subject":"sprk_matter","when":{},"all":[{"exists":"sprk_communication","path":"sprk_regardingmatter","filter":{"sprk_receiveddate":{"null":true}}}]}""";
        var h = new Harness();
        h.Sysadmin.AddPolicy(PolicyCode, SignalWriter.LaneDecide, true, body, "A communication has no date.");
        var batch = BaseliningBatch(h, MattersAndCommunications);
        h.WithMatterHit(MatterId);
        InBatch(SubjectOf(h, MatterId), batch, live: true);
        h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        AddCommunication(h, MatterId, received: null, batch);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).WillRaise.Should().Be(1, "the subject alone decides");

        var spec = h.PathBPolicy() with { RuleBody = body, MessageTemplate = "A communication has no date." };
        var evaluation = await h.Evaluator.EvaluateWithWitnessesAsync(spec, null, await h.Evaluator.BeginRunAsync(alsoCounted: batch), default);
        evaluation.Hits.Should().ContainSingle().Which.Witnesses.Should().ContainSingle().Which.Date.Should().BeNull();
    }

    [Fact]
    public async Task Baseline_AWitnessReadThatFails_PlansNothingForThePolicy()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.FetchFaultOn = table => table == "sprk_communication" ? new TimeoutException("Dataverse timed out.") : null;

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        result.Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed)
        {
            PolicyCode = PolicyCode,
            Cursor = PolicyCode,
        });
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData(3, LiveEvents, true, false)]     // live by the policy
    [InlineData(3, NoLiveEvents, true, false)]   // not live, but open and in the future
    [InlineData(0, NoLiveEvents, true, false)]   // due today is not past due
    [InlineData(3, NoLiveEvents, false, true)]   // the policy says the future ones are not live either
    [InlineData(null, NoLiveEvents, true, true)] // no date: nothing in the future
    [InlineData(-1, NoLiveEvents, true, true)]   // past due
    [InlineData(-1, LiveEvents, true, false)]    // past due, but its subject is live
    [InlineData(-1, LiveEvents, false, false)]
    public async Task Baseline_InTheDoLane_FollowsTheSubjectAndItsDueDate(int? dueInDays, string liveWhen, bool openFuture, bool baselined)
    {
        DateTime? due = dueInDays is { } days ? RunAt.UtcDateTime.Date.AddDays(days) : null;
        var (h, batch, policy) = WithBatchEvent(due, liveWhen, openFuture);

        var result = await BatchPassAsync(h, policy, batch);

        (result.Baselined, result.WillRaise).Should().Be(baselined ? (1, 0) : (0, 1));
        result.PastDue.Should().BeEquivalentTo(baselined && dueInDays < 0 ? new[] { new SignalBaselineItem(EventPolicyCode, "sprk_event", EventId) } : []);
        if (baselined) h.Org.CreatedPayloads.Single().GetAttributeValue<DateTime?>("sprk_duedate").Should().Be(due);

        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Should().ContainSingle();
        OpenSignals(h).Should().Be(baselined ? 0 : 1);
    }

    [Fact]
    public async Task Baseline_WithTheDeltaPreset_BaselinesNothing()
    {
        var delta = TriggerPolicyPresets.Delta(MattersAndCommunications.Columns);
        var (h, batch, _) = WithBatchEvent(RunAt.UtcDateTime.Date.AddDays(-30), LiveEvents);
        h.Sysadmin.Stub(new Entity(ImportBatchStore.EntityName, batch) { [ImportBatchStore.TriggerPolicyHashColumn] = delta.Hash });
        h.WithPathBPolicy().WithMatterHit(MatterId);
        InBatch(SubjectOf(h, MatterId), batch, live: false);
        h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        AddCommunication(h, MatterId, Old, batch);

        (await BatchPassAsync(h, delta, batch)).Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 2 });
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData("baselined before", true)]
    [InlineData("open", false)]
    [InlineData("refused", false)]
    [InlineData("baselined before, moved and refused", false)]
    public async Task Baseline_ListsAPastDueItemOnlyWhenItIsBaselined(string what, bool listed)
    {
        var due = RunAt.UtcDateTime.Date.AddDays(-1);
        var (h, batch, policy) = WithBatchEvent(due, NoLiveEvents);
        if (what.StartsWith("baselined before", StringComparison.Ordinal)) (await BatchPassAsync(h, policy, batch)).Baselined.Should().Be(1);
        if (what.EndsWith("moved and refused", StringComparison.Ordinal)) SubjectOf(h, EventId)["sprk_duedate"] = due.AddDays(-1);
        if (what.EndsWith("refused", StringComparison.Ordinal))
        {
            h.Ownership.AnswerFor[EventId] = Ownership.RecordOwnerResolution.Refused(Ownership.RecordOwnerRefusal.NoOwnerSource, "test refusal");
        }

        if (what == "open")
        {
            h.Org.SeedSignal(Key(EventPolicyCode, "sprk_event", EventId, 1), SignalWriter.SignalStatusOpen, due: due,
                policyId: h.Sysadmin.PolicyIdOf(EventPolicyCode), versionId: h.Sysadmin.CurrentVersionOf(EventPolicyCode));
        }

        var result = await BatchPassAsync(h, policy, batch);

        (result.Outcome, result.Baselined).Should().Be((SignalBaselineOutcome.Completed, 0));
        result.PastDue.Should().HaveCount(listed ? 1 : 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Baseline_AThreshold_FollowsTheSubjectAlone(bool live)
    {
        var h = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 95m, "MAT-1");
        var batch = BaseliningBatch(h, MattersAndCommunications);
        InBatch(SubjectOf(h, MatterId), batch, live);

        var result = await BatchPassAsync(h, MattersAndCommunications, batch);

        (result.Baselined, result.WillRaise).Should().Be(live ? (0, 1) : (1, 0));
        h.Rollup.Calls.Should().BeEmpty("a pass recalculates no finance roll-up");
        await ReleaseAndRunAsync(h, batch);
        OpenSignals(h).Should().Be(live ? 1 : 0);
        h.Org.Rows.Should().ContainSingle();
        h.Rollup.Calls.Should().HaveCount(live ? 1 : 0, "control: the run that raises the Signal does");
    }

    [Fact]
    public async Task Baseline_ATableTheTriggerPolicyDoesNotName_IsBaselined()
    {
        var (h, batch, _) = WithBatchEvent(due: null, LiveEvents);
        var policy = ImportTriggerPolicy.Parse("""{"schemaVersion":1,"default":"baseline","columns":{},"tables":{}}""");
        h.Sysadmin.Stub(new Entity(ImportBatchStore.EntityName, batch) { [ImportBatchStore.TriggerPolicyHashColumn] = policy.Hash });

        (await BatchPassAsync(h, policy, batch)).Baselined.Should().Be(1);
    }

    // ── The policy's facts ────────────────────────────────────────────────

    [Theory]
    [InlineData("String", " LIT ", true)]
    [InlineData("Memo", "LIT", true)]
    [InlineData("String", "lit", false)]
    [InlineData("String", "  ", false)]
    [InlineData("Picklist", 7, true)]
    [InlineData("Picklist", 8, false)]
    [InlineData("Picklist", null, false)]
    public async Task Baseline_ACodeOfAChoiceOrAText_IsCompared(string type, object? value, bool live)
    {
        var (h, batch, policy) = WithTypedMatter(LiveTypes, type);
        SubjectOf(h, MatterId)["sprk_mattertype"] = value is int option ? new OptionSetValue(option) : value;

        var result = await BatchPassAsync(h, policy, batch);

        (result.Baselined, result.WillRaise).Should().Be(live ? (0, 1) : (1, 0));
    }

    /// <summary>A lookup that the policy's codeColumns does not name is its id, as in the import. A rule that tests a column the metadata calls a
    /// lookup is then refused before any row is read (the next test).</summary>
    [Theory]
    [InlineData("0c000000-0000-0000-0000-00000000000a", true)]
    [InlineData("0c000000-0000-0000-0000-00000000000b", false)]
    public async Task Baseline_ACodeThatIsALookup_IsComparedByItsId(string id, bool live)
    {
        var (h, batch, policy) = WithTypedMatter(
            """{"liveWhen":[{"name":"type","when":[{"code":"sprk_mattertype","in":["0c000000-0000-0000-0000-00000000000a"]}]}]}""", "String");
        SubjectOf(h, MatterId)["sprk_mattertype"] = new EntityReference("sprk_mattertype_ref", Guid.Parse(id));

        var result = await BatchPassAsync(h, policy, batch);

        (result.Outcome, result.Baselined, result.WillRaise).Should().Be((SignalBaselineOutcome.Completed, live ? 0 : 1, live ? 1 : 0));
    }

    [Theory]
    [InlineData(LiveTypes, "Lookup")]
    [InlineData(LiveTypes, "Customer")]
    [InlineData(LiveTypes, null)]      // the metadata does not say
    [InlineData(LiveTypes, "missing")] // nor does it know the column
    [InlineData(StampedTypes, "Lookup")]
    public async Task Baseline_ARuleThatTestsACodeOnALookupWithoutItsCodeColumn_IsRefused(string rules, string? type)
    {
        var (h, batch, policy) = WithTypedMatter(rules, type);
        SubjectOf(h, MatterId).Attributes.Remove("sprk_mattertype"); // no row says that it is one

        (await BatchPassAsync(h, policy, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Refused, SignalBaseline.CodeColumnNotComparable));

        ShouldHaveWrittenNothing(h);
        h.Sysadmin.Fetches.Should().BeEmpty("nothing is evaluated");
        h.Sysadmin.Guard.Proof.Should().Be(0, "no run begins");
    }

    [Fact]
    public async Task Baseline_ACodeLookupThatNoRuleTests_IsNotRead()
    {
        var (h, batch, policy) = WithTypedMatter("""{"liveWhen":[{"name":"open","when":[{"statusIn":["1"]}]}]}""", "Lookup");
        SubjectOf(h, MatterId)["sprk_mattertype"] = new EntityReference("sprk_mattertype_ref", Guid.NewGuid());

        (await BatchPassAsync(h, policy, batch)).Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = 1 });

        h.Sysadmin.FactReads.Should().ContainSingle().Which.ColumnSet.Columns.Should()
            .BeEquivalentTo(SignalGuardTerms.BatchColumn, "sprk_matterstatus");
    }

    [Theory]
    [InlineData("subject not returned")]
    [InlineData("another type of value")]
    [InlineData("a lookup without an id")]
    public async Task Baseline_AFactThatCannotBeDetermined_FailsThePolicy(string what)
    {
        var (h, batch, policy) = WithTypedMatter(LiveTypes, "String");
        if (what == "subject not returned") h.Sysadmin.FactsWithheld.Add(MatterId);
        if (what == "another type of value") SubjectOf(h, MatterId)["sprk_mattertype"] = new Money(7m);
        if (what == "a lookup without an id") SubjectOf(h, MatterId)["sprk_mattertype"] = new EntityReference("sprk_mattertype_ref");

        var result = await BatchPassAsync(h, policy, batch);

        (result.Outcome, result.Reason, result.PolicyCode).Should().Be((SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed, PolicyCode));
        ShouldHaveWrittenNothing(h);
    }

    public static TheoryData<string> LookupCases => new(ReferenceCodeCase.All.Keys);

    /// <summary>The cases that validation and the bulk writer judge too.</summary>
    [Theory]
    [MemberData(nameof(LookupCases))]
    public async Task Baseline_ACodeOnALookup_IsJudgedByTheTextOfItsRow(string name)
    {
        var lookup = ReferenceCodeCase.All[name];
        var (types, id) = lookup.Arrange();
        var (h, batch, policy) = WithLookupMatter(lookup.PolicyOf("liveWhen"), types, id);

        var result = await BatchPassAsync(h, policy, batch);

        if (lookup.Holds is { } holds)
        {
            (result.Outcome, result.Baselined, result.WillRaise).Should().Be((SignalBaselineOutcome.Completed, holds ? 0 : 1, holds ? 1 : 0));
            return;
        }

        (result.Outcome, result.Reason, result.PolicyCode).Should().Be((SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed, PolicyCode));
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData("no lookup")]
    [InlineData("a lookup to another table")]
    [InlineData("a customer")]
    [InlineData("the match column is a choice")]
    [InlineData("the match column is missing")]
    [InlineData("the table has no state")]
    public async Task Baseline_ACodeColumnThatIsNotWhatThePolicySays_IsRefused(string what)
    {
        var (h, batch, policy) = WithLookupMatter(ReferenceCodeCase.Policy("liveWhen", "in"));
        var (columns, types) = (h.Sysadmin.Guard.Columns, h.Sysadmin.Guard.Types!.Columns);
        const string Match = ReferenceTable.MatchColumn;
        switch (what)
        {
            case "no lookup": columns[TypeLookup] = new(TypeLookup.Column, "Picklist", true, false, null); break;
            case "a lookup to another table": columns[TypeLookup] = ReferenceTable.LookupTo(TypeLookup.Column, "sprk_practicearea_ref"); break;
            case "a customer": columns[TypeLookup] = ReferenceTable.LookupTo(TypeLookup.Column) with { AttributeType = "Customer" }; break;
            case "the match column is a choice": types[Match] = types[Match] with { AttributeType = "Picklist" }; break;
            case "the match column is missing": types.Remove(Match); break;
            default: types.Remove("statecode"); break;
        }

        await IsRefusedAsync(h, policy, batch, SignalBaseline.CodeColumnMismatch);
    }

    [Theory]
    [InlineData("no row", "liveWhen")]
    [InlineData("an inactive row", "liveWhen")]
    [InlineData("an inactive row", "dontMonitorWhen")]
    [InlineData("two rows", "liveWhen")]
    [InlineData("two rows in other letters", "liveWhen")]
    [InlineData("other letters", "liveWhen")]
    public async Task Baseline_ACodeThatIsNotExactlyOneActiveRow_IsRefused(string what, string rules)
    {
        var (h, batch, policy) = WithLookupMatter(ReferenceCodeCase.Policy(rules, "in"));
        var types = h.Sysadmin.Guard.Types!;
        switch (what)
        {
            case "no row": types.Change("Patent", "Another"); break;
            case "an inactive row": types.Change("Patent", "Patent", active: false); break;
            case "two rows": types.Add("Patent"); break;
            case "two rows in other letters": types.Add("PATENT"); break;
            default: types.Change("Patent", "PATENT"); break;
        }

        await IsRefusedAsync(h, policy, batch, SignalBaseline.CodeNotResolved);
    }

    /// <summary>Every call asks again: the row may have changed since the call before.</summary>
    [Fact]
    public async Task Baseline_ACodeWhoseRowIsSwitchedOffBetweenTwoCalls_IsRefusedInTheSecond()
    {
        var (h, batch, policy) = WithLookupMatter(ReferenceCodeCase.Policy("liveWhen", "in"));
        h.Sysadmin.AddPolicy("A-FIRST", SignalWriter.LaneDecide, true, PathBBody, PathBTemplate);
        (await BatchPassAsync(h, policy, batch)).Outcome.Should().Be(SignalBaselineOutcome.Completed);
        h.Sysadmin.Guard.Types!.Change("Patent", "Patent", active: false);

        (await BatchPassAsync(h, policy, batch, cursor: PolicyCode)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Refused, SignalBaseline.CodeNotResolved));
    }

    /// <summary>A field-secured column that a live rule tests needs its proof, or the pass is refused: a lookup, a status, a date, and the
    /// match column of a reference table.</summary>
    [Theory]
    [InlineData("sprk_matter", "sprk_mattertype", null)]
    [InlineData("sprk_matter", "sprk_matterstatus", null)]
    [InlineData("sprk_matter", "sprk_opendate", null)]
    [InlineData("sprk_matter", "sprk_opendate", "not stated")]
    [InlineData("sprk_matter", "sprk_opendate", "missing")]
    [InlineData("sprk_mattertype_ref", "sprk_code", null)]
    public async Task Baseline_ASecuredColumnOfALiveRule_NeedsItsProof(string table, string column, string? metadata)
    {
        var (h, batch, policy) = WithLookupMatter(EveryKind);
        var guard = h.Sysadmin.Guard;
        if (table == ReferenceTable.Name)
        {
            guard.Types!.Columns[column] = guard.Types.Columns[column] with { IsSecured = true };
        }
        else if (metadata == "missing")
        {
            guard.ColumnTypes.Remove((table, column));
        }
        else
        {
            var known = guard.Columns.GetValueOrDefault((table, column)) ?? new(column, guard.ColumnTypes[(table, column)], true, false, null);
            guard.Columns[(table, column)] = known with { IsSecured = metadata is null ? true : null };
        }

        await IsRefusedAsync(h, policy, batch, SignalBaseline.PolicyColumnNotProven);
        guard.AdministratorReads.Should().Be(0);

        guard.Granted.Add((table == "sprk_matter" ? "sprk_communication" : "sprk_matter", column));
        await IsRefusedAsync(h, policy, batch, SignalBaseline.PolicyColumnNotProven); // a grant on a column of that name elsewhere

        guard.Granted.Add((table, column));
        (await BatchPassAsync(h, policy, batch)).Outcome.Should().Be(SignalBaselineOutcome.Completed);
    }

    [Fact]
    public async Task Baseline_AProofThatCannotBeRead_IsRefused()
    {
        var (h, batch, policy) = WithLookupMatter(EveryKind);
        h.Sysadmin.Guard.Columns[("sprk_matter", "sprk_opendate")] = new("sprk_opendate", "DateTime", true, true, null);
        h.Sysadmin.Guard.PermissionFault = new TimeoutException("Dataverse timed out.");

        await IsRefusedAsync(h, policy, batch, SignalBaseline.PolicyColumnNotProven);
    }

    /// <summary>The pass reads what a live rule tests, so a secured column of another rule needs no proof.</summary>
    [Fact]
    public async Task Baseline_ASecuredColumnThatOnlyAStampRuleTests_NeedsNoProof()
    {
        var (h, batch, policy) = WithLookupMatter(ReferenceCodeCase.Policy("dontMonitorWhen", "in"));
        h.Sysadmin.Guard.Columns[TypeLookup] = ReferenceTable.LookupTo(TypeLookup.Column) with { IsSecured = true };

        (await BatchPassAsync(h, policy, batch)).Outcome.Should().Be(SignalBaselineOutcome.Completed);
    }

    private static readonly (string Table, string Column) TypeLookup = (ReferenceCodeCase.Table, ReferenceCodeCase.Column);

    private static readonly ImportTriggerPolicy EveryKind = ImportTriggerPolicy.Parse(
        """
        {"schemaVersion":1,"default":"baseline",
         "codeColumns":{"sprk_matter":{"sprk_mattertype":{"column":"sprk_code","table":"sprk_mattertype_ref"}}},
         "columns":{"sprk_matter":{"sprk_matterstatus":"status","sprk_mattertype":"code","sprk_opendate":"date"}},
         "tables":{"sprk_matter":{"liveWhen":[{"name":"r","when":[{"statusIn":["1"]},{"code":"sprk_mattertype","in":["Patent"]},{"date":"sprk_opendate","onOrAfter":"2026-01-01"}]}]}}}
        """);

    private static async Task IsRefusedAsync(Harness h, ImportTriggerPolicy policy, Guid batch, string reason)
    {
        var evaluated = h.Sysadmin.Fetches.Count;

        (await BatchPassAsync(h, policy, batch)).Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Refused, reason));

        ShouldHaveWrittenNothing(h);
        h.Sysadmin.Fetches.Should().HaveCount(evaluated, "nothing is evaluated");
        h.Sysadmin.FactReads.Should().BeEmpty();
    }

    /// <summary>A matter of the batch whose type is a lookup; without <paramref name="types"/> it is an active row, Patent.</summary>
    private static (Harness H, Guid Batch, ImportTriggerPolicy Policy) WithLookupMatter(ImportTriggerPolicy policy, ReferenceTable? types = null, Guid? type = null)
    {
        if (types is null)
        {
            types = new ReferenceTable();
            type = types.Add("Patent");
        }

        var h = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 95m, "MAT-1");
        h.Sysadmin.Guard.Types = types;
        h.Sysadmin.Guard.Columns[TypeLookup] = ReferenceTable.LookupTo(TypeLookup.Column);
        var batch = BaseliningBatch(h, policy);
        InBatch(SubjectOf(h, MatterId), batch, live: true);
        if (type is { } id) SubjectOf(h, MatterId)[TypeLookup.Column] = new EntityReference(ReferenceTable.Name, id);
        return (h, batch, policy);
    }

    /// <summary>A batch whose policy has the rules given for matters, and whose matter type column has the type given.</summary>
    private static (Harness H, Guid Batch, ImportTriggerPolicy Policy) WithTypedMatter(string rules, string? type)
    {
        var policy = ImportTriggerPolicy.Parse($$"""
            {"schemaVersion":1,"default":"baseline",
             "columns":{"sprk_matter":{"sprk_matterstatus":"status","sprk_mattertype":"code"} },"tables":{"sprk_matter":{{rules}} } }
            """);
        var h = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 95m, "MAT-1");
        var types = h.Sysadmin.Guard.ColumnTypes;
        if (type == "missing") types.Remove(("sprk_matter", "sprk_mattertype"));
        else types[("sprk_matter", "sprk_mattertype")] = type;
        var batch = BaseliningBatch(h, policy);
        InBatch(SubjectOf(h, MatterId), batch, live: true);
        return (h, batch, policy);
    }

    // ── The cursor ────────────────────────────────────────────────────

    [Fact]
    public async Task Baseline_StopsAtTheCap_AndGoesOnFromTheCursor()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.AddPolicy("B-RULE", SignalWriter.LaneDecide, true, PathBBody, PathBTemplate);
        h.Sysadmin.AddPolicy("A-DISABLED", SignalWriter.LaneDecide, false, PathBBody, PathBTemplate);
        h.WithMatterHit(OtherMatterId);
        InBatch(SubjectOf(h, OtherMatterId), batch, live: false);

        var calls = await WholePassAsync(h, MattersAndCommunications, batch, cap: 1);

        calls.Select(c => (c.Outcome, c.Baselined, c.Cursor)).Should().Equal(
            (SignalBaselineOutcome.More, 1, "B-RULE"),
            (SignalBaselineOutcome.More, 1, PolicyCode),
            (SignalBaselineOutcome.More, 1, PolicyCode),
            (SignalBaselineOutcome.Completed, 1, null));
        h.Org.Rows.Values.Select(r => r.GetAttributeValue<string>("sprk_dedupekey")).Should().BeEquivalentTo(
            Key("B-RULE", "sprk_matter", MatterId, 1), Key("B-RULE", "sprk_matter", OtherMatterId, 1),
            Key(PolicyCode, "sprk_matter", MatterId, 1), Key(PolicyCode, "sprk_matter", OtherMatterId, 1));
    }

    [Fact]
    public async Task Baseline_AWriteThatFails_StopsThePass_AndTheNextOneFinishesIt()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Org.CreateFaultFor = _ => new TimeoutException("Dataverse timed out.");

        var failed = await BatchPassAsync(h, MattersAndCommunications, batch);
        (failed.Outcome, failed.Baselined, failed.Cursor).Should().Be((SignalBaselineOutcome.Failed, 0, PolicyCode));

        h.Org.CreateFaultFor = null;
        (await BatchPassAsync(h, MattersAndCommunications, batch, failed.Cursor)).Baselined.Should().Be(1);
    }

    // ── One record ────────────────────────────────────────────────────

    private static async Task ClearFlagAndRunAsync(Harness h, Entity record)
    {
        record[SignalGuardTerms.FlagColumn] = false;
        h.Clock.Advance(TimeSpan.FromDays(1));
        (await h.RunAsync()).Success.Should().BeTrue();
    }

    [Fact]
    public async Task BaselineRecord_ASubject_IsBaselined_KeepsItsFlag_AndASecondRunChangesNothing()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.WithMatterHit(OtherMatterId); // another flagged matter: its flag holds
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        SubjectOf(h, OtherMatterId)[SignalGuardTerms.FlagColumn] = true;

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1 });
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { StandsBaselined = 1 });

        h.Org.Rows.Values.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_dedupekey").Should().Be(Key(PolicyCode, "sprk_matter", MatterId, 1));
        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn].Should().Be(true);

        await ClearFlagAndRunAsync(h, SubjectOf(h, MatterId));
        h.Org.Rows.Should().ContainSingle();
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("counts", false)] // it holds the condition: the subject is live already
    [InlineData("flagged", true)] // the exception is for the one record
    public async Task BaselineRecord_ARelatedRow_BaselinesTheSubjectItAloneMakesTrue(string another, bool baselined)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        var flagged = AddCommunication(h, MatterId, Recent, batch: null);
        flagged[SignalGuardTerms.FlagColumn] = true;
        if (another != "none") AddCommunication(h, MatterId, Old, batch: null)[SignalGuardTerms.FlagColumn] = another == "flagged";

        var result = await BaselineOf(h).BaselineRecordAsync("sprk_communication", flagged.Id);

        (result.Baselined, result.WillRaise).Should().Be(baselined ? (1, 0) : (0, 1));
        if (!baselined) return;
        await ClearFlagAndRunAsync(h, flagged);
        h.Org.Rows.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task BaselineRecord_ABudgetRevisionBesideALiveOne_LeavesAnOlderBaselinedSignalUncounted(bool liveOne, int stands)
    {
        const string body = """{"type":"Existence","subject":"sprk_matter","when":{},"all":[{"exists":"sprk_budgetrevision","path":"sprk_matter","filter":{"sprk_revisedon":{">=":"now-30d"}}}]}""";
        var h = new Harness().WithMatterHit(MatterId);
        h.Sysadmin.AddPolicy(PolicyCode, SignalWriter.LaneDecide, true, body, "A budget was revised.");
        Entity Revision(bool flagged) => new("sprk_budgetrevision", Guid.NewGuid())
        {
            ["sprk_matter"] = new EntityReference("sprk_matter", MatterId),
            ["sprk_revisedon"] = Old,
            [SignalGuardTerms.FlagColumn] = flagged,
        };
        var revision = Revision(flagged: true);
        h.Sysadmin.Stub(revision);
        h.Sysadmin.WitnessRows["sprk_budgetrevision"] = liveOne ? [revision, Revision(flagged: false)] : [revision];
        h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionBaselined,
            coreId: MatterId, policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));

        var result = await BaselineOf(h).BaselineRecordAsync("sprk_budgetrevision", revision.Id);

        (result.Outcome, result.Baselined, result.StandsBaselined).Should().Be((SignalBaselineOutcome.Completed, 0, stands));
    }

    [Fact]
    public async Task BaselineRecord_RunTwiceAroundAConfirmation_ReportsTheSameNumberStanding()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        AddCommunication(h, MatterId, RunAt.UtcDateTime.AddDays(2), batch: null); // dated in the future: it can raise, so a person confirms
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;

        var first = await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId);
        var second = await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId);

        (first.Baselined, first.StandsBaselined, first.WillRaise).Should().Be((1, 1, 1));
        (second.Baselined, second.StandsBaselined, second.WillRaise).Should().Be((0, 1, 1));
    }

    [Fact]
    public async Task BaselineRecord_ABaselinedConditionThatNoLongerHolds_IsNotCounted()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).StandsBaselined.Should().Be(1);

        h.Sysadmin.WitnessRows["sprk_communication"].Clear();

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed));
    }

    [Fact]
    public async Task BaselineRecord_LeavesTheSignalsOfOtherSubjectsAlone()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", OtherMatterId, 1), SignalWriter.SignalStatusOpen, coreId: OtherMatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: Guid.NewGuid());
        var third = Guid.NewGuid();
        h.WithMatterHit(third); // raises on its own

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, StandsBaselined = 1 }, "the pass is about the one record");

        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the record is outside the matter the policy is limited to
    public async Task BaselineRecord_KeepsToThePolicysMatter(bool own)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId).WithMatterHit(OtherMatterId);
        h.Sysadmin.SetMatterScope(PolicyCode, own ? MatterId : OtherMatterId);
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Baselined.Should().Be(own ? 1 : 0);

        h.Org.Rows.Values.Select(r => r.GetAttributeValue<string>("sprk_dedupekey")).Should()
            .BeEquivalentTo(own ? new[] { Key(PolicyCode, "sprk_matter", MatterId, 1) } : []);
    }

    [Fact]
    public async Task BaselineRecord_OfABatchThatHasNotEnded_StaysOut()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        SubjectOf(h, MatterId)[SignalGuardTerms.BatchColumn] = BatchRef(h.Sysadmin.Guard.Batch(ImportBatchStatus.Loaded));

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed));

        ShouldHaveWrittenNothing(h);
    }

    [Fact]
    public async Task BaselineRecord_ThatIsNotFlagged_IsLeftToRaise()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed));
        ShouldHaveWrittenNothing(h);

        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.CreatedPayloads.Should().ContainSingle();
    }

    [Fact]
    public async Task BaselineRecord_ThatTheReadDoesNotReturn_IsFailed_AndWritesNothing()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);

        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", Guid.NewGuid())).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Failed, "record_not_returned"));

        ShouldHaveWrittenNothing(h);
        h.Sysadmin.Fetches.Should().BeEmpty("no policy is evaluated");
    }

    [Fact]
    public async Task BaselineRecord_OfATableWithoutTheFlag_IsAnError() =>
        await FluentActions.Awaiting(() => BaselineOf(new Harness()).BaselineRecordAsync("account", Guid.NewGuid())).Should().ThrowAsync<ArgumentException>();
}
