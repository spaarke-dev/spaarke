using System.ServiceModel;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405l: an in-memory Dataverse for the renewal check's table. It stamps the creator, the last modifier and the version as Dataverse does,
/// returns only the columns a read names, and applies a transaction as a whole or not at all, with Dataverse's own faults.
/// </summary>
internal sealed class RenewalCheckWorld
{
    internal const int DuplicateRow = unchecked((int)0x80040237);
    internal const int VersionMismatch = unchecked((int)0x80060882);
    internal const int NoSuchRow = unchecked((int)0x80040217);

    internal static readonly Guid App = Guid.Parse("a0000000-0000-4000-8000-000000000001");
    internal static readonly Guid FormerApp = Guid.Parse("a0000000-0000-4000-8000-000000000002");
    internal static readonly Guid Person = Guid.Parse("b0000000-0000-4000-8000-000000000001");

    private readonly Mock<IGenericEntityService> _dataverse = new();
    private Dictionary<Guid, Entity> _rows = [];
    private long _version = 1000;

    internal RenewalCheckWorld()
    {
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => IdentityFault is { } fault ? throw fault : Identity);
        _dataverse.Setup(d => d.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => ReadUser(id));
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Read(query));
        _dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                var next = Copy();
                Create(next, row);
                _rows = next;
                Writes++;
                return row.Id;
            });
        _dataverse.Setup(d => d.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                Transact(requests);
                return Task.CompletedTask;
            });
        Store = new RenewalCheckStore(_dataverse.Object);
        Question = new RenewalCheckIdentity(_dataverse.Object, Store, Log);
    }

    internal RenewalCheckStore Store { get; }

    internal IGenericEntityService Dataverse => _dataverse.Object;

    internal RenewalCheckIdentity Question { get; }

    internal RecordedLog Log { get; } = new();

    internal RenewalIdentityAnswer NotChanged { get; } = RenewalIdentityAnswer.NotChanged(App);

    /// <summary>When a row is created.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Who this application is now.</summary>
    internal Guid Identity { get; set; } = App;

    internal Exception? IdentityFault { get; set; }

    /// <summary>Told of each read of a table.</summary>
    internal Action<QueryExpression>? Seen { get; set; }

    /// <summary>Thrown by the read of a table with this name, from the given read on.</summary>
    internal (string Table, int FromRead, Exception Fault)? ReadFault { get; set; }

    /// <summary>The fault of the next read of the check's own table; null, and the read is answered.</summary>
    internal Func<Exception?>? ReadFaultOf { get; set; }

    /// <summary>Thrown by a write in place of Dataverse's answer; nothing is applied.</summary>
    internal Exception? WriteFault { get; set; }

    internal HashSet<Guid> UnreadableUsers { get; } = [];

    /// <summary>The same for some of the writes: null, and the write goes through.</summary>
    internal Func<IReadOnlyList<OrganizationRequest>, Exception?>? WriteFaultOf { get; set; }

    /// <summary>Runs just before a transaction is applied: another writer.</summary>
    internal Action? BeforeTransaction { get; set; }

    internal List<Entity> Runs { get; } = [];

    /// <summary>Creates and transactions that were applied.</summary>
    internal int Writes { get; private set; }

    internal int Reads { get; private set; }

    /// <summary>The requests of the last transaction, applied or not.</summary>
    internal IReadOnlyList<OrganizationRequest> LastTransaction { get; private set; } = [];

    internal IReadOnlyCollection<Entity> Rows => _rows.Values;

    internal Entity Row(Guid id) => _rows[id];

    internal bool Has(Guid id) => _rows.ContainsKey(id);

    /// <summary>A row put in by <paramref name="by"/>, whatever it holds.</summary>
    internal Entity Put(Entity row, Guid by, Guid? onBehalfOf = null)
    {
        row["createdby"] = User(by);
        row["modifiedby"] = User(by);
        if (onBehalfOf is { } person)
            row["createdonbehalfby"] = User(person);
        row["versionnumber"] = ++_version;
        _rows[row.Id] = row;
        return row;
    }

    /// <summary>A change of a stored row by <paramref name="by"/>.</summary>
    internal void Change(Guid id, Guid by, params (string Column, object? Value)[] values)
    {
        var row = Clone(_rows[id]);
        foreach (var (column, value) in values)
            row[column] = value;
        row["modifiedby"] = User(by);
        row["versionnumber"] = ++_version;
        _rows[id] = row;
    }

    internal void AddRun(Guid? by, Guid? onBehalfOf = null)
    {
        var run = new Entity(RunRecorder.RunEntity, Guid.NewGuid())
        {
            ["sprk_jobtype"] = new OptionSetValue(9),
            ["createdon"] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(Runs.Count),
        };
        if (by is { } creator)
            run["createdby"] = User(creator);
        if (onBehalfOf is { } person)
            run["createdonbehalfby"] = User(person);
        Runs.Add(run);
    }

    /// <summary>Everything stored, as text, to compare before and after.</summary>
    internal string Snapshot() => string.Join('\n', _rows.Values.OrderBy(r => r.Id).Select(r =>
        $"{r.Id}: " + string.Join("; ", r.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={Text(a.Value)}"))));

    internal static string? Text(object? value) => value switch
    {
        OptionSetValue choice => choice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EntityReference reference => reference.Id.ToString(),
        DateTime at => at.ToString("s", System.Globalization.CultureInfo.InvariantCulture),
        _ => value?.ToString(),
    };

    internal static FaultException<OrganizationServiceFault> Fault(int code) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = "fault" }, new FaultReason("fault"));

    private static EntityReference User(Guid id) => new("systemuser", id);

    private Entity ReadUser(Guid id)
    {
        if (UnreadableUsers.Contains(id))
            throw new TimeoutException("the read timed out");
        var row = new Entity("systemuser", id);
        if (id == App || id == FormerApp)
            row["applicationid"] = Guid.NewGuid();
        return row;
    }

    private EntityCollection Read(QueryExpression query)
    {
        Reads++;
        Seen?.Invoke(query);
        if (ReadFault is { } fault && fault.Table == query.EntityName && Reads >= fault.FromRead)
            throw fault.Fault;
        if (query.EntityName == Column.Table && ReadFaultOf?.Invoke() is { } instead)
            throw instead;
        IEnumerable<Entity> rows = query.EntityName == Column.Table ? _rows.Values.OrderBy(r => r.Id) : Runs;
        rows = rows.Where(r => Matches(r, query.Criteria));
        foreach (var order in query.Orders)
            rows = order.OrderType == OrderType.Descending ? rows.OrderByDescending(r => ValueIn(r, order.AttributeName)) : rows.OrderBy(r => ValueIn(r, order.AttributeName));
        return new EntityCollection(rows.Take(query.TopCount ?? int.MaxValue).Select(r => Only(r, query.ColumnSet)).ToList());
    }

    private static Entity Only(Entity row, ColumnSet columns)
    {
        var read = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Columns.Where(row.Contains))
            read[column] = row[column];
        return read;
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        Assert.Empty(filter.Filters);
        var answers = filter.Conditions.Select(c =>
        {
            var value = ValueIn(row, c.AttributeName);
            return c.Operator switch
            {
                ConditionOperator.Equal or ConditionOperator.In => c.Values.Any(v => Equals(v, value)),
                ConditionOperator.NotEqual => !Equals(c.Values.Single(), value),
                ConditionOperator.Null => value is null,
                ConditionOperator.NotNull => value is not null,
                ConditionOperator.GreaterThan => ((IComparable)value!).CompareTo(c.Values.Single()) > 0,
                ConditionOperator.GreaterEqual => ((IComparable)value!).CompareTo(c.Values.Single()) >= 0,
                _ => throw new InvalidOperationException($"the fake does not know {c.Operator}"),
            };
        });
        return filter.FilterOperator == LogicalOperator.Or ? answers.Any(a => a) : answers.All(a => a);
    }

    private static object? ValueIn(Entity row, string column) => column == Column.RowId ? row.Id : row.GetAttributeValue<object?>(column) switch
    {
        OptionSetValue choice => choice.Value,
        EntityReference reference => reference.Id,
        "" => null,
        var value => value,
    };

    private void Transact(IReadOnlyList<OrganizationRequest> requests)
    {
        LastTransaction = requests;
        BeforeTransaction?.Invoke();
        try
        {
            if ((WriteFault ?? WriteFaultOf?.Invoke(requests)) is { } fault)
                throw fault;
            var next = Copy();
            foreach (var request in requests)
            {
                switch (request)
                {
                    case CreateRequest create:
                        Create(next, create.Target);
                        break;
                    case DeleteRequest delete:
                        Held(next, delete.Target.Id, delete.Target.RowVersion, delete.ConcurrencyBehavior);
                        next.Remove(delete.Target.Id);
                        break;
                    case UpdateRequest update:
                        var row = Clone(Held(next, update.Target.Id, update.Target.RowVersion, update.ConcurrencyBehavior));
                        foreach (var (column, value) in update.Target.Attributes)
                            row[column] = value;
                        row["modifiedby"] = User(Identity);
                        row["versionnumber"] = ++_version;
                        next[row.Id] = row;
                        break;
                    default:
                        throw new InvalidOperationException($"the fake does not know {request.GetType().Name}");
                }
            }

            _rows = next;
            Writes++;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw DataverseServiceClientImpl.MapTransactionFailure(requests, ex);
        }
    }

    private static Entity Held(Dictionary<Guid, Entity> rows, Guid id, string? version, ConcurrencyBehavior behavior)
    {
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, behavior);
        if (!rows.TryGetValue(id, out var row))
            throw Fault(NoSuchRow);
        return row.GetAttributeValue<long>("versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture) == version ? row : throw Fault(VersionMismatch);
    }

    private void Create(Dictionary<Guid, Entity> rows, Entity target)
    {
        if (WriteFault is { } fault)
            throw fault;
        Assert.Equal(Column.Table, target.LogicalName);
        var row = Clone(target);
        Assert.False(target.Contains("createdon"), "Dataverse sets it");
        row["createdon"] = Clock.GetUtcNow().UtcDateTime;
        row["createdby"] = User(Identity);
        row["modifiedby"] = User(Identity);
        row["versionnumber"] = ++_version;
        if (!rows.TryAdd(row.Id, row))
            throw Fault(DuplicateRow);
    }

    private Dictionary<Guid, Entity> Copy() => new(_rows);

    private static Entity Clone(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes)
            copy[column] = value;
        return copy;
    }

    /// <summary>What was logged, by event id.</summary>
    internal sealed class RecordedLog : ILogger<RenewalCheckIdentity>
    {
        internal List<(LogLevel Level, EventId Event, string Text)> Entries { get; } = [];

        internal int CountOf(EventId id) => Entries.Count(e => e.Event == id);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
