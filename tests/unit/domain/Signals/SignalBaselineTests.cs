using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Signals;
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
    private const string LiveTypes = """{"name":"litigation","when":[{"code":"sprk_mattertype","in":["LIT"]}]}""";

    private static readonly Guid TypeRowId = Guid.Parse("04100000-0000-4000-8000-0000000000c1");
    private static readonly DateTime Old = new(2026, 9, 20, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Recent = new(2026, 10, 5, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Dictionary<(string, string), string> MatterTypeCode = new() { [("sprk_matter", "sprk_mattertype")] = "sprk_mattertypecode" };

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
        });
        return batch;
    }

    private static Task<SignalBaselineResult> BatchPassAsync(
        Harness h, ImportTriggerPolicy policy, Guid batch, string? cursor = null, int cap = 100, IScheduledJobLease? lease = null,
        Dictionary<(string, string), string>? codes = null) =>
        BaselineOf(h, lease).BaselineBatchAsync(policy, policy.Hash, batch, cursor, cap, codes ?? new());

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

        (await BaselineOf(h).BaselineBatchAsync(MattersAndCommunications, "abc", batch, null, 1, MatterTypeCode)).Reason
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
    public async Task Baseline_ThatLosesItsLease_WritesNothingMore()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        var lease = new ProcessLocalScheduledJobLease();
        h.Sysadmin.FetchFaultOn = table =>
        {
            h.Clock.Advance(TimeSpan.FromHours(1)); // the evaluation outlives the lease, and another holder has it now
            HolderOf(lease).Clear();
            return null;
        };

        var result = await BatchPassAsync(h, MattersAndCommunications, batch, lease: lease);

        result.Outcome.Should().Be(SignalBaselineOutcome.Busy);
        result.Cursor.Should().Be(PolicyCode);
        ShouldHaveWrittenNothing(h);

        static Dictionary<string, string> HolderOf(ProcessLocalScheduledJobLease l) => (Dictionary<string, string>)typeof(ProcessLocalScheduledJobLease)
            .GetField("_holders", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(l)!;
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

        result.Should().BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1 });
        var signal = h.Org.CreatedPayloads.Should().ContainSingle().Subject;
        signal.LogicalName.Should().Be("sprk_signal", "no Work Item and no Decision Record");
        signal.GetAttributeValue<OptionSetValue>("sprk_signalstatus").Value.Should().Be(SignalWriter.SignalStatusResolved);
        signal.GetAttributeValue<OptionSetValue>("sprk_resolutiontype").Value.Should().Be(SignalWriter.ResolutionBaselined);
        signal.GetAttributeValue<DateTime>("sprk_resolvedon").Should().Be(RunAt.UtcDateTime)
            .And.Be(signal.GetAttributeValue<DateTime>("sprk_lastevaluated"), "a later evaluation would read as seen cleared");
        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
        h.Org.DecisionRecordRows.Should().BeEmpty();
        h.Rollup.Calls.Should().BeEmpty();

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

    [Fact]
    public async Task Baseline_Repeated_WritesNothingMore_AlsoForEvidenceDatedInTheFuture()
    {
        foreach (var received in new[] { Old, RunAt.UtcDateTime.AddDays(3) })
        {
            var (h, batch) = WithBatchMatter(live: false, (received, true));
            (await BatchPassAsync(h, MattersAndCommunications, batch)).Baselined.Should().Be(1);
            h.Clock.Advance(TimeSpan.FromMinutes(5));

            (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
                .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed));

            h.Org.Rows.Should().ContainSingle();
        }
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

    [Fact]
    public async Task Baseline_AHitTheWriterRefuses_IsCounted_AndTheOthersAreBaselined()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.WithMatterHit(OtherMatterId);
        h.Ownership.AnswerFor[OtherMatterId] = Ownership.RecordOwnerResolution.Refused(Ownership.RecordOwnerRefusal.NoOwnerSource, "test refusal");
        InBatch(SubjectOf(h, OtherMatterId), batch, live: false);

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1, Refused = 1 });
    }

    [Fact]
    public async Task Baseline_APolicyThisEnvironmentCannotEvaluate_IsPassedOver_AndAnInvalidOneIsNot()
    {
        var (h, batch) = WithBatchMatter(live: false, (Old, true));
        h.Sysadmin.AddPolicy("A-TODO", SignalWriter.LaneDo, true, TodoOverdueBody, "This To Do is past its due date.");
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_duedate") : null;

        (await BatchPassAsync(h, MattersAndCommunications, batch)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1 });

        h.Sysadmin.AddPolicy("B-INVALID", SignalWriter.LaneDo, true, "{}", "x");
        var failed = await BatchPassAsync(h, MattersAndCommunications, batch);
        (failed.Outcome, failed.PolicyCode).Should().Be((SignalBaselineOutcome.Failed, "B-INVALID"));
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
            PolicyCode = PolicyCode, Cursor = PolicyCode,
        });
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData(3, LiveEvents, true, false)]     // live by the policy
    [InlineData(3, NoLiveEvents, true, false)]   // not live, but open and in the future
    [InlineData(0, NoLiveEvents, true, false)]   // due today is not past due
    [InlineData(3, NoLiveEvents, false, true)]   // the policy says the future ones are not live either
    [InlineData(null, NoLiveEvents, true, true)] // no date: nothing in the future
    [InlineData(-1, NoLiveEvents, true, true)]
    [InlineData(-1, LiveEvents, true, true)]     // past due
    public async Task Baseline_InTheDoLane_FollowsTheSubjectAndItsDueDate(int? dueInDays, string liveWhen, bool openFuture, bool baselined)
    {
        DateTime? due = dueInDays is { } days ? RunAt.UtcDateTime.Date.AddDays(days) : null;
        var (h, batch, policy) = WithBatchEvent(due, liveWhen, openFuture);

        var result = await BatchPassAsync(h, policy, batch);

        (result.Baselined, result.WillRaise).Should().Be(baselined ? (1, 0) : (0, 1));
        result.PastDue.Should().BeEquivalentTo(dueInDays < 0 ? new[] { new SignalBaselineItem(EventPolicyCode, "sprk_event", EventId) } : []);
        if (!baselined) return;

        h.Org.CreatedPayloads.Single().GetAttributeValue<DateTime?>("sprk_duedate").Should().Be(due);
        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Should().ContainSingle();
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
        await ReleaseAndRunAsync(h, batch);
        h.Org.Rows.Values.Count(r => r.GetAttributeValue<OptionSetValue>("sprk_signalstatus")!.Value == SignalWriter.SignalStatusOpen).Should().Be(live ? 1 : 0);
        h.Org.Rows.Should().ContainSingle();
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
    [InlineData(" LIT ", true)]
    [InlineData("lit", false)]
    [InlineData("TAX", false)]
    [InlineData("  ", false)]
    [InlineData(null, false)]
    public async Task Baseline_ACodeLookup_IsComparedThroughItsMatchColumn(string? code, bool live)
    {
        var (h, batch, policy) = WithTypedMatter();
        h.Sysadmin.CodeRows.Add(new Entity("sprk_mattertype_ref", TypeRowId) { ["sprk_mattertypecode"] = code });
        h.Sysadmin.CodeRows.Add(new Entity("sprk_mattertype_ref", Guid.NewGuid()) { ["sprk_mattertypecode"] = "LIT" });

        var result = await BatchPassAsync(h, policy, batch, codes: MatterTypeCode);

        (result.Baselined, result.WillRaise).Should().Be(live ? (0, 1) : (1, 0));
        h.Sysadmin.FactReads.Where(q => q.EntityName == "sprk_mattertype_ref").Should().ContainSingle()
            .Which.Criteria.Conditions.Single().Values.Should().Equal(TypeRowId);
    }

    [Fact]
    public async Task Baseline_ALookupThatIsEmpty_IsAMissingCode_AndNeedsNoMatchColumn()
    {
        var (h, batch, policy) = WithTypedMatter();
        SubjectOf(h, MatterId).Attributes.Remove("sprk_mattertype");

        (await BatchPassAsync(h, policy, batch)).Baselined.Should().Be(1);
    }

    [Theory]
    [InlineData("no match column")]
    [InlineData("code row not returned")]
    [InlineData("subject not returned")]
    [InlineData("another type of value")]
    public async Task Baseline_AFactThatCannotBeDetermined_FailsThePolicy(string what)
    {
        var (h, batch, policy) = WithTypedMatter();
        h.Sysadmin.CodeRows.Add(new Entity("sprk_mattertype_ref", TypeRowId) { ["sprk_mattertypecode"] = "TAX" });
        if (what == "code row not returned") h.Sysadmin.FactsWithheld.Add(TypeRowId);
        if (what == "subject not returned") h.Sysadmin.FactsWithheld.Add(MatterId);
        if (what == "another type of value") SubjectOf(h, MatterId)["sprk_mattertype"] = 7;

        var result = await BatchPassAsync(h, policy, batch, codes: what == "no match column" ? null : MatterTypeCode);

        (result.Outcome, result.Reason, result.PolicyCode).Should().Be((SignalBaselineOutcome.Failed, SignalBaseline.PolicyFailed, PolicyCode));
        ShouldHaveWrittenNothing(h);
    }

    private static (Harness H, Guid Batch, ImportTriggerPolicy Policy) WithTypedMatter()
    {
        var policy = TriggerPolicy(("sprk_matter", LiveTypes, true));
        var h = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 95m, "MAT-1");
        var batch = BaseliningBatch(h, policy);
        InBatch(SubjectOf(h, MatterId), batch, live: true);
        SubjectOf(h, MatterId)["sprk_mattertype"] = new EntityReference("sprk_mattertype_ref", TypeRowId);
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

        var calls = new List<SignalBaselineResult>();
        string? cursor = null;
        do
        {
            calls.Add(await BatchPassAsync(h, MattersAndCommunications, batch, cursor, cap: 1));
            cursor = calls[^1].Cursor;
        }
        while (cursor is not null && calls.Count < 10);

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
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1 });
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        (await BaselineOf(h).BaselineRecordAsync("sprk_matter", MatterId)).Should()
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed));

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
            .BeEquivalentTo(new SignalBaselineResult(SignalBaselineOutcome.Completed) { Baselined = 1 }, "the pass is about the one record");

        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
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
    public async Task BaselineRecord_OfATableWithoutTheFlag_IsAnError() =>
        await FluentActions.Awaiting(() => BaselineOf(new Harness()).BaselineRecordAsync("account", Guid.NewGuid())).Should().ThrowAsync<ArgumentException>();
}
