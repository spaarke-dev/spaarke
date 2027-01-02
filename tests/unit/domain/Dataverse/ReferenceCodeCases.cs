using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// One matter whose type is a lookup, and what a rule that tests its code makes of it (data-onboarding task 045). The one set of cases for
/// the job's validation, the bulk writer's Don't Monitor stamp and the baseline pass: both test projects compile this file.
/// </summary>
/// <param name="Test"><c>in</c> or <c>notIn</c>; the rule's one code is <see cref="Code"/>.</param>
/// <param name="Type">What the lookup names.</param>
/// <param name="Text">The match text of a row that is there beside the two active ones.</param>
/// <param name="Holds">Whether the rule holds; null: the code is unreadable.</param>
public sealed record ReferenceCodeCase(string Test, ReferenceCodeCase.Lookup Type, string? Text, bool? Holds)
{
    public const string Code = "Patent";
    public const string Table = "sprk_matter";
    public const string Column = "sprk_mattertype";

    public enum Lookup
    {
        Empty,
        Patent,
        Design,
        InactiveRow,
        NoRow,
    }

    public static readonly IReadOnlyDictionary<string, ReferenceCodeCase> All = new Dictionary<string, ReferenceCodeCase>
    {
        ["the code, in"] = new("in", Lookup.Patent, null, true),
        ["the code, not in"] = new("notIn", Lookup.Patent, null, false),
        ["another code, in"] = new("in", Lookup.Design, null, false),
        ["another code, not in"] = new("notIn", Lookup.Design, null, true),
        ["no type, in"] = new("in", Lookup.Empty, null, false),
        ["no type, not in"] = new("notIn", Lookup.Empty, null, false),
        ["inactive row, in"] = new("in", Lookup.InactiveRow, "Patent", true),
        ["inactive row, not in"] = new("notIn", Lookup.InactiveRow, "Patent", false),
        ["padded text, in"] = new("in", Lookup.InactiveRow, "  Patent ", true),
        ["other letters, in"] = new("in", Lookup.InactiveRow, "PATENT", false),
        ["other letters, not in"] = new("notIn", Lookup.InactiveRow, "PATENT", true),
        ["blank text, in"] = new("in", Lookup.InactiveRow, "  ", null),
        ["blank text, not in"] = new("notIn", Lookup.InactiveRow, "  ", null),
        ["no text, in"] = new("in", Lookup.InactiveRow, null, null),
        ["row gone, in"] = new("in", Lookup.NoRow, null, null),
        ["row gone, not in"] = new("notIn", Lookup.NoRow, null, null),
    };

    /// <summary>A policy whose one rule, a <paramref name="rules"/> rule, tests the matter's type.</summary>
    public static ImportTriggerPolicy Policy(string rules, string test, string code = Code) => ImportTriggerPolicy.Parse(
        """
        {"codeColumns":{"sprk_matter":{"sprk_mattertype":{"column":"sprk_code","table":"sprk_mattertype_ref"}}},
         "columns":{"sprk_matter":{"sprk_mattertype":"code"}},"default":"baseline","schemaVersion":1,
         "tables":{"sprk_matter":{"RULES":[{"name":"type","when":[{"code":"sprk_mattertype","TEST":["CODE"]}]}]}}}
        """.Replace("RULES", rules, StringComparison.Ordinal).Replace("TEST", test, StringComparison.Ordinal).Replace("CODE", code, StringComparison.Ordinal));

    public ImportTriggerPolicy PolicyOf(string rules) => Policy(rules, Test);

    /// <summary>The reference table of the case, and the id that the matter's lookup holds.</summary>
    public (ReferenceTable Types, Guid? Id) Arrange()
    {
        var types = new ReferenceTable();
        var (patent, design) = (types.Add("Patent"), types.Add("Design"));
        return (types, Type switch
        {
            Lookup.Empty => null,
            Lookup.Patent => patent,
            Lookup.Design => design,
            Lookup.InactiveRow => types.Add(Text, active: false),
            _ => Guid.NewGuid(),
        });
    }
}

/// <summary>A reference table in memory. It answers a query as Dataverse does: text without regard to case or trailing spaces, in pages.</summary>
public sealed class ReferenceTable
{
    public const string Name = "sprk_mattertype_ref";
    public const string MatchColumn = "sprk_code";

    private readonly List<Entity> _rows = [];

    public List<QueryExpression> Queries { get; } = [];

    /// <summary>The ids or texts asked for, by query; a page is a query.</summary>
    public List<object[]> Asked { get; } = [];

    public int RowsPerPage { get; set; } = 5000;

    public Dictionary<string, ColumnMetadata> Columns { get; } = new()
    {
        [MatchColumn] = new(MatchColumn, "String", true, false, 100),
        ["statecode"] = new("statecode", "State", true, false, null),
    };

    /// <summary>The lookup of a table to this one.</summary>
    public static ColumnMetadata LookupTo(string column, params string[] targets) =>
        new(column, "Lookup", true, false, null, Targets: targets.Length > 0 ? targets : [Name], IsValidForCreate: true);

    public Guid Add(string? text, bool active = true)
    {
        var row = new Entity(Name, Guid.NewGuid()) { ["statecode"] = new OptionSetValue(active ? 0 : 1) };
        if (text is not null)
        {
            row[MatchColumn] = text;
        }

        _rows.Add(row);
        return row.Id;
    }

    public void Change(string text, string? to, bool active = true)
    {
        var row = _rows.Single(r => r.GetAttributeValue<string>(MatchColumn) == text);
        row[MatchColumn] = to;
        row["statecode"] = new OptionSetValue(active ? 0 : 1);
    }

    public EntityCollection Answer(QueryExpression query)
    {
        if (query.EntityName != Name || query.Criteria.Filters.Count > 0 || query.ColumnSet.AllColumns)
        {
            throw new NotSupportedException();
        }

        Queries.Add(query);
        Asked.Add([.. query.Criteria.Conditions.Single(c => c.Operator == ConditionOperator.In).Values]);
        var found = _rows.Where(row => query.Criteria.Conditions.All(c => Meets(row, c))).ToList();
        var page = query.PageInfo.PageNumber;
        return new EntityCollection([.. found.Skip((page - 1) * RowsPerPage).Take(RowsPerPage).Select(row => Project(row, query.ColumnSet))])
        {
            MoreRecords = found.Count > page * RowsPerPage,
            PagingCookie = $"page {page}",
        };
    }

    private static bool Meets(Entity row, ConditionExpression condition) => (condition.AttributeName, condition.Operator) switch
    {
        (Name + "id", ConditionOperator.In) => condition.Values.Contains(row.Id),
        (MatchColumn, ConditionOperator.In) => row.GetAttributeValue<string>(MatchColumn) is { } text
            && condition.Values.Cast<string>().Contains(text.TrimEnd(), StringComparer.OrdinalIgnoreCase),
        ("statecode", ConditionOperator.Equal) => Equals(condition.Values.Single(), row.GetAttributeValue<OptionSetValue>("statecode").Value),
        _ => throw new NotSupportedException(condition.AttributeName),
    };

    private static Entity Project(Entity row, ColumnSet columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Columns.Where(row.Contains))
        {
            copy[column] = row[column];
        }

        return copy;
    }
}
