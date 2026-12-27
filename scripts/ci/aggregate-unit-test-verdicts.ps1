#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Aggregates the shard verdict files into the one unit-test result the Router reads.

.DESCRIPTION
    Result (written to GITHUB_OUTPUT as `result`, and returned):
      fail       a shard reported anything but `pass`; or a verdict file is missing although no
                 shard was cancelled (lost artifact, a shard that died before its verdict); or a
                 file is present that is not in -ExpectedShard (the matrix gained a shard).
      no-verdict some verdict is missing because a shard was cancelled or hit its timeout, and
                 no shard that did report said fail. Fails the Router until the failed jobs are re-run.
      cancelled  no shard reported at all and the shard job was cancelled. Fails the Router too.
      pass       every expected shard reported `pass`.

    Every file is read before the cancellation is considered: one timed-out shard must not hide
    a `fail` from another (runs 46114051956, 46113875258, 46075739809).

    `retried` (GITHUB_OUTPUT only): how many test methods passed only on the retry, summed over the shards' `retried-*`
    files. Information for the reader; the result never depends on it.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerdictDirectory,
    [Parameter(Mandatory)][string[]]$ExpectedShard,
    [string[]]$Configuration = @('Debug'),
    # needs.full-unit-tests-shard.result
    [string]$ShardJobResult = ''
)
$ErrorActionPreference = 'Stop'
$result = 'fail'
try {
    $expected = @(foreach ($c in $Configuration) { foreach ($s in $ExpectedShard) { "verdict-$c-$s.txt" } })
    $failed = $false; $missing = 0
    foreach ($name in $expected) {
        $f = Join-Path $VerdictDirectory $name
        if (-not (Test-Path -LiteralPath $f)) { Write-Host "::warning::$name missing"; $missing++; continue }
        $v = (Get-Content -LiteralPath $f -Raw); $v = if ($null -eq $v) { '' } else { $v.Trim() }
        if ($v -ceq 'pass') { Write-Host "${name}: pass" } else { Write-Host "::warning::${name}: $v"; $failed = $true }
    }
    if (Test-Path -LiteralPath $VerdictDirectory) {
        foreach ($f in Get-ChildItem -LiteralPath $VerdictDirectory -Filter 'verdict-*.txt') {
            if ($f.Name -cnotin $expected) { Write-Host "::warning::$($f.Name) is not in this job's shard list — update it to match the matrix"; $failed = $true }
        }
    }
    $cancelled = $ShardJobResult -eq 'cancelled'
    $result =
        if ($failed) { 'fail' }
        elseif ($missing -eq 0) { 'pass' }
        elseif (-not $cancelled) { Write-Host "::error::$missing verdict file(s) missing and no shard was cancelled — treated as fail"; 'fail' }
        elseif ($missing -eq $expected.Count) { Write-Host "::warning::the shard job was cancelled — no verdict"; 'cancelled' }
        else { Write-Host "::warning::$missing shard(s) cancelled or timed out — no verdict; re-run the failed jobs before merge"; 'no-verdict' }
} catch {
    Write-Host "::error::verdicts could not be aggregated: $($_.Exception.Message)"
    $result = 'fail'
}
$retried = 0
foreach ($name in $expected) {
    $text = Get-Content -LiteralPath (Join-Path $VerdictDirectory "retried-$name") -Raw -ErrorAction SilentlyContinue
    if ("$text" -cmatch '\A[0-9]{1,6}\z') { $retried += [int]$text }
}
if ($retried -gt 0) { Write-Host "::warning::$retried test method(s) failed once and passed on the automatic retry" }
if ($env:GITHUB_OUTPUT) { "result=$result", "retried=$retried" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
$result
