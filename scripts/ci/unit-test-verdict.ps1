#!/usr/bin/env pwsh
<#
.SYNOPSIS
    The verdict of one Tier 2 unit-test shard: pass or fail. `fail` fails `CI / Router`.

.DESCRIPTION
    pass = pass 1 clean; or every method that failed pass 1 ran again in pass 2 and passed;
           or every method that failed BOTH passes is in tests/.known-unit-test-failures.json.
    fail = a method failed both passes and is not a known failure; a pass-1 failure did not run
           in pass 2; no test ran; the test host aborted or crashed; a TRX could not be read;
           the known-failures list is malformed; or this script threw.

    FAIL IS THE DEFAULT. The verdict file is written as `fail` before anything is read and is
    overwritten with `pass` only on the last line of the success path, so no exception, parse
    error or early exit can leave a shard without a verdict or with a green one.

    Only a method that failed in pass 1 can count as "failed both passes": the pass-2 filter is
    a substring match, so it also re-runs neighbours (A.Save re-runs A.SaveAll), and a neighbour
    that fails only in pass 2 has failed once.

    A `pass` that needed the retry also writes `retried-<verdict file name>` next to the verdict: the number of
    methods that failed pass 1 and passed pass 2. It is information; the verdict never depends on it.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Pass1Directory,
    [Parameter(Mandatory)][string]$Pass2Directory,
    [Parameter(Mandatory)][string]$VerdictFile,
    # steps.tests.outcome of the pass-1 `dotnet test` step
    [string]$Pass1Outcome = '',
    # steps.classify.outputs.retry_needed
    [string]$RetryNeeded = '',
    # Optional extra methods that must have re-run (';'-separated). The workflows do not pass
    # it: pass 1's own failures are the expected set, and a long list would exceed the 128 KiB
    # limit on one environment string, stopping this script before it could write `fail`.
    [string]$RetryMethods = '',
    [string]$KnownFailuresPath = "tests/.known-unit-test-failures.json"
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'trx-helpers.ps1')

function Write-Verdict([string]$v) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $VerdictFile) | Out-Null
    Set-Content -LiteralPath $VerdictFile -Value $v -NoNewline
    if ($env:GITHUB_OUTPUT) { "verdict=$v" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
}
function Stop-Fail([string]$why) {
    Write-Host "::error::Unit-test verdict: fail — $why"
    Write-Verdict "fail"
    exit 0
}

Write-Verdict "fail"
try {
    # ---- Pass 1 must itself be sound, whatever the retry says.
    $p1Files = Get-TrxFiles $Pass1Directory
    $p1 = @(); $aborted = @()
    foreach ($f in $p1Files) {
        $p1 += @(Read-TrxResults $f.FullName)
        if (Test-TrxAborted $f.FullName) { $aborted += $f.Name }
    }
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value "$($p1.Count) test result(s) in pass 1." }
    if ($p1.Count -eq 0) { Stop-Fail "pass 1 ran no test at all: the build failed, the shard filter matched nothing, or dotnet test crashed" }
    if ($aborted.Count -gt 0) { Stop-Fail "pass 1 test run aborted or crashed in: $($aborted -join ', ')" }

    $p1Failed = @($p1 | Where-Object Outcome -eq 'Failed' | ForEach-Object Method | Sort-Object -Unique)
    if ($p1Failed.Count -eq 0) {
        if ($Pass1Outcome -ne 'success') { Stop-Fail "pass 1 exited with an error but no test is marked Failed — dotnet test likely crashed" }
        Write-Host "Pass 1 clean — shard green"
        Write-Verdict "pass"
        exit 0
    }
    if ($RetryNeeded -ne 'true') { Stop-Fail "$($p1Failed.Count) method(s) failed pass 1 but no retry was requested (classify step did not run?)" }

    # ---- Pass 2
    $p2Files = Get-TrxFiles $Pass2Directory
    if ($p2Files.Count -eq 0) { Stop-Fail "pass 2 produced no TRX — dotnet test likely crashed" }
    $p2 = @(); $p2Aborted = @()
    foreach ($f in $p2Files) {
        $p2 += @(Read-TrxResults $f.FullName)
        if (Test-TrxAborted $f.FullName) { $p2Aborted += $f.Name }
    }
    # A host that dies in pass 2 leaves rows unrun; the rows that did run would read as "passed on retry".
    if ($p2Aborted.Count -gt 0) { Stop-Fail "pass 2 test run aborted or crashed in: $($p2Aborted -join ', ')" }
    # Skipped in pass 2 is not "ran again and passed".
    $p2Ran = @($p2 | Where-Object Outcome -ne 'NotExecuted' | ForEach-Object Method | Sort-Object -Unique)
    $p2Failed = @($p2 | Where-Object Outcome -eq 'Failed' | ForEach-Object Method | Sort-Object -Unique)

    # Every pass-1 failure must have executed again: "did not re-run" is never "passed".
    # The expected set is pass 1's own failures plus whatever the classifier asked for.
    $expected = @(@($p1Failed) + @($RetryMethods -split ';' | Where-Object { $_ }) | Sort-Object -Unique)
    $notReRun = @($expected | Where-Object { $_ -cnotin $p2Ran })
    $failedBoth = @($p1Failed | Where-Object { $_ -cin $p2Failed })
    $onlyPass2 = @($p2Failed | Where-Object { $_ -cnotin $p1Failed })
    if ($onlyPass2.Count -gt 0) {
        Write-Host "::warning::$($onlyPass2.Count) method(s) passed pass 1 and failed only in pass 2 (re-run as neighbours) — failed once, not counted:"
        $onlyPass2 | ForEach-Object { Write-Host "  - $_" }
    }

    $blocking = @()
    if ($failedBoth.Count -gt 0) {
        $split = & (Join-Path $PSScriptRoot 'select-blocking-failures.ps1') -FailedTest $failedBoth -KnownFailuresPath $KnownFailuresPath
        $blocking = @($split.Blocking)
        if ($split.Known.Count -gt 0) {
            Write-Host "::warning::$($split.Known.Count) known failure(s), listed in $KnownFailuresPath — reported, not blocking:"
            $split.Known | ForEach-Object { Write-Host "  - $($_.Test) (#$($_.Issue))" }
        }
    }
    if ($blocking.Count -gt 0) {
        Write-Host "::error::$($blocking.Count) test method(s) failed BOTH passes and are not known failures. Fix the test or the code, or delete the test if what it covers is gone:"
        $blocking | ForEach-Object { Write-Host "  - $_" }
    }
    if ($notReRun.Count -gt 0) {
        Write-Host "::error::$($notReRun.Count) method(s) failed pass 1 and did not execute in pass 2 — inconclusive, treated as failed:"
        $notReRun | ForEach-Object { Write-Host "  - $_" }
    }
    if ($blocking.Count -gt 0 -or $notReRun.Count -gt 0) {
        Write-Verdict "fail"
        exit 0
    }
    Write-Host "No new failure: every pass-1 failure passed on retry or is a known failure"
    $retried = @($p1Failed | Where-Object { $_ -cnotin $p2Failed }).Count
    if ($retried -gt 0) {
        try { Set-Content -LiteralPath (Join-Path (Split-Path -Parent $VerdictFile) "retried-$(Split-Path -Leaf $VerdictFile)") -Value $retried -NoNewline }
        catch { Write-Host "::warning::the number of retried tests could not be written: $($_.Exception.Message)" }
    }
    Write-Verdict "pass"
} catch {
    Write-Host "::error::Unit-test verdict: fail — the verdict could not be computed: $($_.Exception.Message)"
    Write-Verdict "fail"
}
exit 0
