using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-intake-pipeline-r1 task 017: the intake approval policy evaluated by the REAL job, evaluator and writer over the
/// <see cref="Harness"/> seams. A request awaiting approval raises exactly one Decide-lane Signal about the request itself (its own core
/// record), owned by the team the ownership resolver answers; a second pass (the trigger redelivered, or the nightly backstop) raises no
/// second Signal.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/unit/domain/**</c>). The harness's fake does not apply option-set conditions, so the
/// stage filter itself (<c>sprk_intakestage eq 100000003</c>, which an inquiry's empty stage never meets) is pinned on the compiled
/// FetchXML in <c>IntakeApprovalPolicyDefinitionTests</c>.</remarks>
public partial class SignalReevaluationJobTests
{
    private static readonly Guid IntakeRequestId = Guid.Parse("01700000-0000-4000-8000-0000000000e1");
    private static readonly Guid IntakeRequestOwningTeamId = Guid.Parse("01700000-0000-4000-8000-0000000000e2");
    private const string IntakePolicyCode = "POL-INTAKE-APPROVAL";
    private const string IntakeBody = """{"type":"Existence","subject":"sprk_servicerequest","when":{"sprk_intakestage":100000003},"all":[]}""";

    [Fact]
    public async Task Run_IntakeApprovalPolicy_RaisesOneDecideSignalAboutTheRequest_AndASecondPassRaisesNoSecond_017()
    {
        var h = new Harness();
        h.Sysadmin.AddPolicy(IntakePolicyCode, SignalWriter.LaneDecide, true, IntakeBody, "This intake request is awaiting approval.");
        h.Sysadmin.SubjectRows["sprk_servicerequest"] = new List<Entity>
        {
            new("sprk_servicerequest", IntakeRequestId)
            {
                ["sprk_servicerequestid"] = IntakeRequestId,
                ["sprk_intakestage"] = new OptionSetValue(100000003),
                ["ownerid"] = new EntityReference("team", IntakeRequestOwningTeamId),
            },
        };

        var first = await h.RunAsync();

        first.Success.Should().BeTrue();
        var created = h.Org.CreatedPayloads.Should().ContainSingle().Subject;
        created.GetAttributeValue<OptionSetValue>("sprk_lane").Value.Should().Be(SignalWriter.LaneDecide);
        created.GetAttributeValue<EntityReference>("sprk_regardingservicerequest").Id.Should().Be(IntakeRequestId);
        created.GetAttributeValue<string>("sprk_corerecordid").Should().Be(Lower(IntakeRequestId), "the request is its own core record");
        // The owner is the ownership resolver's answer (D-129/D-130: the core record's business-unit default team), NOT the request's own
        // owning team, which the approval's membership check reads. The two differ when a request is owned by another team: an open
        // question in the task notes, pinned here so a change to either side is seen.
        created.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(new EntityReference("team", DefaultTeamId));
        DefaultTeamId.Should().NotBe(IntakeRequestOwningTeamId);
        created.GetAttributeValue<string>("sprk_dedupekey").Should().Be($"{IntakePolicyCode}|sprk_servicerequest|{Lower(IntakeRequestId)}|1");

        h.Org.ResetCounts();
        var second = await h.RunAsync();

        second.Success.Should().BeTrue();
        h.Org.CreateCalls.Should().Be(0, "the open Signal is found by its dedupe key; no second Signal");
    }

    // ── Owner 2026-12-11: the approval Work Item cites the review it approves (context evidence carried by the trigger) ─────────────

    private static readonly Guid IntakeRunId = Guid.Parse("01700000-0000-4000-8000-0000000000e3");
    private static readonly Guid IntakeOutputDocumentId = Guid.Parse("01700000-0000-4000-8000-0000000000e4");

    private static Harness IntakeAwaitingApprovalHarness()
    {
        var h = new Harness();
        h.Sysadmin.AddPolicy(IntakePolicyCode, SignalWriter.LaneDecide, true, IntakeBody, "This intake request is awaiting approval.");
        h.Sysadmin.SubjectRows["sprk_servicerequest"] = new List<Entity>
        {
            new("sprk_servicerequest", IntakeRequestId)
            {
                ["sprk_servicerequestid"] = IntakeRequestId,
                ["sprk_intakestage"] = new OptionSetValue(100000003),
                ["ownerid"] = new EntityReference("team", IntakeRequestOwningTeamId),
            },
        };
        return h;
    }

    /// <summary>The job the REAL <see cref="SignalEvaluationTrigger"/> queues, captured at the queue boundary (so the payload is the
    /// serializer's own, not a hand-written copy).</summary>
    private static async Task<JobContract> QueuedIntakeTriggerAsync(IReadOnlyList<SignalEvidenceRef>? context)
    {
        JobContract? queued = null;
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Loose,
            Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions { QueueName = "sdap-jobs" }),
            NullLogger<JobSubmissionService>.Instance,
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, CancellationToken _) => queued = job)
            .Returns(Task.CompletedTask);
        var trigger = new SignalEvaluationTrigger(jobs.Object, NullLogger<SignalEvaluationTrigger>.Instance);
        var ok = context is null
            ? await trigger.EnqueueAsync(SignalTriggerKind.IntakeAwaitingApproval, "sprk_servicerequest", IntakeRequestId, IntakeRunId)
            : await trigger.EnqueueWithContextAsync(SignalTriggerKind.IntakeAwaitingApproval, "sprk_servicerequest", IntakeRequestId, IntakeRunId, context, IntakePolicyCode);
        ok.Should().BeTrue();
        return queued!;
    }

    private static JsonElement[] StoredEvidence(Entity created) =>
        JsonDocument.Parse(created.GetAttributeValue<string>("sprk_evidencerefs")).RootElement.EnumerateArray().ToArray();

    [Fact]
    public async Task IntakeApprovalTrigger_WithContext_WritesTheLinesOnTheSignal_AsContextLines_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        var job = await QueuedIntakeTriggerAsync(
        [
            // A raiser that claims a clause still writes a CONTEXT line: a payload line never reads as a tested witness.
            new SignalEvidenceRef("document", $"sprk_document:{IntakeOutputDocumentId:D}", "Fact") { Text = "External Redline", Clause = "all[0]" },
            new SignalEvidenceRef("document", $"sprk_document:{IntakeRequestOwningTeamId:D}", "Fact") { Text = "Submitted document" },
        ]);

        var outcome = await TriggerHandler(h).ProcessAsync(job, default);

        outcome.Status.Should().Be(JobStatus.Completed);
        var created = h.Org.CreatedPayloads.Should().ContainSingle().Subject;
        var lines = StoredEvidence(created);
        lines.Select(l => (l.GetProperty("ref").GetString(), l.GetProperty("text").GetString())).Should().Equal(
            ($"sprk_document:{IntakeOutputDocumentId:D}", "External Redline"),
            ($"sprk_document:{IntakeRequestOwningTeamId:D}", "Submitted document"));
        lines.Should().OnlyContain(l => l.EnumerateObject().All(p => p.Name != "clause"), "context, not tested");
    }

    [Fact]
    public async Task IntakeApprovalTrigger_WithNoContext_StillRaisesTheSignal_WithNoEvidence_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(context: null), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        StoredEvidence(h.Org.CreatedPayloads.Should().ContainSingle().Subject).Should().BeEmpty();
    }

    [Fact]
    public async Task IntakeApprovalTrigger_WithUnreadableContext_StillRaisesTheSignal_NeverPoisoned_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        var job = TriggerJob(SignalTriggerKind.IntakeAwaitingApproval, "sprk_servicerequest", IntakeRequestId, IntakeRunId);
        job.Payload = JsonSerializer.SerializeToDocument(new
        {
            kind = SignalEvaluationTrigger.KindName(SignalTriggerKind.IntakeAwaitingApproval),
            subjectEntity = "sprk_servicerequest",
            subjectId = IntakeRequestId,
            sourceId = IntakeRunId,
            contextPolicyCode = IntakePolicyCode,
            context = "not a list of lines",
        });

        var outcome = await TriggerHandler(h).ProcessAsync(job, default);

        outcome.Status.Should().Be(JobStatus.Completed, "missing evidence never fails or delays the Work Item");
        StoredEvidence(h.Org.CreatedPayloads.Should().ContainSingle().Subject).Should().BeEmpty();
    }

    // ── F4 (review): the context lines belong to the ONE policy the raiser named ─────────────────────────────────────────────────

    private const string OtherDecidePolicyCode = "POL-OTHER-DECIDE";

    private static IReadOnlyList<SignalEvidenceRef> OutputLines() =>
    [
        new SignalEvidenceRef("document", $"sprk_document:{IntakeOutputDocumentId:D}", "Fact") { Text = "External Redline" },
    ];

    [Fact]
    public async Task IntakeApprovalTrigger_ASecondDecidePolicyOnTheRequest_GetsNoContextLines_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        h.Sysadmin.AddPolicy(OtherDecidePolicyCode, SignalWriter.LaneDecide, true, IntakeBody, "Another Decide policy holds on the request.");

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Org.CreatedPayloads.Should().HaveCount(2, "both Decide policies hold on the request in the same pass");
        var byPolicy = h.Org.CreatedPayloads.ToDictionary(c => c.GetAttributeValue<string>("sprk_dedupekey").Split('|')[0]);
        StoredEvidence(byPolicy[IntakePolicyCode]).Select(l => l.GetProperty("ref").GetString())
            .Should().Equal($"sprk_document:{IntakeOutputDocumentId:D}");
        StoredEvidence(byPolicy[OtherDecidePolicyCode]).Should().BeEmpty("the lines name the intake approval policy; no other policy's Signal reads them");
    }

    [Fact]
    public async Task IntakeApprovalTrigger_ContextWithNoPolicyCode_IsAppliedToNoPolicy_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        var job = TriggerJob(SignalTriggerKind.IntakeAwaitingApproval, "sprk_servicerequest", IntakeRequestId, IntakeRunId);
        job.Payload = JsonSerializer.SerializeToDocument(new
        {
            kind = SignalEvaluationTrigger.KindName(SignalTriggerKind.IntakeAwaitingApproval),
            subjectEntity = "sprk_servicerequest",
            subjectId = IntakeRequestId,
            sourceId = IntakeRunId,
            context = OutputLines(),
        });

        var outcome = await TriggerHandler(h).ProcessAsync(job, default);

        outcome.Status.Should().Be(JobStatus.Completed);
        StoredEvidence(h.Org.CreatedPayloads.Should().ContainSingle().Subject).Should().BeEmpty();
    }

    [Fact]
    public void IsContextPolicy_OnlyThePolicyNamed()
    {
        var policy = new SignalReevaluationJob.PolicyRow(Guid.NewGuid(), IntakePolicyCode, SignalWriter.LaneDecide, null, "h", null, false);

        SignalReevaluationJob.IsContextPolicy(policy, IntakePolicyCode).Should().BeTrue();
        SignalReevaluationJob.IsContextPolicy(policy, OtherDecidePolicyCode).Should().BeFalse();
        SignalReevaluationJob.IsContextPolicy(policy, null).Should().BeFalse();
        SignalReevaluationJob.IsContextPolicy(policy, " ").Should().BeFalse();
    }

    // ── K2 (review): fill the empty evidence of an open Signal the nightly pass raised before the trigger ───────────────────────────

    /// <summary>The nightly pass raises the Signal first (its evidence is the empty list); returns its id.</summary>
    private static async Task<Guid> RaisedByTheNightlyPassAsync(Harness h)
    {
        (await h.RunAsync()).Success.Should().BeTrue();
        var signal = h.Org.Rows.Values.Single(r => r.LogicalName == "sprk_signal");
        StoredEvidence(signal).Should().BeEmpty();
        h.Org.ResetCounts();
        return signal.Id;
    }

    private static IEnumerable<(Guid Id, string Evidence)> EvidenceFills(Harness h) =>
        h.Org.ConditionalUpdates.Where(u => u.Fields.ContainsKey("sprk_evidencerefs")).Select(u => (u.Id, (string)u.Fields["sprk_evidencerefs"]));

    [Fact]
    public async Task IntakeApprovalTrigger_OnAnOpenSignalWithEmptyEvidence_FillsItOnce_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);

        var first = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        first.Status.Should().Be(JobStatus.Completed);
        h.Org.CreateCalls.Should().Be(0, "the open Signal is found; no second Signal");
        var fill = EvidenceFills(h).Should().ContainSingle("one version-conditional write").Subject;
        fill.Id.Should().Be(id);
        JsonDocument.Parse(fill.Evidence).RootElement.EnumerateArray().Select(l => (l.GetProperty("ref").GetString(), l.GetProperty("text").GetString()))
            .Should().Equal(($"sprk_document:{IntakeOutputDocumentId:D}", "External Redline"));
        h.Org.ConditionalUpdates.Single(u => u.Id == id).Fields.Keys.Should().Equal(["sprk_evidencerefs"], "only the evidence column is written");

        // The evidence is no longer empty, so a redelivered trigger writes nothing more.
        var second = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);
        second.Status.Should().Be(JobStatus.Completed);
        EvidenceFills(h).Should().ContainSingle("filled once");
    }

    [Fact]
    public async Task IntakeApprovalTrigger_OnAnOpenSignalWithStoredEvidence_NeverRewritesIt_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);
        const string stored = """[{"kind":"document","ref":"sprk_document:00000000-0000-4000-8000-0000000000aa","tier":"Fact","text":"Already there"}]""";
        h.Org.Rows[id]["sprk_evidencerefs"] = stored;

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Org.WriteCalls.Should().Be(0, "stored evidence is never rewritten, not even to add the trigger's lines");
        h.Org.Rows[id].GetAttributeValue<string>("sprk_evidencerefs").Should().Be(stored);
    }

    [Fact]
    public async Task IntakeApprovalTrigger_WithNoContext_NeverWritesTheEvidenceOfAnOpenSignal_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        await RaisedByTheNightlyPassAsync(h);

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(context: null), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Org.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task IntakeApprovalTrigger_FillOfASignalChangedSinceTheRead_WritesNothing_AndNothingEscapes_2026_12_11()
    {
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);
        h.Org.ResolveByPersonBeforeConditionalUpdate.Add(id); // another writer changes it between the job's read and the fill

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed, "a lost race is the next trigger's, never a failure");
        h.Org.ConditionalUpdates.Should().BeEmpty("the row-version check refused the fill");
        h.Org.Updates.Should().BeEmpty("never retried unconditionally");
        h.Org.Rows[id].GetAttributeValue<string>("sprk_evidencerefs").Should().Be("[]");
    }
}
