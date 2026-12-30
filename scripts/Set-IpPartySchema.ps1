<#
.SYNOPSIS
    Creates sprk_ipinventor, sprk_ipinventorlink and sprk_ipownership (spaarke-ip-module-r1 task 014: FR-13, FR-27, NFR-04), the
    field security profile that secures inventor personal data, and (separately, -ApplyRoles) the IP User and IP Administrator
    security roles. DRY RUN by default; -Apply writes the tables and the profile; -ApplyRoles writes the roles; -Verify checks
    (read-only, exit 0 / 1); -Probe writes and then deletes a few test rows.

.DESCRIPTION
    Design: projects/spaarke-ip-module-r1/design.md 5.2 (columns), 5.6 (parties: an inventor is NOT a contact), 10.2 (family stamp).
    Data-model docs: docs/data-model/sprk_ipinventor.md and docs/data-model/sprk_ipownership.md. Additive and idempotent: every item
    is check-then-create, a second run reports everything as skipped and writes nothing. A conflicting existing item stops the run
    with exit 2.

    Tables (all UserOwned, audited):
      sprk_ipinventor      inventor or designer as a person: name, name in original script, nationality, residence, mailing address,
                           employer (organisation), employee or HR id, status, legal representative, OPTIONAL contact, privacy flags.
      sprk_ipinventorlink  one inventor on one right or family: inventor (required), family OR right (the BFF enforces exactly one),
                           family stamp, order, as-filed name / address / nationality, share, remuneration facts, inherited-from-family flag.
      sprk_ipownership     one applicant or owner of one right or family for a period: organisation OR contact (the BFF enforces
                           exactly one), role, share, from and to dates, recorded-at-office date, family or right, family stamp,
                           inherited-from-family flag.
      All three also carry the onboarding landing columns (source system / id / etag / as-of) and the alternate key on source
      system + source id, created while the table is empty. The sprk_importbatch lookup is added only when onboarding's table exists.
      Its relationship is Delete = Restrict (a batch with rows cannot be deleted): -Apply also corrects an existing one and
      publishes; -Verify fails on any other value.

    Column security (NFR-04, ADR-015). Secured columns: inventor nationality, residence, mailing address, employee or HR id; the
    as-filed address and as-filed nationality on the inventor link. They are secured to ONE new profile, "Spaarke IP Inventor
    Personal Data" (read, create and update on exactly those six columns). A field security profile is held by USERS or TEAMS, not
    by security roles. Owner decision 2026-12-08 (notes/decisions.md, DEF-3): the profile's members are (a) the owner team
    "Spaarke IP Users" (in the customer business unit, never a default team; IP owner team business-unit placement), which also holds the IP User role, so people get both by joining
    it; and (b) the BFF's two application users, added DIRECTLY (never through the team, never with the role). -ApplyRoles does
    both; -AddSignedInUserToTeam (dev only) adds the operator to the team. -Verify checks the team, its role, the profile members
    and that the profile is on no default team. Task 038 (notes/task-038-design.md §3, §5): -Verify also checks that the IP owner team
    "Spaarke IP Record Owners" is in the unit holding the team above and in no other, that the team's members are homed in that unit's
    subtree (below it: a warning), that every direct IP Administrator holder is a team member and nobody holds IP User directly (across
    every business unit's copy of each role), that IP User's isinherited is 1 on the root role and every copy, and that no IP row
    is owned by anything other than an IP owner team or Secure Record Owners (a non-zero count is an escalation). -MaskCheck reads a test inventor as a member and as a non-member.

    Roles (-ApplyRoles; names default to the owner's choice "Spaarke IP User" / "Spaarke IP Administrator"). Fixed role ids,
    root business unit, SpaarkeMaster:
      IP User            Create, Read, Write, Append, AppendTo at Deep on the IP record tables (the depth Spaarke Core User holds on
                         sprk_matter); Read at Global on the IP reference tables and on sprk_countryregion_ref (self-contained: no dependence on Core User); AppendTo at Global on sprk_countryregion_ref,
                         sprk_ipfilingtype_ref and sprk_ipstage_ref (the Create IP Right wizard binds them; task 046) and on
                         sprk_ipclosedreason_ref (closing a right names one; DEF-42). Never Delete, Assign or Share.
                         sprk_iprenewal is the exception to Create: Read, Write, Append, AppendTo at Deep and NO Create, NO Delete (task 063; the BFF's
                         app-only writers create the rows; see $EngineCreatedTables). -Verify and -ApplyRoles FAIL on a held Create; apply never removes it.
      IP Administrator   exactly the privileges IP User holds. The role itself opens the IP administration routes, and the BFF enforces what an
                         administrator may change (task 027). Neither role holds Create, Write or Delete on sprk_ipfilingtype_ref: the BFF writes
                         the filing type names as the application. -Verify and -ApplyRoles FAIL on a held one; apply never removes it.
      Tables not created yet (013, 050, 060) are reported as NOT YET and picked up by the next -ApplyRoles / -Verify run.
      IP Administrator goes to USERS DIRECTLY (uac-r2 K-1); IP User goes to the owner team above only. Neither goes to a default
      team, and -Verify fails if one does. This script assigns IP Administrator to nobody.

    What it never creates: a plugin or a plugin-backed Custom API (ADR-002), a required contact lookup on the inventor, a solution ZIP.
    Solution (ADR-027): everything is created under -SolutionUniqueName (default SpaarkeMaster). The unpacked source sync and the
    solution version bump are task 046, not this script.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create the tables, columns, keys, column security and the profile; publish; run the checks. Does not touch roles.

.PARAMETER ApplyRoles
    Create the two roles and their privileges (needs -IpUserRoleName and -IpAdministratorRoleName). Does not touch tables.

.PARAMETER IpUserRoleName
    Name of the IP User role (owner naming decision). Without it, -Verify reports the roles as PENDING instead of checking them.

.PARAMETER IpAdministratorRoleName
    Name of the IP Administrator role (owner naming decision).

.PARAMETER Verify
    Read-only check of every column, key, the secured columns, the profile and (when names are given) the roles.

.PARAMETER Probe
    Writes test rows (a family, two inventors, a link, an ownership), proves the source key refuses a duplicate on all three tables
    and that a secured column accepts a value for an administrator, then deletes every test row. Run after -Apply.

.EXAMPLE
    pwsh scripts/Set-IpPartySchema.ps1                 # dry run
    pwsh scripts/Set-IpPartySchema.ps1 -Apply
    pwsh scripts/Set-IpPartySchema.ps1 -Verify
    pwsh scripts/Set-IpPartySchema.ps1 -ApplyRoles -IpUserRoleName 'IP User' -IpAdministratorRoleName 'IP Administrator'

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Every list is read to its last page and must be returned: one that is not stops -Apply, -ApplyRoles and -MaskCheck (exit 1) and is
    a FAIL in the checks (-Verify, and the checks after -Apply).
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS / PROBE PASS; 1 = VERIFY FAIL, PROBE FAIL or an error;
    2 = escalation (a conflicting existing item; nothing further changed).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$ApplyRoles,
    # Owner decision 2026-12-08 (notes/decisions.md, DEF-3): the Spaarke naming.
    [string]$IpUserRoleName = 'Spaarke IP User',
    [string]$IpAdministratorRoleName = 'Spaarke IP Administrator',
    # The owner team that holds the IP User role and the inventor profile (people get both by joining it).
    [string]$IpTeamName = 'Spaarke IP Users',
    # IP owner team business-unit placement: the team lives in the environment's customer business unit (the users' unit, a direct
    # child of the root; the same lookup as Set-CustomerOwnerTeams.ps1). Name or id it when more than one exists; give at most one.
    [string]$CustomerBusinessUnitName,
    [string]$CustomerBusinessUnitId,
    [string]$SecureBusinessUnitName = 'Secure Record',
    # Task 038: the team that owns walled IP rows (the BFF's SecureRecordOwnerTeam default name); the IP row census accepts it as an owner.
    [string]$SecureOwnerTeamName = 'Secure Record Owners',
    # Application (client) ids of the BFF's Dataverse application users: direct members of the profile, never of the team.
    [string[]]$BffApplicationIds = @('5967251e-171c-46fe-a6c2-ef843c90309d', '1e40baad-e065-4aea-a8d4-4b7ab273458c'),
    # Dev only: adds the signed-in operator's user to the team so the read check can run.
    [switch]$AddSignedInUserToTeam,
    [switch]$Verify,
    [switch]$Probe,
    # Reads a test inventor row as the signed-in user (a team member) and as -NonMemberUserEmail, then deletes it.
    [switch]$MaskCheck,
    [string]$NonMemberUserEmail = 'testuser1@spaarke.com'
)

$ErrorActionPreference = 'Stop'
if (@($Apply, $ApplyRoles, $Verify, $Probe, $MaskCheck | Where-Object { $_ }).Count -gt 1) { throw '-Apply, -ApplyRoles, -Verify, -Probe and -MaskCheck are separate modes; pass at most one.' }
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'
if ($AddSignedInUserToTeam -and -not $ApplyRoles) { throw '-AddSignedInUserToTeam is part of -ApplyRoles.' }
if ($AddSignedInUserToTeam -and $EnvironmentUrl.TrimEnd('/') -ne $DevUrl) { throw '-AddSignedInUserToTeam is for the dev environment only.' }
if ($CustomerBusinessUnitName -and $CustomerBusinessUnitId) { throw 'Give -CustomerBusinessUnitName or -CustomerBusinessUnitId, not both.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not ($Apply -or $ApplyRoles)
. (Join-Path $PSScriptRoot 'common/OntologyWriterUnit.ps1')
. (Join-Path $PSScriptRoot 'common/IpOwnerTeamPlacement.ps1')
. (Join-Path $PSScriptRoot 'common/IpSchemaChecks.ps1')
$RequestedUnitGiven = [bool]($CustomerBusinessUnitName -or $CustomerBusinessUnitId)
$Inventor = 'sprk_ipinventor'
$Link = 'sprk_ipinventorlink'
$Ownership = 'sprk_ipownership'
$Family = 'sprk_ipfamily'
$Right = 'sprk_ipright'
# Task 038: the IP owner team and the IP table set come from the declared role file (the one list; RecordOwnershipResolver.IpOwnerTableSet).
$IpOwnerConfig = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..' 'config' 'ip-owner-role.json') -Raw | ConvertFrom-Json
$IpOwnerTeamName = [string]$IpOwnerConfig.teamName
$IpOwnerTables = @($IpOwnerConfig.tables | ForEach-Object { [string]$_.logicalName })

# ── Fixed ids (the ids the SpaarkeMaster source will carry, task 046) ────────────────────────────────────────────
$ProfileName = 'Spaarke IP Inventor Personal Data'
$ProfileId = 'ab28458b-2b8d-4662-bc08-81ba96f62389'
$ProfileDescription = 'Read, create and update on the inventor personal-data columns of sprk_ipinventor and sprk_ipinventorlink (nationality, residence, mailing address, employee or HR id, as-filed address and nationality). Members: IP role holders and the BFF application users that write these columns (the owner decides who). spaarke-ip-module-r1 task 014, NFR-04, ADR-015.'
$IpUserRoleId = 'a1d8bbef-8a68-4347-818d-8862cf87c755'
$IpAdminRoleId = '9a226331-2a32-4523-9250-6ca94ae02d35'
# The six secured columns (the whole list: NFR-04).
$SecuredColumns = @(
    @{ Table = $Inventor; Column = 'sprk_nationality' }, @{ Table = $Inventor; Column = 'sprk_residence' },
    @{ Table = $Inventor; Column = 'sprk_mailingaddress' }, @{ Table = $Inventor; Column = 'sprk_employeeid' },
    @{ Table = $Link; Column = 'sprk_asfiledaddress' }, @{ Table = $Link; Column = 'sprk_asfilednationality' }
)
$SystemAdminProfileId = '572329c1-a042-4e22-be47-367c6374ea45'

# Role privileges. Core record tables: user-owned. Reference tables: organisation-owned (Read only, Global).
$CoreTables = @($Family, $Right, 'sprk_iprightlink', $Inventor, $Link, $Ownership, 'sprk_iptrademarkclass', 'sprk_ipdesignitem')
# Task 063 (uac-r2 condition 2; owner's OK 2026-12-17): tables whose rows only the BFF's app-only writers create (the rules engine's renewal writer, W3, and
# onboarding's import writer), so a person never creates one. The IP roles hold Read, Write, Append and AppendTo on them at Deep (people still edit the
# payer and money fields, record a decision and attach the row to a right) and NO Create and NO Delete (Delete is in no verb set; Create is not in
# $EngineCreatedVerbs): each is asserted absent, in -Verify and -ApplyRoles, as for $ServerWrittenTables. Guarded in source by
# tests/Spaarke.ArchTests/IpRoleSecureRecordDepthGuardTests.cs.
# Apply only ADDS privileges; it never removes one. A role that still holds Create on one of these (every environment where -ApplyRoles ran before task 063
# did) therefore FAILs here until the operator removes it: RemovePrivilegeRole on each IP role (a1d8bbef-8a68-4347-818d-8862cf87c755 IP User,
# 9a226331-2a32-4523-9250-6ca94ae02d35 IP Administrator) and on each business-unit copy of it, for prvCreatesprk_iprenewal (read the privilege id from the
# role's privilege map, never from a name), then re-run -Verify. Owner's go first; see projects/spaarke-ip-module-r1/notes/task-063-notes.md.
$EngineCreatedTables = @('sprk_iprenewal')
# Task 037b (b1; uac-r2 pass 2 K7): tables the BFF alone writes AND reads, as the application (IpWizardRunWriter). The IP roles hold NO privilege
# on them (each is asserted absent), so the stored inputs and member lists are never readable in Dataverse outside the BFF; family readers get a
# run's status from a BFF read that rebuilds it from rows they can read (tracked on #4128).
$ServerWrittenTables = @('sprk_ipwizardrun')
# No IP role holds Create, Write or Delete on a reference table; each is asserted absent. A role that holds Write on sprk_ipfilingtype_ref from before
# FAILs here until the operator removes prvWritesprk_ipfilingtype_ref from IP Administrator and from each business-unit copy, in the way described above
# for prvCreatesprk_iprenewal. Order: projects/spaarke-ip-module-r1/notes/release-order.md.
$RefTables = @('sprk_countryregion_ref', 'sprk_ipfilingtype_ref', 'sprk_iplinktype_ref', 'sprk_ipstage_ref', 'sprk_ipclosedreason_ref')
# The Create IP Right wizard binds the office, filing type and stage lookups, and Dataverse needs AppendTo on each bound target (0x80040220 without it).
# Both IP roles hold Read (Global) and AppendTo (Global) on these themselves, so they do not depend on Spaarke Core User being assigned.
# The closed reason is the fourth: both roles may close a right (owner, 2026-12-23; DEF-42). It is granted only where the columns of
# $CloseColumns are column-secured on the right: Sync-Role refuses it otherwise, and -Verify fails where a role holds it without them.
$BindAppendToTables = @('sprk_countryregion_ref', 'sprk_ipfilingtype_ref', 'sprk_ipstage_ref', 'sprk_ipclosedreason_ref')
$CloseReasonTable = 'sprk_ipclosedreason_ref'
$CloseColumns = @('sprk_stageid', 'sprk_closedreasonid')
$CoreVerbs = @('Create', 'Read', 'Write', 'Append', 'AppendTo')
$EngineCreatedVerbs = @('Read', 'Write', 'Append', 'AppendTo')
$AllVerbs = @('Create', 'Read', 'Write', 'Delete', 'Append', 'AppendTo', 'Assign', 'Share')
$PlatformDefaults = @('prvReadPluginAssembly', 'prvReadPluginType', 'prvReadSdkMessage', 'prvReadSdkMessageProcessingStep', 'prvReadSdkMessageProcessingStepImage',
    'prvCreateSharePointData', 'prvReadSharePointData', 'prvWriteSharePointData', 'prvReadSharePointDocument')
$Rank = @{ Basic = 0; Local = 1; Deep = 2; Global = 3 }

# ── Column specification (the one list apply, verify and docs read) ──────────────────────────────────────────────
function S([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc, [switch]$Secured) { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc; Sec = [bool]$Secured } }
function M([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc, [switch]$Secured) { @{ K = 'Memo'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc; Sec = [bool]$Secured } }
function Dt([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Date'; N = $N; S = $S; D = $D; Desc = $Desc } }
function B([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Bool'; N = $N; S = $S; D = $D; Desc = $Desc } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Desc, [string]$Delete = 'RemoveLink', [string]$Menu = 'DoNotDisplay', [string]$Rel = '', [string]$Req = 'None') { @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Desc = $Desc; Delete = $Delete; Menu = $Menu; Rel = $Rel; Req = $Req } }

function Get-LandingColumns {
    @(
        S 'sprk_sourcesystem' 'sprk_SourceSystem' 'Source System' 50 'Landing contract: the system the record was imported from. Null for records created in Spaarke.'
        S 'sprk_sourceid' 'sprk_SourceId' 'Source Id' 100 'Landing contract: the record id in the source system (URL-safe). Alternate key with Source System.'
        S 'sprk_sourceetag' 'sprk_SourceEtag' 'Source ETag' 100 'Landing contract: the source record version used to skip unchanged rows on re-import.'
        @{ K = 'DateTime'; N = 'sprk_sourceasof'; S = 'sprk_SourceAsOf'; D = 'Source As Of'; Desc = 'Landing contract: the date and time the source data was current.' }
    )
}

function Get-InventorColumns {
    @(
        S 'sprk_nameinoriginalscript' 'sprk_NameInOriginalScript' 'Name in Original Script' 400 'The inventor''s name in the original script (for example Japanese or Chinese characters), where the filing needs it.'
        S 'sprk_nationality' 'sprk_Nationality' 'Nationality' 100 'Nationality. Column-secured (NFR-04): read and written only through the profile Spaarke IP Inventor Personal Data.' -Secured
        S 'sprk_residence' 'sprk_Residence' 'Residence' 100 'Country of residence. Column-secured (NFR-04).' -Secured
        M 'sprk_mailingaddress' 'sprk_MailingAddress' 'Mailing Address' 2000 'Mailing address. Column-secured (NFR-04).' -Secured
        S 'sprk_employeeid' 'sprk_EmployeeId' 'Employee or HR Id' 100 'The inventor''s employee or HR system id at the employer. Column-secured (NFR-04).' -Secured
        L 'sprk_employerid' 'sprk_EmployerId' 'Employer' 'sprk_organization' 'The employer organisation. Inventors are found again across families by employer and name (design 5.6).'
        @{ K = 'Local'; N = 'sprk_inventorstatus'; S = 'sprk_InventorStatus'; D = 'Inventor Status'; Labels = @('Active', 'Left', 'Deceased'); Desc = 'Active, left the employer, or deceased (a legal representative is then named).' }
        S 'sprk_legalrepresentative' 'sprk_LegalRepresentative' 'Legal Representative' 400 'Name of the legal representative of a deceased inventor (design 5.6).'
        L 'sprk_contactid' 'sprk_ContactId' 'Contact' 'contact' 'Optional: the contact, when the firm also corresponds with this person. An inventor is not a contact (design 5.6); never required.'
        B 'sprk_namewithheld' 'sprk_NameWithheld' 'Name Withheld From Publication' 'The inventor has asked not to be named in the published application (privacy flag).'
        B 'sprk_privacyrestricted' 'sprk_PrivacyRestricted' 'Privacy Restricted' 'Personal data of this inventor must not be shown outside the IP team (privacy flag).'
    ) + (Get-LandingColumns)
}

function Get-LinkColumns {
    @(
        L 'sprk_inventorid' 'sprk_InventorId' 'Inventor' $Inventor 'The inventor or designer. Required.' -Delete 'Restrict' -Menu 'UseCollectionName' -Rel 'sprk_ipinventor_ipinventorlink_inventor' -Req 'SystemRequired'
        L 'sprk_familyid' 'sprk_FamilyId' 'Family' $Family 'The family the link sits on (inherited by its rights). Exactly one of family and right is set; the BFF enforces it (FR-13).' -Delete 'Restrict' -Menu 'UseCollectionName' -Rel 'sprk_ipfamily_ipinventorlink_family'
        L 'sprk_rightid' 'sprk_RightId' 'Right' $Right 'The right the link sits on (a local list that differs from the family: a divisional, a country). Exactly one of family and right is set.' -Delete 'Restrict' -Menu 'UseCollectionName' -Rel 'sprk_ipright_ipinventorlink_right'
        L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): equals the family, or the right''s family. Written by the BFF.' -Delete 'Restrict' -Rel 'sprk_ipfamily_ipinventorlink_regardingipfamily'
        @{ K = 'Int'; N = 'sprk_sortorder'; S = 'sprk_SortOrder'; D = 'Order'; Min = 1; Max = 1000; Desc = 'Position of the inventor in the list as filed (1 = first named).' }
        S 'sprk_asfiledname' 'sprk_AsFiledName' 'Name as Filed' 400 'The inventor''s name exactly as filed on this right or family.'
        M 'sprk_asfiledaddress' 'sprk_AsFiledAddress' 'Address as Filed' 2000 'The inventor''s address as filed. Column-secured (NFR-04).' -Secured
        S 'sprk_asfilednationality' 'sprk_AsFiledNationality' 'Nationality as Filed' 100 'The inventor''s nationality as filed. Column-secured (NFR-04).' -Secured
        @{ K = 'Decimal'; N = 'sprk_sharepercent'; S = 'sprk_SharePercent'; D = 'Share of Contribution (%)'; Min = 0; Max = 100; Desc = 'Share of the inventor''s contribution, in percent, where it is recorded.' }
        B 'sprk_employeeinvention' 'sprk_EmployeeInvention' 'Employee Invention' 'The invention was made under an employment relationship (national employee-invention law, for example DE).'
        Dt 'sprk_inventionreportedon' 'sprk_InventionReportedOn' 'Invention Reported On' 'Remuneration fact: date the employee reported the invention to the employer.'
        Dt 'sprk_inventionclaimedon' 'sprk_InventionClaimedOn' 'Invention Claimed On' 'Remuneration fact: date the employer claimed the invention.'
        Dt 'sprk_remunerationagreedon' 'sprk_RemunerationAgreedOn' 'Remuneration Agreed On' 'Remuneration fact: date the remuneration was agreed or fixed.'
        M 'sprk_remunerationnotes' 'sprk_RemunerationNotes' 'Remuneration Notes' 2000 'Remuneration facts where national law requires them. Facts only; no rule or computation lives here.'
        B 'sprk_inheritedfromfamily' 'sprk_InheritedFromFamily' 'Inherited From Family' 'The link was copied from the family and has not been changed locally. A local edit clears it; propagation never overwrites a local value silently (FR-13).'
    ) + (Get-LandingColumns)
}

function Get-OwnershipColumns {
    @(
        L 'sprk_organizationid' 'sprk_OrganizationId' 'Organisation' 'sprk_organization' 'The applicant or owner when it is an organisation. Exactly one of organisation and contact is set; the BFF enforces it.' -Rel 'sprk_organization_ipownership_organization'
        L 'sprk_contactid' 'sprk_ContactId' 'Contact' 'contact' 'The applicant or owner when it is a person who is a contact. Exactly one of organisation and contact is set.' -Rel 'contact_ipownership_contact'
        @{ K = 'Local'; N = 'sprk_ownershiprole'; S = 'sprk_OwnershipRole'; D = 'Role'; Labels = @('Applicant', 'Owner'); Desc = 'Applicant or owner.' }
        @{ K = 'Decimal'; N = 'sprk_sharepercent'; S = 'sprk_SharePercent'; D = 'Share (%)'; Min = 0; Max = 100; Desc = 'Share held, in percent.' }
        Dt 'sprk_fromdate' 'sprk_FromDate' 'From Date' 'First day of the period the row applies.'
        Dt 'sprk_todate' 'sprk_ToDate' 'To Date' 'Last day of the period the row applies. Empty while current. The dated rows are the ownership chain.'
        Dt 'sprk_recordedatofficedate' 'sprk_RecordedAtOfficeDate' 'Recorded at Office Date' 'Date the ownership was recorded at the office; recordal deadlines compare against it.'
        L 'sprk_familyid' 'sprk_FamilyId' 'Family' $Family 'The family the row sits on (inherited by its rights). Exactly one of family and right is set; the BFF enforces it.' -Delete 'Restrict' -Menu 'UseCollectionName' -Rel 'sprk_ipfamily_ipownership_family'
        L 'sprk_rightid' 'sprk_RightId' 'Right' $Right 'The right the row sits on. Exactly one of family and right is set.' -Delete 'Restrict' -Menu 'UseCollectionName' -Rel 'sprk_ipright_ipownership_right'
        L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): equals the family, or the right''s family. Written by the BFF.' -Delete 'Restrict' -Rel 'sprk_ipfamily_ipownership_regardingipfamily'
        B 'sprk_inheritedfromfamily' 'sprk_InheritedFromFamily' 'Inherited From Family' 'The row was copied from the family and has not been changed locally. A local edit clears it (FR-13).'
    ) + (Get-LandingColumns)
}

$Tables = @(
    @{ Name = $Inventor; Display = 'IP Inventor'; Plural = 'IP Inventors'; Desc = 'An inventor or designer as a person (not a contact): name, employer, status, privacy flags and column-secured personal data (design 5.2, 5.6).'
       Primary = 'Inventor name'; PrimaryDisplay = 'Name'; Columns = (Get-InventorColumns)
       Keys = @(@{ Schema = 'sprk_ipinventor_source'; Display = 'Inventor source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }) }
    @{ Name = $Link; Display = 'IP Inventor Link'; Plural = 'IP Inventor Links'; Desc = 'One inventor on one right or family, with order, as-filed details, share, remuneration facts and the inherited-from-family flag (design 5.2, 5.6).'
       Primary = 'Inventor link name'; PrimaryDisplay = 'Name'; Columns = (Get-LinkColumns)
       Keys = @(@{ Schema = 'sprk_ipinventorlink_source'; Display = 'Inventor link source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }) }
    @{ Name = $Ownership; Display = 'IP Ownership'; Plural = 'IP Ownerships'; Desc = 'One applicant or owner of one right or family for a period: the ownership chain (design 5.2, 5.6).'
       Primary = 'Ownership name'; PrimaryDisplay = 'Name'; Columns = (Get-OwnershipColumns)
       Keys = @(@{ Schema = 'sprk_ipownership_source'; Display = 'Ownership source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }) }
)
$ImportBatchTable = 'sprk_importbatch'

# ── Local definition builders (the shared module has no Boolean, Integer or Decimal builder; same shapes as Set-IpRecordSchema.ps1) ──
function New-BoolDef([string]$Schema, [string]$Display, [string]$Description) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; DefaultValue = $false
       OptionSet = @{ TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') } } }
}
function New-IntDef([string]$Schema, [string]$Display, [string]$Description, [int]$Min, [int]$Max) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = $Min; MaxValue = $Max }
}
function New-DecimalDef([string]$Schema, [string]$Display, [string]$Description, [double]$Min, [double]$Max) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.DecimalAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Precision = 2; MinValue = $Min; MaxValue = $Max }
}

$ModeText = if ($Apply) { 'APPLY' } elseif ($ApplyRoles) { 'APPLY ROLES' } elseif ($Verify) { 'VERIFY (read-only)' } elseif ($Probe) { 'PROBE (writes and deletes test rows)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpPartySchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Tables: $Inventor, $Link, $Ownership   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -UnqualifiedTallies
$script:Gaps = [System.Collections.Generic.List[string]]::new()
$script:Pending = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } 'INFO' { 'Gray' } 'DEFERRED' { 'DarkYellow' } 'PENDING' { 'DarkYellow' } 'NOT YET' { 'DarkYellow' } 'WARN' { 'DarkYellow' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $Kind, $What) -ForegroundColor $color
    if ($Kind -in 'FAIL', 'MISSING') { $script:Gaps.Add($What) }
    if ($Kind -eq 'PENDING') { $script:Pending.Add($What) }
}

# ── Apply helpers ────────────────────────────────────────────────────────────────────────────────────────────────
function Set-TableAudit([string]$Table) {
    $path = "EntityDefinitions(LogicalName='$Table')"
    $e = Get-DvOrNull $path -Retries 4
    if (-not $e) { return }
    if ($e.IsAuditEnabled.Value -eq $true) { $State.Skipped.Add("$Table audit"); Write-Host "  skipped  audit on $Table (already enabled)" -ForegroundColor Yellow; return }
    if ($DryRun) { $State.Changed.Add("$Table audit"); Write-Host "  WOULD ENABLE audit on $Table" -ForegroundColor Cyan; return }
    try {
        $e.IsAuditEnabled.Value = $true
        Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $e -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
        $State.Changed.Add("$Table audit"); Write-Host "  CHANGED  audit enabled on $Table" -ForegroundColor Green
    } catch {
        $State.Deferred.Add("$Table audit (could not enable: $(Get-DvFailure $_))")
        Write-Host "  WARNING: could not enable audit on $Table ($(Get-DvFailure $_)); reported as deferred" -ForegroundColor DarkYellow
    }
}

function Add-SpecColumn([string]$Table, $c) {
    switch ($c.K) {
        'Str' { Add-Column $c.N (New-StringDef $c.S $c.D $c.Desc $c.Max) 'String' }
        'Memo' { Add-Column $c.N (New-MemoDef $c.S $c.D $c.Desc $c.Max) 'Memo' }
        'Date' { Add-Column $c.N (New-DateOnlyDef $c.S $c.D $c.Desc) 'DateTime' }
        'DateTime' { Add-Column $c.N (New-DateTimeDef $c.S $c.D $c.Desc) 'DateTime' }
        'Int' { Add-Column $c.N (New-IntDef $c.S $c.D $c.Desc $c.Min $c.Max) 'Integer' }
        'Decimal' { Add-Column $c.N (New-DecimalDef $c.S $c.D $c.Desc $c.Min $c.Max) 'Decimal' }
        'Bool' { Add-Column $c.N (New-BoolDef $c.S $c.D $c.Desc) 'Boolean' }
        'Local' { Add-LocalChoice -Column $c.N -Schema $c.S -Display $c.D -Description $c.Desc -Labels $c.Labels }
        'Lookup' {
            $rel = if ($c.Rel) { $c.Rel } else { "sprk_$($c.Target)_$($Table)_$($c.N)" }
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior $c.Delete -MenuBehavior $c.Menu
            if ($c.Req -eq 'SystemRequired') { Set-LookupRequiredLevel -Table $Table -Column $c.N -Level 'SystemRequired' }
        }
    }
}

# ── Column security and the profile ──────────────────────────────────────────────────────────────────────────────
function Get-FieldPermission([string]$Profile, [string]$Table, [string]$Column) {
    @(Get-IpListOrStop "fieldpermissions?`$select=fieldpermissionid,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $Profile and entityname eq '$Table' and attributelogicalname eq '$Column'" "the permission of '$ProfileName' on $Table.$Column") | Select-Object -First 1
}

function Set-ColumnSecured([string]$Table, [string]$Column, [bool]$Value) {
    $attrPath = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')"
    $typed = Get-DvOrNull $attrPath -Retries 3
    if (-not $typed) { throw "$Table.$Column is not readable; cannot secure it." }
    $typed.IsSecured = $Value
    Invoke-WhilePropagating { Invoke-Dv -Path $attrPath -Method PUT -Body $typed -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
}

function Test-ColumnSecured([string]$Table, [string]$Column) {
    # Strongly consistent: IsSecured is cached per server and a plain read soon after a change can be stale.
    $a = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')?`$select=IsSecured,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate" -Retries 2
    return $a
}

function Add-FieldSecurity {
    Write-Host '  -- profile' -ForegroundColor White
    $script:Step = "the profile '$ProfileName'"
    $found = @(Get-IpListOrStop "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$ProfileName'" "the field security profiles named '$ProfileName'")
    if ($found.Count -gt 1) { throw [EscalationException]::new("$($found.Count) field security profiles are named '$ProfileName'; exactly one is allowed. Owner decision needed.") }
    if ($found.Count -eq 1 -and "$($found[0].fieldsecurityprofileid)".ToLower() -ne $ProfileId) { throw [EscalationException]::new("Profile '$ProfileName' exists with id $($found[0].fieldsecurityprofileid), not the fixed id $ProfileId. Owner decision needed.") }
    if ($found.Count -eq 1) { $State.Skipped.Add("profile $ProfileName"); Write-Host "  skipped  profile '$ProfileName' (exists)" -ForegroundColor Yellow }
    elseif ($DryRun) { $State.Created.Add("profile $ProfileName"); Write-Host "  WOULD CREATE profile '$ProfileName' ($ProfileId) in $SolutionUniqueName" -ForegroundColor Cyan }
    else {
        Invoke-Dv -Path 'fieldsecurityprofiles' -Method POST -ExtraHeaders $State.SolutionHeader -Body @{ fieldsecurityprofileid = $ProfileId; name = $ProfileName; description = $ProfileDescription } | Out-Null
        $State.Created.Add("profile $ProfileName"); Write-Host "  CREATED  profile '$ProfileName' ($ProfileId) in $SolutionUniqueName" -ForegroundColor Green
    }
    Write-Host '  -- secured columns' -ForegroundColor White
    foreach ($s in $SecuredColumns) {
        $script:Step = "column security of $($s.Table).$($s.Column)"
        $a = Test-ColumnSecured $s.Table $s.Column
        if (-not $a) { if ($DryRun) { Write-Host "  WOULD SECURE $($s.Table).$($s.Column) (column not created yet in this dry run)" -ForegroundColor Cyan; continue } else { throw "$($s.Table).$($s.Column) does not exist; run the column step first." } }
        if (-not ($a.CanBeSecuredForRead -and $a.CanBeSecuredForCreate -and $a.CanBeSecuredForUpdate)) { throw "$($s.Table).$($s.Column) cannot be secured for read, create and update." }
        if ($a.IsSecured -eq $true) { $State.Skipped.Add("secure $($s.Table).$($s.Column)"); Write-Host "  skipped  $($s.Table).$($s.Column) (already secured)" -ForegroundColor Yellow }
        elseif ($DryRun) { $State.Changed.Add("secure $($s.Table).$($s.Column)"); Write-Host "  WOULD SECURE $($s.Table).$($s.Column)" -ForegroundColor Cyan }
        else { Set-ColumnSecured $s.Table $s.Column $true; $State.Changed.Add("secure $($s.Table).$($s.Column)"); Write-Host "  CHANGED  secured $($s.Table).$($s.Column)" -ForegroundColor Green }
    }
    Write-Host '  -- field permissions' -ForegroundColor White
    foreach ($s in $SecuredColumns) {
        $script:Step = "the permission on $($s.Table).$($s.Column)"
        if ($DryRun -and -not (Get-DvOrNull "fieldsecurityprofiles($ProfileId)?`$select=name" -Retries 0)) { Write-Host "  WOULD GRANT read/create/update on $($s.Table).$($s.Column)" -ForegroundColor Cyan; continue }
        $p = Get-FieldPermission $ProfileId $s.Table $s.Column
        if ($p -and $p.canread -eq 4 -and $p.cancreate -eq 4 -and $p.canupdate -eq 4) { $State.Skipped.Add("permission $($s.Table).$($s.Column)"); Write-Host "  skipped  permission on $($s.Table).$($s.Column)" -ForegroundColor Yellow; continue }
        if ($DryRun) { Write-Host "  WOULD GRANT read/create/update on $($s.Table).$($s.Column)" -ForegroundColor Cyan; continue }
        if ($p) { throw [EscalationException]::new("$ProfileName holds read=$($p.canread) create=$($p.cancreate) update=$($p.canupdate) on $($s.Table).$($s.Column); this script never edits an existing permission. Owner decision needed.") }
        # The Web API cannot create a permission on a column it has not yet seen as secured (0x8004f508): retry.
        for ($try = 1; ; $try++) {
            try {
                Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                    entityname = $s.Table; attributelogicalname = $s.Column; canread = 4; cancreate = 4; canupdate = 4
                    'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
                } -NoRetry | Out-Null
                break
            } catch {
                if ("$($_.Exception.Message)" -notmatch '0x8004f508' -or $try -ge 12) { throw }
                Write-Host "    $($s.Table).$($s.Column) not yet seen as secured; retrying ($try/12)..."; Start-Sleep -Seconds 5
            }
        }
        $State.Created.Add("permission $($s.Table).$($s.Column)"); Write-Host "  CREATED  permission read/create/update on $($s.Table).$($s.Column)" -ForegroundColor Green
    }
    # Solution membership of the profile (type 70).
    $script:Step = "the solution membership of the profile '$ProfileName'"
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    if (-not $DryRun) {
        $api = "$EnvironmentUrl/api/data/v9.2"
        $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
        $sol = @(Get-IpListOrStop "solutions?`$select=solutionid&`$filter=uniquename eq '$SolutionUniqueName'" "the solution $SolutionUniqueName")
        $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol[0].solutionid
        if (Test-DvInSolution -Membership $membership -ComponentId $ProfileId) { Write-Host "  skipped  profile is in $SolutionUniqueName" -ForegroundColor Yellow }
        else {
            Invoke-Dv -Path 'AddSolutionComponent' -Method POST -Body @{ ComponentId = $ProfileId; ComponentType = 70; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
            $State.Changed.Add("profile in $SolutionUniqueName"); Write-Host "  CHANGED  profile added to $SolutionUniqueName" -ForegroundColor Green
        }
    }
}

# ── Roles ────────────────────────────────────────────────────────────────────────────────────────────────────────
function Get-RootBusinessUnitId {
    $r = @(Get-IpListOrStop 'businessunits?$select=businessunitid&$filter=_parentbusinessunitid_value eq null' 'the root business unit')
    if ($r.Count -ne 1) { throw "Expected one root business unit, found $($r.Count)." }
    return ([string]$r[0].businessunitid).ToLower()
}
function Get-RootRoleByName([string]$Name) {
    $n = $Name -replace "'", "''"
    Get-IpListOrStop "roles?`$select=roleid,name,_businessunitid_value,_parentrootroleid_value&`$filter=name eq '$n'" "the roles named '$Name'" |
        Where-Object { $_._parentrootroleid_value -eq $_.roleid }
}
function Get-RolePrivilegeMap([string]$Id) {
    $m = @{}
    foreach ($p in @(Get-IpListOrStop "RetrieveRolePrivilegesRole(RoleId=$Id)" "the privileges of the role $Id" 'RolePrivileges')) { $m[([string]$p.PrivilegeId).ToLower()] = [pscustomobject]@{ Name = [string]$p.PrivilegeName; Depth = [string]$p.Depth } }
    return $m
}
function Wait-Settled([scriptblock]$Read, [scriptblock]$Test, [int]$Tries = 8, [int]$Seconds = 3) {
    $v = $null
    for ($i = 0; $i -lt $Tries; $i++) { $v = & $Read; if (& $Test $v) { return $v }; Start-Sleep -Seconds $Seconds }
    return $v
}
# verb -> privilege of one table, or $null when the table does not exist yet.
function Get-TablePrivileges([string]$Table) {
    $e = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=SchemaName,OwnershipType" -Retries 0
    if (-not $e) { return $null }
    $rows = @(Get-IpListOrStop "privileges?`$select=name,privilegeid,canbebasic,canbedeep,canbeglobal&`$filter=endswith(name,'$($e.SchemaName)')" "the privileges of $Table")
    $map = [ordered]@{}
    foreach ($v in $AllVerbs) {
        $p = @($rows | Where-Object { $_.name -ceq "prv$v$($e.SchemaName)" })
        if ($p.Count -eq 1) { $map[$v] = [pscustomobject]@{ Verb = $v; Name = [string]$p[0].name; Id = ([string]$p[0].privilegeid).ToLower(); Deep = [bool]$p[0].canbedeep; Global = [bool]$p[0].canbeglobal } }
    }
    return [pscustomobject]@{ Table = $Table; Ownership = [string]$e.OwnershipType; Privs = $map }
}
# The wanted privileges (name, id, depth) of an IP role, the same for both, over the tables that exist now; the second list names tables not created yet.
function Get-WantedPrivileges {
    $wanted = [System.Collections.Generic.List[object]]::new(); $notYet = [System.Collections.Generic.List[string]]::new(); $forbidden = [System.Collections.Generic.List[object]]::new()
    foreach ($t in @($CoreTables) + @($EngineCreatedTables) + @($ServerWrittenTables) + @($RefTables)) {
        $tp = Get-TablePrivileges $t
        if (-not $tp) { $notYet.Add($t); continue }
        $isCore = $t -in $CoreTables
        $isEngineCreated = $t -in $EngineCreatedTables
        $isServerWritten = $t -in $ServerWrittenTables
        if (($isCore -or $isEngineCreated -or $isServerWritten) -and $tp.Ownership -ne 'UserOwned') { throw [EscalationException]::new("$t is $($tp.Ownership), expected UserOwned. Owner decision needed.") }
        foreach ($v in $AllVerbs) {
            if (-not $tp.Privs.Contains($v)) { continue }
            $p = $tp.Privs[$v]
            $want = $null
            if ($isCore -and $v -in $CoreVerbs) { $want = 'Deep' }
            elseif ($isEngineCreated -and $v -in $EngineCreatedVerbs) { $want = 'Deep' }
            elseif (-not $isCore -and -not $isEngineCreated -and $v -eq 'Read' -and $t -in $RefTables) { $want = 'Global' }
            elseif (-not $isCore -and -not $isEngineCreated -and $v -eq 'AppendTo' -and $t -in $BindAppendToTables) { $want = 'Global' }
            if ($want) {
                if (-not $p.$want) { throw [EscalationException]::new("$($p.Name) cannot be held at $want. Owner decision needed.") }
                $wanted.Add([pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $want })
            }
            else { $forbidden.Add($p) }
        }
    }
    return [pscustomobject]@{ Wanted = @($wanted); NotYet = @($notYet); Forbidden = @($forbidden) }
}

# What a role, the root one or a business unit's copy of it, holds beyond what it may. $Unsecured names the close columns that are not
# column-secured: until they are, the AppendTo on the closed reason is held too early.
function Get-RoleExcess($Have, $Set, [string[]]$Unsecured = @()) {
    $allowedIds = @($Set.Wanted.Id) + @($Set.Forbidden.Id)
    $extras = @($Have.Keys | Where-Object { $allowedIds -notcontains $_ -and $PlatformDefaults -notcontains $Have[$_].Name } | ForEach-Object { "$($Have[$_].Name) ($($Have[$_].Depth))" } | Sort-Object)
    [pscustomobject]@{
        Early  = @($Set.Wanted | Where-Object { $Unsecured.Count -gt 0 -and $_.Name -eq "prvAppendTo$CloseReasonTable" -and $Have.ContainsKey($_.Id) })
        Deeper = @($Set.Wanted | Where-Object { $Have.ContainsKey($_.Id) -and $Rank[$Have[$_.Id].Depth] -gt $Rank[$_.Depth] })
        Over   = @($Set.Forbidden | Where-Object { $Have.ContainsKey($_.Id) })
        # Privileges on tables not yet created are not "extras" either; only report names that are not IP tables at all.
        Extras = @($extras | Where-Object { $_ -notmatch 'sprk_ip(rightlink|linktype_ref|trademarkclass|designitem|renewal)' })
    }
}

function Test-RoleCopies([string]$RoleId, $Wanted, [string]$RoleLabel, [string[]]$AllowedTeams = @(), $Set, [string[]]$Unsecured = @()) {
    $copies = @(Get-IpListOrStop "roles?`$select=roleid,_businessunitid_value&`$filter=_parentrootroleid_value eq $RoleId and roleid ne $RoleId" "the business-unit copies of the role $RoleLabel")
    $bad = @()
    $earlyCopies = @()
    $deeperCopies = @()
    $overCopies = @()
    $extraCopies = @()
    foreach ($c in $copies) {
        $cid = ([string]$c.roleid).ToLower()
        $read = { Get-RolePrivilegeMap $cid }
        $lacks = { param($m) @($Wanted | Where-Object { -not $m.ContainsKey($_.Id) -or $Rank[$m[$_.Id].Depth] -lt $Rank[$_.Depth] }) }
        $cm = if ($DryRun) { & $read } else { Wait-Settled $read { param($m) @(& $lacks $m).Count -eq 0 } 8 4 }
        $copy = "$cid (business unit $($c._businessunitid_value))"
        $m = @(& $lacks $cm)
        if ($m.Count) { $bad += "${copy}: $($m.Count) missing" }
        $excess = Get-RoleExcess $cm $Set $Unsecured
        if ($excess.Early.Count) { $earlyCopies += "${copy}: $($excess.Early.Name -join ', ')" }
        if ($excess.Deeper.Count) { $deeperCopies += "${copy}: $(($excess.Deeper | ForEach-Object { "$($_.Name) at $($cm[$_.Id].Depth), wanted $($_.Depth)" }) -join ', ')" }
        if ($excess.Over.Count) { $overCopies += "${copy}: $(($excess.Over | ForEach-Object { "$($_.Name) ($($cm[$_.Id].Depth))" }) -join ', ')" }
        if ($excess.Extras.Count) { $extraCopies += "${copy}: $($excess.Extras -join ', ')" }
    }
    if ($bad.Count) { Report 'FAIL' "$RoleLabel business-unit copies without the set: $($bad -join '; ')" } elseif (-not $deeperCopies.Count) { Report 'OK' "$RoleLabel business-unit copies ($($copies.Count)) hold the set" }
    if ($earlyCopies.Count) { Report 'FAIL' "$RoleLabel business-unit copies hold a grant before its columns are secured (secure $($Unsecured -join ' and ') first): $($earlyCopies -join '; ')" }
    if ($deeperCopies.Count) { Report 'FAIL' "$RoleLabel business-unit copies hold privileges deeper than wanted (never lowered by this script): $($deeperCopies -join '; ')" }
    if ($overCopies.Count) { Report 'FAIL' "$RoleLabel business-unit copies hold privileges this role never holds (apply never removes one: the operator removes it, then runs -Verify again): $($overCopies -join '; ')" }
    if ($extraCopies.Count) { Report 'FAIL' "$RoleLabel business-unit copies hold privileges outside its set: $($extraCopies -join '; ')" }
    # uac-r2 K-1: a role goes to users directly, never to a business unit's default team. The one exception the owner decided
    # (2026-12-08, DEF-3) is the owner team $IpTeamName holding the IP User role; any other team holding either role is a gap.
    $teams = @()
    foreach ($rid in @($RoleId) + @($copies | ForEach-Object { ([string]$_.roleid).ToLower() })) { $teams += @(Get-IpListOrStop "roles($rid)/teamroles_association?`$select=name,isdefault" "the teams holding the role $rid") }
    $bad = @($teams | Where-Object { $_.name -notin $AllowedTeams -or $_.isdefault })
    if ($bad.Count) { Report 'FAIL' "$RoleLabel is held by team(s) $(($bad | ForEach-Object { $_.name }) -join ', '): only the owner team(s) [$($AllowedTeams -join ', ')] may hold it, never a default team (uac-r2 K-1; owner decision DEF-3)" }
    elseif ($teams.Count) { Report 'OK' "$RoleLabel is held by the owner team '$(($teams | Select-Object -First 1).name)' only (no default team)" }
}

# The close columns that are not column-secured on the right in this environment. One that cannot be read counts as not secured.
function Get-UnsecuredCloseColumns {
    foreach ($c in $CloseColumns) {
        $a = Test-ColumnSecured $Right $c
        if (-not $a -or $a.IsSecured -ne $true) { "$Right.$c" }
    }
}

function Sync-Role([string]$RoleId, [string]$RoleName, [bool]$IsAdmin, [string]$Description, [bool]$Write) {
    Write-Host "  -- role '$RoleName' ($RoleId)" -ForegroundColor White
    $rootBu = Get-RootBusinessUnitId
    $byName = @(Get-RootRoleByName $RoleName)
    if ($byName.Count -gt 1) { throw [EscalationException]::new("More than one root role is named '$RoleName'. Owner decision needed.") }
    if ($byName.Count -eq 1 -and ([string]$byName[0].roleid).ToLower() -ne $RoleId) { throw [EscalationException]::new("A role named '$RoleName' exists with id $($byName[0].roleid), not the fixed id $RoleId. It was not made by this script. Owner decision needed.") }
    $byId = Get-DvOrNull "roles($RoleId)?`$select=roleid,name,_businessunitid_value" -Retries 0
    if ($byId -and ($byId.name -ne $RoleName -or ([string]$byId._businessunitid_value).ToLower() -ne $rootBu)) { throw [EscalationException]::new("Role id $RoleId exists as '$($byId.name)' in business unit $($byId._businessunitid_value), expected '$RoleName' in the root business unit. Owner decision needed.") }
    $exists = [bool]$byId
    if ($exists) { Report 'OK' "role '$RoleName' exists in the root business unit"; $State.Skipped.Add("role $RoleName") }
    elseif (-not $Write) { Report 'MISSING' "role '$RoleName' ($RoleId)" }
    else {
        Invoke-Dv -Path 'roles' -Method POST -ExtraHeaders $State.SolutionHeader -Body @{ roleid = $RoleId; name = $RoleName; description = $Description; 'businessunitid@odata.bind' = "/businessunits($rootBu)" } | Out-Null
        $byId = Wait-Settled { Get-DvOrNull "roles($RoleId)?`$select=roleid" -Retries 0 } { param($x) [bool]$x } 12
        if (-not $byId) { throw "Role '$RoleName' was created but is not readable after 36 s." }
        $exists = $true; $State.Created.Add("role $RoleName"); Report 'OK' "CREATED role '$RoleName' ($RoleId)"
    }
    $set = Get-WantedPrivileges
    foreach ($n in $set.NotYet) { Report 'NOT YET' "table $n does not exist; its privileges are added by the next -ApplyRoles run" }
    if (-not $exists) { return }
    $have = Get-RolePrivilegeMap $RoleId
    # DEF-42: AppendTo on the closed reason comes after the column security of $CloseColumns. A role that already holds it is not changed.
    $wanted = @($set.Wanted)
    $unsecured = @(Get-UnsecuredCloseColumns)
    $excess = Get-RoleExcess $have $set $unsecured
    if ($unsecured.Count -gt 0) {
        $step = "secure $($unsecured -join ' and ') first (the stage and closed reason step of the IP column security, DEF-40), then run -ApplyRoles again"
        foreach ($g in @($wanted | Where-Object { $_.Name -eq "prvAppendTo$CloseReasonTable" })) {
            if ($excess.Early.Id -contains $g.Id) { Report 'FAIL' "'$RoleName' holds $($g.Name) before its columns are secured: $step" }
            else { Report 'FAIL' "'$RoleName' is not given $($g.Name): $step" }
            $wanted = @($wanted | Where-Object { $_.Id -ne $g.Id })
        }
    }
    foreach ($d in $excess.Deeper) { Report 'FAIL' "'$RoleName' holds $($d.Name) at $($have[$d.Id].Depth), wanted $($d.Depth) (never lowered by this script)" }
    foreach ($o in $excess.Over) { Report 'FAIL' "'$RoleName' holds $($o.Name) ($($have[$o.Id].Depth)); this role never holds it (no Delete, Assign, Share; no Create on the engine-created tables ($($EngineCreatedTables -join ', ')); no Create, Write or Delete on reference tables). Apply never removes a privilege: the operator removes it from the role and from each business-unit copy, then runs -Verify again" }
    $toAdd = @($wanted | Where-Object { -not $have.ContainsKey($_.Id) -or $Rank[$have[$_.Id].Depth] -lt $Rank[$_.Depth] })
    foreach ($a in $toAdd) {
        if ($Write) { continue }
        Report 'MISSING' "'$RoleName' lacks $($a.Name) at $($a.Depth)"
    }
    if ($toAdd.Count -gt 0 -and $Write) {
        Invoke-Dv -Path "roles($RoleId)/Microsoft.Dynamics.CRM.AddPrivilegesRole" -Method POST -Body @{ Privileges = @($toAdd | ForEach-Object { @{ Depth = $_.Depth; PrivilegeId = $_.Id; BusinessUnitId = $rootBu } }) } | Out-Null
        $have = Wait-Settled { Get-RolePrivilegeMap $RoleId } { param($m) @($toAdd | Where-Object { -not $m.ContainsKey($_.Id) -or $m[$_.Id].Depth -ne $_.Depth }).Count -eq 0 }
        $miss = @($toAdd | Where-Object { -not $have.ContainsKey($_.Id) -or $have[$_.Id].Depth -ne $_.Depth })
        if ($miss.Count) { throw "AddPrivilegesRole on '$RoleName' did not take for: $(($miss | ForEach-Object { "$($_.Name) at $($_.Depth)" }) -join ', ')" }
        foreach ($a in $toAdd) { $State.Changed.Add("$RoleName + $($a.Name) $($a.Depth)") }
        Write-Host "  ADDED    $($toAdd.Count) privilege(s) to '$RoleName'" -ForegroundColor Green
    }
    $stillMissing = @($wanted | Where-Object { -not $have.ContainsKey($_.Id) -or $have[$_.Id].Depth -ne $_.Depth })
    if ($stillMissing.Count -eq 0 -and $set.Wanted.Count -gt 0 -and $wanted.Count -eq $set.Wanted.Count) { Report 'OK' "'$RoleName' holds all $($set.Wanted.Count) wanted privileges on the existing IP tables" }
    if ($excess.Extras.Count) { Report 'FAIL' "'$RoleName' holds privileges outside its set: $($excess.Extras -join ', ')" }
    Test-RoleCopies $RoleId $wanted "'$RoleName'" $(if ($IsAdmin) { @() } else { @($IpTeamName) }) -Set $set -Unsecured $unsecured
}

# ── Team and profile membership (owner decision 2026-12-08, DEF-3) ──────────────────────────────────────────────
function Get-IpTeams { @(Get-IpListOrStop "teams?`$select=teamid,name,teamtype,isdefault,_businessunitid_value&`$filter=name eq '$($IpTeamName -replace "'", "''")'" "the teams named '$IpTeamName'") }
function Get-BffUsers {
    $out = @()
    foreach ($id in $BffApplicationIds) {
        $u = @(Get-IpListOrStop "systemusers?`$select=systemuserid,fullname,applicationid&`$filter=applicationid eq $id" "the application user of appId $id") | Select-Object -First 1
        $out += [pscustomobject]@{ AppId = $id; User = $u }
    }
    return $out
}
function Add-Association([string]$Path, [string]$TargetPath) {
    Invoke-Dv -Path "$Path/`$ref" -Method POST -Body @{ '@odata.id' = "$EnvironmentUrl/api/data/v9.2/$TargetPath" } | Out-Null
}

# ── IP owner team business-unit placement ──────────────────────────────────────────────────────────────────────
# The decision logic is scripts/common/IpOwnerTeamPlacement.ps1 (pure functions, tested in tests/scripts/IpOwnerTeamPlacement.Tests.ps1).
# The units are found as Set-CustomerOwnerTeams.ps1 finds them: the root is the unit with no parent, the Secure Record unit is read by
# Dataverse's own name filter, the reserved units (ontology writer, External Collaborators, Direct messages) by the shared helper, and the
# customer unit is a direct child of the root that is none of those.
function Get-AllBusinessUnits { @(Get-IpListOrStop 'businessunits?$select=businessunitid,name,_parentbusinessunitid_value' 'the business units') }
function Get-NamedBusinessUnitIds([string]$Name) {
    @(Get-IpListOrStop "businessunits?`$select=businessunitid&`$filter=name eq '$($Name -replace "'", "''")'" "the business units named '$Name'" | ForEach-Object { ([string]$_.businessunitid).ToLower() })
}
function Get-IpTeamPlacement {
    $api = "$EnvironmentUrl/api/data/v9.2"
    $hdr = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $units = @(Get-AllBusinessUnits)
    $roots = @($units | Where-Object { -not $_._parentbusinessunitid_value })
    if ($roots.Count -ne 1) { throw "Expected exactly one root business unit; found $($roots.Count)." }
    $rootId = ([string]$roots[0].businessunitid).ToLower()
    $secureIds = @(Get-NamedBusinessUnitIds $SecureBusinessUnitName)
    if ($secureIds.Count -gt 1) { throw [EscalationException]::new("More than one business unit is named '$SecureBusinessUnitName'; the Secure Record unit cannot be told apart.") }
    $secureId = if ($secureIds.Count -eq 1) { $secureIds[0] } else { $null }
    $reserved = @(
        (Get-DvOntologyWriterBusinessUnitId -Api $api -Headers $hdr)
        (Get-DvReservedBusinessUnitId -Api $api -Headers $hdr -Name (Get-DvExternalCollaboratorsBusinessUnitName) -Holds 'every flagged external user')
        (Get-DvReservedBusinessUnitId -Api $api -Headers $hdr -Name 'Spaarke Direct Messages' -Holds 'the Direct-message owner team')
    ) | Where-Object { $_ }
    $requested = $null
    if ($CustomerBusinessUnitId) { $requested = ([string]$CustomerBusinessUnitId).ToLower() }
    elseif ($CustomerBusinessUnitName) {
        $named = @(Get-NamedBusinessUnitIds $CustomerBusinessUnitName)
        if ($named.Count -ne 1) { throw [EscalationException]::new("Expected exactly one business unit named '$CustomerBusinessUnitName'; found $($named.Count).") }
        $requested = $named[0]
    }
    # Without the Secure Record unit nothing is placed: the callers report the missing unit (SecureId).
    if (-not $secureId) { return [pscustomobject]@{ Units = $units; RootId = $rootId; SecureId = $null; Resolution = [pscustomobject]@{ Status = 'NoSecureUnit'; Reason = ''; Candidates = @(); BusinessUnitId = $null } } }
    $res = Resolve-IpTeamBusinessUnit -Units $units -RootId $rootId -SecureId $secureId -ReservedIds @($reserved) -RequestedId $requested
    return [pscustomobject]@{ Units = $units; RootId = $rootId; SecureId = $secureId; Resolution = $res }
}
# The business unit the team is created in or moved to; $null when the placement cannot be decided (the caller reports why).
function Get-IpTeamTarget($Placement) {
    $res = $Placement.Resolution
    if ($res.Status -eq 'Customer') { return $res.BusinessUnitId }
    if ($res.Status -eq 'RootOnly') { return $Placement.RootId }
    return $null
}

function Sync-IpTeam([bool]$Write) {
    Write-Host "  -- team '$IpTeamName'" -ForegroundColor White
    $placement = Get-IpTeamPlacement
    $res = $placement.Resolution
    if ($res.Status -in 'Ambiguous', 'Refused') { throw [EscalationException]::new("IP owner team business-unit placement: $($res.Reason). Nothing was changed.") }
    if (-not $placement.SecureId) { throw [EscalationException]::new("IP owner team business-unit placement: no business unit is named '$SecureBusinessUnitName' (pass -SecureBusinessUnitName). Nothing was changed.") }
    $targetBu = Get-IpTeamTarget $placement
    # RootOnly: no customer unit exists. The team is created in the root and is given NO role (no Deep depth is granted); reported below.
    $grantRole = ($res.Status -eq 'Customer')
    if ($grantRole) { Assert-IpOwnerTeamPlacement -Units $placement.Units -TeamBusinessUnitId $targetBu -SecureBusinessUnitId $placement.SecureId }
    else { Report 'FAIL' "IP owner team business-unit placement: $($res.Reason); team '$IpTeamName' is placed in the root business unit and is NOT given '$IpUserRoleName' (no Deep depth is granted to it). Create the customer business unit, then run -ApplyRoles again." }
    $found = @(Get-IpTeams)
    if ($found.Count -gt 1) { throw [EscalationException]::new("$($found.Count) teams are named '$IpTeamName'; exactly one is allowed. Owner decision needed.") }
    if ($found.Count -eq 1 -and ($found[0].teamtype -ne 0 -or $found[0].isdefault)) {
        throw [EscalationException]::new("Team '$IpTeamName' exists but is not a non-default owner team (type $($found[0].teamtype), default $($found[0].isdefault)). Owner decision needed.")
    }
    $teamId = $null
    if ($found.Count -eq 1) {
        $teamId = ([string]$found[0].teamid).ToLower()
        $currentBu = ([string]$found[0]._businessunitid_value).ToLower()
        # An existing team already in a customer unit stays when the unit was not named and several exist.
        $inPlace = ($currentBu -eq $targetBu) -or (-not $RequestedUnitGiven -and $currentBu -in @($res.Candidates))
        if ($inPlace) { Report 'OK' "team '$IpTeamName' ($teamId): owner team, in business unit $currentBu, not a default team"; $State.Skipped.Add("team $IpTeamName") }
        elseif (-not $Write) { Report 'MISSING' "team '$IpTeamName' is in business unit $currentBu; it belongs in $targetBu" }
        else {
            # Held roles are re-read below; a business-unit change can drop them, and the role step adds the IP User role again.
            Invoke-Dv -Path "teams($teamId)" -Method PATCH -Body @{ 'businessunitid@odata.bind' = "/businessunits($targetBu)" } | Out-Null
            $State.Changed.Add("team $IpTeamName business unit"); Report 'OK' "CHANGED team '$IpTeamName' moved from $currentBu to business unit $targetBu"
        }
    }
    elseif (-not $Write) { Report 'MISSING' "team '$IpTeamName'" }
    else {
        $r = Invoke-Dv -Path 'teams' -Method POST -Body @{ name = $IpTeamName; teamtype = 0; 'businessunitid@odata.bind' = "/businessunits($targetBu)"; description = 'Owner team for IP module users (spaarke-ip-module-r1 task 014, owner decision DEF-3, 2026-12-08): holds the Spaarke IP User role and the field security profile Spaarke IP Inventor Personal Data. People get both by joining. Never a default team; never contains flagged-external users or the BFF application users.' } -ExtraHeaders @{ Prefer = 'return=representation' }
        $teamId = ([string]$r.teamid).ToLower()
        $State.Created.Add("team $IpTeamName"); Report 'OK' "CREATED team '$IpTeamName' ($teamId) in business unit $targetBu"
    }
    if (-not $teamId) { return }
    # Team role: exactly the IP User role, and only on a team that passed the placement assertion above.
    if (-not $grantRole) {
        $heldNow = @(Get-IpListOrStop "teams($teamId)/teamroles_association?`$select=roleid,name" "the roles of the team '$IpTeamName'")
        if ($heldNow.Count) { Report 'FAIL' "team '$IpTeamName' sits in the root business unit and holds role(s) [$(($heldNow | ForEach-Object { $_.name }) -join ', ')]; remove them (no customer business unit exists)" }
    }
    else {
        $userRole = Get-DvOrNull "roles($IpUserRoleId)?`$select=roleid,name" -Retries 0
        $held = @(Get-IpListOrStop "teams($teamId)/teamroles_association?`$select=roleid,name" "the roles of the team '$IpTeamName'")
        if ($held.Count -gt 0 -and (@($held | Where-Object { ([string]$_.roleid).ToLower() -eq $IpUserRoleId }).Count -eq 0 -or $held.Count -gt 1)) {
            Report 'FAIL' "team '$IpTeamName' holds role(s) [$(($held | ForEach-Object { $_.name }) -join ', ')]; it must hold '$IpUserRoleName' only"
        }
        elseif ($held.Count -eq 1) { Report 'OK' "team '$IpTeamName' holds the role '$($held[0].name)' only"; $State.Skipped.Add("team role") }
        elseif (-not $Write) { Report 'MISSING' "team '$IpTeamName' does not hold the role '$IpUserRoleName'" }
        elseif (-not $userRole) { throw "Role '$IpUserRoleName' does not exist; run the role step first." }
        else {
            Add-Association "teams($teamId)/teamroles_association" "roles($IpUserRoleId)"
            $State.Changed.Add("team role $IpUserRoleName"); Report 'OK' "CHANGED team '$IpTeamName' now holds '$IpUserRoleName'"
        }
    }
    # Profile members: the team, and the BFF application users directly.
    $prof = Get-DvOrNull "fieldsecurityprofiles($ProfileId)?`$select=name" -Retries 0
    if (-not $prof) { Report 'MISSING' "profile '$ProfileName' (run -Apply first)"; return }
    $pTeams = @(Get-IpListOrStop "fieldsecurityprofiles($ProfileId)/teamprofiles_association?`$select=teamid,name,isdefault" "the team members of '$ProfileName'")
    if (@($pTeams | Where-Object { ([string]$_.teamid).ToLower() -eq $teamId }).Count -gt 0) { Report 'OK' "team '$IpTeamName' is a member of '$ProfileName'"; $State.Skipped.Add("profile team") }
    elseif (-not $Write) { Report 'MISSING' "team '$IpTeamName' is not a member of '$ProfileName'" }
    else { Add-Association "fieldsecurityprofiles($ProfileId)/teamprofiles_association" "teams($teamId)"; $State.Changed.Add("profile team"); Report 'OK' "CHANGED team '$IpTeamName' added to '$ProfileName'" }
    $pUsers = @(Get-IpListOrStop "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association?`$select=systemuserid,fullname,applicationid" "the user members of '$ProfileName'")
    foreach ($b in (Get-BffUsers)) {
        if (-not $b.User) { Report 'FAIL' "no application user for appId $($b.AppId) in this environment"; continue }
        $uid = ([string]$b.User.systemuserid).ToLower()
        if (@($pUsers | Where-Object { ([string]$_.systemuserid).ToLower() -eq $uid }).Count -gt 0) { Report 'OK' "BFF application user '$($b.User.fullname)' ($($b.AppId)) is a direct member of '$ProfileName'"; $State.Skipped.Add("profile user $uid") }
        elseif (-not $Write) { Report 'MISSING' "BFF application user '$($b.User.fullname)' ($($b.AppId)) is not a member of '$ProfileName'" }
        else { Add-Association "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association" "systemusers($uid)"; $State.Changed.Add("profile user $uid"); Report 'OK' "CHANGED BFF application user '$($b.User.fullname)' added to '$ProfileName' directly" }
    }
    # Dev only: the signed-in operator joins the team so the read check can run.
    if ($AddSignedInUserToTeam -and $Write) {
        $me = ([string](Invoke-Dv 'WhoAmI').UserId).ToLower()
        $mem = @(Get-IpListOrStop "teams($teamId)/teammembership_association?`$select=systemuserid,fullname" "the members of the team '$IpTeamName'")
        if (@($mem | Where-Object { ([string]$_.systemuserid).ToLower() -eq $me }).Count -gt 0) { Report 'OK' "signed-in user is already a member of '$IpTeamName'"; $State.Skipped.Add("team member operator") }
        else { Add-Association "teams($teamId)/teammembership_association" "systemusers($me)"; $State.Changed.Add("team member operator"); Report 'OK' "CHANGED signed-in user ($me) added to '$IpTeamName' (dev only)" }
    }
}

# Read-only checks of the team and profile state (also run by -Verify).
function Test-IpTeamAndProfile {
    Write-Host '  -- team and profile membership (owner decision DEF-3)' -ForegroundColor White
    $read = Invoke-IpCheck { @{ Teams = @(Get-IpTeams) } }
    if (-not $read) { return }
    $found = @($read.Teams)
    if ($found.Count -ne 1) { Report 'MISSING' "team '$IpTeamName' ($($found.Count) found)"; return }
    $teamId = ([string]$found[0].teamid).ToLower()
    $placement = Invoke-IpCheck { Get-IpTeamPlacement }
    if ($placement) {
        $res = $placement.Resolution
        $teamBu = ([string]$found[0]._businessunitid_value).ToLower()
        if ($found[0].teamtype -ne 0 -or $found[0].isdefault) { Report 'FAIL' "team '$IpTeamName' is not a non-default owner team" }
        elseif ($res.Status -eq 'Refused') { Report 'FAIL' "IP owner team business-unit placement: $($res.Reason)" }
        elseif ($res.Status -eq 'RootOnly') { Report 'FAIL' "IP owner team business-unit placement: $($res.Reason); the team must hold no role until a customer business unit exists" }
        elseif (-not $placement.SecureId) { Report 'FAIL' "IP owner team business-unit placement: no business unit is named '$SecureBusinessUnitName' (pass -SecureBusinessUnitName)" }
        elseif ($teamBu -notin @($res.Candidates)) { Report 'FAIL' "IP owner team business-unit placement: team '$IpTeamName' is in business unit $teamBu, not the customer business unit ($(@($res.Candidates) -join ', '))" }
        elseif (-not (Test-IpOwnerTeamPlacement -Units $placement.Units -TeamBusinessUnitId $teamBu -SecureBusinessUnitId $placement.SecureId)) { Report 'FAIL' "IP owner team business-unit placement refused: team '$IpTeamName' is in an unacceptable business unit ($teamBu)" }
        else { Report 'OK' "team '$IpTeamName': owner team, customer business unit $teamBu, not a default team" }
    }
    $roleList = Get-IpList "teams($teamId)/teamroles_association?`$select=roleid,name" "the roles of the team '$IpTeamName'"
    if ($roleList) {
        $held = @($roleList.Rows)
        if ($held.Count -eq 1 -and ([string]$held[0].roleid).ToLower() -eq $IpUserRoleId) { Report 'OK' "team holds '$IpUserRoleName' and no other role" }
        else { Report 'FAIL' "team holds [$(($held | ForEach-Object { $_.name }) -join ', ')]; expected '$IpUserRoleName' only" }
    }
    # The team: no BFF application user, no flagged-external user.
    $memberList = Get-IpList "teams($teamId)/teammembership_association?`$select=systemuserid,fullname,applicationid,sprk_isexternal" "the members of the team '$IpTeamName'"
    if ($memberList) {
        $mem = @($memberList.Rows)
        $app = @($mem | Where-Object { $_.applicationid })
        $ext = @($mem | Where-Object { $_.sprk_isexternal -eq $true })
        if ($app.Count) { Report 'FAIL' "application user(s) in the team: $(($app | ForEach-Object { $_.fullname }) -join ', '); the BFF users are direct profile members, never team members" } else { Report 'OK' 'no application user is a member of the team' }
        if ($ext.Count) { Report 'FAIL' "flagged-external user(s) in the team: $(($ext | ForEach-Object { $_.fullname }) -join ', ')" } else { Report 'OK' 'no flagged-external user is a member of the team' }
        Report 'INFO' "team members: $($mem.Count) ($(($mem | ForEach-Object { $_.fullname }) -join ', '))"
    }
    # The profile: members are exactly the team and the BFF users; never a default team.
    $teamList = Get-IpList "fieldsecurityprofiles($ProfileId)/teamprofiles_association?`$select=teamid,name,isdefault" "the team members of '$ProfileName'"
    $userList = Get-IpList "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association?`$select=systemuserid,fullname,applicationid" "the user members of '$ProfileName'"
    if ($teamList) {
        $pTeams = @($teamList.Rows)
        if (@($pTeams | Where-Object { ([string]$_.teamid).ToLower() -eq $teamId }).Count -eq 1) { Report 'OK' "team '$IpTeamName' is a member of '$ProfileName'" } else { Report 'FAIL' "team '$IpTeamName' is not a member of '$ProfileName'" }
        $otherTeams = @($pTeams | Where-Object { ([string]$_.teamid).ToLower() -ne $teamId })
        if ($otherTeams.Count) { Report 'FAIL' "'$ProfileName' has other team member(s): $(($otherTeams | ForEach-Object { $_.name }) -join ', ')" }
        $defaultOnProfile = @($pTeams | Where-Object { $_.isdefault })
        if ($defaultOnProfile.Count) { Report 'FAIL' "'$ProfileName' is on a business unit's default team: $(($defaultOnProfile | ForEach-Object { $_.name }) -join ', ') (it would unmask the six columns for every user)" }
        else { Report 'OK' "'$ProfileName' is on no business unit's default team" }
    }
    $bff = Invoke-IpCheck { @{ Users = @(Get-BffUsers) } }
    if (-not $bff) { return }
    foreach ($b in $bff.Users) {
        if (-not $b.User) { Report 'FAIL' "no application user for appId $($b.AppId)"; continue }
        if (-not $userList) { continue }
        if (@($userList.Rows) | Where-Object { ([string]$_.systemuserid).ToLower() -eq ([string]$b.User.systemuserid).ToLower() }) { Report 'OK' "BFF application user '$($b.User.fullname)' ($($b.AppId)) is a direct member of '$ProfileName'" } else { Report 'FAIL' "BFF application user '$($b.User.fullname)' ($($b.AppId)) is not a member of '$ProfileName'" }
    }
    if ($userList) {
        $wantIds = @($bff.Users | ForEach-Object { if ($_.User) { ([string]$_.User.systemuserid).ToLower() } })
        $strangers = @(@($userList.Rows) | Where-Object { ([string]$_.systemuserid).ToLower() -notin $wantIds })
        foreach ($s in $strangers) { Report 'FAIL' "'$ProfileName' has user member '$($s.fullname)' who is not one of the BFF application users; people join through the team" }
    }
    # No BFF application user holds the IP roles directly.
    foreach ($b in $bff.Users) {
        if (-not $b.User) { continue }
        $ownRoles = Get-IpList "systemusers($($b.User.systemuserid))/systemuserroles_association?`$select=roleid,name" "the roles of the application user of appId $($b.AppId)"
        if (-not $ownRoles) { continue }
        $roles = @($ownRoles.Rows | Where-Object { ([string]$_.roleid).ToLower() -in @($IpUserRoleId, $IpAdminRoleId) })
        if ($roles.Count) { Report 'FAIL' "BFF application user '$($b.User.fullname)' holds the IP role(s) $(($roles | ForEach-Object { $_.name }) -join ', ')" } else { Report 'OK' "BFF application user '$($b.User.fullname)' holds no IP role" }
    }
}

# ── IP owner team, members and role holders (task 038, design §2, §3 and §5; read-only, run by -Verify) ──────────────
# Every check below is a FAIL line except a member homed below the IP top unit (WARN: they read every IP row, but in R1 their family
# and inventor creates refuse, design Q6). Tested in tests/scripts/Set-IpPartySchema.Tests.ps1 over mocked reads.

# A role and every business unit's copy of it: the roles whose parent root is the role, plus the root itself. Dataverse copies a root
# role into every unit, so a check over the root alone misses every holder of a unit's copy (design §3; the read Test-RoleCopies makes).
function Get-IpRoleCopy([string]$RootRoleId) {
    $copies = @(Get-IpListOrStop "roles?`$select=roleid,isinherited,_businessunitid_value&`$filter=_parentrootroleid_value eq $RootRoleId" "the business-unit copies of the role $RootRoleId")
    if (-not @($copies | Where-Object { ([string]$_.roleid).ToLower() -eq $RootRoleId })) {
        $root = Get-DvOrNull "roles($RootRoleId)?`$select=roleid,isinherited,_businessunitid_value"
        if ($root) { $copies = @($root) + $copies }
    }
    return $copies
}
# The users holding any copy of the role directly (a team holding it is Test-RoleCopies' check).
function Get-IpRoleUserHolder([string]$RootRoleId) {
    @(foreach ($c in @(Get-IpRoleCopy $RootRoleId)) {
            $copyId = ([string]$c.roleid).ToLower()
            foreach ($u in @(Get-IpListOrStop "roles($copyId)/systemuserroles_association?`$select=systemuserid,fullname,_businessunitid_value" "the holders of the role $copyId")) {
                [pscustomobject]@{ Id = ([string]$u.systemuserid).ToLower(); Name = [string]$u.fullname; CopyUnit = ([string]$c._businessunitid_value).ToLower() }
            }
        })
}

# F1-1: the IP owner team exists in the IP top unit (the unit holding the members' team) and in no other unit.
function Test-IpOwnerTeamUnit([string]$TopUnitId) {
    # Owner teams only (uac-r2 pass 1): an access team or a default team of the same name is not the IP owner team, as the resolver reads it.
    $list = Get-IpList "teams?`$select=teamid,name,teamtype,isdefault,_businessunitid_value&`$filter=name eq '$($IpOwnerTeamName -replace "'", "''")' and teamtype eq 0 and isdefault eq false" "the owner teams named '$IpOwnerTeamName'"
    if (-not $list) { return }
    $teams = @($list.Rows)
    $here = @($teams | Where-Object { ([string]$_._businessunitid_value).ToLower() -eq $TopUnitId })
    foreach ($t in @($teams | Where-Object { ([string]$_._businessunitid_value).ToLower() -ne $TopUnitId })) {
        Report 'FAIL' "IP owner team '$IpOwnerTeamName' ($(([string]$t.teamid).ToLower())) is in business unit $(([string]$t._businessunitid_value).ToLower()), not the IP top unit $TopUnitId that holds '$IpTeamName'; R1 provisions it there only (design §2, F1-1)"
    }
    if ($here.Count -eq 0) { Report 'FAIL' "no IP owner team '$IpOwnerTeamName' in the IP top unit $TopUnitId (run Set-CustomerOwnerTeams.ps1 for that unit; design §6 step 2)" }
    elseif ($here.Count -gt 1) { Report 'FAIL' "$($here.Count) teams named '$IpOwnerTeamName' in the IP top unit $TopUnitId; the resolver refuses an ambiguous team" }
    else { Report 'OK' "IP owner team '$IpOwnerTeamName' is in the IP top unit only" }
}

# F1-1: every member of the members' team is homed in the IP top unit's subtree. Below the top unit is a warning; outside it (another
# top unit, the root, Secure Record, a unit that cannot be walked) fails. Returns the member ids for the administrator check.
function Test-IpMemberHome([string]$TeamId, [string]$TopUnitId, [object[]]$Units) {
    $members = @(Get-IpListOrStop "teams($TeamId)/teammembership_association?`$select=systemuserid,fullname,_businessunitid_value" "the members of the team '$IpTeamName'")
    $outside = 0
    foreach ($m in $members) {
        $homeUnit = ([string]$m._businessunitid_value).ToLower()
        if ($homeUnit -eq $TopUnitId) { continue }
        $walk = Get-IpBusinessUnitAncestry -Units $Units -BusinessUnitId $homeUnit
        if ($walk.Complete -and $TopUnitId -in @($walk.Ancestors)) {
            Report 'WARN' "'$IpTeamName' member '$($m.fullname)' is homed in business unit $homeUnit below the IP top unit: they read every IP row, but in R1 their family and inventor creates refuse (design Q6)"
        }
        else { $outside++; Report 'FAIL' "'$IpTeamName' member '$($m.fullname)' is homed in business unit $homeUnit, outside the IP top unit's subtree (design §3, F1-1)" }
    }
    if ($outside -eq 0) { Report 'OK' "every '$IpTeamName' member ($($members.Count)) is homed in the IP top unit's subtree" }
    return @($members | ForEach-Object { ([string]$_.systemuserid).ToLower() })
}

# F1-2: every direct IP Administrator holder is a member of the members' team, and nobody holds IP User directly; both across every copy.
function Test-IpRoleHolder([string[]]$MemberIds) {
    $admins = @(Get-IpRoleUserHolder $IpAdminRoleId)
    $notMembers = @($admins | Where-Object { $_.Id -notin @($MemberIds) })
    foreach ($h in $notMembers) { Report 'FAIL' "'$($h.Name)' holds '$IpAdministratorRoleName' directly (the copy in business unit $($h.CopyUnit)) but is not a member of '$IpTeamName'; add them to the team (design §3, F1-2)" }
    if ($notMembers.Count -eq 0) { Report 'OK' "every direct '$IpAdministratorRoleName' holder ($($admins.Count), every copy) is a member of '$IpTeamName'" }
    $direct = @(Get-IpRoleUserHolder $IpUserRoleId)
    foreach ($h in $direct) { Report 'FAIL' "'$($h.Name)' holds '$IpUserRoleName' directly (the copy in business unit $($h.CopyUnit)); IP User goes to '$IpTeamName' only (design §3, F1-2)" }
    if ($direct.Count -eq 0) { Report 'OK' "nobody holds '$IpUserRoleName' directly (every copy)" }
}

# §2: isinherited is 1 on the IP User root role and on every copy (K2 and the row census are written for 1). Any other value, or a copy
# that differs from the root, fails and goes to uac-r2. The read is Set-CustomerOwnerTeams.ps1's Get-RoleState, expecting 1 instead of 0.
function Test-IpUserInheritance {
    $copies = @(Get-IpRoleCopy $IpUserRoleId)
    $root = @($copies | Where-Object { ([string]$_.roleid).ToLower() -eq $IpUserRoleId }) | Select-Object -First 1
    if (-not $root) { Report 'FAIL' "'$IpUserRoleName' root role ($IpUserRoleId) not found: isinherited cannot be checked"; return }
    $rootValue = "$($root.isinherited)"
    $bad = 0
    if ($rootValue -ne '1') { $bad++; Report 'FAIL' "'$IpUserRoleName' isinherited is $rootValue on the root role, expected 1 (design §2; to uac-r2)" }
    foreach ($c in @($copies | Where-Object { ([string]$_.roleid).ToLower() -ne $IpUserRoleId })) {
        $v = "$($c.isinherited)"
        if ($v -ne '1' -or $v -ne $rootValue) { $bad++; Report 'FAIL' "'$IpUserRoleName' copy in business unit $(([string]$c._businessunitid_value).ToLower()) has isinherited $v (root $rootValue), expected 1 (design §2; to uac-r2)" }
    }
    if ($bad -eq 0) { Report 'OK' "'$IpUserRoleName' isinherited is 1 on the root role and its $($copies.Count - 1) copies" }
}

# §5: the IP row census. Rows of the IP tables owned by anything other than an IP owner team or the Secure Record Owners team. A count
# above zero is an escalation: it goes to uac-r2 before 047, and the BFF is not deployed until it is resolved (K2 for user-owned rows).
function Test-IpRowOwnerCensus {
    $allowed = @()
    foreach ($n in $IpOwnerTeamName, $SecureOwnerTeamName) {
        # Owner teams only (uac-r2 pass 1): a same-named access or default team never makes its rows "allowed".
        $list = Get-IpList "teams?`$select=teamid&`$filter=name eq '$($n -replace "'", "''")' and teamtype eq 0 and isdefault eq false" "the owner teams named '$n'"
        if (-not $list) { return }
        $allowed += @($list.Rows | ForEach-Object { ([string]$_.teamid).ToLower() })
    }
    $filter = if ($allowed.Count) { '&$filter=' + (($allowed | ForEach-Object { "_ownerid_value ne $_" }) -join ' and ') } else { '' }
    $total = 0; $unread = 0
    foreach ($t in $IpOwnerTables) {
        $script:Step = "reading the row owners of $t"
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=EntitySetName,PrimaryIdAttribute"
        if (-not $e) { Report 'NOT YET' "IP row census: $t does not exist in this environment"; continue }
        $list = Get-IpList "$($e.EntitySetName)?`$select=$($e.PrimaryIdAttribute),_ownerid_value$filter" "the row owners of $t"
        if (-not $list) { $unread++; continue }
        $rows = @($list.Rows)
        if ($rows.Count) {
            $total += $rows.Count
            $owners = @($rows | ForEach-Object { ([string]$_._ownerid_value).ToLower() } | Sort-Object -Unique)
            Report 'FAIL' "ESCALATION (design §5; to uac-r2 before 047, no BFF deploy until resolved): $($rows.Count) $t row(s) owned by something other than '$IpOwnerTeamName' or '$SecureOwnerTeamName' (owner(s): $($owners -join ', '))"
        }
    }
    if ($total -eq 0 -and $unread -eq 0) { Report 'OK' "IP row census: no row of the $($IpOwnerTables.Count) IP tables is owned by anything other than '$IpOwnerTeamName' or '$SecureOwnerTeamName'" }
}

function Test-IpOwnerAccess {
    Write-Host '  -- IP owner team, members and role holders (task 038)' -ForegroundColor White
    $script:Step = 'checking the IP owner team, members and role holders'
    $read = Invoke-IpCheck { @{ Teams = @(Get-IpTeams) } }
    if ($read) {
        $found = @($read.Teams)
        if ($found.Count -ne 1) { Report 'FAIL' "IP owner team placement, member homes and administrator membership cannot be checked: $($found.Count) team(s) named '$IpTeamName' (exactly one decides the IP top unit)" }
        else {
            $topUnitId = ([string]$found[0]._businessunitid_value).ToLower()
            $teamId = ([string]$found[0].teamid).ToLower()
            Test-IpOwnerTeamUnit $topUnitId
            Invoke-IpCheck {
                $memberIds = @(Test-IpMemberHome -TeamId $teamId -TopUnitId $topUnitId -Units @(Get-AllBusinessUnits))
                Test-IpRoleHolder $memberIds
            }
        }
    }
    Invoke-IpCheck { Test-IpUserInheritance }
    Test-IpRowOwnerCensus
}

# ── Verify ───────────────────────────────────────────────────────────────────────────────────────────────────────
$AttrType = @{ Str = 'String'; Memo = 'Memo'; Date = 'DateTime'; DateTime = 'DateTime'; Int = 'Integer'; Decimal = 'Decimal'; Bool = 'Boolean'; Local = 'Picklist'; Lookup = 'Lookup' }

function Read-TableChecks($t) {
    $table = $t.Name
    Write-Host "  -- $table" -ForegroundColor White
    $script:Step = "checking table $table"
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute,IsAuditEnabled" -Retries 2
    if (-not $ent) { Report 'MISSING' "table $table"; return $null }
    if ($ent.OwnershipType -ne 'UserOwned') { Report 'FAIL' "$table is $($ent.OwnershipType), expected UserOwned" } else { Report 'OK' "table $table (UserOwned, primary name $($ent.PrimaryNameAttribute))" }
    foreach ($c in $t.Columns) {
        $script:Step = "checking $table.$($c.N)"
        $a = Get-Attr $table $c.N 'LogicalName,AttributeType,MetadataId,RequiredLevel'
        if (-not $a) { Report 'MISSING' "$table.$($c.N) ($($c.K))"; continue }
        if ("$($a.AttributeType)" -ne $AttrType[$c.K]) { Report 'FAIL' "$table.$($c.N) is $($a.AttributeType), expected $($AttrType[$c.K])"; continue }
        $extra = ''
        if ($c.K -eq 'Lookup') {
            $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
            if (-not $lk -or @($lk.Targets) -notcontains $c.Target) { Report 'FAIL' "$table.$($c.N) targets [$(@($lk.Targets) -join ',')], expected $($c.Target)"; continue }
            $extra = " -> $($c.Target)"
            if ($c.Req -eq 'SystemRequired' -and $a.RequiredLevel.Value -ne 'SystemRequired') { Report 'FAIL' "$table.$($c.N) is '$($a.RequiredLevel.Value)', expected SystemRequired"; continue }
            if ($c.N -eq 'sprk_contactid' -and $table -eq $Inventor -and $a.RequiredLevel.Value -notin 'None') { Report 'FAIL' "$table.sprk_contactid is required ('$($a.RequiredLevel.Value)'); an inventor is not a contact (design 5.6)"; continue }
        }
        elseif ($c.K -eq 'Local') {
            $have = @(Get-PicklistLabels $table $c.N)
            if ($have.Count -ne $c.Labels.Count -or @($have | Where-Object { $_ -notin $c.Labels }).Count -gt 0) { Report 'FAIL' "$table.$($c.N) options are [$($have -join ', ')], expected [$($c.Labels -join ', ')]"; continue }
            $extra = " ($($have.Count) options)"
        }
        Report 'OK' "$table.$($c.N) ($($c.K)$extra)"
    }
    return $ent
}

function Read-Checks {
    $script:Gaps.Clear(); $script:Pending.Clear()
    $ents = @{}
    foreach ($t in $Tables) { $ents[$t.Name] = Read-TableChecks $t }
    if ($script:Gaps | Where-Object { $_ -like 'table *' }) { return }

    Write-Host '  -- relationships' -ForegroundColor White
    $gapsBefore = $script:Gaps.Count
    foreach ($t in $Tables) {
        foreach ($c in @($t.Columns | Where-Object { $_.K -eq 'Lookup' -and $_.Delete -eq 'Restrict' })) {
            $script:Step = "checking the delete behaviour of $($t.Name).$($c.N)"
            $gap = Get-LookupDeleteGap $t.Name $c.N 'Restrict'
            if ($gap) { Report 'FAIL' $gap }
        }
    }
    if ($script:Gaps.Count -eq $gapsBefore) { Report 'INFO' 'relationship delete behaviours match the specification (Restrict on inventor, family, right and the stamp)' }

    Write-Host '  -- alternate keys' -ForegroundColor White
    foreach ($t in $Tables) {
        $script:Step = "checking the alternate keys of $($t.Name)"
        $keys = Get-Keys $t.Name
        foreach ($want in $t.Keys) {
            $k = $keys | Where-Object { $_.SchemaName -eq $want.Schema } | Select-Object -First 1
            if (-not $k) { Report 'MISSING' "key $($want.Schema)"; continue }
            if ((@($k.KeyAttributes | Sort-Object) -join ',') -ne (@($want.Attrs | Sort-Object) -join ',')) { Report 'FAIL' "key $($want.Schema) is on [$(@($k.KeyAttributes) -join ', ')], expected [$($want.Attrs -join ', ')]"; continue }
            if ($k.EntityKeyIndexStatus -ne 'Active') { Report 'FAIL' "key $($want.Schema) index is $($k.EntityKeyIndexStatus), expected Active"; continue }
            Report 'OK' "key $($want.Schema) on ($($want.Attrs -join ' + ')), index Active"
        }
    }

    Write-Host '  -- landing columns and the family stamp' -ForegroundColor White
    foreach ($t in $Tables) {
        foreach ($n in 'sprk_sourcesystem', 'sprk_sourceid', 'sprk_sourceetag', 'sprk_sourceasof') {
            if (-not (@($t.Columns | Where-Object { $_.N -eq $n }))) { Report 'FAIL' "$($t.Name) specification lacks $n" }
        }
    }
    foreach ($n in $Link, $Ownership) {
        foreach ($col in 'sprk_inheritedfromfamily', 'sprk_regardingipfamily') {
            $script:Step = "checking $n.$col"
            if (Get-Attr $n $col) { Report 'OK' "$n carries $col (inherited-from-family flag / family stamp)" } else { Report 'MISSING' "$n.$col" }
        }
    }

    Write-Host '  -- column security (NFR-04)' -ForegroundColor White
    $script:Step = "checking the profile '$ProfileName'"
    $prof = Get-DvOrNull "fieldsecurityprofiles($ProfileId)?`$select=fieldsecurityprofileid,name" -Retries 1
    if (-not $prof) { Report 'MISSING' "field security profile '$ProfileName' ($ProfileId)" }
    elseif ($prof.name -ne $ProfileName) { Report 'FAIL' "profile $ProfileId is named '$($prof.name)', expected '$ProfileName'" }
    else { Report 'OK' "field security profile '$ProfileName' ($ProfileId)" }
    $specSecured = @(foreach ($t in $Tables) { foreach ($c in $t.Columns) { if ($c.Sec) { "$($t.Name).$($c.N)" } } })
    $wantSecured = @($SecuredColumns | ForEach-Object { "$($_.Table).$($_.Column)" })
    if ((@($specSecured | Sort-Object) -join ',') -ne (@($wantSecured | Sort-Object) -join ',')) { Report 'FAIL' "the column specification marks [$($specSecured -join ', ')] as secured; the secured list is [$($wantSecured -join ', ')]" }
    foreach ($s in $SecuredColumns) {
        $script:Step = "checking the column security of $($s.Table).$($s.Column)"
        $a = Test-ColumnSecured $s.Table $s.Column
        if (-not $a) { Report 'FAIL' "the column security of $($s.Table).$($s.Column) could not be read"; continue }
        if ($a.IsSecured -ne $true) { Report 'FAIL' "$($s.Table).$($s.Column) is NOT column-secured" ; continue }
        if ($prof) {
            Invoke-IpCheck {
                $p = Get-FieldPermission $ProfileId $s.Table $s.Column
                if (-not $p) { Report 'MISSING' "permission of '$ProfileName' on $($s.Table).$($s.Column)" }
                elseif ($p.canread -eq 4 -and $p.cancreate -eq 4 -and $p.canupdate -eq 4) { Report 'OK' "$($s.Table).$($s.Column) is secured; '$ProfileName' has read, create and update" }
                else { Report 'FAIL' "'$ProfileName' on $($s.Table).$($s.Column) is read=$($p.canread) create=$($p.cancreate) update=$($p.canupdate), expected 4/4/4" }
            }
        }
        # Every OTHER profile that can read or write the column (the platform System Administrator profile is excused).
        $grants = Get-IpList "fieldpermissions?`$select=canread,cancreate,canupdate&`$expand=fieldsecurityprofileid(`$select=fieldsecurityprofileid,name)&`$filter=entityname eq '$($s.Table)' and attributelogicalname eq '$($s.Column)'" "the profiles that grant $($s.Table).$($s.Column)"
        if (-not $grants) { continue }
        $others = @($grants.Rows |
            Where-Object { $_.fieldsecurityprofileid.fieldsecurityprofileid.ToString().ToLowerInvariant() -notin @($SystemAdminProfileId, $ProfileId) })
        foreach ($o in $others) { Report 'FAIL' "profile '$($o.fieldsecurityprofileid.name)' also grants $($s.Table).$($s.Column); only '$ProfileName' (and System Administrator) may" }
    }
    if ($prof) {
        $script:Step = "checking the members of the profile '$ProfileName'"
        $grants = Get-IpList "fieldpermissions?`$select=entityname,attributelogicalname&`$filter=_fieldsecurityprofileid_value eq $ProfileId" "the permissions of '$ProfileName'"
        if ($grants) {
            $stray = @($grants.Rows | Where-Object { "$($_.entityname).$($_.attributelogicalname)" -notin $wantSecured })
            foreach ($r in $stray) { Report 'FAIL' "'$ProfileName' also grants $($r.entityname).$($r.attributelogicalname); it may hold the six inventor columns only" }
        }
        $users = Get-IpList "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association?`$select=fullname,applicationid" "the user members of '$ProfileName'"
        $teams = Get-IpList "fieldsecurityprofiles($ProfileId)/teamprofiles_association?`$select=name" "the team members of '$ProfileName'"
        if ($users -and $teams) { Report 'INFO' "'$ProfileName' members: $(@($users.Rows).Count) user(s), $(@($teams.Rows).Count) team(s)" }
    }
    $script:Step = "checking the team '$IpTeamName' and the profile members"
    Test-IpTeamAndProfile
    Test-IpOwnerAccess

    Write-Host '  -- onboarding lookup' -ForegroundColor White
    $script:Step = "checking table $ImportBatchTable"
    $ib = Get-DvOrNull "EntityDefinitions(LogicalName='$ImportBatchTable')?`$select=LogicalName" -Retries 1
    if (-not $ib) { Report 'DEFERRED' "$ImportBatchTable does not exist in this environment: sprk_importbatchid not added (notes/defer-issues.md; later column-only change)" }
    else {
        foreach ($t in $Tables) {
            $script:Step = "checking $($t.Name).sprk_importbatchid"
            if (-not (Get-Attr $t.Name 'sprk_importbatchid')) { Report 'MISSING' "$($t.Name).sprk_importbatchid (onboarding's $ImportBatchTable exists)"; continue }
            $gap = Get-LookupDeleteGap $t.Name 'sprk_importbatchid' 'Restrict'
            if ($gap) { Report 'FAIL' $gap } else { Report 'OK' "$($t.Name).sprk_importbatchid (delete Restrict)" }
        }
    }

    Write-Host '  -- negative checks (no plugin)' -ForegroundColor White
    foreach ($t in $Tables) { Test-IpPluginSteps $t.Name }

    Write-Host '  -- roles' -ForegroundColor White
    if (-not $IpUserRoleName -or -not $IpAdministratorRoleName) {
        Report 'PENDING' 'IP User and IP Administrator roles: the role names are an owner decision (spec says "IP User" / "IP Administrator"; every other Spaarke role is named "Spaarke ..."). Pass -IpUserRoleName and -IpAdministratorRoleName to check them'
    }
    else {
        $script:Step = "checking the role '$IpUserRoleName'"
        Invoke-IpCheck { Sync-Role $IpUserRoleId $IpUserRoleName $false '' $false }
        $script:Step = "checking the role '$IpAdministratorRoleName'"
        Invoke-IpCheck { Sync-Role $IpAdminRoleId $IpAdministratorRoleName $true '' $false }
    }

    Write-Host '  -- solution membership' -ForegroundColor White
    $script:Step = 'checking the solution membership'
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Get-IpList "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'" "the solution $SolutionUniqueName"
    if (-not $sol) { return }
    if (@($sol.Rows).Count -eq 0) { Report 'FAIL' "solution $SolutionUniqueName not found"; return }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.Rows[0].solutionid
    foreach ($t in $Tables) {
        $script:Step = "checking the solution membership of $($t.Name)"
        $e = $ents[$t.Name]
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $e.MetadataId)) { Report 'FAIL' "table $($t.Name) is not in $SolutionUniqueName"; continue }
        $outside = @()
        foreach ($c in $t.Columns) {
            $a = Get-Attr $t.Name $c.N 'LogicalName,MetadataId'
            if ($a -and -not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $e.MetadataId)) { $outside += $c.N }
        }
        if ($outside.Count -gt 0) { Report 'FAIL' "$($t.Name): not in ${SolutionUniqueName}: $($outside -join ', ')" } else { Report 'OK' "$($t.Name) and all its columns ship in $SolutionUniqueName" }
    }
    if ($prof) { if (Test-DvInSolution -Membership $membership -ComponentId $ProfileId) { Report 'OK' "profile '$ProfileName' ships in $SolutionUniqueName" } else { Report 'FAIL' "profile '$ProfileName' is not in $SolutionUniqueName" } }
    foreach ($rid in @(@{ Id = $IpUserRoleId; N = $IpUserRoleName }, @{ Id = $IpAdminRoleId; N = $IpAdministratorRoleName })) {
        if (-not $rid.N) { continue } # no name was given: PENDING above
        $script:Step = "checking the solution membership of the role '$($rid.N)'"
        if (-not (Get-DvOrNull "roles($($rid.Id))?`$select=roleid" -Retries 0)) { Report 'FAIL' "role '$($rid.N)' could not be read; its solution membership is not shown" }
        else {
            if (Test-DvInSolution -Membership $membership -ComponentId $rid.Id) { Report 'OK' "role '$($rid.N)' ships in $SolutionUniqueName" } else { Report 'FAIL' "role '$($rid.N)' is not in $SolutionUniqueName" }
        }
    }
}

# ── Probe ────────────────────────────────────────────────────────────────────────────────────────────────────────
function Invoke-Probe {
    $sets = @{}
    foreach ($t in @($Family, $Inventor, $Link, $Ownership)) {
        $script:Step = "-Probe: reading $t"
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=EntitySetName" -Retries 2
        if (-not $e) { throw "$t does not exist yet; run -Apply first." }
        $sets[$t] = $e.EntitySetName
        $n = (Invoke-Dv "$($e.EntitySetName)?`$select=createdon&`$top=1&`$count=true").'@odata.count'
        if ($null -eq $n) { throw "the number of rows of $($e.EntitySetName) was not returned; -Probe only runs on a table that is shown to be empty." }
        if ($n -gt 0) { throw "$($e.EntitySetName) already holds rows; -Probe only runs on an empty table so it can delete what it wrote." }
    }
    $script:Step = '-Probe: reading the option set sprk_iptype'
    $patent = (Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options | Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Patent' } | Select-Object -First 1
    $created = [System.Collections.Generic.List[string]]::new()
    $results = [System.Collections.Generic.List[string]]::new()
    $failed = $false
    function Add-Row([string]$Table, $Body) {
        $script:Step = "-Probe: writing a test row in $Table"
        $r = Invoke-Dv -Path $sets[$Table] -Method POST -Body $Body -ExtraHeaders @{ Prefer = 'return=representation' } -NoRetry
        $id = $r."${Table}id"; $created.Add("$Table|$($sets[$Table])($id)")
        if (-not $id) { throw "the write of a test row in $Table returned no id" }
        return $id
    }
    # Returns the refusal's own message, which the checks read; $script:Refusal is what is printed of it, $script:RefusalStatus its HTTP status.
    function Test-Refused([scriptblock]$Action) { try { & $Action | Out-Null; return $null } catch { $script:Refusal = Get-DvFailure $_; $script:RefusalStatus = $_.Exception.Data['Status']; return $_.Exception.Message } }
    try {
        $fam = Add-Row $Family @{ sprk_name = 'IP014 PROBE family'; sprk_iptype = $patent.Value }
        $inv = Add-Row $Inventor @{ sprk_name = 'IP014 PROBE inventor'; sprk_nationality = 'ZZ'; sprk_residence = 'ZZ'; sprk_mailingaddress = 'probe address'; sprk_employeeid = 'PROBE-1'; sprk_sourcesystem = 'probe'; sprk_sourceid = 'inv-1' }
        $script:Step = "-Probe: reading back the test row of $Inventor"
        $back = Invoke-Dv "$($sets[$Inventor])($inv)?`$select=sprk_nationality,sprk_residence,sprk_mailingaddress,sprk_employeeid"
        if ($back.sprk_nationality -eq 'ZZ' -and $back.sprk_employeeid -eq 'PROBE-1') { $results.Add('PASS  an administrator wrote and read the four secured inventor columns') } else { $failed = $true; $results.Add('FAIL  the administrator did not read the secured inventor columns back') }
        $dup = Test-Refused { Add-Row $Inventor @{ sprk_name = 'IP014 PROBE inventor dup'; sprk_sourcesystem = 'probe'; sprk_sourceid = 'inv-1' } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dup) { $results.Add('PASS  a second inventor with the same source system and id was refused') } else { $failed = $true; $results.Add("FAIL  a duplicate inventor source key was not refused (message: $(if ($dup) { $script:Refusal }))") }
        $lnk = Add-Row $Link @{ sprk_name = 'IP014 PROBE link'; 'sprk_InventorId@odata.bind' = "/$($sets[$Inventor])($inv)"; 'sprk_FamilyId@odata.bind' = "/$($sets[$Family])($fam)"
            'sprk_RegardingIPFamily@odata.bind' = "/$($sets[$Family])($fam)"; sprk_sortorder = 1; sprk_asfiledaddress = 'probe'; sprk_asfilednationality = 'ZZ'; sprk_inheritedfromfamily = $true; sprk_sharepercent = 50; sprk_sourcesystem = 'probe'; sprk_sourceid = 'lnk-1' }
        $results.Add('PASS  an inventor link on a family with order, share, as-filed values and the inherited flag was written')
        $dup = Test-Refused { Add-Row $Link @{ sprk_name = 'IP014 PROBE link dup'; 'sprk_InventorId@odata.bind' = "/$($sets[$Inventor])($inv)"; sprk_sourcesystem = 'probe'; sprk_sourceid = 'lnk-1' } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dup) { $results.Add('PASS  a second inventor link with the same source system and id was refused') } else { $failed = $true; $results.Add("FAIL  a duplicate link source key was not refused (message: $(if ($dup) { $script:Refusal }))") }
        $own = Add-Row $Ownership @{ sprk_name = 'IP014 PROBE ownership'; 'sprk_FamilyId@odata.bind' = "/$($sets[$Family])($fam)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($sets[$Family])($fam)"; sprk_fromdate = '2026-01-01'; sprk_inheritedfromfamily = $false; sprk_sourcesystem = 'probe'; sprk_sourceid = 'own-1' }
        $results.Add('PASS  an ownership row on a family with a from date was written (organisation and contact are both optional columns; the BFF enforces exactly one)')
        $dup = Test-Refused { Add-Row $Ownership @{ sprk_name = 'IP014 PROBE ownership dup'; sprk_sourcesystem = 'probe'; sprk_sourceid = 'own-1' } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dup) { $results.Add('PASS  a second ownership row with the same source system and id was refused') } else { $failed = $true; $results.Add("FAIL  a duplicate ownership source key was not refused (message: $(if ($dup) { $script:Refusal }))") }
        $noInv = Test-Refused { Add-Row $Link @{ sprk_name = 'IP014 PROBE link no inventor'; 'sprk_FamilyId@odata.bind' = "/$($sets[$Family])($fam)" } }
        # The platform refuses a missing required value with HTTP 400; a failure of any other kind shows nothing about the column.
        if ($noInv -and $script:RefusalStatus -eq 400) { $results.Add('PASS  an inventor link without an inventor was refused (SystemRequired)') }
        elseif ($noInv) { $failed = $true; $results.Add("FAIL  an inventor link without an inventor was not shown to be refused (message: $script:Refusal)") }
        else { $failed = $true; $results.Add('FAIL  an inventor link without an inventor was accepted') }
    }
    catch { $failed = $true; $results.Add("FAIL  probe stopped: $(Get-DvFailure $_ $script:Step)") }
    finally {
        # Children first (Restrict), then inventors, then the family.
        $order = @{ $Link = 0; $Ownership = 0; $Inventor = 1; $Family = 2 }
        foreach ($ref in @($created | Sort-Object { $order[($_ -split '\|')[0]] })) {
            try { Invoke-Dv -Path (($ref -split '\|')[1]) -Method DELETE -NoRetry | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete test row $ref : $(Get-DvFailure $_)") }
        }
        $notGone = @($created | Where-Object { -not (Test-IpRowGone (($_ -split '\|')[1])) }).Count
        if ($notGone -eq 0) { $results.Add("PASS  every test row this probe wrote ($($created.Count)) was deleted and reads as gone") }
        else { $failed = $true; $results.Add("FAIL  $notGone test row(s) are not shown to be gone after cleanup") }
        foreach ($t in @($Family, $Inventor, $Link, $Ownership)) {
            $script:Step = "-Probe: counting the rows left in $t"
            $left = (Invoke-Dv "$($sets[$t])?`$select=createdon&`$top=1&`$count=true").'@odata.count'
            if ($null -eq $left) { $failed = $true; $results.Add("FAIL  the number of rows left in $($sets[$t]) was not returned") }
            elseif ($left -ne 0) { $failed = $true; $results.Add("FAIL  $($sets[$t]) still holds $left row(s) after cleanup") } else { $results.Add("PASS  $($sets[$t]) is empty again") }
        }
    }
    Write-Host ''; Write-Host 'Probe results' -ForegroundColor Cyan
    $results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } else { 'Green' }) }
    if ($failed) { Write-Host 'PROBE FAIL' -ForegroundColor Red; exit 1 }
    Write-Host 'PROBE PASS: the three tables accept rows, the source key refuses a duplicate on each, and the inventor link requires an inventor.' -ForegroundColor Green
}

# ── Mask check (NFR-04: a member reads the secured columns, a non-member does not) ───────────────────────────────
function Invoke-MaskCheck {
    $script:Step = "-MaskCheck: reading $Inventor"
    $set = (Get-DvOrNull "EntityDefinitions(LogicalName='$Inventor')?`$select=EntitySetName" -Retries 2).EntitySetName
    if (-not $set) { throw "$Inventor does not exist yet; run -Apply first." }
    $n = (Invoke-Dv "${set}?`$select=createdon&`$top=1&`$count=true").'@odata.count'
    if ($null -eq $n) { throw "the number of rows of $set was not returned; -MaskCheck only runs on a table that is shown to be empty." }
    if ($n -gt 0) { throw "$set already holds rows; -MaskCheck only runs on an empty table so it can delete what it wrote." }
    $script:Step = "-MaskCheck: reading the team '$IpTeamName' and the users"
    $teams = @(Get-IpTeams)
    if ($teams.Count -ne 1) { throw "Team '$IpTeamName' not found; run -ApplyRoles first." }
    $me = ([string](Invoke-Dv 'WhoAmI').UserId).ToLower()
    $meRoles = @(Get-IpListOrStop "systemusers($me)/systemuserroles_association?`$select=name" "the signed-in user's roles" | ForEach-Object { $_.name })
    $meInTeam = @(Get-IpListOrStop "teams($($teams[0].teamid))/teammembership_association?`$select=systemuserid" "the members of the team '$IpTeamName'" | Where-Object { ([string]$_.systemuserid).ToLower() -eq $me }).Count -gt 0
    $non = @(Get-IpListOrStop "systemusers?`$select=systemuserid,fullname&`$filter=internalemailaddress eq '$NonMemberUserEmail' and isdisabled eq false" "the non-member user") | Select-Object -First 1
    $results = [System.Collections.Generic.List[string]]::new(); $failed = $false; $id = $null
    try {
        $script:Step = "-MaskCheck: writing the test row in $Inventor"
        $r = Invoke-Dv -Path $set -Method POST -Body @{ sprk_name = 'IP014 MASK CHECK'; sprk_nationality = 'ZZ'; sprk_residence = 'ZZ'; sprk_mailingaddress = 'mask check'; sprk_employeeid = 'MASK-1' } -ExtraHeaders @{ Prefer = 'return=representation' } -NoRetry
        $id = $r.sprk_ipinventorid
        if (-not $id) { throw "the write of the test row in $Inventor returned no id" }
        # 1. A team member (the signed-in operator).
        $script:Step = "-MaskCheck: reading the test row of $Inventor"
        $m = Invoke-Dv "$set($id)?`$select=sprk_name,sprk_nationality,sprk_residence,sprk_mailingaddress,sprk_employeeid"
        $vals = @($m.sprk_nationality, $m.sprk_residence, $m.sprk_mailingaddress, $m.sprk_employeeid)
        if (@($vals | Where-Object { $_ }).Count -eq 4 -and $meInTeam) { $results.Add("PASS  the signed-in user (member of '$IpTeamName') reads all four secured inventor columns") }
        else { $failed = $true; $results.Add("FAIL  the signed-in user (in team: $meInTeam) reads $(@($vals | Where-Object { $_ }).Count) of 4 secured values") }
        if ($meRoles -contains 'System Administrator') { $results.Add('NOTE  the signed-in user is a System Administrator, who reads every column by platform rule: the member read proves the team and profile wiring (checked by -Verify), not the masking itself') }
        # 2. A non-member (an existing non-admin user; none is created).
        if (-not $non) { $failed = $true; $results.Add("FAIL  no enabled user $NonMemberUserEmail in this environment: the non-member read was not run; name another with -NonMemberUserEmail") }
        else {
            $script:Step = "-MaskCheck: reading the non-member's roles and team membership"
            $nonRoles = @(Get-IpListOrStop "systemusers($($non.systemuserid))/systemuserroles_association?`$select=name" "the non-member's roles" | ForEach-Object { $_.name })
            $nonInTeam = @(Get-IpListOrStop "teams($($teams[0].teamid))/teammembership_association?`$select=systemuserid" "the members of the team '$IpTeamName'" | Where-Object { $_.systemuserid -eq $non.systemuserid }).Count -gt 0
            if ($nonInTeam -or $nonRoles -contains 'System Administrator') { throw "$NonMemberUserEmail is a team member or a System Administrator; pick another non-member with -NonMemberUserEmail." }
            # A refused or an empty read counts only when the same header is shown to act as the non-member.
            $script:Step = '-MaskCheck: the control read (WhoAmI) as the non-member'
            $who = Invoke-Dv -Path 'WhoAmI' -ExtraHeaders @{ MSCRMCallerID = "$($non.systemuserid)" } -NoRetry
            if ([string]$who.UserId -ne [string]$non.systemuserid) { throw "The control read (WhoAmI) as the non-member did not return the non-member's id; the read of the test row is not judged." }
            $denied = $null; $row = $null
            $script:Step = "-MaskCheck: reading the test row of $Inventor as the non-member"
            # Only a refusal (403) says that the row can't be read; any other failure stops the check.
            try { $row = Invoke-Dv -Path "$set($id)?`$select=sprk_nationality,sprk_residence,sprk_mailingaddress,sprk_employeeid" -ExtraHeaders @{ MSCRMCallerID = "$($non.systemuserid)" } -NoRetry }
            catch { if ($_.Exception.Data['Status'] -ne 403) { throw }; $denied = Get-DvFailure $_ }
            if ($denied) { $results.Add("PASS  non-member $($non.fullname) (roles: $($nonRoles -join ', '); no IP role, not in the team) cannot read the row at all: $denied") }
            elseif ([string]$row.sprk_ipinventorid -ne [string]$id) { $failed = $true; $results.Add("FAIL  the read of the test row as non-member $($non.fullname) did not return that row") }
            elseif (@($row.sprk_nationality, $row.sprk_residence, $row.sprk_mailingaddress, $row.sprk_employeeid | Where-Object { $_ }).Count -eq 0) { $results.Add("PASS  non-member $($non.fullname) reads the four secured columns as empty") }
            else { $failed = $true; $results.Add("FAIL  non-member $($non.fullname) read a secured value") }
            $results.Add("NOTE  a non-member holding the IP User role directly (table read without the profile, which would read EMPTY, not 403) cannot be tested without assigning a role to a test user, which this task does not do")
        }
    }
    catch { $failed = $true; $results.Add("FAIL  mask check stopped: $(Get-DvFailure $_ $script:Step)") }
    finally {
        if ($id) {
            try { Invoke-Dv -Path "$set($id)" -Method DELETE -NoRetry | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete the test row of ${Inventor}: $(Get-DvFailure $_)") }
            if (Test-IpRowGone "$set($id)") { $results.Add('PASS  the test row was deleted and reads as gone') } else { $failed = $true; $results.Add('FAIL  the test row is not shown to be gone after cleanup') }
        }
        $script:Step = "-MaskCheck: counting the rows left in $Inventor"
        $left = (Invoke-Dv "${set}?`$select=createdon&`$top=1&`$count=true").'@odata.count'
        if ($null -eq $left) { $failed = $true; $results.Add("FAIL  the number of rows left in $set was not returned") }
        elseif ($left -ne 0) { $failed = $true; $results.Add("FAIL  $set still holds $left row(s)") } else { $results.Add("PASS  $set is empty again") }
    }
    Write-Host ''; Write-Host 'Mask check results' -ForegroundColor Cyan
    $results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } elseif ($_ -like 'NOTE*') { 'Gray' } else { 'Green' }) }
    if ($failed) { Write-Host 'MASK CHECK FAIL' -ForegroundColor Red; exit 1 }
    Write-Host 'MASK CHECK PASS' -ForegroundColor Green
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
# Where the run is, for the message of a failed call.
$Step = 'reading Dataverse'
try {
    if ($Probe) { Invoke-Probe; exit 0 }
    if ($MaskCheck) { Invoke-MaskCheck; exit 0 }

    if ($ApplyRoles) {
        Write-Host ''; Write-Host 'Roles' -ForegroundColor Cyan
        $Step = "the role '$IpUserRoleName'"
        Sync-Role $IpUserRoleId $IpUserRoleName $false 'IP User (spaarke-ip-module-r1 task 014, FR-27): create, read, write, append and append-to on the IP record tables (Deep, as Spaarke Core User holds on sprk_matter; no create on sprk_iprenewal, task 063), read on the IP reference tables. People get it by joining the owner team Spaarke IP Users; never on a default team.' $true
        $Step = "the role '$IpAdministratorRoleName'"
        Sync-Role $IpAdminRoleId $IpAdministratorRoleName $true 'IP Administrator (spaarke-ip-module-r1 task 014, FR-27): the privileges IP User holds; the BFF enforces what an administrator may change (task 027). Assign to users directly, never to a team, and add each holder to the team Spaarke IP Users.' $true
        Write-Host ''; Write-Host 'Team and profile membership' -ForegroundColor Cyan
        $Step = "the team '$IpTeamName' and the members of the profile '$ProfileName'"
        Sync-IpTeam $true
        # Solution membership of the roles (type 20).
        $Step = 'the solution membership of the roles'
        . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
        $api = "$EnvironmentUrl/api/data/v9.2"
        $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
        $sol = @(Get-IpListOrStop "solutions?`$select=solutionid&`$filter=uniquename eq '$SolutionUniqueName'" "the solution $SolutionUniqueName")
        $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol[0].solutionid
        foreach ($rid in $IpUserRoleId, $IpAdminRoleId) {
            if (Test-DvInSolution -Membership $membership -ComponentId $rid) { continue }
            Invoke-Dv -Path 'AddSolutionComponent' -Method POST -Body @{ ComponentId = $rid; ComponentType = 20; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
            $State.Changed.Add("role $rid in $SolutionUniqueName"); Write-Host "  CHANGED  role $rid added to $SolutionUniqueName" -ForegroundColor Green
        }
        if ($script:Gaps.Count -gt 0) { Write-Host ''; Write-Host "FAIL ($($script:Gaps.Count)):" -ForegroundColor Red; $script:Gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }; exit 1 }
    }
    elseif (-not $Verify) {
        Write-Host ''; Write-Host '1. Tables' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            $Step = "table $($t.Name)"
            Add-Table -Table $t.Name -Display $t.Display -Plural $t.Plural -Description $t.Desc -PrimaryColumn 'sprk_name' -PrimaryDisplay $t.PrimaryDisplay `
                -PrimaryDescription $t.Primary -PrimaryLength 400 -Ownership UserOwned -PrimarySchema 'sprk_name'
            Set-PrimaryNameLength -Table $t.Name -Column 'sprk_name' -Wanted 400
            Set-PrimaryNameRequired -Table $t.Name -Column 'sprk_name'
            Set-TableAudit $t.Name
        }

        Write-Host ''; Write-Host '2. Columns and lookups' -ForegroundColor Cyan
        # Inventor first (the link looks it up); every table exists before its columns, so no lookup target is missing.
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            Set-EbEntity $t.Name
            foreach ($c in $t.Columns) { $Step = "column $($t.Name).$($c.N)"; Add-SpecColumn $t.Name $c }
            $Step = "column $($t.Name).sprk_importbatchid"
            if (Test-TableKnown $ImportBatchTable) {
                Add-Lookup -Column 'sprk_importbatchid' -SchemaName 'sprk_ImportBatchId' -RelSchema "sprk_importbatch_$($t.Name)_importbatchid" -Target $ImportBatchTable `
                    -Display 'Import Batch' -Description 'Landing contract: the onboarding import batch that created the record.' -MenuBehavior DoNotDisplay -DeleteBehavior 'Restrict' -EnforceDelete
            }
            else { Write-Host "  DEFERRED $($t.Name).sprk_importbatchid: $ImportBatchTable does not exist yet (notes/defer-issues.md)" -ForegroundColor DarkYellow }
        }

        Write-Host ''; Write-Host '3. Alternate keys' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            foreach ($k in $t.Keys) { $Step = "alternate key $($k.Schema) of $($t.Name)"; Add-AlternateKey -Table $t.Name -Schema $k.Schema -Display $k.Display -Attributes $k.Attrs }
        }

        Write-Host ''; Write-Host '4. Column security and the profile' -ForegroundColor Cyan
        Add-FieldSecurity

        Write-Host ''; Write-Host '5. Publish' -ForegroundColor Cyan
        if ($DryRun) { Write-Host '  dry run: publish skipped' -ForegroundColor Cyan }
        elseif (($State.Created.Count + $State.Changed.Count) -eq 0) { Write-Host '  nothing changed - no publish' -ForegroundColor Yellow }
        else {
            $Step = "publishing $(($Tables | ForEach-Object { $_.Name }) -join ', ')"
            $entities = ($Tables | ForEach-Object { "<entity>$($_.Name)</entity>" }) -join ''
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities>$entities</entities></importexportxml>" } | Out-Null
            Write-Host '  customizations published' -ForegroundColor Green
        }
    }

    if ($Apply -or $Verify) {
        Write-Host ''; Write-Host 'Checks' -ForegroundColor Cyan
        Read-Checks
        if ($script:Gaps.Count -gt 0) {
            Write-Host ''; Write-Host "FAIL ($($script:Gaps.Count)):" -ForegroundColor Red
            $script:Gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
            exit 1
        }
        Write-Host ''
        Write-Host "PASS: every column, key, secured column and the profile of $Inventor, $Link and $Ownership is present." -ForegroundColor Green
        if ($script:Pending.Count -gt 0) { Write-Host "PENDING ($($script:Pending.Count)): owner decisions still open:" -ForegroundColor DarkYellow; $script:Pending | ForEach-Object { Write-Host "  - $_" -ForegroundColor DarkYellow } }
    }
}
catch [EscalationException] {
    Write-Host ''; Write-Host "ESCALATION - STOPPED, nothing further was changed: $(Get-DvFailure $_)" -ForegroundColor Red; exit 2
}
catch {
    Write-Host ''; Write-Host "ERROR: $(Get-DvFailure $_ $Step)" -ForegroundColor Red
    if ($Apply) {
        if ($_.Exception.Message -match '(?i)alternate key|EntityKey|/Keys') { Write-Host 'ESCALATION: Dataverse refused or failed a key; do not change the key design. Report to the owner.' -ForegroundColor Red; exit 2 }
        Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red
    }
    exit 1
}

if (-not $Verify) {
    Write-Host ''; Write-Host '================ Summary ================' -ForegroundColor Cyan
    Write-Host ("created : {0}" -f $State.Created.Count)
    Write-Host ("changed : {0}  {1}" -f $State.Changed.Count, ($State.Changed -join ', '))
    Write-Host ("skipped : {0}" -f $State.Skipped.Count)
    if ($State.Deferred.Count -gt 0) { Write-Host ("deferred: {0}  {1}" -f $State.Deferred.Count, ($State.Deferred -join '; ')) -ForegroundColor DarkYellow }
    if ($DryRun) { Write-Host 'DRY RUN: nothing was written. Re-run with -Apply.' -ForegroundColor Cyan }
}
exit 0
