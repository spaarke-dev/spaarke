using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// The records of Dataverse that a row can name as its parent or have for itself, found as Dataverse finds them: text without regard to case, a long answer in
/// pages that follow the paging cookie. It answers several queries at one time.
/// </summary>
internal sealed class StoredParents
{
    private static readonly Guid Me = Guid.Parse("03400000-0000-4000-8000-0000000000e1");

    private readonly List<Entity> _records = [];
    private int _running;

    /// <summary>The queries: the table, each condition as "column operator", and the keys asked for, one entry for each page.</summary>
    public List<(string Table, string Conditions, string[] Keys)> Queries { get; } = [];

    public int RowsPerPage { get; set; } = 5000;

    /// <summary>The most queries that ran at one time.</summary>
    public int MostAtOnce { get; private set; }

    /// <summary>Each query waits here for the others.</summary>
    public Barrier? Meeting { get; set; }

    /// <summary>Runs before a query is answered, with the keys asked for.</summary>
    public Action<string[]>? Holding { get; set; }

    /// <summary>Stands in for the answer.</summary>
    public Func<EntityCollection?>? Fault { get; set; }

    public Entity Add(string table, string? sourceId, string system = "legacy-ipms", params (string Column, object Value)[] columns)
    {
        var record = new Entity(table, Guid.NewGuid())
        {
            ["sprk_sourcesystem"] = system,
            ["sprk_sourceid"] = sourceId,
            ["versionnumber"] = 1000L + _records.Count,
            [EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive),
        };
        foreach (var (column, value) in columns)
        {
            record[column] = value;
        }

        _records.Add(record);
        return record;
    }

    public Entity Find(string table, string column, string value) =>
        _records.Single(record => record.LogicalName == table && record.GetAttributeValue<string>(column) == value);

    /// <summary>Lets this store answer for records of another one too.</summary>
    public void Answers(params Entity[] records) => _records.AddRange(records);

    public EntityCollection Answer(QueryExpression query)
    {
        string[] keys = [.. query.Criteria.Conditions.SingleOrDefault(condition => condition.Operator == ConditionOperator.In)?.Values.Select(value => value.ToString()!) ?? []];
        lock (_records)
        {
            Queries.Add((query.EntityName, string.Join(", ", query.Criteria.Conditions.Select(condition => $"{condition.AttributeName} {condition.Operator}")),
                keys));
            MostAtOnce = Math.Max(MostAtOnce, ++_running);
        }

        Meeting?.SignalAndWait(TimeSpan.FromSeconds(30));
        Holding?.Invoke(keys);
        lock (_records)
        {
            _running--;
        }

        if (Fault is not null)
        {
            return Fault()!;
        }

        if (query.EntityName == "systemuser") // who the connection is; no field security profile grants that user a Read
        {
            return new EntityCollection([new Entity("systemuser", Me)]);
        }

        if (query.Criteria.Filters.Count > 0)
        {
            throw new NotSupportedException("Only conditions on the query itself.");
        }

        var found = _records.Where(record => record.LogicalName == query.EntityName && query.Criteria.Conditions.All(condition => condition.Operator is ConditionOperator.NotNull
            ? record.GetAttributeValue<object>(condition.AttributeName) is not null
            : condition.Values is [int state] ? record.GetAttributeValue<OptionSetValue>(condition.AttributeName)?.Value == state
            : condition.Values.All(value => value is Guid) ? condition.Values.Contains(record.Id)
            : condition.Values.Cast<string>().Contains(record.GetAttributeValue<string>(condition.AttributeName), StringComparer.OrdinalIgnoreCase))).ToList();
        var page = query.PageInfo.PagingCookie is { } cookie ? int.Parse(cookie.Split(' ')[^1], CultureInfo.InvariantCulture) + 1 : 1;
        if (page != query.PageInfo.PageNumber)
        {
            throw new NotSupportedException("The page asked for does not follow the paging cookie.");
        }

        var answer = new EntityCollection { MoreRecords = found.Count > page * RowsPerPage, PagingCookie = $"page {page}" };
        answer.Entities.AddRange(found.Skip((page - 1) * RowsPerPage).Take(RowsPerPage).Select(record => Asked(record, query.ColumnSet)));
        return answer;
    }

    private static Entity Asked(Entity record, ColumnSet columns)
    {
        var asked = new Entity(record.LogicalName, record.Id);
        foreach (var column in columns.Columns.Where(column => record.GetAttributeValue<object>(column) is not null))
        {
            asked[column] = record[column];
        }

        return asked;
    }
}
