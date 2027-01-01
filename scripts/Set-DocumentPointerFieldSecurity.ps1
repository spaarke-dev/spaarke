#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Locks the columns ONLY THE BFF may write with field-level security, while every user still reads them
    (unified-access-control-r2 task 166). Two targets, one mechanism:
      -Target DocumentPointers (default) — sprk_document.sprk_graphdriveid / sprk_graphitemid, the SharePoint Embedded
                                           pointer the BFF follows as the application (owner round 21 item 1 (a)), and
                                           sprk_relocationpending, the relocation ledger (task 166 f1-v1, owner round 37:
                                           it names a source the BFF may later delete, so only the BFF may write it),
                                           and sprk_relocatedversions, the relocation's version record (task 166 f1-v2,
                                           owner round 45 item 1: it says who wrote a moved file's history), and
                                           sprk_graphitemidbound, the BFF-only COPY of sprk_graphitemid (task 171, owner
                                           round 72 item 1 — sprk_graphitemid is in an alternate key and cannot be
                                           secured, so the BFF's pointer check compares it with this copy). Those three
                                           are created already secured; this grants their profiles;
      -Target ReportCatalog              — sprk_report.sprk_pbi_reportid / sprk_workspaceid / sprk_datasetid /
                                           sprk_iscustom, the Power BI pointer the reporting module derives embed
                                           tokens, exports and deletes from (owner round 25 item 6).
      -Target DocumentNarrowingLinks     — sprk_document.sprk_relatedcommunication / sprk_parentdocument, the two
                                           links the external document narrowing walks (unified-access-control-r2
                                           task 188, D7 §6.3 "remaining hole"): a user who clears either one on a
                                           document from an internal-only email (or under a Restricted parent) makes
                                           it visible to partners. Every writer is the BFF, app-only.
      -Target AccessMarkerColumns        — the access markers (unified-access-control-r2 task 191f, #2179 design §3.6,
                                           owner Q1 = a, 2026-11-11): sprk_accesspermission on EVERY table that carries it,
                                           sprk_communication.sprk_isinternalonly and sprk_communicationthread.
                                           sprk_privacystate. Unlike the other targets, internal users keep writing them:
                                           the writer is its OWN profile, "Spaarke Access Marker Writers", held by every
                                           INTERNAL business unit's default team and the BFF application users, and never
                                           by the External Collaborators unit's default team (task 191d), so a flagged
                                           external user can never lower a marker (spike S1 finding F1). That team holds
                                           no reader profile either (owner decision OQ-1 (a), 2026-12-06).
      -Target InvoiceFamilyLinks         — the invoice family's core-record lookups and invoice link (#2799): 24 columns on
                                           six tables, the list in scripts/common/InvoiceFamilyLockedColumns.psd1 (pinned
                                           both ways to the BFF's InvoiceFamilyLockedWrite.LockedColumns). Only the BFF
                                           application user writes them: its caller paths check AS THE PERSON and write
                                           them AS THE APP (#2799 chunks 1-3). The task-133 profiles, like the first three.
      -Target IpRenewalRow, IpRenewalInstruction, IpRightStatus, IpRightBaseDates, IpRightTypeAndParent, IpRightFamily, IpRightLastChangedBy
                                         - the IP module's application-written columns (spaarke-ip-module-r1 DEF-40): the lists in
                                           scripts/common/IpRenewalExpectedSecuredColumns.psd1 (pinned both ways to
                                           RecordTableRules by IpFieldSecurityTargetsGuardTests). Requirements, order and
                                           rollback: the help of scripts/Set-IpFieldSecurity.ps1, their named entry point.
      -Target ProcedurePeople            - who published, re-dated or retired a Procedure Version, retired a Procedure or published a
                                           rate card, and when (ebilling-r1 #4482): ten columns on three tables, created by
                                           scripts/ebilling/Deploy-EbillingProcedurePersonColumns.ps1. The task-133 profiles.
                                           Named entry point: scripts/ebilling/Set-EbillingProcedurePeopleFieldSecurity.ps1.
    Dry run by default; -Apply writes; -Verify checks. scripts/Set-ReportCatalogFieldSecurity.ps1,
    scripts/Set-DocumentNarrowingFieldSecurity.ps1, scripts/Set-AccessMarkerFieldSecurity.ps1 and
    scripts/Set-InvoiceFamilyFieldSecurity.ps1 are the named entry points for the second to fifth targets.

.DESCRIPTION
    WHY. The BFF acts AS THE APPLICATION on what these columns name: it downloads a document's bytes from the item the
    pointer names, and it mints Power BI embed tokens / runs exports / deletes reports for the report a catalog row names.
    Any user with Write on a row could re-point it (MDA form, Xrm.WebApi) and have the BFF act on something else. Round 21
    (documents) and round 25 (the report catalog) decided BOTH controls: this lock (it stops the write) and a server-side
    check before every app-only action (it catches rows forged before the lock); neither alone is sufficient.

    It REUSES task 133's two profiles — it never creates or edits their membership (one mechanism for every column only
    the BFF writes; task 150's Set-SecureFlagFieldSecurity.ps1 uses the same two):
      "Spaarke BFF-Managed Field Readers"  Read; on EVERY business unit's default team (every user keeps reading) but the
                                           reserved units' (the ontology writer unit's, task 267; the External Collaborators
                                           unit's, owner decision OQ-1 (a), 2026-12-06), which hold no profile at all.
      "Spaarke BFF-Managed Field Writers"  Read + Create + Update; the BFF application user(s) ONLY.
    Both, and their members, are created and maintained by scripts/Set-RecordCreatorPersonSchema.ps1.
    AccessMarkerColumns reuses the reader and has its OWN writer, "Spaarke Access Marker Writers" (fixed id, created in
    -SolutionUniqueName by this script's -Apply): Read + Create + Update; members = every internal business unit's
    default team (every default team but the External Collaborators unit's and the ontology writer unit's) and the
    -BffApplicationIds application users. -Apply ADDS a missing internal team or BFF user (before any column is secured,
    so no internal user loses the edit); it never removes a member — a wrong one (the External team, any other team or
    user) is a FAIL that refuses -Apply and fails -Verify. A business unit created later: re-run
    Set-RecordCreatorPersonSchema.ps1 -Apply (reader), then THIS target's -Apply (writer), then -Verify.

    PRECONDITIONS (checked in every mode; -Apply refuses unless all pass):
      (p1) both profiles exist and are in -SolutionUniqueName (AccessMarkerColumns' writer outside a MANAGED -SolutionUniqueName is
           INFO, not a gap: a managed stamp cannot take it by hand until the release carries it, #4228);
      (p2) the reader profile is on EVERY business unit's default team but the reserved units' (else those users read the
           columns EMPTY); a reserved unit's team ON it is a FAIL (scripts/common/OntologyWriterUnit.ps1);
      (p3) the writer profile's members are exactly the -BffApplicationIds application users (no human, no team);
      (p4) nothing outside the BFF still WRITES the columns:
           DocumentPointers — (p4a) EVIDENCE: no web resource deployed in the environment (code pages, form scripts and
                              PCF bundles — every JavaScript and HTML web resource) contains a client write of a locked
                              column: an object key, a computed key, a bracket or dotted assignment, a form setValue
                              (through getAttribute or through getControl(...).getAttribute()), or Reflect.set /
                              defineProperty — directly or through a name bound to the column in the same resource, or
                              any alias of it (task 166 f1-v1 F3 and f1-v2 F-D; Find-PointerWrite in
                              scripts/common/Find-ClientPointerWrite.ps1, the detector the CI guard also runs).
                              Since task 166 f1 the shipped clients create the row WITHOUT the pointer and call the
                              BFF's POST /api/v1/documents/{id}/file, so the scan is satisfiable; a hit names the web
                              resource still carrying an old bundle. (p4b) -ClientNoLongerWritesPointers: the operator's
                              confirmation that no browser can still be running a CACHED older bundle (the scan sees only
                              what is deployed).
           ReportCatalog    — -BffWritesCatalogPointers: the BFF build that registers a catalog row WITHOUT the four
                              columns and stamps them app-only (task 166 f1) is deployed. The Reporting code page never
                              wrote them; until that BFF is live, POST /api/reporting/reports would be refused.
           DocumentNarrowingLinks — EVIDENCE: no deployed JavaScript / HTML web resource writes either link (a Web API
                              bind `sprk_RelatedCommunication@odata.bind` / `sprk_ParentDocument@odata.bind`, or a form
                              getAttribute('<column>').setValue). No client ever wrote them (task 188 scan 2026-10-20:
                              the only client uses are reads), so there is no cached-bundle confirmation.
      (p5) no sprk_fieldmappingrule, sprk_aitopicregistry or sprk_emailupdatefield row targets a locked column (maker
           configuration that writes outside the BFF; it would fail every write it drives once locked);
      (p6) the table is a ROOT component of -SolutionUniqueName with rootcomponentbehavior 0 (include all
           subcomponents), so the secured columns travel with the solution to every other environment;
      (p7) every column to lock exists (DocumentPointers: sprk_relocationpending, sprk_relocatedversions and
           sprk_graphitemidbound are created by scripts/Set-DocumentRelocationSchema.ps1 -Apply, task 166 f1-v1 / f1-v2
           and task 171 round 72).
      AccessMarkerColumns only (its (p3) is the writer rule above; its (p4) counts flagged users still outside the External
      unit (INFORMATIONAL: the other writers are internal users, who keep writing through their unit's team, and the BFF's
      app-only writers; task 191f notes list every writer and its identity) and needs -BffOmitsMarkersFromCallerCreates
      for -Apply: the operator's confirmation that the BFF build whose caller-identity creates (the assistant's
      email.draft) no longer NAME a marker is deployed — CallerWriteAuthorization refuses a caller create that names a
      field-secured column, for internal users too):
      (p8) exactly one business unit carries the External Collaborators name (-ExternalBusinessUnitName, else
           config/external-collaborator-role.json businessUnit.name, task 191d). Without it every flagged user still
           sits in an internal unit whose team writes the markers, so the lock would prove nothing;
      (p9) every table that carries sprk_accesspermission is in the target (a table added later fails until it is);
      (p10) -Apply only: each BFF application user holds System Administrator, so the BFF never reads a marker EMPTY in
           the seconds between securing a column and the grants (the BFF maps an empty Access Permission to "not
           Restricted"). Dry run and -Verify report it as INFO: in the steady state the writer profile gives the read;
      (p11) no profile but the writer (and System Administrator) already grants create or update on a marker — the
           shared reader included — so securing a column never leaves a stray write in place.
      InvoiceFamilyLinks only (#2799; task note projects/unified-access-control-r2/notes/task-2799-invoice-family-field-lock.md
      §5): its (p4) is (p4a) EVIDENCE — no deployed JavaScript / HTML web resource writes a locked column ON A FAMILY TABLE
      (Find-InvoiceFamilyWrite in scripts/common/Find-ClientInvoiceFamilyWrite.ps1, the detector the ArchTest
      InvoiceFamilyFieldLockGuardTests also runs; TABLE-SCOPED, because the column names are ordinary columns of many other
      tables; fed the live navigation property names of the 24 lookups); a payload it cannot read counts (fail closed). A
      lookup whose navigation name is not its column name (ignoring case) is a FAIL too: the BFF writes a locked lookup only
      through '{column}@odata.bind' (#2799 review 2). A
      hit names the web resource still carrying an old bundle: rebuild and deploy it first. (p4b)
      -BffWritesInvoiceFamilyLinksAsApp: the operator's confirmation that the BFF build with #2799 chunks 1-3 is deployed —
      before it, every caller-identity update that sets a locked column (field-mapping push, playbook Update Record, output
      mapping, child-record PATCH, the assistant's update tool) and every generic create that names one
      (CallerWriteAuthorization) is refused once locked. Its (p5) is INFORMATIONAL: the three configuration tables drive
      BFF writers (the field-mapping push, the email proposal apply, the AI topic persister) that write a locked column as
      the application after the person's check, so a configuration row naming one is not a writer outside the BFF.
      sprk_isexternal is NEVER a target column (a masked flag reads blank, and blank is internal; task 114 decision 6):
      the script refuses to start if any target names it.

    STEPS (-Apply), per column, in this order:
      (a0) AccessMarkerColumns only, ONCE before any column: create the writer profile if absent, add the missing
          internal default teams and BFF users, read it back; stop with nothing secured if a member did not land;
      (a) secure the column (IsSecured = true);
      (b) IMMEDIATELY grant the reader profile read=4, then the writer profile read=4 create=4 update=4 (retried while
          the platform propagates the secured state, 0x8004f508). If a grant fails, the column is REVERTED to unsecured
          and the run stops — a secured column with no reader permission reads EMPTY for every non-administrator;
      (c) report any OTHER profile that can create or update the column (FAIL); count System Administrator holders
          (full field access by platform rule, informational; their names only with -ListSystemAdministrators);
      (d) publish the target's tables.

    LIVE ORDER (DocumentPointers): deploy the BFF that attaches files server-side → deploy the clients (code pages, PCFs,
    form scripts) that stop writing the pointer → THIS SCRIPT (dry run: p4a must be OK) → -ClientNoLongerWritesPointers
    -Apply → -Verify → scripts/Invoke-DocumentContainerMigration.ps1 (dry run → -Apply → -Verify) → set
    DocumentPointer__StrictDerivedContainer=true on the BFF (task 166 note §20).
    LIVE ORDER (ReportCatalog): deploy the BFF (task 166 f1) → set PowerBi__AllowedWorkspaces → THIS SCRIPT -Target
    ReportCatalog (dry run) → -BffWritesCatalogPointers -Apply → -Verify.
    LIVE ORDER (AccessMarkerColumns, design §3.19 step 4, task 191i): Set-ExternalCollaboratorRole.ps1 -Apply (the unit
    and role) → Set-RecordCreatorPersonSchema.ps1 -Apply (the reader on the new unit's team) → deploy the BFF whose
    caller creates no longer name a marker → THIS SCRIPT (dry run) → -BffOmitsMarkersFromCallerCreates -Apply (step (a0)
    first creates the writer profile and adds its members, then (a)-(d)) → -Verify. After every later SpaarkeMaster
    import, run -Verify: the solution source does not carry IsSecured for these columns, so an import may clear it;
    -Apply again restores it.
    LIVE ORDER (InvoiceFamilyLinks, #2799): deploy the BFF with #2799 chunks 1-3 → rebuild and deploy every web resource
    (p4a) names (dev 2026-11-13: sprk_creatematterwizard, sprk_spaarkeai, sprk_createinvoicewizard, from 045g source) →
    THIS SCRIPT -Target InvoiceFamilyLinks (dry run; every precondition OK) → owner approval →
    -BffWritesInvoiceFamilyLinksAsApp -Apply → -Verify. Agents run the dry run and -Verify only.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF's Dataverse application users (dev: 5967251e-171c-46fe-a6c2-ef843c90309d and,
    while it is still an application user, 1e40baad-e065-4aea-a8d4-4b7ab273458c). Per-customer input (D-13), never
    hard-coded.

.PARAMETER Target
    DocumentPointers (default), ReportCatalog, DocumentNarrowingLinks, AccessMarkerColumns, InvoiceFamilyLinks, or an IP target:
    IpRenewalRow, IpRenewalInstruction, IpRightStatus, IpRightBaseDates, IpRightTypeAndParent, IpRightFamily, IpRightLastChangedBy; or ProcedurePeople.

.PARAMETER SolutionUniqueName
    The unmanaged solution carrying the profiles and the table. Default SpaarkeCore; SpaarkeMaster for
    AccessMarkerColumns, InvoiceFamilyLinks, ProcedurePeople and the IP targets (the one solution that carries every marker / family / IP table
    with all subcomponents).

.PARAMETER ExternalBusinessUnitName
    AccessMarkerColumns only: the External Collaborators business unit's name. Default: businessUnit.name in
    -ExternalCollaboratorConfigPath (the one place task 191d defines it).

.PARAMETER ExternalCollaboratorConfigPath
    AccessMarkerColumns only: the External Collaborators definition. Default config/external-collaborator-role.json.

.PARAMETER BffOmitsMarkersFromCallerCreates
    AccessMarkerColumns only: the operator's confirmation for its (p4). Required with -Apply.

.PARAMETER ClientNoLongerWritesPointers
    DocumentPointers only: the operator's confirmation for (p4b). Required with -Apply.

.PARAMETER BffWritesCatalogPointers
    ReportCatalog only: the operator's confirmation for (p4). Required with -Apply.

.PARAMETER BffWritesInvoiceFamilyLinksAsApp
    InvoiceFamilyLinks only: the operator's confirmation for its (p4b) — the BFF build with #2799 chunks 1-3 is deployed.
    Required with -Apply.

.PARAMETER BffWritesRenewalRowAsApp
    IpRenewalRow only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER BffRefusesGenericInstructionWrites
    IpRenewalInstruction only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER BffStageChangeWritesAsApp
    IpRightStatus only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER BffWritesBaseDatesAsApp
    IpRightBaseDates only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER BffWritesTypeAndParentAsApp
    IpRightTypeAndParent only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER BffWritesFamilyAsApp
    IpRightFamily only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER BffWritesKeyChangePersonAsApp
    IpRightLastChangedBy only: the operator's confirmation of the deployed build. Required with -Apply.

.PARAMETER OntologyWriterApplicationId
    IpRightStatus and IpRightLastChangedBy only: the application (client) id of the Ontology writer's Dataverse application user,
    the second identity that writes these columns, through its own profile. Required with -Apply and -Verify. IpRightBaseDates needs it
    with -Verify, and IpRightTypeAndParent and IpRightFamily with -Apply and -Verify: the one identity that the two questions about every
    reader leave out, by its id. It writes no column of these three targets. IpRightStatus asks it whether it reads the columns, as every other user, and leaves it
    out of the question about the reserved business units only.

.PARAMETER BffStoppedDuringApply
    IP targets only: the operator's statement that the BFF is stopped while -Apply runs. -Apply needs it unless every BFF application
    user holds System Administrator (p10).

.PARAMETER Revert
    IP targets only: makes the target's columns, and no others, NOT field-secured again. A dry run unless -Apply is also passed.

.PARAMETER Apply
    Write mode. Without it the script never writes.

.PARAMETER Verify
    Read-only check with a pass/fail exit code (1 names each gap). Cannot be combined with -Apply. IP targets also: 3 when there is no
    gap, but an IP role has no holder to ask, or an Entra group team has it (the help of scripts/Set-IpFieldSecurity.ps1).
    IpRightStatus, IpRightBaseDates, IpRightTypeAndParent and IpRightFamily also ask about every enabled user: everyone who can read a right reads the
    target's columns, and nobody of a reserved business unit can read a right, except the Ontology writer. The platform's own Support User
    account (access mode 3, no application id, no Entra object id) is not asked about the columns; it is asked about the reserved business
    units. A FAIL on either question is
    exit code 1, also while an IP role has no holder; exit code 3 never covers it. When -Verify runs, and what it has to answer before and
    right after the first IP role is given: the help of scripts/Set-IpFieldSecurity.ps1, WHEN.

.PARAMETER ListSystemAdministrators
    Every target: print the NAMES of the System Administrator role holders (users and teams) in the informational
    section. Without it only their counts are printed (#2799 review 2: a run's output is shared in notes and tickets, and
    names people; an operator who needs the list asks for it). The role is known by the role template id of its root role, not by
    its name.

.EXAMPLE
    .\Set-DocumentPointerFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com `
        -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c
    Dry run: every precondition (including the deployed-web-resource scan) and step's state; zero writes.

.EXAMPLE
    .\Set-DocumentPointerFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com `
        -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d -ClientNoLongerWritesPointers -Apply

.EXAMPLE
    .\Set-DocumentPointerFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Target ReportCatalog `
        -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d -BffWritesCatalogPointers -Apply

.EXAMPLE
    .\Set-DocumentPointerFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Target AccessMarkerColumns `
        -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c -Verify
    Through its named entry point: scripts/Set-AccessMarkerFieldSecurity.ps1.

.EXAMPLE
    .\Set-DocumentPointerFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Target InvoiceFamilyLinks `
        -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c
    Dry run. Through its named entry point: scripts/Set-InvoiceFamilyFieldSecurity.ps1.

.NOTES
    unified-access-control-r2 task 166 r1 (#1105), generalised to the report catalog and given its evidence check in
    task 166 f1. Modelled line for line on task 150's scripts/Set-SecureFlagFieldSecurity.ps1. Auth: the operator's own
    az CLI identity (System Administrator in the environment). No secrets. Live runs = main-session manual gates (task
    note §20).
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [Parameter(Mandatory)][string[]]$BffApplicationIds,
    [ValidateSet('DocumentPointers', 'ReportCatalog', 'DocumentNarrowingLinks', 'AccessMarkerColumns', 'InvoiceFamilyLinks',
        'IpRenewalRow', 'IpRenewalInstruction', 'IpRightStatus', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily', 'IpRightLastChangedBy', 'ProcedurePeople')][string]$Target = 'DocumentPointers',
    [string]$SolutionUniqueName = 'SpaarkeCore',
    [string]$ExternalBusinessUnitName,
    [string]$ExternalCollaboratorConfigPath,
    [switch]$ClientNoLongerWritesPointers,
    [switch]$BffWritesCatalogPointers,
    [switch]$BffOmitsMarkersFromCallerCreates,
    [switch]$BffWritesInvoiceFamilyLinksAsApp,
    [switch]$BffWritesRenewalRowAsApp,
    [switch]$BffRefusesGenericInstructionWrites,
    [switch]$BffStageChangeWritesAsApp,
    [switch]$BffWritesBaseDatesAsApp,
    [switch]$BffWritesTypeAndParentAsApp,
    [switch]$BffWritesFamilyAsApp,
    [switch]$BffWritesKeyChangePersonAsApp,
    [string]$OntologyWriterApplicationId,
    [switch]$BffStoppedDuringApply,
    [switch]$Revert,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$ListSystemAdministrators
)

$ErrorActionPreference = 'Stop'
# What is printed or thrown of a failed call: the step, its table and column, and the HTTP status code; nothing else of the error, which
# can hold an id, an account or an address. A text that this script throws itself is kept whole.
function Get-DvFailure($Failure, [string]$Step) {
    if ($Failure.Exception.WasThrownFromThrowStatement) { return $Failure.Exception.Message }
    $code = $Failure.Exception.Response.StatusCode
    "$(if ($Step) { "$Step failed: " })$(if ($code) { "HTTP $([int]$code)" } else { 'no HTTP status' })"
}
# Every failure that no `catch` below takes. $Step names where the run is.
$Step = 'getting a Dataverse token'
trap {
    if ($_.Exception.WasThrownFromThrowStatement) { break }
    throw (Get-DvFailure $_ $Step)
}
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
if ($Revert -and $Verify) { throw '-Revert and -Verify are separate modes.' }
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
. (Join-Path $PSScriptRoot 'common/OntologyWriterUnit.ps1')
if ($Target -eq 'ReportCatalog' -and $ClientNoLongerWritesPointers) { throw '-ClientNoLongerWritesPointers applies to -Target DocumentPointers only.' }
if ($Target -ne 'ReportCatalog' -and $BffWritesCatalogPointers) { throw '-BffWritesCatalogPointers applies to -Target ReportCatalog only.' }
if ($Target -in 'DocumentNarrowingLinks', 'AccessMarkerColumns' -and $ClientNoLongerWritesPointers) { throw '-ClientNoLongerWritesPointers applies to -Target DocumentPointers only.' }
if ($Target -ne 'AccessMarkerColumns' -and ($ExternalBusinessUnitName -or $ExternalCollaboratorConfigPath -or $BffOmitsMarkersFromCallerCreates)) { throw '-ExternalBusinessUnitName, -ExternalCollaboratorConfigPath and -BffOmitsMarkersFromCallerCreates apply to -Target AccessMarkerColumns only.' }
if ($Target -ne 'InvoiceFamilyLinks' -and $BffWritesInvoiceFamilyLinksAsApp) { throw '-BffWritesInvoiceFamilyLinksAsApp applies to -Target InvoiceFamilyLinks only.' }
if ($Target -eq 'InvoiceFamilyLinks' -and $ClientNoLongerWritesPointers) { throw '-ClientNoLongerWritesPointers applies to -Target DocumentPointers only.' }
$IsIpTarget = $Target -in 'IpRenewalRow', 'IpRenewalInstruction', 'IpRightStatus', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily', 'IpRightLastChangedBy'
if (-not $IsIpTarget -and ($Revert -or $OntologyWriterApplicationId -or $BffStoppedDuringApply)) { throw '-Revert, -OntologyWriterApplicationId and -BffStoppedDuringApply apply to the IP targets only.' }
if ($IsIpTarget -and $Target -notin 'IpRightStatus', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily', 'IpRightLastChangedBy' -and $OntologyWriterApplicationId) { throw '-OntologyWriterApplicationId applies to -Target IpRightStatus, IpRightBaseDates, IpRightTypeAndParent, IpRightFamily and IpRightLastChangedBy only: the Ontology writer writes no column of the other targets, and no question leaves it out.' }
if ($IsIpTarget -and $ClientNoLongerWritesPointers) { throw '-ClientNoLongerWritesPointers applies to -Target DocumentPointers only.' }
if ($IsIpTarget -and $ListSystemAdministrators) { throw '-ListSystemAdministrators does not apply to the IP targets: their output holds counts, never names.' }
$OntologyWriterApplicationId = "$OntologyWriterApplicationId".Trim()
if ($OntologyWriterApplicationId -and -not [Guid]::TryParse($OntologyWriterApplicationId, [ref][Guid]::Empty)) { throw '-OntologyWriterApplicationId is not a GUID.' }
# #2799: the invoice-family list (scripts/common/InvoiceFamilyLockedColumns.psd1) and its TABLE-SCOPED client-write detector.
. (Join-Path $PSScriptRoot 'common/Find-ClientInvoiceFamilyWrite.ps1')
$BffApplicationIds = @($BffApplicationIds | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($id in $BffApplicationIds) { if (-not [Guid]::TryParse($id, [ref][Guid]::Empty)) { throw "-BffApplicationIds: '$id' is not a GUID." } }
if ($OntologyWriterApplicationId -and [Guid]$OntologyWriterApplicationId -in @($BffApplicationIds | ForEach-Object { [Guid]$_ })) { throw '-OntologyWriterApplicationId is also one of the -BffApplicationIds: the BFF and the Ontology writer are two identities, each with its own profile.' }
$Api = "$EnvironmentUrl/api/data/v9.2"

# ── Constants ───────────────────────────────────────────────────────────────────────────────────────────────
# spaarke-ip-module-r1 DEF-40: the IP columns, from THE ONE LIST (pinned both ways to RecordTableRules by IpFieldSecurityTargetsGuardTests).
$IpColumnList = Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'common/IpRenewalExpectedSecuredColumns.psd1')
function Get-IpPair([string]$Name) { $block = $IpColumnList[$Name]; @($block.Keys | Sort-Object | ForEach-Object { $t = $_; $block[$t] | ForEach-Object { "$t.$_" } }) }
$Targets = @{
    DocumentPointers = @{ Table = 'sprk_document'; Columns = @('sprk_graphdriveid', 'sprk_graphitemid', 'sprk_graphitemidbound', 'sprk_relocationpending', 'sprk_relocatedversions'); What = 'the document pointers (incl. the item-id copy) and the relocation record (ledger and version record)' }
    ReportCatalog    = @{ Table = 'sprk_report'; Columns = @('sprk_pbi_reportid', 'sprk_workspaceid', 'sprk_datasetid', 'sprk_iscustom'); What = 'the report catalog pointers' }
    # Task 188 (D7 §6.3): the links ExternalDocumentNarrowing walks. The predicate reads them app-only on every surface, so a
    # mask never opens a document; (p2) still keeps users and forms reading them (defence in depth).
    DocumentNarrowingLinks = @{ Table = 'sprk_document'; Columns = @('sprk_relatedcommunication', 'sprk_parentdocument'); What = 'the document narrowing links (related communication, parent document)' }
    # Task 191f (#2179 design §3.6, owner Q1 = a): the access markers, one 'table.column' per pair. sprk_accesspermission on
    # EVERY table that carries it (read on spaarkedev1 2026-11-11: eight; the IP module's sprk_ipright and sprk_ipfamily added 2026-12-17, SpaarkeMaster 1.4.0.x; (p9) fails on any further one), the communication's
    # internal-only flag and the thread's privacy. Its own writer profile (internal units' default teams + the BFF users).
    AccessMarkerColumns = @{
        Pairs             = @(
            'sprk_matter.sprk_accesspermission', 'sprk_project.sprk_accesspermission', 'sprk_workassignment.sprk_accesspermission',
            'sprk_document.sprk_accesspermission', 'sprk_communication.sprk_accesspermission', 'sprk_event.sprk_accesspermission',
            'sprk_todo.sprk_accesspermission', 'sprk_agreement.sprk_accesspermission',
            'sprk_ipright.sprk_accesspermission', 'sprk_ipfamily.sprk_accesspermission',
            'sprk_communication.sprk_isinternalonly', 'sprk_communicationthread.sprk_privacystate')
        What              = 'the access markers (Access Permission on every table that carries it, internal-only, thread privacy)'
        WriterProfileName = 'Spaarke Access Marker Writers'
        WriterProfileId   = '60b9344e-f253-49cd-af1a-4be2cf52c3a1'
        WriterDescription = 'Read/Create/Update on the access markers ONLY: sprk_accesspermission on every table that carries it, sprk_communication.sprk_isinternalonly, sprk_communicationthread.sprk_privacystate. Members: every INTERNAL business unit default team (never the External Collaborators unit''s) and the BFF application user(s). unified-access-control-r2 task 191f, owner Q1 = a.'
    }
    # #2799: the invoice family's core-record lookups and invoice link, from THE ONE LIST (InvoiceFamilyLockedColumns.psd1,
    # pinned both ways to the BFF's InvoiceFamilyLockedWrite.LockedColumns by InvoiceFamilyFieldLockGuardTests). The task-133
    # profiles: every business unit's default team reads, the BFF application users alone write.
    InvoiceFamilyLinks = @{
        Pairs = @($InvoiceFamilyLockedColumns.Keys | Sort-Object | ForEach-Object { $t = $_; $InvoiceFamilyLockedColumns[$t].Columns | Sort-Object | ForEach-Object { "$t.$_" } })
        What  = 'the invoice family''s core-record lookups and invoice links'
    }
    # ebilling-r1 #4482: written only by the BFF, as the application, in the write that makes the change. Pinned to the BFF's columns and the
    # SpaarkeMaster source by ProcedurePersonColumnsAgreementTests.
    ProcedurePeople = @{
        Pairs = @(
            'sprk_procedureversion.sprk_publishedby',
            'sprk_procedureversion.sprk_publishedon',
            'sprk_procedureversion.sprk_dateschangedby',
            'sprk_procedureversion.sprk_dateschangedon',
            'sprk_procedureversion.sprk_retiredby',
            'sprk_procedureversion.sprk_retiredon',
            'sprk_procedure.sprk_retiredby',
            'sprk_procedure.sprk_retiredon',
            'sprk_ratecard.sprk_publishedby',
            'sprk_ratecard.sprk_publishedon')
        What  = 'who published, re-dated or retired a Procedure or a rate card, and when'
    }
    # The IP targets: the task-133 profiles. Confirm = the switch that states which build is deployed (required with -Apply).
    # InPackage = the SpaarkeMaster source ships the target's column security and rows (pinned by IpFieldSecurityTargetsGuardTests).
    IpRenewalRow = @{
        Pairs = @(Get-IpPair 'IpRenewalRow'); What = 'the renewal period row''s application-written columns and the right''s next renewal date'
        Confirm = @{ Switch = 'BffWritesRenewalRowAsApp'; Build = 'that writes the renewal row and the right''s next renewal date as the application and refuses these columns on every generic write (bb3a7fb971 or later)' }
    }
    IpRenewalInstruction = @{
        Pairs = @(Get-IpPair 'IpRenewalInstruction'); What = 'the renewal instruction on the right and on the family'
        Confirm = @{ Switch = 'BffRefusesGenericInstructionWrites'; Build = 'that refuses the renewal instruction columns on every generic write (bb3a7fb971 or later)' }
        Notice = 'nobody can set a renewal instruction in this environment until the typed instruction path (task 064c) ships; the owner''s go for this target must say so'
    }
    IpRightStatus = @{
        Pairs = @(Get-IpPair 'IpRightStatus'); What = 'the right''s stage, lifecycle and closed reason'; NeedsOntologyWriter = $true; InPackage = $true; ReadersOf = 'sprk_ipright'
        Confirm = @{ Switch = 'BffStageChangeWritesAsApp'; Build = 'whose stage change checks as the person and writes the stage, lifecycle and closed reason as the application (7be44e7caf or later)' }
    }
    # ReadersOf = -Verify asks two more questions, about every enabled user who has Read on that table by any role. With NeedsOntologyWriter the
    # Ontology writer is asked the first one, too, and is left out of the second one only; without it, it is left out of both.
    # ReadBeforeApply = -Apply needs the proof, per column, that the BFF's application reads it (p12), and the Ontology writer's id.
    # EveryApplicationReads = the same proof for every other account with Read on the ReadersOf table that is not known to be a person (p12), too.
    # OnlyAppWrites = the reference table whose rows only System Administrators, the named application users and application users with the platform's own
    # roles (below) may create, change or delete.
    # CountOtherDates = the dry run and -Verify count the rights whose filing date is not the one of the parent that it comes from.
    # CountOtherFamily = every mode counts the rights without a family, and those whose stamp is not their family (p13); -Apply and -Verify need 0.
    IpRightBaseDates = @{
        Pairs = @(Get-IpPair 'IpRightBaseDates'); What = 'the right''s filing date and national phase entry date'; ReadersOf = 'sprk_ipright'
        Confirm = @{ Switch = 'BffWritesBaseDatesAsApp'; Build = 'that takes the two base dates on a create, checks a later change as the person, reads and writes them as the application, and refuses them on every generic update and field mapping' }
    }
    IpRightTypeAndParent = @{
        Pairs = @(Get-IpPair 'IpRightTypeAndParent'); What = 'the right''s filing type and parent'; ReadersOf = 'sprk_ipright'
        ReadBeforeApply = $true; OnlyAppWrites = 'sprk_ipfilingtype_ref'; CountOtherDates = $true
        Confirm = @{ Switch = 'BffWritesTypeAndParentAsApp'; Build = 'that takes the filing type and the parent on a create, checks a later change as the person, reads and writes both as the application, and refuses them on every generic update and field mapping' }
    }
    IpRightFamily = @{
        Pairs = @(Get-IpPair 'IpRightFamily'); What = 'the right''s family and its stamp of that family'; ReadersOf = 'sprk_ipright'
        ReadBeforeApply = $true; EveryApplicationReads = $true; CountOtherFamily = $true
        Confirm = @{ Switch = 'BffWritesFamilyAsApp'; Build = 'that takes the family on a create, checks a later change as the person, reads and writes the family and its stamp as the application, and refuses both on every generic update and field mapping (the build with PR #5170, or later)' }
    }
    IpRightLastChangedBy = @{
        Pairs = @(Get-IpPair 'IpRightLastChangedBy'); What = 'the person who last changed the right'; NeedsOntologyWriter = $true
        Confirm = @{ Switch = 'BffWritesKeyChangePersonAsApp'; Build = 'that writes the person who changed the right as the application (ff27cade44 or later)' }
    }
}
foreach ($name in @($Targets.Keys | Where-Object { $_ -ne $Target -and $Targets[$_].Confirm })) {
    $switchName = $Targets[$name].Confirm.Switch
    if ($PSBoundParameters[$switchName]) { throw "-$switchName applies to -Target $name only." }
}
# A column that must never be field-secured, in any target: a masked sprk_isexternal reads blank, and blank is internal
# (task 114 decision 6; design §1.1). Checked before anything is read.
$NeverSecuredColumns = @('sprk_isexternal')
foreach ($name in $Targets.Keys) {
    $named = @($Targets[$name].Columns) + @($Targets[$name].Pairs | Where-Object { $_ } | ForEach-Object { ($_ -split '\.', 2)[1] })
    $hit = @($named | Where-Object { $_ -in $NeverSecuredColumns })
    if ($hit.Count -gt 0) { throw "Target $name names $($hit -join ', '), which is never field-secured (a masked flag reads blank, and blank is internal)." }
}
$TargetSpec = $Targets[$Target]
$IsMarkerTarget = $Target -eq 'AccessMarkerColumns'
# Every target as (table, column) pairs; the single-table targets keep their Table + Columns shape (parsed by
# DocumentBffOwnedColumnAppOnlyWriterTests).
$Pairs = if ($TargetSpec.Pairs) {
    @($TargetSpec.Pairs | ForEach-Object { $t, $c = $_ -split '\.', 2; [pscustomobject]@{ Table = $t; Column = $c } })
} else {
    @($TargetSpec.Columns | ForEach-Object { [pscustomobject]@{ Table = $TargetSpec.Table; Column = $_ } })
}
$TargetTables = @($Pairs | ForEach-Object { $_.Table } | Select-Object -Unique)
$Columns = @($Pairs | ForEach-Object { $_.Column } | Select-Object -Unique)
$ReaderProfileName = 'Spaarke BFF-Managed Field Readers'
$WriterProfileName = 'Spaarke BFF-Managed Field Writers'
# The Ontology writer's own profile (IpRightStatus and IpRightLastChangedBy): Read and Update, no Create, on the columns of the list's
# OntologyWriterProfile block. It ships in SpaarkeMaster under this fixed id, with the rows of the InPackage targets; its one member is the Ontology writer.
$OntologyProfileName = 'Spaarke Ontology Writer IP Right Writers'
$OntologyProfileId = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'
$OntologyProfilePairs = @(Get-IpPair 'OntologyWriterProfile')
function Test-OntologyWriterPair([string]$TableName, [string]$ColumnName) { [bool]$TargetSpec.NeedsOntologyWriter -and "$TableName.$ColumnName" -in $OntologyProfilePairs }
if ($IsMarkerTarget) {
    $WriterProfileName = $TargetSpec.WriterProfileName
    # SpaarkeCore does not carry every marker table with all subcomponents (spaarkedev1 2026-11-11: sprk_agreement is not
    # in it; sprk_todo and sprk_communicationthread are there without rootcomponentbehavior 0). SpaarkeMaster, the source
    # in src/dataverse/solutions, carries all nine and the reader profile, so the lock travels with it.
    if (-not $PSBoundParameters.ContainsKey('SolutionUniqueName')) { $SolutionUniqueName = 'SpaarkeMaster' }
    if (-not $ExternalBusinessUnitName) {
        $configPath = if ($ExternalCollaboratorConfigPath) { $ExternalCollaboratorConfigPath } else { Join-Path $PSScriptRoot '..' 'config' 'external-collaborator-role.json' }
        if (-not (Test-Path -LiteralPath $configPath)) { throw "The External Collaborators definition '$configPath' is missing (task 191d). Pass -ExternalBusinessUnitName, or -ExternalCollaboratorConfigPath." }
        $ExternalBusinessUnitName = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).businessUnit.name
        if (-not $ExternalBusinessUnitName) { throw "'$configPath' names no businessUnit.name." }
    }
}
# #2799: SpaarkeMaster (the source in src/dataverse/solutions) carries the family tables; (p6) checks it on the target.
if (($Target -in 'InvoiceFamilyLinks', 'ProcedurePeople' -or $IsIpTarget) -and -not $PSBoundParameters.ContainsKey('SolutionUniqueName')) { $SolutionUniqueName = 'SpaarkeMaster' }
# Created (already secured) by scripts/Set-DocumentRelocationSchema.ps1 — this script grants their profiles. The item-id
# copy sprk_graphitemidbound joined them in task 171 (owner round 72 item 1): sprk_graphitemid itself cannot be secured.
$RelocationRecordColumns = @('sprk_relocationpending', 'sprk_relocatedversions', 'sprk_graphitemidbound')

# A CLIENT write of a locked document column in deployed JavaScript: Find-PointerWrite, from the ONE detector file
# tests/Spaarke.ArchTests/ClientDocumentPointerWriteGuardTests.cs runs through pwsh over every write and read case of the
# CI guard (task 166 f1-v2, F-D), so this scan and the source-tree guard cannot drift apart unseen.
. (Join-Path $PSScriptRoot 'common/Find-ClientPointerWrite.ps1')
# What writes an IP column in an environment: web resources (the same two detectors), forms, views and processes.
if ($IsIpTarget) { . (Join-Path $PSScriptRoot 'common/Find-IpColumnWriter.ps1') }

$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
# The minutes that the token still has, from its own exp claim; nothing when that cannot be read. Nothing of the token is printed.
function Get-DvTokenMinutesLeft([string]$AccessToken) {
    try {
        $part = $AccessToken.Split('.')[1].Replace('-', '+').Replace('_', '/')
        $claims = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($part + '=' * ((4 - $part.Length % 4) % 4))) | ConvertFrom-Json
        if ($claims.exp -is [long] -or $claims.exp -is [int]) { ([DateTimeOffset]::FromUnixTimeSeconds($claims.exp) - [DateTimeOffset]::UtcNow).TotalMinutes }
    } catch { }
}
$MinimumTokenMinutes = 30
if ($IsIpTarget -and $Apply -and -not $Revert) {
    $minutesLeft = Get-DvTokenMinutesLeft $token
    if ($null -eq $minutesLeft -or $minutesLeft -lt $MinimumTokenMinutes) {
        $why = if ($null -eq $minutesLeft) { 'when the access token expires could not be read' } else { "the access token has less than $MinimumTokenMinutes minutes left" }
        Write-Host "`nREFUSED: $why; -Apply needs a token with at least $MinimumTokenMinutes minutes left. Nothing was written." -ForegroundColor Red
        Write-Host "  Wait until the token has expired, then run this command again: az fetches a fresh one by itself. To go on at once: 'az logout', then 'az login'; that signs out everything on this computer that uses az." -ForegroundColor Red
        exit 1
    }
}
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
    # Strongly consistent reads: attribute metadata (IsSecured) is cached per server, and a plain read soon after a change can
    # come back stale. Seen on dev 2026-11-14 right after the #2799 -Apply: 5 of 36 plain reads said false, 0 of 36 strong
    # reads did, and -Verify reported secured columns as MISSING.
    Consistency        = 'Strong'
}
function Invoke-DvGet([string]$Path, [hashtable]$Extra = @{}) {
    $h = $headers.Clone(); foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $uri = if ($Path -match '^https?://') { $Path } else { "$Api/$Path" }
    Invoke-RestMethod -Uri $uri -Headers $h -Method Get
}
# Every page of a collection. -ListRequired: an answer without a list is a failed read, not an empty one.
function Get-DvAll([string]$Path, [int]$PageSize = 250, [switch]$ListRequired) {
    for ($next = $Path; $next; $next = $page.'@odata.nextLink') {
        $page = Invoke-DvGet $next @{ Prefer = "odata.maxpagesize=$PageSize" }
        if ($ListRequired -and $null -eq $page.value) { throw 'the answer holds no list' }
        @($page.value)
    }
}
# IP targets: an expanded list that the platform cut carries its own next link; the rest is read before anyone is counted.
function Complete-DvExpandedList($Row, [string]$Name) {
    $link = $Row.PSObject.Properties["$Name@odata.nextLink"]
    if ($link -and $link.Value) { $Row.$Name = @($Row.$Name) + @(Get-DvAll "$($link.Value)" -ListRequired) }
}
# IP targets: every page of the collection. The other targets: its first page.
function Get-DvRow([string]$Path) {
    if ($IsIpTarget) { Get-DvAll $Path -ListRequired } else { (Invoke-DvGet $Path).value }
}
# The list that a function's answer holds under $Name. No such list, or only its first part, is a failed read, not an empty one.
function Get-DvAnswerList($Answer, [string]$Name) {
    $list = if ($null -ne $Answer) { $Answer.PSObject.Properties[$Name] }
    if ($null -eq $list -or $list.Value -isnot [array] -or $null -ne $Answer.PSObject.Properties['@odata.nextLink']) { throw 'the answer holds no complete list' }
    $list.Value
}
# What the questions about every enabled user read. An answer that cannot be read throws; the caller says so, without its text: it can hold an id.
# The table's privilege of each kind. They come from its metadata: a name that does not exist would answer "nobody".
function Get-DvPrivilege([string]$TableName, [string[]]$Kinds) {
    $numbers = @{ Create = '1'; Read = '2'; Write = '3'; Delete = '4' }
    $all = @(Get-DvAnswerList (Invoke-DvGet "EntityDefinitions(LogicalName='$TableName')?`$select=LogicalName,Privileges") 'Privileges')
    foreach ($kind in $Kinds) {
        $named = @($all | Where-Object { "$($_.PrivilegeType)" -in $kind, $numbers[$kind] })
        if ($named.Count -ne 1 -or -not "$($named[0].Name)") { throw "the table names no $kind privilege" }
        $named[0]
    }
}
function Get-DvEnabledUser {
    $people = @(Get-DvAll "systemusers?`$select=systemuserid,applicationid,azureactivedirectoryobjectid,accessmode,_businessunitid_value&`$filter=isdisabled eq false" -ListRequired)
    if ($people.Count -eq 0) { throw 'no enabled user was read' }
    if (@($people | Where-Object { -not $_.systemuserid -or -not $_._businessunitid_value }).Count -gt 0) { throw 'a user was read without an id or a business unit' }
    $people
}
# Person, Application, or Unknown for everything that is not known to be one of the two. As InternalShareEndpoints.IsPerson: a person has no
# application id and the access mode Read-Write, Administrative or Read.
function Get-DvAccountKind($Account) {
    $application = $Account.PSObject.Properties['applicationid']
    if ($null -eq $application) { return 'Unknown' }
    if ($application.Value) { $id = [Guid]::Empty; return $(if ([Guid]::TryParse("$($application.Value)", [ref]$id) -and $id -ne [Guid]::Empty) { 'Application' } else { 'Unknown' }) }
    if ($Account.accessmode -in 0, 1, 2) { 'Person' } else { 'Unknown' }
}
# Access mode 3 is Dataverse's "Support User", an account of the platform's own that no team's profile reaches. All three facts must have been read.
function Test-DvPlatformSupportUser($Account) {
    $mode = $Account.PSObject.Properties['accessmode']
    $application = $Account.PSObject.Properties['applicationid']
    $entra = $Account.PSObject.Properties['azureactivedirectoryobjectid']
    $null -ne $mode -and "$($mode.Value)" -eq '3' -and $null -ne $application -and $null -eq $application.Value -and $null -ne $entra -and $null -eq $entra.Value
}
# Which of the platform's own roles a ROOT role is; nothing for any other role. System Customizer by its role template id, the same in every
# environment (learn.microsoft.com/power-apps/developer/data-platform/security-roles). That list has no id for the other two: they are known by the
# exact name and by being managed.
$SystemCustomizerTemplateId = '119f245c-3cc8-4b62-b31c-d1a046ced15d'
function Get-DvPlatformRoleName($Role) {
    if ("$($Role._roletemplateid_value)" -eq $SystemCustomizerTemplateId) { return 'System Customizer' }
    if ($Role.name -cin 'Service Writer', 'Service Deleter' -and $Role.ismanaged -is [bool] -and $Role.ismanaged) { "$($Role.name)" }
}
# The System Administrator role by its role template id, the same in every environment; a role's name proves nothing about it.
$SystemAdministratorTemplateId = '627090ff-40a3-4053-8790-584edc5be201'
# Every role that is System Administrator: the root role with that template id, and its copy in each business unit. A role whose root role is not in
# the answer is not one. An answer that cannot be read throws.
function Get-DvAdministratorRole {
    $roles = @(Get-DvAll 'roles?$select=roleid,_parentrootroleid_value,_roletemplateid_value' 5000 -ListRequired | Where-Object { $_.roleid })
    $rootIds = @($roles | Where-Object { "$($_._parentrootroleid_value)" -eq "$($_.roleid)" -and "$($_._roletemplateid_value)" -eq $SystemAdministratorTemplateId } | ForEach-Object { "$($_.roleid)" })
    $roles | Where-Object { "$($_._parentrootroleid_value)" -in $rootIds }
}
# Which root roles give one of the privileges, asked per privilege and not per role: each with its platform name, if it has one, whether it is
# System Administrator, and the privileges it gives. A role that the answer names may be a root or the copy of a business unit; the copy has the rights of
# its root. Name, managed state and template id are read for the roots found only. Also the list of all roles. An answer that cannot be read throws.
function Get-DvGivingRole([object[]]$Privileges) {
    $roles = @(Get-DvAll 'roles?$select=roleid,_parentrootroleid_value' -ListRequired)
    if ($roles.Count -eq 0) { throw 'no role was read' }
    $rootOf = @{}
    foreach ($role in $roles) { $rootOf["$($role.roleid)"] = "$($role._parentrootroleid_value)" }
    $given = @{}
    foreach ($privilege in $Privileges) {
        $privilegeId = [Guid]::Empty
        if (-not [Guid]::TryParse("$($privilege.PrivilegeId)", [ref]$privilegeId)) { throw 'a privilege was read without its id' }
        foreach ($row in @(Get-DvAll "roleprivilegescollection?`$filter=privilegeid eq $privilegeId&`$select=roleid,privilegedepthmask" -ListRequired)) {
            $rootId = if ($row.roleid) { $rootOf["$($row.roleid)"] }
            if (-not $rootId) { throw 'the root role of a role with a privilege is not known' }
            if (-not $given.ContainsKey($rootId)) { $given[$rootId] = @{} }
            $given[$rootId]["$($privilege.Name)"] = $true
        }
    }
    $giving = @{}
    foreach ($rootId in @($given.Keys)) {
        $root = Invoke-DvGet "roles($rootId)?`$select=roleid,name,ismanaged,_roletemplateid_value,_parentrootroleid_value"
        # A role that was read without its root role ends here, too.
        if (-not $root.name -or "$($root._parentrootroleid_value)" -ne $rootId) { throw 'a root role could not be read' }
        $giving[$rootId] = [pscustomobject]@{ Platform = Get-DvPlatformRoleName $root; Administrator = "$($root._roletemplateid_value)" -eq $SystemAdministratorTemplateId; Gives = @($given[$rootId].Keys) }
    }
    [pscustomobject]@{ Roles = $roles; Giving = $giving }
}
# The root roles of the listed roles. A root that is not among the giving ones gives none of the privileges, and is no System Administrator, which gives
# every one (Test-DvGivingRoleControl). A role without its root role throws.
function Get-DvRootRole([object[]]$Roles, [hashtable]$Giving) {
    foreach ($rootId in @($Roles | ForEach-Object { "$($_._parentrootroleid_value)" } | Select-Object -Unique)) {
        if (-not $rootId) { throw 'a role was read without its root role' }
        if ($Giving.ContainsKey($rootId)) { $Giving[$rootId] } else { [pscustomobject]@{ Platform = $null; Administrator = $false; Gives = @() } }
    }
}
# The control of that answer: Dataverse cuts a list to what the caller may read, without an error. So the answer is taken only when it names the
# System Administrator role, by its template id, for every one of the privileges, and the account that runs this holds that role, own or through a team.
function Test-DvGivingRoleControl([hashtable]$Giving, [string[]]$Names) {
    $administrator = @($Giving.Values | Where-Object { $_.Administrator })
    if (@($Names | Where-Object { $_ -notin $administrator.Gives }).Count -gt 0) { return $false }
    $operator = [Guid]::Empty
    if (-not [Guid]::TryParse("$((Invoke-DvGet 'WhoAmI').UserId)", [ref]$operator)) { throw 'the account that runs this could not be read' }
    @(Get-DvRoleGrant "$operator" $Giving | Where-Object { $_.Administrator }).Count -gt 0
}
# The roles the user holds, own and through its teams, as their root roles.
function Get-DvRoleGrant([string]$UserId, [hashtable]$Giving) {
    $select = '?$select=roleid,_parentrootroleid_value'
    $roles = @(Get-DvAll "systemusers($UserId)/systemuserroles_association$select" -ListRequired)
    foreach ($team in @(Get-DvAll "systemusers($UserId)/teammembership_association?`$select=teamid" -ListRequired)) { $roles += @(Get-DvAll "teams($($team.teamid))/teamroles_association$select" -ListRequired) }
    Get-DvRootRole $roles $Giving
}
# The Entra group teams (teamtype 2 security group, 3 Office group), judged by their roles whoever is listed: Dataverse lists only the members who
# have signed in (assertion U1 of Remove-AppOnlyAiTableEndUserPrivileges.ps1). One row per team. Unit: its business unit. Told: whether its roles could
# be read. Gives: whether one of them gives one of the named privileges; GivesByOther: one other than System Administrator. A list of teams that
# cannot be read throws.
function Get-DvGroupTeamGrant([hashtable]$Giving) {
    foreach ($team in @(Get-DvAll 'teams?$select=teamid,_businessunitid_value&$filter=teamtype eq 2 or teamtype eq 3' -ListRequired)) {
        $roots = @(); $told = $true
        try {
            if (-not $team.teamid) { throw 'a team was read without its id' }
            $roles = @(Get-DvAll "teams($($team.teamid))/teamroles_association?`$select=roleid,_parentrootroleid_value" -ListRequired)
            $roots = @(Get-DvRootRole $roles $Giving | Where-Object { $_.Gives.Count -gt 0 })
        } catch { $told = $false }
        [pscustomobject]@{ Unit = "$($team._businessunitid_value)"; Told = $told; Gives = $roots.Count -gt 0; GivesByOther = @($roots | Where-Object { -not $_.Administrator }).Count -gt 0 }
    }
}
# Who holds a role that gives one of the privileges (Get-DvGivingRole): the holders of each such root and of every copy of it, directly and through
# a team of any type. A list that cannot be read, or a role without its id or its root role, throws.
function Get-DvRoleHolder($Source) {
    $holders = @{}
    foreach ($role in $Source.Roles) {
        if (-not $role.roleid) { throw 'a role was read without its id' }
        if (@(Get-DvRootRole @($role) $Source.Giving | Where-Object { $_.Gives.Count -gt 0 }).Count -eq 0) { continue }
        $users = @(Get-DvAll "roles($($role.roleid))/systemuserroles_association?`$select=systemuserid" -ListRequired)
        foreach ($team in @(Get-DvAll "roles($($role.roleid))/teamroles_association?`$select=teamid" -ListRequired)) {
            if (-not $team.teamid) { throw 'a team was read without its id' }
            $users += @(Get-DvAll "teams($($team.teamid))/teammembership_association?`$select=systemuserid" -ListRequired)
        }
        foreach ($user in $users) {
            if (-not $user.systemuserid) { throw 'a user was read without its id' }
            $holders["$($user.systemuserid)"] = $true
        }
    }
    $holders
}
# Which of the named privileges the user holds by any role, own or through a team, at any depth.
function Get-DvHeldPrivilege([string]$UserId, [string[]]$Names) {
    $asked = [Uri]::EscapeDataString((ConvertTo-Json -Compress -InputObject @($Names)))
    $held = @(Get-DvAnswerList (Invoke-DvGet "systemusers($UserId)/Microsoft.Dynamics.CRM.RetrieveUserSetOfPrivilegesByNames(PrivilegeNames=@p1)?@p1=$asked") 'RolePrivileges')
    if (@($held | Where-Object { -not $_.PrivilegeName }).Count -gt 0) { throw 'a privilege was answered without its name' }
    @($held | ForEach-Object { "$($_.PrivilegeName)" } | Where-Object { $_ -in $Names } | Select-Object -Unique)
}
# The columns the platform says the user reads, by metadata id. It answers for secured columns; a System Administrator reads every column.
function Get-DvReadableColumn([string]$UserId) {
    @(Get-DvAnswerList (Invoke-DvGet "systemusers($UserId)/Microsoft.Dynamics.CRM.RetrievePrincipalAttributePrivileges()") 'AttributePrivileges' |
            Where-Object { $_.CanRead -eq 4 -or $_.CanRead -eq $true } | ForEach-Object { "$($_.AttributeId)" })
}
# The column's IsSecured (and what else $Select names). IP targets: an answer without a true or false is unreadable, never "not secured".
function Read-ColumnSecurity([string]$TableName, [string]$ColumnName, [string]$Select = 'IsSecured') {
    $answer = Invoke-DvGet "EntityDefinitions(LogicalName='$TableName')/Attributes(LogicalName='$ColumnName')?`$select=$Select"
    if ($IsIpTarget -and $answer.IsSecured -isnot [bool]) { throw "whether $TableName.$ColumnName is field-secured could not be read (empty answer)" }
    $answer
}
# Whether the user holds System Administrator (Get-DvAdministratorRole), own or through a team. While the root roles cannot be read, nobody does,
# and $AdministratorRolesNotRead adds the reason to the line that reports it.
$AdministratorRolesNotRead = ''
function Test-DvSystemAdministrator([string]$UserId) {
    $held = @(Get-DvRow "systemusers($UserId)/systemuserroles_association?`$select=roleid")
    foreach ($team in @(Get-DvRow "systemusers($UserId)/teammembership_association?`$select=teamid" | Where-Object { $_ })) { $held += @(Get-DvRow "teams($($team.teamid))/teamroles_association?`$select=roleid") }
    $administratorIds = try { @(Get-DvAdministratorRole | ForEach-Object { "$($_.roleid)" }) } catch { $script:AdministratorRolesNotRead = ' (which roles are System Administrator could not be read, so no user counts as one)'; @() }
    @($held | Where-Object { $_ -and "$($_.roleid)" -in $administratorIds }).Count -gt 0
}
# Every enabled account with Read on the table that is not known to be a person, by any role, own or through a team. Left out: the BFF's own users (asked
# apart), the Ontology writer, by its id, whose own connection reads no right and writes none of the columns (enforced by: OntologyWriterBaseDateGuardTests), and the platform's own
# Support User account, which no profile reaches. Each: its id, whether it is a System Administrator, and its teams. The control: a BFF user has
# Read, so an answer in which none has it is a wrong one. An answer that cannot be read throws.
function Get-DvOtherApplicationReader([string]$TableName) {
    $privilege = "$((Get-DvPrivilege $TableName 'Read').Name)"
    $bffIds = @($bffUsers | ForEach-Object { "$($_.systemuserid)" }); $bffReads = 0
    foreach ($account in @(Get-DvEnabledUser)) {
        $id = "$($account.systemuserid)"
        if ($id -in $bffIds) { $bffReads += @(Get-DvHeldPrivilege $id $privilege).Count; continue }
        if (($ontologyWriterUser -and $id -eq "$($ontologyWriterUser.systemuserid)") -or (Get-DvAccountKind $account) -eq 'Person' -or (Test-DvPlatformSupportUser $account)) { continue }
        if (@(Get-DvHeldPrivilege $id $privilege).Count -eq 0) { continue }
        $teams = @(Get-DvAll "systemusers($id)/teammembership_association?`$select=teamid" -ListRequired | ForEach-Object { "$($_.teamid)" })
        [pscustomobject]@{ Id = $id; Administrator = Test-DvSystemAdministrator $id; Teams = $teams }
    }
    if (-not $bffReads) { throw 'no BFF application user was answered to have Read' }
}
# The rights without a family, and the rights whose stamp is empty or names another family. Numbers only. Every right is read, inactive ones too. Dataverse
# cuts a list to what the caller may read, without an error, so the count is taken only when the account that runs this is a System Administrator.
function Get-RightFamilyCount {
    $operator = [Guid]::Empty
    if (-not [Guid]::TryParse("$((Invoke-DvGet 'WhoAmI').UserId)", [ref]$operator) -or -not (Test-DvSystemAdministrator "$operator")) { throw 'the account that runs this is not known to be a System Administrator' }
    $count = [pscustomobject]@{ Rights = 0; WithoutFamily = 0; OtherStamp = 0 }
    foreach ($right in @(Get-DvAll 'sprk_iprights?$select=sprk_iprightid,_sprk_familyid_value,_sprk_regardingipfamily_value' 5000 -ListRequired)) {
        $family = $right.PSObject.Properties['_sprk_familyid_value']; $stamp = $right.PSObject.Properties['_sprk_regardingipfamily_value']
        if (-not $right.sprk_iprightid -or $null -eq $family -or $null -eq $stamp) { throw 'a right was read without its columns' }
        $count.Rights++
        if (-not $family.Value) { $count.WithoutFamily++ } elseif ("$($stamp.Value)" -ne "$($family.Value)") { $count.OtherStamp++ }
    }
    $count
}
function Invoke-DvWrite([string]$Method, [string]$Path, $Body, [hashtable]$Extra = @{}) {
    $h = $headers.Clone(); foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $json = if ($null -eq $Body) { $null } else { $Body | ConvertTo-Json -Depth 20 -Compress }
    Invoke-RestMethod -Uri "$Api/$Path" -Headers $h -Method $Method -Body $json
}
# These two read $Table from the calling scope, like Grant-Permission below.
function Get-Permission([string]$ProfileId, [string]$Column) {
    @((Invoke-DvGet "fieldpermissions?`$select=fieldpermissionid,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $ProfileId and entityname eq '$Table' and attributelogicalname eq '$Column'").value) | Select-Object -First 1
}
function Set-ColumnSecured([string]$Column, [bool]$Value) {
    $attrPath = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')"
    $typed = Invoke-DvGet $attrPath
    $typed.IsSecured = $Value
    try {
        Invoke-DvWrite PUT $attrPath $typed @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null
    } catch {
        # As scripts/Set-SecureFlagFieldSecurity.ps1 (task 150 r1): a Boolean column's definition carries its OptionSet as a
        # navigation property the plain GET omits, and the PUT may need it (sprk_communication.sprk_isinternalonly). Retry
        # ONCE with the Boolean cast and the OptionSet expanded; any other type, or a second refusal, throws. Either way the
        # failed PUT left IsSecured unchanged, so nothing is masked.
        if ($typed.'@odata.type' -ne '#Microsoft.Dynamics.CRM.BooleanAttributeMetadata') { throw }
        Write-Host "    PUT of $Table.$Column refused without its OptionSet ($(Get-DvFailure $_)); retrying once with the Boolean cast and `$expand=OptionSet..."
        $typed = Invoke-DvGet "$attrPath/Microsoft.Dynamics.CRM.BooleanAttributeMetadata?`$expand=OptionSet"
        $typed.IsSecured = $Value
        Invoke-DvWrite PUT $attrPath $typed @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null
    }
}

$IsDryRun = -not $Apply.IsPresent
$gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$State, [string]$What) {
    $color = switch ($State) { 'OK' { 'Green' } 'MISSING' { 'Yellow' } 'WOULD' { 'Cyan' } 'DONE' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $State, $What) -ForegroundColor $color
    if ($State -in 'MISSING', 'FAIL') { $gaps.Add($What) }
}

$Step = 'reading the environment'
$org = (Invoke-DvGet 'organizations?$select=name').value[0].name
Write-Host "Environment : $EnvironmentUrl (org '$org')"
Write-Host "Target      : $Target ($(($Pairs | ForEach-Object { "$($_.Table).$($_.Column)" }) -join ', '))"
Write-Host ("Mode        : {0}" -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($IsDryRun) { "$(if ($Revert) { 'REVERT, ' })DRY RUN (no writes)" } else { $(if ($Revert) { 'REVERT' } else { 'APPLY' }) }))

# ── -Revert (IP targets): the target's own columns are NOT field-secured again; the profiles and their members stay as they are ──
if ($Revert) {
    Write-Host "`nRevert (run it BEFORE a BFF build older than the one the target needs is deployed)"
    if ($TargetSpec.InPackage) { Report 'INFO' 'the SpaarkeMaster package holds this target: its next import can secure these columns again: run -Verify after the import, and -Apply if it fails. No such import runs while a BFF build older than the one the target needs is deployed' }
    foreach ($p in $Pairs) {
        $Table = $p.Table
        try {
            if (-not (Read-ColumnSecurity $Table $p.Column).IsSecured) { Report 'OK' "$Table.$($p.Column) is not field-secured" }
            elseif ($IsDryRun) { Report 'WOULD' "make $Table.$($p.Column) not field-secured" }
            else {
                Set-ColumnSecured $p.Column $false
                if ((Read-ColumnSecurity $Table $p.Column).IsSecured) { Report 'FAIL' "$Table.$($p.Column) still reads as field-secured"; continue }
                Report 'DONE' "$Table.$($p.Column) is not field-secured"
            }
        } catch { Report 'FAIL' "$Table.$($p.Column) could not be reverted: $(Get-DvFailure $_)"; continue }

        # The Ontology writer's own profile holds no row of a reverted column. Only once the column reads as not secured: a row taken from
        # a secured column would stop its writer. A row that Dataverse removed with the security is no longer found.
        if (-not (Test-OntologyWriterPair $Table $p.Column)) { continue }
        try {
            $rowsPath = "fieldpermissions?`$select=fieldpermissionid&`$filter=_fieldsecurityprofileid_value eq $OntologyProfileId and entityname eq '$Table' and attributelogicalname eq '$($p.Column)'"
            $rows = @((Invoke-DvGet $rowsPath).value | Where-Object { $_ })
            if ($rows.Count -eq 0) { continue }
            if ($IsDryRun) { Report 'WOULD' "remove '$OntologyProfileName''s permission on $Table.$($p.Column), if it is still there then"; continue }
            $cause = ''
            foreach ($row in $rows) { try { Invoke-DvWrite DELETE "fieldpermissions($($row.fieldpermissionid))" $null | Out-Null } catch { $cause = Get-DvFailure $_ } }
            if (@((Invoke-DvGet $rowsPath).value | Where-Object { $_ }).Count -gt 0) { throw "the permission is still there. $cause" }
            Report 'DONE' "'$OntologyProfileName' holds no permission on $Table.$($p.Column)"
        } catch { Report 'FAIL' "$Table.$($p.Column) is not field-secured, but '$OntologyProfileName''s permission on it could not be removed: $(Get-DvFailure $_)" }
    }
    if (-not $IsDryRun) {
        # Every table of the target, also when this run changed nothing: it completes a run that stopped before the publish.
        $entities = ($TargetTables | ForEach-Object { "<entity>$_</entity>" }) -join ''
        try { Invoke-DvWrite POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities>$entities</entities></importexportxml>" } | Out-Null }
        catch { Report 'FAIL' "the publish of $($TargetTables -join ', ') failed: $(Get-DvFailure $_)" }
    }
    if ($gaps.Count -gt 0) {
        Write-Host "`nREVERT INCOMPLETE ($($gaps.Count)): fix the cause, then re-run it; it does only what is left, and publishes. Do not deploy an older BFF before it ends without a FAIL." -ForegroundColor Red
        $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        exit 1
    }
    Write-Host $(if ($IsDryRun) { "`nDRY RUN complete — nothing was written. Re-run with -Revert -Apply." } else { "`nREVERTED: $($TargetSpec.What). Published $($TargetTables -join ', ')." }) -ForegroundColor Cyan
    exit 0
}

# ── PRECONDITIONS ───────────────────────────────────────────────────────────────────────────────────────────
Write-Host "`nPreconditions"
$Step = 'reading the preconditions'
function Get-OtherWriter([string]$TableName, [string]$ColumnName) {
    # Every permission row, of a profile other than the writer and System Administrator, that grants create or update.
    @(Get-DvRow "fieldpermissions?`$select=canupdate,cancreate&`$expand=fieldsecurityprofileid(`$select=name)&`$filter=entityname eq '$TableName' and attributelogicalname eq '$ColumnName' and (canupdate eq 4 or cancreate eq 4)" |
        Where-Object { $_.fieldsecurityprofileid.name -notin $WriterProfileName, 'System Administrator' } |
        # The one other writer that is accepted; (p1) has checked its id and that no second profile has its name.
        Where-Object { $_.fieldsecurityprofileid.name -ne $OntologyProfileName -or -not (Test-OntologyWriterPair $TableName $ColumnName) })
}
function Get-Profile([string]$Name) {
    $profiles = @((Invoke-DvGet ("fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$Name'" +
        '&$expand=teamprofiles_association($select=teamid,name,isdefault),systemuserprofiles_association($select=systemuserid,fullname,applicationid)')).value)
    if ($IsIpTarget) { foreach ($row in $profiles) { foreach ($members in 'teamprofiles_association', 'systemuserprofiles_association') { Complete-DvExpandedList $row $members } } }
    $profiles
}
$readers = Get-Profile $ReaderProfileName
$writers = Get-Profile $WriterProfileName
$reader = $null; $writer = $null
foreach ($pair in @(@{ Rows = $readers; Name = $ReaderProfileName; Own = $false }, @{ Rows = $writers; Name = $WriterProfileName; Own = $IsMarkerTarget })) {
    if ($pair.Rows.Count -eq 1) { Report 'OK' "(p1) profile '$($pair.Name)' exists" }
    elseif ($pair.Own -and $pair.Rows.Count -eq 0) {
        # AccessMarkerColumns' own writer: created by step (a0) of -Apply, never by hand.
        if ($Verify) { Report 'MISSING' "(p1) profile '$($pair.Name)' — run Set-AccessMarkerFieldSecurity.ps1 -Apply" }
        else { Report 'WOULD' "(p1) create profile '$($pair.Name)' ($($TargetSpec.WriterProfileId)) in $SolutionUniqueName (step a0)" }
    }
    elseif ($pair.Own) { Report 'FAIL' "(p1) $($pair.Rows.Count) profiles named '$($pair.Name)' — exactly one is allowed; remove the extra by hand" }
    else { Report 'FAIL' "(p1) $($pair.Rows.Count) profile(s) named '$($pair.Name)' — exactly one is required; create it with scripts/Set-RecordCreatorPersonSchema.ps1 -Apply (this script never creates it)" }
}
if ($readers.Count -eq 1) { $reader = $readers[0] }
if ($writers.Count -eq 1) { $writer = $writers[0] }
if ($IsMarkerTarget -and $writer -and $writer.fieldsecurityprofileid.ToString() -ne $TargetSpec.WriterProfileId) {
    # The fixed id is the one the solution source will carry: a profile made by hand under another id would be duplicated
    # by the next import.
    Report 'FAIL' "(p1) profile '$WriterProfileName' has id $($writer.fieldsecurityprofileid), not the fixed id $($TargetSpec.WriterProfileId) — it was not made by this script; remove it by hand"
}

$solution = @((Invoke-DvGet "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'").value) | Select-Object -First 1
if (-not $solution) { Report 'FAIL' "(p1) solution '$SolutionUniqueName' not found" }
else {
    # Solution membership through the ONE shared helper (scripts/common/DataverseSolutionMembership.ps1; every page read).
    $membership = Get-DvSolutionMembership -Api $Api -Headers $headers -SolutionId $solution.solutionid
    foreach ($p in @($reader, $writer) | Where-Object { $_ }) {
        if (Test-DvInSolution -Membership $membership -ComponentId $p.fieldsecurityprofileid) { Report 'OK' "(p1) '$($p.name)' is in $SolutionUniqueName" }
        # A MANAGED solution (a customer stamp) cannot take a component by hand: until the release carries the writer profile (#4228) it
        # lives outside the solution under its fixed id (checked above), which is expected there. On an unmanaged solution it stays a FAIL.
        elseif ($IsMarkerTarget -and $p -eq $writer -and $solution.ismanaged -eq $true) { Report 'INFO' "(p1) '$($p.name)' is not in managed $SolutionUniqueName — expected on a managed stamp until the release carries it (#4228); its fixed id is checked" }
        elseif ($IsMarkerTarget -and $p -eq $writer) { Report 'FAIL' "(p1) '$($p.name)' is not in $SolutionUniqueName — add it by hand (AddSolutionComponent, type 70)" }
        else { Report 'FAIL' "(p1) '$($p.name)' is not in $SolutionUniqueName — Set-RecordCreatorPersonSchema.ps1 -Apply adds it" }
    }

    # (p6) each table is a root component with rootcomponentbehavior 0, so the secured columns ship with the solution.
    foreach ($tableName in $TargetTables) {
        $entityMeta = Invoke-DvGet "EntityDefinitions(LogicalName='$tableName')?`$select=MetadataId"
        $tableIn = Test-DvInSolution -Membership $membership -ComponentId $entityMeta.MetadataId
        if (-not $tableIn) { Report 'FAIL' "(p6) $tableName is not a component of $SolutionUniqueName — the secured columns would not travel" }
        elseif (-not $membership.TablesWithSubcomponents.Contains($entityMeta.MetadataId.ToString())) { Report 'FAIL' "(p6) $tableName is in $SolutionUniqueName without rootcomponentbehavior 0 (include all subcomponents), which is required" }
        else { Report 'OK' "(p6) $tableName is a root component of $SolutionUniqueName (rootcomponentbehavior 0)" }
    }
}

$allDefaultTeams = @(Get-DvRow 'teams?$select=teamid,name,_businessunitid_value&$filter=isdefault eq true&$expand=businessunitid($select=name)')
if ($allDefaultTeams.Count -eq 0) { Report 'FAIL' '(p2) no business-unit default team was read — the query is wrong' }
# Task 267 (#2618) + OQ-1 (a) 2026-12-06: every default team but the reserved units' (the ontology writer unit's, H7b S24; the
# External Collaborators unit's) belongs on the reader profile; those must be in NO field-security profile, so finding one there is a FAIL.
# AccessMarkerColumns passes its own -ExternalBusinessUnitName; empty, the helper reads config/external-collaborator-role.json.
$defaultTeamSplit = Split-DvDefaultTeamsByOntologyWriterUnit -Api $Api -Headers $headers -DefaultTeams $allDefaultTeams `
    -ExternalCollaboratorsBusinessUnitName $ExternalBusinessUnitName
$defaultTeams = $defaultTeamSplit.ReaderTeams
if ($reader -and $IsIpTarget) {
    # Counts only: the IP targets' output is pasted into notes and names no unit, team or user.
    $onReader = @($reader.teamprofiles_association | Where-Object { $_ } | ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
    $without = @($defaultTeams | Where-Object { $_.teamid.ToString().ToLowerInvariant() -notin $onReader }).Count
    $reserved = @($defaultTeamSplit.WriterUnitTeams | Where-Object { $_.teamid.ToString().ToLowerInvariant() -in $onReader }).Count
    Report $(if ($without) { 'FAIL' } else { 'OK' }) "(p2) the reader profile is on $($defaultTeams.Count - $without) of $($defaultTeams.Count) business units' default teams; every one is required (Set-RecordCreatorPersonSchema.ps1 -Apply)"
    Report $(if ($reserved) { 'FAIL' } else { 'OK' }) "(p2) $reserved reserved unit(s) hold the reader profile; none may"
}
elseif ($reader) {
    $onReader = @($reader.teamprofiles_association | ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
    foreach ($t in $defaultTeamSplit.WriterUnitTeams) {
        $ru = Get-DvReservedUnitOfTeam -Split $defaultTeamSplit -Team $t
        if ($onReader -contains $t.teamid.ToString().ToLowerInvariant()) { Report 'FAIL' "(p2) default team '$($t.name)' of the '$($ru.Name)' business unit is on the reader profile -- $($ru.Reason); remove it by hand" }
        else { Report 'OK' "(p2) the '$($ru.Name)' business unit's default team is not on the reader profile" }
    }
    foreach ($t in $defaultTeams) {
        if ($onReader -contains $t.teamid.ToString().ToLowerInvariant()) { Report 'OK' "(p2) reader profile on default team '$($t.name)' (BU '$($t.businessunitid.name)')" }
        else { Report 'FAIL' "(p2) default team '$($t.name)' (BU '$($t.businessunitid.name)') is NOT on the reader profile — its users would read the columns EMPTY; run Set-RecordCreatorPersonSchema.ps1 -Apply" }
    }
}

$bffUsers = @()
$otherApplicationIds = @()   # EveryApplicationReads: the other application users that are no System Administrators (p12)
foreach ($appId in $BffApplicationIds) {
    $u = @((Invoke-DvGet "systemusers?`$select=systemuserid,fullname&`$filter=applicationid eq $appId").value) | Select-Object -First 1
    if (-not $u) { Report 'FAIL' "(p3) no application user for $(if ($IsIpTarget) { 'one of the -BffApplicationIds' } else { "appId $appId" }) in this environment"; continue }
    $bffUsers += $u
}
$ontologyWriterUser = $null
if ($OntologyWriterApplicationId) {
    # Exactly one enabled application user, or nobody is taken for the Ontology writer. That it is none of -BffApplicationIds is checked above.
    $found = @((Invoke-DvGet "systemusers?`$select=systemuserid,isdisabled&`$filter=applicationid eq $OntologyWriterApplicationId").value | Where-Object { $_ })
    if ($found.Count -eq 0) { Report 'FAIL' '(p3) no application user for -OntologyWriterApplicationId in this environment' }
    elseif ($found.Count -ne 1) { Report 'FAIL' "(p3) $($found.Count) application users for -OntologyWriterApplicationId in this environment; exactly one is required" }
    elseif (-not $found[0].systemuserid -or $found[0].isdisabled -isnot [bool]) { Report 'FAIL' '(p3) whether the application user for -OntologyWriterApplicationId is enabled could not be read' }
    elseif ($found[0].isdisabled) { Report 'FAIL' '(p3) the application user for -OntologyWriterApplicationId is disabled; an enabled one is required' }
    else { $ontologyWriterUser = $found[0] }
}
elseif ($TargetSpec.NeedsOntologyWriter) {
    Report $(if ($Apply -or $Verify) { 'FAIL' } else { 'INFO' }) '(p3) -OntologyWriterApplicationId is required for -Apply and -Verify: the Ontology writer writes these columns too'
}
elseif ($TargetSpec.ReadersOf) {
    $withApply = [bool]$TargetSpec.ReadBeforeApply
    Report $(if ($Verify -or ($Apply -and $withApply)) { 'FAIL' } else { 'INFO' }) "(p3) -OntologyWriterApplicationId is required for $(if ($withApply) { '-Apply and ' })-Verify: its questions about every user leave out the Ontology writer, by its id"
}
# AccessMarkerColumns: who the writer profile must hold (internal default teams + BFF users), who it must never hold.
$PendingWriterTeams = [System.Collections.Generic.List[object]]::new()
$PendingWriterUsers = [System.Collections.Generic.List[object]]::new()
if ($IsMarkerTarget) {
    # (p8) the External Collaborators unit (task 191d). Its default team holds NO profile (owner decision OQ-1 (a), 2026-12-06): it is
    # not on the reader ((p2) FAILs it there) and never on the writer (below).
    $escaped = $ExternalBusinessUnitName.Replace("'", "''")
    $externalUnits = @((Invoke-DvGet "businessunits?`$select=businessunitid,name&`$filter=name eq '$escaped'").value)
    $externalUnitId = $null
    if ($externalUnits.Count -eq 1) {
        $externalUnitId = $externalUnits[0].businessunitid.ToString().ToLowerInvariant()
        Report 'OK' "(p8) business unit '$ExternalBusinessUnitName' exists"
    }
    elseif ($externalUnits.Count -eq 0) { Report 'FAIL' "(p8) no business unit named '$ExternalBusinessUnitName' — run scripts/Set-ExternalCollaboratorRole.ps1 -Apply first (task 191d): until flagged users sit in it, they sit in an internal unit whose team writes the markers" }
    else { Report 'FAIL' "(p8) $($externalUnits.Count) business units named '$ExternalBusinessUnitName' — exactly one may exist; which one holds the flagged users is not guessable" }
    $isExternalTeam = { param($t) $externalUnitId -and $t._businessunitid_value -and $t._businessunitid_value.ToString().ToLowerInvariant() -eq $externalUnitId }
    $externalTeams = @($allDefaultTeams | Where-Object { & $isExternalTeam $_ })
    $internalTeams = @($defaultTeams | Where-Object { -not (& $isExternalTeam $_) })
    if ($externalUnitId -and $externalTeams.Count -eq 0) { Report 'FAIL' "(p8) no default team of '$ExternalBusinessUnitName' was read — the query is wrong" }

    $writerTeamIds = @($writer.teamprofiles_association | Where-Object { $_ } | ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
    $writerUserIds = @($writer.systemuserprofiles_association | Where-Object { $_ } | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
    foreach ($t in $internalTeams) {
        $label = "internal default team '$($t.name)' (BU '$($t.businessunitid.name)')"
        if ($writerTeamIds -contains $t.teamid.ToString().ToLowerInvariant()) { Report 'OK' "(p3) $label holds the writer profile" }
        elseif ($Verify) { Report 'MISSING' "(p3) $label is NOT on the writer profile — its users cannot change a locked marker; run -Apply" }
        else { Report 'WOULD' "(p3) add $label to '$WriterProfileName' (step a0)"; $PendingWriterTeams.Add($t) }
    }
    foreach ($t in $externalTeams) {
        if ($writerTeamIds -contains $t.teamid.ToString().ToLowerInvariant()) { Report 'FAIL' "(p3) the '$ExternalBusinessUnitName' unit's default team '$($t.name)' holds the WRITER profile — every flagged user could lower a marker; remove it by hand (this script never removes a member)" }
        else { Report 'OK' "(p3) the '$ExternalBusinessUnitName' unit's default team does not hold the writer profile" }
    }
    # The other reserved unit (the ontology writer's); the External team is reported just above.
    foreach ($t in @($defaultTeamSplit.WriterUnitTeams | Where-Object { -not (& $isExternalTeam $_) })) {
        if ($writerTeamIds -contains $t.teamid.ToString().ToLowerInvariant()) { Report 'FAIL' "(p3) the '$OntologyWriterBusinessUnitName' unit's default team holds the writer profile — it must hold no field-security profile (H7b S24); remove it by hand" }
    }
    $knownTeamIds = @($allDefaultTeams | ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
    foreach ($tm in @($writer.teamprofiles_association | Where-Object { $_ -and $_.teamid.ToString().ToLowerInvariant() -notin $knownTeamIds })) {
        Report 'FAIL' "(p3) writer profile has TEAM '$($tm.name)', which is not a business unit's default team — every member could lower a marker; remove it by hand"
    }
    $allowedUsers = @($bffUsers | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
    foreach ($u in $bffUsers) {
        if ($writerUserIds -contains $u.systemuserid.ToString().ToLowerInvariant()) { Report 'OK' "(p3) BFF app user '$($u.fullname)' holds the writer profile (explicitly)" }
        elseif ($Verify) { Report 'MISSING' "(p3) BFF app user '$($u.fullname)' is NOT on the writer profile — the BFF reads and writes the markers through it wherever it lacks System Administrator; run -Apply" }
        else { Report 'WOULD' "(p3) add BFF app user '$($u.fullname)' to '$WriterProfileName' (step a0)"; $PendingWriterUsers.Add($u) }
    }
    foreach ($m in @($writer.systemuserprofiles_association | Where-Object { $_ -and $_.systemuserid.ToString().ToLowerInvariant() -notin $allowedUsers })) {
        $kind = if ($m.applicationid) { "an application user (appId $($m.applicationid)) not in -BffApplicationIds" } else { 'a user added by name (the writer is held through internal default teams only)' }
        Report 'FAIL' "(p3) writer profile member '$($m.fullname)' is $kind — remove it by hand"
    }
    if ($writer) {
        # The writer profile holds the target's columns and nothing else.
        $targetKeys = @($Pairs | ForEach-Object { "$($_.Table).$($_.Column)" })
        foreach ($r in @((Invoke-DvGet "fieldpermissions?`$select=entityname,attributelogicalname&`$filter=_fieldsecurityprofileid_value eq $($writer.fieldsecurityprofileid)").value |
                Where-Object { "$($_.entityname).$($_.attributelogicalname)" -notin $targetKeys })) {
            Report 'FAIL' "(p3) '$WriterProfileName' also grants $($r.entityname).$($r.attributelogicalname) — it may hold the access markers only"
        }
    }

    # (p4) INFORMATIONAL: the other writers are internal users (forms, Web API, the BFF routes that write as the caller) —
    # they keep writing through their unit's team. A flagged user outside the External unit is still one of them.
    $flagged = @((Invoke-DvGet "systemusers?`$select=systemuserid,_businessunitid_value&`$filter=sprk_isexternal eq true and isdisabled eq false").value)
    $outside = @($flagged | Where-Object { -not $externalUnitId -or -not $_._businessunitid_value -or $_._businessunitid_value.ToString().ToLowerInvariant() -ne $externalUnitId })
    Report 'INFO' "(p4) $($flagged.Count) enabled flagged-external user(s); $($outside.Count) outside '$ExternalBusinessUnitName' — each still writes the markers through its internal unit's team until the placement job (task 191e) moves it"
    # (p4) the BFF's caller-identity creates no longer NAME a marker. CallerWriteAuthorization refuses a caller create that
    # names a field-secured column, for internal users too; the assistant's email.draft named the inherited Access
    # Permission on every draft filed under a matter, project or work assignment (task 191f review finding 1). Until the
    # BFF build that leaves it to RecordCreationService's step-10 stamp is deployed, locking breaks those drafts.
    if ($BffOmitsMarkersFromCallerCreates) { Report 'OK' '(p4) operator confirms the BFF build whose caller creates (email.draft) no longer name a marker is deployed' }
    elseif ($Apply) { Report 'FAIL' '(p4) -BffOmitsMarkersFromCallerCreates not passed: an older BFF names the inherited Access Permission on filed email drafts, and every such draft would be refused once locked' }
    else { Report 'INFO' '(p4) -BffOmitsMarkersFromCallerCreates is required for -Apply' }

    # (p11) no OTHER profile already grants create or update on a marker (the shared reader included): it would keep that
    # write the moment the column is secured — the External unit's team included. Checked before anything is secured.
    foreach ($pr in $Pairs) {
        $grants = @((Invoke-DvGet "fieldpermissions?`$select=canupdate,cancreate&`$expand=fieldsecurityprofileid(`$select=name)&`$filter=entityname eq '$($pr.Table)' and attributelogicalname eq '$($pr.Column)' and (canupdate eq 4 or cancreate eq 4)").value |
            Where-Object { $_.fieldsecurityprofileid.name -notin $WriterProfileName, 'System Administrator' })
        foreach ($g in $grants) { Report 'FAIL' "(p11) profile '$($g.fieldsecurityprofileid.name)' already grants create/update on $($pr.Table).$($pr.Column) — only '$WriterProfileName' may; remove that permission by hand" }
    }

    # (p9) every table that carries sprk_accesspermission is in the target.
    $carrying = @((Invoke-DvGet "EntityDefinitions?`$select=LogicalName&`$expand=Attributes(`$select=LogicalName;`$filter=LogicalName eq 'sprk_accesspermission')").value |
        Where-Object { @($_.Attributes).Count -gt 0 } | ForEach-Object { $_.LogicalName })
    $listed = @($Pairs | Where-Object { $_.Column -eq 'sprk_accesspermission' } | ForEach-Object { $_.Table })
    if ($carrying.Count -eq 0) { Report 'FAIL' '(p9) no table carrying sprk_accesspermission was read — the query is wrong' }
    foreach ($t in @($carrying | Where-Object { $_ -notin $listed })) { Report 'FAIL' "(p9) $t carries sprk_accesspermission but is not in the target — add it to AccessMarkerColumns (a flagged user could lower it there)" }
    if ($carrying.Count -gt 0 -and @($carrying | Where-Object { $_ -notin $listed }).Count -eq 0) { Report 'OK' "(p9) every table that carries sprk_accesspermission is in the target ($($carrying.Count))" }

    # (p10) the BFF reads the markers unmasked during the seconds between securing a column and the grants.
    foreach ($u in $bffUsers) {
        $isAdmin = Test-DvSystemAdministrator $u.systemuserid
        if ($isAdmin) { Report 'OK' "(p10) BFF app user '$($u.fullname)' holds System Administrator — it reads the markers unmasked while -Apply secures them" }
        elseif ($Apply) { Report 'FAIL' "(p10) BFF app user '$($u.fullname)' does not hold System Administrator$AdministratorRolesNotRead — between securing a column and the grants it would read the markers EMPTY (an empty Access Permission reads as not Restricted)" }
        else { Report 'INFO' "(p10) BFF app user '$($u.fullname)' does not hold System Administrator$AdministratorRolesNotRead — -Apply refuses until it does (the writer profile gives it the read once -Apply is done)" }
    }
}
elseif ($writer -and $IsIpTarget) {
    # Exactly the BFF's application users. This script never changes a membership.
    $members = @($writer.systemuserprofiles_association | Where-Object { $_ } | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
    $named = @($bffUsers | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() } | Select-Object -Unique)
    $held = @($named | Where-Object { $_ -in $members }).Count
    $others = @($members | Where-Object { $_ -notin $named }).Count
    $teams = @($writer.teamprofiles_association | Where-Object { $_ }).Count
    Report $(if ($held -lt $named.Count -or $named.Count -eq 0) { 'FAIL' } else { 'OK' }) "(p3) $held of $($named.Count) BFF application user(s) hold the writer profile; every one is required"
    Report $(if ($others -or $teams) { 'FAIL' } else { 'OK' }) "(p3) $others other user(s) and $teams team(s) hold the writer profile; none may"
    if ($ontologyWriterUser -and $ontologyWriterUser.systemuserid.ToString().ToLowerInvariant() -in $members) { Report 'FAIL' "(p3) the Ontology writer holds '$WriterProfileName'; it may hold '$OntologyProfileName' only" }
}
elseif ($writer) {
    $members = @($writer.systemuserprofiles_association)
    $memberIds = @($members | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
    $allowed = @($bffUsers | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
    foreach ($u in $bffUsers) {
        if ($memberIds -contains $u.systemuserid.ToString().ToLowerInvariant()) { Report 'OK' "(p3) BFF app user '$($u.fullname)' is a writer (explicitly)" }
        else { Report 'FAIL' "(p3) BFF app user '$($u.fullname)' is NOT on the writer profile — the BFF could not write the columns wherever it lacks System Administrator; run Set-RecordCreatorPersonSchema.ps1 -Apply" }
    }
    foreach ($m in $members | Where-Object { $_.systemuserid.ToString().ToLowerInvariant() -notin $allowed }) {
        $kind = if ($m.applicationid) { "an application user (appId $($m.applicationid)) not in -BffApplicationIds" } else { 'a HUMAN user' }
        Report 'FAIL' "(p3) writer profile member '$($m.fullname)' is $kind — it could re-point rows"
    }
    foreach ($tm in @($writer.teamprofiles_association)) { Report 'FAIL' "(p3) writer profile has TEAM '$($tm.name)' — every member could re-point rows" }
}

$ontologyProfile = $null
if ($TargetSpec.NeedsOntologyWriter) {
    # The Ontology writer's own profile: the fixed id, one member, and nothing but Read and Update on the listed columns. A row of a column
    # that the other of the two targets secures is one of them, so either target can be applied first.
    $found = @(Get-Profile $OntologyProfileName)
    if ($found.Count -ne 1) { Report 'FAIL' "(p1) $($found.Count) profile(s) named '$OntologyProfileName'; exactly one is required. It comes with SpaarkeMaster; this script never creates it" }
    elseif ($found[0].fieldsecurityprofileid.ToString() -ne $OntologyProfileId) { Report 'FAIL' "(p1) profile '$OntologyProfileName' does not have the fixed id $OntologyProfileId; only the one that comes with SpaarkeMaster is accepted" }
    else {
        $ontologyProfile = $found[0]
        Report 'OK' "(p1) profile '$OntologyProfileName' exists under its fixed id"
        $members = @($ontologyProfile.systemuserprofiles_association | Where-Object { $_ } | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
        $teams = @($ontologyProfile.teamprofiles_association | Where-Object { $_ }).Count
        if ($ontologyWriterUser) {
            $id = $ontologyWriterUser.systemuserid.ToString().ToLowerInvariant()
            $others = @($members | Where-Object { $_ -ne $id }).Count
            Report $(if ($id -in $members) { 'OK' } else { 'FAIL' }) "(p3) the Ontology writer $(if ($id -in $members) { 'holds' } else { 'does not hold' }) '$OntologyProfileName'; it is required"
            Report $(if ($others -or $teams) { 'FAIL' } else { 'OK' }) "(p3) $others other user(s) and $teams team(s) hold '$OntologyProfileName'; none may"
        }
        else { Report 'INFO' "(p3) $($members.Count) user(s) and $teams team(s) hold '$OntologyProfileName'; -OntologyWriterApplicationId names the one that must" }
        $rows = @(Get-DvAll "fieldpermissions?`$select=entityname,attributelogicalname,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $OntologyProfileId")
        $beyond = @($rows | Where-Object { "$($_.entityname).$($_.attributelogicalname)" -notin $OntologyProfilePairs -or $_.canread -ne 4 -or $_.cancreate -ne 0 -or $_.canupdate -ne 4 })
        foreach ($b in $beyond) { Report 'FAIL' "(p3) '$OntologyProfileName' holds read=$($b.canread) create=$($b.cancreate) update=$($b.canupdate) on $($b.entityname).$($b.attributelogicalname); it may hold only read=4 create=0 update=4 on $($OntologyProfilePairs -join ', ')" }
        if ($beyond.Count -eq 0) { Report 'OK' "(p3) '$OntologyProfileName' holds nothing beyond read and update on its $($OntologyProfilePairs.Count) columns" }
    }
}
if ($IsIpTarget) {
    # (p10) as AccessMarkerColumns: between securing a column and its grants only a System Administrator reads it.
    $adminBffIds = @($bffUsers | Where-Object { Test-DvSystemAdministrator $_.systemuserid } | ForEach-Object { "$($_.systemuserid)" })
    $adminCount = $adminBffIds.Count
    $allAdmin = $bffUsers.Count -gt 0 -and $adminCount -eq $bffUsers.Count
    $have = "(p10) $adminCount of $($bffUsers.Count) BFF application user(s) hold System Administrator$AdministratorRolesNotRead"
    if ($allAdmin) { Report 'OK' "$have, so the BFF reads the columns while -Apply secures them" }
    elseif ($BffStoppedDuringApply) { Report 'OK' "$have; the operator states that the BFF is stopped while -Apply runs" }
    else { Report $(if ($Apply) { 'FAIL' } else { 'INFO' }) "$have; without it the BFF reads a column empty until its grants are made. -Apply needs it on every one, or -BffStoppedDuringApply: the operator's statement that the BFF is stopped while -Apply runs" }
}

# (p5) no maker-authored configuration row writes a locked column.
$configuredWriters = 0
if ($Target -eq 'InvoiceFamilyLinks') {
    # #2799: the column names are ordinary columns of many other tables, so a name match here says nothing; and every writer
    # these rows drive (the field-mapping push C1, the email proposal apply and the playbook Update Record C2, the AI topic
    # persister) is a BFF path that writes a locked column AS THE APP after the person's check (task note §2.1/§4).
    Report 'INFO' '(p5) configuration rows (field mapping, AI topic registry, email update field) drive BFF writers that write a locked invoice-family column as the app after the person''s check (#2799 chunk 3); not checked by name'
}
if ($IsIpTarget) {
    # The column names are ordinary names on other tables too, so a row counts only when it targets a table of this target.
    # sprk_recordtype_ref is read by its lookup value: field mapping through its profile, an email update field directly.
    $tableOfRecordType = @{}
    foreach ($r in @((Invoke-DvGet 'sprk_recordtype_refs?$select=sprk_recordtype_refid,sprk_recordlogicalname').value)) { $tableOfRecordType["$($r.sprk_recordtype_refid)"] = "$($r.sprk_recordlogicalname)" }
    $tableOfProfile = @{}
    foreach ($r in @((Invoke-DvGet 'sprk_fieldmappingprofiles?$select=sprk_fieldmappingprofileid,_sprk_targetrecordtype_value').value)) { $tableOfProfile["$($r.sprk_fieldmappingprofileid)"] = $tableOfRecordType["$($r._sprk_targetrecordtype_value)"] }
    foreach ($column in $Columns) {
        $rows = @(
            (Invoke-DvGet "sprk_fieldmappingrules?`$select=_sprk_fieldmappingprofile_value&`$filter=sprk_targetfield eq '$column'").value | Where-Object { $_ } | ForEach-Object { @{ T = 'field mapping rule'; On = $tableOfProfile["$($_._sprk_fieldmappingprofile_value)"] } }
            (Invoke-DvGet "sprk_emailupdatefields?`$select=_sprk_targetentity_value&`$filter=sprk_targetfieldlogicalname eq '$column'").value | Where-Object { $_ } | ForEach-Object { @{ T = 'email update field'; On = $tableOfRecordType["$($_._sprk_targetentity_value)"] } }
            (Invoke-DvGet "sprk_aitopicregistries?`$select=sprk_hostentity&`$filter=sprk_targetfield eq '$column'").value | Where-Object { $_ } | ForEach-Object { @{ T = 'AI topic registry row'; On = "$($_.sprk_hostentity)" } }
        )
        # A row whose table cannot be told counts: it is not proved to be another table's.
        foreach ($g in @($rows | Where-Object { -not $_.On -or @($Pairs | Where-Object { $_.Column -eq $column }).Table -contains $_.On } | Group-Object { "$($_.T)|$($_.On)" })) {
            $configuredWriters += $g.Count
            $kind, $on = $g.Name -split '\|', 2
            Report 'FAIL' "(p5) $($g.Count) $kind(s) target $(if ($on) { "$on." })$column$(if (-not $on) { ' on a table that could not be read' }); remove or retarget them"
        }
    }
    if ($configuredWriters -eq 0) { Report 'OK' '(p5) no field mapping rule, email update field or AI topic registry row targets the columns' }
}
$configurationTables = if ($Target -eq 'InvoiceFamilyLinks' -or $IsIpTarget) { @() } else { @(@{ T = 'sprk_fieldmappingrule'; C = 'sprk_targetfield' }, @{ T = 'sprk_aitopicregistry'; C = 'sprk_targetfield' }, @{ T = 'sprk_emailupdatefield'; C = 'sprk_targetfieldlogicalname' }) }
foreach ($ch in $configurationTables) {
    $set = (Invoke-DvGet "EntityDefinitions(LogicalName='$($ch.T)')?`$select=EntitySetName").EntitySetName
    foreach ($column in $Columns) {
        foreach ($row in @((Invoke-DvGet "$set`?`$select=$($ch.T)id&`$filter=$($ch.C) eq '$column'").value)) {
            $configuredWriters++
            Report 'FAIL' "(p5) $($ch.T) row $($row."$($ch.T)id") targets $column — remove or retarget it; configuration that writes a column outside its writers is refused once it is locked"
        }
    }
}
if ($configuredWriters -eq 0 -and $configurationTables.Count -gt 0) { Report 'OK' "(p5) no field-mapping rule, AI topic-registry row or email update field targets the locked columns" }

# (p7) every column to lock exists.
$missingColumns = 0
foreach ($p in $Pairs) {
    try { Invoke-DvGet "EntityDefinitions(LogicalName='$($p.Table)')/Attributes(LogicalName='$($p.Column)')?`$select=LogicalName" | Out-Null }
    catch {
        $missingColumns++
        # Only an HTTP 404 says that the column is not there; any other failure says that it was not read.
        $why = Get-DvFailure $_
        if ($why -eq 'HTTP 404') {
            $hint = if ($p.Column -in $RelocationRecordColumns) { ' — run scripts/Set-DocumentRelocationSchema.ps1 -Apply first' } else { '' }
            Report 'FAIL' "(p7) $($p.Table).$($p.Column) does not exist in this environment$hint"
        } else { Report 'FAIL' "(p7) $($p.Table).$($p.Column) could not be read ($($why -replace '^no HTTP status$', 'no answer'))" }
        continue
    }
    if ($IsIpTarget) { try { Read-ColumnSecurity $p.Table $p.Column | Out-Null } catch { Report 'FAIL' "(p7) $(Get-DvFailure $_ "reading $($p.Table).$($p.Column)")" } }
}
if ($missingColumns -eq 0) { Report 'OK' "(p7) every column to lock exists ($(($Pairs | ForEach-Object { "$($_.Table).$($_.Column)" }) -join ', '))" }

# (p4) nothing outside the BFF still writes the columns.
if ($Target -eq 'DocumentPointers') {
    # (p4a) EVIDENCE: scan every deployed JavaScript (3) and HTML (1) web resource — code pages, form scripts, PCF bundles.
    $scanned = 0; $hits = 0
    $next = "webresourceset?`$select=name,content,webresourcetype&`$filter=webresourcetype eq 1 or webresourcetype eq 3"
    while ($next) {
        $page = Invoke-DvGet $next @{ Prefer = 'odata.maxpagesize=25' }
        foreach ($wr in @($page.value)) {
            $scanned++
            if (-not $wr.content) { continue }
            $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($wr.content))
            $write = Find-PointerWrite $text
            if ($write) {
                $hits++
                Report 'FAIL' "(p4a) web resource '$($wr.name)' still WRITES a locked document column ('$write') — deploy its rebuilt bundle (task 166 f1) before locking"
            }
        }
        $next = $page.'@odata.nextLink'
    }
    if ($scanned -eq 0) { Report 'FAIL' '(p4a) no web resource was read — the scan is wrong, and an empty scan proves nothing' }
    elseif ($hits -eq 0) { Report 'OK' "(p4a) none of the $scanned deployed JavaScript / HTML web resources writes a document pointer" }

    if ($ClientNoLongerWritesPointers) { Report 'OK' '(p4b) operator confirms no browser still runs a cached older bundle' }
    elseif ($Apply) { Report 'FAIL' '(p4b) -ClientNoLongerWritesPointers not passed: a cached older bundle would still write the pointer, and every such upload would be refused once locked' }
    else { Report 'INFO' '(p4b) -ClientNoLongerWritesPointers is required for -Apply' }
}
elseif ($Target -eq 'DocumentNarrowingLinks') {
    # (p4) EVIDENCE: no deployed JavaScript (3) / HTML (1) web resource writes either link. Reads are fine (a parent map, a
    # filter); a write is a Web API bind on the navigation property or a form setValue on the column.
    $writePatterns = @(
        '(?i)sprk_(RelatedCommunication|ParentDocument)@odata\.bind',
        '(?i)getAttribute\(\s*[''"`](sprk_relatedcommunication|sprk_parentdocument)[''"`]\s*\)\s*\.setValue'
    )
    $scanned = 0; $hits = 0
    $next = "webresourceset?`$select=name,content,webresourcetype&`$filter=webresourcetype eq 1 or webresourcetype eq 3"
    while ($next) {
        $page = Invoke-DvGet $next @{ Prefer = 'odata.maxpagesize=25' }
        foreach ($wr in @($page.value)) {
            $scanned++
            if (-not $wr.content) { continue }
            $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($wr.content))
            foreach ($pattern in $writePatterns) {
                if ($text -match $pattern) {
                    $hits++
                    Report 'FAIL' "(p4) web resource '$($wr.name)' WRITES a narrowing link ('$($Matches[0])') — once locked that write is refused"
                    break
                }
            }
        }
        $next = $page.'@odata.nextLink'
    }
    if ($scanned -eq 0) { Report 'FAIL' '(p4) no web resource was read — the scan is wrong, and an empty scan proves nothing' }
    elseif ($hits -eq 0) { Report 'OK' "(p4) none of the $scanned deployed JavaScript / HTML web resources writes sprk_relatedcommunication or sprk_parentdocument" }
}
elseif ($Target -eq 'InvoiceFamilyLinks') {
    # (p4a) EVIDENCE (#2799): no deployed JavaScript (3) / HTML (1) web resource writes a locked column ON A FAMILY TABLE.
    # The detector is table-scoped and fails closed on a payload it cannot read; it is fed the live navigation names.
    $navigationNames = @{}
    foreach ($tableName in $TargetTables) {
        $rels = @((Invoke-DvGet "EntityDefinitions(LogicalName='$tableName')/ManyToOneRelationships?`$select=ReferencingAttribute,ReferencingEntityNavigationPropertyName").value)
        $navigationNames[$tableName] = @($rels | Where-Object { $_.ReferencingAttribute -in @($Pairs | Where-Object { $_.Table -eq $tableName } | ForEach-Object { $_.Column }) } |
                ForEach-Object { $_.ReferencingEntityNavigationPropertyName } | Where-Object { $_ })
        foreach ($p in @($Pairs | Where-Object { $_.Table -eq $tableName })) {
            $nav = @($rels | Where-Object { $_.ReferencingAttribute -eq $p.Column } | ForEach-Object { $_.ReferencingEntityNavigationPropertyName })
            if ($nav.Count -eq 0) { Report 'FAIL' "(p4a) no navigation property was read for $($p.Table).$($p.Column) — the scan could not know its @odata.bind name" }
            elseif (@($nav | Where-Object { $_ -ne $p.Column -and $_.ToLowerInvariant() -ne $p.Column }).Count -gt 0) {
                # #2799 review 2 (R2-2): the BFF recognises a locked bind only as '{column}@odata.bind' (any case;
                # InvoiceFamilyCoreRecordGuard.ColumnOfKey), so a navigation name that is not the column's would carry no
                # locked bind it checks and writes as the app: every such BFF write would break once locked.
                Report 'FAIL' "(p4a) $($p.Table).$($p.Column) binds as '$($nav -join "', '")', not '$($p.Column)@odata.bind' — the BFF writes a locked lookup only through its column-named bind, so its writes of this column would break once locked"
            }
        }
    }
    $scanned = 0; $hits = 0
    $next = "webresourceset?`$select=name,content,webresourcetype&`$filter=webresourcetype eq 1 or webresourcetype eq 3"
    while ($next) {
        $page = Invoke-DvGet $next @{ Prefer = 'odata.maxpagesize=25' }
        foreach ($wr in @($page.value)) {
            $scanned++
            if (-not $wr.content) { continue }
            $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($wr.content))
            foreach ($w in (Find-InvoiceFamilyWrite -Text $text -NavigationNames $navigationNames)) {
                $hits++
                Report 'FAIL' "(p4a) web resource '$($wr.name)' WRITES $($w.Table) ($($w.Shape): $($w.Detail)) — once locked that write is refused; rebuild and deploy it first"
            }
        }
        $next = $page.'@odata.nextLink'
    }
    if ($scanned -eq 0) { Report 'FAIL' '(p4a) no web resource was read — the scan is wrong, and an empty scan proves nothing' }
    elseif ($hits -eq 0) { Report 'OK' "(p4a) none of the $scanned deployed JavaScript / HTML web resources writes a locked invoice-family column" }

    if ($BffWritesInvoiceFamilyLinksAsApp) { Report 'OK' '(p4b) operator confirms the BFF build with #2799 chunks 1-3 (check as the person, write the locked columns as the app) is deployed' }
    elseif ($Apply) { Report 'FAIL' '(p4b) -BffWritesInvoiceFamilyLinksAsApp not passed: an older BFF writes these columns as the caller (and refuses a create that names one), which the lock refuses' }
    else { Report 'INFO' '(p4b) -BffWritesInvoiceFamilyLinksAsApp is required for -Apply' }
}
elseif ($Target -eq 'ProcedurePeople') {
    # (p4) EVIDENCE: no deployed JavaScript (3) / HTML (1) web resource writes one of the columns: a Web API bind on a person lookup, an object
    # key or assignment on a time, or a form setValue on either. Reads (a $select, a grid column) are fine.
    $names = ($Columns | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $writePatterns = @("(?i)($names)@odata\.bind", "(?i)getAttribute\(\s*['""``]($names)['""``]\s*\)\s*\.setValue", "(?i)['""``]?\b($names)\b['""``]?\]?\s*(:(?!:)|=(?!=))")
    $scanned = 0; $hits = 0
    $next = "webresourceset?`$select=name,content,webresourcetype&`$filter=webresourcetype eq 1 or webresourcetype eq 3"
    while ($next) {
        $page = Invoke-DvGet $next @{ Prefer = 'odata.maxpagesize=25' }
        foreach ($wr in @($page.value)) {
            $scanned++
            if (-not $wr.content) { continue }
            $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($wr.content))
            foreach ($pattern in $writePatterns) {
                if ($text -match $pattern) { $hits++; Report 'FAIL' "(p4) web resource '$($wr.name)' WRITES one of the columns ('$($Matches[0])') - once locked that write is refused"; break }
            }
        }
        $next = $page.'@odata.nextLink'
    }
    if ($scanned -eq 0) { Report 'FAIL' '(p4) no web resource was read - the scan is wrong, and an empty scan proves nothing' }
    elseif ($hits -eq 0) { Report 'OK' "(p4) none of the $scanned deployed JavaScript / HTML web resources writes the columns" }
}
elseif ($Target -eq 'ReportCatalog') {
    if ($BffWritesCatalogPointers) { Report 'OK' '(p4) operator confirms the BFF build that stamps the catalog pointer app-only (task 166 f1) is deployed' }
    elseif ($Apply) { Report 'FAIL' '(p4) -BffWritesCatalogPointers not passed: an older BFF registers catalog rows WITH the pointer as the caller, which the lock refuses' }
    else { Report 'INFO' '(p4) -BffWritesCatalogPointers is required for -Apply' }
}

elseif ($IsIpTarget) {
    if ($TargetSpec.Notice) { Report 'INFO' "(p4) $($TargetSpec.Notice)" }

    # (p4) EVIDENCE: every web resource, form, view and process that writes one of the columns.
    $columnsOf = @{}; $entitySets = @{}; $navigationNames = @{}; $libraries = @()
    foreach ($t in $TargetTables) {
        $columnsOf[$t] = @($Pairs | Where-Object { $_.Table -eq $t } | ForEach-Object { $_.Column })
        $entitySets[$t] = (Invoke-DvGet "EntityDefinitions(LogicalName='$t')?`$select=EntitySetName").EntitySetName
        $navigationNames[$t] = @((Invoke-DvGet "EntityDefinitions(LogicalName='$t')/ManyToOneRelationships?`$select=ReferencingAttribute,ReferencingEntityNavigationPropertyName").value |
                Where-Object { $_.ReferencingAttribute -in $columnsOf[$t] } | ForEach-Object { $_.ReferencingEntityNavigationPropertyName } | Where-Object { $_ })

        # Forms: INFO, because a form shows a secured column read-only. Quick view (6) and card (11) forms write nothing.
        $forms = @(Get-DvAll "systemforms?`$select=formid,type,formxml&`$filter=objecttypecode eq '$t'")
        $writing = 0
        foreach ($f in $forms) {
            $libraries += @(Get-IpFormLibrary $f.formxml)
            if ($f.type -in 6, 11) { continue }
            $hit = @(Find-IpFormColumn $f.formxml $columnsOf[$t])
            if ($hit.Count -gt 0) { $writing++; Report 'INFO' "(p4) form $($f.formid) on $t can edit $($hit -join ', '); it shows a secured column read-only" }
        }
        if ($forms.Count -eq 0) { Report 'FAIL' "(p4) no form of $t was read; an empty scan proves nothing" }
        else { Report 'INFO' "(p4) forms on ${t}: $writing of $($forms.Count) can edit one of the columns" }

        # Views: a view writes only where the table's grid is editable.
        $editable = @(Get-DvAll "customcontroldefaultconfigs?`$select=controldescriptionxml&`$filter=primaryentitytypecode eq '$t'" | Where-Object { Test-IpEditableGrid $_.controldescriptionxml }).Count -gt 0
        $views = @(Get-DvAll "savedqueries?`$select=savedqueryid,layoutxml&`$filter=returnedtypecode eq '$t'")
        $showing = 0
        foreach ($v in $views) {
            $hit = @(Find-IpViewColumn $v.layoutxml $columnsOf[$t])
            if ($hit.Count -eq 0) { continue }
            $showing++
            if ($editable) { Report 'INFO' "(p4) view $($v.savedqueryid) on $t can edit $($hit -join ', '); it shows a secured column read-only" }
        }
        Report 'INFO' "(p4) views on ${t}: $(if ($editable) { $showing } else { 0 }) of $($views.Count) can edit one of the columns ($showing show one; the table's grid is $(if ($editable) { 'editable' } else { 'read-only' }))"
    }
    $ipList = New-IpColumnList -Columns $columnsOf -EntitySets $entitySets

    # Web resources: every deployed JavaScript (3) and HTML (1) one, and by column name the libraries the tables' forms load.
    # A managed Microsoft file (solution msdynce_KnowledgeManagementFeatures) whose stored content is empty; it writes nothing. Exactly this name,
    # managed and read as an empty text: any other one without content fails.
    $emptyByMicrosoft = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/browserPreivewFrame.html'
    $scanned = 0; $hits = 0
    foreach ($wr in @(Get-DvAll "webresourceset?`$select=name,content,webresourcetype,ismanaged&`$filter=webresourcetype eq 1 or webresourcetype eq 3" 25)) {
        $scanned++
        if ($wr.name -ceq $emptyByMicrosoft -and $wr.ismanaged -eq $true -and $wr.content -is [string] -and $wr.content.Length -eq 0) {
            Report 'INFO' "(p4) web resource '$emptyByMicrosoft' is a managed Microsoft file with empty content; it writes nothing"; continue
        }
        if (-not $wr.content) { $hits++; Report 'FAIL' "(p4) web resource '$($wr.name)' was read without content, so it is not known what it writes"; continue }
        $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($wr.content))
        $writes = @(Find-IpClientWrite -Text $text -List $ipList -NavigationNames $navigationNames | ForEach-Object { "$($_.Table) ($($_.Shape): $($_.Detail))" })
        if ($wr.name -in $libraries) { $writes += @(Find-IpFormScriptWrite -Text $text -List $ipList | Where-Object { $_ } | ForEach-Object { "a column of its form ('$_')" }) }
        foreach ($w in $writes) { $hits++; Report 'FAIL' "(p4) web resource '$($wr.name)' WRITES $w; deploy its rebuilt version first" }
    }
    if ($scanned -eq 0) { Report 'FAIL' '(p4) no web resource was read; an empty scan proves nothing' }
    elseif ($hits -eq 0) { Report 'OK' "(p4) web resources: 0 of $scanned write one of the columns" }

    # Processes: a process that sets a column runs outside the BFF, so an active one is a gap. A business process flow only shows it.
    $kinds = @{ 0 = 'workflow'; 2 = 'business rule'; 3 = 'action'; 4 = 'business process flow'; 5 = 'cloud flow' }
    $processes = @(Get-DvAll "workflows?`$select=workflowid,category,primaryentity,statecode,xaml,clientdata&`$filter=type eq 1 and (category eq 0 or category eq 2 or category eq 3 or category eq 4 or category eq 5)" 25)
    $writing = 0; $unreadable = 0
    foreach ($w in $processes) {
        # A cloud flow's definition is its client data; every other kind has XAML.
        if ($w.statecode -eq 1 -and [string]::IsNullOrWhiteSpace($(if ($w.category -eq 5) { $w.clientdata } else { "$($w.xaml)$($w.clientdata)" }))) {
            $unreadable++; Report 'FAIL' "(p4) active $($kinds[[int]$w.category]) $($w.workflowid) was read without a definition, so it is not known what it writes"; continue
        }
        $hit = @(Find-IpProcessWrite -Category $w.category -PrimaryEntity $w.primaryentity -Xaml $w.xaml -ClientData $w.clientdata -List $ipList)
        if ($hit.Count -eq 0) { continue }
        $writing++
        $active = $w.statecode -eq 1
        Report $(if ($active -and $w.category -ne 4) { 'FAIL' } else { 'INFO' }) "(p4) $(if ($active) { 'active' } else { 'inactive' }) $($kinds[[int]$w.category]) $($w.workflowid) $(if ($w.category -eq 4) { 'shows' } else { 'WRITES' }) $($hit -join ', ')"
    }
    Report $(if ($writing -or $unreadable) { 'INFO' } else { 'OK' }) "(p4) flows, workflows and business rules: $writing of $($processes.Count) name one of the columns to set it$(if ($unreadable) { "; $unreadable could not be read" })"

    # (p4) the deployed build.
    $confirm = $TargetSpec.Confirm
    if ($PSBoundParameters[$confirm.Switch]) { Report 'OK' "(p4) operator confirms that the BFF build $($confirm.Build) is deployed" }
    elseif ($Apply) { Report 'FAIL' "(p4) -$($confirm.Switch) not passed: -Apply needs the operator's confirmation that the BFF build $($confirm.Build) is deployed" }
    else { Report 'INFO' "(p4) -$($confirm.Switch) is required for -Apply: it confirms that the BFF build $($confirm.Build) is deployed" }

    if ($Target -eq 'IpRenewalRow') {
        # (p8) The right, design item and period number were members of the retired key; Dataverse secures no key column.
        $retiredKey = 'sprk_iprenewal_rightperiod'
        $keys = @((Invoke-DvGet "EntityDefinitions(LogicalName='sprk_iprenewal')/Keys?`$select=SchemaName").value | ForEach-Object { $_.SchemaName })
        if ($retiredKey -in $keys) { Report 'FAIL' "(p8) the retired alternate key $retiredKey exists; remove it first (Set-IpRenewalSchema.ps1 -RemovePeriodKey -Apply)" }
        else { Report 'OK' "(p8) the retired alternate key $retiredKey is absent" }

        # (p9) Set-IpRenewalSchema.ps1 owns the row id computation; its own process, so its module and exit stay out of this one.
        $answer = pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'Set-IpRenewalSchema.ps1') -EnvironmentUrl $EnvironmentUrl -CheckRowIds 2>&1 | Out-String
        $checkExit = $LASTEXITCODE
        $counted = [regex]::Match($answer, 'Renewal rows: (\d+)\. With another id than the computed one: (\d+)')
        if (-not $counted.Success) { Report 'FAIL' '(p9) the renewal row ids could not be checked (Set-IpRenewalSchema.ps1 -CheckRowIds gave no counts)' }
        else { Report $(if ($checkExit -eq 0 -and [int]$counted.Groups[2].Value -eq 0) { 'OK' } else { 'FAIL' }) "(p9) $($counted.Groups[2].Value) of $($counted.Groups[1].Value) renewal rows have another id than the computed one; 0 is required" }
    }

    # (p11) as AccessMarkerColumns: no other profile grants create or update, checked before anything is secured. (c) reports it in the other modes.
    if ($Apply) {
        foreach ($p in $Pairs) {
            $Step = "reading who else writes $($p.Table).$($p.Column)"
            foreach ($g in @(Get-OtherWriter $p.Table $p.Column)) { Report 'FAIL' "(p11) profile '$($g.fieldsecurityprofileid.name)' already grants create or update on $($p.Table).$($p.Column); only '$WriterProfileName'$(if (Test-OntologyWriterPair $p.Table $p.Column) { " and '$OntologyProfileName'" }) may" }
        }
    }

    if ($TargetSpec.ReadBeforeApply -and -not $Verify) {
        # (p12) Per column, before the first write: each BFF application user reads it. A System Administrator reads it before, while and after it is
        # secured. Any other one reads it through the writer profile: that needs the membership, no row there without Read, and a stopped BFF until the
        # row is made, because Dataverse takes a row only on a secured column. -Verify asks the platform instead (below).
        $writerIds = @($writer.systemuserprofiles_association | Where-Object { $_ } | ForEach-Object { "$($_.systemuserid)" })
        foreach ($p in $Pairs) {
            $Table = $p.Table   # Get-Permission reads it from this scope
            $proved = 0; $why = 'no BFF application user was read'
            foreach ($u in $bffUsers) {
                if ("$($u.systemuserid)" -in $adminBffIds) { $proved++; continue }
                if (-not $writer -or "$($u.systemuserid)" -notin $writerIds) { $why = "one is neither a System Administrator nor a member of '$WriterProfileName'"; continue }
                if (-not $BffStoppedDuringApply) { $why = 'one is no System Administrator, and the BFF is not stated to be stopped (-BffStoppedDuringApply)'; continue }
                $row = try { Get-Permission $writer.fieldsecurityprofileid $p.Column } catch { $why = "whether '$WriterProfileName' has a row on it could not be read"; continue }
                if ($row -and $row.canread -ne 4) { $why = "'$WriterProfileName' has a row on it without Read"; continue }
                $proved++
            }
            if ($bffUsers.Count -gt 0 -and $bffUsers.Count -eq $BffApplicationIds.Count -and $proved -eq $bffUsers.Count) { Report 'OK' "(p12) $Table.$($p.Column): each of the $proved BFF application user(s) reads it once it is secured" }
            else { Report $(if ($Apply) { 'FAIL' } else { 'INFO' }) "(p12) $Table.$($p.Column): it is not proved that the BFF's application reads it once it is secured ($proved of $($BffApplicationIds.Count) application user(s)): $why. -Apply writes nothing without that proof" }
        }
    }
    if ($TargetSpec.EveryApplicationReads -and -not $Verify) {
        # (p12) The same for every other application user. One that is no System Administrator reads the column through the reader profile, its own or a
        # team's, with no row there without Read; it is not stopped for the run, so the output says how many read empty until that row is made.
        # -Verify asks the platform about every enabled user instead (below).
        $state = if ($Apply) { 'FAIL' } else { 'INFO' }
        $others = $null
        try { $others = @(Get-DvOtherApplicationReader $TargetSpec.ReadersOf) } catch { Report $state "(p12) the other application users with Read on $($TargetSpec.ReadersOf) could not be read, so it is not proved that they read the columns once they are secured. -Apply writes nothing without that proof" }
        if ($null -ne $others) {
            $otherApplicationIds = @($others | Where-Object { -not $_.Administrator } | ForEach-Object { $_.Id })
            $readerTeams = @($reader.teamprofiles_association | Where-Object { $_ } | ForEach-Object { "$($_.teamid)" })
            $readerUsers = @($reader.systemuserprofiles_association | Where-Object { $_ } | ForEach-Object { "$($_.systemuserid)" })
            foreach ($p in $Pairs) {
                $Table = $p.Table   # Get-Permission reads it from this scope
                $rowReads = try { $row = Get-Permission $reader.fieldsecurityprofileid $p.Column; -not $row -or $row.canread -eq 4 } catch { $false }
                $proved = @($others | Where-Object { $_.Administrator -or ($rowReads -and ($_.Id -in $readerUsers -or @($_.Teams | Where-Object { $_ -in $readerTeams }).Count -gt 0)) }).Count
                if ($proved -eq $others.Count) { Report 'OK' "(p12) $Table.$($p.Column): each of the $proved other application user(s) with Read on $($TargetSpec.ReadersOf) reads it once it is secured and granted" }
                else { Report $state "(p12) $Table.$($p.Column): it is not proved that every other application user with Read on $($TargetSpec.ReadersOf) reads it once it is secured ($proved of $($others.Count)): $(if ($rowReads) { "one is neither a System Administrator nor reached by '$ReaderProfileName'" } else { "whether the row of '$ReaderProfileName' on it gives Read could not be read, or it does not" }). -Apply writes nothing without that proof" }
            }
            if ($otherApplicationIds.Count) { Report 'INFO' "(p12) $($otherApplicationIds.Count) of them read a column empty from the moment it is secured until the reader's row is made: they are no System Administrators" }
            if ($ontologyWriterUser) { Report 'INFO' "(p12) 1 account was not asked: the Ontology writer, named by -OntologyWriterApplicationId. Its own connection reads no right, and writes neither $(@($TargetSpec.Pairs | Sort-Object) -join ' nor ')" }
        }
    }
    if ($TargetSpec.CountOtherFamily) {
        # (p13) Before the first write, and with -Verify: every right has a family, and its stamp names that family.
        $state = if ($Apply -or $Verify) { 'FAIL' } else { 'INFO' }
        $notMet = if ($Apply -or $Verify) { '' } else { ' (not yet met: -Apply and -Verify require 0)' }
        try {
            $counted = Get-RightFamilyCount
            Report $(if ($counted.WithoutFamily) { $state } else { 'OK' }) "(p13) $($counted.WithoutFamily) of $($counted.Rights) right(s) have no family$(if ($counted.WithoutFamily) { $notMet })"
            Report $(if ($counted.OtherStamp) { $state } else { 'OK' }) "(p13) $($counted.OtherStamp) of $($counted.Rights) right(s) have a family and a stamp that is missing or names another one$(if ($counted.OtherStamp) { $notMet })"
        } catch { Report $state "(p13) NOT COUNTED: the rights without a family, or with another family in their stamp, could not be read, or not by a System Administrator. That is not 0$notMet" }
    }

    # Columns a change compares with the caller's own read: a secured one reads empty to a caller, so -Verify names it.
    foreach ($c in $IpColumnList.ComparedOnTheCallersRead) {
        $state = try { if ((Read-ColumnSecurity 'sprk_ipright' $c).IsSecured) { 'is field-secured' } } catch { 'could not be read' }
        if ($state) { Report $(if ($Verify) { 'FAIL' } else { 'INFO' }) "sprk_ipright.$c ${state}: it is compared on the caller's own read and must stay readable to the caller" }
    }
}

if ($Apply -and $gaps.Count -gt 0) {
    Write-Host "`nREFUSED: -Apply needs every precondition to pass ($($gaps.Count) gap(s)). Nothing was written." -ForegroundColor Red
    $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}

# ── (a0) AccessMarkerColumns: the writer profile and its members, BEFORE any column is secured ───────────────
# Membership on a profile with no permission row is inert, so adding it first never widens anything; securing first would
# leave internal users unable to edit a marker until the add. Adds only; a wrong member was a FAIL above (refused).
if ($Apply -and $IsMarkerTarget) {
    Write-Host "`n(a0) $WriterProfileName"
    $Step = "step (a0), the profile '$WriterProfileName' and its members"
    if (-not $writer) {
        Invoke-DvWrite POST 'fieldsecurityprofiles' @{ fieldsecurityprofileid = $TargetSpec.WriterProfileId; name = $WriterProfileName; description = $TargetSpec.WriterDescription } @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
        Report 'DONE' "created profile '$WriterProfileName' ($($TargetSpec.WriterProfileId)) in $SolutionUniqueName"
    }
    $writerId = $TargetSpec.WriterProfileId
    foreach ($u in $PendingWriterUsers) {
        Invoke-DvWrite POST "fieldsecurityprofiles($writerId)/systemuserprofiles_association/`$ref" @{ '@odata.id' = "$Api/systemusers($($u.systemuserid))" } | Out-Null
        Report 'DONE' "added BFF app user '$($u.fullname)' to $WriterProfileName"
    }
    foreach ($t in $PendingWriterTeams) {
        Invoke-DvWrite POST "fieldsecurityprofiles($writerId)/teamprofiles_association/`$ref" @{ '@odata.id' = "$Api/teams($($t.teamid))" } | Out-Null
        Report 'DONE' "added default team '$($t.name)' (BU '$($t.businessunitid.name)') to $WriterProfileName"
    }
    # Read back before anything is secured: a member that did not land would lose (a team) or never gain (a BFF user) the
    # edit the moment its column is secured.
    $writer = @(Get-Profile $WriterProfileName) | Select-Object -First 1
    $backTeams = @($writer.teamprofiles_association | Where-Object { $_ } | ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
    $backUsers = @($writer.systemuserprofiles_association | Where-Object { $_ } | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
    $notLanded = @(@($internalTeams | Where-Object { $_.teamid.ToString().ToLowerInvariant() -notin $backTeams } | ForEach-Object { "team '$($_.name)'" }) +
        @($bffUsers | Where-Object { $_.systemuserid.ToString().ToLowerInvariant() -notin $backUsers } | ForEach-Object { "BFF app user '$($_.fullname)'" }))
    if (-not $writer -or $notLanded.Count -gt 0) {
        Write-Host "`nSTOPPED before securing anything: the writer profile read back without $(if ($writer) { $notLanded -join ', ' } else { 'itself' }). Nothing is secured; re-run -Apply." -ForegroundColor Red
        exit 1
    }
    Report 'OK' "'$WriterProfileName' read back with every internal default team ($($internalTeams.Count)) and BFF app user ($($bffUsers.Count))"
}

# ── (a)+(b) SECURE, then grant at once ──────────────────────────────────────────────────────────────────────
Write-Host "`n(a)+(b) Field-level security"
function Grant-Permission([string]$ProfileId, [string]$Column, [int]$Create, [int]$Update = $Create) {
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-DvWrite POST 'fieldpermissions' @{
                entityname = $Table; attributelogicalname = $Column
                canread = 4; cancreate = $Create; canupdate = $Update
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
            } | Out-Null
            return
        } catch {
            $notYetSecured = "$($_.ErrorDetails.Message) $($_.Exception.Message)" -match '0x8004f508'
            if (-not $notYetSecured -or $attempt -ge 12) { throw }
            Write-Host "    $Table.$Column not yet seen as secured by the field-permission service; retrying ($attempt/12)..."
            Start-Sleep -Seconds 5
        }
    }
}
# The platform's answer that each BFF application user that is no System Administrator reads the column, asked up to 12 times each. With
# EveryApplicationReads the other application users of (p12), too.
$askedApplications = if ($TargetSpec.EveryApplicationReads) { 'application user' } else { 'BFF application user' }
function Test-BffColumnRead([string]$Column) {
    $columnId = "$((Read-ColumnSecurity $Table $Column 'MetadataId,IsSecured').MetadataId)"
    foreach ($id in @(@($bffUsers | ForEach-Object { "$($_.systemuserid)" } | Where-Object { $_ -notin $adminBffIds }) + @($otherApplicationIds))) {
        for ($attempt = 1; -not $columnId -or $columnId -notin @(Get-DvReadableColumn $id); $attempt++) {
            if ($attempt -ge 12) { return $false }
            Start-Sleep -Seconds 5
        }
    }
    return $true
}
function Write-MaskedRecovery([string]$Column, [string]$Cause) {
    Write-Host ''
    Write-Host "  !!! RECOVERY REQUIRED NOW — $Table.$Column may be field-secured WITHOUT its reader permission !!!" -ForegroundColor Red
    $consequence = switch ($Target) {
        'DocumentNarrowingLinks' { 'users and forms then see no link; the narrowing itself reads app-only' }
        'ProcedurePeople' { 'views then show no person and no time; the BFF reads them as the application' }
        'AccessMarkerColumns' { 'a Restricted or internal-only record then LOOKS ordinary on forms, ribbons and grids; the BFF reads it as System Administrator' }
        { $IsIpTarget } { 'IP forms, views and checks that read as the user then see no value' }
        'InvoiceFamilyLinks' { 'invoice-family rows then show no matter, project, work assignment or invoice on forms, views and caller-identity reads' }
        default { 'files / reports stop opening' }
    }
    Write-Host "  Every non-administrator then reads $Column EMPTY ($consequence)." -ForegroundColor Red
    Write-Host "  Cause: $Cause" -ForegroundColor Red
    Write-Host '  Do ONE of these, now: (1) fix the cause and re-run -Apply (it grants only what is missing on an already' -ForegroundColor Red
    Write-Host "  secured column), then -Verify; (2) or $(if ($IsIpTarget) { "run -Target $Target -Revert -Apply, or " })clear 'Enable column security' on $Table.$Column and publish $Table." -ForegroundColor Red
}

$unsecuredColumns = [System.Collections.Generic.List[string]]::new()   # IP targets, -Verify
$rowlessColumns = [System.Collections.Generic.List[string]]::new()     # the same: secured, and a profile has no row
$unheldRoles = [System.Collections.Generic.List[string]]::new()        # the same: an IP role without a holder to ask
$unheldTeamRoles = [System.Collections.Generic.List[string]]::new()    # the same: of those, the roles that a team has
$groupTeamRoles = [System.Collections.Generic.List[string]]::new()     # the same: an IP role that an Entra group team has
foreach ($pairToLock in $Pairs) {
    # Get-Permission, Grant-Permission, Set-ColumnSecured and Write-MaskedRecovery read $Table from this scope.
    $Table = $pairToLock.Table
    $column = $pairToLock.Column
    $Step = "field security of $Table.$column"
    # Dataverse cannot field-secure a column in an alternate key (0x80060896); sprk_graphitemid_uk is load-bearing (dedup, Compose upsert). Owner decision 2026-10-06.
    if ($Table -eq 'sprk_document' -and $column -eq 'sprk_graphitemid') { Report 'INFO' 'sprk_graphitemid not field-secured: part of alternate key sprk_graphitemid_uk (Dataverse 0x80060896); re-pointing is bounded by the locked drive id + the unique key + the BFF strict pointer check'; continue }
    $attr = try { Read-ColumnSecurity $Table $column } catch { if ($IsIpTarget) { Report 'FAIL' "$Table.$column was left as it is: $(Get-DvFailure $_)" }; $null }
    if (-not $attr) { continue }   # (p7) reported it; -Apply was refused above
    $specs = @(@{ P = $reader; Name = $ReaderProfileName; Create = 0; Update = 0 }, @{ P = $writer; Name = $WriterProfileName; Create = 4; Update = 4 })
    $hasOntologyWriter = Test-OntologyWriterPair $Table $column
    if ($hasOntologyWriter) { $specs += @{ P = $ontologyProfile; Name = $OntologyProfileName; Create = 0; Update = 4 } }

    if ($attr.IsSecured) {
        Report 'OK' "$Table.$column is field-secured"
        if ($Apply) {
            try { foreach ($s in $specs) { if (-not (Get-Permission $s.P.fieldsecurityprofileid $column)) { Grant-Permission $s.P.fieldsecurityprofileid $column $s.Create $s.Update } } }
            catch {
                Write-MaskedRecovery $column "granting a missing profile permission on the already-secured column failed: $(Get-DvFailure $_)"
                throw (Get-DvFailure $_ "granting the profiles of $Table.$column")
            }
            if ($TargetSpec.ReadBeforeApply) {
                # Asked of an already secured column too. This run did not secure it, so it is never reverted here: the run stops.
                # The error text of a question that failed is not printed: it can hold an id.
                $unproved = try { if (-not (Test-BffColumnRead $column)) { "the platform says that a$(if ($TargetSpec.EveryApplicationReads) { 'n' }) $askedApplications does not read it" } } catch { "the platform could not be asked whether the ${askedApplications}s read it" }
                if ($unproved) {
                    Report 'FAIL' "$Table.$column is field-secured and granted, but $unproved. This run did not secure it and leaves it secured"
                    Write-Host "  STOPPED. The columns that this run reported as DONE stay secured with their grants, not published yet: re-run -Apply (it finishes the rest and publishes), or run -Revert -Apply." -ForegroundColor Yellow
                    exit 1
                }
            }
        }
    }
    elseif ($Verify) { if ($IsIpTarget) { $unsecuredColumns.Add("$Table.$column") }; Report 'MISSING' "$Table.$column is NOT field-secured$(if ($IsMarkerTarget) { ' — any user with Write can lower it' } elseif (-not $IsIpTarget) { ' — any user with Write can re-point a row' })" }
    elseif ($IsDryRun) { Report 'WOULD' "secure $Table.$column, then at once grant the reader (read) and writer (read/create/update) profiles$(if ($hasOntologyWriter) { ' and the Ontology writer''s own (read/update)' })" }
    else {
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        try {
            # Inside the try: a write that was applied but whose answer was lost is rolled back too.
            Set-ColumnSecured $column $true
            foreach ($s in $specs) { if (-not (Get-Permission $s.P.fieldsecurityprofileid $column)) { Grant-Permission $s.P.fieldsecurityprofileid $column $s.Create $s.Update } }
            $clock.Stop()
            if ($IsIpTarget) {
                for ($attempt = 1; -not (Read-ColumnSecurity $Table $column).IsSecured; $attempt++) {
                    if ($attempt -ge 12) { throw "$Table.$column was secured and granted, but still reads as not field-secured" }
                    Start-Sleep -Seconds 5
                }
            }
            if ($TargetSpec.ReadBeforeApply) {
                # The platform says so, too, for each BFF application user that is no System Administrator, before the next column is secured.
                if (-not (Test-BffColumnRead $column)) { throw "$Table.$column was secured and granted, but the platform says that a$(if ($TargetSpec.EveryApplicationReads) { 'n' }) $askedApplications does not read it" }
            }
        } catch {
            $grantError = $_
            Write-Host "  FAIL     securing $Table.$column or granting its profiles failed: $(Get-DvFailure $grantError)" -ForegroundColor Red
            Write-Host "           reverting $Table.$column to NOT field-secured, so no reader is left masked..." -ForegroundColor Yellow
            try {
                Set-ColumnSecured $column $false
                Invoke-DvWrite POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
                $back = (Read-ColumnSecurity $Table $column).IsSecured
                if ($back) { throw "the revert was accepted but $Table.$column still reads IsSecured=true" }
                Write-Host "  REVERTED $Table.$column is NOT field-secured again. Fix the cause, then re-run -Apply." -ForegroundColor Yellow
            } catch {
                Write-MaskedRecovery $column "securing or granting failed ($(Get-DvFailure $grantError)) AND the revert failed ($(Get-DvFailure $_))"
            }
            if ($IsIpTarget) { Write-Host "  STOPPED. The columns that this run reported as DONE stay secured with their grants, not published yet: re-run -Apply (it finishes the rest and publishes), or run -Revert -Apply." -ForegroundColor Yellow }
            throw (Get-DvFailure $grantError "securing or granting $Table.$column")
        }
        $clock.Stop()
        Report 'DONE' ("secured $Table.$column and granted $(if ($hasOntologyWriter) { 'the three' } else { 'both' }) profiles — masked window {0:N1}s (secure → reader grant)" -f $clock.Elapsed.TotalSeconds)
    }

    foreach ($s in $specs) {
        if (-not $s.P) {
            # AccessMarkerColumns' writer before step (a0) has made it: (p1) reported it; a dry run says what -Apply grants.
            if (-not $Verify -and $IsDryRun) { Report 'WOULD' "grant $($s.Name) on $Table.$column" }
            continue
        }
        $perm = Get-Permission $s.P.fieldsecurityprofileid $column
        if ($perm) {
            if ($perm.canread -eq 4 -and $perm.cancreate -eq $s.Create -and $perm.canupdate -eq $s.Update) { Report 'OK' "$($s.Name) on $Table.$column (read=4 create=$($s.Create) update=$($s.Update))" }
            else { Report 'FAIL' "$($s.Name) on $Table.$column is read=$($perm.canread) create=$($perm.cancreate) update=$($perm.canupdate); expected read=4 create=$($s.Create) update=$($s.Update)" }
        } elseif ($Verify) {
            Report 'MISSING' "$($s.Name) on $Table.$column"
            if ($IsIpTarget -and $attr.IsSecured) { $rowlessColumns.Add("$Table.$column ($($s.Name))") }
        }
        elseif ($IsDryRun) { Report 'WOULD' "grant $($s.Name) on $Table.$column" }
        else { Report 'FAIL' "$($s.Name) on $Table.$column is still missing after -Apply granted it" }
    }

    # (c) every OTHER writer
    $otherWriters = @(Get-OtherWriter $Table $column)
    foreach ($o in $otherWriters) { Report 'FAIL' "profile '$($o.fieldsecurityprofileid.name)' can also write $Table.$column — only '$WriterProfileName'$(if ($hasOntologyWriter) { " and '$OntologyProfileName'" }) may" }
}

# The second question about the reserved units, for their Entra group teams: none may hold a role that gives Read on the table, System Administrator
# included, whoever is listed as a member (Get-DvGroupTeamGrant). A team whose business unit was not answered counts as one of them. The other group
# teams are counted, as information. Only an answer that passes its control is taken (Test-DvGivingRoleControl).
function Test-DvReservedGroupTeam([string]$TableName, $Privilege, [string[]]$ReservedIds) {
    $unproved = "so it is not proved that no Entra group team of a reserved business unit gives Read on $TableName"
    try {
        $source = Get-DvGivingRole @($Privilege)
        if (-not (Test-DvGivingRoleControl $source.Giving @("$($Privilege.Name)"))) {
            Report 'FAIL' "the roles are judged only when the platform names the System Administrator role for Read on $TableName and the account that runs this holds that role, own or through a team, $unproved"
            return
        }
        $teams = @(Get-DvGroupTeamGrant $source.Giving)
    } catch { Report 'FAIL' "the Entra group teams, or the roles that give Read on $TableName, could not be read, $unproved"; return }
    $reserved, $others = $teams.Where({ -not $_.Unit -or $_.Unit -in $ReservedIds }, 'Split')
    $giving = @($reserved | Where-Object { $_.Gives }).Count
    $untold = @($reserved | Where-Object { -not $_.Told }).Count
    $of = "Entra group team(s) of the $($ReservedIds.Count) reserved business unit(s)"
    if ($untold) { Report 'FAIL' "$untold $of have roles that could not be read, $unproved" }
    if ($giving) { Report 'FAIL' "$giving $of hold a role that gives Read on $TableName; none may" }
    if (-not $untold -and -not $giving) { Report 'OK' "0 $of hold a role that gives Read on $TableName" }
    $othersGiving = @($others | Where-Object { $_.Gives }).Count
    $othersUntold = @($others | Where-Object { -not $_.Told }).Count
    if ($othersGiving -or $othersUntold) { Report 'INFO' "$othersGiving other Entra group team(s) hold a role that gives Read on $TableName$(if ($othersUntold) { "; the roles of $othersUntold more could not be read" }). Members of a group team who never signed in to this environment were not asked" }
}

if ($IsIpTarget -and $Verify) {
    # The platform's own answer per person (rights through teams included), as counts. An unsecured column was reported above.
    Write-Host "`nReaders (RetrievePrincipalAttributePrivileges)"
    $Step = 'reading who reads the columns'
    # A role that is not there, or a read that fails, is a FAIL, never "no holder". Its error text is not printed: it can hold an id.
    # The System Administrators by the template id of the root role, the two IP roles by name.
    $admins = $null; $holdersOf = @{}; $teamsOf = @{}
    foreach ($roleName in 'System Administrator', 'Spaarke IP User', 'Spaarke IP Administrator') {
        $holders = @{}; $teamsOf[$roleName] = 0; $groupTeamCount = 0
        try {
            $roles = @(if ($roleName -eq 'System Administrator') { Get-DvAdministratorRole } else { Get-DvAll "roles?`$select=roleid&`$filter=name eq '$roleName'" -ListRequired })
            if ($roles.Count -eq 0) { Report 'FAIL' "${roleName}: the role is not in this environment, so Read is not proved"; continue }
            foreach ($role in $roles) {
                $users = @(Get-DvAll "roles($($role.roleid))/systemuserroles_association?`$select=systemuserid,isdisabled" -ListRequired)
                foreach ($tm in @(Get-DvAll "roles($($role.roleid))/teamroles_association?`$select=teamid,teamtype" -ListRequired)) {
                    $teamsOf[$roleName]++
                    # Every team that is not known to be an owner (0) or access (1) team counts as an Entra group team.
                    if ($tm.teamtype -notin 0, 1) { $groupTeamCount++ }
                    $users += @(Get-DvAll "teams($($tm.teamid))/teammembership_association?`$select=systemuserid,isdisabled" -ListRequired)
                }
                foreach ($u in @($users | Where-Object { $_ -and -not $_.isdisabled })) { $holders["$($u.systemuserid)"] = $true }
            }
        } catch { Report 'FAIL' "${roleName}: its holders could not be counted (a read failed), so Read is not proved"; continue }
        if ($roleName -eq 'System Administrator') { $admins = $holders; continue }
        if ($null -ne $admins) { $holdersOf[$roleName] = @($holders.Keys | Where-Object { -not $admins.ContainsKey($_) }) }
        if ($groupTeamCount -gt 0) {
            # Dataverse lists a member of a group team from the first sign-in on, so this role is never fully checked.
            $groupTeamRoles.Add($roleName)
            Write-Host "  NOT FULLY CHECKED: $groupTeamCount Entra group team(s) have $roleName; members of a group team who never signed in to this environment were not asked" -ForegroundColor Yellow
        }
    }
    $securedIds = @{}
    foreach ($p in $Pairs) {
        $a = try { Read-ColumnSecurity $p.Table $p.Column 'MetadataId,IsSecured' } catch { Report 'FAIL' "Read is not proved for one column: $(Get-DvFailure $_ "reading $($p.Table).$($p.Column)")"; $null }
        if ($a.IsSecured) { $securedIds["$($p.Table).$($p.Column)"] = "$($a.MetadataId)" }
    }
    # Without the System Administrators nobody can be told apart from them: that FAIL is reported above, and nobody is asked. An IP role
    # that was not counted has its FAIL above, too.
    $groups = @(if ($null -ne $admins) {
            @{ Name = 'writer application users'; Ids = @(@($bffUsers) + @(if ($TargetSpec.NeedsOntologyWriter) { $ontologyWriterUser }) | Where-Object { $_ } | ForEach-Object { "$($_.systemuserid)" } | Select-Object -Unique) }
            foreach ($roleName in 'Spaarke IP User', 'Spaarke IP Administrator') { if ($holdersOf.ContainsKey($roleName)) { @{ Name = "$roleName holders without System Administrator"; Role = $roleName; Ids = $holdersOf[$roleName] } } }
        })
    foreach ($g in $groups) {
        if (@($g.Ids).Count -eq 0) {
            if ($g.Role) {
                # A member of a team can be missing from the answer, so a role that a team has is not proved to be held by nobody.
                $unheldRoles.Add($g.Role); $teamCount = $teamsOf[$g.Role]; if ($teamCount -gt 0) { $unheldTeamRoles.Add($g.Role) }
                Write-Host "  NOT CHECKED: no holder of $($g.Role) is enabled in this environment but System Administrators, so Read was not asked for this role$(if ($teamCount -gt 0) { "; $teamCount team(s) have the role, so that nobody holds it is not proved" })" -ForegroundColor Yellow
            }
            else { Report 'FAIL' "$($g.Name): none enabled in this environment, so Read is not proved" }
            continue
        }
        $canRead = @{}; foreach ($k in $securedIds.Keys) { $canRead[$k] = 0 }
        try {
            foreach ($id in $g.Ids) {
                $readable = if ($admins.ContainsKey($id)) { $null } else {
                    @((Invoke-DvGet "systemusers($id)/Microsoft.Dynamics.CRM.RetrievePrincipalAttributePrivileges()").AttributePrivileges | Where-Object { $_.CanRead -eq 4 -or $_.CanRead -eq $true } | ForEach-Object { "$($_.AttributeId)" })
                }
                foreach ($k in $securedIds.Keys) { if ($admins.ContainsKey($id) -or $securedIds[$k] -in $readable) { $canRead[$k]++ } }
            }
        } catch { Report 'FAIL' "$($g.Name): the platform's answer could not be read, so Read is not proved"; continue }
        foreach ($k in @($securedIds.Keys | Sort-Object)) { Report $(if ($canRead[$k] -eq @($g.Ids).Count) { 'OK' } else { 'FAIL' }) "$k read by $($canRead[$k]) of $(@($g.Ids).Count) $($g.Name): $(if ($canRead[$k] -eq @($g.Ids).Count) { 'yes' } else { 'no' })" }
    }

    if ($TargetSpec.ReadersOf) {
        # Two questions about EVERY enabled user, whatever role, own or through a team, gives the Read: (1) who can read the table reads each
        # secured column; (2) nobody of a reserved unit can read the table. The Ontology writer is left out by its exact id, never by its unit:
        # of (2) always; of (1) only where its code uses none of the target's columns (enforced by: OntologyWriterBaseDateGuardTests). Where it
        # writes them (NeedsOntologyWriter) its own profile gives it Read, so (1) is asked of it, too.
        # The platform's own Support User account (Test-DvPlatformSupportUser) is not asked (1); it is asked (2).
        # The platform answers per user. An answer that cannot be read is a FAIL; its error text is not printed: it can hold an id.
        $readTable = $TargetSpec.ReadersOf
        Write-Host "`nEvery enabled user with Read on $readTable (RetrieveUserSetOfPrivilegesByNames)"
        $people = @(); $readPrivilege = $null; $privilege = $null
        try {
            $readPrivilege = Get-DvPrivilege $readTable 'Read'
            $privilege = "$($readPrivilege.Name)"
            $people = @(Get-DvEnabledUser)
        } catch { $people = @(); Report 'FAIL' "the enabled users, or the Read privilege of $readTable, could not be read, so neither question about every user is proved" }

        $reservedIds = @($defaultTeamSplit.ReservedUnits | ForEach-Object { $_.BusinessUnitId } | Where-Object { $_ })
        if ($readPrivilege) { Test-DvReservedGroupTeam $readTable $readPrivilege $reservedIds }
        if ($people.Count -gt 0) {
            # $leftOut: how often the Ontology writer was among them.
            $readers = 0; $reservedReaders = 0; $unread = 0; $leftOut = 0; $supportLeftOut = 0
            $asksWriter = [bool]$TargetSpec.NeedsOntologyWriter
            $canRead = @{}; foreach ($k in $securedIds.Keys) { $canRead[$k] = 0 }
            foreach ($person in $people) {
                $id = "$($person.systemuserid)"
                $isWriter = $ontologyWriterUser -and $id -eq "$($ontologyWriterUser.systemuserid)"
                if ($isWriter) { $leftOut++; if (-not $asksWriter) { continue } }
                try {
                    if (@(Get-DvHeldPrivilege $id $privilege).Count -eq 0) { continue }
                    if (-not $isWriter -and "$($person._businessunitid_value)" -in $reservedIds) { $reservedReaders++ }
                    if (Test-DvPlatformSupportUser $person) { $supportLeftOut++; continue }
                    $readers++
                    # As above, a System Administrator reads every column.
                    $isAdmin = $null -ne $admins -and $admins.ContainsKey($id)
                    $readable = if ($isAdmin) { @() } else { @(Get-DvReadableColumn $id) }
                    foreach ($k in $securedIds.Keys) { if ($isAdmin -or ($securedIds[$k] -and $securedIds[$k] -in $readable)) { $canRead[$k]++ } }
                } catch { $unread++ }
            }
            # While an answer is missing, only what is wrong is reported below: an OK would claim an answer for everyone.
            $complete = $readers -gt 0 -and -not $unread -and (-not $ontologyWriterUser -or $leftOut -eq 1)
            if ($leftOut -eq 1 -and $asksWriter) { Report 'INFO' "1 account was left out of the question about the reserved business units, and of no other: the Ontology writer, named by -OntologyWriterApplicationId. It writes $(@($TargetSpec.Pairs | Sort-Object) -join ', '), so it needs Read on them through its own profile: like every other user with Read on $readTable it counts in the question about the columns" }
            elseif ($leftOut -eq 1) { Report 'INFO' "1 account was left out of both questions: the Ontology writer, named by -OntologyWriterApplicationId. It does not use $(@($TargetSpec.Pairs | Sort-Object) -join ' or '): $(if ($TargetSpec.EveryApplicationReads) { 'its own connection reads no right and writes neither' } else { 'its code neither reads nor writes them' })" }
            elseif ($ontologyWriterUser) { Report 'FAIL' "the Ontology writer is $leftOut time(s) among the enabled users that were read, not once, so neither question about every user is proved" }
            if ($supportLeftOut) { Report 'INFO' "$supportLeftOut account$(if ($supportLeftOut -eq 1) { ' was' } else { 's were' }) left out of the question about the columns, and of no other: the platform's own Support User account (access mode 3, no application id, no Entra object id) is not asked about the columns" }
            if ($unread) { Report 'FAIL' "$unread of $($people.Count) enabled user(s) gave no answer that could be read, so neither question about every user is proved" }
            # The BFF's own user has Read, so "nobody" is a wrong answer, not a good one.
            if ($readers -eq 0) { Report 'FAIL' "no enabled user has Read on $readTable by any role, so neither question about every user is proved" }
            else { foreach ($k in @($securedIds.Keys | Sort-Object)) { $all = $canRead[$k] -eq $readers; if ($all -and -not $complete) { continue }; Report $(if ($all) { 'OK' } else { 'FAIL' }) "$k read by $($canRead[$k]) of $readers enabled user(s) with Read on $readTable by any role: $(if ($all) { 'yes' } else { 'no' })" } }
            if ($reservedReaders -or $complete) { Report $(if ($reservedReaders) { 'FAIL' } else { 'OK' }) "$reservedReaders enabled user(s) of the $($reservedIds.Count) reserved business unit(s) in this environment have Read on $readTable; none may, except the Ontology writer" }
        }
    }
}

# Who can create, change or delete a row of a table that only the application changes: every enabled user is asked, by any role, own or through a
# team. Left out: the application users that this run names (the BFF's and the Ontology writer). An application user passes when all of these rights
# come from the platform's own roles (Get-DvPlatformRoleName): one other role that gives one of them, and it does not. A System Administrator is
# known by the role template id of a root role. No Entra group team may hold a role that gives one of the rights, a platform role included, System
# Administrator excepted (Get-DvGroupTeamGrant). Two sources, which must agree for every user that is neither left out nor a System Administrator:
# the platform's answer per user, and the roles with their holders (Get-DvRoleHolder). Which roles give a right is asked per right
# (Get-DvGivingRole), and nothing is concluded from an answer that fails its control (Test-DvGivingRoleControl). Counts only. -Verify requires the
# answer 0; the dry run says how far it is.
function Test-DvOnlyAppWrites([string]$TableName) {
    $state = if ($Verify) { 'FAIL' } else { 'INFO' }
    $notMet = if ($Verify) { '' } else { ' (not yet met: -Verify requires it)' }
    $question = "who can create, change or delete a row of $TableName"
    try {
        $privileges = @(Get-DvPrivilege $TableName 'Create', 'Write', 'Delete')
        $names = @($privileges | ForEach-Object { "$($_.Name)" })
        $people = @(Get-DvEnabledUser)
    } catch { Report $state "the enabled users, or the privileges of $TableName, could not be read, so it is not proved $question$notMet"; return }
    $unreadRoles = "the roles that give Create, Write or Delete on $TableName, or who holds them, could not be read, so it is not proved $question$notMet"
    # Without this answer no role is told from a System Administrator, so nobody is asked.
    try {
        $source = Get-DvGivingRole $privileges
        $controlled = Test-DvGivingRoleControl $source.Giving $names
    } catch { Report $state $unreadRoles; return }
    if (-not $controlled) { Report $state "the roles are judged only when the platform names the System Administrator role for Create, Write and Delete on $TableName and the account that runs this holds that role, own or through a team, so it is not proved $question$notMet"; return }
    $byRole = $null
    try { $byRole = Get-DvRoleHolder $source } catch { Report $state $unreadRoles }
    $named = @(@($bffUsers) + @($ontologyWriterUser) | Where-Object { $_ } | ForEach-Object { "$($_.systemuserid)" })
    $admins = 0; $others = 0; $applications = 0; $unknown = 0; $unread = 0; $untold = 0; $byPlatform = 0; $answered = 0; $listed = 0; $differ = 0
    $platformCount = [ordered]@{ 'Service Writer' = 0; 'Service Deleter' = 0; 'System Customizer' = 0 }
    foreach ($person in $people) {
        $id = "$($person.systemuserid)"
        if ($id -in $named) { continue }
        try { $held = @(Get-DvHeldPrivilege $id $names) } catch { $unread++; continue }
        $inRoles = $null -ne $byRole -and $byRole.ContainsKey($id)
        if ($held.Count -eq 0 -and -not $inRoles) { continue }
        $kind = Get-DvAccountKind $person
        $grants = @(); $told = $true
        try { $grants = @(Get-DvRoleGrant $id $source.Giving) } catch { $told = $false }
        if (@($grants | Where-Object { $_.Administrator }).Count -gt 0) { if ($held.Count -gt 0) { $admins++ }; continue }
        # A person whose roles cannot be read is not told apart from a System Administrator.
        if (-not $told -and $kind -ne 'Application') { $unread++; continue }
        if ($null -ne $byRole) {
            if ($held.Count -gt 0) { $answered++ }
            if ($inRoles) { $listed++ }
            if (($held.Count -gt 0) -ne $inRoles) { $differ++ }
        }
        if ($held.Count -eq 0) { continue }
        if ($kind -ne 'Application') { $others++; if ($kind -eq 'Unknown') { $unknown++ }; continue }
        if (-not $told) { $untold++; continue }
        $giving = @($grants | Where-Object { $_.Gives.Count -gt 0 })
        if (@($giving | Where-Object { -not $_.Platform }).Count -gt 0) { $others++; $applications++; continue }
        # A right that none of the roles gives has an origin that was not read.
        if (@($held | Where-Object { $_ -notin $giving.Gives }).Count -gt 0) { $untold++; continue }
        $byPlatform++
        foreach ($role in @($giving.Platform | Select-Object -Unique)) { $platformCount[$role]++ }
    }
    if ($differ) { Report $state "the platform's answer and the roles differ for $differ enabled user(s): of those that are neither System Administrators nor named by this run, $answered hold Create, Write or Delete on $TableName by the platform's answer and $listed by the roles and their holders, so it is not proved $question$notMet" }
    $noGroupTeam = $false
    try {
        $teams = @(Get-DvGroupTeamGrant $source.Giving)
        $groups = [pscustomobject]@{ Giving = @($teams | Where-Object { $_.GivesByOther }).Count; Untold = @($teams | Where-Object { -not $_.Told }).Count }
        if ($groups.Untold) { Report $state "$($groups.Untold) Entra group team(s) have roles that could not be read or told, so it is not proved $question$notMet" }
        if ($groups.Giving) { Report $state "$($groups.Giving) Entra group team(s) hold a role other than System Administrator that gives Create, Write or Delete on $TableName; none may$notMet" }
        $noGroupTeam = -not $groups.Untold -and -not $groups.Giving
    } catch { Report $state "the Entra group teams could not be read, so it is not proved $question$notMet" }
    if ($noGroupTeam) { Report 'OK' "0 Entra group teams hold a role other than System Administrator that gives Create, Write or Delete on $TableName" }
    if ($byPlatform) { Report 'INFO' "$byPlatform application user(s) hold Create, Write or Delete on $TableName by the platform's own roles only: $(@($platformCount.Keys | ForEach-Object { "$_ $($platformCount[$_])" }) -join ', '). One that has two of them counts under both" }
    if ($unread) { Report $state "$unread of $($people.Count) enabled user(s) gave no answer that could be read, so it is not proved $question$notMet" }
    if ($untold) { Report $state "$untold application user(s) hold Create, Write or Delete on $TableName by roles that could not be read or told, so it is not proved $question$notMet" }
    # Every System Administrator holds them, so "nobody" is a wrong answer, not a good one.
    if (-not $unread -and -not $untold -and -not $others -and -not $admins) { Report $state "not even a System Administrator was answered to hold Create, Write or Delete on $TableName, so it is not proved $question$notMet" }
    elseif ($others) { Report $state "$others enabled user(s), $applications of them application user(s)$(if ($unknown) { " and $unknown not known to be a person or an application user" }), hold Create, Write or Delete on $TableName; only System Administrators, the application users that this run names, and an application user by Service Writer, Service Deleter or System Customizer alone may$notMet" }
    elseif (-not $unread -and -not $untold -and $noGroupTeam -and $null -ne $byRole -and -not $differ) { Report 'OK' "0 enabled users hold Create, Write or Delete on $TableName, except System Administrators, the application users that this run names$(if ($byPlatform) { ', and those that hold them by the platform''s own roles only' })" }
}

# Rights whose filing date is not the one of the parent that it comes from, as the administrators' list compares them (IpUnfinishedList.OtherDatesAsync):
# a right on one of these routes against its parent of one of these filing types, when that one has a date. Enforced by: IpOtherFilingDateCountGuardTests.
$FilingDateFrom = @{
    '659490002' = @('WO-PAT-PCT'); '659490004' = @('WO-PAT-PCT')
    '659490005' = @('EP-PAT-APP', 'EP-PAT-DIV', 'EP-PAT-EPCT'); '659490006' = @('EP-PAT-APP', 'EP-PAT-DIV', 'EP-PAT-EPCT')
}
function Get-OtherFilingDateCount {
    $types = @{}; foreach ($t in @(Get-DvAll 'sprk_ipfilingtype_refs?$select=sprk_ipfilingtype_refid,sprk_code,sprk_route' 5000 -ListRequired)) { $types["$($t.sprk_ipfilingtype_refid)"] = $t }
    $rights = @{}; foreach ($r in @(Get-DvAll 'sprk_iprights?$select=sprk_iprightid,sprk_filingdate,_sprk_filingtypeid_value,_sprk_parentrightid_value' 5000 -ListRequired)) { $rights["$($r.sprk_iprightid)"] = $r }
    $count = 0
    foreach ($r in $rights.Values) {
        if (-not $r._sprk_filingtypeid_value -or -not $r._sprk_parentrightid_value) { continue }
        $type = $types["$($r._sprk_filingtypeid_value)"]; $parent = $rights["$($r._sprk_parentrightid_value)"]
        if (-not $type -or -not $parent) { throw 'a right names a filing type or a parent that was not read' }
        $from = $FilingDateFrom["$($type.sprk_route)"]
        if (-not $from -or -not $parent._sprk_filingtypeid_value -or -not $parent.sprk_filingdate) { continue }
        $above = $types["$($parent._sprk_filingtypeid_value)"]
        if (-not $above) { throw 'a right names a filing type that was not read' }
        if ($above.sprk_code -cin $from -and "$($r.sprk_filingdate)" -ne "$($parent.sprk_filingdate)") { $count++ }
    }
    $count
}
if ($Verify -or $IsDryRun) {
    if ($TargetSpec.OnlyAppWrites) { Write-Host "`nEvery enabled user and $($TargetSpec.OnlyAppWrites)"; Test-DvOnlyAppWrites $TargetSpec.OnlyAppWrites }
    if ($TargetSpec.CountOtherDates) {
        Write-Host "`nFiling dates (read only)"
        try { Report 'INFO' "$(Get-OtherFilingDateCount) right(s) hold another filing date than the PCT application or European patent above them, or none while that one has a date; the administrators' list has them" }
        catch { Report $(if ($Verify) { 'FAIL' } else { 'INFO' }) 'NOT COUNTED: the rights that hold another filing date than the PCT application or European patent above them could not be read. That is not 0' }
    }
}

Write-Host "`nInformational: System Administrator role holders (full field access by platform rule)"
$Step = 'reading the System Administrator role holders'
# #2799 review 2 (R2-3): counts by default — a run's output is pasted into notes and tickets, and names would put people
# there. -ListSystemAdministrators prints the names for an operator who needs them. The role is known as Get-DvAdministratorRole knows it.
$sysAdminUsers = [System.Collections.Generic.List[object]]::new()
$sysAdminTeams = [System.Collections.Generic.List[object]]::new()
foreach ($role in @(Get-DvAdministratorRole)) {
    foreach ($u in @(Get-DvRow "roles($($role.roleid))/systemuserroles_association?`$select=fullname,applicationid,isdisabled" | Where-Object { -not $_.isdisabled })) { $sysAdminUsers.Add($u) }
    foreach ($tm in @(Get-DvRow "roles($($role.roleid))/teamroles_association?`$select=name")) { $sysAdminTeams.Add($tm) }
}
$sysAdminApps = @($sysAdminUsers | Where-Object { $_.applicationid }).Count
Report 'INFO' ("{0} enabled user(s) ({1} application user(s)) and {2} team(s) hold System Administrator{3}" -f `
        $sysAdminUsers.Count, $sysAdminApps, $sysAdminTeams.Count, $(if ($ListSystemAdministrators) { '' } else { $(if ($IsIpTarget) { '; names are never printed' } else { ' — names not printed; pass -ListSystemAdministrators to list them' }) }))
if ($ListSystemAdministrators) {
    foreach ($u in $sysAdminUsers) { Report 'INFO' ("user '{0}'{1}" -f $u.fullname, $(if ($u.applicationid) { ' (application user)' } else { '' })) }
    foreach ($tm in $sysAdminTeams) { Report 'INFO' "TEAM '$($tm.name)' — every member" }
}

# ── (d) PUBLISH ─────────────────────────────────────────────────────────────────────────────────────────────
if ($Apply) {
    $entities = ($TargetTables | ForEach-Object { "<entity>$_</entity>" }) -join ''
    try { Invoke-DvWrite POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities>$entities</entities></importexportxml>" } | Out-Null }
    catch {
        if ($IsIpTarget) { Write-Host "`nNOT PUBLISHED: the steps above are written, but the publish of $($TargetTables -join ', ') failed. Fix the cause and re-run -Apply: it does only what is left, and publishes; then -Verify." -ForegroundColor Red }
        throw (Get-DvFailure $_ "the publish of $($TargetTables -join ', ')")
    }
    Write-Host "`nPublished $($TargetTables -join ', ')." -ForegroundColor Green
}

if ($Verify -or $Apply) {
    $who = if ($IsMarkerTarget) { "only the internal business units' default teams and the BFF (and System Administrator) can write them; the '$ExternalBusinessUnitName' unit's default team holds neither profile (OQ-1 (a))" } elseif ($ontologyWriterUser -and $TargetSpec.NeedsOntologyWriter) { 'only the BFF and the Ontology writer (and System Administrator) can write them' } else { 'only the BFF (and System Administrator) can write them' }
    if ($gaps.Count -eq 0 -and ($unheldRoles.Count -gt 0 -or $groupTeamRoles.Count -gt 0)) {
        # IP targets, -Verify: no gap, and at least one IP role had nobody to ask, or is held by an Entra group team.
        if ($unheldRoles.Count -gt 0) {
            Write-Host "`nNOT COMPLETE (exit code 3): part 1 passed. Not checked, because the role has no holder to ask: $($unheldRoles -join ', ')." -ForegroundColor Yellow
            if ($unheldTeamRoles.Count -gt 0) { Write-Host "  Given to a team: $($unheldTeamRoles -join ', '). After an IP role has been given, a release run does not accept this result." -ForegroundColor Yellow }
            Write-Host '  Part 1 is everything but the look as a holder of the two IP roles. Required next, for this target:' -ForegroundColor Yellow
            Write-Host '    1. -Verify again, with no FAIL, before the first IP role is given in this environment;' -ForegroundColor Yellow
            Write-Host '    2. assign the first holders of both IP roles together, then the full -Verify with exit code 0, before either of them works with the role. If it fails, both roles are taken back.' -ForegroundColor Yellow
        }
        else { Write-Host "`nNOT COMPLETE (exit code 3): no FAIL, and both IP roles have a holder who was asked." -ForegroundColor Yellow }
        if ($groupTeamRoles.Count -gt 0) { Write-Host "  Not fully checked, because an Entra group team has the role: $($groupTeamRoles -join ', '). Members of a group team who never signed in to this environment were not asked. Exit code 0 needs each IP role held directly or through an owner team only." -ForegroundColor Yellow }
        exit 3
    }
    if ($gaps.Count -eq 0) { Write-Host "`nPASS: $($Targets[$Target].What) are locked, every business unit's default team but the reserved units' reads them, and $who." -ForegroundColor Green; exit 0 }
    Write-Host "`nFAIL ($($gaps.Count)):" -ForegroundColor Red
    $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    if ($Verify -and ($unsecuredColumns.Count -gt 0 -or $rowlessColumns.Count -gt 0)) {
        # DEF-51. Placeholders, never the ids: this output is pasted into notes.
        if ($unsecuredColumns.Count -gt 0) {
            Write-Host "`nNOT SECURED: $($unsecuredColumns -join ', ')." -ForegroundColor Red
            Write-Host "  A person with Write on the record can change these columns. If this target was applied here before, a SpaarkeMaster import can have removed the security." -ForegroundColor Red
        }
        if ($rowlessColumns.Count -gt 0) {
            Write-Host "`nSECURED WITHOUT PERMISSIONS: $($rowlessColumns -join ', ')." -ForegroundColor Red
            Write-Host "  These columns are still field-secured, but a profile has no row on them: without the reader's, users read them EMPTY; without a writer's, the application's writes can fail. A managed SpaarkeMaster import removes the rows that a script added. Repair it now." -ForegroundColor Red
        }
        $command = ".\scripts\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target $Target -BffApplicationIds <ids>$(if ($TargetSpec.NeedsOntologyWriter -or $TargetSpec.ReadersOf) { ' -OntologyWriterApplicationId <id>' })"
        Write-Host "`n  An import is finished only when -Verify passes. To repair either case, on the owner's go, run:" -ForegroundColor Red
        Write-Host "    $command -$($TargetSpec.Confirm.Switch) -Apply" -ForegroundColor Red
        Write-Host "    $command -Verify" -ForegroundColor Red
        Write-Host "  An environment that gets SpaarkeMaster by managed import receives the security and its rows from the package (DEF-51); the next import removes the rows of this repair unless the package holds them." -ForegroundColor Red
    }
    exit 1
}
Write-Host "`nDRY RUN complete — nothing was written." -ForegroundColor Cyan
