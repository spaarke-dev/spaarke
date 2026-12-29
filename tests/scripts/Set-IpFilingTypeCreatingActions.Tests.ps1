#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
<#
    Set-IpFilingTypeCreatingActions.ps1 against an in-memory table: what it writes, and that it writes nothing when a row does not match.
    Runs offline: az and Invoke-RestMethod are replaced by functions the script sees.
#>
BeforeAll {
    $script:Script = Join-Path $PSScriptRoot '../../scripts/Set-IpFilingTypeCreatingActions.ps1'
    $script:A = '11111111-1111-1111-1111-111111111111'
    $script:B = '22222222-2222-2222-2222-222222222222'
    $script:Extra = '33333333-3333-3333-3333-333333333333'

    function global:az { 'token' }
    function global:Invoke-RestMethod {
        param($Uri, $Headers, $Method, $Body)
        if ($Uri -like '*EntityDefinitions*') {
            if ($global:IpFt.Column) { return @{ LogicalName = 'sprk_creatingactioncode' } }
            $e = [System.Exception]::new('not found'); $e | Add-Member -NotePropertyName Response -NotePropertyValue @{ StatusCode = 404 }; throw $e
        }
        if ("$Method" -eq 'Patch') {
            if ($Headers['If-Match'] -ne '*') { throw 'an update must carry If-Match' }
            $id = [regex]::Match($Uri, '\(([^)]+)\)$').Groups[1].Value
            $global:IpFt.Writes.Add(@{ Id = $id; Body = $Body })
            $global:IpFt.Rows[$id].sprk_creatingactioncode = ($Body | ConvertFrom-Json).sprk_creatingactioncode
            return
        }
        # Two pages, so a reader that stops at the first one fails.
        $all = @($global:IpFt.Rows.Values | Sort-Object { $_.sprk_ipfilingtype_refid })
        if ($Uri -like '*page2') { return [pscustomobject]@{ value = @($all | Select-Object -Skip 1) } }
        [pscustomobject]@{ value = @($all | Select-Object -First 1); '@odata.nextLink' = 'https://x/page2' }
    }
    function script:Row($id, $code, $action) { [pscustomobject]@{ sprk_ipfilingtype_refid = $id; sprk_code = $code; sprk_creatingactioncode = $action } }
    function script:Seed($rows) { $p = Join-Path $TestDrive 'seed.json'; @{ rows = $rows } | ConvertTo-Json -Depth 5 | Set-Content $p; $p }
    function script:Run([hashtable]$Mode = @{}) {
        $out = & $script:Script -EnvironmentUrl 'https://x' -SeedPath $script:SeedFile @Mode 6>&1 | Out-String
        @{ Exit = $LASTEXITCODE; Out = $out }
    }
}
AfterAll {
    Remove-Item function:global:az, function:global:Invoke-RestMethod -ErrorAction SilentlyContinue
    Remove-Variable IpFt -Scope Global -ErrorAction SilentlyContinue
}

Describe 'Set-IpFilingTypeCreatingActions' {
    BeforeEach {
        $script:SeedFile = Seed @((Row $A 'US-PAT-NP' 'ASSET.FILING.RECORDED'), (Row $B 'EP-PAT-UP' 'NONE'))
        $global:IpFt = @{ Column = $true; Writes = [System.Collections.Generic.List[object]]::new(); Rows = @{
                $A = (Row $A 'US-PAT-NP' $null); $B = (Row $B 'EP-PAT-UP' 'NONE'); $Extra = (Row $Extra 'FIRM-OWN' 'NONE') } }
    }

    It 'writes nothing in a dry run, and names what would change' {
        $r = Run
        $r.Exit | Should -Be 0
        $r.Out | Should -Match "WOULD\s+US-PAT-NP: '' -> 'ASSET.FILING.RECORDED'"
        $r.Out | Should -Match '1 of 2 filing types would change'
        $global:IpFt.Writes.Count | Should -Be 0
    }
    It 'dry-runs before the column exists' {
        $global:IpFt.Column = $false
        (Run).Exit | Should -Be 0
        $global:IpFt.Writes.Count | Should -Be 0
    }
    It 'refuses -Apply before the column exists' {
        $global:IpFt.Column = $false
        (Run @{ Apply = $true }).Exit | Should -Be 1
        $global:IpFt.Writes.Count | Should -Be 0
    }
    It 'writes only the one column on only the rows that differ, and a second run writes nothing' {
        (Run @{ Apply = $true }).Exit | Should -Be 0
        $global:IpFt.Writes.Count | Should -Be 1
        $global:IpFt.Writes[0].Id | Should -Be $A
        $global:IpFt.Writes[0].Body | Should -Be '{"sprk_creatingactioncode":"ASSET.FILING.RECORDED"}'
        (Run @{ Apply = $true }).Exit | Should -Be 0
        $global:IpFt.Writes.Count | Should -Be 1
        (Run @{ Verify = $true }).Exit | Should -Be 0
    }
    It 'writes nothing at all when one row has <Name>' -ForEach @(
        @{ Name = 'another code under the seed id'; Break = { $global:IpFt.Rows[$B].sprk_code = 'EP-PAT-X' } }
        @{ Name = 'no row'; Break = { $global:IpFt.Rows.Remove($B) } }
    ) {
        . $Break
        (Run @{ Apply = $true }).Exit | Should -Be 1
        $global:IpFt.Writes.Count | Should -Be 0
    }
    It 'fails -Verify while a code is missing, and writes nothing' {
        (Run @{ Verify = $true }).Exit | Should -Be 1
        $global:IpFt.Writes.Count | Should -Be 0
    }
    It 'keeps a code that is filled and differs, reports it, and still fills the empty ones' {
        $global:IpFt.Rows[$B].sprk_creatingactioncode = 'ASSET.FILING.RECORDED'
        $r = Run @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "DIFFERS\s+EP-PAT-UP: 'ASSET.FILING.RECORDED' -> 'NONE'"
        @($global:IpFt.Writes).Id | Should -Be $A
        (Run @{ Verify = $true }).Exit | Should -Be 1
    }
    It 'replaces a code that differs only with -OverwriteDifferent' {
        $global:IpFt.Rows[$B].sprk_creatingactioncode = 'ASSET.FILING.RECORDED'
        (Run @{ Apply = $true; OverwriteDifferent = $true }).Exit | Should -Be 0
        $global:IpFt.Rows[$B].sprk_creatingactioncode | Should -Be 'NONE'
    }
    It 'reports a filing type that is only in the environment and has no code, and never writes it' {
        $global:IpFt.Rows[$Extra].sprk_creatingactioncode = $null
        $r = Run @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'GAP\s+FIRM-OWN'
        @($global:IpFt.Writes).Id | Should -Not -Contain $Extra
        $v = Run @{ Verify = $true }
        $v.Exit | Should -Be 1
        $v.Out | Should -Match 'FAIL: 2 of 2'
    }
    It 'refuses a seed row without a code' {
        $script:SeedFile = Seed @((Row $A 'US-PAT-NP' ''), (Row $B 'EP-PAT-UP' 'NONE'))
        { Run @{ Apply = $true } } | Should -Throw '*US-PAT-NP*'
        $global:IpFt.Writes.Count | Should -Be 0
    }
    It 'has a code for every filing type in the committed seed' {
        $rows = (Get-Content -Raw (Join-Path $PSScriptRoot '../../scripts/seed-data/reference/sprk_ipfilingtype_ref.json') | ConvertFrom-Json).rows
        @($rows | Where-Object { -not $_.sprk_creatingactioncode }).Count | Should -Be 0
        @($rows | Where-Object { $_.sprk_creatingactioncode -eq 'NONE' }).sprk_code | Should -Be 'EP-PAT-UP'
    }
}
