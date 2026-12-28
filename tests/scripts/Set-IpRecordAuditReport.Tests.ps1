# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Set-IpRecordAuditReport.Tests.ps1
# spaarke-ip-module-r1 (notes/last-changed-by-notes.md): Set-IpRecordSchema.ps1 -Verify REPORTS the audit settings of the organisation, sprk_ipright
# and the audited columns, and changes none. The script runs against the environment at top level, so this test lifts Read-AuditSettings and its
# column list out of the syntax tree and runs them with the REAL shared module over an in-memory org that stands in for Invoke-Dv.
# ADR-038 class: MAINTAIN.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    Import-Module (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1') -Force
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $script:RepoRoot 'scripts' 'Set-IpRecordSchema.ps1'), [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "Set-IpRecordSchema.ps1 does not parse: $($errors[0].Message)" }
    $script:Function = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Read-AuditSettings' }, $true).Extent.Text
    $script:Columns = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($n.Left)" -eq '$AuditedRightColumns' }, $true).Extent.Text
    $script:SetLookupAudit = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Set-LookupAudit' }, $true).Extent.Text
    $script:ReadChecks = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Read-Checks' }, $true).Extent.Text

    $script:All = 'sprk_keychangebyid', 'sprk_stageid', 'sprk_closedreasonid', 'sprk_approvedbyuserid', 'sprk_approvedbycontactid', 'sprk_familyid', 'sprk_filingtypeid', 'sprk_officeid', 'sprk_parentrightid'
    $script:PutIsLost = $false

    function Report([string]$Kind, [string]$What) { $script:Reports.Add("$Kind $What") }
    function Invoke-AuditReport {
        $script:Reports = [System.Collections.Generic.List[string]]::new()
        $script:Writes = 0
        $Right = 'sprk_ipright'
        . ([scriptblock]::Create("$script:Columns`n$script:Function`nRead-AuditSettings")) 6>$null
    }

    function Invoke-LookupAudit([bool]$DryRun) {
        $script:Writes = 0; $script:Puts = @()
        $State = @{ Skipped = [System.Collections.Generic.List[string]]::new(); Changed = [System.Collections.Generic.List[string]]::new() }
        . ([scriptblock]::Create("$script:Columns`n$script:SetLookupAudit`nforeach (`$c in `$AuditedRightColumns) { Set-LookupAudit 'sprk_ipright' `$c }")) 6>$null
        return $State
    }

    Mock -ModuleName EbillingSchema Start-Sleep {}
    function Start-Sleep {}
    # Called by the module (every read) and by the lifted function itself (the PUT).
    $org = {
        if ($Method -and $Method -ne 'GET') {
            $script:Writes++
            if ($Path -match "Attributes\(LogicalName='(\w+)'\)" -and $Body.IsAuditEnabled.Value -and -not $script:PutIsLost) { $script:Puts += $Matches[1]; $script:On += $Matches[1] }
            return
        }
        if ($Path -like 'organizations*') { return [pscustomobject]@{ value = @([pscustomobject]@{ isauditenabled = $script:OrgOn }) } }
        if ($Path -match "Attributes\(LogicalName='(\w+)'\)") {
            if ($Matches[1] -notin $script:Existing) { return $null }
            return [pscustomobject]@{ LogicalName = $Matches[1]; IsAuditEnabled = [pscustomobject]@{ Value = ($Matches[1] -in $script:On) } }
        }
        return [pscustomobject]@{ LogicalName = 'sprk_ipright'; IsAuditEnabled = [pscustomobject]@{ Value = ('table' -in $script:On) } }
    }
    Mock -ModuleName EbillingSchema Invoke-Dv $org
    Mock Invoke-Dv $org
}

AfterAll { Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue }

Describe 'Set-IpRecordSchema.ps1 -Verify: audit settings' {
    It 'reports the organisation, the table and each audited column, as information only, and writes nothing' {
        $script:OrgOn = $true
        $script:Existing = $script:All
        $script:On = 'table', 'sprk_keychangebyid', 'sprk_stageid'

        Invoke-AuditReport

        $script:Reports | Should -Be @(
            'INFO audit: organisation on'
            'INFO audit: table sprk_ipright on'
            'INFO audit: column sprk_ipright.sprk_keychangebyid on'
            'INFO audit: column sprk_ipright.sprk_stageid on'
            'INFO audit: column sprk_ipright.sprk_closedreasonid off'
            'INFO audit: column sprk_ipright.sprk_approvedbyuserid off'
            'INFO audit: column sprk_ipright.sprk_approvedbycontactid off'
            'INFO audit: column sprk_ipright.sprk_familyid off'
            'INFO audit: column sprk_ipright.sprk_filingtypeid off'
            'INFO audit: column sprk_ipright.sprk_officeid off'
            'INFO audit: column sprk_ipright.sprk_parentrightid off')
        $script:Writes | Should -Be 0
    }

    It 'reports what is off, absent or not read as such, never as on' {
        $script:OrgOn = $null; $script:Existing = @('sprk_stageid'); $script:On = @()

        Invoke-AuditReport

        $script:Reports | Should -Contain 'INFO audit: organisation not read'
        $script:Reports | Should -Contain 'INFO audit: table sprk_ipright off'
        $script:Reports | Should -Contain 'INFO audit: column sprk_ipright.sprk_keychangebyid not found'
        @($script:Reports | Where-Object { $_ -match ' on$' }).Count | Should -Be 0
        $script:Writes | Should -Be 0
    }

    It '-Apply turns on each listed lookup that is off, and only those' {
        $script:Existing = $script:All; $script:On = 'sprk_stageid', 'sprk_closedreasonid'; $script:PutIsLost = $false

        $state = Invoke-LookupAudit -DryRun $false

        $script:Puts | Should -Be @($script:All | Where-Object { $_ -notin 'sprk_stageid', 'sprk_closedreasonid' })
        $state.Changed.Count | Should -Be 7
        $state.Skipped | Should -Be @('sprk_ipright.sprk_stageid audit', 'sprk_ipright.sprk_closedreasonid audit')
    }

    It 'a dry run names what it would turn on, a column that does not exist yet included, and writes nothing' {
        $script:Existing = @($script:All | Where-Object { $_ -ne 'sprk_keychangebyid' }); $script:On = @('sprk_stageid')

        $state = Invoke-LookupAudit -DryRun $true

        $state.Changed | Should -Contain 'sprk_ipright.sprk_keychangebyid audit'
        $state.Changed.Count | Should -Be 8
        $script:Writes | Should -Be 0
    }

    It 'fails when the column is still off after the update' {
        $script:Existing = $script:All; $script:On = @(); $script:PutIsLost = $true

        { Invoke-LookupAudit -DryRun $false } | Should -Throw '*still off after the update*'
        $script:PutIsLost = $false
    }

    It 'is part of the read-only checks' {
        $script:ReadChecks | Should -Match '(?m)^\s+Read-AuditSettings\s*$'
    }
}
