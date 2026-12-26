using System.Text.Json;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// The PERSON who created a <c>sprk_project</c>, <c>sprk_matter</c> or <c>sprk_workassignment</c> — the
/// server-stamped <c>sprk_createdbyperson</c> lookup to <c>systemuser</c> (unified-access-control-r2 task 133; owner
/// decision round 7 item 2, option (a), 2026-10-02).
/// </summary>
/// <remarks>
/// <para><b>Why the column exists.</b> <c>createdby</c> is the identity that sent the create. For a row the BFF creates
/// APP-ONLY — Office quick-create (the unified <c>RecordCreationService</c>, step 9, since field mapping task 018), and
/// before task 166 deleted it,
/// <c>POST /api/v1/work-assignments</c> — that is the BFF application user, not the person who asked for the record,
/// and <c>createdonbehalfby</c> is empty (verified live 2026-10-01). Secure provisioning's RESUME shares a stranded
/// secure record to the person who created it; for those rows it had nobody to share to and could only refuse.
/// This column is that person, persisted.</para>
///
/// <para><b>Who writes it.</b> Only the BFF: every BFF create path of the three tables stamps it — the app-only paths
/// in the create payload itself (Office quick-create: the Office caller; the deleted <c>POST /api/v1/work-assignments</c>
/// stamped its caller, resolved by WhoAmI, so rows it created carry the column too), and the chat create (<c>dataverse.create_record</c>), which task 146 moved to
/// create-as-the-app (owner round 7 item 3), in that create's payload too (today <c>RecordCreationService</c>'s step 11,
/// which replaced the owned create in task 017; task 133's
/// interim app-only follow-up update was removed at the batch 4 integration, so there is one stamp). It is field-secured
/// (<c>scripts/Set-RecordCreatorPersonSchema.ps1</c>): every user can READ it (the reader profile sits on every
/// business unit's default team), only the BFF application user(s) can create or update it — so a client create cannot
/// name someone else as its creator.</para>
///
/// <para><b>Who reads it.</b> <c>ProvisionProjectEndpoint</c>'s resume: <c>createdby</c> when that is a person,
/// otherwise this column; it refuses when neither is a usable person. It is read in its OWN query, never in
/// provisioning's Step 1 select, so a BFF deployed before the schema still provisions forward (only a resume that
/// needs the column reports it unreadable).</para>
///
/// <para><b>Placement (CLAUDE.md §10/§11).</b> A static holder of one column's name and its two write shapes, so the
/// one reader and the three writers cannot drift apart. No service, no interface, no DI registration.</para>
///
/// <para><b>The CHILD tables too (unified-access-control-r2 task 146 c1-r1; owner round 13 item 9, 2026-10-03).</b>
/// "Children the BFF creates as the application record the person who asked." F3 (owner round 10 item 7) lets the
/// person who created a secure record's child move it out of the secure record; for a child the BFF created app-only,
/// <c>createdby</c> is the application user, so without this column the creator branch could never admit anyone. The
/// same column, with the same field security, goes on every child table the BFF creates app-only
/// (<see cref="StampedChildTables"/>, created by <c>scripts/Set-ChildRecordCreatorPersonSchema.ps1</c>, pinned against it by
/// <c>ChildRecordCreatorPersonSchemaAgreementTests</c>). Every app-create writer that acts for a person stamps it through
/// the owner decision (<c>RecordOwnershipContext.RequestedBy</c> → <c>RecordOwnerResolution.CreatedByPerson</c>, written by
/// <c>RecordOwnerResolution.ApplyTo</c> / <c>StampCreatorOn</c>). Writers that act for nobody (inbound mail, background
/// jobs) leave it empty. <see cref="StampedTables"/> stays the three roots: task 133's schema script and its agreement test
/// pin exactly that set.</para>
/// </remarks>
public static class RecordCreatorPerson
{
    /// <summary>The lookup's logical name. The SDK writes address it by this name; the schema script creates it.</summary>
    /// <remarks>Task 146 c1-r1: spelled once, in <see cref="Spaarke.Dataverse.RecordCreatorPersonColumn"/>, which the shared
    /// create seams also write through.</remarks>
    public const string Column = Spaarke.Dataverse.RecordCreatorPersonColumn.LogicalName;

    /// <summary>The Web API read form of the lookup.</summary>
    public const string ValueColumn = "_sprk_createdbyperson_value";

    /// <summary>The table the lookup points at.</summary>
    public const string TargetEntity = Spaarke.Dataverse.RecordCreatorPersonColumn.TargetEntity;

    /// <summary>
    /// The lookup's single-valued navigation property — what a Web API write binds (<c>sprk_CreatedByPerson@odata.bind</c>).
    /// Dataverse names it after the lookup's schema name; read live 2026-10-03 on the roots
    /// (<c>RelationshipDefinitions(SchemaName='sprk_systemuser_sprk_matter_createdbyperson')</c> →
    /// <c>ReferencingEntityNavigationPropertyName = sprk_CreatedByPerson</c>), and the child schema script sets it explicitly.
    /// </summary>
    public const string NavigationProperty = Spaarke.Dataverse.RecordCreatorPersonColumn.NavigationProperty;

    /// <summary>The tables that carry the column — the three secure roots.</summary>
    public static readonly IReadOnlySet<string> StampedTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_project", "sprk_matter", "sprk_workassignment" };

    /// <summary>
    /// The CHILD tables that carry the column (task 146 c1-r1, owner round 13 item 9): every child or content table the BFF
    /// creates as the application — the census's routed and seam create tables (<c>RecordOwnerAssignmentCensusTests</c>
    /// pins that every one of them is here), each in the codified Secure Record Owner role set.
    /// </summary>
    public static readonly IReadOnlySet<string> StampedChildTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_document", "sprk_todo", "sprk_event", "sprk_eventlog", "sprk_communication", "sprk_communicationthread",
        "sprk_communicationattachment", "sprk_communicationparticipant", "sprk_emailreviewlog", "sprk_analysis",
        "sprk_analysisoutput", "sprk_emailartifact", "sprk_attachmentartifact", "sprk_fileversion", "sprk_invoice",
        "sprk_spendsignal", "sprk_spendsnapshot",
        // Task 147 r1 (owner round 28 item 1): the browser's memo and report-card creates are app-only too (G5), so they
        // record the person who asked. Added to scripts/Set-ChildRecordCreatorPersonSchema.ps1 in the same change; the
        // column lands in dev through that script's dry run / -Apply / -Verify (manual gate G147-5).
        "sprk_memo", "sprk_reportcard",
        // Task 147 r1 (owner round 28 item 2, E2): the secure-record ribbon's "New Budget" creates a budget app-only
        // through POST /api/v1/child-records/sprk_budget, so it records the person who asked too (same script, gate G147-5).
        "sprk_budget",
        // Task 147 r1c (E2, the live inventory of every main form): "New KPI Assessment" (matter, project and report card
        // forms) and "New Billing Event" (invoice form) create through the same route, so they record the person too
        // (same script, gate G147-5).
        "sprk_kpiassessment", "sprk_billingevent",
        // ebilling-r1 task 013: the invoice family's new secure children are created by the BFF as the application (intake,
        // approval, correction), so they record the person who asked, like the invoice and the line (same script).
        "sprk_invoicesubmission", "sprk_invoiceapproval", "sprk_externalidentifier", "sprk_invoicecorrection",
        // Ontology task 147 (D-135 Q27, #1777): a budget revision records the person whose decision commit caused it
        // (ReviseBudgetExecutor passes RequestedBy). The owner created the column on dev; the same script lists it, and
        // its relationship carries the maker's name form (`sprk_budgetrevision_CreatedByPerson_systemuser`).
        "sprk_budgetrevision",
        // Ontology task 142 (#1783 / D-135): a Decision Record records the deciding user (DecisionRecordWriter passes RequestedBy =
        // the confirming systemuser). The owner created the column on dev (field-secured; D-136's narrow profile lets the ontology
        // writer stamp it); the same script lists it, with SpaarkeMaster / OntologyPlatformSolution as its solution homes.
        "sprk_decisionrecord",
        // Ontology task 143 (#1783 / D-135): a Signal records the person who asked for it (SignalWriter passes
        // SignalWriteRequest.RequestedBy; every Signal raised today is job-raised and names nobody). The owner created the column
        // on dev (field-secured, D-136); the same script lists it, with SpaarkeMaster / OntologyPlatformSolution as its homes.
        "sprk_signal",
        // ebilling-r1 task 081 (procedure model 13, O-23): ProcedureService creates Procedures and their versions app-only for the
        // calling admin, so they record that person. 080 created the column; the script secures and verifies it (SpaarkeMaster).
        // Not in the Secure Record Owner role set (Procedures are not secure-record children):
        // RecordOwnerAssignmentCensusTests.StampedOutsideCodifiedChildren lists them as stamped outside it.
        "sprk_procedure", "sprk_procedureversion",
        // ebilling-r1 task 081 (080 hand-off; ontology F4-1, D-173): 080 created the column on the policy tables too. RuleSetService and
        // the Procedure copy-forward create them app-only for the calling admin, so they record that person; the script empty-checks,
        // secures and publishes both (SpaarkeMaster).
        "sprk_policy", "sprk_policyversion",
        // ebilling-r1 task 090 (UAC answer to 081 Q5): every table the BFF creates app-only for a person records that person. A rule set
        // is created app-only for the calling admin (RuleSetService's upload, ProcedureService's Procedure create: owner.ApplyTo), and a
        // Procedure assignment will be (no BFF writer creates one yet). 080 created both columns UNSECURED; the script empty-checks,
        // secures and publishes them like 081's four (SpaarkeMaster). Task 089a (model 5.2): both are codified Secure Record Owner
        // children now (a record-scoped rule set and an assignment are filed under their core record), so they left
        // StampedOutsideCodifiedChildren; sprk_procedure and sprk_procedureversion stay outside.
        "sprk_ruleset", "sprk_procedureassignment",
        // ebilling-r1 task 086 (procedure model 5.2, K6): StoredFileService creates every Stored File app-only and records the person who
        // asked (none for a contact uploader or a job). 088 created the column UNSECURED in SpaarkeMaster; the script empty-checks,
        // secures and verifies it, never creates it.
        "sprk_storedfile",
        // spaarke-intake-pipeline-r1 task 013: IntakeRunStore.CreateRunAsync creates the intake run (a child of its service request)
        // app-only and routes its owner through IRecordOwnershipResolver, so it records the person who asked when a door names one.
        // Added to scripts/Set-ChildRecordCreatorPersonSchema.ps1 in the same change (dry run / -Apply / -Verify on dev).
        "sprk_processingjob",
        // spaarke-data-onboarding-r1 task 048 (uac-r2 2026-12-08): OnboardingBatchCreateService creates an import batch app-only for the
        // calling operator and records them. 011's schema script created the column, secured with the same BFF-managed profile pair;
        // scripts/Set-ChildRecordCreatorPersonSchema.ps1 lists it (check only). Not a secure child: the census lists it as stamped
        // outside the codified set (RecordOwnerAssignmentCensusTests.StampedOutsideCodifiedChildren).
        "sprk_importbatch",
        // spaarke-ip-module-r1 task 037b (b1): IpWizardRunWriter creates the wizard run row (a child of its IP family) app-only
        // and routes its owner through IRecordOwnershipResolver with the starter as RequestedBy, so the row records who started
        // the run. scripts/Set-IpWizardRunSchema.ps1 creates the column with the table (SpaarkeMaster, the ebilling precedent);
        // scripts/Set-ChildRecordCreatorPersonSchema.ps1 lists it (secures, grants, verifies).
        "sprk_ipwizardrun",
        // spaarke-ip-module-r1 task 037b (b3a; owner approved, uac-r2 ruling): an IP right link records the person it was made for —
        // the caller of a link created through RecordCreationService (this c1-r1 path), and the run's requester for a link the run
        // job writes (IpWizardLinkWriter: RequestedBy from the run row). PROVENANCE ONLY (uac-r2 condition c): it is in
        // ProvenanceOnlyTables, so no reader, filter or notice uses it for access. scripts/Set-IpLinkSchema.ps1 creates the column
        // with the table (SpaarkeMaster); scripts/Set-ChildRecordCreatorPersonSchema.ps1 lists it (secures, grants, verifies).
        "sprk_iprightlink",
        // spaarke-ip-module-r1 task 063: the W3 renewal period writer (IpRenewalPeriodWriter) creates sprk_iprenewal rows app-only and routes
        // their owner through IRecordOwnershipResolver. It acts for nobody, so the column stays empty on its rows; it is listed because every
        // child table the BFF creates app-only carries it. PROVENANCE ONLY (uac-r2 ruling 1): it is in ProvenanceOnlyTables, so no reader,
        // filter or notice uses it for access. scripts/Set-IpRenewalSchema.ps1 creates the column with the table (SpaarkeMaster);
        // scripts/Set-ChildRecordCreatorPersonSchema.ps1 lists it (secures, grants, verifies).
        "sprk_iprenewal",
    };

    /// <summary>
    /// spaarke-ip-module-r1 task 037b (uac-r2 condition c): the stamped tables whose column is PROVENANCE ONLY — it records who a row was
    /// made for and is never evidence for access. A subset of <see cref="StampedChildTables"/>. Every access reader asks
    /// <see cref="IsTrustedForAccess"/>, never <see cref="IsStamped"/> (<c>CreatorPersonProvenanceOnlyGuardTests</c>).
    /// </summary>
    public static readonly IReadOnlySet<string> ProvenanceOnlyTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_iprightlink",
        // spaarke-ip-module-r1 task 063 (uac-r2 ruling 1, pass 1): a renewal period's creator person is provenance only. W3 leaves it
        // empty; nothing that writes it may make it access evidence (the F3 move out of a secure record, the people-targeting term).
        "sprk_iprenewal",
    };

    /// <summary>Whether <paramref name="entityLogicalName"/> carries the column: a secure root or a stamped child table.</summary>
    /// <remarks>The WRITE question (stamp it, protect it). An access reader asks <see cref="IsTrustedForAccess"/>.</remarks>
    public static bool IsStamped(string? entityLogicalName) =>
        entityLogicalName is not null
        && (StampedTables.Contains(entityLogicalName.Trim()) || StampedChildTables.Contains(entityLogicalName.Trim()));

    /// <summary>
    /// Whether the column on <paramref name="entityLogicalName"/> may decide access (#2273): the BFF stamps it (<see cref="IsStamped"/>,
    /// field-secured) and it is not provenance only (<see cref="ProvenanceOnlyTables"/>, uac-r2 condition c).
    /// </summary>
    public static bool IsTrustedForAccess(string? entityLogicalName) =>
        IsStamped(entityLogicalName) && !ProvenanceOnlyTables.Contains(entityLogicalName!.Trim());

    /// <summary>Binds <paramref name="systemUserId"/> on a Web API create payload (app-only creates through a PATCH/POST).</summary>
    public static void Bind(IDictionary<string, object?> fields, Guid systemUserId)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (systemUserId == Guid.Empty)
            throw new ArgumentException("The creator's systemuserid is required.", nameof(systemUserId));

        Spaarke.Dataverse.RecordCreatorPersonColumn.BindIfKnown(fields, systemUserId);
    }

    /// <summary>Stamps <paramref name="systemUserId"/> on an SDK create payload (app-only creates).</summary>
    public static void Stamp(Entity entity, Guid systemUserId)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (systemUserId == Guid.Empty)
            throw new ArgumentException("The creator's systemuserid is required.", nameof(systemUserId));

        entity[Column] = new EntityReference(TargetEntity, systemUserId);
    }

    /// <summary>The update payload that stamps <paramref name="systemUserId"/> on an existing row.</summary>
    public static Dictionary<string, object> UpdateFields(Guid systemUserId)
    {
        if (systemUserId == Guid.Empty)
            throw new ArgumentException("The creator's systemuserid is required.", nameof(systemUserId));

        return new Dictionary<string, object> { [Column] = new EntityReference(TargetEntity, systemUserId) };
    }

    /// <summary>
    /// Whether a caller-supplied create item names the column (any casing, padding, or its read form). The column is
    /// stamped by the server only; a client never chooses who created a record.
    /// </summary>
    public static bool IsNamedIn(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object
        && item.EnumerateObject().Any(p => NamesColumn(p.Name));

    /// <summary>Whether <paramref name="key"/> names the column or its read form. The rule lives in Spaarke.Dataverse ServerOwnedColumnRule (data-onboarding 015 step 4a).</summary>
    public static bool NamesColumn(string? key) =>
        Spaarke.Dataverse.Invariants.ServerOwnedColumnRule.NamesCreatorPersonColumn(key);
}
