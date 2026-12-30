# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Set-IpPartySchema.Tests.ps1
# spaarke-ip-module-r1 task 038 (notes/task-038-design.md §3, §5, §7 "Pester"): the read-only -Verify checks of scripts/Set-IpPartySchema.ps1
# for the IP owner team. The script cannot be dot-sourced (it begins with `using module` and runs against the environment), so the check
# functions and the role ids they read are lifted out of its own syntax tree and run here against a test double of the Dataverse reads
# (no environment, no network). Every check has a must-fire and a must-not-fire case:
#   - placement: an IP owner team in a unit other than the IP top unit (the unit holding "Spaarke IP Users");
#   - member homes: a member homed outside that unit's subtree fails, one homed below it warns;
#   - administrators are members, and nobody holds IP User directly, across EVERY business unit's copy of each role (a child-unit copy);
#   - isinherited = 1 on the IP User root role and every copy;
#   - no business-unit copy of either role holds a privilege the role never holds;
#   - the IP row census (owners other than an IP owner team or Secure Record Owners).

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'Set-IpPartySchema.ps1'

    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "The script does not parse: $($errors[0].Message)" }

    $wantedVariables = 'IpUserRoleId', 'IpAdminRoleId', 'Right', 'CloseReasonTable', 'CloseColumns', 'Rank', 'PlatformDefaults', 'EngineCreatedTables',
        'Family', 'Inventor', 'Link', 'Ownership', 'CoreTables', 'ServerWrittenTables', 'RefTables', 'BindAppendToTables', 'CoreVerbs', 'EngineCreatedVerbs', 'AllVerbs'
    $wantedFunctions = 'Get-IpTeams', 'Get-AllBusinessUnits', 'Get-DvCollection', 'Get-IpRoleCopy', 'Get-IpRoleUserHolder', 'Test-IpOwnerTeamUnit',
        'Test-IpMemberHome', 'Test-IpRoleHolder', 'Test-IpUserInheritance', 'Test-IpRowOwnerCensus', 'Test-IpOwnerAccess', 'Get-UnsecuredCloseColumns', 'Get-WantedPrivileges', 'Get-RoleExcess', 'Test-RoleCopies', 'Sync-Role'
    $pieces = [System.Collections.Generic.List[string]]::new()
    $found = [System.Collections.Generic.List[string]]::new()
    foreach ($statement in $ast.EndBlock.Statements) {
        if ($statement -is [System.Management.Automation.Language.AssignmentStatementAst] -and
            $statement.Left -is [System.Management.Automation.Language.VariableExpressionAst] -and
            $statement.Left.VariablePath.UserPath -in $wantedVariables) {
            $pieces.Add($statement.Extent.Text); $found.Add($statement.Left.VariablePath.UserPath)
        }
        elseif ($statement -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $statement.Name -in $wantedFunctions) {
            $pieces.Add($statement.Extent.Text); $found.Add($statement.Name)
        }
    }
    $missing = @($wantedVariables + $wantedFunctions | Where-Object { $_ -notin $found })
    if ($missing.Count -gt 0) { throw "Not found in the script: $($missing -join ', ')" }

    # The script's parameters and the declared role file's values, as the script sets them (the two role names are read only by
    # the lifted functions, so they are set in script scope, where those functions find them).
    $IpTeamName = 'Spaarke IP Users'
    $script:IpUserRoleName = 'Spaarke IP User'
    $script:IpAdministratorRoleName = 'Spaarke IP Administrator'
    $SecureOwnerTeamName = 'Secure Record Owners'
    $IpOwnerConfig = Get-Content -LiteralPath (Join-Path $script:RepoRoot 'config' 'ip-owner-role.json') -Raw | ConvertFrom-Json
    $IpOwnerTeamName = [string]$IpOwnerConfig.teamName
    $IpOwnerTables = @($IpOwnerConfig.tables | ForEach-Object { [string]$_.logicalName })

    . (Join-Path $script:RepoRoot 'scripts' 'common' 'IpOwnerTeamPlacement.ps1')
    . ([scriptblock]::Create($pieces -join "`n"))

    # Every line the checks report.
    function Report([string]$Kind, [string]$What) { $script:Reports.Add([pscustomobject]@{ Kind = $Kind; What = $What }) }
    function Get-ReportLine([string]$Kind) { @($script:Reports | Where-Object { $_.Kind -eq $Kind } | ForEach-Object { $_.What }) }

    # Business units: root, the IP top unit, a child of it, a grandchild, another customer top unit and Secure Record.
    $script:Root = 'aaaaaaaa-0000-4000-8000-000000000001'
    $script:Top = 'aaaaaaaa-0000-4000-8000-000000000002'
    $script:Child = 'aaaaaaaa-0000-4000-8000-000000000003'
    $script:Grandchild = 'aaaaaaaa-0000-4000-8000-000000000004'
    $script:OtherTop = 'aaaaaaaa-0000-4000-8000-000000000005'
    $script:Secure = 'aaaaaaaa-0000-4000-8000-000000000006'
    $script:MembersTeam = 'bbbbbbbb-0000-4000-8000-000000000001'
    $script:OwnerTeam = 'bbbbbbbb-0000-4000-8000-000000000002'
    $script:SecureTeam = 'bbbbbbbb-0000-4000-8000-000000000003'

    function New-Role([string]$Id, [string]$Root, [string]$Unit, [int]$Inherited = 1) { [pscustomobject]@{ roleid = $Id; root = $Root; _businessunitid_value = $Unit; isinherited = $Inherited } }
    function New-User([string]$Id, [string]$Name, [string]$HomeUnit) { [pscustomobject]@{ systemuserid = $Id; fullname = $Name; _businessunitid_value = $HomeUnit } }
    function Get-CopyId([string]$RootId, [string]$Unit) { ($script:W.Roles | Where-Object { $_.root -eq $RootId -and $_._businessunitid_value -eq $Unit }).roleid }

    # A clean environment: every check passes.
    function Reset-World {
        $script:Reports = [System.Collections.Generic.List[object]]::new()
        $units = @(
            [pscustomobject]@{ businessunitid = $script:Root; _parentbusinessunitid_value = $null }
            [pscustomobject]@{ businessunitid = $script:Top; _parentbusinessunitid_value = $script:Root }
            [pscustomobject]@{ businessunitid = $script:Child; _parentbusinessunitid_value = $script:Top }
            [pscustomobject]@{ businessunitid = $script:Grandchild; _parentbusinessunitid_value = $script:Child }
            [pscustomobject]@{ businessunitid = $script:OtherTop; _parentbusinessunitid_value = $script:Root }
            [pscustomobject]@{ businessunitid = $script:Secure; _parentbusinessunitid_value = $script:Root }
        )
        $roles = [System.Collections.Generic.List[object]]::new()
        $n = 0
        foreach ($rootId in $IpUserRoleId, $IpAdminRoleId) {
            $roles.Add((New-Role $rootId $rootId $script:Root))
            foreach ($u in $script:Top, $script:Child, $script:Grandchild, $script:OtherTop, $script:Secure) { $n++; $roles.Add((New-Role ('cccccccc-0000-4000-8000-{0:d12}' -f $n) $rootId $u)) }
        }
        $script:W = @{
            Units       = $units
            Teams       = [System.Collections.Generic.List[object]]@(
                [pscustomobject]@{ teamid = $script:MembersTeam; name = $IpTeamName; teamtype = 0; isdefault = $false; _businessunitid_value = $script:Top }
                [pscustomobject]@{ teamid = $script:OwnerTeam; name = $IpOwnerTeamName; teamtype = 0; isdefault = $false; _businessunitid_value = $script:Top }
                [pscustomobject]@{ teamid = $script:SecureTeam; name = $SecureOwnerTeamName; teamtype = 0; isdefault = $false; _businessunitid_value = $script:Secure }
            )
            Members     = @{ $script:MembersTeam = [System.Collections.Generic.List[object]]@(
                    (New-User 'dddddddd-0000-4000-8000-000000000001' 'Member In Top' $script:Top)
                    (New-User 'dddddddd-0000-4000-8000-000000000002' 'Admin In Top' $script:Top)) }
            Roles       = $roles
            RoleUsers   = @{}
            # Tables that exist, and their rows (pk, owner). sprk_iprenewal and sprk_ipwizardrun are not in this environment yet.
            Tables      = @{}
            RootInFilter = $true   # whether the _parentrootroleid_value filter returns the root itself (Dataverse does)
            PageSize    = 1000
        }
        foreach ($t in @($IpOwnerTables | Where-Object { $_ -notin 'sprk_iprenewal', 'sprk_ipwizardrun' })) { $script:W.Tables[$t] = [System.Collections.Generic.List[object]]::new() }
        $script:W.Tables['sprk_ipfamily'].Add([pscustomobject]@{ id = 'f1'; _ownerid_value = $script:OwnerTeam })
        $script:W.Tables['sprk_ipright'].Add([pscustomobject]@{ id = 'r1'; _ownerid_value = $script:SecureTeam })
        # The administrator holds the IP top unit's IP Administrator copy directly.
        Add-RoleUser (Get-CopyId $IpAdminRoleId $script:Top) (New-User 'dddddddd-0000-4000-8000-000000000002' 'Admin In Top' $script:Top)
    }
    function Add-RoleUser([string]$RoleId, $User) {
        if (-not $script:W.RoleUsers.ContainsKey($RoleId)) { $script:W.RoleUsers[$RoleId] = [System.Collections.Generic.List[object]]::new() }
        $script:W.RoleUsers[$RoleId].Add($User)
    }

    # One page of a collection; a second page through @odata.nextLink when it holds more than PageSize rows.
    function Get-Page([object[]]$Rows, [string]$Path) {
        $Rows = @($Rows | Where-Object { $null -ne $_ })
        $skip = 0
        if ($Path -match '#skip=(\d+)$') { $skip = [int]$Matches[1]; $Path = $Path -replace '#skip=\d+$', '' }
        $page = @($Rows | Select-Object -Skip $skip -First $script:W.PageSize)
        $result = @{ value = $page }
        if ($skip + $script:W.PageSize -lt @($Rows).Count) { $result['@odata.nextLink'] = "https://example.invalid/api/data/v9.2/$Path#skip=$($skip + $script:W.PageSize)" }
        return [pscustomobject]$result
    }

    # The Dataverse reads, by path. Any other read fails the test.
    function Invoke-Dv([string]$Path) {
        $script:Paths.Add($Path)
        $p = $Path -replace '^https://example\.invalid/api/data/v9\.2/', ''
        $base = $p -replace '#skip=\d+$', ''
        # A team read by name, with the owner-team filter (teamtype 0, not default) applied when the query carries it.
        if ($base -match "^teams\?.*name eq '((?:[^']|'')+)'(?<owner> and teamtype eq 0 and isdefault eq false)?$") {
            $name = $Matches[1] -replace "''", "'"; $ownerOnly = [bool]$Matches['owner']
            return Get-Page @($script:W.Teams | Where-Object { $_.name -eq $name -and (-not $ownerOnly -or ([int]$_.teamtype -eq 0 -and -not $_.isdefault)) }) $p
        }
        if ($base -match '^teams\(([^)]+)\)/teammembership_association') { return Get-Page @($script:W.Members[$Matches[1]]) $p }
        if ($base -match '^businessunits\?') { return Get-Page $script:W.Units $p }
        if ($base -match '^roles\?.*_parentrootroleid_value eq ([0-9a-f-]+)$') {
            $rootId = $Matches[1]
            return Get-Page @($script:W.Roles | Where-Object { $_.root -eq $rootId -and ($script:W.RootInFilter -or $_.roleid -ne $rootId) }) $p
        }
        if ($base -match '^roles\(([^)]+)\)/systemuserroles_association') { return Get-Page @($script:W.RoleUsers[$Matches[1]]) $p }
        if ($base -match '^(sprk_[a-z]+)s\?\$select=[a-z_]+,_ownerid_value(&\$filter=(.+))?$') {
            $table = $Matches[1]; $excluded = @()
            if ($Matches[3]) { $excluded = @([regex]::Matches($Matches[3], '_ownerid_value ne ([0-9a-f-]+)') | ForEach-Object { $_.Groups[1].Value }) }
            return Get-Page @($script:W.Tables[$table] | Where-Object { $_._ownerid_value -notin $excluded }) $p
        }
        throw "unexpected read $Path"
    }
    function Get-DvOrNull([string]$Path, [int]$Retries) {
        $script:Paths.Add($Path)
        if ($Path -match "^EntityDefinitions\(LogicalName='([a-z_]+)'\)") {
            $t = $Matches[1]
            if ($script:W.Tables.ContainsKey($t)) { return [pscustomobject]@{ EntitySetName = "${t}s"; PrimaryIdAttribute = "${t}id" } }
            return $null
        }
        if ($Path -match '^roles\(([^)]+)\)\?') { $id = $Matches[1]; return @($script:W.Roles | Where-Object { $_.roleid -eq $id }) | Select-Object -First 1 }
        throw "unexpected read $Path"
    }
}

Describe 'Set-IpPartySchema -Verify: the task 038 checks' {
    BeforeEach {
        $script:Paths = [System.Collections.Generic.List[string]]::new()
        Reset-World
    }

    Describe 'Test-IpOwnerAccess: a clean environment (must not fire)' {
        It 'reports no FAIL and no WARN, and runs every check' {
            Test-IpOwnerAccess
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            Get-ReportLine 'WARN' | Should -BeNullOrEmpty
            (Get-ReportLine 'OK').Count | Should -Be 6
            @($script:Paths | Where-Object { $_ -like '*/systemuserroles_association*' }).Count | Should -Be 12 -Because 'the holders of all six copies of both roles are read'
        }

        It 'must fire: no members'' team, or two of them, and the dependent checks say they did not run' {
            $script:W.Teams.RemoveAt(0)
            Test-IpOwnerAccess
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "*cannot be checked: 0 team(s) named 'Spaarke IP Users'*"
        }
    }

    Describe 'Placement: the IP owner team only in the IP top unit (F1-1)' {
        It 'must fire: a second IP owner team in another customer top unit' {
            $script:W.Teams.Add([pscustomobject]@{ teamid = 'bbbbbbbb-0000-4000-8000-0000000000ff'; name = $IpOwnerTeamName; teamtype = 0; isdefault = $false; _businessunitid_value = $script:OtherTop })
            Test-IpOwnerTeamUnit $script:Top
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "*is in business unit $($script:OtherTop), not the IP top unit*"
        }

        It 'must fire: the only IP owner team sits in a child unit (misplaced, and none in the top unit)' {
            $script:W.Teams[1]._businessunitid_value = $script:Child
            Test-IpOwnerTeamUnit $script:Top
            $fails = Get-ReportLine 'FAIL'
            $fails | Should -HaveCount 2
            $fails[0] | Should -BeLike "*is in business unit $($script:Child), not the IP top unit*"
            $fails[1] | Should -BeLike '*no IP owner team*in the IP top unit*'
        }

        It 'must fire: two IP owner teams in the top unit (ambiguous)' {
            $script:W.Teams.Add([pscustomobject]@{ teamid = 'bbbbbbbb-0000-4000-8000-0000000000fe'; name = $IpOwnerTeamName; teamtype = 0; isdefault = $false; _businessunitid_value = $script:Top })
            Test-IpOwnerTeamUnit $script:Top
            (Get-ReportLine 'FAIL') | Should -BeLike '*2 teams named*'
        }

        It 'must not fire: one IP owner team in the top unit' {
            Test-IpOwnerTeamUnit $script:Top
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            Get-ReportLine 'OK' | Should -HaveCount 1
        }

        It 'must fire: the only team of that name in the top unit is an ACCESS team (a decoy), so there is no IP owner team (uac-r2 pass 1)' {
            $script:W.Teams[1].teamtype = 1
            Test-IpOwnerTeamUnit $script:Top
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike '*no IP owner team*in the IP top unit*'
            @($script:Paths | Where-Object { $_ -like 'teams?*' })[0] | Should -BeLike "*name eq '$IpOwnerTeamName' and teamtype eq 0 and isdefault eq false"
        }

        It 'must not fire: an access-team decoy of that name in another top unit and in the top unit, and a default team of that name in a child unit, are not owner teams (uac-r2 pass 1)' {
            $script:W.Teams.Add([pscustomobject]@{ teamid = 'bbbbbbbb-0000-4000-8000-0000000000a1'; name = $IpOwnerTeamName; teamtype = 1; isdefault = $false; _businessunitid_value = $script:OtherTop })
            $script:W.Teams.Add([pscustomobject]@{ teamid = 'bbbbbbbb-0000-4000-8000-0000000000a2'; name = $IpOwnerTeamName; teamtype = 0; isdefault = $true; _businessunitid_value = $script:Child })
            $script:W.Teams.Add([pscustomobject]@{ teamid = 'bbbbbbbb-0000-4000-8000-0000000000a3'; name = $IpOwnerTeamName; teamtype = 1; isdefault = $false; _businessunitid_value = $script:Top })
            Test-IpOwnerTeamUnit $script:Top
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            Get-ReportLine 'OK' | Should -HaveCount 1
        }
    }

    Describe 'Member homes: every Spaarke IP Users member in the IP top unit''s subtree (F1-1)' {
        It 'must fire: a member homed outside the subtree (<Case>)' -ForEach @(
            @{ Case = 'another customer top unit'; Unit = 'aaaaaaaa-0000-4000-8000-000000000005' }
            @{ Case = 'the root'; Unit = 'aaaaaaaa-0000-4000-8000-000000000001' }
            @{ Case = 'Secure Record'; Unit = 'aaaaaaaa-0000-4000-8000-000000000006' }
            @{ Case = 'a unit that is not in the list (fail closed)'; Unit = 'aaaaaaaa-0000-4000-8000-0000000000ee' }
        ) {
            $script:W.Members[$script:MembersTeam].Add((New-User 'dddddddd-0000-4000-8000-0000000000aa' 'Member Outside' $Unit))
            $ids = Test-IpMemberHome -TeamId $script:MembersTeam -TopUnitId $script:Top -Units $script:W.Units
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "*'Member Outside' is homed in business unit $Unit, outside the IP top unit's subtree*"
            $ids | Should -Contain 'dddddddd-0000-4000-8000-0000000000aa'
        }

        It 'must not fire (a warning only): members homed in a child and a grandchild of the top unit' {
            $script:W.Members[$script:MembersTeam].Add((New-User 'dddddddd-0000-4000-8000-0000000000ab' 'Member In Child' $script:Child))
            $script:W.Members[$script:MembersTeam].Add((New-User 'dddddddd-0000-4000-8000-0000000000ac' 'Member In Grandchild' $script:Grandchild))
            $null = Test-IpMemberHome -TeamId $script:MembersTeam -TopUnitId $script:Top -Units $script:W.Units
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            Get-ReportLine 'WARN' | Should -HaveCount 2
            Get-ReportLine 'OK' | Should -HaveCount 1
        }

        It 'must not fire: members homed in the top unit' {
            $ids = Test-IpMemberHome -TeamId $script:MembersTeam -TopUnitId $script:Top -Units $script:W.Units
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            Get-ReportLine 'WARN' | Should -BeNullOrEmpty
            $ids | Should -HaveCount 2
        }
    }

    Describe 'Role holders across every copy (F1-2)' {
        It 'must fire: a non-member holds a CHILD-UNIT copy of IP Administrator' {
            Add-RoleUser (Get-CopyId $IpAdminRoleId $script:Child) (New-User 'dddddddd-0000-4000-8000-0000000000b1' 'Admin Not Member' $script:Child)
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "*'Admin Not Member' holds 'Spaarke IP Administrator' directly (the copy in business unit $($script:Child)) but is not a member*"
        }

        It 'must fire: a non-member holds the ROOT copy of IP Administrator' {
            Add-RoleUser $IpAdminRoleId (New-User 'dddddddd-0000-4000-8000-0000000000b2' 'Root Admin' $script:Top)
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            (Get-ReportLine 'FAIL') | Should -BeLike "*'Root Admin'*copy in business unit $($script:Root)*"
        }

        It 'must not fire: a member holds a CHILD-UNIT copy of IP Administrator' {
            $member = New-User 'dddddddd-0000-4000-8000-0000000000b3' 'Admin Member In Child' $script:Child
            $script:W.Members[$script:MembersTeam].Add($member)
            Add-RoleUser (Get-CopyId $IpAdminRoleId $script:Child) $member
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            @(Get-ReportLine 'OK')[0] | Should -BeLike '*every direct*(2, every copy)*'
        }

        It 'must fire: a user holds a CHILD-UNIT copy of IP User directly (a team member too: the role goes to the team only)' {
            Add-RoleUser (Get-CopyId $IpUserRoleId $script:Child) (New-User 'dddddddd-0000-4000-8000-000000000001' 'Member In Top' $script:Top)
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "*'Member In Top' holds 'Spaarke IP User' directly (the copy in business unit $($script:Child))*"
        }

        It 'must not fire: nobody holds any copy of IP User directly' {
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            @(Get-ReportLine 'OK')[1] | Should -BeLike "*nobody holds 'Spaarke IP User' directly*"
        }

        It 'reads every page of a copy''s holders (a holder on the second page still fires)' {
            $script:W.PageSize = 1
            $copy = Get-CopyId $IpUserRoleId $script:Grandchild
            Add-RoleUser $copy (New-User 'dddddddd-0000-4000-8000-0000000000c1' 'First Page' $script:Top)
            Add-RoleUser $copy (New-User 'dddddddd-0000-4000-8000-0000000000c2' 'Second Page' $script:Top)
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            (Get-ReportLine 'FAIL') -join "`n" | Should -BeLike "*'Second Page' holds 'Spaarke IP User'*"
        }

        It 'still reads the root role''s holders when the copy filter does not return the root' {
            $script:W.RootInFilter = $false
            Add-RoleUser $IpUserRoleId (New-User 'dddddddd-0000-4000-8000-0000000000c3' 'Root Holder' $script:Top)
            Test-IpRoleHolder @($script:W.Members[$script:MembersTeam] | ForEach-Object { $_.systemuserid })
            (Get-ReportLine 'FAIL') | Should -BeLike "*'Root Holder' holds 'Spaarke IP User' directly*"
        }
    }

    Describe 'isinherited = 1 on the IP User root role and every copy (design §2)' {
        It 'must fire: a CHILD-UNIT copy has isinherited 0 while the root has 1' {
            ($script:W.Roles | Where-Object { $_.roleid -eq (Get-CopyId $IpUserRoleId $script:Child) }).isinherited = 0
            Test-IpUserInheritance
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "*copy in business unit $($script:Child) has isinherited 0 (root 1), expected 1*"
        }

        It 'must fire: the root role has isinherited 0 (and so do its copies)' {
            foreach ($r in @($script:W.Roles | Where-Object { $_.root -eq $IpUserRoleId })) { $r.isinherited = 0 }
            Test-IpUserInheritance
            $fails = Get-ReportLine 'FAIL'
            $fails | Should -HaveCount 6
            $fails[0] | Should -BeLike '*isinherited is 0 on the root role, expected 1*'
        }

        It 'must fire: the IP User root role cannot be read' {
            $script:W.Roles = [System.Collections.Generic.List[object]]@($script:W.Roles | Where-Object { $_.root -ne $IpUserRoleId })
            Test-IpUserInheritance
            (Get-ReportLine 'FAIL') | Should -BeLike '*root role*not found*'
        }

        It 'must not fire: isinherited 1 everywhere (also when the copy filter does not return the root)' {
            $script:W.RootInFilter = $false
            Test-IpUserInheritance
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            @(Get-ReportLine 'OK')[0] | Should -BeLike '*isinherited is 1 on the root role and its 5 copies'
        }

        It 'does not judge the IP Administrator role''s isinherited' {
            foreach ($r in @($script:W.Roles | Where-Object { $_.root -eq $IpAdminRoleId })) { $r.isinherited = 0 }
            Test-IpUserInheritance
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
        }
    }

    Describe 'The IP row census (design §5)' {
        It 'must fire: <Case> owns an IP row' -ForEach @(
            @{ Case = 'a user'; Owner = 'dddddddd-0000-4000-8000-000000000001'; Table = 'sprk_ipfamily' }
            @{ Case = 'the members'' team Spaarke IP Users'; Owner = 'bbbbbbbb-0000-4000-8000-000000000001'; Table = 'sprk_ipright' }
            @{ Case = 'a business unit''s default team'; Owner = 'bbbbbbbb-0000-4000-8000-0000000000dd'; Table = 'sprk_ipinventor' }
        ) {
            $script:W.Tables[$Table].Add([pscustomobject]@{ id = 'x1'; _ownerid_value = $Owner })
            $script:W.Tables[$Table].Add([pscustomobject]@{ id = 'x2'; _ownerid_value = $Owner })
            Test-IpRowOwnerCensus
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "ESCALATION*2 $Table row(s) owned by something other than*owner(s): $Owner)"
        }

        It 'must fire: an ACCESS team named as the IP owner team owns an IP row; it is not an allowed owner (uac-r2 pass 1)' {
            $decoy = 'bbbbbbbb-0000-4000-8000-0000000000a4'
            $script:W.Teams.Add([pscustomobject]@{ teamid = $decoy; name = $IpOwnerTeamName; teamtype = 1; isdefault = $false; _businessunitid_value = $script:Top })
            $script:W.Tables['sprk_ipfamily'].Add([pscustomobject]@{ id = 'x3'; _ownerid_value = $decoy })
            Test-IpRowOwnerCensus
            Get-ReportLine 'FAIL' | Should -HaveCount 1
            @(Get-ReportLine 'FAIL')[0] | Should -BeLike "ESCALATION*1 sprk_ipfamily row(s) owned by something other than*owner(s): $decoy)"
            @($script:Paths | Where-Object { $_ -like 'teams?*' }) | ForEach-Object { $_ | Should -BeLike '* and teamtype eq 0 and isdefault eq false' }
        }

        It 'must not fire: rows owned by the IP owner team and by Secure Record Owners; a table not created yet is NOT YET' {
            Test-IpRowOwnerCensus
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            Get-ReportLine 'NOT YET' | Should -HaveCount 2
            @(Get-ReportLine 'OK')[0] | Should -BeLike '*no row of the 10 IP tables*'
        }

        It 'counts every IP table of the declared role file, sprk_ipwizardrun included' {
            $script:W.Tables['sprk_ipwizardrun'] = [System.Collections.Generic.List[object]]@([pscustomobject]@{ id = 'w1'; _ownerid_value = 'dddddddd-0000-4000-8000-000000000009' })
            Test-IpRowOwnerCensus
            (Get-ReportLine 'FAIL') | Should -BeLike '*1 sprk_ipwizardrun row(s)*'
            @($script:Paths | Where-Object { $_ -like 'EntityDefinitions*' }).Count | Should -Be 10
        }
    }

    Describe 'The closed reason privilege comes after the column security of stage and closed reason (DEF-42)' {
        BeforeAll {
            $script:CloseGrant = 'prvAppendTosprk_ipclosedreason_ref'
            $script:OtherGrant = 'prvAppendTosprk_ipstage_ref'
            function Get-RootBusinessUnitId { $script:Root }
            function Get-RootRoleByName([string]$Name) { [pscustomobject]@{ roleid = $IpUserRoleId } }
            function Get-DvOrNull([string]$Path, [int]$Retries) { [pscustomobject]@{ roleid = $IpUserRoleId; name = 'Spaarke IP User'; _businessunitid_value = $script:Root } }
            function Get-WantedPrivileges {
                [pscustomobject]@{ NotYet = @(); Forbidden = @(); Wanted = @(
                        [pscustomobject]@{ Name = $script:OtherGrant; Id = 'p-stage'; Depth = 'Global' }
                        [pscustomobject]@{ Name = $script:CloseGrant; Id = 'p-close'; Depth = 'Global' }) }
            }
            function Get-RolePrivilegeMap([string]$Id) { $m = @{}; foreach ($k in $script:Held.Keys) { $m[$k] = $script:Held[$k] }; $m }
            function Wait-Settled([scriptblock]$Read, [scriptblock]$Test) { & $Read }
            function Test-RoleCopies([string]$RoleId, $Wanted, [string]$RoleLabel, [string[]]$AllowedTeams) { $script:CopiesWanted = @($Wanted.Name) }
            function Test-ColumnSecured([string]$Table, [string]$Column) {
                if ($Column -in $script:Unreadable) { return $null }
                [pscustomobject]@{ IsSecured = "$Table.$Column" -in $script:SecuredNow }
            }
            function Invoke-Dv([string]$Path, [string]$Method, $Body) {
                if ($Path -notlike '*AddPrivilegesRole') { throw "unexpected write $Path" }
                foreach ($p in $Body.Privileges) {
                    $script:Added.Add($p.PrivilegeId)
                    $script:Held[$p.PrivilegeId] = [pscustomobject]@{ Name = $(if ($p.PrivilegeId -eq 'p-close') { $script:CloseGrant } else { $script:OtherGrant }); Depth = $p.Depth }
                }
            }
            function Invoke-Sync([bool]$Write) { Sync-Role $IpUserRoleId 'Spaarke IP User' $false '' $Write 6>$null }
        }
        BeforeEach {
            $script:Reports = [System.Collections.Generic.List[object]]::new()
            $script:Added = [System.Collections.Generic.List[string]]::new()
            $script:State = [pscustomobject]@{ Skipped = [System.Collections.Generic.List[string]]::new(); Changed = [System.Collections.Generic.List[string]]::new() }
            $script:Held = @{}; $script:Unreadable = @(); $script:CopiesWanted = @()
            $script:SecuredNow = @('sprk_ipright.sprk_stageid', 'sprk_ipright.sprk_closedreasonid')
        }

        It 'must fire: -ApplyRoles refuses it, names the step, and still adds the others (<Case>)' -ForEach @(
            @{ Case = 'neither is secured'; Secured = @(); Unread = @(); Names = @('sprk_ipright.sprk_stageid', 'sprk_ipright.sprk_closedreasonid') }
            @{ Case = 'the stage is not secured'; Secured = @('sprk_ipright.sprk_closedreasonid'); Unread = @(); Names = @('sprk_ipright.sprk_stageid') }
            @{ Case = 'the closed reason is not secured'; Secured = @('sprk_ipright.sprk_stageid'); Unread = @(); Names = @('sprk_ipright.sprk_closedreasonid') }
            @{ Case = 'the stage cannot be read'; Secured = @('sprk_ipright.sprk_stageid', 'sprk_ipright.sprk_closedreasonid'); Unread = @('sprk_stageid'); Names = @('sprk_ipright.sprk_stageid') }
        ) {
            $script:SecuredNow = $Secured; $script:Unreadable = $Unread
            Invoke-Sync $true
            $script:Added | Should -Be @('p-stage')
            $fail = @(Get-ReportLine 'FAIL')
            $fail.Count | Should -Be 1
            $fail[0] | Should -Match "is not given $($script:CloseGrant): secure $([regex]::Escape($Names -join ' and ')) first"
            Get-ReportLine 'OK' | Should -Not -Match 'holds all'
            $script:CopiesWanted | Should -Be @($script:OtherGrant)
        }
        It 'must not fire: with both columns secured -ApplyRoles adds it' {
            Invoke-Sync $true
            $script:Added | Should -Be @('p-stage', 'p-close')
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            (Get-ReportLine 'OK') -match 'holds all 2 wanted' | Should -Not -BeNullOrEmpty
            $script:CopiesWanted | Should -Be @($script:OtherGrant, $script:CloseGrant)
        }
        It 'must fire: a role that already holds it without the column security is reported and not changed (write: <Write>)' -ForEach @(@{ Write = $true }, @{ Write = $false }) {
            foreach ($p in @(@('p-stage', $script:OtherGrant), @('p-close', $script:CloseGrant))) { $script:Held[$p[0]] = [pscustomobject]@{ Name = $p[1]; Depth = 'Global' } }
            $script:SecuredNow = @()
            Invoke-Sync $Write
            $script:Added.Count | Should -Be 0
            $script:Held.ContainsKey('p-close') | Should -BeTrue
            @(Get-ReportLine 'FAIL').Count | Should -Be 1
            @(Get-ReportLine 'FAIL')[0] | Should -Match "holds $($script:CloseGrant) before its columns are secured"
        }
        It 'must not fire: -Verify with both columns secured and both privileges held' {
            foreach ($p in @(@('p-stage', $script:OtherGrant), @('p-close', $script:CloseGrant))) { $script:Held[$p[0]] = [pscustomobject]@{ Name = $p[1]; Depth = 'Global' } }
            Invoke-Sync $false
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
        }
    }

    Describe 'No IP role holds Create, Write or Delete on the filing types' {
        BeforeAll {
            $script:FilingType = 'sprk_ipfilingtype_ref'
            function Get-TablePrivileges([string]$Table) {
                $map = [ordered]@{}
                foreach ($v in $AllVerbs) { $map[$v] = [pscustomobject]@{ Verb = $v; Name = "prv$v$Table"; Id = "p-$v-$Table"; Deep = $true; Global = $true } }
                [pscustomobject]@{ Table = $Table; Ownership = $(if ($Table -like '*_ref') { 'OrganizationOwned' } else { 'UserOwned' }); Privs = $map }
            }
            function Get-RootBusinessUnitId { $script:Root }
            function Get-RootRoleByName([string]$Name) { [pscustomobject]@{ roleid = $script:RoleId } }
            function Get-DvOrNull([string]$Path, [int]$Retries) { [pscustomobject]@{ roleid = $script:RoleId; name = $script:RoleName; _businessunitid_value = $script:Root } }
            function Get-RolePrivilegeMap([string]$Id) { $m = @{}; foreach ($k in $script:Held.Keys) { $m[$k] = $script:Held[$k] }; $m }
            function Wait-Settled([scriptblock]$Read, [scriptblock]$Test) { & $Read }
            function Test-RoleCopies([string]$RoleId, $Wanted, [string]$RoleLabel, [string[]]$AllowedTeams) { }
            function Test-ColumnSecured([string]$Table, [string]$Column) { [pscustomobject]@{ IsSecured = $true } }
            function Invoke-Dv([string]$Path, [string]$Method, $Body) { $script:Writes.Add("$Method $Path") }
            function Set-Role([string]$Name) {
                $script:RoleName = $Name; $script:RoleId = $(if ($Name -eq 'Spaarke IP User') { $IpUserRoleId } else { $IpAdminRoleId })
                $script:Held = @{}
                foreach ($p in (Get-WantedPrivileges).Wanted) { $script:Held[$p.Id] = [pscustomobject]@{ Name = $p.Name; Depth = $p.Depth } }
            }
        }
        BeforeEach {
            $script:Reports = [System.Collections.Generic.List[object]]::new(); $script:Writes = [System.Collections.Generic.List[string]]::new()
            $script:State = [pscustomobject]@{ Skipped = [System.Collections.Generic.List[string]]::new(); Changed = [System.Collections.Generic.List[string]]::new() }
        }

        It 'the wanted set holds Read and AppendTo on the filing types, and asserts every other verb absent' {
            $set = Get-WantedPrivileges
            @($set.Wanted | Where-Object { $_.Name -like "*$($script:FilingType)" } | ForEach-Object { "$($_.Name) $($_.Depth)" } | Sort-Object) | Should -Be @("prvAppendTo$($script:FilingType) Global", "prvRead$($script:FilingType) Global")
            foreach ($v in 'Create', 'Write', 'Delete') { @($set.Forbidden.Name) | Should -Contain "prv$v$($script:FilingType)" }
        }
        It 'must not fire: a role with exactly the wanted set (<_>)' -ForEach 'Spaarke IP User', 'Spaarke IP Administrator' {
            Set-Role $_
            Sync-Role $script:RoleId $_ ($_ -eq 'Spaarke IP Administrator') '' $false 6>$null
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
        }
        It 'must fire: <Role> holds <Verb> on the filing types; -ApplyRoles says so too, and removes nothing (write: <Write>)' -ForEach @(
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { foreach ($verb in 'Create', 'Write', 'Delete') { foreach ($write in $false, $true) { @{ Role = $role; Verb = $verb; Write = $write } } } }
        ) {
            Set-Role $Role
            $script:Held["p-$Verb-$($script:FilingType)"] = [pscustomobject]@{ Name = "prv$Verb$($script:FilingType)"; Depth = 'Global' }
            Sync-Role $script:RoleId $Role ($Role -eq 'Spaarke IP Administrator') '' $Write 6>$null
            $fail = @(Get-ReportLine 'FAIL')
            $fail.Count | Should -Be 1
            $fail[0] | Should -Match "'$Role' holds prv$Verb$($script:FilingType) \(Global\); this role never holds it .*Apply never removes a privilege: the operator removes it"
            $script:Writes.Count | Should -Be 0
        }
    }

    Describe 'No business-unit copy holds a privilege the role never holds' {
        BeforeAll {
            $script:CopyId = 'eeeeeeee-0000-4000-8000-000000000001'
            $script:Never = @(
                [pscustomobject]@{ Name = 'prvDeletesprk_ipright'; Id = 'p-delete' }
                [pscustomobject]@{ Name = 'prvWritesprk_ipfilingtype_ref'; Id = 'p-write' })
            function Get-RootBusinessUnitId { $script:Root }
            function Get-RootRoleByName([string]$Name) { [pscustomobject]@{ roleid = $script:RoleId } }
            function Get-DvOrNull([string]$Path, [int]$Retries) { [pscustomobject]@{ roleid = $script:RoleId; name = $script:RoleName; _businessunitid_value = $script:Root } }
            function Get-WantedPrivileges { [pscustomobject]@{ NotYet = @(); Forbidden = $script:Never; Wanted = @([pscustomobject]@{ Name = 'prvReadsprk_ipright'; Id = 'p-read'; Depth = 'Deep' }) } }
            function Get-RolePrivilegeMap([string]$Id) {
                $m = @{ 'p-read' = [pscustomobject]@{ Name = 'prvReadsprk_ipright'; Depth = 'Deep' } }
                if ($Id -eq $script:CopyId) { foreach ($k in $script:CopyHolds) { $m[$k] = [pscustomobject]@{ Name = ($script:Never | Where-Object { $_.Id -eq $k }).Name; Depth = 'Global' } } }
                $m
            }
            function Wait-Settled([scriptblock]$Read, [scriptblock]$Test) { & $Read }
            function Test-ColumnSecured([string]$Table, [string]$Column) { [pscustomobject]@{ IsSecured = $true } }
            function Invoke-Dv([string]$Path, [string]$Method, $Body) {
                if ($Method) { throw "unexpected write $Path" }
                if ($Path -match '^roles\?') { return [pscustomobject]@{ value = @([pscustomobject]@{ roleid = $script:CopyId; _businessunitid_value = $script:Child }) } }
                if ($Path -like 'roles(*)/teamroles_association*') { return [pscustomobject]@{ value = @() } }
                throw "unexpected read $Path"
            }
        }
        BeforeEach {
            $script:Reports = [System.Collections.Generic.List[object]]::new()
            $script:State = [pscustomobject]@{ Skipped = [System.Collections.Generic.List[string]]::new(); Changed = [System.Collections.Generic.List[string]]::new() }
            $script:CopyHolds = @()
        }

        It 'must fire: a copy of <Role> holds one; the line names the copy and the privilege (write: <Write>)' -ForEach @(
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { foreach ($write in $false, $true) { @{ Role = $role; Write = $write } } }
        ) {
            $script:RoleName = $Role; $script:RoleId = $(if ($Role -eq 'Spaarke IP User') { $IpUserRoleId } else { $IpAdminRoleId })
            $script:CopyHolds = @('p-write')
            Sync-Role $script:RoleId $Role ($Role -eq 'Spaarke IP Administrator') '' $Write 6>$null
            $fail = @(Get-ReportLine 'FAIL')
            $fail.Count | Should -Be 1
            $fail[0] | Should -BeLike "'$Role' business-unit copies hold privileges this role never holds*$($script:CopyId) (business unit $($script:Child)): prvWritesprk_ipfilingtype_ref (Global)"
        }

        It 'must not fire: no copy holds one (<_>)' -ForEach 'Spaarke IP User', 'Spaarke IP Administrator' {
            $script:RoleName = $_; $script:RoleId = $(if ($_ -eq 'Spaarke IP User') { $IpUserRoleId } else { $IpAdminRoleId })
            Sync-Role $script:RoleId $_ ($_ -eq 'Spaarke IP Administrator') '' $false 6>$null
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            @(Get-ReportLine 'OK') -like '*business-unit copies (1) hold the set' | Should -HaveCount 1
        }
    }

    Describe 'A business-unit copy is compared as the root role is' {
        BeforeAll {
            $script:CopyId = 'eeeeeeee-0000-4000-8000-000000000001'
            $script:CloseGrant = 'prvAppendTosprk_ipclosedreason_ref'
            function Get-RootBusinessUnitId { $script:Root }
            function Get-RootRoleByName([string]$Name) { [pscustomobject]@{ roleid = $script:RoleId } }
            function Get-DvOrNull([string]$Path, [int]$Retries) { [pscustomobject]@{ roleid = $script:RoleId; name = $script:RoleName; _businessunitid_value = $script:Root } }
            function Get-WantedPrivileges {
                [pscustomobject]@{ NotYet = @(); Forbidden = @([pscustomobject]@{ Name = 'prvDeletesprk_ipright'; Id = 'p-delete' }); Wanted = @(
                        [pscustomobject]@{ Name = 'prvReadsprk_ipright'; Id = 'p-read'; Depth = 'Deep' }
                        [pscustomobject]@{ Name = $script:CloseGrant; Id = 'p-close'; Depth = 'Global' }) }
            }
            # The root role holds what is wanted; the copy holds that, changed by $script:CopyChange.
            function Get-RolePrivilegeMap([string]$Id) {
                $m = @{ 'p-read' = [pscustomobject]@{ Name = 'prvReadsprk_ipright'; Depth = 'Deep' } }
                if ('sprk_closedreasonid' -notin $script:UnsecuredNow) { $m['p-close'] = [pscustomobject]@{ Name = $script:CloseGrant; Depth = 'Global' } }
                if ($Id -eq $script:CopyId) {
                    foreach ($k in $script:CopyChange.Keys) { if ($script:CopyChange[$k]) { $m[$k] = $script:CopyChange[$k] } else { $m.Remove($k) } }
                }
                $m
            }
            function Wait-Settled([scriptblock]$Read, [scriptblock]$Test) { $v = & $Read; $script:Settled = & $Test $v; $v }
            function Test-ColumnSecured([string]$Table, [string]$Column) { [pscustomobject]@{ IsSecured = $Column -notin $script:UnsecuredNow } }
            function Invoke-Dv([string]$Path, [string]$Method, $Body) {
                if ($Method) { throw "unexpected write $Path" }
                if ($Path -match '^roles\?') { return [pscustomobject]@{ value = @([pscustomobject]@{ roleid = $script:CopyId; _businessunitid_value = $script:Child }) } }
                if ($Path -like 'roles(*)/teamroles_association*') { return [pscustomobject]@{ value = @() } }
                throw "unexpected read $Path"
            }
            function Invoke-Check([string]$Name, [bool]$Write) {
                $script:RoleName = $Name; $script:RoleId = $(if ($Name -eq 'Spaarke IP User') { $IpUserRoleId } else { $IpAdminRoleId })
                $DryRun = -not $Write
                Sync-Role $script:RoleId $Name ($Name -eq 'Spaarke IP Administrator') '' $Write 6>$null
            }
            $script:Copy = "$($script:CopyId) (business unit $($script:Child))"
        }
        BeforeEach {
            $script:Reports = [System.Collections.Generic.List[object]]::new()
            $script:State = [pscustomobject]@{ Skipped = [System.Collections.Generic.List[string]]::new(); Changed = [System.Collections.Generic.List[string]]::new() }
            $script:CopyChange = @{}; $script:UnsecuredNow = @(); $script:Settled = $null
        }

        It 'must fire: a copy of <Role> holds a privilege deeper than wanted (write: <Write>)' -ForEach @(
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { foreach ($write in $false, $true) { @{ Role = $role; Write = $write } } }
        ) {
            $script:CopyChange = @{ 'p-read' = [pscustomobject]@{ Name = 'prvReadsprk_ipright'; Depth = 'Global' } }
            Invoke-Check $Role $Write
            $fail = @(Get-ReportLine 'FAIL')
            $fail.Count | Should -Be 1
            $fail[0] | Should -BeLike "'$Role' business-unit copies hold privileges deeper than wanted*$($script:Copy): prvReadsprk_ipright at Global, wanted Deep"
            Get-ReportLine 'OK' | Should -Not -Match 'copies \(1\) hold the set'
            if ($Write) { $script:Settled | Should -BeTrue -Because 'a deeper privilege is nothing to wait for' }
        }

        It 'must fire: a copy of <Role> holds a privilege outside the set (write: <Write>)' -ForEach @(
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { foreach ($write in $false, $true) { @{ Role = $role; Write = $write } } }
        ) {
            $script:CopyChange = @{ 'p-other' = [pscustomobject]@{ Name = 'prvWriteaccount'; Depth = 'Basic' } }
            Invoke-Check $Role $Write
            $fail = @(Get-ReportLine 'FAIL')
            $fail.Count | Should -Be 1
            $fail[0] | Should -BeLike "'$Role' business-unit copies hold privileges outside its set: $($script:Copy): prvWriteaccount (Basic)"
        }

        It 'must fire: a copy of <Role> holds the closed reason grant before its columns are secured (write: <Write>)' -ForEach @(
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { foreach ($write in $false, $true) { @{ Role = $role; Write = $write } } }
        ) {
            $script:UnsecuredNow = @('sprk_closedreasonid')
            $script:CopyChange = @{ 'p-close' = [pscustomobject]@{ Name = $script:CloseGrant; Depth = 'Global' } }
            Invoke-Check $Role $Write
            $fail = @(Get-ReportLine 'FAIL')
            $copies = @($fail | Where-Object { $_ -like '*business-unit copies*' })
            $copies.Count | Should -Be 1
            $copies[0] | Should -BeLike "'$Role' business-unit copies hold a grant before its columns are secured (secure sprk_ipright.sprk_closedreasonid first): $($script:Copy): $($script:CloseGrant)"
            @($fail | Where-Object { $_ -notlike '*business-unit copies*' }) | Should -BeLike "'$Role' is not given $($script:CloseGrant)*"
        }

        It 'must not fire: a copy with exactly the set, a platform default and a privilege of an IP table not yet created (<_>)' -ForEach 'Spaarke IP User', 'Spaarke IP Administrator' {
            $script:CopyChange = @{
                'p-default' = [pscustomobject]@{ Name = 'prvReadSdkMessage'; Depth = 'Global' }
                'p-later' = [pscustomobject]@{ Name = 'prvReadsprk_ipdesignitem'; Depth = 'Deep' } }
            Invoke-Check $_ $false
            Get-ReportLine 'FAIL' | Should -BeNullOrEmpty
            @(Get-ReportLine 'OK') -like '*business-unit copies (1) hold the set' | Should -HaveCount 1
        }

        It 'must not fire: the columns are not secured and the copy does not hold the grant' {
            $script:UnsecuredNow = @('sprk_closedreasonid')
            Invoke-Check 'Spaarke IP User' $false
            Get-ReportLine 'FAIL' | Where-Object { $_ -like '*business-unit copies*' } | Should -BeNullOrEmpty
        }

        It 'still reports a copy that lacks a privilege or holds it at a lower depth: <Case>' -ForEach @(
            @{ Case = 'absent'; Change = @{ 'p-read' = $null } }
            @{ Case = 'lower'; Change = @{ 'p-read' = [pscustomobject]@{ Name = 'prvReadsprk_ipright'; Depth = 'Basic' } } }
        ) {
            $script:CopyChange = $Change
            Invoke-Check 'Spaarke IP User' $false
            $fail = @(Get-ReportLine 'FAIL')
            $fail.Count | Should -Be 1
            $fail[0] | Should -BeLike "'Spaarke IP User' business-unit copies without the set: $($script:Copy): 1 missing"
        }
    }

    Describe 'Wiring: -Verify runs the checks' {
        It 'Read-Checks calls Test-IpOwnerAccess after the team and profile checks' {
            $text = Get-Content -Raw $script:ScriptPath
            $text | Should -Match '(?m)^\s+Test-IpTeamAndProfile\r?\n\s+Test-IpOwnerAccess\r?$'
        }
    }
}

# The whole script, run in a runspace of its own with the Azure CLI, the Web API and the waits replaced (no environment, no network).
Describe 'Set-IpPartySchema: a failed call is reported by its step, table or column and HTTP status, and by nothing else of its error' {
    BeforeAll {
        # Made-up values that the message and the body of a failed call hold.
        $script:Secrets = @('5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f', 'some.person@contoso.example', 'other.person@contoso.example', '203.0.113.77')

        $script:Harness = {
            param([string]$Path, [hashtable]$Arguments, $World)
            Import-Module Microsoft.PowerShell.Utility
            $global:PartyWorld = $World
            function global:Start-Sleep { }
            function global:az { $global:LASTEXITCODE = $global:PartyWorld.AzExit; $global:PartyWorld.AzText }
            function global:Invoke-RestMethod {
                param($Uri, $Headers, $Method, $Body, $ContentType)
                $w = $global:PartyWorld
                $call = "$("$Method".ToUpper()) $([uri]::UnescapeDataString([string]$Uri) -replace '^https://[^/]+/api/data/v9\.2/', '')"
                if ($Headers.MSCRMCallerID) { $call = "$call as $($Headers.MSCRMCallerID)" }
                $status = $null; $text = ''
                foreach ($f in $w.Fail) {
                    if ($call -notmatch $f.Match) { continue }
                    $f.Seen = 1 + $f.Seen
                    if ($f.Seen -le $f.Skip) { continue }
                    $status = [int]$f.Status; $text = "$($f.Text)"; break
                }
                if ($null -eq $status) {
                    foreach ($a in $w.Answers) {
                        if ($call -notmatch $a.Match) { continue }
                        if ($null -eq $a.Body) { $status = 404; break }
                        return ($a.Body | ConvertTo-Json -Depth 10 | ConvertFrom-Json)
                    }
                    if ($null -eq $status) { throw "Test: unexpected call $call" }
                }
                $message = "id 5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f, account some.person@contoso.example $text"
                $exception = if ($status) { [Microsoft.PowerShell.Commands.HttpResponseException]::new($message, [System.Net.Http.HttpResponseMessage]::new($status)) }
                else { [System.Net.Http.HttpRequestException]::new($message) }
                $record = [System.Management.Automation.ErrorRecord]::new($exception, 'CallFailed', 'InvalidOperation', $null)
                if ($status) { $record.ErrorDetails = [System.Management.Automation.ErrorDetails]::new("{`"error`":{`"code`":`"0x80040220`",`"message`":`"account other.person@contoso.example, address 203.0.113.77 $text`"}}") }
                throw $record
            }
            try {
                & $Path @Arguments *>&1 | ForEach-Object { $World.Lines.Add(($_ | Out-String -Width 4000)) }
                $World.ExitCode = $LASTEXITCODE
            } catch { $World.Lines.Add("UNCAUGHT $($_.Exception.Message)"); $World.ExitCode = -1 }
        }

        function New-Answer([string]$Match, $Body) { @{ Match = $Match; Body = $Body } }
        function New-Fail([string]$Match, [int]$Status, [int]$Skip = 0, [string]$Text = '') { @{ Match = $Match; Status = $Status; Skip = $Skip; Text = $Text; Seen = 0 } }
        function Invoke-PartyScript([hashtable]$Arguments = @{}, [object[]]$Answers = @(), [object[]]$Fail = @(), [int]$AzExit = 0, [string]$AzText = 'test-token') {
            $world = @{ Answers = $Answers; Fail = $Fail; AzExit = $AzExit; AzText = $AzText; Lines = [System.Collections.Generic.List[string]]::new(); ExitCode = $null }
            $Arguments.EnvironmentUrl = 'https://example.crm.dynamics.com'
            $shell = [powershell]::Create()
            try {
                $null = $shell.AddScript($script:Harness.ToString()).AddArgument($script:ScriptPath).AddArgument($Arguments).AddArgument($world).Invoke()
                $result = [pscustomobject]@{ ExitCode = $world.ExitCode; Output = ($world.Lines -join '') }
            } finally { $shell.Dispose() }
            foreach ($s in $script:Secrets) { $result.Output | Should -Not -Match ([regex]::Escape($s)) }
            $result
        }

        # -Apply up to the first column: every table is there, its primary name is as wanted, audit is off and no other column exists.
        $script:ApplyAnswers = @(
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)\?\`$select=LogicalName,OwnershipType,PrimaryNameAttribute$" @{ LogicalName = 't'; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name' }
            New-Answer "^GET .*Attributes\(LogicalName='sprk_name'\)" @{ MaxLength = 400; RequiredLevel = @{ Value = 'SystemRequired' } }
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)$" @{ IsAuditEnabled = @{ Value = $false } }
            New-Answer "^GET .*Attributes\(LogicalName=" $null
        )
        $script:ProbeAnswers = @(
            # A deleted test row reads as gone.
            New-Answer '\(row-\d\)\?\$select=createdon$' $null
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipfamily'\)\?" @{ EntitySetName = 'sprk_ipfamilys' }
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipinventor'\)\?" @{ EntitySetName = 'sprk_ipinventors' }
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipinventorlink'\)\?" @{ EntitySetName = 'sprk_ipinventorlinks' }
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipownership'\)\?" @{ EntitySetName = 'sprk_ipownerships' }
            New-Answer '\$count=true' @{ '@odata.count' = 0 }
            New-Answer '^GET GlobalOptionSetDefinitions' @{ Options = @(@{ Value = 1; Label = @{ UserLocalizedLabel = @{ Label = 'Patent' } } }) }
            New-Answer '^POST ' @{ sprk_ipfamilyid = 'row-1'; sprk_ipinventorid = 'row-2'; sprk_ipinventorlinkid = 'row-3'; sprk_ipownershipid = 'row-4' }
            New-Answer '^GET sprk_ipinventors\(' @{ sprk_nationality = 'ZZ'; sprk_employeeid = 'PROBE-1' }
            New-Answer '^DELETE ' @{}
        )
        $script:MaskAnswers = @(
            # A deleted test row reads as gone.
            New-Answer '\(row-\d\)\?\$select=createdon$' $null
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipinventor'\)\?" @{ EntitySetName = 'sprk_ipinventors' }
            New-Answer '\$count=true' @{ '@odata.count' = 0 }
            New-Answer '^GET teams\?' @{ value = @(@{ teamid = 'team-1' }) }
            New-Answer '^GET WhoAmI as non$' @{ UserId = 'non' }
            New-Answer '^GET WhoAmI' @{ UserId = 'me' }
            New-Answer '^GET systemusers\(me\)/systemuserroles_association' @{ value = @() }
            New-Answer '^GET teams\(team-1\)/teammembership_association' @{ value = @(@{ systemuserid = 'me' }) }
            New-Answer '^GET systemusers\?' @{ value = @(@{ systemuserid = 'non'; fullname = 'Non Member' }) }
            New-Answer '^GET systemusers\(non\)/systemuserroles_association' @{ value = @() }
            New-Answer '^POST sprk_ipinventors' @{ sprk_ipinventorid = 'row-1' }
            New-Answer '^GET sprk_ipinventors\(row-1\)' @{ sprk_nationality = 'ZZ'; sprk_residence = 'ZZ'; sprk_mailingaddress = 'x'; sprk_employeeid = 'MASK-1' }
            New-Answer '^DELETE ' @{}
        )
        $script:VerifyAnswers = @(
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_importbatch'\)" $null
            New-Answer '/ManyToOneRelationships|/Keys\?' @{ value = @() }
            New-Answer '/Attributes\(LogicalName=' $null
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)\?" @{ EntitySetName = 'rows'; PrimaryIdAttribute = 'rowid'; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name' }
            New-Answer '^GET fieldsecurityprofiles\(' $null
            New-Answer '^GET roles\(' $null
            New-Answer '^GET (teams|roles|rows|businessunits)\?' @{ value = @() }
        )
        # -Verify to its summary: one root business unit for the role checks, and no solution.
        $script:VerifyToEndAnswers = @(
            New-Answer '^GET businessunits\?\$select=businessunitid&\$filter=_parentbusinessunitid_value eq null' @{ value = @(@{ businessunitid = 'root-1' }) }
            New-Answer '^GET privileges\?' @{ value = @() }
            # A read that does not go through the module has no method in the call text.
            New-Answer '^(GET)? solutions\?' @{ value = @() }
        ) + $script:VerifyAnswers
        $script:PartyTables = 'sprk_ipinventor', 'sprk_ipinventorlink', 'sprk_ipownership'
        # The row read as the non-member, and no other call.
        $script:RowReadAsNon = '^GET sprk_ipinventors\(row-1\).* as non$'
        # -Probe: each duplicate write fails with -Duplicate; with -NoInventor, the link without an inventor (the third write of a link) fails with it.
        function New-ProbeFail([int]$Duplicate = 412, [string]$Text = '', $NoInventor = $null) {
            if ($null -ne $NoInventor) { New-Fail '^POST sprk_ipinventorlinks' $NoInventor 2 '0x80040200' }
            foreach ($set in 'sprk_ipinventors', 'sprk_ipinventorlinks', 'sprk_ipownerships') { New-Fail "^POST $set" $Duplicate 1 $Text }
        }
    }

    It 'the first read of a dry run: <Says>' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 0; Says = 'no HTTP status' }
    ) {
        $r = Invoke-PartyScript -Fail (New-Fail '^GET ' $Status)
        $r.Output | Should -Match "ERROR: table sprk_ipinventor failed: $Says"
        $r.ExitCode | Should -Be 1
    }

    It '-ApplyRoles names the role' {
        $r = Invoke-PartyScript @{ ApplyRoles = $true } -Fail (New-Fail '^GET businessunits' 401)
        $r.Output | Should -Match "ERROR: the role 'Spaarke IP User' failed: HTTP 401"
        $r.ExitCode | Should -Be 1
    }

    It '-Apply: audit that cannot be enabled, then a column that cannot be created' {
        $r = Invoke-PartyScript @{ Apply = $true } $script:ApplyAnswers @((New-Fail '^PUT EntityDefinitions' 403), (New-Fail '^POST .*/Attributes$' 400))
        $r.Output | Should -Match 'WARNING: could not enable audit on sprk_ipinventor \(HTTP 403\); reported as deferred'
        $r.Output | Should -Match 'ERROR: column sprk_ipinventor\.sprk_nameinoriginalscript failed: HTTP 400'
        $r.Output | Should -Match 'Items already created stay'
        $r.ExitCode | Should -Be 1
    }

    It '-Apply still reads the error text to tell a key failure (exit 2)' {
        $r = Invoke-PartyScript @{ Apply = $true } -Fail (New-Fail '^GET ' 400 0 'EntityKey')
        $r.Output | Should -Match 'ERROR: table sprk_ipinventor failed: HTTP 400'
        $r.Output | Should -Match 'ESCALATION: Dataverse refused or failed a key'
        $r.ExitCode | Should -Be 2
    }

    It 'a text of the shared module that quotes a refused create loses the quotation' {
        $r = Invoke-PartyScript @{ Apply = $true } $script:ApplyAnswers @(New-Fail '^POST .*/Attributes$' 412 0 'already exists')
        $r.Output | Should -Match 'ERROR: sprk_ipinventor\.sprk_nameinoriginalscript create was refused as a duplicate but the column is not readable after 60 s\.'
        $r.ExitCode | Should -Be 1
    }

    It 'a token that cannot be had is reported without the text of the Azure CLI' {
        $r = Invoke-PartyScript -AzExit 1 -AzText 'AADSTS account some.person@contoso.example from 203.0.113.77'
        $r.Output | Should -Match "ERROR: Could not get a Dataverse token from Azure CLI\. Run 'az login'\."
        $r.ExitCode | Should -Be 1
    }

    It 'an escalation that the module writes is kept whole (must not fire)' {
        $r = Invoke-PartyScript -Answers (New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipinventor'\)\?" @{ PrimaryNameAttribute = 'sprk_other' })
        $r.Output | Should -Match "ESCALATION - STOPPED, nothing further was changed: sprk_ipinventor already exists with primary name 'sprk_other', this task needs 'sprk_name'\. Owner decision needed\."
        $r.ExitCode | Should -Be 2
    }

    It 'a text that the script throws is kept whole (must not fire)' {
        $r = Invoke-PartyScript @{ Probe = $true } -Answers (New-Answer "^GET EntityDefinitions" $null)
        $r.Output | Should -Match 'ERROR: sprk_ipfamily does not exist yet; run -Apply first\.'
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: the plugin step query and the role check' {
        $r = Invoke-PartyScript @{ Verify = $true } $script:VerifyAnswers @((New-Fail '^GET sdkmessageprocessingsteps' 403), (New-Fail '^GET businessunits' 409))
        $r.Output | Should -Match 'FAIL\s+checking the plugin steps of sprk_ipinventor failed: HTTP 403'
        $r.Output | Should -Match "ERROR: checking the role 'Spaarke IP User' failed: HTTP 409"
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: a plugin-step read that fails with <Says> is a FAIL of each table' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403'; Reads = 6 }
        @{ Status = 404; Says = 'HTTP 404'; Reads = 6 }
        @{ Status = 503; Says = 'HTTP 503'; Reads = 18 }
        @{ Status = 0; Says = 'no HTTP status'; Reads = 6 }
    ) {
        $fail = New-Fail '^GET sdkmessageprocessingsteps' $Status
        $r = Invoke-PartyScript @{ Verify = $true } $script:VerifyToEndAnswers @($fail)
        foreach ($t in $script:PartyTables) {
            $r.Output | Should -Match "FAIL\s+checking the plugin steps of $t failed: $Says"
            $r.Output | Should -Match "  - checking the plugin steps of $t failed: $Says" -Because 'it counts toward the exit code'
        }
        $r.Output | Should -Not -Match 'no plugin step registered'
        $fail.Seen | Should -Be $Reads -Because 'each table is read twice (a 503 three times each)'
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: a plugin-step answer that is <Case> is a FAIL' -ForEach @(
        @{ Case = 'empty (404)'; Body = $null; Says = 'checking the plugin steps of sprk_ipinventor failed: HTTP 404' }
        @{ Case = 'without a list'; Body = @{}; Says = 'sprk_ipinventor: the plugin-step query returned no list' }
    ) {
        $r = Invoke-PartyScript @{ Verify = $true } (@(New-Answer '^GET sdkmessageprocessingsteps' $Body) + $script:VerifyToEndAnswers)
        $r.Output | Should -Match "  - $Says"
        $r.Output | Should -Not -Match 'no plugin step registered'
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: a returned list of <Case> says OK' -ForEach @(
        @{ Case = 'no step'; Steps = @() }
        @{ Case = 'platform steps only'; Steps = @(@{ name = 's'; plugintypeid = @{ assemblyname = 'Microsoft.Crm.ObjectModel' } }) }
    ) {
        $r = Invoke-PartyScript @{ Verify = $true } (@(New-Answer '^GET sdkmessageprocessingsteps' @{ value = $Steps }) + $script:VerifyToEndAnswers)
        foreach ($t in $script:PartyTables) { $r.Output | Should -Match "OK\s+${t}: no plugin step registered" }
        $r.Output | Should -Not -Match 'plugin steps of|plugin-step query|non-platform'
        $r.Output | Should -Match 'FAIL \(\d+\):' -Because 'the run reaches its summary'
    }

    It '-Verify: a returned list with a step of another assembly is a FAIL' {
        $steps = @{ value = @(@{ name = 's'; plugintypeid = @{ assemblyname = 'Contoso.Steps' } }) }
        $r = Invoke-PartyScript @{ Verify = $true } (@(New-Answer '^GET sdkmessageprocessingsteps' $steps) + $script:VerifyToEndAnswers)
        foreach ($t in $script:PartyTables) { $r.Output | Should -Match "  - $t has 1 non-platform plugin step\(s\) registered" }
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: a delete behaviour that is not returned is a FAIL, and nothing says that they match' {
        $r = Invoke-PartyScript @{ Verify = $true } $script:VerifyToEndAnswers
        foreach ($c in 'sprk_ipinventorlink\.sprk_inventorid', 'sprk_ipinventorlink\.sprk_familyid', 'sprk_ipownership\.sprk_rightid') { $r.Output | Should -Match "  - $c delete behaviour could not be read, expected Restrict" }
        $r.Output | Should -Not -Match 'relationship delete behaviours match'
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: delete behaviours that are returned as specified are no FAIL (must not fire)' {
        $answers = @(New-Answer '/ManyToOneRelationships' @{ value = @(@{ SchemaName = 'r'; CascadeConfiguration = @{ Delete = 'Restrict' } }) }) + $script:VerifyToEndAnswers
        $r = Invoke-PartyScript @{ Verify = $true } $answers
        $r.Output | Should -Match 'INFO\s+relationship delete behaviours match the specification'
        $r.Output | Should -Not -Match 'delete behaviour (could|is)'
    }

    It '-Verify: a secured column whose security is not returned is a FAIL (<Case>)' -ForEach @(
        @{ Case = 'not returned'; Body = $null; Fires = $true }
        @{ Case = 'returned as secured'; Body = @{ IsSecured = $true }; Fires = $false }
    ) {
        $r = Invoke-PartyScript @{ Verify = $true } (@(New-Answer '/Attributes\(LogicalName=.*\$select=IsSecured,' $Body; New-Answer '^GET fieldpermissions\?' @{ value = @() }) + $script:VerifyToEndAnswers)
        if ($Fires) { $r.Output | Should -Match '  - the column security of sprk_ipinventor\.sprk_nationality could not be read' }
        else { $r.Output | Should -Not -Match 'the column security of' }
        $r.Output | Should -Match 'FAIL \(\d+\):' -Because 'the run reaches its summary'
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: a role that is not returned at the solution check is a FAIL' {
        $answers = @(New-Answer '^(GET)? solutions\?' @{ value = @(@{ solutionid = '00000000-0000-4000-8000-000000000001' }) }
            New-Answer '^GET solutioncomponents\?' @{ value = @() }
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)\?" @{ MetadataId = 'm'; EntitySetName = 'rows'; PrimaryIdAttribute = 'rowid'; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name' })
        $first = @($script:VerifyToEndAnswers | Where-Object { $_.Match -in "^GET EntityDefinitions\(LogicalName='sprk_importbatch'\)", '/ManyToOneRelationships|/Keys\?', '/Attributes\(LogicalName=' })
        $r = Invoke-PartyScript @{ Verify = $true } ($first + $answers + $script:VerifyToEndAnswers)
        foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { $r.Output | Should -Match "  - role '$role' could not be read; its solution membership is not shown" }
        $r.ExitCode | Should -Be 1
    }

    It '-Verify: a call that does not go through the module' {
        $answers = @(New-Answer '^GET teams\?' @{ value = @(@{ teamid = 'team-1'; teamtype = 0; isdefault = $false; _businessunitid_value = 'unit-1' }) }
            New-Answer '^GET businessunits\?' @{ value = @(@{ businessunitid = 'root-1'; name = 'Root' }) }) + $script:VerifyAnswers
        # The read of a reserved unit by name, which the shared helper makes with Invoke-RestMethod itself.
        $r = Invoke-PartyScript @{ Verify = $true } $answers @(New-Fail '^GET businessunits\?\$select=businessunitid,name&' 403)
        $r.Output | Should -Match "ERROR: checking the team 'Spaarke IP Users' and the profile members failed: HTTP 403"
        $r.ExitCode | Should -Be 1
    }

    It '-Probe: nothing is written when the number of rows is not returned' {
        $write = New-Fail '^POST ' 403
        $r = Invoke-PartyScript @{ Probe = $true } (@(New-Answer '\$count=true' @{ value = @() }) + $script:ProbeAnswers) @($write)
        $r.Output | Should -Match 'ERROR: the number of rows of sprk_ipfamilys was not returned; -Probe only runs on a table that is shown to be empty\.'
        $write.Seen | Should -Be 0
        $r.ExitCode | Should -Be 1
    }

    It '-Probe: a write that returns no id is not reported as written (<Table>)' -ForEach @(
        @{ Table = 'sprk_ipinventorlink'; Line = 'an inventor link on a family' }
        @{ Table = 'sprk_ipownership'; Line = 'an ownership row on a family' }
    ) {
        $r = Invoke-PartyScript @{ Probe = $true } (@(New-Answer "^POST ${Table}s$" @{}) + $script:ProbeAnswers) @(New-ProbeFail -NoInventor 400)
        $r.Output | Should -Match "FAIL  probe stopped: the write of a test row in $Table returned no id"
        $r.Output | Should -Not -Match "PASS  $Line"
        $r.ExitCode | Should -Be 1
    }

    It '-Probe: a test row reads as gone only with HTTP 404 (<Says>)' -ForEach @(
        @{ Status = 404; Says = 'HTTP 404' }
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 503; Says = 'HTTP 503' }
        @{ Status = 0; Says = 'no HTTP status' }
        @{ Status = $null; Says = 'the row' }
    ) {
        $answers = if ($null -eq $Status) { @(New-Answer '\$select=createdon$' @{ createdon = 'x' }) + $script:ProbeAnswers } else { $script:ProbeAnswers }
        $fail = @(if ($null -ne $Status) { New-Fail '\$select=createdon$' $Status }) + @(New-ProbeFail -NoInventor 400)
        $r = Invoke-PartyScript @{ Probe = $true } $answers $fail
        if ($Status -eq 404) { $r.Output | Should -Match 'PASS  every test row this probe wrote \(4\) was deleted and reads as gone' }
        else {
            $r.Output | Should -Match 'FAIL  4 test row\(s\) are not shown to be gone after cleanup'
            $r.Output | Should -Not -Match 'reads as gone|every test row deleted'
            $r.ExitCode | Should -Be 1
        }
    }

    It '-Probe: a first write that fails' {
        $r = Invoke-PartyScript @{ Probe = $true } $script:ProbeAnswers @(New-Fail '^POST sprk_ipfamilys' 403)
        $r.Output | Should -Match 'FAIL  probe stopped: -Probe: writing a test row in sprk_ipfamily failed: HTTP 403'
        $r.ExitCode | Should -Be 1
    }

    It '-Probe: refusals of another kind, and test rows that cannot be deleted' {
        $fail = @((New-Fail '^POST sprk_ipinventors' 403 1), (New-Fail '^POST sprk_ipinventorlinks' 403 1), (New-Fail '^POST sprk_ipownerships' 403 1), (New-Fail '^DELETE ' 409))
        $r = Invoke-PartyScript @{ Probe = $true } $script:ProbeAnswers $fail
        foreach ($what in 'inventor', 'link', 'ownership') { $r.Output | Should -Match "FAIL  a duplicate $what source key was not refused \(message: HTTP 403\)" }
        $r.Output | Should -Match 'FAIL  could not delete test row sprk_ipfamily\|sprk_ipfamilys\(row-1\) : HTTP 409'
        $r.ExitCode | Should -Be 1
    }

    It '-Probe still reads the error text to tell a duplicate refusal: <Case>' -ForEach @(
        @{ Case = 'status 412'; Status = 412; Text = '' }
        @{ Case = 'the duplicate key code'; Status = 400; Text = '0x80060892' }
    ) {
        $fail = @((New-Fail '^POST sprk_ipinventors' $Status 1 $Text), (New-Fail '^POST sprk_ipinventorlinks' $Status 1 $Text), (New-Fail '^POST sprk_ipownerships' $Status 1 $Text))
        $r = Invoke-PartyScript @{ Probe = $true } $script:ProbeAnswers $fail
        foreach ($what in 'inventor with', 'inventor link with', 'ownership row with') { $r.Output | Should -Match "PASS  a second $what the same source system and id was refused" }
    }

    It '-Probe passes on refusals that are shown' {
        $r = Invoke-PartyScript @{ Probe = $true } $script:ProbeAnswers @(New-ProbeFail -NoInventor 400)
        $r.Output | Should -Match 'PASS  an inventor link without an inventor was refused \(SystemRequired\)'
        $r.Output | Should -Match 'PROBE PASS'
        $r.Output | Should -Not -Match 'FAIL'
        $r.ExitCode | Should -Be 0
    }

    It '-Probe: a link without an inventor that fails with <Says> is not refused' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 412; Says = 'HTTP 412' }
        @{ Status = 503; Says = 'HTTP 503' }
        @{ Status = 0; Says = 'no HTTP status' }
    ) {
        $r = Invoke-PartyScript @{ Probe = $true } $script:ProbeAnswers @(New-ProbeFail -NoInventor $Status)
        $r.Output | Should -Match "FAIL  an inventor link without an inventor was not shown to be refused \(message: $Says\)"
        $r.Output | Should -Not -Match 'without an inventor was refused'
        $r.Output | Should -Match 'PROBE FAIL'
        $r.ExitCode | Should -Be 1
    }

    It '-Probe: a duplicate write that fails with HTTP <Status> (<Text>) is not a key refusal' -ForEach @(
        @{ Status = 403; Text = ''; Says = 'HTTP 403' }
        @{ Status = 503; Text = ''; Says = 'HTTP 503' }
        @{ Status = 0; Text = ''; Says = 'no HTTP status' }
        @{ Status = 403; Text = 'row 9c0d1a2b-4120-4b7c-9e11-000000000412'; Says = 'HTTP 403' }
        @{ Status = 400; Text = 'row 9c0d1a2b-4120-4b7c-9e11-000000000412'; Says = 'HTTP 400' }
        @{ Status = 403; Text = 'duplicate'; Says = 'HTTP 403' }
    ) {
        $r = Invoke-PartyScript @{ Probe = $true } $script:ProbeAnswers @(New-ProbeFail -Duplicate $Status -Text $Text)
        foreach ($what in 'inventor', 'link', 'ownership') { $r.Output | Should -Match "FAIL  a duplicate $what source key was not refused \(message: $Says\)" }
        $r.Output | Should -Not -Match 'the same source system and id was refused'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck passes when the other user is shown to act and <Case>' -ForEach @(
        @{ Case = 'the row is refused'; Refuse = $true; Says = 'cannot read the row at all: HTTP 403' }
        @{ Case = 'the columns are empty'; Refuse = $false; Says = 'reads the four secured columns as empty' }
    ) {
        $emptyColumns = @{ sprk_ipinventorid = 'row-1'; sprk_nationality = $null; sprk_residence = $null; sprk_mailingaddress = $null; sprk_employeeid = $null }
        $answers = @(New-Answer $script:RowReadAsNon $emptyColumns) + $script:MaskAnswers
        $fail = if ($Refuse) { @(New-Fail $script:RowReadAsNon 403) } else { @() }
        $r = Invoke-PartyScript @{ MaskCheck = $true } $answers $fail
        $r.Output | Should -Match "PASS  non-member Non Member.* $Says"
        $r.Output | Should -Match 'MASK CHECK PASS'
        $r.ExitCode | Should -Be 0
    }

    It '-MaskCheck: a control read as the other user that fails with <Says> is a FAIL, and the row is not judged' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 503; Says = 'HTTP 503' }
        @{ Status = 0; Says = 'no HTTP status' }
    ) {
        $row = New-Fail $script:RowReadAsNon 403
        $r = Invoke-PartyScript @{ MaskCheck = $true } $script:MaskAnswers @((New-Fail '^GET WhoAmI as non$' $Status), $row)
        $r.Output | Should -Match "FAIL  mask check stopped: -MaskCheck: the control read \(WhoAmI\) as the non-member failed: $Says"
        $r.Output | Should -Not -Match 'non-member Non Member'
        $r.Output | Should -Match 'MASK CHECK FAIL'
        $row.Seen | Should -Be 0 -Because 'the row is not read as the non-member'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: a control read that returns <Case> is a FAIL, and the row is not judged' -ForEach @(
        @{ Case = 'another id'; Body = @{ UserId = 'me' } }
        @{ Case = 'no id'; Body = @{} }
    ) {
        $row = New-Fail $script:RowReadAsNon 403
        $r = Invoke-PartyScript @{ MaskCheck = $true } (@(New-Answer '^GET WhoAmI as non$' $Body) + $script:MaskAnswers) @($row)
        $r.Output | Should -Match "FAIL  mask check stopped: The control read \(WhoAmI\) as the non-member did not return the non-member's id; the read of the test row is not judged\."
        $r.Output | Should -Not -Match 'non-member Non Member'
        $r.Output | Should -Match 'MASK CHECK FAIL'
        $row.Seen | Should -Be 0 -Because 'the row is not read as the non-member'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: a read of the other user that returns <Case> is a FAIL' -ForEach @(
        @{ Case = 'no row'; Body = @{} }
        @{ Case = 'another row'; Body = @{ sprk_ipinventorid = 'row-2' } }
    ) {
        $r = Invoke-PartyScript @{ MaskCheck = $true } (@(New-Answer $script:RowReadAsNon $Body) + $script:MaskAnswers)
        $r.Output | Should -Match 'FAIL  the read of the test row as non-member Non Member did not return that row'
        $r.Output | Should -Match 'MASK CHECK FAIL'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: without an enabled other user the check is a FAIL' {
        $r = Invoke-PartyScript @{ MaskCheck = $true } (@(New-Answer '^GET systemusers\?' @{ value = @() }) + $script:MaskAnswers)
        $r.Output | Should -Match 'FAIL  no enabled user .*the non-member read was not run'
        $r.Output | Should -Match 'MASK CHECK FAIL'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: a refused read of the other user, and a test row that cannot be deleted' {
        $r = Invoke-PartyScript @{ MaskCheck = $true } $script:MaskAnswers @((New-Fail $script:RowReadAsNon 403), (New-Fail '^DELETE ' 409))
        $r.Output | Should -Match 'PASS  non-member Non Member \(roles: ; no IP role, not in the team\) cannot read the row at all: HTTP 403'
        $r.Output | Should -Match 'FAIL  could not delete the test row of sprk_ipinventor: HTTP 409'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: a read of the other user that fails with <Says> is no refusal' -ForEach @(
        @{ Status = 404; Says = 'HTTP 404' }
        @{ Status = 503; Says = 'HTTP 503' }
        @{ Status = 0; Says = 'no HTTP status' }
    ) {
        $r = Invoke-PartyScript @{ MaskCheck = $true } $script:MaskAnswers @(New-Fail $script:RowReadAsNon $Status)
        $r.Output | Should -Match "FAIL  mask check stopped: -MaskCheck: reading the test row of sprk_ipinventor as the non-member failed: $Says"
        $r.Output | Should -Not -Match 'cannot read the row at all'
        $r.Output | Should -Match 'MASK CHECK FAIL'
    }

    It '-MaskCheck: nothing is written when the number of rows is not returned' {
        $write = New-Fail '^POST ' 403
        $r = Invoke-PartyScript @{ MaskCheck = $true } (@(New-Answer '\$count=true' @{ value = @() }) + $script:MaskAnswers) @($write)
        $r.Output | Should -Match 'ERROR: the number of rows of sprk_ipinventors was not returned; -MaskCheck only runs on a table that is shown to be empty\.'
        $write.Seen | Should -Be 0
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: a write that returns no id stops the check' {
        $r = Invoke-PartyScript @{ MaskCheck = $true } (@(New-Answer '^POST sprk_ipinventors' @{}) + $script:MaskAnswers)
        $r.Output | Should -Match 'FAIL  mask check stopped: the write of the test row in sprk_ipinventor returned no id'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: the test row reads as gone only with HTTP 404 (<Status>)' -ForEach @(@{ Status = 404 }, @{ Status = 403 }, @{ Status = 503 }, @{ Status = 0 }) {
        $r = Invoke-PartyScript @{ MaskCheck = $true } $script:MaskAnswers @((New-Fail $script:RowReadAsNon 403), (New-Fail '\$select=createdon$' $Status))
        if ($Status -eq 404) { $r.Output | Should -Match 'PASS  the test row was deleted and reads as gone' }
        else {
            $r.Output | Should -Match 'FAIL  the test row is not shown to be gone after cleanup'
            $r.Output | Should -Not -Match 'reads as gone|test row deleted'
            $r.ExitCode | Should -Be 1
        }
    }

    It '-MaskCheck: a test row that cannot be written' {
        $r = Invoke-PartyScript @{ MaskCheck = $true } $script:MaskAnswers @(New-Fail '^POST sprk_ipinventors' 403)
        $r.Output | Should -Match 'FAIL  mask check stopped: -MaskCheck: writing the test row in sprk_ipinventor failed: HTTP 403'
        $r.ExitCode | Should -Be 1
    }

    It '-MaskCheck: a text that the script throws is kept whole (must not fire)' {
        $answers = @(New-Answer '^GET systemusers\(non\)/systemuserroles_association' @{ value = @(@{ name = 'System Administrator' }) }) + $script:MaskAnswers
        $r = Invoke-PartyScript @{ MaskCheck = $true; NonMemberUserEmail = 'no.one@contoso.example' } $answers
        $r.Output | Should -Match 'FAIL  mask check stopped: no\.one@contoso\.example is a team member or a System Administrator; pick another non-member with -NonMemberUserEmail\.'
        $r.ExitCode | Should -Be 1
    }
}

Describe 'Set-IpPartySchema: the deferred entry of audit that cannot be enabled' {
    BeforeAll {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$tokens, [ref]$errors)
        $text = @($ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $_.Name -eq 'Set-TableAudit' } | ForEach-Object { $_.Extent.Text })
        . (Join-Path $script:RepoRoot 'scripts' 'common' 'IpSchemaChecks.ps1')
        . ([scriptblock]::Create($text -join "`n"))
        function Get-DvOrNull([string]$Path, [int]$Retries) { [pscustomobject]@{ IsAuditEnabled = [pscustomobject]@{ Value = $false } } }
        function Invoke-WhilePropagating([scriptblock]$Action) { & $Action }
        function Invoke-Dv {
            $failure = [System.Exception]::new('API error (PUT x) HTTP 403: account some.person@contoso.example')
            $failure.Data['Status'] = 403
            throw $failure
        }
    }
    It 'holds the table and the HTTP status only' {
        $DryRun = $false
        $State = [pscustomobject]@{ Skipped = [System.Collections.Generic.List[string]]::new(); Changed = [System.Collections.Generic.List[string]]::new(); Deferred = [System.Collections.Generic.List[string]]::new() }
        Set-TableAudit 'sprk_ipinventor' 6>$null
        $State.Deferred | Should -Be @('sprk_ipinventor audit (could not enable: HTTP 403)')
    }
}
