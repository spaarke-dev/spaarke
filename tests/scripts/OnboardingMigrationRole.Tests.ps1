# tests/scripts/OnboardingMigrationRole.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 021: scripts/onboarding/OnboardingMigrationRole.psm1 and the two scripts that use it. No network:
# the plan builder and the guards are pure, the user operations run against a fake Dataverse through the module's one seam
# (Set-OnboardingDvTransport), and the script-level guards refuse before their first call. They prove:
#   - the plan is exactly the privilege table of notes/migration-role-privileges.md (uac-r2 ruling 2026-12-08), and the R1 list is task 012's;
#   - the builder refuses, with a named code, a bypass privilege, Delete, Share, a table outside the lists, a privilege or depth outside the
#     rules, and the created-on override without -Reason (both scripts exit 2 before any call for the last one and for the environment guard);
#   - the default-team Read preflight fires on a missing Read and does not fire when every R1 table is covered;
#   - -Apply writes the object id in the same POST as the client id and refuses a row whose object id, unit or roles differ;
#   - -Remove removes only the migration role and disables the user; it never touches another role and never disables a user that holds one.
#
# Pester 3.4 under pwsh 7:  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/OnboardingMigrationRole.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ModulePath = Join-Path $repoRoot 'scripts/onboarding/OnboardingMigrationRole.psm1'
$script:RoleScript = Join-Path $repoRoot 'scripts/onboarding/Deploy-OnboardingMigrationRole.ps1'
$script:UserScript = Join-Path $repoRoot 'scripts/onboarding/Set-OnboardingMigrationUser.ps1'
$script:LandingScript = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingLandingSchema.ps1'
$script:NotesPath = Join-Path $repoRoot 'projects/spaarke-data-onboarding-r1/notes/migration-role-privileges.md'
Import-Module $script:ModulePath -Force
$script:K = Get-OnboardingMigrationRoleConstants

function Format-Plan($plan) { @($plan | ForEach-Object { if ($_.Table) { "$($_.Table)|$($_.Verb)|$($_.Depth)" } else { "$($_.Privilege)|$($_.Depth)" } } | Sort-Object) -join ';' }
function New-Entry([string]$Table, [string]$Verb, [string]$Depth, [string]$Privilege = $null) { [pscustomobject]@{ Table = $Table; Verb = $Verb; Depth = $Depth; Privilege = $Privilege } }
function Get-ValidPlan { New-OnboardingMigrationRolePlan }

# The expected plan, written out independently of the module's rules.
$script:Expected = @()
$r1 = 'sprk_organization', 'contact', 'sprk_matter', 'sprk_project', 'sprk_externalidentifier', 'sprk_event', 'sprk_communication', 'sprk_document'
foreach ($t in $r1) { foreach ($v in 'Create', 'Read', 'Write', 'Append', 'AppendTo', 'Assign') { $script:Expected += New-Entry $t $v 'Deep' } }
foreach ($v in 'Create', 'Read', 'Write', 'Append', 'AppendTo') { $script:Expected += New-Entry 'sprk_importbatch' $v 'Deep' }
# uac-r2 round 2: stage runs are owned by the batch approver team, so sprk_processingjob also holds Assign at Deep.
foreach ($v in 'Create', 'Read', 'Write', 'Append', 'AppendTo', 'Assign') { $script:Expected += New-Entry 'sprk_processingjob' $v 'Deep' }
foreach ($t in 'sprk_mattertype_ref', 'sprk_practicearea_ref', 'sprk_eventtype_ref', 'sprk_organizationtype_ref', 'sprk_contacttype_ref', 'sprk_projecttype_ref') {
    foreach ($v in 'Read', 'AppendTo') { $script:Expected += New-Entry $t $v 'Global' }
}
$script:Expected += New-Entry 'systemuser' 'Read' 'Deep'
$script:Expected += New-Entry 'team' 'Read' 'Global'
$script:Expected += New-Entry 'businessunit' 'Read' 'Global'

Describe 'New-OnboardingMigrationRolePlan: exactly the ruled privileges' {
    It 'produces the 74 privileges and depths of the uac-r2 rulings, nothing else' {
        $plan = Get-ValidPlan
        $plan.Count | Should Be 74
        Format-Plan $plan | Should Be (Format-Plan $script:Expected)
    }

    It 'matches the privilege table in notes/migration-role-privileges.md row for row' {
        $rows = @(Get-Content -LiteralPath $script:NotesPath | Where-Object { $_ -match '^\| `([a-z_]+)` \| ([A-Za-z, ]+) \| (Deep|Global) \|' } | ForEach-Object {
                $null = $_ -match '^\| `([a-z_]+)` \| ([A-Za-z, ]+) \| (Deep|Global) \|'
                $t = $Matches[1]; $d = $Matches[3]
                foreach ($v in ($Matches[2] -split ',\s*')) { New-Entry $t $v.Trim() $d }
            })
        $rows.Count | Should Be 74
        Format-Plan $rows | Should Be (Format-Plan (Get-ValidPlan))
    }

    It 'gives every privilege a reason' {
        @(Get-ValidPlan | Where-Object { [string]::IsNullOrWhiteSpace($_.Reason) }).Count | Should Be 0
    }

    It 'uses task 012''s eight R1 tables (Setup-OnboardingLandingSchema.ps1 $Targets)' {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:LandingScript, [ref]$tokens, [ref]$errors)
        $assign = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq '$Targets' }, $true) | Select-Object -First 1
        $targets = @(Invoke-Expression $assign.Right.Extent.Text)
        ($script:K.R1Tables -join ',') | Should Be ($targets -join ',')
    }

    It 'holds no Assign outside the R1 tables and sprk_processingjob, and no Assign at Global' {
        @(Get-ValidPlan | Where-Object { $_.Verb -eq 'Assign' -and (($r1 + 'sprk_processingjob') -notcontains $_.Table -or $_.Depth -ne 'Deep') }).Count | Should Be 0
        @(Get-ValidPlan | Where-Object { $_.Verb -eq 'Assign' -and $_.Table -eq 'sprk_processingjob' -and $_.Depth -eq 'Deep' }).Count | Should Be 1
    }

    It 'leaves sprk_recordtype_ref out (task 015 has not derived the regarding pair) and gives systemuser no AppendTo (task 035)' {
        @(Get-ValidPlan | Where-Object { $_.Table -eq 'sprk_recordtype_ref' }).Count | Should Be 0
        @(Get-ValidPlan | Where-Object { $_.Table -eq 'systemuser' -and $_.Verb -ne 'Read' }).Count | Should Be 0
    }

    It 'drops a table''s six privileges when the R1 list drops it (Q-O5: sprk_externalidentifier)' {
        $plan = New-OnboardingMigrationRolePlan -R1Tables @($r1 | Where-Object { $_ -ne 'sprk_externalidentifier' })
        $plan.Count | Should Be 68
        @($plan | Where-Object { $_.Table -eq 'sprk_externalidentifier' }).Count | Should Be 0
    }

    It 'refuses an R1 table that is not task 012''s' {
        { New-OnboardingMigrationRolePlan -R1Tables @('sprk_matter', 'account') } | Should Throw 'onboarding.role.table_out_of_list'
    }
}

Describe 'prvOverrideCreatedOnCreatedBy: only with -IncludeCreatedOnOverride and -Reason' {
    It 'is not in the plan without the switch' {
        @(Get-ValidPlan | Where-Object { $_.Privilege -eq 'prvOverrideCreatedOnCreatedBy' }).Count | Should Be 0
    }

    It 'is added at Global, with the reason, when both are given' {
        $plan = New-OnboardingMigrationRolePlan -IncludeCreatedOnOverride -Reason 'D-ON-12 decided: keep source dates'
        $o = @($plan | Where-Object { $_.Privilege -eq 'prvOverrideCreatedOnCreatedBy' })
        $o.Count | Should Be 1
        $o[0].Depth | Should Be 'Global'
        $o[0].Reason | Should Match 'keep source dates'
        $plan.Count | Should Be 75
    }

    It 'is refused without -Reason (blank counts as missing)' {
        { New-OnboardingMigrationRolePlan -IncludeCreatedOnOverride } | Should Throw 'onboarding.role.override_reason_missing'
        { New-OnboardingMigrationRolePlan -IncludeCreatedOnOverride -Reason '  ' } | Should Throw 'onboarding.role.override_reason_missing'
    }

    It 'is refused in a plan that did not ask for it' {
        $plan = @(Get-ValidPlan) + (New-Entry $null $null 'Global' 'prvOverrideCreatedOnCreatedBy')
        { Assert-OnboardingMigrationRolePlan -Plan $plan } | Should Throw 'onboarding.role.override_not_requested'
    }
}

Describe 'Assert-OnboardingMigrationRolePlan: refusals (fail closed, named codes)' {
    $cases = @(
        @{ Case = 'a bypass privilege (no table)'; Entry = (New-Entry $null $null 'Global' 'prvBypassCustomBusinessLogic'); Code = 'onboarding.role.bypass_privilege' }
        @{ Case = 'prvBypassCustomPlugins'; Entry = (New-Entry $null $null 'Global' 'prvBypassCustomPlugins'); Code = 'onboarding.role.bypass_privilege' }
        @{ Case = 'Delete on an R1 table'; Entry = (New-Entry 'sprk_matter' 'Delete' 'Deep'); Code = 'onboarding.role.delete_privilege' }
        @{ Case = 'a prvDelete name'; Entry = (New-Entry 'sprk_matter' 'Write' 'Deep' 'prvDeletesprk_Matter'); Code = 'onboarding.role.delete_privilege' }
        @{ Case = 'Share on an R1 table'; Entry = (New-Entry 'sprk_document' 'Share' 'Deep'); Code = 'onboarding.role.share_privilege' }
        @{ Case = 'a table outside the lists'; Entry = (New-Entry 'account' 'Read' 'Global'); Code = 'onboarding.role.table_out_of_list' }
        @{ Case = 'sprk_recordtype_ref'; Entry = (New-Entry 'sprk_recordtype_ref' 'AppendTo' 'Global'); Code = 'onboarding.role.table_out_of_list' }
        @{ Case = 'Assign on the batch table'; Entry = (New-Entry 'sprk_importbatch' 'Assign' 'Deep'); Code = 'onboarding.role.privilege_out_of_list' }
        @{ Case = 'Assign on sprk_processingjob at Global'; Entry = (New-Entry 'sprk_processingjob' 'Assign' 'Global'); Code = 'onboarding.role.depth_out_of_list' }
        @{ Case = 'Create on a _ref table (Q-021-3 narrow default)'; Entry = (New-Entry 'sprk_mattertype_ref' 'Create' 'Global'); Code = 'onboarding.role.privilege_out_of_list' }
        @{ Case = 'AppendTo on systemuser'; Entry = (New-Entry 'systemuser' 'AppendTo' 'Deep'); Code = 'onboarding.role.privilege_out_of_list' }
        @{ Case = 'Write on systemuser'; Entry = (New-Entry 'systemuser' 'Write' 'Deep'); Code = 'onboarding.role.privilege_out_of_list' }
        @{ Case = 'a non-table privilege other than the override'; Entry = (New-Entry $null $null 'Global' 'prvPublishCustomization'); Code = 'onboarding.role.privilege_out_of_list' }
        @{ Case = 'a name that does not match its verb'; Entry = (New-Entry 'sprk_matter' 'Append' 'Deep' 'prvAppendTosprk_Matter'); Code = 'onboarding.role.privilege_out_of_list' }
        @{ Case = 'Assign at Global'; Entry = (New-Entry 'sprk_matter' 'Assign' 'Global'); Code = 'onboarding.role.depth_out_of_list' }
        @{ Case = 'Read on an R1 table at Global'; Entry = (New-Entry 'contact' 'Read' 'Global'); Code = 'onboarding.role.depth_out_of_list' }
        @{ Case = 'systemuser Read at Global'; Entry = (New-Entry 'systemuser' 'Read' 'Global'); Code = 'onboarding.role.depth_out_of_list' }
    )
    It 'refuses <Case>' -TestCases $cases {
        param($Case, $Entry, $Code)
        { Assert-OnboardingMigrationRolePlan -Plan (@(Get-ValidPlan) + $Entry) } | Should Throw $Code
    }

    It 'carries the code in Exception.Data (the scripts map it to exit 2)' {
        try { Assert-OnboardingMigrationRolePlan -Plan @(New-Entry 'sprk_matter' 'Delete' 'Deep'); throw 'not refused' }
        catch { Get-OnboardingRefusalCode $_ | Should Be 'onboarding.role.delete_privilege' }
    }

    It 'passes resolved names that match their verbs (AppendTo is not read as Append)' {
        { Assert-OnboardingMigrationRolePlan -Plan @((New-Entry 'sprk_matter' 'AppendTo' 'Deep' 'prvAppendTosprk_Matter'), (New-Entry 'sprk_matter' 'Append' 'Deep' 'prvAppendsprk_Matter')) } | Should Not Throw
    }
}

Describe 'Compare-OnboardingRolePrivileges' {
    $plan = @([pscustomobject]@{ Privilege = 'prvReadsprk_Matter'; PrivilegeId = 'A'; Depth = 'Deep' }, [pscustomobject]@{ Privilege = 'prvReadTeam'; PrivilegeId = 'B'; Depth = 'Global' })
    It 'adds what is missing or held lower, flags what is held deeper, and reports out-of-plan privileges but not platform defaults' {
        $held = @{ a = [pscustomobject]@{ Name = 'prvReadsprk_Matter'; Depth = 'Global' }; b = [pscustomobject]@{ Name = 'prvReadTeam'; Depth = 'Deep' }
            x = [pscustomobject]@{ Name = 'prvDeletesprk_Matter'; Depth = 'Basic' }; y = [pscustomobject]@{ Name = 'prvReadPluginType'; Depth = 'Global' } }
        $r = Compare-OnboardingRolePrivileges -Plan $plan -Held $held
        @($r.Deeper | ForEach-Object { $_.Privilege }) -join ',' | Should Be 'prvReadsprk_Matter'
        @($r.ToAdd | ForEach-Object { $_.Privilege }) -join ',' | Should Be 'prvReadTeam'
        $r.OutOfPlan -join ',' | Should Be 'prvDeletesprk_Matter (Basic)'
    }
}

Describe 'Assert-OnboardingEnvironmentGuard' {
    It 'lets DEV write without -Environment' { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://spaarkedev1.crm.dynamics.com/' -Writes | Should Be 'https://spaarkedev1.crm.dynamics.com' }
    It 'lets another environment read without -Environment' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' } | Should Not Throw }
    It 'refuses a write to another environment without -Environment' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' -Writes } | Should Throw 'onboarding.env.guard' }
    It 'refuses a -Environment that does not name the URL, in any mode' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' -Environment 'fabrikam' } | Should Throw 'onboarding.env.mismatch' }
    It 'lets another environment write with its label' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'https://contoso.crm.dynamics.com' -Environment 'Contoso' -Writes } | Should Not Throw }
    It 'refuses a URL that is not an https environment root' { { Assert-OnboardingEnvironmentGuard -EnvironmentUrl 'http://contoso.crm.dynamics.com/api' } | Should Throw 'onboarding.env.bad_url' }
}

Describe 'The scripts refuse before any call (child process, no network)' {
    function Invoke-Child([string]$Path, [string[]]$ArgList) {
        $out = & pwsh -NoProfile -NonInteractive -File $Path @ArgList 2>&1 | Out-String
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $out }
    }
    $ids = @('-ClientId', '11111111-1111-1111-1111-111111111111', '-ObjectId', '22222222-2222-2222-2222-222222222222')

    It 'Deploy -Apply on a non-DEV environment without -Environment exits 2' {
        $r = Invoke-Child $script:RoleScript @('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Apply')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.guard'
        $r.Output | Should Match 'nothing was read or written'
    }
    It 'Deploy -IncludeCreatedOnOverride without -Reason exits 2 and writes nothing' {
        $r = Invoke-Child $script:RoleScript @('-IncludeCreatedOnOverride', '-Apply')
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.role\.override_reason_missing'
    }
    It 'Set-OnboardingMigrationUser -Apply on a non-DEV environment without -Environment exits 2' {
        $r = Invoke-Child $script:UserScript (@('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-BusinessUnitName', 'Contoso', '-Apply') + $ids)
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.guard'
    }
    It 'Set-OnboardingMigrationUser -Remove on a non-DEV environment without -Environment exits 2' {
        $r = Invoke-Child $script:UserScript (@('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Remove') + $ids)
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.env\.guard'
    }
    It 'Set-OnboardingMigrationUser needs -BusinessUnitName outside DEV' {
        $r = Invoke-Child $script:UserScript (@('-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Environment', 'contoso', '-Apply') + $ids)
        $r.ExitCode | Should Be 2
        $r.Output | Should Match 'onboarding\.args\.business_unit'
    }
}

# ---------------------------------------------------------------------------
# A fake Dataverse behind the module's seam
# ---------------------------------------------------------------------------
$script:Root = '00000000-0000-0000-0000-0000000000b0'
$script:Bu = '00000000-0000-0000-0000-0000000000b1'
$script:Secure = '00000000-0000-0000-0000-0000000000b2'
$script:Other = '00000000-0000-0000-0000-0000000000b3'
$script:Direct = '00000000-0000-0000-0000-0000000000b4'
$script:External = '00000000-0000-0000-0000-0000000000b5'
$script:Copy = '00000000-0000-0000-0000-0000000000c0'
$script:DefaultTeam = '00000000-0000-0000-0000-0000000000d0'
$script:ApproverTeam = '00000000-0000-0000-0000-0000000000a9'
$script:Client = '11111111-1111-1111-1111-111111111111'
$script:Object = '22222222-2222-2222-2222-222222222222'
$script:UserId = '33333333-3333-3333-3333-333333333333'
$script:Schemas = @{ sprk_organization = 'sprk_Organization'; contact = 'Contact'; sprk_matter = 'sprk_Matter'; sprk_project = 'sprk_Project'
    sprk_externalidentifier = 'sprk_externalidentifier'; sprk_event = 'sprk_Event'; sprk_communication = 'sprk_Communication'; sprk_document = 'sprk_Document' }

# Business units by name (Dataverse's name eq): the customer unit, the root under a name, and the three reserved units.
function Get-DefaultUnits {
    @{
        'Spaarke Business Unit 1' = @([pscustomobject]@{ businessunitid = $script:Bu; name = 'Spaarke Business Unit 1'; _parentbusinessunitid_value = $script:Root })
        'Spaarke Root'            = @([pscustomobject]@{ businessunitid = $script:Root; name = 'Spaarke Root'; _parentbusinessunitid_value = $null })
        'Secure Record'           = @([pscustomobject]@{ businessunitid = $script:Secure; name = 'Secure Record'; _parentbusinessunitid_value = $script:Root })
        'Spaarke Direct Messages' = @([pscustomobject]@{ businessunitid = $script:Direct; name = 'Spaarke Direct Messages'; _parentbusinessunitid_value = $script:Root })
        'External Collaborators'  = @([pscustomobject]@{ businessunitid = $script:External; name = 'External Collaborators'; _parentbusinessunitid_value = $script:Root })
    }
}

function New-FakeDv {
    param([object[]]$Users = @(), [hashtable]$UserRoles = @{}, [string[]]$TeamReads = $null, [bool]$RoleExists = $true, [hashtable]$UserTeams = @{}, [hashtable]$Units = $null,
        [object]$DefaultRoleInherits = 1, [string[]]$ApproverReads = @('prvReadsprk_processingjob'), [object[]]$ApproverTeams = $null, [bool]$ProcessingJobExists = $true)
    if ($null -eq $TeamReads) { $TeamReads = @($script:Schemas.Values | ForEach-Object { "prvRead$_" }) }
    if ($null -eq $Units) { $Units = Get-DefaultUnits }
    if ($null -eq $ApproverTeams) { $ApproverTeams = @([pscustomobject]@{ teamid = $script:ApproverTeam; name = 'Onboarding Batch Approvers'; _businessunitid_value = $script:Bu }) }
    $schemas = @{} + $script:Schemas
    if ($ProcessingJobExists) { $schemas['sprk_processingjob'] = 'sprk_processingjob' }
    $global:FakeDv = @{ Users = [System.Collections.Generic.List[object]]::new(); UserRoles = @{}; TeamReads = $TeamReads; RoleExists = $RoleExists; Units = $Units
        DefaultRoleInherits = $DefaultRoleInherits; ApproverReads = $ApproverReads; ApproverTeams = $ApproverTeams; ApproverTeam = $script:ApproverTeam
        UserTeams = $UserTeams; Calls = [System.Collections.Generic.List[string]]::new(); Bodies = [System.Collections.Generic.List[object]]::new()
        K = $script:K; Root = $script:Root; Bu = $script:Bu; Secure = $script:Secure; Copy = $script:Copy; DefaultTeam = $script:DefaultTeam; Schemas = $schemas }
    foreach ($u in $Users) { $global:FakeDv.Users.Add($u) }
    foreach ($k in $UserRoles.Keys) { $global:FakeDv.UserRoles[$k] = [System.Collections.Generic.List[object]]::new(); foreach ($r in $UserRoles[$k]) { $global:FakeDv.UserRoles[$k].Add($r) } }
    Set-OnboardingDvTransport {
        param($Method, $Path, $Body)
        $f = $global:FakeDv
        $f.Calls.Add("$Method $Path"); if ($null -ne $Body) { $f.Bodies.Add($Body) }
        $v = { param($rows) [pscustomobject]@{ value = @($rows) } }
        if ($Method -eq 'GET') {
            if ($Path -like 'businessunits?$filter=_parentbusinessunitid_value eq null*') { return & $v @([pscustomobject]@{ businessunitid = $f.Root }) }
            if ($Path -match "^businessunits\?\`$filter=name eq '([^']+)'") {
                $n = [Uri]::UnescapeDataString($Matches[1]).Replace("''", "'")
                if ($f.Units.ContainsKey($n)) { return & $v @($f.Units[$n]) }
                return & $v @()
            }
            if ($Path -like "roles?`$filter=roleid eq *") { if ($f.RoleExists) { return & $v @([pscustomobject]@{ roleid = $f.K.RoleId; name = $f.K.RoleName }) } else { return & $v @() } }
            if ($Path -like "roles?`$filter=_parentrootroleid_value eq *") { return & $v @([pscustomobject]@{ roleid = $f.Copy; name = $f.K.RoleName }) }
            if ($Path -match '^systemusers\?\$filter=applicationid eq ([0-9a-f-]+)') { $id = $Matches[1]; return & $v @($f.Users | Where-Object { $_.applicationid -eq $id }) }
            if ($Path -match '^systemusers\(([^)]+)\)/systemuserroles_association') { $id = $Matches[1]; return & $v @(if ($f.UserRoles.ContainsKey($id)) { $f.UserRoles[$id] }) }
            if ($Path -match '^systemusers\(([^)]+)\)/teammembership_association') { $id = $Matches[1]; return & $v @(if ($f.UserTeams.ContainsKey($id)) { $f.UserTeams[$id] }) }
            if ($Path -match "^EntityDefinitions\?\`$filter=LogicalName eq '([^']+)'") { $t = $Matches[1]; return & $v @(if ($f.Schemas.ContainsKey($t)) { [pscustomobject]@{ LogicalName = $t; SchemaName = $f.Schemas[$t] } }) }
            if ($Path -like 'teams?$filter=isdefault eq true*') { return & $v @([pscustomobject]@{ teamid = $f.DefaultTeam; name = 'Spaarke Business Unit 1' }) }
            if ($Path -like 'teams?$filter=teamtype eq 0 and isdefault eq false*') { return & $v @($f.ApproverTeams) }
            if ($Path -match '^teams\(([^)]+)\)/teamroles_association') {
                $tid = $Matches[1]
                if ($tid -eq $f.DefaultTeam) { return & $v @([pscustomobject]@{ roleid = 'r-basic'; name = 'Spaarke Basic User'; isinherited = $f.DefaultRoleInherits }) }
                if ($tid -eq $f.ApproverTeam) { return & $v @([pscustomobject]@{ roleid = 'r-appr'; name = 'Onboarding Approver'; isinherited = 0 }) }
                return & $v @()
            }
            if ($Path -match '^RetrieveRolePrivilegesRole\(RoleId=([^)]+)\)') {
                $names = if ($Matches[1] -eq 'r-appr') { $f.ApproverReads } else { $f.TeamReads }
                return [pscustomobject]@{ RolePrivileges = @($names | ForEach-Object { [pscustomobject]@{ PrivilegeName = $_; Depth = 'Basic' } }) }
            }
        }
        if ($Method -eq 'POST' -and $Path -eq 'systemusers') {
            $f.Users.Add([pscustomobject]@{ systemuserid = '44444444-4444-4444-4444-444444444444'; fullname = 'new'; applicationid = $Body.applicationid
                    azureactivedirectoryobjectid = $Body.azureactivedirectoryobjectid; _businessunitid_value = ($Body.'businessunitid@odata.bind' -replace '^/businessunits\((.+)\)$', '$1'); isdisabled = $false })
            return $null
        }
        if ($Method -eq 'POST' -and $Path -match '^systemusers\(([^)]+)\)/systemuserroles_association/\$ref') {
            $id = $Matches[1]; if (-not $f.UserRoles.ContainsKey($id)) { $f.UserRoles[$id] = [System.Collections.Generic.List[object]]::new() }
            $rid = [string]($Body.'@odata.id' -replace '^.*roles\((.+)\)$', '$1')
            $f.UserRoles[$id].Add([pscustomobject]@{ roleid = $rid; name = $f.K.RoleName; _parentrootroleid_value = $f.K.RoleId }); return $null
        }
        if ($Method -eq 'DELETE' -and $Path -match '^systemusers\(([^)]+)\)/systemuserroles_association\(([^)]+)\)/\$ref') {
            $id = $Matches[1]; $rid = $Matches[2]
            $keep = @($f.UserRoles[$id] | Where-Object { $_.roleid -ne $rid }); $f.UserRoles[$id] = [System.Collections.Generic.List[object]]::new(); foreach ($x in $keep) { $f.UserRoles[$id].Add($x) }; return $null
        }
        if ($Method -eq 'PATCH' -and $Path -match '^systemusers\(([^)]+)\)$') { $id = $Matches[1]; foreach ($u in $f.Users) { if ($u.systemuserid -eq $id) { $u.isdisabled = $Body.isdisabled } }; return $null }
        throw "fake Dataverse: unexpected $Method $Path"
    }
}

function New-User([string]$Bu = $script:Bu, [string]$ObjectId = $script:Object, [bool]$Disabled = $false) {
    [pscustomobject]@{ systemuserid = $script:UserId; fullname = 'onboarding job'; applicationid = $script:Client; azureactivedirectoryobjectid = $ObjectId; _businessunitid_value = $Bu; isdisabled = $Disabled }
}
function New-RoleRow([string]$Id, [string]$Name, [string]$RootId) { [pscustomobject]@{ roleid = $Id; name = $Name; _parentrootroleid_value = $RootId } }
function Get-Writes { @($global:FakeDv.Calls | Where-Object { $_ -notlike 'GET *' }) }
function Invoke-User([string]$Mode, [string]$Unit = 'Spaarke Business Unit 1') { Invoke-OnboardingMigrationUser -Mode $Mode -ClientId $script:Client -ObjectId $script:Object -BusinessUnitName $Unit -ApproverTeamId $script:ApproverTeam }
function Get-Code([scriptblock]$Block) { try { $null = & $Block; return '(no refusal)' } catch { $c = Get-OnboardingRefusalCode $_; if ($c) { return $c } else { return "(uncoded: $($_.Exception.Message))" } } }
function New-TeamRow([string]$Id, [string]$Name, [string]$Bu) { [pscustomobject]@{ teamid = $Id; name = $Name; _businessunitid_value = $Bu } }

Describe 'Default-team Read preflight (must fire / must not fire)' {
    $names = [ordered]@{ sprk_matter = 'prvReadsprk_Matter'; contact = 'prvReadContact' }
    It 'does not fire when the default team''s roles hold Read on every table, at any depth' {
        @(Get-DefaultTeamReadGaps -ReadPrivilegeNames $names -HeldPrivilegeNames @('prvReadsprk_Matter', 'prvReadContact', 'prvWriteContact')).Count | Should Be 0
    }
    It 'fires on each table whose Read is missing' {
        (@(Get-DefaultTeamReadGaps -ReadPrivilegeNames $names -HeldPrivilegeNames @('prvReadsprk_Matter', 'prvWriteContact')) -join ',') | Should Be 'contact'
    }
    It 'live: does not fire on the DEV-shaped default team (Basic User reads all eight)' {
        New-FakeDv
        @((Test-OnboardingDefaultTeamRead -BusinessUnitId $script:Bu).Gaps).Count | Should Be 0
    }
    It 'live: fires and -Apply refuses before any write when one R1 table is not readable' {
        New-FakeDv -TeamReads @($script:Schemas.Values | Where-Object { $_ -ne 'sprk_Communication' } | ForEach-Object { "prvRead$_" })
        (@((Test-OnboardingDefaultTeamRead -BusinessUnitId $script:Bu).Gaps) -join ',') | Should Be 'sprk_communication'
        { Invoke-User 'Apply' } | Should Throw 'onboarding.user.default_team_read'
        @(Get-Writes).Count | Should Be 0
    }
}

Describe 'Invoke-OnboardingMigrationUser -Apply / -DryRun / -Verify' {
    It 'creates the user with the object id in the same POST as the client id, in the customer unit, then assigns only the role copy' {
        New-FakeDv
        $null = Invoke-User 'Apply'
        $w = @(Get-Writes)
        ($w -join ' | ') | Should Be "POST systemusers | POST systemusers(44444444-4444-4444-4444-444444444444)/systemuserroles_association/`$ref"
        $b = $global:FakeDv.Bodies[0]
        $b.applicationid | Should Be $script:Client
        $b.azureactivedirectoryobjectid | Should Be $script:Object
        $b.'businessunitid@odata.bind' | Should Be "/businessunits($($script:Bu))"
        $global:FakeDv.Bodies[1].'@odata.id' | Should Match "roles\($($script:Copy)\)$"
    }
    It 'is idempotent: a second Apply writes nothing' {
        New-FakeDv -Users @(New-User) -UserRoles @{ $script:UserId = @(New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId) }
        $null = Invoke-User 'Apply'
        @(Get-Writes).Count | Should Be 0
    }
    It 'a dry run writes nothing' {
        New-FakeDv
        $r = Invoke-User 'DryRun'
        @(Get-Writes).Count | Should Be 0
        ($r.Lines -join "`n") | Should Match 'WOULD CREATE application user'
    }
    It 'refuses an existing row whose object id differs (auth-v4 10.4), before any write' {
        New-FakeDv -Users @(New-User -ObjectId '55555555-5555-5555-5555-555555555555')
        { Invoke-User 'Apply' } | Should Throw 'onboarding.user.object_id'
        @(Get-Writes).Count | Should Be 0
    }
    It 'refuses a client id passed as the object id' {
        { Invoke-OnboardingMigrationUser -Mode DryRun -ClientId $script:Client -ObjectId $script:Client -BusinessUnitName 'Spaarke Business Unit 1' } | Should Throw 'onboarding.user.object_id'
    }
    It 'never moves an existing user from another unit' {
        New-FakeDv -Users @(New-User -Bu $script:Other)
        { Invoke-User 'Apply' } | Should Throw 'onboarding.user.foreign_business_unit'
        @(Get-Writes).Count | Should Be 0
    }
    It 'stops, also in a dry run, when the user holds a role this script did not add (escalation 3), removing nothing' {
        New-FakeDv -Users @(New-User) -UserRoles @{ $script:UserId = @(New-RoleRow 'r-sa' 'System Administrator' 'r-sa') }
        { Invoke-User 'DryRun' } | Should Throw 'onboarding.user.other_roles'
        { Invoke-User 'Apply' } | Should Throw 'onboarding.user.other_roles'
        @(Get-Writes).Count | Should Be 0
    }
    It 'refuses the reserved unit as the target and a membership of a reserved-unit team' {
        New-FakeDv
        { Invoke-User 'DryRun' 'Secure Record' } | Should Throw 'onboarding.user.business_unit'
        New-FakeDv -Users @(New-User) -UserTeams @{ $script:UserId = @([pscustomobject]@{ teamid = 't1'; name = 'Secure Record Owners'; _businessunitid_value = $script:Secure }) }
        { Invoke-User 'Apply' } | Should Throw 'onboarding.user.reserved_team'
        @(Get-Writes).Count | Should Be 0
    }
    It 'refuses -Apply while the role does not exist' {
        New-FakeDv -RoleExists $false
        { Invoke-User 'Apply' } | Should Throw 'onboarding.user.role_missing'
        @(Get-Writes).Count | Should Be 0
    }
    It '-Verify reports gaps instead of throwing, and writes nothing' {
        New-FakeDv -Users @(New-User -Disabled $true)
        $r = Invoke-User 'Verify'
        @(Get-Writes).Count | Should Be 0
        ($r.Gaps -join "`n") | Should Match 'is disabled'
        ($r.Gaps -join "`n") | Should Match 'does not hold'
    }
}

Describe 'Review rounds 1-2: the reserved units, as provisioning decides them (names resolved in Dataverse, ids compared)' {
    It 'has no operator parameter that names a reserved unit (module function and user script)' {
        (Get-Command Invoke-OnboardingMigrationUser).Parameters.Keys -contains 'ReservedBusinessUnitName' | Should Be $false
        @((Get-Command Invoke-OnboardingMigrationUser).Parameters.Keys | Where-Object { $_ -match '(?i)reserved' }).Count | Should Be 0
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:UserScript, [ref]$tokens, [ref]$errors)
        @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath } | Where-Object { $_ -match '(?i)reserved' }).Count | Should Be 0
    }
    It 'reads the names from the config files provisioning reads, plus provisioning''s two constants' {
        $u = @(Get-OnboardingReservedUnits)
        (@($u | ForEach-Object { "$($_.Name)|$($_.Required)" }) -join ',') | Should Be 'Secure Record|True,Spaarke Direct Messages|True,External Collaborators|True,Spaarke Ontology Writer|False'
        $u[0].Name | Should Be ((Get-Content -Raw (Join-Path $repoRoot 'config/secure-record-owner-role.json') | ConvertFrom-Json).businessUnitName)
        $u[2].Name | Should Be ((Get-Content -Raw (Join-Path $repoRoot 'config/external-collaborator-role.json') | ConvertFrom-Json).businessUnit.name)
    }
    It 'pins the constants to provisioning''s C# sources and the lookup cap to H10''s' {
        $src = Join-Path $repoRoot 'src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers'
        (Get-Content -Raw (Join-Path $src 'CustomerOwnerTeams/CustomerOwnerTeamsProcedure.cs')) | Should Match ([regex]::Escape("DefaultDirectMessageBusinessUnitName = `"$($script:K.DirectMessageBusinessUnitName)`";"))
        (Get-Content -Raw (Join-Path $src 'SecureRecordSetup/SecureRecordSetupProcedure.cs')) | Should Match ([regex]::Escape("OntologyWriterBusinessUnitName = `"$($script:K.OntologyWriterBusinessUnitName)`";"))
        (Get-Content -Raw (Join-Path $src 'DataverseAppUserGraphParity/DataverseWebApiAppUserCreator.cs')) | Should Match ([regex]::Escape("ReservedLookupCap = $($script:K.ReservedLookupCap);"))
    }
    It 'refuses a config file that is missing or names no unit (onboarding.user.reserved_config)' {
        $d = Join-Path ([IO.Path]::GetTempPath()) ("onb021-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $d | Out-Null
        try {
            Get-Code { Get-OnboardingReservedUnits -ConfigRoot $d } | Should Be 'onboarding.user.reserved_config'
            Set-Content -LiteralPath (Join-Path $d 'secure-record-owner-role.json') -Value '{ "businessUnitName": "  " }'
            Get-Code { Get-OnboardingReservedUnits -ConfigRoot $d } | Should Be 'onboarding.user.reserved_config'
        } finally { Remove-Item -LiteralPath $d -Recurse -Force }
    }
    $sec = { param($id) [pscustomobject]@{ businessunitid = $id; name = 'Secure Record'; _parentbusinessunitid_value = $script:Root } }
    $cases = @(
        @{ Case = 'the target is Secure Record'; Unit = 'Secure Record'; Edit = $null; Code = 'onboarding.user.business_unit_reserved' }
        @{ Case = 'the target is the Direct Messages unit'; Unit = 'Spaarke Direct Messages'; Edit = $null; Code = 'onboarding.user.business_unit_reserved' }
        @{ Case = 'the target is External Collaborators'; Unit = 'External Collaborators'; Edit = $null; Code = 'onboarding.user.business_unit_reserved' }
        @{ Case = 'the target is the Ontology Writer unit (optional, present)'; Unit = 'Spaarke Ontology Writer'; Edit = { param($u) $u['Spaarke Ontology Writer'] = @([pscustomobject]@{ businessunitid = '00000000-0000-0000-0000-0000000000b6'; name = 'Spaarke Ontology Writer'; _parentbusinessunitid_value = $script:Root }) }; Code = 'onboarding.user.business_unit_reserved' }
        @{ Case = 'collision: the target also answers the reserved name (case or accents)'; Unit = 'Spaarke Business Unit 1'; Edit = { param($u) $u['Secure Record'] = @($u['Secure Record'][0], $u['Spaarke Business Unit 1'][0]) }; Code = 'onboarding.user.business_unit_reserved' }
        @{ Case = 'the reserved read reaches the cap'; Unit = 'Spaarke Business Unit 1'; Edit = { param($u) $u['External Collaborators'] = @(1..50 | ForEach-Object { [pscustomobject]@{ businessunitid = ('00000000-0000-0000-0000-{0:x12}' -f (4096 + $_)); name = 'External Collaborators' } }) }; Code = 'onboarding.user.reserved_unit_cap' }
        @{ Case = 'the target is the root'; Unit = 'Spaarke Root'; Edit = $null; Code = 'onboarding.user.business_unit_root' }
        @{ Case = 'the target does not resolve'; Unit = 'No Such Unit'; Edit = $null; Code = 'onboarding.user.business_unit' }
        @{ Case = 'the Secure Record unit is missing (renamed without config)'; Unit = 'Spaarke Business Unit 1'; Edit = { param($u) $u.Remove('Secure Record') }; Code = 'onboarding.user.reserved_unit_missing' }
        @{ Case = 'the Direct Messages unit is missing'; Unit = 'Spaarke Business Unit 1'; Edit = { param($u) $u.Remove('Spaarke Direct Messages') }; Code = 'onboarding.user.reserved_unit_missing' }
        @{ Case = 'the External Collaborators unit is missing'; Unit = 'Spaarke Business Unit 1'; Edit = { param($u) $u.Remove('External Collaborators') }; Code = 'onboarding.user.reserved_unit_missing' }
    )
    It 'refuses (DryRun and Apply, no write) when <Case>' -TestCases $cases {
        param($Case, $Unit, $Edit, $Code)
        foreach ($mode in 'DryRun', 'Apply') {
            $units = Get-DefaultUnits
            if ($Edit) { & $Edit $units }
            New-FakeDv -Units $units
            Get-Code { Invoke-User $mode $Unit } | Should Be $Code
            @(Get-Writes).Count | Should Be 0
        }
    }
    It 'treats every unit answering a reserved name as reserved (two Secure Record units, neither the target): passes and lists both' {
        $units = Get-DefaultUnits
        $units['Secure Record'] = @($units['Secure Record'][0], (& $sec '00000000-0000-0000-0000-0000000000e9'))
        New-FakeDv -Units $units
        ((Invoke-User 'DryRun').Lines -join "`n") | Should Match ([regex]::Escape("$($script:Secure), 00000000-0000-0000-0000-0000000000e9"))
    }
    It 'reads each reserved name with the capped $top' {
        New-FakeDv
        $null = Invoke-User 'DryRun'
        @($global:FakeDv.Calls | Where-Object { $_ -match "name eq 'Secure%20Record'&\`$select=businessunitid&\`$top=50$" }).Count | Should Be 1
    }
    It 'Verify also stops on a reserved target (the unit is resolved before anything is graded)' {
        New-FakeDv -Users @(New-User)
        Get-Code { Invoke-User 'Verify' 'Secure Record' } | Should Be 'onboarding.user.business_unit_reserved'
    }
    It 'does not fire on the customer unit: the three required units resolve, the optional Ontology Writer is absent' {
        New-FakeDv
        $r = Invoke-User 'DryRun'
        ($r.Lines -join "`n") | Should Match ([regex]::Escape("reserved unit(s) $($script:Secure), $($script:Direct), $($script:External); not in this environment: Spaarke Ontology Writer"))
    }
}

Describe 'Review round 1 (F1): no team membership but the target unit''s default team' {
    $role = @{ $script:UserId = @(New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId) }
    It 'must fire: an owner team in another unit refuses -Apply and -DryRun before any write' {
        New-FakeDv -Users @(New-User -Disabled $true) -UserRoles $role -UserTeams @{ $script:UserId = @((New-TeamRow $script:DefaultTeam 'Spaarke Business Unit 1' $script:Bu), (New-TeamRow 't-other' 'Litigation Owners' $script:Other)) }
        Get-Code { Invoke-User 'Apply' } | Should Be 'onboarding.user.other_team'
        Get-Code { Invoke-User 'DryRun' } | Should Be 'onboarding.user.other_team'
        @(Get-Writes).Count | Should Be 0
    }
    It 'must fire: an access team in the customer unit itself refuses' {
        New-FakeDv -Users @(New-User) -UserRoles $role -UserTeams @{ $script:UserId = @(New-TeamRow 't-access' 'Matter access' $script:Bu) }
        Get-Code { Invoke-User 'Apply' } | Should Be 'onboarding.user.other_team'
    }
    It 'must fire: -Verify reports the other team as a gap and writes nothing' {
        New-FakeDv -Users @(New-User) -UserRoles $role -UserTeams @{ $script:UserId = @(New-TeamRow 't-other' 'Litigation Owners' $script:Other) }
        $r = Invoke-User 'Verify'
        @(Get-Writes).Count | Should Be 0
        ($r.Gaps -join "`n") | Should Match 'onboarding\.user\.other_team.*Litigation Owners'
    }
    It 'must fire: a reserved-unit team is a gap under -Verify' {
        New-FakeDv -Users @(New-User) -UserRoles $role -UserTeams @{ $script:UserId = @(New-TeamRow 't-ext' 'External Collaborators' $script:External) }
        ($(Invoke-User 'Verify').Gaps -join "`n") | Should Match 'onboarding\.user\.reserved_team'
    }
    It 'must not fire: the default team only (Apply writes nothing, Verify passes)' {
        New-FakeDv -Users @(New-User) -UserRoles $role -UserTeams @{ $script:UserId = @(New-TeamRow $script:DefaultTeam 'Spaarke Business Unit 1' $script:Bu) }
        { Invoke-User 'Apply' } | Should Not Throw
        @(Get-Writes).Count | Should Be 0
        @((Invoke-User 'Verify').Gaps).Count | Should Be 0
    }
}

Describe 'Review round 2: Delete or Share the default team passes to its members is REFUSED at every depth' {
    $suffix = [ordered]@{ sprk_matter = 'sprk_Matter'; contact = 'Contact'; sprk_processingjob = 'sprk_processingjob' }
    It 'must fire: an inherited Delete at Basic (member inheritance on)' {
        $held = @([pscustomobject]@{ Name = 'prvDeletesprk_Matter'; Depth = 'Basic'; Role = 'Basic User'; IsInherited = 1 })
        (@(Get-DefaultTeamInheritedRights -SuffixByTable $suffix -Held $held) -join ' | ') | Should Be "Delete on sprk_matter (prvDeletesprk_Matter, Basic) through role 'Basic User' (member inheritance on)"
    }
    It 'must fire: Share on sprk_processingjob, and an unreadable inheritance value counts as on' {
        $held = @([pscustomobject]@{ Name = 'prvSharesprk_processingjob'; Depth = 'Global'; Role = 'R'; IsInherited = $null })
        (@(Get-DefaultTeamInheritedRights -SuffixByTable $suffix -Held $held) -join ' | ') | Should Match "^Share on sprk_processingjob .*counted as on"
    }
    It 'must not fire: the same Delete with team-only inheritance (isinherited 0)' {
        $held = @([pscustomobject]@{ Name = 'prvDeletesprk_Matter'; Depth = 'Basic'; Role = 'Basic User'; IsInherited = 0 })
        @(Get-DefaultTeamInheritedRights -SuffixByTable $suffix -Held $held).Count | Should Be 0
    }
    It 'must not fire: Read, Write, and Delete on a table outside the list' {
        $held = @([pscustomobject]@{ Name = 'prvReadsprk_Matter'; Depth = 'Basic'; Role = 'r'; IsInherited = 1 }, [pscustomobject]@{ Name = 'prvDeleteAccount'; Depth = 'Global'; Role = 'r'; IsInherited = 1 })
        @(Get-DefaultTeamInheritedRights -SuffixByTable $suffix -Held $held).Count | Should Be 0
    }
    $reads = @($script:Schemas.Values | ForEach-Object { "prvRead$_" })
    $role = @{ $script:UserId = @(New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId) }
    It 'live must fire: -Apply and -DryRun refuse before any write; -Verify reports a gap naming the role and the privilege' {
        New-FakeDv -Users @(New-User) -UserRoles $role -TeamReads ($reads + 'prvDeletesprk_Document' + 'prvSharesprk_processingjob')
        Get-Code { Invoke-User 'Apply' } | Should Be 'onboarding.user.default_team_inherited_rights'
        Get-Code { Invoke-User 'DryRun' } | Should Be 'onboarding.user.default_team_inherited_rights'
        @(Get-Writes).Count | Should Be 0
        $g = @((Invoke-User 'Verify').Gaps)
        $g.Count | Should Be 2
        ($g -join "`n") | Should Match "prvDeletesprk_Document, Basic\) through role 'Spaarke Basic User'"
        ($g -join "`n") | Should Match "prvSharesprk_processingjob, Basic\) through role 'Spaarke Basic User'"
    }
    It 'live must not fire: the same privileges on a team-only role' {
        New-FakeDv -Users @(New-User) -UserRoles $role -TeamReads ($reads + 'prvDeletesprk_Document' + 'prvSharesprk_processingjob') -DefaultRoleInherits 0
        { Invoke-User 'Apply' } | Should Not Throw
        @((Invoke-User 'Verify').Gaps).Count | Should Be 0
    }
    It 'live must fire: sprk_processingjob missing from the environment cannot be checked' {
        New-FakeDv -ProcessingJobExists $false
        Get-Code { Invoke-User 'DryRun' } | Should Be 'onboarding.user.default_team_inherited_rights'
    }
}

Describe 'Review round 2: the batch approver team holds Read on sprk_processingjob' {
    function Invoke-Approver([string]$Mode = 'Apply', [hashtable]$A = @{ ApproverTeamId = $script:ApproverTeam }) {
        Invoke-OnboardingMigrationUser -Mode $Mode -ClientId $script:Client -ObjectId $script:Object -BusinessUnitName 'Spaarke Business Unit 1' @A
    }
    It 'must not fire: the team, by id, holds Read through its role' {
        New-FakeDv
        $r = Invoke-Approver 'DryRun'
        ($r.Lines -join "`n") | Should Match "batch approver team 'Onboarding Batch Approvers' $($script:ApproverTeam) holds Read on sprk_processingjob"
        @($global:FakeDv.Calls | Where-Object { $_ -like "GET teams?`$filter=teamtype eq 0 and isdefault eq false and teamid eq $($script:ApproverTeam)&*`$top=2" }).Count | Should Be 1
    }
    It 'must not fire: by name inside its business unit' {
        New-FakeDv
        { Invoke-Approver 'Apply' @{ ApproverTeamName = 'Onboarding Batch Approvers'; ApproverBusinessUnitId = $script:Bu } } | Should Not Throw
        @($global:FakeDv.Calls | Where-Object { $_ -like "GET teams?`$filter=teamtype eq 0 and isdefault eq false and name eq 'Onboarding%20Batch%20Approvers' and _businessunitid_value eq $($script:Bu)*" }).Count | Should Be 1
    }
    $cases = @(
        @{ Case = 'no Read on sprk_processingjob'; Fake = @{ ApproverReads = @('prvReadsprk_Matter', 'prvWritesprk_processingjob') }; A = @{ ApproverTeamId = $script:ApproverTeam }; Code = 'onboarding.user.approver_team_read' }
        @{ Case = 'the team is not named'; Fake = @{}; A = @{}; Code = 'onboarding.user.approver_team_unset' }
        @{ Case = 'a name without its business unit'; Fake = @{}; A = @{ ApproverTeamName = 'Onboarding Batch Approvers' }; Code = 'onboarding.user.approver_team_unset' }
        @{ Case = 'no Owner team matches'; Fake = @{ ApproverTeams = @() }; A = @{ ApproverTeamId = $script:ApproverTeam }; Code = 'onboarding.user.approver_team_not_found' }
        @{ Case = 'two teams match'; Fake = @{ ApproverTeams = @((New-TeamRow $script:ApproverTeam 'A' $script:Bu), (New-TeamRow 't2' 'A' $script:Bu)) }; A = @{ ApproverTeamName = 'A'; ApproverBusinessUnitId = $script:Bu }; Code = 'onboarding.user.approver_team_ambiguous' }
        @{ Case = 'an id that is not a GUID'; Fake = @{}; A = @{ ApproverTeamId = 'team-1' }; Code = 'onboarding.user.bad_id' }
    )
    It 'must fire: -Apply refuses before any write when <Case>' -TestCases $cases {
        param($Case, $Fake, $A, $Code)
        New-FakeDv @Fake
        Get-Code { Invoke-Approver 'Apply' $A } | Should Be $Code
        @(Get-Writes).Count | Should Be 0
    }
    It 'must fire: -Verify reports the missing Read as a gap' {
        New-FakeDv -Users @(New-User) -UserRoles @{ $script:UserId = @(New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId) } -ApproverReads @()
        ((Invoke-Approver 'Verify').Gaps -join "`n") | Should Match '^onboarding\.user\.approver_team_read: The batch approver team'
    }
}

Describe 'Review round 1 (K): the role''s holders - only the migration application user' {
    $mig = [pscustomobject]@{ FullName = 'onboarding job'; ApplicationId = $script:Client }
    $other = [pscustomobject]@{ FullName = 'billing job'; ApplicationId = '66666666-6666-6666-6666-666666666666' }
    $person = [pscustomobject]@{ FullName = 'A Person'; ApplicationId = '' }
    It 'must not fire: only the migration user, named' { @(Get-OnboardingRoleHolderGaps -UserHolders @($mig) -MigrationClientId $script:Client.ToUpper()).Count | Should Be 0 }
    It 'must not fire: one application user, unnamed' { @(Get-OnboardingRoleHolderGaps -UserHolders @($mig)).Count | Should Be 0 }
    It 'must not fire: no holder' { @(Get-OnboardingRoleHolderGaps -UserHolders @() -MigrationClientId $script:Client).Count | Should Be 0 }
    It 'must fire: another application user, when the migration user is named' {
        (@(Get-OnboardingRoleHolderGaps -UserHolders @($mig, $other) -MigrationClientId $script:Client) -join "`n") | Should Match 'other than the migration user.*billing job'
    }
    It 'must fire: two application users, when none is named' {
        (@(Get-OnboardingRoleHolderGaps -UserHolders @($mig, $other)) -join "`n") | Should Match 'held by 2 application users'
    }
    It 'must fire: a person and a team' {
        $g = @(Get-OnboardingRoleHolderGaps -TeamHolders @('Sales') -UserHolders @($mig, $person) -MigrationClientId $script:Client)
        $g.Count | Should Be 2
        ($g -join "`n") | Should Match 'team\(s\) Sales'
        ($g -join "`n") | Should Match 'not application users: A Person'
    }
    It 'Deploy refuses a -MigrationClientId that is not a GUID before any call' {
        $out = & pwsh -NoProfile -NonInteractive -File $script:RoleScript -MigrationClientId 'not-a-guid' -Verify 2>&1 | Out-String
        $LASTEXITCODE | Should Be 2
        $out | Should Match 'onboarding\.args\.client_id'
    }
}

Describe 'Invoke-OnboardingMigrationUser -Remove: only the migration role, and never another role' {
    It 'removes the migration role copy and disables the user' {
        New-FakeDv -Users @(New-User) -UserRoles @{ $script:UserId = @(New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId) }
        $r = Invoke-User 'Remove'
        (@(Get-Writes) -join ' | ') | Should Be "DELETE systemusers($($script:UserId))/systemuserroles_association($($script:Copy))/`$ref | PATCH systemusers($($script:UserId))"
        $global:FakeDv.Bodies[0].isdisabled | Should Be $true
        ($r.Removed -join "`n") | Should Match ([regex]::Escape($script:Copy))
        ($r.Removed -join "`n") | Should Match 'disabled'
    }
    It 'with another role present: removes only the migration role, never the other, and does not disable the user' {
        New-FakeDv -Users @(New-User) -UserRoles @{ $script:UserId = @((New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId), (New-RoleRow 'r-sa' 'System Administrator' 'r-sa')) }
        { Invoke-User 'Remove' } | Should Throw 'onboarding.user.other_roles'
        (@(Get-Writes) -join ' | ') | Should Be "DELETE systemusers($($script:UserId))/systemuserroles_association($($script:Copy))/`$ref"
        @($global:FakeDv.UserRoles[$script:UserId] | ForEach-Object { $_.name }) -join ',' | Should Be 'System Administrator'
    }
    It 'refuses a row whose object id differs, removing nothing' {
        New-FakeDv -Users @(New-User -ObjectId '55555555-5555-5555-5555-555555555555') -UserRoles @{ $script:UserId = @(New-RoleRow $script:Copy $script:K.RoleName $script:K.RoleId) }
        { Invoke-User 'Remove' } | Should Throw 'onboarding.user.object_id'
        @(Get-Writes).Count | Should Be 0
    }
    It 'with no user: removes nothing' {
        New-FakeDv
        $r = Invoke-User 'Remove'
        @(Get-Writes).Count | Should Be 0
        $r.Removed.Count | Should Be 0
    }
}

Describe 'No secret, certificate or Key Vault access' {
    It 'no script reads, writes or stores one' {
        foreach ($p in $script:ModulePath, $script:RoleScript, $script:UserScript) {
            (Get-Content -Raw -LiteralPath $p) | Should Not Match '(?i)az keyvault|Get-AzKeyVault|SecretClient|client_secret|clientsecret|ConvertTo-SecureString|-CertificatePath|Get-PfxCertificate|X509Certificate'
        }
    }
}
