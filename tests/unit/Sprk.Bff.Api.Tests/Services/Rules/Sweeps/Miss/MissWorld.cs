using System.Collections.Concurrent;
using System.Data;
using System.Data.SqlTypes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411: an in-memory <c>sprk_event</c> store for the miss route (411a) and the miss sweep (411b): rows by id, the
/// by-id close read, a query that applies the conditions, order and top count the sweep sends (keyset on the id, SQL order), and the
/// all-or-nothing conditional write. Ids only; synthetic data.
/// </summary>
internal sealed class MissWorld
{
    internal static readonly Guid App = Guid.Parse("41100000-0000-4000-8000-0000000000ee");
    internal static readonly Guid Person = Guid.Parse("41100000-0000-4000-8000-000000000001");
    internal const string NewYork = "America/New_York";
    internal const string Tokyo = "Asia/Tokyo";

    private int _nextTask;

    public MissWorld()
    {
        Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => AppIdentity);
        Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, _) => Task.FromResult(Query(query)));
        Dataverse.Setup(d => d.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table, It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .Returns<string, List<(Guid id, Dictionary<string, object> fields, long rowVersion)>, CancellationToken>((_, updates, _) => BulkWrite(updates));
    }

    public Mock<IGenericEntityService> Dataverse { get; } = new();

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    /// <summary>Every conditional write, in order (one list per write).</summary>
    public List<List<(Guid Id, Dictionary<string, object> Fields)>> Writes { get; } = [];

    /// <summary>The event queries the store answered (the sweep's pages and the writer's by-id reads).</summary>
    public List<QueryExpression> Queries { get; } = [];

    /// <summary>What <c>GetCurrentIdentityIdAsync</c> answers.</summary>
    public Guid AppIdentity { get; set; } = App;

    /// <summary>When set, this row's version is bumped just before the next write (a person's edit in between).</summary>
    public Guid? ChangeBeforeWrite { get; set; }

    public ILogger<EngineEventWriter> WriterLogger { get; set; } = NullLogger<EngineEventWriter>.Instance;

    public EngineEventWriter Writer() => new(Dataverse.Object, FailClosedManualValueGuard.Instance, WriterLogger);

    /// <summary>The deployment flag (task 411b). On by default here so a test states only the switch it is about.</summary>
    public bool Enabled { get; set; } = true;

    public int PageSize { get; set; } = 250;

    public int MaxPages { get; set; } = 40;

    /// <summary>The tenant settings in force: both kill switches on unless a test says otherwise.</summary>
    public CurrentSettingsRead Settings { get; set; } = SettingsWith("""{"killSwitches":{"engine":true,"missSweep":true}}""");

    public ILogger<MissSweepService> SweepLogger { get; set; } = NullLogger<MissSweepService>.Instance;

    /// <summary>The miss sweep at <paramref name="now"/> (a fake clock), over this store.</summary>
    public MissSweepService Sweep(DateTimeOffset now) => new(
        Dataverse.Object, Writer(), new DocketingSettingsStore(Dataverse.Object),
        Options.Create(new MissSweepOptions { Enabled = Enabled, PageSize = PageSize, MaxPagesPerRun = MaxPages }),
        new FakeTimeProvider(now), SweepLogger)
    {
        SettingsSource = _ => System.Threading.Tasks.Task.FromResult(Settings),
    };

    /// <summary>A found settings version with <paramref name="body"/>.</summary>
    public static CurrentSettingsRead SettingsWith(string body) => new(
        CurrentSettingsState.Found,
        Version: new SettingsVersionRow(Guid.Parse("41100000-0000-4000-8000-00000000c0de"), null, 1, null, body, null, null, null, null));

    /// <summary>
    /// An open engine Task as the executor writes it (task 411-pre: with its office zone), created by the application for nobody, unless the
    /// caller says otherwise. Added to the store and returned.
    /// </summary>
    public Entity AddTask(
        DateOnly due, string? zone = NewYork, string member = "respond/final", int status = EventStatusCode.Open, Guid? creator = null,
        bool onBehalf = false, bool forPerson = false, Guid? id = null)
    {
        var taskId = id ?? Guid.Parse($"41100000-0000-4000-8000-{++_nextTask:x12}");
        var row = EventOutcomeTestData.EngineRow(taskId,
            (EngineEventColumns.MemberKey, member),
            (EventStateColumns.DueDate, due.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)),
            (EventStateColumns.StatusCode, new OptionSetValue(status)),
            (EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.GetStateCode(status))),
            ("createdby", new EntityReference("systemuser", creator ?? App)),
            ("versionnumber", 1L));
        if (zone is not null)
            row[EngineEventColumns.OfficeTimeZone] = zone;
        if (onBehalf)
            row["createdonbehalfby"] = new EntityReference("systemuser", Person);
        if (forPerson)
            row[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Person);
        Rows[taskId] = row;
        return row;
    }

    public int Status(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value;

    public int? Outcome(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value;

    /// <summary>A person's edit: the row's version moves on.</summary>
    public void Bump(Guid id) => Rows[id]["versionnumber"] = Rows[id].GetAttributeValue<long>("versionnumber") + 1;

    private EntityCollection Query(QueryExpression query)
    {
        if (query.EntityName != EngineEventColumns.Table)
            return new EntityCollection();

        Queries.Add(query);
        IEnumerable<Entity> found = Rows.Values;
        foreach (var condition in query.Criteria.Conditions)
            found = found.Where(r => Matches(r, condition));

        foreach (var order in query.Orders)
        {
            if (order.AttributeName != $"{EngineEventColumns.Table}id" || order.OrderType != OrderType.Ascending)
                throw new InvalidOperationException("the store orders by id only");
            found = found.OrderBy(r => new SqlGuid(r.Id));
        }

        var rows = found.Select(Clone).ToList();
        return new EntityCollection(query.TopCount is { } top ? rows.Take(top).ToList() : rows);
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var stored = condition.AttributeName == $"{EngineEventColumns.Table}id" ? row.Id : Plain(row.GetAttributeValue<object>(condition.AttributeName));
        return condition.Operator switch
        {
            ConditionOperator.Equal => Equals(stored, Plain(condition.Values.Single())),
            ConditionOperator.In => condition.Values.Select(Plain).Contains(stored),
            ConditionOperator.NotNull => stored is not null,
            ConditionOperator.Null => stored is null,
            ConditionOperator.OnOrBefore => stored is DateTime date && date.Date <= ((DateTime)condition.Values.Single()).Date,
            ConditionOperator.GreaterThan when stored is Guid id => new SqlGuid(id).CompareTo(new SqlGuid((Guid)condition.Values.Single())) > 0,
            _ => throw new InvalidOperationException($"the store does not model {condition.Operator} on {condition.AttributeName}"),
        };
    }

    private static object? Plain(object? value) => value switch
    {
        OptionSetValue option => option.Value,
        EntityReference reference => reference.Id,
        _ => value,
    };

    private Task BulkWrite(List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates)
    {
        if (ChangeBeforeWrite is { } moved)
        {
            ChangeBeforeWrite = null;
            Bump(moved);
        }

        if (updates.Any(u => !Rows.TryGetValue(u.id, out var row) || row.GetAttributeValue<long>("versionnumber") != u.rowVersion))
            return System.Threading.Tasks.Task.FromException(new DBConcurrencyException("ConcurrencyVersionMismatch"));

        Writes.Add(updates.Select(u => (u.id, u.fields)).ToList());
        foreach (var (id, fields, _) in updates)
        {
            foreach (var (column, value) in fields)
                Rows[id][column] = value;
            Bump(id);
        }

        return System.Threading.Tasks.Task.CompletedTask;
    }

    private static Entity Clone(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.GetAttributeValue<long>("versionnumber").ToString() };
        foreach (var attribute in row.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }
}
