#!/usr/bin/env pwsh
<#
.SYNOPSIS
    The decisions of .github/workflows/ci-master-full-tests.yml: which master commit to test, and the commit status
    that records the result.

.DESCRIPTION
    -Mode Decide (read-only; needs a master checkout with full history). Writes the outputs `run` and `sha`.
      workflow_dispatch  the commit in -Sha. It must be a full SHA that is on master; always runs.
      schedule           the checked-out master commit. Does not run when that commit already has a green full run, or
                         when nothing that the router's `dotnet_tests` filter lists changed since the last green one.
                         Runs in every other case, also when a newer commit than the last green one has a result that
                         is not green, and when a lookup fails.
    -Mode Pending        writes the status `pending` on -Sha.
    -Mode Result         writes `success` only when the shards' verdict is `pass`; `failure` for every other outcome
                         (fail, no-verdict, cancelled, no verdict at all), and then fails this job too.
                         A success whose tests needed the automatic retry says how many in its description.

    A run that tests nothing writes no status.

.NOTES
    Tests: tests/scripts/Master-Full-Tests.Tests.ps1. Every value from the workflow arrives through env.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Decide', 'Pending', 'Result')] [string] $Mode,
    [string] $Repo = $env:GITHUB_REPOSITORY,
    [string] $EventName = $env:GITHUB_EVENT_NAME,
    [string] $Ref = $env:GITHUB_REF,
    [string] $Sha = $env:TEST_SHA,
    # Result: the reusable workflow's `unit-tests-result` output and the result of the job that called it.
    [string] $Verdict = $env:VERDICT,
    [string] $TestsResult = $env:TESTS_RESULT,
    # Result: how many tests passed only on the automatic retry. Text only; it never changes the state.
    [string] $Retried = $env:RETRIED,
    [string] $RunUrl = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'master-full-tests-lib.ps1')

function Add-Summary([string] $Text) {
    Write-Host $Text
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $Text -Encoding utf8 }
}

function Assert-FullSha([string] $Value) {
    if ($Value -cnotmatch '\A[0-9a-f]{40}\z') { throw 'The commit must be a full 40-character lower-case SHA.' }
}

# Whether the hourly run has something to test: Run and Reason.
function Get-HourlyDecision([string] $Newest) {
    try {
        $history = Get-MasterTestHistory -Repo $Repo -Revision $Newest
        $last = $history[-1]
        if ($last.State -ne 'SUCCESS') { return @{ Run = $true; Reason = "No green full run found in the last $($history.Count) master commits." } }
        if ($last.Sha -eq $Newest) { return @{ Run = $false; Reason = "No new commit since the last green run ($Newest)." } }
        $open = @($history | Where-Object { $_.State -and $_.State -ne 'SUCCESS' })
        if ($open.Count -gt 0) {
            return @{ Run = $true; Reason = "The last result on $($open[0].Sha) is $($open[0].State.ToLowerInvariant()), after the last green run ($($last.Sha))." }
        }
        $paths = @((Get-DotnetTestPath (Join-Path $PSScriptRoot '..' '..' '.github' 'workflows' 'ci-router.yml')) | ForEach-Object { ":(literal,top)$($_.Path)" })
        git diff --quiet --no-renames --no-ext-diff $last.Sha $Newest -- @paths
        if ($LASTEXITCODE -eq 0) {
            return @{ Run = $false; Reason = "No server change since the last green run ($($last.Sha)). The newest commit, $Newest, was not tested itself." }
        }
        if ($LASTEXITCODE -ne 1) { throw "git diff exited $LASTEXITCODE" }
        return @{ Run = $true; Reason = "Server code or tests changed since the last green run ($($last.Sha))." }
    } catch {
        Write-Host "::warning::Could not tell whether master changed since the last green run, so the tests run: $($_.Exception.Message)"
        return @{ Run = $true; Reason = 'It could not be determined whether anything changed since the last green run.' }
    }
}

function Set-FullTestStatus([string] $State, [string] $Description) {
    Assert-FullSha $Sha
    Invoke-Gh -GhArgs @('api', '-X', 'POST', "repos/$Repo/statuses/$Sha", '-f', "state=$State", '-f', "context=$FullTestStatusContext",
        '-f', "description=$Description", '-f', "target_url=$RunUrl") | Out-Null
}

switch ($Mode) {
    'Decide' {
        # From another branch the shard list, and so the meaning of `success`, would be that branch's.
        if ($Ref -cne 'refs/heads/master') { throw 'Start this workflow on master (--ref master); the commit to test goes in the sha input.' }
        if ($EventName -eq 'workflow_dispatch') {
            Assert-FullSha $Sha
            git merge-base --is-ancestor "$Sha^{commit}" HEAD
            if ($LASTEXITCODE -ne 0) { throw "Commit $Sha is not on master." }
            $d = @{ Run = $true; Reason = 'Started by hand: every shard runs.' }
        } elseif ($EventName -eq 'schedule') {
            $Sha = "$(git rev-parse HEAD)".Trim()
            Assert-FullSha $Sha
            $d = Get-HourlyDecision $Sha
        } else { throw "No rule for event '$EventName'." }

        if ($env:GITHUB_OUTPUT) { "run=$($d.Run.ToString().ToLowerInvariant())", "sha=$Sha" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
        if ($d.Run) { Add-Summary "### Testing $Sha`n`n$($d.Reason)" }
        else { Add-Summary "### Nothing was tested`n`n$($d.Reason)`n`nThis run is not evidence for any commit. The evidence is the commit status ``$FullTestStatusContext``." }
    }
    'Pending' { Set-FullTestStatus 'pending' 'Running every unit test shard.' }
    'Result' {
        $ok = $Verdict -ceq 'pass' -and $TestsResult -ceq 'success'
        $state, $text = if ($ok) { 'success', 'Every unit test shard ran and passed.' }
            elseif ($Verdict -ceq 'fail') { 'failure', 'A unit test shard failed or lost its verdict.' }
            elseif ($Verdict -cin 'no-verdict', 'cancelled') { 'failure', 'A unit test shard was cancelled or timed out.' }
            else { 'failure', 'The unit tests did not finish: no complete result.' }
        if ($ok -and $Retried -cmatch '\A[1-9][0-9]{0,5}\z') {
            $text = "Every unit test shard passed; $Retried $(if ($Retried -eq '1') { 'test' } else { 'tests' }) needed a retry."
        }
        Set-FullTestStatus $state $text
        Add-Summary "### Full unit tests of ${Sha}: $state`n`n$text Written as the commit status ``$FullTestStatusContext``."
        if (-not $ok) { Write-Host "::error::$text"; exit 1 }
    }
}

exit 0   # `git diff --quiet` exits 1 when something changed; that must not become the step's exit code
