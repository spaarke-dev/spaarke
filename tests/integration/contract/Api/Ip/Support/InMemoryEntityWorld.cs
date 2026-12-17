using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061: the application's Dataverse client (<see cref="IGenericEntityService"/>, the module boundary ADR-038 allows
/// to mock) over in-memory tables, for the IP fact read. It answers <see cref="QueryExpression"/> reads the way Dataverse does for the shapes the
/// fact source sends: <c>Equal</c> and <c>In</c> conditions, nested <c>And</c>/<c>Or</c> filters, <c>TopCount</c>, and ONLY the columns the
/// query's column set names (so a column the code reads but never selected comes back null in the test, as it does in Dataverse).
/// </summary>
public sealed class InMemoryEntityWorld
{
    private readonly List<Entity> _rows = [];

    public InMemoryEntityWorld()
    {
        Entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Run(query));
        Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ApplicationIdentity);
    }

    /// <summary>The BFF's own systemuser (WhoAmI): the <c>createdby</c> of a row the application wrote (task 063, renewal history).</summary>
    public static readonly Guid ApplicationIdentity = Guid.Parse("a0630000-0000-4000-8000-0000000000ee");

    /// <summary>The mock the code under test is given.</summary>
    public Mock<IGenericEntityService> Entities { get; }

    /// <summary>Every query run, in order (table names only), so a test can see what was read.</summary>
    public List<string> Queried { get; } = [];

    /// <summary>Adds a row of <paramref name="table"/> with id <paramref name="id"/> and the attribute values given.</summary>
    public Entity Add(string table, Guid id, params (string Column, object? Value)[] values)
    {
        var row = new Entity(table, id);
        foreach (var (column, value) in values)
        {
            if (value is not null)
                row[column] = value;
        }

        _rows.Add(row);
        return row;
    }

    /// <summary>The stored row of <paramref name="table"/> with <paramref name="id"/> (for a test that changes a column after the scenario is built).</summary>
    public Entity Row(string table, Guid id) => _rows.Single(r => r.LogicalName == table && r.Id == id);

    /// <summary>Removes the row of <paramref name="table"/> with <paramref name="id"/> (a test builds the world in which a hidden item simply does not exist).</summary>
    public void Remove(string table, Guid id) => _rows.RemoveAll(r => r.LogicalName == table && r.Id == id);

    /// <summary>Removes every row of <paramref name="table"/> for which <paramref name="match"/> holds.</summary>
    public void RemoveWhere(string table, Func<Entity, bool> match) => _rows.RemoveAll(r => r.LogicalName == table && match(r));

    /// <summary>A lookup value.</summary>
    public static EntityReference Ref(string table, Guid id) => new(table, id);

    /// <summary>A choice value.</summary>
    public static OptionSetValue Opt(long value) => new((int)value);

    /// <summary>A date column value (Dataverse returns a date-only column as a DateTime at midnight).</summary>
    public static DateTime Day(string iso) => DateTime.SpecifyKind(DateTime.Parse(iso, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    private EntityCollection Run(QueryExpression query)
    {
        Queried.Add(query.EntityName);
        var matches = _rows.Where(r => r.LogicalName == query.EntityName && Matches(r, query.Criteria)).ToList();
        if (query.TopCount is { } top)
            matches = matches.Take(top).ToList();

        var result = new EntityCollection();
        foreach (var row in matches)
        {
            var copy = new Entity(row.LogicalName, row.Id);
            foreach (var attribute in row.Attributes)
            {
                if (query.ColumnSet.AllColumns || query.ColumnSet.Columns.Contains(attribute.Key))
                    copy[attribute.Key] = attribute.Value;
            }

            result.Entities.Add(copy);
        }

        return result;
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Holds(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
        if (parts.Count == 0)
            return true;
        return filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p);
    }

    private static bool Holds(Entity row, ConditionExpression condition)
    {
        // A row's own id is the entity's id, not an attribute, as in the SDK (the primary key column is "<logical name>id").
        var stored = row.Contains(condition.AttributeName) ? Comparable(row[condition.AttributeName])
            : condition.AttributeName == row.LogicalName + "id" ? row.Id : null;
        return condition.Operator switch
        {
            ConditionOperator.Equal => stored is not null && Equals(stored, Comparable(condition.Values[0])),
            ConditionOperator.In => stored is not null && condition.Values.Select(Comparable).Any(v => Equals(stored, v)),
            _ => throw new NotSupportedException($"The in-memory world does not answer {condition.Operator}."),
        };
    }

    private static object? Comparable(object? value) => value switch
    {
        EntityReference reference => reference.Id,
        OptionSetValue option => option.Value,
        Guid or bool or int or long or string => value,
        _ => value,
    };
}
