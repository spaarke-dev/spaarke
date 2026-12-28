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
            ($_ -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $_.Name -in 'Get-PersonColumnGaps', 'Get-TableAuditGap') -or
            ($_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Left.Extent.Text -in '$Written', '$Columns') } | ForEach-Object { $_.Extent.Text })
    if ($pieces.Count -ne 4) { throw 'The column list or the check was not found in the script.' }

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
