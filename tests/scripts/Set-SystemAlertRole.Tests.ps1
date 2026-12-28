# Pester 5.7.1 (6.x does not load the containers here). Run: Invoke-Pester tests/scripts/Set-SystemAlertRole.Tests.ps1
# admin-monitoring-list-r1 task 004: scripts/Set-SystemAlertRole.ps1 over a mocked Dataverse. Pins: a dry run writes nothing; -Apply
# creates the role with the id of its file and adds only the missing rights, first the new role and then the application's; it refuses
# (exit 2, no write) on a missing table, a namesake or a right outside the set; it stops after a failed first step; no write ever
# gives a role to anyone or removes a right.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $script:RepoRoot 'scripts' 'Set-SystemAlertRole.ps1'
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }
    $global:SarTest_Dev = 'https://spaarkedev1.crm.dynamics.com'
    $global:SarTest_Unit = '00000000-0000-4000-8000-000000000001'
    $global:SarTest_NewId = '615fe5ba-9ce5-48d9-a460-1c28f54c11d0'
    $global:SarTest_AppId = '00000000-0000-4000-8000-0000000000a1'
    $global:SarTest_AppCopy = '00000000-0000-4000-8000-0000000000a2'
    $global:SarTest_NewCopy = '00000000-0000-4000-8000-0000000000b2'
    $global:SarTest_Five = 'prvAppendsprk_systemalert', 'prvAppendToUser', 'prvReadsprk_systemalert', 'prvReadUser', 'prvWritesprk_systemalert'
    $global:SarTest_Four = 'prvAppendsprk_systemalert', 'prvCreatesprk_systemalert', 'prvReadsprk_systemalert', 'prvWritesprk_systemalert'

    function Invoke-Script([switch]$Apply, [switch]$Verify, [string]$Url = $global:SarTest_Dev) {
        $output = & $script:Script -EnvironmentUrl $Url -Apply:$Apply -Verify:$Verify 6>&1 2>&1 | Out-String
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
    }
    function global:SarTest_Right([string]$Name, [string]$Depth = 'Global') { [pscustomobject]@{ PrivilegeName = $Name; Depth = $Depth } }
    function Get-ScriptListValue([string]$Path, [string]$Name) {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$null)
        $a = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq $Name }, $true))
        $a.Count | Should -Be 1
        @($a[0].Right.Expression.SafeGetValue())
    }
    # Both roles as they should be after a run.
    function Set-Done {
        foreach ($id in $global:SarTest_NewId, $global:SarTest_NewCopy) { $global:SarTest_Roles[$id] = @{ Name = 'Spaarke System Alert Administrator'; Held = @($global:SarTest_Five | ForEach-Object { SarTest_Right $_ }) } }
        $global:SarTest_InSolution = $true
        foreach ($id in $global:SarTest_AppId, $global:SarTest_AppCopy) { $global:SarTest_Roles[$id].Held += @($global:SarTest_Four | ForEach-Object { SarTest_Right $_ }) }
    }
}

AfterAll {
    Remove-Variable -Scope Global -Name 'SarTest_*' -ErrorAction SilentlyContinue
    Remove-Item function:global:SarTest_Right -ErrorAction SilentlyContinue
}

Describe 'Set-SystemAlertRole.ps1 (mocked Dataverse)' {
    BeforeEach {
        $global:LASTEXITCODE = 0
        $global:SarTest_TableExists = $true
        $global:SarTest_InSolution = $false
        $global:SarTest_AddWorks = $true
        $global:SarTest_AddLoses = $null
        $global:SarTest_ChildUnits = 1
        $global:SarTest_Writes = [System.Collections.Generic.List[string]]::new()
        # The application's role and its business-unit copy, with rights that must stay.
        $global:SarTest_Roles = @{}
        foreach ($id in $global:SarTest_AppId, $global:SarTest_AppCopy) {
            $global:SarTest_Roles[$id] = @{ Name = 'Spaarke Ontology Service'; Held = @((SarTest_Right 'prvReadAccount'), (SarTest_Right 'prvAppendToUser')) }
        }
        Mock az { 'test-token' }
        Mock Start-Sleep { }
        Mock Invoke-RestMethod {
            $u = [uri]::UnescapeDataString([string]$Uri)
            if ($Method -eq 'Post') {
                $json = [Text.Encoding]::UTF8.GetString($Body) | ConvertFrom-Json
                if ($u -match '/roles$') {
                    $global:SarTest_Writes.Add("create $($json.roleid)")
                    foreach ($id in $json.roleid, $global:SarTest_NewCopy) { $global:SarTest_Roles[$id] = @{ Name = $json.name; Held = @(SarTest_Right 'prvReadSdkMessage') } }
                    $global:SarTest_InSolution = $Headers['MSCRM.SolutionUniqueName'] -eq 'SpaarkeMaster'
                    return $null
                }
                if ($u -match '/roles\(([^)]+)\)/Microsoft\.Dynamics\.CRM\.AddPrivilegesRole$') {
                    $id = $Matches[1]
                    $global:SarTest_Writes.Add("add $id $(@($json.Privileges.PrivilegeName | Sort-Object) -join ',')")
                    if ($global:SarTest_AddWorks) {
                        foreach ($target in @($id) + @(if ($id -eq $global:SarTest_AppId) { $global:SarTest_AppCopy } else { $global:SarTest_NewCopy })) {
                            $global:SarTest_Roles[$target].Held = @($global:SarTest_Roles[$target].Held | Where-Object PrivilegeName -NE $global:SarTest_AddLoses) +
                            @($json.Privileges | ForEach-Object { SarTest_Right $_.PrivilegeName $_.Depth })
                        }
                    }
                    return $null
                }
                if ($u -match '/AddSolutionComponent$') { $global:SarTest_Writes.Add("solution $($json.ComponentId)"); $global:SarTest_InSolution = $true; return $null }
                throw "Test: unexpected write ($u)."
            }
            if ($Method -ne 'Get') { throw "Test: unexpected write ($Method $u)." }
            if ($u -match '/businessunits\?.* ne null') { return @{ value = @(1..$global:SarTest_ChildUnits | ForEach-Object { [pscustomobject]@{ businessunitid = [guid]::NewGuid().ToString() } }) } }
            if ($u -match '/businessunits\?') { return @{ value = @([pscustomobject]@{ businessunitid = $global:SarTest_Unit }) } }
            if ($u -match '/solutions\?') { return @{ value = @([pscustomobject]@{ solutionid = $global:SarTest_Unit; ismanaged = $false }) } }
            if ($u -match '/solutioncomponents\?') {
                return [pscustomobject]@{ value = @(if ($global:SarTest_InSolution) { [pscustomobject]@{ objectid = $global:SarTest_NewId; componenttype = 20; rootcomponentbehavior = $null } }) }
            }
            if ($u -match "/privileges\?.*name eq '([^']+)'") {
                $name = $Matches[1]
                if ($name -like '*sprk_systemalert' -and -not $global:SarTest_TableExists) { return @{ value = @() } }
                return @{ value = @([pscustomobject]@{ privilegeid = [guid]::NewGuid().ToString(); name = $name; canbeglobal = $true }) }
            }
            if ($u -match 'RetrieveRolePrivilegesRole.*@p=([0-9a-f-]+)$') { return @{ RolePrivileges = @($global:SarTest_Roles[$Matches[1]].Held) } }
            if ($u -match '/roles\?.*_parentrootroleid_value eq ([0-9a-f-]+)') {
                return @{ value = @([pscustomobject]@{ roleid = $(if ($Matches[1] -eq $global:SarTest_AppId) { $global:SarTest_AppCopy } else { $global:SarTest_NewCopy }) }) }
            }
            if ($u -match "/roles\?.*name eq '([^']+)'") {
                $name = $Matches[1]
                return @{ value = @($global:SarTest_Roles.GetEnumerator() | Where-Object { $_.Key -notin $global:SarTest_AppCopy, $global:SarTest_NewCopy -and ($_.Value.Name -eq $name -or ($u -match 'roleid eq' -and $_.Key -eq $global:SarTest_NewId)) } |
                        ForEach-Object { [pscustomobject]@{ roleid = $_.Key; name = $_.Value.Name } })
                }
            }
            throw "Test: unexpected read $u"
        }
    }

    It 'dry run: names the role and the nine rights to add, and writes nothing' {
        $r = Invoke-Script
        $r.ExitCode | Should -Be 0
        ([regex]::Matches($r.Output, 'add prv\w+ at Global')).Count | Should -Be 9
        $global:SarTest_Writes.Count | Should -Be 0
    }

    It 'dry run before the table exists: shows the plan and says that the table comes first' {
        $global:SarTest_TableExists = $false
        $r = Invoke-Script
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'BLOCKS -Apply: .*Create the table first'
    }

    It '-Apply: the new role first, then only the four rights on the application''s role; a second run writes nothing' {
        $r = Invoke-Script -Apply
        $r.ExitCode | Should -Be 0 -Because $r.Output
        $global:SarTest_Writes | Should -Be @(
            "create $global:SarTest_NewId", "add $global:SarTest_NewId $($global:SarTest_Five -join ',')", "add $global:SarTest_AppId $($global:SarTest_Four -join ',')")
        (Invoke-Script -Verify).ExitCode | Should -Be 0

        $global:SarTest_Writes.Clear()
        (Invoke-Script -Apply).ExitCode | Should -Be 0
        $global:SarTest_Writes.Count | Should -Be 0
    }

    It '-Apply refuses and writes nothing: <Case>' -ForEach @(
        @{ Case = 'the table does not exist'; Arrange = { $global:SarTest_TableExists = $false } }
        @{ Case = 'a namesake with another id'; Arrange = { $global:SarTest_Roles['00000000-0000-4000-8000-0000000000f1'] = @{ Name = 'Spaarke System Alert Administrator'; Held = @() } } }
        @{ Case = 'the id under another name'; Arrange = { $global:SarTest_Roles[$global:SarTest_NewId] = @{ Name = 'Another role'; Held = @() } } }
        @{ Case = 'the new role holds a right outside its five'; Arrange = { Set-Done; $global:SarTest_Roles[$global:SarTest_NewId].Held += SarTest_Right 'prvDeletesprk_systemalert' } }
        @{ Case = 'a right at another depth'; Arrange = { $global:SarTest_Roles[$global:SarTest_AppId].Held += SarTest_Right 'prvReadsprk_systemalert' 'Basic' } }
        @{ Case = 'no application role'; Arrange = { $global:SarTest_Roles.Remove($global:SarTest_AppId) } }
    ) {
        . $Arrange
        $r = Invoke-Script -Apply
        $r.ExitCode | Should -Be 2 -Because $r.Output
        $global:SarTest_Writes.Count | Should -Be 0
    }

    It '-Apply stops after a failed first step: the application''s role is not touched' {
        $global:SarTest_AddWorks = $false
        $r = Invoke-Script -Apply
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'STOPPED at step 1'
        @($global:SarTest_Writes | Where-Object { $_ -like "add $global:SarTest_AppId*" }).Count | Should -Be 0
    }

    It '-Apply fails when the application''s role lost a right it held before' {
        $global:SarTest_AddLoses = 'prvReadAccount'
        $r = Invoke-Script -Apply
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'does not hold prvReadAccount'
    }

    It '-Apply on another environment than dev is refused before any call' {
        { & $script:Script -EnvironmentUrl 'https://example.crm.dynamics.com' -Apply } | Should -Throw '*dev environment only*'
        Should -Invoke Invoke-RestMethod -Times 0 -Exactly
    }

    It '-Verify passes on the finished state, platform rights included' {
        Set-Done
        $global:SarTest_Roles[$global:SarTest_NewId].Held += SarTest_Right 'prvReadSdkMessage'
        (Invoke-Script -Verify).ExitCode | Should -Be 0
        $global:SarTest_Writes.Count | Should -Be 0
    }

    It '-Verify fails and names the gap: <Case>' -ForEach @(
        @{ Case = 'extra right'; Arrange = { $global:SarTest_Roles[$global:SarTest_NewId].Held += SarTest_Right 'prvDeletesprk_systemalert' }; Text = 'prvDeletesprk_systemalert at Global, outside its set' }
        @{ Case = 'missing right'; Arrange = { $global:SarTest_Roles[$global:SarTest_NewId].Held = @($global:SarTest_Roles[$global:SarTest_NewId].Held | Select-Object -Skip 1) }; Text = 'does not hold prvAppendsprk_systemalert' }
        @{ Case = 'business-unit copy behind'; Arrange = { $global:SarTest_Roles[$global:SarTest_AppCopy].Held = @() }; Text = 'business-unit copy' }
        @{ Case = 'a business unit without its copy'; Arrange = { $global:SarTest_ChildUnits = 2 }; Text = '1 business-unit copies, 2 business units below the root' }
        @{ Case = 'not in the solution'; Arrange = { $global:SarTest_InSolution = $false }; Text = 'is not in SpaarkeMaster' }
    ) {
        Set-Done
        . $Arrange
        $r = Invoke-Script -Verify
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match ([regex]::Escape($Text))
    }

    It 'the platform list equals the one of the decision-record reader script' {
        $other = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'Set-BffDecisionRecordReaderRole.ps1'
        Get-ScriptListValue $script:Script '$PlatformAdded' | Should -Be (Get-ScriptListValue $other '$PlatformAdded')
    }
}
