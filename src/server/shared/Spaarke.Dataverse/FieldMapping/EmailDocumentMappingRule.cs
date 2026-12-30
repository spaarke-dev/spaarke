using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// The document columns a field-mapping rule never writes: the pure half of the BFF's <c>EmailDocumentMappingTargets</c>
/// (field-mapping-server-write-path-r1 task 080), which states the rule's reasons, reads the marker columns and calls this.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: <c>EmailDocumentMappingTargets</c>, which the shared mapping member cannot
/// reference. Extension: its predicates move here and its names stay as calls. Cost of doing nothing: a second list of an email
/// document's record links.
/// </remarks>
public static class EmailDocumentMappingRule
{
    /// <summary>The stable code carried by every skip this rule decides.</summary>
    public const string ReasonCode = "field_mapping.email_document_link_not_mapped";

    /// <summary>A document's source type: it decides whether a document linked to a communication is one of its email attachments.</summary>
    public const string SourceTypeColumn = "sprk_sourcetype";

    /// <summary>The columns never a mapping target on any document: its D7 links and its source type.</summary>
    public static readonly FrozenSet<string> AlwaysRefusedColumns =
        RecordColumnSets.DocumentLinkColumns.Append(SourceTypeColumn).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The columns never a mapping target on an email document: every record lookup of <see cref="DocumentLinkFields.All"/>
    /// and <see cref="AlwaysRefusedColumns"/>. Derived from the one link vocabulary, so a new link is covered without an edit.</summary>
    public static readonly FrozenSet<string> EmailDocumentRefusedColumns =
        DocumentLinkFields.LogicalNames.Concat(AlwaysRefusedColumns).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The columns that make a document an email document (<see cref="IsEmailDocument"/>).</summary>
    public static readonly IReadOnlyList<string> MarkerColumns =
        ["sprk_isemailarchive", "sprk_relatedcommunication", "sprk_parentdocument"];

    /// <summary>
    /// Whether a field-mapping rule may not write <paramref name="column"/> of a <paramref name="table"/> row that is
    /// (<paramref name="isEmailDocument"/>) or is not an email document. Names are compared trimmed and case-insensitively, and a
    /// bind key or <c>_x_value</c> form reads as its column. Any table but <c>sprk_document</c>: false.
    /// </summary>
    public static bool Refuses(string? table, string? column, bool isEmailDocument)
    {
        if (!IsDocumentTable(table) || string.IsNullOrWhiteSpace(column))
            return false;

        var name = ServerOwnedColumnRule.NormalizeColumn(column.Trim());
        return AlwaysRefusedColumns.Contains(name) || (isEmailDocument && EmailDocumentRefusedColumns.Contains(name));
    }

    /// <summary>
    /// Whether <paramref name="row"/> (a <c>sprk_document</c> as read, or the payload a create writes) is an email document: the
    /// archive flag is true, or the related communication or the parent document is set. A column the row does not hold reads as not
    /// set; a value of any other kind than a flag or a lookup reads as set (fail closed).
    /// </summary>
    public static bool IsEmailDocument(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        foreach (var column in MarkerColumns)
        {
            if (!row.Attributes.TryGetValue(column, out var value))
                continue;

            var set = value switch
            {
                null => false,
                bool flag => flag,
                EntityReference reference => reference.Id != Guid.Empty,
                Guid id => id != Guid.Empty,
                string text => !string.IsNullOrWhiteSpace(text) && !string.Equals(text.Trim(), "false", StringComparison.OrdinalIgnoreCase),
                _ => true,
            };
            if (set)
                return true;
        }

        return false;
    }

    /// <summary>The warning naming a rule (or its value) skipped under this rule: the target column and the code, never a
    /// value. The same words on every surface.</summary>
    public static string SkipWarning(string column) =>
        IsSourceType(column)
            // The source type is refused on every document, not only an email document, so the words are not about email links.
            ? $"Field-mapping rule targeting \"{column}\" was skipped: a mapping can't set a document's source type ({ReasonCode})."
            : $"Field-mapping rule targeting \"{column}\" was skipped for an email document: an email document's record links follow " +
              $"its email and are not set by a field-mapping rule ({ReasonCode}).";

    private static bool IsSourceType(string? column) =>
        !string.IsNullOrWhiteSpace(column) &&
        string.Equals(ServerOwnedColumnRule.NormalizeColumn(column.Trim()), SourceTypeColumn, StringComparison.OrdinalIgnoreCase);

    private static bool IsDocumentTable(string? table) =>
        string.Equals(table?.Trim(), RecordColumnSets.DocumentTable, StringComparison.OrdinalIgnoreCase);
}
