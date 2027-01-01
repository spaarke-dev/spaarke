using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse;

/// <summary>
/// The core-ancestor stamp taxonomy and its pure logic: which tables are core and child records, which columns name an
/// intermediate's root, which columns a stamp is copied from, and what one row says. Data and pure functions only: no I/O, no
/// logging and no refusal (spaarke-data-onboarding-r1 task 015 slice 4d-2).
/// </summary>
/// <remarks>
/// <para><b>Moved from</b> the BFF's <c>Services/Dataverse/CoreAncestorResolver.cs</c>: the lists and predicates,
/// <see cref="ClassifyStampSource"/> with its types, <see cref="IsPrivateMessage"/>, and the pure half of the derivation
/// (<see cref="DeriveStampsFromRow"/>). The resolver keeps the reads, the column probes, the logging and every refusal.</para>
/// <para><b>Who calls it.</b> The BFF's <c>CoreAncestorResolver</c>, whose members of the same names are these instances (so
/// its callers are unchanged); and the onboarding bulk import's <c>CoreAncestorStampJudgment</c>.</para>
/// <para><b>Pins.</b> The TypeScript (<c>PolymorphicResolverService.ts</c>) and PowerShell
/// (<c>Backfill-CoreAncestorStamps.ps1</c>) mirrors are pinned to these members by <c>CoreAncestorResolverTests</c>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the same members, inside the BFF's
/// <c>CoreAncestorResolver</c>; <see cref="CoreAncestorStamps"/> holds only the application of derived stamps. Extension:
/// <c>Spaarke.Dataverse</c> cannot reference the BFF, so the bulk path cannot read the resolver; moving the data and the pure
/// logic (and only those) is the extension. Cost of doing nothing: the bulk-import derivation would need a second copy of the
/// taxonomy, and a drifted copy stamps the wrong root, which grants the wrong people access.</para>
/// </remarks>
public static class CoreAncestorTaxonomy
{
    /// <summary>
    /// CORE record entities — direct grants required; these never inherit.
    /// <b>Pinned literally by test, and MUST equal the TypeScript <c>CORE_RECORD_ENTITIES</c>.</b>
    /// Changing this set changes who can see what.
    /// </summary>
    public static readonly IReadOnlyList<string> CoreRecordEntities =
    [
        "sprk_project",
        "sprk_matter",
        "sprk_workassignment",
        "sprk_servicerequest",
        // spaarke-ip-module-r1 task 030 (D-IP-05, FR-16; uac-r2 conditions §3a): the IP family is the IP module's core record.
        // Granting a family grants its rights and everything under them; a family never inherits.
        "sprk_ipfamily",
    ];

    /// <summary>
    /// CHILD record entities — inherit their core ancestor's rights in one hop, via the stamp derived from
    /// this taxonomy. <b>Pinned literally by test; MUST equal the TypeScript <c>CHILD_RECORD_ENTITIES</c>.</b>
    /// </summary>
    /// <remarks>
    /// Entities in NEITHER set (<c>sprk_budget</c>, <c>sprk_organization</c>, <c>contact</c>,
    /// <c>account</c>, <c>sprk_reportcard</c>) are intentionally unclassified for FR-26 — they confer access
    /// through other evaluator terms, never through core-ancestor inheritance. That is a distinct,
    /// non-error state; see <c>CoreAncestorStatus.Unclassified</c> in the BFF.
    /// <para><c>sprk_memo</c> was added by unified-access-control-r2 task 147 (owner round 2 item 6, C10 part 2). A memo
    /// carries all four <c>sprk_regarding{core}</c> lookups (live spaarkedev1, read-only, 2026-10-04). Since task 156,
    /// derivation keys on <see cref="IntermediateRootColumns"/>, not on this set, so the memo is ALSO an intermediate there
    /// (task 147 r1), a stamped child in <see cref="StampSourceColumns"/>, and has storage-resolver links
    /// (<c>RecordContainerResolver.ChildAncestorLinks</c>); only then does a record filed under a memo derive the memo's
    /// own core ancestor. The TypeScript <c>CHILD_RECORD_ENTITIES</c> changed in the same change, and
    /// <c>Taxonomy_MatchesTheTypeScriptSide</c> pins the two; <c>EveryChildTaxonomyEntity_IsAnIntermediate</c> pins that
    /// no CHILD type reads as Unclassified here while the TypeScript side derives it.</para>
    /// </remarks>
    public static readonly IReadOnlyList<string> ChildRecordEntities =
    [
        "sprk_invoice",
        "sprk_communication",
        "sprk_document",
        "sprk_event",
        "sprk_todo",
        "sprk_analysis",
        "sprk_memo",
        // spaarke-ip-module-r1 task 030: the right inherits its family in one hop (its stamp sprk_regardingipfamily, always
        // equal to sprk_familyid), and so do the rows on a right: its links (from-right), inventor links and ownership rows.
        // Each is an intermediate (IntermediateRootColumns) whose root is the family, so a record filed under one is stamped
        // with the family in one hop: the right carries the family, so no second hop is ever read.
        "sprk_ipright",
        "sprk_iprightlink",
        "sprk_ipinventorlink",
        "sprk_ipownership",
        // spaarke-ip-module-r1 task 051: a trademark class row and a design item sit on a right and are stamped with the right's
        // family in one hop, like a link (they are leaves: nothing is filed under them, but the right's family move re-stamps them).
        "sprk_iptrademarkclass",
        "sprk_ipdesignitem",
    ];

    /// <summary>
    /// The lookup column that carries each CORE entity's stamp on a child row. These four are the ONLY
    /// access-conferring ancestor lookups — any other <c>sprk_regarding*</c> column is a relationship, not an
    /// access edge.
    /// </summary>
    /// <remarks>
    /// ⚠️ Not every child entity carries all four: <c>sprk_invoice</c> carries only
    /// <c>sprk_regardingworkassignment</c> (ebilling-r1 task 012; it links a matter or project through typed
    /// <c>sprk_matter</c> / <c>sprk_project</c> lookups), while <c>sprk_todo</c> and <c>sprk_event</c>
    /// carry all four (live spaarkedev1, read-only, 2026-10-01 — an earlier note here
    /// that <c>sprk_todo</c> lacks <c>sprk_regardingservicerequest</c> was stale). Presence is therefore always
    /// resolved against live metadata, never assumed — reading a non-existent column would fault and turn a
    /// schema gap into a blocked write.
    /// </remarks>
    public static readonly IReadOnlyList<(string EntityType, string LookupAttribute)> CoreAncestorLookups =
    [
        ("sprk_project", "sprk_regardingproject"),
        ("sprk_matter", "sprk_regardingmatter"),
        ("sprk_workassignment", "sprk_regardingworkassignment"),
        ("sprk_servicerequest", "sprk_regardingservicerequest"),
        // spaarke-ip-module-r1 task 030: the family stamp. Live on sprk_ipright, sprk_iprightlink, sprk_ipinventorlink,
        // sprk_ipownership (tasks 012, 014) and on sprk_event, sprk_communication, sprk_todo, sprk_memo, sprk_analysis (task 015).
        ("sprk_ipfamily", "sprk_regardingipfamily"),
    ];

    private static readonly HashSet<string> CoreSet = new(CoreRecordEntities, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ChildSet = new(ChildRecordEntities, StringComparer.OrdinalIgnoreCase);

    // -------------------------------------------------------------------------
    // Task 156 (owner round 4 item 5, option b): the topology the stamp is copied along.
    //
    // A child's stamp is a COPY of the root of the record it is filed under (its "intermediate"). For the copy to
    // stay equal to the root, three things must agree on one table: what the root of each intermediate IS (its root
    // columns), which child tables carry a copy and from which columns (the stamp sources), and which of those
    // columns is THE source on a given row (ClassifyStampSource). The cascade (CoreAncestorRestamper), the
    // reconciliation job and RecordContainerResolver's live comparison all read these three — so they cannot
    // disagree about what "stale" means.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The columns ON each intermediate that name its root (project / matter / work assignment / service request), by
    /// root entity. From the task 155 f3 live sweep plus the task 156 sweep of the five types f3 classified but did not
    /// describe (spaarkedev1, read-only, 2026-10-02). <b>Pinned by test; the TypeScript
    /// <c>INTERMEDIATE_ROOT_COLUMNS</c> MUST equal it row for row (task 169).</b>
    /// </summary>
    /// <remarks>
    /// <para><b>Why not just the four <c>sprk_regarding{core}</c> columns.</b> Until task 156 the BFF resolver derived a
    /// child target's root ONLY from those four. Four of the eight intermediates do not carry them:
    /// <c>sprk_invoice</c> and <c>sprk_budget</c> name their root through typed <c>sprk_matter</c> /
    /// <c>sprk_project</c>, and <c>sprk_document</c> through typed <c>sprk_matter</c> / <c>sprk_project</c> /
    /// <c>sprk_workassignment</c> (and their <c>sprk_related*</c> twins — 0 live rows set those, 2026-10-02). So a to-do
    /// under an invoice or a document carried NO stamp, and agreement / budget / report card were not derived at all
    /// (Unclassified). Owner round 4 item 5 puts all of them in scope: a child's stamp must equal the root of
    /// whatever it is filed under. Agreement and report card DO carry <c>sprk_regardingmatter</c> /
    /// <c>sprk_regardingproject</c>.</para>
    /// <para><b>The access taxonomy is untouched.</b> <see cref="ChildRecordEntities"/> and
    /// <see cref="CoreRecordEntities"/> (pinned to the TypeScript side) do not change: a core record still never
    /// inherits, and nothing here makes an intermediate itself inherit. What changes is only what a child filed
    /// under one of these types is stamped WITH.</para>
    /// <para><b>The client mirror derives the same table (task 169).</b> <c>PolymorphicResolverService.ts</c> carries a
    /// literal <c>INTERMEDIATE_ROOT_COLUMNS</c> that <c>deriveCoreAncestorStamps</c> reads with the same ambiguity
    /// rule, so a child picked through the RegardingResolver PCF under any of these types is stamped at save time.
    /// This table stays the source of truth (ADR-002 WP-2: the server owns the invariant, the client previews it);
    /// <c>CoreAncestorResolverTests.IntermediateRootColumns_MatchTheTypeScriptSide</c> and
    /// <c>CoreAncestorResolverTests.CoreAncestorLookups_MatchTheTypeScriptSide</c> fail the build if the TypeScript
    /// table or its stamp columns drift from this one. Client create paths that do not call the derivation at all
    /// remain the reconciliation job's to stamp (WP-5).</para>
    /// <para>Two columns of one root type on one row (a document's <c>sprk_matter</c> and <c>sprk_relatedmatter</c>)
    /// that name DIFFERENT records are a derivation ERROR — the root is not known, so nothing is stamped.</para>
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Column, string RootEntity)>> IntermediateRootColumns =
        new Dictionary<string, IReadOnlyList<(string Column, string RootEntity)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_communication"] = StandardRootColumns(),
            ["sprk_event"] = StandardRootColumns(),
            ["sprk_todo"] = StandardRootColumns(),
            ["sprk_analysis"] = StandardRootColumns(),
            // Task 147 r1: the memo joined the CHILD taxonomy (owner round 2 item 6), so it is an intermediate too — a
            // record filed under a memo is stamped with the memo's root. It carries all four sprk_regarding{core}
            // columns (live spaarkedev1, read-only, 2026-10-04), the same four the TypeScript derivation reads for a
            // CHILD target, so C# and TypeScript agree for a memo target. Without this entry the C# side read a memo
            // target as Unclassified while the TypeScript side derived it (verifier item 1).
            ["sprk_memo"] = StandardRootColumns(),
            // ebilling-r1 task 013 (FR-05): task 012 gave the invoice sprk_regardingworkassignment (live spaarkedev1,
            // 2026-10-15) beside its typed sprk_matter / sprk_project, so an invoice filed under a work assignment is a root
            // column too. The TypeScript mirror and RecordContainerResolver.ChildAncestorLinks changed in the same change.
            ["sprk_invoice"] =
            [
                ("sprk_project", "sprk_project"), ("sprk_matter", "sprk_matter"),
                ("sprk_regardingworkassignment", "sprk_workassignment"),
            ],
            // ebilling-r1 task 026 (FR-15, D-94, uac-r2 option A): the Invoice Line, so a Signal or Decision Record about a line
            // (sprk_regardinginvoiceline) is stamped with the line's root. Root columns are ONLY the line's own core lookups
            // (FR-05, D-75), read live, spaarkedev1 2026-10-16 (EntityDefinitions(sprk_billingevent)/ManyToOneRelationships):
            // sprk_project -> sprk_project, sprk_matter -> sprk_matter, sprk_regardingworkassignment -> sprk_workassignment.
            // NEVER sprk_invoice (a line may in future not belong to exactly one invoice) and never sprk_resolvedtimekeeper
            // (a timekeeper is a party). Not a CHILD (ChildRecordEntities unchanged): an intermediate only, like the budget.
            // More than one of these set is a derivation error (SingleRootIntermediates). The TypeScript mirror and
            // RecordContainerResolver.ChildAncestorLinks changed in the same change.
            ["sprk_billingevent"] =
            [
                ("sprk_project", "sprk_project"), ("sprk_matter", "sprk_matter"),
                ("sprk_regardingworkassignment", "sprk_workassignment"),
            ],
            // The canonical document link vocabulary's (Spaarke.Dataverse.DocumentLinkFields — the one declaration)
            // links to a project / matter / work assignment: the typed column and its related twin. EXCLUDED, by name:
            // the related service request (a service request cannot carry sprk_issecure, and the storage resolver
            // holds it) and every link to a non-root. spaarke-ip-module-r1 task 030, uac-r2 C1: sprk_relatedipfamily joins
            // them, the family being a core root here exactly as on the communication (its StandardRootColumns carry
            // sprk_regardingipfamily). The storage resolver FOLLOWS a document's family link (ChildAncestorLinks), so the
            // child's family copy must be derived from it, or a child of such a document refuses container_ancestor_stale
            // forever (CoreAncestorStampTopologyLockstepTests). sprk_relatedipright is a link to an intermediate: excluded.
            ["sprk_document"] = DocumentLinkFields.All
                .Where(f => f.TargetEntityLogicalName is "sprk_matter" or "sprk_project" or "sprk_workassignment"
                    or "sprk_ipfamily")
                .Select(f => (f.LogicalName, f.TargetEntityLogicalName))
                .ToArray(),
            ["sprk_agreement"] = [("sprk_regardingmatter", "sprk_matter"), ("sprk_regardingproject", "sprk_project")],
            ["sprk_reportcard"] = [("sprk_regardingmatter", "sprk_matter"), ("sprk_regardingproject", "sprk_project")],
            ["sprk_budget"] = [("sprk_matter", "sprk_matter"), ("sprk_project", "sprk_project")],
            // spaarke-ip-module-r1 task 030 (docs/data-model/sprk_ipright.md, sprk_ipownership.md; live spaarkedev1): a right
            // names its family twice, the required sprk_familyid and its stamp (IpFamilyInvariant.StampRule keeps them equal);
            // two different families on one row are a derivation error, so nothing is stamped (fail closed). A link carries its
            // from-right's family as its stamp; an inventor link or ownership row sits on the family or on a right.
            ["sprk_ipright"] = [("sprk_familyid", "sprk_ipfamily"), ("sprk_regardingipfamily", "sprk_ipfamily")],
            ["sprk_iprightlink"] = [("sprk_regardingipfamily", "sprk_ipfamily")],
            ["sprk_ipinventorlink"] = [("sprk_familyid", "sprk_ipfamily"), ("sprk_regardingipfamily", "sprk_ipfamily")],
            ["sprk_ipownership"] = [("sprk_familyid", "sprk_ipfamily"), ("sprk_regardingipfamily", "sprk_ipfamily")],
            // task 051: a class row and a design item name their family only through their stamp (the right is their source, below).
            ["sprk_iptrademarkclass"] = [("sprk_regardingipfamily", "sprk_ipfamily")],
            ["sprk_ipdesignitem"] = [("sprk_regardingipfamily", "sprk_ipfamily")],
        };

    private static IReadOnlyList<(string Column, string RootEntity)> StandardRootColumns() =>
        CoreAncestorLookups.Select(l => (l.LookupAttribute, l.EntityType)).ToArray();

    /// <summary>
    /// The child tables that CARRY a stamp, and the columns on each that name the intermediate the stamp is copied
    /// from. From the task 155 f3 / f4 live sweeps (to-do, event, communication) and the task 156 sweep of
    /// <c>sprk_analysis</c> (2026-10-02).
    /// </summary>
    /// <remarks>
    /// Ontology task 144 adds <c>sprk_signal</c> and <c>sprk_decisionrecord</c>, stamped OUTSIDE the access taxonomy
    /// (<see cref="StampedOutsideAccessTaxonomy"/>), so the restamper and the reconciliation job keep their stamp equal to
    /// their subject's current root; <c>sprk_iprenewal</c> is stamped the same way, from its right's family.
    /// Of the tables in the access taxonomy, only these carry the <c>sprk_regarding{core}</c> stamp columns. A document, an invoice, a work
    /// assignment, a project and a contact carry none, so they are never re-stamped (a work assignment's
    /// <c>sprk_regardingmatter</c> is its own, user-chosen filing — task 155 interpretation iii). A service request is
    /// CORE: a to-do's <c>sprk_regardingservicerequest</c> is a root column, not a source. <c>sprk_analysis</c>'s
    /// NOT NULL <c>sprk_documentid</c> is the document it ANALYSES (its input), not what it is filed under, so it is not
    /// a source either; the storage resolver reads it as a carrier (<c>RecordContainerResolver</c>).
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Column, string Intermediate)>> StampSourceColumns =
        new Dictionary<string, IReadOnlyList<(string Column, string Intermediate)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_todo"] =
            [
                ("sprk_regardinganalysis", "sprk_analysis"), ("sprk_regardingcommunication", "sprk_communication"),
                ("sprk_regardingdocument", "sprk_document"), ("sprk_regardingevent", "sprk_event"),
                ("sprk_regardinginvoice", "sprk_invoice"), ("sprk_regardingagreement", "sprk_agreement"),
                ("sprk_regardingbudget", "sprk_budget"), ("sprk_regardingreportcard", "sprk_reportcard"),
                IpRightSource,
            ],
            ["sprk_event"] =
            [
                ("sprk_regardinganalysis", "sprk_analysis"), ("sprk_regardingcommunication", "sprk_communication"),
                ("sprk_regardingevent", "sprk_event"), ("sprk_regardinginvoice", "sprk_invoice"),
                ("sprk_regardingagreement", "sprk_agreement"), ("sprk_regardingbudget", "sprk_budget"),
                ("sprk_regardingreportcard", "sprk_reportcard"),
                IpRightSource,
            ],
            ["sprk_communication"] =
            [
                ("sprk_regardinginvoice", "sprk_invoice"), ("sprk_regardingevent", "sprk_event"),
                ("sprk_regardinganalysis", "sprk_analysis"), ("sprk_regardingbudget", "sprk_budget"),
                ("sprk_regardingreportcard", "sprk_reportcard"),
                IpRightSource,
            ],
            ["sprk_analysis"] =
            [
                ("sprk_regardingbudget", "sprk_budget"), ("sprk_regardingcommunication", "sprk_communication"),
                ("sprk_regardingdocument", "sprk_document"), ("sprk_regardinginvoice", "sprk_invoice"),
                IpRightSource,
            ],
            // Task 147 r1 (live sweep of sprk_memo, read-only, 2026-10-04): a memo carries the four stamp columns and
            // these eight lookups to intermediates. Its report-card lookup is named sprk_reportcard, not
            // sprk_regardingreportcard. The BFF's memo create stamps a memo filed under one of these (WP-1), so the
            // copy must be kept fresh by the restamper and the stamp job like every other stamped child.
            ["sprk_memo"] =
            [
                ("sprk_regardinganalysis", "sprk_analysis"), ("sprk_regardingcommunication", "sprk_communication"),
                ("sprk_regardingdocument", "sprk_document"), ("sprk_regardingevent", "sprk_event"),
                ("sprk_regardinginvoice", "sprk_invoice"), ("sprk_regardingagreement", "sprk_agreement"),
                ("sprk_regardingbudget", "sprk_budget"), ("sprk_reportcard", "sprk_reportcard"),
                IpRightSource,
            ],
            // spaarke-ip-module-r1 task 030: the rows on a right are stamped with the right's family in one hop. A row on the
            // family itself (sprk_familyid) is filed under no intermediate: IpFamilyInvariant.StampRule copies the family.
            ["sprk_iprightlink"] = [("sprk_fromrightid", "sprk_ipright")],
            // task 051: a class row and a design item are stamped with their right's family in one hop.
            ["sprk_iptrademarkclass"] = [("sprk_rightid", "sprk_ipright")],
            ["sprk_ipdesignitem"] = [("sprk_rightid", "sprk_ipright")],
            ["sprk_ipinventorlink"] = [("sprk_rightid", "sprk_ipright")],
            ["sprk_ipownership"] = [("sprk_rightid", "sprk_ipright")],
            // spaarke-ip-module-r1: a renewal period follows its right's family, outside the access taxonomy (StampedOutsideAccessTaxonomy).
            ["sprk_iprenewal"] = [("sprk_rightid", "sprk_ipright")],
            // Ontology task 144 (D-131, child-record contract C2): a Signal and a Decision Record are stamped children OUTSIDE
            // the access taxonomy (StampedOutsideAccessTaxonomy). Their stamp lives in the four sprk_regarding{core} columns (the
            // To Do convention) and follows their SUBJECT: these are the subject lookups that name an intermediate (live
            // spaarkedev1 2026-10-12, ontology task 140; solution source sprk_Signal / sprk_DecisionRecord). A subject that is
            // itself a core (sprk_regarding{matter,project,workassignment,servicerequest}) is the row's own root, never a
            // source, so ClassifyStampSource reads such a row as filed under no intermediate and nothing re-stamps it. The
            // typed sprk_matter / sprk_project / sprk_workassignment and the decision context (sprk_corerecordid,
            // sprk_corerecordtype, the policy version, the snapshot) are not stamp columns and are never written here (D-34).
            ["sprk_signal"] = OntologySubjectSources(),
            // spaarke-ip-module-r1 task 023 criterion 4: a Decision Record about an IP right (a non-routine close) is filed under the right
            // (TodoRegardingBuilder.DecisionRecordRegardingLookupByEntity) and stamped with the right's family in one hop, like an activity
            // regarding a right. Not the Signal: no R1 producer files a Signal under a right (uac-r2, 2026-12-09).
            // spaarke-data-onboarding-r1 task 046: and about a budget, stamped with the budget's matter or project. Not the Signal. A budget
            // revision is no source: no root column names its core, so its record keeps the stamp it was written with.
            ["sprk_decisionrecord"] = [.. OntologySubjectSources(), IpRightSource, ("sprk_regardingbudget", "sprk_budget")],
        };

    /// <summary>spaarke-ip-module-r1 task 030: an activity regarding an IP right (task 015's typed lookup) is stamped with
    /// the right's family. A property, not a field: the dictionary above initialises first in textual order.</summary>
    private static (string Column, string Intermediate) IpRightSource => ("sprk_regardingipright", "sprk_ipright");

    /// <summary>The subject lookups of a Signal / Decision Record that name an intermediate (task 144): the stamp's sources.
    /// ebilling-r1 task 026 (FR-15, D-94): + the invoice-line subject, <c>sprk_regardinginvoiceline</c> → <c>sprk_billingevent</c>
    /// (live spaarkedev1 2026-10-16, <c>scripts/ebilling/Deploy-EbillingSignalLineSubjectSchema.ps1</c>).</summary>
    private static IReadOnlyList<(string Column, string Intermediate)> OntologySubjectSources() =>
    [
        ("sprk_regardingcommunication", "sprk_communication"), ("sprk_regardingdocument", "sprk_document"),
        ("sprk_regardingevent", "sprk_event"), ("sprk_regardinginvoice", "sprk_invoice"),
        ("sprk_regardingtodo", "sprk_todo"), ("sprk_regardinginvoiceline", "sprk_billingevent"),
    ];

    /// <summary>
    /// ebilling-r1 task 026 (FR-05, D-94 condition 3): intermediates whose row names exactly ONE root. A line naming more than one
    /// (a matter AND a project, say) is a derivation ERROR here, never two stamps: FR-05 refuses, never picks, and the D-75 rule
    /// means nothing on the row can say which one it belongs to. (Every other intermediate may legitimately name several roots.)
    /// </summary>
    public static readonly IReadOnlySet<string> SingleRootIntermediates =
        new HashSet<string>(["sprk_billingevent"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The typed PARTY regarding lookups of each table that carries the polymorphic pair (task 155 f5, from the f3 / f4
    /// live sweeps). The regarding builders write a party's typed lookup and the pair id together, so a pair id equal
    /// to one of these names a person or organization — not ownership, and not a stamp source. One table for the
    /// storage resolver's pair rule 3 (<c>RecordContainerResolver.ChildAncestorLinks</c>) and for
    /// <see cref="ClassifyStampSource"/>. <c>sprk_analysis</c> has none (live 2026-10-02).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Column, string Target)>> PartyRegardingColumns =
        new Dictionary<string, IReadOnlyList<(string Column, string Target)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_todo"] =
            [
                ("sprk_regardingcontact", "contact"), ("sprk_regardingorganization", "sprk_organization"),
            ],
            ["sprk_event"] =
            [
                ("sprk_regardingcontact", "contact"), ("sprk_regardingorganization", "sprk_organization"),
                ("sprk_regardingaccount", "account"),
            ],
            ["sprk_communication"] =
            [
                ("sprk_regardingperson", "contact"), ("sprk_regardingorganization", "sprk_organization"),
                ("sprk_regardingaccount", "account"),
            ],
            // Task 147 r1 (live 2026-10-04). A timekeeper is a person (a biller on an invoice line): a party, as a
            // contact is, never an owner of content.
            ["sprk_memo"] =
            [
                ("sprk_regardingcontact", "contact"), ("sprk_regardingorganization", "sprk_organization"),
                ("sprk_regardingtimekeeper", "sprk_timekeeper"),
            ],
            // spaarke-SPA-external-access-platform-r3 task 031 (owner decision 2026-10-11: a service request regarding a
            // secure record stores its documents in that record's container), so the storage resolver now reads the
            // service request's own row, pair included. Its party regarding lookups, from the solution source
            // (Entities/sprk_ServiceRequest/Entity.xml; Other/Relationships/{Account,Contact,sprk_Organization}.xml).
            // sprk_requestedby (→ contact) is the requester, not a regarding: no builder pairs it with the pair id.
            ["sprk_servicerequest"] =
            [
                ("sprk_regardingcontact", "contact"), ("sprk_regardingorganization", "sprk_organization"),
                ("sprk_regardingaccount", "account"),
            ],
        };

    /// <summary>
    /// The stamped tables that are OUTSIDE the access taxonomy (ontology task 144; the exemption unified-access-control-r2
    /// chose, option A): they carry the stamp (<see cref="StampSourceColumns"/>), but they are not in
    /// <see cref="ChildRecordEntities"/> (nor the TypeScript <c>CHILD_RECORD_ENTITIES</c>), never an intermediate
    /// (<see cref="IntermediateRootColumns"/>), and never read by the storage resolver. <b>The one source</b> every guard over
    /// the stamp topology reads (<c>CoreAncestorResolverTests.StampSourceTopology_IsClosed</c>,
    /// <c>CoreAncestorStampTopologyLockstepTests</c>, the <c>StampFreshness</c> theory); pinned both ways, and
    /// <c>StampedOutsideAccessTaxonomyGuardTests</c> fails the build if anything links TO one of them. Why:
    /// <see cref="StampedOutsideAccessTaxonomyReason"/>.
    /// </summary>
    public static readonly IReadOnlyList<string> StampedOutsideAccessTaxonomy =
    [
        "sprk_signal",
        "sprk_decisionrecord",
        "sprk_iprenewal",
    ];

    /// <summary>Why <see cref="StampedOutsideAccessTaxonomy"/> exists — the claim its guards hold the code to.</summary>
    public const string StampedOutsideAccessTaxonomyReason =
        "Ontology Signals and Decision Records (D-131, child-record contract C2) carry the sprk_regarding{core} stamp so it "
        + "follows their subject's family when the subject is re-filed. The stamp is never an access input for them: access "
        + "is D-130 ownership through RecordOwnershipResolver, which reads the stamp only as one more parent (a secure parent "
        + "wins), and no reader grants on it (SignalCoreRecordAccess reads the row and its immutable core as the caller). "
        + "They are not in the CHILD access taxonomy and are not intermediates; nothing in the stamp or storage topology is "
        + "filed under them, so the storage resolver never reads one, and the only lineage edge into one is Signal to "
        + "Decision Record, which only narrows (a secure Decision Record makes its Signal secure). "
        + "The re-own a re-stamp leads to fails closed: the restamper writes stamp columns only, "
        + "never the owner; the owner moves only through SecureChildReconciler. A refused re-own into a secure parent keeps "
        + "the previous owner until the reconciler succeeds, and a persistent refusal fails every 2-minute run (the root stays "
        + "in incompleteRoots with Success=false, and AfterRefileAsync logs an Error after its second attempt). A refused "
        + "release out of isolation leaves the row isolated: a refusal never puts a row on a wider owner. "
        + "An IP renewal period (sprk_iprenewal) is stamped with its right's family and stands outside for the same reasons: its "
        + "stamp is only one more ownership parent, no reader grants on it, no lookup in the stamp, storage or lineage topology names "
        + "it, the storage resolver never reads one, and a notification that names one stays withheld (NotificationRecipientAccess).";

    private static readonly HashSet<string> StampedOutsideAccessTaxonomySet =
        new(StampedOutsideAccessTaxonomy, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="entityLogicalName"/> is in <see cref="StampedOutsideAccessTaxonomy"/>.</summary>
    public static bool IsStampedOutsideAccessTaxonomy(string entityLogicalName) =>
        !string.IsNullOrWhiteSpace(entityLogicalName) && StampedOutsideAccessTaxonomySet.Contains(entityLogicalName);

    /// <summary>The party regarding column names of <paramref name="entity"/> (empty when it has none).</summary>
    public static IReadOnlyList<string> PartyRegardingColumnNames(string entity) =>
        PartyRegardingColumns.TryGetValue(entity, out var parties) ? parties.Select(p => p.Column).ToArray() : [];

    /// <summary>The polymorphic regarding pair's record id column (a STRING — ADR-024 resolver field).</summary>
    public const string RegardingRecordIdColumn = RecordColumnSets.RegardingPairIdColumn;

    /// <summary>The polymorphic regarding pair's type column (Lookup → <c>sprk_recordtype_ref</c>).</summary>
    public const string RegardingRecordTypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    /// <summary>True when <paramref name="entityLogicalName"/> carries a stamp (it is one of <see cref="StampSourceColumns"/>).</summary>
    public static bool IsStampedChildEntity(string entityLogicalName) =>
        !string.IsNullOrWhiteSpace(entityLogicalName) && StampSourceColumns.ContainsKey(entityLogicalName);

    /// <summary>
    /// spaarke-ip-module-r1 task 030: the typed lookup on a table that names its CORE record directly, so its stamp is a copy of
    /// that lookup with no intermediate and no read (a right's <c>sprk_familyid</c>; an inventor link or ownership row that sits
    /// on the family). Planned by the BFF's <c>CoreAncestorRestamper.PlanStampOfRowAsync</c> like a stamp copied from a source, so
    /// the create path binds it before the owner is asked (steps 6½ and 10). Kept equal afterwards by the table's writers: the
    /// lookup and the stamp are fixed after create on every generic path (<c>RecordTableRules.Ip.cs</c>), and the key-field
    /// change writes both (<c>IpKeyFieldChange</c>).
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md §11): Existing — <see cref="StampSourceColumns"/> copies a stamp from an
    /// intermediate's root, and a core target needs none. Extension — it is extended (a typed core column plans the same stamp
    /// shape through the same plan and bind), not a parallel writer. Cost of doing nothing — a new right has no family stamp, so
    /// nothing filed under it reaches the family in one hop and the family's access does not reach its rights' children.</remarks>
    public static readonly IReadOnlyDictionary<string, (string Column, string Core)> CoreCopyColumns =
        new Dictionary<string, (string Column, string Core)>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_ipright"] = ("sprk_familyid", "sprk_ipfamily"),
            ["sprk_ipinventorlink"] = ("sprk_familyid", "sprk_ipfamily"),
            ["sprk_ipownership"] = ("sprk_familyid", "sprk_ipfamily"),
        };

    /// <summary>
    /// spaarke-ip-module-r1 task 030: intermediates that always name a root (a right always has its family, FR-09). A row filed
    /// under one whose root cannot be read as a stamp is refused (<c>CoreAncestorRestamper.PlanStampOfRowAsync</c>), never created
    /// without the family's access.
    /// </summary>
    public static readonly IReadOnlySet<string> RootRequiredIntermediates =
        new HashSet<string>(["sprk_ipright"], StringComparer.OrdinalIgnoreCase);

    /// <summary>task 030: true when a create of <paramref name="entityLogicalName"/> plans and binds an I-1 stamp: a stamped child
    /// (<see cref="IsStampedChildEntity"/>) or a table that copies its core (<see cref="CoreCopyColumns"/>).</summary>
    public static bool IsCreateStamped(string entityLogicalName) =>
        IsStampedChildEntity(entityLogicalName)
        || (!string.IsNullOrWhiteSpace(entityLogicalName) && CoreCopyColumns.ContainsKey(entityLogicalName));

    /// <summary>True when a child filed under <paramref name="entityLogicalName"/> is stamped with ITS root.</summary>
    public static bool IsStampSourceEntity(string entityLogicalName) =>
        !string.IsNullOrWhiteSpace(entityLogicalName) && IntermediateRootColumns.ContainsKey(entityLogicalName);

    /// <summary>The root types a child can copy from <paramref name="intermediate"/> (its root columns' entities).</summary>
    public static IReadOnlySet<string> CarriableRootTypes(string intermediate) =>
        IntermediateRootColumns.TryGetValue(intermediate, out var columns)
            ? new HashSet<string>(columns.Select(c => c.RootEntity), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The stamp column on a child for a root entity (<c>sprk_matter</c> → <c>sprk_regardingmatter</c>).</summary>
    public static string StampColumnFor(string rootEntity) =>
        CoreAncestorLookups.First(l => string.Equals(l.EntityType, rootEntity, StringComparison.OrdinalIgnoreCase))
            .LookupAttribute;

    /// <summary>
    /// Which record on a child row its stamp is copied from — the ONE rule the cascade, the reconciliation job and the
    /// storage resolver all apply (task 156).
    /// </summary>
    /// <remarks>
    /// <para>The row's own regarding pair (<c>sprk_regardingrecordid</c>) says what the user filed it under, and the
    /// regarding builders write it with the typed lookup:</para>
    /// <list type="number">
    /// <item>No typed source column set → <see cref="StampSourceKind.NotFiledUnderAnIntermediate"/>: any root column
    /// on the row is its own, direct link.</item>
    /// <item>The pair names a ROOT column set on the row → <see cref="StampSourceKind.DirectRootLink"/>: the user chose
    /// that root (the Office "carrier" to-do: a record regarding plus the document / email it was created from). Every
    /// source column set is a CARRIER, and no root column is a copy.</item>
    /// <item>The pair names a source column set on the row → <see cref="StampSourceKind.Source"/>: that record. The
    /// other source columns set are carriers.</item>
    /// <item>The pair names something else on the row is not carrying (another record entirely) →
    /// <see cref="StampSourceKind.InconsistentPair"/>: the row disagrees with itself; nothing is decided from it.</item>
    /// <item>No pair (or a pair naming the row's own typed party, which the pair rule treats as no pair): exactly one
    /// source column set → <see cref="StampSourceKind.Source"/> (the writers that stamp without a pair —
    /// <c>TaskActionCore</c>, an Ambiguous inbound association — set exactly one regarding); more than one →
    /// <see cref="StampSourceKind.AmbiguousSource"/>.</item>
    /// </list>
    /// </remarks>
    /// <param name="childEntity">A table in <see cref="StampSourceColumns"/>.</param>
    /// <param name="row">The child row, carrying at least its source columns, its stamp columns and its pair id.</param>
    /// <param name="partyRegardingColumns">The row's typed party regarding lookups (an id equal to one of them is "no pair").</param>
    public static StampSourceDecision ClassifyStampSource(
        string childEntity, Entity row, IEnumerable<string>? partyRegardingColumns = null)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!StampSourceColumns.TryGetValue(childEntity, out var sourceColumns))
        {
            return StampSourceDecision.None;
        }

        var setSources = sourceColumns
            .Select(s => (s.Column, s.Intermediate, Id: row.GetAttributeValue<EntityReference>(s.Column)?.Id ?? Guid.Empty))
            .Where(s => s.Id != Guid.Empty)
            .Select(s => new StampSourceLink(s.Column, s.Intermediate, s.Id))
            .ToList();

        if (setSources.Count == 0)
        {
            return StampSourceDecision.None;
        }

        var setRootIds = CoreAncestorLookups
            .Select(l => row.GetAttributeValue<EntityReference>(l.LookupAttribute)?.Id ?? Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToHashSet();

        var rawPair = row.GetAttributeValue<string>(RegardingRecordIdColumn);
        Guid? pairId = null;
        if (!string.IsNullOrWhiteSpace(rawPair))
        {
            if (!Guid.TryParse(rawPair.Trim(), out var parsed) || parsed == Guid.Empty)
            {
                return new StampSourceDecision(StampSourceKind.InconsistentPair, null, setSources);
            }

            var namesParty = (partyRegardingColumns ?? [])
                .Any(c => row.GetAttributeValue<EntityReference>(c) is { } party && party.Id == parsed);
            if (!namesParty)
            {
                pairId = parsed;
            }
        }

        if (pairId is { } named)
        {
            if (setRootIds.Contains(named))
            {
                return new StampSourceDecision(StampSourceKind.DirectRootLink, null, setSources);
            }

            var source = setSources.FirstOrDefault(s => s.Id == named);
            return source is not null
                ? new StampSourceDecision(StampSourceKind.Source, source, setSources.Where(s => s != source).ToList())
                : new StampSourceDecision(StampSourceKind.InconsistentPair, null, setSources);
        }

        return setSources.Count == 1
            ? new StampSourceDecision(StampSourceKind.Source, setSources[0], [])
            : new StampSourceDecision(StampSourceKind.AmbiguousSource, null, setSources);
    }

    /// <summary>
    /// fm task 056 (owner 2026-11-22: a private message is never filed; UAC-r2: fail closed wherever a filing is read): whether
    /// <paramref name="row"/> of <paramref name="entityLogicalName"/> is a private message, which holds NO core ancestor. As a
    /// target it derives none (<see cref="DeriveStampsFromRow"/>), and as a stamped child its copy is planned against no root, so a
    /// held copy is cleared (the BFF's <c>CoreAncestorRestamper.RestampChildAsync</c> and <c>CoreAncestorStampReconciliationJob</c>).
    /// The row must be read with the reference columns the table has (the BFF's <c>PrivateContextColumns.PresentColumnsOf</c>).
    /// </summary>
    public static bool IsPrivateMessage(string entityLogicalName, Entity row) =>
        string.Equals(entityLogicalName, "sprk_communication", StringComparison.OrdinalIgnoreCase)
        && PrivateContextReference.IsPrivate(row);

    /// <summary>True when the entity is a CORE record (direct grants required).</summary>
    public static bool IsCoreRecordEntity(string entityLogicalName) =>
        !string.IsNullOrWhiteSpace(entityLogicalName) && CoreSet.Contains(entityLogicalName);

    /// <summary>True when the entity is a CHILD record (inherits via its core ancestor).</summary>
    public static bool IsChildRecordEntity(string entityLogicalName) =>
        !string.IsNullOrWhiteSpace(entityLogicalName) && ChildSet.Contains(entityLogicalName);

    /// <summary>
    /// What the row of an intermediate says its root is: the pure half of the BFF's derivation
    /// (<c>CoreAncestorResolver.ResolveStampsAsync</c>). No I/O and no logging. The decisions are taken in this order: a private
    /// message (<see cref="IsPrivateMessage"/>) has no ancestor; two columns of one root type naming different records; no
    /// stamp; more than one root on a <see cref="SingleRootIntermediates"/> table; otherwise the stamps.
    /// </summary>
    /// <param name="targetEntityLogicalName">The intermediate whose row was read.</param>
    /// <param name="presentRootColumns">Its <see cref="IntermediateRootColumns"/> that exist in this environment, in table order.</param>
    /// <param name="row">The read row, carrying those columns (and, on a communication, the private-message reference columns).</param>
    public static CoreAncestorRowDerivation DeriveStampsFromRow(
        string targetEntityLogicalName,
        IReadOnlyList<(string Column, string RootEntity)> presentRootColumns,
        Entity row)
    {
        ArgumentNullException.ThrowIfNull(presentRootColumns);
        ArgumentNullException.ThrowIfNull(row);

        if (IsPrivateMessage(targetEntityLogicalName, row))
        {
            return new CoreAncestorRowDerivation(CoreAncestorRowKind.PrivateMessage, []);
        }

        var stamps = new List<CoreAncestorStamp>();
        foreach (var (column, rootEntity) in presentRootColumns)
        {
            var reference = row.GetAttributeValue<EntityReference>(column);
            if (reference is null || reference.Id == Guid.Empty)
            {
                continue;
            }

            var stampColumn = StampColumnFor(rootEntity);
            if (stamps.FirstOrDefault(s => string.Equals(s.EntityType, rootEntity, StringComparison.OrdinalIgnoreCase))
                is { } already)
            {
                if (already.RecordId != reference.Id)
                {
                    // Two columns of one root type naming DIFFERENT records (a document's sprk_matter and
                    // sprk_relatedmatter): the root is not known, and either choice is a guess. Fail closed.
                    return new CoreAncestorRowDerivation(
                        CoreAncestorRowKind.ConflictingRoot,
                        [],
                        new CoreAncestorRootConflict(rootEntity, already.RecordId, reference.Id));
                }

                continue;
            }

            stamps.Add(new CoreAncestorStamp(rootEntity, stampColumn, reference.Id));
        }

        if (stamps.Count == 0)
        {
            return new CoreAncestorRowDerivation(CoreAncestorRowKind.NoStamp, []);
        }

        // ebilling-r1 task 026 (FR-05, D-94): a line names exactly one core record. Two is not a choice the derivation makes.
        return stamps.Count > 1 && SingleRootIntermediates.Contains(targetEntityLogicalName)
            ? new CoreAncestorRowDerivation(CoreAncestorRowKind.MoreThanOneRoot, stamps)
            : new CoreAncestorRowDerivation(CoreAncestorRowKind.Derived, stamps);
    }
}

/// <summary>Which record on a child row its stamp is copied from (<see cref="CoreAncestorTaxonomy.ClassifyStampSource"/>).</summary>
public enum StampSourceKind
{
    /// <summary>The row is not filed under any intermediate: its root columns are its own.</summary>
    NotFiledUnderAnIntermediate,

    /// <summary>The pair names a root set on the row — the user chose it; every intermediate set is a carrier.</summary>
    DirectRootLink,

    /// <summary>The stamp is copied from <see cref="StampSourceDecision.Source"/>.</summary>
    Source,

    /// <summary>More than one intermediate is set and nothing on the row says which one it is filed under.</summary>
    AmbiguousSource,

    /// <summary>The pair names a record the row does not carry (or is not a GUID): the row disagrees with itself.</summary>
    InconsistentPair,
}

/// <summary>One source column set on a child row: the column, the intermediate type it names, and that record's id.</summary>
public sealed record StampSourceLink(string Column, string Intermediate, Guid Id);

/// <summary>The outcome of <see cref="CoreAncestorTaxonomy.ClassifyStampSource"/>.</summary>
/// <param name="Kind">The classification.</param>
/// <param name="Source">The intermediate the stamp is copied from — set only for <see cref="StampSourceKind.Source"/>.</param>
/// <param name="Carriers">Every other source column set on the row (for a direct link: all of them).</param>
public sealed record StampSourceDecision(StampSourceKind Kind, StampSourceLink? Source, IReadOnlyList<StampSourceLink> Carriers)
{
    /// <summary>The row is filed under no intermediate.</summary>
    public static readonly StampSourceDecision None = new(StampSourceKind.NotFiledUnderAnIntermediate, null, []);
}

/// <summary>What one intermediate row says about its root (<see cref="CoreAncestorTaxonomy.DeriveStampsFromRow"/>).</summary>
public enum CoreAncestorRowKind
{
    /// <summary>The row is a private message: it is never filed, so it has no core ancestor.</summary>
    PrivateMessage,

    /// <summary>The row names its root or roots.</summary>
    Derived,

    /// <summary>Every root column that exists is empty.</summary>
    NoStamp,

    /// <summary>Two columns of one root type name different records.</summary>
    ConflictingRoot,

    /// <summary>A <see cref="CoreAncestorTaxonomy.SingleRootIntermediates"/> row names more than one root.</summary>
    MoreThanOneRoot,
}

/// <summary>The two different records of one root type a row names.</summary>
public sealed record CoreAncestorRootConflict(string RootEntity, Guid FirstRecordId, Guid SecondRecordId);

/// <summary>The outcome of <see cref="CoreAncestorTaxonomy.DeriveStampsFromRow"/>.</summary>
/// <param name="Kind">The outcome.</param>
/// <param name="Stamps">The stamps in root-column order: set for <see cref="CoreAncestorRowKind.Derived"/> and, to report them, for
/// <see cref="CoreAncestorRowKind.MoreThanOneRoot"/> (where nothing may be stamped); otherwise empty.</param>
/// <param name="Conflict">Set only for <see cref="CoreAncestorRowKind.ConflictingRoot"/>.</param>
public sealed record CoreAncestorRowDerivation(
    CoreAncestorRowKind Kind,
    IReadOnlyList<CoreAncestorStamp> Stamps,
    CoreAncestorRootConflict? Conflict = null)
{
    /// <summary>The version of the row the stamps were read from. Null when the reader did not say; a load then refuses a row filed
    /// under it (<see cref="Invariants.InheritedPermission.RowVersion"/>).</summary>
    public string? RowVersion { get; init; }
}
