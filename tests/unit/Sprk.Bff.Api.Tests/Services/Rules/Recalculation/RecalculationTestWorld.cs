using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Data;
using System.Globalization;
using Microsoft.Extensions.Configuration;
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
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// An in-memory <c>sprk_event</c> table for recalculation (task 413a-3): the real executor (<see cref="PlanExecutor"/> with the real
/// <see cref="CreateTaskHandler"/>) creates the Tasks, the real engine route (<see cref="EngineEventWriter"/>, the trust-order guard,
/// <see cref="UpdateFieldHandler"/> with its K3 check, <see cref="HeldFieldChange"/>) writes them, and one in-memory intent-key alternate key
/// holds every claim: the Tasks', the held changes' and the D7 claim-only rows'. Row versions are checked, so a person's edit in between is a
/// conflict. The Secure Record setup is the one <c>UpdateFieldHandlerTests</c> uses.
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
        _dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, version, fields, _) =>
            {
                BeforeUpdate?.Invoke(id);
                var row = Rows[id];
                if (row.RowVersion != version)
                    throw new DBConcurrencyException("the row changed");
                Updates.Add((id, fields));
                foreach (var (column, value) in fields)
                    row[column] = value;
                row["modifiedby"] = new EntityReference("systemuser", App);
                Bump(row);
                return Task.CompletedTask;
            });
    }

    /// <summary>Runs inside the conditional update, before its version check: a test changes the row there to force a conflict.</summary>
    public Action<Guid>? BeforeUpdate { get; set; }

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

    public UpdateFieldHandler Fields() =>
        new(new EngineEventWriter(_dataverse.Object,
                new TrustOrderManualValueGuard(Mock.Of<IOptionsMonitor<FieldWriteOptions>>(m => m.CurrentValue == new FieldWriteOptions())),
                NullLogger<EngineEventWriter>.Instance),
            new HeldFieldChange(Creator, NullLogger<HeldFieldChange>.Instance), _dataverse.Object,
            new SecureChildShareSynchronizer(_dataverse.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
                new ConfigurationBuilder().Build(), NullLogger<SecureChildShareSynchronizer>.Instance),
            NullLogger<UpdateFieldHandler>.Instance);

    public RecalculationService Service() => new(_dataverse.Object, Fields(), Creator, Log.For<RecalculationService>());

    public RollbackService Rollback() => new(_dataverse.Object, Fields(), Log.For<RollbackService>());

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
        Service().ComputeAsync(run, [new RecalculationInput(Action, plan, release, Right)], CancellationToken.None);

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

    internal Guid NextId() => new($"413a3000-0000-4000-8000-1{Interlocked.Increment(ref _ids):D11}");

    private static void Bump(Entity row)
    {
        var next = long.Parse(row.RowVersion ?? "0", CultureInfo.InvariantCulture) + 1;
        row.RowVersion = next.ToString(CultureInfo.InvariantCulture);
        row["versionnumber"] = next;
    }

    private EntityCollection Query(QueryExpression query)
    {
        switch (query.EntityName)
        {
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

    private static bool Matches(Entity row, QueryExpression query) =>
        query.Criteria.Conditions.All(c =>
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
        });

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

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
        {
            var row = world.Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey);
            // Task 405a: the creator's own verdict on the stored row (creator only; resumable when nobody else modified it).
            return Task.FromResult(row is null ? null : EngineEventCreator.HolderOf(row, App));
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(world.Rows.Remove(eventId));
    }
}

/// <summary>Every log line the services write, formatted (ADR-015: the tests check no value reaches a log).</summary>
internal sealed class CapturedLog
{
    private readonly List<string> _lines = [];

    public string Text
    {
        get
        {
            lock (_lines)
                return string.Join("\n", _lines);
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
                log._lines.Add(formatter(state, exception));
        }
    }
}
