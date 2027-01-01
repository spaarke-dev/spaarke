using System.Globalization;
using System.ServiceModel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Runs = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;

/// <summary>
/// The shared arrangement of the workflow runner's tests (spaarke-ai-platform-consolidation-r1 task 063h). REAL: the handler, the row store, the
/// registry, the access check, the per-person evaluator it asks (one per scope, from a real service provider), the run records and their
/// recorder. SUBSTITUTED at the boundaries only (ADR-038): the Dataverse rows (<see cref="ContractRunDataverse"/>: row versions, duplicate ids), the
/// principal-access answer, the No Access guard's answer, the ownership resolver, and the workflow.
/// </summary>
internal sealed class DurableRunWorld : IDisposable
{
    public const string RunTable = "sprk_processingjob";
    public const string WorkflowKey = "compare";
    public const string HarnessKey = "wf:compare";
    public const string Correlation = "0f3c2b1a-0000-4000-8000-00000000063f";

    public static readonly Guid Starter = Guid.Parse("5a5e063f-0000-4000-8000-0000000000b0");
    public static readonly Guid DocumentA = Guid.Parse("7a5e063f-0000-4000-8000-0000000000aa");
    public static readonly Guid DocumentB = Guid.Parse("7a5e063f-0000-4000-8000-0000000000ab");
    public static readonly Guid Matter = Guid.Parse("7a5e063f-0000-4000-8000-0000000000ad");
    public static readonly Guid SecureTeam = Guid.Parse("8a5e063f-0000-4000-8000-0000000000f0");
    private static readonly Guid SecureUnit = Guid.Parse("8a5e063f-0000-4000-8000-0000000000f1");

    private readonly ServiceProvider _provider;

    public DurableRunWorld(DurableStepDefinition[]? steps = null, RunArgumentSchema? arguments = null, bool recordsOn = true)
    {
        Workflow = new ScriptedWorkflow(steps ?? [new("read"), new("compare"), new("report")], arguments ?? RunArgumentSchema.Undeclared);
        Options.CurrentValue.Workflows[WorkflowKey] = new DurableWorkflowSwitch { Enabled = true };
        SeedPerson();
        Rows.Seed(new Entity("businessunit", SecureUnit) { ["name"] = "Secure Record", ["businessunitid"] = SecureUnit });
        SeedTeam(SecureTeam);

        Entities.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken _) =>
            {
                var row = Rows.Row(table, id) ?? throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969 }, "does not exist");
                row.RowVersion = row.GetAttributeValue<long>(ContractRunDataverse.Version).ToString(CultureInfo.InvariantCulture);
                return Task.FromResult(row);
            });
        Entities.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => Query?.Invoke(q) ?? Rows.RetrieveMultipleAsync(q, ct));
        Entities.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity e, CancellationToken ct) => Rows.CreateAsync(e, ct));
        Entities.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string t, Guid id, string v, Dictionary<string, object> f, CancellationToken ct) => Rows.UpdateIfRowVersionMatchesAsync(t, id, v, f, ct));
        Entities.Setup(d => d.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => table + "s");

        Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Returns((RecordOwnershipContext question, CancellationToken _) =>
            {
                Questions.Add(question);
                return OwnerAnswer is { } answer ? answer() : Task.FromResult(RecordOwnerResolution.Owned(Guid.NewGuid()));
            });

        _provider = new ServiceCollection().AddScoped(_ => Evaluator()).BuildServiceProvider();
        Access = new DurableRunAccessCheck(_provider.GetRequiredService<IServiceScopeFactory>(), Entities.Object, Time, Logs.CreateLogger<DurableRunAccessCheck>());
        Records = new Runs(Entities.Object, Microsoft.Extensions.Options.Options.Create(new AnalysisOptions { SystemRunRecordsEnabled = recordsOn }), time: Time);
        Recorder = new DurableRunRecorder(Records, new RunOnBehalfOfResolver(Entities.Object, Evaluator()), Logs.CreateLogger<DurableRunRecorder>(), Time);
    }

    public ContractRunDataverse Rows { get; } = new();

    public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

    public Mock<IRecordOwnershipResolver> Ownership { get; } = new();

    public List<RecordOwnershipContext> Questions { get; } = [];

    /// <summary>What the ownership resolver answers; a team that is not the Secure Record owner team when not set.</summary>
    public Func<Task<RecordOwnerResolution>>? OwnerAnswer { get; set; }

    public Func<QueryExpression, Task<EntityCollection>?>? Query { get; set; }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero));

    public CapturingLoggerProvider Logs { get; } = new();

    public TestMonitor Options { get; } = new();

    public ScriptedWorkflow Workflow { get; }

    public DurableRunAccessCheck Access { get; }

    public Runs Records { get; }

    public DurableRunRecorder Recorder { get; }

    public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

    public DurableRunStore Store => new(Entities.Object, Time, Access, Recorder);

    /// <summary>The documents the principal-access question answers "no rights" for: refused, and gone (the same answer).</summary>
    public HashSet<Guid> Unreadable { get; } = [];

    /// <summary>The documents the principal-access question does not answer for.</summary>
    public HashSet<Guid> Unanswered { get; } = [];

    /// <summary>The principal-access question never answers.</summary>
    public bool Hangs { get; set; }

    /// <summary>The No Access guard's answer for the matter the documents are filed under.</summary>
    public SecureShareWallOutcome Wall { get; set; } = SecureShareWallOutcome.NotSecure;

    /// <summary>Every principal-access question, in order.</summary>
    public List<(Guid User, Guid Id)> Asked { get; } = [];

    /// <summary>How many questions of one kind came before: runs at the start of each principal-access question.</summary>
    public Action<int>? OnAsk { get; set; }

    public void SeedPerson(bool disabled = false, int accessMode = 0) =>
        Rows.Seed(new Entity("systemuser", Starter) { ["isdisabled"] = disabled, ["accessmode"] = new OptionSetValue(accessMode) });

    public void SeedTeam(Guid id) => Rows.Seed(new Entity("team", id)
    {
        ["businessunitid"] = new EntityReference("businessunit", SecureUnit),
        ["name"] = "Secure Record Owners",
        ["teamtype"] = new OptionSetValue(0),
        ["isdefault"] = false,
    });

    public static DurableDocumentRunStart Start(Guid? startedBy = null, string key = "caller-key", params Guid[] documents) =>
        new(WorkflowKey, startedBy ?? Starter, documents.Length == 0 ? [DocumentA, DocumentB] : documents, key, Correlation);

    public Task<DurableRunCreation> Create(DurableDocumentRunStart start) =>
        Store.TryCreateDocumentRunAsync(start, Ownership.Object, Configuration, CancellationToken.None);

    /// <summary>A run as its starter's create leaves it.</summary>
    public async Task<Guid> StartAsync(params Guid[] documents)
    {
        var start = Start(documents: documents);
        if ((await Create(start)).Outcome != DurableRunCreateOutcome.Created)
        {
            throw new InvalidOperationException("The test's run was not created.");
        }

        return DurableRunStore.RunIdFor(start);
    }

    public DurableRunJobHandler Handler(bool withRecords = true) => new(
        Store, new DurableWorkflowRegistry([Workflow]), Access, Options, Time, Logs.CreateLogger<DurableRunJobHandler>(),
        withRecords ? Records : null, withRecords ? Recorder : null);

    public Task<JobOutcome> Deliver(Guid runId, bool final = false, string harnessKey = HarnessKey, bool withRecords = true)
    {
        var job = DurableRunJobHandler.CreateJob(runId, harnessKey, Correlation);
        job.DeliveryCount = final ? JobContract.MaxDeliveryCount : 1;
        return Handler(withRecords).ProcessAsync(job, CancellationToken.None);
    }

    public Entity Run(Guid runId) => Rows.Row(RunTable, runId)!;

    public DurableRunState State(Guid runId) => DurableRunState.Parse(Run(runId).GetAttributeValue<string>("sprk_stagestatus"), runId);

    public int Status(Guid runId) => Run(runId).GetAttributeValue<OptionSetValue>("sprk_status").Value;

    public string? ErrorCode(Guid runId) => Run(runId).GetAttributeValue<string>("sprk_errorcode");

    /// <summary>Changes the stored state from outside the run (a cancel, a stored state a test needs).</summary>
    public void Change(Guid runId, Func<DurableRunState, DurableRunState> change) => Rows.ChangeBehindTheBack(
        RunTable, runId, new Dictionary<string, object> { ["sprk_stagestatus"] = change(State(runId)).Serialize(runId) });

    public void RequestCancel(Guid runId) => Change(runId, s =>
    {
        s.CancelRequestedOn = Time.GetUtcNow();
        return s;
    });

    /// <summary>The run's record as a starter writes it.</summary>
    public void SeedRecord(
        Guid runId, string? inputContext, Guid? startedBy = null, PlaybookRunKind? kind = PlaybookRunKind.Coded, PlaybookRunTriggerSource source = PlaybookRunTriggerSource.Person)
    {
        var row = new Entity(Runs.RunEntity, runId)
        {
            [Runs.StatusColumn] = new OptionSetValue(Runs.ToRunOption(PlaybookRunState.Running)),
            [Runs.TriggerSourceColumn] = new OptionSetValue(Runs.ToTriggerSourceOption(source)),
            [Runs.TriggeredByColumn] = new EntityReference("systemuser", startedBy ?? Starter),
        };
        if (kind is { } k)
        {
            row[Runs.RunKindColumn] = new OptionSetValue((int)k);
        }

        if (inputContext is not null)
        {
            row[Runs.InputContextColumn] = inputContext;
        }

        Rows.Seed(row);
    }

    /// <summary>The result of an outside step, brought as its sender brings it; a record of its own when none is given.</summary>
    public Task<DurableExternalResultOutcome> RecordExternalResult(
        Guid runId, string step, StepResultReference? result = null, string? executionId = null) =>
        Store.RecordExternalResultAsync(
            runId, step, executionId ?? $"engine-{step}", result ?? new("record", Guid.NewGuid().ToString("D")), CancellationToken.None);

    /// <summary>Gives the run to delivery <paramref name="owner"/>, as its claim does; to nobody when null.</summary>
    public void SetClaim(Guid runId, string? owner) => Change(runId, s =>
    {
        ((IDurableRunState)s).Claim = owner is null ? null : new DurableRunClaim(owner, Time.GetUtcNow());
        return s;
    });

    /// <summary>The columns every write of the run's row used after its create.</summary>
    public IReadOnlySet<string> UpdatedColumns() =>
        Rows.ConditionalUpdates.Where(u => u.Entity == RunTable).SelectMany(u => u.Fields.Keys).ToHashSet(StringComparer.Ordinal);

    public void Dispose() => _provider.Dispose();

    /// <summary>The real evaluator over this world's boundaries; its settled answers are its own.</summary>
    private NotificationRecipientAccess Evaluator()
    {
        var probe = new Mock<CallerRecordAccessProbe>(
            new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid user, string _, Guid id, CancellationToken _) =>
            {
                OnAsk?.Invoke(Asked.Count);
                Asked.Add((user, id));
                return Hangs
                    ? new TaskCompletionSource<AccessRights?>().Task
                    : Task.FromResult<AccessRights?>(Unanswered.Contains(id) ? null : Unreadable.Contains(id) ? AccessRights.None : AccessRights.Read);
            });
        var identities = new Mock<ISystemUserIdentityResolver>();
        identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var access = new Mock<NotificationRecipientAccess>(
            probe.Object, null!, CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingmatter", Matter)), identities.Object,
            new ExternalVisibilitySeamStub().Seam, Mock.Of<IDirectThreadAccessService>(), Entities.Object, Logs.CreateLogger<NotificationRecipientAccess>())
        {
            CallBase = true,
        };
        access.Setup(a => a.WallAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, Guid _, CancellationToken _) => Task.FromResult(new SecureShareWallDecision(
                Wall, Array.Empty<Guid>(), Wall == SecureShareWallOutcome.Unverifiable ? "deny_list_unreadable" : null)));
        return access.Object;
    }

    internal sealed class TestMonitor : IOptionsMonitor<DurableRunnerOptions>
    {
        public DurableRunnerOptions CurrentValue { get; } = new();

        public DurableRunnerOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<DurableRunnerOptions, string?> listener) => null;
    }
}

/// <summary>A workflow whose steps do what the test says; a step with nothing said completes with a file of the run.</summary>
[WorkflowHost(WorkflowHost.BffRunner)]
internal sealed class ScriptedWorkflow(DurableStepDefinition[] steps, RunArgumentSchema arguments, string key = DurableRunWorld.WorkflowKey) : IDurableWorkflow
{
    public DurableWorkflowDefinition Definition { get; } = new(typeof(ScriptedWorkflow), key, steps, arguments);

    public Dictionary<string, Func<DurableStepContext, DurableStepOutcome>> Steps { get; } = new(StringComparer.Ordinal);

    public List<string> Ran { get; } = [];

    public List<DurableStepContext> Contexts { get; } = [];

    public static StepResultReference FileOf(Guid runId, string step) => new("file", $"durable-runs/{runId:N}/{step}.json");

    public Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken)
    {
        Ran.Add(step.Name);
        Contexts.Add(context);
        return Task.FromResult(Steps.TryGetValue(step.Name, out var run)
            ? run(context)
            : step.Kind == DurableStepKind.Inline
                ? DurableStepOutcome.Completed(FileOf(context.RunId, step.Name))
                : DurableStepOutcome.Waiting(
                    step.Kind == DurableStepKind.ExternalJob ? DurableWaitKind.ExternalJob : DurableWaitKind.PersonDecision, $"engine-{step.Name}"));
    }
}
