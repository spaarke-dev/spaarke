using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Data;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// An in-memory <c>sprk_event</c> table for recalculation (task 413a-3): the real executor (<see cref="PlanExecutor"/> with the real
/// <see cref="CreateTaskHandler"/>) creates the Tasks, the real engine route (<see cref="EngineEventWriter"/>, the trust-order guard,
/// <see cref="UpdateFieldHandler"/> with its K3 check, <see cref="HeldFieldChange"/>) writes them, and one in-memory intent-key alternate key
/// holds every claim: the Tasks', the held changes' and the D7 claim-only rows'. Row versions are checked, so a person's edit in between is a
/// conflict. The Secure Record setup is the one <c>UpdateFieldHandlerTests</c> uses.
/// <para>Task 405n: the world also holds the right's renewal rows, the releases and the right's grant date, for the renewal guard (the real one, over a lease
/// that ends by its own clock). A plan without a renewal part meets none of it.</para>
/// </summary>
internal sealed class RecalculationWorld
{
    public static readonly Guid Action = Guid.Parse("413a3000-0000-4000-8000-0000000000a1");
    public static readonly Guid OtherAction = Guid.Parse("413a3000-0000-4000-8000-0000000000a2");
    public static readonly Guid Right = Guid.Parse("413a3000-0000-4000-8000-0000000000b1");
    public static readonly Guid Family = Guid.Parse("413a3000-0000-4000-8000-0000000000b2");
    public static readonly Guid App = Guid.Parse("413a3000-0000-4000-8000-000000000a99");
    public static readonly Guid Person = Guid.Parse("413a3000-0000-4000-8000-0000000005e1");
    public static readonly Guid SecureUnit = Guid.Parse("413a3000-0000-4000-8000-000000000b01");
    public static readonly Guid SecureTeam = Guid.Parse("413a3000-0000-4000-8000-000000000c01");
    public static readonly Guid OrdinaryTeam = Guid.Parse("413a3000-0000-4000-8000-000000000c02");
    public static readonly Guid SecureMatter = Guid.Parse("413a3000-0000-4000-8000-000000000d01");
    public static readonly Guid OtherSecureMatter = Guid.Parse("413a3000-0000-4000-8000-000000000d03");
    public static readonly Guid OrdinaryMatter = Guid.Parse("413a3000-0000-4000-8000-000000000d02");

    public const string RuleKey = "US-PAT-OA-3MO";
    public const string Release1 = "docketing/us/2027.Q1.1";
    public const string Release2 = "docketing/us/2027.Q1.2";
    public static readonly string Hash1 = "sha256:" + new string('a', 64);
    public static readonly string Hash2 = "sha256:" + new string('b', 64);

    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
    private int _ids;

    public RecalculationWorld()
    {
        Creator = new ClaimTable(this);
        Rows[Action] = new Entity(EngineEventColumns.Table, Action) { [EventStateColumns.StateCode] = new OptionSetValue(0) };
        Rows[OtherAction] = new Entity(EngineEventColumns.Table, OtherAction) { [EventStateColumns.StateCode] = new OptionSetValue(0) };
        Rows[Action].RowVersion = "1";
        Rows[OtherAction].RowVersion = "1";
        Matters[SecureMatter] = new Entity("sprk_matter", SecureMatter) { ["owningteam"] = new EntityReference("team", SecureTeam), ["sprk_issecure"] = true };
        Matters[OtherSecureMatter] = new Entity("sprk_matter", OtherSecureMatter) { ["owningteam"] = new EntityReference("team", SecureTeam), ["sprk_issecure"] = true };
        Matters[OrdinaryMatter] = new Entity("sprk_matter", OrdinaryMatter) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };
        // The IP right and family are ownership parents of an event (RecordOwnershipResolver): the secure-root walk reads them, as it does a matter.
        IpRights[Right] = new Entity("sprk_ipright", Right) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };
        IpFamilies[Family] = new Entity("sprk_ipfamily", Family) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };

        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, _) => Task.FromResult(Query(query)));
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(App));
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.Is<string[]>(c => c.SequenceEqual(new[] { "versionnumber" })), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken _) =>
            {
                Steps.Add("version");
                return Task.FromResult(new Entity(EngineEventColumns.Table, id) { ["versionnumber"] = long.Parse(Rows[id].RowVersion, CultureInfo.InvariantCulture) });
            });
        // An Action by its id, with the check's columns: what the secure check of an Action reads (task 405ad).
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.Is<string[]>(c => c.Contains(EngineEventColumns.EngineSeal)), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] columns, CancellationToken _) =>
            {
                BeforeAction?.Invoke(id);
                return Rows.TryGetValue(id, out var row)
                    ? Task.FromResult(Copy(row, new ColumnSet(columns)))
                    : Task.FromException<Entity>(new System.ServiceModel.FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" }));
            });
        // Whether an Action exists: what the question about a deleted source Action reads.
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.Is<string[]>(c => c.SequenceEqual(new[] { "sprk_eventid" })), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken _) =>
            {
                BeforeSource?.Invoke();
                return Rows.ContainsKey(id)
                    ? Task.FromResult(new Entity(EngineEventColumns.Table, id))
                    : Task.FromException<Entity>(new System.ServiceModel.FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969 }, "Does Not Exist"));
            });
        Lease.Renewed = _ => Steps.Add("lease renewed");
        _dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, version, fields, _) =>
            {
                BeforeUpdate?.Invoke(id);
                var row = Rows[id];
                if (row.RowVersion != version)
                    throw new DBConcurrencyException("the row changed");
                Steps.Add("write");
                Updates.Add((id, fields));
                foreach (var (column, value) in fields)
                    row[column] = value;
                row["modifiedby"] = new EntityReference("systemuser", App);
                Bump(row);
                return Task.CompletedTask;
            });
        _dataverse.Setup(d => d.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table,
                It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .Returns<string, List<(Guid id, Dictionary<string, object> fields, long rowVersion)>, CancellationToken>((_, updates, _) =>
            {
                BeforeBulkUpdate?.Invoke();
                if (updates.Any(u => Rows[u.id].RowVersion != u.rowVersion.ToString(CultureInfo.InvariantCulture)))
                    throw new DBConcurrencyException("a row changed");
                Steps.Add("bulk write");
                foreach (var (id, fields, _) in updates)
                {
                    foreach (var (column, value) in fields)
                        Rows[id][column] = value is DBNull ? null : value;
                    Rows[id]["modifiedby"] = new EntityReference("systemuser", App);
                    Bump(Rows[id]);
                }

                return Task.CompletedTask;
            });
    }

    /// <summary>The stored change sets, for the acceptance (task 405n, slice 2c).</summary>
    public ChangeSetStoreRig ChangeSets { get; } = new();

    /// <summary>Runs inside the all-or-nothing update of several rows, before its version checks.</summary>
    public Action? BeforeBulkUpdate { get; set; }

    public AcceptHeldChangeService Accept() => new(_dataverse.Object, Fields(), Guard(), ChangeSets.Store, Judge(), Log.For<AcceptHeldChangeService>());

    /// <summary>Runs inside the conditional update, before its version check: a test changes the row there to force a conflict.</summary>
    public Action<Guid>? BeforeUpdate { get; set; }

    // ── Corrected completion Actions (task 405ad) ──

    /// <summary>The right's settled mistakes; none unless a test adds one.</summary>
    public SettledMistakes Mistakes { get; } = new();

    public CorrectedCompletionActions Judge() => Mistakes.Judge(Creator);

    public IGenericEntityService Dataverse => _dataverse.Object;

    /// <summary>The Actions the renewal guard's requests named, in order.</summary>
    public List<Guid> Asked { get; } = [];

    /// <summary>The Action <paramref name="id"/> as the engine's completion Action of <paramref name="period"/>, of the type <paramref name="typeCode"/>.</summary>
    public Entity AddCompletion(Guid id, string typeCode, int period, Guid? right = null) => Rows[id] = new Entity(EngineEventColumns.Table, id)
    {
        RowVersion = "1",
        [EventStateColumns.StateCode] = new OptionSetValue(0),
        ["createdby"] = new EntityReference("systemuser", App),
        ["modifiedby"] = new EntityReference("systemuser", App),
        [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
        [EngineEventColumns.RuleKey] = SettledMistakes.RuleKey,
        [EngineEventColumns.RuleVersion] = SettledMistakes.RuleVersion.ToString(CultureInfo.InvariantCulture),
        [EngineEventColumns.ReleaseId] = Release1,
        [EngineEventColumns.ContentHash] = Hash1,
        [EngineEventColumns.IntentKey] = CompletionActionKey.For(right ?? Right, typeCode, period),
        [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right ?? Right),
        ["sprk_eventtypecode"] = typeCode,
    }.Sealed();

    // ── Renewals (task 405n) ──

    /// <summary>The lease of the renewal guard.</summary>
    public ExpiringLease Lease { get; } = new();

    /// <summary>The renewal switch.</summary>
    public bool SwitchedOn { get; set; } = true;

    /// <summary>The right's grant date: the fact the renewal dates follow from.</summary>
    public LocalDate Grant { get; set; } = new(2022, 6, 1);

    /// <summary>The release in force; null: none is.</summary>
    public string? InForce { get; set; } = Release2;

    /// <summary>The right's renewal rows (<c>sprk_iprenewal</c>).</summary>
    public Dictionary<Guid, Entity> Renewals { get; } = new();

    /// <summary>Runs before a query of the table it is given answers: a fault, or another writer.</summary>
    public Action<string>? BeforeQuery { get; set; }

    /// <summary>Runs before an Action is read by its id for the secure check: a fault.</summary>
    public Action<Guid>? BeforeAction { get; set; }

    /// <summary>Runs before it is read whether a source Action exists: a fault.</summary>
    public Action? BeforeSource { get; set; }

    /// <summary>Runs before the facts are read: a fault.</summary>
    public Action? BeforeFacts { get; set; }

    /// <summary>Runs after the facts were read, before they are compared: another writer.</summary>
    public Action? AfterFacts { get; set; }

    /// <summary>What the renewal guard and the writes did, in order.</summary>
    public List<string> Steps { get; } = [];

    public static string HashOf(string release) => release == Release1 ? Hash1 : Hash2;

    /// <summary>What a run of now records of <paramref name="plan"/>'s renewal parts, under the release the plan was made with.</summary>
    public ActionRenewalInputs? RenewalOf(OutcomePlan plan) =>
        RenewalInputsDouble.InputsOf(plan, Right, n => InputsNow(n, HashOf(plan.Release!))) is { } inputs
            ? new ActionRenewalInputs(Guid.Parse(plan.Source!.ActionId), Family, HashOf(plan.Release!), inputs) : null;

    private RenewalInputsRead InputsNow(RenewalInputsRead read, string releaseHash) => read with
    {
        ReleaseContentHash = releaseHash,
        Facts = RenewalGuards.WithReinstatement(
            RenewalInputsDouble.Facts(("asset.dates.grant", Spaarke.Rules.Evaluation.FactValue.OfDate(Grant))), Right, Reinstatements),
        Rows = IpRenewalRowReader.ReadRightAsync(_dataverse.Object, Right, CancellationToken.None).GetAwaiter().GetResult(),
    };

    /// <summary>The row of a renewal period of the right, as the engine's writer left it: open, unless the test gives it an outcome.</summary>
    public Entity AddPeriod(int period, int? outcome = null)
    {
        var id = Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(Right, null, period);
        return Renewals[id] = new Entity(IpRenewalPeriodWriter.Table, id)
        {
            RowVersion = "1",
            [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Right),
            [IpRenewalPeriodWriter.PeriodColumn] = period,
            [IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", App),
            [IpRenewalDecisionRules.OutcomeColumn] = outcome is { } value ? new OptionSetValue(value) : null,
        };
    }

    /// <summary>The records of the right's reinstatements (task 405d), as IP's reader gets them at every read, and what the facts say of them; none unless a test
    /// adds one.</summary>
    public List<Entity> Reinstatements { get; } = [];

    /// <summary>The fault of the guard's own read of <see cref="Reinstatements"/>; the facts are read without it.</summary>
    public Exception? ReinstatementsFault { get; set; }

    private IpReinstatementReader ReinstatementReader() => RenewalGuards.Reinstatements(() => ReinstatementsFault is { } fault ? throw fault : Reinstatements);

    private RenewalRightGuard Guard() => RenewalGuards.Guard(_dataverse.Object, new WorldInputs(this), Lease, ReinstatementReader());

    /// <summary>The inputs of now, from the world: the release in force, the grant date and the renewal rows.</summary>
    private sealed class WorldInputs(RecalculationWorld world) : RenewalInputsReader(
        world._dataverse.Object, new ServiceCollection().BuildServiceProvider(), TimeProvider.System,
        RenewalGuards.Switch(world.SwitchedOn), NullLogger<RenewalInputsReader>.Instance)
    {
        /// <summary>The run's Action is about the run's right: these rows hold no right.</summary>
        public override Task<RunActionNow> ReadRunActionAsync(PlanExecutionRequest request, CancellationToken ct) =>
            Task.FromResult(new RunActionNow(null, request.RightId, null));

        protected override Task<RenewalInputsRead?> ReadAsAsync(PlanExecutionRequest request, FactCaller caller, RunActionNow? action, CancellationToken ct)
        {
            world.Steps.Add("facts");
            world.Asked.Add(request.ActionEventId);
            world.BeforeFacts?.Invoke();
            var read = world.InputsNow(RenewalInputsDouble.Now(request.RightId), HashOf(world.InForce ?? throw new InvalidOperationException("no release in force")));
            world.AfterFacts?.Invoke();
            return Task.FromResult<RenewalInputsRead?>(read);
        }
    }

    /// <summary>Every <c>sprk_event</c> row by id: the Actions, the Tasks, the held changes and the claim-only rows.</summary>
    public Dictionary<Guid, Entity> Rows { get; } = new();

    public Dictionary<Guid, Entity> Matters { get; } = new();

    /// <summary>The IP rights (the engine right <see cref="Right"/> among them) and families, ordinary-owned: ownership parents of an event.</summary>
    public Dictionary<Guid, Entity> IpRights { get; } = new();

    public Dictionary<Guid, Entity> IpFamilies { get; } = new();

    public List<(Guid Id, Dictionary<string, object> Fields)> Updates { get; } = [];

    public ClaimTable Creator { get; }

    /// <summary>The rows the engine created (everything but the two Actions), in create order.</summary>
    public IReadOnlyList<Entity> EngineRows => Rows.Values.Where(r => r.Id != Action && r.Id != OtherAction)
        .OrderBy(r => r.GetAttributeValue<int>("test_order")).ToList();

    /// <summary>The rows matching reads, returned in reverse create order (the matching must not depend on the order Dataverse answers in).</summary>
    public bool ReverseReads { get; set; }

    public CapturedLog Log { get; } = new();

    // ── Plans ──

    public static PlanRuleReference Rule(int version) => new() { RuleKey = RuleKey, Version = version, ContentHash = version == 1 ? Hash1 : Hash2 };

    public static CreateTaskIntent TaskIntent(string member, int version, LocalDate? due, LocalDate? finalDue = null, Guid? action = null) => new()
    {
        IntentId = IntentId.Compute((action ?? Action).ToString("D"), Rule(version), IntentKind.CreateTask, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = new DerivationTrace { Rule = Rule(version), EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
        EventKind = PlanEventKind.Task,
        TypeCode = "PAT.RESP.OA",
        BlockId = "block-1",
        DueDate = due,
        FinalDueDate = finalDue,
    };

    public static string EngineOf(string release) => release == Release1 ? "engine-1" : "engine-2";

    public static string CalendarOf(string release) => release == Release1 ? "USPTO 2027.1" : "USPTO 2027.2";

    public static OutcomePlan Plan(string release, params PlanIntent[] intents) => PlanFor(Action, release, intents);

    public static OutcomePlan PlanFor(Guid action, string release, params PlanIntent[] intents) => new()
    {
        SchemaVersion = OutcomePlan.SupportedSchemaVersion,
        Source = new PlanSource { ActionId = action.ToString("D"), ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED" },
        AsOf = new LocalDate(2026, 12, 1),
        Release = release,
        // D11: each release is evaluated by its own engine and calendar versions, so apply and rollback show which stamp they wrote.
        EngineVersion = EngineOf(release),
        CalendarVersions = [CalendarOf(release)],
        Intents = intents,
        Diagnostics = [],
    };

    // ── The services ──

    public PlanExecutor Executor() =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), Creator);

    /// <summary>A <c>rules.evaluate</c> run of <paramref name="plan"/> through the real executor.</summary>
    public Task<PlanExecutionResult> EvaluateAsync(OutcomePlan plan, Guid run, string release, Guid? action = null) =>
        Executor().ExecuteAsync(new PlanExecutionRequest(run, action ?? Action, Right, null, release, "settings-1", "corr-413a3", plan,
            RenewalInputs: RenewalInputsDouble.InputsOf(plan, Right), Caller: Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun()), CancellationToken.None);

    /// <summary>A check pass of the renewal <paramref name="period"/> of <paramref name="plan"/>, over the same rows and the same lease as the apply (task 405n).</summary>
    public Task<PlanExecutionResult> CheckPassAsync(OutcomePlan plan, Guid run, int period) =>
        RunAsync(plan, run, new RenewalCheckPeriod($"period:{period}", [RuleKey]));

    /// <summary>
    /// An ordinary <c>rules.evaluate</c> run of <paramref name="plan"/> with the real guards over the world's rows (task 405n), or a check pass of
    /// <paramref name="check"/>. <see cref="EvaluateAsync"/>'s guards see an empty environment.
    /// </summary>
    public Task<PlanExecutionResult> RunAsync(OutcomePlan plan, Guid run, RenewalCheckPeriod? check = null, Guid? action = null) =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), Creator, entities: _dataverse.Object, inputs: new WorldInputs(this), lease: Lease, tasks: _dataverse.Object, runs: Recorder(), reinstatements: ReinstatementReader())
            .ExecuteAsync(new PlanExecutionRequest(run, action ?? Action, Right, Family, plan.Release!, "settings-1", "corr-405n", plan,
                RenewalInputs: RenewalOf(plan)?.Inputs, Caller: FactCaller.ForBackgroundRun(), CheckPeriod: check), CancellationToken.None);

    public EngineEventWriter Writer() =>
        new(_dataverse.Object, new TrustOrderManualValueGuard(Mock.Of<IOptionsMonitor<FieldWriteOptions>>(m => m.CurrentValue == new FieldWriteOptions())),
            NullLogger<EngineEventWriter>.Instance);

    public UpdateFieldHandler Fields() =>
        new(Writer(),
            new HeldFieldChange(Creator, NullLogger<HeldFieldChange>.Instance), _dataverse.Object,
            new SecureChildShareSynchronizer(_dataverse.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
                new ConfigurationBuilder().Build(), NullLogger<SecureChildShareSynchronizer>.Instance),
            NullLogger<UpdateFieldHandler>.Instance);

    /// <summary>The run rows, which hold what a person left out when recording an Action (task 408b-2). None unless a test adds one.</summary>
    public Evaluation.RunRowsFake Runs { get; init; } = new() { Identity = App };

    public RunRecorder Recorder() => new(Runs.Service, Mock.Of<IRecordOwnershipResolver>(MockBehavior.Strict), TimeProvider.System, Log.For<RunRecorder>());

    public RecalculationService Service() => new(_dataverse.Object, Fields(), Creator, Guard(), Judge(), Recorder(), Log.For<RecalculationService>());

    public RollbackService Rollback() => new(_dataverse.Object, Fields(), Guard(),
        new Sprk.Bff.Api.Services.Rules.Store.RuleStore(_dataverse.Object, null!, null!, NullLogger<Sprk.Bff.Api.Services.Rules.Store.RuleStore>.Instance), Judge(), Recorder(), Log.For<RollbackService>());

    /// <summary>
    /// The real undo (task 403) of the Action as a completion Action, over this table (D9). The Action is made an engine row, and its
    /// evaluation run a Completed row this application alone wrote, so the undo decides on the rows alone.
    /// </summary>
    public UndoService Undo()
    {
        var action = Rows[Action];
        action[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        action[EngineEventColumns.RuleKey] = "US-PAT-RENEWAL";
        action[EngineEventColumns.RuleVersion] = "1";
        action[EngineEventColumns.ReleaseId] = Release1;
        action[EngineEventColumns.ContentHash] = Hash1;
        action["createdby"] = new EntityReference("systemuser", App);
        action.Sealed();

        var runId = RunRecorder.RunIdFor(Action, Right, EvaluateActionJobHandler.DefaultPassKey);
        var state = new RulesRunState
        {
            RunId = runId,
            ActionEventId = Action,
            RightId = Right,
            PassKey = EvaluateActionJobHandler.DefaultPassKey,
            AsOf = "2026-12-09",
            EvaluatedAt = "2026-12-09T12:00:00Z",
            Status = RulesRunStatus.Completed,
        };
        var run = new Entity(RunRecorder.RunEntity, runId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation),
            [RunRecorder.ResultColumn] = state.Serialize(),
            ["createdby"] = new EntityReference("systemuser", App),
            ["modifiedby"] = new EntityReference("systemuser", App),
        };
        var runs = new Mock<IGenericEntityService>();
        runs.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        runs.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, runId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(run);
        return new UndoService(
            _dataverse.Object, new RunRecorder(runs.Object, Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
            NullLogger<UndoService>.Instance);
    }

    public Task<RecalculationChangeSet> ComputeAsync(Guid run, OutcomePlan plan, string release) =>
        ComputeAsync(run, [new RecalculationInput(Action, plan, release, Right) { Renewal = RenewalOf(plan) }]);

    /// <summary>The change set of <paramref name="inputs"/>, all of one release, as the recalculation job computes it.</summary>
    public Task<RecalculationChangeSet> ComputeAsync(Guid run, IReadOnlyList<RecalculationInput> inputs, ChangeSetOrigin origin = ChangeSetOrigin.Release) =>
        Service().ComputeAsync(run, inputs[0].ReleaseId, origin, inputs, [], CancellationToken.None);

    // ── Reading and editing ──

    public Entity TaskOf(string member) =>
        EngineRows.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == member
                               && r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.OA");

    public static DateOnly? DateOf(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } stored ? DateOnly.FromDateTime(stored) : null;

    /// <summary>A person's edit through a form: the value changes, the provenance does not, the row is modified by the person.</summary>
    public void PersonEdits(Guid id, string column, DateOnly value)
    {
        var row = Rows[id];
        row[column] = value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        row["modifiedby"] = new EntityReference("systemuser", Person);
        Bump(row);
    }

    /// <summary>Another write to a row that changes no date: only its version and <paramref name="column"/> move.</summary>
    public void Edit(Guid id, string column, object value)
    {
        Rows[id][column] = value;
        Bump(Rows[id]);
    }

    /// <summary>The member keys of the engine's Tasks, in create order.</summary>
    public List<string> Members() => EngineRows.Where(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.OA")
        .Select(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey)).ToList();

    internal Guid NextId() => new($"413a3000-0000-4000-8000-1{Interlocked.Increment(ref _ids):D11}");

    private static void Bump(Entity row)
    {
        var next = long.Parse(row.RowVersion ?? "0", CultureInfo.InvariantCulture) + 1;
        row.RowVersion = next.ToString(CultureInfo.InvariantCulture);
        row["versionnumber"] = next;
    }

    private EntityCollection Query(QueryExpression query)
    {
        BeforeQuery?.Invoke(query.EntityName);
        switch (query.EntityName)
        {
            case IpRenewalPeriodWriter.Table:
                Steps.Add(query.Criteria.Filters.Count > 0 ? "rows" : "period row");
                return new EntityCollection(Renewals.Values.Where(r => Matches(r, query)).Select(r => Copy(r, query.ColumnSet)).ToList());
            case IpRenewalPeriodWriter.RightTable when query.ColumnSet.Columns.Contains(IpRenewalPeriodWriter.RightStateColumn):
                return new EntityCollection([new Entity(IpRenewalPeriodWriter.RightTable, Right) { [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0) }]);
            case "sprk_ruleset":
                Steps.Add("release in force");
                return new EntityCollection(new[] { Release1, Release2 }.Where(r => InForce is not null)
                    .Select(r => Store.RulesStoreRig.ReleaseRow(r, HashOf(r), r == InForce ? new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc) : new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)))
                    .OrderByDescending(r => r.GetAttributeValue<DateTime>(Sprk.Bff.Api.Services.Rules.Release.ReleaseManifestRow.AppliedOnColumn)).ToList());
            // The Secure Record business unit and its owner team (SecureChildShareSynchronizer's resolution).
            case "businessunit":
                return new EntityCollection([new Entity("businessunit", SecureUnit)]);
            case "team":
                return new EntityCollection([new Entity("team", SecureTeam)]);
            case "sprk_matter":
                return new EntityCollection(Matters.Values.Where(m => Matches(m, query)).Select(m => Copy(m, query.ColumnSet)).ToList());
            case "sprk_ipright":
                return new EntityCollection(IpRights.Values.Where(r => Matches(r, query)).Select(r => Copy(r, query.ColumnSet)).ToList());
            case "sprk_ipfamily":
                return new EntityCollection(IpFamilies.Values.Where(r => Matches(r, query)).Select(r => Copy(r, query.ColumnSet)).ToList());
            case EngineEventColumns.Table:
                var found = Rows.Values.Where(r => Matches(r, query)).OrderBy(r => r.GetAttributeValue<int>("test_order")).ToList();
                if (ReverseReads)
                    found.Reverse();
                return new EntityCollection(found.Take(query.TopCount ?? int.MaxValue).Select(r => Copy(r, query.ColumnSet)).ToList());
            default:
                throw new NotSupportedException("The recalculation world has no table " + query.EntityName);
        }
    }

    private static bool Matches(Entity row, QueryExpression query) => Matches(row, query.Criteria);

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
        return parts.Count == 0 || (filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p));
    }

    private static bool Matches(Entity row, ConditionExpression c)
    {
        var actual = c.AttributeName == row.LogicalName + "id" ? row.Id : (row.Contains(c.AttributeName) ? row[c.AttributeName] : null);
        var plain = actual switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue choice => choice.Value,
            _ => actual,
        };
        return c.Operator switch
        {
            ConditionOperator.Equal => Equals(plain, c.Values.Single()),
            ConditionOperator.In => c.Values.Any(v => Equals(plain, v)),
            ConditionOperator.Null => plain is null,
            _ => throw new NotSupportedException("The recalculation world does not evaluate " + c.Operator),
        };
    }

    /// <summary>
    /// The row as Dataverse returns it (uac-r2 pass 1 F3-1): only the columns the query asked for, plus the id and row version, so a column a
    /// service forgets to read is absent in the tests too. <c>test_order</c> is the world's own and never returned.
    /// </summary>
    private static Entity Copy(Entity source, ColumnSet columns)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var (column, value) in source.Attributes)
        {
            if (columns.AllColumns || columns.Columns.Contains(column))
                copy[column] = value;
        }

        return copy;
    }

    /// <summary>
    /// The intent-key alternate key over the world's <c>sprk_event</c> table, as <see cref="EngineEventCreator"/> uses it: the real create body
    /// (<see cref="EngineEventCreator.BodyOf"/>, which throws on anything the creator refuses), one row per intent key, whoever creates it.
    /// </summary>
    internal sealed class ClaimTable(RecalculationWorld world) : IEngineEventCreator
    {
        private static readonly HashSet<string> DateColumns = [EventStateColumns.DueDate, EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate];
        private static readonly HashSet<string> ChoiceColumns = [EngineEventColumns.Source, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand];
        private int _order;

        public List<(EngineRunRoute Route, EngineEventCreate Create)> Creates { get; } = [];

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var body = EngineEventCreator.BodyOf(route, create);
            if (world.Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == create.IntentKey) is { } holder)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder.Id));

            Creates.Add((route, create));
            var row = new Entity(EngineEventColumns.Table, world.NextId())
            {
                // Dataverse fills the default status on a create that names none (the engine never names one: issue #3933): Draft.
                [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Draft),
                [EventStateColumns.StateCode] = new OptionSetValue(0),
                ["createdby"] = new EntityReference("systemuser", App),
                ["modifiedby"] = new EntityReference("systemuser", App),
                [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, create.SourceActionId),
                [EngineEventCreator.RegardingEventColumn] = new EntityReference(EngineEventColumns.Table, create.SourceActionId),
                // Task 411c R3: the bind the body carries (sprk_EngineRight@odata.bind), stored as the lookup it sets.
                [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, create.EngineRightId),
                ["test_order"] = Interlocked.Increment(ref _order),
                ["versionnumber"] = 1L,
            };
            row.RowVersion = "1";
            foreach (var (column, value) in body.Where(b => !b.Key.Contains('@', StringComparison.Ordinal)))
            {
                row[column] = value switch
                {
                    int choice when ChoiceColumns.Contains(column) => new OptionSetValue(choice),
                    string text when DateColumns.Contains(column) =>
                        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                    _ => value,
                };
            }

            world.Rows[row.Id] = row.Sealed();
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, row.Id));
        }

        /// <summary>Runs after a claim's holder was read: another writer.</summary>
        public Action<Guid>? ClaimFound { get; set; }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
        {
            var row = world.Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey);
            // Task 405a: the creator's own verdict on the stored row (creator only; resumable when nobody else modified it).
            var holder = row is null ? null : EngineEventCreator.HolderOf(row, App);
            if (holder is not null)
                ClaimFound?.Invoke(holder.EventId);
            return Task.FromResult(holder);
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(world.Rows.Remove(eventId));
    }
}

/// <summary>Every log line the services write, formatted (ADR-015: the tests check no value reaches a log).</summary>
internal sealed class CapturedLog
{
    private readonly List<string> _lines = [];
    private readonly List<string> _errors = [];

    /// <summary>The lines written as errors.</summary>
    public IReadOnlyList<string> Errors
    {
        get
        {
            lock (_lines)
                return [.. _errors];
        }
    }

    public string Text
    {
        get
        {
            lock (_lines)
                return string.Join("\n", _lines);
        }
    }

    public void Clear()
    {
        lock (_lines)
        {
            _lines.Clear();
            _errors.Clear();
        }
    }

    public ILogger<T> For<T>() => new Logger<T>(this);

    private sealed class Logger<T>(CapturedLog log) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (log._lines)
            {
                log._lines.Add(formatter(state, exception));
                if (logLevel == LogLevel.Error)
                    log._errors.Add(log._lines[^1]);
            }
        }
    }
}
