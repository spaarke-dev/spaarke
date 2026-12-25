using System.Collections.Frozen;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The tables a row can be filed under for ownership, and the lookups to them that only cite. The one list, moved from the BFF's
/// <c>RecordOwnershipResolver</c> (<c>OwnershipParentEntities</c>, <c>IsOwnershipParent</c>, <c>IsCitation</c>), which reads it and
/// states why each table is or is not here. Owned by uac-r2.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OwnershipLookups"/> lists the COLUMNS of the onboarding tables,
/// not the parent tables, so it cannot say whether a value written to any other column files a row. Extension: the BFF's own list,
/// moved. Cost of doing nothing: the shared mapping member (<c>FilingParentMapping</c>) would need a second list of parent tables.
/// </remarks>
public static class OwnershipParents
{
    /// <summary>The ownership-parent tables (the BFF's <c>RecordOwnershipResolver.OwnershipParentEntities</c>).</summary>
    public static readonly IReadOnlyList<string> Tables =
    [
        "sprk_project",
        "sprk_matter",
        "sprk_workassignment",
        "sprk_servicerequest",
        "sprk_agreement",
        "sprk_analysis",
        "sprk_billingevent",
        "sprk_budget",
        "sprk_communication",
        "sprk_document",
        "sprk_event",
        "sprk_invoice",
        "sprk_kpiassessment",
        "sprk_memo",
        // unified-access-control-r2 #2084 (owner round 102 item 4): a rule scoped to a matter is that matter's child, and the
        // parent of its versions. sprk_policyversion is NOT listed: it is a lineage child only (SecureChildLineage), like
        // sprk_signal, because Signals and Decision Records name the version they cite, which files nothing.
        "sprk_policy",
        // ebilling-r1 task 089a (procedure model 5.2): a Procedure assignment is its record's child, and a record-scoped rule
        // set is its record's child and the parent of its rules. Both UserOwned (live spaarkedev1 2026-11-03).
        "sprk_procedureassignment",
        "sprk_reportcard",
        "sprk_ruleset",
        "sprk_spendsignal",
        "sprk_spendsnapshot",
        "sprk_todo",
        // spaarke-data-onboarding-r1 task 036a (uac-r2 rulings 2026-12-08): an import batch is the parent of its approval Decision
        // Record, its report StoredFile and its stage runs. UserOwned (task 011's script). Its answer is the configured batch approver
        // team, not its business unit's (RecordOwnershipResolver). A non-secure core of its own family, like the service request: not a
        // reparentable child, no SecureChildLineage entry or target.
        // A parent ONLY through ImportBatchFilingLookups: every other lookup to a batch (a landed row's stamp) is a citation.
        ImportBatch,
    ];

    private const string ImportBatch = "sprk_importbatch";

    private static readonly FrozenSet<string> TableSet = Tables.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The lookups to an ownership-parent table that CITE a record rather than file the row under it, as (table, column) in lower
    /// case. Every parent derivation leaves one out (#2084). A Signal names the rule that raised it; it is filed under its subject
    /// and core record, never under the rule.
    /// </summary>
    private static readonly FrozenSet<(string Table, string Column)> Citations = new[]
        {
            ("sprk_signal", "sprk_policy"),
            // ebilling-r1 task 095a: a from-email submission's link to the .eml it was read from. The .eml is an ownership-parent table
            // (sprk_document); read as a parent it would file the submission under the email (and under a Restricted email's isolation).
            // The submission is filed under its core record only; the link is a plain reference (SubmissionSourceEmailLinkNotFilingGuardTests).
            ("sprk_invoicesubmission", "sprk_sourceemaildocument"),
            // ebilling-r1 task 089a (procedure model 5.2): a Procedure assignment names what it assigns, pins or excludes; it is
            // filed under its record only. sprk_excludedpolicy targets an ownership-parent table (sprk_policy): read as a parent it
            // would file the override under the rule (and under a record-scoped rule's isolation). The other two target tables that
            // are no ownership parent; they are listed so the assignment's whole citation set is one declaration.
            ("sprk_procedureassignment", "sprk_excludedpolicy"),
            ("sprk_procedureassignment", "sprk_procedure"),
            ("sprk_procedureassignment", "sprk_pinnedversion"),
            // 089a review K7: a legacy uploaded rule set carries the document it was read from (RuleSetService stamps it). The document
            // is an ownership-parent table; read as a parent it would file the set under that document (and under its record's
            // isolation). A rule set is filed under its Procedure or core record only; the document link is provenance, not parentage.
            // ebilling-r1 task 116: the column stays until Remove-EbillingSourceDocumentColumns.ps1 runs with -Delete (after this BFF is
            // deployed); rows can still hold it until then. Remove this entry in the same change as that -Delete run, not before.
            ("sprk_ruleset", "sprk_sourcedocument"),
            // task 056 (field-mapping-server-write-path-r1). A private message's context reference decides where its two participants
            // see it, never filing, ownership or secure-if-any. It is deliberately NOT a Secure-only lookup, because both participants
            // are checked at send.
            ("sprk_communication", PrivateContextReference.Matter),
            ("sprk_communication", PrivateContextReference.Project),
            ("sprk_communication", PrivateContextReference.WorkAssignment),
        }.ToFrozenSet();

    /// <summary>
    /// spaarke-data-onboarding-r1 task 036a (uac-r2 gate review): the ONLY (child table, lookup column) pairs that file a row under an
    /// import batch, in lower case: its approval Decision Record, its stage runs and its report StoredFile. Any other lookup to a batch
    /// is a citation (<see cref="IsCitation(string?, string?, string?)"/>), and the BFF's resolver drops a batch parent from the
    /// question of any other child table (<see cref="MayBeFiledUnderImportBatch"/>).
    /// </summary>
    private static readonly FrozenSet<(string Table, string Column)> ImportBatchFilingLookups = new[]
        {
            ("sprk_decisionrecord", "sprk_regardingimportbatch"),
            ("sprk_processingjob", ImportBatch),
            ("sprk_storedfile", ImportBatch),
        }.ToFrozenSet();

    /// <summary>Whether a lookup to <paramref name="table"/> files a row under a parent for ownership.</summary>
    public static bool Contains(string? table) => !string.IsNullOrWhiteSpace(table) && TableSet.Contains(table);

    /// <summary>Whether <paramref name="column"/> of <paramref name="table"/> cites a record rather than files the row under it, in
    /// any case.</summary>
    public static bool IsCitation(string? table, string? column) =>
        table is not null && column is not null && Citations.Contains((table.ToLowerInvariant(), column.ToLowerInvariant()));

    /// <summary><see cref="IsCitation(string?, string?)"/> for a lookup whose TARGET is known: also true for a lookup to an import batch
    /// that does not file the row under it (<see cref="IsImportBatchFiling"/>), such as the <c>sprk_importbatch</c> stamp on a landed
    /// row. Code that has the target asks this one.</summary>
    public static bool IsCitation(string? table, string? column, string? target) =>
        IsCitation(table, column)
        || (string.Equals(target?.Trim(), ImportBatch, StringComparison.OrdinalIgnoreCase) && !IsImportBatchFiling(table, column));

    /// <summary>Whether <paramref name="column"/> of <paramref name="table"/> files the row under an import batch, in any case.</summary>
    public static bool IsImportBatchFiling(string? table, string? column) =>
        table is not null && column is not null
        && ImportBatchFilingLookups.Contains((table.Trim().ToLowerInvariant(), column.Trim().ToLowerInvariant()));

    /// <summary>Whether a row of <paramref name="table"/> may have an import batch as an ownership parent.</summary>
    public static bool MayBeFiledUnderImportBatch(string? table) =>
        !string.IsNullOrWhiteSpace(table)
        && ImportBatchFilingLookups.Any(l => string.Equals(l.Table, table.Trim(), StringComparison.OrdinalIgnoreCase));
}
