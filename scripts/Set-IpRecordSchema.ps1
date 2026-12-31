<#
.SYNOPSIS
    Creates sprk_ipfamily and sprk_ipright (spaarke-ip-module-r1 task 012: FR-02, FR-09, FR-10, FR-14, FR-15, FR-16, FR-28,
    NFR-03, NFR-05): every column of design 5.2, the one hierarchical self-relationship on the right, a required family
    lookup, the alternate keys and the access / landing / standing-renewal-instruction columns. DRY RUN by default;
    -Apply writes; -Verify checks (read-only, exit 0 / 1); -Probe writes and then deletes a few test rows to prove the keys.

.DESCRIPTION
    Design: projects/spaarke-ip-module-r1/design.md 5.2 (columns), 5.3 (printed and normalised numbers; identity v0.4.2),
    5.5.5 (lifecycle, stage, closed reason, ST.27, office status), 5.6 (organisation lookups with a reference column),
    5.7 (reference number, alias), 8 (filing-plan facts, wizard run key), 9.4 (standing renewal instruction, v0.4.3),
    10.2 (family stamp, access columns), 10.3 (optional matter). Data-model docs: docs/data-model/sprk_ipfamily.md and
    docs/data-model/sprk_ipright.md. Additive and idempotent: every item is check-then-create, a second -Apply reports
    everything as skipped and writes nothing (no publish either). A conflicting existing item stops the run with exit 2.

    Tables (both UserOwned: the family is a core record for access, 10.2; the right is an intermediate record):
      sprk_ipfamily   title or mark (primary name), IP type, first-filing right, earliest priority date, client, optional
                      matter, reference number (display) + normalised reference number (KEY) + alias, renewal scope,
                      standing renewal instruction (5 columns), landing columns + source key, access columns.
      sprk_ipright    family (SystemRequired lookup), parent right (the ONE hierarchical self-relationship), office, IP type,
                      filing type, printed + normalised numbers, DOCDB / INPADOC family ids, dates, lifecycle, stage, closed
                      reason, office status (code, text, date), ST.27 state and stage, mark form, kind of mark, register,
                      entity size, language, claims count, receiving office, ISA, agent / annuity provider / billing party
                      (each with a reference column), optional matter, sprk_regardingipfamily (the family stamp), reference
                      number + normalised (KEY) + alias, renewal scope, identity number (normalised) + identity discriminator,
                      filing-plan facts, wizard member key, standing renewal instruction, landing columns, access columns.
    Alternate keys (normalised columns only; never a printed value, because a slash breaks retrieve and upsert by key):
      sprk_ipright_identity    office + IP type + identity number + identity discriminator   (R-01)
      sprk_ipright_wizardrun   filing batch id + wizard member key                           (R-02)
      sprk_ipright_refnumber / sprk_ipfamily_refnumber   normalised reference number
      sprk_ipright_source / sprk_ipfamily_source         source system + source id            (onboarding landing contract)
    Choices: IP type, lifecycle and ST.27 state / stage bind to the GLOBAL choices task 010 created (sprk_iptype,
    sprk_iplifecycle, sprk_ipst27state, sprk_ipst27stage) and sprk_accesspermission to the existing global choice; this script
    creates only two new global choices (sprk_iprenewalinstruction, sprk_iprenewalscope) because both tables share them.

    What it never creates: a plugin, a plugin-backed Custom API (ADR-002), a column holding an annuity or renewal RULE
    (FR-21; sprk_nextrenewaldate, the standing instruction and the renewal scope are the allowed renewal-named columns, and
    -Verify fails if any other renewal- or annuity-named column appears), a key on a printed number, or a solution ZIP.

    Access columns (sprk_issecure, sprk_accesspermission, sprk_securitybu) are created in the shape sprk_matter has them
    (Yes/No default No; the global choice sprk_accesspermission, default Standard; lookup to businessunit). Field-level
    security on them and the registry entries are task 030 / 014, not this script.

    The onboarding lookup sprk_importbatchid (-> sprk_importbatch) is added to both tables only when onboarding's
    sprk_importbatch table exists in the environment; otherwise it is reported as DEFERRED (a later column-only change).
    Its relationship is Delete = Restrict (a batch with rows cannot be deleted): -Apply also corrects an existing one and
    publishes; -Verify fails on any other value.

    Solution (ADR-027): everything is created under the -SolutionUniqueName header (default SpaarkeMaster). The unpacked
    source sync and the solution version bump are task 046, not this script.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, turn on the audit of the lookups in $AuditedRightColumns, wait for the key indexes, publish, then run the checks.

.PARAMETER Verify
    Read-only check of every column, relationship, key, the negative checks and solution membership. It also reports the audit settings of the
    organisation, sprk_ipright and the columns of $AuditedRightColumns (INFO lines; -Verify changes none of them).

.PARAMETER Probe
    Writes test rows to the (empty) tables, proves the identity key (BASE and UP both written, an equal discriminator refused,
    two null identity numbers both written, retrieve by key), then deletes every test row. Run after -Apply.

.EXAMPLE
    pwsh scripts/Set-IpRecordSchema.ps1               # dry run
    pwsh scripts/Set-IpRecordSchema.ps1 -Apply
    pwsh scripts/Set-IpRecordSchema.ps1 -Verify
    pwsh scripts/Set-IpRecordSchema.ps1 -Probe

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS / PROBE PASS; 1 = VERIFY FAIL, PROBE FAIL or an error;
    2 = escalation (a conflicting existing item, or Dataverse refused a key or the hierarchy; nothing further changed).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Probe
)

$ErrorActionPreference = 'Stop'
if (@($Apply, $Verify, $Probe | Where-Object { $_ }).Count -gt 1) { throw '-Apply, -Verify and -Probe are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply
. (Join-Path $PSScriptRoot 'common/IpSchemaChecks.ps1')
$Family = 'sprk_ipfamily'
$Right = 'sprk_ipright'
$OptionBase = 659490000   # Spaarke publisher option-value prefix 65949 (same as task 010)

# ── Choices ──────────────────────────────────────────────────────────────────────────────────────────────────────
# Global choices this script creates (shared by both tables). The ones it only binds to are listed in $BoundGlobals.
$NewGlobals = @(
    @{ Name = 'sprk_iprenewalinstruction'; Display = 'IP standing renewal instruction'; Labels = @('Pay automatically', 'Ask each time', 'Do not renew', 'Paid by another channel') },
    @{ Name = 'sprk_iprenewalscope'; Display = 'IP renewal scope'; Labels = @('Engine-managed', 'Monitor only', 'Off') }
)
$BoundGlobals = @('sprk_iptype', 'sprk_iplifecycle', 'sprk_ipst27state', 'sprk_ipst27stage', 'sprk_accesspermission')
$AllGlobals = @($NewGlobals | ForEach-Object { $_.Name }) + $BoundGlobals

$MarkFormLabels = @('Word', 'Figurative', 'Combined', '3D shape', 'Colour', 'Sound', 'Motion', 'Multimedia', 'Hologram', 'Position', 'Pattern')
$KindOfMarkLabels = @('Individual', 'Collective', 'Certification')
$EntitySizeLabels = @('Large', 'Small', 'Micro')
$PriorityClaimLabels = @('Priority claimed', 'No priority claimed')

# Renewal-named columns that are NOT rules (FR-21 negative check allows exactly these).
$RenewalAllowed = @(
    'sprk_nextrenewaldate', 'sprk_renewalscope', 'sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod',
    'sprk_renewalservicestartdate', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton',
    'sprk_annuityproviderid', 'sprk_annuityproviderreference'
)
# Printed (display) number columns: never part of a key.
$PrintedColumns = @('sprk_referencenumber', 'sprk_applicationnumber', 'sprk_publicationnumber', 'sprk_registrationnumber', 'sprk_internationalnumber', 'sprk_referencenumberalias')

# ── Column specification (the one list apply, verify and docs read) ──────────────────────────────────────────────
# K: Str | Memo | Date | DateTime | Int | Bool | Global | Local | Lookup
function S([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc) { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc } }
function Dt([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Date'; N = $N; S = $S; D = $D; Desc = $Desc } }
function G([string]$N, [string]$S, [string]$D, [string]$Global, [string]$Desc, [int]$Default = -1, [string]$Req = 'None') { @{ K = 'Global'; N = $N; S = $S; D = $D; Global = $Global; Desc = $Desc; Default = $Default; Req = $Req } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Desc, [string]$Delete = 'RemoveLink', [string]$Menu = 'DoNotDisplay', [string]$Rel = '', [switch]$Hier) { @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Desc = $Desc; Delete = $Delete; Menu = $Menu; Rel = $Rel; Hier = [bool]$Hier } }

function Get-CommonColumns([string]$Table) {
    # Onboarding landing contract, standing renewal instruction (design 9.4), access columns; identical on both tables.
    $t = $Table
    @(
        S 'sprk_sourcesystem' 'sprk_SourceSystem' 'Source System' 50 'Landing contract: the system the record was imported from. Null for records created in Spaarke.'
        S 'sprk_sourceid' 'sprk_SourceId' 'Source Id' 100 'Landing contract: the record id in the source system (URL-safe). Alternate key with Source System.'
        S 'sprk_sourceetag' 'sprk_SourceEtag' 'Source ETag' 100 'Landing contract: the source record version used to skip unchanged rows on re-import.'
        @{ K = 'DateTime'; N = 'sprk_sourceasof'; S = 'sprk_SourceAsOf'; D = 'Source As Of'; Desc = 'Landing contract: the date and time the source data was current.' }
        G 'sprk_renewalinstruction' 'sprk_RenewalInstruction' 'Standing Renewal Instruction' 'sprk_iprenewalinstruction' 'Standing instruction for future renewal periods (design 9.4): pay automatically, ask each time, do not renew, paid by another channel. Resolves right, then parent, then family, then Ask each time.'
        @{ K = 'Int'; N = 'sprk_renewalinstructionfromperiod'; S = 'sprk_RenewalInstructionFromPeriod'; D = 'Instruction Applies From Period'; Min = 1; Max = 200; Desc = 'Optional first period (annuity year or term number) the standing instruction governs; earlier periods fall back to the next level up.' }
        Dt 'sprk_renewalservicestartdate' 'sprk_RenewalServiceStartDate' 'Renewal Service Start Date' 'Optional: periods due before this date are paid by another channel; from it the standing instruction applies (a provider taking over).'
        L 'sprk_renewalinstructionsetby' 'sprk_RenewalInstructionSetBy' 'Instruction Set By' 'systemuser' 'The user who set the standing renewal instruction (audit).' -Rel "sprk_systemuser_${t}_renewalinstructionsetby"
        @{ K = 'DateTime'; N = 'sprk_renewalinstructionseton'; S = 'sprk_RenewalInstructionSetOn'; D = 'Instruction Set On'; Desc = 'When the standing renewal instruction was set (audit).' }
        @{ K = 'Bool'; N = 'sprk_issecure'; S = 'sprk_IsSecure'; D = 'Is Secure'; Desc = 'Secure record flag (access; written by the BFF).' }
        G 'sprk_accesspermission' 'sprk_AccessPermission' 'Access Permission' 'sprk_accesspermission' 'Access permission of a secure record (Standard, Limited, Restricted).' 100000000
        L 'sprk_securitybu' 'sprk_SecurityBU' 'Security Business Unit' 'businessunit' 'Business unit holding the secure record (access).' -Rel "${t}_SecurityBU_businessunit"
    )
}

function Get-FamilyColumns {
    @(
        G 'sprk_iptype' 'sprk_IpType' 'IP Type' 'sprk_iptype' 'Patent, utility model, design, trademark or SPC. Called Family for patents, Mark and Design in the trademark and design areas.' -1 'ApplicationRequired'
        L 'sprk_firstfilingrightid' 'sprk_FirstFilingRightId' 'First Filing Right' $Right 'The first filing of the family (the owner''s "parent" application). Set by the BFF.' -Menu 'DoNotDisplay' -Rel 'sprk_ipright_ipfamily_firstfilingright'
        Dt 'sprk_earliestprioritydate' 'sprk_EarliestPriorityDate' 'Earliest Priority Date' 'Earliest priority date across the family.'
        L 'sprk_clientid' 'sprk_ClientId' 'Client' 'sprk_organization' 'The client organisation; inherited by rights.'
        L 'sprk_matterid' 'sprk_MatterId' 'Matter' 'sprk_matter' 'Optional matter the work is done under (FR-28). Set by hand or by choosing an existing matter; never created automatically in R1.'
        S 'sprk_referencenumber' 'sprk_ReferenceNumber' 'Reference Number' 100 'The firm''s own docket number for the family (design 5.7), as displayed. Never changes automatically.'
        S 'sprk_referencenumbernorm' 'sprk_ReferenceNumberNorm' 'Reference Number (Normalised)' 100 'Normalised copy of the reference number. Alternate key (a slash in the printed number breaks key retrieval). Written by the BFF.'
        S 'sprk_referencenumberalias' 'sprk_ReferenceNumberAlias' 'Reference Number Alias' 500 'Earlier reference numbers kept after an audited renumber, for search and intake matching.'
        G 'sprk_renewalscope' 'sprk_RenewalScope' 'Renewal Scope' 'sprk_iprenewalscope' 'Engine-managed, monitor only or off (administrator scope, rules engine 14.1).'
    ) + (Get-CommonColumns $Family)
}

function Get-RightColumns {
    @(
        L 'sprk_familyid' 'sprk_FamilyId' 'Family' $Family 'The family the right belongs to. Required: every right belongs to exactly one family (FR-09).' -Delete 'Restrict' -Menu 'UseCollectionName' -Rel 'sprk_ipfamily_ipright_family'
        L 'sprk_parentrightid' 'sprk_ParentRightId' 'Parent Right' $Right 'The procedural parent: the one hierarchical self-relationship (PCT to national phase, EP to validation). Every other relation goes in sprk_iprightlink.' -Delete 'Restrict' -Menu 'DoNotDisplay' -Rel 'sprk_ipright_parentright' -Hier
        L 'sprk_officeid' 'sprk_OfficeId' 'Office' 'sprk_countryregion_ref' 'The office the filing, registration or designation is at.' -Delete 'Restrict'
        G 'sprk_iptype' 'sprk_IpType' 'IP Type' 'sprk_iptype' 'Patent, utility model, design, trademark or SPC.' -1 'ApplicationRequired'
        L 'sprk_filingtypeid' 'sprk_FilingTypeId' 'Filing Type' 'sprk_ipfilingtype_ref' 'The one filing type (design 5.5); its row carries the hidden route, filing kind and subtype codes.' -Delete 'Restrict'
        # Numbers (design 5.3): printed as the office prints them, and normalised (the only forms a key may use).
        S 'sprk_applicationnumber' 'sprk_ApplicationNumber' 'Application Number' 100 'Application number as printed by the office.'
        S 'sprk_applicationnumbernorm' 'sprk_ApplicationNumberNorm' 'Application Number (Normalised)' 100 'Normalised application number (upper case letters and digits). Written by the BFF.'
        S 'sprk_publicationnumber' 'sprk_PublicationNumber' 'Publication Number' 100 'Publication number as printed, with kind code.'
        S 'sprk_publicationnumbernorm' 'sprk_PublicationNumberNorm' 'Publication Number (Normalised)' 100 'Normalised publication number without the kind code. Written by the BFF.'
        S 'sprk_publicationkindcode' 'sprk_PublicationKindCode' 'Publication Kind Code' 10 'Kind code of the publication number (A1, B1 ...).'
        S 'sprk_registrationnumber' 'sprk_RegistrationNumber' 'Registration or Patent Number' 100 'Registration or patent number as printed, with kind code.'
        S 'sprk_registrationnumbernorm' 'sprk_RegistrationNumberNorm' 'Registration or Patent Number (Normalised)' 100 'Normalised registration or patent number without the kind code. Written by the BFF.'
        S 'sprk_registrationkindcode' 'sprk_RegistrationKindCode' 'Registration Kind Code' 10 'Kind code of the registration or patent number.'
        S 'sprk_internationalnumber' 'sprk_InternationalNumber' 'International Number' 100 'PCT, Madrid or Hague international number as printed.'
        S 'sprk_internationalnumbernorm' 'sprk_InternationalNumberNorm' 'International Number (Normalised)' 100 'Normalised international number. Written by the BFF.'
        S 'sprk_docdbfamilyid' 'sprk_DocdbFamilyId' 'DOCDB Family Id' 50 'DOCDB simple family id; stored for matching only.'
        S 'sprk_inpadocfamilyid' 'sprk_InpadocFamilyId' 'INPADOC Family Id' 50 'INPADOC family id; stored for matching only.'
        # Identity (design 5.3 v0.4.2, Helios review R-01): written by the BFF on create, never typed.
        S 'sprk_identitynumbernorm' 'sprk_IdentityNumberNorm' 'Identity Number (Normalised)' 100 'The normalised application number, else the normalised international number; null when the right has neither (no enforced identity). BFF-written.'
        S 'sprk_identitydiscriminator' 'sprk_IdentityDiscriminator' 'Identity Discriminator' 20 'Separates rights sharing office, type and number: BASE, UP, C09, D3, R2 (design 5.3). BFF-written on every create; never null, because a null key column switches the key off.'
        # Dates
        Dt 'sprk_filingdate' 'sprk_FilingDate' 'Filing Date' 'Filing date.'
        Dt 'sprk_earliestprioritydate' 'sprk_EarliestPriorityDate' 'Earliest Priority Date' 'Earliest priority date of the right.'
        @{ K = 'Local'; N = 'sprk_priorityclaim'; S = 'sprk_PriorityClaim'; D = 'Priority Claim'; Labels = $PriorityClaimLabels; Desc = 'Whether the right claims an earlier filing date (priority or benefit). Empty means not known. Set on create or import, then changed through the key details.' }
        Dt 'sprk_publicationdate' 'sprk_PublicationDate' 'Publication Date' 'Publication date.'
        Dt 'sprk_grantdate' 'sprk_GrantDate' 'Grant Date' 'Grant date (patents).'
        Dt 'sprk_registrationdate' 'sprk_RegistrationDate' 'Registration Date' 'Registration date (marks and designs).'
        Dt 'sprk_expirydate' 'sprk_ExpiryDate' 'Expiry Date' 'Current-term expiry: the asset date the next renewal anchors on.'
        Dt 'sprk_nextrenewaldate' 'sprk_NextRenewalDate' 'Next Renewal Date' 'Engine output only: written by the BFF from the rules engine CycleSchedule, never by a user.'
        Dt 'sprk_designationdate' 'sprk_DesignationDate' 'Designation Date' 'Madrid or Hague designation date; a subsequent designation carries its later date.'
        # Fact contract 1.4.0 (2026-12-08, task 050 criterion 8): two dates the rules engine's migrated drafts read; no other column holds either.
        Dt 'sprk_allowancedate' 'sprk_AllowanceDate' 'Allowance Date' 'Date the office allowed the application (US notice of allowance, or the equivalent): the date later deadlines such as the issue fee are counted from. Optional.'
        Dt 'sprk_nationalphaseentrydate' 'sprk_NationalPhaseEntryDate' 'National Phase Entry Date' 'Date a PCT application entered the national or regional phase at this office. Optional; set on the national-phase right.'
        # Status (design 5.5.5)
        G 'sprk_lifecycle' 'sprk_Lifecycle' 'Lifecycle' 'sprk_iplifecycle' 'Planned, Pending, In force or Closed. Derived from the stage; written only by the BFF.'
        L 'sprk_stageid' 'sprk_StageId' 'Stage' 'sprk_ipstage_ref' 'The stage (reference data); the lifecycle is derived from it.' -Delete 'Restrict'
        L 'sprk_closedreasonid' 'sprk_ClosedReasonId' 'Closed Reason' 'sprk_ipclosedreason_ref' 'Why the right is closed; required with the closing stage.' -Delete 'Restrict'
        L 'sprk_keychangebyid' 'sprk_KeyChangeById' 'Key Change By' 'systemuser' 'The person whose change of the stage, key details or dates the application wrote; empty for an automatic change or an import.' -Rel "sprk_systemuser_${Right}_keychangebyid"
        S 'sprk_officestatuscode' 'sprk_OfficeStatusCode' 'Office Status Code' 100 'The office''s own status code (e.g. a USPTO application status or an EPO legal-status event code).'
        S 'sprk_officestatustext' 'sprk_OfficeStatusText' 'Office Status Text' 500 'The office''s own status text.'
        Dt 'sprk_officestatusdate' 'sprk_OfficeStatusDate' 'Office Status Date' 'Date of the office status.'
        G 'sprk_st27state' 'sprk_ST27State' 'ST.27 State' 'sprk_ipst27state' 'WIPO ST.27 state, derived from the stage (from the closed reason for a Closed right).'
        G 'sprk_st27stage' 'sprk_ST27Stage' 'ST.27 Stage' 'sprk_ipst27stage' 'WIPO ST.27 stage, derived from the stage.'
        # Type-specific facts
        @{ K = 'Local'; N = 'sprk_markform'; S = 'sprk_MarkForm'; D = 'Mark Form'; Labels = $MarkFormLabels; Desc = 'Form of the mark (trademarks).' }
        @{ K = 'Local'; N = 'sprk_kindofmark'; S = 'sprk_KindOfMark'; D = 'Kind of Mark'; Labels = $KindOfMarkLabels; Desc = 'Individual, collective or certification mark (trademarks).' }
        S 'sprk_register' 'sprk_Register' 'Register' 50 'The register the mark is on, where the office has more than one (e.g. principal or supplemental).'
        @{ K = 'Local'; N = 'sprk_entitysize'; S = 'sprk_EntitySize'; D = 'Entity Size'; Labels = $EntitySizeLabels; Desc = 'Entity size for fee purposes (patents, US).' }
        S 'sprk_languagecode' 'sprk_LanguageCode' 'Language' 10 'ISO 639-1 filing or proceedings language.'
        @{ K = 'Int'; N = 'sprk_claimscount'; S = 'sprk_ClaimsCount'; D = 'Claims Count'; Min = 0; Max = 100000; Desc = 'Number of claims (a number only; claim text is never stored here).' }
        L 'sprk_receivingofficeid' 'sprk_ReceivingOfficeId' 'Receiving Office' 'sprk_countryregion_ref' 'PCT receiving office.' -Delete 'Restrict'
        L 'sprk_isaid' 'sprk_IsaId' 'International Searching Authority' 'sprk_countryregion_ref' 'PCT international searching authority (ISA).' -Delete 'Restrict'
        # Organisations, each with the party's own reference (design 5.6)
        L 'sprk_agentid' 'sprk_AgentId' 'Agent' 'sprk_organization' 'Agent or foreign associate handling the right.'
        S 'sprk_agentreference' 'sprk_AgentReference' 'Agent Reference' 100 'The agent''s reference number for the right.'
        L 'sprk_annuityproviderid' 'sprk_AnnuityProviderId' 'Annuity Provider' 'sprk_organization' 'Annuity or renewal service provider (rules engine provider-managed scope).'
        S 'sprk_annuityproviderreference' 'sprk_AnnuityProviderReference' 'Annuity Provider Reference' 100 'The annuity provider''s reference number for the right.'
        L 'sprk_billingpartyid' 'sprk_BillingPartyId' 'Billing Party' 'sprk_organization' 'Organisation billed for the right''s costs.'
        S 'sprk_billingpartyreference' 'sprk_BillingPartyReference' 'Billing Party Reference' 100 'The billing party''s reference number for the right.'
        L 'sprk_matterid' 'sprk_MatterId' 'Matter' 'sprk_matter' 'Optional matter the work is done under (FR-28).'
        L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): children of the right reach the family in one hop. Written by the BFF; equals the family.' -Delete 'Restrict' -Rel 'sprk_ipfamily_ipright_regardingipfamily'
        # Reference number (design 5.7)
        S 'sprk_referencenumber' 'sprk_ReferenceNumber' 'Reference Number' 100 'The firm''s own docket number for the right (design 5.7), as displayed. Never changes automatically.'
        S 'sprk_referencenumbernorm' 'sprk_ReferenceNumberNorm' 'Reference Number (Normalised)' 100 'Normalised copy of the reference number. Alternate key. Written by the BFF.'
        S 'sprk_referencenumberalias' 'sprk_ReferenceNumberAlias' 'Reference Number Alias' 500 'Earlier reference numbers kept after an audited renumber, for search and intake matching.'
        G 'sprk_renewalscope' 'sprk_RenewalScope' 'Renewal Scope' 'sprk_iprenewalscope' 'Engine-managed, monitor only or off (administrator scope, rules engine 14.1).'
        # Filing-plan facts on Planned rights (design 8, Helios review R-04)
        L 'sprk_approvedbyuserid' 'sprk_ApprovedByUserId' 'Approved To File By (User)' 'systemuser' 'The user who approved filing; at most one of user and contact is set.'
        L 'sprk_approvedbycontactid' 'sprk_ApprovedByContactId' 'Approved To File By (Contact)' 'contact' 'The client contact who approved filing; at most one of user and contact is set.'
        Dt 'sprk_approvedtofileon' 'sprk_ApprovedToFileOn' 'Approved To File On' 'Date filing was approved; stamped when the stage moves to Approved to file.'
        S 'sprk_filingbatchid' 'sprk_FilingBatchId' 'Filing Batch Id' 50 'The wizard run id (filing batch). Null for rights created outside a wizard.'
        Dt 'sprk_targetfilingdate' 'sprk_TargetFilingDate' 'Target Filing Date' 'Target filing date while Planned.'
        S 'sprk_wizardmemberkey' 'sprk_WizardMemberKey' 'Wizard Member Key' 200 'The rest of the wizard run key: parent + purpose + office [+ class or design] [+ ordinal]. With the filing batch id it makes a retry idempotent (design 8).'
    ) + (Get-CommonColumns $Right)
}

# Lookup column names that reference a name more than once in one table must be unique; guard the spec itself.
$Tables = @(
    @{ Name = $Family; Display = 'IP Family'; Plural = 'IP Families'; Desc = 'A group of rights managed together: a patent family, the same mark across countries, the same design across countries. The core record for access (design 5.2, 10.2).'
       Primary = 'IP family title or mark'; Columns = (Get-FamilyColumns)
       Keys = @(
           @{ Schema = 'sprk_ipfamily_refnumber'; Display = 'Family reference number (unique)'; Attrs = @('sprk_referencenumbernorm') }
           @{ Schema = 'sprk_ipfamily_source'; Display = 'Family source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }
       ) }
    @{ Name = $Right; Display = 'IP Right'; Plural = 'IP Rights'; Desc = 'One filing, registration or designation at one office, classified by type, office and filing type (design 5.2, 5.5).'
       Primary = 'IP right title or mark'; Columns = (Get-RightColumns)
       Keys = @(
           @{ Schema = 'sprk_ipright_identity'; Display = 'Right identity (office + type + identity number + discriminator)'; Attrs = @('sprk_officeid', 'sprk_iptype', 'sprk_identitynumbernorm', 'sprk_identitydiscriminator') }
           @{ Schema = 'sprk_ipright_wizardrun'; Display = 'Right wizard run key (filing batch + member key)'; Attrs = @('sprk_filingbatchid', 'sprk_wizardmemberkey') }
           @{ Schema = 'sprk_ipright_refnumber'; Display = 'Right reference number (unique)'; Attrs = @('sprk_referencenumbernorm') }
           @{ Schema = 'sprk_ipright_source'; Display = 'Right source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }
       ) }
)
# The optional onboarding lookup (see .DESCRIPTION): added only when sprk_importbatch exists.
$ImportBatchTable = 'sprk_importbatch'

# ── Local definition builders (the shared module has no Boolean, Integer or global-choice builder) ───────────────
function New-BoolDef([string]$Schema, [string]$Display, [string]$Description) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; DefaultValue = $false
       OptionSet = @{ TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') } } }
}
function New-IntDef([string]$Schema, [string]$Display, [string]$Description, [int]$Min, [int]$Max) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = $Min; MaxValue = $Max }
}
$GlobalIds = @{}
function Get-GlobalChoiceId([string]$Name) {
    if (-not $GlobalIds.ContainsKey($Name)) {
        $g = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$Name')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=MetadataId" -Retries 2
        $GlobalIds[$Name] = if ($g) { $g.MetadataId } else { $null }
    }
    return $GlobalIds[$Name]
}
function New-GlobalPicklistDef($c) {
    $def = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'; SchemaName = $c.S; DisplayName = New-Label $c.D
              Description = New-Label $c.Desc; RequiredLevel = @{ Value = $c.Req } }
    if ($c.Default -ge 0) { $def.DefaultFormValue = $c.Default }
    $id = Get-GlobalChoiceId $c.Global
    if (-not $id) { throw "Global choice $($c.Global) does not exist in $EnvironmentUrl (task 010 / the platform creates it)." }
    $def['GlobalOptionSet@odata.bind'] = "/GlobalOptionSetDefinitions($id)"
    return $def
}

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } elseif ($Probe) { 'PROBE (writes and deletes test rows)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpRecordSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Tables: $Family, $Right   Solution: $SolutionUniqueName"

# The right's lookups whose audit history says who changed its status, its filing approval and its key fields, with the person the application
# names. A new lookup is not audited, so -Apply turns each one on (Set-LookupAudit); the other followed columns are audited as created.
$AuditedRightColumns = @('sprk_keychangebyid', 'sprk_stageid', 'sprk_closedreasonid', 'sprk_approvedbyuserid', 'sprk_approvedbycontactid',
    'sprk_familyid', 'sprk_filingtypeid', 'sprk_officeid', 'sprk_parentrightid')

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -UnqualifiedTallies
$script:Gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } 'INFO' { 'Gray' } 'DEFERRED' { 'DarkYellow' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $Kind, $What) -ForegroundColor $color
    if ($Kind -in 'FAIL', 'MISSING') { $script:Gaps.Add($What) }
}

# ── Apply helpers ────────────────────────────────────────────────────────────────────────────────────────────────
function Add-GlobalChoice($g) {
    $script:Step = "global choice $($g.Name)"
    $have = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$($g.Name)')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Name,Options" -Retries 2
    if ($have) {
        $labels = @($have.Options | ForEach-Object { $_.Label.UserLocalizedLabel.Label })
        if (@($g.Labels | Where-Object { $labels -notcontains $_ }).Count -gt 0) {
            throw [EscalationException]::new("Global choice $($g.Name) exists with options [$($labels -join ', ')] but this task needs [$($g.Labels -join ', ')]. Never edited by script; owner decision needed.")
        }
        $script:State.Skipped.Add("global choice $($g.Name)"); Write-Host "  skipped  global choice $($g.Name) (exists)" -ForegroundColor Yellow
        return
    }
    if ($DryRun) { $script:State.Created.Add("global choice $($g.Name)"); Write-Host "  WOULD CREATE global choice $($g.Name): $($g.Labels -join ' | ')" -ForegroundColor Cyan; return }
    $i = 0
    $options = @($g.Labels | ForEach-Object { @{ Value = $OptionBase + $i; Label = (New-Label $_) }; $i++ })
    Invoke-Dv -Path 'GlobalOptionSetDefinitions' -Method POST -ExtraHeaders $State.SolutionHeader -Body @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.OptionSetMetadata'; Name = $g.Name; DisplayName = (New-Label $g.Display)
        Description = (New-Label "IP module: $($g.Display)"); IsGlobal = $true; OptionSetType = 'Picklist'; Options = $options
    } | Out-Null
    $script:State.Created.Add("global choice $($g.Name)"); Write-Host "  CREATED  global choice $($g.Name)" -ForegroundColor Green
    for ($t = 0; $t -lt 12 -and -not (Get-GlobalChoiceId $g.Name); $t++) { $GlobalIds.Remove($g.Name); Start-Sleep -Seconds 5 }
}

function Set-TableAudit([string]$Table) {
    # Core records are audited like sprk_matter (design 5.6: agent history is through audit). Best effort: a failure is reported, not fatal.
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

# Turns the audit of one lookup on: a read-modify-PUT of the attribute, read back (as Set-LookupAudit in ebilling/Deploy-EbillingSettingsSchema.ps1).
function Set-LookupAudit([string]$Table, [string]$Column) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a -and -not $DryRun) { throw "$Table.$Column was not found (lookup)." }
    if ($a -and $a.IsAuditEnabled.Value -eq $true) { $State.Skipped.Add("$Table.$Column audit"); Write-Host "  skipped  audit on $Column (already enabled)" -ForegroundColor Yellow; return }
    if ($DryRun) { $State.Changed.Add("$Table.$Column audit"); Write-Host "  WOULD ENABLE audit on $Column" -ForegroundColor Cyan; return }
    $a.IsAuditEnabled.Value = $true
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $now = $null
    for ($t = 0; $t -lt 12; $t++) {
        $now = Get-Attr $Table $Column 'LogicalName,IsAuditEnabled'
        if ($now -and $now.IsAuditEnabled.Value -eq $true) { break }
        Start-Sleep -Seconds 5
    }
    if (-not $now -or $now.IsAuditEnabled.Value -ne $true) { throw "$Table.$Column audit is still off after the update." }
    $State.Changed.Add("$Table.$Column audit"); Write-Host "  CHANGED  audit enabled on $Column" -ForegroundColor Green
}

function Add-HierarchicalSelfLookup([string]$Table, [string]$Column, [string]$SchemaName, [string]$RelSchema, [string]$Display, [string]$Description) {
    # The ONE hierarchical self-relationship of the table. Add-Lookup cannot set IsHierarchical, so this builds the body.
    $tally = Format-Tally $Table $Column
    $State.Expect.Add(@{ Table = $Table; Column = $Column; Type = 'Lookup'; Target = $Table })
    $hier = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/OneToManyRelationships?`$filter=IsHierarchical eq true&`$select=SchemaName,ReferencingAttribute" -Retries 2
    $others = @($hier.value | Where-Object { $_.ReferencingAttribute -ne $Column })
    if ($others.Count -gt 0) { throw [EscalationException]::new("$Table already has a hierarchical relationship on '$($others[0].ReferencingAttribute)'; Dataverse allows one per table. Owner decision needed.") }
    $attr = Get-Attr $Table $Column
    if ($attr) {
        if (@($hier.value | Where-Object { $_.ReferencingAttribute -eq $Column }).Count -eq 0) {
            throw [EscalationException]::new("$Table.$Column exists but its relationship is not hierarchical. Owner decision needed.")
        }
        $State.Skipped.Add($tally); Write-Host "  skipped  $Column (exists, hierarchical self lookup)" -ForegroundColor Yellow; return
    }
    if ($DryRun) { $State.Created.Add($tally); Write-Host "  WOULD CREATE $Column (hierarchical self lookup)" -ForegroundColor Cyan; return }
    $rel = @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata'; SchemaName = $RelSchema
        ReferencedEntity = $Table; ReferencedAttribute = "${Table}id"; ReferencingEntity = $Table; IsHierarchical = $true
        AssociatedMenuConfiguration = @{ Behavior = 'DoNotDisplay'; Group = 'Details'; Order = 10000 }
        CascadeConfiguration = @{ Assign = 'NoCascade'; Delete = 'Restrict'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade' }
        Lookup = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.LookupAttributeMetadata'; SchemaName = $SchemaName; DisplayName = (New-Label $Display)
                    Description = (New-Label $Description); RequiredLevel = @{ Value = 'None' } }
    }
    $r = Invoke-DvCreate -Path 'RelationshipDefinitions' -Body $rel -Column $Column -ExpectedType 'Lookup'
    if ($r -eq 'exists') { $State.Skipped.Add($tally); Write-Host "  skipped  $Column (exists, found via create refusal)" -ForegroundColor Yellow; return }
    Wait-AttrVisible $Column
    $State.Created.Add($tally); Write-Host "  CREATED  $Column (hierarchical self lookup)" -ForegroundColor Green
}

function Add-SpecColumn([string]$Table, $c) {
    switch ($c.K) {
        'Str' { Add-Column $c.N (New-StringDef $c.S $c.D $c.Desc $c.Max) 'String' }
        'Memo' { Add-Column $c.N (New-MemoDef $c.S $c.D $c.Desc $c.Max) 'Memo' }
        'Date' { Add-Column $c.N (New-DateOnlyDef $c.S $c.D $c.Desc) 'DateTime' }
        'DateTime' { Add-Column $c.N (New-DateTimeDef $c.S $c.D $c.Desc) 'DateTime' }
        'Int' { Add-Column $c.N (New-IntDef $c.S $c.D $c.Desc $c.Min $c.Max) 'Integer' }
        'Bool' { Add-Column $c.N (New-BoolDef $c.S $c.D $c.Desc) 'Boolean' }
        'Global' {
            if (Get-Attr $Table $c.N) { Add-Column $c.N @{} 'Picklist' }
            elseif ($DryRun -and -not (Get-GlobalChoiceId $c.Global)) { $State.Created.Add((Format-Tally $Table $c.N)); Write-Host "  WOULD CREATE $($c.N) (Picklist -> global $($c.Global), to be created)" -ForegroundColor Cyan }
            else { Add-Column $c.N (New-GlobalPicklistDef $c) 'Picklist' }
        }
        'Local' { Add-LocalChoice -Column $c.N -Schema $c.S -Display $c.D -Description $c.Desc -Labels $c.Labels }
        'Lookup' {
            $rel = if ($c.Rel) { $c.Rel } else { "sprk_$($c.Target)_$($Table)_$($c.N)" }
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior $c.Delete -MenuBehavior $c.Menu
        }
    }
}

# ── Verify helpers ───────────────────────────────────────────────────────────────────────────────────────────────
$AttrType = @{ Str = 'String'; Memo = 'Memo'; Date = 'DateTime'; DateTime = 'DateTime'; Int = 'Integer'; Bool = 'Boolean'; Global = 'Picklist'; Local = 'Picklist'; Lookup = 'Lookup' }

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
        }
        elseif ($c.K -eq 'Global') {
            $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Name,IsGlobal)"
            if (-not $pk.OptionSet.IsGlobal -or $pk.OptionSet.Name -ne $c.Global) { Report 'FAIL' "$table.$($c.N) is not bound to global choice $($c.Global) (found '$($pk.OptionSet.Name)', global=$($pk.OptionSet.IsGlobal))"; continue }
            $extra = " -> global $($c.Global)"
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

# Reports the audit settings that the change history of a right depends on: organisation, table, column. Reads only, and never a gap: a setting
# counts as working after the live check (two changes by one person, then an automatic one), not from this list.
function Read-AuditSettings {
    Write-Host '  -- audit settings (reported, never changed)' -ForegroundColor White
    $script:Step = 'reading the audit settings'
    $org = @((Get-DvOrNull 'organizations?$select=isauditenabled').value)[0]
    $table = Get-DvOrNull "EntityDefinitions(LogicalName='$Right')?`$select=LogicalName,IsAuditEnabled" -Retries 2
    Report 'INFO' "audit: organisation $(if ($null -eq $org.isauditenabled) { 'not read' } elseif ($org.isauditenabled) { 'on' } else { 'off' })"
    Report 'INFO' "audit: table $Right $(if (-not $table) { 'not found' } elseif ($table.IsAuditEnabled.Value) { 'on' } else { 'off' })"
    foreach ($c in $AuditedRightColumns) {
        $a = Get-Attr $Right $c 'LogicalName,IsAuditEnabled'
        Report 'INFO' "audit: column $Right.$c $(if (-not $a) { 'not found' } elseif ($a.IsAuditEnabled.Value) { 'on' } else { 'off' })"
    }
}

function Read-Checks {
    $script:Gaps.Clear()
    # New global choices exist with the expected labels.
    foreach ($g in $NewGlobals) {
        $script:Step = "global choice $($g.Name)"
        $have = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$($g.Name)')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Name,Options" -Retries 2
        if (-not $have) { Report 'MISSING' "global choice $($g.Name)"; continue }
        $labels = @($have.Options | ForEach-Object { $_.Label.UserLocalizedLabel.Label })
        if (@($g.Labels | Where-Object { $labels -notcontains $_ }).Count -gt 0) { Report 'FAIL' "global choice $($g.Name) lacks labels"; continue }
        Report 'OK' "global choice $($g.Name) ($($labels.Count) options)"
    }
    foreach ($n in $BoundGlobals) {
        if (-not (Get-GlobalChoiceId $n)) { Report 'MISSING' "global choice $n (bound by this task)" }
    }

    $ents = @{}
    foreach ($t in $Tables) { $ents[$t.Name] = Read-TableChecks $t }
    if ($script:Gaps | Where-Object { $_ -like 'table *' }) { return }

    Write-Host '  -- relationships' -ForegroundColor White
    # Exactly one hierarchical self-relationship on the right (and none on the family).
    foreach ($t in $Tables) {
        $h = Get-IpList "EntityDefinitions(LogicalName='$($t.Name)')/OneToManyRelationships?`$filter=IsHierarchical eq true&`$select=SchemaName,ReferencingAttribute,ReferencedEntity,ReferencingEntity" "the hierarchical relationships of $($t.Name)"
        if (-not $h) { continue }
        $list = @($h.Rows)
        if ($t.Name -eq $Right) {
            if ($list.Count -ne 1) { Report 'FAIL' "$Right has $($list.Count) hierarchical relationships, expected exactly 1" }
            elseif ($list[0].ReferencingAttribute -ne 'sprk_parentrightid' -or $list[0].ReferencedEntity -ne $Right -or $list[0].ReferencingEntity -ne $Right) { Report 'FAIL' "$Right hierarchical relationship is $($list[0].SchemaName) on $($list[0].ReferencingAttribute), expected a self lookup on sprk_parentrightid" }
            else { Report 'OK' "$Right has exactly one hierarchical self-relationship: $($list[0].SchemaName) (sprk_parentrightid)" }
        }
        elseif ($list.Count -ne 0) { Report 'FAIL' "$($t.Name) has a hierarchical relationship; expected none" }
    }
    # Required family lookup (SystemRequired is enforced on every write).
    $script:Step = "checking $Right.sprk_familyid"
    $fam = Get-Attr $Right 'sprk_familyid' 'LogicalName,RequiredLevel'
    if ($fam -and $fam.RequiredLevel.Value -eq 'SystemRequired') { Report 'OK' "$Right.sprk_familyid is required (SystemRequired)" }
    else { Report 'FAIL' "$Right.sprk_familyid is not SystemRequired (is '$($fam.RequiredLevel.Value)')" }
    $gapsBefore = $script:Gaps.Count
    foreach ($t in $Tables) {
        foreach ($c in @($t.Columns | Where-Object { $_.K -eq 'Lookup' })) {
            if (-not $c.Delete) { continue }
            $script:Step = "checking the delete behaviour of $($t.Name).$($c.N)"
            $gap = Get-LookupDeleteGap $t.Name $c.N $c.Delete
            if ($gap) { Report 'FAIL' $gap }
        }
    }
    if ($script:Gaps.Count -eq $gapsBefore) { Report 'INFO' 'relationship delete behaviours match the specification (Restrict on family, parent, office, filing type, stage, closed reason, receiving office, ISA, stamp; RemoveLink on the other specification lookups)' }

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
        # Negative: no key on a printed number column.
        foreach ($k in $keys) {
            $bad = @($k.KeyAttributes | Where-Object { $_ -in $PrintedColumns })
            if ($bad.Count -gt 0) { Report 'FAIL' "key $($k.SchemaName) uses printed column(s) $($bad -join ', ')" }
        }
    }

    Write-Host '  -- negative checks (no renewal rule column, no plugin)' -ForegroundColor White
    foreach ($t in $Tables) {
        # AttributeOf is set on the platform's virtual companions (<choice>name, <lookup>name, <lookup>yominame): they follow their column.
        $columns = Get-IpList "EntityDefinitions(LogicalName='$($t.Name)')/Attributes?`$select=LogicalName,DisplayName,AttributeOf" "the columns of $($t.Name)"
        if ($columns) {
            $labelled = @($columns.Rows | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf })
            $hits = @($labelled | Where-Object { "$($_.LogicalName) $($_.DisplayName.UserLocalizedLabel.Label)" -match 'renew|annuit' -and $_.LogicalName -notin $RenewalAllowed -and $_.LogicalName -notlike '*_base' })
            if ($hits.Count -gt 0) { Report 'FAIL' "$($t.Name) has renewal- or annuity-named column(s) outside the allowed list: $(($hits | ForEach-Object { $_.LogicalName }) -join ', ') (FR-21)" }
            else { Report 'OK' "$($t.Name): no renewal or annuity rule column (only the allowed standing-instruction, scope and next-renewal-date columns)" }
        }
        Test-IpPluginSteps $t.Name
    }

    Write-Host '  -- onboarding lookup' -ForegroundColor White
    $script:Step = "checking table $ImportBatchTable"
    $ib = Get-DvOrNull "EntityDefinitions(LogicalName='$ImportBatchTable')?`$select=LogicalName" -Retries 1
    if (-not $ib) { Report 'DEFERRED' "$ImportBatchTable does not exist in this environment: sprk_importbatchid not added (record in notes/defer-issues.md; later column-only change)" }
    else {
        foreach ($t in $Tables) {
            if (-not (Get-Attr $t.Name 'sprk_importbatchid')) { Report 'MISSING' "$($t.Name).sprk_importbatchid (onboarding's $ImportBatchTable exists)"; continue }
            $gap = Get-LookupDeleteGap $t.Name 'sprk_importbatchid' 'Restrict'
            if ($gap) { Report 'FAIL' $gap } else { Report 'OK' "$($t.Name).sprk_importbatchid (delete Restrict)" }
        }
    }

    Read-AuditSettings

    Write-Host '  -- solution membership' -ForegroundColor White
    $script:Step = 'checking the solution membership'
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { Report 'FAIL' "solution $SolutionUniqueName not found"; return }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    foreach ($t in $Tables) {
        $e = $ents[$t.Name]
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $e.MetadataId)) { Report 'FAIL' "table $($t.Name) is not in $SolutionUniqueName"; continue }
        $outside = @()
        foreach ($c in $t.Columns) {
            $a = Get-Attr $t.Name $c.N 'LogicalName,MetadataId'
            if ($a -and -not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $e.MetadataId)) { $outside += $c.N }
        }
        if ($outside.Count -gt 0) { Report 'FAIL' "$($t.Name): not in ${SolutionUniqueName}: $($outside -join ', ')" } else { Report 'OK' "$($t.Name) and all its columns ship in $SolutionUniqueName" }
    }
    foreach ($g in $NewGlobals) {
        $id = Get-GlobalChoiceId $g.Name
        if ($id -and -not (Test-DvInSolution -Membership $membership -ComponentId $id)) { Report 'FAIL' "global choice $($g.Name) is not in $SolutionUniqueName" }
    }
}

# ── Probe (proves the keys with real rows, then deletes them) ────────────────────────────────────────────────────
function Invoke-Probe {
    $script:Step = '-Probe: reading the tables'
    $famSet = (Get-DvOrNull "EntityDefinitions(LogicalName='$Family')?`$select=EntitySetName" -Retries 2).EntitySetName
    $rightSet = (Get-DvOrNull "EntityDefinitions(LogicalName='$Right')?`$select=EntitySetName" -Retries 2).EntitySetName
    $officeSet = (Get-DvOrNull "EntityDefinitions(LogicalName='sprk_countryregion_ref')?`$select=EntitySetName" -Retries 2).EntitySetName
    if (-not $famSet -or -not $rightSet) { throw "The IP tables do not exist yet; run -Apply first." }
    foreach ($s in @($famSet, $rightSet)) {
        $n = (Invoke-Dv "${s}?`$select=createdon&`$top=1&`$count=true")
        if ($null -eq $n.'@odata.count') { throw "the number of rows of $s was not returned; -Probe only runs on a table that is shown to be empty." }
        if ($n.'@odata.count' -gt 0) { throw "$s already holds rows; -Probe only runs on an empty table so it can delete what it wrote." }
    }
    $script:Step = '-Probe: reading the office and the option sets'
    $office = @((Invoke-Dv "${officeSet}?`$select=sprk_countryregion_refid&`$filter=sprk_st3code eq 'US'").value)[0]
    if (-not $office) { throw 'The office US (task 011 seed) is not in sprk_countryregion_ref.' }
    $patent = (Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options |
        Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Patent' } | Select-Object -First 1
    $created = [System.Collections.Generic.List[string]]::new()
    $results = [System.Collections.Generic.List[string]]::new()
    $failed = $false
    function Add-ProbeRow([string]$Set, $Body, [string]$Label) {
        $script:Step = "-Probe: writing a test row in $Set"
        $r = Invoke-Dv -Path $Set -Method POST -Body $Body -ExtraHeaders @{ Prefer = 'return=representation' } -NoRetry
        $idCol = if ($Set -eq $famSet) { "${Family}id" } else { "${Right}id" }
        $created.Add("$Set($($r.$idCol))")
        if (-not $r.$idCol) { throw "the write of a test row in $Set returned no id" }
        return $r.$idCol
    }
    # Returns the failed write's own text, which the checks read and never print; $script:RefusalStatus is its HTTP status.
    function Test-Refused([scriptblock]$Action) {
        try { & $Action | Out-Null; return $null } catch { $script:RefusalStatus = $_.Exception.Data['Status']; return $_.Exception.Message }
    }
    try {
        $f = Add-ProbeRow $famSet @{ sprk_name = 'IP012 PROBE family'; sprk_iptype = $patent.Value } 'family'
        $base = @{
            'sprk_FamilyId@odata.bind' = "/$famSet($f)"; 'sprk_OfficeId@odata.bind' = "/$officeSet($($office.sprk_countryregion_refid))"
            sprk_iptype = $patent.Value; sprk_applicationnumber = 'US 17/123,456'; sprk_applicationnumbernorm = '17123456'; sprk_identitynumbernorm = '17123456'
        }
        $a = Add-ProbeRow $rightSet ($base + @{ sprk_name = 'IP012 PROBE base'; sprk_identitydiscriminator = 'BASE' }) 'BASE'
        $results.Add('PASS  right with identity (US, Patent, 17123456, BASE) written')
        $b = Add-ProbeRow $rightSet ($base + @{ sprk_name = 'IP012 PROBE up'; sprk_identitydiscriminator = 'UP' }) 'UP'
        $results.Add('PASS  second right with the same office, type and number but discriminator UP also written')
        $dup = Test-Refused { Add-ProbeRow $rightSet ($base + @{ sprk_name = 'IP012 PROBE dup'; sprk_identitydiscriminator = 'BASE' }) 'BASE2' }
        if (Test-IpKeyRefusal $script:RefusalStatus $dup) { $results.Add("PASS  third right with discriminator BASE again refused ($(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add("FAIL  a duplicate BASE identity was not refused (message: $(if ($dup) { Get-IpStatusText $script:RefusalStatus }))") }
        $nullBase = @{ 'sprk_FamilyId@odata.bind' = "/$famSet($f)"; 'sprk_OfficeId@odata.bind' = "/$officeSet($($office.sprk_countryregion_refid))"; sprk_iptype = $patent.Value; sprk_identitydiscriminator = 'BASE' }
        $n1 = Add-ProbeRow $rightSet ($nullBase + @{ sprk_name = 'IP012 PROBE null 1' }) 'null1'
        $n2 = Add-ProbeRow $rightSet ($nullBase + @{ sprk_name = 'IP012 PROBE null 2' }) 'null2'
        $results.Add('PASS  two rights with a null identity number both written (the key does not apply)')
        # Retrieve by the identity key; the lookup part of the key is spelled differently by Dataverse versions, so each form is tried.
        $oid = $office.sprk_countryregion_refid
        $forms = @(
            "sprk_officeid=$oid,sprk_iptype=$($patent.Value),sprk_identitynumbernorm='17123456',sprk_identitydiscriminator='BASE'",
            "_sprk_officeid_value=$oid,sprk_iptype=$($patent.Value),sprk_identitynumbernorm='17123456',sprk_identitydiscriminator='BASE'",
            "sprk_OfficeId=$oid,sprk_iptype=$($patent.Value),sprk_identitynumbernorm='17123456',sprk_identitydiscriminator='BASE'"
        )
        $got = $null; $usedForm = $null; $errs = @()
        foreach ($form in $forms) {
            try { $got = Invoke-Dv -Path "$rightSet($form)?`$select=sprk_applicationnumber,sprk_identitydiscriminator" -NoRetry; $usedForm = $form; break } catch { $errs += "[$($form -replace $oid, '<office id>')] $(Get-IpStatusText $_.Exception.Data['Status'])" }
        }
        if ($got -and $got.sprk_applicationnumber -eq 'US 17/123,456') { $results.Add("PASS  retrieve by the identity key returned the right printed 'US 17/123,456' (key form: $($usedForm -replace $oid, '<office id>'))") }
        else { $failed = $true; $results.Add("FAIL  retrieve by the identity key did not work. Tried: $($errs -join ' | ')") }
        # Dataverse refuses a retrieve by a column that is no key with HTTP 400 or 404; a failure of any other kind shows nothing about the keys.
        $byPrinted = Test-Refused { Invoke-Dv -Path "$rightSet(sprk_applicationnumber='US 17/123,456')?`$select=sprk_name" -NoRetry }
        if ($byPrinted -and $script:RefusalStatus -in 400, 404) { $results.Add('INFO  a retrieve by the PRINTED number as a key is not possible (no key exists on it), as designed') }
        elseif ($byPrinted) { $failed = $true; $results.Add("FAIL  a retrieve by the PRINTED number as a key was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a retrieve by the PRINTED number as a key was answered; no key may exist on it') }
    }
    catch { $failed = $true; $results.Add("FAIL  probe stopped: $(Get-DvFailure $_ $script:Step)") }
    finally {
        # Rights first (Restrict), then the family.
        foreach ($ref in @($created | Sort-Object { if ($_ -like "$famSet*") { 1 } else { 0 } })) {
            try { Invoke-Dv -Path $ref -Method DELETE -NoRetry | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete test row $ref : $(Get-DvFailure $_)") }
        }
        $notGone = @($created | Where-Object { -not (Test-IpRowGone $_) }).Count
        if ($notGone -eq 0) { $results.Add("PASS  every test row this probe wrote ($($created.Count)) was deleted and reads as gone") }
        else { $failed = $true; $results.Add("FAIL  $notGone test row(s) are not shown to be gone after cleanup") }
        foreach ($s in @($famSet, $rightSet)) {
            $script:Step = "-Probe: counting the rows left in $s"
            $left = (Invoke-Dv "${s}?`$select=createdon&`$top=1&`$count=true").'@odata.count'
            if ($null -eq $left) { $failed = $true; $results.Add("FAIL  the number of rows left in $s was not returned") }
            elseif ($left -ne 0) { $failed = $true; $results.Add("FAIL  $s still holds $left row(s) after cleanup") } else { $results.Add("PASS  $s is empty again") }
        }
    }
    Write-Host ''
    Write-Host 'Probe results' -ForegroundColor Cyan
    $results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } elseif ($_ -like 'INFO*') { 'Gray' } else { 'Green' }) }
    if ($failed) { Write-Host 'PROBE FAIL' -ForegroundColor Red; exit 1 }
    Write-Host 'PROBE PASS: the identity key, the null-number rule and retrieve by key behave as designed.' -ForegroundColor Green
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
# Where the run is, for the message of a failed call.
$Step = 'reading Dataverse'
try {
    if ($Probe) { Invoke-Probe; exit 0 }

    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Global choices' -ForegroundColor Cyan
        foreach ($g in $NewGlobals) { Add-GlobalChoice $g }
        foreach ($n in $BoundGlobals) {
            $Step = "global choice $n"
            if (Get-GlobalChoiceId $n) { Write-Host "  bound    global choice $n exists" -ForegroundColor Yellow }
            else { throw "Global choice $n does not exist in $EnvironmentUrl; it is created by task 010 or the platform and is never created here." }
        }

        Write-Host ''
        Write-Host '2. Tables' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            $Step = "table $($t.Name)"
            Add-Table -Table $t.Name -Display $t.Display -Plural $t.Plural -Description $t.Desc -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' `
                -PrimaryDescription $t.Primary -PrimaryLength 400 -Ownership UserOwned -PrimarySchema 'sprk_name'
            Set-PrimaryNameLength -Table $t.Name -Column 'sprk_name' -Wanted 400
            Set-PrimaryNameRequired -Table $t.Name -Column 'sprk_name'
            Set-TableAudit $t.Name
        }

        Write-Host ''
        Write-Host '3. Columns and lookups' -ForegroundColor Cyan
        # Both tables exist before any cross-table lookup (family -> right, right -> family) is created.
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            Set-EbEntity $t.Name
            # The hierarchical parent lookup is created below by Add-HierarchicalSelfLookup (a plain Add-Lookup would make it non-hierarchical,
            # and a relationship cannot be made hierarchical afterwards: first -Apply on 2026-12-08 hit this; fixed here).
            foreach ($c in $t.Columns) { if (-not $c.Hier) { $Step = "column $($t.Name).$($c.N)"; Add-SpecColumn $t.Name $c } }
            if ($t.Name -eq $Right) {
                $Step = "column $Right.sprk_parentrightid"
                Add-HierarchicalSelfLookup -Table $Right -Column 'sprk_parentrightid' -SchemaName 'sprk_ParentRightId' -RelSchema 'sprk_ipright_parentright' `
                    -Display 'Parent Right' -Description 'The procedural parent: the one hierarchical self-relationship (PCT to national phase, EP to validation). Every other relation goes in sprk_iprightlink.'
                $Step = "column $Right.sprk_familyid"
                Set-LookupRequiredLevel -Table $Right -Column 'sprk_familyid' -Level 'SystemRequired'
                foreach ($c in $AuditedRightColumns) { $Step = "audit on $Right.$c"; Set-LookupAudit $Right $c }
            }
            if ($t.Name -eq $Family -or $t.Name -eq $Right) {
                $Step = "column $($t.Name).sprk_importbatchid"
                if (Test-TableKnown $ImportBatchTable) {
                    Add-Lookup -Column 'sprk_importbatchid' -SchemaName 'sprk_ImportBatchId' -RelSchema "sprk_importbatch_$($t.Name)_importbatchid" -Target $ImportBatchTable `
                        -Display 'Import Batch' -Description 'Landing contract: the onboarding import batch that created the record.' -MenuBehavior DoNotDisplay -DeleteBehavior 'Restrict' -EnforceDelete
                }
                else { Write-Host "  DEFERRED $($t.Name).sprk_importbatchid: $ImportBatchTable does not exist yet (record in notes/defer-issues.md)" -ForegroundColor DarkYellow }
            }
        }

        Write-Host ''
        Write-Host '4. Alternate keys' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            foreach ($k in $t.Keys) { $Step = "alternate key $($k.Schema) of $($t.Name)"; Add-AlternateKey -Table $t.Name -Schema $k.Schema -Display $k.Display -Attributes $k.Attrs }
        }

        Write-Host ''
        Write-Host '5. Publish' -ForegroundColor Cyan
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
        Write-Host ''
        Write-Host 'Checks' -ForegroundColor Cyan
        Read-Checks
        if ($script:Gaps.Count -gt 0) {
            Write-Host ''
            Write-Host "FAIL ($($script:Gaps.Count)):" -ForegroundColor Red
            $script:Gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
            exit 1
        }
        Write-Host ''
        Write-Host "PASS: every column, relationship and alternate key of $Family and $Right is present and Active." -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $(Get-DvFailure $_)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $(Get-DvFailure $_ $Step)" -ForegroundColor Red
    if ($Apply) {
        # A key Dataverse refuses is an escalation (the key design is not changed by script), not a retryable error.
        if ($_.Exception.Message -match '(?i)alternate key|EntityKey|/Keys|hierarch') { Write-Host 'ESCALATION: Dataverse refused or failed a key; do not change the key design. Report to the owner.' -ForegroundColor Red; exit 2 }
        Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red
    }
    exit 1
}

if (-not $Verify) {
    Write-Host ''
    Write-Host '================ Summary ================' -ForegroundColor Cyan
    Write-Host ("created : {0}" -f $State.Created.Count)
    Write-Host ("changed : {0}  {1}" -f $State.Changed.Count, ($State.Changed -join ', '))
    Write-Host ("skipped : {0}" -f $State.Skipped.Count)
    if ($State.Deferred.Count -gt 0) { Write-Host ("deferred: {0}  {1}" -f $State.Deferred.Count, ($State.Deferred -join '; ')) -ForegroundColor DarkYellow }
    if ($DryRun) { Write-Host 'DRY RUN: nothing was written. Re-run with -Apply.' -ForegroundColor Cyan }
}
exit 0
