<#
.SYNOPSIS
    Rules Engine R1 task 300 (FR-14, NFR-07) - adds the engine stamp, block, intake and outcome columns, the sprk_intentkey
    alternate key and the sprk_source option Engine = 5 to sprk_event. -PlanOnly lists the plan with no connection, -WhatIf is a
    read-only dry run against the environment, -Apply writes, -Verify checks. Task 405h adds the field-secured column
    sprk_engineseal and the start of sealing, which -RecordSealStart records once per environment, and the field security of the five
    changing values, a part of its own that runs only with -SecureChangingValues. Task 500b makes sprk_candidatepayload a field-secured
    column and adds the field-secured sprk_candidatefinished; -SecureCandidatePayload secures the two where they exist without it. Task
    408b-2 makes sprk_candidatepayload a column that is not audited; the same switch turns its auditing off where it exists. Task 405as
    adds the start of finishing closes, which -RecordCloseFinishStart records once per environment.

.DESCRIPTION
    WRITTEN ONLY IN TASK 300; NEVER RUN BY IT. The live apply is task 700, with the owner's go. Task 500b-1 added one column,
    sprk_candidatepayload, and did not run the script either (the main session applies it on DEV); task 500b made it field-secured,
    added sprk_candidatefinished and -SecureCandidatePayload, and did not run it either. Task 411-pre added one column,
    sprk_officetimezone, and did not run the script either (the DEV apply is the owner's go). Task 411c S1 (R3, owner decision
    2026-12-15) added one column, sprk_engineright, and did not run the script either (the DEV apply is the owner's go). Task 405h
    slice 1 added sprk_engineseal and the start of sealing, and slice 6 added -SecureChangingValues; neither ran the script: every live
    step is the owner's go.

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every item
    as skipped and creates nothing. Nothing is ever deleted, renamed, retyped or relabelled, and no sprk_event row is written (no
    backfill: every existing sprk_event row reads blank on the new columns, which means "not rule-derived").

    Columns added to sprk_event (all optional; the BFF write path owns who may write them, task 305). A column marked SECURED is
    field-secured as well: see "Field security" below.

      Provenance (FR-14, design 5.2)
        sprk_rulekey            text 200   Stable key of the rule that created the event.
        sprk_ruleversion        text 50    Version of that rule.
        sprk_releaseid          text 100   Id of the content release the rule came from.
        sprk_contenthash        text 100   Hash of the rule content the event was derived from.
        sprk_sourceaction       lookup     The Action (an sprk_event of an Action type) that caused this event. Self-lookup.
        sprk_runid              text 100   The engine run that wrote the event.
        sprk_engineversion      text 50    Version of the rules engine that evaluated the rule.
        sprk_calendarversion    text 50    Version / release of the office calendar used for date arithmetic.
        sprk_fieldprovenance    multiline  Per-field stamp (value hash, run id, time) written only by the engine, so a manual edit
                                           can be told from an engine value (task 010 section 5, needed by task 404). JSON.
        sprk_officetimezone     text 64    The IANA time zone id of the office calendar an engine Task was created under (task
                                           411-pre; the miss sweep, task 411, reads the office-local date from it). 64: the longest
                                           IANA id is 32 characters; the rest is headroom, never a reason to truncate.
        sprk_engineright        lookup     The right (sprk_ipright) the engine run that created the row evaluated (task 411c, R3;
                                           owner decision 2026-12-15). Set once at create on every engine row, never changed, never
                                           followed on a re-file: the engine's own link from a row to its right. Not the IP module's
                                           sprk_regardingipright, which people can write and which follows a re-file.
      Block (task 010 decision U-09: a column on sprk_event, NOT an sprk_eventset lookup; the owner may overrule)
        sprk_blockid            text 100   The block (family instance) this member belongs to.
        sprk_memberkey          text 200   The member's key inside the block.
        sprk_closuregroup       text 100   The closure group inside the block.
        sprk_familystatus       choice     Active / Dormant / Superseded: where this member stands in its family (design 5.2).
      Outcome
        sprk_completionoutcome  choice     Completed / Extended / Waived / Abandoned / Date passed / Closed by block / Not applicable.
      Intent claim
        sprk_intentkey          text 200   The executor's atomic claim (task 402): the deterministic intentId of task 106. Holds an
                                           ALTERNATE KEY (schema name sprk_event_intentkey) so a duplicate create is refused by the
                                           platform, not by a check-then-set. Completion Actions use the same column with the string
                                           the executor builds from right + completion Action type code + period.
      Intake
        sprk_intakechannel      choice     Email / Request / Office feed / Third-party data / Manual.
        sprk_confidenceband     choice     Green / Yellow / Red (design section 9).
        sprk_candidateid        text 100   Id of the intake candidate the event came from.
        sprk_sourcedocument     lookup     The document (sprk_document) the intake candidate was read from; same pattern as sprk_ruleset.
        sprk_confirmationstate  choice     Pending / Confirmed / Corrected / Auto-created / Dismissed (FR-28, FR-36).
        sprk_candidatepayload   multiline  The docket candidate as JSON, 100,000 (task 500b-1, main-session decision 2026-12-11):
                                           SECURED (task 500b). It holds the extracted fact values with their grounding spans, never a
                                           copy of a document. Read and written only by the BFF as the application.
        sprk_candidatefinished  yes/no     SECURED (task 500b), default No. Yes when the candidate in the payload is final and nothing is
                                           left to do. The list of open candidates leaves out the rows where it is Yes. Read and written
                                           only by the BFF as the application.
      Seal (task 405h)
        sprk_engineseal         text 100   SECURED, audited. The hash the engine writes over the row's own id and its stamps
                                           (v1:sha256: and 64 hex characters). Read and written only by the BFF as the application.
                                           This script never writes one: a row without a seal stays without one.

    Field security (tasks 405h and 500b), for each column marked SECURED:
      - The create request itself sets IsSecured, so the column is secured from the moment it exists. The script reads that back
        before it goes on. A column that is there but does not read as secured is an escalation: -Apply does not secure it
        afterwards. For sprk_candidatepayload and sprk_candidatefinished only, -SecureCandidatePayload does (below).
      - The existing profile "Spaarke Rules Engine Field Writers" gets Read, Create and Update. Its only members are the BFF
        application users (-BffApplicationIds). Deploy-RulesPolicyStoreSchema.ps1 creates the profile; this script never creates it
        and never changes its members or an existing permission. No reader profile gets the column.
      - The column is not shared on any single record (table principalobjectattributeaccess, by the column's own metadata id).
      - IF THE GRANT FAILS THE COLUMN STAYS SECURED: the run stops and reports, and a re-run grants what is missing. (Not as
        Invoke-ColumnSecurity in Deploy-RulesPolicyStoreSchema.ps1, which sets its column back.) Without the grant the engine treats
        every row as not verified, which is the safe direction. Never un-secure the column.
      - The profile, its members and every existing permission are checked before the first write, in -WhatIf and -Apply.

    The candidate columns (task 500b): task 500b-1 created sprk_candidatepayload without field security, so an environment can hold it that
    way. -SecureCandidatePayload covers sprk_candidatepayload and sprk_candidatefinished: it secures each that exists and gives it the grant
    above. It is a part of its own: with the switch, -PlanOnly, -WhatIf and -Apply do this part ONLY. It runs before the next -Apply
    without a switch, which stops (exit 2) while one of the two is there and not secured.
      - sprk_candidatefinished may be missing (an environment from before it): the run says so and goes on, and the next -Apply without a
        switch creates it secured. This part never creates a column.
      - The columns must be empty: no value in the payload, no Yes in sprk_candidatefinished (No is its default). When rows of sprk_event
        hold one, the run lists their ids and stops with exit 2 before any write.
      - It refuses (exit 2) before any write when sprk_candidatepayload does not exist, when one of the two has another type or cannot be
        secured, or when the writer profile, a member, a permission or a share is not as "Field security" says.
      - IF THE GRANT FAILS THE COLUMN STAYS SECURED, as the seal column does; a re-run grants what is missing.
      - -Verify checks both columns in part 1, always.

    Not audited (task 408b-2): sprk_candidatepayload is created with its own auditing off, on purpose: it holds the text of a candidate only
    while it is needed. The rest of the table keeps its auditing.
      - -SecureCandidatePayload turns it off where the column exists with it, after the field security. It changes this one setting of this
        one column: not its field security, no other column, not the table. It then reads both settings back, and stops with exit 2 when the
        column does not read as field-secured and not audited. A second run changes nothing. It does not need the column to be empty.
      - It changes no audit history: what was recorded before stays as it is.
      - -Apply without the switch leaves the setting of an existing column as it is. -Verify part 1 fails while the column is audited, and
        also when the setting cannot be read.

    RELEASE ORDER for the reasons people give for leaving out Tasks (task 408b-2), IN EVERY ENVIRONMENT:
      1. This script: -Apply -SecureCandidatePayload where sprk_candidatepayload exists (-WhatIf with it shows what it would do), then
         -Apply. Where the column does not exist, -Apply alone creates it as required.
      2. This script: -Verify with exit code 0. Part 1 asks that sprk_candidatepayload is field-secured AND not audited. Importing a
         solution can set both again, so run it after each import too.
      3. Deploy-RulesTaskChoiceReasonColumn.ps1: -Apply, then -Verify with exit code 0.
      4. Only then a server build in which leaving out Tasks is switched on (TaskChoiceDoor.AppliedByTheExecutor), so before the first
         list with a reason is stored there.

    The five changing values (task 405h slice 6): sprk_runid, sprk_confirmationstate, sprk_confidenceband, sprk_completionoutcome and
    sprk_fieldprovenance change during an event's life, so the seal does not cover them. -SecureChangingValues gives them the same field
    security as the seal column: secured, with Read, Create and Update for the writer profile and for no other profile, no shares.
      - It is a part of its own and OFF by default. With the switch, -PlanOnly, -WhatIf and -Apply do this part ONLY; without it they do
        everything else and never this part. -Apply without the switch comes first: it creates the columns.
      - It first lists what names one of the five in the environment: saved views, forms, charts, flows and processes, and the personal
        views and charts the signed-in account can read. A person who is not in the writer profile reads these columns as empty there.
        -WhatIf -SecureChangingValues is the read-only way to get the list. If the list cannot be read in full the run says so and stops
        with exit 1 before any write; the list never says that nothing was found when it was not read.
      - It refuses (exit 2) before any write when a column does not exist, has another type or cannot be secured, or when the writer
        profile, a member, a permission or a share is not as "Field security" says.
      - IF THE GRANT FAILS THE COLUMN IS SET BACK as it was before the run, unlike the seal column: the application must be able to
        read these columns at all times. Columns the run finished before that stay done. A re-run does what is missing.
      - -Verify reports the part on its own (part 3): not applied, applied in part, or as required.

    Start of sealing (task 405h): the environment variable sprk_RulesSealStartedOn holds the UTC instant at which sealing started in
    this environment. -Apply creates its definition with no default value. -RecordSealStart writes the value, once: the time comes from
    Dataverse's own response, and an environment that has a value keeps it. The value belongs to the environment, not to the build: a
    rollback, a redeploy or a later sealing build does not change it. Nothing else writes it. One start, recorded once: a start is VALID
    only when there is one definition and one value row, the row has the fixed id this script gives it, was not modified since it was
    created and has no overriddencreatedon, the value is a UTC instant in the form yyyy-MM-ddTHH:mm:ssZ, it is not later than Dataverse's own time, and it is at most
    one minute from the time the row was created. -Verify and -RecordSealStart use the same rule (Get-StartGaps).

    Start of finishing closes (task 405as): the environment variable sprk_RulesCloseFinishStartedOn holds the UTC instant from which the job
    rules-task-close-finish finishes ordinary closes in this environment; a Task closed earlier is only counted. Its definition, its value and
    the rule for a valid start are the same as above, with a value row of its own. -Apply creates the definition, -RecordCloseFinishStart
    writes the value, once. Without a valid start the job finishes none of them and its run fails.

    sprk_source gains ONE option: Engine = 5. Value 4 belongs to spaarke-data-onboarding-r1 (Migration): this script never inserts,
    relabels or reuses it, and leaves it alone whether or not it exists yet. Engine = 5 present under another label, or the label
    Engine present under another value, is an escalation.

    Not in this script (reported to the owner): a separate date-library version (design section 7.3 stamps engine, date-library and
    calendar versions; the engine version is taken to cover the date library), a numeric extraction confidence (the intake confidence
    here is the Green / Yellow / Red band), and the design 5.2 family sequence.

    CONFLICTS (exit 2, nothing further changed): a same-name column of another type, a choice with other options, a lookup to
    another table, an alternate key named sprk_event_intentkey on other columns, the sprk_source conflicts above, a SECURED column
    that is not secured, a writer profile, member, permission or share that is not as "Field security" says, or a sprk_RulesSealStartedOn
    or sprk_RulesCloseFinishStartedOn definition of another type or with a default value. With -SecureChangingValues: what that part refuses, as above.

    Publish is entity-scoped (PublishXml for sprk_event only, never the tenant-wide publish). Every -Apply run publishes, also when
    nothing was created, so a first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form or view is changed: new columns are not placed on
    any form or view, so nothing existing can break.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster, the solution
    that holds sprk_event.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF application users: the only members of the writer profile. Default: the two dev ones (the same
    list as Deploy-RulesPolicyStoreSchema.ps1). Pass the environment's own ids anywhere else.

.PARAMETER Apply
    Write: create the columns, the key, the option and the two environment variable definitions, then publish sprk_event.

.PARAMETER SecureChangingValues
    Used with -PlanOnly, -WhatIf or -Apply: do only the field security of the five changing values (see above), and list what names them.
    Used with -Verify: part 3 must be applied, so "not applied" fails. Not a mode of its own, and refused with -RecordSealStart and -RecordCloseFinishStart.

.PARAMETER SecureCandidatePayload
    Used with -PlanOnly, -WhatIf or -Apply: do only the field security of the existing sprk_candidatepayload and sprk_candidatefinished (see
    above), and turn the auditing of sprk_candidatepayload off ("Not audited" above). Not a mode of its own, and refused with -Verify,
    -RecordSealStart, -RecordCloseFinishStart and -SecureChangingValues.

.PARAMETER RecordSealStart
    Write: record the start of sealing, once. Runs the column checks of -Verify first and is refused until they pass. Run it after the
    BFF that writes and requires the seal is deployed and the old process has stopped, and before the engine jobs start. A second run
    reports the stored time and changes nothing. It reports success only for a valid start (see "Start of sealing"); otherwise it names
    what is wrong and exits 1, and never replaces or deletes a value. Cannot be combined with another mode.

.PARAMETER RecordCloseFinishStart
    Write: record the start of finishing closes, once, by the rules of -RecordSealStart. Run it before the job rules-task-close-finish is
    enabled in the environment. Cannot be combined with another mode.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Four parts, each reported on its own: 1 the column checks (columns,
    key, option, field security, auditing), 2 the start of sealing, 3 the field security of the five changing values, 4 the start of finishing closes. Part 2 is judged only when
    sprk_engineseal exists. Before the start is recorded, part 2 is the only part that may fail. Part 3 says which columns are applied and
    which are not. While none is, it reads NOT APPLIED and does not change the exit code, unless -SecureChangingValues is given; applied in
    part, or not as required, fails. Part 4 reads NOT RECORDED while there is no start, which does not change the exit code; a start that is
    not valid fails. Run it as a System Administrator of the environment: the answer counts only for
    such an account. The script says so in its output and does not check the account. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan (every column with its type, the alternate key, the option) and exits 0. Makes NO connection: no token, no
    request. Cannot be combined with another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -RecordSealStart
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -RecordCloseFinishStart

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -PlanOnly -SecureChangingValues
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf -SecureChangingValues
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply -SecureChangingValues
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify -SecureChangingValues

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -PlanOnly -SecureCandidatePayload
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf -SecureCandidatePayload
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply -SecureCandidatePayload

.NOTES
    Project: spaarke-rules-engine-r1, task 300. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/ebilling/Deploy-EbillingFirmDescriptionColumn.ps1 (modes) and Deploy-EbillingRuleTypeOptions.ps1 (option insert);
    scripts/Set-AccessInheritanceSchema.ps1 (a column created already secured, and left secured when its grant fails); the five changing
    values: Deploy-RulesPolicyStoreSchema.ps1 (an existing column secured, granted, and set back when its grant fails).
    Order: Deploy-RulesPolicyStoreSchema.ps1 -Apply runs first in a new environment, because it creates the writer profile.
    Needs PowerShell 7 (pwsh). Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting existing item).
#>

#Requires -Version 7.0

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string[]]$BffApplicationIds = @('5967251e-171c-46fe-a6c2-ef843c90309d', '1e40baad-e065-4aea-a8d4-4b7ab273458c'),
    [switch]$Apply,
    [switch]$Verify,
    [switch]$PlanOnly,
    [switch]$RecordSealStart,
    [switch]$RecordCloseFinishStart,
    [switch]$SecureChangingValues,
    [switch]$SecureCandidatePayload
)

# The start of sealing (task 405h): one environment variable (String), and the fixed id of the one value row this script may create. A
# second create with the same id is refused by the platform, so two runs at once still record one time.
$SealStart = @{
    Variable = 'sprk_RulesSealStartedOn'; ValueId = '405b5ea1-0000-4000-8000-000000000001'; Mode = '-RecordSealStart'; Start = 'start of sealing'; Started = 'sealing started'
    Display = 'Rules Seal Started On'
    Desc = 'UTC instant (ISO 8601) at which the rules engine started to seal its events in this environment. Recorded once by Deploy-RulesEventSchema.ps1 -RecordSealStart; never set or changed by hand.'
}
# The start of finishing closes (task 405as): the same rule, another variable and another value row.
$CloseFinishStart = @{
    Variable = 'sprk_RulesCloseFinishStartedOn'; ValueId = '405a5c10-0000-4000-8000-000000000001'; Mode = '-RecordCloseFinishStart'; Start = 'start of finishing closes'; Started = 'finishing closes started'
    Display = 'Rules Close Finish Started On'
    Desc = 'UTC instant (ISO 8601) from which the rules engine finishes the closes of its Tasks in this environment. Recorded once by Deploy-RulesEventSchema.ps1 -RecordCloseFinishStart; never set or changed by hand.'
}

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly, [bool]$RecordSealStart, [bool]$RecordCloseFinishStart) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write), -Verify (check), -RecordSealStart (record the start of sealing, once) or -RecordCloseFinishStart (record the start of finishing closes, once).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply, -Verify, -RecordSealStart and -RecordCloseFinishStart are separate modes: choose one.' }
$RecordedStart = if ($RecordSealStart) { $SealStart } elseif ($RecordCloseFinishStart) { $CloseFinishStart }
if ($SecureChangingValues -and $RecordedStart) { throw "-SecureChangingValues is used with -PlanOnly, -WhatIf, -Apply or -Verify, never with $($RecordedStart.Mode)." }
if ($SecureCandidatePayload -and ($Verify -or $RecordedStart -or $SecureChangingValues)) { throw '-SecureCandidatePayload is used with -PlanOnly, -WhatIf or -Apply only, and never with -SecureChangingValues.' }
# `pwsh -File` passes a comma list as ONE string: split it.
$BffApplicationIds = @($BffApplicationIds | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
if ($BffApplicationIds.Count -eq 0) { throw '-BffApplicationIds is empty: it names the only members the writer profile may have.' }

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_event'
$IntentColumn = 'sprk_intentkey'
$IntentKeySchema = 'sprk_event_intentkey'
$SourceColumn = 'sprk_source'
$EngineValue = 5
$EngineLabel = 'Engine'
# Value 4 is spaarke-data-onboarding-r1's Migration. Never inserted or relabelled here; present or absent is accepted.
$OnboardingValue = 4
# Field security (task 405h). The profile is Deploy-RulesPolicyStoreSchema.ps1's. The System Administrator profile is the platform's own
# (the same id in every environment, system managed, full access to every secured column), so it is matched by id, never by name.
$WriterProfileName = 'Spaarke Rules Engine Field Writers'
$SystemAdminProfileId = '572329c1-a042-4e22-be47-367c6374ea45'
$SealColumn = 'sprk_engineseal'
# The two columns of -SecureCandidatePayload, and the rows that count as holding a value: No is the default of the second.
$PayloadColumn = 'sprk_candidatepayload'
$FinishedColumn = 'sprk_candidatefinished'
$CandidateValueFilter = @{ $PayloadColumn = "$PayloadColumn ne null"; $FinishedColumn = "$FinishedColumn eq true" }
$EnvironmentVariableString = 100000000
$StartTolerance = [timespan]::FromMinutes(1)
# What -Verify, -RecordSealStart and -RecordCloseFinishStart say about their own answer. No role check: a role can also be held through a team, and an account's
# own read of its roles is no proof of what else it may read.
$CallerStatement = 'The answer below counts only when the signed-in account is a System Administrator of this environment. This script does not check the account.'

# The closed list of columns. One source for -PlanOnly, -WhatIf / -Apply and -Verify.
# Kind: String (Max), Memo (Max), Boolean (Yes/No, default No), Choice (Labels, values 100000000 upward in this order), Lookup (self-lookup to sprk_event).
# Secured (String, Memo and Boolean): the column is created field-secured, and only $WriterProfileName is granted it (tasks 405h and 500b).
# Audited: the column is created audited too, and -Verify asks for it.
# Unaudited: the create request turns the auditing of the column off, -SecureCandidatePayload does so for an existing one, and -Verify asks for it.
# Changing: one of the five values the seal does not cover; -SecureChangingValues secures the existing column with the same grant (slice 6).
$Specs = @(
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_rulekey'; Schema = 'sprk_RuleKey'; Display = 'Rule Key'; Max = 200
        Desc = 'Stable key of the rule that created this event (FR-14). Empty on events that are not rule-derived.' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_ruleversion'; Schema = 'sprk_RuleVersion'; Display = 'Rule Version'; Max = 50
        Desc = 'Version of the rule that created this event (FR-14).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_releaseid'; Schema = 'sprk_ReleaseId'; Display = 'Release Id'; Max = 100
        Desc = 'Id of the content release the rule came from (FR-14).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_contenthash'; Schema = 'sprk_ContentHash'; Display = 'Content Hash'; Max = 100
        Desc = 'Hash of the rule content this event was derived from (FR-14).' }
    @{ Group = 'provenance'; Kind = 'Lookup'; Column = 'sprk_sourceaction'; Schema = 'sprk_SourceAction'; Display = 'Source Action'
        Rel = 'sprk_event_sourceaction'
        Desc = 'The Action (an event of an Action type) that caused this event, or that closed it (FR-14). Written only by the engine.' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_runid'; Schema = 'sprk_RunId'; Display = 'Run Id'; Max = 100; Changing = $true
        Desc = 'Id of the engine run that wrote this event (FR-14, NFR-07).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_engineversion'; Schema = 'sprk_EngineVersion'; Display = 'Engine Version'; Max = 50
        Desc = 'Version of the rules engine that evaluated the rule (FR-14, FR-27).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_calendarversion'; Schema = 'sprk_CalendarVersion'; Display = 'Calendar Version'; Max = 50
        Desc = 'Version or release of the office calendar used for the date arithmetic (FR-14, FR-27).' }
    # Task 411-pre (owner 2026-12-14; task 411 design decision 1): the office zone, written only by the engine at create. Its width is
    # EngineEventColumns.OfficeTimeZoneMaxLength (Services/Rules/Execution/EngineEventColumns.cs): the longest IANA id is 32 characters.
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_officetimezone'; Schema = 'sprk_OfficeTimeZone'; Display = 'Office Time Zone'; Max = 64
        Desc = 'IANA time zone id of the office calendar an engine Task was created under (for example America/New_York). Written only by the rules engine; read only from engine-stamped Tasks (task 411).' }
    # Task 411c S1 (R3, owner decision 2026-12-15): the engine's own link from a row to its right, set once at create by the engine creator
    # (EngineEventColumns.EngineRight, Services/Rules/Execution/EngineEventColumns.cs). Writer-only and an identity stamp in the BFF;
    # field-secured with the other K3 columns by task 700 section 8.
    @{ Group = 'provenance'; Kind = 'Lookup'; Column = 'sprk_engineright'; Schema = 'sprk_EngineRight'; Display = 'Engine Right'; Target = 'sprk_ipright'
        Rel = 'sprk_ipright_event_engineright'
        Desc = 'The right the rules engine run that created this event evaluated. Set once by the engine at create and never changed; it does not follow a re-file (task 411c).' }
    @{ Group = 'provenance'; Kind = 'Memo'; Column = 'sprk_fieldprovenance'; Schema = 'sprk_FieldProvenance'; Display = 'Field Provenance'; Max = 100000; Changing = $true
        Desc = 'JSON written only by the engine: for each field the engine wrote, the value hash, run id and time. A field whose current value no longer matches its stamp reads as manual (task 010 section 5).' }
    @{ Group = 'block'; Kind = 'String'; Column = 'sprk_blockid'; Schema = 'sprk_BlockId'; Display = 'Block Id'; Max = 100
        Desc = 'The block (family instance) this member belongs to (FR-05, task 010 decision U-09: a column, not an event set).' }
    @{ Group = 'block'; Kind = 'String'; Column = 'sprk_memberkey'; Schema = 'sprk_MemberKey'; Display = 'Member Key'; Max = 200
        Desc = 'The key of this member inside its block (FR-05).' }
    @{ Group = 'block'; Kind = 'String'; Column = 'sprk_closuregroup'; Schema = 'sprk_ClosureGroup'; Display = 'Closure Group'; Max = 100
        Desc = 'The closure group of this member inside its block: members of one group close together (FR-05).' }
    @{ Group = 'block'; Kind = 'Choice'; Column = 'sprk_familystatus'; Schema = 'sprk_FamilyStatus'; Display = 'Family Status'
        Labels = @('Active', 'Dormant', 'Superseded')
        Desc = 'Where this member stands in its family: Active, Dormant (not yet in play) or Superseded (replaced by a later member or a completion) (FR-14, design 5.2).' }
    @{ Group = 'outcome'; Kind = 'Choice'; Column = 'sprk_completionoutcome'; Schema = 'sprk_CompletionOutcome'; Display = 'Completion Outcome'; Changing = $true
        Labels = @('Completed', 'Extended', 'Waived', 'Abandoned', 'Date passed', 'Closed by block', 'Not applicable')
        Desc = 'How a Task was closed: Completed, Extended, Waived, Abandoned, Date passed, Closed by block (a sibling completed) or Not applicable (FR-05, design 5.2).' }
    @{ Group = 'intent'; Kind = 'String'; Column = $IntentColumn; Schema = 'sprk_IntentKey'; Display = 'Intent Key'; Max = 200
        Desc = 'The executor''s atomic claim: the deterministic intent id (task 106). Holds the alternate key sprk_event_intentkey (FR-14, FR-17).' }
    @{ Group = 'intake'; Kind = 'Choice'; Column = 'sprk_intakechannel'; Schema = 'sprk_IntakeChannel'; Display = 'Intake Channel'
        Labels = @('Email', 'Request', 'Office feed', 'Third-party data', 'Manual')
        Desc = 'The channel an intake candidate arrived through (FR-14, design section 9).' }
    @{ Group = 'intake'; Kind = 'Choice'; Column = 'sprk_confidenceband'; Schema = 'sprk_ConfidenceBand'; Display = 'Confidence Band'; Changing = $true
        Labels = @('Green', 'Yellow', 'Red')
        Desc = 'Confirmation band of an intake candidate: Green auto-created, Yellow one-click confirm, Red manual (design section 9).' }
    @{ Group = 'intake'; Kind = 'String'; Column = 'sprk_candidateid'; Schema = 'sprk_CandidateId'; Display = 'Candidate Id'; Max = 100
        Desc = 'Id of the intake candidate this event came from (FR-14).' }
    @{ Group = 'intake'; Kind = 'Lookup'; Column = 'sprk_sourcedocument'; Schema = 'sprk_SourceDocument'; Display = 'Source Document'; Target = 'sprk_document'
        Rel = 'sprk_document_event_sourcedocument'
        Desc = 'The document the intake candidate was read from (an email, attachment or filed notice). Same lookup pattern as sprk_ruleset.sprk_sourcedocument (FR-14, design 5.2).' }
    @{ Group = 'intake'; Kind = 'Choice'; Column = 'sprk_confirmationstate'; Schema = 'sprk_ConfirmationState'; Display = 'Confirmation State'; Changing = $true
        Labels = @('Pending', 'Confirmed', 'Corrected', 'Auto-created', 'Dismissed')
        Desc = 'Where an intake candidate stands at the confirmation gate: Pending (yellow or red, awaiting review), Confirmed, Corrected (confirmed after a change), Auto-created (green, logged) or Dismissed (FR-28, FR-36).' }
    # Task 500b-1 (main-session decision 2026-12-11, task 500 open item 1): the candidate's JSON payload. Its width is
    # CandidatePayload.MaxLength (Services/Rules/Intake/Gate/CandidatePayload.cs); a payload over it is refused, never truncated.
    @{ Group = 'intake'; Kind = 'Memo'; Column = 'sprk_candidatepayload'; Schema = 'sprk_CandidatePayload'; Display = 'Candidate Payload'; Max = 100000; Secured = $true; Unaudited = $true
        Desc = 'JSON written only by the intake gate: the docket candidate (sources by id, resolved Action code, office date, fact values with grounding spans, band reasons, dry-run plan, disposition). Never a copy of a document. Field-secured: read and written only by the BFF as the application (tasks 500 and 500b, FR-28).' }
    @{ Group = 'intake'; Kind = 'Boolean'; Column = 'sprk_candidatefinished'; Schema = 'sprk_CandidateFinished'; Display = 'Candidate Finished'; Secured = $true
        Desc = 'Yes when the docket candidate in the payload is final and nothing is left to do; the list of open candidates leaves it out. Written only with the payload. Field-secured: read and written only by the BFF as the application (task 500b, FR-28).' }
    @{ Group = 'seal'; Kind = 'String'; Column = 'sprk_engineseal'; Schema = 'sprk_EngineSeal'; Display = 'Engine Seal'; Max = 100; Secured = $true; Audited = $true
        Desc = 'Hash the rules engine writes over this event''s id and its engine stamps. Field-secured: read and written only by the BFF as the application, never by hand or by a script (task 405h).' }
)
$SecuredSpecs = @($Specs | Where-Object { $_.Secured })
$CandidateSpecs = @($Specs | Where-Object { $_.Column -in $PayloadColumn, $FinishedColumn })
$ChangingSpecs = @($Specs | Where-Object { $_.Changing })
$ChangingNames = ($ChangingSpecs | ForEach-Object { $_.Column }) -join ', '

# What the listing of -SecureChangingValues reads. Text: the columns that hold the definition. EventRows: every environment has rows of this
# kind on sprk_event, so none in the answer means the account could not read them.
$UseSources = @(
    @{ Kind = 'saved view'; Set = 'savedqueries'; Id = 'savedqueryid'; Table = 'returnedtypecode'; Text = @('fetchxml', 'layoutxml'); EventRows = $true }
    @{ Kind = 'personal view'; Set = 'userqueries'; Id = 'userqueryid'; Table = 'returnedtypecode'; Text = @('fetchxml', 'layoutxml') }
    @{ Kind = 'form'; Set = 'systemforms'; Id = 'formid'; Table = 'objecttypecode'; Text = @('formxml'); EventRows = $true }
    @{ Kind = 'chart'; Set = 'savedqueryvisualizations'; Id = 'savedqueryvisualizationid'; Table = 'primaryentitytypecode'; Text = @('datadescription', 'presentationdescription') }
    @{ Kind = 'personal chart'; Set = 'userqueryvisualizations'; Id = 'userqueryvisualizationid'; Table = 'primaryentitytypecode'; Text = @('datadescription', 'presentationdescription') }
    @{ Kind = 'flow or process'; Plural = 'flows and processes'; Set = 'workflows'; Id = 'workflowid'; Table = 'primaryentity'; Text = @('clientdata', 'xaml'); Filter = 'type eq 1' }
)

# Type as the metadata read names it (AttributeType).
function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) {
        'String' { return 'String' }
        'Memo' { return 'Memo' }
        'Boolean' { return 'Boolean' }
        'Choice' { return 'Picklist' }
        'Lookup' { return 'Lookup' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# One line describing a column for the plan: type and shape.
function Get-SpecText($Spec) {
    switch ($Spec.Kind) {
        'String' { return "text, max length $($Spec.Max)$(if ($Spec.Audited) { ', audited' })$(if ($Spec.Secured) { ', field-secured at create' })" }
        'Memo' { return "multiline text, max length $($Spec.Max)$(if ($Spec.Audited) { ', audited' })$(if ($Spec.Secured) { ', field-secured at create' })$(if ($Spec.Unaudited) { ', not audited' })" }
        'Boolean' { return "yes/no, default No$(if ($Spec.Secured) { ', field-secured at create' })" }
        'Choice' {
            $pairs = for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] }
            return 'choice: ' + ($pairs -join ', ')
        }
        'Lookup' {
            $target = if ($Spec.Target) { $Spec.Target } else { $Table }
            $self = if ($target -eq $Table) { ' (self)' } else { '' }
            return "lookup -> $target$self, relationship $($Spec.Rel), delete = RemoveLink"
        }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for ${Table} (no connection made)" -ForegroundColor Cyan
    $n = 0
    foreach ($s in $Specs) {
        $n++
        Write-Host ("  {0,2}. {1,-24} {2,-9} {3}" -f $n, $s.Column, $s.Kind, (Get-SpecText $s))
    }
    Write-Host ("  {0,2}. alternate key {1} on ({2}) - the executor's atomic claim" -f ($n + 1), $IntentKeySchema, $IntentColumn)
    Write-Host ("  {0,2}. option {1}.{2}: add {3} = {4}; value {5} (onboarding's Migration) is never defined or reused here" -f ($n + 2), $Table, $SourceColumn, $EngineValue, $EngineLabel, $OnboardingValue)
    Write-Host ("  {0,2}. environment variable definition {1} (text, no default value); -Apply never writes its value" -f ($n + 3), $SealStart.Variable)
    Write-Host ("  {0,2}. environment variable definition {1} (text, no default value); -Apply never writes its value" -f ($n + 4), $CloseFinishStart.Variable)
    Write-Host ("  Field security on {0}: '{1}' read=4 create=4 update=4, no other profile. Its only members: the BFF application user(s) {2}" -f (($SecuredSpecs | ForEach-Object { $_.Column }) -join ', '), $WriterProfileName, ($BffApplicationIds -join ', '))
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
    Write-Host "  A part of its own, not in this plan: field security of $ChangingNames (add -SecureChangingValues)"
    Write-Host "  A part of its own, not in this plan: field security of a $PayloadColumn or $FinishedColumn that exists without it, and the auditing of a $PayloadColumn that exists with it (add -SecureCandidatePayload)"
}

# The plan of -SecureCandidatePayload, with no connection at all. Pure.
function Write-CandidatePayloadPlan {
    Write-Host "Plan for the existing columns $PayloadColumn and $FinishedColumn of $Table (no connection made). Nothing else is in this part." -ForegroundColor Cyan
    Write-Host "   1. check that no row holds a value in $PayloadColumn or Yes in $FinishedColumn (read only); rows that do are listed by id and nothing is written"
    $n = 1
    foreach ($s in $CandidateSpecs) { $n++; Write-Host "   $n. $($s.Column) field-secured, then '$WriterProfileName' read=4 create=4 update=4, no other profile" }
    foreach ($s in @($CandidateSpecs | Where-Object { $_.Unaudited })) { $n++; Write-Host "   $n. $($s.Column) not audited: this setting of this column only; both settings are read back" }
    Write-Host "  A missing $FinishedColumn is not created here: the next -Apply without a switch creates it field-secured."
    Write-Host "  The only members of '$WriterProfileName': the BFF application user(s) $($BffApplicationIds -join ', ')"
    Write-Host '  If the grant fails, the column stays field-secured; a re-run grants what is missing.'
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
}

# The plan of -SecureChangingValues, with no connection at all. Pure.
function Write-ChangingValuesPlan {
    Write-Host "Plan for the five changing values of ${Table} (no connection made). Nothing else is in this part." -ForegroundColor Cyan
    Write-Host ("   1. list what names one of them (read only): {0}" -f (($UseSources | ForEach-Object { $_.Plural ?? "$($_.Kind)s" }) -join ', '))
    $n = 1
    foreach ($s in $ChangingSpecs) { $n++; Write-Host ("  {0,2}. {1,-24} field-secured, then '{2}' read=4 create=4 update=4, no other profile" -f $n, $s.Column, $WriterProfileName) }
    Write-Host "  The only members of '$WriterProfileName': the BFF application user(s) $($BffApplicationIds -join ', ')"
    Write-Host '  If a grant fails, that column is set back as it was before the run.'
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
}

# The options of sprk_event.sprk_source as the metadata read gives them. Read only. A global choice is an escalation (expected local).
function Get-SourceOptions {
    $pk = Invoke-Dv -Path "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$SourceColumn')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)"
    if ($pk.OptionSet.IsGlobal) { throw [EscalationException]::new("$Table.$SourceColumn is bound to a GLOBAL choice ($($pk.OptionSet.Name)); expected a local choice. Owner decision needed.") }
    return @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

# Pure. What the sprk_source option step does given the options read: 'insert', 'skip', or throws an EscalationException.
# Value 4 is ignored on purpose (onboarding's): whatever it is, this step neither requires nor touches it.
function Get-SourceOptionStep($Options) {
    $atValue = @($Options | Where-Object { $_.Value -eq $EngineValue })
    $withLabel = @($Options | Where-Object { $_.Label -eq $EngineLabel })
    foreach ($o in $withLabel) {
        if ($o.Value -ne $EngineValue) {
            throw [EscalationException]::new("$Table.$SourceColumn already has the label '$EngineLabel' as value $($o.Value), but this task needs $EngineValue. Owner decision needed.")
        }
    }
    if ($atValue.Count -gt 0) {
        if ($atValue[0].Label -ne $EngineLabel) {
            throw [EscalationException]::new("$Table.$SourceColumn value $EngineValue is labelled '$($atValue[0].Label)', expected '$EngineLabel'. Owner decision needed.")
        }
        return 'skip'
    }
    return 'insert'
}

function Add-SourceEngineOption {
    $have = Get-SourceOptions
    Write-Host ("  current options: {0}" -f (($have | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '))
    $step = Get-SourceOptionStep $have
    $tag = "$SourceColumn=$EngineValue"
    if ($step -eq 'skip') { $script:Skipped.Add($tag); Write-Host "  skipped  $SourceColumn $EngineValue $EngineLabel (exists)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Created.Add($tag); Write-Host "  WOULD INSERT $SourceColumn option $EngineValue $EngineLabel" -ForegroundColor Cyan; return }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } -Body @{
            EntityLogicalName = $Table; AttributeLogicalName = $SourceColumn; Value = $EngineValue; Label = (New-Label $EngineLabel)
            SolutionUniqueName = $SolutionUniqueName
        } | Out-Null
    } catch {
        # A stale read hid an option that is already there: the refusal is authoritative, confirm it on a settled read.
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        $found = $null
        for ($i = 0; $i -lt 12 -and -not $found; $i++) {
            $found = Get-SourceOptions | Where-Object { $_.Value -eq $EngineValue -and $_.Label -eq $EngineLabel }
            if (-not $found) { Start-Sleep -Seconds 5 }
        }
        if (-not $found) { throw }
        $script:Skipped.Add($tag); Write-Host "  skipped  $SourceColumn $EngineValue $EngineLabel (exists, found via create refusal)" -ForegroundColor Yellow
        return
    }
    $script:Created.Add($tag); Write-Host "  INSERTED $SourceColumn option $EngineValue $EngineLabel" -ForegroundColor Green
}

# One column from the list, through the shared helpers (each is check-then-create).
function Add-SpecColumn($Spec) {
    switch ($Spec.Kind) {
        'String' {
            $def = New-StringDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max
            if ($Spec.Secured) { $def.IsSecured = $true }
            if ($Spec.Audited) { $def.IsAuditEnabled = @{ Value = $true; CanBeChanged = $true; ManagedPropertyLogicalName = 'canmodifyauditsettings' } }
            Add-Column $Spec.Column $def 'String'
        }
        'Memo' {
            $def = New-MemoDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max
            if ($Spec.Secured) { $def.IsSecured = $true }
            if ($Spec.Unaudited) { $def.IsAuditEnabled = @{ Value = $false; CanBeChanged = $true; ManagedPropertyLogicalName = 'canmodifyauditsettings' } }
            Add-Column $Spec.Column $def 'Memo'
        }
        'Boolean' {
            $def = @{
                '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; SchemaName = $Spec.Schema; RequiredLevel = @{ Value = 'None' }; DefaultValue = $false
                DisplayName = New-Label $Spec.Display; Description = New-Label $Spec.Desc
                OptionSet = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanOptionSetMetadata'; TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') } }
            }
            if ($Spec.Secured) { $def.IsSecured = $true }
            Add-Column $Spec.Column $def 'Boolean'
        }
        'Choice' { Add-LocalChoice -Column $Spec.Column -Schema $Spec.Schema -Display $Spec.Display -Description $Spec.Desc -Labels $Spec.Labels }
        'Lookup' {
            $target = if ($Spec.Target) { $Spec.Target } else { $Table }
            Add-Lookup -Column $Spec.Column -SchemaName $Spec.Schema -RelSchema $Spec.Rel -Target $target -Display $Spec.Display -Description $Spec.Desc `
                -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The options of a local choice column as value + label pairs (read only), as an array (empty when the column genuinely has none), or
# $null when the options could not be read (the metadata read found nothing after its retries). The caller must tell the two apart: an
# empty list is a finding about the column, a failed read says nothing about it. The unary comma keeps an empty array from vanishing
# into $null on return.
function Get-ChoiceOptions([string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal)" -Retries 3
    if (-not $pk -or -not $pk.OptionSet) { return $null }
    return , @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

# Pure. The gap for a choice column given the options read ($null = the read failed, see Get-ChoiceOptions), or $null when there is none.
# The options must be exactly the planned value + label pairs (values 100000000 upward in the planned order, as Add-LocalChoice creates
# them): the same labels on other values would pass a label-only check and still break every consumer that stores the value. Labels are
# compared case-sensitively (-cnotin; -notin ignores case): 'active' is not the planned 'Active' and consumers display the label.
function Get-ChoiceGap($Spec, $Options) {
    if ($null -eq $Options) { return "$Table.$($Spec.Column) options could not be read (the metadata read returned nothing), so they were not compared with the plan" }
    $want = @(for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] })
    $have = @($Options | ForEach-Object { '{0}={1}' -f $_.Value, $_.Label })
    if ($have.Count -ne $want.Count -or @($have | Where-Object { $_ -cnotin $want }).Count -gt 0) {
        return "$Table.$($Spec.Column) has options [$($have -join ', ')], expected [$($want -join ', ')]"
    }
    return $null
}

# Pure. The gap for the intent alternate key given the keys read, or $null. Matches the key the way Add-AlternateKey does, so -Verify
# agrees with what -Apply would do: by schema name first (its attributes must then be the intent column), else by its attributes
# (a key already on sprk_intentkey under another name is accepted and skipped by -Apply, so it is no gap here).
function Get-IntentKeyGap($Keys) {
    $want = $IntentColumn
    $byName = @($Keys) | Where-Object { $_.SchemaName -eq $IntentKeySchema } | Select-Object -First 1
    $key = $byName
    if (-not $key) { $key = @($Keys) | Where-Object { (@($_.KeyAttributes | Sort-Object) -join ',') -eq $want } | Select-Object -First 1 }
    if (-not $key) { return "alternate key $IntentKeySchema does not exist on $Table" }
    if ($byName -and (@($byName.KeyAttributes | Sort-Object) -join ',') -ne $want) { return "alternate key $IntentKeySchema is on [$(@($byName.KeyAttributes) -join ', ')], expected [$want]" }
    if ($key.EntityKeyIndexStatus -ne 'Active') { return "alternate key $($key.SchemaName) index is '$($key.EntityKeyIndexStatus)', not Active" }
    return $null
}

# Before any write: an existing choice column must hold exactly the planned value + label pairs. Add-LocalChoice (shared with the
# ebilling scripts, so unchanged) accepts an existing choice on its LABELS alone, but the stored value is what consumers read. Checking
# every choice up front means a mismatch stops the run before it has created anything (exit 2, an owner decision).
function Assert-ExistingChoicesMatch {
    foreach ($s in @($Specs | Where-Object { $_.Kind -eq 'Choice' })) {
        if (-not (Get-Attr $Table $s.Column)) { continue }
        $options = Get-ChoiceOptions $s.Column
        # A failed read is an error (exit 1, nothing written, re-run), not an owner decision: it says nothing about the options.
        if ($null -eq $options) { throw "$(Get-ChoiceGap $s $null). Nothing was written; re-run when the metadata is readable." }
        $choiceGap = Get-ChoiceGap $s $options
        if ($choiceGap) { throw [EscalationException]::new("$choiceGap. Editing or removing options needs an owner decision.") }
    }
}

# -- Field security (task 405h) -----------------------------------------------------------------------------------------------

# The writer profile's row and every way it is not exactly as required (one profile; its members exactly the BFF application users).
# A member is named by its id only. Read only.
function Get-WriterProfile {
    $problems = [System.Collections.Generic.List[string]]::new()
    $found = @((Invoke-Dv "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$WriterProfileName'").value)
    if ($found.Count -ne 1) {
        $problems.Add("field security profile '$WriterProfileName': $($found.Count) found, expected 1 (Deploy-RulesPolicyStoreSchema.ps1 creates it)")
        return @{ Id = $null; Problems = $problems }
    }
    $id = "$($found[0].fieldsecurityprofileid)"
    $users = @((Invoke-Dv "fieldsecurityprofiles($id)/systemuserprofiles_association?`$select=systemuserid,applicationid").value)
    foreach ($appId in $BffApplicationIds) {
        if (@($users | Where-Object { "$($_.applicationid)".ToLowerInvariant() -eq $appId }).Count -eq 0) { $problems.Add("BFF application $appId is not a member of '$WriterProfileName'") }
    }
    foreach ($u in $users) {
        if ("$($u.applicationid)".ToLowerInvariant() -notin $BffApplicationIds) { $problems.Add("'$WriterProfileName' has member '$($u.systemuserid)', which is not one of the BFF application users") }
    }
    foreach ($t in @((Invoke-Dv "fieldsecurityprofiles($id)/teamprofiles_association?`$select=teamid").value)) {
        $problems.Add("'$WriterProfileName' has team '$($t.teamid)' as a member; only the BFF application users may be members")
    }
    return @{ Id = $id; Problems = $problems }
}

# The permissions on one column: whether the writer profile has a row, and every row that is not as required. A permission value is 4
# (allowed) or 0 (not allowed). Any access of any other profile is a problem, except the platform's System Administrator profile. Read only.
function Get-ColumnGrantState([string]$Column, [string]$WriterId) {
    $problems = [System.Collections.Generic.List[string]]::new()
    $granted = $false
    foreach ($p in @((Invoke-Dv "fieldpermissions?`$select=canread,cancreate,canupdate,_fieldsecurityprofileid_value&`$expand=fieldsecurityprofileid(`$select=name)&`$filter=entityname eq '$Table' and attributelogicalname eq '$Column'").value)) {
        $profileId = "$($p._fieldsecurityprofileid_value)"
        $access = "read=$([int]$p.canread) create=$([int]$p.cancreate) update=$([int]$p.canupdate)"
        if ($WriterId -and $profileId -eq $WriterId) {
            $granted = $true
            if ($access -ne 'read=4 create=4 update=4') { $problems.Add("'$WriterProfileName' on $Table.$Column is $access, expected read=4 create=4 update=4") }
        }
        elseif ($profileId -ne $SystemAdminProfileId -and $access -ne 'read=0 create=0 update=0') {
            $problems.Add("profile '$($p.fieldsecurityprofileid.name)' ($profileId) is granted $Table.$Column ($access); only '$WriterProfileName' may be")
        }
    }
    return @{ Granted = $granted; Problems = $problems }
}

function Get-SecurityState([string]$Column) { return Get-Attr $Table $Column 'LogicalName,AttributeType,IsSecured,IsAuditEnabled,MetadataId,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate' }

# Whether the column is shared on single records, or $null when it is not. A share names the column by its metadata id (attributeid). Read
# only; a failed read throws.
function Get-ColumnShareGap([string]$Column, $Attribute) {
    if (-not $Attribute.MetadataId) { throw "the metadata id of $Table.$Column could not be read, so its shares cannot be checked" }
    $shares = @((Invoke-Dv "principalobjectattributeaccessset?`$select=principalobjectattributeaccessid&`$filter=attributeid eq $($Attribute.MetadataId)").value)
    if ($shares.Count -gt 0) { return "$Table.$Column is shared on single records ($($shares.Count) principalobjectattributeaccess row(s)), expected none" }
    return $null
}

# Why an existing column cannot be secured by -SecureChangingValues or -SecureCandidatePayload, or $null when it can. Pure.
function Get-ChangingColumnProblem($Spec, $Attribute) {
    if (-not $Attribute) { return "$Table.$($Spec.Column) does not exist (-Apply without $(if ($Spec.Changing) { '-SecureChangingValues' } else { '-SecureCandidatePayload' }) creates it)" }
    if ($Attribute.AttributeType -ne (Get-SpecAttributeType $Spec)) { return "$Table.$($Spec.Column) is '$($Attribute.AttributeType)', expected $(Get-SpecAttributeType $Spec)" }
    if (-not ($Attribute.CanBeSecuredForRead -and $Attribute.CanBeSecuredForCreate -and $Attribute.CanBeSecuredForUpdate)) { return "$Table.$($Spec.Column) cannot be field-secured for read, create and update" }
    return $null
}

# Before any write: the profile, its members and what already exists of each secured column must be as required (exit 2, an owner
# decision). A missing column or a missing permission of the writer profile is what -Apply adds, so neither is a problem here. The changing
# values and -SecureCandidatePayload are the other way round: they never create a column, so it must exist, and securing it is what they do.
function Assert-FieldSecurityReady($Columns = $SecuredSpecs) {
    $writer = Get-WriterProfile
    $problems = @($writer.Problems)
    foreach ($s in $Columns) {
        $attr = Get-SecurityState $s.Column
        if ($s.Changing -or $SecureCandidatePayload) { $unfit = Get-ChangingColumnProblem $s $attr; if ($unfit) { $problems += $unfit } }
        elseif ($attr -and $attr.IsSecured -ne $true) { $problems += "$Table.$($s.Column) exists and is not field-secured; $(if ($s.Column -in $PayloadColumn, $FinishedColumn) { 'run -Apply -SecureCandidatePayload first' } else { 'it must be secured from the moment it is created' })" }
        if ($attr -and $SecureCandidatePayload -and $s.Unaudited) {
            # A failed read is an error (exit 1, nothing written, re-run), not an owner decision.
            if ($attr.IsAuditEnabled.Value -isnot [bool]) { throw "$(Get-AuditGap $s $attr). Nothing was written; re-run when the metadata is readable" }
            if ($attr.IsAuditEnabled.Value -and $attr.IsAuditEnabled.CanBeChanged -eq $false) { $problems += "the audit setting of $Table.$($s.Column) cannot be changed" }
        }
        if ($attr) { $shareGap = Get-ColumnShareGap $s.Column $attr; if ($shareGap) { $problems += $shareGap } }
        $problems += @((Get-ColumnGrantState $s.Column $writer.Id).Problems)
    }
    if ($problems.Count -gt 0) { throw [EscalationException]::new("The field security of $(($Columns | ForEach-Object { $_.Column }) -join ', ') cannot be set as required:`n    - $($problems -join "`n    - ")`n    This script never changes a profile, its members, an existing permission$(if ($Columns[0].Changing) { ' or a share' } else { ', a share or an existing column' }). Owner decision needed.") }
    $script:WriterId = $writer.Id
}

# The column was just created, was there, or was just secured: it must READ as secured before anything else is done with it.
function Assert-ColumnSecured($Spec) {
    $Column = $Spec.Column
    for ($i = 0; $i -lt 12; $i++) {
        $attr = Get-SecurityState $Column
        if ($attr -and $attr.IsSecured -eq $true) { return }
        Start-Sleep -Seconds 5
    }
    if ($Spec.Changing -or $SecureCandidatePayload) { throw [EscalationException]::new("$Table.$Column was set to field-secured but does not read as field-secured. It was not granted to any profile. Owner decision needed.") }
    throw [EscalationException]::new("$Table.$Column was created but does not read as field-secured. It was not granted to any profile. No build that uses it may be deployed. Owner decision needed.")
}

# The writer profile's permission on one secured column. A failure leaves the column secured, on purpose; for a changing value the caller
# (Protect-ExistingColumn) sets the column back.
function Grant-SecuredColumn($Spec) {
    $tag = "$Table.$($Spec.Column)"
    $what = "permission of '$WriterProfileName' on $tag"
    if ((Get-ColumnGrantState $Spec.Column $script:WriterId).Granted) { $script:Skipped.Add($what); Write-Host "  skipped  $what (exists, read=4 create=4 update=4)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Created.Add($what); Write-Host "  WOULD GRANT $what (read=4 create=4 update=4)" -ForegroundColor Cyan; return }
    Assert-ColumnSecured $Spec
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                entityname = $Table; attributelogicalname = $Spec.Column; canread = 4; cancreate = 4; canupdate = 4
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($($script:WriterId))"
            } | Out-Null
            break
        } catch {
            # The field-permission service sees a new column late: "is NOT secured" (0x8004f508) or "doesn't contain attribute". Retry those only.
            if ($attempt -lt 12 -and $_.Exception.Message -match "0x8004f508|does(n't| not) contain attribute") { Start-Sleep -Seconds 5; continue }
            if ($Spec.Changing) { throw "the grant of $tag failed: $($_.Exception.Message). Fix the cause and re-run -Apply -SecureChangingValues, which does what is missing" }
            throw "the grant failed: $($_.Exception.Message). $tag is left field-secured on purpose: do not un-secure it. Fix the cause and re-run -Apply$(if ($SecureCandidatePayload) { ' -SecureCandidatePayload' }), which grants what is missing"
        }
    }
    $script:Created.Add($what); Write-Host "  GRANTED  $what (read=4 create=4 update=4)" -ForegroundColor Green
}

# -- The five changing values (task 405h slice 6) ------------------------------------------------------------------------------

# Every row of one query, over all its pages. An answer without a list of rows is a failed read, never an empty list.
function Get-AllRows([string]$Path) {
    $rows = [System.Collections.Generic.List[object]]::new()
    for ($next = $Path; $next; $next = $page.'@odata.nextLink') {
        $page = Invoke-Dv -Path $next -ExtraHeaders @{ Prefer = 'odata.maxpagesize=250' }
        if (-not $page -or -not $page.PSObject.Properties['value']) { throw "the answer to $Path holds no list of rows" }
        foreach ($row in @($page.value)) { $rows.Add($row) }
    }
    return , $rows
}

# Pure. The changing values a definition names, also inside a longer name such as sprk_confidencebandname (the display text of a choice).
# The one name that only starts alike is another table's: sprk_completionoutcomes on the event type.
function Get-NamedChangingValue([string]$Text) {
    return @($ChangingSpecs | ForEach-Object { $_.Column } | Where-Object { $Text -match "$_(?!s)" })
}

# What names the changing values in the environment. Read only; throws when a kind could not be read, so that an answer with nothing in it is
# never taken for "nothing names them". On another table a column can have the same name (sprk_runid), so a definition that is not on
# sprk_event and does not name it is reported apart, never left out.
function Get-ChangingValueUse {
    $use = @{ Counts = [ordered]@{}; Found = [System.Collections.Generic.List[string]]::new(); Elsewhere = [System.Collections.Generic.List[string]]::new(); NoText = [System.Collections.Generic.List[string]]::new() }
    foreach ($source in $UseSources) {
        $filter = if ($source.Filter) { "&`$filter=$($source.Filter)" } else { '' }
        try { $rows = Get-AllRows "$($source.Set)?`$select=$($source.Id),name,$($source.Table),$($source.Text -join ',')$filter" }
        catch { throw "the $($source.Plural ?? "$($source.Kind)s") could not be read: $($_.Exception.Message)" }
        $withText = 0
        $onEvent = 0
        foreach ($row in $rows) {
            $text = ($source.Text | ForEach-Object { "$($row.$_)" }) -join "`n"
            $line = "$($source.Kind) '$($row.name)' ($($row.($source.Id))) on $($row.($source.Table))"
            if ([string]::IsNullOrWhiteSpace($text)) { $use.NoText.Add($line); continue }
            $withText++
            $isEvent = $row.($source.Table) -eq $Table
            if ($isEvent) { $onEvent++ }
            $named = Get-NamedChangingValue $text
            if ($named.Count -eq 0) { continue }
            if ($isEvent -or $text -match "${Table}s?(?![a-z0-9_])") { $use.Found.Add("${line}: $($named -join ', ')") } else { $use.Elsewhere.Add("${line}: $($named -join ', ')") }
        }
        if ($source.EventRows -and $onEvent -eq 0) { throw "no $($source.Kind) of $Table was in the answer, so the signed-in account cannot read them all" }
        if ($rows.Count -gt 0 -and $withText -eq 0) { throw "$($rows.Count) $($source.Kind)(s) were in the answer, none with its definition, so the signed-in account cannot read them" }
        $use.Counts[$source.Kind] = $rows.Count
    }
    return $use
}

function Write-ChangingValueUse {
    Write-Host "What names $ChangingNames (read only)" -ForegroundColor Cyan
    try { $use = Get-ChangingValueUse } catch { throw "THE LIST COULD NOT BE READ, so it is not known what names these columns: $($_.Exception.Message). Nothing was written. Fix the cause and run again" }
    Write-Host ("  read: {0}" -f (($use.Counts.Keys | ForEach-Object { "$_ $($use.Counts[$_])" }) -join ', '))
    if ($use.Found.Count -eq 0) { Write-Host '  NAMED BY: none of the definitions read.' -ForegroundColor Green }
    else {
        Write-Host "  NAMED BY $($use.Found.Count). A person who is not in '$WriterProfileName' reads the column as empty there once it is field-secured:" -ForegroundColor Yellow
        foreach ($line in $use.Found) { Write-Host "    $line" -ForegroundColor Yellow }
    }
    if ($use.Elsewhere.Count -gt 0) { Write-Host "  The same column name, without $Table in the definition ($($use.Elsewhere.Count)); most likely another table's column:"; foreach ($line in $use.Elsewhere) { Write-Host "    $line" } }
    if ($use.NoText.Count -gt 0) { Write-Host "  No definition in the answer, to be checked by hand ($($use.NoText.Count)):" -ForegroundColor Yellow; foreach ($line in $use.NoText) { Write-Host "    $line" -ForegroundColor Yellow } }
    Write-Host '  The list holds published definitions as the signed-in account reads them. Personal views and charts of other people, flows that are not in Dataverse, reports and grid configuration rows are not in it.'
    Write-Host ''
}

# One setting of an existing column, IsSecured or IsAuditEnabled: the attribute as it is read, sent back with that one value changed.
function Set-ColumnSetting($Spec, [ValidateSet('IsSecured', 'IsAuditEnabled')][string]$Setting, [bool]$Value) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($Spec.Column)')/Microsoft.Dynamics.CRM.$(Get-SpecAttributeType $Spec)AttributeMetadata"
    # The options of a choice or a yes/no are a navigation property the plain read leaves out. If the platform refuses the attribute without them, send it once
    # more with them, as Deploy-EbillingProcedureSchema.ps1 does.
    foreach ($query in @('') + @(if ($Spec.Kind -in 'Choice', 'Boolean') { '?$expand=OptionSet' })) {
        $attribute = Get-DvOrNull "$path$query" -Retries 4
        if (-not $attribute) { throw "$Table.$($Spec.Column) was not found" }
        if ($Setting -eq 'IsSecured') { $attribute.IsSecured = $Value }
        else {
            # The whole definition is sent, so a late answer from before the column was secured would take that back: wait for one that has it.
            for ($i = 0; $i -lt 12 -and $attribute.IsSecured -ne $true; $i++) { Start-Sleep -Seconds 5; $attribute = Get-DvOrNull "$path$query" -Retries 4 }
            if ($attribute.IsSecured -ne $true) { throw "$Table.$($Spec.Column) does not read as field-secured, so its audit setting was not changed" }
            $attribute.IsAuditEnabled.Value = $Value
        }
        try { Invoke-Dv -Path $path -Method 'PUT' -Body $attribute -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null; return }
        catch { $refusal = $_ }
    }
    throw $refusal
}

function Publish-Table {
    Invoke-Dv -Path 'PublishXml' -Method POST -Body @{
        ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>"
    } | Out-Null
}

# Secures one existing column and grants it to the writers. When that fails, a column this run secured is set back as it was.
function Protect-ExistingColumn($Spec) {
    $what = "$Table.$($Spec.Column) field-secured"
    if ((Get-SecurityState $Spec.Column).IsSecured -eq $true) {
        $script:Skipped.Add($what); Write-Host "  skipped  $what (is so already)" -ForegroundColor Yellow
        Grant-SecuredColumn $Spec
        return
    }
    if ($DryRun) { $script:Changed.Add($what); Write-Host "  WOULD SET $what" -ForegroundColor Cyan; Grant-SecuredColumn $Spec; return }
    try {
        Set-ColumnSetting $Spec 'IsSecured' $true
        Assert-ColumnSecured $Spec
        Grant-SecuredColumn $Spec
    } catch {
        $cause = $_
        $undoError = $null
        try { Set-ColumnSetting $Spec 'IsSecured' $false } catch { $undoError = $_.Exception.Message }
        try { Publish-Table; $now = (Get-SecurityState $Spec.Column).IsSecured } catch { $now = $null; $undoError = $_.Exception.Message }
        if ($now -eq $false) { Write-Host "  SET BACK $Table.$($Spec.Column) as it was before this run: not field-secured" -ForegroundColor Yellow }
        else { Write-Host "  RECOVERY REQUIRED: $Table.$($Spec.Column) could not be set back as it was$(if ($undoError) { " ($undoError)" }). Re-run -Apply -SecureChangingValues, which grants what is missing, or clear column security on it and publish $Table." -ForegroundColor Red }
        throw $cause
    }
    $script:Changed.Add($what); Write-Host "  SET      $what" -ForegroundColor Green
}

# The columns -SecureCandidatePayload works on: the payload always, the finished marker when it exists. A missing one is left to -Apply.
function Get-CandidateSpecsInScope {
    if (Get-Attr $Table $FinishedColumn) { return $CandidateSpecs }
    Write-Host "  $Table.$FinishedColumn does not exist: the next -Apply without -SecureCandidatePayload creates it field-secured" -ForegroundColor Yellow
    return @($CandidateSpecs | Where-Object { $_.Column -ne $FinishedColumn })
}

# -SecureCandidatePayload: no row may hold a value before a column is secured. Rows that do are listed by id, never with the value.
function Assert-CandidateColumnEmpty([string]$Column) {
    if ((Get-SecurityState $Column).IsSecured -eq $true) { return }
    $value = if ($Column -eq $FinishedColumn) { 'Yes' } else { 'a value' }
    $rows = Get-AllRows "${Table}s?`$select=${Table}id&`$filter=$($CandidateValueFilter[$Column])"
    if ($rows.Count -eq 0) { Write-Host "  no row of $Table holds $value in $Column" -ForegroundColor Green; return }
    foreach ($row in $rows) { Write-Host "    $Table $($row."${Table}id")" -ForegroundColor Yellow }
    throw [EscalationException]::new("$($rows.Count) row(s) of $Table hold $value in $Column (listed above). The column is secured only while it is empty. Nothing was written. Owner decision needed.")
}

# Secures one existing candidate column and grants it to the writers. A failure after the securing leaves it secured, as with the seal column.
function Protect-CandidateColumn($Spec) {
    $what = "$Table.$($Spec.Column) field-secured"
    if ((Get-SecurityState $Spec.Column).IsSecured -eq $true) { $script:Skipped.Add($what); Write-Host "  skipped  $what (is so already)" -ForegroundColor Yellow }
    elseif ($DryRun) { $script:Changed.Add($what); Write-Host "  WOULD SET $what" -ForegroundColor Cyan }
    else {
        Set-ColumnSetting $Spec 'IsSecured' $true
        Assert-ColumnSecured $Spec
        $script:Changed.Add($what); Write-Host "  SET      $what" -ForegroundColor Green
    }
    Grant-SecuredColumn $Spec
}

# Pure. What is wrong with the auditing of a column that is not to be audited, or $null. A setting that was not read is never taken for "off".
function Get-AuditGap($Spec, $Attribute) {
    if ($Attribute.IsAuditEnabled.Value -isnot [bool]) { return "the audit setting of $Table.$($Spec.Column) could not be read" }
    if ($Attribute.IsAuditEnabled.Value) { return "$Table.$($Spec.Column) is audited, expected not audited (-Apply -SecureCandidatePayload turns it off)" }
    return $null
}

# Turns the auditing of one existing column off, and nothing else, then reads the column back: field-secured still, and not audited.
function Disable-ColumnAudit($Spec) {
    $what = "$Table.$($Spec.Column) not audited"
    if ((Get-SecurityState $Spec.Column).IsAuditEnabled.Value -eq $false) { $script:Skipped.Add($what); Write-Host "  skipped  $what (is so already)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Changed.Add($what); Write-Host "  WOULD SET $what" -ForegroundColor Cyan; return }
    Set-ColumnSetting $Spec 'IsAuditEnabled' $false
    for ($i = 0; $i -lt 12; $i++) {
        $now = Get-SecurityState $Spec.Column
        if ($now.IsSecured -eq $true -and -not (Get-AuditGap $Spec $now)) { $script:Changed.Add($what); Write-Host "  SET      $what (field-secured still)" -ForegroundColor Green; return }
        Start-Sleep -Seconds 5
    }
    throw [EscalationException]::new("the auditing of $Table.$($Spec.Column) was turned off, but the column does not read as field-secured and not audited. Run -Verify. Owner decision needed.")
}

# Part 3 of -Verify: 'applied', 'not applied' (none of the five is field-secured), or 'gaps', with each gap. Read only.
function Get-ChangingValuesState {
    $writer = Get-WriterProfile
    $applied = [System.Collections.Generic.List[string]]::new()
    $missing = [System.Collections.Generic.List[string]]::new()
    $gaps = [System.Collections.Generic.List[string]]::new()
    $anySecured = $false
    foreach ($p in $writer.Problems) { $gaps.Add($p) }
    foreach ($s in $ChangingSpecs) {
        $attr = Get-SecurityState $s.Column
        $unfit = Get-ChangingColumnProblem $s $attr
        $columnGaps = @(if ($unfit) { $unfit }; if ($attr) { Get-SecurityGaps $s $attr $writer.Id })
        if ($attr -and $attr.IsSecured -eq $true) { $anySecured = $true }
        if ($columnGaps.Count -eq 0) { $applied.Add($s.Column) } else { $missing.Add($s.Column) }
        foreach ($g in $columnGaps) { $gaps.Add($g) }
    }
    return @{ State = $(if (-not $anySecured) { 'not applied' } elseif ($gaps.Count -eq 0) { 'applied' } else { 'gaps' }); Applied = $applied; Missing = $missing; Gaps = $gaps }
}

# -- The recorded starts: of sealing (task 405h) and of finishing closes (task 405as) ------------------------------------------

# One request, sent once (a POST when there is a body). Its answer is needed as it was sent: the Date header (Dataverse's own time, RFC
# 9110: UTC, whole seconds) and the body's text. Invoke-Dv gives neither (no headers, and its JSON reader turns a text that looks like an
# instant into a DateTime), and it repeats a failed create after a wait, by which time the start in the body would be old.
function Invoke-DvOnce([string]$Path, $Body = $null) {
    $request = @{
        Uri = "$($State.ApiBase)/$Path"; Method = 'GET'
        Headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; 'Cache-Control' = 'no-cache' }
    }
    if ($null -ne $Body) { $request.Method = 'POST'; $request.Body = ($Body | ConvertTo-Json -Compress); $request.ContentType = 'application/json; charset=utf-8' }
    try { $response = Invoke-WebRequest @request }
    catch { throw "API error ($($request.Method) $Path): $($_.Exception.Message) $($_.ErrorDetails.Message)" }
    $now = [datetimeoffset]::MinValue
    if (-not [datetimeoffset]::TryParseExact("$(@($response.Headers['Date'])[0])", 'r', [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$now)) { throw 'the response of Dataverse carries no readable Date header' }
    return @{ Now = $now; Content = "$($response.Content)" }
}

function Get-StartDefinitions($Start) {
    return , @((Invoke-Dv "environmentvariabledefinitions?`$select=environmentvariabledefinitionid,schemaname,type,defaultvalue&`$filter=schemaname eq '$($Start.Variable)'").value)
}

# What the environment holds: the definition rows and, when there is exactly one, its value rows (every column as text, '' when it has no
# value) with Dataverse's own time at that read. Read only; a failed read throws.
function Get-StartState($Start) {
    $startState = @{ Definitions = (Get-StartDefinitions $Start); Values = @(); Now = $null }
    if ($startState.Definitions.Count -eq 1) {
        $answer = Invoke-DvOnce "environmentvariablevalues?`$select=environmentvariablevalueid,value,createdon,modifiedon,overriddencreatedon&`$filter=_environmentvariabledefinitionid_value eq $($startState.Definitions[0].environmentvariabledefinitionid)"
        $startState.Now = $answer.Now
        $startState.Values = @(foreach ($row in [System.Text.Json.JsonDocument]::Parse($answer.Content).RootElement.GetProperty('value').EnumerateArray()) {
                $columns = @{}
                foreach ($property in $row.EnumerateObject()) { $columns[$property.Name] = $property.Value.ToString() }
                $columns
            })
    }
    return $startState
}

# Pure. A text as a UTC instant, or $null when it is not in the one form this script writes and Dataverse returns: yyyy-MM-ddTHH:mm:ssZ.
function ConvertTo-Instant([string]$Text) {
    $instant = [datetimeoffset]::MinValue
    if ([datetimeoffset]::TryParseExact($Text, "yyyy-MM-dd'T'HH:mm:ss'Z'", [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$instant)) { return $instant }
    return $null
}

# Pure. What is wrong with an existing definition, or $null (also when there is none).
function Get-StartDefinitionGap($Start, $StartState) {
    if ($StartState.Definitions.Count -gt 1) { return "$($StartState.Definitions.Count) environment variable definitions are named $($Start.Variable), expected 1" }
    if ($StartState.Definitions.Count -eq 0) { return $null }
    if ([int]$StartState.Definitions[0].type -ne $EnvironmentVariableString) { return "environment variable $($Start.Variable) has type $($StartState.Definitions[0].type), expected $EnvironmentVariableString (text)" }
    if (-not [string]::IsNullOrEmpty("$($StartState.Definitions[0].defaultvalue)")) { return "environment variable $($Start.Variable) has a default value; it must have none" }
    return $null
}

# Pure. THE rule for a valid start, for -Verify and for the switch that records it: every way the state differs from one start, recorded
# once; empty when the start is valid.
function Get-StartGaps($Start, $StartState) {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $definitionGap = Get-StartDefinitionGap $Start $StartState
    if ($definitionGap) { $gaps.Add($definitionGap); return , $gaps }
    if ($StartState.Values.Count -eq 0) { $gaps.Add("the $($Start.Start) is not recorded ($($Start.Variable) has no value$(if ($StartState.Definitions.Count -eq 0) { ' and no definition' }))"); return , $gaps }
    if ($StartState.Values.Count -gt 1) { $gaps.Add("$($Start.Variable) has $($StartState.Values.Count) values, expected 1"); return , $gaps }
    $row = $StartState.Values[0]
    $instant = ConvertTo-Instant $row.value
    $created = ConvertTo-Instant $row.createdon
    $modified = ConvertTo-Instant $row.modifiedon
    if ($row.environmentvariablevalueid -ne $Start.ValueId) { $gaps.Add("the value row of $($Start.Variable) does not have the id $($Start.Mode) gives it") }
    if ($null -eq $created) { $gaps.Add("the value row of $($Start.Variable) has no readable createdon") }
    if ($null -eq $modified) { $gaps.Add("the value row of $($Start.Variable) has no readable modifiedon") }
    if (-not $row.ContainsKey('overriddencreatedon')) { $gaps.Add("the overriddencreatedon of the value row of $($Start.Variable) could not be read") }
    elseif ($row.overriddencreatedon) { $gaps.Add("the value row of $($Start.Variable) has an overriddencreatedon, expected none") }
    if ($null -ne $created -and $null -ne $modified -and $modified -ne $created) { $gaps.Add("the value row of $($Start.Variable) was modified after it was created") }
    if ($null -eq $instant) { $gaps.Add("the value of $($Start.Variable) is not a valid UTC instant (yyyy-MM-ddTHH:mm:ssZ)"); return , $gaps }
    if ($instant -gt $StartState.Now) { $gaps.Add("the value of $($Start.Variable) is in the future, compared with Dataverse's own time") }
    if ($null -ne $created -and ($instant - $created).Duration() -gt $StartTolerance) { $gaps.Add("the value of $($Start.Variable) is more than one minute from the time its row was created") }
    return , $gaps
}

function Add-StartDefinition($Start) {
    if ((Get-StartDefinitions $Start).Count -gt 0) { $script:Skipped.Add($Start.Variable); Write-Host "  skipped  $($Start.Variable) (exists)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Created.Add($Start.Variable); Write-Host "  WOULD CREATE environment variable definition $($Start.Variable) (text, no default value)" -ForegroundColor Cyan; return }
    Invoke-Dv -Path 'environmentvariabledefinitions' -Method POST -ExtraHeaders $State.SolutionHeader -Body @{
        schemaname = $Start.Variable; displayname = $Start.Display; type = $EnvironmentVariableString
        description = $Start.Desc
    } | Out-Null
    $script:Created.Add($Start.Variable); Write-Host "  CREATED  environment variable definition $($Start.Variable) (text, no default value)" -ForegroundColor Green
}

# Records the start when the environment has none. Reports success only for a valid start (Get-StartGaps); otherwise throws
# with every gap. Never replaces or deletes a value.
function Set-Start($Start) {
    $before = Get-StartState $Start
    if ($before.Definitions.Count -eq 0) { throw "there is no environment variable definition $($Start.Variable). Run -Apply first, which creates it" }
    $wrote = $false
    if ($before.Values.Count -eq 0 -and -not (Get-StartDefinitionGap $Start $before)) {
        $now = (Invoke-DvOnce 'WhoAmI').Now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [cultureinfo]::InvariantCulture)
        try {
            # No solution header: the value belongs to the environment and is never part of a solution.
            Invoke-DvOnce 'environmentvariablevalues' @{
                environmentvariablevalueid = $Start.ValueId; value = $now
                'EnvironmentVariableDefinitionId@odata.bind' = "/environmentvariabledefinitions($($before.Definitions[0].environmentvariabledefinitionid))"
            } | Out-Null
            $wrote = $true
        } catch {
            # Another run recorded it in between (or an earlier attempt of this request arrived): the stored time stands.
            if (-not ((Test-DuplicateRefusal $_.Exception.Message -Loose) -or $_.Exception.Message -match '0x80040237')) { throw }
        }
    }
    $after = Get-StartState $Start
    $startGaps = Get-StartGaps $Start $after
    if ($startGaps.Count -gt 0) { throw "there is no valid $($Start.Start):`n    - $($startGaps -join "`n    - ")`n    $(if (-not $wrote) { 'Nothing was written. ' })This script never replaces or deletes a value. Owner decision needed" }
    if ($wrote) { Write-Host "RECORDED: $($Start.Started) on $($after.Values[0].value) in this environment (value row created on $($after.Values[0].createdon))." -ForegroundColor Green }
    else { Write-Host "ALREADY RECORDED: $($Start.Started) on $($after.Values[0].value) in this environment. Nothing was changed." -ForegroundColor Green }
}

# Every way the field security of one existing column differs from what it must be. Read only. Auditing belongs to a column this script
# creates secured; -SecureChangingValues does not change it, so it is not asked of a changing value.
function Get-SecurityGaps($Spec, $Attribute, [string]$WriterId) {
    if ($Attribute.IsSecured -ne $true) { "$Table.$($Spec.Column) is not field-secured" }
    if ($Spec.Audited -and $Attribute.IsAuditEnabled.Value -ne $true) { "$Table.$($Spec.Column) is not audited" }
    if ($Spec.Unaudited) { $auditGap = Get-AuditGap $Spec $Attribute; if ($auditGap) { $auditGap } }
    $grants = Get-ColumnGrantState $Spec.Column $WriterId
    if ($WriterId -and -not $grants.Granted) { "'$WriterProfileName' has no permission on $Table.$($Spec.Column)" }
    foreach ($p in $grants.Problems) { $p }
    $shareGap = Get-ColumnShareGap $Spec.Column $Attribute
    if ($shareGap) { $shareGap }
}

# Every way the environment differs from the plan; empty when it matches. Read only. These are the COLUMN CHECKS of -Verify, on which
# -RecordSealStart and -RecordCloseFinishStart depend: a start is never one of them.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    foreach ($s in $Specs) {
        $c = $s.Column
        $attr = Get-Attr $Table $c
        if (-not $attr) { $gaps.Add("$Table.$c does not exist"); continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { $gaps.Add("$Table.$c is '$($attr.AttributeType)', expected $want"); continue }
        $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$c')"
        switch ($s.Kind) {
            'String' {
                $a = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
                if (-not $a) { $gaps.Add("$Table.$c length could not be read") }
                elseif ([int]$a.MaxLength -ne $s.Max) { $gaps.Add("$Table.$c has MaxLength $($a.MaxLength), expected $($s.Max)") }
            }
            'Memo' {
                $a = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.MemoAttributeMetadata?`$select=MaxLength" -Retries 2
                if (-not $a) { $gaps.Add("$Table.$c length could not be read") }
                elseif ([int]$a.MaxLength -ne $s.Max) { $gaps.Add("$Table.$c has MaxLength $($a.MaxLength), expected $($s.Max)") }
            }
            'Boolean' {
                $a = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.BooleanAttributeMetadata?`$select=DefaultValue" -Retries 2
                if (-not $a) { $gaps.Add("$Table.$c default could not be read") }
                elseif ($a.DefaultValue -ne $false) { $gaps.Add("$Table.$c has the default '$($a.DefaultValue)', expected No") }
            }
            'Choice' {
                $choiceGap = Get-ChoiceGap $s (Get-ChoiceOptions $c)
                if ($choiceGap) { $gaps.Add($choiceGap) }
            }
            'Lookup' {
                $lk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets" -Retries 2
                $target = if ($s.Target) { $s.Target } else { $Table }
                if (-not $lk -or @($lk.Targets) -notcontains $target) { $gaps.Add("$Table.$c does not target $target") }
            }
        }
    }
    $keyGap = Get-IntentKeyGap @(Get-Keys $Table)
    if ($keyGap) { $gaps.Add($keyGap) }
    try {
        $step = Get-SourceOptionStep (Get-SourceOptions)
        if ($step -eq 'insert') { $gaps.Add("$Table.$SourceColumn has no option $EngineValue ($EngineLabel)") }
    } catch [EscalationException] {
        $gaps.Add($_.Exception.Message)
    }
    $writer = Get-WriterProfile
    foreach ($p in $writer.Problems) { $gaps.Add($p) }
    foreach ($s in $SecuredSpecs) {
        $attr = Get-SecurityState $s.Column
        if (-not $attr) { continue } # already reported as missing
        foreach ($g in @(Get-SecurityGaps $s $attr $writer.Id)) { $gaps.Add($g) }
    }
    return , $gaps
}

# -- Run ----------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 300 - engine columns on $Table" -ForegroundColor Cyan

if ($PlanOnly) {
    Write-Host "Mode: PLAN ONLY (no connection, nothing read or written)"
    Write-Host ""
    if ($SecureChangingValues) { Write-ChangingValuesPlan } elseif ($SecureCandidatePayload) { Write-CandidatePayloadPlan } else { Write-Plan }
    exit 0
}

if ($Verify -or $RecordedStart) {
    Write-Host ("Environment: {0}   Mode: {1}" -f $EnvironmentUrl, $(if ($Verify) { 'VERIFY (read only)' } else { "RECORD THE $($RecordedStart.Start.ToUpperInvariant())" }))
    Write-Host $CallerStatement -ForegroundColor Yellow
    Write-Host ""

    # Part 1: the column checks. A read that fails is a failure of the part, never a pass.
    $sealExists = $null
    try {
        $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun:$Verify -Entity $Table
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }
        $gaps = Get-SchemaGaps
        if ($gaps.Count -eq 0) {
            Write-Host "Part 1, column checks: PASS. $($Specs.Count) columns, alternate key $IntentKeySchema (Active), $SourceColumn option $EngineValue and the field security and auditing of $(($SecuredSpecs | ForEach-Object { $_.Column }) -join ', ') are as specified, as the signed-in account reads them." -ForegroundColor Green
        } else {
            Write-Host "Part 1, column checks: FAIL. GAPS:" -ForegroundColor Red
            foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
        }
        $columnsPass = $gaps.Count -eq 0
    } catch {
        Write-Host "Part 1, column checks: FAIL. ERROR: $($_.Exception.Message)" -ForegroundColor Red
        $columnsPass = $false
    }

    if ($RecordedStart) {
        if (-not $columnsPass) { Write-Host "REFUSED: the $($RecordedStart.Start) is recorded only when the column checks pass. Nothing was written." -ForegroundColor Red; exit 1 }
        try { Set-Start $RecordedStart } catch { Write-Host "ERROR: $($_.Exception.Message)." -ForegroundColor Red; exit 1 }
        exit 0
    }

    # Part 2: the start of sealing, judged only when the seal column exists.
    $startPass = $false
    try {
        $sealExists = [bool](Get-Attr $Table $SealColumn)
        if (-not $sealExists) { Write-Host "Part 2, start of sealing: NOT JUDGED. $Table.$SealColumn does not exist." -ForegroundColor Yellow }
        else {
            $sealState = Get-StartState $SealStart
            $startGaps = Get-StartGaps $SealStart $sealState
            foreach ($g in $startGaps) { Write-Host "Part 2, start of sealing: FAIL. $g" -ForegroundColor Red }
            if ($startGaps.Count -eq 0) { $startPass = $true; Write-Host "Part 2, start of sealing: PASS. Recorded: $($sealState.Values[0].value), as the signed-in account reads it." -ForegroundColor Green }
        }
    } catch {
        Write-Host "Part 2, start of sealing: FAIL. It could not be read: $($_.Exception.Message)" -ForegroundColor Red
    }

    # Part 3: the field security of the five changing values. Not applied at all is not a failure, unless it was asked for.
    $changingPass = $false
    try {
        $changing = Get-ChangingValuesState
        switch ($changing.State) {
            'applied' { $changingPass = $true; Write-Host "Part 3, field security of the five changing values: PASS. Applied: $ChangingNames, as the signed-in account reads them." -ForegroundColor Green }
            'not applied' {
                $changingPass = -not $SecureChangingValues
                Write-Host "Part 3, field security of the five changing values: $(if ($SecureChangingValues) { 'FAIL. ' })NOT APPLIED. Not applied yet: $ChangingNames. It is a step of its own: -Apply -SecureChangingValues." -ForegroundColor $(if ($changingPass) { 'Yellow' } else { 'Red' })
                # What that step would refuse, apart from what it does itself.
                foreach ($g in @($changing.Gaps | Where-Object { $_ -notmatch 'is not field-secured$|has no permission on' })) { Write-Host "  to be resolved before that step: $g" -ForegroundColor Yellow }
            }
            default {
                Write-Host "Part 3, field security of the five changing values: FAIL. As required: $(if ($changing.Applied.Count) { $changing.Applied -join ', ' } else { 'none' }). Not as required: $(if ($changing.Missing.Count) { $changing.Missing -join ', ' } else { 'none' }). GAPS:" -ForegroundColor Red
                foreach ($g in $changing.Gaps) { Write-Host "  $g" -ForegroundColor Red }
            }
        }
    } catch {
        Write-Host "Part 3, field security of the five changing values: FAIL. It could not be read: $($_.Exception.Message)" -ForegroundColor Red
    }

    # Part 4: the start of finishing closes. Not recorded is not a failure: nothing is finished in an environment without it.
    $finishPass = $false
    try {
        $finishState = Get-StartState $CloseFinishStart
        $finishGaps = Get-StartGaps $CloseFinishStart $finishState
        if ($finishGaps.Count -eq 0) { $finishPass = $true; Write-Host "Part 4, start of finishing closes: PASS. Recorded: $($finishState.Values[0].value), as the signed-in account reads it." -ForegroundColor Green }
        elseif ($finishState.Values.Count -eq 0 -and -not (Get-StartDefinitionGap $CloseFinishStart $finishState)) {
            $finishPass = $true
            Write-Host "Part 4, start of finishing closes: NOT RECORDED. $($finishGaps[0]). The job rules-task-close-finish stays disabled until it is: $($CloseFinishStart.Mode)." -ForegroundColor Yellow
        }
        else { foreach ($g in $finishGaps) { Write-Host "Part 4, start of finishing closes: FAIL. $g" -ForegroundColor Red } }
    } catch {
        Write-Host "Part 4, start of finishing closes: FAIL. It could not be read: $($_.Exception.Message)" -ForegroundColor Red
    }
    if ($columnsPass -and $startPass -and $changingPass -and $finishPass) { exit 0 }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
Write-Host ""

try {
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Table
    $script:Created = $State.Created
    $script:Changed = $State.Changed
    $script:Skipped = $State.Skipped

    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    $step = 0
    if ($SecureChangingValues) {
        Write-Host $CallerStatement -ForegroundColor Yellow
        Write-ChangingValueUse
        Assert-FieldSecurityReady $ChangingSpecs
        $step++
        Write-Host "$step. $Table field security of the five changing values" -ForegroundColor Cyan
        foreach ($s in $ChangingSpecs) { Protect-ExistingColumn $s }
    }
    elseif ($SecureCandidatePayload) {
        Write-Host $CallerStatement -ForegroundColor Yellow
        $candidateColumns = @(Get-CandidateSpecsInScope)
        Assert-FieldSecurityReady $candidateColumns
        foreach ($s in $candidateColumns) { Assert-CandidateColumnEmpty $s.Column }
        $step++
        Write-Host "$step. $Table field security of $(($candidateColumns | ForEach-Object { $_.Column }) -join ' and ')" -ForegroundColor Cyan
        foreach ($s in $candidateColumns) { Protect-CandidateColumn $s }
        $step++
        Write-Host "$step. $Table.$PayloadColumn auditing (this setting of this column only)" -ForegroundColor Cyan
        foreach ($s in @($candidateColumns | Where-Object { $_.Unaudited })) { Disable-ColumnAudit $s }
    }
    else {
        Assert-ExistingChoicesMatch
        Assert-FieldSecurityReady
        foreach ($start in $SealStart, $CloseFinishStart) {
            $startDefinitionGap = Get-StartDefinitionGap $start @{ Definitions = (Get-StartDefinitions $start) }
            if ($startDefinitionGap) { throw [EscalationException]::new("$startDefinitionGap. Owner decision needed.") }
        }

        foreach ($group in 'provenance', 'block', 'outcome', 'intent', 'intake', 'seal') {
            $step++
            Write-Host "$step. $Table $group columns" -ForegroundColor Cyan
            foreach ($s in @($Specs | Where-Object { $_.Group -eq $group })) {
                Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray
                Add-SpecColumn $s
                if ($s.Secured) { Grant-SecuredColumn $s }
            }
        }

        $step++
        Write-Host "$step. Alternate key $IntentKeySchema on ($IntentColumn)" -ForegroundColor Cyan
        Add-AlternateKey $Table $IntentKeySchema 'Intent Key' @($IntentColumn)

        $step++
        Write-Host "$step. $Table.$SourceColumn option $EngineValue = $EngineLabel (value $OnboardingValue is onboarding's: not touched)" -ForegroundColor Cyan
        Add-SourceEngineOption

        foreach ($start in $SealStart, $CloseFinishStart) {
            $step++
            Write-Host "$step. Environment variable definition $($start.Variable) (its value is written only by $($start.Mode))" -ForegroundColor Cyan
            Add-StartDefinition $start
        }
    }

    $step++
    Write-Host "$step. Publish" -ForegroundColor Cyan
    if ($DryRun) {
        Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan
    } else {
        # Entity-scoped (never the tenant-wide publish). Also on a re-run that wrote nothing: an earlier run's publish may not have finished.
        Publish-Table
        Write-Host "  published $Table" -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ""
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host $(if ($SecureChangingValues -or $SecureCandidatePayload) { "Finished before this, and stays (the script is re-runnable): $(if ($script:Changed.Count) { $script:Changed -join ', ' } else { 'nothing' })." } else { 'Items already created stay (the script is re-runnable).' }) -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $script:Changed.Count, ($script:Changed -join ', '))
Write-Host ("skipped : {0}" -f $script:Skipped.Count)
if ($DryRun) { Write-Host "WhatIf run: nothing was written." -ForegroundColor Cyan }
exit 0
