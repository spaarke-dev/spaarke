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

    // ── GitHub #4156: a fill that loses a version race reads the Signal again and tries again ───────────────────────────────────────

    private static bool IsEvidenceFill(Entity target) => target.Attributes.Contains("sprk_evidencerefs");

    [Fact]
    public async Task IntakeApprovalTrigger_FillThatLosesOneVersionRace_ReadsAgainAndFillsTheOpenSignal_4156()
    {
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);
        var touched = 0;
        // Another writer changes the open Signal (its version moves, it stays open with empty evidence) once, between the read and the fill.
        h.Org.TouchBeforeConditionalUpdateFor = target => IsEvidenceFill(target) && touched++ == 0;

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        touched.Should().Be(2, "the first fill lost the race and the second, on the version read again, was tried");
        var fill = EvidenceFills(h).Should().ContainSingle("the retry landed, conditionally").Subject;
        fill.Id.Should().Be(id);
        JsonDocument.Parse(fill.Evidence).RootElement.EnumerateArray().Select(l => l.GetProperty("ref").GetString())
            .Should().Equal($"sprk_document:{IntakeOutputDocumentId:D}");
        h.Org.Updates.Should().BeEmpty("never written unconditionally");
    }

    [Fact]
    public async Task IntakeApprovalTrigger_FillThatKeepsLosingTheRace_StopsAfterTheLastAttempt_AndNothingEscapes_4156()
    {
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);
        var tries = 0;
        h.Org.TouchBeforeConditionalUpdateFor = target => IsEvidenceFill(target) && ++tries > 0;

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed, "a race still lost is left for the next trigger, never a failure");
        tries.Should().Be(SignalReevaluationJob.EvidenceFillAttempts, "bounded: no more attempts than the limit");
        h.Org.ConditionalUpdates.Should().BeEmpty();
        h.Org.Updates.Should().BeEmpty("never retried unconditionally");
        h.Org.Rows[id].GetAttributeValue<string>("sprk_evidencerefs").Should().Be("[]");
    }

    [Fact]
    public async Task IntakeApprovalTrigger_FillRace_LostToAWriterThatStoredEvidence_NeverOverwritesIt_4156()
    {
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);
        const string stored = """[{"kind":"document","ref":"sprk_document:00000000-0000-4000-8000-0000000000bb","tier":"Fact","text":"Filled meanwhile"}]""";
        var tries = 0;
        h.Org.TouchBeforeConditionalUpdateFor = target =>
        {
            if (!IsEvidenceFill(target)) return false;
            tries++;
            h.Org.Rows[id]["sprk_evidencerefs"] = stored; // the other writer stores evidence as it moves the version
            return true;
        };

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        tries.Should().Be(1, "the re-read sees stored evidence, so no second fill is tried");
        h.Org.ConditionalUpdates.Should().BeEmpty();
        h.Org.Rows[id].GetAttributeValue<string>("sprk_evidencerefs").Should().Be(stored);
    }

    [Fact]
    public async Task IntakeApprovalTrigger_AFailedEvidenceFill_NeverFailsOrRetriesTheTrigger_AndLeavesTheSignalAsItWas_2026_12_11()
    {
        // K1 (re-check): the Signal exists either way, so a persistent Dataverse refusal of the fill is logged and metered (by the writer) and
        // never becomes a Failure that redelivers the trigger.
        var h = IntakeAwaitingApprovalHarness();
        var id = await RaisedByTheNightlyPassAsync(h);
        h.Org.ConditionalUpdateFaultFor = e => e.Attributes.Contains("sprk_evidencerefs") ? new InvalidOperationException("Simulated Dataverse refusal of the evidence fill.") : null;

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed, "a failed evidence fill must not fail the trigger (no redelivery)");
        outcome.ErrorMessage.Should().BeNull();
        h.Org.ConditionalUpdates.Should().BeEmpty("the fill never landed");
        h.Org.Rows[id].GetAttributeValue<string>("sprk_evidencerefs").Should().Be("[]", "the Signal is unchanged");
    }

    // ── Coverage: the fill applies the secure-family rule exactly as a create does ──────────────────────────────────────────────────

    private static readonly Guid SecureFamilyProject = Guid.Parse("7a1c2b3d-0000-4000-8000-0000000001a6");

    /// <summary>An environment with a Secure Record owner team, in which the output document the trigger cites is filed under the secure
    /// project (another secure family than the approval Signal's). The approval request itself is an ordinary root owned by its team.</summary>
    private static Harness IntakeApprovalInASecureEnvironmentWithADocumentInAnotherFamily()
    {
        var h = IntakeAwaitingApprovalHarness();
        h.Sysadmin.SecureProject(SecureFamilyProject);
        h.Sysadmin.Stub(new Entity("sprk_matter", MatterId) { ["owningteam"] = new EntityReference("team", DefaultTeamId), ["sprk_issecure"] = false });
        h.Sysadmin.Stub(new Entity("sprk_document", IntakeOutputDocumentId)
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId),
            ["sprk_regardingproject"] = new EntityReference("sprk_project", SecureFamilyProject),
            ["owningteam"] = new EntityReference("team", h.Sysadmin.SecureTeamId!.Value),
        });
        return h;
    }

    private static string StoredEvidenceJson(Entity signal) => signal.GetAttributeValue<string>("sprk_evidencerefs")!;

    [Fact]
    public async Task IntakeApprovalTrigger_TheFill_ClearsTheLabelOfADocumentInAnotherSecureFamily_AsACreateDoes_2026_12_11()
    {
        // The create path: no Signal yet, so the trigger's own pass raises it with the lines (the rule is applied by EvidenceWithinPartitionAsync).
        var created = IntakeApprovalInASecureEnvironmentWithADocumentInAnotherFamily();
        (await TriggerHandler(created).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default)).Status.Should().Be(JobStatus.Completed);
        var createdLine = JsonDocument.Parse(StoredEvidenceJson(created.Org.CreatedPayloads.Should().ContainSingle().Subject)).RootElement
            .EnumerateArray().Should().ContainSingle().Subject;
        createdLine.TryGetProperty("text", out _).Should().BeFalse("precondition: a create clears the label of a document in another secure family");

        // The fill path: the nightly pass raised the Signal first (empty evidence); the trigger fills it.
        var h = IntakeApprovalInASecureEnvironmentWithADocumentInAnotherFamily();
        var id = await RaisedByTheNightlyPassAsync(h);

        var outcome = await TriggerHandler(h).ProcessAsync(await QueuedIntakeTriggerAsync(OutputLines()), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        var fill = EvidenceFills(h).Should().ContainSingle("the line is still written, without its label").Subject;
        fill.Id.Should().Be(id);
        var line = JsonDocument.Parse(fill.Evidence).RootElement.EnumerateArray().Should().ContainSingle().Subject;
        line.GetProperty("ref").GetString().Should().Be($"sprk_document:{IntakeOutputDocumentId:D}");
        line.TryGetProperty("text", out _).Should().BeFalse("the fill applies the secure-family rule: a document in another family keeps no label");
        line.TryGetProperty("source", out _).Should().BeFalse();
        fill.Evidence.Should().NotContain("External Redline");
        JsonSerializer.Serialize(line).Should().Be(JsonSerializer.Serialize(createdLine), "the fill writes the line exactly as a create does");
    }
}
