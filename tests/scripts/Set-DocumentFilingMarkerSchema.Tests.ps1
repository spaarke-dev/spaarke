# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1 -Force; Invoke-Pester tests/scripts/Set-DocumentFilingMarkerSchema.Tests.ps1
# CI: .github/workflows/ci-standalone-checks.yml, job owner-teams-script-tests (ubuntu-latest).
# spaarkeai-word-add-in-r1 task 154: scripts/Set-DocumentFilingMarkerSchema.ps1 over a mocked Dataverse. Every write in -Verify,
# in a dry run and under the managed-SpaarkeMaster guard is a test failure; -Apply writes are recorded and checked.
# Must fire (exit 1): -Verify with the column missing, of another type (the earlier DateTime design), with a wrong MaxLength, a required level, or
#   the column outside the solution; a dry run or -Apply on an environment with the managed SpaarkeMaster installed (nothing
#   written, nothing but the guard's own read made).
# Must not fire: the correct column exits 0 and writes nothing but the publish; -Verify on a managed-SpaarkeMaster environment
#   passes when the column is there (a stamp's check); -Apply creates the column time zone independent, in the solution, and
#   never touches a field-security profile, a team or a field-permission row.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $script:RepoRoot 'scripts' 'Set-DocumentFilingMarkerSchema.ps1'
    $script:Url = 'https://example.crm.dynamics.com'
    $global:SetDocFilingMarkerTest_ColumnId = '00000001-0000-4000-8000-000000000001'
    $global:SetDocFilingMarkerTest_TableId = '00000008-0000-4000-8000-000000000001'
    # Mock needs the command to exist; a runner without the az CLI gets a stub (the mock replaces it in every test).
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }

    function Reset-World {
        $global:SetDocFilingMarkerTest_Attr = [pscustomobject]@{
            LogicalName = 'sprk_documentfilingpending'; SchemaName = 'sprk_DocumentFilingPending'; Format = 'TextArea'; MaxLength = 42000
            RequiredLevel = [pscustomobject]@{ Value = 'None' }
            MetadataId = $global:SetDocFilingMarkerTest_ColumnId
        }
        $global:SetDocFilingMarkerTest_InSolution = [System.Collections.Generic.List[string]]::new()
        $global:SetDocFilingMarkerTest_InSolution.Add($global:SetDocFilingMarkerTest_ColumnId)
        $global:SetDocFilingMarkerTest_ManagedMaster = $false
        $global:SetDocFilingMarkerTest_OtherType = $null
        $global:SetDocFilingMarkerTest_Writes = [System.Collections.Generic.List[object]]::new()
        $global:SetDocFilingMarkerTest_Reads = [System.Collections.Generic.List[string]]::new()
    }

    function Invoke-Script([hashtable]$Extra = @{}) {
        $arguments = @{ EnvironmentUrl = $script:Url }
        foreach ($k in $Extra.Keys) { $arguments[$k] = $Extra[$k] }
        $global:LASTEXITCODE = 0
        $thrown = $null
        try { $output = & $script:Script @arguments 6>&1 2>&1 | Out-String }
        catch { $thrown = $_.Exception.Message; $output = '' }
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output; Thrown = $thrown }
    }

    # The mocked Dataverse: reads answer from the world; writes are recorded and, for the create, applied to it.
    function Invoke-FakeDataverse($Method, $Uri, $Body) {
        $u = [string]$Uri
        if ($Method -eq 'Get') {
            $global:SetDocFilingMarkerTest_Reads.Add($u)
            if ($u -match '/organizations\?') { return @{ value = @([pscustomobject]@{ name = 'test' }) } }
            if ($u -match "/Attributes\(LogicalName='sprk_documentfilingpending'\)/Microsoft.Dynamics.CRM.MemoAttributeMetadata") {
                if ($global:SetDocFilingMarkerTest_Attr) { return $global:SetDocFilingMarkerTest_Attr }
                throw 'Test: 404 attribute'
            }
            if ($u -match "/Attributes\(LogicalName='sprk_documentfilingpending'\)\?") {
                if ($global:SetDocFilingMarkerTest_OtherType) { return [pscustomobject]@{ AttributeType = $global:SetDocFilingMarkerTest_OtherType; MetadataId = $global:SetDocFilingMarkerTest_ColumnId } }
                throw 'Test: 404 attribute'
            }
            if ($u -match "/solutions\?.*uniquename eq 'SpaarkeMaster'") {
                if ($global:SetDocFilingMarkerTest_ManagedMaster) { return @{ value = @([pscustomobject]@{ uniquename = 'SpaarkeMaster'; ismanaged = $true; version = '1.3.7.0' }) } }
                return @{ value = @() }
            }
            if ($u -match "/solutions\?.*uniquename eq 'SpaarkeCore'") { return @{ value = @([pscustomobject]@{ solutionid = '00000009-0000-4000-8000-000000000001'; uniquename = 'SpaarkeCore' }) } }
            if ($u -match "EntityDefinitions\(LogicalName='sprk_communication'\)\?\`$select=MetadataId") { return [pscustomobject]@{ MetadataId = $global:SetDocFilingMarkerTest_TableId } }
            if ($u -match "EntityDefinitions\(LogicalName='sprk_communication'\)\?\`$select=EntitySetName") { return [pscustomobject]@{ EntitySetName = 'sprk_communications' } }
            if ($u -match '/solutioncomponents\?') {
                return @{ value = @($global:SetDocFilingMarkerTest_InSolution | ForEach-Object { [pscustomobject]@{ objectid = $_; componenttype = 2; rootcomponentbehavior = 1 } }) }
            }
            if ($u -match '/sprk_communications\?') { return @{ value = @() } }
            throw "Test: unexpected read $u"
        }

        $global:SetDocFilingMarkerTest_Writes.Add([pscustomobject]@{ Method = $Method; Uri = $u; Body = $Body })
        if ($u -match "EntityDefinitions\(LogicalName='sprk_communication'\)/Attributes$" -and $Method -eq 'Post') {
            $b = $Body | ConvertFrom-Json
            $global:SetDocFilingMarkerTest_Attr = [pscustomobject]@{
                LogicalName = 'sprk_documentfilingpending'; SchemaName = $b.SchemaName; Format = $b.Format
                RequiredLevel = $b.RequiredLevel; MaxLength = $b.MaxLength; MetadataId = $global:SetDocFilingMarkerTest_ColumnId
            }
            $global:SetDocFilingMarkerTest_InSolution.Add($global:SetDocFilingMarkerTest_ColumnId)
        }
        return $null
    }

    function Get-NonPublishWrites { @($global:SetDocFilingMarkerTest_Writes | Where-Object { $_.Uri -notmatch 'PublishXml$' }) }
}

AfterAll {
    Remove-Variable -Scope Global -Name 'SetDocFilingMarkerTest_*' -ErrorAction SilentlyContinue
}

Describe 'Set-DocumentFilingMarkerSchema.ps1 -Verify (mocked Dataverse; a write is a failure)' {
    BeforeEach {
        Reset-World
        Mock az { 'test-token' }
        Mock Start-Sleep { }
        Mock Invoke-RestMethod {
            if ($Method -ne 'Get') { throw "Test: -Verify wrote ($Method $Uri)." }
            Invoke-FakeDataverse $Method $Uri $Body
        }
    }

    It 'must not fire: the correct column in the solution passes with exit 0' {
        $r = Invoke-Script @{ Verify = $true }

        $r.Thrown | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'VERIFY PASS'
        $r.Output | Should -Match 'sprk_communication\.sprk_documentfilingpending \(Multiline Text, TextArea, MaxLength 42000, not required\)'
    }

    It 'must not fire: -Verify on an environment with the managed SpaarkeMaster installed passes when the column is there (a stamp''s check)' {
        $global:SetDocFilingMarkerTest_ManagedMaster = $true

        $r = Invoke-Script @{ Verify = $true }

        $r.Thrown | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'the managed SpaarkeMaster 1\.3\.7\.0 is installed here'
    }

    It 'must fire: a missing column fails -Verify, names it, and writes nothing' {
        $global:SetDocFilingMarkerTest_Attr = $null

        $r = Invoke-Script @{ Verify = $true }

        $r.Thrown | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'MISSING\s+sprk_communication\.sprk_documentfilingpending'
        $r.Output | Should -Match 'VERIFY FAIL'
    }

    It 'must fire: a column of another type (the earlier DateTime design) fails -Verify and writes nothing' {
        $global:SetDocFilingMarkerTest_Attr = $null
        $global:SetDocFilingMarkerTest_OtherType = 'DateTime'

        $r = Invoke-Script @{ Verify = $true }

        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match ([regex]::Escape('exists as DateTime, expected Memo'))
    }

    It 'must fire: a memo column with the wrong MaxLength fails -Verify' {
        $global:SetDocFilingMarkerTest_Attr.MaxLength = 4000

        $r = Invoke-Script @{ Verify = $true }

        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match ([regex]::Escape('MaxLength is 4000, expected 42000'))
    }

    It 'must fire: a required column fails -Verify' {
        $global:SetDocFilingMarkerTest_Attr.RequiredLevel.Value = 'ApplicationRequired'

        $r = Invoke-Script @{ Verify = $true }

        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match ([regex]::Escape('required level is ApplicationRequired, expected None'))
    }

    It 'must fire: a column outside the solution fails -Verify' {
        $global:SetDocFilingMarkerTest_InSolution.Clear()

        $r = Invoke-Script @{ Verify = $true }

        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'MISSING\s+sprk_communication\.sprk_documentfilingpending in SpaarkeCore'
    }
}

Describe 'Set-DocumentFilingMarkerSchema.ps1 refuses on an environment with the managed SpaarkeMaster (mocked Dataverse; a write is a failure)' {
    BeforeEach {
        Reset-World
        $global:SetDocFilingMarkerTest_ManagedMaster = $true
        Mock az { 'test-token' }
        Mock Start-Sleep { }
        Mock Invoke-RestMethod {
            if ($Method -ne 'Get') { throw "Test: the guard let a write through ($Method $Uri)." }
            Invoke-FakeDataverse $Method $Uri $Body
        }
    }

    It 'must fire: <Mode> exits 1 naming the SpaarkeMaster 1.3.7.0 import and reads nothing about the column' -ForEach @(
        @{ Mode = 'a dry run'; Extra = @{} }
        @{ Mode = '-Apply'; Extra = @{ Apply = $true } }
    ) {
        $global:SetDocFilingMarkerTest_Attr = $null

        $r = Invoke-Script $Extra

        $r.Thrown | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'REFUSED: the managed SpaarkeMaster 1\.3\.7\.0 solution is installed'
        $r.Output | Should -Match 'Import SpaarkeMaster 1\.3\.7\.0 or later'
        $r.Output | Should -Match 'Nothing was written'
        @($global:SetDocFilingMarkerTest_Reads | Where-Object { $_ -match 'Attributes' }) | Should -BeNullOrEmpty
        $global:SetDocFilingMarkerTest_Writes | Should -HaveCount 0
    }
}

Describe 'Set-DocumentFilingMarkerSchema.ps1 dry run and -Apply (mocked Dataverse)' {
    BeforeEach {
        Reset-World
        Mock az { 'test-token' }
        Mock Start-Sleep { }
        Mock Invoke-RestMethod { Invoke-FakeDataverse $Method $Uri $Body }
    }

    It 'must not fire: -Apply on a correct column writes nothing but the publish and exits 0' {
        $r = Invoke-Script @{ Apply = $true }

        $r.Thrown | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 0
        Get-NonPublishWrites | Should -HaveCount 0
        @($global:SetDocFilingMarkerTest_Writes | Where-Object { $_.Uri -match 'PublishXml$' }) | Should -HaveCount 1
    }

    It 'a dry run on an empty environment would create the column and add it to the solution, and writes nothing' {
        $global:SetDocFilingMarkerTest_Attr = $null

        $r = Invoke-Script @{}

        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'WOULD\s+create sprk_communication\.sprk_documentfilingpending \(Multiline Text, TextArea, MaxLength 42000, not required\)'
        $r.Output | Should -Match 'DRY RUN complete'
        $global:SetDocFilingMarkerTest_Writes | Should -HaveCount 0
    }

    It 'a dry run reports a column of another type (the earlier DateTime design) as a problem -Apply cannot fix, exits 1 and writes nothing' {
        $global:SetDocFilingMarkerTest_Attr = $null
        $global:SetDocFilingMarkerTest_OtherType = 'DateTime'

        $r = Invoke-Script @{}

        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'a column''s type cannot be changed in place'
        $global:SetDocFilingMarkerTest_Writes | Should -HaveCount 0
    }

    It '-Apply creates the column time zone independent, not required, in the solution, then passes' {
        $global:SetDocFilingMarkerTest_Attr = $null
        $global:SetDocFilingMarkerTest_InSolution.Clear()

        $r = Invoke-Script @{ Apply = $true }

        $r.Thrown | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 0
        $creates = @($global:SetDocFilingMarkerTest_Writes | Where-Object { $_.Uri -match '/Attributes$' })
        $creates | Should -HaveCount 1
        $b = $creates[0].Body | ConvertFrom-Json
        $b.'@odata.type' | Should -Be 'Microsoft.Dynamics.CRM.MemoAttributeMetadata'
        $b.SchemaName | Should -Be 'sprk_DocumentFilingPending'
        $b.Format | Should -Be 'TextArea'
        $b.MaxLength | Should -Be 42000
        $b.RequiredLevel.Value | Should -Be 'None'
        # The lock is Set-ThreadFlagFieldSecurity.ps1's: this script never secures the column.
        $creates[0].Body | Should -Not -Match 'IsSecured'
    }

    It '-Apply on a column missing from the solution adds only that component' {
        $global:SetDocFilingMarkerTest_InSolution.Clear()

        $r = Invoke-Script @{ Apply = $true }

        $r.ExitCode | Should -Be 0
        $adds = @(Get-NonPublishWrites)
        $adds | Should -HaveCount 1
        $adds[0].Uri | Should -Match 'AddSolutionComponent$'
        ($adds[0].Body | ConvertFrom-Json).ComponentId | Should -Be $global:SetDocFilingMarkerTest_ColumnId
    }

    It 'must not fire: no mode writes to a field-security profile, a team or a field-permission row' {
        $global:SetDocFilingMarkerTest_Attr = $null
        $global:SetDocFilingMarkerTest_InSolution.Clear()

        Invoke-Script @{ Apply = $true } | Out-Null

        @($global:SetDocFilingMarkerTest_Writes | Where-Object { $_.Uri -match 'fieldsecurityprofile|fieldpermission|teams|systemusers' }) | Should -BeNullOrEmpty
        @($global:SetDocFilingMarkerTest_Reads | Where-Object { $_ -match 'fieldsecurityprofile|fieldpermission' }) | Should -BeNullOrEmpty
    }
}
