using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Stages.Validate.Checks;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// The member <c>forTheApprover</c> of the report: per table the numbers that the person who approves has to have seen, each on its own line.
/// No line is a total of others, and none is left out: null says that the section with the number was not made, or did not ask about the table.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the sections, which hold the numbers in three places. Extension: a section
/// is what one check says. Cost of doing nothing: who approves has to find them.</remarks>
internal static class ApproverLines
{
    /// <summary>Per access-giving column: the rows whose value is a contact other than one of the batch.</summary>
    public const string OtherContacts = "otherContacts";

    /// <summary>Per access-giving column: the rows whose value is a record of another table.</summary>
    public const string OtherTables = "otherTables";

    /// <summary>Per access-giving column: the rows for which nobody knows whether external access was removed.</summary>
    public const string ExternalAccessNotKnown = "externalAccessNotKnown";

    /// <summary>The rows whose owner is decided at the load only.</summary>
    public const string DecidedAtLoad = "decidedAtLoad";

    /// <summary>The rows of which some record rule is judged at the load only.</summary>
    public const string RulesDecidedAtLoad = "rulesDecidedAtLoad";

    /// <summary>The rows whose owner comes from a row of the batch.</summary>
    public const string UnderBatchParent = "underBatchParent";

    /// <summary>The rows with several such parents.</summary>
    public const string SeveralParents = "severalParents";

    /// <summary>The rows that the second pass files.</summary>
    public const string FiledInSecondPass = "filedInSecondPass";

    /// <summary>The matches of the table that a person confirmed.</summary>
    public const string ConfirmedMatches = "confirmedMatches";

    /// <summary>The lines of every table of <paramref name="tables"/>, from the sections as the checks made them.</summary>
    public static JsonObject Of(IReadOnlyDictionary<string, JsonObject> sections, IEnumerable<string> tables)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(tables);
        return new JsonObject(tables.Select(table =>
        {
            var owners = TableOf(RequiredChecks.Owners, table);
            var people = TableOf(RequiredChecks.People, table)?["columns"] as JsonObject;
            var confirmed = sections.GetValueOrDefault(RequiredChecks.Dedupe)?[DedupeCheck.ConfirmedByTable] as JsonObject;
            return KeyValuePair.Create(table, (JsonNode?)new JsonObject
            {
                [OtherContacts] = ByColumn(people, OtherContacts),
                [OtherTables] = ByColumn(people, OtherTables),
                [ExternalAccessNotKnown] = ByColumn(people, ExternalAccessNotKnown),
                [DecidedAtLoad] = Number(owners?[DecidedAtLoad]),
                [RulesDecidedAtLoad] = Number(TableOf(RequiredChecks.Invariants, table)?["rowsDecidedAtLoad"]),
                [UnderBatchParent] = owners?[UnderBatchParent] is JsonObject under ? RowsOf(under) : null,
                [SeveralParents] = Number(owners?[SeveralParents]),
                [FiledInSecondPass] = Number(owners?[FiledInSecondPass]),
                [ConfirmedMatches] = confirmed is null ? null : Number(confirmed[table]) ?? 0,
            });
        }));

        JsonObject? TableOf(string section, string table) => (sections.GetValueOrDefault(section)?["tables"] as JsonObject)?[table] as JsonObject;
    }

    private static JsonObject? ByColumn(JsonObject? columns, string member) => columns is null ? null
        : new JsonObject(columns.Select(column => KeyValuePair.Create(column.Key, (JsonNode?)Number((column.Value as JsonObject)?[member]))));

    private static long? Number(JsonNode? node) => node?.GetValueKind() is JsonValueKind.Number ? long.Parse(node.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>Each row stands under one outcome, some of them split by reason or team.</summary>
    private static long RowsOf(JsonObject outcomes) => outcomes.Sum(outcome => outcome.Value is JsonObject split ? RowsOf(split) : Number(outcome.Value) ?? 0);
}
