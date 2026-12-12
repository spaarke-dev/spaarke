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

    LEDGER FORMAT (tab separated, one line per event; "start" and "stop" lines are used):
        start <TAB> host id <TAB> utc <TAB> kind <TAB> build ms <TAB> test class <TAB> test method
        stop  <TAB> host id <TAB> utc <TAB> requests <TAB> test class <TAB> test method
    kind is "bff" (the API's own Program) or "slim" (a host a test builds itself). Only "bff" hosts are counted.
    The test class is "-" when no test was running. xUnit builds a test class (its constructor and InitializeAsync)
    before it names the test, and disposes it after, so a host a test-class constructor builds per test starts with
    "-" and stops with its test: such a host is charged to the class on its stop line. A host whose stop line also
    says "-" (a class or collection fixture's host: built before the class's first test, disposed after its last),
    or that never stopped, belongs to no class: it is reported as information and never fails (unless the budget
    lists class "-"). A stop line of the older 4-column format names no test, so its host stays with no class.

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
    One or more ledger files or wildcard patterns. A shell that expands the pattern itself (bash; pwsh on Linux
    and macOS, for the arguments of a native command such as `pwsh -File`) passes each match as its own argument:
    the matches after the first are taken as ledger files too. The same file named twice is counted once.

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
# No positional binding: with it, the second file of an expanded pattern bound to -BudgetPath or -SummaryPath
# (2026-12-10, #4046: the nightly Pester run on Linux compared one shard's ledger and appended its summary to the other).
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)]
    [string[]] $LedgerPath,

    [string] $BudgetPath,

    [string] $SummaryPath,

    [ValidateRange(1, 100)]
    [int] $MinLedgerFiles = 1,

    # The rest of an expanded pattern (see LedgerPath). Any other stray argument lands here too and, matching no
    # file, stops the comparison (exit 2).
    [Parameter(ValueFromRemainingArguments)]
    [string[]] $MoreLedgerPath
)

$ErrorActionPreference = 'Stop'

# Any error nobody handled means the comparison could not run: exit 2, never 1 (1 is OVER BUDGET).
trap {
    Write-Host "host-budget: cannot compare: $_"
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error::host-budget: cannot compare: $_" }
    exit 2
}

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
foreach ($pattern in @($LedgerPath) + @($MoreLedgerPath | Where-Object { $_ })) {
    $full = Resolve-FullPath $pattern
    $matched = @(Get-ChildItem -Path $full -File -ErrorAction SilentlyContinue)
    if ($matched.Count -eq 0) { Stop-Comparison "no ledger file matches '$pattern'" }
    $files += $matched
}
# A file named twice (a pattern and one of its matches) would count its hosts twice and stand in for a missing shard.
$files = @($files | Sort-Object FullName -Unique -CaseSensitive)

if ($files.Count -lt $MinLedgerFiles) {
    Stop-Comparison "expected at least $MinLedgerFiles ledger file(s), found $($files.Count) ($(($files | ForEach-Object Name) -join ', ')): a test shard left no ledger"
}

$counts = @{}   # class -> bff hosts
$bffStarts = 0
$slimStarts = 0
$chargedAtStop = 0   # hosts started outside a test, charged to the class whose test stopped them
foreach ($file in $files) {
    # BFF hosts of this file that started outside a test, by host id, waiting for their stop line. Host ids are per
    # process, so the wait is per file; an id that starts again (a second run appended to the file) closes the first.
    $pending = @{}
    foreach ($line in [IO.File]::ReadLines($file.FullName)) {
        if ($line.StartsWith("stop`t", [StringComparison]::Ordinal)) {
            $c = $line.Split("`t")
            if ($c.Length -lt 4) { Stop-Comparison "malformed stop line in $($file.Name) (expected 4 or 6 tab-separated columns): $line" }
            if (-not $pending.ContainsKey($c[1])) { continue }
            $pending.Remove($c[1])
            $class = if ($c.Length -ge 6 -and $c[4] -ne '-') { $c[4] } else { '-' }
            if ($class -ne '-') { $chargedAtStop++ }
            $counts[$class] = 1 + [int] $counts[$class]
            continue
        }
        if (-not $line.StartsWith("start`t", [StringComparison]::Ordinal)) { continue }
        $c = $line.Split("`t")
        if ($c.Length -lt 7) { Stop-Comparison "malformed start line in $($file.Name) (expected 7 tab-separated columns): $line" }
        if ($c[3] -eq 'slim') { $slimStarts++; continue }
        if ($c[3] -ne 'bff') { Stop-Comparison "unknown host kind '$($c[3])' in $($file.Name): $line" }
        $bffStarts++
        if ($pending.ContainsKey($c[1])) { $pending.Remove($c[1]); $counts['-'] = 1 + [int] $counts['-'] }
        if ($c[5] -eq '-') { $pending[$c[1]] = $true; continue }
        $counts[$c[5]] = 1 + [int] $counts[$c[5]]
    }
    # Never stopped (not disposed): no class to charge.
    if ($pending.Count -gt 0) { $counts['-'] = $pending.Count + [int] $counts['-'] }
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
if ($chargedAtStop -gt 0) {
    $lines.Add("Information: $chargedAtStop BFF host(s) were started outside a test and charged to the class whose test disposed them (test-class constructor or InitializeAsync).")
}
if ($unattributed -gt 0 -and -not $rows.ContainsKey('-')) {
    $lines.Add("Information: $unattributed BFF host(s) were started outside a test and belong to no class (a class or collection fixture or a static initializer built and disposed them outside every test, or nothing disposed them).")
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
