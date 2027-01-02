using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// One right, its renewal rows and its engine rows as state, with row versions that move on every write (task 405n): the real executor, guards, W3 and W5
/// over it, and a lease that ends by the world's own clock. A transaction applies whole or not at all, a create of an id that is there fails, and a write
/// that names a version applies only to that version. Reads give the columns asked for and the row version, and nothing else.
/// </summary>
internal sealed class RenewalWorld : IEngineEventCreator
{
    public const string RuleKey = "EP-PAT-ANNUITY";
    public const string DeadlineType = "PAT.ANNUITY.DEADLINE"; // the due and the grace Task share one type
    public const string InstructionType = "PAT.ANNUITY.INSTRUCTION";
    public const int Period = 4;

    public static readonly Guid ActionId = Guid.Parse("405e0000-0000-4000-8000-000000000001");
    public static readonly Guid OtherAction = Guid.Parse("405e0000-0000-4000-8000-000000000002");
    public static readonly Guid RightId = Guid.Parse("405e0000-0000-4000-8000-0000000000b1");
    public static readonly Guid OtherRight = Guid.Parse("405e0000-0000-4000-8000-0000000000b2");
    public static readonly Guid Family = Guid.Parse("405e0000-0000-4000-8000-0000000000f1");
    public static readonly Guid App = Guid.Parse("405e0000-0000-4000-8000-0000000000ee");
    public static readonly Guid Person = Guid.Parse("405e0000-0000-4000-8000-0000000000cc");
    private static readonly Guid RecordWriter = Guid.Parse("405e0000-0000-4000-8000-0000000000ab");

    public static readonly LocalDate OldGrant = new(2022, 6, 1);
    public static readonly LocalDate NewGrant = new(2022, 9, 1);

    private static readonly HashSet<string> Choices =
        [EngineEventColumns.Source, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand, EngineEventColumns.CompletionOutcome,
         EventStateColumns.StatusCode, EventStateColumns.StateCode];

    private readonly Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords _standing;
    private long _version = 100;

    public RenewalWorld()
    {
        Rights[RightId] = Stored(new Entity(IpRenewalPeriodWriter.RightTable, RightId)
        {
            [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
            [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
        }, App);
        foreach (var (action, right) in new[] { (ActionId, RightId), (OtherAction, RightId) })
        {
            Events[action] = Stored(new Entity(EngineEventColumns.Table, action)
            {
                ["sprk_eventtypecode"] = "ASSET.GRANT.RECORDED",
                ["sprk_basedate"] = new DateTime(2022, 6, 1),
                [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", right),
            }, Person);
        }

        _standing = new Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords(Records, RecordWriter);
        Lease.Renewed = id =>
        {
            if (id == RenewalRightGuard.LeaseIdOf(RightId))
                Log.Add("renew");
        };
        Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression q, CancellationToken _) =>
            {
                Log.Add("read " + NameOf(q));
                if (BeforeRead is { } hook)
                    await hook(q);
                return new EntityCollection(Table(q.EntityName).Values.Where(r => Matches(r, q.Criteria))
                    .Select(r => Projected(r, q.ColumnSet)).ToList())
                { MoreRecords = HasMore?.Invoke(q) == true };
            });
        Entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (BeforeRow is { } hook)
                    await hook(table, id);
                return Table(table).TryGetValue(id, out var row)
                    ? Projected(row, new ColumnSet(columns))
                    : throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" });
            });
        Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) => UpdateAt(table, [(id, fields, version)]));
        Entities.Setup(e => e.BulkUpdateIfRowVersionsMatchAsync(It.IsAny<string>(), It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, CancellationToken _) => UpdateAt(table, updates.Select(u => (u.id, u.fields, u.rowVersion.ToString(CultureInfo.InvariantCulture))).ToList()));
        Entities.Setup(e => e.CreateAsync(It.Is<Entity>(r => r.LogicalName == RunRecorder.RunEntity), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) =>
            {
                Runs.Add(row.Id, Stored(row, App));
                return Task.FromResult(row.Id);
            });
        Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                Apply(requests);
                Transactions++;
                return Task.CompletedTask;
            });
    }

    public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

    public Dictionary<Guid, Entity> Events { get; } = [];

    public Dictionary<Guid, Entity> Rights { get; } = [];

    public Dictionary<Guid, Entity> Renewals { get; } = [];

    public Dictionary<Guid, Entity> Records { get; } = [];

    public Dictionary<Guid, Entity> ClosedReasons { get; } = [];

    /// <summary>The right's reinstatement records. Their reads are not in <see cref="Log"/>.</summary>
    public List<Entity> Reinstatements { get; } = [];

    /// <summary>The fault of a read of <see cref="Reinstatements"/>.</summary>
    public Exception? ReinstatementsFault { get; set; }

    /// <summary>Records a reinstatement of the right that found <paramref name="lapsedPeriod"/> lapsed, as the facts and every reader see it from now on.</summary>
    public Entity Reinstate(int? lapsedPeriod, string reinstatedOn = "2026-12-01", string version = "7")
    {
        var record = Shared.Ip.IpReinstatementSamples.Record(Shared.Ip.IpReinstatementSamples.Facts(RightId, lapsedPeriod, reinstatedOn, version));
        Reinstatements.Add(record);
        return record;
    }

    /// <summary>The rows of the runs that stored their plan (<see cref="Store"/>).</summary>
    public Dictionary<Guid, Entity> Runs { get; } = [];

    public ExpiringLease Lease { get; } = new();

    /// <summary>What happened, in order: the reads by kind, "facts", "renew" (the right's own lease), "create", "w3 write".</summary>
    public List<string> Log { get; } = [];

    /// <summary>Runs before a query answers: another run, or a fault.</summary>
    public Func<QueryExpression, Task>? BeforeRead { get; set; }

    /// <summary>Whether a query answers that there are more rows than it gives.</summary>
    public Func<QueryExpression, bool>? HasMore { get; set; }

    /// <summary>Runs before one row is read by its id (the table and the id): a fault.</summary>
    public Func<string, Guid, Task>? BeforeRow { get; set; }

    /// <summary>Runs before the row that holds an intent's claim is read by its key: a fault.</summary>
    public Func<string, Task>? BeforeClaimRead { get; set; }

    /// <summary>Runs before an engine row is created.</summary>
    public Func<EngineEventCreate, Task>? BeforeCreate { get; set; }

    /// <summary>Runs after the inputs were read, before they are compared.</summary>
    public Func<Task>? AfterInputs { get; set; }

    /// <summary>The renewal switch, for the handler and for the comparison of the inputs alike.</summary>
    public bool SwitchedOn { get; set; } = true;

    /// <summary>The right's grant date, the one fact these tests change.</summary>
    public LocalDate Grant { get; set; } = OldGrant;

    /// <summary>The content hash of the release in force, for the inputs of a plan and for a read of them alike.</summary>
    public string ReleaseHash { get; set; } = RenewalInputsDouble.Now(Guid.Empty).ReleaseContentHash;

    /// <summary>The rules of the release in force, by key, with the slot each is in.</summary>
    public Dictionary<string, string> RuleSlots { get; } = new(StringComparer.Ordinal) { [RuleKey] = "RENEWAL" };

    /// <summary>The fault of a read of <see cref="RuleSlots"/>.</summary>
    public Exception? RuleSlotsFault { get; set; }

    /// <summary>The store of the release in force; null: <see cref="RuleSlots"/> answers in its place.</summary>
    public RuleStore? Rules { get; set; }

    /// <summary>The faults of the inputs read.</summary>
    public Exception? InputsFault { get; set; }

    /// <summary>The type codes that a test gives an Action, for the inputs of its plans and for a read of them alike; the others have one type.</summary>
    public Dictionary<Guid, string> ActionTypes { get; } = [];

    /// <summary>What a test changes about the inputs besides the grant date (the Action's own values); null: the Action is gone.</summary>
    public Func<RenewalInputsRead, RenewalInputsRead?> Changed { get; set; } = n => n;

    public int Transactions { get; private set; }

    // ── The executor ──

    /// <summary>Executes <paramref name="plan"/> as <paramref name="run"/>, with the inputs it was made from unless the test gives others.</summary>
    public Task<PlanExecutionResult> RunAsync(
        MadePlan plan, Guid run, bool finalDelivery = false, IReadOnlyList<IOutcomeHandler>? handlers = null, CancellationToken ct = default) =>
        Executor(handlers).ExecuteAsync(RequestOf(plan, run, finalDelivery), ct);

    public PlanExecutionRequest RequestOf(MadePlan plan, Guid run, bool finalDelivery = false) =>
        new(run, Guid.Parse(plan.Plan.Source!.ActionId), RightId, Family, plan.Plan.Release!, "settings-1", "corr-405n", plan.Plan,
            FinalDelivery: finalDelivery, OfficeZones: RenewalGuards.Zones, RenewalInputs: plan.Inputs,
            Caller: Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun());

    public PlanExecutor Executor(IReadOnlyList<IOutcomeHandler>? handlers = null) => RenewalGuards.Executor(
        new OutcomeHandlerRegistry(handlers ?? [Raise(SwitchedOn), new CreateTaskHandler()]), this,
        entities: Entities.Object, inputs: new Inputs(this), lease: Lease, tasks: Entities.Object, reinstatements: ReinstatementReader());

    public RenewalRightGuard Guard() => RenewalGuards.Guard(Entities.Object, new Inputs(this), Lease, ReinstatementReader());

    /// <summary>IP's reader over <see cref="Reinstatements"/>, for the guard and W3 alike.</summary>
    public IpReinstatementReader ReinstatementReader() => RenewalGuards.Reinstatements(() => ReinstatementsFault is { } fault ? throw fault : Reinstatements);

    public RaiseRenewalHandler Raise(bool switchedOn = true) => new(
        Entities.Object, Writer(), Completions(), MistakeRecords.None(),
        Microsoft.Extensions.Options.Options.Create(new IpRenewalsOptions { Enabled = switchedOn }), NullLogger<RaiseRenewalHandler>.Instance);

    public IpRenewalPeriodWriter Writer() => new(
        Entities.Object, new RecordOwnershipResolverDouble(), Lease, Decisions(), ReinstatementReader(),
        new Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, NullLogger<IpRenewalPeriodWriter>.Instance);

    /// <summary>IP's writer of a period's decision, and its answer about how a period stands, over the same rows and lease.</summary>
    public IpRenewalDecisionWriter Decisions() => new(
        Entities.Object, Lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(RecordWriter),
        _standing.WriteAsync, Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance);

    /// <summary>What <see cref="Closures"/> logged.</summary>
    public Recalculation.CapturedLog ClosureLog { get; } = new();

    /// <summary>The service that confirms a held item, over the same rows, lease and inputs as the executor.</summary>
    public ClosureService Closures() => new(
        Entities.Object, RenewalGuards.Events(Entities.Object), Completions(),
        new RunRecorder(Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
        new ServiceCollection().AddSingleton(Guard()).AddSingleton(new RenewalPeriodTaskGuard(Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance))
            .AddSingleton(Decisions()).BuildServiceProvider(),
        ClosureLog.For<ClosureService>())
    { RightSource = ClosureRight.Over(Entities.Object, NullLogger.Instance) };

    private CompletionActionEnqueuer Completions() => new(Entities.Object, this, RenewalReleaseTestData.Jobs([], () => false),
        new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), Evaluation.TrustedRightTestSupport.Over(Entities.Object),
        new RunRecorder(Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance);

    /// <summary>The run row of <paramref name="plan"/>, as the evaluation job leaves it: its plan, the plan's hash and what its renewal parts were made from.</summary>
    /// <returns>The run's id.</returns>
    public Guid Store(MadePlan plan, string passKey, bool planStored = true, Guid? right = null)
    {
        var action = Guid.Parse(plan.Plan.Source!.ActionId);
        var id = RunRecorder.RunIdFor(action, right ?? RightId, passKey);
        using var document = System.Text.Json.JsonDocument.Parse(PlanJson.Canonical(plan.Plan));
        var state = new RulesRunState
        {
            RunId = id,
            ActionEventId = action,
            RightId = right ?? RightId,
            PassKey = passKey,
            AsOf = "2026-01-01",
            EvaluatedAt = "2026-01-01T09:00:00Z",
            Status = RulesRunStatus.Completed,
            PlanHash = PlanJson.Hash(plan.Plan),
            PlanStored = planStored,
            Plan = planStored ? document.RootElement.Clone() : null,
            RenewalInputs = plan.Inputs,
            FactSource = nameof(Sprk.Bff.Api.Services.Rules.Facts.FactSource.Ip),
        };
        Runs[id] = Stored(new Entity(RunRecorder.RunEntity, id)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation),
            [RunRecorder.ResultColumn] = state.Serialize(),
        }, App);
        return id;
    }

    // ── Plans ──

    /// <summary>A plan and what it was made from.</summary>
    public sealed record MadePlan(OutcomePlan Plan, RenewalInputs? Inputs)
    {
        /// <summary>The same plan, whose walk through the standing instruction ended at the parent's level from a later period, as the raise's trace says it.</summary>
        public MadePlan WhoseWalkEnded() => this with
        {
            Plan = Plan with
            {
                Intents = Plan.Intents.Select(i => i is RaiseRenewalIntent raise
                    ? raise with
                    {
                        Trace = raise.Trace with
                        {
                            Facts =
                            [
                                new TraceFact { Name = "asset.renewalInstruction.code", Value = "PAY_AUTO" },
                                new TraceFact { Name = "asset.renewalInstruction.source", Value = "PARENT" },
                                new TraceFact { Name = "asset.renewalInstruction.fromPeriod", Value = "9" },
                            ],
                        },
                    }
                    : i).ToList(),
            },
        };

        public MadePlan Only(params string[] members) => this with { Plan = Plan with { Intents = Plan.Intents.Where(i => members.Contains(i.MemberKey)).ToList() } };
    }

    /// <summary>
    /// The plan for period 4 made from the world as it is now: the raise, its instruction, due and grace Tasks (all dates follow from the grant), and,
    /// with <paramref name="other"/>, a Task of another rule that belongs to no period. With <paramref name="mark"/>, as a plan of a right with a closing has it.
    /// </summary>
    public MadePlan Make(int version = 3, Guid? action = null, bool other = false, LocalDate? grant = null, int period = Period, string? mark = null)
    {
        var from = grant ?? Grant;
        var source = action ?? ActionId;
        var rule = RuleOf(RuleKey, version);
        var due = from.PlusYears(period);
        var trace = new DerivationTrace { Rule = rule, EffectiveDate = from, Steps = [new TraceStep { Operator = "anchor", Value = due }], Facts = [], Authorities = [] };
        var key = Spaarke.Rules.Evaluation.Cycles.CycleMemberKeys.Of(period, mark: mark);
        var intents = new List<PlanIntent>
        {
            new RaiseRenewalIntent
            {
                IntentId = IntentId.Compute(source.ToString("D"), rule, IntentKind.RaiseRenewal, key),
                MemberKey = key,
                Gate = ContentGate.Auto,
                Trace = trace,
                PeriodNumber = period,
                PeriodKind = ParametersCyclePeriodKind.Annuity,
                BasisDate = from,
                BasisDateKind = "GRANT",
                DueDate = due,
                GraceEnd = due.PlusMonths(6),
                InstructionDeadline = due.PlusMonths(-2),
                NextRenewalDate = due,
            },
            TaskOf(source, trace, key + "/instruction", InstructionType, due.PlusMonths(-2)),
            TaskOf(source, trace, key + "/due", DeadlineType, due),
            TaskOf(source, trace, key + "/grace", DeadlineType, due.PlusMonths(6)),
        };
        if (other)
            intents.Add(TaskOf(source, trace with { Rule = RuleOf("OTHER-RULE", 1) }, "reminder", "PAT.OTHER", due));

        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = source.ToString("D"), ActionTypeCode = TypeOf(source) },
            AsOf = new LocalDate(2026, 1, 1),
            Release = "2027.Q1-full-draft",
            EngineVersion = "engine-1",
            CalendarVersions = ["USPTO 2027.1"],
            Intents = intents,
            Diagnostics = [],
        };
        return new MadePlan(plan, RenewalInputsDouble.InputsOf(plan, RightId, n => Of(source, n) with { Facts = FactsOf(from), Rows = Rows() }));
    }

    /// <summary>The base date of an Action, when a test gives it another one than <see cref="RenewalInputsDouble.Now"/>'s.</summary>
    public Dictionary<Guid, LocalDate> BaseDates { get; } = [];

    private RenewalInputsRead Of(Guid action, RenewalInputsRead read) =>
        read with { ActionTypeCode = TypeOf(action), ActionBaseDate = BaseDates.GetValueOrDefault(action, read.ActionBaseDate), ReleaseContentHash = ReleaseHash };

    private string TypeOf(Guid action) => ActionTypes.GetValueOrDefault(action, "ASSET.GRANT.RECORDED");

    public static CreateTaskIntent TaskOf(Guid action, DerivationTrace trace, string member, string type, LocalDate due) => new()
    {
        IntentId = IntentId.Compute(action.ToString("D"), trace.Rule, IntentKind.CreateTask, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = trace,
        EventKind = PlanEventKind.Task,
        TypeCode = type,
        DueDate = due,
    };

    public static PlanRuleReference RuleOf(string key, int version) =>
        new() { RuleKey = key, Version = version, ContentHash = "sha256:" + new string((char)('0' + version), 64) };

    /// <summary>Every fact that counts, unknown but for the grant date, and what the fact document says of the right's reinstatements.</summary>
    private FactSnapshot FactsOf(LocalDate grant) =>
        RenewalGuards.WithReinstatement(RenewalInputsDouble.Facts(("asset.dates.grant", FactValue.OfDate(grant))), RightId, Reinstatements);

    private IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> Rows()
    {
        var hook = BeforeRead;
        BeforeRead = null;
        var rows = IpRenewalRowReader.ReadRightAsync(Entities.Object, RightId, CancellationToken.None).GetAwaiter().GetResult();
        BeforeRead = hook;
        Log.RemoveAt(Log.Count - 1);
        return rows;
    }

    /// <summary>The inputs as they are now, from the world: the run's Action by the real reader, the real rows, and the fact these tests change.</summary>
    private sealed class Inputs(RenewalWorld world) : RenewalInputsReader(
        world.Entities.Object, (world.Rules is { } rules ? new ServiceCollection().AddSingleton(rules) : new ServiceCollection()).BuildServiceProvider(), TimeProvider.System, RenewalGuards.Switch(world.SwitchedOn), NullLogger<RenewalInputsReader>.Instance)
    {
        public override Task<ILookup<string, string>> ReadRuleSlotsAsync(CancellationToken ct) =>
            world.Rules is not null ? base.ReadRuleSlotsAsync(ct)
            : world.RuleSlotsFault is { } unread ? Task.FromException<ILookup<string, string>>(unread) : Task.FromResult(world.RuleSlots.ToLookup(r => r.Key, r => r.Value, StringComparer.Ordinal));

        protected override async Task<RenewalInputsRead?> ReadAsAsync(PlanExecutionRequest request, Sprk.Bff.Api.Services.Rules.Facts.FactCaller caller, RunActionNow? action, CancellationToken ct)
        {
            _ = action ?? await ReadRunActionAsync(request, ct); // As the real reader: read here only when the caller has not just read it.
            world.Log.Add("facts");
            if (world.InputsFault is { } fault)
                throw fault;
            var rows = await IpRenewalRowReader.ReadRightAsync(world.Entities.Object, request.RightId, ct);
            var read = world.Changed(world.Of(request.ActionEventId, RenewalInputsDouble.Now(request.RightId)) with { Facts = world.FactsOf(world.Grant), Rows = rows });
            if (world.AfterInputs is { } hook)
                await hook();
            return read;
        }
    }

    // ── State ──

    public Entity Renewal => Renewals.Values.Single();

    /// <summary>The row of one period.</summary>
    public Entity RenewalOf(int period) => Renewals[Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(RightId, null, period)];

    public DateTime? DueOnRow => Renewals.Values.SingleOrDefault()?.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.DueDateColumn);

    /// <summary>The engine's Tasks by member key, in creation order.</summary>
    public IReadOnlyList<string> Members => Events.Values.Where(r => r.Contains(EngineEventColumns.MemberKey) && r.Contains(CreateTaskHandler.TypeCodeColumn))
        .Select(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey)!).ToList();

    public Entity TaskRow(string member) => Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == member && r.Contains(CreateTaskHandler.TypeCodeColumn));

    /// <summary>A write by <paramref name="by"/> (the application by default): the row gets a new version.</summary>
    public void Write(Entity row, string column, object? value, Guid? by = null)
    {
        row[column] = value;
        row["modifiedby"] = new EntityReference("systemuser", by ?? App);
        row.RowVersion = Next();
    }

    /// <summary>The application's conditional update: every row at the version named, or none is written.</summary>
    private Task UpdateAt(string table, List<(Guid Id, Dictionary<string, object> Fields, string Version)> updates)
    {
        if (updates.Exists(u => Table(table)[u.Id].RowVersion != u.Version))
            return Task.FromException(new System.Data.DBConcurrencyException("version mismatch"));
        foreach (var (id, fields, _) in updates)
        {
            var row = Table(table)[id];
            foreach (var (column, value) in fields)
                row[column] = value is DBNull ? null : value;
            row["modifiedby"] = new EntityReference("systemuser", App);
            row.RowVersion = Next();
        }

        return Task.CompletedTask;
    }

    private string Next() => (++_version).ToString(CultureInfo.InvariantCulture);

    private Entity Stored(Entity row, Guid by)
    {
        row["createdby"] = new EntityReference("systemuser", by);
        row["modifiedby"] = new EntityReference("systemuser", by);
        row.RowVersion = Next();
        return row;
    }

    // ── The engine's creator, over the same rows ──

    public async Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
    {
        var body = EngineEventCreator.BodyOf(route, create, App);
        if (BeforeCreate is { } hook)
            await hook(create);
        if (Events.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == create.IntentKey) is { } holder)
            return new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder.Id);

        var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
        {
            [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Draft),
            [EventStateColumns.StateCode] = new OptionSetValue(0),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, create.SourceActionId),
            [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, create.EngineRightId),
        };
        foreach (var (column, value) in body.Where(b => !b.Key.Contains('@', StringComparison.Ordinal)))
            row[column] = Choices.Contains(column) && value is int choice ? new OptionSetValue(choice) : value;
        if (row.GetAttributeValue<object>(EngineEventColumns.BaseDate) is string day) // Dataverse gives a date back, whatever form it was sent in
            row[EngineEventColumns.BaseDate] = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Events[row.Id] = Stored(row, App).Sealed();
        Log.Add("create " + row.GetAttributeValue<string>(EngineEventColumns.MemberKey));
        return new EngineEventCreateResult(EngineEventCreateOutcome.Created, row.Id);
    }

    public async Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
    {
        if (BeforeClaimRead is { } hook)
            await hook(intentKey);
        return Events.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey) is { } row ? EngineEventCreator.HolderOf(row, App) : null;
    }

    public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) => Task.FromResult(Events.Remove(eventId));

    // ── Dataverse ──

    /// <summary>The kinds of query the guards, W3 and W5 make.</summary>
    public static string NameOf(QueryExpression q) => q.EntityName switch
    {
        IpRenewalPeriodWriter.Table when q.ColumnSet.Columns.SequenceEqual([IpRenewalPeriodWriter.VersionColumn]) => "state",
        IpRenewalPeriodWriter.Table when q.Criteria.Filters.Count > 0 => "rows",
        IpRenewalPeriodWriter.Table => "row",
        IpRenewalPeriodWriter.RightTable => "right",
        EngineEventColumns.Table => "tasks",
        _ => q.EntityName,
    };

    private Dictionary<Guid, Entity> Table(string name) => name switch
    {
        EngineEventColumns.Table => Events,
        IpRenewalPeriodWriter.RightTable => Rights,
        IpRenewalPeriodWriter.Table => Renewals,
        IpRenewalDecisionWriter.RecordTable => Records,
        "sprk_ipfamily" => new Dictionary<Guid, Entity> { [Family] = new Entity("sprk_ipfamily", Family) },
        IpStatusRules.ClosedReasonTable => ClosedReasons,
        RunRecorder.RunEntity => Runs,
        _ => throw new InvalidOperationException($"Unexpected table {name}"),
    };

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
        return parts.Count == 0 || (filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p));
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var stored = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : condition.AttributeName == row.LogicalName + "id" ? row.Id : null;
        var plain = stored is EntityReference reference ? reference.Id : stored is OptionSetValue choice ? choice.Value : stored;
        return condition.Operator switch
        {
            ConditionOperator.NotNull => plain is not null,
            ConditionOperator.Equal or ConditionOperator.In => condition.Values.Any(v => Equals(v, plain)),
            _ => throw new InvalidOperationException($"Unexpected operator {condition.Operator} on {condition.AttributeName}"),
        };
    }

    private static Entity Projected(Entity source, ColumnSet columns)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var column in columns.AllColumns ? source.Attributes.Keys.ToList() : columns.Columns.ToList())
        {
            if (column == "versionnumber")
            {
                if (source.RowVersion is { } version) // a test's own row can be without one
                    copy[column] = long.Parse(version, CultureInfo.InvariantCulture);
            }
            else if (source.Attributes.TryGetValue(column, out var value) && value is not null)
                copy[column] = value;
        }

        return copy;
    }

    private void Apply(IReadOnlyList<OrganizationRequest> requests)
    {
        // Every condition first: a transaction applies whole or not at all.
        foreach (var request in requests)
        {
            if (request is CreateRequest { Target: var made } && Table(made.LogicalName).ContainsKey(made.Id))
                throw new InvalidOperationException("Duplicate key: a record with that id already exists.");
            if (request is UpdateRequest { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches, Target: var target }
                && Table(target.LogicalName)[target.Id].RowVersion != target.RowVersion)
            {
                throw new InvalidOperationException("ConcurrencyVersionMismatch");
            }
        }

        foreach (var request in requests)
        {
            switch (request)
            {
                case CreateRequest { Target: var row }:
                    Table(row.LogicalName)[row.Id] = Stored(Projected(new Entity(row.LogicalName, row.Id) { Attributes = row.Attributes, RowVersion = "0" }, new ColumnSet(true)), App);
                    Log.Add("w3 write");
                    break;
                case UpdateRequest { Target: var row }:
                    var stored = Table(row.LogicalName)[row.Id];
                    foreach (var (column, value) in row.Attributes)
                        stored[column] = value;
                    stored["modifiedby"] = new EntityReference("systemuser", App);
                    stored.RowVersion = Next();
                    if (row.LogicalName == IpRenewalPeriodWriter.Table)
                        Log.Add("w3 write");
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.");
            }
        }
    }
}

/// <summary>A lease store whose leases end by its own clock, and that a test can make fail.</summary>
internal sealed class ExpiringLease : IScheduledJobLease
{
    private readonly Dictionary<string, (string Token, DateTimeOffset Until)> _held = new(StringComparer.Ordinal);
    private DateTimeOffset _now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    public bool IsDistributed => true;

    /// <summary>Every acquire, renew and release, by lease id.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The store cannot be reached for this operation and lease id.</summary>
    public Func<string, string, bool>? Fails { get; set; }

    /// <summary>Runs at every renewal, with its lease id.</summary>
    public Action<string>? Renewed { get; set; }

    public void Advance(TimeSpan by) => _now += by;

    public bool IsHeld(string id) => _held.TryGetValue(id, out var lease) && lease.Until > _now;

    public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken)
    {
        Called("acquire", jobId);
        if (IsHeld(jobId))
            return Task.FromResult(ScheduledJobLeaseGrant.Held);
        var token = Guid.NewGuid().ToString("N");
        _held[jobId] = (token, _now + duration);
        return Task.FromResult(ScheduledJobLeaseGrant.Granted(token));
    }

    public Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken)
    {
        Called("renew", jobId);
        Renewed?.Invoke(jobId);
        if (!IsHeld(jobId) || _held[jobId].Token != token)
            return Task.FromResult(false);
        _held[jobId] = (token, _now + duration);
        return Task.FromResult(true);
    }

    public Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken)
    {
        Called("release", jobId);
        if (_held.TryGetValue(jobId, out var lease) && lease.Token == token)
            _held.Remove(jobId);
        return Task.CompletedTask;
    }

    private void Called(string operation, string id)
    {
        Calls.Add($"{operation} {id}");
        if (Fails?.Invoke(operation, id) == true)
            throw new TimeoutException("lease store");
    }
}
