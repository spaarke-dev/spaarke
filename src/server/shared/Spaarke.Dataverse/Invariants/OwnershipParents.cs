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
        // spaarke-ip-module-r1 task 030 (uac-r2 conditions §3a): the IP family is a secure-flagged root
        // (SecureChildLineage.NonGrantRoots), and a right is its child and the parent of its links, inventor links,
        // ownership rows and the activities regarding it. Both UserOwned (docs/data-model, task 012).
        "sprk_ipfamily",
        "sprk_ipright",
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
        // spaarke-data-onboarding-r1 task 046: a budget revision is the parent of the Decision Records about it. UserOwned.
        "sprk_budgetrevision",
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
            // spaarke-ip-module-r1 task 030: a family's or a right's optional matter (FR-28, set by hand) is a cross-reference,
            // never filing: the family is the IP record's core record (D-IP-05). Read as a parent it would file a right under the
            // matter's business unit, and a secure matter would pull an ordinary family's right into its isolation.
            // SecureChildLineage leaves the lookup out too.
            ("sprk_ipfamily", "sprk_matterid"),
            ("sprk_ipright", "sprk_matterid"),
            // spaarke-ip-module-r1: a family's first filing right is a cross-reference, never filing. The right is filed under the family, not
            // the family under the right: the family is a root, and the pointer gives no access and decides no owner. SecureChildLineage and
            // RecordFamilyEdges leave the lookup out too.
            ("sprk_ipfamily", "sprk_firstfilingrightid"),
            // spaarke-ip-module-r1 task 051 (uac-r2 K2, 2026-12-10, task 050 review): a design item's representation document (the
            // drawing or photograph) is a citation, never filing: the item is owned like its right even when the document it cites is
            // secure. SecureChildLineage leaves the lookup out too.
            ("sprk_ipdesignitem", "sprk_representationdocumentid"),
            // spaarke-ip-module-r1 task 060b (owner decision 2026-12-11): a renewal's invoice is a cross-reference, never filing. The
            // invoice is an ownership-parent table and many renewals share one (a provider's bulk annuity invoice); read as a parent it
            // would file a renewal under the invoice's matter or business unit, and a secure matter's invoice would pull an ordinary
            // right's renewal into its isolation. The right is the renewal's only parent (SecureChildLineage leaves the lookup out too;
            // the family is its stamp).
            ("sprk_iprenewal", "sprk_invoiceid"),
            // spaarke-ip-module-r1 task 037b (b1): a wizard run's basis right is a cross-reference, never filing. The family is the
            // run's only parent (SecureChildLineage leaves the lookup out too); read as a parent the right would only repeat its family.
            ("sprk_ipwizardrun", "sprk_basisrightid"),
            // spaarke-rules-engine-r1 task 411c R3 (uac-r2 ruling C) with spaarke-ip-module-r1 task 030: an engine row's right stamp
            // (its engine-right lookup, named once, in the entry below) names the right the row is ABOUT, stamped once by
            // EngineEventCreator; the row is filed under its source Action only. The IP right is an ownership parent (task 030), so the
            // stamp would otherwise be read as filing. SecureChildLineage leaves the lookup out too (sprk_event files under its
            // sprk_regarding* lookups only).
            ("sprk_event", "sprk_engineright"),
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
