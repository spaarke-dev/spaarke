using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;

namespace Sprk.Onboarding.Job.Tests.Mapping.Users;

/// <summary>
/// Users, contacts and field security grants in memory, read as Dataverse reads them: text is compared without regard to case, and a
/// long answer comes in pages. Synthetic people only. It stands behind a <see cref="ReadOnlyDataverse"/>, so every write fails.
/// </summary>
internal sealed class UsersDirectory : ICustomerUnitRule
{
    public static readonly Guid CustomerUnit = Guid.Parse("03500000-0000-4000-8000-00000000000a");
    public static readonly Guid OtherUnit = Guid.Parse("03500000-0000-4000-8000-00000000000b");

    private static readonly Guid Self = Guid.Parse("03500000-0000-4000-8000-00000000000c");

    private readonly List<Entity> _rows = [];
    private readonly List<(string Table, bool ThroughTeam)> _grants = [("systemuser", false)];

    public UsersDirectory() => Dataverse.Reads = Read;

    public ReadOnlyDataverse Dataverse { get; } = new();

    /// <summary>The reads by a set of values, one entry for each page asked for.</summary>
    public List<(string Table, string Column, object[] Values, int Page)> Queries { get; } = [];

    /// <summary>The reads of the proof: the own user and the grants.</summary>
    public List<string> ProofReads { get; } = [];

    public List<Guid[]> UnitQuestions { get; } = [];

    public int RowsPerPage { get; set; } = 5000;

    public Exception? Fault { get; set; }

    public void Grants(params (string Table, bool ThroughTeam)[] grants)
    {
        _grants.Clear();
        _grants.AddRange(grants);
    }

    public Guid Contact(string? sourceId = null, int state = 0, string system = "legacy-ipms")
    {
        var row = new Entity("contact", Guid.NewGuid()) { ["statecode"] = new OptionSetValue(state) };
        row["contactid"] = row.Id;
        if (sourceId is not null)
        {
            row["sprk_sourceid"] = sourceId;
            row["sprk_sourcesystem"] = system;
        }

        _rows.Add(row);
        return row.Id;
    }

    public Entity User(string upn, Guid? contact = null, bool disabled = false, bool application = false, Guid? unit = null)
    {
        var row = new Entity("systemuser", Guid.NewGuid())
        {
            ["domainname"] = upn,
            ["isdisabled"] = disabled,
            ["businessunitid"] = new EntityReference("businessunit", unit ?? CustomerUnit),
        };
        if (contact is { } id)
        {
            row["sprk_primarycontact"] = new EntityReference("contact", id);
        }

        if (application)
        {
            row["applicationid"] = Guid.NewGuid();
        }

        _rows.Add(row);
        return row;
    }

    public Task<IReadOnlySet<Guid>> CustomerUnitsAmongAsync(IReadOnlyCollection<Guid> businessUnits, CancellationToken ct)
    {
        UnitQuestions.Add([.. businessUnits]);
        return Task.FromResult<IReadOnlySet<Guid>>(businessUnits.Where(unit => unit == CustomerUnit).ToHashSet());
    }

    private EntityCollection Read(QueryExpression query)
    {
        if (Fault is not null)
        {
            throw Fault;
        }

        if (query.Criteria.Conditions.Any(condition => condition.Operator == ConditionOperator.EqualUserId))
        {
            ProofReads.Add("own user");
            return new EntityCollection([new Entity("systemuser", Self) { ["systemuserid"] = Self }]);
        }

        if (query.EntityName == "fieldpermission")
        {
            var throughTeam = query.LinkEntities.Single().LinkToEntityName == "teamprofiles";
            ProofReads.Add(throughTeam ? "team profiles" : "own profiles");
            return new EntityCollection([.. _grants.Where(grant => grant.ThroughTeam == throughTeam).Select(grant =>
                new Entity("fieldpermission") { ["entityname"] = grant.Table, ["attributelogicalname"] = "sprk_primarycontact" })]);
        }

        var set = query.Criteria.Conditions.Single(condition => condition.Operator == ConditionOperator.In);
        var page = query.PageInfo.PageNumber;
        Queries.Add((query.EntityName, set.AttributeName, [.. set.Values], page));
        var found = _rows
            .Where(row => row.LogicalName == query.EntityName && query.Criteria.Conditions.All(condition => Matches(row, condition)))
            .ToList();
        var answer = new EntityCollection { MoreRecords = found.Count > page * RowsPerPage, PagingCookie = $"page {page}" };
        answer.Entities.AddRange(found.Skip((page - 1) * RowsPerPage).Take(RowsPerPage).Select(row => Selected(row, query.ColumnSet)));
        return answer;
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var value = row.GetAttributeValue<object>(condition.AttributeName);
        value = value is EntityReference reference ? reference.Id : value;
        return condition.Values.Any(wanted => wanted is string text
            ? string.Equals(text, value as string, StringComparison.OrdinalIgnoreCase)
            : Equals(wanted, value));
    }

    // Only the columns asked for come back, as from Dataverse.
    private static Entity Selected(Entity row, ColumnSet columns)
    {
        var selected = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Columns)
        {
            if (row.Contains(column))
            {
                selected[column] = row[column];
            }
        }

        return selected;
    }
}
