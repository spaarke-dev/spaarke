# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-EbillingProcedurePersonColumns.Tests.ps1
# ebilling-r1 #4482. ProcedurePersonColumnsAgreementTests pins the script's column list against the BFF and the solution source; these tests run the
# script's own -Verify check (lifted out of its syntax tree) against a test double of the Dataverse reads: no environment, no network. -Verify is
# what says an environment is ready for a BFF that writes these columns, so each gap must be named.

BeforeAll {
    $script:ScriptPath = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path 'scripts' 'ebilling' 'Deploy-EbillingProcedurePersonColumns.ps1'
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "The script does not parse: $($errors[0].Message)" }
    $pieces = @($ast.EndBlock.Statements | Where-Object {
            ($_ -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $_.Name -in 'Get-PersonColumnGaps', 'Get-TableAuditGap', 'Set-PersonColumnAudit') -or
            ($_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Left.Extent.Text -in '$Written', '$Columns') } | ForEach-Object { $_.Extent.Text })
    if ($pieces.Count -ne 5) { throw 'The column list or the check was not found in the script.' }

    # The Dataverse reads, as a test double: every column as specified unless a test changes the fake.
    function Get-DvOrNull([string]$Path, [int]$Retries) {
        if ($Path -match 'LookupAttributeMetadata') { return [pscustomobject]@{ Targets = @($script:Fake.Targets) } }
        if ($Path -match 'DateTimeAttributeMetadata') { return [pscustomobject]@{ Format = $script:Fake.Format; DateTimeBehavior = [pscustomobject]@{ Value = $script:Fake.Behavior } } }
        if ($Path -match "^EntityDefinitions\(LogicalName='[^']+'\)\?") { return $(if (-not $script:Fake.Missing) { [pscustomobject]@{ IsAuditEnabled = [pscustomobject]@{ Value = $script:Fake.TableAudited } } }) }
        if ($script:Fake.Missing) { return $null }
        $type = if ($script:Fake.Type) { $script:Fake.Type } elseif ($Path -match "LogicalName='sprk_\w+on'\)\?") { 'DateTime' } else { 'Lookup' }
        return [pscustomobject]@{ AttributeType = $type
            IsAuditEnabled = [pscustomobject]@{ Value = $script:Fake.Audited }; RequiredLevel = [pscustomobject]@{ Value = $script:Fake.Required } }
    }
    function Get-LookupDeleteGap([string]$Table, [string]$Column, [string]$Behavior) { if ($script:Fake.Delete -ne $Behavior) { "$Table.$Column delete behaviour is $($script:Fake.Delete), expected $Behavior" } }

    . ([scriptblock]::Create($pieces -join "`n"))
    # What a plain run does after the creates, as the script writes it.
    $script:AuditLoop = [scriptblock]::Create(($ast.FindAll({ $args[0] -is [System.Management.Automation.Language.ForEachStatementAst] -and $args[0].Body.Extent.Text -match 'Set-PersonColumnAudit' }, $true) | Select-Object -First 1).Extent.Text)
    function Get-AllGaps { @($Columns | ForEach-Object { Get-PersonColumnGaps $_ } | ForEach-Object { $_ }) }
}

Describe 'Get-PersonColumnGaps' {
    BeforeEach {
        $script:Fake = @{ Missing = $false; Type = $null; Audited = $true; TableAudited = $true; Required = 'None'; Targets = @('systemuser'); Delete = 'RemoveLink'; Format = 'DateAndTime'; Behavior = 'UserLocal' }
    }

    It 'finds no gap when all nine columns are as specified' {
        $Columns.Count | Should -Be 9
        Get-AllGaps | Should -BeNullOrEmpty
    }

    It 'names a gap on every one of the <count> columns it concerns: <words>' -ForEach @(
        @{ change = @{ Missing = $true }; count = 9; words = 'does not exist' }
        @{ change = @{ Type = 'String' }; count = 9; words = "is 'String'" }
        @{ change = @{ Audited = $false }; count = 9; words = 'not audited' }
        @{ change = @{ Required = 'ApplicationRequired' }; count = 9; words = 'must be optional' }
        @{ change = @{ Targets = @('contact') }; count = 5; words = 'expected systemuser' }
        @{ change = @{ Delete = 'Restrict' }; count = 5; words = 'delete behaviour' }
        @{ change = @{ Behavior = 'DateOnly' }; count = 4; words = 'an instant' }
    ) {
        foreach ($k in $change.Keys) { $script:Fake[$k] = $change[$k] }
        $gaps = @(Get-AllGaps)
        $gaps.Count | Should -Be $count
        $gaps | ForEach-Object { $_ | Should -BeLike "*$words*" }
    }
}

Describe 'Get-TableAuditGap' {
    It 'is quiet on an audited table, and names one that is not audited or not readable' {
        $script:Fake = @{ Missing = $false; TableAudited = $true }
        Get-TableAuditGap 'sprk_ratecard' | Should -BeNullOrEmpty
        $script:Fake.TableAudited = $false
        Get-TableAuditGap 'sprk_ratecard' | Should -BeLike 'sprk_ratecard is not audited*'
        $script:Fake.Missing = $true
        Get-TableAuditGap 'sprk_ratecard' | Should -BeLike 'sprk_ratecard could not be read'
    }
}

Describe 'Set-PersonColumnAudit' {
    BeforeEach {
        $State = @{ Changed = [System.Collections.Generic.List[string]]::new() }; $DryRun = $false
        $script:Puts = [System.Collections.Generic.List[object]]::new()
        $script:Audit = @{}; $script:Exists = $true; $script:PutWorks = $true
        # The lookup as Dataverse holds it, with a second value that must come back unchanged.
        function Get-DvOrNull([string]$Path, [int]$Retries) {
            if (-not $script:Exists) { return $null }
            $key = [regex]::Matches($Path, "LogicalName='([^']+)'").ForEach({ $_.Groups[1].Value }) -join '.'
            [pscustomobject]@{ LogicalName = $key; IsSecured = $true; IsAuditEnabled = [pscustomobject]@{ Value = [bool]$script:Audit[$key]; CanBeChanged = $true } }
        }
        function Invoke-Dv { param($Path, $Method, $Body, $ExtraHeaders)
            $script:Puts.Add(@{ Method = $Method; Body = $Body; Headers = $ExtraHeaders }); if ($script:PutWorks) { $script:Audit[$Body.LogicalName] = $Body.IsAuditEnabled.Value } }
        function Start-Sleep { }
        function Write-Host { }
    }

    It 'switches auditing on for exactly the five person columns, keeps the rest of each definition, and writes nothing on a second run' {
        . $script:AuditLoop
        $people = @($Columns | Where-Object { $_.Type -eq 'Lookup' } | ForEach-Object { "$($_.Table).$($_.Column)" })
        $people.Count | Should -Be 5
        @($script:Puts | ForEach-Object { $_.Body.LogicalName }) | Should -Be $people
        foreach ($p in $script:Puts) {
            $p.Method | Should -Be 'PUT'
            $p.Headers['MSCRM.MergeLabels'] | Should -Be 'true'
            $p.Body.IsAuditEnabled.Value | Should -BeTrue
            $p.Body.IsSecured | Should -BeTrue
        }
        $State.Changed.Count | Should -Be 5
        . $script:AuditLoop
        $script:Puts.Count | Should -Be 5
        $State.Changed.Count | Should -Be 5
    }

    It 'a dry run names the five columns and writes nothing, whether the columns exist or not (exists: <exists>)' -ForEach @(@{ exists = $true }, @{ exists = $false }) {
        $DryRun = $true; $script:Exists = $exists
        . $script:AuditLoop
        $State.Changed.Count | Should -Be 5
        $script:Puts.Count | Should -Be 0
    }

    It 'fails when the update did not take, or when the column is not there after the create' {
        $script:PutWorks = $false
        { Set-PersonColumnAudit 'sprk_ratecard' 'sprk_publishedby' } | Should -Throw '*still off after the update*'
        $script:Exists = $false
        { Set-PersonColumnAudit 'sprk_ratecard' 'sprk_publishedby' } | Should -Throw '*was not found*'
    }
}
