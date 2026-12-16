using System.Net;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 024: a small in-memory Dataverse for the numbering tests. It answers by-id reads and the few queries the
/// allocator makes (equal, begins-with, null, order, top), and refuses a write whose normalised number another row of the table
/// holds with the alternate-key duplicate (HTTP 412, as the Web API answers it), so a lost race is real, not scripted. Shared by the
/// domain tests and the parallel-create test (<c>tests/integration/data-mutation/Ip</c>).
/// </summary>
internal sealed class IpNumberStore
{
    private readonly object _gate = new();
    private readonly List<Entity> _rows = [];
    private readonly Dictionary<(string Table, Guid Id), Entity> _records = [];
    private int _writes;
    private int _scans;

    /// <summary>Runs after every sequence scan (a query that reads the display number) is answered: the tests' barrier.</summary>
    internal Func<Task>? AfterSequenceRead { get; set; }

    /// <summary>Every write the store was asked for, refused ones included.</summary>
    internal int WriteCalls => Volatile.Read(ref _writes);

    /// <summary>Every sequence scan the store answered.</summary>
    internal int SequenceScans => Volatile.Read(ref _scans);

    /// <summary>Every query and by-id read, of any kind.</summary>
    internal int ReadCalls { get; private set; }

    internal IpNumberReads Reads => new(RecordAsync, QueryAsync);

    /// <summary>The Dataverse duplicate-key fault the Web API answers a refused alternate key with.</summary>
    internal static bool IsDuplicateKey(Exception ex) => ex is HttpRequestException { StatusCode: HttpStatusCode.PreconditionFailed };

    internal static Exception DuplicateKey() => new HttpRequestException("0x80060892: a record with the same key exists", null, HttpStatusCode.PreconditionFailed);

    /// <summary>A record read by id (a client, an office, a filing type, a family).</summary>
    internal void AddRecord(Entity record)
    {
        lock (_gate)
            _records[(record.LogicalName, record.Id)] = record;
    }

    /// <summary>A queryable row: a numbered family or right, or an environment variable definition or value.</summary>
    internal Entity AddRow(string table, Guid id, params (string Column, object? Value)[] attributes)
    {
        var entity = new Entity(table, id);
        foreach (var (column, value) in attributes)
            entity[column] = value;
        lock (_gate)
        {
            _rows.Add(entity);
            _records[(table, id)] = entity;
        }

        return entity;
    }

    /// <summary>A numbered row of <paramref name="table"/> (its normalised copy derived as the allocator derives it).</summary>
    internal Entity AddNumbered(string table, string number, params (string Column, object? Value)[] attributes) =>
        AddRow(table, Guid.NewGuid(),
        [
            (IpReferenceNumberAllocator.NumberColumn, number),
            (IpReferenceNumberAllocator.NormColumn, IpNumberPattern.Normalize(number)),
            .. attributes,
        ]);

    /// <summary>
    /// The create of a numbered row: refused with the duplicate-key fault when another row of the table holds the normalised copy,
    /// otherwise stored. One call is atomic, as Dataverse's key is.
    /// </summary>
    internal Task WriteAsync(string table, Guid id, string number, string norm, params (string Column, object? Value)[] attributes)
    {
        Interlocked.Increment(ref _writes);
        lock (_gate)
        {
            if (_rows.Any(r => r.LogicalName == table && r.GetAttributeValue<string>(IpReferenceNumberAllocator.NormColumn) == norm))
                return Task.FromException(DuplicateKey());

            AddRowLocked(table, id, number, norm, attributes);
        }

        return Task.CompletedTask;
    }

    /// <summary>The numbers held by the rows of <paramref name="table"/>, in no order.</summary>
    internal IReadOnlyList<string> Numbers(string table)
    {
        lock (_gate)
            return _rows.Where(r => r.LogicalName == table).Select(r => r.GetAttributeValue<string>(IpReferenceNumberAllocator.NumberColumn))
                .Where(n => n is not null).ToList()!;
    }

    internal Task<Entity?> RecordAsync(string table, Guid id, string[] columns, CancellationToken ct)
    {
        lock (_gate)
        {
            ReadCalls++;
            return Task.FromResult(_records.TryGetValue((table, id), out var record) ? record : null);
        }
    }

    internal async Task<EntityCollection> QueryAsync(QueryExpression query, CancellationToken ct)
    {
        List<Entity> hits;
        lock (_gate)
        {
            ReadCalls++;
            hits = _rows.Where(r => r.LogicalName == query.EntityName && query.Criteria.Conditions.All(c => Matches(r, c))).ToList();
        }

        foreach (var order in query.Orders.Reverse())
        {
            hits = order.OrderType == OrderType.Descending
                ? hits.OrderByDescending(r => r.GetAttributeValue<string>(order.AttributeName), StringComparer.Ordinal).ToList()
                : hits.OrderBy(r => r.GetAttributeValue<string>(order.AttributeName), StringComparer.Ordinal).ToList();
        }

        var result = new EntityCollection(hits.Take(query.TopCount ?? int.MaxValue).ToList());
        if (query.ColumnSet.Columns.Contains(IpReferenceNumberAllocator.NumberColumn))
        {
            Interlocked.Increment(ref _scans);
            if (AfterSequenceRead is { } hook)
                await hook().ConfigureAwait(false);
        }

        return result;
    }

    private void AddRowLocked(string table, Guid id, string number, string norm, (string Column, object? Value)[] attributes)
    {
        var entity = new Entity(table, id)
        {
            [IpReferenceNumberAllocator.NumberColumn] = number,
            [IpReferenceNumberAllocator.NormColumn] = norm,
        };
        foreach (var (column, value) in attributes)
            entity[column] = value;
        _rows.Add(entity);
        _records[(table, id)] = entity;
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var actual = Unwrap(row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null);
        return condition.Operator switch
        {
            ConditionOperator.Equal => Equals(actual, Unwrap(condition.Values[0])),
            ConditionOperator.BeginsWith => actual is string text && text.StartsWith((string)condition.Values[0], StringComparison.Ordinal),
            ConditionOperator.Null => actual is null,
            ConditionOperator.NotNull => actual is not null,
            _ => throw new NotSupportedException($"The store does not evaluate {condition.Operator}."),
        };
    }

    private static object? Unwrap(object? value) => value switch
    {
        EntityReference reference => reference.Id,
        OptionSetValue option => option.Value,
        long whole => (int)whole,
        _ => value,
    };
}
