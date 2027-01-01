# Pester 5.7.1 (6.x does not load the containers here). Run: Invoke-Pester tests/scripts/Backfill-CoreAncestorStamps.Tests.ps1
# scripts/Backfill-CoreAncestorStamps.ps1 over a mocked Dataverse: a right is never scanned or written, by default and when it is named, and it is
# still read as the target of the rows on it. The ownership rows beside it are the must-not-fire case.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Backfill = Join-Path $script:RepoRoot 'scripts' 'Backfill-CoreAncestorStamps.ps1'
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }

    function script:Invoke-Backfill([hashtable]$Extra = @{}) {
        $log = Join-Path $TestDrive "$([Guid]::NewGuid()).log"
        $global:LASTEXITCODE = 0
        $output = & $script:Backfill -EnvironmentUrl 'https://example.crm.dynamics.com' -LogPath $log @Extra 6>&1 2>&1 | Out-String -Width 4000
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output; Log = (Get-Content -LiteralPath $log -Raw) }
    }
}

AfterAll {
    Remove-Variable -Scope Global -Name BackfillTestWorld -ErrorAction SilentlyContinue
    Remove-Item function:Invoke-RestMethod -ErrorAction SilentlyContinue
}

Describe 'Backfill-CoreAncestorStamps.ps1 (mocked Dataverse)' {
    BeforeEach {
        $global:BackfillTestWorld = @{ Reads = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new() }
        Mock az { 'test-token' }
        # A global function and not a Mock: the script calls it from closures, which a Mock does not reach.
        function global:Invoke-RestMethod {
            param($Uri, $Headers, $Method, $Body)
            $w = $global:BackfillTestWorld
            $path = [uri]::UnescapeDataString([string]$Uri) -replace '^https://[^/]+/api/data/v9\.2/', ''
            if ($Method -ne 'Get') { $w.Writes.Add("$Method $path $Body"); return }
            $w.Reads.Add($path)
            switch -Regex ($path) {
                "^EntityDefinitions\(LogicalName='([^']+)'\)\?" { return [pscustomobject]@{ EntitySetName = "$($Matches[1])s"; PrimaryIdAttribute = "$($Matches[1])id" } }
                "^EntityDefinitions\(LogicalName='([^']+)'\)/ManyToOneRelationships" {
                    $lookups = switch ($Matches[1]) {
                        # A right below another right, which has a stamp of its own to fill in.
                        'sprk_ipright' { @('sprk_parentrightid', 'sprk_ipright'), @('sprk_regardingipfamily', 'sprk_ipfamily') }
                        'sprk_ipownership' { @('sprk_rightid', 'sprk_ipright'), @('sprk_regardingipfamily', 'sprk_ipfamily') }
                    }
                    return [pscustomobject]@{ value = @($lookups | ForEach-Object { [pscustomobject]@{ ReferencingAttribute = $_[0]; ReferencedEntity = $_[1]; ReferencingEntityNavigationPropertyName = $_[0] } }) }
                }
                '^sprk_iprights\(right-1\)\?' { return [pscustomobject]@{ _sprk_regardingipfamily_value = 'family-1' } }
                '^sprk_iprights\?' { return [pscustomobject]@{ value = @([pscustomobject]@{ sprk_iprightid = 'right-2'; _sprk_parentrightid_value = 'right-1'; _sprk_regardingipfamily_value = $null }) } }
                '^sprk_ipownerships\?' { return [pscustomobject]@{ value = @([pscustomobject]@{ sprk_ipownershipid = 'ownership-1'; _sprk_rightid_value = 'right-1'; _sprk_regardingipfamily_value = $null }) } }
            }
            throw "Test: unexpected read $path"
        }
    }

    It 'a right is skipped with its reason, in the output, the summary and the log, and is neither scanned nor written: <Case>' -ForEach @(
        @{ Case = 'by default'; Extra = @{}; Written = 1 }
        @{ Case = 'by default, -Apply'; Extra = @{ Apply = $true }; Written = 1 }
        @{ Case = 'named alone, -Apply'; Extra = @{ Apply = $true; Entities = 'sprk_ipright' }; Written = 0 }
        @{ Case = 'named with another, -Apply'; Extra = @{ Apply = $true; Entities = 'sprk_ipright', 'sprk_ipownership' }; Written = 1 }
    ) {
        $w = $global:BackfillTestWorld
        $r = Invoke-Backfill $Extra
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'sprk_ipright — SKIPPED: stamped from its own family by the server\.'
        $r.Output | Should -Match 'Not scanned: sprk_ipright, stamped from its own family by the server\.'
        $r.Output | Should -Match '(?m)^\s*sprk_ipright\s+0\s+0\s'
        $r.Log | Should -Match 'SKIP-ENTITY sprk_ipright reason=stamped from its own family by the server'
        $r.Log | Should -Not -Match 'right-2'
        @($w.Reads | Where-Object { $_ -like 'sprk_iprights`?*' }).Count | Should -Be 0
        @($w.Writes | Where-Object { $_ -like '*sprk_iprights(*' }).Count | Should -Be 0
        $r.Output | Should -Match "TOTAL: $Written to write"
        $w.Writes.Count | Should -Be $(if ($Extra.Apply) { $Written } else { 0 })
    }

    It 'a right is still read as the target of a row on it, and that row gets the right''s stamp' {
        $r = Invoke-Backfill @{ Apply = $true; Entities = 'sprk_ipownership' }
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Not -Match 'sprk_ipright — SKIPPED|Not scanned'
        $global:BackfillTestWorld.Writes | Should -Be @('Patch sprk_ipownerships(ownership-1) {"sprk_regardingipfamily@odata.bind":"/sprk_ipfamilys(family-1)"}')
    }
}
