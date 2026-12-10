<#
.SYNOPSIS
    Compares the BFF test-host ledger of a Sprk.Bff.Api.Tests run with the checked-in host budget and fails
    when a test class starts more BFF hosts than its budget allows.

.DESCRIPTION
    WHY (bff-test-host-sharing-r1, FR-13). Most of that suite's time goes to starting full BFF hosts
    (WebApplicationFactory<Program>), and the cheap fix is one host per test class instead of one per test. Nothing
    stopped a class from going back to a host per test: it showed up weeks later as a slower shard. This script is
    the hold. The nightly coverage run writes the ledger (tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/
    TestHostStartLedger.cs, opt-in through SPRK_TEST_HOST_LEDGER); this script reads it and tests/unit/
    Sprk.Bff.Api.Tests/host-budget.json.

    LEDGER FORMAT (tab separated, one line per event; only "start" lines are used):
        start <TAB> host id <TAB> utc <TAB> kind <TAB> build ms <TAB> test class <TAB> test method
    kind is "bff" (the API's own Program) or "slim" (a host a test builds itself). Only "bff" hosts are counted.
    The test class is "-" for a host that a fixture constructor or a static initializer started: such a host
    belongs to no class, so it is reported as information and never fails (unless the budget lists class "-").

    BUDGET FORMAT (JSON): { "version": 1, "defaultMaxHosts": 1, "classes": [ { "class", "maxHosts", "reason" } ] }.
    "class" is the full class name as the ledger writes it. A class that is not listed may start defaultMaxHosts
    hosts. Ratchet: a row may go down, never up; only a phase close-out task edits the file.

    RESULT.
      Over budget      a class started more hosts than its row (or the default): listed, exit code 1.
      Can be lowered   a listed class started fewer hosts than its row (or none): information, never a failure.
                       The close-out task lowers the row.
      Within budget    exit code 0.
      Exit code 2      the comparison could not run: no ledger file (or fewer than MinLedgerFiles), a ledger
                       with no BFF start line, or a malformed budget. A comparison with no data is not a pass.
    With several ledger files (one per shard) the hosts of a class are added up.

.PARAMETER LedgerPath
    One or more ledger files or wildcard patterns.

.PARAMETER BudgetPath
    The budget file. Defaults to tests/unit/Sprk.Bff.Api.Tests/host-budget.json next to this script's repo root.

.PARAMETER MinLedgerFiles
    The fewest ledger files that must match. The nightly job passes the number of Sprk.Bff.Api.Tests shards, so a
    shard that left no ledger fails the comparison (exit code 2) instead of being left out of it unnoticed.

.PARAMETER SummaryPath
    Optional file to append a Markdown summary to (the nightly job passes $GITHUB_STEP_SUMMARY).

.EXAMPLE
    pwsh scripts/quality/Compare-TestHostBudget.ps1 -LedgerPath coverage-results/host-ledger.tsv
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string[]] $LedgerPath,

    [string] $BudgetPath,

    [string] $SummaryPath,

    [ValidateRange(1, 100)]
    [int] $MinLedgerFiles = 1
)

$ErrorActionPreference = 'Stop'

function Stop-Comparison([string] $Message) {
    Write-Host "host-budget: cannot compare: $Message"
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error::host-budget: cannot compare: $Message" }
    exit 2
}

# [IO.File] and friends resolve a relative path against the process directory, not the PowerShell location.
function Resolve-FullPath([string] $Path) {
    [IO.Path]::GetFullPath($Path, (Get-Location).ProviderPath)
}

if (-not $BudgetPath) {
    $BudgetPath = Join-Path $PSScriptRoot '..' '..' 'tests' 'unit' 'Sprk.Bff.Api.Tests' 'host-budget.json'
}
$budgetFile = Resolve-FullPath $BudgetPath
if (-not (Test-Path -LiteralPath $budgetFile -PathType Leaf)) { Stop-Comparison "budget file not found: $budgetFile" }

# ---- budget -----------------------------------------------------------------------------------------------------
try {
    $budget = [IO.File]::ReadAllText($budgetFile) | ConvertFrom-Json -ErrorAction Stop
}
catch {
    Stop-Comparison "budget file is not valid JSON ($budgetFile): $($_.Exception.Message)"
}
if ($budget.version -ne 1) { Stop-Comparison "budget file version must be 1 (got '$($budget.version)')" }
$default = $budget.defaultMaxHosts
if ($default -isnot [int] -and $default -isnot [long] -or $default -lt 0) { Stop-Comparison 'defaultMaxHosts must be a non-negative integer' }
if ($null -eq $budget.classes) { Stop-Comparison "'classes' is missing (use an empty array for no rows)" }

$rows = @{}
foreach ($row in @($budget.classes)) {
    if ([string]::IsNullOrWhiteSpace($row.class)) { Stop-Comparison "a budget row has no 'class'" }
    if ($row.maxHosts -isnot [int] -and $row.maxHosts -isnot [long] -or $row.maxHosts -lt 0) { Stop-Comparison "row '$($row.class)': maxHosts must be a non-negative integer" }
    if ([string]::IsNullOrWhiteSpace($row.reason)) { Stop-Comparison "row '$($row.class)': 'reason' is required" }
    if ($rows.ContainsKey($row.class)) { Stop-Comparison "class listed twice in the budget: $($row.class)" }
    $rows[$row.class] = [int] $row.maxHosts
}

# ---- ledger -----------------------------------------------------------------------------------------------------
$files = @()
foreach ($pattern in $LedgerPath) {
    $full = Resolve-FullPath $pattern
    $matched = @(Get-ChildItem -Path $full -File -ErrorAction SilentlyContinue)
    if ($matched.Count -eq 0) { Stop-Comparison "no ledger file matches '$pattern'" }
    $files += $matched
}

if ($files.Count -lt $MinLedgerFiles) {
    Stop-Comparison "expected at least $MinLedgerFiles ledger file(s), found $($files.Count) ($(($files | ForEach-Object Name) -join ', ')): a test shard left no ledger"
}

$counts = @{}   # class -> bff hosts
$bffStarts = 0
$slimStarts = 0
foreach ($file in $files) {
    foreach ($line in [IO.File]::ReadLines($file.FullName)) {
        if (-not $line.StartsWith("start`t", [StringComparison]::Ordinal)) { continue }
        $c = $line.Split("`t")
        if ($c.Length -lt 7) { Stop-Comparison "malformed start line in $($file.Name) (expected 7 tab-separated columns): $line" }
        if ($c[3] -eq 'slim') { $slimStarts++; continue }
        if ($c[3] -ne 'bff') { Stop-Comparison "unknown host kind '$($c[3])' in $($file.Name): $line" }
        $bffStarts++
        $counts[$c[5]] = 1 + [int] $counts[$c[5]]
    }
}
if ($bffStarts -eq 0) {
    Stop-Comparison "the ledger has no BFF start line ($($files.Count) file(s), $slimStarts slim host(s)): the run did not write it, or no test started a BFF host"
}

# ---- compare ----------------------------------------------------------------------------------------------------
$over = New-Object System.Collections.Generic.List[object]
$lowerable = New-Object System.Collections.Generic.List[object]
foreach ($class in ($counts.Keys | Sort-Object)) {
    if ($class -eq '-' -and -not $rows.ContainsKey('-')) { continue }   # hosts of no class: information only
    $max = if ($rows.ContainsKey($class)) { $rows[$class] } else { [int] $default }
    $n = $counts[$class]
    if ($n -gt $max) { $over.Add([pscustomobject]@{ Class = $class; Hosts = $n; Budget = $max; Listed = $rows.ContainsKey($class) }) }
}
foreach ($class in ($rows.Keys | Sort-Object)) {
    $n = [int] $counts[$class]
    if ($n -lt $rows[$class]) { $lowerable.Add([pscustomobject]@{ Class = $class; Hosts = $n; Budget = $rows[$class] }) }
}
$unattributed = [int] $counts['-']

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("Host budget: $bffStarts BFF host(s) in $($counts.Count) class(es) from $($files.Count) ledger file(s); $($rows.Count) budget row(s), default $default per class.")
if ($unattributed -gt 0 -and -not $rows.ContainsKey('-')) {
    $lines.Add("Information: $unattributed BFF host(s) were started outside a test (fixture constructor or static initializer) and belong to no class.")
}
if ($over.Count -gt 0) {
    $lines.Add('')
    $lines.Add("OVER BUDGET ($($over.Count) class(es)):")
    foreach ($o in ($over | Sort-Object { $_.Hosts - $_.Budget } -Descending)) {
        $where = if ($o.Listed) { 'budget row' } else { 'default, not listed' }
        $lines.Add(("  {0}: {1} hosts, budget {2} ({3})" -f $o.Class, $o.Hosts, $o.Budget, $where))
    }
}
if ($lowerable.Count -gt 0) {
    $lines.Add('')
    $lines.Add("Can be lowered ($($lowerable.Count) row(s); information only, the phase close-out task edits host-budget.json):")
    foreach ($l in $lowerable) { $lines.Add(("  {0}: {1} hosts, budget {2}" -f $l.Class, $l.Hosts, $l.Budget)) }
}
$verdict = if ($over.Count -gt 0) { 'FAIL' } else { 'PASS' }
$lines.Add('')
$lines.Add("Verdict: $verdict")

$lines | ForEach-Object { Write-Host $_ }
if ($over.Count -gt 0 -and $env:GITHUB_ACTIONS -eq 'true') {
    foreach ($o in $over) { Write-Host "::error::host-budget: $($o.Class) started $($o.Hosts) BFF hosts, budget $($o.Budget)" }
}
if ($SummaryPath) {
    $summary = @("### Test host budget: $verdict", '', '```', ($lines -join "`n"), '```', '') -join "`n"
    [IO.File]::AppendAllText((Resolve-FullPath $SummaryPath), $summary)
}

exit ($over.Count -gt 0 ? 1 : 0)
