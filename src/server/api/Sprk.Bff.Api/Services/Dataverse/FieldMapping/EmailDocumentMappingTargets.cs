using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Dataverse.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 task 080 (word-add-in-r1 task 144 option A): the document columns a field-mapping rule never
/// writes. The ONE predicate asked by every surface that applies mapping rules to a <c>sprk_document</c>: the unified create
/// (<c>RecordCreationService</c>, step 3), the push (<c>FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync</c> and
/// <c>FieldMappingPushFamily.PreviewAsync</c>, ordinary and family mode) and Repair (<c>RecordCreationService.RepairMappingAsync</c>).
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> (a) On every document, its parent document, the communication it comes from and its source type
/// (<see cref="AlwaysRefusedColumns"/>) are never a mapping target. (b) On an <b>email document</b> (an archived <c>.eml</c> or an
/// attachment of an email communication), none of its record lookups (<see cref="DocumentLinkFields.All"/>: the direct matter,
/// project, invoice and work assignment, every <c>sprk_related*</c>, and <c>sprk_email</c>) is a mapping target either: the
/// document carries a copy of its communication's filing, and that copy has one writer (the mirror of the communication's
/// re-file and the email-document creators). Plain-data columns of an email document are mapped as on any document.</para>
/// <para><b>Email document</b> (<see cref="IsEmailDocument"/>), decided from the row, never from the rule, and failing closed:
/// <c>sprk_isemailarchive</c> is true, or <c>sprk_relatedcommunication</c> is set, or <c>sprk_parentdocument</c> is set
/// (<see cref="MarkerColumns"/>). On create the row is the payload being written (the caller's values and whatever the server
/// added before mapping); on push and Repair it is the target row as read. A row a surface cannot read is an email document.</para>
/// <para><b>Scope.</b> Field-mapping rule writes only. This is NOT the app-only refusal every generic writer asks
/// (<see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/>): the inbound email processor, the Office save, the email-document
/// mirror and the archive link sweep set these lookups legitimately and never ask this predicate. A value the caller supplies on
/// create is the caller's, not a mapping write, and is never refused here (FR-02 fill-only). Every skipped rule or value is named
/// by its target column, never by a value (<see cref="SkipWarning"/>).</para>
/// <para><b>Placement (CLAUDE.md §10, §11).</b> Existing: <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/> (asked by
/// non-mapping writers, so it cannot carry a mapping-only, row-level rule), <c>PushRuleSelection</c> (push only, table-level) and
/// <c>RecordCreationService.IsCopyInvariantColumn</c> (create only). Extension: none of them sees the target row on all three
/// surfaces. Cost of doing nothing: a push or Repair could rewrite an email document's lookups and move it away from its
/// communication's filing. Static, no registration (ADR-010).</para>
/// </remarks>
internal static class EmailDocumentMappingTargets
{
    /// <summary>The stable code carried by every skip this predicate decides.</summary>
    internal const string ReasonCode = "field_mapping.email_document_link_not_mapped";

    /// <summary>The table the rule is about.</summary>
    internal const string DocumentTable = ExternalDocumentNarrowing.DocumentTable;

    /// <summary>The document's link to its parent document and to the communication it comes from, and its source type: never a
    /// mapping target, on any document. The source type (uac-r2 review, 2026-12-15) decides whether a document linked to a
    /// communication is one of its email attachments (<see cref="Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier"/>),
    /// so a rule writing it would reclassify an email document, or make an ordinary one move with a communication.</summary>
    internal static readonly IReadOnlySet<string> AlwaysRefusedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ExternalDocumentNarrowing.ParentDocumentAttribute,
        ExternalDocumentNarrowing.RelatedCommunicationAttribute,
        Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn,
    };

    /// <summary>The columns never a mapping target on an email document: every record lookup of <see cref="DocumentLinkFields.All"/>
    /// and <see cref="AlwaysRefusedColumns"/>. Derived from the one link vocabulary, so a new link is covered without an edit.</summary>
    internal static readonly IReadOnlySet<string> EmailDocumentRefusedColumns = new HashSet<string>(
        DocumentLinkFields.LogicalNames.Concat(AlwaysRefusedColumns), StringComparer.OrdinalIgnoreCase);

    /// <summary>The columns that make a document an email document (<see cref="IsEmailDocument"/>).</summary>
    internal static readonly IReadOnlyList<string> MarkerColumns =
    [
        ExternalDocumentNarrowing.EmailArchiveField,
        ExternalDocumentNarrowing.RelatedCommunicationAttribute,
        ExternalDocumentNarrowing.ParentDocumentAttribute,
    ];

    /// <summary>The most ids one marker query names (keeps the request short; the push preview's chunk size).</summary>
    internal const int IdsPerQuery = 50;

    /// <summary>
    /// Whether a field-mapping rule may not write <paramref name="column"/> of a <paramref name="table"/> row that is
    /// (<paramref name="isEmailDocument"/>) or is not an email document. Names are compared trimmed and case-insensitively, and a
    /// bind key or <c>_x_value</c> form reads as its column. Any table but <c>sprk_document</c>: false. Pure.
    /// </summary>
    internal static bool Refuses(string? table, string? column, bool isEmailDocument)
    {
        if (!IsDocumentTable(table) || string.IsNullOrWhiteSpace(column))
            return false;

        var name = Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(column.Trim());
        return AlwaysRefusedColumns.Contains(name) || (isEmailDocument && EmailDocumentRefusedColumns.Contains(name));
    }

    /// <summary>Whether a rule onto <paramref name="column"/> of <paramref name="table"/> is refused on SOME row (an email
    /// document at least), so a surface knows it has to tell its rows apart before it writes. Pure.</summary>
    internal static bool MayBeRefused(string? table, string? column) => Refuses(table, column, isEmailDocument: true);

    /// <summary>
    /// Whether <paramref name="row"/> (a <c>sprk_document</c> as read, or the payload a create writes) is an email document:
    /// <c>sprk_isemailarchive</c> true, or <c>sprk_relatedcommunication</c> or <c>sprk_parentdocument</c> set. A column the row
    /// does not hold reads as not set; a value of any other kind than a flag or a lookup reads as set (fail closed). Pure.
    /// </summary>
    internal static bool IsEmailDocument(Entity row)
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

    /// <summary>
    /// The ids among <paramref name="ids"/> that are email documents, read APP-ONLY (the link columns can be field-secured, so a
    /// caller's read could hide a marker): one query per <see cref="IdsPerQuery"/> ids, <c>$select</c> of the
    /// <see cref="MarkerColumns"/> only. Read only when it matters: the table is <c>sprk_document</c> and one of
    /// <paramref name="targetColumns"/> is refused on an email document only; otherwise nothing is read and no id is returned.
    /// </summary>
    /// <remarks>
    /// <para><b>Only children the caller may write.</b> <paramref name="writableAmong"/> answers, as the caller, which ids they may
    /// write (required; asked only when the read is needed). Only those ids are read. Every other id is counted as an email
    /// document without being read, so the answer about a row the caller cannot write never depends on its markers. Those ids
    /// are added to <paramref name="notWritable"/> when given: the push apply fails each one before any rule
    /// (<c>field_mapping.push.child_not_writable</c>), as the preview counts it.</para>
    /// <para><b>Fails closed.</b> With no reader every id is an email document, and so is an id the read does not return. A fault
    /// propagates (nothing has been written yet).</para>
    /// <para><b>A refusal input only.</b> The answer decides which mapping values are skipped; it is never shown as data, and
    /// no marker value leaves this method (only the set of ids). The push apply and the push preview are its only callers
    /// (guarded by <c>EmailDocumentMappingTargetsTests.TheMarkerRead_HasOnlyThePushCallers</c>).</para>
    /// </remarks>
    internal static async Task<IReadOnlySet<Guid>> EmailDocumentsAmongAsync(
        IGenericEntityService? appOnly, string? table, IReadOnlyCollection<Guid> ids, IEnumerable<string?> targetColumns,
        Func<IReadOnlyList<Guid>, CancellationToken, Task<IReadOnlyCollection<Guid>>> writableAmong,
        CancellationToken ct,
        ISet<Guid>? notWritable = null)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(targetColumns);
        ArgumentNullException.ThrowIfNull(writableAmong);
        if (ids.Count == 0
            || !targetColumns.Any(c => MayBeRefused(table, c) && !Refuses(table, c, isEmailDocument: false)))
        {
            return new HashSet<Guid>();
        }

        var distinct = ids.Distinct().ToList();
        var writable = (await writableAmong(distinct, ct).ConfigureAwait(false) ?? [])
            .Where(distinct.Contains)
            .ToHashSet();
        if (notWritable is not null)
        {
            foreach (var id in distinct.Where(id => !writable.Contains(id)))
                notWritable.Add(id);
        }

        if (appOnly is null)
            return distinct.ToHashSet();

        var notEmailDocuments = new HashSet<Guid>();
        foreach (var chunk in distinct.Where(writable.Contains).Chunk(IdsPerQuery))
        {
            var query = new QueryExpression(DocumentTable)
            {
                ColumnSet = new ColumnSet([.. MarkerColumns]),
                TopCount = chunk.Length,
            };
            query.Criteria.AddCondition($"{DocumentTable}id", ConditionOperator.In, chunk.Cast<object>().ToArray());
            var rows = await appOnly.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
            {
                if (row.Id != Guid.Empty && chunk.Contains(row.Id) && !IsEmailDocument(row))
                    notEmailDocuments.Add(row.Id);
            }
        }

        return distinct.Where(id => !notEmailDocuments.Contains(id)).ToHashSet();
    }

    /// <summary>The warning naming a rule (or its value) skipped under this rule: the target column and the code, never a
    /// value. The same words on every surface.</summary>
    internal static string SkipWarning(string column) =>
        IsSourceType(column)
            // The source type is refused on every document, not only an email document, so the words are not about email links.
            ? $"Field-mapping rule targeting \"{column}\" was skipped: a mapping can't set a document's source type ({ReasonCode})."
            : $"Field-mapping rule targeting \"{column}\" was skipped for an email document: an email document's record links follow " +
              $"its email and are not set by a field-mapping rule ({ReasonCode}).";

    private static bool IsSourceType(string? column) =>
        !string.IsNullOrWhiteSpace(column) &&
        string.Equals(
            Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(column.Trim()),
            Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsDocumentTable(string? table) =>
        string.Equals(table?.Trim(), DocumentTable, StringComparison.OrdinalIgnoreCase);
}
