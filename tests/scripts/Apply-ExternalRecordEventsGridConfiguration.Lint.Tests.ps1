#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
<#
.SYNOPSIS
    Pester 5 tests for the lint in scripts/Apply-ExternalRecordEventsGridConfiguration.ps1 (-LintOnly).

.DESCRIPTION
    spaarke-SPA-external-access-platform-r4 D-25 (#2960), owner decision 2026-12-11: the record Events list sits full width below
    the record's two columns and shows all eight columns (the 2026-12-06 default of three, Event, Status and Due, was cut to fit the
    narrow right column). The script's lint is what a release and H12b hold the committed file to:
      - must-not-fire: the committed eight-column file lints clean;
      - must-fire: the old three-column file shape fails, naming the columns it no longer carries.
    -LintOnly reads nothing from and writes nothing to any environment.
#>

BeforeAll {
    $script:Repo = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $script:Repo 'scripts' 'Apply-ExternalRecordEventsGridConfiguration.ps1'
    $script:Committed = Join-Path $script:Repo 'config' 'external-record-events.gridconfiguration.json'
    $script:Dir = Join-Path ([IO.Path]::GetTempPath()) ("events-lint-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $script:Dir | Out-Null

    function Invoke-Lint([string]$Path) {
        $out = & pwsh -NoProfile -File $script:Script -LintOnly -DefinitionPath $Path 2>&1 | Out-String
        [pscustomobject]@{ Exit = $LASTEXITCODE; Output = $out }
    }
    $script:Invoke = ${function:Invoke-Lint}
}

AfterAll {
    if (Test-Path -LiteralPath $script:Dir) { Remove-Item -LiteralPath $script:Dir -Recurse -Force }
}

Describe 'Apply-ExternalRecordEventsGridConfiguration.ps1 -LintOnly' {
    It 'accepts the committed eight-column file (must-not-fire)' {
        $r = & $script:Invoke $script:Committed
        $r.Exit | Should -Be 0
        $r.Output | Should -Match 'Definition OK'
    }

    It 'rejects the old three-column file: Event, Status and Due only (must-fire)' {
        $def = Get-Content -LiteralPath $script:Committed -Raw | ConvertFrom-Json -AsHashtable
        $def.configJson.source.layoutXml = '<grid name="result" object="1" jump="sprk_name" select="1" icon="1" preview="1"><row name="result" id="sprk_eventid"><cell name="sprk_name" width="300" /><cell name="sprk_status" width="104" /><cell name="sprk_duedate" width="80" /></row></grid>'
        foreach ($dropped in 'eventTypeName', 'sprk_priority', 'assignedToName', 'sprk_description', 'createdon') {
            $def.configJson.columns.Remove($dropped)
        }
        $path = Join-Path $script:Dir 'three-column.json'
        $def | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $path -Encoding utf8

        $r = & $script:Invoke $path
        $r.Exit | Should -Not -Be 0
        $r.Output | Should -Match 'LINT FAIL'
        $r.Output | Should -Match "columns\.eventTypeName\.label must be 'Type'"
        $r.Output | Should -Match "columns\.createdon\.label must be 'Added'"
    }

    It 'rejects a file with the Added column left out (must-fire: a seven-column layout is not the default)' {
        $def = Get-Content -LiteralPath $script:Committed -Raw | ConvertFrom-Json -AsHashtable
        $def.configJson.source.layoutXml = $def.configJson.source.layoutXml -replace '<cell name="createdon" width="\d+" />', ''
        $def.configJson.columns.Remove('createdon')
        $path = Join-Path $script:Dir 'seven-column.json'
        $def | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $path -Encoding utf8

        $r = & $script:Invoke $path
        $r.Exit | Should -Not -Be 0
        $r.Output | Should -Match 'LINT FAIL'
    }
}
