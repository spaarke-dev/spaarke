// -----------------------------------------------------------------------------
// SecureRecordSetupProcedure.cs
//
// T256 (H7b) — the per-environment Secure Record setup, step by step: unified-access-control-r2 INCOMING-145 §2.2
// (S0–S9), its §4 item 2 (S10–S14, task 150's field security), its §6 topology checks (T2, T4) and the
// sprk_noaccessentry prerequisite (#1364) — plus S15–S18, the memberships of the contact identity-binding profiles
// (unified-access-control-r2 INCOMING-141 / task 141; T255), built exactly as S10/S11/S12/S14 — plus S19–S21 (ISS-020 / #1565):
// the standing-grant environment (S19 the Standing Grant Administrators profile and its lock on contact.sprk_standinggrant,
// S20 the BFF's application users as its members, S21 the sprk_noaccessentry role split unified-access-control-r2 task 154
// ships) — plus S22 (ISS-025 / #1803): the locks on contact.sprk_externalinvitedon and, once it ships,
// contact.sprk_externalinvitecodehash (its auditing and Advanced Find also off), VERIFIED ONLY — and (#2317) S19 also verifies the lock on the access level
// contact.sprk_accesspermissiongrant, and S22 the locks on the BFF-only columns sprk_externalinvitedemailhash,
// sprk_externalinvitedtenantid and sprk_externalaccessremovedon once they ship — plus S23: the BFF's runtime Dataverse identity (the managed identity's
// application user) holds the "Spaarke Ontology Service" role, and no team or interactive user does — plus S24 (#2605): the
// ontology writer's application user (its own managed identity, never a BFF identity) holds exactly that role and is the
// only member of the three ontology-writer field-security profiles; since task 267 (#2618) it sits ALONE in its own business
// unit "Spaarke Ontology Writer" (H10), whose default team holds no role and is in no field-security profile, and holds that
// unit's copy of the role — plus S25 (task 267, #2618): the customer unit's default team holds the customer-unit copy of
// "Spaarke Basic User", so it can own ordinary records (contacts included — Dataverse requires the owner to hold Read) —
// plus S26 (task 268; ebilling-r1 task 166, EB-D-200): the shipped lock on the invoice amounts and firm, VERIFIED ONLY —
// plus S27 (task 270; unified-access-control-r2 #2799): the shipped lock on the invoice family's core-record lookups and
// invoice links, and S28 (task 270; field-mapping task 054b): the shipped lock on the message-access columns, both VERIFIED
// ONLY (S26–S28 share CheckBffManagedColumnLockAsync) — plus S29 (ebilling-r1 DEF-059): the BFF's two application users hold
// "Spaarke Decision Record Reader" (Read on sprk_decisionrecord, nothing else), shipped in SpaarkeMaster 1.3.1.0; the role's
// one privilege and its holders are verified only, and only the user-to-role association is written — plus S30 (the External
// Collaborators unit and role; ExternalCollaboratorsSetup) and S31 (rules-engine-r1 Q-700-1): the memberless product content
// owner team and its role in the ROOT unit from config/product-content-owner-role.json (ProductContentOwnerTeamSetup; deferred,
// nothing written, where metadata lacks a declared table) — plus S32 (spaarke-data-onboarding-r1 task 041): the memberships of
// the three monitoring-flag profiles (MonitoringFlagProfilesSetup).
// Every step READS first and writes only what is missing, so a second run against a configured environment performs no
// write at all.
//
// THREE PHASES
//   1. Read and refuse. Everything that already exists is read and checked before anything is written: a refusal
//      (users in the unit, members on the team, a replica role, a privilege at the wrong depth, a stray field-security
//      writer on either lock, a root default team that reaches the unit by depth …) leaves the environment exactly as
//      it was found.
//   2. Write what is missing — or, on a dry run, only record what would be written. Order: S1 unit → S3 team → S4 role
//      → S5 grant → S6 strip (ALWAYS, after S5, even when S5 added nothing: creating a role injects ~9 platform
//      privileges and AddPrivilegesRole re-injects the SharePoint four — setup guide §5.4) → S7 assign → S8 contain →
//      S11 reader profile ↔ every default team but the ontology writer unit's → S12 writer profile ↔ the BFF's
//      application users → S16 identity-link reader profile ↔ every default team but the ontology writer unit's → S17
//      identity-link writer profile ↔ the BFF's application users → S20 standing-grant profile → S23 runtime role → S24
//      ontology writer role (its unit's copy) and profiles → S32 monitoring-flag profiles → S25 "Spaarke Basic User" on the customer unit's default team
//      → S29 "Spaarke Decision Record Reader" on the BFF's application users → S13 NULL flags → S31 product content owner
//      team, role and privileges, and LAST the root role on that team (the last write of H7b).
//   3. Verify (S9): re-read the end state; anything but the codified state is a refusal.
//
// IDENTITY-LINK WRITERS. The BFF writes contact.sprk_externalobjectid and systemuser.sprk_primarycontact app-only with
// its stamp managed identity (DataverseContactIdentityStore over the BFF's TokenCredential); the writer profile holds
// exactly H10's two BFF application users — the same set as the BFF-managed writer profile (S12) and as the shipped
// profile's description and UAC-r2's dev configuration — and nobody else (S17 refuses any other member).
//
// WHAT IT NEVER DOES: move a user (H10 moves the ontology writer into its own unit — task 267), remove a team member, a
// profile member or a team's role, re-parent a business unit, widen or narrow an existing privilege, or create a
// field-security profile or secure a column. The profiles, every column lock (S14, S18, S19, S22, S26–S28)
// and the deny-list table ship in SpaarkeMaster (H6); this procedure verifies them and adds only the memberships,
// which are data.
//
// CUSTOMER UNIT (T259 — ISS-010 / #1486, owner decision 2026-10-09; INCOMING-145 §6 T1/T3). Every user sits in the
// customer's own business unit (H10 created it and both BFF application users in it); the Secure Record unit is its
// SIBLING under the root and holds no user of any kind (S2). Phase 1 therefore also refuses, QuarantineRequired, a customer
// unit that is missing or not a direct child of the root (T1) and a BFF application user outside it (T3). Nothing here
// moves a user or re-parents a unit.
//
// NAMES. The business unit and the role come from config/secure-record-owner-role.json (the ONE file); the owner
// team's name is the BFF's compiled default (SecureRecordOwnerTeam.DefaultOwnerTeamName). Customer stamps run the BFF
// on its compiled defaults (scripts/canonical-secret-catalog/manifest.yaml sets neither SecureRecord__ key), and
// Spaarke.ArchTests SecureRecordOwnerRoleSetParityTests pins both facts.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>What one Secure Record setup works on.</summary>
/// <param name="Target">The environment and the identity that signs in to it.</param>
/// <param name="RoleSet">The codified set (embedded <c>config/secure-record-owner-role.json</c>).</param>
/// <param name="BffApplicationUserIds">The BFF's Dataverse application users H10 registered — the only writer-profile members.</param>
/// <param name="BffRuntimeApplicationUserId">S23: the Dataverse application user of the BFF's runtime identity, the user-assigned managed identity (InterStepState.SystemUserId); <see cref="Guid.Empty"/> = H10's output is missing.</param>
/// <param name="OntologyWriterApplicationUserId">S24 (#2605): the Dataverse application user of the stamp's ontology writer managed identity (InterStepState.OntologyWriterSystemUserId); <see cref="Guid.Empty"/> = H10 has not created it.</param>
/// <param name="CustomerBusinessUnitId">T259: the customer's business unit H10 created (InterStepState.CustomerBusinessUnitId).</param>
/// <param name="OntologyWriterBusinessUnitId">S24 (task 267, #2618): the ontology writer's own business unit H10 created (InterStepState.OntologyWriterBusinessUnitId); <see cref="Guid.Empty"/> = H10 has not recorded it.</param>
/// <param name="DryRun">Read everything, write nothing, return the plan.</param>
public sealed record SecureRecordSetupRequest(
    SecureRecordSetupTarget Target,
    SecureRecordOwnerRoleSet RoleSet,
    IReadOnlyList<Guid> BffApplicationUserIds,
    Guid BffRuntimeApplicationUserId,
    Guid OntologyWriterApplicationUserId,
    Guid CustomerBusinessUnitId,
    Guid OntologyWriterBusinessUnitId,
    bool DryRun)
{
    /// <summary>S32: the application (client) id of each expected application user (user id to application id), from the run.</summary>
    public IReadOnlyDictionary<Guid, Guid> ApplicationIds { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>S30: the External Collaborators unit and role (embedded <c>config/external-collaborator-role.json</c>).</summary>
    public ExternalCollaboratorRoleDefinition ExternalCollaboratorRole { get; init; } = ExternalCollaboratorRoleDefinition.Embedded;

    /// <summary>
    /// S30: the External Collaborators unit and role this RUN created (seeded from InterStepState by H7b, updated by the
    /// procedure the moment each create returns, copied back by H7b on every exit) — a resume finishes them instead of
    /// refusing them.
    /// </summary>
    public ExternalCollaboratorsRunRecord ExternalCollaboratorsCreated { get; init; } = new();

    /// <summary>S31: the product content owner team and role (embedded <c>config/product-content-owner-role.json</c>).</summary>
    public ProductContentOwnerRoleDefinition ProductContentOwnerRole { get; init; } = ProductContentOwnerRoleDefinition.Embedded;
}

/// <summary>
/// The configured objects, for the handler's gate evidence. <paramref name="Notes"/> are read-only observations that are
/// not writes (S22: an external-invite column that is not in the environment yet).
/// </summary>
public sealed record SecureRecordSetupState(
    Guid BusinessUnitId,
    Guid OwnerTeamId,
    Guid RoleId,
    int PrivilegeCount,
    IReadOnlyList<string> LockedTables,
    IReadOnlyList<string>? Notes = null)
{
    /// <summary>S31: the product content owner team and role — verified, or deferred (a declared table is not in metadata).</summary>
    public ProductContentOwnerSetupResult? ProductContentOwners { get; init; }
}

/// <summary>How a setup ended. <see cref="Actions"/> lists the writes performed (or, on a dry run, planned).</summary>
public abstract record SecureRecordSetupOutcome(IReadOnlyList<string> Actions)
{
    /// <summary>The environment is in the codified state (verified).</summary>
    public sealed record Applied(IReadOnlyList<string> Actions, SecureRecordSetupState State) : SecureRecordSetupOutcome(Actions);

    /// <summary>Dry run: nothing was written; <see cref="SecureRecordSetupOutcome.Actions"/> is the plan.</summary>
    public sealed record Planned(IReadOnlyList<string> Actions) : SecureRecordSetupOutcome(Actions);

    /// <summary>A step refused. <see cref="SecureRecordSetupOutcome.Actions"/> lists what was written before it.</summary>
    public sealed record Refused(IReadOnlyList<string> Actions, FailureClass Class, string RejectionCode, string Diagnostic)
        : SecureRecordSetupOutcome(Actions);
}

/// <summary>Runs the Secure Record setup against one environment through <see cref="ISecureRecordSetupDataverse"/>.</summary>
public sealed class SecureRecordSetupProcedure
{
    /// <summary>The named, non-default, memberless owner team (owner decision F9) — the BFF's <c>SecureRecordOwnerTeam.DefaultOwnerTeamName</c>.</summary>
    public const string OwnerTeamName = "Secure Record Owners";

    /// <summary>The platform role S8 removes from both teams of the unit — its display name, used in messages only.</summary>
    public const string SystemAdministratorRoleName = "System Administrator";

    /// <summary>
    /// The platform's role template id of the System Administrator role: the same in every environment and carried by each
    /// business unit's copy of the role. S8 and S9 match the role by this id, never by its display name, which an
    /// administrator can change or give to another role.
    /// </summary>
    public static readonly Guid SystemAdministratorRoleTemplateId = Guid.Parse("627090ff-40a3-4053-8790-584edc5be201");

    /// <summary>S10/S11: Read on the columns only the BFF writes; every business unit's default team is a member.</summary>
    public const string ReaderProfileName = "Spaarke BFF-Managed Field Readers";

    /// <summary>S10/S12: Read/Create/Update on those columns; the BFF's application users are its only members.</summary>
    public const string WriterProfileName = "Spaarke BFF-Managed Field Writers";

    /// <summary>The display name of <see cref="SystemAdministratorFieldSecurityProfileId"/> — for messages only; never matched.</summary>
    public const string SystemAdministratorProfileName = "System Administrator";

    /// <summary>
    /// S14/S18/S19/S22/S26–S28: the platform's own "System Administrator" field-security profile — a fixed ID in every environment,
    /// which Dataverse grants every secured column — the only profile besides a lock's writer excused from the other-writer
    /// rule (owner decision F4). Matched by ID, never by name (task 268 review: a look-alike name would be excused; the same ID
    /// as scripts/ebilling/Set-EbillingInvoiceMoneyFieldSecurity.ps1 <c>$SystemAdministratorProfileId</c>).
    /// </summary>
    public static readonly Guid SystemAdministratorFieldSecurityProfileId = Guid.Parse("572329c1-a042-4e22-be47-367c6374ea45");

    /// <summary>S13/S14: the secure flag only the BFF writes (task 150).</summary>
    public const string SecureFlagColumn = "sprk_issecure";

    /// <summary>
    /// S15/S16: Read on the contact identity-binding columns (INCOMING-141, task 141); every business unit's default team is
    /// a member, because a field-secured column is HIDDEN from anyone without Read (the Console reads both as the user).
    /// </summary>
    public const string IdentityLinkReaderProfileName = "Spaarke Identity Link Readers";

    /// <summary>
    /// S15/S17: Read/Create/Update on the binding columns; the BFF's application users are its only members — every binding
    /// and every systemuser→contact link is written by the BFF (DataverseContactIdentityStore, app-only).
    /// </summary>
    public const string IdentityLinkWriterProfileName = "Spaarke Identity Link Writers";

    /// <summary>
    /// S18: the field-secured binding columns, as (table, column). The uniqueness mirrors
    /// <c>contact.sprk_externalobjectidkey</c>, <c>systemuser.sprk_hometenantidkey</c> and
    /// <c>systemuser.sprk_homeobjectidkey</c> are deliberately NOT secured (Dataverse cannot key a secured column).
    /// Entries three to five are the ADR-028 A9 home-identity columns (spaarke-SPA-external-access-platform-r3 task 044);
    /// the last six are the identity plane and identity collision bookkeeping columns, which only the BFF writes
    /// (scripts/Set-ExternalAccessContactSecuritySchema.ps1).
    /// </summary>
    public static readonly IReadOnlyList<(string Table, string Column)> IdentityLinkColumns =
    [
        ("contact", "sprk_externalobjectid"),
        ("systemuser", "sprk_primarycontact"),
        ("contact", "sprk_externaltenantid"),
        ("systemuser", "sprk_hometenantid"),
        ("systemuser", "sprk_homeobjectid"),
        ("contact", "sprk_identityplane"),
        ("contact", "sprk_identitycollisionon"),
        ("contact", "sprk_identitycollisionoid"),
        ("contact", "sprk_identitycollisionplane"),
        ("contact", "sprk_identitycollisionreason"),
        ("contact", "sprk_identitycollisionparties"),
    ];

    /// <summary>S26 (ebilling-r1 task 166, owner decision EB-D-200): the table whose amounts and firm only the BFF sets.</summary>
    public const string InvoiceMoneyTable = "sprk_invoice";

    /// <summary>
    /// S26 (ebilling-r1 task 166, EB-D-200): the invoice columns that are field-secured, readable by everyone through
    /// <see cref="ReaderProfileName"/> and settable only by the BFF through <see cref="WriterProfileName"/> — the billed total,
    /// the five derived totals and the firm lookup (docs/data-model/sprk_invoice.md). Exactly the <c>$Columns</c> of
    /// scripts/ebilling/Set-EbillingInvoiceMoneyFieldSecurity.ps1 and the package's grants (InvoiceMoneyColumnLockPackagedTests).
    /// </summary>
    public static readonly IReadOnlyList<string> InvoiceMoneyColumns =
    [
        "sprk_totalamount",
        "sprk_approvedtotal",
        "sprk_feestotal",
        "sprk_expensestotal",
        "sprk_lineadjustmentstotal",
        "sprk_invoiceadjustmentstotal",
        "sprk_vendororg",
    ];

    /// <summary>S26: the remedy an incomplete invoice money lock names.</summary>
    internal const string InvoiceMoneyLockRemedy =
        "The published SpaarkeMaster 1.3.0.0 predates ebilling task 166 and H6 skips an installed version: import a " +
        "SpaarkeMaster release ABOVE 1.3.0.0 that carries task 166 (a new run, H6). Only where H7b has completed on this " +
        "environment before (the BFF-managed profiles have their members; on a stamp's first H7b run they do not, and the " +
        "script refuses) may the operator instead run scripts/ebilling/Set-EbillingInvoiceMoneyFieldSecurity.ps1 (apply, " +
        "then -Verify) with the owner's OK, then resume. Nothing was written.";

    /// <summary>
    /// S27 (task 270; unified-access-control-r2 #2799): the invoice family's core-record lookups and invoice links, as
    /// (table, column), that only the BFF application user writes — field-secured, readable by everyone through
    /// <see cref="ReaderProfileName"/>, settable only through <see cref="WriterProfileName"/>. Exactly
    /// scripts/common/InvoiceFamilyLockedColumns.psd1 (the ONE list, which InvoiceFamilyFieldLockGuardTests pins to the BFF's
    /// InvoiceFamilyLockedWrite.LockedColumns); BffManagedLinkColumnLockListTests pins this list to that file.
    /// </summary>
    public static readonly IReadOnlyList<(string Table, string Column)> InvoiceFamilyLinkColumns =
    [
        ("sprk_billingevent", "sprk_invoice"),
        ("sprk_billingevent", "sprk_matter"),
        ("sprk_billingevent", "sprk_project"),
        ("sprk_billingevent", "sprk_regardingworkassignment"),
        ("sprk_externalidentifier", "sprk_regardinginvoice"),
        ("sprk_externalidentifier", "sprk_regardingmatter"),
        ("sprk_externalidentifier", "sprk_regardingproject"),
        ("sprk_externalidentifier", "sprk_regardingworkassignment"),
        ("sprk_invoice", "sprk_matter"),
        ("sprk_invoice", "sprk_project"),
        ("sprk_invoice", "sprk_regardingworkassignment"),
        ("sprk_invoice", "sprk_supersedesinvoice"),
        ("sprk_invoiceapproval", "sprk_invoice"),
        ("sprk_invoiceapproval", "sprk_regardingmatter"),
        ("sprk_invoiceapproval", "sprk_regardingproject"),
        ("sprk_invoiceapproval", "sprk_regardingworkassignment"),
        ("sprk_invoicecorrection", "sprk_invoice"),
        ("sprk_invoicecorrection", "sprk_regardingmatter"),
        ("sprk_invoicecorrection", "sprk_regardingproject"),
        ("sprk_invoicecorrection", "sprk_regardingworkassignment"),
        ("sprk_invoicesubmission", "sprk_invoice"),
        ("sprk_invoicesubmission", "sprk_regardingmatter"),
        ("sprk_invoicesubmission", "sprk_regardingproject"),
        ("sprk_invoicesubmission", "sprk_regardingworkassignment"),
    ];

    /// <summary>S27: the remedy an incomplete invoice-family lock names.</summary>
    internal const string InvoiceFamilyLockRemedy =
        "SpaarkeMaster 1.3.1.0 and earlier do not carry the #2799 lock; 1.3.2.0 does (#2859): import SpaarkeMaster 1.3.2.0 " +
        "or later (a new run, H6). Only where H7b has completed on this " +
        "environment before (the BFF-managed profiles have their members; on a stamp's first H7b run they do not, and the " +
        "script refuses) may the operator instead run scripts/Set-InvoiceFamilyFieldSecurity.ps1 (dry run, then " +
        "-BffWritesInvoiceFamilyLinksAsApp -Apply, then -Verify) with the owner's OK, then resume. Nothing was written.";

    /// <summary>
    /// S28 (task 270; field-mapping-server-write-path-r1 tasks 054b, 056b; spaarkeai-word-add-in-r1 task 154): the nine
    /// message-access columns that decide who may read a message (or, for the three private-context references, where its
    /// participants see it; for the document-filing retry marker, whether the email documents of that communication are shown to
    /// external callers: while it is set CommunicationOpenThreadGate hides them), as (table,
    /// column) — field-secured with the BFF-managed Readers/Writers grants in SpaarkeMaster: the first four from 1.3.1.0, the
    /// direct recipient and the three private-context references from 1.3.6.0 (#3729), which also creates those four columns,
    /// and the retry marker from 1.3.7.0, which also creates that column. S28 requires every one: an absent column or an
    /// incomplete lock refuses. Exactly scripts/Set-ThreadFlagFieldSecurity.ps1's
    /// $Targets; BffManagedLinkColumnLockListTests pins this list to the script and the package. Whether the Direct-message
    /// feature is on is a separate matter: the DirectMessage:* settings, which H9 writes only after H7b and H7c completed in the
    /// run (deployment guide §7.4).
    /// </summary>
    public static readonly IReadOnlyList<(string Table, string Column)> MessageAccessColumns =
    [
        ("sprk_communicationthread", "sprk_threadtype"),
        ("sprk_communicationthread", "sprk_isdefaultthread"),
        ("sprk_communication", "sprk_sentby"),
        ("sprk_communication", "sprk_communicationthread"),
        ("sprk_communication", "sprk_directrecipient"),
        ("sprk_communication", "sprk_privatecontextmatter"),
        ("sprk_communication", "sprk_privatecontextproject"),
        ("sprk_communication", "sprk_privatecontextworkassignment"),
        ("sprk_communication", "sprk_documentfilingpending"),
    ];

    /// <summary>
    /// S28: the remedy an absent message-access column or an incomplete lock names. Never "start a new run": H6's key is
    /// per customer and package type, so a resume never re-imports, and a new run for a half-built customer is refused by
    /// the operator rule (H8 would create a second container). The shape follows <see cref="StandingGrantLocksRemedy"/>.
    /// </summary>
    internal const string MessageAccessLockRemedy =
        "SpaarkeMaster creates and locks eight of the nine message-access columns from 1.3.6.0 (#3729; the first four from " +
        "1.3.1.0) and the ninth, the document-filing retry marker sprk_communication.sprk_documentfilingpending, from " +
        "1.3.7.0. " +
        "A run imports at H6 the release the published dataverse-solutions-latest.json names, and a resume does not re-run a " +
        "completed H6. So: (1) this environment holds SpaarkeMaster older than 1.3.7.0 (older than 1.3.6.0 for the other " +
        "eight): once 1.3.7.0 or later is published, " +
        "import it by hand with " + SpaarkeMasterImportScript + " -EnvironmentUrl <org> -PackageType managed with the " +
        "owner's OK, then RESUME this run (or, where this Worker's procedure 15 was deployed before that release is " +
        "published, roll the Worker back below procedure 15 until it is published, then RESUME this run); (2) it already " +
        "holds 1.3.7.0 or later: an unmanaged layer overrides the shipped " +
        "lock (H6 skips an import at the installed version): with the owner's OK remove that layer (maker portal: the column's " +
        "and the two BFF-managed field security profiles' Solution layers > remove the active customization), or, only where " +
        "H7b has completed on this environment before (on a stamp's first H7b run the profiles have no members and the script " +
        "refuses), run scripts/Set-ThreadFlagFieldSecurity.ps1 -SolutionUniqueName SpaarkeMaster (dry run, then -Apply, then " +
        "-Verify); then RESUME this run. Do not start a new run for this customer. Nothing was written.";

    /// <summary>
    /// S19/S20 (ISS-020 / #1565): the profile whose membership lets an identity READ the field-secured
    /// <c>contact.sprk_standinggrant</c>. Without Read the platform silently strips the column from the BFF's app-only
    /// retrieve and every contact reads as "no standing grant" (teams-app-r1 notes/050-standing-grant-field-schema.md §5.4;
    /// <c>SubjectStandingGrantReader</c> fails closed with a WARNING). The BFF's application users are members; the
    /// profile grants Create/Read/Update and its other members (grant-privileged administrators) are an operator decision.
    /// </summary>
    public const string StandingGrantProfileName = "Standing Grant Administrators";

    /// <summary>S19: the standing-grant flag's table.</summary>
    public const string StandingGrantTable = "contact";

    /// <summary>S19: the standing-grant flag's column.</summary>
    public const string StandingGrantColumn = "sprk_standinggrant";

    /// <summary>
    /// S23: the role (shipped in SpaarkeMaster, copied into every business unit) the BFF's runtime identity needs to read the
    /// ontology tables. Only application users may hold it: no team and no interactive user.
    /// </summary>
    public const string OntologyServiceRoleName = "Spaarke Ontology Service";

    /// <summary>
    /// S29 (ebilling-r1 DEF-059): the role (shipped in SpaarkeMaster 1.3.1.0, copied into every unit) that gives the BFF's two
    /// application users organization-wide Read on <c>sprk_decisionrecord</c> and nothing else. Only those two users may hold it
    /// (never a person, a team, or another application user such as the ontology writer); it is assigned beside System
    /// Administrator, which is never removed.
    /// </summary>
    public const string DecisionRecordReaderRoleName = "Spaarke Decision Record Reader";

    /// <summary>S29: the one privilege the reader role holds (the role file and the role-privilege expectations pin the same).</summary>
    public const string DecisionRecordReaderPrivilege = "prvReadsprk_DecisionRecord";

    /// <summary>S29: the depth it holds it at.</summary>
    public const string DecisionRecordReaderPrivilegeDepth = "Global";

    /// <summary>S29: the SpaarkeMaster release that first ships the reader role.</summary>
    public const string DecisionRecordReaderRoleMinimumRelease = "1.3.1.0";

    /// <summary>
    /// S29: the privileges the PLATFORM adds to a Spaarke role, which the exact-set check tolerates and reports on the
    /// "Spaarke Decision Record Reader" root role at any depth (they are never required, never stripped here, and any other
    /// privilege is still drift). Source: ebilling-r1 notes/120-billing-admin-role.md ("Platform defaults on the role" —
    /// Dataverse puts the 5 plugin-metadata reads on every role it creates; <c>AddPrivilegesRole</c> re-injects the SharePoint
    /// four, docs/guides/SECURE-PROJECT-ENVIRONMENT-SETUP.md section 5.4) and the same 9 names pinned in
    /// scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 (<c>$PlatformDefaults</c>). The four SharePoint privileges were
    /// observed on the managed stamp ACME after a SpaarkeMaster 1.3.2.1 import (all Global).
    /// </summary>
    public static readonly IReadOnlyList<string> DecisionRecordReaderPlatformAddedPrivileges =
    [
        "prvReadPluginAssembly",
        "prvReadPluginType",
        "prvReadSdkMessage",
        "prvReadSdkMessageProcessingStep",
        "prvReadSdkMessageProcessingStepImage",
        "prvCreateSharePointData",
        "prvReadSharePointData",
        "prvWriteSharePointData",
        "prvReadSharePointDocument",
    ];

    /// <summary>
    /// Task 267 (#2618): the business unit the ontology writer's application user lives in, ALONE — a direct child of the
    /// root, neither the customer's unit nor the Secure Record unit. H10 creates it (and refuses a customer name that
    /// resolves to it); S24 checks it by id. Its default team holds no role and is in no field-security profile, so the
    /// writer inherits nothing (FR-21). Defined here, once.
    /// </summary>
    public const string OntologyWriterBusinessUnitName = "Spaarke Ontology Writer";

    /// <summary>
    /// #3780 (owner decision OQ-1 (a), 2026-12-06; unified-access-control-r2 task 191d): the business unit every systemuser
    /// flagged <c>sprk_isexternal = true</c> lives in. Its default team holds NO field-security profile, reader or writer —
    /// the same rule as the <see cref="OntologyWriterBusinessUnitName"/> unit's team: S11/S16 skip it, the verify does not
    /// demand it, and S24 refuses it in any profile. Most stamps have no such unit (nothing changes then). The name is
    /// <c>businessUnit.name</c> in <c>config/external-collaborator-role.json</c> (the BFF's
    /// <c>ExternalCollaboratorPlacement.BusinessUnitName</c>); pinned to both by ExternalCollaboratorsBusinessUnitPinTests.
    /// </summary>
    public const string ExternalCollaboratorsBusinessUnitName = "External Collaborators";

    /// <summary>
    /// S25 (task 267, #2618): the role (shipped in SpaarkeMaster, copied into every unit) the customer unit's default team
    /// holds so it can own ordinary records — Dataverse requires an owner to hold Read on the table. It IS H11's default
    /// guest role (one literal): every customer user already holds it, so the team's members gain nothing new.
    /// </summary>
    public const string BasicUserRoleName = UserProvisioning.H11UserProvisioningOptions.DefaultGuestSecurityRoleName;

    /// <summary>
    /// S24 (#2605): one of the three ontology-writer field-security profiles. Ships in SpaarkeMaster; its only member is the
    /// ontology writer's application user.
    /// </summary>
    public const string OntologyWriterFieldWritersProfileName = "Spaarke Ontology Writer Field Writers";

    /// <summary>
    /// S24 (#2605): the second ontology-writer field-security profile. Ships in SpaarkeMaster (first published in 1.3.0.0); its
    /// only member is the ontology writer's application user.
    /// </summary>
    public const string OntologyWriterFirmReasonProfileName = "Spaarke Ontology Writer Firm Reason Writers";

    /// <summary>
    /// S24: the ontology-writer field-security profile for four status columns of an IP right (spaarke-ip-module-r1 DEF-40).
    /// Ships in SpaarkeMaster, first in 1.5.0.0; its only member is the ontology writer's application user.
    /// It may ship without permission rows: S24 checks membership, never the rows.
    /// </summary>
    public const string OntologyWriterIpRightProfileName = "Spaarke Ontology Writer IP Right Writers";

    /// <summary>S24: the ontology-writer profiles, in the order they are checked and written.</summary>
    public static readonly IReadOnlyList<string> OntologyWriterProfileNames =
        [OntologyWriterFieldWritersProfileName, OntologyWriterFirmReasonProfileName, OntologyWriterIpRightProfileName];

    /// <summary>S21: the table whose reads task 154 (owner decision O2) restricts to access administrators.</summary>
    public const string NoAccessEntryTable = "sprk_noaccessentry";

    /// <summary>S21: the role (in the ROOT unit, shipped in SpaarkeMaster) that reads and authors No Access entries.</summary>
    public const string AccessAdministratorRoleName = "Spaarke Access Administrator";

    /// <summary>S21: the role (in the ROOT unit) that must hold NO Read on <see cref="NoAccessEntryTable"/>.</summary>
    public const string CoreUserRoleName = "Spaarke Core User";

    /// <summary>S22 (ISS-025 / #1803): the table of both external-invite columns.</summary>
    public const string InviteTable = "contact";

    /// <summary>
    /// S22: the pending-invite marker (unified-access-control-r2 task 184). Ships in SpaarkeMaster 1.2.2.0 — absent is a
    /// failure. Readers 4/0/0, Writers 4/4/4 (<c>scripts/Set-ExternalInviteMarkerSchema.ps1 -Verify</c>).
    /// </summary>
    public const string InviteMarkerColumn = "sprk_externalinvitedon";

    /// <summary>
    /// S22: the invite-code hash (unified-access-control-r2 task 185). NOT in SpaarkeMaster 1.2.2.0 — absent is the expected
    /// state and is recorded, not failed. Readers no access, Writers 4/4/4
    /// (<c>scripts/Set-ExternalInviteCodeHashSchema.ps1 -Verify</c>).
    /// </summary>
    public const string InviteCodeHashColumn = "sprk_externalinvitecodehash";

    /// <summary>
    /// S19 (#2317): the access level on the standing-grant table. Secured with the standing-grant lock: Standing Grant
    /// Administrators 4/4/4, BFF-Managed Field Readers 4/0/0, BFF-Managed Field Writers 4/0/4; nobody else may create or
    /// update it (<c>scripts/Set-ExternalAccessContactSecuritySchema.ps1 -Verify</c>).
    /// </summary>
    public const string AccessLevelColumn = "sprk_accesspermissiongrant";

    /// <summary>
    /// S22 (#2317): a BFF-only column — the invited email's hash. Absent is the expected state until the SpaarkeMaster release
    /// that carries it (recorded, not failed). Present: secured; Writers 4/4/4; no other profile may read, create or update it.
    /// </summary>
    public const string InvitedEmailHashColumn = "sprk_externalinvitedemailhash";

    /// <summary>S22 (#2317): a BFF-only column — the invited tenant id. Same lock and absence rule as <see cref="InvitedEmailHashColumn"/>.</summary>
    public const string InvitedTenantIdColumn = "sprk_externalinvitedtenantid";

    /// <summary>
    /// S22 (#2317): when a person's external access was removed. Absent is the expected state until the SpaarkeMaster release
    /// that carries it. Present: secured; Readers 4/0/0; Writers 4/4/4; nobody else may create or update it.
    /// </summary>
    public const string AccessRemovedOnColumn = "sprk_externalaccessremovedon";

    /// <summary>
    /// S18/S19 (#2317): the first SpaarkeMaster release that secures the identity plane, collision and access-level columns
    /// with the locks S18 and S19 verify. An environment on an earlier release is refused until it carries them.
    /// </summary>
    public const string ContactLocksMinimumSpaarkeMasterVersion = "1.2.4.0";

    /// <summary>S18/S19 (#2317): the script that applies those locks to an existing environment (<c>-Apply</c>, then <c>-Verify</c>).</summary>
    public const string ContactSecuritySchemaScript = "scripts/Set-ExternalAccessContactSecuritySchema.ps1";

    /// <summary>S19 (ISS-020): the first SpaarkeMaster release that ships the standing-grant field and its profile.</summary>
    public const string StandingGrantMinimumSpaarkeMasterVersion = "1.2.0.0";

    /// <summary>
    /// The remedy an incomplete contact lock names. A new run imports the release at H6; a resume does not re-run a
    /// completed H6, so an environment already past it applies the locks with the script, then resumes. C5: -Verify is not
    /// run before the resume: its standing-grant step needs the BFF's direct Standing Grant Administrators membership, which
    /// H7b itself adds (S20) after it re-checks the locks. -Verify runs after H7b completes, before the BFF deploy.
    /// </summary>
    internal static string LocksRemedy(string minimumVersion) =>
        "It requires SpaarkeMaster " + minimumVersion + " or later: a new run imports it at H6 once it is published; in an " +
        "environment already past H6 (a resume does not re-run a completed H6) run " + ContactSecuritySchemaScript +
        " -Apply, then resume. H7b re-checks the locks itself and adds the BFF to Standing Grant Administrators. Run " +
        "-Verify (exit 0) after H7b completes, before the BFF deploy. Nothing was written.";

    /// <summary>S18/S19: the remedy an incomplete contact lock names.</summary>
    private static readonly string ContactLocksRemedy = LocksRemedy(ContactLocksMinimumSpaarkeMasterVersion);

    /// <summary>
    /// S19: the script that imports a SpaarkeMaster release by hand. The standing-grant field and its profile ship only in
    /// the package; <see cref="ContactSecuritySchemaScript"/> never writes either, so it is not this lock's remedy.
    /// </summary>
    public const string SpaarkeMasterImportScript = "scripts/solution-authoring/Import-SpaarkeMasterPackage.ps1";

    /// <summary>
    /// S19: the remedy an incomplete standing-grant lock names. A new run imports the release at H6; an environment already
    /// past H6 imports it by hand with <see cref="SpaarkeMasterImportScript"/>, then resumes.
    /// </summary>
    private static readonly string StandingGrantLocksRemedy =
        "It requires SpaarkeMaster " + StandingGrantMinimumSpaarkeMasterVersion + " or later: a new run imports it at H6; in " +
        "an environment already past H6 (a resume does not re-run a completed H6), import it by hand with " +
        SpaarkeMasterImportScript + " -EnvironmentUrl <org> -PackageType managed, then resume. Nothing was written.";

    /// <summary>S22 (#2317): the BFF-only columns, checked as <see cref="InviteCodeHashColumn"/> is.</summary>
    public static readonly IReadOnlyList<string> BffOnlyColumns = [InvitedEmailHashColumn, InvitedTenantIdColumn];

    /// <summary>The depth the codified set grants.</summary>
    public const string BasicDepth = "Basic";

    /// <summary>Field-permission value for "allowed".</summary>
    public const int FieldPermissionAllowed = 4;

    /// <summary>How many offending principals a refusal names.</summary>
    internal const int NamedPrincipalLimit = 5;

    /// <summary>S13 page size.</summary>
    internal const int NullRowPageSize = 500;

    internal const string OwnerTeamDescription =
        "Owns every secure project, matter and work assignment (and the children filed to them). MUST have no members. " +
        "Not the business unit's default team. Created by provisioning (H7b).";

    internal const string RoleDescription =
        "Least-privilege role for the Secure Record OWNER team. Exists only so that team can be an assignment target for " +
        "secure records and the children filed to them (config/secure-record-owner-role.json). MUST NOT be granted to any " +
        "user or any other team. Created by provisioning (H7b).";

    private readonly ISecureRecordSetupDataverse _dataverse;
    private readonly ILogger _logger;

    /// <summary>Creates the procedure over the Dataverse seam.</summary>
    public SecureRecordSetupProcedure(ISecureRecordSetupDataverse dataverse, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        _dataverse = dataverse;
        _logger = logger;
    }

    /// <summary>
    /// Runs every step. Returns <see cref="SecureRecordSetupOutcome.Applied"/>, <see cref="SecureRecordSetupOutcome.Planned"/>
    /// (dry run) or <see cref="SecureRecordSetupOutcome.Refused"/>; throws <see cref="SecureRecordSetupDataverseException"/>
    /// for a Dataverse fault and lets cancellation propagate.
    /// </summary>
    public async Task<SecureRecordSetupOutcome> RunAsync(SecureRecordSetupRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var t = request.Target;
        var set = request.RoleSet;
        var dryRun = request.DryRun;
        var dv = _dataverse;
        var actions = new List<string>();
        var notes = new List<string>();

        SecureRecordSetupOutcome Refuse(FailureClass failureClass, string code, string diagnostic)
        {
            _logger.LogWarning("H7b refused: {Code} — {Diagnostic}", code, diagnostic);
            return new SecureRecordSetupOutcome.Refused(actions.ToArray(), failureClass, code,
                (dryRun ? "(dry run) " : string.Empty) + diagnostic);
        }

        async Task Write(string description, Func<Task> write)
        {
            actions.Add(description);
            if (!dryRun)
            {
                await write().ConfigureAwait(false);
            }
        }

        // ============================ PHASE 1 — read and refuse (no writes) ============================

        // P0 — sprk_noaccessentry (#1364). Without it the BFF's deny-list reader fails closed on every read.
        var probe = await dv.ProbeNoAccessEntryAsync(t, ct).ConfigureAwait(false);
        if (!probe.Present)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.NoAccessEntryMissing,
                $"The environment has no readable sprk_noaccessentry table with the columns the BFF's deny-list reader selects " +
                $"({probe.Detail}). The BFF would deny every read there, so it is not deployed (H9 waits for H7b). The table " +
                "ships in SpaarkeMaster 1.2.0.0 and later: import that package (H6), then resume. Nothing was written.");
        }

        // S0 — org setting. Org-wide, an operator decision: never flipped here.
        if (await dv.ReadShareToPreviousOwnerOnAssignAsync(t, ct).ConfigureAwait(false))
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OrgShareToPreviousOwnerOn,
                "organization.sharetopreviousowneronassign is true: every assignment of a record into the Secure Record " +
                "Owners team would share it back to its previous owner. It is an org-wide setting and an operator decision " +
                "(setup guide §4.1); turn it off, then resume. Nothing was written.");
        }

        var roots = await dv.FindRootBusinessUnitsAsync(t, ct).ConfigureAwait(false);
        if (roots.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RootBusinessUnitUnresolved,
                $"The environment reports {roots.Count} root business units (expected exactly one). Nothing was written.");
        }
        var root = roots[0];

        // T259 §6 T1 — the customer's own unit (H10): it exists and is a DIRECT child of the root, a sibling of the Secure
        // Record unit. Under any other unit (or as the root) Deep depth there could reach the secure unit.
        var customerUnit = await dv.GetBusinessUnitAsync(t, request.CustomerBusinessUnitId, ct).ConfigureAwait(false);
        if (customerUnit is null)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.CustomerBusinessUnitMissing,
                $"The customer's business unit {request.CustomerBusinessUnitId} (recorded by H10) does not exist. H10 created it " +
                "and the BFF's application users in it; find out what removed it (an owner decision) before anything is " +
                "configured. Nothing was written.");
        }
        if (customerUnit.ParentId != root.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.CustomerBusinessUnitWrongParent,
                $"The customer's business unit '{customerUnit.Name}' ({customerUnit.Id}) has parent " +
                $"{customerUnit.ParentId?.ToString() ?? "(none — it is the root)"}, not the root unit {root.Id}. It must be a " +
                "DIRECT child of the root, a sibling of the Secure Record unit (INCOMING-145 §6 T1). Re-parenting a unit is " +
                "an owner decision. Nothing was written.");
        }

        // T259 §6 T3 — both BFF application users are in the customer's unit (never the root, never the secure unit).
        var appUserUnits = new Dictionary<Guid, Guid?>();
        foreach (var appUser in request.BffApplicationUserIds.Distinct())
        {
            var appUserUnit = await dv.GetUserBusinessUnitAsync(t, appUser, ct).ConfigureAwait(false);
            appUserUnits[appUser] = appUserUnit;
            if (appUserUnit != customerUnit.Id)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.AppUserOutsideCustomerBusinessUnit,
                    $"BFF application user {appUser} is in business unit {appUserUnit?.ToString() ?? "(no such user)"}, not the " +
                    $"customer's unit '{customerUnit.Name}' ({customerUnit.Id}) (INCOMING-145 §6 T3). Moving it strips its " +
                    "roles — an owner decision. Nothing was written.");
            }
        }

        // S23 (read half) — the BFF's runtime identity must hold "Spaarke Ontology Service"; no team and no interactive user may.
        // Dataverse only assigns the copy that belongs to the USER's business unit, so the copy is resolved by the user's own
        // unit (T3's reading when the user is one of the checked application users — no second query) and that unit must be
        // the customer's. Every refusal here is before any write.
        var runtimeUser = request.BffRuntimeApplicationUserId;
        if (runtimeUser == Guid.Empty)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyServiceRoleUnresolved,
                $"The BFF's runtime Dataverse user (H10's systemUserId, the managed identity's application user) is not known: " +
                $"H10 output missing, so '{OntologyServiceRoleName}' cannot be assigned. Nothing was written.");
        }
        if (!appUserUnits.TryGetValue(runtimeUser, out var runtimeUserUnit))
        {
            runtimeUserUnit = await dv.GetUserBusinessUnitAsync(t, runtimeUser, ct).ConfigureAwait(false);
        }
        if (runtimeUserUnit != customerUnit.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyServiceRoleUserOutsideCustomerBusinessUnit,
                $"The BFF's runtime Dataverse user {runtimeUser} is in business unit {runtimeUserUnit?.ToString() ?? "(no such user)"}, " +
                $"not the customer's business unit {customerUnit.Id}; '{OntologyServiceRoleName}' is assigned from the user's own " +
                "unit and H10 puts the user in the customer's unit. Moving a user strips its roles - an owner decision. " +
                "Nothing was written.");
        }
        var ontologyRoles = await dv.FindRolesAsync(t, OntologyServiceRoleName, customerUnit.Id, ct).ConfigureAwait(false);
        if (ontologyRoles.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyServiceRoleUnresolved,
                $"Business unit '{customerUnit.Name}' ({customerUnit.Id}) has {ontologyRoles.Count} roles named " +
                $"'{OntologyServiceRoleName}' (expected exactly one). It ships in SpaarkeMaster: import SpaarkeMaster (H6), then " +
                "resume. Nothing was written.");
        }
        var ontologyRoleId = ontologyRoles[0].Id;
        var ontologyHolderProblems = new List<string>();
        foreach (var copy in await dv.FindRoleCopiesAsync(t, OntologyServiceRoleName, ct).ConfigureAwait(false))
        {
            var holderTeams = await dv.ListRoleTeamHoldersAsync(t, copy.Id, ct).ConfigureAwait(false);
            if (holderTeams.Count > 0)
            {
                ontologyHolderProblems.Add($"teams [{Ids(holderTeams)}] hold the copy {copy.Id}");
            }
            var interactive = (await dv.ListRoleUsersAsync(t, copy.Id, ct).ConfigureAwait(false))
                .Where(u => u.ApplicationId is null)
                .Select(u => u.UserId)
                .ToArray();
            if (interactive.Length > 0)
            {
                ontologyHolderProblems.Add($"interactive users [{Ids(interactive)}] hold the copy {copy.Id}");
            }
        }
        if (ontologyHolderProblems.Count > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyServiceRoleHumanOrTeamHolder,
                $"'{OntologyServiceRoleName}' may be held by application users only, but " +
                string.Join("; ", ontologyHolderProblems) +
                ". Who holds the role is an operator decision; nothing is removed here. Nothing was written.");
        }
        var runtimeUserRoles = await dv.ListUserRolesAsync(t, runtimeUser, ct).ConfigureAwait(false);

        // S24 (read half, #2605) — the ontology writer's application user (H10's ontologyWriterSystemUserId) holds exactly the
        // copy of "Spaarke Ontology Service" in its OWN unit (task 267) and is the ONLY member of the three ontology-writer
        // profiles. It is its own identity, never a BFF identity (those hold System Administrator — FR-21), so it may hold no
        // other role. Every refusal here is before any write; nothing is ever removed from the writer or from a profile.
        var writerUser = request.OntologyWriterApplicationUserId;
        if (writerUser == Guid.Empty)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyWriterUnresolved,
                "The ontology writer's Dataverse application user (H10's ontologyWriterSystemUserId) is not known. H10 creates it; " +
                "a run whose H10 completed before the writer existed (task 266) never did - start a new run. Nothing was written.");
        }
        if (writerUser == runtimeUser || request.BffApplicationUserIds.Contains(writerUser))
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterIsBffIdentity,
                $"The ontology writer's application user {writerUser} is one of the BFF's own application users, which hold " +
                $"System Administrator. The writer must be its own identity holding only '{OntologyServiceRoleName}' (FR-21). " +
                "Nothing was written.");
        }
        // Task 267 (#2618) — the writer's OWN unit, by id: it exists, is a DIRECT child of the root, is not the customer's
        // unit (the Secure Record unit is compared once S1 resolves it, below), holds the writer and nobody else, and its
        // default team is resolvable. The writer inherits nothing from the customer unit's default team (S25 gives that team
        // a role) because it is not in that unit.
        if (request.OntologyWriterBusinessUnitId == Guid.Empty)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitUnresolved,
                $"The ontology writer's business unit (H10's ontologyWriterBusinessUnitId, '{OntologyWriterBusinessUnitName}') is " +
                "not known. H10 creates it and moves the writer there; a run whose H10 completed before task 267 never recorded " +
                "it, and a resume does not re-run a completed H10 - start a new run. Nothing was written.");
        }
        var writerBusinessUnit = await dv.GetBusinessUnitAsync(t, request.OntologyWriterBusinessUnitId, ct).ConfigureAwait(false);
        if (writerBusinessUnit is null)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitMissing,
                $"The ontology writer's business unit {request.OntologyWriterBusinessUnitId} (recorded by H10) does not exist. " +
                "H10 created it and placed the writer in it; find out what removed it (an owner decision) before anything is " +
                "configured. Nothing was written.");
        }
        if (writerBusinessUnit.ParentId != root.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitWrongParent,
                $"The ontology writer's business unit '{writerBusinessUnit.Name}' ({writerBusinessUnit.Id}) has parent " +
                $"{writerBusinessUnit.ParentId?.ToString() ?? "(none — it is the root)"}, not the root unit {root.Id}. It must be " +
                "a DIRECT child of the root. Re-parenting a unit is an owner decision. Nothing was written.");
        }
        if (writerBusinessUnit.Id == customerUnit.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitIsReserved,
                $"The ontology writer's business unit {writerBusinessUnit.Id} is the customer's own unit. The writer must be alone " +
                "in its own unit so it inherits nothing from the customer unit's default team (#2618). H10 moves it; nothing is " +
                "moved here. Nothing was written.");
        }
        var writerUnit = await dv.GetUserBusinessUnitAsync(t, writerUser, ct).ConfigureAwait(false);
        if (writerUnit != writerBusinessUnit.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterOutsideItsBusinessUnit,
                $"The ontology writer's application user {writerUser} is in business unit {writerUnit?.ToString() ?? "(no such user)"}, " +
                $"not its own unit '{writerBusinessUnit.Name}' ({writerBusinessUnit.Id}); '{OntologyServiceRoleName}' is assigned " +
                "from the user's own unit and H10 puts the writer in its own unit. Moving a user strips its roles - H10 moves the " +
                "writer, H7b never does. Nothing was written.");
        }
        var writerUnitUsers = (await dv.ListBusinessUnitUsersAsync(t, writerBusinessUnit.Id, NamedPrincipalLimit + 1, ct)
                .ConfigureAwait(false))
            .Where(u => u != writerUser).ToArray();
        if (writerUnitUsers.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitHasOtherUsers,
                $"The ontology writer's business unit '{writerBusinessUnit.Name}' ({writerBusinessUnit.Id}) holds systemusers other " +
                $"than the writer ({Ids(writerUnitUsers)}). The unit is the writer's alone; moving users is an owner decision. " +
                "Nothing was written.");
        }
        var writerDefaultTeams = await dv.FindDefaultTeamsAsync(t, writerBusinessUnit.Id, ct).ConfigureAwait(false);
        if (writerDefaultTeams.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitUnresolved,
                $"The ontology writer's business unit {writerBusinessUnit.Id} reports {writerDefaultTeams.Count} default teams " +
                "(expected one). Nothing was written.");
        }
        var writerDefaultTeam = writerDefaultTeams[0];
        var writerRoleCopies = await dv.FindRolesAsync(t, OntologyServiceRoleName, writerBusinessUnit.Id, ct).ConfigureAwait(false);
        if (writerRoleCopies.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyWriterRoleUnresolved,
                $"The ontology writer's business unit '{writerBusinessUnit.Name}' ({writerBusinessUnit.Id}) has " +
                $"{writerRoleCopies.Count} roles named '{OntologyServiceRoleName}' (expected exactly one). Dataverse copies the " +
                "root role into a new unit asynchronously: resume shortly. If it persists, import SpaarkeMaster (H6), then " +
                "resume. Nothing was written.");
        }
        var writerRoleId = writerRoleCopies[0].Id;
        var writerRoles = await dv.ListUserRolesAsync(t, writerUser, ct).ConfigureAwait(false);
        var writerOtherRoles = writerRoles.Where(r => r.Id != writerRoleId).ToArray();
        if (writerOtherRoles.Length > 0)
        {
            // Another unit's copy of the writer's own role: the environment kept the writer's roles when H10 moved it out of
            // the customer unit (Dataverse strips them by default).
            var keptOnMove = writerOtherRoles.Any(r => string.Equals(r.Name, OntologyServiceRoleName, StringComparison.OrdinalIgnoreCase))
                ? $" A '{OntologyServiceRoleName}' copy from another unit means this environment kept the writer's roles when " +
                  "it changed business unit (DoNotRemoveRolesOnChangeBusinessUnit, or record ownership across business units): " +
                  "remove that copy from the writer by hand (owner OK), then resume."
                : string.Empty;
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterHoldsOtherRole,
                $"The ontology writer's application user {writerUser} holds roles other than its unit's copy of " +
                $"'{OntologyServiceRoleName}' ({writerRoleId}): [{string.Join(", ", writerOtherRoles.Select(r => $"'{r.Name}' {r.Id}"))}]. " +
                "The writer holds that role only (FR-21). Removing a role is an operator decision; nothing is removed here." +
                keptOnMove + " Nothing was written.");
        }
        var writerProfiles = new List<(Guid Id, string Name, IReadOnlyList<SecureSetupProfileUser> Users)>();
        foreach (var profileName in OntologyWriterProfileNames)
        {
            var found = await dv.FindFieldSecurityProfilesAsync(t, profileName, ct).ConfigureAwait(false);
            if (found.Count != 1)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OntologyWriterProfileUnresolved,
                    $"Field-security profile '{profileName}': found {found.Count} (expected exactly one). All ontology-writer " +
                    $"profiles ship in SpaarkeMaster; '{OntologyWriterFirmReasonProfileName}' first in 1.3.0.0, " +
                    $"'{OntologyWriterIpRightProfileName}' first in 1.5.0.0. Upgrade SpaarkeMaster " +
                    "(H6), then resume. Nothing was written.");
            }
            var members = await dv.ListProfileUsersAsync(t, found[0], ct).ConfigureAwait(false);
            var memberTeams = await dv.ListProfileTeamsAsync(t, found[0], ct).ConfigureAwait(false);
            var strayMembers = members.Where(u => u.UserId != writerUser).Select(u => u.UserId).ToArray();
            if (strayMembers.Length > 0 || memberTeams.Count > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterProfileHasOtherMember,
                    $"'{profileName}' has members other than the ontology writer's application user {writerUser}: users " +
                    $"[{Ids(strayMembers)}], teams [{Ids(memberTeams)}]. Every one of them could write what only the ontology " +
                    "writer may. Who belongs there is an operator decision; nothing is removed here. Nothing was written.");
            }
            writerProfiles.Add((found[0], profileName, members));
        }
        // S32 (read half) - the monitoring-flag profiles: expected members only, before any write. Its Reader profile is the one
        // profile beside the three above that S24 allows the writer in.
        var bffApplicationUsers = request.BffApplicationUserIds.Append(runtimeUser).Distinct().ToArray();
        var monitoringFlag = await MonitoringFlagProfilesSetup.ReadAsync(dv, t, bffApplicationUsers, writerUser,
            request.ApplicationIds, ct).ConfigureAwait(false);
        if (monitoringFlag.Refusal is { } monitoringFlagRefusal)
        {
            return Refuse(monitoringFlagRefusal.Class, monitoringFlagRefusal.Code, monitoringFlagRefusal.Diagnostic + " Nothing was written.");
        }
        var writerAllowedProfiles = writerProfiles.Select(p => p.Id).Append(monitoringFlag.ReaderProfileId).ToArray();
        // A user holds every role of every team it is in (its unit's default team included) and every profile it or one of
        // its teams is a member of, so "exactly this role and these profiles" is checked through all of them (FR-21).
        var (writerTeamAccess, writerOtherProfiles) = await OntologyWriterExtraAccessAsync(dv, t, writerUser, writerDefaultTeam,
            writerAllowedProfiles, ct).ConfigureAwait(false);
        if (writerTeamAccess is not null)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterTeamAccess,
                $"The {writerTeamAccess}. A user holds every role of every team it is in, so the writer would hold more than " +
                $"'{OntologyServiceRoleName}' (FR-21). Team membership and team roles are operator decisions; nothing is removed " +
                "here. Nothing was written.");
        }
        if (writerOtherProfiles is not null)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterHoldsOtherProfile,
                $"The {writerOtherProfiles}. The writer belongs to the three ontology-writer profiles and " +
                $"'{MonitoringFlagProfilesSetup.ReaderProfileName}' only (FR-21). Removing a " +
                "membership is an operator decision; nothing is removed here. Nothing was written.");
        }

        // S24 (#3780, owner decision OQ-1 (a)) — the External Collaborators unit's default team is in NO field-security
        // profile, reader or writer, like the writer unit's. Found by Dataverse's own `name eq` filter (uac-r2's operator
        // scripts skip this unit too — companion change to #3780): none is normal (nothing to leave out); two or more refuse
        // (which one is reserved is not guessable, and S11/S16 must not add it on a guess); so does a unit that is the
        // customer's, the root or not a direct child of the root (the BFF's ExternalCollaboratorPlacement also refuses a unit
        // that is the root or not a direct child of the root).
        var external = await ResolveExternalCollaboratorsUnitAsync(dv, t, root, customerUnit.Id, ct).ConfigureAwait(false);
        if (external.Refusal is { } externalRefusal)
        {
            return Refuse(externalRefusal.Class, externalRefusal.Code, externalRefusal.Diagnostic + " Nothing was written.");
        }
        var externalUnit = external.Unit;
        var externalDefaultTeam = external.DefaultTeam;
        // A finding names the profiles H7b knows by name (display names only), the ontology-writer ones resolved above included.
        var resolvedProfileNames = writerProfiles.Select(p => (p.Id, p.Name))
            .Append((monitoringFlag.ReaderProfileId, MonitoringFlagProfilesSetup.ReaderProfileName)).ToArray();
        if (externalDefaultTeam is not null
            && await ExternalCollaboratorsTeamProfilesAsync(dv, t, externalDefaultTeam, resolvedProfileNames, ct).ConfigureAwait(false)
                is { } externalTeamAccess)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile,
                $"The {externalTeamAccess}. A user holds every profile of its unit's default team, so every flagged external " +
                $"user would read or write those secured columns (owner decision OQ-1 (a)). {ExternalCollaboratorsTeamRemedy} " +
                "Nothing is removed here. Nothing was written.");
        }

        // S4 (root half) — a role of this name in the ROOT unit is copied into every unit, so a unit created below would
        // already hold a replica beside the one S4 creates, assignable everywhere (T218e: why the role never ships).
        var rootRoles = await dv.FindRolesAsync(t, set.RoleName, root.Id, ct).ConfigureAwait(false);
        if (rootRoles.Count > 0)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RoleIsReplica,
                $"A role named '{set.RoleName}' exists in the ROOT unit ({Ids(rootRoles.Select(r => r.Id))}). Dataverse copies a " +
                "root role into every unit, so it is assignable everywhere — the setup guide (§5.2) creates this role IN the " +
                "Secure Record unit only, which is also why no package carries it. Remove the root role (and whatever " +
                "installed it), then resume. Nothing was written.");
        }

        // S5 (read half) — each table's Read privilege from METADATA; its name must equal the file's, ordinally.
        var wanted = new List<SecureSetupPrivilege>(set.Tables.Count);
        foreach (var table in set.Tables)
        {
            var privileges = await dv.GetReadPrivilegesAsync(t, table.LogicalName, ct).ConfigureAwait(false);
            if (privileges.Count != 1)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.PrivilegeNameMismatch,
                    $"Table '{table.LogicalName}': metadata reports {privileges.Count} Read privileges (expected one). A table " +
                    "of config/secure-record-owner-role.json is missing from the environment (is the package imported?) or " +
                    "the file names a table that does not exist. Nothing was written.");
            }
            if (!string.Equals(privileges[0].Name, table.PrivilegeName, StringComparison.Ordinal))
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.PrivilegeNameMismatch,
                    $"Table '{table.LogicalName}': metadata names its Read privilege '{privileges[0].Name}', the file says " +
                    $"'{table.PrivilegeName}'. The file is wrong (casing follows the schema name) or the table was renamed. " +
                    "Nothing was written.");
            }
            wanted.Add(privileges[0]);
        }
        var wantedIds = wanted.Select(p => p.Id).ToHashSet();

        // S1 + §6 T2 — the unit, exactly one, a DIRECT child of the root (a sibling of the customer's unit).
        var units = await dv.FindBusinessUnitsByNameAsync(t, set.BusinessUnitName, ct).ConfigureAwait(false);
        var customerAmongUnits = units.FirstOrDefault(u => u.Id == request.CustomerBusinessUnitId);
        if (units.Count > 1 && customerAmongUnits is not null)
        {
            // Two units answer the Secure Record name and one is the customer's: report the real cause, not "rename one".
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.BusinessUnitIsCustomerUnit,
                $"Dataverse finds {units.Count} business units for the Secure Record name '{set.BusinessUnitName}' " +
                $"({Ids(units.Select(u => u.Id))}), and one is the customer's own unit ({customerAmongUnits.Id}, " +
                $"'{customerAmongUnits.Name}', recorded by H10): Dataverse matches business-unit names without case or " +
                "accents, so the customer's display name collides with the Secure Record name. Renaming a unit or moving its " +
                "users is an owner decision. Nothing was written.");
        }
        if (units.Count > 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.BusinessUnitAmbiguous,
                $"{units.Count} business units are named '{set.BusinessUnitName}' ({Ids(units.Select(u => u.Id))}). The BFF " +
                "refuses an ambiguous Secure Record unit (task 144); rename or remove the extra one. Nothing was written.");
        }
        var unit = units.Count == 1 ? units[0] : null;

        // S1 — by ID, never by name in code: Dataverse's `name eq` ignores case AND accents, so on a stamp where H10 created
        // the customer's unit under a name that differs from the Secure Record name only that way, the lookup above finds
        // the CUSTOMER's unit. H10's own id check cannot catch this (the Secure Record unit did not exist yet when it ran):
        // this is the backstop for that case — keep it alongside H10's. S2 would refuse too, but naming the wrong cause.
        if (unit is not null && unit.Id == request.CustomerBusinessUnitId)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.BusinessUnitIsCustomerUnit,
                $"The business unit Dataverse finds for the Secure Record name '{set.BusinessUnitName}' is the customer's own " +
                $"unit ({unit.Id}, '{unit.Name}', recorded by H10): Dataverse matches business-unit names without case or " +
                "accents, so the customer's display name collides with the Secure Record name. The customer's unit holds the " +
                "BFF's users and can never be the Secure Record unit; renaming a unit or moving its users is an owner " +
                "decision. Nothing was written.");
        }

        // S24 (task 267) — by ID as well: the writer's own unit is never the Secure Record unit (H10 reserved the name both
        // ways; this is the backstop for a unit renamed after H10 ran). S2 would refuse too, but naming the wrong cause.
        if (unit is not null && unit.Id == writerBusinessUnit.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitIsReserved,
                $"The business unit Dataverse finds for the Secure Record name '{set.BusinessUnitName}' is the ontology writer's " +
                $"own unit ({unit.Id}, '{unit.Name}', recorded by H10). The writer must never sit in the Secure Record unit; " +
                "renaming a unit or moving its users is an owner decision. Nothing was written.");
        }

        if (unit is not null && unit.ParentId != root.Id)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.BusinessUnitWrongParent,
                $"Business unit '{set.BusinessUnitName}' ({unit.Id}) has parent {unit.ParentId?.ToString() ?? "(none — it is the root)"}, " +
                $"not the root unit {root.Id}. It must be a DIRECT child of the root (INCOMING-145 §6 T2): under any other " +
                "unit, users there reach every secure record at Deep depth. Re-parenting a unit is an owner decision. " +
                "Nothing was written.");
        }

        SecureSetupTeam? team = null;
        SecureSetupRole? role = null;
        IReadOnlyList<SecureSetupHeldPrivilege> held = [];
        if (unit is not null)
        {
            // S2 — no users in the unit, ever (enabled or disabled, human or application). Never moved here.
            var users = await dv.ListBusinessUnitUsersAsync(t, unit.Id, NamedPrincipalLimit, ct).ConfigureAwait(false);
            if (users.Count > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.BusinessUnitHasUsers,
                    $"Business unit '{set.BusinessUnitName}' holds systemusers ({Ids(users)}). Any user there reads every " +
                    "secure record by depth. Moving users is an owner decision (task 144). Nothing was written.");
            }

            // S3 — the NAMED, non-default owner team: at most one, memberless.
            var teams = await dv.FindNamedOwnerTeamsAsync(t, unit.Id, OwnerTeamName, ct).ConfigureAwait(false);
            if (teams.Count > 1)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.OwnerTeamAmbiguous,
                    $"{teams.Count} owner teams named '{OwnerTeamName}' are in the unit ({Ids(teams.Select(x => x.Id))}). " +
                    "Nothing was written.");
            }
            team = teams.Count == 1 ? teams[0] : null;
            if (team is not null)
            {
                var members = await dv.ListTeamMembersAsync(t, team.Id, NamedPrincipalLimit, ct).ConfigureAwait(false);
                if (members.Count > 0)
                {
                    return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OwnerTeamHasMembers,
                        $"Team '{OwnerTeamName}' ({team.Id}) has members ({Ids(members)}). A member reads every secure record " +
                        "by ownership; removing members is an owner decision. Nothing was written.");
                }
            }

            // S4 — the role, at most one, created IN this unit (never a replica of an ancestor unit's role).
            var roles = await dv.FindRolesAsync(t, set.RoleName, unit.Id, ct).ConfigureAwait(false);
            if (roles.Count > 1)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RoleAmbiguous,
                    $"{roles.Count} roles named '{set.RoleName}' are in the unit ({Ids(roles.Select(r => r.Id))}). " +
                    "Nothing was written.");
            }
            role = roles.Count == 1 ? roles[0] : null;
            if (role is not null && role.ParentRootRoleId is { } parentRoot && parentRoot != role.Id)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RoleIsReplica,
                    $"Role '{set.RoleName}' ({role.Id}) in the unit is a replica of root role {parentRoot}: it was created in an " +
                    "ancestor unit and is assignable in every unit. The setup guide (§5.2) creates it IN the Secure Record " +
                    "unit. Remove the ancestor role, then resume. Nothing was written.");
            }

            // S5 (depth half) — a listed privilege held at another depth is never widened or narrowed here.
            if (role is not null)
            {
                held = await dv.GetRolePrivilegesAsync(t, role.Id, ct).ConfigureAwait(false);
                foreach (var privilege in wanted)
                {
                    var holding = held.FirstOrDefault(h => h.PrivilegeId == privilege.Id);
                    if (holding is not null && !Same(holding.Depth, BasicDepth))
                    {
                        return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.PrivilegeWrongDepth,
                            $"Role '{set.RoleName}' holds {privilege.Name} at {holding.Depth}; the codified set grants {BasicDepth} " +
                            "only. Changing an existing grant is an owner decision (setup guide §5.1). Nothing was written.");
                    }
                }
            }
        }

        // S30 (read half; owner decision 2026-12-08) — the External Collaborators unit, its default team and the role, on every
        // stamp. The unit is never the Secure Record unit (by id, and by the Secure Record Owner role it would hold: a renamed
        // Secure Record unit is no longer found by name) nor the ontology writer's (by id); S24 above has already refused a
        // unit that is the customer's, not a direct child of the root (so never under the Secure Record unit), ambiguous, or
        // whose team is in a profile. Then the role's privileges from metadata, and every wrong shape — refused, never repaired.
        var ecDefinition = request.ExternalCollaboratorRole;
        if (externalUnit is not null)
        {
            var reserved = externalUnit.Id == unit?.Id ? $"the Secure Record unit '{set.BusinessUnitName}'"
                : externalUnit.Id == writerBusinessUnit.Id ? "the ontology writer's own unit"
                : (await dv.FindRolesAsync(t, set.RoleName, externalUnit.Id, ct).ConfigureAwait(false)).Count > 0
                    ? $"a unit holding the '{set.RoleName}' role (the Secure Record unit under another name)"
                    : null;
            if (reserved is not null)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitIsReservedUnit,
                    $"The business unit Dataverse finds for the External Collaborators name ({externalUnit.Id}, '{externalUnit.Name}') is " +
                    $"{reserved}. Flagged external users can never be homed there; renaming a unit is an owner decision. Nothing was written.");
            }
        }
        var (ecWantedOrNull, ecWantedRefusal) = await ExternalCollaboratorsSetup.ResolveWantedAsync(dv, t, ecDefinition, ct).ConfigureAwait(false);
        if (ecWantedRefusal is not null)
        {
            return Refuse(ecWantedRefusal.Class, ecWantedRefusal.Code, ecWantedRefusal.Diagnostic + " Nothing was written.");
        }
        var ecWanted = ecWantedOrNull!;
        notes.AddRange(ecWanted.Notes);
        var ecShape = await ExternalCollaboratorsSetup.ReadShapeAsync(dv, t, ecDefinition, ecWanted, externalUnit, externalDefaultTeam, ct,
            request.ExternalCollaboratorsCreated).ConfigureAwait(false);
        if (ecShape.Findings.Count > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, ecShape.Findings[0].Code,
                string.Join("; ", ecShape.Findings.Select(f => f.Text)) + $". {ExternalCollaboratorsSetup.Remedy} Nothing was written.");
        }

        // S31 (read half; rules-engine-r1 Q-700-1) — the product content owner team and role in the ROOT unit: each declared Read
        // privilege from metadata (a table not there defers the step: nothing more is read, nothing is written), then every
        // team of the name in every unit, the team's members and roles, the role in the root, its privileges and who holds it
        // or any copy. Every wrong shape refuses here, before any write of any step; only what is missing is written (last).
        var pcDefinition = request.ProductContentOwnerRole;
        var (pcWantedOrNull, pcWantedRefusal) = await ProductContentOwnerTeamSetup.ResolveWantedAsync(dv, t, pcDefinition, ct).ConfigureAwait(false);
        if (pcWantedRefusal is not null)
        {
            return Refuse(pcWantedRefusal.Class, pcWantedRefusal.Code, pcWantedRefusal.Diagnostic + " Nothing was written.");
        }
        var pcWanted = pcWantedOrNull!;
        ProductContentOwnerShape? pcShape = null;
        if (pcWanted.DeferredBecause is { } deferredBecause)
        {
            notes.Add(deferredBecause);
        }
        else
        {
            pcShape = await ProductContentOwnerTeamSetup.ReadShapeAsync(dv, t, pcDefinition, pcWanted, root, ct).ConfigureAwait(false);
            if (ProductContentOwnerTeamSetup.Refusal(pcShape.Findings.Where(f => !f.Missing).ToArray(),
                    "OWNER DECISION NEEDED or ambiguous (H7b never changes these and refuses while they stand): ", " Nothing was written.")
                is { } pcRefusal)
            {
                return Refuse(pcRefusal.Class, pcRefusal.Code, pcRefusal.Diagnostic);
            }
        }

        // S10 — the two BFF-managed profiles ship in SpaarkeMaster: exactly one of each.
        var readerProfile = await ResolveProfileAsync(dv, t, ReaderProfileName, ct).ConfigureAwait(false);
        var writerProfile = await ResolveProfileAsync(dv, t, WriterProfileName, ct).ConfigureAwait(false);
        if (readerProfile.Refusal is not null || writerProfile.Refusal is not null)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.FieldProfileUnresolved,
                (readerProfile.Refusal ?? writerProfile.Refusal)!);
        }
        var readerProfileId = readerProfile.Id!.Value;
        var writerProfileId = writerProfile.Id!.Value;

        // S12 (read half) — the writer profile's membership IS the lock: nobody but the BFF's application users.
        var bffUsers = request.BffApplicationUserIds.Distinct().ToArray();
        var writerUsers = await dv.ListProfileUsersAsync(t, writerProfileId, ct).ConfigureAwait(false);
        var writerTeams = await dv.ListProfileTeamsAsync(t, writerProfileId, ct).ConfigureAwait(false);
        var strayWriters = writerUsers.Where(u => !bffUsers.Contains(u.UserId)).ToArray();
        if (strayWriters.Length > 0 || writerTeams.Count > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.FieldWriterHasOtherMember,
                $"'{WriterProfileName}' has members other than the BFF's application users ({string.Join(", ", bffUsers)}): " +
                $"users [{Ids(strayWriters.Select(u => u.UserId))}], teams [{Ids(writerTeams)}]. Every one of them could mark " +
                "a record secure or not without provisioning it. Who belongs there is an operator decision; nothing is " +
                "removed here. Nothing was written.");
        }

        // S14 — the lock on sprk_issecure ships in SpaarkeMaster: verify it is whole, and that nobody else may write it.
        var permissions = await dv.ListFieldPermissionsAsync(t, SecureFlagColumn, ct).ConfigureAwait(false);
        var lockedTables = permissions
            .Where(p => p.ProfileId == writerProfileId)
            .Select(p => p.EntityName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (lockedTables.Length == 0)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.FieldLockIncomplete,
                $"'{WriterProfileName}' grants {SecureFlagColumn} on no table: the package's field-security lock (task 150) " +
                "is missing. Import SpaarkeMaster (H6), then resume. Nothing was written.");
        }
        // The platform's own profile, matched by its fixed ID, never by name: Dataverse's name filter ignores case and accents, so
        // a look-alike profile named "System Administrator" (or "Systém Administrator") would otherwise be excused (task 268 review).
        IReadOnlyCollection<Guid> systemAdministratorProfiles = [SystemAdministratorFieldSecurityProfileId];
        foreach (var table in lockedTables)
        {
            var secured = await dv.IsAttributeSecuredAsync(t, table, SecureFlagColumn, ct).ConfigureAwait(false);
            var reader = permissions.FirstOrDefault(p => p.ProfileId == readerProfileId && Same(p.EntityName, table));
            var writer = permissions.First(p => p.ProfileId == writerProfileId && Same(p.EntityName, table));
            if (secured != true
                || reader is null || reader.CanRead != FieldPermissionAllowed
                || writer.CanRead != FieldPermissionAllowed || writer.CanCreate != FieldPermissionAllowed
                || writer.CanUpdate != FieldPermissionAllowed)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.FieldLockIncomplete,
                    $"{table}.{SecureFlagColumn}: IsSecured={secured?.ToString() ?? "(no such column)"}, reader " +
                    $"read={reader?.CanRead.ToString() ?? "(none)"}, writer read/create/update=" +
                    $"{writer.CanRead}/{writer.CanCreate}/{writer.CanUpdate} (expected secured, 4, 4/4/4). The package's lock " +
                    "is incomplete. Nothing was written.");
            }
        }
        // The reader profile is NOT exempt: every default team is its member, so a write grant there is a write grant to
        // every user.
        var otherWriters = permissions
            .Where(p => p.ProfileId != writerProfileId
                        && !systemAdministratorProfiles.Contains(p.ProfileId)
                        && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
            .ToArray();
        if (otherWriters.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.FieldLockOtherWriter,
                $"Profiles other than '{WriterProfileName}' may create or update {SecureFlagColumn}: " +
                $"{string.Join(", ", otherWriters.Take(NamedPrincipalLimit).Select(p => $"{p.ProfileId} on {p.EntityName}"))}. " +
                "The lock is only as strong as its writer list (owner decision F4). Nothing was written.");
        }

        // S26 (ebilling-r1 task 166, EB-D-200) — the lock on the invoice amounts and firm ships in SpaarkeMaster: verify it is
        // whole (secured, Readers read 4, Writers 4/4/4) and that nobody else may write. A BFF built from master assumes only it
        // sets these columns. Verify only: nothing here is written or removed.
        foreach (var column in InvoiceMoneyColumns)
        {
            var refusal = await CheckBffManagedColumnLockAsync(dv, t, InvoiceMoneyTable, column, readerProfileId, writerProfileId,
                InvoiceMoneyLock, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
            }
        }

        // S27 (task 270; unified-access-control-r2 #2799) — the lock on the invoice family's core-record lookups and invoice
        // links ships in SpaarkeMaster (path A, owner 2026-11-16): verify it is whole and that nobody else may write. A BFF
        // built from master writes these columns as the application after checking the person; without the lock a user could
        // re-file a row through a form or the Web API. Verify only.
        foreach (var (table, column) in InvoiceFamilyLinkColumns)
        {
            var refusal = await CheckBffManagedColumnLockAsync(dv, t, table, column, readerProfileId, writerProfileId,
                InvoiceFamilyLock, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
            }
        }

        // S28 (task 270; field-mapping tasks 054b, 056b; word-add-in-r1 task 154) — the message-access lock on all nine columns,
        // which SpaarkeMaster creates and locks (eight from 1.3.6.0, #3729; the retry marker from 1.3.7.0): an absent column or
        // an incomplete lock refuses. Verify only.
        foreach (var (table, column) in MessageAccessColumns)
        {
            var refusal = await CheckBffManagedColumnLockAsync(dv, t, table, column, readerProfileId, writerProfileId,
                MessageAccessLock, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
            }
        }

        // S15 — the two identity-link profiles (INCOMING-141) ship in SpaarkeMaster: exactly one of each.
        var linkReaderProfile = await ResolveProfileAsync(dv, t, IdentityLinkReaderProfileName, ct).ConfigureAwait(false);
        var linkWriterProfile = await ResolveProfileAsync(dv, t, IdentityLinkWriterProfileName, ct).ConfigureAwait(false);
        if (linkReaderProfile.Refusal is not null || linkWriterProfile.Refusal is not null)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.FieldProfileUnresolved,
                (linkReaderProfile.Refusal ?? linkWriterProfile.Refusal)!);
        }
        var linkReaderProfileId = linkReaderProfile.Id!.Value;
        var linkWriterProfileId = linkWriterProfile.Id!.Value;

        // S17 (read half) — as S12: the link-writer profile's membership IS the lock on whose grants a caller inherits.
        var linkWriterUsers = await dv.ListProfileUsersAsync(t, linkWriterProfileId, ct).ConfigureAwait(false);
        var linkWriterTeams = await dv.ListProfileTeamsAsync(t, linkWriterProfileId, ct).ConfigureAwait(false);
        var strayLinkWriters = linkWriterUsers.Where(u => !bffUsers.Contains(u.UserId)).ToArray();
        if (strayLinkWriters.Length > 0 || linkWriterTeams.Count > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember,
                $"'{IdentityLinkWriterProfileName}' has members other than the BFF's application users ({string.Join(", ", bffUsers)}): " +
                $"users [{Ids(strayLinkWriters.Select(u => u.UserId))}], teams [{Ids(linkWriterTeams)}]. Every one of them could " +
                "bind any contact to any identity, or point any user at any contact, and so choose whose grants a caller " +
                "inherits. Who belongs there is an operator decision; nothing is removed here. Nothing was written.");
        }

        // S18 — the lock on the binding columns ships in SpaarkeMaster: verify it is whole, and that nobody else may write.
        foreach (var (table, column) in IdentityLinkColumns)
        {
            var columnPermissions = (await dv.ListFieldPermissionsAsync(t, column, ct).ConfigureAwait(false))
                .Where(p => Same(p.EntityName, table))
                .ToArray();
            var secured = await dv.IsAttributeSecuredAsync(t, table, column, ct).ConfigureAwait(false);
            var reader = columnPermissions.FirstOrDefault(p => p.ProfileId == linkReaderProfileId);
            var writer = columnPermissions.FirstOrDefault(p => p.ProfileId == linkWriterProfileId);
            if (secured != true
                || reader is null || reader.CanRead != FieldPermissionAllowed
                || writer is null || writer.CanRead != FieldPermissionAllowed || writer.CanCreate != FieldPermissionAllowed
                || writer.CanUpdate != FieldPermissionAllowed)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete,
                    $"{table}.{column}: IsSecured={secured?.ToString() ?? "(no such column)"}, " +
                    $"'{IdentityLinkReaderProfileName}' read={reader?.CanRead.ToString() ?? "(none)"}, " +
                    $"'{IdentityLinkWriterProfileName}' read/create/update=" +
                    $"{(writer is null ? "(none)" : $"{writer.CanRead}/{writer.CanCreate}/{writer.CanUpdate}")} " +
                    "(expected secured, 4, 4/4/4). The package's identity-binding lock (task 141) is incomplete. " +
                    ContactLocksRemedy);
            }
            var otherLinkWriters = columnPermissions
                .Where(p => p.ProfileId != linkWriterProfileId
                            && !systemAdministratorProfiles.Contains(p.ProfileId)
                            && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
                .ToArray();
            if (otherLinkWriters.Length > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.IdentityLinkLockOtherWriter,
                    $"Profiles other than '{IdentityLinkWriterProfileName}' may create or update {table}.{column}: " +
                    $"{Ids(otherLinkWriters.Select(p => p.ProfileId))}. The lock is only as strong as its writer list — a " +
                    "client write would decide whose grants a caller inherits. Nothing was written.");
            }
        }

        // S19 — the standing-grant profile ships in SpaarkeMaster: exactly one, and the shipped lock on the flag is whole:
        // secured, Standing Grant Administrators 4/4/4. No other profile may create or update the flag — the Readers profile
        // included (every default team is its member). System Administrator is the platform's own profile (owner decision F4).
        var standingProfile = await ResolveProfileAsync(dv, t, StandingGrantProfileName, ct).ConfigureAwait(false);
        if (standingProfile.Refusal is not null)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.FieldProfileUnresolved, standingProfile.Refusal);
        }
        var standingProfileId = standingProfile.Id!.Value;
        var standingSecured = await dv.IsAttributeSecuredAsync(t, StandingGrantTable, StandingGrantColumn, ct).ConfigureAwait(false);
        var standingPermissions = (await dv.ListFieldPermissionsAsync(t, StandingGrantColumn, ct).ConfigureAwait(false))
            .Where(p => Same(p.EntityName, StandingGrantTable))
            .ToArray();
        var standingGrant = standingPermissions.FirstOrDefault(p => p.ProfileId == standingProfileId);
        if (standingSecured != true
            || standingGrant is null || standingGrant.CanRead != FieldPermissionAllowed
            || standingGrant.CanCreate != FieldPermissionAllowed || standingGrant.CanUpdate != FieldPermissionAllowed)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete,
                $"{StandingGrantTable}.{StandingGrantColumn}: IsSecured={standingSecured?.ToString() ?? "(no such column)"}, " +
                $"'{StandingGrantProfileName}' read/create/update={Rights(standingGrant)} (expected secured, 4/4/4). The " +
                "package's standing-grant field and profile (teams-app-r1 task 050) are incomplete. " + StandingGrantLocksRemedy);
        }
        var standingOtherWriters = standingPermissions
            .Where(p => p.ProfileId != standingProfileId
                        && !systemAdministratorProfiles.Contains(p.ProfileId)
                        && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
            .ToArray();
        if (standingOtherWriters.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.StandingGrantLockOtherWriter,
                $"Profiles other than '{StandingGrantProfileName}' may create or update {StandingGrantTable}.{StandingGrantColumn}: " +
                $"{Ids(standingOtherWriters.Select(p => p.ProfileId))} (the Readers profile is not exempt — every default team is its " +
                "member). Only Standing Grant Administrators and System Administrator may create or update the standing grant; " +
                "who was granted more is an operator decision. Nothing was written.");
        }

        // S19 (#2317) — the access level ships secured with the same lock: Standing Grant Administrators 4/4/4, Readers 4/0/0,
        // Writers 4/0/4 (the BFF updates it). No other profile may create or update it — the Readers profile included (every
        // default team is its member; it may only read). System Administrator is the platform's own profile (owner decision F4).
        var levelSecured = await dv.IsAttributeSecuredAsync(t, StandingGrantTable, AccessLevelColumn, ct).ConfigureAwait(false);
        var levelPermissions = (await dv.ListFieldPermissionsAsync(t, AccessLevelColumn, ct).ConfigureAwait(false))
            .Where(p => Same(p.EntityName, StandingGrantTable))
            .ToArray();
        var levelStanding = levelPermissions.FirstOrDefault(p => p.ProfileId == standingProfileId);
        var levelReader = levelPermissions.FirstOrDefault(p => p.ProfileId == readerProfileId);
        var levelWriter = levelPermissions.FirstOrDefault(p => p.ProfileId == writerProfileId);
        if (levelSecured != true
            || levelStanding is null || levelStanding.CanRead != FieldPermissionAllowed
            || levelStanding.CanCreate != FieldPermissionAllowed || levelStanding.CanUpdate != FieldPermissionAllowed
            || levelReader is null || levelReader.CanRead != FieldPermissionAllowed
            || levelWriter is null || levelWriter.CanRead != FieldPermissionAllowed || levelWriter.CanUpdate != FieldPermissionAllowed)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete,
                $"{StandingGrantTable}.{AccessLevelColumn}: IsSecured={levelSecured?.ToString() ?? "(no such column)"}, " +
                $"'{StandingGrantProfileName}' read/create/update={Rights(levelStanding)}, " +
                $"'{ReaderProfileName}' read={levelReader?.CanRead.ToString() ?? "(none)"}, " +
                $"'{WriterProfileName}' read/update={(levelWriter is null ? "(none)" : $"{levelWriter.CanRead}/{levelWriter.CanUpdate}")} " +
                "(expected secured, 4/4/4, 4, 4/4). The package's access-level lock is incomplete. " + ContactLocksRemedy);
        }
        var levelOtherWriters = levelPermissions
            .Where(p => p.ProfileId != standingProfileId
                        && p.ProfileId != writerProfileId
                        && !systemAdministratorProfiles.Contains(p.ProfileId)
                        && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
            .ToArray();
        if (levelOtherWriters.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.AccessLevelLockOtherWriter,
                $"Profiles other than '{StandingGrantProfileName}' and '{WriterProfileName}' may create or update " +
                $"{StandingGrantTable}.{AccessLevelColumn}: {Ids(levelOtherWriters.Select(p => p.ProfileId))} (the Readers profile " +
                "included — every default team is its member). Only the standing-grant administrators and the BFF set an " +
                "access level; who was granted more is an operator decision. Nothing was written.");
        }

        var standingUsers = await dv.ListProfileUsersAsync(t, standingProfileId, ct).ConfigureAwait(false);

        // S21 — task 154 (owner decision O2) ships in SpaarkeMaster: the Access Administrator role holds Read on No Access
        // entries at Global and Spaarke Core User holds none. Verified, never repaired: changing an existing role is an
        // owner decision (scripts/Set-NoAccessEntryRolePrivileges.ps1 is the operator's repair).
        var entryReads = await dv.GetReadPrivilegesAsync(t, NoAccessEntryTable, ct).ConfigureAwait(false);
        if (entryReads.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete,
                $"Table '{NoAccessEntryTable}': metadata reports {entryReads.Count} Read privileges (expected one). Nothing was written.");
        }
        var entryRead = entryReads[0];
        var accessAdministrators = await dv.FindRolesAsync(t, AccessAdministratorRoleName, root.Id, ct).ConfigureAwait(false);
        var coreUsers = await dv.FindRolesAsync(t, CoreUserRoleName, root.Id, ct).ConfigureAwait(false);
        if (accessAdministrators.Count != 1 || coreUsers.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete,
                $"The root unit holds {accessAdministrators.Count} '{AccessAdministratorRoleName}' and {coreUsers.Count} " +
                $"'{CoreUserRoleName}' roles (expected one of each). Both ship in SpaarkeMaster (unified-access-control-r2 task 154): " +
                "import the package (H6), then resume. Nothing was written.");
        }
        var accessAdministratorHolding = (await dv.GetRolePrivilegesAsync(t, accessAdministrators[0].Id, ct).ConfigureAwait(false))
            .FirstOrDefault(h => h.PrivilegeId == entryRead.Id);
        var coreUserHolding = (await dv.GetRolePrivilegesAsync(t, coreUsers[0].Id, ct).ConfigureAwait(false))
            .FirstOrDefault(h => h.PrivilegeId == entryRead.Id);
        if (accessAdministratorHolding is null || !Same(accessAdministratorHolding.Depth, "Global") || coreUserHolding is not null)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete,
                $"'{AccessAdministratorRoleName}' holds {entryRead.Name} at {accessAdministratorHolding?.Depth ?? "(none)"} " +
                $"(expected Global); '{CoreUserRoleName}' holds it at {coreUserHolding?.Depth ?? "(none)"} (expected none). " +
                "Task 154 (owner decision O2) restricts No Access entries to access administrators. Run " +
                "scripts/Set-NoAccessEntryRolePrivileges.ps1 (dry run, then -Apply) or re-import SpaarkeMaster. Nothing was written.");
        }

        // S22 (ISS-025 / #1803) — the external-invite columns' locks, VERIFIED ONLY (the columns, their grants and the profiles
        // ship in SpaarkeMaster; H7b never secures a column and writes no field-permission row). Expectations are those of
        // scripts/Set-ExternalInviteMarkerSchema.ps1 -Verify and scripts/Set-ExternalInviteCodeHashSchema.ps1 -Verify.
        //   sprk_externalinvitedon     : secured; Readers 4/0/0; Writers 4/4/4; nobody else may create or update. ABSENT = fail
        //                                (it ships in 1.2.2.0).
        //   sprk_externalinvitecodehash: ABSENT is expected until the SpaarkeMaster release that carries it (recorded, logged,
        //                                not failed). Present: secured; Writers 4/4/4; NO other profile may read, create or
        //                                update it — the Readers profile has no row or a 0/0/0 row. System Administrator is
        //                                the platform's own profile and is exempt (owner decision F4).
        var markerSecured = await dv.IsAttributeSecuredAsync(t, InviteTable, InviteMarkerColumn, ct).ConfigureAwait(false);
        var markerPermissions = (await dv.ListFieldPermissionsAsync(t, InviteMarkerColumn, ct).ConfigureAwait(false))
            .Where(p => Same(p.EntityName, InviteTable))
            .ToArray();
        var markerReader = markerPermissions.FirstOrDefault(p => p.ProfileId == readerProfileId);
        var markerWriter = markerPermissions.FirstOrDefault(p => p.ProfileId == writerProfileId);
        if (markerSecured != true
            || markerReader is null || markerReader.CanRead != FieldPermissionAllowed
            || markerWriter is null || markerWriter.CanRead != FieldPermissionAllowed
            || markerWriter.CanCreate != FieldPermissionAllowed || markerWriter.CanUpdate != FieldPermissionAllowed)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete,
                $"{InviteTable}.{InviteMarkerColumn}: IsSecured={markerSecured?.ToString() ?? "(no such column)"}, " +
                $"'{ReaderProfileName}' read={markerReader?.CanRead.ToString() ?? "(none)"}, " +
                $"'{WriterProfileName}' read/create/update=" +
                $"{(markerWriter is null ? "(none)" : $"{markerWriter.CanRead}/{markerWriter.CanCreate}/{markerWriter.CanUpdate}")} " +
                "(expected secured, 4, 4/4/4). The package's pending-invite lock (unified-access-control-r2 task 184) is " +
                "incomplete — the column ships in SpaarkeMaster 1.2.2.0 and later: import SpaarkeMaster (H6), then resume. " +
                "Nothing was written.");
        }
        var markerOtherWriters = markerPermissions
            .Where(p => p.ProfileId != writerProfileId
                        && !systemAdministratorProfiles.Contains(p.ProfileId)
                        && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
            .ToArray();
        if (markerOtherWriters.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.InviteMarkerLockOtherWriter,
                $"Profiles other than '{WriterProfileName}' may create or update {InviteTable}.{InviteMarkerColumn}: " +
                $"{Ids(markerOtherWriters.Select(p => p.ProfileId))} (the Readers profile is not exempt — every default team is its " +
                "member). Whoever can write the marker can open a contact to an email bind. Nothing was written.");
        }

        var codeHashSecured = await dv.IsAttributeSecuredAsync(t, InviteTable, InviteCodeHashColumn, ct).ConfigureAwait(false);
        if (codeHashSecured is null)
        {
            var note = $"{InviteTable}.{InviteCodeHashColumn}: absent — ships in a later SpaarkeMaster release " +
                       "(unified-access-control-r2 task 185); its lock is not verified in this environment yet.";
            notes.Add(note);
            _logger.LogInformation("H7b S22: {Note}", note);
        }
        else
        {
            var hashPermissions = (await dv.ListFieldPermissionsAsync(t, InviteCodeHashColumn, ct).ConfigureAwait(false))
                .Where(p => Same(p.EntityName, InviteTable))
                .ToArray();
            var hashWriter = hashPermissions.FirstOrDefault(p => p.ProfileId == writerProfileId);
            if (codeHashSecured != true
                || hashWriter is null || hashWriter.CanRead != FieldPermissionAllowed
                || hashWriter.CanCreate != FieldPermissionAllowed || hashWriter.CanUpdate != FieldPermissionAllowed)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.InviteCodeHashLockIncomplete,
                    $"{InviteTable}.{InviteCodeHashColumn}: IsSecured={codeHashSecured}, '{WriterProfileName}' read/create/update=" +
                    $"{(hashWriter is null ? "(none)" : $"{hashWriter.CanRead}/{hashWriter.CanCreate}/{hashWriter.CanUpdate}")} " +
                    "(expected secured, 4/4/4). The package's invite-code lock (unified-access-control-r2 task 185) is " +
                    "incomplete: import SpaarkeMaster (H6), then resume. Nothing was written.");
            }
            var hashOtherAccess = hashPermissions
                .Where(p => p.ProfileId != writerProfileId
                            && !systemAdministratorProfiles.Contains(p.ProfileId)
                            && (p.CanRead > 0 || p.CanCreate > 0 || p.CanUpdate > 0))
                .ToArray();
            if (hashOtherAccess.Length > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.InviteCodeHashLockOtherAccess,
                    $"Profiles other than '{WriterProfileName}' can read, create or update {InviteTable}.{InviteCodeHashColumn}: " +
                    $"{string.Join(", ", hashOtherAccess.Take(NamedPrincipalLimit).Select(p => $"{p.ProfileId} read/create/update={p.CanRead}/{p.CanCreate}/{p.CanUpdate}"))}" +
                    $" (the Readers profile must hold no row or 0/0/0 — every default team is its member). Only the BFF may " +
                    "touch the invite-code hash; who was granted access is an operator decision. Nothing was written.");
            }

            // Verified only (never changed): auditing and Advanced Find are both OFF on the column, as the package ships it
            // (Entity.xml IsAuditEnabled 0, no ValidForAdvancedFind in DisplayMask) and Set-ExternalInviteCodeHashSchema.ps1 sets it.
            // The seam returning null here would mean the column vanished between two reads: not a pass.
            var exposure = await dv.GetAttributeExposureAsync(t, InviteTable, InviteCodeHashColumn, ct).ConfigureAwait(false);
            if (exposure is null || exposure.IsAuditEnabled || exposure.IsValidForAdvancedFind)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.InviteCodeHashExposureOn,
                    $"{InviteTable}.{InviteCodeHashColumn}: IsAuditEnabled={(exposure is null ? "(column not readable)" : exposure.IsAuditEnabled)}, " +
                    $"IsValidForAdvancedFind={(exposure is null ? "(column not readable)" : exposure.IsValidForAdvancedFind)} " +
                    "(expected both false). The package ships the column with auditing and Advanced Find off; turn them off — " +
                    "run scripts/Set-ExternalInviteCodeHashSchema.ps1 -Apply for the environment (it sets both off; it takes " +
                    "-BffApplicationIds) and check it with -Verify — then resume. A SpaarkeMaster re-import does not clear a " +
                    "value set by hand. H7b changes no column setting. Nothing was written.");
            }
            notes.Add($"{InviteTable}.{InviteCodeHashColumn}: present, secured, Writers 4/4/4, no other access, auditing and Advanced Find off.");
        }

        // S22 (#2317) — the BFF-only columns, as the invite-code hash: ABSENT is expected until the SpaarkeMaster release that
        // carries them (recorded, not failed). Present: secured; Writers 4/4/4; NO other profile may read, create or update.
        foreach (var column in BffOnlyColumns)
        {
            var secured = await dv.IsAttributeSecuredAsync(t, InviteTable, column, ct).ConfigureAwait(false);
            if (secured is null)
            {
                var note = $"{InviteTable}.{column}: absent — ships in a later SpaarkeMaster release; its lock is not " +
                           "verified in this environment yet.";
                notes.Add(note);
                _logger.LogInformation("H7b S22: {Note}", note);
                continue;
            }

            var columnPermissions = (await dv.ListFieldPermissionsAsync(t, column, ct).ConfigureAwait(false))
                .Where(p => Same(p.EntityName, InviteTable))
                .ToArray();
            var columnWriter = columnPermissions.FirstOrDefault(p => p.ProfileId == writerProfileId);
            if (secured != true
                || columnWriter is null || columnWriter.CanRead != FieldPermissionAllowed
                || columnWriter.CanCreate != FieldPermissionAllowed || columnWriter.CanUpdate != FieldPermissionAllowed)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.BffOnlyColumnLockIncomplete,
                    $"{InviteTable}.{column}: IsSecured={secured}, '{WriterProfileName}' read/create/update={Rights(columnWriter)} " +
                    "(expected secured, 4/4/4). The package's lock on this BFF-only column is incomplete: import " +
                    "SpaarkeMaster (H6), then resume. Nothing was written.");
            }
            var columnOtherAccess = columnPermissions
                .Where(p => p.ProfileId != writerProfileId
                            && !systemAdministratorProfiles.Contains(p.ProfileId)
                            && (p.CanRead > 0 || p.CanCreate > 0 || p.CanUpdate > 0))
                .ToArray();
            if (columnOtherAccess.Length > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.BffOnlyColumnLockOtherAccess,
                    $"Profiles other than '{WriterProfileName}' can read, create or update {InviteTable}.{column}: " +
                    $"{string.Join(", ", columnOtherAccess.Take(NamedPrincipalLimit).Select(p => $"{p.ProfileId} read/create/update={Rights(p)}"))}" +
                    " (the Readers profile must hold no row or 0/0/0 — every default team is its member). Only the BFF may " +
                    "touch this column; who was granted access is an operator decision. Nothing was written.");
            }
            notes.Add($"{InviteTable}.{column}: present, secured, Writers 4/4/4, no other access.");
        }

        // S22 (#2317) — the removed-on marker: ABSENT is expected until the SpaarkeMaster release that carries it. Present:
        // secured; Readers 4/0/0; Writers 4/4/4; nobody else may create or update it (the Readers profile included).
        var removedSecured = await dv.IsAttributeSecuredAsync(t, InviteTable, AccessRemovedOnColumn, ct).ConfigureAwait(false);
        if (removedSecured is null)
        {
            var note = $"{InviteTable}.{AccessRemovedOnColumn}: absent — ships in a later SpaarkeMaster release; its lock is " +
                       "not verified in this environment yet.";
            notes.Add(note);
            _logger.LogInformation("H7b S22: {Note}", note);
        }
        else
        {
            var removedPermissions = (await dv.ListFieldPermissionsAsync(t, AccessRemovedOnColumn, ct).ConfigureAwait(false))
                .Where(p => Same(p.EntityName, InviteTable))
                .ToArray();
            var removedReader = removedPermissions.FirstOrDefault(p => p.ProfileId == readerProfileId);
            var removedWriter = removedPermissions.FirstOrDefault(p => p.ProfileId == writerProfileId);
            if (removedSecured != true
                || removedReader is null || removedReader.CanRead != FieldPermissionAllowed
                || removedWriter is null || removedWriter.CanRead != FieldPermissionAllowed
                || removedWriter.CanCreate != FieldPermissionAllowed || removedWriter.CanUpdate != FieldPermissionAllowed)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.AccessRemovedOnLockIncomplete,
                    $"{InviteTable}.{AccessRemovedOnColumn}: IsSecured={removedSecured}, " +
                    $"'{ReaderProfileName}' read={removedReader?.CanRead.ToString() ?? "(none)"}, " +
                    $"'{WriterProfileName}' read/create/update={Rights(removedWriter)} (expected secured, 4, 4/4/4). The " +
                    "package's lock is incomplete: import SpaarkeMaster (H6), then resume. Nothing was written.");
            }
            var removedOtherWriters = removedPermissions
                .Where(p => p.ProfileId != writerProfileId
                            && !systemAdministratorProfiles.Contains(p.ProfileId)
                            && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
                .ToArray();
            if (removedOtherWriters.Length > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.AccessRemovedOnLockOtherWriter,
                    $"Profiles other than '{WriterProfileName}' may create or update {InviteTable}.{AccessRemovedOnColumn}: " +
                    $"{Ids(removedOtherWriters.Select(p => p.ProfileId))} (the Readers profile is not exempt — every default team " +
                    "is its member). Only the BFF records that a person's external access was removed. Nothing was written.");
            }
            notes.Add($"{InviteTable}.{AccessRemovedOnColumn}: present, secured, Readers 4/0/0, Writers 4/4/4, no other writer.");
        }

        // §6 T4 — the ROOT unit's default team must not reach the secure unit by depth.
        var rootDefaultTeams = await dv.FindDefaultTeamsAsync(t, root.Id, ct).ConfigureAwait(false);
        if (rootDefaultTeams.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RootBusinessUnitUnresolved,
                $"The root unit {root.Id} reports {rootDefaultTeams.Count} default teams (expected one). Nothing was written.");
        }
        foreach (var rootRole in await dv.ListTeamRolesAsync(t, rootDefaultTeams[0].Id, ct).ConfigureAwait(false))
        {
            var reaching = (await dv.GetRolePrivilegesAsync(t, rootRole.Id, ct).ConfigureAwait(false))
                .Where(h => wantedIds.Contains(h.PrivilegeId) && IsDeepOrGlobal(h.Depth))
                .ToArray();
            if (reaching.Length > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.RootDefaultTeamReachesSecureUnit,
                    $"The root unit's default team holds role '{rootRole.Name}' ({rootRole.Id}) with " +
                    $"{string.Join(", ", reaching.Take(NamedPrincipalLimit).Select(h => $"{h.Name ?? h.PrivilegeId.ToString()} at {h.Depth}"))}: " +
                    "every root-unit user reads every secure record by depth (INCOMING-145 §6 T4). Users belong in the " +
                    "customer's own unit; which roles the root default team holds is an owner decision. Nothing was written.");
            }
        }

        // S25 (read half, task 267 / #2618) — the customer unit's default team owns ordinary records (contacts included,
        // ContactIdentityBinder; I-6), and Dataverse requires an owner to hold Read on the table: it gets the customer-unit copy
        // of "Spaarke Basic User", which every customer user already holds (H11). That copy must not reach the Secure Record
        // unit: the customer unit is a direct child of the root (T1), so only GLOBAL depth on a codified secure table would.
        var customerDefaultTeams = await dv.FindDefaultTeamsAsync(t, customerUnit.Id, ct).ConfigureAwait(false);
        if (customerDefaultTeams.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.BasicUserRoleUnresolved,
                $"The customer's business unit '{customerUnit.Name}' ({customerUnit.Id}) reports {customerDefaultTeams.Count} " +
                "default teams (expected one). Nothing was written.");
        }
        var customerDefaultTeam = customerDefaultTeams[0];
        var basicUserRoles = await dv.FindRolesAsync(t, BasicUserRoleName, customerUnit.Id, ct).ConfigureAwait(false);
        if (basicUserRoles.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.BasicUserRoleUnresolved,
                $"The customer's business unit '{customerUnit.Name}' ({customerUnit.Id}) has {basicUserRoles.Count} roles named " +
                $"'{BasicUserRoleName}' (expected exactly one). It ships in SpaarkeMaster: import SpaarkeMaster (H6), then resume " +
                "(Dataverse copies a root role into a unit asynchronously). Nothing was written.");
        }
        var basicUserRole = basicUserRoles[0];
        var basicUserReaching = (await dv.GetRolePrivilegesAsync(t, basicUserRole.Id, ct).ConfigureAwait(false))
            .Where(h => wantedIds.Contains(h.PrivilegeId) && Same(h.Depth, "Global"))
            .ToArray();
        if (basicUserReaching.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.BasicUserRoleReachesSecureUnit,
                $"'{BasicUserRoleName}' ({basicUserRole.Id}) in the customer's unit holds " +
                $"{string.Join(", ", basicUserReaching.Take(NamedPrincipalLimit).Select(h => $"{h.Name ?? h.PrivilegeId.ToString()} at {h.Depth}"))}: " +
                "on the customer unit's default team every customer user would read every secure record. The role ships in " +
                "SpaarkeMaster; changing it is an owner decision. Nothing was written.");
        }
        var customerDefaultTeamRoles = await dv.ListTeamRolesAsync(t, customerDefaultTeam.Id, ct).ConfigureAwait(false);

        // S29 (read half, ebilling-r1 DEF-059) — the BFF's two application users hold the customer-unit copy of "Spaarke Decision
        // Record Reader" (Read on sprk_decisionrecord at Global, plus only the platform-added privileges in DecisionRecordReaderPlatformAddedPrivileges). The rules of
        // scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1: the role in the ROOT unit holds that one privilege at Global and nothing outside the platform-added allow-list; any
        // holder that is not one of the two BFF users (a person, another application user, a team) is drift. Verified only:
        // this procedure strips a privilege from a role it creates (S6), never from one SpaarkeMaster ships, and removes no
        // holder. Every refusal is before any write.
        var readerRootRoles = await dv.FindRolesAsync(t, DecisionRecordReaderRoleName, root.Id, ct).ConfigureAwait(false);
        if (readerRootRoles.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleUnresolved,
                $"The root business unit has {readerRootRoles.Count} roles named '{DecisionRecordReaderRoleName}' (expected exactly " +
                $"one). It ships in SpaarkeMaster {DecisionRecordReaderRoleMinimumRelease} or later: import SpaarkeMaster (H6), then " +
                "resume. Nothing was written.");
        }
        var readerPrivilegeProblems = new List<string>();
        var readerHeld = await dv.GetRolePrivilegesAsync(t, readerRootRoles[0].Id, ct).ConfigureAwait(false);
        if (readerHeld.Count(h => Same(h.Name, DecisionRecordReaderPrivilege) && Same(h.Depth, DecisionRecordReaderPrivilegeDepth)) != 1)
        {
            readerPrivilegeProblems.Add($"it does not hold {DecisionRecordReaderPrivilege} at {DecisionRecordReaderPrivilegeDepth}");
        }
        var readerTolerated = readerHeld
            .Where(h => DecisionRecordReaderPlatformAddedPrivileges.Any(p => Same(p, h.Name)))
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        readerPrivilegeProblems.AddRange(readerHeld
            .Where(h => !Same(h.Name, DecisionRecordReaderPrivilege)
                        && !DecisionRecordReaderPlatformAddedPrivileges.Any(p => Same(p, h.Name)))
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .Take(NamedPrincipalLimit)
            .Select(h => $"it holds {h.Name ?? h.PrivilegeId.ToString()} at {h.Depth}, outside its one-privilege set"));
        if (readerPrivilegeProblems.Count > 0)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift,
                $"The '{DecisionRecordReaderRoleName}' role ({readerRootRoles[0].Id}) is not " +
                $"{DecisionRecordReaderPrivilege} at {DecisionRecordReaderPrivilegeDepth} plus only the platform-added privileges: {string.Join("; ", readerPrivilegeProblems)}. " +
                "H7b changes no privilege of a role SpaarkeMaster ships. For a privilege outside that set, run " +
                "scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1 -EnvironmentUrl <stamp> -BffApplicationIds <app-ids> -Apply " +
                "(it strips only those and keeps the platform-added ones), then -Verify, then resume. If the declared privilege is " +
                "missing or at another depth, the role is not as SpaarkeMaster ships it and the script refuses (exit 2): restore " +
                "the role from SpaarkeMaster, then resume. Nothing was written.");
        }
        if (readerTolerated.Length > 0)
        {
            // Reported, not failed: the platform adds these to every Spaarke role; this step is verify-only on a managed role.
            notes.Add($"'{DecisionRecordReaderRoleName}': tolerated platform-added privileges (verify-only, not stripped): " +
                      string.Join(", ", readerTolerated.Select(h => $"{h.Name} at {h.Depth}")) + ".");
        }
        var readerHolderProblems = new List<string>();
        foreach (var copy in await dv.FindRoleCopiesAsync(t, DecisionRecordReaderRoleName, ct).ConfigureAwait(false))
        {
            var holderTeams = await dv.ListRoleTeamHoldersAsync(t, copy.Id, ct).ConfigureAwait(false);
            if (holderTeams.Count > 0)
            {
                readerHolderProblems.Add($"teams [{Ids(holderTeams)}] hold the copy {copy.Id}");
            }
            var foreignUsers = (await dv.ListRoleUsersAsync(t, copy.Id, ct).ConfigureAwait(false))
                .Where(u => !bffUsers.Contains(u.UserId))
                .ToArray();
            if (foreignUsers.Length > 0)
            {
                readerHolderProblems.Add(
                    $"{string.Join(", ", foreignUsers.Take(NamedPrincipalLimit).Select(u => u.ApplicationId is null ? $"person {u.UserId}" : $"application user {u.UserId}"))} " +
                    $"hold the copy {copy.Id}");
            }
        }
        if (readerHolderProblems.Count > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleForeignHolder,
                $"'{DecisionRecordReaderRoleName}' may be held only by the BFF's two application users, but " +
                string.Join("; ", readerHolderProblems) +
                ". Who holds the role is an operator decision; nothing is removed here. Nothing was written.");
        }
        var readerCopies = await dv.FindRolesAsync(t, DecisionRecordReaderRoleName, customerUnit.Id, ct).ConfigureAwait(false);
        if (readerCopies.Count != 1)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleUnresolved,
                $"Business unit '{customerUnit.Name}' ({customerUnit.Id}) has {readerCopies.Count} roles named " +
                $"'{DecisionRecordReaderRoleName}' (expected exactly one). It ships in SpaarkeMaster " +
                $"{DecisionRecordReaderRoleMinimumRelease} or later: import SpaarkeMaster (H6), then resume (Dataverse copies a root " +
                "role into a unit asynchronously). Nothing was written.");
        }
        var readerCopyId = readerCopies[0].Id;
        var readerPending = new List<Guid>();
        foreach (var bffUser in bffUsers)
        {
            if ((await dv.ListUserRolesAsync(t, bffUser, ct).ConfigureAwait(false)).All(r => r.Id != readerCopyId))
            {
                readerPending.Add(bffUser);
            }
        }

        // S13 (read half) — the tables carrying the lock, and their identity for the NULL-flag repair.
        var lockedIdentities = new List<SecureSetupTableIdentity>(lockedTables.Length);
        foreach (var table in lockedTables)
        {
            lockedIdentities.Add(await dv.GetTableIdentityAsync(t, table, ct).ConfigureAwait(false));
        }

        // ============================ PHASE 2 — write what is missing ============================

        // S1 — the unit.
        Guid? businessUnitId = unit?.Id;
        if (businessUnitId is null)
        {
            await Write($"create business unit '{set.BusinessUnitName}' under the root unit {root.Id}", async () =>
                businessUnitId = await dv.CreateBusinessUnitAsync(t, set.BusinessUnitName, root.Id, ct).ConfigureAwait(false))
                .ConfigureAwait(false);
        }

        // S3 — the named owner team.
        Guid? teamId = team?.Id;
        if (teamId is null)
        {
            await Write($"create the Owner team '{OwnerTeamName}' (memberless) in '{set.BusinessUnitName}'", async () =>
                teamId = await dv.CreateOwnerTeamAsync(t, businessUnitId!.Value, OwnerTeamName, OwnerTeamDescription, ct)
                    .ConfigureAwait(false))
                .ConfigureAwait(false);
        }

        // S4 — the role, in the unit.
        Guid? roleId = role?.Id;
        if (roleId is null)
        {
            await Write($"create the role '{set.RoleName}' in '{set.BusinessUnitName}' (setup guide §5.2)", async () =>
                roleId = await dv.CreateRoleAsync(t, businessUnitId!.Value, set.RoleName, RoleDescription, ct)
                    .ConfigureAwait(false))
                .ConfigureAwait(false);
            if (roleId is { } created)
            {
                held = await dv.GetRolePrivilegesAsync(t, created, ct).ConfigureAwait(false);   // what creation injected
            }
        }

        // S5 — each MISSING Read at Basic.
        var missing = wanted.Where(w => held.All(h => h.PrivilegeId != w.Id)).ToArray();
        if (missing.Length > 0)
        {
            await Write($"add Read at {BasicDepth} to '{set.RoleName}': {string.Join(", ", missing.Select(p => p.Name))}",
                () => dv.AddBasicPrivilegesAsync(t, roleId!.Value, businessUnitId!.Value, missing, ct)).ConfigureAwait(false);
        }

        // S6 — strip everything outside the file. ALWAYS after S5 (setup guide §5.4); keep-list = the file's set.
        if (roleId is { } roleToStrip)
        {
            var current = dryRun ? held : await dv.GetRolePrivilegesAsync(t, roleToStrip, ct).ConfigureAwait(false);
            foreach (var outside in current.Where(h => !wantedIds.Contains(h.PrivilegeId)).ToArray())
            {
                await Write($"remove {outside.Name ?? outside.PrivilegeId.ToString()} ({outside.Depth}) from '{set.RoleName}' — not in the codified set",
                    () => dv.RemovePrivilegeAsync(t, roleToStrip, outside.PrivilegeId, ct)).ConfigureAwait(false);
            }
        }
        if (dryRun && (role is null || missing.Length > 0))
        {
            actions.Add($"then remove what Dataverse injects into '{set.RoleName}' on create and on AddPrivilegesRole " +
                        "(SDK/plugin reads, the SharePoint four — setup guide §5.4)");
        }

        // S7 — the role on the named team.
        if (teamId is { } namedTeam && roleId is { } ownerRole)
        {
            var namedTeamRoles = await dv.ListTeamRolesAsync(t, namedTeam, ct).ConfigureAwait(false);
            if (namedTeamRoles.All(r => r.Id != ownerRole))
            {
                await Write($"give '{set.RoleName}' to '{OwnerTeamName}'",
                    () => dv.AssociateTeamRoleAsync(t, namedTeam, ownerRole, ct)).ConfigureAwait(false);
            }
        }
        else
        {
            actions.Add($"give '{set.RoleName}' to '{OwnerTeamName}'");   // dry run: one of the two does not exist yet
        }

        // S8 — contain: the role off the unit's DEFAULT team; System Administrator off both teams (setup guide §5.5).
        Guid? defaultTeamId = null;
        if (businessUnitId is { } unitId)
        {
            var defaultTeams = await dv.FindDefaultTeamsAsync(t, unitId, ct).ConfigureAwait(false);
            if (defaultTeams.Count != 1)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.VerifyFailed,
                    $"Business unit '{set.BusinessUnitName}' ({unitId}) reports {defaultTeams.Count} default teams (expected one).");
            }
            defaultTeamId = defaultTeams[0].Id;
            foreach (var teamRole in await dv.ListTeamRolesAsync(t, defaultTeamId.Value, ct).ConfigureAwait(false))
            {
                if (teamRole.Id == roleId || IsSystemAdministrator(teamRole))
                {
                    var defaultTeam = defaultTeamId.Value;
                    await Write($"remove '{teamRole.Name}' from the unit's default team",
                        () => dv.DisassociateTeamRoleAsync(t, defaultTeam, teamRole.Id, ct)).ConfigureAwait(false);
                }
            }
            if (teamId is { } namedTeamForAdmin)
            {
                foreach (var teamRole in await dv.ListTeamRolesAsync(t, namedTeamForAdmin, ct).ConfigureAwait(false))
                {
                    if (IsSystemAdministrator(teamRole))
                    {
                        await Write($"remove '{teamRole.Name}' from '{OwnerTeamName}'",
                            () => dv.DisassociateTeamRoleAsync(t, namedTeamForAdmin, teamRole.Id, ct)).ConfigureAwait(false);
                    }
                }
            }
        }
        else
        {
            actions.Add($"remove '{SystemAdministratorRoleName}' from the new unit's default team if it arrives holding it");
        }

        // S30 — the External Collaborators unit (and its default team), the role and its privileges: only what is missing.
        // BEFORE S11/S16, so the unit created here is known and its default team is left out of every profile.
        var ecWritten = await ExternalCollaboratorsSetup.WriteAsync(dv, t, ecDefinition, ecWanted, root, externalUnit,
            externalDefaultTeam, ecShape.Role, Write, dryRun, actions, ct, request.ExternalCollaboratorsCreated).ConfigureAwait(false);
        if (ecWritten.Refusal is { } ecWriteRefusal)
        {
            return Refuse(ecWriteRefusal.Class, ecWriteRefusal.Code, ecWriteRefusal.Diagnostic);
        }

        // S11 — every business unit's default team reads the BFF-managed columns (a new unit is a re-run of this step) —
        // except the ontology writer unit's (task 267): it is in NO field-security profile, so the writer inherits none —
        // and the External Collaborators unit's (#3780, OQ-1 (a)), for the same reason: flagged users inherit none (S30
        // created it above when it was missing).
        var allDefaultTeams = (await dv.FindDefaultTeamsAsync(t, null, ct).ConfigureAwait(false))
            .Where(d => d.Id != writerDefaultTeam.Id && d.BusinessUnitId != writerBusinessUnit.Id)
            .Where(d => d.Id != ecWritten.DefaultTeamId && d.BusinessUnitId != ecWritten.UnitId)
            .ToArray();
        var readerTeams = await dv.ListProfileTeamsAsync(t, readerProfileId, ct).ConfigureAwait(false);
        foreach (var defaultTeam in allDefaultTeams.Where(d => !readerTeams.Contains(d.Id)).ToArray())
        {
            await Write($"add default team '{defaultTeam.Name}' ({defaultTeam.Id}) to '{ReaderProfileName}'",
                () => dv.AssociateProfileTeamAsync(t, readerProfileId, defaultTeam.Id, ct)).ConfigureAwait(false);
        }
        if (businessUnitId is null)
        {
            actions.Add($"add the new unit's default team to '{ReaderProfileName}'");
        }

        // S12 — the BFF's application users are writer-profile members.
        foreach (var bffUser in bffUsers.Where(u => writerUsers.All(w => w.UserId != u)).ToArray())
        {
            await Write($"add BFF application user {bffUser} to '{WriterProfileName}'",
                () => dv.AssociateProfileUserAsync(t, writerProfileId, bffUser, ct)).ConfigureAwait(false);
        }

        // S16 — as S11: every business unit's default team reads the identity-binding columns (the writer unit's and the
        // External Collaborators unit's excepted).
        var linkReaderTeams = await dv.ListProfileTeamsAsync(t, linkReaderProfileId, ct).ConfigureAwait(false);
        foreach (var defaultTeam in allDefaultTeams.Where(d => !linkReaderTeams.Contains(d.Id)).ToArray())
        {
            await Write($"add default team '{defaultTeam.Name}' ({defaultTeam.Id}) to '{IdentityLinkReaderProfileName}'",
                () => dv.AssociateProfileTeamAsync(t, linkReaderProfileId, defaultTeam.Id, ct)).ConfigureAwait(false);
        }
        if (businessUnitId is null)
        {
            actions.Add($"add the new unit's default team to '{IdentityLinkReaderProfileName}'");
        }

        // S17 — as S12: the BFF's application users are the link-writer profile's members.
        foreach (var bffUser in bffUsers.Where(u => linkWriterUsers.All(w => w.UserId != u)).ToArray())
        {
            await Write($"add BFF application user {bffUser} to '{IdentityLinkWriterProfileName}'",
                () => dv.AssociateProfileUserAsync(t, linkWriterProfileId, bffUser, ct)).ConfigureAwait(false);
        }

        // S20 — the BFF's application users are standing-grant profile members (Read is what the BFF needs; membership is the
        // only way to get it). Other members are grant-privileged administrators and are never touched.
        foreach (var bffUser in bffUsers.Where(u => standingUsers.All(m => m.UserId != u)).ToArray())
        {
            await Write($"add BFF application user {bffUser} to '{StandingGrantProfileName}'",
                () => dv.AssociateProfileUserAsync(t, standingProfileId, bffUser, ct)).ConfigureAwait(false);
        }

        // S23 - the BFF's runtime identity holds the customer-unit copy of "Spaarke Ontology Service". Other application users
        // that hold the role (the app-registration user included) are allowed and never touched.
        if (runtimeUserRoles.All(r => r.Id != ontologyRoleId))
        {
            await Write($"give BFF runtime user {runtimeUser} the role '{OntologyServiceRoleName}'",
                () => dv.AssociateUserRoleAsync(t, runtimeUser, ontologyRoleId, ct)).ConfigureAwait(false);
        }

        // S24 - the ontology writer holds its own unit's copy of "Spaarke Ontology Service" and is in all three writer profiles.
        if (writerRoles.All(r => r.Id != writerRoleId))
        {
            await Write($"give ontology writer user {writerUser} the role '{OntologyServiceRoleName}' (its unit's copy {writerRoleId})",
                () => dv.AssociateUserRoleAsync(t, writerUser, writerRoleId, ct)).ConfigureAwait(false);
        }
        foreach (var profile in writerProfiles.Where(p => p.Users.All(u => u.UserId != writerUser)).ToArray())
        {
            await Write($"add ontology writer user {writerUser} to '{profile.Name}'",
                () => dv.AssociateProfileUserAsync(t, profile.Id, writerUser, ct)).ConfigureAwait(false);
        }

        // S32 - the monitoring-flag profiles' missing memberships (the ones the read half found).
        await MonitoringFlagProfilesSetup.WriteAsync(dv, t, monitoringFlag, Write, ct).ConfigureAwait(false);

        // S25 - the customer unit's default team holds the customer-unit copy of "Spaarke Basic User". Only the missing
        // association is written; no role is ever removed from the team.
        if (customerDefaultTeamRoles.All(r => r.Id != basicUserRole.Id))
        {
            await Write($"give the customer unit's default team '{customerDefaultTeam.Name}' ({customerDefaultTeam.Id}) the role " +
                        $"'{BasicUserRoleName}' ({basicUserRole.Id})",
                () => dv.AssociateTeamRoleAsync(t, customerDefaultTeam.Id, basicUserRole.Id, ct)).ConfigureAwait(false);
        }

        // S29 - each BFF application user (the app registration's and the managed identity's) holds the customer-unit copy of
        // "Spaarke Decision Record Reader", beside System Administrator. Only the missing association is written; nothing is removed.
        foreach (var bffUser in readerPending)
        {
            await Write($"give BFF application user {bffUser} the role '{DecisionRecordReaderRoleName}' (its unit's copy {readerCopyId})",
                () => dv.AssociateUserRoleAsync(t, bffUser, readerCopyId, ct)).ConfigureAwait(false);
        }

        // S13 — no NULL secure flag may remain (a new environment has none; an upgraded one has the pre-column rows). It
        // runs before the BFF deploy because H9 waits for H7b, and a task-150 BFF refuses an EMPTY flag.
        foreach (var table in lockedIdentities)
        {
            var refusal = await RepairNullFlagsAsync(dv, t, table, dryRun, actions, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.VerifyFailed, refusal);
            }
        }

        // S31 — the product content owner team (its creator's membership removed at once), the role (injected privileges off
        // after the create and after AddPrivilegesRole), and LAST the root role on the team: the association is the last write
        // of H7b, so nothing written after it can leave the team holding a role that is not yet in its codified shape.
        ProductContentOwnerWritten? pcWritten = null;
        if (pcShape is not null)
        {
            pcWritten = await ProductContentOwnerTeamSetup.WriteAsync(dv, t, pcDefinition, pcWanted, root, pcShape, Write, dryRun, actions, ct)
                .ConfigureAwait(false);
            if (pcWritten.Refusal is { } pcWriteRefusal)
            {
                return Refuse(pcWriteRefusal.Class, pcWriteRefusal.Code, pcWriteRefusal.Diagnostic);
            }
        }

        if (dryRun)
        {
            return new SecureRecordSetupOutcome.Planned(actions.ToArray());
        }

        // ============================ PHASE 3 — verify (S9) ============================

        // S24 (#3780): the External Collaborators unit re-read by name (refused below, after the writer's re-check), so a
        // unit created while H7b ran is neither demanded by the verify nor missed by the profile re-check.
        var externalAfter = await ResolveExternalCollaboratorsUnitAsync(dv, t, root, customerUnit.Id, ct).ConfigureAwait(false);
        var problems = await VerifyAsync(dv, t, set, wantedIds, businessUnitId!.Value, teamId!.Value, roleId!.Value,
            defaultTeamId!.Value, [(readerProfileId, ReaderProfileName), (linkReaderProfileId, IdentityLinkReaderProfileName)],
            [(writerProfileId, WriterProfileName), (linkWriterProfileId, IdentityLinkWriterProfileName)],
            standingProfileId, bffUsers, lockedIdentities, writerDefaultTeam.Id,
            [.. new[] { externalDefaultTeam?.Id, ecWritten.DefaultTeamId, externalAfter.DefaultTeam?.Id }.OfType<Guid>()], ct).ConfigureAwait(false);
        // S25 verify: the association is visible (missing = a write not yet visible, Resumable).
        var basicUserHeld = (await dv.ListTeamRolesAsync(t, customerDefaultTeam.Id, ct).ConfigureAwait(false))
            .Any(r => r.Id == basicUserRole.Id);
        if (!basicUserHeld)
        {
            problems.Add($"the customer unit's default team {customerDefaultTeam.Id} does not hold '{BasicUserRoleName}' " +
                         $"({basicUserRole.Id}) after it was given");
        }
        // S29 verify: every BFF application user shows the reader role (missing = a write not yet visible, Resumable).
        var readerNotHeld = new List<Guid>();
        foreach (var bffUser in bffUsers)
        {
            if ((await dv.ListUserRolesAsync(t, bffUser, ct).ConfigureAwait(false)).All(r => r.Id != readerCopyId))
            {
                readerNotHeld.Add(bffUser);
                problems.Add($"BFF application user {bffUser} does not hold '{DecisionRecordReaderRoleName}' ({readerCopyId}) after it was assigned");
            }
        }
        var ontologyNotHeld = (await dv.ListUserRolesAsync(t, runtimeUser, ct).ConfigureAwait(false)).All(r => r.Id != ontologyRoleId);
        if (ontologyNotHeld)
        {
            problems.Add($"BFF runtime user {runtimeUser} does not hold '{OntologyServiceRoleName}' ({ontologyRoleId}) after it was assigned");
        }
        // S32 verify: the read half again. What it refuses now appeared during the run; a membership still missing is a write
        // not yet visible (Resumable), returned below, after the checks that quarantine.
        var monitoringFlagAfter = await MonitoringFlagProfilesSetup.ReadAsync(dv, t, bffApplicationUsers, writerUser,
            request.ApplicationIds, ct).ConfigureAwait(false);
        if (monitoringFlagAfter.Refusal is { } monitoringFlagAfterRefusal)
        {
            return Refuse(monitoringFlagAfterRefusal.Class, monitoringFlagAfterRefusal.Code,
                monitoringFlagAfterRefusal.Diagnostic + " (Re-read after the writes.)");
        }
        // S24 verify. A missing role or membership is a write not yet visible (Resumable). Anything MORE than that appeared
        // between the read and now, and nothing here removes it (QuarantineRequired, like the read half).
        var writerProblems = new List<string>();
        var writerExtras = new List<string>();
        var writerRoleIds = (await dv.ListUserRolesAsync(t, writerUser, ct).ConfigureAwait(false)).Select(r => r.Id).ToHashSet();
        if (!writerRoleIds.Contains(writerRoleId))
        {
            writerProblems.Add($"ontology writer user {writerUser} does not hold '{OntologyServiceRoleName}' ({writerRoleId}) after it was assigned");
        }
        if (writerRoleIds.Any(id => id != writerRoleId))
        {
            writerExtras.Add($"ontology writer user {writerUser} holds roles [{Ids(writerRoleIds)}], expected exactly " +
                             $"'{OntologyServiceRoleName}' ({writerRoleId})");
        }
        foreach (var profile in writerProfiles)
        {
            var members = (await dv.ListProfileUsersAsync(t, profile.Id, ct).ConfigureAwait(false)).Select(u => u.UserId).ToHashSet();
            var memberTeams = await dv.ListProfileTeamsAsync(t, profile.Id, ct).ConfigureAwait(false);
            if (!members.Contains(writerUser))
            {
                writerProblems.Add($"the ontology writer {writerUser} is not a member of '{profile.Name}' after it was added");
            }
            if (members.Any(id => id != writerUser) || memberTeams.Count > 0)
            {
                writerExtras.Add($"'{profile.Name}' members are users [{Ids(members)}] and teams [{Ids(memberTeams)}], " +
                                 $"expected only the ontology writer {writerUser}");
            }
        }
        var (verifyTeamAccess, verifyOtherProfiles) = await OntologyWriterExtraAccessAsync(dv, t, writerUser, writerDefaultTeam,
            writerAllowedProfiles, ct).ConfigureAwait(false);
        if (verifyTeamAccess is not null)
        {
            writerExtras.Add(verifyTeamAccess);
        }
        if (verifyOtherProfiles is not null)
        {
            writerExtras.Add(verifyOtherProfiles);
        }
        if (writerExtras.Count > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured,
                "The ontology writer holds more than its role and its allowed profiles after the writes: " +
                string.Join("; ", writerExtras.Concat(writerProblems).Concat(problems)) +
                ". Something changed the writer between the read and the re-read; nothing is removed here - an operator decides.");
        }
        // S24 verify (#3780): the unit is looked up by name AGAIN — it may have been created while H7b ran (an operator's
        // Set-ExternalCollaboratorRole.ps1 -Apply), after which S11/S16 took its team for an ordinary default team. Its team
        // in any profile now is refused as at the read, and so is a unit that would be refused at the read.
        if (externalAfter.Refusal is { } externalAfterRefusal)
        {
            return Refuse(externalAfterRefusal.Class, externalAfterRefusal.Code,
                externalAfterRefusal.Diagnostic + " (Re-read after the writes.) Nothing is removed here.");
        }
        if (externalAfter.DefaultTeam is { } externalTeamAfter
            && await ExternalCollaboratorsTeamProfilesAsync(dv, t, externalTeamAfter, resolvedProfileNames, ct).ConfigureAwait(false)
                is { } externalVerifyAccess)
        {
            var cause = externalTeamAfter.Id != ecWritten.DefaultTeamId
                ? "The unit is not the one H7b read or created, so S11/S16 added its team as an ordinary default team."
                : "Something added it between the read and the re-read (H7b never adds this unit's team to a profile).";
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile,
                $"The {externalVerifyAccess} after the writes. {cause} {ExternalCollaboratorsTeamRemedy} Nothing is removed here.");
        }
        if (monitoringFlagAfter.Missing.Count > 0)
        {
            return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagNotConfigured,
                string.Join("; ", monitoringFlagAfter.Missing.Select(m => $"application user {m.UserId} is not a member of '{m.ProfileName}'")) +
                " after the writes.");
        }
        // S30 verify: the unit H7b read or created is the one Dataverse finds by name, and its team and role have the codified
        // shape. Declared privileges not yet visible are a write still applying (Resumable); any other gap appeared between the
        // read and now, and nothing here removes it (QuarantineRequired).
        if (externalAfter.Unit is null || externalAfter.Unit.Id != ecWritten.UnitId)
        {
            problems.Add($"the External Collaborators unit {ecWritten.UnitId} is not the one Dataverse finds by name after the writes " +
                         $"({externalAfter.Unit?.Id.ToString() ?? "none"})");
        }
        else
        {
            var ecAfter = await ExternalCollaboratorsSetup.ReadShapeAsync(dv, t, ecDefinition, ecWanted, externalAfter.Unit,
                externalAfter.DefaultTeam, ct).ConfigureAwait(false);
            if (ecAfter.Role is null || ecAfter.Role.Id != ecWritten.RoleId)
            {
                problems.Add($"'{ecDefinition.RoleName}' {ecWritten.RoleId} is not the role found in the External Collaborators unit " +
                             $"after the writes ({ecAfter.Role?.Id.ToString() ?? "none"})");
            }
            var ecGaps = ecAfter.Findings.Where(f => !f.MissingOnly).ToArray();
            if (ecGaps.Length > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, ecGaps[0].Code,
                    "After the writes: " + string.Join("; ", ecGaps.Select(f => f.Text)) + $". {ExternalCollaboratorsSetup.Remedy}");
            }
            problems.AddRange(ecAfter.Findings.Select(f => f.Text));
        }
        problems.AddRange(writerProblems);
        if (problems.Count > 0)
        {
            return Refuse(FailureClass.Resumable,
                ontologyNotHeld && problems.Count == 1
                    ? SecureRecordSetupRejectionCodes.OntologyServiceRoleNotHeld
                    : readerNotHeld.Count > 0 && readerNotHeld.Count == problems.Count
                        ? SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleNotHeld
                    : writerProblems.Count == problems.Count
                        ? SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured
                        : SecureRecordSetupRejectionCodes.VerifyFailed,
                "The re-read state is not the codified one: " + string.Join("; ", problems) +
                ". Dataverse may still be applying a write; resume re-runs every step (each reads first).");
        }

        // S31 verify (condition 7): the team in the root, an Owner team, not default, no member, holding the root role alone;
        // the role holding exactly the file at Basic; the root role and every copy held by no user and by this team only. A
        // gap that is only "missing" is a write not yet visible (Resumable); anything more refuses QuarantineRequired.
        ProductContentOwnerSetupResult pcResult;
        if (pcShape is null)
        {
            pcResult = ProductContentOwnerTeamSetup.DeferredResult(pcWanted.DeferredBecause!);
        }
        else
        {
            var pcAfter = await ProductContentOwnerTeamSetup.ReadShapeAsync(dv, t, pcDefinition, pcWanted, root, ct).ConfigureAwait(false);
            if (ProductContentOwnerTeamSetup.Verify(pcAfter, pcWritten!, pcDefinition.TeamName, pcDefinition.RoleName) is { } pcVerifyRefusal)
            {
                return Refuse(pcVerifyRefusal.Class, pcVerifyRefusal.Code, pcVerifyRefusal.Diagnostic);
            }
            pcResult = ProductContentOwnerTeamSetup.ConfiguredResult(pcAfter);
        }

        return new SecureRecordSetupOutcome.Applied(actions.ToArray(), new SecureRecordSetupState(
            businessUnitId.Value, teamId.Value, roleId.Value, wanted.Count, lockedTables, notes.ToArray())
        {
            ProductContentOwners = pcResult,
        });
    }

    private static async Task<string?> RepairNullFlagsAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, SecureSetupTableIdentity table, bool dryRun,
        List<string> actions, CancellationToken ct)
    {
        var rows = await dv.ListRowsWithNullColumnAsync(t, table, SecureFlagColumn, NullRowPageSize, ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return null;
        }
        if (dryRun)
        {
            actions.Add($"set {SecureFlagColumn} = false on {rows.Count}{(rows.Count == NullRowPageSize ? "+" : string.Empty)} " +
                        $"row(s) of {table.LogicalName} where it is NULL");
            return null;
        }

        var repaired = new HashSet<Guid>();
        while (rows.Count > 0)
        {
            foreach (var row in rows)
            {
                if (!repaired.Add(row))
                {
                    return $"{table.LogicalName} row {row} still reads {SecureFlagColumn} = NULL after it was set to false";
                }
                await dv.SetColumnFalseAsync(t, table, row, SecureFlagColumn, ct).ConfigureAwait(false);
            }
            rows = await dv.ListRowsWithNullColumnAsync(t, table, SecureFlagColumn, NullRowPageSize, ct).ConfigureAwait(false);
        }
        actions.Add($"set {SecureFlagColumn} = false on {repaired.Count} row(s) of {table.LogicalName} where it was NULL");
        return null;
    }

    private static async Task<List<string>> VerifyAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, SecureRecordOwnerRoleSet set, IReadOnlySet<Guid> wantedIds,
        Guid businessUnitId, Guid teamId, Guid roleId, Guid defaultTeamId,
        IReadOnlyList<(Guid Id, string Name)> readerProfiles, IReadOnlyList<(Guid Id, string Name)> writerProfiles,
        Guid standingProfileId, IReadOnlyList<Guid> bffUsers, IReadOnlyList<SecureSetupTableIdentity> lockedTables,
        Guid ontologyWriterDefaultTeamId, IReadOnlyCollection<Guid> externalCollaboratorsDefaultTeamIds, CancellationToken ct)
    {
        var problems = new List<string>();

        var held = await dv.GetRolePrivilegesAsync(t, roleId, ct).ConfigureAwait(false);
        var heldIds = held.Select(h => h.PrivilegeId).ToHashSet();
        var absent = wantedIds.Where(id => !heldIds.Contains(id)).ToArray();
        var extra = held.Where(h => !wantedIds.Contains(h.PrivilegeId)).ToArray();
        var wrongDepth = held.Where(h => wantedIds.Contains(h.PrivilegeId) && !Same(h.Depth, BasicDepth)).ToArray();
        if (absent.Length > 0 || extra.Length > 0 || wrongDepth.Length > 0 || held.Count != wantedIds.Count)
        {
            problems.Add($"'{set.RoleName}' holds {held.Count} privileges, the file lists {wantedIds.Count} " +
                         $"(missing [{Ids(absent)}], outside the file [{string.Join(", ", extra.Take(NamedPrincipalLimit).Select(h => h.Name ?? h.PrivilegeId.ToString()))}], " +
                         $"not at {BasicDepth} [{string.Join(", ", wrongDepth.Take(NamedPrincipalLimit).Select(h => h.Name ?? h.PrivilegeId.ToString()))}])");
        }

        var teamHolders = await dv.ListRoleTeamHoldersAsync(t, roleId, ct).ConfigureAwait(false);
        if (teamHolders.Count != 1 || teamHolders[0] != teamId)
        {
            problems.Add($"'{set.RoleName}' is held by teams [{Ids(teamHolders)}], expected only '{OwnerTeamName}' ({teamId})");
        }
        var userHolders = await dv.ListRoleUserHoldersAsync(t, roleId, ct).ConfigureAwait(false);
        if (userHolders.Count > 0)
        {
            problems.Add($"'{set.RoleName}' is held directly by users [{Ids(userHolders)}]");
        }

        var members = await dv.ListTeamMembersAsync(t, teamId, NamedPrincipalLimit, ct).ConfigureAwait(false);
        if (members.Count > 0)
        {
            problems.Add($"'{OwnerTeamName}' has members [{Ids(members)}]");
        }
        var users = await dv.ListBusinessUnitUsersAsync(t, businessUnitId, NamedPrincipalLimit, ct).ConfigureAwait(false);
        if (users.Count > 0)
        {
            problems.Add($"'{set.BusinessUnitName}' holds users [{Ids(users)}]");
        }

        foreach (var (teamLabel, id) in new[] { ("the unit's default team", defaultTeamId), ($"'{OwnerTeamName}'", teamId) })
        {
            var admin = (await dv.ListTeamRolesAsync(t, id, ct).ConfigureAwait(false))
                .Where(IsSystemAdministrator).ToArray();
            if (admin.Length > 0)
            {
                problems.Add($"{teamLabel} still holds '{SystemAdministratorRoleName}'");
            }
        }

        // S11/S16: every default team but the ontology writer unit's in each reader profile, and that one in neither (task
        // 267); the External Collaborators unit's team, where that unit exists, is not demanded either (#3780, OQ-1 (a)) —
        // the post-write re-check refuses it in any profile; S12/S17: each writer profile = the BFF's application users.
        var allDefaultTeams = (await dv.FindDefaultTeamsAsync(t, null, ct).ConfigureAwait(false))
            .Where(d => d.Id != ontologyWriterDefaultTeamId && !externalCollaboratorsDefaultTeamIds.Contains(d.Id)).ToArray();
        foreach (var (readerProfileId, readerProfileName) in readerProfiles)
        {
            var readerTeams = await dv.ListProfileTeamsAsync(t, readerProfileId, ct).ConfigureAwait(false);
            var unread = allDefaultTeams.Where(d => !readerTeams.Contains(d.Id)).Select(d => d.Id).ToArray();
            if (unread.Length > 0)
            {
                problems.Add($"default teams [{Ids(unread)}] are not in '{readerProfileName}'");
            }
            if (readerTeams.Contains(ontologyWriterDefaultTeamId))
            {
                problems.Add($"the ontology writer unit's default team {ontologyWriterDefaultTeamId} is in '{readerProfileName}'");
            }
        }

        foreach (var (writerProfileId, writerProfileName) in writerProfiles)
        {
            var writerUsers = (await dv.ListProfileUsersAsync(t, writerProfileId, ct).ConfigureAwait(false))
                .Select(u => u.UserId).ToHashSet();
            var writerTeams = await dv.ListProfileTeamsAsync(t, writerProfileId, ct).ConfigureAwait(false);
            if (!writerUsers.SetEquals(bffUsers) || writerTeams.Count > 0)
            {
                problems.Add($"'{writerProfileName}' members are users [{Ids(writerUsers)}] and teams [{Ids(writerTeams)}], " +
                             $"expected exactly the BFF's application users [{Ids(bffUsers)}]");
            }
        }

        // S20: every BFF application user is a standing-grant profile member (other members are allowed).
        var standingMembers = (await dv.ListProfileUsersAsync(t, standingProfileId, ct).ConfigureAwait(false))
            .Select(u => u.UserId).ToHashSet();
        var notStanding = bffUsers.Where(u => !standingMembers.Contains(u)).ToArray();
        if (notStanding.Length > 0)
        {
            problems.Add($"BFF application users [{Ids(notStanding)}] are not members of '{StandingGrantProfileName}'");
        }

        foreach (var table in lockedTables)
        {
            var nulls = await dv.ListRowsWithNullColumnAsync(t, table, SecureFlagColumn, 1, ct).ConfigureAwait(false);
            if (nulls.Count > 0)
            {
                problems.Add($"{table.LogicalName} still has rows with {SecureFlagColumn} NULL");
            }
        }

        return problems;
    }

    private static async Task<(Guid? Id, string? Refusal)> ResolveProfileAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, string name, CancellationToken ct)
    {
        var profiles = await dv.FindFieldSecurityProfilesAsync(t, name, ct).ConfigureAwait(false);
        return profiles.Count == 1
            ? (profiles[0], null)
            : (null, $"Field-security profile '{name}': found {profiles.Count} (expected exactly one). It ships in " +
                     "SpaarkeMaster (unified-access-control-r2 tasks 133/141/150) — import the package (H6), then resume. " +
                     "Nothing was written.");
    }

    private static bool IsDeepOrGlobal(string depth) => Same(depth, "Deep") || Same(depth, "Global");

    private static bool IsSystemAdministrator(SecureSetupRole role) => role.RoleTemplateId == SystemAdministratorRoleTemplateId;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A field permission's read/create/update, or "(none)" when there is no row.</summary>
    private static string Rights(SecureSetupFieldPermission? p)
        => p is null ? "(none)" : $"{p.CanRead}/{p.CanCreate}/{p.CanUpdate}";

    /// <summary>
    /// What one shipped BFF-managed column lock (S26, S27, S28) refuses with, and the words its messages use.
    /// <paramref name="LockDescription"/> names the lock ("the invoice amounts and firm (ebilling task 166)");
    /// <paramref name="Harm"/> says what an incomplete lock lets a user do; <paramref name="OwnerRule"/> is the sentence a
    /// stray writer breaks; <paramref name="Remedy"/> ends an incomplete-lock message.
    /// </summary>
    private sealed record BffManagedColumnLock(
        string IncompleteCode, string OtherWriterCode, string LockDescription, string Harm, string OwnerRule, string Remedy);

    /// <summary>A refusal a lock check returns; the caller turns it into the procedure's outcome.</summary>
    private sealed record LockRefusal(FailureClass Class, string Code, string Diagnostic);

    private static readonly BffManagedColumnLock InvoiceMoneyLock = new(
        SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete,
        SecureRecordSetupRejectionCodes.InvoiceMoneyLockOtherWriter,
        "the invoice amounts and firm (ebilling task 166)",
        "a user could set them",
        "Only the BFF sets an invoice's amounts and firm (EB-D-200); who else may is an owner decision.",
        InvoiceMoneyLockRemedy);

    private static readonly BffManagedColumnLock InvoiceFamilyLock = new(
        SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete,
        SecureRecordSetupRejectionCodes.InvoiceFamilyLockOtherWriter,
        "the invoice family's core-record lookups and invoice links (#2799)",
        "a user could re-file an invoice-family row past the BFF's checks",
        "Only the BFF writes what an invoice-family row is filed under and which invoice it belongs to (#2799); who else may " +
        "is an owner decision.",
        InvoiceFamilyLockRemedy);

    private static readonly BffManagedColumnLock MessageAccessLock = new(
        SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete,
        SecureRecordSetupRejectionCodes.MessageAccessLockOtherWriter,
        "the message-access columns (field-mapping tasks 054b, 056b)",
        "a user could change who may read a message",
        "Only the BFF writes who may read a message (field-mapping task 054b); who else may is an owner decision.",
        MessageAccessLockRemedy);

    /// <summary>
    /// S26/S27/S28: one shipped BFF-managed column lock on <paramref name="table"/>.<paramref name="column"/> is whole — the
    /// column exists and is secured, the Readers profile reads it (4), the Writers profile reads, creates and updates it
    /// (4/4/4) — and no profile but the Writers and the platform System Administrator profile (by its fixed ID, never by name)
    /// may create or update it. Grants on a column of the same name on ANOTHER table are ignored. Reads only.
    /// </summary>
    /// <returns>Null when the lock is whole; otherwise Resumable (incomplete) or QuarantineRequired (another writer).</returns>
    private static async Task<LockRefusal?> CheckBffManagedColumnLockAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, string table, string column,
        Guid readerProfileId, Guid writerProfileId, BffManagedColumnLock lockRule, CancellationToken ct)
    {
        var columnPermissions = (await dv.ListFieldPermissionsAsync(t, column, ct).ConfigureAwait(false))
            .Where(p => Same(p.EntityName, table))
            .ToArray();
        var secured = await dv.IsAttributeSecuredAsync(t, table, column, ct).ConfigureAwait(false);
        var reader = columnPermissions.FirstOrDefault(p => p.ProfileId == readerProfileId);
        var writer = columnPermissions.FirstOrDefault(p => p.ProfileId == writerProfileId);
        if (secured != true
            || reader is null || reader.CanRead != FieldPermissionAllowed
            || writer is null || writer.CanRead != FieldPermissionAllowed || writer.CanCreate != FieldPermissionAllowed
            || writer.CanUpdate != FieldPermissionAllowed)
        {
            // An absent column is not a weak lock: say so, so the message is true (the code and class are the same).
            var finding = secured is null
                ? $"{table}.{column} does not exist in this environment, so the SpaarkeMaster release that creates it and " +
                  $"ships the lock on {lockRule.LockDescription} has not been imported here."
                : $"The package's lock on {lockRule.LockDescription} is incomplete: {lockRule.Harm}.";
            return new LockRefusal(FailureClass.Resumable, lockRule.IncompleteCode,
                $"{table}.{column}: IsSecured={secured?.ToString() ?? "(no such column)"}, " +
                $"'{ReaderProfileName}' read={reader?.CanRead.ToString() ?? "(none)"}, " +
                $"'{WriterProfileName}' read/create/update={Rights(writer)} (expected secured, 4, 4/4/4). {finding} " +
                lockRule.Remedy);
        }
        var otherWriters = columnPermissions
            .Where(p => p.ProfileId != writerProfileId
                        && p.ProfileId != SystemAdministratorFieldSecurityProfileId
                        && (p.CanCreate == FieldPermissionAllowed || p.CanUpdate == FieldPermissionAllowed))
            .ToArray();
        if (otherWriters.Length > 0)
        {
            return new LockRefusal(FailureClass.QuarantineRequired, lockRule.OtherWriterCode,
                $"Profiles other than '{WriterProfileName}' may create or update {table}.{column}: " +
                $"{string.Join(", ", otherWriters.Take(NamedPrincipalLimit).Select(p => $"{p.ProfileId} read/create/update={Rights(p)}"))}" +
                (otherWriters.Any(p => p.ProfileId == readerProfileId)
                    ? $" — '{ReaderProfileName}' among them, so every user (every default team is its member)" : string.Empty) +
                $". {lockRule.OwnerRule} Nothing is removed here. Nothing was written.");
        }
        return null;
    }

    /// <summary>
    /// S24: what the ontology writer would hold beyond its own role and profiles - roles inherited through a team (any team
    /// other than its unit's default team, or a role on that default team), direct membership of any other profile, and
    /// (task 267) its unit's default team in ANY field-security profile. Each is null when there is none.
    /// </summary>
    private static async Task<(string? TeamAccess, string? OtherProfiles)> OntologyWriterExtraAccessAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, Guid writerUser, SecureSetupTeam writerDefaultTeam,
        IReadOnlyCollection<Guid> writerProfileIds, CancellationToken ct)
    {
        var teams = await dv.ListUserTeamsAsync(t, writerUser, ct).ConfigureAwait(false);
        var otherTeams = teams.Where(team => team.Id != writerDefaultTeam.Id).ToArray();
        var inherited = (await dv.ListTeamRolesAsync(t, writerDefaultTeam.Id, ct).ConfigureAwait(false))
            .Select(role => $"'{role.Name}' {role.Id} through '{writerDefaultTeam.Name}' {writerDefaultTeam.Id}")
            .ToArray();
        var teamAccess = otherTeams.Length > 0 || inherited.Length > 0
            ? $"ontology writer user {writerUser} is in teams other than its unit's default team " +
              $"[{string.Join(", ", otherTeams.Select(team => $"'{team.Name}' {team.Id}"))}] and inherits roles from that " +
              $"default team [{string.Join(", ", inherited)}]"
            : null;

        var otherProfiles = (await dv.ListUserProfilesAsync(t, writerUser, ct).ConfigureAwait(false))
            .Where(id => !writerProfileIds.Contains(id)).ToArray();
        var teamProfiles = await dv.ListTeamProfilesAsync(t, writerDefaultTeam.Id, ct).ConfigureAwait(false);
        var profileProblems = new List<string>();
        if (otherProfiles.Length > 0)
        {
            profileProblems.Add($"ontology writer user {writerUser} is a direct member of other field-security profiles [{Ids(otherProfiles)}]");
        }
        if (teamProfiles.Count > 0)
        {
            profileProblems.Add($"the ontology writer unit's default team '{writerDefaultTeam.Name}' {writerDefaultTeam.Id} is a " +
                                $"member of field-security profiles [{Ids(teamProfiles)}] (it must be in none)");
        }
        return (teamAccess, profileProblems.Count > 0 ? string.Join("; ", profileProblems) : null);
    }

    /// <summary>
    /// S24 (#3780): the remedy when the External Collaborators unit's default team is in a field-security profile. Agreed with
    /// unified-access-control-r2, which has no removal script: its scripts only report.
    /// </summary>
    private const string ExternalCollaboratorsTeamRemedy =
        "Remove the External Collaborators unit's default team from every profile it holds (an operator step, owner OK), then " +
        "confirm with scripts/Set-ExternalCollaboratorRole.ps1 -EnvironmentUrl <url> -Verify, which names any profile the team " +
        "still holds.";

    /// <summary>
    /// S24 (#3780, OQ-1 (a)): the field-security profiles the External Collaborators unit's default team is a member of — it
    /// must be in none, reader or writer — each named where H7b knows it by name (display names only; the name reads happen
    /// only when there is something to report). Null when none.
    /// </summary>
    private static async Task<string?> ExternalCollaboratorsTeamProfilesAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, SecureSetupTeam externalDefaultTeam,
        IEnumerable<(Guid Id, string Name)> resolvedProfileNames, CancellationToken ct)
    {
        var teamProfiles = await dv.ListTeamProfilesAsync(t, externalDefaultTeam.Id, ct).ConfigureAwait(false);
        if (teamProfiles.Count == 0)
        {
            return null;
        }
        var knownProfileNames = await KnownProfileNamesAsync(dv, t, resolvedProfileNames, ct).ConfigureAwait(false);
        var shown = teamProfiles.Take(NamedPrincipalLimit)
            .Select(id => knownProfileNames.TryGetValue(id, out var name) ? $"'{name}' {id}" : id.ToString());
        var more = teamProfiles.Count > NamedPrincipalLimit ? $", +{teamProfiles.Count - NamedPrincipalLimit} more" : string.Empty;
        return $"External Collaborators unit's default team '{externalDefaultTeam.Name}' {externalDefaultTeam.Id} is a member of " +
               $"field-security profiles [{string.Join(", ", shown)}{more}] (it must be in none, reader or writer)";
    }

    /// <summary>
    /// S24 (#3780): id → display name of the field-security profiles H7b knows by name (the five it resolves later, the
    /// platform System Administrator profile by its fixed id, and the ontology-writer profiles already resolved). A name that
    /// is missing or ambiguous here is simply not named — this lookup never refuses (the step that resolves it does). Reads only.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, string>> KnownProfileNamesAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, IEnumerable<(Guid Id, string Name)> resolved, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string> { [SystemAdministratorFieldSecurityProfileId] = SystemAdministratorProfileName };
        foreach (var (id, name) in resolved)
        {
            names.TryAdd(id, name);
        }
        foreach (var name in new[] { ReaderProfileName, WriterProfileName, IdentityLinkReaderProfileName, IdentityLinkWriterProfileName, StandingGrantProfileName })
        {
            var found = await dv.FindFieldSecurityProfilesAsync(t, name, ct).ConfigureAwait(false);
            if (found.Count == 1)
            {
                names.TryAdd(found[0], name);
            }
        }
        return names;
    }

    /// <summary>S24 (#3780): the External Collaborators unit and its default team, or why it is refused.</summary>
    private sealed record ExternalCollaboratorsUnit(SecureSetupBusinessUnit? Unit, SecureSetupTeam? DefaultTeam, LockRefusal? Refusal);

    /// <summary>
    /// S24 (#3780, OQ-1 (a)): finds the External Collaborators unit by name. None = (null, null, no refusal) — normal on most
    /// stamps. Refused: two or more units of the name, or a unit with other than one default team (Resumable); a unit that is
    /// the customer's own unit or is not a DIRECT child of the root, the root included (QuarantineRequired; the BFF's
    /// ExternalCollaboratorPlacement.ResolveUnitAsync also treats a unit that is the root or not a direct child of the root
    /// as ambiguous and places nobody). Reads only.
    /// </summary>
    private static async Task<ExternalCollaboratorsUnit> ResolveExternalCollaboratorsUnitAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, SecureSetupBusinessUnit root, Guid customerUnitId,
        CancellationToken ct)
    {
        var units = await dv.FindBusinessUnitsByNameAsync(t, ExternalCollaboratorsBusinessUnitName, ct).ConfigureAwait(false);
        if (units.Count > 1)
        {
            return new(null, null, new LockRefusal(FailureClass.Resumable,
                SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitUnresolved,
                $"Found {units.Count} business units named '{ExternalCollaboratorsBusinessUnitName}' ({Ids(units.Select(u => u.Id))}). " +
                "Exactly one may exist: every flagged external user lives in it, and its default team is kept out of every " +
                "field-security profile. Resolve the duplicate by hand, then resume."));
        }
        if (units.Count == 0)
        {
            return new(null, null, null);
        }
        var unit = units[0];
        if (unit.Id == customerUnitId)
        {
            return new(null, null, new LockRefusal(FailureClass.QuarantineRequired,
                SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitIsCustomerUnit,
                $"The business unit Dataverse finds for the External Collaborators name '{ExternalCollaboratorsBusinessUnitName}' is " +
                $"the customer's own unit ({unit.Id}, '{unit.Name}', recorded by H10): Dataverse matches business-unit names without " +
                "case or accents, so the customer's display name collides with it. The customer's unit holds the BFF's users and " +
                "its default team reads the BFF-managed columns; it can never be the External Collaborators unit. Renaming a unit " +
                "or moving its users is an owner decision."));
        }
        if (unit.ParentId != root.Id)
        {
            return new(null, null, new LockRefusal(FailureClass.QuarantineRequired,
                SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitWrongParent,
                $"Business unit '{unit.Name}' ({unit.Id}), found for the External Collaborators name, has parent " +
                $"{unit.ParentId?.ToString() ?? "(none — it is the root)"}, not the root unit {root.Id}. It must be a DIRECT child " +
                "of the root (config/external-collaborator-role.json businessUnit.parent); the BFF places no flagged user in it " +
                "otherwise. Re-parenting or renaming a unit is an owner decision."));
        }
        var defaultTeams = await dv.FindDefaultTeamsAsync(t, unit.Id, ct).ConfigureAwait(false);
        if (defaultTeams.Count != 1)
        {
            return new(null, null, new LockRefusal(FailureClass.Resumable,
                SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitUnresolved,
                $"The External Collaborators business unit '{unit.Name}' ({unit.Id}) reports {defaultTeams.Count} default teams " +
                "(expected one)."));
        }
        return new(unit, defaultTeams[0], null);
    }

    internal static string Ids(IEnumerable<Guid> ids)
    {
        var list = ids.ToArray();
        var shown = string.Join(", ", list.Take(NamedPrincipalLimit));
        return list.Length > NamedPrincipalLimit ? $"{shown}, +{list.Length - NamedPrincipalLimit} more" : shown;
    }
}
