#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Content gate for the docketing rule library (spaarke-rules-engine-r1 task 202, FR-10, NFR-10).
    Runs the same steps as .github/workflows/rules-content-ci.yml, so a local run reproduces CI.

.DESCRIPTION
    Steps, in order (each can run alone with -Step; the workflow runs them as separate steps):

      ajv       JSON Schema (draft 2020-12) over every content file, via scripts/ci/rules-content-ajv.cjs.
                The CLI has no schema engine (ADR-029, owner question Q-105-1), so Ajv runs here.
      validate  Spaarke.Rules.Cli validate: whole tree as one release at the publish stage.
      analyze   Spaarke.Rules.Cli analyze --with-validator --stage publish --ip-filing-types <list>.
                The IP filing-type list is the ip-module-r1 export (rows[].sprk_code). It is read from
                -IpFilingTypes, else scripts/seed-data/reference/sprk_ipfilingtype_ref.json. When neither
                exists the step still runs, at --stage load, and says loudly that the publish stage was NOT
                checked (the list is on the ip-module-r1 branch only, not on master yet). -RequireIpFilingTypes
                turns "no list" into a failure: use it for a release build.
      purposes  Every CreateFamilyMembers outcome's purpose is in the agreed R1 list (open item U-08),
                scripts/ci/rules-content-reference/ip-family-purposes.json.
      golden    Spaarke.Rules.Cli golden. Never passes --allow-no-rules; also fails unless the run prints
                "Rules evaluated: N" with N greater than 0 (GOLDEN-NO-RULES, wave 4a fix D).
      tests     dotnet test tests/unit/Spaarke.Rules.Tests (the property, metamorphic and content-mutation
                suites are ordinary xUnit tests in it) and tests/unit/Spaarke.Rules.Cli.Tests.
      bundle    build-bundle twice into two folders and compare bundleHash and the bytes of bundle.json
                and manifest.json (task 201). Never passes --record-build-time.

    Exit codes of the CLI: 0 clean, 1 errors, 2 usage; both 1 and 2 fail a step. This script exits 0 when
    every step it ran passed, 1 otherwise. It needs no secrets and writes nothing outside the temp folder.
    The Stryker mutation run is NOT here: it is a nightly or manual job in the workflow (too slow per PR).

.PARAMETER Step
    all (default), ajv, validate, analyze, purposes, golden, tests or bundle.

.PARAMETER Content
    The content folder. Default: content/docketing of this repository.

.PARAMETER IpFilingTypes
    Path of the IP filing-type export for the analyze step.

.PARAMETER RequireIpFilingTypes
    Fail the analyze step when no IP filing-type list is available.

.PARAMETER PurposeList
    The agreed purpose list. Default: scripts/ci/rules-content-reference/ip-family-purposes.json.

.PARAMETER Configuration
    Build configuration for the CLI and the tests. Default Release.

.PARAMETER SelfTest
    Prove the script's own checks fire (a bad purpose, differing bundles, a zero-rule golden run must fail;
    good input must pass), then exit. Needs no build.

.EXAMPLE
    pwsh scripts/ci/rules-content-check.ps1
    pwsh scripts/ci/rules-content-check.ps1 -Step bundle
    pwsh scripts/ci/rules-content-check.ps1 -SelfTest
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '', Justification = 'A CI console script: step output goes to the job log, and the helper functions return values, so they cannot use the output stream.')]
[CmdletBinding()]
param(
    [ValidateSet('all', 'ajv', 'validate', 'analyze', 'purposes', 'golden', 'tests', 'bundle')]
    [string] $Step = 'all',
    [string] $Content,
    [string] $IpFilingTypes,
    [switch] $RequireIpFilingTypes,
    [string] $PurposeList,
    [string] $Configuration = 'Release',
    [switch] $SelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
if (-not $Content) { $Content = Join-Path $RepoRoot 'content' 'docketing' }
if (-not $PurposeList) { $PurposeList = Join-Path $PSScriptRoot 'rules-content-reference' 'ip-family-purposes.json' }
$CliProject = Join-Path $RepoRoot 'src' 'server' 'tools' 'Spaarke.Rules.Cli' 'Spaarke.Rules.Cli.csproj'
$InActions = [bool] $env:GITHUB_ACTIONS

# ---------------------------------------------------------------------------------------------------
# Pure checks (also exercised by -SelfTest)
# ---------------------------------------------------------------------------------------------------

function Get-AgreedPurposes {
    param([string] $Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "purpose list not found: $Path" }
    $doc = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -Depth 20
    $codes = @($doc.rows | ForEach-Object { [string] $_.sprk_code })
    if ($codes.Count -eq 0) { throw "purpose list has no rows: $Path" }
    return $codes
}

function Find-FamilyOutcomes {
    # Walks any JSON value and yields every object whose "type" is CreateFamilyMembers, wherever it sits.
    param($Node)
    if ($null -eq $Node) { return }
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        $typeProp = $Node.PSObject.Properties['type']
        if ($typeProp -and $typeProp.Value -is [string] -and $typeProp.Value -ceq 'CreateFamilyMembers') { $Node }
        foreach ($p in $Node.PSObject.Properties) { Find-FamilyOutcomes $p.Value }
    }
    elseif ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) {
        foreach ($item in $Node) { Find-FamilyOutcomes $item }
    }
}

function Test-FamilyPurposes {
    # Returns @{ Problems = string[]; Checked = int } for the rule files under <Content>/rules.
    param([string] $ContentFolder, [string[]] $Allowed)
    $problems = New-Object System.Collections.Generic.List[string]
    $checked = 0
    $rulesDir = Join-Path $ContentFolder 'rules'
    $files = @()
    if (Test-Path -LiteralPath $rulesDir) { $files = @(Get-ChildItem -LiteralPath $rulesDir -Filter '*.json' -Recurse -File | Sort-Object FullName) }
    foreach ($file in $files) {
        $rel = ($file.FullName.Substring($ContentFolder.TrimEnd('\', '/').Length + 1)) -replace '\\', '/'
        try { $doc = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -Depth 100 }
        catch { $problems.Add("error PURPOSE-PARSE ${rel}: $($_.Exception.Message)"); continue }
        foreach ($outcome in @(Find-FamilyOutcomes $doc)) {
            $checked++
            $prop = $outcome.PSObject.Properties['purpose']
            if (-not $prop -or $prop.Value -isnot [string] -or $prop.Value.Length -eq 0) {
                $problems.Add("error PURPOSE-MISSING ${rel}: a CreateFamilyMembers outcome has no purpose")
            }
            elseif ($Allowed -cnotcontains $prop.Value) {
                $problems.Add("error PURPOSE-NOT-LISTED ${rel}: purpose '$($prop.Value)' is not in the agreed R1 list ($($Allowed -join ', ')); a new code is one data change in ip-family-purposes.json agreed with ip-module-r1")
            }
        }
    }
    return @{ Problems = $problems.ToArray(); Checked = $checked }
}

function Get-GoldenRulesEvaluated {
    # The N of the CLI's "Rules evaluated: N." line, or -1 when the line is absent.
    param([string[]] $Lines)
    foreach ($line in $Lines) {
        if ($line -match '^\s*Rules evaluated:\s*(\d+)\b') { return [int] $Matches[1] }
    }
    return -1
}

function Get-FileSha256 {
    param([string] $Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Compare-BundleFolders {
    # Two build-bundle outputs must be byte-identical; the manifest's bundleHash must be the SHA-256 of bundle.json.
    param([string] $A, [string] $B)
    $problems = New-Object System.Collections.Generic.List[string]
    $hashes = @{}
    foreach ($side in @(@{ N = 'first'; P = $A }, @{ N = 'second'; P = $B })) {
        foreach ($name in 'bundle.json', 'manifest.json') {
            $path = Join-Path $side.P $name
            if (-not (Test-Path -LiteralPath $path)) { $problems.Add("error BUNDLE-MISSING the $($side.N) build wrote no $name"); continue }
            $hashes["$($side.N)/$name"] = Get-FileSha256 $path
        }
        $manifestPath = Join-Path $side.P 'manifest.json'
        if (Test-Path -LiteralPath $manifestPath) {
            $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -Depth 50
            $declared = [string] $manifest.bundleHash
            $hashes["$($side.N)/bundleHash"] = $declared
            if ($hashes.ContainsKey("$($side.N)/bundle.json") -and $declared -ne ('sha256:' + $hashes["$($side.N)/bundle.json"])) {
                $problems.Add("error BUNDLE-HASH-MISMATCH the $($side.N) manifest says $declared but bundle.json hashes to sha256:$($hashes["$($side.N)/bundle.json"])")
            }
        }
    }
    foreach ($key in 'bundleHash', 'bundle.json', 'manifest.json') {
        if ($hashes.ContainsKey("first/$key") -and $hashes.ContainsKey("second/$key") -and $hashes["first/$key"] -ne $hashes["second/$key"]) {
            $problems.Add("error BUNDLE-NOT-DETERMINISTIC $key differs between two builds of the same tree: $($hashes["first/$key"]) vs $($hashes["second/$key"])")
        }
    }
    return @{ Problems = $problems.ToArray(); BundleHash = $(if ($hashes.ContainsKey('first/bundleHash')) { $hashes['first/bundleHash'] } else { '' }) }
}

# ---------------------------------------------------------------------------------------------------
# Self test: every check must fire on a seeded fault and stay quiet on good input
# ---------------------------------------------------------------------------------------------------

if ($SelfTest) {
    $failures = New-Object System.Collections.Generic.List[string]
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('rules-content-selftest-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $allowed = Get-AgreedPurposes $PurposeList
        $expected = 'paris-filing', 'pct-national-entry', 'pct-regional-entry', 'ep-validation', 'unitary-effect', 'madrid-designation', 'hague-designation', 'divisional', 'continuation', 'continuation-in-part'
        if (($allowed -join ',') -ne ($expected -join ',')) { $failures.Add('the purpose list is not the agreed R1 list of U-08') }

        # purposes: good, bad, missing, nested, unparseable
        $rules = Join-Path $tmp 'rules' 'US' 'PAT'
        New-Item -ItemType Directory -Path $rules -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $rules 'good.json') -Value '{"outcomes":[{"type":"CreateFamilyMembers","purpose":"continuation"},{"type":"Task"}]}'
        $r = Test-FamilyPurposes $tmp $allowed
        if ($r.Problems.Count -ne 0 -or $r.Checked -ne 1) { $failures.Add("purposes: a listed purpose must pass (checked=$($r.Checked), problems=$($r.Problems.Count))") }

        Set-Content -LiteralPath (Join-Path $rules 'bad.json') -Value '{"a":{"b":[{"type":"CreateFamilyMembers","purpose":"made-up-purpose"}]}}'
        $r = Test-FamilyPurposes $tmp $allowed
        if (-not ($r.Problems | Where-Object { $_ -like '*PURPOSE-NOT-LISTED*bad.json*' })) { $failures.Add('purposes: an unlisted purpose must fail') }

        Set-Content -LiteralPath (Join-Path $rules 'bad.json') -Value '{"x":{"type":"CreateFamilyMembers"}}'
        $r = Test-FamilyPurposes $tmp $allowed
        if (-not ($r.Problems | Where-Object { $_ -like '*PURPOSE-MISSING*' })) { $failures.Add('purposes: a missing purpose must fail') }

        Set-Content -LiteralPath (Join-Path $rules 'bad.json') -Value '{"x":{"type":"CreateFamilyMembers","purpose":"Continuation"}}'
        $r = Test-FamilyPurposes $tmp $allowed
        if (-not ($r.Problems | Where-Object { $_ -like '*PURPOSE-NOT-LISTED*' })) { $failures.Add('purposes: the match is case-sensitive, so a differently cased purpose must fail') }

        Set-Content -LiteralPath (Join-Path $rules 'bad.json') -Value '{ not json'
        $r = Test-FamilyPurposes $tmp $allowed
        if (-not ($r.Problems | Where-Object { $_ -like '*PURPOSE-PARSE*' })) { $failures.Add('purposes: an unparseable rule file must fail') }

        # golden: the N parser
        if ((Get-GoldenRulesEvaluated @('Fact golden: x', 'Rules evaluated: 46.')) -ne 46) { $failures.Add('golden: "Rules evaluated: 46." must parse as 46') }
        if ((Get-GoldenRulesEvaluated @('Rules evaluated: 0.')) -ne 0) { $failures.Add('golden: "Rules evaluated: 0." must parse as 0') }
        if ((Get-GoldenRulesEvaluated @('Golden: 0 error(s)')) -ne -1) { $failures.Add('golden: an absent line must parse as -1') }

        # bundle: identical, then differing
        $a = Join-Path $tmp 'a'; $b = Join-Path $tmp 'b'
        New-Item -ItemType Directory -Path $a, $b | Out-Null
        $bundle = '{"rules":[1,2,3]}'
        Set-Content -LiteralPath (Join-Path $a 'bundle.json') -Value $bundle -NoNewline
        $bundleHash = 'sha256:' + (Get-FileSha256 (Join-Path $a 'bundle.json'))
        Set-Content -LiteralPath (Join-Path $b 'bundle.json') -Value $bundle -NoNewline
        $manifest = '{"bundleHash":"' + $bundleHash + '"}'
        Set-Content -LiteralPath (Join-Path $a 'manifest.json') -Value $manifest -NoNewline
        Set-Content -LiteralPath (Join-Path $b 'manifest.json') -Value $manifest -NoNewline
        $r = Compare-BundleFolders $a $b
        if ($r.Problems.Count -ne 0) { $failures.Add("bundle: identical builds must pass ($($r.Problems -join '; '))") }

        Set-Content -LiteralPath (Join-Path $b 'bundle.json') -Value '{"rules":[1,2,4]}' -NoNewline
        $r = Compare-BundleFolders $a $b
        if (-not ($r.Problems | Where-Object { $_ -like '*BUNDLE-NOT-DETERMINISTIC bundle.json*' })) { $failures.Add('bundle: differing bundle bytes must fail') }
        if (-not ($r.Problems | Where-Object { $_ -like '*BUNDLE-HASH-MISMATCH*second*' })) { $failures.Add('bundle: a manifest hash that is not the hash of bundle.json must fail') }

        Set-Content -LiteralPath (Join-Path $b 'bundle.json') -Value $bundle -NoNewline
        Set-Content -LiteralPath (Join-Path $b 'manifest.json') -Value '{"bundleHash":"sha256:00"}' -NoNewline
        $r = Compare-BundleFolders $a $b
        if (-not ($r.Problems | Where-Object { $_ -like '*BUNDLE-NOT-DETERMINISTIC bundleHash*' })) { $failures.Add('bundle: differing bundleHash must fail') }

        Remove-Item -LiteralPath (Join-Path $b 'manifest.json')
        $r = Compare-BundleFolders $a $b
        if (-not ($r.Problems | Where-Object { $_ -like '*BUNDLE-MISSING*' })) { $failures.Add('bundle: a missing manifest must fail') }
    }
    finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($failures.Count -gt 0) {
        $failures | ForEach-Object { Write-Host "SELFTEST FAIL: $_" }
        exit 1
    }
    Write-Host 'rules-content-check self-test: all checks fire on seeded faults and pass good input.'
    exit 0
}

# ---------------------------------------------------------------------------------------------------
# Steps
# ---------------------------------------------------------------------------------------------------

function Invoke-Native {
    # Runs a command, echoes its output, returns @{ Exit = n; Lines = string[] }.
    param([string] $File, [string[]] $Arguments)
    $lines = New-Object System.Collections.Generic.List[string]
    & $File @Arguments 2>&1 | ForEach-Object { $text = "$_"; $lines.Add($text); Write-Host $text }
    return @{ Exit = $LASTEXITCODE; Lines = $lines.ToArray() }
}

$script:CliBuilt = $false
function Invoke-Cli {
    param([string[]] $Arguments)
    if (-not $script:CliBuilt) {
        $build = Invoke-Native 'dotnet' @('build', $CliProject, '-c', $Configuration, '--nologo', '-v', 'q')
        if ($build.Exit -ne 0) { throw "building Spaarke.Rules.Cli failed (exit $($build.Exit))" }
        $script:CliBuilt = $true
    }
    # Exit 1 (errors) and 2 (usage) both fail the caller: it checks for 0.
    return Invoke-Native 'dotnet' (@('run', '--project', $CliProject, '-c', $Configuration, '--no-build', '--') + $Arguments)
}

function Step-Ajv {
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) { Write-Host 'error AJV-NO-NODE node is not on PATH'; return $false }
    $tools = Join-Path ($(if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() })) 'rules-content-ajv'
    New-Item -ItemType Directory -Path $tools -Force | Out-Null
    $ajvOk = (Test-Path (Join-Path $tools 'node_modules' 'ajv' 'package.json')) -and (Test-Path (Join-Path $tools 'node_modules' 'ajv-formats' 'package.json'))
    if (-not $ajvOk) {
        $install = Invoke-Native 'npm' @('install', 'ajv@8.17.1', 'ajv-formats@3.0.1', '--no-audit', '--no-fund', '--no-save', '--prefix', $tools)
        if ($install.Exit -ne 0) { Write-Host 'error AJV-INSTALL npm install of ajv failed'; return $false }
    }
    $env:NODE_PATH = Join-Path $tools 'node_modules'
    $run = Invoke-Native 'node' @((Join-Path $PSScriptRoot 'rules-content-ajv.cjs'), $Content)
    return ($run.Exit -eq 0)
}

function Step-Validate {
    $run = Invoke-Cli (@('validate', $Content))
    return ($run.Exit -eq 0)
}

function Step-Analyze {
    $list = $IpFilingTypes
    if (-not $list) {
        $default = Join-Path $RepoRoot 'scripts' 'seed-data' 'reference' 'sprk_ipfilingtype_ref.json'
        if (Test-Path -LiteralPath $default) { $list = $default }
    }
    if ($list -and -not (Test-Path -LiteralPath $list)) { Write-Host "error ANALYZE-IP-LIST the IP filing-type list '$list' does not exist"; return $false }

    $analyzeArgs = @('analyze', $Content, '--with-validator')
    if ($list) {
        $analyzeArgs += @('--stage', 'publish', '--ip-filing-types', $list)
        Write-Host "analyze: publish stage with the IP filing-type list $list"
    }
    elseif ($RequireIpFilingTypes) {
        Write-Host 'error ANALYZE-IP-LIST-MISSING no IP filing-type list (sprk_ipfilingtype_ref.json from ip-module-r1) and -RequireIpFilingTypes is set'
        return $false
    }
    else {
        $analyzeArgs += @('--stage', 'load')
        $msg = 'The IP filing-type list (sprk_ipfilingtype_ref.json from ip-module-r1) is not in this repository yet, so analyze ran at the LOAD stage: the publish-stage reference checks (SA141, SA143, SA149) did NOT run. Land the list at scripts/seed-data/reference/sprk_ipfilingtype_ref.json and the step switches to the publish stage by itself.'
        Write-Host "warning ANALYZE-IP-LIST-MISSING $msg"
        if ($InActions) { Write-Host "::warning title=analyze ran at the load stage::$msg" }
    }
    $run = Invoke-Cli $analyzeArgs
    return ($run.Exit -eq 0)
}

function Step-Purposes {
    $allowed = Get-AgreedPurposes $PurposeList
    $r = Test-FamilyPurposes $Content $allowed
    $r.Problems | ForEach-Object { Write-Host $_ }
    Write-Host "purposes: $($r.Checked) CreateFamilyMembers outcome(s) checked against $($allowed.Count) agreed purpose(s), $($r.Problems.Count) problem(s)"
    return ($r.Problems.Count -eq 0)
}

function Step-Golden {
    # No --allow-no-rules, ever: a tree with no rules proves nothing (wave 4a fix D).
    $run = Invoke-Cli @('golden', $Content)
    if ($run.Exit -ne 0) { return $false }
    $n = Get-GoldenRulesEvaluated $run.Lines
    if ($n -lt 1) {
        Write-Host "error GOLDEN-NO-RULES-CI golden exited 0 but 'Rules evaluated: N' was $(if ($n -lt 0) { 'absent' } else { $n }); CI needs N greater than 0"
        return $false
    }
    return $true
}

function Step-Tests {
    $ok = $true
    foreach ($project in 'Spaarke.Rules.Tests', 'Spaarke.Rules.Cli.Tests') {
        $path = Join-Path $RepoRoot 'tests' 'unit' $project
        $run = Invoke-Native 'dotnet' @('test', $path, '-c', $Configuration, '--nologo')
        if ($run.Exit -ne 0) { $ok = $false }
    }
    return $ok
}

function Step-Bundle {
    $root = Join-Path ([System.IO.Path]::GetTempPath()) ('rules-bundle-' + [guid]::NewGuid().ToString('N'))
    $a = Join-Path $root 'first'; $b = Join-Path $root 'second'
    try {
        foreach ($out in $a, $b) {
            # Same inputs, two folders. No --record-build-time: it would put the clock into the manifest.
            $run = Invoke-Cli @('build-bundle', $Content, '--release-id', 'ci-determinism', '--version-label', 'ci-determinism', '--out', $out)
            if ($run.Exit -ne 0) { Write-Host "error BUNDLE-BUILD build-bundle exited $($run.Exit)"; return $false }
        }
        $r = Compare-BundleFolders $a $b
        $r.Problems | ForEach-Object { Write-Host $_ }
        if ($r.Problems.Count -eq 0) { Write-Host "bundle: two builds are byte-identical, bundleHash $($r.BundleHash)" }
        return ($r.Problems.Count -eq 0)
    }
    finally {
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$order = [ordered]@{
    ajv      = { Step-Ajv }
    validate = { Step-Validate }
    analyze  = { Step-Analyze }
    purposes = { Step-Purposes }
    golden   = { Step-Golden }
    tests    = { Step-Tests }
    bundle   = { Step-Bundle }
}
$selected = if ($Step -eq 'all') { @($order.Keys) } else { @($Step) }

if (-not (Test-Path -LiteralPath $Content)) { Write-Host "error content folder not found: $Content"; exit 2 }
$Content = (Resolve-Path -LiteralPath $Content).Path

$results = [ordered]@{}
foreach ($name in $selected) {
    if ($InActions) { Write-Host "::group::rules-content-check: $name" } else { Write-Host "=== $name ===" }
    try { $ok = [bool] (& $order[$name]) }
    catch { Write-Host "error STEP-EXCEPTION ${name}: $($_.Exception.Message)"; $ok = $false }
    if ($InActions) { Write-Host '::endgroup::' }
    $results[$name] = $ok
    Write-Host "$name : $(if ($ok) { 'PASS' } else { 'FAIL' })"
}

Write-Host ''
Write-Host 'rules-content-check summary'
foreach ($name in $results.Keys) { Write-Host ("  {0,-9} {1}" -f $name, $(if ($results[$name]) { 'PASS' } else { 'FAIL' })) }
if ($env:GITHUB_STEP_SUMMARY) {
    $rows = $results.Keys | ForEach-Object { "| $_ | $(if ($results[$_]) { 'pass' } else { '**FAIL**' }) |" }
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value (@('### Rules content check', '', '| Step | Result |', '|---|---|') + $rows + '')
}
$failed = @($results.Keys | Where-Object { -not $results[$_] })
exit $(if ($failed.Count -eq 0) { 0 } else { 1 })
