<#
.SYNOPSIS
    Rules Engine R1 task 405l - creates the sprk_renewalcheck table: what the daily renewal check remembers of each right and slot, its findings,
    and the state of its pass. -PlanOnly lists the plan with no connection, -WhatIf is a read-only dry run against the environment, -Apply
    writes, -Verify checks.

.DESCRIPTION
    The live apply is a separate step, with the owner's go. The script is proved by the in-memory Pester suite
    tests/scripts/Deploy-RenewalCheckTable.Tests.ps1.

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every item as
    skipped and creates nothing. Nothing is ever deleted, renamed, retyped or relabelled, no row is written and no security role is changed.

    Table sprk_renewalcheck: standard, ORGANIZATION-OWNED, primary name sprk_name text 100, built from the row's id. The fields are described in
    docs/data-model/sprk_renewalcheck.md; -PlanOnly prints them all.

    THE TABLE HOLDS IDS, CODES, DATES AND COUNTS ONLY. A column is one of the six kinds of $Specs, and each kind can hold nothing else:
      Id        text 36: a row id in D form. Text, not a lookup: a lookup also returns the target's name, and it changes the row when the target
                is deleted.
      Code      text of a stated length, never longer than 100: a stable code, a version or a fingerprint. The one writer refuses a value with a space.
      Choice    a local choice, values 100000000 upward in the order listed.
      Whole     a whole number from 0 (a count or a period number).
      DateOnly  a date with no time and no zone.
      DateTime  an instant.

    No alternate key: every row's own id is computed from what the row is about, so the primary key makes it unique.

    CONFLICTS (exit 2, nothing further changed): a same-name column of another type or length, a choice with other options, a date column with
    another format or behaviour, a whole number with another range, an existing table with another ownership or primary name.

    ACCESS: the BFF application user is the only writer; no user role has Create, Write or Delete, and Read goes to System Administrator only.
    This script reads and changes no role.

    Publish is entity-scoped (PublishXml for sprk_renewalcheck only; never the tenant-wide publish). Every -Apply run publishes, also
    when nothing was created, so a first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form, view or ribbon is created.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. -Apply is refused for any other URL
    (R1 constraint); the read-only modes accept any https environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Write: create the table and the columns, then publish.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan and exits 0. Makes NO connection: no token, no request. Cannot be combined with another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -Apply      # with the owner's go; run it twice
    pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 405l. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/rules/Deploy-RulesReminderTable.ps1 (task 306) and Deploy-RulesSimulationTable.ps1 (task 303, whole numbers).
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting existing item).
#>

using module ../ebilling/EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply and -Verify are separate modes: choose one.' }

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_renewalcheck'
$TableSchema = 'sprk_RenewalCheck'
$ExpectedEntitySet = 'sprk_renewalchecks'   # Dataverse appends 's'
$Ownership = 'OrganizationOwned'
$PrimaryColumn = 'sprk_name'
$PrimaryLength = 100
$IdLength = 36
$WholeMax = 2147483647
# Format and DateTimeBehavior of the date columns.
$DateShapes = @{ DateOnly = @{ Format = 'DateOnly'; Behavior = 'DateOnly' }; DateTime = @{ Format = 'DateAndTime'; Behavior = 'UserLocal' } }

# The closed list of table columns. One source for -PlanOnly, -WhatIf / -Apply and -Verify. RenewalCheckColumns in the BFF names the same
# columns with the same kinds and lengths (RenewalCheckColumnsTests compares the two).
# Kind: Id (text 36), Code (Max), Choice (Labels, values 100000000 upward in this order), Whole, DateOnly, DateTime.
$Specs = @(
    @{ Group = 'key'; Kind = 'Choice'; Column = 'sprk_kind'; Schema = 'sprk_Kind'; Display = 'Row Kind'
        Labels = @('Slot', 'Finding', 'Accepted date', 'Task finding', 'Run state', 'Office count', 'Identity alert', 'Finding Task', 'Finding line')
        Desc = 'What the row is: what is remembered of one right and slot, one finding, one accepted due date, one finding on a single Task, the state of the pass, the count of one office, the alert about the application identity, the Task that shows a right''s findings, or one line of that Task. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Id'; Column = 'sprk_rightid'; Schema = 'sprk_RightId'; Display = 'Right Id'
        Desc = 'The right the row is about. Empty on the rows of the pass, and on a finding whose right is not known. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Code'; Column = 'sprk_slot'; Schema = 'sprk_Slot'; Display = 'Slot'; Max = 100
        Desc = 'The renewal slot code. Empty when no slot is expected for the right. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Id'; Column = 'sprk_designitemid'; Schema = 'sprk_DesignItemId'; Display = 'Design Item Id'
        Desc = 'The design item of the right the result is about. Empty when it is about the right as a whole. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Code'; Column = 'sprk_findingcode'; Schema = 'sprk_FindingCode'; Display = 'Finding Code'; Max = 64
        Desc = 'The stable code of the finding. Empty on every other row. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Whole'; Column = 'sprk_period'; Schema = 'sprk_Period'; Display = 'Period'
        Desc = 'On a Slot row the period remembered as expected; on a finding the period it is about, the first one when it is about several. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Whole'; Column = 'sprk_throughperiod'; Schema = 'sprk_ThroughPeriod'; Display = 'Through Period'
        Desc = 'The last of the consecutive periods a finding is about; empty when it is about one. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Whole'; Column = 'sprk_storedthroughperiod'; Schema = 'sprk_StoredThroughPeriod'; Display = 'Stored Through Period'
        Desc = 'The last period the stored renewal row covers, on a finding that compares the periods covered. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Whole'; Column = 'sprk_expectedthroughperiod'; Schema = 'sprk_ExpectedThroughPeriod'; Display = 'Expected Through Period'
        Desc = 'The last period the rules give, on a finding that compares the periods covered. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Code'; Column = 'sprk_member'; Schema = 'sprk_Member'; Display = 'Member'; Max = 32
        Desc = 'The member code of the period the finding is about; empty when it is the whole period. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Id'; Column = 'sprk_taskid'; Schema = 'sprk_TaskId'; Display = 'Task Id'
        Desc = 'The Task, Action or renewal row a finding or an accepted date is about; on a Slot row the Task last seen for it. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'Code'; Column = 'sprk_checkstate'; Schema = 'sprk_CheckState'; Display = 'Check State'; Max = 64
        Desc = 'The code of what the last pass concluded for the slot; on a Finding Task or Finding line row its own state. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'Code'; Column = 'sprk_reasoncode'; Schema = 'sprk_ReasonCode'; Display = 'Reason Code'; Max = 100
        Desc = 'A stable code that says more about the state or the finding. A code, never text a person typed. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'DateOnly'; Column = 'sprk_duedate'; Schema = 'sprk_DueDate'; Display = 'Due Date'
        Desc = 'The date that counts: the expected due date, or on a finding of a passed period the last day it can be paid; on a Finding line row the date the line shows. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'DateOnly'; Column = 'sprk_storeddate'; Schema = 'sprk_StoredDate'; Display = 'Stored Date'
        Desc = 'The due date stored on the row or Task a finding or an accepted date is about. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'DateTime'; Column = 'sprk_firstseenon'; Schema = 'sprk_FirstSeenOn'; Display = 'First Seen On'
        Desc = 'The start of the pass that first saw the finding (explicit DateTimeBehavior UserLocal). Empty when the last pass did not see it. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'Whole'; Column = 'sprk_passesseen'; Schema = 'sprk_PassesSeen'; Display = 'Passes Seen'
        Desc = '0 when the last pass did not see the finding, 1 after the first pass that saw it, 2 once a pass that started at least an hour later saw it too. Not counted further. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'Code'; Column = 'sprk_fingerprint'; Schema = 'sprk_Fingerprint'; Display = 'Inputs Fingerprint'; Max = 32
        Desc = 'The fingerprint of the inputs the slot was last planned from. On a Finding Task row: the hash of the text written last. On the run state: the recorded start of sealing that the check saw last, as a UTC time. Written only by the BFF.' }
    @{ Group = 'result'; Kind = 'Whole'; Column = 'sprk_fingerprintplanner'; Schema = 'sprk_FingerprintPlanner'; Display = 'Fingerprint Planner Number'
        Desc = 'The planner number the inputs fingerprint was computed with. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Whole'; Column = 'sprk_attempts'; Schema = 'sprk_Attempts'; Display = 'Attempts'
        Desc = 'How often a start was made once more for the inputs in Attempts Of: a failed run sent again, or a start that left no run (task 405o). Every other attempt is read from the runs. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Code'; Column = 'sprk_attemptsof'; Schema = 'sprk_AttemptsOf'; Display = 'Attempts Of'; Max = 100
        Desc = 'What the attempts are counted for: planner number, period and fingerprint, as they begin a check pass key, and the Action (task 405o). Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Code'; Column = 'sprk_startkind'; Schema = 'sprk_StartKind'; Display = 'Start Kind'; Max = 16
        Desc = 'What the check decided about a start for the slot: evaluate, resend, check_pass, started, wait, show, or unread when it could not be decided (task 405o). Empty when there is nothing to start. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Code'; Column = 'sprk_startcode'; Schema = 'sprk_StartCode'; Display = 'Start Code'; Max = 100
        Desc = 'The stable code that says why the slot waits or is shown (task 405o). Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Id'; Column = 'sprk_startrunid'; Schema = 'sprk_StartRunId'; Display = 'Start Run Id'
        Desc = 'The id of the run that a decided start makes or takes up again (task 405o). Empty once it is started. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Id'; Column = 'sprk_lastrunid'; Schema = 'sprk_LastRunId'; Display = 'Last Run Id'
        Desc = 'The id of the run the check started last for the slot (task 405o). Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'DateTime'; Column = 'sprk_lastattempton'; Schema = 'sprk_LastAttemptOn'; Display = 'Last Attempt On'
        Desc = 'When the check last started an evaluation (explicit DateTimeBehavior UserLocal; task 405o). Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Id'; Column = 'sprk_findingtaskid'; Schema = 'sprk_FindingTaskId'; Display = 'Finding Task Id'
        Desc = 'On a Finding Task row: the Task that shows the findings of the right to a person. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Whole'; Column = 'sprk_findinggeneration'; Schema = 'sprk_FindingGeneration'; Display = 'Finding Generation'
        Desc = 'On a Finding Task row: 1, and one more each time the finding Task was deleted. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Id'; Column = 'sprk_findingassignee'; Schema = 'sprk_FindingAssignee'; Display = 'Finding Assignee'
        Desc = 'On a Finding Task row: the contact id the check assigned the Task to. An id, never a name. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Id'; Column = 'sprk_findingasked'; Schema = 'sprk_FindingAsked'; Display = 'Finding Assignee Asked'
        Desc = 'On a Finding Task row: the contact id the last answer is about. Empty when there is no answer, and it is then asked again. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'DateOnly'; Column = 'sprk_quietuntil'; Schema = 'sprk_QuietUntil'; Display = 'Quiet Until'
        Desc = 'On a Finding line row: the day a line that is quiet after a cancel comes back. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Whole'; Column = 'sprk_ackperiod'; Schema = 'sprk_AckPeriod'; Display = 'Acknowledged Period'
        Desc = 'The period a person acknowledged (task 405p). The right is the row''s own. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'Id'; Column = 'sprk_ackby'; Schema = 'sprk_AckBy'; Display = 'Acknowledged By'
        Desc = 'The systemuser id of the person who acknowledged it (task 405p). An id, never a name. Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'DateTime'; Column = 'sprk_ackon'; Schema = 'sprk_AckOn'; Display = 'Acknowledged On'
        Desc = 'When it was acknowledged (explicit DateTimeBehavior UserLocal; task 405p). Written only by the BFF.' }
    @{ Group = 'later'; Kind = 'DateOnly'; Column = 'sprk_ackgracedate'; Schema = 'sprk_AckGraceDate'; Display = 'Acknowledged Grace Date'
        Desc = 'The grace date the person acknowledged (task 405p). Written only by the BFF.' }
    @{ Group = 'replaced'; Kind = 'Id'; Column = 'sprk_replacedcreator'; Schema = 'sprk_ReplacedCreator'; Display = 'Replaced Row Creator'
        Desc = 'On a row that replaced another at the same id: the systemuser id of the creator of the row it replaced. Written only by the BFF.' }
    @{ Group = 'replaced'; Kind = 'Id'; Column = 'sprk_replacedmodifier'; Schema = 'sprk_ReplacedModifier'; Display = 'Replaced Row Modifier'
        Desc = 'On a row that replaced another: the systemuser id that last modified the row it replaced. Written only by the BFF.' }
    @{ Group = 'replaced'; Kind = 'Code'; Column = 'sprk_replacedversion'; Schema = 'sprk_ReplacedVersion'; Display = 'Replaced Row Version'; Max = 32
        Desc = 'On a row that replaced another: the row version of the row it replaced. Written only by the BFF.' }
    @{ Group = 'replaced'; Kind = 'Code'; Column = 'sprk_replacedstate'; Schema = 'sprk_ReplacedState'; Display = 'Replaced Row State'; Max = 64
        Desc = 'On a row that replaced another: the check state code the replaced row held. Written only by the BFF.' }
    @{ Group = 'replaced'; Kind = 'Code'; Column = 'sprk_replacedfinding'; Schema = 'sprk_ReplacedFinding'; Display = 'Replaced Row Finding'; Max = 64
        Desc = 'On a row that replaced another: the finding code the replaced row held. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateTime'; Column = 'sprk_passstartedon'; Schema = 'sprk_PassStartedOn'; Display = 'Pass Started On'
        Desc = 'When the pass started (explicit DateTimeBehavior UserLocal). Run state and office counts; on a Slot row with no slot the pass that could not check the right last, on a Task finding the last pass that saw it. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateTime'; Column = 'sprk_passendedon'; Schema = 'sprk_PassEndedOn'; Display = 'Pass Ended On'
        Desc = 'When the pass was complete (explicit DateTimeBehavior UserLocal); empty while it is not. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateTime'; Column = 'sprk_firsttryon'; Schema = 'sprk_FirstTryOn'; Display = 'First Try On'
        Desc = 'When the first try since the last complete pass started (explicit DateTimeBehavior UserLocal); a pass that starts again keeps it. Empty when the last pass is complete. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Id'; Column = 'sprk_rightposition'; Schema = 'sprk_RightPosition'; Display = 'Right Position'
        Desc = 'The id of the last row the walk over rights has done in this pass; empty at its beginning. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateTime'; Column = 'sprk_rightwalkdoneon'; Schema = 'sprk_RightWalkDoneOn'; Display = 'Right Walk Done On'
        Desc = 'When the walk over rights was complete in this pass (explicit DateTimeBehavior UserLocal); empty while it is not. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Id'; Column = 'sprk_taskposition'; Schema = 'sprk_TaskPosition'; Display = 'Task Position'
        Desc = 'The id of the last row the walk over open engine Tasks has done in this pass; empty at its beginning. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateTime'; Column = 'sprk_taskwalkdoneon'; Schema = 'sprk_TaskWalkDoneOn'; Display = 'Task Walk Done On'
        Desc = 'When the walk over open engine Tasks was complete in this pass (explicit DateTimeBehavior UserLocal); empty while it is not. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Id'; Column = 'sprk_actionposition'; Schema = 'sprk_ActionPosition'; Display = 'Action Position'
        Desc = 'The id of the last row the walk over Actions has done in this pass; empty at its beginning. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateTime'; Column = 'sprk_actionwalkdoneon'; Schema = 'sprk_ActionWalkDoneOn'; Display = 'Action Walk Done On'
        Desc = 'When the walk over Actions was complete in this pass (explicit DateTimeBehavior UserLocal); empty while it is not. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countplanned'; Schema = 'sprk_CountPlanned'; Display = 'Count Planned'
        Desc = 'In this pass: how many rights and slots planned. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countequal'; Schema = 'sprk_CountEqual'; Display = 'Count Equal'
        Desc = 'In this pass: how many rights and slots whose stored period agrees. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_counttostart'; Schema = 'sprk_CountToStart'; Display = 'Count To Start'
        Desc = 'In this pass: how many periods to start. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_counttoshow'; Schema = 'sprk_CountToShow'; Display = 'Count To Show'
        Desc = 'In this pass: how many findings to show. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countcouldnotplan'; Schema = 'sprk_CountCouldNotPlan'; Display = 'Count Could Not Plan'
        Desc = 'In this pass: how many rights and slots that could not be planned. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countcouldnotcheck'; Schema = 'sprk_CountCouldNotCheck'; Display = 'Count Could Not Check'
        Desc = 'In this pass: how many rights that could not be checked. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countnorule'; Schema = 'sprk_CountNoRule'; Display = 'Count No Rule'
        Desc = 'In this pass: how many rights no renewal rule covers: of the pass on the run state, of one office on an office count. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countignored'; Schema = 'sprk_CountIgnored'; Display = 'Count Rows Ignored'
        Desc = 'In this pass: how many rows that were not used. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countreplaced'; Schema = 'sprk_CountReplaced'; Display = 'Count Rows Replaced'
        Desc = 'In this pass: how many rows of this table that were replaced. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countnative'; Schema = 'sprk_CountNative'; Display = 'Count Completed Natively'
        Desc = 'In this pass: how many Tasks completed without the engine. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countacknowledged'; Schema = 'sprk_CountAcknowledged'; Display = 'Count Acknowledged'
        Desc = 'In this pass: how many acknowledged periods (task 405p). Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countsealmismatch'; Schema = 'sprk_CountSealMismatch'; Display = 'Count Seal Mismatch'
        Desc = 'In this pass: how many engine Tasks whose seal does not match. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countbeforeseal'; Schema = 'sprk_CountBeforeSeal'; Display = 'Count Before Seal'
        Desc = 'In this pass: how many engine Tasks made before sealing started. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countnoseal'; Schema = 'sprk_CountNoSeal'; Display = 'Count No Seal'
        Desc = 'In this pass: how many engine Tasks that have no seal. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countsealduesoon'; Schema = 'sprk_CountSealDueSoon'; Display = 'Count Missing Seal Due Soon'
        Desc = 'In this pass: how many periods due within 30 days among the Tasks whose seal is missing. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countsealnoperiod'; Schema = 'sprk_CountSealNoPeriod'; Display = 'Count Missing Seal No Period'
        Desc = 'In this pass: how many Tasks whose seal is missing and whose period is not known. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingmade'; Schema = 'sprk_CountFindingMade'; Display = 'Count Finding Tasks Made'
        Desc = 'In this pass: how many finding Tasks were made. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingreopened'; Schema = 'sprk_CountFindingReopened'; Display = 'Count Finding Tasks Reopened'
        Desc = 'In this pass: how many finding Tasks were opened again. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingclosed'; Schema = 'sprk_CountFindingClosed'; Display = 'Count Finding Tasks Closed'
        Desc = 'In this pass: how many finding Tasks were closed because nothing is left. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingnotown'; Schema = 'sprk_CountFindingNotOwn'; Display = 'Count Finding Tasks Not Own'
        Desc = 'In this pass: how many rights have a row at the finding Task''s id that is not the check''s own Task; nothing was written there. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingnoowner'; Schema = 'sprk_CountFindingNoOwner'; Display = 'Count Finding Tasks Without Owner'
        Desc = 'In this pass: how many finding Tasks were not made because no owner was given. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingnotdone'; Schema = 'sprk_CountFindingNotDone'; Display = 'Count Finding Tasks Not Done'
        Desc = 'In this pass: how many rights whose finding Task could not be brought up to date; the next pass tries again. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countlinesquiet'; Schema = 'sprk_CountLinesQuiet'; Display = 'Count Finding Lines Quiet'
        Desc = 'In this pass: how many finding lines are quiet after a cancel. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countassigneenone'; Schema = 'sprk_CountAssigneeNone'; Display = 'Count Assignees None'
        Desc = 'In this pass: how many finding Tasks have nobody they could be assigned to. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countassigneerefused'; Schema = 'sprk_CountAssigneeRefused'; Display = 'Count Assignees Refused'
        Desc = 'In this pass: how many finding Tasks were not assigned after a definite answer about the person. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countassigneenotanswered'; Schema = 'sprk_CountAssigneeNotAnswered'; Display = 'Count Assignees Not Answered'
        Desc = 'In this pass: for how many finding Tasks it could not be found out who they are assigned to; the next pass asks again. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Whole'; Column = 'sprk_countfindingunassigned'; Schema = 'sprk_CountFindingUnassigned'; Display = 'Count Finding Tasks Unassigned'
        Desc = 'In this pass: how many open finding Tasks are assigned to nobody. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'DateOnly'; Column = 'sprk_sealearliestdue'; Schema = 'sprk_SealEarliestDue'; Display = 'Missing Seal Earliest Due'
        Desc = 'The earliest due date among the periods whose Task has no seal. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Choice'; Column = 'sprk_sealcheck'; Schema = 'sprk_SealCheck'; Display = 'Seal Check'
        Labels = @('Not checked', 'Checked')
        Desc = 'Whether every seal the pass asked for could be checked. Not checked: the start of sealing could not be read. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Choice'; Column = 'sprk_sealalert'; Schema = 'sprk_SealAlert'; Display = 'Missing Seal Alert'
        Labels = @('Not raised', 'Raised')
        Desc = 'Whether the alert about Tasks with no seal is open. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Id'; Column = 'sprk_oldestuncheckedright'; Schema = 'sprk_OldestUncheckedRight'; Display = 'Oldest Unchecked Right'
        Desc = 'Of the rights the pass could not check, the one that is a finding for longest. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Choice'; Column = 'sprk_mode'; Schema = 'sprk_Mode'; Display = 'Mode'
        Labels = @('Off', 'Report only', 'Raise')
        Desc = 'The mode the pass ran in. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Code'; Column = 'sprk_release'; Schema = 'sprk_Release'; Display = 'Release'; Max = 100
        Desc = 'The id of the rules release the pass used. Written only by the BFF.' }
    @{ Group = 'run'; Kind = 'Code'; Column = 'sprk_officecode'; Schema = 'sprk_OfficeCode'; Display = 'Office Code'; Max = 20
        Desc = 'On an office count: the office the count is for. Written only by the BFF.' }
)

# The groups in the order they are created.
$Groups = @('key', 'result', 'later', 'replaced', 'run')

function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) {
        'Id' { return 'String' }
        'Code' { return 'String' }
        'Choice' { return 'Picklist' }
        'Whole' { return 'Integer' }
        'DateOnly' { return 'DateTime' }
        'DateTime' { return 'DateTime' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

function Get-SpecLength($Spec) { if ($Spec.Kind -eq 'Id') { return $IdLength } else { return [int]$Spec.Max } }

function Get-SpecText($Spec) {
    switch ($Spec.Kind) {
        'Id' { return "id, text $IdLength" }
        'Code' { return "code, text $($Spec.Max)" }
        'Choice' {
            $pairs = for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] }
            return 'choice: ' + ($pairs -join ', ')
        }
        'Whole' { return 'whole number from 0' }
        'DateOnly' { return 'date only' }
        'DateTime' { return 'date and time (UserLocal)' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for $Table (no connection made)" -ForegroundColor Cyan
    Write-Host "   0. table $Table (schema $TableSchema), STANDARD table, organization-owned, primary name $PrimaryColumn text $PrimaryLength, entity set $ExpectedEntitySet"
    $n = 0
    foreach ($s in $Specs) {
        $n++
        Write-Host ("  {0,2}. {1,-29} {2,-9} {3}" -f $n, $s.Column, $s.Kind, (Get-SpecText $s))
    }
    Write-Host "  Solution: $SolutionUniqueName. No security role is read or changed."
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
}

# -- Pure decisions (no connection) ---------------------------------------------------------------------------------------------

# The options of a local choice as value + label pairs (read only). $null when they could not be read.
function Get-PicklistOptions([string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)" -Retries 3
    if (-not $pk -or -not $pk.OptionSet) { return $null }
    return , @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label } })
}

# Pure. The gap for a local choice column given the options read, or $null. Exactly the planned value + label pairs, labels compared case-sensitively.
function Get-ChoiceGap($Spec, $Options) {
    if ($null -eq $Options) { return "$Table.$($Spec.Column) options could not be read (the metadata read returned nothing), so they were not compared with the plan" }
    $want = @(for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] })
    $have = @($Options | ForEach-Object { '{0}={1}' -f $_.Value, $_.Label })
    if ($have.Count -ne $want.Count -or @($have | Where-Object { $_ -cnotin $want }).Count -gt 0) {
        return "$Table.$($Spec.Column) has options [$($have -join ', ')], expected [$($want -join ', ')]"
    }
    return $null
}

# Pure. The gap between a date column's metadata (as read) and its planned format and behaviour, or $null.
function Get-DateShapeGap($Spec, $Meta) {
    $want = $DateShapes[$Spec.Kind]
    if (-not $Meta) { return "$Table.$($Spec.Column) date metadata could not be read" }
    $fmt = [string]$Meta.Format; $beh = [string]$Meta.DateTimeBehavior.Value
    if ($fmt -ne $want.Format -or $beh -ne $want.Behavior) { return "$Table.$($Spec.Column) is format '$fmt' behaviour '$beh', expected $($want.Format) / $($want.Behavior)" }
    return $null
}

function Get-DateMeta([string]$Column) {
    return Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?`$select=Format,DateTimeBehavior" -Retries 2
}

# Pure. The gap between a whole number's metadata (as read) and its planned range, or $null.
function Get-WholeGap($Spec, $Meta) {
    if (-not $Meta) { return "$Table.$($Spec.Column) number metadata could not be read" }
    if ([long]$Meta.MinValue -ne 0 -or [long]$Meta.MaxValue -ne $WholeMax) { return "$Table.$($Spec.Column) has range $($Meta.MinValue) to $($Meta.MaxValue), expected 0 to $WholeMax" }
    return $null
}

function Get-WholeMeta([string]$Column) {
    return Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.IntegerAttributeMetadata?`$select=MinValue,MaxValue" -Retries 2
}

# Pure. The gap between a text column's metadata (as read) and its planned length, or $null.
function Get-LengthGap($Spec, $Meta) {
    $want = Get-SpecLength $Spec
    if (-not $Meta) { return "$Table.$($Spec.Column) text metadata could not be read" }
    if ([int]$Meta.MaxLength -ne $want) { return "$Table.$($Spec.Column) has MaxLength $($Meta.MaxLength), expected $want" }
    return $null
}

function Get-TextMeta([string]$Column) {
    return Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
}

# The gap between an existing column of the right type and the plan, or $null. Read only. One source for the pre-flight and -Verify.
function Get-ColumnGap($Spec) {
    switch ($Spec.Kind) {
        'Choice' { return Get-ChoiceGap $Spec (Get-PicklistOptions $Spec.Column) }
        'Whole' { return Get-WholeGap $Spec (Get-WholeMeta $Spec.Column) }
        { $_ -in 'Id', 'Code' } { return Get-LengthGap $Spec (Get-TextMeta $Spec.Column) }
        { $_ -in 'DateOnly', 'DateTime' } { return Get-DateShapeGap $Spec (Get-DateMeta $Spec.Column) }
    }
}

# -- Reads ------------------------------------------------------------------------------------------------------------------------

# Refusals that can be known before the first write: an existing item that does not match the plan stops the run with exit 2.
function Assert-NoConflicts {
    $existing = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute" -Retries 2
    if (-not $existing) { Write-Host "  table ${Table}: absent"; return }
    Write-Host "  NOTE: table $Table ALREADY EXISTS - verified and completed, not recreated." -ForegroundColor Yellow
    if ($existing.OwnershipType -ne $Ownership -or $existing.PrimaryNameAttribute -ne $PrimaryColumn) {
        throw [EscalationException]::new("$Table exists as $($existing.OwnershipType) with primary name '$($existing.PrimaryNameAttribute)'; expected $Ownership and $PrimaryColumn. Nothing was changed.")
    }
    foreach ($s in $Specs) {
        $attr = Get-Attr $Table $s.Column
        if (-not $attr) { continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { throw [EscalationException]::new("$Table.$($s.Column) exists as $($attr.AttributeType), expected $want. Nothing was changed.") }
        $gap = Get-ColumnGap $s
        if ($gap -and $gap -like '*could not be read*') { throw "$gap. Nothing was written; re-run when the metadata is readable." }
        if ($gap) { throw [EscalationException]::new("$gap. Changing an existing column needs an owner decision. Nothing was changed.") }
    }
    Write-Host '  no existing table item conflicts' -ForegroundColor Green
}

# -- Writes -----------------------------------------------------------------------------------------------------------------------

function New-WholeNumberDef([string]$Schema, [string]$Display, [string]$Description) {
    return @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'
        SchemaName    = $Schema
        DisplayName   = New-Label $Display
        Description   = New-Label $Description
        RequiredLevel = @{ Value = 'None' }
        Format        = 'None'
        MinValue      = 0
        MaxValue      = $WholeMax
    }
}

function Add-SpecColumn($Spec) {
    switch ($Spec.Kind) {
        'Choice' { Add-LocalChoice -Column $Spec.Column -Schema $Spec.Schema -Display $Spec.Display -Description $Spec.Desc -Labels $Spec.Labels }
        { $_ -in 'Id', 'Code' } { Add-Column $Spec.Column (New-StringDef $Spec.Schema $Spec.Display $Spec.Desc (Get-SpecLength $Spec)) 'String' }
        'Whole' { Add-Column $Spec.Column (New-WholeNumberDef $Spec.Schema $Spec.Display $Spec.Desc) 'Integer' }
        'DateOnly' { Add-Column $Spec.Column (New-DateOnlyDef $Spec.Schema $Spec.Display $Spec.Desc) 'DateTime' }
        'DateTime' { Add-Column $Spec.Column (New-DateTimeDef $Spec.Schema $Spec.Display $Spec.Desc) 'DateTime' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

function Set-TableEntitySetCheck {
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=EntitySetName" -Retries 4
    if ($ent -and $ent.EntitySetName -cne $ExpectedEntitySet) {
        throw "$Table entity set is '$($ent.EntitySetName)', but this script expects '$ExpectedEntitySet'. Stop: the table was created with another plural name."
    }
}

# ---- gaps (-Verify) ----------------------------------------------------------------------------------------------------------------

# Every way the environment differs from the plan; empty when it matches. Read only.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute,EntitySetName" -Retries 4
    if (-not $ent) { $gaps.Add("table $Table does not exist"); return , $gaps }
    if ($ent.OwnershipType -ne $Ownership) { $gaps.Add("$Table is $($ent.OwnershipType), expected $Ownership") }
    if ($ent.PrimaryNameAttribute -ne $PrimaryColumn) { $gaps.Add("$Table primary name is '$($ent.PrimaryNameAttribute)', expected $PrimaryColumn") }
    if ($ent.EntitySetName -cne $ExpectedEntitySet) { $gaps.Add("$Table entity set is '$($ent.EntitySetName)', expected '$ExpectedEntitySet'") }
    $nameAttr = Get-TextMeta $PrimaryColumn
    if (-not $nameAttr) { $gaps.Add("$Table.$PrimaryColumn does not exist") } elseif ([int]$nameAttr.MaxLength -ne $PrimaryLength) { $gaps.Add("$Table.$PrimaryColumn has MaxLength $($nameAttr.MaxLength), expected $PrimaryLength") }
    foreach ($s in $Specs) {
        $attr = Get-Attr $Table $s.Column
        if (-not $attr) { $gaps.Add("$Table.$($s.Column) does not exist"); continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { $gaps.Add("$Table.$($s.Column) is '$($attr.AttributeType)', expected $want"); continue }
        $gap = Get-ColumnGap $s
        if ($gap) { $gaps.Add($gap) }
    }
    return , $gaps
}

function Get-PublishXml { return "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" }

# -- Run ----------------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 405l - $Table (the daily renewal check)" -ForegroundColor Cyan

if ($PlanOnly) {
    Write-Host "Mode: PLAN ONLY (no connection, nothing read or written)"
    Write-Host ""
    Write-Plan
    exit 0
}

if ($Verify) {
    Write-Host ("Environment: {0}   Mode: VERIFY (read only)" -f $EnvironmentUrl)
    Write-Host ""
    try {
        if ($EnvironmentUrl -notmatch '^https://[A-Za-z0-9][A-Za-z0-9.-]*$') { throw "-EnvironmentUrl '$EnvironmentUrl' is not an https environment URL." }
        $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun -Entity $Table
        $gaps = Get-SchemaGaps
    } catch {
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
    if ($gaps.Count -eq 0) {
        Write-Host "PASS: table $Table and its $($Specs.Count) columns are as specified." -ForegroundColor Green
        exit 0
    }
    Write-Host "GAPS:" -ForegroundColor Red
    foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
Write-Host ""

try {
    if (-not $DryRun -and $EnvironmentUrl -ne $DevUrl) {
        throw [EscalationException]::new("-Apply runs only against $DevUrl in R1 (project constraint); got $EnvironmentUrl. Use -Verify to check another environment. Nothing was changed.")
    }
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Table
    $script:Created = $State.Created
    $script:Changed = $State.Changed
    $script:Skipped = $State.Skipped
    $script:Planned = $State.Planned

    Write-Host "0. Pre-flight (read only)" -ForegroundColor Cyan
    Assert-NoConflicts

    Write-Host "A. Table $Table (standard, organization-owned, primary $PrimaryColumn $PrimaryLength)" -ForegroundColor Cyan
    Add-Table -Table $Table -SchemaName $TableSchema -Display 'Renewal Check' -Plural 'Renewal Checks' `
        -Description 'What the daily renewal check remembers of a right and slot, its findings, and the state of its pass. Ids, codes, dates and counts only. Written only by the BFF through the server write path.' `
        -PrimaryColumn $PrimaryColumn -PrimarySchema 'sprk_Name' -PrimaryDisplay 'Name' -PrimaryDescription 'Built from the id of the row. Never client data.' -PrimaryLength $PrimaryLength -Ownership $Ownership
    if ($DryRun -and $script:Planned -contains $Table) {
        Write-Host "  WOULD SET $PrimaryColumn max length -> $PrimaryLength and required level -> ApplicationRequired after the create (Dataverse ignores both in the create body)" -ForegroundColor Cyan
    }
    Set-PrimaryNameLength $Table $PrimaryColumn $PrimaryLength
    Set-PrimaryNameRequired $Table $PrimaryColumn
    Set-EbEntity $Table
    if (-not $DryRun) { Set-TableEntitySetCheck }

    $step = 0
    foreach ($group in $Groups) {
        $step++
        Write-Host "A$step. $Table $group columns" -ForegroundColor Cyan
        foreach ($s in @($Specs | Where-Object { $_.Group -eq $group })) {
            Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray
            Add-SpecColumn $s
        }
    }

    Write-Host "Publish" -ForegroundColor Cyan
    if ($DryRun) {
        Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan
    } else {
        # Entity-scoped (never the tenant-wide publish). Also on a re-run that wrote nothing: an earlier run's publish may not have finished.
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = (Get-PublishXml) } | Out-Null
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
    Write-Host "Items already created stay (the script is re-runnable)." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $script:Changed.Count, ($script:Changed -join ', '))
Write-Host ("skipped : {0}" -f $script:Skipped.Count)
if ($DryRun) { Write-Host "WhatIf run: nothing was written." -ForegroundColor Cyan }
exit 0
