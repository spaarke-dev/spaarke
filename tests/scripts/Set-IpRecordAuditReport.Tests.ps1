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
    $script:ReadChecks = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Read-Checks' }, $true).Extent.Text

    function Report([string]$Kind, [string]$What) { $script:Reports.Add("$Kind $What") }
    function Invoke-AuditReport {
        $script:Reports = [System.Collections.Generic.List[string]]::new()
        $script:Writes = 0
        $Right = 'sprk_ipright'
        . ([scriptblock]::Create("$script:Columns`n$script:Function`nRead-AuditSettings")) 6>$null
    }

    Mock -ModuleName EbillingSchema Start-Sleep {}
    Mock -ModuleName EbillingSchema Invoke-Dv {
        if ($Method -and $Method -ne 'GET') { $script:Writes++; return }
        if ($Path -like 'organizations*') { return [pscustomobject]@{ value = @([pscustomobject]@{ isauditenabled = $script:OrgOn }) } }
        if ($Path -match "Attributes\(LogicalName='(\w+)'\)") {
            if ($Matches[1] -notin $script:Existing) { return $null }
            return [pscustomobject]@{ LogicalName = $Matches[1]; IsAuditEnabled = [pscustomobject]@{ Value = ($Matches[1] -in $script:On) } }
        }
        return [pscustomobject]@{ LogicalName = 'sprk_ipright'; IsAuditEnabled = [pscustomobject]@{ Value = ('table' -in $script:On) } }
    }
}

AfterAll { Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue }

Describe 'Set-IpRecordSchema.ps1 -Verify: audit settings' {
    It 'reports the organisation, the table and each audited column, as information only, and writes nothing' {
        $script:OrgOn = $true
        $script:Existing = 'sprk_keychangebyid', 'sprk_stageid', 'sprk_closedreasonid', 'sprk_approvedbyuserid', 'sprk_approvedbycontactid'
        $script:On = 'table', 'sprk_keychangebyid', 'sprk_stageid'

        Invoke-AuditReport

        $script:Reports | Should -Be @(
            'INFO audit: organisation on'
            'INFO audit: table sprk_ipright on'
            'INFO audit: column sprk_ipright.sprk_keychangebyid on'
            'INFO audit: column sprk_ipright.sprk_stageid on'
            'INFO audit: column sprk_ipright.sprk_closedreasonid off'
            'INFO audit: column sprk_ipright.sprk_approvedbyuserid off'
            'INFO audit: column sprk_ipright.sprk_approvedbycontactid off')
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

    It 'is part of the read-only checks' {
        $script:ReadChecks | Should -Match '(?m)^\s+Read-AuditSettings\s*$'
    }
}
