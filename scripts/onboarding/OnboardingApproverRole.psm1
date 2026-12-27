<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 036c (owner decision D-ON-24) - the "Spaarke Onboarding Approver" role plan, used by
    Deploy-OnboardingApproverRole.ps1.

.DESCRIPTION
    The role is the onboarding batch approver team's: Read on import batches, their stage runs and their stored reports, and nothing
    else. It is an add-on to the holder's normal Spaarke user role and grants no write. The plan is the "Approver-role prerequisites"
    table of docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md section 7.6, at Basic (User) depth because the approver team owns the batch
    rows, their stage runs and the report (D-ON-24): User depth reads rows the user, or an owner team the user belongs to, owns.

      sprk_importbatch    Read   Basic
      sprk_processingjob  Read   Basic
      sprk_storedfile     Read   Basic

    Basic, not Local, on sprk_storedfile by uac-r2's agreement of 2026-12-09: Local (Business Unit) reads every stored-file row anyone in
    the unit owns, including other features' files; Basic reads only the rows the approver team owns (the validation report). uac-r2
    agreed Basic and refused Local. The role was first applied on DEV at Local (2026-12-09); Select-OnboardingApproverNarrowing picks the
    privileges the script's opt-in -NarrowFromLocal switch lowers to Basic.

    Pure, no network: New-OnboardingApproverRolePlan builds it and Assert-OnboardingApproverRolePlan refuses (fail closed, coded
    refusal) anything else - any verb but Read, any table outside the three, Create on sprk_decisionrecord, a bypass or override
    privilege, a depth other than Basic. The generic helpers (refusals, the environment guard, the privilege comparison, the platform
    defaults, the privilege-name suffix) are the migration module's and are reused as they are: this module imports
    OnboardingMigrationRole.psm1 and changes nothing in it.

    UNLIKE the migration role this one IS a product component: the script adds it to SpaarkeMaster (New-OnboardingApproverSolutionComponentBody
    is the AddSolutionComponent body) and -Verify reports a gap when it is not there.

.NOTES
    Project: spaarke-data-onboarding-r1, task 036c. Reference: scripts/onboarding/OnboardingMigrationRole.psm1 (same codes shape, same
    exit codes: refusals carry Data['Code'], the script maps them to exit 2).
#>

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# The migration module's exports (New-OnboardingRefusal, Get-OnboardingMigrationRoleConstants, ...) are used here, not copied.
Import-Module (Join-Path $PSScriptRoot 'OnboardingMigrationRole.psm1')

# ---------------------------------------------------------------------------------------------------------------
# Constants (the role id is fixed, like the migration role's: the script finds and verifies the role through it)
# ---------------------------------------------------------------------------------------------------------------

$script:RoleId = '49a3a33f-a5e3-4a5f-8e00-b8d92e5626fa'
$script:RoleName = 'Spaarke Onboarding Approver'
$script:SolutionUniqueName = 'SpaarkeMaster'
$script:RoleDescription = 'The onboarding batch approver team''s role (spaarke-data-onboarding-r1 036c, owner D-ON-24): Read on import batches, their stage runs and their stored reports. An add-on to the holder''s normal Spaarke user role; grants no write. Assign to the configured approver team (BatchApproverTeamId).'
# Dataverse solution component type 20 = Role.
$script:RoleComponentType = 20
# The only depth the plan allows: Basic = User (the approver team owns the batch rows, their stage runs and the report; D-ON-24).
$script:PlanDepth = 'Basic'
# The one depth -NarrowFromLocal lowers from (the depth the role was first applied at on DEV, 2026-12-09).
$script:NarrowFromDepth = 'Local'
# Where the decision record is written: never by an approver (the BFF writes it; section 7.6, uac-r2 gate K-b).
$script:DecisionRecordTable = 'sprk_decisionrecord'
$script:AllVerbs = @('Create', 'Read', 'Write', 'Delete', 'Append', 'AppendTo', 'Assign', 'Share')

# The rules: table -> verb -> depth. The ONLY privileges a plan may hold.
function Get-OnboardingApproverRoleRules {
    $rules = [ordered]@{}
    foreach ($t in 'sprk_importbatch', 'sprk_processingjob', 'sprk_storedfile') {
        $rules[$t] = [ordered]@{ Read = $script:PlanDepth }
    }
    return $rules
}

function Get-OnboardingApproverRoleConstants {
    return [pscustomobject]@{
        RoleId             = $script:RoleId
        RoleName           = $script:RoleName
        RoleDescription    = $script:RoleDescription
        SolutionUniqueName = $script:SolutionUniqueName
        RoleComponentType  = $script:RoleComponentType
        Tables             = @((Get-OnboardingApproverRoleRules).Keys)
        PlanDepth          = $script:PlanDepth
        NarrowFromDepth    = $script:NarrowFromDepth
        DevUrl             = (Get-OnboardingMigrationRoleConstants).DevUrl
    }
}

function Get-OnboardingApproverPrivilegeReason([string]$Table) {
    switch ($Table) {
        'sprk_importbatch' { return 'the approval asks the approver''s OWN Read on the batch first (404 ONBOARDING_BATCH_NOT_FOUND without it); the approver team owns the batch rows (D-ON-24), so User depth reaches them through the team' }
        'sprk_processingjob' { return 'to see the stage runs filed under the batch (stage runs are written by the BFF only; the approver team owns them, D-ON-24, so User depth reaches them)' }
        'sprk_storedfile' { return 'to open the approved validation report (the approver team owns the report file; User depth is enough, and uac-r2 agreed Basic and refused Local on 2026-12-09: Local would read other features'' stored files in the unit)' }
    }
    return ''
}

# ---------------------------------------------------------------------------------------------------------------
# Plan builder and assertion (pure)
# ---------------------------------------------------------------------------------------------------------------

<#
    The role's privileges: three Reads at Basic, each with its reason. Asserted before it is returned.
#>
function New-OnboardingApproverRolePlan {
    $rules = Get-OnboardingApproverRoleRules
    $plan = [System.Collections.Generic.List[object]]::new()
    foreach ($t in $rules.Keys) {
        foreach ($v in $rules[$t].Keys) {
            $plan.Add([pscustomobject]@{ Table = $t; Verb = $v; Depth = $rules[$t][$v]; Privilege = $null; Reason = (Get-OnboardingApproverPrivilegeReason $t) })
        }
    }
    Assert-OnboardingApproverRolePlan -Plan $plan
    return $plan.ToArray()
}

<#
    Fail closed: every entry must be allowed by the rules. Entries carry Table + Verb + Depth, and once resolved against the environment
    a Privilege name too (both are checked). There is no optional entry: the approver role has no override and no extra privilege, so a
    non-table entry is always refused. Refusal codes (Data['Code']; the script maps them to exit 2):
      onboarding.approver.bypass_privilege    a bypass privilege
      onboarding.approver.override_privilege  prvOverride* (the created-on override or any other)
      onboarding.approver.delete_privilege    Delete
      onboarding.approver.share_privilege     Share
      onboarding.approver.decision_record     anything on sprk_decisionrecord (the BFF writes the Decision Record)
      onboarding.approver.table_out_of_list   a table other than the three, or a privilege with no table
      onboarding.approver.verb_out_of_list    a verb other than Read (Create, Write, Assign, Append, AppendTo, ...), or a name that
                                              does not match its entry's verb
      onboarding.approver.depth_out_of_list   a depth other than Basic (Local, Deep and Global are refused)
#>
function Assert-OnboardingApproverRolePlan {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Plan)
    $rules = Get-OnboardingApproverRoleRules
    $tables = @($rules.Keys)
    foreach ($p in $Plan) {
        $name = [string]$p.Privilege
        $verb = [string]$p.Verb
        $table = [string]$p.Table
        $label = if ($name) { $name } else { "$verb on $table" }
        if ($name -match '(?i)bypass') {
            throw (New-OnboardingRefusal 'onboarding.approver.bypass_privilege' "$name is a bypass privilege; the approver role never holds one.")
        }
        if ($name -match '(?i)^prvOverride') {
            throw (New-OnboardingRefusal 'onboarding.approver.override_privilege' "$name is an override privilege; the approver role never holds one.")
        }
        if ($verb -eq 'Delete' -or $name -match '^(?i)prvDelete') {
            throw (New-OnboardingRefusal 'onboarding.approver.delete_privilege' "$label is a Delete privilege; the approver role grants no write.")
        }
        if ($verb -eq 'Share' -or $name -match '^(?i)prvShare') {
            throw (New-OnboardingRefusal 'onboarding.approver.share_privilege' "$label is a Share privilege; the approver role grants no write.")
        }
        if ($table -ceq $script:DecisionRecordTable) {
            throw (New-OnboardingRefusal 'onboarding.approver.decision_record' "$label is on $($script:DecisionRecordTable): approval records are written by the BFF only; an approver who could create one could author it (section 7.6, uac-r2 gate K-b).")
        }
        if (-not $table) {
            throw (New-OnboardingRefusal 'onboarding.approver.table_out_of_list' "$label is a privilege on no table: the approver role holds only Read on $($tables -join ', ').")
        }
        if ($tables -cnotcontains $table) {
            throw (New-OnboardingRefusal 'onboarding.approver.table_out_of_list' "'$table' is outside the approver role's tables ($($tables -join ', ')) ($label).")
        }
        # AppendTo before Append: the alternation takes the first branch that matches.
        if ($name -and $name -match '^(?i)prv(Create|Read|Write|AppendTo|Append|Assign)' -and $Matches[1] -ne $verb) {
            throw (New-OnboardingRefusal 'onboarding.approver.verb_out_of_list' "$name does not match the entry's verb $verb on $table.")
        }
        if (@($rules[$table].Keys) -cnotcontains $verb) {
            throw (New-OnboardingRefusal 'onboarding.approver.verb_out_of_list' "$label is not allowed: on $table the approver role holds only $(@($rules[$table].Keys) -join ', ') (no Create, Write, Append, AppendTo, Assign, Delete or Share).")
        }
        if ([string]$p.Depth -cne [string]$rules[$table][$verb]) {
            throw (New-OnboardingRefusal 'onboarding.approver.depth_out_of_list' "$label is planned at $($p.Depth); the approver role holds it at $($rules[$table][$verb]) (User) only.")
        }
    }
}

# ---------------------------------------------------------------------------------------------------------------
# Narrowing the first apply (pure part)
# ---------------------------------------------------------------------------------------------------------------

<#
    The privileges the script's opt-in -NarrowFromLocal lowers: of the PLAN's privileges (resolved, with PrivilegeId), exactly those the
    role holds at Local - nothing held at Basic (already right), nothing held deeper (Deep, Global: refused by the script, never lowered),
    and nothing outside the plan (the Held map's other privileges are never read here). $Held is the role's privilege map: lower-case
    privilege id -> object with Name and Depth (the shape Compare-OnboardingRolePrivileges reads).
#>
function Select-OnboardingApproverNarrowing {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Plan,
        [Parameter(Mandatory)][AllowEmptyCollection()][hashtable]$Held
    )
    $selected = @()
    foreach ($p in $Plan) {
        $id = ([string]$p.PrivilegeId).ToLowerInvariant()
        if ($Held.ContainsKey($id) -and [string]$Held[$id].Depth -ceq $script:NarrowFromDepth -and [string]$p.Depth -ceq $script:PlanDepth) { $selected += $p }
    }
    return $selected
}

# ---------------------------------------------------------------------------------------------------------------
# Solution membership (pure part)
# ---------------------------------------------------------------------------------------------------------------

<#
    The body of POST AddSolutionComponent that adds the role to SpaarkeMaster: the same shape the repo's other solution scripts send
    (ComponentId, ComponentType, SolutionUniqueName, AddRequiredComponents = false). Component type 20 is Role.
#>
function New-OnboardingApproverSolutionComponentBody {
    return @{
        ComponentId           = $script:RoleId
        ComponentType         = $script:RoleComponentType
        SolutionUniqueName    = $script:SolutionUniqueName
        AddRequiredComponents = $false
    }
}

Export-ModuleMember -Function @(
    'Get-OnboardingApproverRoleRules', 'Get-OnboardingApproverRoleConstants', 'New-OnboardingApproverRolePlan',
    'Assert-OnboardingApproverRolePlan', 'Select-OnboardingApproverNarrowing', 'New-OnboardingApproverSolutionComponentBody'
)
