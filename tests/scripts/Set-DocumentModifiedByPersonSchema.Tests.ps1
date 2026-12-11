# Pester 5. Run: Invoke-Pester tests/scripts/Set-DocumentModifiedByPersonSchema.Tests.ps1
# GitHub #3677, "Modified by" half (owner decision 2026-12-07): scripts/Set-DocumentModifiedByPersonSchema.ps1 adds the informational
# lookup sprk_document.sprk_modifiedbyperson (-> systemuser). It is NOT field-secured: -Verify must FAIL if it is, the script creates
# no field security profile, and a dry run writes nothing.
#
# The script talks to a live environment on load, so it is never run against one here. Its relationship-name functions are read out
# of its own AST, and a whole run is made against a simulated Dataverse (az and Invoke-RestMethod shadowed; nothing leaves the
# process, every write is recorded and not performed) -- the code under test is the shipped script, not a copy.

BeforeAll {
    $script:ScriptPath = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path 'scripts' 'Set-DocumentModifiedByPersonSchema.ps1'
    $errors = $null
    $script:Ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$null, [ref]$errors)
    if ($errors.Count -gt 0) { throw "The script does not parse: $($errors[0].Message)" }

    # The script's own relationship functions: they read $Table, so define it as the script does.
    $Table = 'sprk_document'
    foreach ($name in 'RelationshipSchemaName', 'Get-ModifierPersonRelationshipNames', 'Find-ModifierPersonRelationship') {
        $fn = $script:Ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
        if (-not $fn) { throw "The script no longer defines $name" }
        . ([scriptblock]::Create($fn.Extent.Text))
    }

    function Get-FakeReader([string[]]$Existing) {
        $asked = [System.Collections.Generic.List[string]]::new()
        $read = { param($name) $asked.Add($name); if ($Existing -contains $name) { [pscustomobject]@{ SchemaName = $name } } else { $null } }.GetNewClosure()
        [pscustomobject]@{ Read = $read; Asked = $asked }
    }
}

Describe 'Find-ModifierPersonRelationship' {
    It 'finds the relationship under the name the script creates' {
        $reader = Get-FakeReader @('sprk_systemuser_sprk_document_modifiedbyperson')
        (Find-ModifierPersonRelationship $reader.Read).SchemaName | Should -Be 'sprk_systemuser_sprk_document_modifiedbyperson'
    }

    It 'accepts the maker form sprk_document_ModifiedByPerson_systemuser as the same relationship' {
        $reader = Get-FakeReader @('sprk_document_ModifiedByPerson_systemuser')
        (Find-ModifierPersonRelationship $reader.Read).SchemaName | Should -Be 'sprk_document_ModifiedByPerson_systemuser'
    }

    It 'answers nothing for a name it does not know, so the script reports it for a hand check' {
        $reader = Get-FakeReader @('sprk_document_SomethingElse_systemuser')
        Find-ModifierPersonRelationship $reader.Read | Should -BeNullOrEmpty
        $reader.Asked | Should -Be @('sprk_systemuser_sprk_document_modifiedbyperson', 'sprk_document_ModifiedByPerson_systemuser')
    }

    It 'does not accept the creator column''s relationship' {
        $reader = Get-FakeReader @('sprk_systemuser_sprk_document_createdbyperson')
        Find-ModifierPersonRelationship $reader.Read | Should -BeNullOrEmpty
    }
}

Describe 'the script''s contract with the BFF and the repo guards' {
    BeforeAll { $script:Text = Get-Content -Raw $script:ScriptPath }

    It 'pins the names DocumentModifierPersonColumn uses' {
        $script:Text | Should -Match '(?m)^\$Table = ''sprk_document''\s*$'
        $script:Text | Should -Match '(?m)^\$Column = ''sprk_modifiedbyperson''\s*$'
        $script:Text | Should -Match '(?m)^\$NavigationProperty = ''sprk_ModifiedByPerson''\s*$'
        $script:Text | Should -Match '(?m)^\$TargetEntity = ''systemuser''\s*$'
    }

    It 'agrees with the C# column class on name, navigation property and target' {
        $cs = Get-Content -Raw (Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path 'src' 'server' 'shared' 'Spaarke.Dataverse' 'DocumentModifierPersonColumn.cs')
        $cs | Should -Match 'LogicalName\s*=\s*"sprk_modifiedbyperson"'
        $cs | Should -Match 'NavigationProperty\s*=\s*"sprk_ModifiedByPerson"'
        $cs | Should -Match 'TargetEntity\s*=\s*"systemuser"'
    }

    It 'sends the strong-consistency header and uses the shared solution-membership helper (ArchTest guards)' {
        $script:Text | Should -Match "Consistency\s*=\s*'Strong'"
        $script:Text | Should -Match 'common/DataverseSolutionMembership\.ps1'
    }

    It 'is NOT field-secured: it never creates a profile, a field permission or a secure write' {
        $script:Text | Should -Not -Match 'fieldsecurityprofiles'
        $script:Text | Should -Not -Match 'fieldpermissions'
        $script:Text | Should -Not -Match 'IsSecured\s*=\s*\$(true|Secured)'
        $script:Text | Should -Not -Match 'Set-ColumnSecured'
    }
}

# A whole run against a simulated Dataverse.
Describe 'a simulated run' {
    BeforeAll {
        $global:SimMbpScenario = 'ok'
        $global:SimMbpColumnCreated = $false
        $global:SimMbpWrites = [System.Collections.Generic.List[string]]::new()
        function global:SimMbp-Guid([string]$s) { ([guid]::new([System.Security.Cryptography.MD5]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($s)))).ToString() }
        function global:SimMbp-Reset { $global:SimMbpScenario = 'ok'; $global:SimMbpColumnCreated = $false; $global:SimMbpWrites.Clear() }
        function global:Start-Sleep { }
        function global:az { 'fake-token' }
        function global:SimMbp-HasColumn { $global:SimMbpScenario -ne 'no-column' -or $global:SimMbpColumnCreated }
        function global:Invoke-RestMethod {
            param($Uri, $Headers, $Method, $Body)
            $path = [System.Uri]::UnescapeDataString($Uri) -replace '^https://[^/]+/api/data/v9.2/', ''
            # Every write is recorded, never performed.
            if ($Method -and $Method -ne 'Get') {
                $global:SimMbpWrites.Add("$Method $path")
                if ($path -eq 'RelationshipDefinitions') { $global:SimMbpColumnCreated = $true }
                return $null
            }
            if ($path -like 'organizations*') { return @{ value = @(@{ name = 'sim' }) } }
            if ($path -match "^EntityDefinitions\(LogicalName='sprk_document'\)/Attributes\(LogicalName='sprk_modifiedbyperson'\)/Microsoft") {
                if (-not (SimMbp-HasColumn)) { throw '404 not found' }
                $targets = if ($global:SimMbpScenario -eq 'wrong-target') { @('team') } else { @('systemuser') }
                return @{ LogicalName = 'sprk_modifiedbyperson'; Targets = $targets; IsSecured = ($global:SimMbpScenario -eq 'secured'); MetadataId = (SimMbp-Guid 'attr') }
            }
            if ($path -match "^RelationshipDefinitions\(SchemaName='([^']+)'\)/Microsoft.Dynamics.CRM.OneToMany") {
                $name = $Matches[1]
                $own = if ($global:SimMbpScenario -eq 'maker-name') { 'sprk_document_ModifiedByPerson_systemuser' } else { 'sprk_systemuser_sprk_document_modifiedbyperson' }
                if ($name -ne $own -or $global:SimMbpScenario -eq 'no-rel' -or -not (SimMbp-HasColumn)) { throw '404 not found' }
                $cascade = @{ Assign = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade'; Reparent = 'NoCascade'; Merge = 'NoCascade'; Delete = 'RemoveLink' }
                if ($global:SimMbpScenario -eq 'bad-cascade') { $cascade.Assign = 'Cascade' }
                $nav = if ($global:SimMbpScenario -eq 'bad-nav') { 'sprk_modifier' } else { 'sprk_ModifiedByPerson' }
                return @{ SchemaName = $name; ReferencedEntity = 'systemuser'; ReferencingEntity = 'sprk_document'; ReferencingAttribute = 'sprk_modifiedbyperson'
                    ReferencingEntityNavigationPropertyName = $nav; MetadataId = (SimMbp-Guid 'rel'); CascadeConfiguration = $cascade }
            }
            if ($path -match '^EntityDefinitions\(LogicalName=''sprk_document''\)\?\$select=EntitySetName') { return @{ EntitySetName = 'sprk_documents' } }
            if ($path -match '^EntityDefinitions\(LogicalName=''sprk_document''\)\?\$select=MetadataId') { return @{ MetadataId = (SimMbp-Guid 'table') } }
            if ($path -like 'sprk_documents?*_sprk_modifiedbyperson_value eq null*') {
                if ($global:SimMbpScenario -eq 'count-fails') { throw 'simulated throttle while paging documents' }
                return @{ value = @(@{ sprk_documentid = 'd1' }, @{ sprk_documentid = 'd2' }) }
            }
            if ($path -like 'sprk_documents?*_sprk_modifiedbyperson_value&*') { return @{ value = @() } }
            if ($path -like "solutions?*uniquename eq '*'") {
                $n = $path -replace ".*uniquename eq '([^']+)'.*", '$1'
                if ($n -eq 'NoSuchSolution') { return @{ value = @() } }
                return @{ value = @(@{ solutionid = (SimMbp-Guid "sol-$n"); uniquename = $n }) }
            }
            if ($path -like 'solutioncomponents?*') {
                switch ($global:SimMbpScenario) {
                    'not-in-solution' { return @{ value = @() } }
                    'via-table' { return @{ value = @(@{ objectid = (SimMbp-Guid 'table'); componenttype = 1; rootcomponentbehavior = 0 }) } }
                    default { return @{ value = @(@{ objectid = (SimMbp-Guid 'attr'); componenttype = 2; rootcomponentbehavior = 0 }, @{ objectid = (SimMbp-Guid 'rel'); componenttype = 10; rootcomponentbehavior = 0 }) } }
                }
            }
            throw "simulation: unhandled request $path"
        }
        function script:Invoke-SimulatedRun([hashtable]$Mode = @{ Verify = $true }, [string]$Solution = 'SpaarkeCore') {
            $global:LASTEXITCODE = 0
            $global:SimMbpWrites.Clear()
            $text = & $script:ScriptPath -EnvironmentUrl 'https://sim.crm.dynamics.com' -SolutionUniqueName $Solution @Mode *>&1 | Out-String
            [pscustomobject]@{ Text = $text; ExitCode = $global:LASTEXITCODE; Writes = @($global:SimMbpWrites) }
        }
    }
    AfterAll {
        foreach ($f in 'az', 'Invoke-RestMethod', 'SimMbp-Guid', 'SimMbp-Reset', 'SimMbp-HasColumn', 'Start-Sleep') { Remove-Item "function:global:$f" -ErrorAction SilentlyContinue }
        Remove-Variable SimMbpScenario, SimMbpColumnCreated, SimMbpWrites -Scope Global -ErrorAction SilentlyContinue
    }

    It '-Verify passes when the column, its relationship and its solution membership are in place, and writes nothing' {
        SimMbp-Reset
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'OK\s+sprk_document\.sprk_modifiedbyperson \(lookup -> systemuser\)'
        $run.Text | Should -Match 'OK\s+sprk_document\.sprk_modifiedbyperson is not field-secured'
        $run.Text | Should -Match 'OK\s+sprk_systemuser_sprk_document_modifiedbyperson \(navigation sprk_ModifiedByPerson'
        $run.Text | Should -Match 'OK\s+sprk_document\.sprk_modifiedbyperson in SpaarkeCore'
        $run.Text | Should -Match 'VERIFY PASS'
        $run.ExitCode | Should -Be 0
        $run.Writes.Count | Should -Be 0
    }

    It '-Verify accepts the maker relationship name and a table that includes subcomponents' {
        SimMbp-Reset; $global:SimMbpScenario = 'maker-name'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'OK\s+sprk_document_ModifiedByPerson_systemuser'
        $run.Text | Should -Not -Match 'created another way'
        $run.ExitCode | Should -Be 0

        SimMbp-Reset; $global:SimMbpScenario = 'via-table'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'its table includes subcomponents'
        $run.ExitCode | Should -Be 0
    }

    It '-Verify FAILs when the column is missing, and writes nothing' {
        SimMbp-Reset; $global:SimMbpScenario = 'no-column'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'MISSING\s+sprk_document\.sprk_modifiedbyperson'
        $run.Text | Should -Match 'MISSING\s+relationship sprk_systemuser_sprk_document_modifiedbyperson'
        $run.Text | Should -Match 'VERIFY FAIL'
        $run.ExitCode | Should -Be 1
        $run.Writes.Count | Should -Be 0
    }

    It '-Verify FAILs when the column is field-secured (it is informational and must not be), and secures or unsecures nothing' {
        SimMbp-Reset; $global:SimMbpScenario = 'secured'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'FAIL\s+sprk_document\.sprk_modifiedbyperson is field-secured'
        $run.Text | Should -Match 'VERIFY FAIL'
        $run.ExitCode | Should -Be 1
        $run.Writes.Count | Should -Be 0
    }

    It '-Apply FAILs (exit 1) and still changes no security when the column is field-secured' {
        SimMbp-Reset; $global:SimMbpScenario = 'secured'
        $run = Invoke-SimulatedRun @{ Apply = $true }
        $run.Text | Should -Match 'FAIL\s+sprk_document\.sprk_modifiedbyperson is field-secured'
        $run.ExitCode | Should -Be 1
        @($run.Writes | Where-Object { $_ -like 'PUT *' -or $_ -like '*fieldpermissions*' -or $_ -like '*fieldsecurityprofiles*' }).Count | Should -Be 0
    }

    It '-Verify FAILs when the lookup targets something other than systemuser' {
        SimMbp-Reset; $global:SimMbpScenario = 'wrong-target'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'FAIL\s+sprk_document\.sprk_modifiedbyperson exists but targets \[team\] -- expected exactly systemuser'
        $run.ExitCode | Should -Be 1
    }

    It '-Verify FAILs when the navigation property is not the one the BFF binds' {
        SimMbp-Reset; $global:SimMbpScenario = 'bad-nav'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'FAIL\s+\S+ navigation property is sprk_modifier, not sprk_ModifiedByPerson'
        $run.ExitCode | Should -Be 1
    }

    It '-Verify FAILs when the relationship cascades an Assign (a user must never move the document)' {
        SimMbp-Reset; $global:SimMbpScenario = 'bad-cascade'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'FAIL\s+\S+ cascade: Assign=Cascade \(expected NoCascade\)'
        $run.ExitCode | Should -Be 1
    }

    It '-Verify FAILs for a relationship created another way' {
        SimMbp-Reset; $global:SimMbpScenario = 'no-rel'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'FAIL\s+sprk_document\.sprk_modifiedbyperson exists but none of its relationships'
        $run.ExitCode | Should -Be 1
    }

    It '-Verify reports components that are not in the solution' {
        SimMbp-Reset; $global:SimMbpScenario = 'not-in-solution'
        $run = Invoke-SimulatedRun
        $run.Text | Should -Match 'MISSING\s+sprk_document\.sprk_modifiedbyperson in SpaarkeCore'
        $run.Text | Should -Match 'MISSING\s+relationship sprk_systemuser_sprk_document_modifiedbyperson in SpaarkeCore'
        $run.ExitCode | Should -Be 1
        $run.Writes.Count | Should -Be 0
    }

    It 'a dry run with the column missing says what it would do, writes nothing and exits 0' {
        SimMbp-Reset; $global:SimMbpScenario = 'no-column'
        $run = Invoke-SimulatedRun @{}
        $run.Text | Should -Match 'WOULD\s+create sprk_document\.sprk_modifiedbyperson \(lookup -> systemuser, relationship sprk_systemuser_sprk_document_modifiedbyperson\)'
        $run.Text | Should -Match 'DRY RUN complete'
        $run.Writes.Count | Should -Be 0
        $run.ExitCode | Should -Be 0
    }

    It '-Apply with the column missing creates the lookup in the solution, adds it, and publishes sprk_document' {
        SimMbp-Reset; $global:SimMbpScenario = 'no-column'
        # After the create the column and relationship exist, but they are not in the solution yet (the script adds them).
        $run = Invoke-SimulatedRun @{ Apply = $true }
        $run.Writes | Should -Contain 'POST RelationshipDefinitions'
        @($run.Writes | Where-Object { $_ -eq 'POST AddSolutionComponent' }).Count | Should -Be 0 -Because 'the relationship was created straight into the solution (MSCRM.SolutionUniqueName), and the membership read here lists both components'
        $run.Writes | Should -Contain 'POST PublishXml'
        $run.Text | Should -Match 'DONE\s+created sprk_document\.sprk_modifiedbyperson'
        $run.ExitCode | Should -Be 0
        @($run.Writes | Where-Object { $_ -like 'PUT *' -or $_ -like '*fieldpermissions*' -or $_ -like '*fieldsecurityprofiles*' }).Count | Should -Be 0
    }

    It '-Apply is idempotent: with everything in place it creates nothing and only republishes' {
        SimMbp-Reset
        $run = Invoke-SimulatedRun @{ Apply = $true }
        $run.Writes | Should -Not -Contain 'POST RelationshipDefinitions'
        @($run.Writes | Where-Object { $_ -like 'POST AddSolutionComponent' }).Count | Should -Be 0
        $run.Writes | Should -Contain 'POST PublishXml'
        $run.ExitCode | Should -Be 0
    }

    It '-Apply publishes BEFORE the informational document count, and a count that throws only warns (the publish is never lost)' {
        SimMbp-Reset; $global:SimMbpScenario = 'count-fails'
        $run = Invoke-SimulatedRun @{ Apply = $true }
        $run.Writes | Should -Contain 'POST PublishXml' -Because 'a throw while counting must not leave an applied column unpublished'
        $run.Text | Should -Match 'Could not count the documents with no sprk_modifiedbyperson'
        $run.Text | Should -Match 'simulated throttle'
        $run.ExitCode | Should -Be 0
        $run.Text.IndexOf('Published sprk_document') | Should -BeLessThan $run.Text.IndexOf('Informational: documents with no modifier person') -Because 'the count runs after the publish'
    }

    It '-Apply adds a component that is missing from the solution' {
        SimMbp-Reset; $global:SimMbpScenario = 'not-in-solution'
        $run = Invoke-SimulatedRun @{ Apply = $true }
        @($run.Writes | Where-Object { $_ -eq 'POST AddSolutionComponent' }).Count | Should -Be 2
        $run.Text | Should -Match 'DONE\s+added sprk_document\.sprk_modifiedbyperson to SpaarkeCore'
    }

    It 'FAILs when the named solution does not exist' {
        SimMbp-Reset
        $run = Invoke-SimulatedRun @{ Verify = $true } 'NoSuchSolution'
        $run.Text | Should -Match 'FAIL\s+solution ''NoSuchSolution'' not found'
        $run.ExitCode | Should -Be 1
    }

    It 'rejects -Apply together with -Verify' {
        SimMbp-Reset
        { Invoke-SimulatedRun @{ Apply = $true; Verify = $true } } | Should -Throw -ExpectedMessage '*separate modes*'
    }
}
