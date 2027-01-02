<#
.SYNOPSIS
    Creates sprk_iprenewal (spaarke-ip-module-r1 task 060: FR-21, D-IP-04): one row per renewal period THE ENGINE HAS WRITTEN
    (the next period only), with the right, the period and its dates, the decision, the outcome, the agent confirmation, the
    payer, the money, the pipeline, the basis facts, the engine output reference, the family stamp and the onboarding landing
    columns. DRY RUN by default; -Apply writes; -Verify checks (read-only, exit 0 / 1); -Probe writes and then deletes a few
    test rows to prove the key and the column behaviour; -RemovePeriodKey removes the retired period key (opt-in only);
    -CheckRowIds counts the rows whose id is not the computed one (read-only).

.DESCRIPTION
    Design: projects/spaarke-ip-module-r1/design.md 9.1 to 9.4 (the record, who creates it, the standing instruction) and
    notes/ip-fact-contract-v1.md 3.3 (W3: the engine writes the next period only), 3.6 (W5: decision, outcome and pipeline),
    notes/r07-renewal-instruction-proposal.md (the R-07 fields). Data-model doc: docs/data-model/sprk_iprenewal.md.
    Additive and idempotent: every item is check-then-create; a second -Apply reports everything as skipped and writes
    nothing (no publish either). A conflicting existing item stops the run with exit 2.

    ONLY THE NEXT PERIOD IS A ROW. Later periods are projected by the rules engine on read; they have no row and no
    placeholder column here. This module holds NO renewal or annuity rules: the table has no term length, fee table,
    period count, schedule definition or column for a later period (FR-21). -Verify fails on any rule-, schedule- or
    future-period-named column on sprk_iprenewal, on sprk_ipright and on the office table (sprk_countryregion_ref), and on a
    table whose name says annuity or renewal rule. The two engine OUTPUT REFERENCE columns (the rule key and its version, for
    traceability) are the only rule-named columns allowed; they are text, never rule content.

    Column groups (design 9.2): what (right, design item, classes renewed, period, basis date and kind), when (due date,
    grace-period end, instruction deadline, original due date, manually pinned, due with the grant fee, periods covered),
    decision (decision, who and when, reason; the decision actor can be the standing instruction), outcome (Paid, Paid by
    another channel, Not payable, Abandoned, Cancelled, On hold, Not paid), agent confirmation (value, by, on), payer (kind, reference,
    paid on), money (official fee, service fee, surcharge, estimate or actual, quote and order links, the invoice lookup; the currency is
    the platform's transactioncurrencyid, created with the first money column), pipeline, basis facts (entity size applied,
    claims counted, classes or designs counted), engine output reference, the family stamp sprk_regardingipfamily and the
    landing columns (source system, id, etag, as-of, import batch lookup).

    Alternate key:
      sprk_iprenewal_source       source system + source id              (onboarding landing contract, created while empty)
    Right + design item + period number must NOT be an alternate key: the three columns are to be field-secured, and Dataverse
    does not allow column security on an alternate key column. One row per period comes from the row id, computed from the
    three (IpRenewalRowId.RowIdOf) and written with Create. The design item is optional (a right that renews as a whole
    has none). The retired key sprk_iprenewal_rightperiod is never created; where an environment has it, -RemovePeriodKey
    deletes it and -Verify fails until it is gone.

    What it never creates: a plugin, a plugin-backed Custom API, a rule, schedule or future-period column, a hierarchical
    relationship, a global choice, a second copy of the sprk_iptype / sprk_iplifecycle / ST.27 value sets (this table has no
    such column), or a solution ZIP.

    The onboarding lookup sprk_importbatchid (-> sprk_importbatch) is added only when onboarding's sprk_importbatch table
    exists in the environment; otherwise it is reported as DEFERRED (a later column-only change, notes/defer-issues.md).
    Its relationship is Delete = Restrict (a batch with rows cannot be deleted): -Apply also corrects an existing one and
    publishes; -Verify fails on any other value.

    Solution (ADR-027): everything is created under the -SolutionUniqueName header (default SpaarkeMaster). The unpacked
    source sync and the solution version bump are task 067. The form, subgrid and views are scripts/Deploy-IpMatterManagementUi.ps1.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, wait for the key indexes, publish, then run the checks. With -RemovePeriodKey: delete the retired
    key instead (nothing is created).

.PARAMETER Verify
    Read-only check of every column, relationship, key, the negative checks and solution membership. Fails while the retired
    period key exists. Reports, as information, whether the right, design item and period number columns are field-secured
    (securing them is another script's step).

.PARAMETER RemovePeriodKey
    Its own mode: deletes the alternate key sprk_iprenewal_rightperiod, and nothing else, when the environment has it, then
    publishes the table. A dry run unless -Apply is also passed. Re-runnable: a re-run publishes too, so a run that stopped before
    the publish is completed by running it again. Run it with -Apply only on the owner's go.

.PARAMETER CheckRowIds
    Its own mode, read-only: counts the renewal rows whose id is not the one computed from their right, design item and period
    number (IpRenewalRowId.RowIdOf). Prints counts only. Exit 0 when there are none, else 1.

.PARAMETER Probe
    Writes test rows (a family, rights, a design item and renewal rows), proves the required members, the column types and
    the landing key, then deletes every test row it wrote. Run after -Apply.

.EXAMPLE
    pwsh scripts/Set-IpRenewalSchema.ps1               # dry run
    pwsh scripts/Set-IpRenewalSchema.ps1 -Apply
    pwsh scripts/Set-IpRenewalSchema.ps1 -Verify
    pwsh scripts/Set-IpRenewalSchema.ps1 -Probe
    pwsh scripts/Set-IpRenewalSchema.ps1 -RemovePeriodKey          # dry run of the key removal
    pwsh scripts/Set-IpRenewalSchema.ps1 -RemovePeriodKey -Apply
    pwsh scripts/Set-IpRenewalSchema.ps1 -CheckRowIds

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Needs sprk_ipfamily, sprk_ipright (task 012), sprk_ipdesignitem (task 050) and sprk_invoice (the invoice lookup, task 060b).
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS / PROBE PASS; 1 = VERIFY FAIL, PROBE FAIL or an error;
    2 = escalation (a conflicting existing item, or Dataverse refused a key; nothing further changed).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Probe,
    [switch]$RemovePeriodKey,
    [switch]$CheckRowIds
)

$ErrorActionPreference = 'Stop'
if (@($Apply, $Verify, $Probe | Where-Object { $_ }).Count -gt 1) { throw '-Apply, -Verify and -Probe are separate modes; pass at most one.' }
if ($RemovePeriodKey -and ($Verify -or $Probe)) { throw '-RemovePeriodKey is its own mode: pass it alone (dry run) or with -Apply.' }
if ($CheckRowIds -and ($Apply -or $Verify -or $Probe -or $RemovePeriodKey)) { throw '-CheckRowIds is its own mode: pass it alone.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply
. (Join-Path $PSScriptRoot 'common/IpSchemaChecks.ps1')
$Renewal = 'sprk_iprenewal'
$Right = 'sprk_ipright'
$Family = 'sprk_ipfamily'
$DesignItem = 'sprk_ipdesignitem'
$Invoice = 'sprk_invoice'
$Office = 'sprk_countryregion_ref'
$ImportBatchTable = 'sprk_importbatch'

# The retired alternate key and its members. The members are to be field-secured, which Dataverse does not allow on a key column.
$RetiredPeriodKey = 'sprk_iprenewal_rightperiod'
$PeriodColumns = @('sprk_rightid', 'sprk_designitemid', 'sprk_periodnumber')

# ── FR-21 negative check ────────────────────────────────────────────────────────────────────────────────────────
# A column name or label that says rule, schedule, annuity, cycle, term length, period count, projection or a later period is a
# renewal RULE or a FUTURE-PERIOD column: it belongs to the rules engine, never here. Exactly two engine OUTPUT REFERENCE
# columns (the rule key and its version, plain text, for traceability) are allowed on sprk_iprenewal.
$RuleColumnPattern = 'rule|schedul|annuit|termlength|periodcount|projected|forecast|futur|laterperiod|nextperiod|followingperiod'
$RenewalEngineRefAllowed = @('sprk_engineruleref', 'sprk_engineruleversion')
# On the right, the family and the office, a renewal-named column is a rule unless it is one of the standing-instruction, scope,
# next-date or provider columns of task 012 (the same list as Set-IpRecordSchema.ps1).
$RightRenewalAllowed = @(
    'sprk_nextrenewaldate', 'sprk_renewalscope', 'sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod',
    'sprk_renewalservicestartdate', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton',
    'sprk_annuityproviderid', 'sprk_annuityproviderreference'
)

function Test-RuleColumn {
    # True when the column (logical name + display label) is a renewal rule or a future-period column that must not exist.
    param([string]$LogicalName, [string]$Label, [string[]]$Allowed = @(), [switch]$AlsoRenewalNamed)
    if ($LogicalName -like '*_base') { return $false }
    if ($LogicalName -in $Allowed) { return $false }
    $text = "$LogicalName $Label"
    if ($text -match $RuleColumnPattern) { return $true }
    if ($AlsoRenewalNamed -and $text -match 'renew') { return $true }
    return $false
}

# ── Choices (local to each column; the labels are the contract the BFF and the forms use) ────────────────────────
$BasisKindLabels = @('Filing date', 'Grant date', 'Registration date', 'International registration date', 'Term expiry')
$DecisionLabels = @('Undecided', 'Pay', 'Abandon', 'Hold')
$DecisionActorLabels = @('User', 'Standing instruction')
$OutcomeLabels = @('Paid', 'Paid by another channel', 'Not payable', 'Abandoned', 'Cancelled', 'On hold', 'Not paid')
$PayerKindLabels = @('Provider', 'Agent', 'In-house')
$AmountBasisLabels = @('Estimate', 'Actual')
$PipelineLabels = @('Unprocessed', 'Reminder sent', 'Instructed to pay', 'Instructed to abandon', 'Paid, awaiting receipt', 'Receipt received', 'Closed', 'Abandoned', 'Lapsed')
$EntitySizeLabels = @('Large', 'Small', 'Micro')   # the same set as sprk_ipright.sprk_entitysize (Set-IpRecordSchema.ps1)

# ── Column specification (the one list apply, verify, the doc and the tests read) ────────────────────────────────
# K: Str | Memo | Date | DateTime | Int | Bool | Money | Local | Lookup
function S([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc, [string]$Format = 'Text') { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc; Format = $Format } }
function Dt([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Date'; N = $N; S = $S; D = $D; Desc = $Desc } }
function Dtm([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'DateTime'; N = $N; S = $S; D = $D; Desc = $Desc } }
function I([string]$N, [string]$S, [string]$D, [int]$Min, [int]$Max, [string]$Desc, [string]$Level = 'None') { @{ K = 'Int'; N = $N; S = $S; D = $D; Min = $Min; Max = $Max; Desc = $Desc; Level = $Level } }
function B([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Bool'; N = $N; S = $S; D = $D; Desc = $Desc } }
function M([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Money'; N = $N; S = $S; D = $D; Desc = $Desc } }
function C([string]$N, [string]$S, [string]$D, [string[]]$Labels, [string]$Desc, [int]$Default = -1) { @{ K = 'Local'; N = $N; S = $S; D = $D; Labels = $Labels; Desc = $Desc; Default = $Default } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Desc, [string]$Delete = 'Restrict', [string]$Menu = 'DoNotDisplay', [string]$Rel = '', [string]$Level = 'None') {
    @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Desc = $Desc; Delete = $Delete; Menu = $Menu; Rel = $Rel; Level = $Level }
}

function Get-LandingColumns {
    @(
        S 'sprk_sourcesystem' 'sprk_SourceSystem' 'Source System' 50 'Landing contract: the system the record was imported from. Null for records created in Spaarke.'
        S 'sprk_sourceid' 'sprk_SourceId' 'Source Id' 100 'Landing contract: the record id in the source system (URL-safe). Alternate key with Source System.'
        S 'sprk_sourceetag' 'sprk_SourceEtag' 'Source ETag' 100 'Landing contract: the source record version used to skip unchanged rows on re-import.'
        Dtm 'sprk_sourceasof' 'sprk_SourceAsOf' 'Source As Of' 'Landing contract: the date and time the source data was current.'
    )
}

$RenewalColumns = @(
    # What
    L 'sprk_rightid' 'sprk_RightId' 'Right' $Right 'The right the renewal period belongs to. Required. A right has one row per period.' -Menu 'UseCollectionName' -Rel 'sprk_ipright_iprenewal_right' -Level 'SystemRequired'
    L 'sprk_designitemid' 'sprk_DesignItemId' 'Design Item' $DesignItem 'The design item the renewal is for, where renewal is per design. Empty when the right renews as a whole. A citation, not a parent: the right is the parent.' -Rel 'sprk_ipdesignitem_iprenewal_designitem'
    S 'sprk_classesrenewed' 'sprk_ClassesRenewed' 'Classes Renewed' 200 'Trademarks: the class numbers this renewal covers, as a text list (for example 9, 35, 42). Empty = all classes of the right.'
    I 'sprk_periodnumber' 'sprk_PeriodNumber' 'Period Number' 1 200 'The renewal period: annuity year or renewal term number. Required. Written by the engine through the BFF.' -Level 'SystemRequired'
    Dt 'sprk_basisdate' 'sprk_BasisDate' 'Basis Date' 'The date the period is counted from (see Basis Kind). Written by the engine through the BFF.'
    C 'sprk_basiskind' 'sprk_BasisKind' 'Basis Kind' $BasisKindLabels 'What the basis date is: filing, grant, registration, international registration date, or the expiry of the term (the anchor of the next term).'
    # When
    Dt 'sprk_duedate' 'sprk_DueDate' 'Due Date' 'The date the period is due. Empty while the period is due with the grant fee. Written by the engine through the BFF.'
    Dt 'sprk_graceperiodend' 'sprk_GracePeriodEnd' 'Grace Period End' 'The last day the period can still be paid with a surcharge. Written by the engine through the BFF.'
    Dt 'sprk_instructiondeadline' 'sprk_InstructionDeadline' 'Instruction Deadline' 'The date the client must decide by, before the payer''s cut-off. Written by the engine through the BFF.'
    Dt 'sprk_originalduedate' 'sprk_OriginalDueDate' 'Original Due Date' 'The due date before any recalculation (R-07). Written by the engine through the BFF.'
    B 'sprk_manuallypinned' 'sprk_ManuallyPinned' 'Manually Pinned' 'A user-fixed date the engine does not move (R-07).'
    B 'sprk_duewithgrantfee' 'sprk_DueWithGrantFee' 'Due With Grant Fee' 'The period has no calendar date: it is due with the grant (issue) fee, and the due date stays empty until that Action exists (R-07).'
    I 'sprk_periodscovered' 'sprk_PeriodsCovered' 'Periods Covered' 1 200 'How many periods one payment covers (R-07). One for an ordinary renewal.'
    # Decision
    C 'sprk_decision' 'sprk_Decision' 'Decision' $DecisionLabels 'Pay, abandon, hold or undecided (design 9.2). Recorded only through the BFF decision path (fact contract 3.6, W5).' -Default 100000000
    C 'sprk_decisionactor' 'sprk_DecisionActor' 'Decision Actor' $DecisionActorLabels 'Who decided: a user, or the standing instruction when the instruction decided it (design 9.4).'
    L 'sprk_decidedbyid' 'sprk_DecidedById' 'Decided By' 'systemuser' 'The user who decided. Empty when the standing instruction decided.' -Delete 'RemoveLink' -Rel 'sprk_systemuser_iprenewal_decidedby'
    Dtm 'sprk_decidedon' 'sprk_DecidedOn' 'Decided On' 'When the decision was recorded.'
    @{ K = 'Memo'; N = 'sprk_decisionreason'; S = 'sprk_DecisionReason'; D = 'Decision Reason'; Max = 2000; Desc = 'Why (required for an abandon; the Decision Record holds the entry).' }
    C 'sprk_outcome' 'sprk_Outcome' 'Outcome' $OutcomeLabels 'The outcome of the period (R-07): paid, paid by another channel, not payable, abandoned, cancelled, on hold or not paid. A period is recorded when it is paid, paid by another channel, abandoned or not paid.'
    # Agent confirmation
    S 'sprk_agentconfirmation' 'sprk_AgentConfirmation' 'Agent Confirmation' 200 'The agent''s confirmation (a reference or a value), separate from the client''s instruction (R-07).'
    S 'sprk_agentconfirmedby' 'sprk_AgentConfirmedBy' 'Agent Confirmed By' 100 'The person at the agent who confirmed, as the agent gave it (R-07).'
    Dt 'sprk_agentconfirmedon' 'sprk_AgentConfirmedOn' 'Agent Confirmed On' 'The date the agent confirmed (R-07).'
    # Payer
    C 'sprk_payerkind' 'sprk_PayerKind' 'Payer Kind' $PayerKindLabels 'Who pays the period: the annuity provider, the agent or the firm itself (in-house).'
    S 'sprk_payerreference' 'sprk_PayerReference' 'Payer Reference' 100 'The payer''s reference for this period.'
    Dt 'sprk_paidon' 'sprk_PaidOn' 'Paid On' 'The date the period was paid. Read by the fact contract (renewal.lastPaidOn) and used as the base date of the completion Action.'
    # Money (the currency is the platform's transactioncurrencyid, one per row)
    M 'sprk_officialfee' 'sprk_OfficialFee' 'Official Fee' 'The office''s fee for the period, in the row''s currency.'
    M 'sprk_servicefee' 'sprk_ServiceFee' 'Service Fee' 'The agent or provider service fee for the period, in the row''s currency.'
    M 'sprk_surcharge' 'sprk_Surcharge' 'Surcharge' 'The late-payment surcharge, in the row''s currency.'
    C 'sprk_amountbasis' 'sprk_AmountBasis' 'Amount Basis' $AmountBasisLabels 'Whether the amounts are an estimate or the actual amounts.'
    S 'sprk_quoteurl' 'sprk_QuoteUrl' 'Quote Link' 500 'Link to the payer''s quote for the period.' 'Url'
    S 'sprk_orderurl' 'sprk_OrderUrl' 'Order Link' 500 'Link to the order placed with the payer.' 'Url'
    L 'sprk_invoiceid' 'sprk_InvoiceId' 'Invoice' $Invoice 'The payer''s invoice for the period (owner decision 2026-12-11). Many renewals may share one invoice (a provider''s bulk annuity invoice). A citation, not a parent: the right is the parent; the invoice never files, stamps or owns the renewal. Deleting the invoice clears the link and never deletes or blocks a renewal.' -Delete 'RemoveLink' -Rel 'sprk_invoice_iprenewal_invoice'
    # Pipeline
    C 'sprk_pipeline' 'sprk_Pipeline' 'Pipeline' $PipelineLabels 'Where the period is in the payment pipeline: unprocessed, reminder sent, instructed to pay or abandon, paid awaiting receipt, receipt received, closed, abandoned, lapsed.'
    # Basis facts (as applied when the period was written)
    C 'sprk_entitysizeapplied' 'sprk_EntitySizeApplied' 'Entity Size Applied' $EntitySizeLabels 'The entity size (reduced-fee status) the fee was worked out with. The same set as the right''s entity size.'
    I 'sprk_claimscount' 'sprk_ClaimsCount' 'Claims Counted' 0 100000 'The number of claims the fee was worked out with (a number only; claim text is never stored here).'
    I 'sprk_classordesigncount' 'sprk_ClassOrDesignCount' 'Classes or Designs Counted' 0 1000 'The number of classes or designs the fee was worked out with.'
    # Engine output reference (traceability only: the key and the version of the rule that produced the period, never its content)
    S 'sprk_engineruleref' 'sprk_EngineRuleRef' 'Engine Rule Reference' 100 'Traceability: the key of the engine schedule rule that produced this period. A reference only; the rule itself lives in the rules engine.'
    S 'sprk_engineruleversion' 'sprk_EngineRuleVersion' 'Engine Rule Version' 50 'Traceability: the version (release) of that rule when the period was written.'
    # Office zone (task 064h): the IANA time zone id of the office calendar the engine planned the period on. Same name, type and length (text 64) as sprk_event.sprk_officetimezone (Deploy-RulesEventSchema.ps1). Written only by W3 (from the engine's trusted release data); read by W5 for the office-local lapse date. Writer-only and mapping-protected in the BFF registry; field security is a live step (DEF-40).
    S 'sprk_officetimezone' 'sprk_OfficeTimeZone' 'Office Time Zone' 64 'The IANA time zone id of the office calendar the rules engine planned this period on (for example America/New_York). Written only by the BFF from the engine''s trusted release data; empty when the release has no calendar for the office. Read for the office-local lapse date.'
    # Creator person (task 063): the standard creator-person column (task 146 c1-r1). Every child table the BFF creates as the application
    # carries it (RecordOwnerAssignmentCensusTests). The W3 writer acts for nobody, so it stays empty on every row W3 writes. Created here,
    # unsecured and empty, in this table's solution (the sprk_ipwizardrun precedent); scripts/Set-ChildRecordCreatorPersonSchema.ps1 then
    # secures it (its empty-before-securing gate), grants its profiles and verifies it.
    L 'sprk_createdbyperson' 'sprk_CreatedByPerson' 'Created By (Person)' 'systemuser' 'The PERSON a renewal row was created for. Stamped by the BFF only (field-secured by scripts/Set-ChildRecordCreatorPersonSchema.ps1); empty for a period the rules engine wrote (nobody asked). Provenance only: never read for access (ProvenanceOnlyTables).' -Delete 'RemoveLink' -Rel 'sprk_systemuser_sprk_iprenewal_createdbyperson'
    # Access stamp
    L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): the family of the right. Written by the BFF.' -Rel 'sprk_ipfamily_iprenewal_regardingipfamily'
) + (Get-LandingColumns)

$Tables = @(
    @{ Name = $Renewal; Display = 'IP Renewal'; Plural = 'IP Renewals'; Ownership = 'UserOwned'; PrimaryLen = 400; Primary = 'Renewal title'
       Desc = 'One renewal or annuity period of one right that the rules engine has written (design 9.2, FR-21): the next period only. Later periods are projected by the engine on read and have no row. Holds the decision, outcome, payer, money and pipeline; holds no renewal rule.'
       Columns = $RenewalColumns
       Keys = @(
           @{ Schema = 'sprk_iprenewal_source'; Display = 'Renewal source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }
       ) }
)

# ── Local definition builders ────────────────────────────────────────────────────────────────────────────────────
function New-IntDef([string]$Schema, [string]$Display, [string]$Description, [int]$Min, [int]$Max) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = $Min; MaxValue = $Max }
}
function New-BoolDef([string]$Schema, [string]$Display, [string]$Description) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; DefaultValue = $false
       OptionSet = @{ TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') } } }
}

$ModeText = if ($CheckRowIds) { 'CHECK ROW IDS (read-only)' } elseif ($RemovePeriodKey) { if ($Apply) { 'REMOVE PERIOD KEY' } else { 'REMOVE PERIOD KEY, DRY RUN (read-only; add -Apply to delete)' } } elseif ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } elseif ($Probe) { 'PROBE (writes and deletes test rows)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpRenewalSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Table: $Renewal   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -UnqualifiedTallies
$script:Gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } 'INFO' { 'Gray' } 'DEFERRED' { 'DarkYellow' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $Kind, $What) -ForegroundColor $color
    if ($Kind -in 'FAIL', 'MISSING') { $script:Gaps.Add($What) }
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
        'Str' { Add-Column $c.N (New-StringDef $c.S $c.D $c.Desc $c.Max $c.Format) 'String' }
        'Memo' { Add-Column $c.N (New-MemoDef $c.S $c.D $c.Desc $c.Max) 'Memo' }
        'Date' { Add-Column $c.N (New-DateOnlyDef $c.S $c.D $c.Desc) 'DateTime' }
        'DateTime' { Add-Column $c.N (New-DateTimeDef $c.S $c.D $c.Desc) 'DateTime' }
        'Bool' { Add-Column $c.N (New-BoolDef $c.S $c.D $c.Desc) 'Boolean' }
        'Money' { Add-Column $c.N (New-MoneyDef $c.S $c.D $c.Desc) 'Money' }
        'Int' {
            Add-Column $c.N (New-IntDef $c.S $c.D $c.Desc $c.Min $c.Max) 'Integer'
            if ($c.Level -ne 'None') { Set-IntegerRequiredLevel -Table $Table -Column $c.N -Level $c.Level }
        }
        'Local' { Add-LocalChoice -Column $c.N -Schema $c.S -Display $c.D -Description $c.Desc -Labels $c.Labels -DefaultValue $c.Default }
        'Lookup' {
            $rel = if ($c.Rel) { $c.Rel } else { "sprk_$($c.Target)_$($Table)_$($c.N)" }
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior $c.Delete -MenuBehavior $c.Menu
            if ($c.Level -ne 'None') { Set-LookupRequiredLevel -Table $Table -Column $c.N -Level $c.Level }
        }
    }
}

# ── The retired period key ───────────────────────────────────────────────────────────────────────────────────────
function Get-RetiredPeriodKey { Get-Keys $Renewal | Where-Object { $_.SchemaName -eq $RetiredPeriodKey } | Select-Object -First 1 }

function Remove-RetiredPeriodKey {
    $key = Get-RetiredPeriodKey
    if (-not $key) { $State.Skipped.Add("key $RetiredPeriodKey"); Write-Host "  skipped  key $RetiredPeriodKey is not present" -ForegroundColor Yellow; return }
    if ($DryRun) { $State.Changed.Add("key $RetiredPeriodKey"); Write-Host "  WOULD DELETE alternate key $RetiredPeriodKey" -ForegroundColor Cyan; return }
    Invoke-Dv -Path "EntityDefinitions(LogicalName='$Renewal')/Keys($($key.MetadataId))" -Method DELETE -ExtraHeaders $State.SolutionHeader | Out-Null
    # The delete is asynchronous: done only when the key reads as gone.
    for ($i = 0; $i -lt 36 -and (Get-RetiredPeriodKey); $i++) { Start-Sleep -Seconds 10 }
    if (Get-RetiredPeriodKey) { throw "key $RetiredPeriodKey is still readable 360 s after the delete; run -Verify later." }
    $State.Changed.Add("key $RetiredPeriodKey"); Write-Host "  DELETED  alternate key $RetiredPeriodKey (reads as gone)" -ForegroundColor Green
}

# ── Computed row ids ─────────────────────────────────────────────────────────────────────────────────────────────
# IpRenewalRowId.RowIdOf, step for step (the Pester test compares this function with the C# source).
function Get-ComputedRowId([guid]$RightId, $DesignItemId, [int]$Period) {
    $design = if ($DesignItemId) { ([guid]$DesignItemId).ToString('D') } else { '-' }
    $text = "ip-renewal-period|$($RightId.ToString('D'))|$design|$($Period.ToString([cultureinfo]::InvariantCulture))"
    [byte[]]$bytes = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($text))[0..15]
    $bytes[6] = ($bytes[6] -band 0x0F) -bor 0x80
    $bytes[8] = ($bytes[8] -band 0x3F) -bor 0x80
    [guid]::new([System.Convert]::ToHexString($bytes))
}

# Reads every renewal row (all pages) and returns how many there are and how many have another id than the computed one.
function Read-RowIdCounts {
    $path = 'sprk_iprenewals?$select=sprk_iprenewalid,_sprk_rightid_value,_sprk_designitemid_value,sprk_periodnumber'
    $rows = 0; $other = 0
    while ($path) {
        $page = Invoke-Dv -Path $path
        if ($null -eq $page -or $null -eq $page.PSObject.Properties['value']) { throw 'the renewal rows could not be read; nothing was counted.' }
        foreach ($r in $page.value) {
            $rows++
            if (-not $r._sprk_rightid_value -or $null -eq $r.sprk_periodnumber) { $other++; continue }
            if ((Get-ComputedRowId $r._sprk_rightid_value $r._sprk_designitemid_value $r.sprk_periodnumber) -ne [guid]$r.sprk_iprenewalid) { $other++ }
        }
        $path = $page.PSObject.Properties['@odata.nextLink']?.Value
    }
    [pscustomobject]@{ Rows = $rows; Other = $other }
}

# ── Verify helpers ───────────────────────────────────────────────────────────────────────────────────────────────
$AttrType = @{ Str = 'String'; Memo = 'Memo'; Date = 'DateTime'; DateTime = 'DateTime'; Int = 'Integer'; Bool = 'Boolean'; Money = 'Money'; Local = 'Picklist'; Lookup = 'Lookup' }

# Dataverse creates a read-only <name>_base column (the amount in the base currency) for every Money column. They are platform-generated,
# not specification drift: the negative check lists exactly the _base partner of each Money column the specification declares.
function Get-MoneyBaseColumns($Columns) { @($Columns | Where-Object { $_.K -eq 'Money' } | ForEach-Object { "$($_.N)_base" }) }

function Read-TableChecks($t) {
    $table = $t.Name
    Write-Host "  -- $table" -ForegroundColor White
    $script:Step = "checking table $table"
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute,IsAuditEnabled" -Retries 2
    if (-not $ent) { Report 'MISSING' "table $table"; return $null }
    if ($ent.OwnershipType -ne $t.Ownership) { Report 'FAIL' "$table is $($ent.OwnershipType), expected $($t.Ownership)" } else { Report 'OK' "table $table ($($t.Ownership), primary name $($ent.PrimaryNameAttribute))" }
    if ($ent.IsAuditEnabled.Value -ne $true) { Report 'FAIL' "$table audit is not enabled" } else { Report 'OK' "$table audit enabled" }
    foreach ($c in $t.Columns) {
        $script:Step = "checking $table.$($c.N)"
        $a = Get-Attr $table $c.N 'LogicalName,AttributeType,MetadataId,RequiredLevel'
        if (-not $a) { Report 'MISSING' "$table.$($c.N) ($($c.K))"; continue }
        if ("$($a.AttributeType)" -ne $AttrType[$c.K]) { Report 'FAIL' "$table.$($c.N) is $($a.AttributeType), expected $($AttrType[$c.K])"; continue }
        $extra = ''
        if ($c.K -eq 'Lookup') {
            $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
            if (-not $lk -or @($lk.Targets) -notcontains $c.Target) { Report 'FAIL' "$table.$($c.N) targets [$(@($lk.Targets) -join ',')], expected $($c.Target)"; continue }
            if ($c.Level -ne 'None' -and $a.RequiredLevel.Value -ne $c.Level) { Report 'FAIL' "$table.$($c.N) is '$($a.RequiredLevel.Value)', expected $($c.Level)"; continue }
            $extra = " -> $($c.Target)$(if ($c.Level -ne 'None') { ', ' + $c.Level })"
        }
        elseif ($c.K -eq 'Int') {
            $ia = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.IntegerAttributeMetadata?`$select=MinValue,MaxValue" -Retries 2
            if (-not $ia -or [int]$ia.MinValue -ne $c.Min -or [int]$ia.MaxValue -ne $c.Max) { Report 'FAIL' "$table.$($c.N) range is $($ia.MinValue)..$($ia.MaxValue), expected $($c.Min)..$($c.Max)"; continue }
            if ($c.Level -ne 'None' -and $a.RequiredLevel.Value -ne $c.Level) { Report 'FAIL' "$table.$($c.N) is '$($a.RequiredLevel.Value)', expected $($c.Level)"; continue }
            $extra = ", $($c.Min)..$($c.Max)$(if ($c.Level -ne 'None') { ', ' + $c.Level })"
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
    $script:Gaps.Clear()
    $ents = @{}
    foreach ($t in $Tables) { $ents[$t.Name] = Read-TableChecks $t }
    $hasTable = -not ($script:Gaps | Where-Object { $_ -like 'table *' })

    if ($hasTable) {
        Write-Host '  -- relationships' -ForegroundColor White
        $h = Get-IpList "EntityDefinitions(LogicalName='$Renewal')/OneToManyRelationships?`$filter=IsHierarchical eq true&`$select=SchemaName" "the hierarchical relationships of $Renewal"
        if ($h -and @($h.Rows).Count -ne 0) { Report 'FAIL' "$Renewal has a hierarchical relationship; expected none" } elseif ($h) { Report 'OK' "$Renewal has no hierarchical relationship" }
        $gapsBefore = $script:Gaps.Count
        foreach ($c in @($RenewalColumns | Where-Object { $_.K -eq 'Lookup' })) {
            if (-not $c.Delete) { continue }
            $script:Step = "checking the delete behaviour of $Renewal.$($c.N)"
            $gap = Get-LookupDeleteGap $Renewal $c.N $c.Delete
            if ($gap) { Report 'FAIL' $gap }
        }
        if ($script:Gaps.Count -eq $gapsBefore) { Report 'INFO' 'relationship delete behaviours match the specification (Restrict on the right, design item and family lookups, RemoveLink on the deciding user, the invoice and the creator person)' }

        Write-Host '  -- currency' -ForegroundColor White
        if (Get-Attr $Renewal 'transactioncurrencyid') { Report 'OK' "$Renewal.transactioncurrencyid (the row's currency; the three money columns share it)" }
        else { Report 'MISSING' "$Renewal.transactioncurrencyid (created by the platform with the first money column)" }

        Write-Host '  -- alternate keys' -ForegroundColor White
        $keyList = Get-IpList "EntityDefinitions(LogicalName='$Renewal')/Keys?`$select=SchemaName,KeyAttributes,EntityKeyIndexStatus" "the alternate keys of $Renewal"
        $keys = @($keyList.Rows)
        foreach ($want in $Tables[0].Keys) {
            $k = $keys | Where-Object { $_.SchemaName -eq $want.Schema } | Select-Object -First 1
            if (-not $k) { Report 'MISSING' "key $($want.Schema)"; continue }
            if ((@($k.KeyAttributes | Sort-Object) -join ',') -ne (@($want.Attrs | Sort-Object) -join ',')) { Report 'FAIL' "key $($want.Schema) is on [$(@($k.KeyAttributes) -join ', ')], expected [$($want.Attrs -join ', ')]"; continue }
            if ($k.EntityKeyIndexStatus -ne 'Active') { Report 'FAIL' "key $($want.Schema) index is $($k.EntityKeyIndexStatus), expected Active"; continue }
            Report 'OK' "key $($want.Schema) on ($($want.Attrs -join ' + ')), index Active"
        }
        if ($keys | Where-Object { $_.SchemaName -eq $RetiredPeriodKey }) { Report 'FAIL' "key $RetiredPeriodKey exists; it must be removed (-RemovePeriodKey -Apply)" }
        elseif ($keyList) { Report 'OK' "key $RetiredPeriodKey is absent" }
        foreach ($name in $PeriodColumns) {
            $a = Get-Attr $Renewal $name 'LogicalName,IsSecured'
            if ($a) { Report 'INFO' "$Renewal.$name field-secured: $(if ($a.IsSecured) { 'yes' } else { 'no' }) (information only; securing is a separate step)" }
        }
    }

    Write-Host '  -- negative checks (FR-21: no renewal or annuity rule, schedule or future-period column or table; no plugin)' -ForegroundColor White
    if ($hasTable) {
        $columns = Get-IpList "EntityDefinitions(LogicalName='$Renewal')/Attributes?`$select=LogicalName,DisplayName,AttributeOf" "the columns of $Renewal"
        if ($columns) {
            $labelled = @($columns.Rows | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf })
            $hits = @($labelled | Where-Object { Test-RuleColumn -LogicalName $_.LogicalName -Label $_.DisplayName.UserLocalizedLabel.Label -Allowed $RenewalEngineRefAllowed })
            if ($hits.Count -gt 0) { Report 'FAIL' "$Renewal has rule-, schedule- or future-period-named column(s): $(($hits | ForEach-Object { $_.LogicalName }) -join ', ') (FR-21)" }
            else { Report 'OK' "$Renewal`: no rule, schedule or future-period column (only the two engine output reference columns)" }
            $spec = @($RenewalColumns | ForEach-Object { $_.N }) + @(Get-MoneyBaseColumns $RenewalColumns)
            $extra = @($labelled | Where-Object { $_.LogicalName -notin $spec -and $_.LogicalName -ne 'sprk_name' -and $_.LogicalName -ne 'sprk_iprenewalid' -and $_.LogicalName -ne 'sprk_importbatchid' })
            if ($extra.Count -gt 0) { Report 'FAIL' "$Renewal has custom column(s) the specification does not list: $(($extra | ForEach-Object { $_.LogicalName }) -join ', ')" }
            else { Report 'OK' "$Renewal`: no custom column outside the specification" }
        }
        Test-IpPluginSteps $Renewal
    }
    foreach ($name in @($Right, $Family, $Office)) {
        $attrs = Get-IpList "EntityDefinitions(LogicalName='$name')/Attributes?`$select=LogicalName,DisplayName,AttributeOf" "the columns of $name"
        if (-not $attrs) { continue }
        $hits = @($attrs.Rows | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf } |
            Where-Object { Test-RuleColumn -LogicalName $_.LogicalName -Label $_.DisplayName.UserLocalizedLabel.Label -Allowed $RightRenewalAllowed -AlsoRenewalNamed })
        if ($hits.Count -gt 0) { Report 'FAIL' "$name has renewal rule, annuity or future-period column(s) outside the allowed list: $(($hits | ForEach-Object { $_.LogicalName }) -join ', ') (FR-21)" }
        else { Report 'OK' "$name`: no renewal rule, annuity or future-period column" }
    }
    # Not `$tables`: PowerShell names are case-insensitive, so that would shadow `$Tables` (the specification) for the membership step below.
    $allTables = Get-IpList 'EntityDefinitions?$select=LogicalName' 'the list of tables'
    if ($allTables) {
        $ipTables = @($allTables.Rows | Where-Object { $_.LogicalName -like 'sprk_ip*' -or $_.LogicalName -match 'annuit|renewal' })
        $badTables = @($ipTables | Where-Object { $_.LogicalName -match 'annuit|renewalrule|ipschedule|cycleschedule|feetable|termlength' })
        if ($badTables.Count -gt 0) { Report 'FAIL' "table(s) that hold renewal or annuity rules: $(($badTables | ForEach-Object { $_.LogicalName }) -join ', ') (FR-21)" }
        else { Report 'OK' "no annuity, renewal-rule, schedule or fee-table table exists ($(@($ipTables).Count) sprk_ip* / renewal-named tables checked)" }
    }

    Write-Host '  -- onboarding lookup' -ForegroundColor White
    $script:Step = "checking table $ImportBatchTable"
    $ib = Get-DvOrNull "EntityDefinitions(LogicalName='$ImportBatchTable')?`$select=LogicalName" -Retries 1
    if (-not $ib) { Report 'DEFERRED' "$ImportBatchTable does not exist in this environment: $Renewal.sprk_importbatchid not added (notes/defer-issues.md; later column-only change)" }
    elseif ($hasTable) {
        if (-not (Get-Attr $Renewal 'sprk_importbatchid')) { Report 'MISSING' "$Renewal.sprk_importbatchid (onboarding's $ImportBatchTable exists)" }
        else {
            $gap = Get-LookupDeleteGap $Renewal 'sprk_importbatchid' 'Restrict'
            if ($gap) { Report 'FAIL' $gap } else { Report 'OK' "$Renewal.sprk_importbatchid (delete Restrict)" }
        }
    }

    if (-not $hasTable) { return }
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
}

# ── Probe (proves the table with real rows, then deletes them) ───────────────────────────────────────────────────
function Invoke-Probe {
    $set = @{}
    foreach ($n in @($Renewal, $Right, $Family, $DesignItem)) {
        $script:Step = "-Probe: reading table $n"
        $set[$n] = (Get-DvOrNull "EntityDefinitions(LogicalName='$n')?`$select=EntitySetName" -Retries 2).EntitySetName
        if (-not $set[$n]) { throw "Table $n does not exist yet; run -Apply (and tasks 012 and 050) first." }
    }
    $script:Step = '-Probe: reading the option sets'
    $optValue = { param($column, $label) foreach ($o in ((Get-DvOrNull "EntityDefinitions(LogicalName='$Renewal')/Attributes(LogicalName='$column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options)").OptionSet.Options)) { if ($o.Label.UserLocalizedLabel.Label -eq $label) { return $o.Value } } }
    $ipPatent = ((Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options | Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Patent' } | Select-Object -First 1).Value
    $ipDesign = ((Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options | Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Design' } | Select-Object -First 1).Value
    $created = [System.Collections.Generic.List[string]]::new()   # "entityset(id)" in creation order
    $results = [System.Collections.Generic.List[string]]::new()
    $failed = $false
    function Add-ProbeRow([string]$Table, $Body) {
        $script:Step = "-Probe: writing a test row in $Table"
        $r = Invoke-Dv -Path $set[$Table] -Method POST -Body $Body -ExtraHeaders @{ Prefer = 'return=representation' } -NoRetry
        $id = $r."${Table}id"
        $created.Add("$($set[$Table])($id)")
        if (-not $id) { throw "the write of a test row in $Table returned no id" }
        return $id
    }
    # Returns the failed write's own text, which the checks read and never print; $script:RefusalStatus is its HTTP status.
    function Test-Refused([scriptblock]$Action) { try { & $Action | Out-Null; return $null } catch { $script:RefusalStatus = $_.Exception.Data['Status']; return $_.Exception.Message } }
    try {
        $famP = Add-ProbeRow $Family @{ sprk_name = 'IP060 PROBE patent family'; sprk_iptype = $ipPatent }
        $rP = Add-ProbeRow $Right @{ sprk_name = 'IP060 PROBE patent right'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($famP)"; sprk_iptype = $ipPatent }
        $rP2 = Add-ProbeRow $Right @{ sprk_name = 'IP060 PROBE patent right 2'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($famP)"; sprk_iptype = $ipPatent }
        $famD = Add-ProbeRow $Family @{ sprk_name = 'IP060 PROBE design family'; sprk_iptype = $ipDesign }
        $rD = Add-ProbeRow $Right @{ sprk_name = 'IP060 PROBE design right'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($famD)"; sprk_iptype = $ipDesign }
        $i1 = Add-ProbeRow $DesignItem @{ sprk_name = 'IP060 PROBE design 1'; sprk_itemnumber = 1; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)" }
        $i2 = Add-ProbeRow $DesignItem @{ sprk_name = 'IP060 PROBE design 2'; sprk_itemnumber = 2; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)" }

        # A: a full period row reads back as written (dates, choices, bools, money, R-07 fields, engine reference).
        $script:Step = '-Probe: reading the option sets'
        $body = @{
            sprk_name = 'IP060 PROBE period 4'; sprk_periodnumber = 4; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($set[$Family])($famP)"
            sprk_basisdate = '2024-03-01'; sprk_basiskind = (& $optValue 'sprk_basiskind' 'Grant date'); sprk_duedate = '2028-03-31'; sprk_graceperiodend = '2028-09-30'; sprk_instructiondeadline = '2028-02-15'
            sprk_originalduedate = '2028-03-31'; sprk_manuallypinned = $true; sprk_duewithgrantfee = $false; sprk_periodscovered = 2
            sprk_decision = (& $optValue 'sprk_decision' 'Pay'); sprk_decisionactor = (& $optValue 'sprk_decisionactor' 'Standing instruction'); sprk_outcome = (& $optValue 'sprk_outcome' 'Paid by another channel')
            sprk_agentconfirmation = 'CONF-1'; sprk_agentconfirmedby = 'A. Agent'; sprk_agentconfirmedon = '2028-02-20'
            sprk_payerkind = (& $optValue 'sprk_payerkind' 'Provider'); sprk_payerreference = 'PAY-9'; sprk_paidon = '2028-03-01'
            sprk_officialfee = 123.45; sprk_servicefee = 20; sprk_surcharge = 0; sprk_amountbasis = (& $optValue 'sprk_amountbasis' 'Estimate')
            sprk_quoteurl = 'https://example.test/quote/1'; sprk_pipeline = (& $optValue 'sprk_pipeline' 'Paid, awaiting receipt')
            sprk_entitysizeapplied = (& $optValue 'sprk_entitysizeapplied' 'Small'); sprk_claimscount = 12; sprk_classordesigncount = 3
            sprk_engineruleref = 'PROBE.RULE'; sprk_engineruleversion = '0.0.1'; sprk_classesrenewed = '9, 35'
        }
        $p4 = Add-ProbeRow $Renewal $body
        $script:Step = "-Probe: reading back the test row of $Renewal"
        $r4 = Invoke-Dv "$($set[$Renewal])($p4)?`$select=sprk_periodnumber,sprk_duedate,sprk_manuallypinned,sprk_duewithgrantfee,sprk_periodscovered,sprk_decisionactor,sprk_outcome,sprk_officialfee,sprk_paidon,sprk_engineruleref,sprk_classesrenewed,_transactioncurrencyid_value"
        if ($r4.sprk_periodnumber -eq 4 -and $r4.sprk_duedate -eq '2028-03-31' -and $r4.sprk_manuallypinned -eq $true -and $r4.sprk_duewithgrantfee -eq $false -and $r4.sprk_periodscovered -eq 2 -and
            $r4.sprk_decisionactor -eq (& $optValue 'sprk_decisionactor' 'Standing instruction') -and $r4.sprk_outcome -eq (& $optValue 'sprk_outcome' 'Paid by another channel') -and [decimal]$r4.sprk_officialfee -eq 123.45 -and $r4.sprk_paidon -eq '2028-03-01' -and
            $r4.sprk_engineruleref -eq 'PROBE.RULE' -and $r4.sprk_classesrenewed -eq '9, 35') {
            $results.Add('PASS  a full period row (dates, R-07 fields, standing-instruction actor, outcome Paid by another channel, money, engine reference) reads back as written')
        } else { $failed = $true; $results.Add('FAIL  the period row did not read back as written') }
        if ($r4._transactioncurrencyid_value) { $results.Add('PASS  the row took a currency from the platform default (transactioncurrencyid is set)') }
        else { $results.Add('INFO  the row has no currency when the create names none: the BFF must set transactioncurrencyid (task 063)') }

        # B: period numbers are per right.
        $other = Test-Refused { Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE period 4 on another right'; sprk_periodnumber = 4; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP2)" } }
        if (-not $other) { $results.Add('PASS  the same period number on another right was written') } else { $failed = $true; $results.Add("FAIL  period 4 on another right was refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        $p5 = Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE period 5'; sprk_periodnumber = 5; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP)" }
        $results.Add('PASS  a different period number on the same right was written')

        # C: per-design renewals: each design item of one right takes its own period 1.
        $d1 = Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE design 1 period 1'; sprk_periodnumber = 1; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)"; 'sprk_DesignItemId@odata.bind' = "/$($set[$DesignItem])($i1)" }
        $d2 = Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE design 2 period 1'; sprk_periodnumber = 1; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)"; 'sprk_DesignItemId@odata.bind' = "/$($set[$DesignItem])($i2)" }
        $results.Add('PASS  period 1 of two different design items of one right was written (per-design renewals)')

        # D: required members and ranges.
        # The platform refuses a missing required value with HTTP 400; a failure of any other kind shows nothing about the column.
        $noRight = Test-Refused { Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE no right'; sprk_periodnumber = 1 } }
        if ($noRight -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a renewal row with no right was refused') }
        elseif ($noRight) { $failed = $true; $results.Add("FAIL  a renewal row with no right was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a renewal row with no right was accepted') }
        $noPeriod = Test-Refused { Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE no period'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP)" } }
        if ($noPeriod -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a renewal row with no period number was refused') }
        elseif ($noPeriod) { $failed = $true; $results.Add("FAIL  a renewal row with no period number was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a renewal row with no period number was accepted') }
        $zero = Test-Refused { Add-ProbeRow $Renewal @{ sprk_name = 'IP060 PROBE period 0'; sprk_periodnumber = 0; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP)" } }
        if ($zero -and $script:RefusalStatus -eq 400) { $results.Add('PASS  period number 0 (outside 1-200) was refused') }
        elseif ($zero) { $failed = $true; $results.Add("FAIL  period number 0 was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  period number 0 was accepted') }

        # E: the source key (landing contract).
        $b1 = @{ sprk_name = 'IP060 PROBE source 1'; sprk_periodnumber = 11; sprk_sourcesystem = 'IP060PROBE'; sprk_sourceid = 'S1'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP2)" }
        $b2 = @{ sprk_name = 'IP060 PROBE source 2'; sprk_periodnumber = 12; sprk_sourcesystem = 'IP060PROBE'; sprk_sourceid = 'S1'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rP2)" }
        Add-ProbeRow $Renewal $b1 | Out-Null
        $dupS = Test-Refused { Add-ProbeRow $Renewal $b2 }
        if (Test-IpKeyRefusal $script:RefusalStatus $dupS) { $results.Add('PASS  a second row with the same source system and id was refused (alternate key)') }
        else { $failed = $true; $results.Add("FAIL  a duplicate source key was not refused (message: $(if ($dupS) { Get-IpStatusText $script:RefusalStatus }))") }
        $bySrc = Test-Refused { Invoke-Dv -Path "$($set[$Renewal])(sprk_sourcesystem='IP060PROBE',sprk_sourceid='S1')?`$select=sprk_name" -NoRetry }
        if (-not $bySrc) { $results.Add('PASS  retrieve by the source key works') } else { $failed = $true; $results.Add("FAIL  retrieve by the source key failed: $(Get-IpStatusText $script:RefusalStatus)") }
    }
    catch { $failed = $true; $results.Add("FAIL  probe stopped: $(Get-DvFailure $_ $script:Step)") }
    finally {
        # Delete in reverse creation order: renewals, design items, rights, families (Restrict relationships).
        $order = @($created); [array]::Reverse($order)
        foreach ($ref in $order) {
            try { Invoke-Dv -Path $ref -Method DELETE -NoRetry | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete test row $ref : $(Get-DvFailure $_)") }
        }
        $left = 0
        foreach ($ref in $created) {
            if (-not (Test-IpRowGone $ref)) { $left++ }
        }
        if ($left -eq 0) { $results.Add("PASS  every test row this probe wrote ($($created.Count)) was deleted and reads as gone") }
        else { $failed = $true; $results.Add("FAIL  $left test row(s) are not shown to be gone after cleanup") }
    }
    Write-Host ''
    Write-Host 'Probe results' -ForegroundColor Cyan
    $results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } elseif ($_ -like 'INFO*') { 'Gray' } else { 'Green' }) }
    if ($failed) { Write-Host 'PROBE FAIL' -ForegroundColor Red; exit 1 }
    Write-Host 'PROBE PASS: the renewal row, its required members and the landing key behave as designed.' -ForegroundColor Green
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
# Where the run is, for the message of a failed call.
$Step = 'reading Dataverse'
try {
    if ($Probe) { Invoke-Probe; exit 0 }

    if ($CheckRowIds) {
        $Step = "reading the rows of $Renewal"
        $counts = Read-RowIdCounts
        Write-Host "Renewal rows: $($counts.Rows). With another id than the computed one: $($counts.Other)."
        if ($counts.Other -gt 0) { Write-Host 'FAIL: every renewal row must have its computed id.' -ForegroundColor Red; exit 1 }
        Write-Host 'PASS: every renewal row has its computed id.' -ForegroundColor Green
        exit 0
    }

    if ($RemovePeriodKey) {
        Write-Host ''
        Write-Host "Remove the retired alternate key $RetiredPeriodKey" -ForegroundColor Cyan
        $Step = "removing the alternate key $RetiredPeriodKey"
        Remove-RetiredPeriodKey
        if ($DryRun) { Write-Host 'DRY RUN: nothing was written. Re-run with -RemovePeriodKey -Apply.' -ForegroundColor Cyan; exit 0 }
        $Step = "publishing $Renewal"
        # Always: a run that stopped between the delete and the publish is completed by running it again.
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Renewal</entity></entities></importexportxml>" } | Out-Null
        Write-Host '  customizations published' -ForegroundColor Green
        Write-Host 'Done. Run -Verify to check.' -ForegroundColor Green
        exit 0
    }

    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Prerequisites' -ForegroundColor Cyan
        foreach ($need in @($Right, $Family, $DesignItem, $Invoice, 'systemuser')) {
            $Step = "reading table $need"
            if (-not (Test-TableKnown $need)) { throw "Table $need does not exist in $EnvironmentUrl (task 012 creates the right and the family, task 050 the design item)." }
            Write-Host "  found    table $need" -ForegroundColor Yellow
        }

        Write-Host ''
        Write-Host '2. Table' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            $Step = "table $($t.Name)"
            Add-Table -Table $t.Name -Display $t.Display -Plural $t.Plural -Description $t.Desc -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' `
                -PrimaryDescription $t.Primary -PrimaryLength $t.PrimaryLen -Ownership $t.Ownership -PrimarySchema 'sprk_name'
            Set-PrimaryNameLength -Table $t.Name -Column 'sprk_name' -Wanted $t.PrimaryLen
            Set-PrimaryNameRequired -Table $t.Name -Column 'sprk_name'
            Set-TableAudit $t.Name
        }

        Write-Host ''
        Write-Host '3. Columns and lookups' -ForegroundColor Cyan
        $Step = "reading table $ImportBatchTable"
        $importBatchKnown = Test-TableKnown $ImportBatchTable
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            Set-EbEntity $t.Name
            if ($DryRun -and ($State.Planned -contains $t.Name)) {
                # The table does not exist yet: every read of a missing column is slow, so the plan is listed from the spec.
                foreach ($c in $t.Columns) { $State.Created.Add((Format-Tally $t.Name $c.N)); Write-Host "  WOULD CREATE $($c.N) ($($c.K)$(if ($c.Target) { ' -> ' + $c.Target }))" -ForegroundColor Cyan }
                if ($importBatchKnown) { $State.Created.Add((Format-Tally $t.Name 'sprk_importbatchid')); Write-Host "  WOULD CREATE sprk_importbatchid (Lookup -> $ImportBatchTable; the table exists in this environment)" -ForegroundColor Cyan }
                else { Write-Host "  DEFERRED $($t.Name).sprk_importbatchid: $ImportBatchTable does not exist yet (notes/defer-issues.md)" -ForegroundColor DarkYellow }
                continue
            }
            foreach ($c in $t.Columns) { $Step = "column $($t.Name).$($c.N)"; Add-SpecColumn $t.Name $c }
            $Step = "column $($t.Name).sprk_importbatchid"
            if ($importBatchKnown) {
                Add-Lookup -Column 'sprk_importbatchid' -SchemaName 'sprk_ImportBatchId' -RelSchema "sprk_importbatch_$($t.Name)_importbatchid" -Target $ImportBatchTable `
                    -Display 'Import Batch' -Description 'Landing contract: the onboarding import batch that created the record.' -MenuBehavior DoNotDisplay -DeleteBehavior 'Restrict' -EnforceDelete
            }
            else { Write-Host "  DEFERRED $($t.Name).sprk_importbatchid: $ImportBatchTable does not exist yet (notes/defer-issues.md)" -ForegroundColor DarkYellow }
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
        Write-Host "PASS: every column, relationship and alternate key of $Renewal is present and Active; the retired period key is absent; no renewal rule or future-period column exists." -ForegroundColor Green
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
