# tests/scripts/OnboardingApproverRole.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 036c (owner D-ON-24): scripts/onboarding/OnboardingApproverRole.psm1 and
# Deploy-OnboardingApproverRole.ps1. No network: the plan builder and the assertion are pure, the generic helpers (privilege comparison,
# environment guard, refusal codes) are the migration module's and are checked here against the approver plan, and the script's argument
# guards refuse before their first call (child process). They prove:
#   - the plan is exactly three rows, Read at Basic (User), on sprk_importbatch, sprk_processingjob and sprk_storedfile
#     (docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md section 7.6 "Approver-role prerequisites"; uac-r2 agreed Basic and refused Local on
#     the stored file, 2026-12-09);
#   - the assertion refuses (fail closed, named code) every other verb on every table - Create, Write, Append, AppendTo, Assign, Delete,
#     Share - Create on sprk_decisionrecord, a table outside the three, a bypass or override privilege, a depth other than Basic (Local, Deep,
#     Global) - and
#     accepts the plan (must-fire and must-not-fire controls);
#   - the comparison never lowers or removes (deeper and out-of-plan are findings) and tolerates the platform defaults;
#   - the opt-in narrowing (-NarrowFromLocal) selects exactly the planned privileges held at Local, and nothing else; the script refuses it
#     without -Apply and carries RemovePrivilegeRole with the entity-reference body, after every refusal;
#   - the AddSolutionComponent body is SpaarkeMaster, component type 20 (Role), AddRequiredComponents false;
#   - the script's guards exit 2 before any call.
#
# Pester 3.4 under pwsh 7:  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/OnboardingApproverRole.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:MigrationModulePath = Join-Path $repoRoot 'scripts/onboarding/OnboardingMigrationRole.psm1'
$script:ModulePath = Join-Path $repoRoot 'scripts/onboarding/OnboardingApproverRole.psm1'
$script:DeployScript = Join-Path $repoRoot 'scripts/onboarding/Deploy-OnboardingApproverRole.ps1'
Import-Module $script:MigrationModulePath -Force
Import-Module $script:ModulePath -Force
$script:K = Get-OnboardingApproverRoleConstants

function Format-Plan($plan) { @($plan | ForEach-Object { "$($_.Table)|$($_.Verb)|$($_.Depth)" } | Sort-Object) -join ';' }
function New-Entry([string]$Table, [string]$Verb, [string]$Depth, [string]$Privilege = $null) { [pscustomobject]@{ Table = $Table; Verb = $Verb; Depth = $Depth; Privilege = $Privilege } }
function Get-ValidPlan { New-OnboardingApproverRolePlan }

# The expected plan, written out independently of the module's rules.
$script:Expected = @(
    (New-Entry 'sprk_importbatch' 'Read' 'Basic'),
    (New-Entry 'sprk_processingjob' 'Read' 'Basic'),
    (New-Entry 'sprk_storedfile' 'Read' 'Basic')
)

Describe 'New-OnboardingApproverRolePlan: exactly the three Reads at Basic' {
    It 'produces three privileges - Read at Basic on the batch, its stage runs and the stored file - and nothing else' {
        $plan = Get-ValidPlan
        $plan.Count | Should Be 3
        Format-Plan $plan | Should Be (Format-Plan $script:Expected)
    }

    It 'holds only Read, only at Basic (User), never a write verb and never Local (uac-r2 refused Local on the stored file)' {
        @(Get-ValidPlan | Where-Object { $_.Verb -ne 'Read' }).Count | Should Be 0
        @(Get-ValidPlan | Where-Object { $_.Depth -ne 'Basic' }).Count | Should Be 0
        @(Get-ValidPlan | Where-Object { $_.Depth -eq 'Local' }).Count | Should Be 0
    }

    It 'gives every privilege a reason' {
        @(Get-ValidPlan | Where-Object { [string]::IsNullOrWhiteSpace($_.Reason) }).Count | Should Be 0
    }

    It 'leaves sprk_decisionrecord and sprk_organization out' {
        @(Get-ValidPlan | Where-Object { $_.Table -eq 'sprk_decisionrecord' }).Count | Should Be 0
        @(Get-ValidPlan | Where-Object { $_.Table -notin 'sprk_importbatch', 'sprk_processingjob', 'sprk_storedfile' }).Count | Should Be 0
    }

    It 'asserts clean (the plan passes its own assertion)' {
        { Assert-OnboardingApproverRolePlan -Plan (Get-ValidPlan) } | Should Not Throw
    }

    It 'passes resolved names that match their verbs' {
        $resolved = @((New-Entry 'sprk_importbatch' 'Read' 'Basic' 'prvReadsprk_ImportBatch'), (New-Entry 'sprk_storedfile' 'Read' 'Basic' 'prvReadsprk_StoredFile'))
        { Assert-OnboardingApproverRolePlan -Plan $resolved } | Should Not Throw
    }
}

Describe 'The role constants' {
    It 'names the role and the product solution it ships in' {
        $script:K.RoleName | Should Be 'Spaarke Onboarding Approver'
        $script:K.SolutionUniqueName | Should Be 'SpaarkeMaster'
        $script:K.RoleComponentType | Should Be 20
        $script:K.PlanDepth | Should Be 'Basic'
        $script:K.NarrowFromDepth | Should Be 'Local'
    }

    It 'has a fixed role id that is a real GUID and is not the migration role''s' {
        $g = [guid]::Empty
        [guid]::TryParse($script:K.RoleId, [ref]$g) | Should Be $true
        $g -eq [guid]::Empty | Should Be $false
        $script:K.RoleId | Should Be $script:K.RoleId.ToLowerInvariant()
        $script:K.RoleId | Should Not Be (Get-OnboardingMigrationRoleConstants).RoleId
    }

    It 'describes the role as read-only and for the approver team' {
        $script:K.RoleDescription | Should Match 'D-ON-24'
        $script:K.RoleDescription | Should Match 'grants no write'
        $script:K.RoleDescription | Should Match 'BatchApproverTeamId'
    }

    It 'uses the migration module''s DEV url (one source for the environment guard)' {
        $script:K.DevUrl | Should Be (Get-OnboardingMigrationRoleConstants).DevUrl
    }
}

Describe 'Assert-OnboardingApproverRolePlan: refusals (fail closed, named codes)' {
    # Every verb but Read, on the two tables the approver must never write and on the stored file.
    $cases = @()
    foreach ($t in 'sprk_importbatch', 'sprk_processingjob', 'sprk_storedfile') {
        foreach ($v in 'Create', 'Write', 'Append', 'AppendTo', 'Assign') {
            $cases += @{ Case = "$v on $t"; Entry = (New-Entry $t $v 'Basic'); Code = 'onboarding.approver.verb_out_of_list' }
        }
        $cases += @{ Case = "Delete on $t"; Entry = (New-Entry $t 'Delete' 'Basic'); Code = 'onboarding.approver.delete_privilege' }
        $cases += @{ Case = "Share on $t"; Entry = (New-Entry $t 'Share' 'Basic'); Code = 'onboarding.approver.share_privilege' }
    }
    $cases += @(
        @{ Case = 'Create on sprk_decisionrecord'; Entry = (New-Entry 'sprk_decisionrecord' 'Create' 'Local'); Code = 'onboarding.approver.decision_record' }
        @{ Case = 'Read on sprk_decisionrecord'; Entry = (New-Entry 'sprk_decisionrecord' 'Read' 'Local'); Code = 'onboarding.approver.decision_record' }
        @{ Case = 'a prvCreate name on sprk_decisionrecord'; Entry = (New-Entry 'sprk_decisionrecord' 'Create' 'Local' 'prvCreatesprk_DecisionRecord'); Code = 'onboarding.approver.decision_record' }
        @{ Case = 'a bypass privilege (no table)'; Entry = (New-Entry $null $null 'Global' 'prvBypassCustomBusinessLogic'); Code = 'onboarding.approver.bypass_privilege' }
        @{ Case = 'prvBypassCustomPlugins'; Entry = (New-Entry $null $null 'Global' 'prvBypassCustomPlugins'); Code = 'onboarding.approver.bypass_privilege' }
        @{ Case = 'a bypass name carried by a table entry'; Entry = (New-Entry 'sprk_importbatch' 'Read' 'Local' 'prvBypassCustomBusinessLogic'); Code = 'onboarding.approver.bypass_privilege' }
        @{ Case = 'the created-on override'; Entry = (New-Entry $null $null 'Global' 'prvOverrideCreatedOnCreatedBy'); Code = 'onboarding.approver.override_privilege' }
        @{ Case = 'any other override'; Entry = (New-Entry $null $null 'Global' 'prvOverrideSomethingElse'); Code = 'onboarding.approver.override_privilege' }
        @{ Case = 'a prvDelete name'; Entry = (New-Entry 'sprk_importbatch' 'Read' 'Local' 'prvDeletesprk_ImportBatch'); Code = 'onboarding.approver.delete_privilege' }
        @{ Case = 'a prvShare name'; Entry = (New-Entry 'sprk_importbatch' 'Read' 'Local' 'prvSharesprk_ImportBatch'); Code = 'onboarding.approver.share_privilege' }
        @{ Case = 'a table outside the three (an R1 table)'; Entry = (New-Entry 'sprk_matter' 'Read' 'Local'); Code = 'onboarding.approver.table_out_of_list' }
        @{ Case = 'a table outside the three (systemuser)'; Entry = (New-Entry 'systemuser' 'Read' 'Local'); Code = 'onboarding.approver.table_out_of_list' }
        @{ Case = 'a non-table privilege'; Entry = (New-Entry $null $null 'Global' 'prvPublishCustomization'); Code = 'onboarding.approver.table_out_of_list' }
        @{ Case = 'a name that does not match its verb'; Entry = (New-Entry 'sprk_importbatch' 'Read' 'Local' 'prvWritesprk_ImportBatch'); Code = 'onboarding.approver.verb_out_of_list' }
        @{ Case = 'an AppendTo name on a Read entry'; Entry = (New-Entry 'sprk_importbatch' 'Read' 'Local' 'prvAppendTosprk_ImportBatch'); Code = 'onboarding.approver.verb_out_of_list' }
        @{ Case = 'a verb that is not a Dataverse verb'; Entry = (New-Entry 'sprk_importbatch' 'Execute' 'Local'); Code = 'onboarding.approver.verb_out_of_list' }
        @{ Case = 'Read at Local (importbatch)'; Entry = (New-Entry 'sprk_importbatch' 'Read' 'Local'); Code = 'onboarding.approver.depth_out_of_list' }
        @{ Case = 'Read at Local (processingjob)'; Entry = (New-Entry 'sprk_processingjob' 'Read' 'Local'); Code = 'onboarding.approver.depth_out_of_list' }
        @{ Case = 'Read at Local (storedfile, uac-r2 refused Local 2026-12-09)'; Entry = (New-Entry 'sprk_storedfile' 'Read' 'Local'); Code = 'onboarding.approver.depth_out_of_list' }
        @{ Case = 'Read at Deep'; Entry = (New-Entry 'sprk_processingjob' 'Read' 'Deep'); Code = 'onboarding.approver.depth_out_of_list' }
        @{ Case = 'Read at Global'; Entry = (New-Entry 'sprk_storedfile' 'Read' 'Global'); Code = 'onboarding.approver.depth_out_of_list' }
    )
    It 'refuses <Case>' -TestCases $cases {
        param($Case, $Entry, $Code)
        { Assert-OnboardingApproverRolePlan -Plan (@(Get-ValidPlan) + $Entry) } | Should Throw $Code
    }

    It 'a plan whose Reads are all at Local is refused (the first apply''s depth is no longer the plan)' {
        $atLocal = @(Get-ValidPlan | ForEach-Object { New-Entry $_.Table $_.Verb 'Local' })
        { Assert-OnboardingApproverRolePlan -Plan $atLocal } | Should Throw 'onboarding.approver.depth_out_of_list'
    }

    It 'accepts the plan at Basic on every table (must-not-fire control for the depth refusal)' {
        foreach ($t in 'sprk_importbatch', 'sprk_processingjob', 'sprk_storedfile') {
            { Assert-OnboardingApproverRolePlan -Plan @(New-Entry $t 'Read' 'Basic') } | Should Not Throw
        }
    }

    It 'refuses a forbidden entry on its own as well (not only appended to the plan)' {
        { Assert-OnboardingApproverRolePlan -Plan @(New-Entry 'sprk_importbatch' 'Write' 'Basic') } | Should Throw 'onboarding.approver.verb_out_of_list'
    }

    It 'carries the code in Exception.Data (the script maps it to exit 2)' {
        try { Assert-OnboardingApproverRolePlan -Plan @(New-Entry 'sprk_decisionrecord' 'Create' 'Basic'); throw 'not refused' }
        catch { Get-OnboardingRefusalCode $_ | Should Be 'onboarding.approver.decision_record' }
    }

    It 'names the verbs the role does hold in the message' {
        try { Assert-OnboardingApproverRolePlan -Plan @(New-Entry 'sprk_processingjob' 'Assign' 'Basic'); throw 'not refused' }
        catch { $_.Exception.Message | Should Match 'only Read' }
    }
}

Describe 'Compare-OnboardingRolePrivileges against the approver plan (migration module helper, reused)' {
    $plan = @([pscustomobject]@{ Privilege = 'prvReadsprk_ImportBatch'; PrivilegeId = 'A'; Depth = 'Basic' },
        [pscustomobject]@{ Privilege = 'prvReadsprk_processingjob'; PrivilegeId = 'B'; Depth = 'Basic' },
        [pscustomobject]@{ Privilege = 'prvReadsprk_StoredFile'; PrivilegeId = 'C'; Depth = 'Basic' })

    It 'adds what is missing or held lower, flags what is held deeper, and reports out-of-plan privileges but not platform defaults' {
        $held = @{
            a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Deep' }
            c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Local' }
            x = [pscustomobject]@{ Name = 'prvWritesprk_ImportBatch'; Depth = 'Local' }
            y = [pscustomobject]@{ Name = 'prvReadPluginType'; Depth = 'Global' }
        }
        $r = Compare-OnboardingRolePrivileges -Plan $plan -Held $held
        @($r.Deeper | ForEach-Object { $_.Privilege } | Sort-Object) -join ',' | Should Be 'prvReadsprk_ImportBatch,prvReadsprk_StoredFile'
        @($r.ToAdd | ForEach-Object { $_.Privilege } | Sort-Object) -join ',' | Should Be 'prvReadsprk_processingjob'
        $r.OutOfPlan -join ',' | Should Be 'prvWritesprk_ImportBatch (Local)'
    }

    It 'reports no change for a role that holds exactly the plan plus the platform defaults' {
        $held = @{
            a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Basic' }
            b = [pscustomobject]@{ Name = 'prvReadsprk_processingjob'; Depth = 'Basic' }
            c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Basic' }
            y = [pscustomobject]@{ Name = 'prvReadSdkMessage'; Depth = 'Global' }
            z = [pscustomobject]@{ Name = 'prvCreateSharePointData'; Depth = 'Global' }
        }
        $r = Compare-OnboardingRolePrivileges -Plan $plan -Held $held
        $r.ToAdd.Count | Should Be 0
        $r.Deeper.Count | Should Be 0
        $r.OutOfPlan.Count | Should Be 0
        $r.Held.Count | Should Be 3
    }

    It 'reports a role still holding the first apply''s Local Reads as deeper than the plan (the script stops without -NarrowFromLocal)' {
        $held = @{
            a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Local' }
            b = [pscustomobject]@{ Name = 'prvReadsprk_processingjob'; Depth = 'Local' }
            c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Local' }
        }
        $r = Compare-OnboardingRolePrivileges -Plan $plan -Held $held
        $r.Deeper.Count | Should Be 3
        $r.ToAdd.Count | Should Be 0
    }

    It 'flags a Delete, Assign or Share the role holds as out of plan (it never removes them)' {
        $held = @{
            x = [pscustomobject]@{ Name = 'prvDeletesprk_ImportBatch'; Depth = 'Basic' }
            y = [pscustomobject]@{ Name = 'prvAssignsprk_processingjob'; Depth = 'Basic' }
            z = [pscustomobject]@{ Name = 'prvSharesprk_StoredFile'; Depth = 'Basic' }
        }
        $r = Compare-OnboardingRolePrivileges -Plan $plan -Held $held
        $r.OutOfPlan.Count | Should Be 3
        $r.ToAdd.Count | Should Be 3
    }
}

Describe 'Select-OnboardingApproverNarrowing: only the plan''s privileges held at Local' {
    # PrivilegeIds are lower-case, as Get-RolePrivilegeMap keys them.
    $plan = @([pscustomobject]@{ Privilege = 'prvReadsprk_ImportBatch'; PrivilegeId = 'a'; Depth = 'Basic' },
        [pscustomobject]@{ Privilege = 'prvReadsprk_processingjob'; PrivilegeId = 'b'; Depth = 'Basic' },
        [pscustomobject]@{ Privilege = 'prvReadsprk_StoredFile'; PrivilegeId = 'c'; Depth = 'Basic' })
    function Get-Names($sel) { @($sel | ForEach-Object { $_.Privilege } | Sort-Object) -join ',' }

    It 'must-fire: selects each planned privilege held at Local' {
        $held = @{
            a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Local' }
            b = [pscustomobject]@{ Name = 'prvReadsprk_processingjob'; Depth = 'Local' }
            c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Local' }
        }
        Get-Names (Select-OnboardingApproverNarrowing -Plan $plan -Held $held) | Should Be 'prvReadsprk_ImportBatch,prvReadsprk_processingjob,prvReadsprk_StoredFile'
    }

    It 'must-fire: selects only the ones held at Local when the others are right or absent' {
        $held = @{
            a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Basic' }
            c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Local' }
        }
        Get-Names (Select-OnboardingApproverNarrowing -Plan $plan -Held $held) | Should Be 'prvReadsprk_StoredFile'
    }

    It 'must-not-fire: a privilege held at Basic is not selected' {
        $held = @{ a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Basic' }; b = [pscustomobject]@{ Name = 'prvReadsprk_processingjob'; Depth = 'Basic' }; c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Basic' } }
        @(Select-OnboardingApproverNarrowing -Plan $plan -Held $held).Count | Should Be 0
    }

    It 'must-not-fire: a privilege held at Deep or Global is not selected (the script refuses those, it never lowers them)' {
        $held = @{ a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Deep' }; b = [pscustomobject]@{ Name = 'prvReadsprk_processingjob'; Depth = 'Global' }; c = [pscustomobject]@{ Name = 'prvReadsprk_StoredFile'; Depth = 'Local' } }
        Get-Names (Select-OnboardingApproverNarrowing -Plan $plan -Held $held) | Should Be 'prvReadsprk_StoredFile'
    }

    It 'must-not-fire: a privilege outside the plan held at Local is not selected' {
        $held = @{
            x = [pscustomobject]@{ Name = 'prvWritesprk_ImportBatch'; Depth = 'Local' }
            y = [pscustomobject]@{ Name = 'prvReadsprk_Matter'; Depth = 'Local' }
            z = [pscustomobject]@{ Name = 'prvReadsprk_StoredFileVersion'; Depth = 'Local' }
        }
        @(Select-OnboardingApproverNarrowing -Plan $plan -Held $held).Count | Should Be 0
    }

    It 'must-not-fire: a plan row that is itself not at Basic is not selected, and an absent privilege is not' {
        $odd = @([pscustomobject]@{ Privilege = 'prvReadsprk_ImportBatch'; PrivilegeId = 'a'; Depth = 'Local' })
        $held = @{ a = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Local' } }
        @(Select-OnboardingApproverNarrowing -Plan $odd -Held $held).Count | Should Be 0
        @(Select-OnboardingApproverNarrowing -Plan $plan -Held @{}).Count | Should Be 0
    }

    It 'matches the privilege id case-insensitively (the plan''s id may be upper-case)' {
        $p = @([pscustomobject]@{ Privilege = 'prvReadsprk_ImportBatch'; PrivilegeId = 'ABC'; Depth = 'Basic' })
        $held = @{ abc = [pscustomobject]@{ Name = 'prvReadsprk_ImportBatch'; Depth = 'Local' } }
        @(Select-OnboardingApproverNarrowing -Plan $p -Held $held).Count | Should Be 1
    }
}

Describe 'New-OnboardingApproverSolutionComponentBody: AddSolutionComponent for the role' {
    It 'adds the root role to SpaarkeMaster as component type 20, without required components' {
        $b = New-OnboardingApproverSolutionComponentBody
        $b.ComponentId | Should Be $script:K.RoleId
        $b.ComponentType | Should Be 20
        $b.SolutionUniqueName | Should Be 'SpaarkeMaster'
        $b.AddRequiredComponents | Should Be $false
        @($b.Keys).Count | Should Be 4
    }
}

Describe 'Assert-OnboardingEnvironmentGuard (migration module helper, reused)' {
    It 'lets DEV write without -Environment' { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://spaarkedev1.crm.dynamics.com/' -Writes | Should Be 'https://spaarkedev1.crm.dynamics.com' }
    It 'refuses a write to another environment without -Environment' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' -Writes } | Should Throw 'onboarding.env.guard' }
    It 'refuses a -Environment that does not name the URL, in any mode' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' -Environment 'fabrikam' } | Should Throw 'onboarding.env.mismatch' }
    It 'lets another environment write with its label' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' -Environment 'Contoso' -Writes } | Should Not Throw }
}

Describe 'The script refuses before any call (child process, no network)' {
    function Invoke-Child([string]$Path, [string[]]$ArgList) {
        $out = & pwsh -NoProfile -NonInteractive -File $Path @ArgList 2>&1 | Out-String
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $out }
    }

    It '-Apply on a non-DEV environment without -Environment exits 2' {
        $r = Invoke-Child $script:DeployScript @('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Apply')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.guard'
        $r.Output | Should Match 'nothing was read or written'
    }

    It '-Apply and -Verify together exit 2' {
        $r = Invoke-Child $script:DeployScript @('-Apply', '-Verify')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.args\.modes'
    }

    It 'a -Environment that does not name the URL exits 2 even without -Apply' {
        $r = Invoke-Child $script:DeployScript @('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Environment', 'fabrikam')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.mismatch'
    }

    It '-NarrowFromLocal without -Apply exits 2 (dry run and -Verify never lower a privilege)' {
        $r = Invoke-Child $script:DeployScript @('-NarrowFromLocal')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.args\.narrow'
        $r.Output | Should Match 'nothing was read or written'
        $v = Invoke-Child $script:DeployScript @('-Verify', '-NarrowFromLocal')
        $v.ExitCode | Should Be 2
        $v.Output | Should Match 'onboarding\.args\.narrow'
    }

    It '-NarrowFromLocal with -Apply on a non-DEV environment without -Environment still exits 2 on the environment guard' {
        $r = Invoke-Child $script:DeployScript @('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Apply', '-NarrowFromLocal')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.guard'
    }

    It 'a URL that is not an https environment root exits 2' {
        $r = Invoke-Child $script:DeployScript @('-EnvironmentUrl', 'http://contoso.crm.dynamics.com/api')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.bad_url'
    }
}

Describe 'The script text (structure the live run depends on)' {
    $text = Get-Content -Raw -LiteralPath $script:DeployScript

    It 'has the migration script''s mode switches and no removal or override switch' {
        $text | Should Match '\[switch\]\$Apply'
        $text | Should Match '\[switch\]\$Verify'
        $text | Should Not Match '\[switch\]\$Remove'
        $text | Should Not Match 'IncludeCreatedOnOverride'
    }

    It 'adds the role to the solution through the module''s body and decides membership through the shared helper' {
        $text | Should Match 'AddSolutionComponent'
        $text | Should Match 'New-OnboardingApproverSolutionComponentBody'
        $text | Should Match 'common/DataverseSolutionMembership\.ps1'
        $text | Should Match 'Test-DvInSolution'
        $text | Should Not Match 'solutioncomponents\?'
    }

    It 'has the opt-in -NarrowFromLocal switch, refused without -Apply, and selects through the module function' {
        $text | Should Match '\[switch\]\$NarrowFromLocal'
        $text | Should Match 'NarrowFromLocal -and -not \$Apply'
        $text | Should Match 'Select-OnboardingApproverNarrowing -Plan \$resolved'
    }

    It 'removes with RemovePrivilegeRole as a privilege entity reference (Privilege, not PrivilegeId) and reads the removal back' {
        $text | Should Match 'roles\(\$RoleId\)/Microsoft\.Dynamics\.CRM\.RemovePrivilegeRole'
        $text | Should Match "Privilege = @\{ '@odata\.type' = 'Microsoft\.Dynamics\.CRM\.privilege'; privilegeid = "
        $text | Should Not Match 'RemovePrivilegeRole[^\r\n]*PrivilegeId'
        $text | Should Match 'did not take: .* still reads as held'
    }

    It 'removes only after every refusal (the deeper and out-of-plan checks come before the first RemovePrivilegeRole)' {
        $removeAt = $text.IndexOf('RemovePrivilegeRole" -Method POST')
        $removeAt -gt 0 | Should Be $true
        $text.IndexOf('This script never lowers a privilege') -lt $removeAt | Should Be $true
        $text.IndexOf('This script removes nothing; take it to the owner') -lt $removeAt | Should Be $true
        # exactly one RemovePrivilegeRole call site, the narrowing's
        ([regex]::Matches($text, 'RemovePrivilegeRole" -Method POST')).Count | Should Be 1
    }

    It 'asserts the resolved privilege names again before it writes' {
        $text | Should Match 'Assert-OnboardingApproverRolePlan -Plan \$resolved'
    }

    It 'reports holders as information only (no holder gap)' {
        $text | Should Not Match 'HolderGaps'
        $text | Should Match 'information only'
    }
}
