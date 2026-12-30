using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Stages.Map;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// Counts the rows of a table that the load leaves to a later pass: documents that come from an email or a message, and documents under
/// another document. Which rows these are is the answer of the record rule <see cref="EmailDocumentLinkCheck"/>, on the table it is
/// registered for.
/// </summary>
/// <remarks>
/// <para>A row counts once; one that is both counts as coming from an email. Every mapped row counts, also one that a check rejects. The
/// columns say what a count rests on: those the mapping fills and the rule looks at. A row can be told only by a column that its own mapping
/// entity fills: <c>untold</c> counts the rows of the entities that fill none, and the count is null when no entity fills one.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="EmailDocumentLinkCheck"/>, which it asks. Extension: it judges
/// one row and counts none. Cost of doing nothing: the approver does not learn how many documents wait.</para>
/// </remarks>
internal sealed class LaterPassRows
{
    private static readonly string[] Codes = [EmailDocumentLinkCheck.NoCommunicationCode, EmailDocumentLinkCheck.ParentDocumentCode];

    private static readonly InvariantWriteContext Writer = new(new InvariantPrincipal.SystemPrincipal("OnboardingValidation"), correlationId: null);

    private readonly string _table;
    private readonly EmailDocumentLinkCheck _rule;
    private readonly Dictionary<string, string> _codeByColumn;
    private readonly Dictionary<string, long> _rows = Codes.ToDictionary(code => code, _ => 0L, StringComparer.Ordinal);
    private readonly Dictionary<string, long> _untold;

    private LaterPassRows(
        string table, EmailDocumentLinkCheck rule, Dictionary<string, List<string>> columnsByEntity, IReadOnlyList<MappedEntityCounts> mapped)
    {
        _table = table;
        _rule = rule;
        // The rule takes any value of a column it looks at for a mark, unless it is an option of another kind of document.
        _codeByColumn = columnsByEntity.Values.SelectMany(columns => columns).Distinct(StringComparer.Ordinal)
            .Select(column => (Column: column, Code: CodeOf([(column, true)])))
            .Where(mark => mark.Code is not null).ToDictionary(mark => mark.Column, mark => mark.Code!, StringComparer.Ordinal);
        _untold = Codes.ToDictionary(
            code => code,
            code => mapped.Where(counts => !columnsByEntity[counts.Entity].Any(column => _codeByColumn.GetValueOrDefault(column) == code))
                .Sum(counts => counts.Mapped),
            StringComparer.Ordinal);
    }

    /// <summary>The counts of <paramref name="table"/>, or null when no row of it can wait for a later pass.</summary>
    public static LaterPassRows? Of(string table, MappingDefinition definition, IReadOnlyList<MappedEntityCounts> mapped)
    {
        if (RecordInvariants.Entries.Where(entry => entry.TableLogicalName == table).Select(entry => entry.Invariant).OfType<EmailDocumentLinkCheck>().SingleOrDefault()
            is not { } rule)
        {
            return null;
        }

        var columnsByEntity = definition.Entities.Where(entity => entity.Table == table).ToDictionary(
            entity => entity.Name,
            entity => entity.Fields.Select(field => field.Column)
                .Concat(definition.Relationships.Where(relationship => relationship.Entity == entity.Name).Select(relationship => relationship.Lookup))
                .ToList(),
            StringComparer.Ordinal);
        return new LaterPassRows(table, rule, columnsByEntity, mapped);
    }

    /// <summary>Whether a row can be told at all, so that the rows are worth reading.</summary>
    public bool CanTell => _codeByColumn.Count > 0;

    public void Add(IReadOnlyDictionary<string, object?> row)
    {
        if (CanTell && CodeOf(_codeByColumn.Keys.Select(column => (column, row.GetValueOrDefault(column)))) is { } code)
        {
            _rows[code]++;
        }
    }

    public IEnumerable<JsonNode> ToJson() => _rows.OrderBy(count => count.Key, StringComparer.Ordinal).Select(count => new JsonObject
    {
        ["table"] = _table,
        ["code"] = count.Key,
        ["columns"] = new JsonArray([.. _codeByColumn.Where(mark => mark.Value == count.Key).Select(mark => mark.Key).Order(StringComparer.Ordinal).Select(column => (JsonNode)column)]),
        ["rows"] = _codeByColumn.ContainsValue(count.Key) ? count.Value : null,
        ["untold"] = _untold[count.Key],
    });

    private string? CodeOf(IEnumerable<(string Column, object? Value)> values)
    {
        var row = new Entity(); // never written: the rule reads its columns only
        foreach (var (column, value) in values)
        {
            row[column] = value is long and >= int.MinValue and <= int.MaxValue ? new OptionSetValue((int)(long)value) : value;
        }

        return _rule.Check(new InvariantRow(row, InvariantOperation.Create), Writer, ReferenceSnapshot.Empty).Code;
    }
}
