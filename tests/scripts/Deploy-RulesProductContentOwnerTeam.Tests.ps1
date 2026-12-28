# Pester 5.7.1 (6.x does not load the containers here). Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesProductContentOwnerTeam.Tests.ps1
# Rules Engine R1 task 700 (Q-700-1): scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 creates, in the ROOT business unit, the
# memberless owner team 'Spaarke Product Content Owners' with its own role (Read at Basic on the tables of
# config/product-content-owner-role.json only). The script is written only (the live apply is task 700), so it is proved here with
# no environment and no network: `az` and Invoke-RestMethod are mocked, and the real script runs end to end against an in-memory
# Dataverse ($global:PCO) that applies the writes it is sent, so a re-run reads what the first run wrote.
# Every name below (team, role, privileges, tables) is READ from the config file: this test holds no copy of them either.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesProductContentOwnerTeam.ps1'
    $script:ConfigFile = Join-Path $script:RepoRoot 'config' 'product-content-owner-role.json'
    $script:Text = Get-Content -Raw $script:Script
    $script:Cfg = Get-Content -LiteralPath $script:ConfigFile -Raw | ConvertFrom-Json
    $script:Url = 'https://example.crm.dynamics.com'
    $script:Token = 'tok-must-never-be-printed-9f3a'
    $global:PCOTestToken = $script:Token
    # Mock needs the command to exist; a runner without the az CLI gets a stub (the mock replaces it in every test).
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }

    # A fresh in-memory Dataverse: a root unit and one child unit, the Read and Create privileges of every table in the config, and
    # the platform behaviours the script has to cope with (the caller added to a new team; privileges injected on role create and
    # on AddPrivilegesRole).
    function New-World {
        $g = @{}
        $g.RootId = '00000000-0000-4000-8000-000000000001'
        $g.ChildId = '00000000-0000-4000-8000-000000000002'
        $g.Root2Id = '00000000-0000-4000-8000-000000000003'
        $g.CallerId = '00000000-0000-4000-9000-0000000000f1'
        $g.Units = [System.Collections.Generic.List[object]]::new()
        $g.Units.Add([pscustomobject]@{ businessunitid = $g.RootId; name = 'Spaarke'; _parentbusinessunitid_value = $null })
        $g.Units.Add([pscustomobject]@{ businessunitid = $g.ChildId; name = 'Customer One'; _parentbusinessunitid_value = $g.RootId })
        $g.Teams = [System.Collections.Generic.List[object]]::new()
        $g.Roles = [System.Collections.Generic.List[object]]::new()
        $g.Members = @{}     # teamid -> list of @{ systemuserid; fullname }
        $g.TeamRoles = @{}   # teamid -> list of @{ roleid; name }
        $g.RolePrivs = @{}   # roleid -> list of @{ PrivilegeId; PrivilegeName; Depth }
        $g.RoleUsers = @{}   # roleid -> list of @{ systemuserid; fullname } (users holding the role directly)
        $g.AfterAssociate = $null   # a scriptblock run after the team-role association is written (simulates drift appearing mid-run)
        $g.Meta = @{}        # logical name -> list of metadata privileges (a Read and a Create)
        foreach ($t in @($script:Cfg.tables)) {
            $g.Meta[$t.logicalName] = @(
                [pscustomobject]@{ PrivilegeType = 'Create'; Name = ($t.privilegeName -replace '^prvRead', 'prvCreate'); PrivilegeId = [guid]::NewGuid() }
                [pscustomobject]@{ PrivilegeType = 'Read'; Name = $t.privilegeName; PrivilegeId = [guid]::NewGuid() }
            )
        }
        $g.Inject = @('prvReadSdkMessage', 'prvReadSharePointData', 'prvWriteSharePointData')
        $g.InjectIds = @{}
        foreach ($n in $g.Inject) { $g.InjectIds[$n] = [guid]::NewGuid() }
        $g.CreateAddsCaller = $true
        $g.PageSize = 0
        $g.FailGet = $null   # a regex: a GET whose relative path matches it throws
        $g.Writes = [System.Collections.Generic.List[string]]::new()
        $g.Posts = [System.Collections.Generic.List[object]]::new()
        $g.Gets = [System.Collections.Generic.List[string]]::new()
        $global:PCO = $g
        return $g
    }

    function Get-ReadPriv([string]$Logical) { @($global:PCO.Meta[$Logical] | Where-Object PrivilegeType -eq 'Read')[0] }
    function New-Held($Priv, [string]$Depth) { [pscustomobject]@{ PrivilegeId = $Priv.PrivilegeId; PrivilegeName = $Priv.Name; Depth = $Depth } }

    function Add-Team([string]$UnitId, [string]$Name = $script:Cfg.teamName, [int]$TeamType = 0, [bool]$IsDefault = $false) {
        $g = $global:PCO
        $id = [guid]::NewGuid().ToString()
        $g.Teams.Add([pscustomobject]@{ teamid = $id; name = $Name; teamtype = $TeamType; isdefault = $IsDefault; _businessunitid_value = $UnitId })
        $g.Members[$id] = [System.Collections.Generic.List[object]]::new()
        $g.TeamRoles[$id] = [System.Collections.Generic.List[object]]::new()
        return $id
    }
    # $ParentRootRoleId: a child unit's copy of a root role names the root role (parentrootroleid); a root role names none.
    function Add-Role([string]$UnitId, [string]$Name = $script:Cfg.roleName, [string]$ParentRootRoleId = $null) {
        $g = $global:PCO
        $id = [guid]::NewGuid().ToString()
        $g.Roles.Add([pscustomobject]@{ roleid = $id; name = $Name; _businessunitid_value = $UnitId; _parentrootroleid_value = $ParentRootRoleId })
        $g.RolePrivs[$id] = [System.Collections.Generic.List[object]]::new()
        $g.RoleUsers[$id] = [System.Collections.Generic.List[object]]::new()
        return $id
    }

    # Exactly the set the config declares: the team, the role with Read at Basic on each table, the root role on the team.
    function Use-CleanSetup {
        $g = $global:PCO
        $teamId = Add-Team $g.RootId
        $roleId = Add-Role $g.RootId
        foreach ($t in @($script:Cfg.tables)) { $g.RolePrivs[$roleId].Add((New-Held (Get-ReadPriv $t.logicalName) 'Basic')) }
        $g.TeamRoles[$teamId].Add([pscustomobject]@{ roleid = $roleId; name = $script:Cfg.roleName })
        return [pscustomobject]@{ TeamId = $teamId; RoleId = $roleId }
    }

    function Select-Page($Rows, [string]$Uri) {
        $g = $global:PCO
        $rows = @($Rows)
        if ($g.PageSize -le 0) { return @{ value = $rows } }
        $pg = 0
        if ($Uri -match '[?&]pg=(\d+)') { $pg = [int]$Matches[1] }
        $slice = @($rows | Select-Object -Skip ($pg * $g.PageSize) -First $g.PageSize)
        $result = @{ value = $slice }
        if (($pg + 1) * $g.PageSize -lt $rows.Count) { $result['@odata.nextLink'] = ($Uri -replace '[?&]pg=\d+', '') + "&pg=$($pg + 1)" }
        return $result
    }

    # The mocked HTTP layer. Reads answer from $global:PCO; writes are applied to it and recorded.
    function Invoke-FakeDataverse($Method, $Uri, $Body) {
        $g = $global:PCO
        $u = [string]$Uri
        $rel = $u -replace '^https://example\.crm\.dynamics\.com/api/data/v9\.2/', ''
        if ($Method -eq 'Get') {
            $g.Gets.Add($rel)
            if ($g.FailGet -and $rel -match $g.FailGet) { throw "Test: the read failed ($rel)." }
            if ($rel -eq 'WhoAmI') { return [pscustomobject]@{ UserId = $g.CallerId } }
            if ($rel -match '^businessunits\?') { return Select-Page @($g.Units) $u }
            if ($rel -match "^EntityDefinitions\(LogicalName='([^']+)'\)/Privileges") { return @{ value = @($g.Meta[$Matches[1]]) } }
            if ($rel -match '^teams\?') {
                $name = if ($rel -match "name eq '((?:[^']|'')*)'") { $Matches[1] -replace "''", "'" } else { throw "Test: unexpected teams read $rel" }
                $rows = @($g.Teams | Where-Object { $_.name -eq $name })
                if ($rel -match '_businessunitid_value eq ([0-9a-f-]{36})') { $bu = $Matches[1]; $rows = @($rows | Where-Object { $_._businessunitid_value -eq $bu }) }
                if ($rel -match 'teamtype eq (\d)') { $tt = [int]$Matches[1]; $rows = @($rows | Where-Object { $_.teamtype -eq $tt }) }
                return Select-Page $rows $u
            }
            if ($rel -match '^teams\(([^)]+)\)/teammembership_association') { return Select-Page @($g.Members[$Matches[1]]) $u }
            if ($rel -match '^teams\(([^)]+)\)/teamroles_association') { return Select-Page @($g.TeamRoles[$Matches[1]]) $u }
            if ($rel -match '^roles\?' -and $rel -match '_parentrootroleid_value eq ([0-9a-f-]{36})') {
                $parent = $Matches[1]
                return Select-Page @($g.Roles | Where-Object { $_._parentrootroleid_value -eq $parent }) $u
            }
            if ($rel -match '^roles\(([^)]+)\)/systemuserroles_association') { return Select-Page @($g.RoleUsers[$Matches[1]]) $u }
            if ($rel -match '^roles\(([^)]+)\)/teamroles_association') {
                $rid = $Matches[1]
                $holders = @($g.Teams | Where-Object { $tid = $_.teamid; @($g.TeamRoles[$tid] | Where-Object { $_.roleid -eq $rid }).Count -gt 0 } | ForEach-Object { [pscustomobject]@{ teamid = $_.teamid; name = $_.name } })
                return Select-Page $holders $u
            }
            if ($rel -match '^roles\?') {
                $name =if ($rel -match "name eq '((?:[^']|'')*)'") { $Matches[1] -replace "''", "'" } else { throw "Test: unexpected roles read $rel" }
                $rows = @($g.Roles | Where-Object { $_.name -eq $name })
                if ($rel -match '_businessunitid_value eq ([0-9a-f-]{36})') { $bu = $Matches[1]; $rows = @($rows | Where-Object { $_._businessunitid_value -eq $bu }) }
                return Select-Page $rows $u
            }
            if ($rel -match '^RetrieveRolePrivilegesRole\(RoleId=@p\)\?@p=(.+)$') { return @{ RolePrivileges = @($g.RolePrivs[$Matches[1]]) } }
            throw "Test: unexpected read $rel"
        }
        # Writes: recorded, then applied.
        $payload = if ($Body) { [Text.Encoding]::UTF8.GetString([byte[]]$Body) | ConvertFrom-Json -Depth 10 } else { $null }
        $g.Writes.Add("$($Method.ToString().ToUpperInvariant()) $rel")
        $g.Posts.Add([pscustomobject]@{ Path = $rel; Body = $payload })
        if ($Method -ne 'Post') { throw "Test: unexpected write method $Method ($rel)" }
        if ($rel -eq 'teams') {
            $bu = ([regex]::Match($payload.'businessunitid@odata.bind', '\((.+)\)')).Groups[1].Value
            $id = Add-Team $bu $payload.name $payload.teamtype
            if ($g.CreateAddsCaller) { $g.Members[$id].Add([pscustomobject]@{ systemuserid = $g.CallerId; fullname = 'the caller' }) }
            return $null
        }
        if ($rel -eq 'roles') {
            $bu = ([regex]::Match($payload.'businessunitid@odata.bind', '\((.+)\)')).Groups[1].Value
            $id = Add-Role $bu $payload.name
            foreach ($n in $g.Inject) { $g.RolePrivs[$id].Add([pscustomobject]@{ PrivilegeId = $g.InjectIds[$n]; PrivilegeName = $n; Depth = 'Global' }) }
            return $null
        }
        if ($rel -match '^roles\(([^)]+)\)/Microsoft\.Dynamics\.CRM\.AddPrivilegesRole$') {
            $rid = $Matches[1]
            foreach ($p in @($payload.Privileges)) {
                $existing = @($g.RolePrivs[$rid] | Where-Object { $_.PrivilegeId.ToString() -eq $p.PrivilegeId })
                foreach ($e in $existing) { [void]$g.RolePrivs[$rid].Remove($e) }
                $g.RolePrivs[$rid].Add([pscustomobject]@{ PrivilegeId = [guid]$p.PrivilegeId; PrivilegeName = $p.PrivilegeName; Depth = $p.Depth })
            }
            # The platform re-injects its privileges on every AddPrivilegesRole.
            foreach ($n in $g.Inject) {
                if (-not @($g.RolePrivs[$rid] | Where-Object { $_.PrivilegeId -eq $g.InjectIds[$n] })) {
                    $g.RolePrivs[$rid].Add([pscustomobject]@{ PrivilegeId = $g.InjectIds[$n]; PrivilegeName = $n; Depth = 'Global' })
                }
            }
            return $null
        }
        if ($rel -match '^roles\(([^)]+)\)/Microsoft\.Dynamics\.CRM\.RemovePrivilegeRole$') {
            $rid = $Matches[1]
            foreach ($e in @($g.RolePrivs[$rid] | Where-Object { $_.PrivilegeId.ToString() -eq $payload.Privilege.privilegeid })) { [void]$g.RolePrivs[$rid].Remove($e) }
            return $null
        }
        if ($rel -match '^teams\(([^)]+)\)/Microsoft\.Dynamics\.CRM\.RemoveMembersTeam$') {
            $tid = $Matches[1]
            foreach ($m in @($payload.Members)) { foreach ($e in @($g.Members[$tid] | Where-Object { $_.systemuserid -eq $m.systemuserid })) { [void]$g.Members[$tid].Remove($e) } }
            return $null
        }
        if ($rel -match '^teams\(([^)]+)\)/teamroles_association/\$ref$') {
            $tid = $Matches[1]
            $rid = ([regex]::Match($payload.'@odata.id', 'roles\(([^)]+)\)')).Groups[1].Value
            $role = @($g.Roles | Where-Object { $_.roleid -eq $rid })[0]
            $g.TeamRoles[$tid].Add([pscustomobject]@{ roleid = $rid; name = $role.name })
            if ($g.AfterAssociate) { & $g.AfterAssociate $rid }
            return $null
        }
        throw "Test: unexpected write $rel"
    }

    # Runs the real script in this process; returns its output text and exit code. A throw (the mode guards) propagates.
    function Invoke-Script([hashtable]$Arguments) {
        if (-not $Arguments.ContainsKey('EnvironmentUrl')) { $Arguments['EnvironmentUrl'] = $script:Url }
        $global:LASTEXITCODE = 0
        $out = & $script:Script @Arguments 6>&1 2>&1 | Out-String
        [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    function Get-RoleHeld([string]$RoleId) { @($global:PCO.RolePrivs[$RoleId] | Sort-Object PrivilegeName) }
    function Get-Teams { @($global:PCO.Teams | Where-Object { $_.name -eq $script:Cfg.teamName }) }
}

AfterAll {
    Remove-Variable -Scope Global -Name PCO, PCOTestToken -ErrorAction SilentlyContinue
}

Describe 'Deploy-RulesProductContentOwnerTeam.ps1 (in-memory Dataverse, no network)' {
    BeforeEach {
        $null = New-World
        Mock az { $global:PCOTestToken }
        Mock Invoke-RestMethod { Invoke-FakeDataverse $Method $Uri $Body }
    }

    Describe 'modes' {
        It 'refuses to run without a mode (must fire)' {
            { & $script:Script -EnvironmentUrl $script:Url } | Should -Throw '*Choose a mode*'
        }
        It 'refuses -Apply with -Verify, with the guard text the arch test pins (must fire)' {
            { & $script:Script -EnvironmentUrl $script:Url -Apply -Verify } | Should -Throw '*separate modes*'
            $script:Text | Should -Match ([regex]::Escape('if ($Apply -and $Verify) { throw'))
        }
        It 'refuses -PlanOnly or -WhatIf with another mode (must fire)' {
            { & $script:Script -EnvironmentUrl $script:Url -PlanOnly -Apply } | Should -Throw '*separate modes*'
            { & $script:Script -EnvironmentUrl $script:Url -PlanOnly -Verify } | Should -Throw '*separate modes*'
            { & $script:Script -EnvironmentUrl $script:Url -WhatIf -Apply } | Should -Throw '*separate modes*'
            { & $script:Script -EnvironmentUrl $script:Url -WhatIf -PlanOnly } | Should -Throw '*separate modes*'
        }
        It 'a refused mode combination reads and writes nothing' {
            try { & $script:Script -EnvironmentUrl $script:Url -Apply -Verify } catch { $null = $_ }
            $global:PCO.Gets.Count | Should -Be 0
            $global:PCO.Writes.Count | Should -Be 0
        }
    }

    Describe '-PlanOnly / -WhatIf on an empty environment' {
        It 'lists the team, the role, each privilege and the association, and writes nothing' {
            $r = Invoke-Script @{ PlanOnly = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match ([regex]::Escape("create the Owner team '$($script:Cfg.teamName)'"))
            $r.Out | Should -Match ([regex]::Escape("create the role '$($script:Cfg.roleName)' in the root"))
            foreach ($t in @($script:Cfg.tables)) { $r.Out | Should -Match ([regex]::Escape($t.privilegeName)) }
            $r.Out | Should -Match 'associate the root role'
            $global:PCO.Gets.Count | Should -BeGreaterThan 0 -Because 'a plan run reads the environment'
            $global:PCO.Writes.Count | Should -Be 0
            $global:PCO.Teams.Count | Should -Be 0
        }
        It '-WhatIf is the same read-only run' {
            $r = Invoke-Script @{ WhatIf = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'create the Owner team'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'on a correct environment says there is nothing to do and writes nothing' {
            $null = Use-CleanSetup
            $r = Invoke-Script @{ PlanOnly = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'Nothing to do'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'on a missing privilege lists only that privilege (not the team or role)' {
            $x = Use-CleanSetup
            $first = @($script:Cfg.tables)[0]
            $global:PCO.RolePrivs[$x.RoleId].RemoveAt(0)
            $r = Invoke-Script @{ PlanOnly = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match ([regex]::Escape("add Read at Basic to '$($script:Cfg.roleName)' (AddPrivilegesRole): $($first.privilegeName)"))
            $r.Out | Should -Not -Match 'create the Owner team'
            $r.Out | Should -Not -Match 'create the role'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'reports an owner decision as an escalation (exit 2) and writes nothing (must fire)' {
            $x = Use-CleanSetup
            $global:PCO.Members[$x.TeamId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'a person' })
            $r = Invoke-Script @{ PlanOnly = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'ESCALATION'
            $global:PCO.Writes.Count | Should -Be 0
        }
    }

    Describe '-Apply on an empty environment' {
        It 'creates the team, the role, exactly the declared privileges and the association, and reads back clean' {
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'APPLIED and read back: no drift'
            $g = $global:PCO
            $teams = Get-Teams
            $teams.Count | Should -Be 1
            $teams[0].teamtype | Should -Be 0
            $teams[0].isdefault | Should -BeFalse
            $teams[0]._businessunitid_value | Should -Be $g.RootId
            @($g.Roles | Where-Object { $_.name -eq $script:Cfg.roleName }).Count | Should -Be 1
            $role = @($g.Roles | Where-Object { $_.name -eq $script:Cfg.roleName })[0]
            $role._businessunitid_value | Should -Be $g.RootId
            # Exactly the file's Read privileges, at Basic, and nothing the platform injected.
            $held = Get-RoleHeld $role.roleid
            $held.Count | Should -Be @($script:Cfg.tables).Count
            foreach ($t in @($script:Cfg.tables)) {
                $h = @($held | Where-Object { $_.PrivilegeName -eq $t.privilegeName })
                $h.Count | Should -Be 1
                $h[0].Depth | Should -Be 'Basic'
            }
            # The root role is on the team and it is the only role; the team has no member.
            @($g.TeamRoles[$teams[0].teamid]).Count | Should -Be 1
            $g.TeamRoles[$teams[0].teamid][0].roleid | Should -Be $role.roleid
            @($g.Members[$teams[0].teamid]).Count | Should -Be 0
        }
        It 'sends the bodies the plan names (names from the file, the root bound, Owner team, Basic depth, the association as a $ref)' {
            $null = Invoke-Script @{ Apply = $true }
            $g = $global:PCO
            $teamPost = @($g.Posts | Where-Object { $_.Path -eq 'teams' })
            $teamPost.Count | Should -Be 1
            $teamPost[0].Body.name | Should -Be $script:Cfg.teamName
            $teamPost[0].Body.teamtype | Should -Be 0
            $teamPost[0].Body.'businessunitid@odata.bind' | Should -Be "/businessunits($($g.RootId))"
            $rolePost = @($g.Posts | Where-Object { $_.Path -eq 'roles' })
            $rolePost.Count | Should -Be 1
            $rolePost[0].Body.name | Should -Be $script:Cfg.roleName
            $rolePost[0].Body.'businessunitid@odata.bind' | Should -Be "/businessunits($($g.RootId))"
            $add = @($g.Posts | Where-Object { $_.Path -like 'roles(*)/Microsoft.Dynamics.CRM.AddPrivilegesRole' })
            $add.Count | Should -Be 1
            @($add[0].Body.Privileges).Count | Should -Be @($script:Cfg.tables).Count
            foreach ($p in @($add[0].Body.Privileges)) {
                $p.Depth | Should -Be 'Basic'
                $p.BusinessUnitId | Should -Be $g.RootId
                @($script:Cfg.tables).privilegeName | Should -Contain $p.PrivilegeName
            }
            $assoc = @($g.Posts | Where-Object { $_.Path -like 'teams(*)/teamroles_association/$ref' })
            $assoc.Count | Should -Be 1
            $assoc[0].Body.'@odata.id' | Should -Match '/roles\('
        }
        It 'removes the member the platform added to the team it has just created, and prints it' {
            $r = Invoke-Script @{ Apply = $true }
            $r.Out | Should -Match 'REMOVED the 1 member\(s\) the create added'
            @($global:PCO.Writes | Where-Object { $_ -like '*RemoveMembersTeam' }).Count | Should -Be 1
        }
        It 'removes and prints the privileges the platform injected, never one inside the file' {
            $r = Invoke-Script @{ Apply = $true }
            $r.Out | Should -Match 'injected by the platform'
            foreach ($n in $global:PCO.Inject) { $r.Out | Should -Match $n }
            $removed = @($global:PCO.Posts | Where-Object { $_.Path -like 'roles(*)/Microsoft.Dynamics.CRM.RemovePrivilegeRole' })
            $removed.Count | Should -Be $global:PCO.Inject.Count
            $wantedIds = @($script:Cfg.tables | ForEach-Object { (Get-ReadPriv $_.logicalName).PrivilegeId.ToString() })
            foreach ($x in $removed) { $wantedIds | Should -Not -Contain $x.Body.Privilege.privilegeid }
        }
        It 'a second run writes nothing and exits 0 (idempotent)' {
            (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
            $global:PCO.Writes.Clear(); $global:PCO.Posts.Clear()
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'Nothing to do'
            $global:PCO.Writes.Count | Should -Be 0
            (Get-Teams).Count | Should -Be 1
        }
        It 'reads every page: a privilege, a role or a team on a later page is still seen' {
            $x = Use-CleanSetup
            $global:PCO.PageSize = 1
            $global:PCO.Members[$x.TeamId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'one' })
            $global:PCO.Members[$x.TeamId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'two' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match '2 member\(s\)'
        }
    }

    Describe '-Apply creates only what is missing' {
        It 'team and role present, one privilege missing: adds only that privilege and strips what the platform re-injects' {
            $x = Use-CleanSetup
            $global:PCO.RolePrivs[$x.RoleId].RemoveAt(0)
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            @($global:PCO.Posts | Where-Object { $_.Path -eq 'teams' -or $_.Path -eq 'roles' }).Count | Should -Be 0
            $add = @($global:PCO.Posts | Where-Object { $_.Path -like '*AddPrivilegesRole' })
            $add.Count | Should -Be 1
            @($add[0].Body.Privileges).Count | Should -Be 1
            (Get-RoleHeld $x.RoleId).Count | Should -Be @($script:Cfg.tables).Count -Because 'the re-injected platform privileges came off again'
            @($global:PCO.Posts | Where-Object { $_.Path -like '*RemoveMembersTeam' }).Count | Should -Be 0 -Because 'the team was not created by this run'
        }
        It 'a declared privilege at the wrong depth is taken off and added again at Basic' {
            $x = Use-CleanSetup
            $first = $global:PCO.RolePrivs[$x.RoleId][0]
            $global:PCO.RolePrivs[$x.RoleId][0] = [pscustomobject]@{ PrivilegeId = $first.PrivilegeId; PrivilegeName = $first.PrivilegeName; Depth = 'Local' }
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            @(Get-RoleHeld $x.RoleId | Where-Object { $_.PrivilegeName -eq $first.PrivilegeName })[0].Depth | Should -Be 'Basic'
            (Get-RoleHeld $x.RoleId).Count | Should -Be @($script:Cfg.tables).Count
        }
        It 'team present, role missing: creates the role, the privileges and the association only' {
            $teamId = Add-Team $global:PCO.RootId
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            @($global:PCO.Posts | Where-Object { $_.Path -eq 'teams' }).Count | Should -Be 0
            @($global:PCO.Posts | Where-Object { $_.Path -eq 'roles' }).Count | Should -Be 1
            @($global:PCO.TeamRoles[$teamId]).Count | Should -Be 1
        }
        It 'role present and correct, team missing: creates the team and the association only' {
            $role = Add-Role $global:PCO.RootId
            foreach ($t in @($script:Cfg.tables)) { $global:PCO.RolePrivs[$role].Add((New-Held (Get-ReadPriv $t.logicalName) 'Basic')) }
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            @($global:PCO.Posts | Where-Object { $_.Path -eq 'roles' }).Count | Should -Be 0
            @($global:PCO.Posts | Where-Object { $_.Path -like '*AddPrivilegesRole' }).Count | Should -Be 0
            @($global:PCO.Posts | Where-Object { $_.Path -like '*teamroles_association*' }).Count | Should -Be 1
            (Get-Teams).Count | Should -Be 1
        }
        It 'leaves the role copies in the child units alone' {
            $null = Use-CleanSetup
            $null = Add-Role $global:PCO.ChildId
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 0
            $global:PCO.Writes.Count | Should -Be 0
        }
    }

    Describe '-Verify' {
        It 'passes on a correct environment and writes nothing' {
            $null = Use-CleanSetup
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'VERIFY PASS'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'fails on an empty environment, naming the team and the role (must fire)' {
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'TEAM MISSING'
            $r.Out | Should -Match 'ROLE MISSING'
        }
        It 'fails on an extra privilege (must fire)' {
            $x = Use-CleanSetup
            $global:PCO.RolePrivs[$x.RoleId].Add([pscustomobject]@{ PrivilegeId = [guid]::NewGuid(); PrivilegeName = 'prvReadAccount'; Depth = 'Basic' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'PRIVILEGE OUTSIDE THE FILE.*prvReadAccount'
        }
        It 'fails on a wrong depth (must fire)' {
            $x = Use-CleanSetup
            $first = $global:PCO.RolePrivs[$x.RoleId][0]
            $global:PCO.RolePrivs[$x.RoleId][0] = [pscustomobject]@{ PrivilegeId = $first.PrivilegeId; PrivilegeName = $first.PrivilegeName; Depth = 'Deep' }
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'PRIVILEGE DEPTH.*at Deep, expected Basic'
        }
        It 'fails on a missing privilege (must fire)' {
            $x = Use-CleanSetup
            $global:PCO.RolePrivs[$x.RoleId].RemoveAt(0)
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'PRIVILEGE MISSING'
        }
        It 'fails when a member is present (must fire)' {
            $x = Use-CleanSetup
            $global:PCO.Members[$x.TeamId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'a person' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'TEAM MEMBERS'
        }
        It 'fails when the team holds another role (must fire)' {
            $x = Use-CleanSetup
            $other = Add-Role $global:PCO.RootId 'Some Other Role'
            $global:PCO.TeamRoles[$x.TeamId].Add([pscustomobject]@{ roleid = $other; name = 'Some Other Role' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'TEAM ROLE.*Some Other Role'
        }
        It 'fails when the root role is not on the team (must fire)' {
            $x = Use-CleanSetup
            $global:PCO.TeamRoles[$x.TeamId].Clear()
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'ROLE NOT ASSIGNED'
        }
        It 'fails on a team that is not an Owner team, or is a default team (must fire)' {
            $x = Use-CleanSetup
            $global:PCO.Teams[0].teamtype = 1
            $global:PCO.Teams[0].isdefault = $true
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'TEAM TYPE'
            $r.Out | Should -Match 'TEAM DEFAULT'
        }
        It 'fails on a team of that name in another unit (must fire)' {
            $null = Use-CleanSetup
            $null = Add-Team $global:PCO.ChildId
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'TEAM PLACE'
            $r.Out | Should -Match 'TEAM DUPLICATE'
        }
        It 'says a read failed, rather than passing, when a read fails (must fire)' {
            $null = Use-CleanSetup
            $global:PCO.FailGet = '^roles\?'
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'FAILED \(fail closed'
            $r.Out | Should -Not -Match 'VERIFY PASS'
        }
    }

    # review K1 (uac-r2 pass 2): who holds the root role and every business-unit copy of it. Zero users across all copies; this team is
    # the only team holding any copy. Both -Verify and the read-back after -Apply read it.
    Describe 'role assignments: no user and no other team holds the root role or a business-unit copy' {
        It 'MUST NOT FIRE: a clean setup with an unassigned copy in a child unit passes, prints what it read, and writes nothing' {
            $x = Use-CleanSetup
            $null = Add-Role $global:PCO.ChildId -ParentRootRoleId $x.RoleId
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'VERIFY PASS'
            $r.Out | Should -Match 'Assignments : root role and 1 business-unit copy\(ies\): users=0, teams=1'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'MUST FIRE: a user holds the root role' {
            $x = Use-CleanSetup
            $user = [guid]::NewGuid()
            $global:PCO.RoleUsers[$x.RoleId].Add([pscustomobject]@{ systemuserid = $user; fullname = 'an admin' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "ROLE HELD BY USER: $user holds the root role"
            $r.Out | Should -Not -MatchExactly 'an admin' -Because 'a holder of the role is named by its id only'
            $r.Out | Should -Not -Match 'VERIFY PASS'
        }
        It 'MUST FIRE: a user holds a business-unit copy of the role' {
            $x = Use-CleanSetup
            $copy = Add-Role $global:PCO.ChildId -ParentRootRoleId $x.RoleId
            $user = [guid]::NewGuid()
            $global:PCO.RoleUsers[$copy].Add([pscustomobject]@{ systemuserid = $user; fullname = 'a unit user' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "ROLE HELD BY USER: $user holds a copy in business unit"
            $r.Out | Should -Not -MatchExactly 'a unit user' -Because 'a holder of the role is named by its id only'
        }
        It 'MUST FIRE: a second team holds a business-unit copy of the role' {
            $x = Use-CleanSetup
            $copy = Add-Role $global:PCO.ChildId -ParentRootRoleId $x.RoleId
            $other = Add-Team $global:PCO.ChildId 'Some Other Team'
            $global:PCO.TeamRoles[$other].Add([pscustomobject]@{ roleid = $copy; name = $script:Cfg.roleName })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "ROLE HELD BY OTHER TEAM: team '$other' holds a copy in business unit"
            $r.Out | Should -Not -MatchExactly 'Some Other Team' -Because 'a holder of the role is named by its id only'
        }
        It 'MUST FIRE: a second team holds the root role itself' {
            $x = Use-CleanSetup
            $other = Add-Team $global:PCO.RootId 'Some Other Team'
            $global:PCO.TeamRoles[$other].Add([pscustomobject]@{ roleid = $x.RoleId; name = $script:Cfg.roleName })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "ROLE HELD BY OTHER TEAM: team '$other' holds the root role"
            $r.Out | Should -Not -MatchExactly 'Some Other Team' -Because 'a holder of the role is named by its id only'
        }
        It 'MUST FIRE: -Apply refuses (exit 2, no write) while a user holds the role, and does not remove the user' {
            $x = Use-CleanSetup
            $global:PCO.RolePrivs[$x.RoleId].RemoveAt(0)
            $global:PCO.RoleUsers[$x.RoleId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'an admin' })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'ROLE HELD BY USER'
            $global:PCO.Writes.Count | Should -Be 0
            @($global:PCO.RoleUsers[$x.RoleId]).Count | Should -Be 1
        }
        It 'MUST FIRE: the read-back after -Apply catches a user who gains the role during the run' {
            $global:PCO.LateUser = [guid]::NewGuid()
            $global:PCO.AfterAssociate = { param($rid) $global:PCO.RoleUsers[$rid].Add([pscustomobject]@{ systemuserid = $global:PCO.LateUser; fullname = 'a late admin' }) }
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "ROLE HELD BY USER: $($global:PCO.LateUser) holds"
            $r.Out | Should -Not -MatchExactly 'a late admin' -Because 'a holder of the role is named by its id only'
            $r.Out | Should -Match 'Read-back still shows'
        }
        It 'fails closed when an assignment read fails' {
            $null = Use-CleanSetup
            $global:PCO.FailGet = 'systemuserroles_association'
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'FAILED \(fail closed'
            $r.Out | Should -Not -Match 'VERIFY PASS'
        }
        It 'reads every copy and every page: a user on a later page of a copy is still seen' {
            $x = Use-CleanSetup
            $global:PCO.PageSize = 1
            $null = Add-Role $global:PCO.ChildId -ParentRootRoleId $x.RoleId
            $copy = Add-Role $global:PCO.ChildId -ParentRootRoleId $x.RoleId
            $global:PCO.RoleUsers[$copy].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'first' })
            $second = [guid]::NewGuid()
            $global:PCO.RoleUsers[$copy].Add([pscustomobject]@{ systemuserid = $second; fullname = 'second' })
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "ROLE HELD BY USER: $second holds"
        }
    }

    # review K2 (uac-r2 pass 2): a run stopped after the role was created but before the injected-privilege strip. The role is put on
    # the team LAST, so the role is on nobody (no exposure); every later run refuses (exit 2) until an administrator takes the
    # injected privileges off by hand. The hand-off note's recovery steps are exactly this sequence.
    Describe 'interrupted run: role created, injected privileges not yet stripped (recovery documented in the hand-off note)' {
        It 'the stranded state is refused by -Apply (exit 2, no write) and failed by -Verify, with the injected privileges named; recovery by hand then -Apply completes' {
            $g = $global:PCO
            $teamId = Add-Team $g.RootId
            $roleId = Add-Role $g.RootId
            foreach ($n in $g.Inject) { $g.RolePrivs[$roleId].Add([pscustomobject]@{ PrivilegeId = $g.InjectIds[$n]; PrivilegeName = $n; Depth = 'Global' }) }
            foreach ($t in @($script:Cfg.tables)) { $g.RolePrivs[$roleId].Add((New-Held (Get-ReadPriv $t.logicalName) 'Basic')) }
            # Stopped before the association: the role is on no team and no user.
            $g.TeamRoles[$teamId].Count | Should -Be 0

            $verify = Invoke-Script @{ Verify = $true }
            $verify.Exit | Should -Be 1
            foreach ($n in $g.Inject) { $verify.Out | Should -Match "PRIVILEGE OUTSIDE THE FILE.*$n" }
            $verify.Out | Should -Match 'ROLE NOT ASSIGNED'

            $apply = Invoke-Script @{ Apply = $true }
            $apply.Exit | Should -Be 2
            $apply.Out | Should -Match 'ESCALATION'
            $g.Writes.Count | Should -Be 0

            # The administrator's hand recovery: take the listed privileges off the role.
            foreach ($n in $g.Inject) { foreach ($e in @($g.RolePrivs[$roleId] | Where-Object { $_.PrivilegeName -eq $n })) { [void]$g.RolePrivs[$roleId].Remove($e) } }
            $done = Invoke-Script @{ Apply = $true }
            $done.Exit | Should -Be 0 -Because $done.Out
            $g.TeamRoles[$teamId].Count | Should -Be 1
            (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
        }
    }

    Describe '-Apply refuses an owner decision: exit 2, no write (must fire)' {
        It 'a member on the team (never removed)' {
            $x = Use-CleanSetup
            $global:PCO.Members[$x.TeamId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'a person' })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'ESCALATION'
            $r.Out | Should -Match 'TEAM MEMBERS'
            $global:PCO.Writes.Count | Should -Be 0
            @($global:PCO.Members[$x.TeamId]).Count | Should -Be 1
        }
        It 'a member on a team that also lacks the role: still no write, so the missing role is not created either' {
            $teamId = Add-Team $global:PCO.RootId
            $global:PCO.Members[$teamId].Add([pscustomobject]@{ systemuserid = [guid]::NewGuid(); fullname = 'a person' })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'the team sitting in a non-root unit' {
            $null = Add-Team $global:PCO.ChildId
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'TEAM PLACE'
            $global:PCO.Writes.Count | Should -Be 0
            (Get-Teams).Count | Should -Be 1 -Because 'no second team was created'
        }
        It 'a duplicate team in the root' {
            $null = Use-CleanSetup
            $null = Add-Team $global:PCO.RootId
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'TEAM DUPLICATE'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'an extra privilege on the role (never removed)' {
            $x = Use-CleanSetup
            $global:PCO.RolePrivs[$x.RoleId].Add([pscustomobject]@{ PrivilegeId = [guid]::NewGuid(); PrivilegeName = 'prvReadAccount'; Depth = 'Basic' })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'PRIVILEGE OUTSIDE THE FILE'
            $global:PCO.Writes.Count | Should -Be 0
            @($global:PCO.RolePrivs[$x.RoleId] | Where-Object { $_.PrivilegeName -eq 'prvReadAccount' }).Count | Should -Be 1
        }
        It 'an extra privilege plus a missing one: the missing one is not added either' {
            $x = Use-CleanSetup
            $global:PCO.RolePrivs[$x.RoleId].RemoveAt(0)
            $global:PCO.RolePrivs[$x.RoleId].Add([pscustomobject]@{ PrivilegeId = [guid]::NewGuid(); PrivilegeName = 'prvReadAccount'; Depth = 'Basic' })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'another role on the team' {
            $x = Use-CleanSetup
            $other = Add-Role $global:PCO.RootId 'Some Other Role'
            $global:PCO.TeamRoles[$x.TeamId].Add([pscustomobject]@{ roleid = $other; name = 'Some Other Role' })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'TEAM ROLE'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'a team that is not an Owner team, and a default team' {
            $null = Use-CleanSetup
            $global:PCO.Teams[0].teamtype = 1
            (Invoke-Script @{ Apply = $true }).Exit | Should -Be 2
            $global:PCO.Teams[0].teamtype = 0
            $global:PCO.Teams[0].isdefault = $true
            (Invoke-Script @{ Apply = $true }).Exit | Should -Be 2
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'two roles of the name in the root' {
            $null = Use-CleanSetup
            $null = Add-Role $global:PCO.RootId
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'ROLE DUPLICATE'
            $global:PCO.Writes.Count | Should -Be 0
        }
    }

    Describe 'fail closed: exit 1, no write' {
        It 'two root business units (in -Apply, -Verify and -PlanOnly)' {
            $global:PCO.Units.Add([pscustomobject]@{ businessunitid = $global:PCO.Root2Id; name = 'Second root'; _parentbusinessunitid_value = $null })
            foreach ($mode in 'Apply', 'Verify', 'PlanOnly') {
                $r = Invoke-Script @{ $mode = $true }
                $r.Exit | Should -Be 1 -Because $mode
                $r.Out | Should -Match 'exactly one root business unit'
            }
            $global:PCO.Writes.Count | Should -Be 0
            $global:PCO.Teams.Count | Should -Be 0
        }
        It 'no root business unit' {
            $global:PCO.Units.Clear()
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 1
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'a privilege name the metadata does not confirm' {
            $global:PCO.Meta[@($script:Cfg.tables)[0].logicalName] = @([pscustomobject]@{ PrivilegeType = 'Read'; Name = 'prvReadSomethingElse'; PrivilegeId = [guid]::NewGuid() })
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'metadata names its Read privilege'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'a table without exactly one Read privilege in metadata' {
            $global:PCO.Meta[@($script:Cfg.tables)[0].logicalName] = @()
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'expected one Read privilege'
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'a read that fails halfway through -Apply stops it with exit 1 and nothing written' {
            $global:PCO.FailGet = '^teams\?'
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 1
            $global:PCO.Writes.Count | Should -Be 0
        }
        It 'no token: stops before any Dataverse call' {
            Mock az { $null }
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'No Dataverse token'
            $global:PCO.Gets.Count | Should -Be 0
        }
    }

    Describe 'the definition is read from the config, not copied' {
        It 'the config is the one source: this script holds none of its values' {
            $script:Text | Should -Not -Match ([regex]::Escape($script:Cfg.teamName))
            $script:Text | Should -Not -Match ([regex]::Escape($script:Cfg.roleName))
            foreach ($t in @($script:Cfg.tables)) {
                $script:Text | Should -Not -Match ([regex]::Escape($t.privilegeName))
                $script:Text | Should -Not -Match ([regex]::Escape($t.logicalName))
            }
        }
        It 'a different config file changes the names the script uses (it reads the file it is given)' {
            $dir = Join-Path ([IO.Path]::GetTempPath()) ("pco-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            try {
                $c = Get-Content -LiteralPath $script:ConfigFile -Raw | ConvertFrom-Json
                $c.teamName = 'Test Owners Alpha'
                $c.roleName = 'Test Owner Role Alpha'
                $path = Join-Path $dir 'alt.json'
                $c | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding UTF8
                $r = Invoke-Script @{ Apply = $true; ConfigPath = $path }
                $r.Exit | Should -Be 0 -Because $r.Out
                @($global:PCO.Teams | Where-Object { $_.name -eq 'Test Owners Alpha' }).Count | Should -Be 1
                @($global:PCO.Roles | Where-Object { $_.name -eq 'Test Owner Role Alpha' }).Count | Should -Be 1
                @($global:PCO.Teams | Where-Object { $_.name -eq $script:Cfg.teamName }).Count | Should -Be 0
            }
            finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
        }
        It 'refuses a config it does not support, before any call (depth, access, business unit, members, duplicates, no tables)' {
            $dir = Join-Path ([IO.Path]::GetTempPath()) ("pco-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            try {
                $cases = @(
                    @{ Name = 'depth'; Edit = { param($c) $c.depth = 'Deep' }; Match = "depth 'Deep'" }
                    @{ Name = 'access'; Edit = { param($c) $c.access = 'Write' }; Match = "access 'Write'" }
                    @{ Name = 'unit'; Edit = { param($c) $c.businessUnit = 'customer' }; Match = "business unit 'customer'" }
                    @{ Name = 'members'; Edit = { param($c) $c | Add-Member -NotePropertyName members -NotePropertyValue @('x') }; Match = "names 'members'" }
                    @{ Name = 'dupe'; Edit = { param($c) $c.tables = @($c.tables[0], $c.tables[0]) }; Match = 'twice' }
                    @{ Name = 'none'; Edit = { param($c) $c.tables = @() }; Match = 'lists no tables' }
                    @{ Name = 'team'; Edit = { param($c) $c.teamName = '' }; Match = "no 'teamName'" }
                )
                foreach ($case in $cases) {
                    $c = Get-Content -LiteralPath $script:ConfigFile -Raw | ConvertFrom-Json
                    & $case.Edit $c
                    $path = Join-Path $dir "$($case.Name).json"
                    $c | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding UTF8
                    $r = Invoke-Script @{ Apply = $true; ConfigPath = $path }
                    $r.Exit | Should -Be 1 -Because $case.Name
                    $r.Out | Should -Match ([regex]::Escape($case.Match)) -Because $case.Name
                }
                $global:PCO.Gets.Count | Should -Be 0
                $global:PCO.Writes.Count | Should -Be 0
                $missing = Invoke-Script @{ Apply = $true; ConfigPath = (Join-Path $dir 'nope.json') }
                $missing.Exit | Should -Be 1
                $missing.Out | Should -Match 'Config not found'
            }
            finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
        }
        It 'the shipped config is one this script accepts (Read, Basic, root)' {
            $script:Cfg.access | Should -Be 'Read'
            $script:Cfg.depth | Should -Be 'Basic'
            $script:Cfg.businessUnit | Should -Be 'root'
            (Invoke-Script @{ Verify = $true }).Out | Should -Not -Match 'Unsupported|Config not found'
        }
    }

    Describe 'the token and the writes' {
        It 'never prints the token (every mode, including a failing run)' {
            foreach ($mode in 'PlanOnly', 'Verify', 'Apply') {
                $r = Invoke-Script @{ $mode = $true }
                $r.Out | Should -Not -Match ([regex]::Escape($script:Token)) -Because $mode
            }
            $global:PCO.FailGet = '^businessunits\?'
            (Invoke-Script @{ Apply = $true }).Out | Should -Not -Match ([regex]::Escape($script:Token))
        }
        It 'asks az for the environment token, with the operator identity' {
            $null = Invoke-Script @{ Verify = $true }
            Should -Invoke az -Times 1 -ParameterFilter { ($args -join ' ') -match 'account get-access-token --resource https://example\.crm\.dynamics\.com' }
        }
        It 'script text prints no token and holds no secret' {
            $script:Text | Should -Not -Match '(?i)Write-Host[^\r\n]*(token|bearer)'
            $script:Text | Should -Not -Match '(?i)client_?secret|password|apikey|accountkey|SharedAccessKey'
        }
        It 'removes only what a run itself added (script text: no member or privilege removal outside the two guarded steps)' {
            # One RemoveMembersTeam (after the create), RemovePrivilegeRole for the depth fix and the injected strip; no delete, no PATCH.
            @([regex]::Matches($script:Text, 'RemoveMembersTeam')).Count | Should -Be 1
            $script:Text | Should -Not -Match "-Method\s+'?(PUT|PATCH|DELETE)"
            $script:Text | Should -Not -Match 'Invoke-DvDelete|DeleteOptionValue|DisassociateRequest'
        }
        It 'the defaults: dev environment URL, then DATAVERSE_URL' {
            $script:Text | Should -Match ([regex]::Escape("if (`$env:DATAVERSE_URL) { `$env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }"))
        }
    }
}
