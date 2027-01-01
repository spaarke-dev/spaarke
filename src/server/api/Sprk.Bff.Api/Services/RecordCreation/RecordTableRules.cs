using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using SearchIndexColumns = Sprk.Bff.Api.Services.Ai.SearchIndexNameResolver;

namespace Sprk.Bff.Api.Services.RecordCreation;

/// <summary>
/// The per-table create rules (field-mapping-server-write-path-r1 task 012, spec FR-11): ONE declarative registry that
/// holds, for every table a server create path writes, whether it is a root or a child, the columns the server owns or
/// a mapping rule may not write, its autonumber column, its "for"-person column, its server defaults, whether it is
/// search-indexed (FR-10), whether field mapping applies (FR-02), any ownership exception, and any pre-write rule.
/// </summary>
/// <remarks>
/// <para><b>Declares, never enforces (ADR-002).</b> The registry is data plus lookups. The create paths read it; the
/// unified <c>RecordCreationService</c> (task 013) becomes the one place that enforces it. Until then the five lists it
/// replaces are VIEWS over it, with the same member names and types, so every consumer compiles and behaves unchanged:
/// <see cref="OwnedChildWrite.ServerOwnedColumns"/> and <see cref="OwnedChildWrite.ForPersonColumns"/>,
/// <c>ChildRecordEndpoints.RootServerOwnedColumns</c>, and the Office <c>RecordCreationService</c>'s
/// <c>MatterProtectedAttributes</c> / <c>ProjectProtectedAttributes</c>. Tasks 013, 014 and 018 switch the consumers to
/// the registry and delete the views. The one exception to "data plus lookups" is the FR-38 search-index drop toolkit (task 039):
/// the registry also owns the helpers that answer "does this table own its search index" and that remove and log a client
/// value for it, in one clearly marked block at the end of this file (a second <c>partial</c> declaration), because the
/// <see cref="RecordTableRule.SearchIndexed"/> flag and the one drop every path shares must not be able to drift apart.</para>
/// <para><b>Per-table differences are kept, not merged.</b> Each value is what the old list held for that table, scoped
/// as the old list was scoped. "Protected columns" (FR-11) are two different policies today and stay two properties:
/// <see cref="RecordTableRule.TableServerOwnedColumns"/> (a CALLER's payload naming one is refused) and
/// <see cref="RecordTableRule.MappingProtectedColumns"/> (a field-mapping RULE targeting one is skipped with a warning).
/// A value that is not in any old list carries its evidence in a comment and an <c>OWNER REVIEW</c> marker
/// (task 012 notes, "Values for owner review").</para>
/// <para><b>OWNER REVIEW (defaults).</b> Field mapping applies unless a table names a <see cref="RecordTableRule.MappingExclusion"/>:
/// a table with no mapping profile maps nothing (the Office create's "missing profile is a silent no-op"), so the default
/// widens nothing. Spec FR-16 names the wizard tables; <c>sprk_memo</c>, <c>sprk_budget</c>, <c>sprk_kpiassessment</c>,
/// <c>sprk_billingevent</c> and <c>sprk_communication</c> are not among them and take the default (<c>sprk_billingevent</c>:
/// generic create refused; update and delete as before — ebilling-r1 task 164a-1, <see cref="RecordTableRule.GenericCreateOnlyRefused"/>). The
/// <see cref="RecordTableRule.ServerDefaults"/> are read from today's server writers (cited per entry), not from an old
/// list; tasks 013 and 015 confirm them when they consume them.</para>
/// <para><b>ADR-010.</b> A static class: no DI registration, no interface.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing — five lists in three files
/// (<c>MatterProtectedAttributes</c>, <c>ProjectProtectedAttributes</c>, <c>ServerOwnedColumns</c>,
/// <c>RootServerOwnedColumns</c>, <c>ForPersonColumns</c>); no registry. Extension — the lists live in three cores that
/// will not survive W2 (the Office service is deleted in 018, <c>OwnedChildWrite</c>'s create half moves in 013), so the
/// single source goes in the unified service's folder and the lists become views over it. Cost of doing nothing — the
/// protected and server-owned columns keep drifting between create paths (they already differ per core), and task 013
/// has no single place to read per-table policy, search-index and mapping applicability.</para>
/// </remarks>
internal static partial class RecordTableRules
{
    /// <summary>
    /// Columns the server owns on EVERY app-only create, whatever the table: a caller's payload that sets one is refused,
    /// never honoured. (Was <c>OwnedChildWrite.ServerOwnedColumns</c>, which is now a view over this set.) The creator
    /// person (<see cref="RecordCreatorPerson.Column"/>) is refused alongside these by
    /// <see cref="RecordCreatorPerson.NamesColumn"/>, on the tables that carry it.
    /// <para>Data-onboarding task 015 step 3b: the members live in <see cref="RecordColumnSets.CommonServerOwnedColumns"/>,
    /// which the onboarding bulk checks read too. This is that set, not a copy.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> CommonServerOwnedColumns = RecordColumnSets.CommonServerOwnedColumns;

    /// <summary>
    /// The invoice family's core-record lookups on <paramref name="table"/>: a family row names exactly ONE core record, so
    /// a field-mapping rule may not fill one (ebilling-r1's review of task 013, 2026-10-21, item 3).
    /// </summary>
    /// <remarks>
    /// Task 017 (coordinator item 8): derived from the guard itself (<see cref="InvoiceFamilyCoreRecordGuard.CoreRecordLookups"/>),
    /// per table, on all six family tables — so a mapping that fills a SECOND core lookup is skipped with a warning, never
    /// the create refused as <c>invoice_family_multiple_core_records</c>, and the two lists cannot drift. Was a hand-written
    /// (matter, project, regarding work assignment) set on sprk_invoice and sprk_billingevent only.
    /// </remarks>
    private static IReadOnlySet<string> InvoiceFamilyCoreLookupsOf(string table) =>
        Columns(InvoiceFamilyCoreRecordGuard.CoreRecordLookups[table].Select(l => l.Column).ToArray());

    /// <summary>
    /// Task 017 (#1608, owner decision 2b, 2026-10-22): the columns a caller's payload may never name on a secure ROOT — its
    /// own SPE container, the secure business unit it is isolated in, its Access Permission, and (data-onboarding task 041) its Don't
    /// Monitor flag. Was the child-records
    /// route's own list for a work assignment (ontology task 046, D-113 / task 175); now the ONE set, refused at step 2 of
    /// every create path, on a matter, a project and a work assignment alike.
    /// <para>Data-onboarding task 015 step 3b: the members live in <see cref="RecordColumnSets.RootServerOwnedColumns"/>;
    /// <c>RecordColumnSetsTests</c> pins them equal to <see cref="SecurableEntityRegistry.SecurityBusinessUnitAttribute"/> and
    /// <see cref="InheritedAccessPermission.Column"/>.</para>
    /// </summary>
    private static readonly IReadOnlySet<string> RootServerOwnedColumns = RecordColumnSets.RootServerOwnedColumns;

    /// <summary>
    /// Data-onboarding task 041: the Don't Monitor flag (<see cref="RecordColumnSets.MonitoringFlagColumn"/>), alone. Each of its ten tables
    /// has it twice: in <see cref="RecordTableRule.TableServerOwnedColumns"/> (refused in every create's payload and never a mapping target;
    /// the three roots through <see cref="RootServerOwnedColumns"/>) and in <see cref="RecordTableRule.WriterOnlyColumns"/> (refused in every
    /// generic update, whoever it writes as). Declared before <see cref="All"/>.
    /// </summary>
    private static readonly IReadOnlySet<string> MonitoringFlagOnly = RecordColumnSets.MonitoringFlagOnly;

    /// <summary>
    /// ebilling-r1 FR-05 (ISS-010, #1973; #1911, merged): the invoice-family core-record rule — an invoice-family row names
    /// exactly one core record, and an invoice supersedes (a line belongs to) only an invoice of that record. Registered on
    /// every <see cref="InvoiceFamilyCoreRecordGuard.CoreRecordLookups"/> table (task 017; task 012 notes,
    /// "Invoice-family reconciliation recipe"). It asks the SAME check the deleted owned create asked
    /// and the re-file still asks (<see cref="OwnedChildWrite.CheckInvoiceFamilyAsync"/>, create shape: no stored row), as the caller
    /// (<see cref="PreWriteRow.Caller"/>), on the row as it will be written; the guard owns the rule, this only maps its answer
    /// (<see cref="InvoiceFamilyPreWrite"/>). Declared before <see cref="All"/>: static initialisers run in textual order.
    /// <para>Task 045d (owner ruling Q8 (a)): an admitted row gets the five resolver fields of the core record the guard decided
    /// (<see cref="InvoiceFamilyCoreRecordGuard.DeriveGenericResolverFieldsAsync"/>: the type, id and URL always, the name and
    /// number when the caller may read them), read with the row's readers (<see cref="PreWriteRow.Records"/>, as the caller;
    /// the catalog app-only) — step 5½ runs after step 5's AppendTo on every record the row names. A derive that fails refuses
    /// through the same mapping (fail closed): the row is never written without them.</para>
    /// </summary>
    internal static readonly PreWriteRule InvoiceFamilyRule = new(
        new NamedRule("InvoiceFamilyCoreRecord",
            "ebilling-r1 FR-05 (ISS-010, #1973): an invoice-family row names exactly one core record, and an invoice " +
            "supersedes only an invoice of that record; asked as the caller after AppendTo on every record the row binds. " +
            "Owner ruling Q8 (a): the row carries the five resolver fields of that record, derived by the server."),
        async (row, ct) =>
        {
            // Task 045e: and a regarding pair the caller sends must name that record (the catalog read app-only, row.RecordTypes),
            // asked before the derive below replaces it.
            var family = await OwnedChildWrite.DecideInvoiceFamilyAsync(row.Caller, row.Table, row.Item, stored: null, ct,
                    recordTypes: row.RecordTypes)
                .ConfigureAwait(false);
            if (family.Admitted is not { } admitted)
                return PreWriteResult.Of(InvoiceFamilyPreWrite(family.Refusal));

            var derived = await InvoiceFamilyCoreRecordGuard.DeriveGenericResolverFieldsAsync(
                admitted, row.Records ?? NoRecordReader, row.RecordTypes ?? NoRecordTypeReader, ct).ConfigureAwait(false);
            // A derive with no fields and no refusal is a step that refuses nothing it can name: undecided (the mapping's last arm).
            return derived is { IsRefused: false, ResolverFields: { } fields }
                ? PreWriteResult.Add(fields.ToGenericFields())
                : PreWriteResult.Of(InvoiceFamilyPreWrite(
                    new OwnedChildWrite.InvoiceFamilyStep(derived.IsRefused ? derived : null, null, false)));
        });

    /// <summary>A row with no app-only record reader: the derive's read faults, so the row is refused (fail closed).</summary>
    private static Task<Entity?> NoRecordReader(string table, Guid id, string[] columns, CancellationToken ct) =>
        throw new InvalidOperationException("no record reader is available");

    /// <summary>A row with no catalog reader: the derive's read faults, so the row is refused (fail closed).</summary>
    private static Task<Entity?> NoRecordTypeReader(string table, CancellationToken ct) =>
        throw new InvalidOperationException("no record-type reader is available");

    /// <summary>
    /// The invoice-family check's answer as a pre-write refusal, in the child-record route's contract
    /// (<c>ChildRecordEndpoints.InvoiceFamilyRefused</c>): a record the row names that the caller cannot see, or the guard's
    /// <see cref="InvoiceFamilyCoreRecordGuard.RecordNotFoundCode"/>, is the uniform not-found (<see cref="PreWriteRefusal.NotFound"/>,
    /// the ONLY way to it); a read the guard needed that failed or a table it does not know
    /// (<see cref="InvoiceFamilyCoreRecordGuard.ReadFailedCode"/>, <see cref="InvoiceFamilyCoreRecordGuard.UnknownEntityCode"/>)
    /// is <see cref="PreWriteRefusal.Undecided"/> (500, fail closed); the caller's own Dataverse failure is carried; every
    /// other code is what the row names wrong (400), with the guard's own code and reason. A step that refuses nothing it can
    /// name is undecided, never "proceed". <c>null</c> only when the guard admits the row. Pure.
    /// </summary>
    internal static PreWriteRefusal? InvoiceFamilyPreWrite(OwnedChildWrite.InvoiceFamilyStep? step) => step switch
    {
        null => null,
        { ParentUnavailable: true } => PreWriteRefusal.NotFound(),
        { ClientFailure: { } failure } => PreWriteRefusal.Failed(failure),
        { Refusal.RefusalCode: InvoiceFamilyCoreRecordGuard.RecordNotFoundCode } => PreWriteRefusal.NotFound(),
        { Refusal: { RefusalCode: InvoiceFamilyCoreRecordGuard.ReadFailedCode or InvoiceFamilyCoreRecordGuard.UnknownEntityCode } refused } =>
            PreWriteRefusal.Undecided(refused.RefusalCode!, ReasonOf(refused)),
        { Refusal: { RefusalCode: { } code } refused } => PreWriteRefusal.Refused(code, ReasonOf(refused)),
        _ => PreWriteRefusal.Undecided(InvoiceFamilyCoreRecordGuard.ReadFailedCode,
            "The invoice-family check gave no answer; nothing was written."),
    };

    /// <summary>The guard's reason, or its code-only message when it gave none (<see cref="PreWriteRefusal"/> needs one).</summary>
    private static string ReasonOf(InvoiceFamilyCoreRecord refused) =>
        string.IsNullOrWhiteSpace(refused.Reason) ? InvoiceFamilyCoreRecordGuard.CodeOnlyRefusalMessage(refused.RefusalCode!) : refused.Reason;

    /// <summary>
    /// The secure flag and the access columns of a secure root (matter, project): the BFF's own, written only through the
    /// secure endpoints and the Secure Record setup, never by a field-mapping rule (#2220). Compile-time constants only, so
    /// declaring them here cannot create a static-initialisation cycle. Declared before <see cref="All"/>.
    /// <c>internal</c> (#2251): the update side reads the same set (<c>InheritedAccessPermission.SecureRootColumns</c>,
    /// refused to the app-only generic writers on every root), so create and update cannot drift.
    /// <para>Data-onboarding task 015 slice 4b (uac-r2, 2026-12-20): derived from the one definition,
    /// <see cref="RecordColumnSets.SecureRootColumns"/> without the container (<c>RecordContainerResolver.ContainerColumn</c>), in
    /// ordinal order. <c>RecordColumnSetsTests</c> pins it equal to the secure flag, the Access Permission, the access record and the
    /// secure business unit (<see cref="SecurableEntityRegistry"/>, <see cref="InheritedAccessPermission.Column"/>,
    /// <c>AccessInheritance.Column</c>).</para>
    /// </summary>
    internal static readonly IReadOnlyList<string> SecureRootAccessColumns =
    [
        .. RecordColumnSets.SecureRootColumns
            .Where(column => !string.Equals(column, Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ContainerColumn, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// The core record pair of a Signal and a Decision Record (<see cref="RecordTableRule.FixedAfterCreateColumns"/>): the record
    /// type lookup and the record id, set at create (the ontology writers, or the unified create) and fixed after it.
    /// Compile-time constants only, so declaring them here cannot create a static-initialisation cycle. Declared before
    /// <see cref="All"/>.
    /// </summary>
    private static readonly IReadOnlySet<string> CoreRecordPairColumns = Columns(
        Sprk.Bff.Api.Services.Signals.SignalCoreRecordAccess.CoreRecordTypeColumn,
        Sprk.Bff.Api.Services.Signals.SignalCoreRecordAccess.CoreRecordIdColumn);

    /// <summary>Every registered table, in declaration order.</summary>
    internal static IReadOnlyList<RecordTableRule> All { get; } =
    [
        // ── Roots (the three secure roots: RecordCreatorPerson.StampedTables, SecureRootInheritance) ──────────────────

        new RecordTableRule
        {
            Table = "sprk_matter",
            Kind = RecordTableKind.Root,
            // Was Office RecordCreationService.MatterProtectedAttributes: the number (platform autonumber, task 076),
            // the load-bearing owner, the storage container (unified-access-control-r2 task 076 W1) and the creator
            // person (task 133).
            //
            // #2220: and the secure flag and access columns (SecureRootAccessColumns): the BFF's own on a matter, as on a
            // project and a work assignment.
            MappingProtectedColumns = Columns(
                [RecordColumnSets.MatterNumberColumn, "ownerid", "sprk_containerid", RecordCreatorPerson.Column, .. SecureRootAccessColumns]),
            // scripts/Set-RecordNumberingSchema.ps1: MAT-{SEQNUM:6}, alternate key sprk_MatterNumber.
            AutonumberColumn = RecordColumnSets.MatterNumberColumn,
            ForPerson = new ForPersonLookup("sprk_assignedtointernal", "contact"),
            ServerDefaults =
            [
                new ServerDefault("sprk_assignedtointernal", "Office quick-create",
                    "The contact the request names, else a mapped value, else the maker's linked contact (Office " +
                    "RecordCreationService, tasks 100 and 152)."),
                ChatCallerIsTheForPerson("sprk_assignedtointernal"),
            ],
            // SearchIndexed makes sprk_searchindexname / sprk_ai_search_index the server's (FR-38, task 039), and since task 041
            // (FR-40) nothing on the create and client paths writes them: the index follows the content type (step 8 is a no-op).
            // The indexing pipeline's stamps (RagEndpoints, the RAG indexing jobs) record where a file was indexed and are left
            // alone. The Office core's ApplyBusinessUnitDefaultsAsync that used to fill them is deleted (018c).
            // Task 017 (#1608, decision 2b): refused in a caller's payload on every path, as on a work assignment.
            TableServerOwnedColumns = RootServerOwnedColumns,
            WriterOnlyColumns = MonitoringFlagOnly,
            SearchIndexed = true,
            // Task 018a (F4-1): Office RecordCreationService.ApplyReferenceAsync — the matter type and practice area are
            // dropped with a warning when they cannot be used, never refused.
            OptionalReferenceLookups = Columns("sprk_mattertype", "sprk_practicearea"),
        },
        new RecordTableRule
        {
            Table = "sprk_project",
            Kind = RecordTableKind.Root,
            // Was Office RecordCreationService.ProjectProtectedAttributes: the same protections as a matter with the
            // project number, plus the secure flag (task 158 r1: the BFF's own). Per table on purpose: a merged set would
            // newly skip a rule targeting sprk_projectnumber on a MATTER create (task 031).
            //
            // #2220: and the access columns (SecureRootAccessColumns), so the Office path and the unified create protect the
            // same four as a matter and a work assignment.
            MappingProtectedColumns = Columns(
                [RecordColumnSets.ProjectNumberColumn, "ownerid", "sprk_containerid", RecordCreatorPerson.Column, .. SecureRootAccessColumns]),
            // scripts/Set-RecordNumberingSchema.ps1: PRJ-{SEQNUM:6}, alternate key sprk_ProjectNumber.
            AutonumberColumn = RecordColumnSets.ProjectNumberColumn,
            ForPerson = new ForPersonLookup("sprk_assignedtointernal", "contact"),
            ServerDefaults =
            [
                new ServerDefault("sprk_assignedtointernal", "Office quick-create",
                    "The contact the request names, else a mapped value, else the maker's linked contact (Office " +
                    "RecordCreationService, tasks 100 and 152)."),
                ChatCallerIsTheForPerson("sprk_assignedtointernal"),
            ],
            // Task 017 (#1608, decision 2b): refused in a caller's payload on every path, as on a work assignment.
            TableServerOwnedColumns = RootServerOwnedColumns,
            WriterOnlyColumns = MonitoringFlagOnly,
            SearchIndexed = true,
            // Task 018a (F4-1): Office RecordCreationService.ApplyReferenceAsync — the project type (live column name
            // sprk_projecttype_ref, the lookup carries the table's name).
            OptionalReferenceLookups = Columns("sprk_projecttype_ref"),
        },
        new RecordTableRule
        {
            Table = "sprk_workassignment",
            Kind = RecordTableKind.Root,
            // FR-38 (owner, 2026-10-31, before task 039): server-owned search index. #2399 was a Work Assignment create.
            SearchIndexed = true,
            // Was ChildRecordEndpoints.RootServerOwnedColumns (ontology task 046, D-113 / task 175): its own SPE
            // container, the secure business unit it is isolated in, and its Access Permission. None is field-secured.
            // Task 017 (#1608, decision 2b): refused at step 2 of RecordCreationService on every path, the same set as a
            // matter and a project (RootServerOwnedColumns).
            TableServerOwnedColumns = RootServerOwnedColumns,
            WriterOnlyColumns = MonitoringFlagOnly,
            ForPerson = new ForPersonLookup("sprk_assignedtointernal", "contact"),
            ServerDefaults =
            [
                ChatCallerIsTheForPerson("sprk_assignedtointernal"),
                // Task 037 (spec FR-36, owner 2026-10-27, #2354; UAC-r2 conditions 1-4): Assigned To takes the new row's own
                // Assigned To Internal. Both are CONTACT lookups (live metadata, spaarkedev1, 2026-10-27), so the reference
                // is copied as-is: no contact/user conversion, never a name or email match. The ONE declaration: the
                // RecordCreationService reads it through CopiedDefaultsFor (the owned create that also read it was deleted in 017).
                new ServerDefault(AssignedToDefaults.AssignedToAttribute,
                    "every user-initiated server create of a work assignment (the child-records route, the chat create, " +
                    "the record-creation service with a calling user)",
                    "The new row's own sprk_assignedtointernal (after mapping), copied as-is, when the request leaves " +
                    "sprk_assignedto unset (absent, no bind); a supplied value or an explicit null wins. Create only.")
                {
                    CopiedFrom = "sprk_assignedtointernal",
                },
            ],
        },

        // ── Children on the browser create route (ChildRecordEndpoints.CreateTables) ──────────────────────────────────

        new RecordTableRule
        {
            Table = "sprk_todo",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = MonitoringFlagOnly,
            WriterOnlyColumns = MonitoringFlagOnly,
            ForPerson = new ForPersonLookup(AssignedToDefaults.AssignedToAttribute, "contact"),
            ServerDefaults =
            [
                new ServerDefault(AssignedToDefaults.AssignedToAttribute, "server writers",
                    "The triggering person's contact, else the regarding parent's responsible internal contact " +
                    "(AssignedToDefaults; TodoGenerationService and TaskActionCore)."),
                ChatCallerIsTheForPerson(AssignedToDefaults.AssignedToAttribute),
            ],
        },
        new RecordTableRule
        {
            Table = "sprk_event",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = MonitoringFlagOnly,
            // FR-38 (owner, 2026-10-31, before task 039): server-owned search index.
            SearchIndexed = true,
            // #2515 (owner, 2026-11-02): EVT-{SEQNUM:6}, set on the attribute in SpaarkeMaster Entities/sprk_Event/Entity.xml, as the
            // budget's (task 167, D-193). The platform fills it; no code sets it, and a field-mapping rule may not either.
            // spaarke-rules-engine-r1 task 305 (FR-14): nor the origin, nor the engine's stamps (below).
            MappingProtectedColumns = Columns([
                RecordColumnSets.EventNumberColumn,
                Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.Source,
                .. Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.WriterOnly]),
            AutonumberColumn = RecordColumnSets.EventNumberColumn,
            // spaarke-rules-engine-r1 task 305 (FR-14; uac-r2 U1-U2 mechanism, the sprk_invoice precedent): the rule key, version, release,
            // content hash, run, block, claim, intake and outcome stamps are written only by the engine route (EngineEventWriter), so every
            // generic writer is refused a payload naming one, whoever it writes as. A person may still edit every other column of an
            // engine-created Task; its stamps stay as the engine wrote them.
            // Data-onboarding task 015 step 4a: the shared set (RecordColumnSets.EventWriterOnlyColumns), pinned equal to
            // EngineEventColumns.WriterOnly, so the bulk path's row-1 check reads the same columns. Task 041: and the Don't Monitor flag,
            // which is not the engine's: the engine route's exemption (RecordCreationService.WriterOnlyColumnsAsked) does not cover it.
            WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]),
            // Task 305: the origin (sprk_source; Engine = 5 is the engine route's) is set at create and fixed after it on every BFF update
            // path, so no update makes a person's Task an engine one or the reverse.
            FixedAfterCreateColumns = Columns(Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.Source),
            ForPerson = new ForPersonLookup(AssignedToDefaults.AssignedToAttribute, "contact"),
            ServerDefaults =
            [
                new ServerDefault(AssignedToDefaults.AssignedToAttribute, "server writers",
                    "The triggering person's contact, else the regarding parent's responsible internal contact " +
                    "(AssignedToDefaults)."),
                ChatCallerIsTheForPerson(AssignedToDefaults.AssignedToAttribute),
            ],
        },
        new RecordTableRule { Table = "sprk_memo", Kind = RecordTableKind.Child },
        // ebilling-r1 #1911 (merged): the invoice-family pre-write rule (InvoiceFamilyRule) is registered on this table,
        // sprk_billingevent and the other four invoice-family tables (task 017; task 012 notes, "Invoice-family
        // reconciliation recipe").
        new RecordTableRule
        {
            Table = "sprk_invoice",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = MonitoringFlagOnly,
            // FR-38 (owner, 2026-10-31, before task 039): server-owned search index (ebilling-r1 reviews this flag).
            SearchIndexed = true,
            // Task 014 (ebilling-r1's review of 013, item 3): a fill-only mapping that filled a second core lookup would fail
            // a valid create with multiple_core_records. The core record is the caller's to name.
            // ebilling-r1 082c-2 (uac-r2 2026-11-04): plus the review detail, which only its typed BFF writers derive (InvoiceReviewDetail), so a
            // field-mapping rule may not set it.
            // ebilling-r1 task 166 fix round (EB-D-200): plus the billed total and the five derived totals, field-secured and written only by the
            // typed finance writers (the BFF application user is a Writers member, so field security alone does not stop a generic mapping).
            // ebilling-r1 task 165d (EB-D-207): plus the AP export claim, which only AP export sets and clears (WriterOnlyColumns below).
            MappingProtectedColumns = Columns([
                .. InvoiceFamilyCoreLookupsOf("sprk_invoice"),
                Sprk.Bff.Api.Services.Finance.Submission.InvoiceReviewDetail.Column,
                Sprk.Bff.Api.Services.Finance.InvoiceReviewService.InvTotalAmount,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceFeesTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceExpensesTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceLineAdjustmentsTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceInvoiceAdjustmentsTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceApprovedTotal,
                Sprk.Bff.Api.Services.Finance.ApExportService.BatchLookup]),
            // ebilling-r1 task 165d (EB-D-207, uac-r2 U1-U2, approved 2026-11-07): the AP export claim (the invoice's batch lookup) is set and cleared
            // only by ApExportService, which selects an invoice for a batch only while the lookup is empty. No generic writer sets or clears it.
            // Data-onboarding task 041: and the Don't Monitor flag.
            WriterOnlyColumns = Columns(Sprk.Bff.Api.Services.Finance.ApExportService.BatchLookup, RecordColumnSets.MonitoringFlagColumn),
            PreWriteRules = [InvoiceFamilyRule],
        },
        new RecordTableRule { Table = "sprk_reportcard", Kind = RecordTableKind.Child },
        new RecordTableRule { Table = "sprk_analysis", Kind = RecordTableKind.Child },
        new RecordTableRule
        {
            Table = "sprk_document",
            Kind = RecordTableKind.Child,
            // OWNER REVIEW: in no old list. Spec FR-10's acceptance names Document with Matter and Project. No create path fills a
            // record's search index (task 041, FR-40: the Office Matter/Project create no longer does either); a document's
            // sprk_searchindexname is the indexing pipeline's app-only stamp of where its file landed.
            SearchIndexed = true,
            // Task 014 (unified-access-control-r2 D7 / #2169, 2026-10-21): the document's access record — the inherited
            // floor and the document's own narrowing — is written by the BFF only, never by a field-mapping rule (the push
            // skips it too, task 040). sprk_accesspermission is NOT here: it stays fill-only at create.
            MappingProtectedColumns = Columns(Sprk.Bff.Api.Services.Access.AccessInheritance.Column),
            // Task 017 (owner decision 2b): and refused in a caller's payload — the access record is never a caller's to
            // name, for any principal (a system principal is refused it at step 2 too, with every other column an app-only
            // write is refused: InheritedAccessPermission.RefuseAppOnlyWrite). sprk_accesspermission stays the caller's.
            TableServerOwnedColumns = Columns(RecordColumnSets.DocumentAccessRecordColumn),
        },
        new RecordTableRule
        {
            Table = "sprk_budget",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = MonitoringFlagOnly,
            WriterOnlyColumns = MonitoringFlagOnly,
            // Task 167 (D-193): BUD-{SEQNUM:6}, set on the attribute in SpaarkeMaster Entities/sprk_Budget/Entity.xml. The platform fills
            // it; no code sets it, and a field-mapping rule may not either.
            MappingProtectedColumns = Columns("sprk_budgetnumber"),
            AutonumberColumn = "sprk_budgetnumber",
        },
        new RecordTableRule { Table = "sprk_kpiassessment", Kind = RecordTableKind.Child },
        new RecordTableRule
        {
            Table = "sprk_billingevent",
            Kind = RecordTableKind.Child,
            // Task 014 (ebilling-r1's review of 013, item 3): as sprk_invoice.
            MappingProtectedColumns = InvoiceFamilyCoreLookupsOf("sprk_billingevent"),
            PreWriteRules = [InvoiceFamilyRule],
            // ebilling-r1 task 164a-1 (uac-r2 Q6, approved 2026-11-06): one server-side owner of a NEW invoice line (extraction, a
            // line decision, Add line), so a generic create is refused (record_creation.table_unsupported). Create only: D-96's
            // detach / move / re-attach updates a line through the generic update paths, so update and delete are as before
            // (CreatedOnlyByItsWriter, which also drives those refusals, stays false).
            GenericCreateOnlyRefused = true,
        },
        // ebilling-r1 DEF-061 (owner-approved schema change, 2026-11-09): the Procedure Version's publish stamp. Only ProcedureService.PublishVersionAsync
        // writes it, and the resolver reads "this version opened a window" from it, so no generic writer that asks InheritedAccessPermission.RefuseAppOnlyWrite
        // (a field-mapping rule, an AI output mapping, the Update Record node, the record-creation mapping) sets, moves or clears it: a user-set stamp
        // would make a never-published Draft hold work as a gap, and a cleared one would hide a published version's window. ISS-082 (uac-r2 review of
        // PR #4460) adds the version's Procedure lookup: the column is set by its own writer (ProcedureService.CreateVersionAsync), once, at create.
        // #4482 adds who published, re-dated and retired the version, and when: each is set by its own writer, in the write that makes the change.
        // Registered for those columns only, and every other column of the table is exactly as it was. A Procedure Version is created by ProcedureService alone, so the generic
        // create is refused (GenericCreateOnlyRefused): RecordCreationService answers record_creation.table_unsupported, the same as for an unregistered
        // table, and the chat create tool answers in its own words (DataverseCreateRecordHandler.CreatedOnlyByItsWriterCreateBlockedMessage). Repair
        // skips the table (RecordCreationService.AppendOnlyTables) because it has no generic owner to repair.
        new RecordTableRule
        {
            Table = "sprk_procedureversion",
            Kind = RecordTableKind.Child,
            MappingProtectedColumns = Columns(
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionPublishedOnColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionPublishedByColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionDatesChangedByColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionDatesChangedOnColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredByColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredOnColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionProcedureColumn),
            WriterOnlyColumns = Columns(
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionPublishedOnColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionPublishedByColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionDatesChangedByColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionDatesChangedOnColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredByColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredOnColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.VersionProcedureColumn),
            GenericCreateOnlyRefused = true,
        },
        // ebilling-r1 #4482: who retired a Procedure (ProcedureService.RetireAsync) and who published a rate card (RateCardImportService.PublishAsync),
        // and when. Each is set by its own writer. Registered for those two columns of each table only (the DEF-061 mechanism above); both tables'
        // rows are created by their typed writers alone, so the generic create stays refused (as when they were not registered) and Repair does not
        // touch them (RecordCreationService.NotCreatedHereTables).
        new RecordTableRule
        {
            Table = "sprk_procedure",
            Kind = RecordTableKind.Child,
            MappingProtectedColumns = Columns(Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredByColumn, Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredOnColumn),
            WriterOnlyColumns = Columns(Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredByColumn, Sprk.Bff.Api.Services.Finance.Procedures.ProcedureEntity.RetiredOnColumn),
            GenericCreateOnlyRefused = true,
        },
        new RecordTableRule
        {
            Table = "sprk_ratecard",
            Kind = RecordTableKind.Child,
            MappingProtectedColumns = Columns(
                Sprk.Bff.Api.Services.Finance.RateCardImportService.CardPublishedByColumn,
                Sprk.Bff.Api.Services.Finance.RateCardImportService.CardPublishedOnColumn),
            WriterOnlyColumns = Columns(
                Sprk.Bff.Api.Services.Finance.RateCardImportService.CardPublishedByColumn,
                Sprk.Bff.Api.Services.Finance.RateCardImportService.CardPublishedOnColumn),
            GenericCreateOnlyRefused = true,
        },
        // spaarke-ai-platform-consolidation-r1 task 062, uac-r2 review (2026-12-10): the columns the run row's read decision reads
        // (PlaybookRunRecordStore.DecideReadAsync, FR-15). The two person columns, the starter (sprk_triggeredby) and the person the run acts
        // on behalf of (sprk_onbehalfofuser), each let that person read the run's full output. At uac-r2's direction (2026-12-10) also the
        // inputs of the unattended branch: the trigger source (a flip from Person to System would move a person's run into it) and the input
        // context and regarding pair (re-pointing them picks whose document or record access reaches the run's status). Only
        // PlaybookRunRecordStore writes them, and it reaches Dataverse through IGenericEntityService, which asks no refusal. So every generic
        // writer that asks InheritedAccessPermission.RefuseAppOnlyWrite (the Update Record node, a playbook's output mapping, the field-mapping
        // push) is refused a payload naming any of them, for every identity. Registered for those six columns only (the 165d / DEF-061
        // mechanism); every other column of the table is as it was. Run rows are created only by the store, so the generic create is refused
        // (GenericCreateOnlyRefused: before the entry it was record_creation.table_unsupported, an unregistered table), and Repair and the
        // repair pass do not touch it (RecordCreationService.NotCreatedHereTables).
        new RecordTableRule
        {
            Table = "sprk_playbookrun",
            Kind = RecordTableKind.Child,
            WriterOnlyColumns = Columns(
                Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.TriggeredByColumn,
                Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.OnBehalfOfColumn,
                Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.TriggerSourceColumn,
                Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.InputContextColumn,
                Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.RegardingEntityTypeColumn,
                Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.RegardingRecordIdColumn),
            GenericCreateOnlyRefused = true,
        },

        // ── The rest of the invoice family (task 017): InvoiceFamilyCoreRecordGuard.CoreRecordLookups keys ──────────
        // Registered so the invoice-family rule guards every family table a server create path can write (the chat create
        // accepts any table but sprk_document; task 012 notes, recipe step 2). Their core lookups (the regarding trio) are
        // mapping-protected, as on an invoice (coordinator item 8).

        new RecordTableRule
        {
            Table = "sprk_invoicesubmission",
            Kind = RecordTableKind.Child,
            // 095d-1c F4-1: and the stored findings, whose assignFirm member decides the immutable Decision Record (typed writers only).
            // 095d (uac-r2): and sprk_previoussequence, which only TrackingNumberAllocator's renumber writes (it is an AccessColumn in ParentLineage).
            MappingProtectedColumns = Columns(
                [.. InvoiceFamilyCoreLookupsOf("sprk_invoicesubmission"),
                    Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionFindingsJson,
                    Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.PreviousSequenceColumn]),
            PreWriteRules = [InvoiceFamilyRule],
        },
        new RecordTableRule
        {
            Table = "sprk_invoiceapproval",
            Kind = RecordTableKind.Child,
            MappingProtectedColumns = InvoiceFamilyCoreLookupsOf("sprk_invoiceapproval"),
            PreWriteRules = [InvoiceFamilyRule],
        },
        new RecordTableRule
        {
            Table = "sprk_externalidentifier",
            Kind = RecordTableKind.Child,
            MappingProtectedColumns = InvoiceFamilyCoreLookupsOf("sprk_externalidentifier"),
            PreWriteRules = [InvoiceFamilyRule],
        },
        new RecordTableRule
        {
            Table = "sprk_invoicecorrection",
            Kind = RecordTableKind.Child,
            MappingProtectedColumns = InvoiceFamilyCoreLookupsOf("sprk_invoicecorrection"),
            PreWriteRules = [InvoiceFamilyRule],
            // ebilling-r1 ISS-028 (EB-D-248): a correction row, and the reviewer's note it carries, is created and changed only by the
            // e-billing services that own it (InvoiceCorrectionService, InvoiceLineDecisionService), the same as a Signal and a Decision
            // Record: the generic create, update and delete paths refuse the table (CreatedOnlyByItsWriter). Both writers send their rows
            // through IGenericEntityService.ExecuteTransactionAsync, which asks none of those refusals.
            CreatedOnlyByItsWriter = true,
        },

        // ── Other server create tables named by the old lists ────────────────────────────────────────────────────────

        new RecordTableRule
        {
            Table = "sprk_communication",
            Kind = RecordTableKind.Child,
            // #4311: a communication records its own narrowing (InheritedAccessPermission.RecordTables), so its access record is the
            // BFF's alone, as a document's is: never written by a field-mapping rule, and refused in a caller's payload. The BFF
            // binds it into the app-only create itself (RecordCreationService.BindInCreateAccessPermission). The column is
            // field-secured to the BFF's writer profile (scripts/Set-AccessInheritanceSchema.ps1).
            MappingProtectedColumns = Columns(Sprk.Bff.Api.Services.Access.AccessInheritance.Column),
            // Data-onboarding task 015 step 4a: the shared name (RecordColumnSets.CommunicationAccessRecordColumn), pinned equal to
            // AccessInheritance.Column, so the bulk path's row-1 check reads the same column.
            TableServerOwnedColumns = Columns(RecordColumnSets.CommunicationAccessRecordColumn, RecordColumnSets.MonitoringFlagColumn),
            // And refused in every UPDATE payload, the writers that write AS the person included (the child-records update and
            // re-file cores, the chat update tool, the persister): the column is field-secured, so without this a caller's
            // PATCH naming it failed in Dataverse instead of with the BFF's refusal. sprk_accesspermission is NOT here: a
            // person sets it by hand, and that is the narrowing the record keeps (as on a document).
            // Data-onboarding task 041: and the Don't Monitor flag.
            WriterOnlyColumns = Columns(RecordColumnSets.CommunicationAccessRecordColumn, RecordColumnSets.MonitoringFlagColumn),
            ForPerson = new ForPersonLookup("sprk_sentby", "systemuser"),
            ServerDefaults = [ChatCallerIsTheForPerson("sprk_sentby")],
            OwnershipException = new NamedRule(
                "UnfiledCommunicationKeepsCreator",
                "Escalation E1: a communication filed under nothing keeps its creator (UnfiledOwnership.KeepCreator; " +
                "OwnedChildWrite.PathFor / KeepsItsCreatorWhenUnfiled). The per-user master thread rests on it. This service never " +
                "creates a communication filed under nothing, so it never creates a Direct message. The Direct owner rule is a " +
                "writer rule, not a registry rule: a send creates a Message filed under no record owned by the Direct message owner " +
                "team (UnfiledOwnership.DirectMessageTeam), and DirectMessageOwnerStep assigns a Direct message filed under no record " +
                "to that team after an ingestor has created it (and on an unfile), the same way the " +
                "gate Decision Record follows its communication through GateDecisionRecordSharing."),
        },

        // Task 017 (item 9): the budget inquiry's service request (BudgetInquiryExecutor, spec FR-36 of the ontology's task
        // 070), filed under sprk_regardingmatter with the typed ADR-024 pair and the outside firm (sprk_regardingorganization).
        // Data-onboarding task 041: the Don't Monitor flag is refused in a create's payload and in every generic update.
        // It declares nothing else beyond the defaults, which is what the owned create (OwnedChildWrite.CreateAsync, deleted in 017)
        // applied to it: the common server-owned columns and the creator person refused in the caller's row, the resolver's owner
        // (its regarding matter's business-unit team), no create under a secure owner (it is no reparentable child), and the
        // regarding matter it carries as its own I-1 stamp. Registered so the service accepts it when 017c re-points the
        // inquiry (an unregistered table is record_creation.table_unsupported).
        new RecordTableRule
        {
            Table = "sprk_servicerequest",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = MonitoringFlagOnly,
            WriterOnlyColumns = MonitoringFlagOnly,
        },

        // ── The chat create's offered platform tables (task 017, owner decision 2026-10-30, option b) ───────────────────
        // dataverse.create_record offers a task, a person (contact) and a company (account), and creates each today through
        // the owned create (OwnedChildWrite.PathFor → Owned: each is user-owned, none is per-user or a communication), so
        // the service must accept them once the chat moves onto it. Each declares only what that create applies today:
        // a CHILD (no root behaviour; RecordCreatorPerson stamps roots only); the common server-owned columns refused in
        // the caller's row and nothing table-specific; no "for" person and no server default; not search-indexed; no
        // ownership exception, so the owner is the resolver's team — a task's regarding (regardingobjectid, a lookup the
        // resolver's one builder reads like any other) decides it, an unfiled row gets the caller's business-unit team;
        // and refused under a secure owner (none is a reparentable child; the service's step 7 has the same rule). The
        // chat create applies no field mapping, so mapping is excluded by a named rule rather than left to apply.

        new RecordTableRule { Table = "task", Kind = RecordTableKind.Child, MappingExclusion = ChatPlatformTableIsNotMapped },
        new RecordTableRule { Table = "contact", Kind = RecordTableKind.Child, MappingExclusion = ChatPlatformTableIsNotMapped },
        new RecordTableRule { Table = "account", Kind = RecordTableKind.Child, MappingExclusion = ChatPlatformTableIsNotMapped },

        // ── The organization (spaarke-data-onboarding-r1 task 015, contract Q-F5; field-mapping-r1 agreed 2026-12-07) ─────
        // Registered so the onboarding import's invariant registry admits it (an unregistered table is refused there and here,
        // record_creation.table_unsupported). It declares only what applies today: a CHILD with the common server-owned columns
        // refused in the caller's row, no "for" person, no server default, not search-indexed, no ownership exception (the
        // I-6 standard owner: an unfiled row gets the acting business unit's team), and no field mapping. Its standing-grant
        // access column stays server-only through InheritedAccessPermission.AccessColumns (contract row 2).
        new RecordTableRule { Table = "sprk_organization", Kind = RecordTableKind.Child, MappingExclusion = OrganizationIsNotMapped },

        // ── Ontology writers' tables: never mapped (spaarke-ontology-platform-r1 §0.3) ──────────────────────────────
        // Field-mapping-server-write-path-r1 task 042c fix round 4 (owner decision 2026-11-04, ontology D-204): created only by
        // their writers (SignalWriter, DecisionRecordWriter, the decision action executors), never by this service. A create of
        // any of the three is refused at the start of the pipeline (CreatedOnlyByItsWriter), for the caller and the system
        // principal alike; the chat create tool refuses them before it is asked (DataverseCreateRecordHandler).

        new RecordTableRule
        {
            Table = "sprk_signal",
            Kind = RecordTableKind.Child,
            MappingExclusion = OntologyContentIsNotMapped,
            CreatedOnlyByItsWriter = true,
            // The core record pair is fixed after create on BFF update paths (update only: the create still takes it).
            FixedAfterCreateColumns = CoreRecordPairColumns,
        },
        new RecordTableRule
        {
            Table = "sprk_decisionrecord",
            Kind = RecordTableKind.Child,
            MappingExclusion = OntologyContentIsNotMapped,
            CreatedOnlyByItsWriter = true,
            // The core record pair is fixed after create on BFF update paths (update only: the create still takes it).
            FixedAfterCreateColumns = CoreRecordPairColumns,
        },
        new RecordTableRule
        {
            Table = "sprk_budgetrevision",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = MonitoringFlagOnly,
            WriterOnlyColumns = MonitoringFlagOnly,
            MappingExclusion = OntologyContentIsNotMapped,
            CreatedOnlyByItsWriter = true,
        },

        // ── Onboarding (spaarke-data-onboarding-r1 task 036b, uac-r2 gate review) ───────────────────────────────────────
        // An import batch's status, approval and counts are written only by its writers: ImportBatchStore (the one writer of the
        // status, Spaarke.Dataverse) and the onboarding job that drives it. The generic create, update and delete paths refuse the
        // table (CreatedOnlyByItsWriter), so a playbook Update Record or output mapping cannot move a batch past the store's gates.
        // The columns that decide whether a batch may load are field-secured as well (ImportBatchSecuredColumns; the profiles are set by
        // scripts/dataverse/Setup-OnboardingBatchSecurity.ps1). Field security says which identity writes a column. The BFF's own app
        // identity is both the store's writer and the identity a System-run playbook writes as, so only this in-code rule tells the two
        // apart: it covers every column of the table and stays the one refusal for the generic paths.

        new RecordTableRule
        {
            Table = "sprk_importbatch",
            Kind = RecordTableKind.Child,
            CreatedOnlyByItsWriter = true,
        },

        // ── The job and run record: written only by its typed writers (uac-r2 access review of spaarke-rules-engine-r1 task 401) ──────────
        // A sprk_processingjob row is an Office job (types 0-6), an intake run (7), an onboarding stage run (8), a rules run (9) or an IP
        // change request (10). Each has a typed writer that sends its rows through IGenericEntityService / IProcessingJobService (OfficeJobStatusService, the Office workers,
        // IntakeRunStore, RunRecorder, OnboardingStageRunCreator, IpProcessingJobStore), none of which asks a generic refusal. The generic update paths take the
        // table and id from caller, model or playbook configuration, and a system-started playbook run (PlaybookSchedulerJob, AppOnlyAnalysisService,
        // InsightsOrchestrator) reaches them app-only; an app-only write there resets modifiedby to the BFF user, which would defeat the rules run
        // row's identity check (RunRecorder.IntegrityOf: created and last modified by the BFF app user), which the IP rows use too. So every generic create, update and delete
        // of the table is refused (CreatedOnlyByItsWriter), for every identity. Nothing else about the table is declared: it is not mapped, owned or
        // repaired here (the repair pass skips a writer-only table).
        new RecordTableRule
        {
            Table = "sprk_processingjob",
            Kind = RecordTableKind.Child,
            CreatedOnlyByItsWriter = true,
        },

        // ── spaarke-ip-module-r1 task 021: the IP tables (RecordTableRules.Ip.cs; built by a method, see its remarks) ──────
        .. IpTableRules(),
        // ── The rules engine's simulation and recalculation runs: written only by its typed writers (spaarke-rules-engine-r1 task 413a-2, D4) ──
        // A sprk_rulesimulation row is an impact report (task 414) or a recalculation change set (Services/Rules/Recalculation/ChangeSetStore):
        // its counts, status and report-file lookup are what an approver approves and what rollback reads, and no person ever writes the table
        // (docs/data-model/sprk_rulesimulation.md: Create, Write and Delete for the BFF application user only). The generic paths run app-only
        // as that same user, so a playbook's Update Record node, an output mapping or the field-mapping push could otherwise re-point the report
        // or change the counts of a change set, and a generic delete would remove a rollback record. So, as for sprk_processingjob (the uac-r2
        // follow-up of task 401), every generic create, update and delete is refused for every identity (CreatedOnlyByItsWriter). That covers,
        // and is stricter than, the uac-r2 review 10.2 condition (generic create refused, every column but sprk_name writer-only): sprk_name is
        // refused too, because a writer-only table needs no generic writer at all. Nothing else is declared: the table is not mapped, owned or
        // repaired here (the repair pass skips a writer-only table), it is not a child of any record (no census, lineage or secure-role entry,
        // uac-r2 review 10.2), and its owner is resolved by its writer with no parents.
        new RecordTableRule
        {
            Table = "sprk_rulesimulation",
            Kind = RecordTableKind.Child,
            CreatedOnlyByItsWriter = true,
        },

        // ── The rules engine's reminder rows: written only by its typed writer (spaarke-rules-engine-r1 task 412) ──
        // A sprk_docketreminder row silences, moves or records a Task's reminder (docs/data-model/sprk_docketreminder.md). The generic writers run
        // app-only as the user the sweep trusts, so a playbook or a field-mapping push could otherwise suppress a deadline's reminder. Every generic
        // create, update and delete is refused for every identity, as for sprk_rulesimulation; Services/Rules/Sweeps/Reminder/ReminderStore writes it.
        new RecordTableRule
        {
            Table = "sprk_docketreminder",
            Kind = RecordTableKind.Child,
            CreatedOnlyByItsWriter = true,
        },

        // ── The rows of the daily renewal check: written only by its typed writer (spaarke-rules-engine-r1 task 405l) ──
        // A sprk_renewalcheck row holds what the check remembers of a right and slot, its findings and the state of its pass
        // (docs/data-model/sprk_renewalcheck.md). Every generic create, update and delete is refused for every identity, as for
        // sprk_docketreminder; Services/Rules/Sweeps/RenewalCheck/RenewalCheckStore writes it. The table is organization-owned: it has no owner.
        new RecordTableRule
        {
            Table = "sprk_renewalcheck",
            Kind = RecordTableKind.Child,
            CreatedOnlyByItsWriter = true,
        },

        // ── Policies and policy versions: the columns that decide which rule is in force (uac-r2 pass 1 on spaarke-rules-engine-r1 task 418, item 2) ──
        // uac-r2 ruling on the fix round: every column that changes what is in force, not only the body. The policy: its current-version pointer,
        // code, domain, enabled switch, rule set and record (sprk_matter: a record rule's record), and its state and status. The version: its body,
        // in-force dates, number, rule type, policy, publish state (only Published versions load), proposal status, Procedure Version and base
        // version, and its state and status (deactivating a version must not go through a generic path). There is no Mandatory column: Mandatory
        // is a member's class inside sprk_rulebody. A generic delete of either table is refused too (GenericDeleteOnlyRefused).
        // A sprk_policy row's current-version pointer, code and domain decide which rule body is in force and for whom (the docketing
        // settings DK-SETTINGS, a billing rule, an ontology policy); a sprk_policyversion row's body, dates, number, type and policy ARE the
        // rule. The generic writers run app-only, so a playbook's Update Record node, an output mapping or the field-mapping push could
        // otherwise put settings or a rule in force that no administrator applied. Every generic writer that asks
        // InheritedAccessPermission.RefuseAppOnlyWrite (and the chat update tool, the child routes and the persister, which ask
        // RefuseWriterOnlyColumns) is refused a payload naming any of these columns, for every identity. Columns, not the whole table
        // (CreatedOnlyByItsWriter): the Billing and Ontology Administrator roles write both tables natively, as the person, through
        // RuleSetService, ProcedureAssignmentService and the ontology admin services, and a writer-only table admits no person-role write
        // (FeatureRolePrivilegeGuardTests, "native write hardening"). The typed writers ask no refusal (IGenericEntityService or their own
        // run-as-user client), so they are unaffected. Both tables are created only by those writers, so the generic create stays refused
        // (GenericCreateOnlyRefused; before the entries it was record_creation.table_unsupported, an unregistered table), and Repair and the
        // repair pass do not touch them (RecordCreationService.NotCreatedHereTables). Grep proof: task-418-admin-settings.md, "uac-r2 pass 1 fixes".
        new RecordTableRule
        {
            Table = "sprk_policy",
            Kind = RecordTableKind.Child,
            WriterOnlyColumns = Columns(
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.CurrentVersionColumn,
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.PolicyCodeColumn,
                Sprk.Bff.Api.Services.Signals.RuleDomains.PolicyDomainColumn,
                "sprk_enabled",
                "sprk_ruleset",
                "sprk_matter",
                "statecode",
                "statuscode"),
            GenericCreateOnlyRefused = true,
            GenericDeleteOnlyRefused = true,
        },
        new RecordTableRule
        {
            Table = "sprk_policyversion",
            Kind = RecordTableKind.Child,
            WriterOnlyColumns = Columns(
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.RuleBodyColumn,
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.InForceFromColumn,
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.InForceToColumn,
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.VersionNumberColumn,
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.RuleTypeColumn,
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.VersionPolicyColumn,
                Sprk.Bff.Api.Services.Finance.RuleSetService.PublishStateColumn,
                Sprk.Bff.Api.Services.Finance.RuleSetService.ProcedureVersionColumn,
                Sprk.Bff.Api.Services.Finance.Procedures.ProcedureAssignmentService.BasedOnVersionColumn,
                "sprk_proposalstatus",
                // uac-r2 pass 2 F4-1: who authored a version (the settings-versions route and the ontology history show it).
                Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.AuthoredByColumn,
                "statecode",
                "statuscode"),
            GenericCreateOnlyRefused = true,
            GenericDeleteOnlyRefused = true,
        },

        // ── The notification outbox: written only by OutboxService (see #4168) ──────────────────────────────────────────
        // A sprk_notificationoutbox row is a pending notice the delivery drain pushes to its owner. Its one writer is OutboxService, which
        // creates (WriteAsync) and dismisses (DismissAsync) through IGenericEntityService, the BFF's app-only connection, and asks no generic
        // refusal. Before this entry the table was unregistered and per-user (OwnedChildWrite.PerUserTables), so the chat create tool posted a
        // caller's row as the caller: any user could forge a notice to anyone. So every generic create, update and delete of the table is
        // refused (CreatedOnlyByItsWriter), for every identity. Nothing else about the table is declared: it is not mapped, owned or repaired
        // here (the repair pass skips a writer-only table).
        new RecordTableRule
        {
            Table = "sprk_notificationoutbox",
            Kind = RecordTableKind.Child,
            CreatedOnlyByItsWriter = true,
        },
    ];

    private static readonly IReadOnlyDictionary<string, RecordTableRule> ByTable =
        All.ToDictionary(r => r.Table, StringComparer.OrdinalIgnoreCase);

    /// <summary>The rule of <paramref name="table"/>, or <c>null</c> when the registry has no entry for it.</summary>
    internal static RecordTableRule? Find(string? table) =>
        table is not null && ByTable.TryGetValue(table.Trim(), out var rule) ? rule : null;

    /// <summary>The rule of <paramref name="table"/>; throws when the registry has no entry (a view over a known table).</summary>
    internal static RecordTableRule Get(string table) =>
        Find(table) ?? throw new KeyNotFoundException($"The record table rules registry has no entry for '{table}'.");

    /// <summary>
    /// The reason code when a BFF update path's payload names a column of <see cref="RecordTableRule.FixedAfterCreateColumns"/>
    /// (<see cref="RefuseFixedAfterCreateColumns"/>). Nothing is written.
    /// </summary>
    internal const string FixedAfterCreateReasonCode = "record_update.fixed_after_create";

    /// <summary>
    /// The ONE update-side check of <see cref="RecordTableRule.FixedAfterCreateColumns"/>: the refusal when an UPDATE of
    /// <paramref name="table"/> names one of its fixed-after-create columns, or <c>null</c> when the update may proceed. Every
    /// BFF update path that takes a caller-, model- or configuration-supplied payload asks it before anything is read or written:
    /// the chat update tool (<c>DataverseUpdateRecordHandler</c>), the Update Record node and the action seam
    /// (<c>UpdateRecordActionCore</c>), a playbook's output mapping (<c>DataverseUpdateHandler</c>) and the field-mapping push
    /// (per rule). Each maps the answer to its own refusal. Shape only: it reads nothing, so it answers the same for any record.
    /// The table is matched trimmed and in any case; a key in any form a writer sends (any case, <c>{nav}@odata.bind</c>,
    /// <c>_{column}_value</c>) is matched by its column (<see cref="Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn"/>).
    /// Never asked by a create: the create paths take these columns (<see cref="RecordTableRule.TableServerOwnedColumns"/> is the
    /// create-side refusal).
    /// <para>fm task 054b: the same check also refuses an update naming a BFF-owned column of a communication or its thread
    /// (<see cref="InheritedAccessPermission.RefuseBffOwnedCommunicationColumn"/>, code
    /// <see cref="InheritedAccessPermission.BffOwnedCommunicationColumnReasonCode"/>), for every payload source and identity,
    /// a proposal confirmed by the user the write impersonates included. Every generic update path already asks this check
    /// (ArchTest <c>CoreRecordPairUpdateCheckGuardTests</c>), so a new one inherits the refusal. The BFF's typed writers of
    /// those columns do not use these paths.</para>
    /// </summary>
    /// <param name="table">The table the update names.</param>
    /// <param name="keys">The payload's keys, in any form a writer sends.</param>
    internal static RecordOwnerResolution? RefuseFixedAfterCreateColumns(string? table, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var keyList = keys as IReadOnlyCollection<string> ?? keys.ToList();

        // spaarke-ip-module-r1 task 063b (owner decision 2026-12-17, question A): a renewal's generic update names only its payer, money,
        // agent confirmation and basis facts (a closed allow-list); every other column, its fixed right included, is refused with the IP
        // code. Asked first, so every refused renewal column answers that one code on every generic update path.
        if (Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalRules.RefuseNotUserEditable(table, keyList) is { } renewal)
            return renewal;

        if (Find(table) is not { } rule || (rule.FixedAfterCreateColumns.Count == 0 && rule.AutonumberColumn is null))
            return InheritedAccessPermission.RefuseBffOwnedCommunicationColumn(table, keyList);

        // Trimmed after the normalization too, so a space before the '@' of a bind key ("sprk_corerecordtype @odata.bind")
        // still names its column. The table's autonumber column (RecordTableRule.AutonumberColumn: the record number the
        // platform fills at create) is fixed after create too: no generic update path renumbers a record, as no create path
        // may set the number.
        var named = keyList.Select(k => Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(k).Trim())
            .FirstOrDefault(c => rule.FixedAfterCreateColumns.Contains(c)
                                 || string.Equals(c, rule.AutonumberColumn, StringComparison.OrdinalIgnoreCase));
        return named is null
            ? InheritedAccessPermission.RefuseBffOwnedCommunicationColumn(table, keyList)
            : RecordOwnerResolution.Refused(FixedAfterCreateReasonCode,
                $"{named} of a {rule.Table} is set when the record is created and cannot be changed");
    }

    /// <summary>
    /// The reason code when a generic BFF update path is asked to change a row of a table only its writer changes
    /// (<see cref="RefuseWriterOnlyTableUpdate"/>). Nothing is written.
    /// </summary>
    internal const string ChangedOnlyByItsWriterReasonCode = "record_update.changed_only_by_its_writer";

    /// <summary>
    /// The ONE update-side check of <see cref="RecordTableRule.CreatedOnlyByItsWriter"/> (field-mapping-server-write-path-r1 task
    /// 048; owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are changed
    /// only by their writers, so a generic update of one is refused whole, or <c>null</c> when the table's update may proceed.
    /// It reads the same flag the create refusals read (<see cref="RecordCreationService"/>, the chat create tool), so create
    /// and update refuse one list. The generic update paths ask it after their shape-only refusals and before any row is read
    /// or written: the chat update tool (<c>DataverseUpdateRecordHandler</c>, validate and execute), the Update Record node and
    /// the action seam (<c>UpdateRecordActionCore</c>), a playbook's output mapping (<c>DataverseUpdateHandler</c>), the
    /// field-mapping push (its request check) and the work-product persister. Each maps the answer to its own refusal, with
    /// <see cref="RecordOwnerResolution.Reason"/> as the message. Table only: it reads nothing, so it answers the same for any
    /// record, payload, identity and write mode (update or upsert). The writers never reach these paths
    /// (<c>WriterOnlyTablesWritersGuardTests</c>). The table is matched trimmed and in any case.
    /// </summary>
    /// <param name="table">The table the update names.</param>
    internal static RecordOwnerResolution? RefuseWriterOnlyTableUpdate(string? table) =>
        Find(table) is { CreatedOnlyByItsWriter: true } rule
            ? RecordOwnerResolution.Refused(ChangedOnlyByItsWriterReasonCode, ChangedOnlyByItsWriterMessage(rule.Table))
            : null;

    /// <summary>
    /// The reason code when a generic write names a column of <see cref="RecordTableRule.WriterOnlyColumns"/>
    /// (<see cref="RefuseWriterOnlyColumns"/>). It extends the <see cref="ChangedOnlyByItsWriterReasonCode"/> marker, so a query that counts
    /// <c>changed_only_by_its_writer</c> counts this refusal too; the message names the column. Nothing is written.
    /// </summary>
    internal const string ChangedOnlyByItsWriterColumnReasonCode = ChangedOnlyByItsWriterReasonCode + ".column";

    /// <summary>
    /// The column-level counterpart of <see cref="RefuseWriterOnlyTableUpdate"/> (ebilling-r1 task 165d, EB-D-207; unified-access-control-r2
    /// U1-U2, approved 2026-11-07): a payload naming a column of <see cref="RecordTableRule.WriterOnlyColumns"/> on <paramref name="table"/> is
    /// refused whole, or <c>null</c> when it names none. Asked from <c>InheritedAccessPermission.RefuseAppOnlyWrite</c>, which the generic
    /// writers already ask, and directly from the reviewed writers that write AS the person (the exact list is pinned by
    /// <c>BillingExportClaimWriterOnlyGuardTests.DirectColumnAskers</c>). Pure: it reads nothing, answers the same for any record and identity, and
    /// matches the table trimmed and in any case. A key is matched in any form a writer sends (<c>col</c>, <c>col@odata.bind</c>,
    /// <c>_col_value</c>, any case).
    /// </summary>
    /// <param name="table">The table the write names.</param>
    /// <param name="keys">The payload's keys, in any form a writer sends.</param>
    internal static RecordOwnerResolution? RefuseWriterOnlyColumns(string? table, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (Find(table) is not { WriterOnlyColumns.Count: > 0 } rule)
            return null;

        var named = keys.Select(k => Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(k).Trim())
            .FirstOrDefault(rule.WriterOnlyColumns.Contains);
        return named is null
            ? null
            : RecordOwnerResolution.Refused(ChangedOnlyByItsWriterColumnReasonCode,
                $"{named} of a {rule.Table} is changed only by Spaarke itself and can't be changed by this write");
    }

    /// <summary>
    /// The reason code when a general record write names a message column (<see cref="RefuseMessageColumns"/>) or would create a
    /// message (<see cref="RefuseMessageCreate"/>). Nothing is written.
    /// </summary>
    internal const string MessageServicesOnlyReasonCode = "record_write.message_services_only";

    /// <summary>
    /// The ONE check of <see cref="RecordColumnSets.MessageColumns"/>: a general record write that names a message column of
    /// <see cref="RecordColumnSets.MessageTable"/> is refused whole, or <c>null</c> when it names none. Every general writer asks it
    /// before anything is read or written: the record updates of the chat and MCP tools (<c>RecordUpdateService</c>), the
    /// Update Record node and the action seam (<c>UpdateRecordActionCore</c>), a playbook's output mapping
    /// (<c>DataverseUpdateHandler</c>), the work-product persister, the child-record update and the re-file, the field-mapping push
    /// and Repair's mapping. Create-time mapping asks it per rule and leaves the column alone. Pure: it reads nothing, so it answers
    /// the same for any record, whatever its state, and for any identity. The table is matched trimmed and in any case; a key in any
    /// form a writer sends (any case, <c>col@odata.bind</c>, <c>_col_value</c>) is matched by its column.
    /// </summary>
    /// <remarks>
    /// Not asked by <see cref="RecordCreationService"/> for the request it is given, nor by rule selection: the draft writers create
    /// their message through that service, and a rule for this table stays valid because a send applies a rule from an analysis to an
    /// empty subject or body (<c>SendTimeFieldMapping</c>). <b>Enforced by:</b> ArchTest <c>MessageColumnsGuardTests</c>.
    /// </remarks>
    /// <param name="table">The table the write names.</param>
    /// <param name="keys">The payload's keys, in any form a writer sends.</param>
    internal static RecordOwnerResolution? RefuseMessageColumns(string? table, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!IsMessageTable(table))
            return null;

        var named = keys.Select(k => Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(k).Trim())
            .FirstOrDefault(RecordColumnSets.MessageColumns.Contains);
        return named is null
            ? null
            : RecordOwnerResolution.Refused(MessageServicesOnlyReasonCode,
                $"{named} of a {RecordColumnSets.MessageTable} is written only by Spaarke's message services and can't be changed by " +
                "this write; to draft an email, use email.draft");
    }

    /// <summary>
    /// The create-side counterpart of <see cref="RefuseMessageColumns"/>: a general create of
    /// <see cref="RecordColumnSets.MessageTable"/> is refused altogether, whatever it names, or <c>null</c> for any other table. Asked
    /// by the general create tool (<c>DataverseCreateRecordHandler</c>), before the confirmation and at the write. Table only, matched
    /// trimmed and in any case.
    /// </summary>
    /// <param name="table">The table the create names.</param>
    internal static RecordOwnerResolution? RefuseMessageCreate(string? table) =>
        IsMessageTable(table)
            ? RecordOwnerResolution.Refused(MessageServicesOnlyReasonCode,
                $"a {RecordColumnSets.MessageTable} is created only by Spaarke's message services; to draft an email, use email.draft")
            : null;

    private static bool IsMessageTable(string? table) =>
        string.Equals(table?.Trim(), RecordColumnSets.MessageTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>The reason code when a generic BFF delete path is asked to remove a row of a table only its writer changes
    /// (<see cref="RefuseWriterOnlyTableDelete"/>). Nothing is removed.</summary>
    internal const string RemovedOnlyByItsWriterReasonCode = "record_delete.changed_only_by_its_writer";

    /// <summary>
    /// The delete-side check of <see cref="RecordTableRule.CreatedOnlyByItsWriter"/> (field-mapping-server-write-path-r1 task 048
    /// fix round 2; owner decision 2026-11-05, D-204 extended to the general delete path): a Signal, a Decision Record and a Budget
    /// Revision are changed only by their writers, so a generic delete of one is refused whole, or <c>null</c> when the table's
    /// delete may proceed. It reads the same flag the create and update refusals read, so the three paths refuse one list. Table
    /// only: it reads nothing, so it answers the same for any record, identity and approval. The table is matched trimmed and in any
    /// case. The only generic delete whose table a caller chooses is the chat delete tool (<c>DataverseDeleteRecordHandler</c>, validate
    /// and execute); every other delete names a fixed table (<c>WriterOnlyTablesUpdateGuardTests</c> lists them).
    /// Task 418 (uac-r2): it reads <see cref="RecordTableRule.GenericDeleteRefused"/>, so a table registered for its columns with
    /// <see cref="RecordTableRule.GenericDeleteOnlyRefused"/> (the policy pair) is refused too.
    /// </summary>
    /// <param name="table">The table the delete names.</param>
    internal static RecordOwnerResolution? RefuseWriterOnlyTableDelete(string? table) =>
        Find(table) is { GenericDeleteRefused: true } rule
            ? RecordOwnerResolution.Refused(RemovedOnlyByItsWriterReasonCode, ChangedOnlyByItsWriterDeleteMessage(rule.Table))
            : null;

    /// <summary>The plain refusal message for a delete of a <see cref="RecordTableRule.CreatedOnlyByItsWriter"/> table (the chat
    /// delete tool words the same refusal for the model: <c>DataverseDeleteRecordHandler.ChangedOnlyByItsWriterChatMessage</c>).</summary>
    internal static string ChangedOnlyByItsWriterDeleteMessage(string table) =>
        $"'{table}' records are changed only by Spaarke itself and can't be removed by this operation; nothing was removed. " +
        $"({RemovedOnlyByItsWriterReasonCode})";

    /// <summary>The refusal message for an update of a <see cref="RecordTableRule.CreatedOnlyByItsWriter"/> table on every path a
    /// person reads it on (the Update Record node, a playbook's output mapping, the work-product persister, the field-mapping push,
    /// the child-records update): a plain sentence. The chat update tool words the same refusal for the model
    /// (<c>DataverseUpdateRecordHandler.ChangedOnlyByItsWriterChatMessage</c>), as the chat create tool does for a create.</summary>
    internal static string ChangedOnlyByItsWriterMessage(string table) =>
        $"'{table}' records are changed only by Spaarke itself and can't be changed by this update; nothing was written. " +
        $"({ChangedOnlyByItsWriterReasonCode})";

    /// <summary>
    /// Task 037 (FR-36): what <paramref name="rule"/>'s copied defaults (<see cref="ServerDefault.CopiedFrom"/>) come to on
    /// the create row <paramref name="item"/> — one entry per copied default whose column the row leaves UNSET (absent: no
    /// value, no bind and no clear; an explicit null is a value the caller chose and wins), with the lookup the row binds
    /// in its source column, or <c>null</c> when the source is unset or cleared too (the column then stays blank). Pure:
    /// the create paths apply the answer, each through its own checks, before the create and so before the "Assigned *"
    /// materialisation that reads the created row. Never read by an update, the repair pass or a push (create only).
    /// </summary>
    internal static IReadOnlyList<CopiedDefaultFill> CopiedDefaultsFor(RecordTableRule? rule, DataverseWriteItemMapper.MappedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (rule is null)
            return [];

        var fills = new List<CopiedDefaultFill>();
        foreach (var serverDefault in rule.ServerDefaults)
        {
            if (serverDefault.CopiedFrom is not { } source
                || item.Columns.Contains(serverDefault.Column, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var bound = item.Lookups.FirstOrDefault(l => string.Equals(l.Column, source, StringComparison.OrdinalIgnoreCase));
            fills.Add(new CopiedDefaultFill(serverDefault, bound));
        }

        return fills;
    }

    /// <summary>The chat create's "for" person: the caller, when the item leaves the column unset (owner round 7 item 3).</summary>
    private static ServerDefault ChatCallerIsTheForPerson(string column) => new(column, "chat create (dataverse.create_record)",
        "The caller, when the item leaves it unset (DataverseCreateRecordHandler.WithForPersonAsync, owner round 7 item 3).");

    private static NamedRule OntologyContentIsNotMapped => new(
        "OntologyContentIsNotMapped",
        "spaarke-ontology-platform-r1 §0.3 binds a Signal's sprk_sentence and fact snapshot and a Decision Record's " +
        "content: no field mapping is applied to these rows (ontology-r1 answer, 2026-10-19; w2-coordination.md).");

    private static NamedRule ChatPlatformTableIsNotMapped => new(
        "ChatPlatformTableIsNotMapped",
        "Task 017 (owner decision 2026-10-30, option b): the chat create of a task, contact or account is registered to keep " +
        "the behaviour it had, and the owned create it had (OwnedChildWrite.CreateAsync, deleted in 017) applied no field mapping to it. Mapping these " +
        "platform tables would be new behaviour and needs its own decision.");

    private static NamedRule OrganizationIsNotMapped => new(
        "OrganizationIsNotMapped",
        "spaarke-data-onboarding-r1 task 015 (contract Q-F5): the organization is registered so the import's registry admits it. " +
        "No field mapping targets it today, and mapping it would be new behaviour that needs its own decision.");

    private static IReadOnlySet<string> Columns(params string[] columns) =>
        new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The FR-38 search-index drop toolkit (field-mapping-server-write-path-r1 task 039): ONE block, in the registry's own file, that
/// owns the answer to "does this table own its search index" and the removal and log of a client value for it. A second
/// declaration of the same static class (<c>partial</c>), so every call site keeps its <c>RecordTableRules.X</c> name and no
/// new file or type is added (ADR-010). Everything the create and every BFF update path shares about the index lives here.
/// </summary>
internal static partial class RecordTableRules
{
    // ── FR-38: the search index is server-owned (task 039) ──────────────────────────────────────────────────────────
    // ONE column check and ONE removal, shared by the unified create (RecordCreationService) and every BFF update path, so
    // they cannot drift. A drop, never a refusal; nothing writes either column on the create and client paths since task 041
    // (FR-40: the index follows the content type; the indexing pipeline's own stamps record where a file was indexed and are
    // left alone).

    /// <summary>Where a dropped search-index value came from: the caller's payload (or a server writer's item).</summary>
    internal const string SearchIndexOriginCaller = "caller";

    /// <summary>Where a dropped search-index value came from: a field-mapping rule (step 3, or a push).</summary>
    internal const string SearchIndexOriginMapping = "mapping";

    /// <summary>Where a dropped search-index value came from: an adapter's post-mapping default (step 3½).</summary>
    internal const string SearchIndexOriginDefault = "default";

    /// <summary>
    /// FR-38: whether <paramref name="table"/> has a SERVER-OWNED search index, i.e. its registry entry is
    /// <see cref="RecordTableRule.SearchIndexed"/>. The one question every create and update path asks before it drops.
    /// </summary>
    internal static bool OwnsSearchIndex(string? table) => Find(table)?.SearchIndexed == true;

    /// <summary>
    /// FR-38: the index column a payload key names, or <c>null</c> for any other key. Matches the lookup
    /// (<c>sprk_ai_search_index</c>, its navigation property <c>sprk_AI_Search_Index</c>) and the legacy text column
    /// (<c>sprk_searchindexname</c>) in every form row 1's normaliser (<see cref="ServerOwnedColumnRule.NormalizeColumn"/>) reads:
    /// any case or padding, any suffix after an ASCII <c>@</c> (<c>@odata.bind</c> among them; a fullwidth <c>＠</c> is not split here, and 4b refuses such a key as malformed on the app-only paths) and the read form <c>_{column}_value</c>. The
    /// canonical logical name is returned. The columns are the shared <see cref="RecordColumnSets.SearchIndexColumns"/>
    /// (data-onboarding task 015 slice 4c), the set the bulk path's row 9 refuses with the same normaliser, so the drop here and
    /// the refusal there cannot name different columns or read a key differently. (Slice 4c made the drop stricter: before it,
    /// a <c>_{column}_value</c> key and an <c>@</c> suffix other than <c>@odata.bind</c> were not dropped.)
    /// </summary>
    internal static string? SearchIndexColumnOf(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;

        // The set's own member (lower case): the canonical logical name.
        return RecordColumnSets.SearchIndexColumns.TryGetValue(ServerOwnedColumnRule.NormalizeColumn(key).Trim(), out var column)
            ? column
            : null;
    }

    /// <summary>
    /// FR-38: removes the server-owned search-index columns from a Web API body or a chat tool's <c>item</c> (a JSON object
    /// keyed by column or <c>{nav}@odata.bind</c>), whatever the key's case, and records what was dropped. Returns
    /// <paramref name="body"/> itself when it names neither. Never a refusal: a malformed value is dropped like any other.
    /// </summary>
    internal static JsonElement WithoutSearchIndex(JsonElement body, string origin, ICollection<DroppedSearchIndexValue> dropped)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any(p => SearchIndexColumnOf(p.Name) is not null))
            return body;

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in body.EnumerateObject())
            {
                if (SearchIndexColumnOf(property.Name) is { } column)
                    RecordDropped(dropped, column, origin, property.Value);
                else
                    property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    /// <summary>
    /// FR-38: the same removal on a mapped item (<see cref="DataverseWriteItemMapper.MappedItem"/>): its body keys, its
    /// columns, its lookups and its clears. Returns <paramref name="item"/> itself when it names neither column.
    /// </summary>
    internal static DataverseWriteItemMapper.MappedItem WithoutSearchIndex(
        DataverseWriteItemMapper.MappedItem item, string origin, ICollection<DroppedSearchIndexValue> dropped)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var body = JsonDocument.Parse(item.JsonBody);
        var bodyNamesIt = body.RootElement.ValueKind == JsonValueKind.Object
                          && body.RootElement.EnumerateObject().Any(p => SearchIndexColumnOf(p.Name) is not null);
        if (!bodyNamesIt
            && !item.Columns.Any(c => SearchIndexColumnOf(c) is not null)
            && !item.Lookups.Any(l => SearchIndexColumnOf(l.Column) is not null)
            && !item.ClearedColumns.Any(c => SearchIndexColumnOf(c) is not null))
        {
            return item;
        }

        // The body first (it holds the value as sent); a lookup it does not carry in a readable form is read from the item's lookups.
        var json = bodyNamesIt ? WithoutSearchIndex(body.RootElement, origin, dropped).GetRawText() : item.JsonBody;
        foreach (var lookup in item.Lookups.Where(l => SearchIndexColumnOf(l.Column) is not null))
            RecordDropped(dropped, SearchIndexColumns.LookupColumn, origin, lookup.RecordId);

        foreach (var column in item.Columns.Concat(item.ClearedColumns).Select(SearchIndexColumnOf).OfType<string>())
            RecordDropped(dropped, column, origin, null);

        return item with
        {
            JsonBody = json,
            Columns = item.Columns.Where(c => SearchIndexColumnOf(c) is null).ToList(),
            Lookups = item.Lookups.Where(l => SearchIndexColumnOf(l.Column) is null).ToList(),
            ClearedColumns = item.ClearedColumns.Where(c => SearchIndexColumnOf(c) is null).ToList(),
        };
    }

    /// <summary>
    /// FR-38: the same removal, in place, on an update payload that is a dictionary of column (or <c>{nav}@odata.bind</c>) to
    /// value (a playbook output mapping, a confirmed proposal, a field-mapping push). Returns how many keys were removed.
    /// </summary>
    internal static int RemoveSearchIndex(IDictionary<string, object?> fields, string origin, ICollection<DroppedSearchIndexValue> dropped)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var keys = fields.Keys.Where(k => SearchIndexColumnOf(k) is not null).ToArray();
        foreach (var key in keys)
        {
            RecordDropped(dropped, SearchIndexColumnOf(key)!, origin, fields[key]);
            fields.Remove(key);
        }

        return keys.Length;
    }

    /// <summary>
    /// FR-38, round 3 (G3): the ONE sequence the BFF UPDATE paths run on a payload that is a dictionary of column to value (a
    /// playbook output mapping, the Update Record node and a confirmed proposal, the field-mapping push's final payload): on a
    /// search-indexed table, remove both index columns IN PLACE, log what was dropped (<see cref="LogSearchIndexDropped"/>, the
    /// table name lower-cased, no applied value because an update leaves the row's index as it is), and say whether the drop
    /// left nothing to write. <c>DroppedAny</c> is false, and <c>Emptied</c> is false, for a table that does not own its index,
    /// for a payload that never named an index column, and for a payload that was already empty before any drop: such a payload
    /// keeps whatever its caller did with it before 039 (an empty update is the mapper's refusal, not this helper's).
    /// <c>Emptied</c> is true only when the drop itself removed the last column, so the caller can skip the write.
    /// </summary>
    internal static (bool DroppedAny, bool Emptied) DropSearchIndexFromUpdate(
        string? table, Guid? recordId, IDictionary<string, object?> fields, string origin, ILogger logger, string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(logger);
        if (!OwnsSearchIndex(table))
            return (false, false);

        var dropped = new List<DroppedSearchIndexValue>();
        RemoveSearchIndex(fields, origin, dropped);
        return LogUpdateDrop(table!, recordId, dropped, fields.Count == 0, logger, correlationId);
    }

    /// <summary>
    /// The same sequence for an update payload that is a JSON object (a Web API PATCH body, a chat tool's <c>item</c>): returns
    /// the body without the index columns (the same element when it named none), and the same two flags.
    /// </summary>
    internal static (JsonElement Body, bool DroppedAny, bool Emptied) DropSearchIndexFromUpdate(
        string? table, Guid? recordId, JsonElement body, string origin, ILogger logger, string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (!OwnsSearchIndex(table))
            return (body, false, false);

        var dropped = new List<DroppedSearchIndexValue>();
        var rest = WithoutSearchIndex(body, origin, dropped);
        var (droppedAny, emptied) = LogUpdateDrop(
            table!, recordId, dropped, rest.ValueKind == JsonValueKind.Object && !rest.EnumerateObject().Any(), logger, correlationId);
        return (rest, droppedAny, emptied);
    }

    private static (bool DroppedAny, bool Emptied) LogUpdateDrop(
        string table, Guid? recordId, List<DroppedSearchIndexValue> dropped, bool nothingLeft, ILogger logger, string? correlationId)
    {
        if (dropped.Count == 0)
            return (false, false);

        LogSearchIndexDropped(logger, table.Trim().ToLowerInvariant(), recordId, dropped, applied: null, correlationId);
        return (true, nothingLeft);
    }

    /// <summary>One dropped value: the column, where it came from, and the index it named (the id for the lookup, the name for the text column).</summary>
    internal sealed record DroppedSearchIndexValue(string Column, string Origin, Guid? IndexId, string? IndexName);

    private static void RecordDropped(ICollection<DroppedSearchIndexValue> dropped, string column, string origin, object? value)
    {
        var isLookup = string.Equals(column, SearchIndexColumns.LookupColumn, StringComparison.Ordinal);
        var id = isLookup ? IndexIdOf(value) : null;
        var name = isLookup ? null : IndexNameOf(value);

        var existing = dropped.FirstOrDefault(d => d.Column == column && d.Origin == origin);
        if (existing is null)
        {
            dropped.Add(new DroppedSearchIndexValue(column, origin, id, name));
        }
        else if ((id is not null && existing.IndexId is null) || (name is not null && existing.IndexName is null))
        {
            // The same column named twice (two spellings): keep whichever carried a value.
            dropped.Remove(existing);
            dropped.Add(existing with { IndexId = existing.IndexId ?? id, IndexName = existing.IndexName ?? name });
        }
    }

    /// <summary>The catalog row a dropped lookup value named: a bind string, a lookup object, an <see cref="EntityReference"/> or a Guid.</summary>
    private static Guid? IndexIdOf(object? value)
    {
        static Guid? FromText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var trimmed = text.Trim();
            var open = trimmed.LastIndexOf('(');
            var close = trimmed.LastIndexOf(')');
            var candidate = open >= 0 && close > open ? trimmed[(open + 1)..close] : trimmed;
            return Guid.TryParse(candidate, out var id) && id != Guid.Empty ? id : null;
        }

        return value switch
        {
            Guid guid => guid == Guid.Empty ? null : guid,
            EntityReference reference => reference.Id == Guid.Empty ? null : reference.Id,
            string text => FromText(text),
            JsonElement { ValueKind: JsonValueKind.String } json => FromText(json.GetString()),
            JsonElement { ValueKind: JsonValueKind.Object } json
                when json.TryGetProperty("recordId", out var recordId) && recordId.ValueKind == JsonValueKind.String =>
                FromText(recordId.GetString()),
            _ => null,
        };
    }

    /// <summary>The index name a dropped text value named (trimmed; none when blank or not text).</summary>
    private static string? IndexNameOf(object? value)
    {
        var text = value switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static readonly Regex IndexNameShape = new(
        @"\A[a-z0-9](?:[a-z0-9-]{0,126}[a-z0-9])?\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Review R1 (UAC-r2 condition 4): the ONE way an index name reaches a log. A name is logged only when it has the shape of
    /// an Azure AI Search index name (<c>\A[a-z0-9](?:[a-z0-9-]{0,126}[a-z0-9])?\z</c>; known limit: lowercase-hyphen free text has this shape); anything else is a client's free text
    /// (an email, a sentence) and is logged as <c>&lt;not an index name&gt; (length N)</c>. <c>null</c> stays none.
    /// </summary>
    internal static string? LoggableIndexName(string? name)
    {
        if (name is null)
            return null;

        try
        {
            return IndexNameShape.IsMatch(name) ? name : $"<not an index name> (length {name.Length})";
        }
        catch (RegexMatchTimeoutException)
        {
            return $"<not an index name> (length {name.Length})";
        }
    }

    /// <summary>
    /// FR-38 (UAC-r2 condition 4): logs <c>client_search_index_dropped</c>, ids only, for each dropped value that differs from
    /// what was applied. <paramref name="applied"/> is what a new record was given (both none since task 041, FR-40: nothing
    /// writes either column), or <c>null</c> on an update, where the value is "unchanged" and so never equal. Equal means:
    /// both none, the same id, or the same name compared trimmed and ordinal-ignore-case. The text column's entry also carries
    /// the dropped and applied index NAME (catalog configuration, not personal data); nothing else textual is logged.
    /// Warning level (task 035, UAC-r2 condition): no client sends either column on a create, an index-file call or an update,
    /// so any entry means a client regression (or a caller that is not one of ours) and is worth an alert. The server still
    /// drops the value and carries on; the log is the only trace.
    /// </summary>
    internal static void LogSearchIndexDropped(
        ILogger logger, string table, Guid? recordId, IEnumerable<DroppedSearchIndexValue> dropped,
        (Guid? IndexId, string? IndexName)? applied, string? correlationId = null)
    {
        foreach (var drop in dropped)
        {
            var isLookup = string.Equals(drop.Column, SearchIndexColumns.LookupColumn, StringComparison.Ordinal);
            if (applied is { } now
                && (isLookup
                    ? drop.IndexId == now.IndexId
                    : string.Equals(drop.IndexName ?? string.Empty, now.IndexName?.Trim() ?? string.Empty,
                        StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            const string unchanged = "unchanged";
            if (isLookup)
            {
                logger.LogWarning(
                    "[RECORD-WRITE] client_search_index_dropped: table={Table} record={RecordId} column={Column} origin={Origin} " +
                    "droppedIndexId={DroppedIndexId} appliedIndexId={AppliedIndexId} correlationId={CorrelationId}",
                    table, recordId, drop.Column, drop.Origin, drop.IndexId, applied is { } a ? a.IndexId : unchanged, correlationId);
            }
            else
            {
                logger.LogWarning(
                    "[RECORD-WRITE] client_search_index_dropped: table={Table} record={RecordId} column={Column} origin={Origin} " +
                    "droppedIndexName={DroppedIndexName} appliedIndexName={AppliedIndexName} correlationId={CorrelationId}",
                    table, recordId, drop.Column, drop.Origin, LoggableIndexName(drop.IndexName),
                    applied is { } b ? LoggableIndexName(b.IndexName) : unchanged, correlationId);
            }
        }
    }
}

/// <summary>Whether a table's rows are roots (filed under nothing they inherit security from) or children.</summary>
internal enum RecordTableKind
{
    /// <summary>A root: matter, project, work assignment.</summary>
    Root,

    /// <summary>A child or content row filed under a root (or under nothing).</summary>
    Child,
}

/// <summary>The column a table names the person a record is FOR in, and the table that column looks up.</summary>
internal sealed record ForPersonLookup(string Column, string RelatedTable);

/// <summary>
/// A value the server fills on create when the request leaves the column empty (fill-only), the create path that fills
/// it today, and its rule. OWNER REVIEW: the paths differ today (the chat create names the caller, the Office create and
/// the server writers apply their own precedence); task 013 decides the one default the unified service applies.
/// </summary>
internal sealed record ServerDefault(string Column, string Path, string Rule)
{
    /// <summary>
    /// Task 037 (FR-36): the column of the SAME new row whose lookup this default copies, as-is, when the create leaves
    /// <see cref="Column"/> unset; <c>null</c> for a default that only describes what a path fills (every other entry).
    /// Applied by the create paths through <see cref="RecordTableRules.CopiedDefaultsFor"/>; create only.
    /// </summary>
    public string? CopiedFrom { get; init; }
}

/// <summary>
/// Task 037: one copied default a create row leaves unset (<see cref="RecordTableRules.CopiedDefaultsFor"/>), and the lookup
/// the row binds in its source column — <c>null</c> when the source is unset or cleared too.
/// </summary>
internal sealed record CopiedDefaultFill(ServerDefault Default, DataverseWriteItemMapper.MappedLookup? Source);

/// <summary>A named exception to the default policy, with the reason it exists. The rationale is never empty.</summary>
internal sealed record NamedRule
{
    public NamedRule(string name, string rationale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(rationale);
        Name = name;
        Rationale = rationale;
    }

    public string Name { get; }

    public string Rationale { get; }
}

/// <summary>
/// The row a pre-write rule decides on: the table and the payload AS IT WILL BE WRITTEN (caller values merged with mapped
/// values), with the caller's own Dataverse client for any read the rule needs as the caller (ADR-028).
/// </summary>
/// <param name="Records">Task 045d: the reader of a record the row names, for a rule that derives columns from it (asked only
/// after step 5's AppendTo on every record the row names). Fix round 5: its values as the CALLER reads them; a record the
/// caller may not read is checked to exist app-only and comes back with no values. Null: such a rule fails closed.</param>
/// <param name="RecordTypes">Task 045d: the APP-ONLY reader of a table's <c>sprk_recordtype_ref</c> row. Null: such a rule
/// fails closed.</param>
/// <param name="ActingUser">spaarke-ip-module-r1: the caller's <c>systemuserid</c>, as the create resolved it before step 5, for a rule that
/// names the caller on the row. Null: such a rule fails closed.</param>
/// <param name="Clock">spaarke-ip-module-r1: the create's clock, for a rule whose answer holds for a limited time (<see cref="PreWriteResult.Limit"/>).
/// Null: the system's.</param>
/// <param name="Entities">spaarke-ip-module-r1: the APP-ONLY reader, for a rule that asks the application one question after the caller's own read
/// (<see cref="Ip.IpInternationalFilingDateRule"/>). Null: such a rule fails closed.</param>
internal sealed record PreWriteRow(
    IDataverseUserClient Caller, string Table, DataverseWriteItemMapper.MappedItem Item,
    InvoiceFamilyCoreRecordGuard.RecordLookup? Records = null, InvoiceFamilyCoreRecordGuard.RecordTypeLookup? RecordTypes = null,
    Guid? ActingUser = null, TimeProvider? Clock = null, Spaarke.Dataverse.IGenericEntityService? Entities = null);

/// <summary>
/// spaarke-ip-module-r1: how long a rule's answer holds. The create sends nothing once <paramref name="Time"/> is past; it answers with
/// <paramref name="Past"/>, and nothing was created. Of several rules' limits the earliest counts.
/// </summary>
internal sealed record PreWriteTimeLimit(WriteTimeLimit Time, PreWriteRefusal Past);

/// <summary>
/// Task 045d (owner ruling Q8 (a)): a pre-write rule's answer — a <see cref="PreWriteRefusal"/> (nothing is created), or the
/// row may be written with <see cref="AdditionalColumns"/> (column → value; an <see cref="EntityReference"/> is a lookup) set
/// over the caller's own, which step 5½ applies before step 6. A rule that adds nothing returns <see cref="Admit"/>. The
/// refusal is the same record as before, so its contract (NFR-07) is unchanged.
/// </summary>
internal sealed record PreWriteResult
{
    private static readonly IReadOnlyDictionary<string, object?> NoColumns =
        new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    private PreWriteResult(PreWriteRefusal? refusal, IReadOnlyDictionary<string, object?> columns)
    {
        Refusal = refusal;
        AdditionalColumns = columns;
    }

    /// <summary>The refusal; <c>null</c> when the row may be written.</summary>
    public PreWriteRefusal? Refusal { get; }

    /// <summary>The columns the rule sets on the row (empty for a refusal, and for a rule that adds nothing).</summary>
    public IReadOnlyDictionary<string, object?> AdditionalColumns { get; }

    /// <summary>How long the answer holds; <c>null</c> (almost every rule): no limit. Read for an answer that lets the row be written.</summary>
    public PreWriteTimeLimit? Limit { get; init; }

    /// <summary>The row may be written as it is.</summary>
    public static PreWriteResult Admit { get; } = new(null, NoColumns);

    /// <summary>The row may not be written.</summary>
    public static PreWriteResult Refuse(PreWriteRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return new(refusal, NoColumns);
    }

    /// <summary>The row may be written with <paramref name="columns"/> set over its own.</summary>
    public static PreWriteResult Add(IReadOnlyDictionary<string, object?> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return new(null, new Dictionary<string, object?>(columns, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary><see cref="Refuse"/> for a refusal, otherwise <see cref="Admit"/>.</summary>
    public static PreWriteResult Of(PreWriteRefusal? refusal) => refusal is null ? Admit : Refuse(refusal);
}

/// <summary>
/// A pre-write rule's refusal. Nothing is created. Exactly one of: a stable refusal <see cref="Code"/> with its
/// <see cref="Detail"/> — what the row names wrong (<see cref="Refused"/>), or a question the rule could not decide
/// (<see cref="Undecided"/>, task 017); the caller's own Dataverse failure (<see cref="Failed"/>); or a record the row names
/// that the caller cannot see (<see cref="NotFound"/>, answered as the uniform not-found — the only refusal that is). The
/// factories are the only way to make one, so a refusal with no reason cannot exist.
/// </summary>
internal sealed record PreWriteRefusal
{
    private PreWriteRefusal(
        string? code, string? detail, DataverseUserResponse? clientFailure, bool parentUnavailable, bool isUndecided = false)
    {
        Code = code;
        Detail = detail;
        ClientFailure = clientFailure;
        ParentUnavailable = parentUnavailable;
        IsUndecided = isUndecided;
    }

    /// <summary>The rule's stable refusal code (<see cref="Refused"/>, <see cref="Undecided"/>); <c>null</c> for a client failure or a not-found.</summary>
    public string? Code { get; }

    /// <summary>Why, in words the caller can act on; set with <see cref="Code"/>.</summary>
    public string? Detail { get; }

    /// <summary>The caller's own Dataverse failure on a read the rule needed.</summary>
    public DataverseUserResponse? ClientFailure { get; }

    /// <summary>A record the row names that the caller cannot see (the uniform not-found).</summary>
    public bool ParentUnavailable { get; }

    /// <summary>
    /// spaarke-ip-module-r1 (dateless active create): a stable reason code for the SERVER LOG only, never in the answer, for a rule that cannot
    /// log itself (a caller-free core). Logged at Warning by the create's pre-write step with the table and <see cref="Code"/>; ids and
    /// codes only. <c>null</c> = nothing more to log.
    /// </summary>
    public string? LogCode { get; init; }

    /// <summary>Refused by the rule with a stable code.</summary>
    public static PreWriteRefusal Refused(string code, string detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        return new(code, detail, null, false);
    }

    /// <summary>A read the rule needed failed under the caller's token.</summary>
    public static PreWriteRefusal Failed(DataverseUserResponse clientFailure)
    {
        ArgumentNullException.ThrowIfNull(clientFailure);
        return new(null, null, clientFailure, false);
    }

    /// <summary>
    /// Task 017 (ebilling-r1 F2): the rule could not decide whether the row may be written (a read it needed failed, a table it
    /// does not know), with a stable code; fail closed. Answered as "not saved" (500), never as the uniform not-found.
    /// </summary>
    public bool IsUndecided { get; }

    /// <summary>A record the row names cannot be seen by the caller (or does not exist).</summary>
    public static PreWriteRefusal NotFound() => new(null, null, null, true);

    /// <summary>The rule could not decide, with a stable code (see <see cref="IsUndecided"/>).</summary>
    public static PreWriteRefusal Undecided(string code, string detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        return new(code, detail, null, false, isUndecided: true);
    }
}

/// <summary>A pre-write check: a refusal, or the row may be written (with any columns the rule adds; task 045d).</summary>
internal delegate Task<PreWriteResult> PreWriteCheck(PreWriteRow row, CancellationToken ct);

/// <summary>
/// A table-keyed rule that runs on the row as it will be written, AFTER the caller checks (Create / Append privilege and
/// AppendTo on every record the row binds — FR-06 step 5) and BEFORE the secure-root plan, the owner and the create
/// (steps 6 to 11). It refuses with a stable code; the create path maps the code to its own contract. The
/// <see cref="NamedRule.Rationale"/> is never empty.
/// </summary>
internal sealed record PreWriteRule(NamedRule Rule, PreWriteCheck Check);

/// <summary>
/// The row a <see cref="PostCreateRule"/> checks: the one just created (its id and the mapped body it was created from) and the
/// app-only reader, never the caller's. spaarke-ip-module-r1 task 051.
/// </summary>
internal sealed record PostCreateRow(string Table, Guid Id, DataverseWriteItemMapper.MappedItem Item, Spaarke.Dataverse.IGenericEntityService Entities);

/// <summary>A post-create check: a refusal (the row is removed again and the create refuses), or the row stays.</summary>
internal delegate Task<PreWriteResult> PostCreateCheck(PostCreateRow row, CancellationToken ct);

/// <summary>
/// A table-keyed rule that runs AFTER the one app-only create, on the row as it was written, read back as the app (never as the
/// caller). It closes a race the pre-write rules cannot: two creates that each passed a "no other row yet" rule at the same moment
/// (task 051, FR-12: a second class row or design item at a one-per-application office). A refusal removes the row just created
/// (app-only) and the create answers with the refusal; a fault in the check is a refusal too (fail closed, NFR-01). The
/// <see cref="NamedRule.Rationale"/> is never empty.
/// </summary>
internal sealed record PostCreateRule(NamedRule Rule, PostCreateCheck Check);

/// <summary>
/// What a create answers when the one app-only create is rejected by an alternate key of the table other than the autonumber
/// (<see cref="RecordTableRule.AlternateKeyDuplicate"/>): a 409 with this stable code, and nothing written (Dataverse rejects such a
/// create whole). spaarke-ip-module-r1 task 051.
/// </summary>
internal sealed record AlternateKeyConflict(string Code, string Detail);

/// <summary>One table's create rules (see <see cref="RecordTableRules"/>).</summary>
internal sealed record RecordTableRule
{
    private static readonly IReadOnlySet<string> NoColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The table's logical name.</summary>
    public required string Table { get; init; }

    /// <summary>Root or child.</summary>
    public required RecordTableKind Kind { get; init; }

    /// <summary>
    /// Protected columns, caller side: columns of THIS table, beyond <see cref="RecordTableRules.CommonServerOwnedColumns"/>,
    /// that a caller's payload may not set. Empty when the table has none.
    /// </summary>
    public IReadOnlySet<string> TableServerOwnedColumns { get; init; } = NoColumns;

    /// <summary>
    /// Protected columns, mapping side: columns a field-mapping rule may not write on this table (skipped with a warning).
    /// Empty when no column is protected from mapping.
    /// </summary>
    public IReadOnlySet<string> MappingProtectedColumns { get; init; } = NoColumns;

    /// <summary>
    /// Columns of THIS table that are set at create and fixed after it: the create paths take them, and every BFF UPDATE path
    /// that takes a caller-, model- or configuration-supplied payload refuses a payload naming one
    /// (<see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>). Today the core record pair of a Signal and a Decision
    /// Record. Update only, so not in <see cref="TableServerOwnedColumns"/> (which refuses on create too). Empty when the table
    /// has none.
    /// </summary>
    /// <remarks>
    /// <b>Component justification (CLAUDE.md §11).</b> Existing — <see cref="TableServerOwnedColumns"/> refuses a caller's
    /// columns on create; <c>InheritedAccessPermission.AccessColumns</c> holds a Signal's pair, but asks it of the app-only
    /// playbook writers only and holds no Decision Record. Extension — the first would refuse the pair on the create that sets
    /// it, and the second is an access-input set whose identity rule leaves the chat tool and a confirmed proposal unasked, so an
    /// update-only per-table set beside them in this registry is the narrow fit. Cost of doing nothing — the core record pair
    /// stays changeable after create through the chat update tool, a confirmed proposal, the field-mapping push and, for a
    /// Decision Record, the playbook writers.
    /// </remarks>
    public IReadOnlySet<string> FixedAfterCreateColumns { get; init; } = NoColumns;

    /// <summary>
    /// Columns of THIS table that only the table's typed writer sets or clears (ebilling-r1 task 165d, EB-D-207; unified-access-control-r2
    /// U1-U2): every generic writer is refused a payload naming one, whoever it writes as
    /// (<see cref="RecordTableRules.RefuseWriterOnlyColumns"/>, asked from <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> for every
    /// <c>WriteIdentity</c>), with the <c>changed_only_by_its_writer</c> marker. The column-level sibling of
    /// <see cref="CreatedOnlyByItsWriter"/>, which is table-level. Today <c>sprk_invoice</c> → { the AP export claim,
    /// <c>ApExportService.BatchLookup</c> }, an event's engine stamps, and (data-onboarding task 041) the Don't Monitor flag of its ten
    /// tables, among others. The typed writer reaches Dataverse through its own seam and never asks the refusal
    /// (<c>BillingExportClaimWriterOnlyGuardTests</c>). Empty when the table has none.
    /// </summary>
    /// <remarks>
    /// <b>Component justification (CLAUDE.md §11).</b> Existing — <c>InheritedAccessPermission.AccessColumns</c> (columns that confer or narrow
    /// access; its owner declines a workflow claim there), <see cref="MappingProtectedColumns"/> (create-time mapping only) and
    /// <see cref="CreatedOnlyByItsWriter"/> (a whole table). Extension — none reaches an update writer's payload for a column of an otherwise
    /// ordinary table, so a sibling per-table set that the one existing refusal also reads is the narrow fit. Cost of doing nothing — a
    /// playbook Update Record node or an output mapping can set or clear an invoice's AP export claim, which removes an approved invoice from
    /// payment selection or attaches it to a batch it was never exported in.
    /// </remarks>
    public IReadOnlySet<string> WriterOnlyColumns { get; init; } = NoColumns;

    /// <summary>The column the platform autonumber fills (the create leaves it empty and retries on its alternate key).</summary>
    public string? AutonumberColumn { get; init; }

    /// <summary>The column naming the person the record is FOR; <c>null</c> when the table has none.</summary>
    public ForPersonLookup? ForPerson { get; init; }

    /// <summary>Values the server fills on create when the request leaves them empty (fill-only).</summary>
    public IReadOnlyList<ServerDefault> ServerDefaults { get; init; } = [];

    /// <summary>
    /// Whether the table's search index is SERVER-OWNED (FR-38, amending FR-10, I-5; FR-40): no create or client path writes
    /// either column (<c>sprk_ai_search_index</c> and the legacy text <c>sprk_searchindexname</c>) since task 041 — the index
    /// follows the content type — and a client value is dropped on every BFF create and update path that takes a client-, model- or playbook-shaped body
    /// (<see cref="RecordTableRules.SearchIndexColumnOf"/>, <see cref="RecordTableRules.OwnsSearchIndex"/>). The indexing
    /// pipeline's own stamps (<c>RagEndpoints</c> and the RAG indexing jobs) record WHERE a file was indexed and are deliberately
    /// left alone.
    /// </summary>
    public bool SearchIndexed { get; init; }

    /// <summary>
    /// Task 018a (F4-1): the lookups a create request may mark as optional REFERENCES
    /// (<see cref="RecordCreationRequest.ReferenceLookupColumns"/>) — dropped with a warning when the caller may not use
    /// them, never refused. Exactly what the Office quick-create drops today (matter type, practice area, project type).
    /// Never the "for" person, a column field mapping may not write, the regarding pair, a filing lookup, or an
    /// access-conferring or Assigned* column (<see cref="RecordCreationService.IsNeverAReference"/>; asserted by the
    /// registry tests). Empty when the table has none.
    /// </summary>
    public IReadOnlySet<string> OptionalReferenceLookups { get; init; } = NoColumns;

    /// <summary>Why field mapping is NOT applied to this table; <c>null</c> when it is.</summary>
    public NamedRule? MappingExclusion { get; init; }

    /// <summary>Whether field mapping applies on create (FR-02). False only through a named <see cref="MappingExclusion"/>.</summary>
    public bool MappingApplies => MappingExclusion is null;

    /// <summary>The table's exception to the record-first team owner (FR-09); <c>null</c> when there is none.</summary>
    public NamedRule? OwnershipException { get; init; }

    /// <summary>Table-keyed rules on the row as it will be written (see <see cref="PreWriteRule"/>). Empty when none.</summary>
    public IReadOnlyList<PreWriteRule> PreWriteRules { get; init; } = [];

    /// <summary>Table-keyed rules on the row after its create (see <see cref="PostCreateRule"/>). Empty when none.</summary>
    public IReadOnlyList<PostCreateRule> PostCreateRules { get; init; } = [];

    /// <summary>
    /// The refusal for a create rejected by one of the table's alternate keys (a duplicate), or <c>null</c> when the table declares none
    /// (the fault then propagates as before). The right table has its own confirmation of the identity key and does not use this.
    /// </summary>
    public AlternateKeyConflict? AlternateKeyDuplicate { get; init; }

    /// <summary>
    /// Whether the table's rows are created only by the table's own writer, never by <see cref="RecordCreationService"/>
    /// (field-mapping-server-write-path-r1 task 042c fix round 4; owner decision 2026-11-04, ontology D-204). The service refuses
    /// such a create at the start of its pipeline, before any read, mapping, check or write, for the caller and the system
    /// principal alike, exactly as it refuses a table it does not create (<see cref="RecordCreationRefusal.TableUnsupportedCode"/>).
    /// The entry stays registered for what the registry declares beyond the create (its mapping exclusion).
    /// Task 048 (owner decision 2026-11-04, D-204 extended to updates): the same flag says the rows are CHANGED only by the
    /// writer too; every generic update path refuses such a table through <see cref="RecordTableRules.RefuseWriterOnlyTableUpdate"/>,
    /// so create and update read one list.
    /// <para>The create sites read <see cref="GenericCreateRefused"/>, which also covers <see cref="GenericCreateOnlyRefused"/>;
    /// the update and delete refusals read this flag alone.</para>
    /// </summary>
    public bool CreatedOnlyByItsWriter { get; init; }

    /// <summary>
    /// Whether ONLY the generic create of the table is refused (ebilling-r1 task 164a-1; uac-r2 Q6, approved 2026-11-06): its new
    /// rows have one server-side owner (its typed writers), but the generic update and delete paths keep serving it, unlike
    /// <see cref="CreatedOnlyByItsWriter"/>. Today only <c>sprk_billingevent</c>: D-96's supported detach / move / re-attach
    /// sequence updates an invoice line through the playbook update and the output orchestrator. Never read on its own; the
    /// create sites read <see cref="GenericCreateRefused"/>.
    /// </summary>
    public bool GenericCreateOnlyRefused { get; init; }

    /// <summary>
    /// Whether ONLY the generic delete of the table is refused (spaarke-ip-module-r1 task 025; coordinator 2026-12-09): the rows are
    /// created and updated through the generic paths as before, but removing one is a typed operation that runs a rule first (an IP link:
    /// <c>DELETE /api/ip/iprightlinks/{id}</c> keeps the links a filing type requires). <see cref="RecordTableRules.RefuseWriterOnlyTableDelete"/>
    /// reads it, so the chat delete tool and every other generic delete refuse the table with the one writer-only delete code. The
    /// delete-side sibling of <see cref="GenericCreateOnlyRefused"/>; the create and update refusals never read it.
    /// <para>spaarke-rules-engine-r1 task 418 (uac-r2 ruling on pass 1 item 2) added the same flag independently, for a table registered
    /// for its writer-only columns, whose person roles write it natively, but whose rows no generic path may remove: <c>sprk_policy</c> and
    /// <c>sprk_policyversion</c> (removing a version or its policy changes which rule is in force as surely as rewriting its columns).
    /// Read only through <see cref="GenericDeleteRefused"/>.</para>
    /// </summary>
    public bool GenericDeleteOnlyRefused { get; init; }

    /// <summary>
    /// Whether a GENERIC create of the table is refused: <see cref="CreatedOnlyByItsWriter"/> or
    /// <see cref="GenericCreateOnlyRefused"/>. Every generic create site reads this (<see cref="RecordCreationService"/>, the chat
    /// create tool's validate and execute); the update and delete refusals read <see cref="CreatedOnlyByItsWriter"/> alone, so a
    /// create-only table is still updated and deleted as before.
    /// </summary>
    public bool GenericCreateRefused => CreatedOnlyByItsWriter || GenericCreateOnlyRefused;

    /// <summary>
    /// Whether a GENERIC delete of the table is refused: <see cref="CreatedOnlyByItsWriter"/> or <see cref="GenericDeleteOnlyRefused"/>.
    /// <see cref="RecordTableRules.RefuseWriterOnlyTableDelete"/> reads this; the update refusal still reads
    /// <see cref="CreatedOnlyByItsWriter"/> alone.
    /// </summary>
    public bool GenericDeleteRefused => CreatedOnlyByItsWriter || GenericDeleteOnlyRefused;
}
