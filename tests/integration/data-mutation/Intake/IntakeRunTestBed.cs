using System.Collections.Concurrent;
using System.Data;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The shared arrangement of the intake run tests (spaarke-intake-pipeline-r1 task 013): the REAL
/// <see cref="IntakeRunJobHandler"/>, <see cref="IntakeRunStore"/> and <see cref="IntakeHarnessRegistry"/> over an in-memory
/// Dataverse boundary (<see cref="IGenericEntityService"/>) that models row versions and conditional writes the way Dataverse
/// does (a version mismatch is <see cref="DBConcurrencyException"/>, a missing row is the ObjectDoesNotExist fault). Only
/// the boundaries are doubles: Dataverse, the AI facade, the content reader, the harness and the door (ADR-038).
/// </summary>
internal sealed class IntakeRunTestBed
{
    public const string SecretDocumentText = "CONFIDENTIAL-DRAFT-TEXT the parties agree to keep secret";
    public const string SecretReasoning = "CLASSIFIER-REASONING-mentions-the-counterparty";

    public static readonly Guid RequestId = Guid.Parse("01300000-0000-4000-8000-0000000000a1");
    public static readonly Guid DocumentId = Guid.Parse("01300000-0000-4000-8000-0000000000d1");
    public static readonly Guid OutputDocumentId = Guid.Parse("01300000-0000-4000-8000-0000000000d2");
    public static readonly Guid RunOwnerTeamId = Guid.Parse("01300000-0000-4000-8000-0000000000f1");
    public const string CorrelationId = "0f3c2b1a-0000-4000-8000-000000000013";

    public InMemoryDataverse Dataverse { get; } = new();
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
    public TestOptionsMonitor Options { get; } = new(new IntakePipelineOptions());
    public CapturingLoggerProvider Logs { get; } = new();
    public Mock<IAgreementAi> AgreementAi { get; } = new();
    public Mock<IRecordOwnershipResolver> Ownership { get; } = new();
    public Mock<IntakeContentTextReader> TextReader { get; }
    public RecordingHarness Harness { get; set; } = new("nda");
    public RecordingDoor Door { get; } = new(IntakeChannels.FrontDoor);
    public List<JobContract> Enqueued { get; } = new();

    /// <summary>The job queue boundary (task 017): every job submitted is recorded in <see cref="Enqueued"/>.</summary>
    public Mock<JobSubmissionService> Jobs { get; } = new(MockBehavior.Loose,
        Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions { QueueName = "sdap-jobs" }),
        NullLogger<JobSubmissionService>.Instance,
        new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);

    /// <summary>The Signal trigger enqueue (task 017): every trigger the run raised, in order.</summary>
    public List<(SignalTriggerKind Kind, string Entity, Guid SubjectId, Guid SourceId)> Triggers { get; } = new();
    public Mock<SignalEvaluationTrigger> Signals { get; }

    /// <summary>Owner 2026-12-11: the context evidence each trigger queued with <see cref="SignalEvaluationTrigger.EnqueueWithContextAsync"/>
    /// carried (the approval's output and submitted documents), in order.</summary>
    public List<IReadOnlyList<SignalEvidenceRef>> TriggerContexts { get; } = new();

    /// <summary>The policy code each context-carrying trigger named (the one policy its lines belong to), parallel to <see cref="TriggerContexts"/>.</summary>
    public List<string> TriggerContextPolicies { get; } = new();

    /// <summary>Sets what <see cref="SignalEvaluationTrigger.EnqueueWithContextAsync"/> answers; a queued trigger is recorded in
    /// <see cref="Triggers"/> (and its context in <see cref="TriggerContexts"/>) exactly as an <c>EnqueueAsync</c> one is.</summary>
    public void QueueWithContext(bool queued) =>
        Signals.Setup(s => s.EnqueueWithContextAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(),
                It.IsAny<IReadOnlyList<SignalEvidenceRef>>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((SignalTriggerKind kind, string entity, Guid subject, Guid source, IReadOnlyList<SignalEvidenceRef> context, string policyCode, string? _, CancellationToken _) =>
            {
                if (!queued) return;
                lock (Triggers)
                {
                    Triggers.Add((kind, entity, subject, source));
                    TriggerContexts.Add(context);
                    TriggerContextPolicies.Add(policyCode);
                }
            })
            .ReturnsAsync(queued);

    public int ClassifyCalls;
    public int TextReads;

    public IntakeRunTestBed(int? requestType = 100000000, double confidence = 0.93, int? intakeStage = IntakeRequestStages.Submitted)
    {
        Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, CancellationToken _) => { lock (Enqueued) { Enqueued.Add(job); } })
            .Returns(Task.CompletedTask);
        Signals = new Mock<SignalEvaluationTrigger>(MockBehavior.Loose, Jobs.Object, NullLogger<SignalEvaluationTrigger>.Instance);
        Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((SignalTriggerKind kind, string entity, Guid subject, Guid source, string? _, CancellationToken _) => { lock (Triggers) { Triggers.Add((kind, entity, subject, source)); } })
            .ReturnsAsync(true);
        QueueWithContext(queued: true);

        var request = new Entity(IntakeRunStore.RequestEntity, RequestId)
        {
            [IntakeRunStore.RequestChannel] = new OptionSetValue(IntakeChannels.FrontDoor),
        };
        if (requestType is { } type)
        {
            // Null: an untyped request ("Let Spaarke classify"), whose sprk_requesttype is empty.
            request[IntakeRunStore.RequestType] = new OptionSetValue(type);
        }

        if (intakeStage is { } stage)
        {
            request[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(stage);
        }

        Dataverse.Seed(request);
        Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, DocumentId)
        {
            ["statecode"] = new OptionSetValue(0),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, RequestId),
        });

        // Task 015 review: every question is recorded, and one that names no parent (nothing to own the row from) is refused
        // rather than answered, so a writer that drops its parents from the question fails here instead of passing on a blanket yes.
        Ownership
            .Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback((RecordOwnershipContext question, CancellationToken _) => OwnershipQuestions.Enqueue(question))
            .ReturnsAsync((RecordOwnershipContext question, CancellationToken _) => NamesAParent(question)
                ? RecordOwnerResolution.Owned(RunOwnerTeamId)
                : new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "test_question_names_no_parent", "test"));

        AgreementAi
            .Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref ClassifyCalls))
            .ReturnsAsync(Classified(confidence));

        Status = new IntakeStatusTestRig(Dataverse, Options);
        var entities = Dataverse.Object;
        TextReader = new Mock<IntakeContentTextReader>(
            entities,
            new RecordContainerResolver(new Mock<ISecurableEntityRegistry>().Object, entities, NullLogger<RecordContainerResolver>.Instance),
            new Mock<ISpeFileOperations>().Object,
            new Mock<ITextExtractor>().Object,
            NullLogger<IntakeContentTextReader>.Instance);
        TextReader
            .Setup(r => r.ReadTextAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref TextReads))
            .ReturnsAsync(SecretDocumentText);
    }

    /// <summary>Every ownership question asked, in order (task 015 review: the parents asked are asserted, not assumed).</summary>
    public ConcurrentQueue<RecordOwnershipContext> OwnershipQuestions { get; } = new();

    /// <summary>The parents a question names: its target, its parents and its secure-only parents.</summary>
    public static IReadOnlyList<RecordOwnershipParent> ParentsAsked(RecordOwnershipContext question) =>
        (question.TargetEntityLogicalName is { } table && question.TargetRecordId is { } id
            ? new[] { new RecordOwnershipParent(table, id) }
            : Array.Empty<RecordOwnershipParent>())
        .Concat(question.Parents).Concat(question.SecureOnlyParents).ToList();

    private static bool NamesAParent(RecordOwnershipContext question) => ParentsAsked(question).Count > 0;

    public static AgreementClassifyResult Classified(double confidence = 0.93) => new()
    {
        IsAgreement = true,
        Candidates = [new AgreementCandidate("nda", confidence)],
        Composite = false,
        Reasoning = SecretReasoning,
    };

    /// <summary>Task 020: the status email arrangement (the real notifier over a recording mail channel). Off until <see cref="IntakeStatusTestRig.Enable"/>.</summary>
    public IntakeStatusTestRig Status { get; }

    public IntakeRunStore Store => new(Dataverse.Object, Ownership.Object, Signals.Object, Status.Notifier, Time, Logs.CreateLogger<IntakeRunStore>());

    /// <summary>Creates the run as a door does, through the production create (deterministic id, lookups as references).</summary>
    public Task<Guid> CreateRunAsync(string passKey = "front-door-submit", params Guid[] content) =>
        Store.CreateRunAsync(RequestId, passKey, content.Length == 0 ? [DocumentId] : content, CorrelationId, initiatedBy: null, CancellationToken.None);

    /// <summary>Task 021c-4: the classification cache (Redis in production; process-local here).</summary>
    public Sprk.Bff.Api.Infrastructure.Cache.ITenantCache Cache { get; set; } = new Sprk.Bff.Api.Tests.Infrastructure.Cache.InMemoryTenantCache();

    /// <summary>Task 021c-4: the stamp tenant the classification cache is keyed by (a synthetic value).</summary>
    public Microsoft.Extensions.Configuration.IConfiguration Configuration { get; } = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["TENANT_ID"] = "00000000-0000-4000-8000-00000000c4c4" })
        .Build();

    /// <summary>Task 021c-4: the real classifier the run's Classify stage and the classify route share, over this bed's doubles.</summary>
    public IntakeSubjectClassifier CreateClassifier() =>
        new(AgreementAi.Object, TextReader.Object, Cache, Options, Configuration, Logs.CreateLogger<IntakeSubjectClassifier>());

    /// <summary>The handler over this bed; <paramref name="door"/> replaces <see cref="Door"/> (task 021b: a door that writes markers).</summary>
    public IntakeRunJobHandler CreateHandler(IIntakeDoorReturn? door = null)
    {
        var routing = new Mock<IConsumerRoutingService>();
        routing
            .Setup(r => r.ResolveBindingAsync(ConsumerTypes.IntakeHarness, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string? code, IRoutingContext? _, string? _, CancellationToken _) =>
                code == "nda" ? new Binding { BindingId = Guid.NewGuid(), ConsumerType = ConsumerTypes.IntakeHarness, ConsumerCode = "nda" } : null);
        var registry = new IntakeHarnessRegistry([Harness], routing.Object, NullLogger<IntakeHarnessRegistry>.Instance);

        return new IntakeRunJobHandler(
            Store,
            registry,
            CreateClassifier(),
            [door ?? Door],
            Options,
            Signals.Object,
            Time,
            Logs.CreateLogger<IntakeRunJobHandler>());
    }

    /// <summary>A delivery of the run's job. <paramref name="deliveryCount"/> 5 is the final delivery.</summary>
    public static JobContract Job(Guid runId, Guid? jobId = null, int deliveryCount = 1)
    {
        var job = IntakeRunJobHandler.CreateJob(RequestId, runId, CorrelationId);
        job.JobId = jobId ?? job.JobId;
        job.DeliveryCount = deliveryCount;
        return job;
    }

    public IntakeRunSnapshot Run(Guid runId) => Store.ReadRunAsync(runId, CancellationToken.None).GetAwaiter().GetResult()!;

    public int? RunStatus(Guid runId) => Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<OptionSetValue>(IntakeRunStore.RunStatus)?.Value;

    public int? RequestStage() => Dataverse.Get(IntakeRunStore.RequestEntity, RequestId).GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage)?.Value;

    /// <summary>Task 021c-1: files one more live document on the request.</summary>
    public Guid SeedDocument(Guid documentId)
    {
        Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, documentId)
        {
            ["statecode"] = new OptionSetValue(0),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, RequestId),
        });
        return documentId;
    }

    /// <summary>
    /// Task 021c-1: the classifier's answer for one document (its text is <c>DOC-{id}</c>, so the classify call is matched by text). Every
    /// call still counts in <see cref="ClassifyCalls"/> and <see cref="TextReads"/>.
    /// </summary>
    public void ClassifyAs(Guid documentId, string subDomain, double confidence, bool isAgreement = true)
    {
        var text = $"DOC-{documentId:N}";
        TextReader
            .Setup(r => r.ReadTextAsync(documentId, It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref TextReads))
            .ReturnsAsync(text);
        AgreementAi
            .Setup(a => a.ClassifyAsync(It.Is<AgreementClassifyRequest>(r => r.DocumentText == text), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref ClassifyCalls))
            .ReturnsAsync(new AgreementClassifyResult
            {
                IsAgreement = isAgreement,
                Candidates = [new AgreementCandidate(subDomain, confidence)],
                Composite = false,
                Reasoning = SecretReasoning,
            });
    }

    /// <summary>Task 021c-1: what a door that lets the requester tick the subjects stores on the run (design §2, 021c-5).</summary>
    public void FixSubjects(Guid runId, params Guid[] subjects)
    {
        var row = Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.SubjectDocumentIds = subjects.ToList();
        Dataverse.Seed(Clone(row, (IntakeRunStore.RunState, state.Serialize())));
    }

    /// <summary>An approved run held at Return with this sub-code, through the real handler.</summary>
    public async Task<Guid> HeldAtReturnAsync(string code, string? detail)
    {
        var runId = await CreateRunAsync();
        await CreateHandler().ProcessAsync(Job(runId), CancellationToken.None);
        Approve(runId);
        (Door.HoldWith, Door.HoldDetail) = (code, detail);
        (await CreateHandler().ProcessAsync(Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);
        return runId;
    }

    /// <summary>What the approval endpoint (task 017) will do: record the approval and enqueue the run again.</summary>
    public void Approve(Guid runId)
    {
        var row = Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.ApprovedOn = Time.GetUtcNow();
        Dataverse.Seed(Clone(row, (IntakeRunStore.RunState, state.Serialize())));
    }

    /// <summary>Issue #3519: the run's persisted outputs gain one more released document (by role), so a run can release two output ids.</summary>
    public void AddOutputDocument(Guid runId, string role, Guid documentId)
    {
        var row = Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        var outputs = state.Outputs!;
        state.Outputs = outputs with { DocumentIdsByRole = new Dictionary<string, Guid>(outputs.DocumentIdsByRole) { [role] = documentId } };
        Dataverse.Seed(Clone(row, (IntakeRunStore.RunState, state.Serialize())));
    }

    /// <summary>Issue #3519: the run's persisted outputs lose the role entries that name <paramref name="documentId"/>.</summary>
    public void RemoveOutputDocument(Guid runId, Guid documentId)
    {
        var row = Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        var outputs = state.Outputs!;
        state.Outputs = outputs with
        {
            DocumentIdsByRole = outputs.DocumentIdsByRole.Where(p => p.Value != documentId).ToDictionary(p => p.Key, p => p.Value),
        };
        Dataverse.Seed(Clone(row, (IntakeRunStore.RunState, state.Serialize())));
    }

    /// <summary>
    /// Issue #3519: a second run of the request that is approved and released the same outputs as <paramref name="fromRunId"/> (so one request
    /// can hold a run that lost an output id and a run that lost none). Returns the new run's id.
    /// </summary>
    public async Task<Guid> CreateApprovedRunWithOutputsOfAsync(Guid fromRunId, string passKey)
    {
        var runId = await CreateRunAsync(passKey);
        var source = IntakeRunState.Parse(Dataverse.Get(IntakeRunStore.RunEntity, fromRunId).GetAttributeValue<string>(IntakeRunStore.RunState));
        var row = Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Outputs = source.Outputs;
        state.ApprovedOn = Time.GetUtcNow();
        Dataverse.Seed(Clone(row, (IntakeRunStore.RunState, state.Serialize())));
        return runId;
    }

    private static Entity Clone(Entity row, params (string Column, object Value)[] set)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        foreach (var (column, value) in set)
        {
            copy[column] = value;
        }

        return copy;
    }
}

/// <summary>A harness double that records every call (NDA's step shape: segment, edit-plan, redline).</summary>
internal sealed class RecordingHarness(string key, bool externalEngineSteps = false) : IIntakeHarness
{
    public ConcurrentDictionary<string, int> StepCalls { get; } = new();
    public int PersistCalls;
    public HashSet<Guid> CreatedDocuments { get; } = new();

    /// <summary>Task 015b: the edits the persist step reports as left to make by hand (codes and ids only), as the NDA harness reports them.</summary>
    public IReadOnlyList<IntakeRefusedEdit> RefusedEdits { get; set; } = [];

    /// <summary>Task 021c-2: when set, the refused edits the persist step reports for a subject (else <see cref="RefusedEdits"/> for every subject).</summary>
    public Func<int, IReadOnlyList<IntakeRefusedEdit>>? RefusedEditsOf { get; set; }

    /// <summary>When set, what the persist step answers for a subject instead of its ordinary result (which it is given).</summary>
    public Func<int, IntakeHarnessPersistResult, IntakeHarnessPersistResult>? ResultOf { get; set; }

    public string Key { get; } = key;

    public bool CanHandle(IntakeHarnessRoute route) => true;

    public IReadOnlyList<IntakeHarnessStep> Steps { get; } =
    [
        new("segment", IntakeHarnessStage.Analyse, External: externalEngineSteps),
        new("edit-plan", IntakeHarnessStage.Analyse),
        new("redline", IntakeHarnessStage.Build, External: externalEngineSteps),
    ];

    /// <summary>Task 021c-1: every step call in order: the step, the subject, the content it was given and the completed step names it saw.</summary>
    public ConcurrentQueue<(string Step, int Subject, Guid[] Content, string[] Completed, int DispatchAttempt)> Calls { get; } = new();

    /// <summary>Task 021c-1: the subject of every persist call, in order.</summary>
    public ConcurrentQueue<(int Subject, Guid[] Content, string[] Completed)> Persists { get; } = new();

    /// <summary>Task 021c-1: the output document the double files for a subject (subject 0: <see cref="IntakeRunTestBed.OutputDocumentId"/>).</summary>
    public static Guid OutputFor(int subject) =>
        subject == 0 ? IntakeRunTestBed.OutputDocumentId : Guid.Parse($"01300000-0000-4000-8000-0000000000e{subject}");

    public Task<IntakeHarnessStepOutcome> RunStepAsync(
        IntakeHarnessStep step,
        IntakeHarnessRequest request,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        CancellationToken cancellationToken)
    {
        StepCalls.AddOrUpdate(step.Name, 1, (_, n) => n + 1);
        Calls.Enqueue((step.Name, request.Subject, request.Content.Select(c => c.DocumentId ?? Guid.Empty).ToArray(),
            completedSteps.Keys.Order(StringComparer.Ordinal).ToArray(), request.DispatchAttempt));
        return Task.FromResult(step.External
            ? IntakeHarnessStepOutcome.Dispatched($"exec-{step.Name}")
            : IntakeHarnessStepOutcome.Completed(Reference(step.Name, request.RunId)));
    }

    public static IntakeHarnessResultReference Reference(string step, Guid runId) =>
        new() { Kind = step, Reference = $"intake-staging/{runId:N}/out/{step}" };

    public Task<IntakeHarnessPersistResult> PersistAsync(
        IntakeHarnessRequest request,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref PersistCalls);
        Persists.Enqueue((request.Subject, request.Content.Select(c => c.DocumentId ?? Guid.Empty).ToArray(), completedSteps.Keys.Order(StringComparer.Ordinal).ToArray()));
        var output = OutputFor(request.Subject);
        lock (CreatedDocuments)
        {
            CreatedDocuments.Add(output); // deterministic id: a repeat creates nothing new
        }

        var result = new IntakeHarnessPersistResult
        {
            DocumentIdsByRole = new Dictionary<string, Guid> { ["redline"] = output },
            OutputDocumentId = output,
            ReturnPayload = new IntakeHarnessReturnPayload { DocumentRoles = ["redline"] },
            RefusedEdits = RefusedEditsOf?.Invoke(request.Subject) ?? RefusedEdits,
        };
        return Task.FromResult(ResultOf?.Invoke(request.Subject, result) ?? result);
    }
}

/// <summary>A door double: counts returns and records the idempotency keys it was given.</summary>
internal sealed class RecordingDoor(int channel) : IIntakeDoorReturn
{
    public List<string> Keys { get; } = new();

    /// <summary>Task 021 review: the <see cref="IntakeReturnContext.SubjectCount"/> of each call, in order.</summary>
    public List<int> SubjectCounts { get; } = new();

    /// <summary>The <see cref="IntakeReturnContext.SubjectDocumentIds"/> of each call, in order.</summary>
    public List<IReadOnlyList<Guid>> Subjects { get; } = new();

    public int Channel { get; } = channel;

    /// <summary>Task 021b: when set, the door answers Held with this code (and records the key first).</summary>
    public string? HoldWith { get; set; }

    /// <summary>The sub-code of <see cref="HoldWith"/>.</summary>
    public string? HoldDetail { get; set; }

    /// <summary>The <see cref="IntakeReturnContext.WithoutDocuments"/> of each call, in order.</summary>
    public List<bool> WithoutDocuments { get; } = new();

    /// <summary>The <see cref="IntakeReturnContext.NothingToReturn"/> of each call, in order.</summary>
    public List<bool> NothingToReturn { get; } = new();

    public Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        lock (Keys)
        {
            Keys.Add(context.IdempotencyKey);
            SubjectCounts.Add(context.SubjectCount);
            Subjects.Add(context.SubjectDocumentIds);
            WithoutDocuments.Add(context.WithoutDocuments);
            NothingToReturn.Add(context.NothingToReturn);
        }

        return Task.FromResult(HoldWith is { } code ? IntakeDoorReturnOutcome.Held(code, HoldDetail) : IntakeDoorReturnOutcome.Returned);
    }
}

internal sealed class TestOptionsMonitor(IntakePipelineOptions value) : IOptionsMonitor<IntakePipelineOptions>
{
    public IntakePipelineOptions CurrentValue { get; set; } = value;
    public IntakePipelineOptions Get(string? name) => CurrentValue;
    public IDisposable? OnChange(Action<IntakePipelineOptions, string?> listener) => null;
}

/// <summary>One write the handler made, in order (run and request rows).</summary>
internal sealed record WriteRecord(string Entity, Guid Id, IReadOnlyDictionary<string, object?> Fields);

/// <summary>
/// An in-memory Dataverse: rows by (table, id) with a <c>versionnumber</c> bumped on every write; conditional writes compare
/// it atomically. <see cref="CrashAfter"/> throws once right after the first run write that makes a condition true (a crash
/// injected after a stage persisted its result). <see cref="RunReadGate"/> runs after a run row was read and before it is
/// returned, so a test can hold a delivery on a version that goes stale. <see cref="RunWriteHook"/> sees (or refuses) every run write.
/// </summary>
internal sealed class InMemoryDataverse
{
    private readonly object _gate = new();
    private readonly Dictionary<(string, Guid), Entity> _rows = new();
    private long _version = 100;
    private Func<IntakeRunState, bool>? _crash;

    public List<WriteRecord> Writes { get; } = new();
    public Func<Task>? RunReadGate { get; set; }

    /// <summary>
    /// The columns a table really has, by table (task 020 review F1-1): a read of any other column of a listed table faults the way
    /// Dataverse does (a column that does not exist), so a read of a missing column cannot pass in a test. An unlisted table is not checked.
    /// </summary>
    public Dictionary<string, IReadOnlySet<string>> ColumnAllowList { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs inside every run-row update, before it is applied, with the state the write would store and its fields. A returned
    /// exception is thrown instead of applying the write (a transient Dataverse fault). Lets a test watch, or refuse, one
    /// delivery's claim heartbeats (a heartbeat writes the state column alone).
    /// </summary>
    public Func<IntakeRunState, IReadOnlyDictionary<string, object>, Exception?>? RunWriteHook { get; set; }

    /// <summary>
    /// Runs before every conditional update (any table) is compared and applied, with its table and id: a test can change the row here (a
    /// concurrent writer), so the caller's version is stale and the update answers <see cref="DBConcurrencyException"/> as Dataverse does.
    /// </summary>
    public Action<string, Guid>? BeforeConditionalUpdate { get; set; }

    /// <summary>
    /// The calling identity the platform stamps as <c>createdby</c> on every create that does not carry one (task 015: the NDA harness
    /// checks who created a row it finds at one of its ids). Null (the default) stamps nothing, as before.
    /// </summary>
    public EntityReference? CreatedBy { get; set; }

    /// <summary>
    /// Task 022: columns the platform fills on a create (a team-owned row's <c>owningbusinessunit</c>, which the container resolver reads),
    /// by table. Applied to the stored row only, never to <see cref="Writes"/>, and never over a column the create sent.
    /// </summary>
    public Dictionary<string, Action<Entity>> PlatformDefaults { get; } = new(StringComparer.Ordinal);

    public Mock<IGenericEntityService> Mock { get; } = new();
    public IGenericEntityService Object => Mock.Object;

    public InMemoryDataverse()
    {
        Mock.WithUnsecuredFilingColumns();
        Mock.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (ColumnAllowList.TryGetValue(table, out var known) && columns.FirstOrDefault(c => !known.Contains(c)) is { } missing)
                {
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147217149 }, $"Entity '{table}' does not contain attribute with Name = '{missing}'");
                }

                Entity copy;
                lock (_gate)
                {
                    if (!_rows.TryGetValue((table, id), out var row))
                    {
                        throw new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = -2147220969 }, "does not exist");
                    }

                    copy = Copy(row);
                    copy.RowVersion = Convert.ToString(row["versionnumber"]);
                }

                // The gate runs AFTER the row was read: the caller holds a version that may be stale by the time it returns.
                if (table == IntakeRunStore.RunEntity && RunReadGate is { } gate)
                {
                    await gate();
                }

                return copy;
            });

        Mock.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity entity, CancellationToken _) =>
            {
                lock (_gate)
                {
                    if (_rows.ContainsKey((entity.LogicalName, entity.Id)))
                    {
                        throw new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = -2147220937 }, "duplicate key");
                    }

                    Writes.Add(new WriteRecord(entity.LogicalName, entity.Id, entity.Attributes.ToDictionary(a => a.Key, a => (object?)a.Value)));
                    var row = Copy(entity);
                    row["versionnumber"] = ++_version;
                    if (!row.Contains("createdon"))
                    {
                        row["createdon"] = DateTime.UtcNow; // the platform stamps it; a test that needs an order seeds its own
                    }

                    if (PlatformDefaults.TryGetValue(entity.LogicalName, out var defaults))
                    {
                        var sent = row.Attributes.Keys.ToHashSet(StringComparer.Ordinal);
                        var stamped = Copy(row);
                        defaults(stamped);
                        foreach (var attribute in stamped.Attributes.Where(a => !sent.Contains(a.Key)))
                        {
                            row[attribute.Key] = attribute.Value;
                        }
                    }

                    if (CreatedBy is { } creator && !row.Contains("createdby"))
                    {
                        row["createdby"] = creator; // the platform stamps the calling identity
                    }

                    _rows[(entity.LogicalName, entity.Id)] = row;
                    return entity.Id;
                }
            });

        // Task 023: the run list. Equal conditions on one level, order expressions and a page, which is all the admin list asks.
        Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Query(query));

        Mock.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                Apply(table, id, expectedVersion: null, fields);
                return Task.CompletedTask;
            });

        Mock.Setup(s => s.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                BeforeConditionalUpdate?.Invoke(table, id);
                Apply(table, id, version, fields);
                return Task.CompletedTask;
            });

        // Task 017: a transaction of conditional updates, all or nothing. Every version is compared before anything is applied; a mismatch
        // throws as production does (DataverseTransactionException over the ConcurrencyVersionMismatch fault, naming the request's index).
        Mock.Setup(s => s.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                lock (_gate)
                {
                    if (TransactionFault is { } fault && fault() is { } thrown)
                    {
                        throw thrown;
                    }

                    var updates = requests.Select(r => (Microsoft.Xrm.Sdk.Messages.UpdateRequest)r).ToList();
                    for (var index = 0; index < updates.Count; index++)
                    {
                        var target = updates[index].Target;
                        if (!_rows.TryGetValue((target.LogicalName, target.Id), out var row))
                        {
                            throw new DataverseTransactionException("row missing", index, false,
                                new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "does not exist"));
                        }

                        if (updates[index].ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches
                            && target.RowVersion != Convert.ToString(row["versionnumber"]))
                        {
                            throw new DataverseTransactionException("version mismatch", index, false,
                                new FaultException<OrganizationServiceFault>(
                                    new OrganizationServiceFault { ErrorCode = DataverseServiceClientImpl.ConcurrencyVersionMismatch }, "version mismatch"));
                        }
                    }

                    Transactions.Add(updates.Select(u => (u.Target.LogicalName, u.Target.Id)).ToList());
                    foreach (var update in updates)
                    {
                        Apply(update.Target.LogicalName, update.Target.Id, expectedVersion: null,
                            update.Target.Attributes.ToDictionary(a => a.Key, a => a.Value ?? (object)DBNull.Value));
                    }

                    // Task 016 review: the transaction committed, then the answer was lost (a timeout after the commit).
                    if (TransactionFaultAfterCommit is { } late && late() is { } lost)
                    {
                        throw lost;
                    }
                }

                return Task.CompletedTask;
            });
    }

    private EntityCollection Query(QueryExpression query)
    {
        lock (_gate)
        {
            var rows = _rows.Where(r => r.Key.Item1 == query.EntityName).Select(r =>
            {
                var copy = Copy(r.Value);
                copy.RowVersion = Convert.ToString(r.Value["versionnumber"]);
                return copy;
            }).ToList();

            foreach (var condition in query.Criteria.Conditions)
            {
                // Task 040 (the email door) added In, NotNull and GreaterEqual; task 041 added Null.
                rows = rows.Where(row => condition.Operator switch
                {
                    ConditionOperator.Equal => Matches(row, condition.AttributeName, condition.Values[0]),
                    ConditionOperator.In => condition.Values.Any(value => Matches(row, condition.AttributeName, value)),
                    ConditionOperator.NotNull => row.Contains(condition.AttributeName) && row[condition.AttributeName] is not null,
                    ConditionOperator.BeginsWith => row.GetAttributeValue<string>(condition.AttributeName)?.StartsWith((string)condition.Values[0], StringComparison.OrdinalIgnoreCase) == true,
                    ConditionOperator.Null => !row.Contains(condition.AttributeName) || row[condition.AttributeName] is null,
                    ConditionOperator.GreaterEqual => row.GetAttributeValue<DateTime?>(condition.AttributeName) >= (DateTime)condition.Values[0],
                    _ => throw new NotSupportedException($"The in-memory Dataverse does not answer {condition.Operator}."),
                }).ToList();
            }

            IOrderedEnumerable<Entity>? ordered = null;
            foreach (var order in query.Orders)
            {
                object? Key(Entity row) => order.AttributeName == query.EntityName + "id" ? row.Id : row.Contains(order.AttributeName) ? row[order.AttributeName] : null;
                ordered = ordered is null
                    ? order.OrderType == OrderType.Descending ? rows.OrderByDescending(Key) : rows.OrderBy(Key)
                    : order.OrderType == OrderType.Descending ? ordered.ThenByDescending(Key) : ordered.ThenBy(Key);
            }

            var sorted = (ordered ?? rows.OrderBy(_ => 0)).ToList();
            var collection = new EntityCollection();
            if (query.PageInfo is { Count: > 0 } paging)
            {
                var page = Math.Max(paging.PageNumber, 1);
                collection.Entities.AddRange(sorted.Skip((page - 1) * paging.Count).Take(paging.Count));
                collection.MoreRecords = sorted.Count > page * paging.Count;
            }
            else
            {
                collection.Entities.AddRange(query.TopCount is { } top ? sorted.Take(top) : sorted);
            }

            return collection;
        }
    }

    private static bool Matches(Entity row, string attribute, object? expected)
    {
        if (attribute == row.LogicalName + "id")
        {
            return Equals(row.Id, expected);
        }

        if (!row.Contains(attribute))
        {
            return false;
        }

        // A lookup condition compares the referenced id, as Dataverse does (tasks 020 and 024).
        var actual = row[attribute] switch
        {
            OptionSetValue option => option.Value,
            EntityReference reference => reference.Id,
            var value => value,
        };
        return Equals(actual, expected) || (actual is int a && expected is int b && a == b);
    }

    /// <summary>Every transaction applied, as the (table, id) of each row it wrote, in order.</summary>
    public List<IReadOnlyList<(string Table, Guid Id)>> Transactions { get; } = new();

    /// <summary>When set and it returns an exception, the next transaction throws it and applies nothing (a fault, or a timeout).</summary>
    public Func<Exception?>? TransactionFault { get; set; }

    /// <summary>When set and it returns an exception, the next transaction is APPLIED and then throws it (a timeout after the commit).</summary>
    public Func<Exception?>? TransactionFaultAfterCommit { get; set; }

    /// <summary>Arms a crash: the first run write that turns <paramref name="condition"/> true is applied, then throws.</summary>
    public void CrashAfter(Func<IntakeRunState, bool> condition) => _crash = condition;

    public void Seed(Entity row)
    {
        lock (_gate)
        {
            var copy = Copy(row);
            copy["versionnumber"] = ++_version;
            _rows[(row.LogicalName, row.Id)] = copy;
        }
    }

    public IReadOnlyList<Entity> All(string table)
    {
        lock (_gate)
        {
            return _rows.Where(r => r.Key.Item1 == table).Select(r => Copy(r.Value)).ToList();
        }
    }

    public Entity Get(string table, Guid id)
    {
        lock (_gate)
        {
            return Copy(_rows[(table, id)]);
        }
    }

    public IReadOnlyList<WriteRecord> RunWrites(Guid runId) => Writes.Where(w => w.Entity == IntakeRunStore.RunEntity && w.Id == runId).ToList();

    private void Apply(string table, Guid id, string? expectedVersion, Dictionary<string, object> fields)
    {
        lock (_gate)
        {
            if (!_rows.TryGetValue((table, id), out var row))
            {
                throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "does not exist");
            }

            if (expectedVersion is not null && expectedVersion != Convert.ToString(row["versionnumber"]))
            {
                throw new DBConcurrencyException("changed since it was read");
            }

            if (table == IntakeRunStore.RunEntity && RunWriteHook is { } hook
                && hook(IntakeRunState.Parse(fields.TryGetValue(IntakeRunStore.RunState, out var next) ? next as string : row.GetAttributeValue<string>(IntakeRunStore.RunState)), fields) is { } fault)
            {
                throw fault;
            }

            var before = table == IntakeRunStore.RunEntity ? IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState)) : null;
            Writes.Add(new WriteRecord(table, id, fields.ToDictionary(f => f.Key, f => f.Value is DBNull ? null : (object?)f.Value)));
            foreach (var (column, value) in fields)
            {
                if (value is DBNull)
                {
                    row.Attributes.Remove(column);
                }
                else
                {
                    row[column] = value;
                }
            }

            row["versionnumber"] = ++_version;

            if (before is not null && _crash is { } crash)
            {
                var after = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
                if (!crash(before) && crash(after))
                {
                    _crash = null;
                    throw new InjectedCrashException();
                }
            }
        }
    }

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        return copy;
    }
}

internal sealed class InjectedCrashException() : Exception("injected crash after the stage persisted");

/// <summary>Captures every log line with the scopes active when it was written.</summary>
internal sealed class CapturingLoggerProvider
{
    private readonly AsyncLocal<ImmutableStack> _scopes = new();

    public ConcurrentQueue<(string Message, IReadOnlyList<object?> Scopes)> Entries { get; } = new();

    public ILogger<T> CreateLogger<T>() => new Logger<T>(this);

    /// <summary>Every log line and every scope value, as text, for content checks.</summary>
    public string AllText() => string.Join("\n", Entries.Select(e =>
        e.Message + " | " + string.Join(";", e.Scopes.Select(s => s is IEnumerable<KeyValuePair<string, object?>> kv
            ? string.Join(",", kv.Select(p => $"{p.Key}={p.Value}"))
            : s?.ToString()))));

    private sealed record ImmutableStack(object? Head, ImmutableStack? Tail);

    private sealed class Logger<T>(CapturingLoggerProvider owner) : ILogger<T>
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            var previous = owner._scopes.Value;
            owner._scopes.Value = new ImmutableStack(state, previous);
            return new Pop(() => owner._scopes.Value = previous!);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var scopes = new List<object?>();
            for (var s = owner._scopes.Value; s is not null; s = s.Tail)
            {
                scopes.Add(s.Head);
            }

            owner.Entries.Enqueue((formatter(state, exception) + (exception is null ? string.Empty : " " + exception), scopes));
        }
    }

    private sealed class Pop(Action pop) : IDisposable
    {
        public void Dispose() => pop();
    }
}

internal static class IntakeAssertions
{
    /// <summary>True when the scope set carries the correlation id under <c>CorrelationId</c>.</summary>
    public static bool HasCorrelation(IReadOnlyList<object?> scopes, string correlationId) =>
        scopes.OfType<IEnumerable<KeyValuePair<string, object?>>>()
            .Any(s => s.Any(p => p.Key == "CorrelationId" && Equals(p.Value?.ToString(), correlationId)));

    public static string Json(object? value) => JsonSerializer.Serialize(value);
}
