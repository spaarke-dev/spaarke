<#
.SYNOPSIS
    Decides three quality-alert statuses for master: router-master, from the CI Router workflow
    (ci-router.yml, name "CI"); tier2-master/full-unit-tests and tier2-master/hourly-run, from the
    commit statuses that ci-master-full-tests.yml writes.

.DESCRIPTION
    Called by .github/workflows/master-ci-alert.yml (workflow_run on "CI" and "Master Full Tests"
    completed). Read-only: it only reads runs, their jobs, their unit-test verdict artifacts and
    commit statuses. The quality-alert action does the writing. Every evaluation decides all three
    statuses, whichever run triggered it, because GitHub drops a waiting evaluation for a newer one.

    WHAT IS EVALUATED. Not one run, but master's current state: the newest -Window completed
    push runs of the workflow on master, newest first. Each check is decided from the most
    recent run that EXECUTED it (conclusion other than `skipped`). One run is not enough:
      - a docs-only push skips Tier 1 entirely and reports a green Router, so judging that run
        alone would close an alert while master still does not compile;
      - path-gated jobs (Auth Smoke, DataGrid gate, ...) run only when their paths change, so a
        later run that did not touch those paths says nothing about them;
      - runs finish out of order (a slow BFF run can complete after a newer client-only run),
        so the triggering run is not necessarily the newest.

    router-master
      failing  any job outside Tier 2 (Classify, prereqs, Router, every Tier 1 job) whose most
               recent execution in the window ended anything but success / neutral. Cancelled
               is failing on purpose: a job that hits timeout-minutes reports cancelled, and a
               check that did not finish is not a pass. Also failing when the newest run
               concluded non-success without starting any job (e.g. startup_failure).
      ok       every such job's most recent execution passed.

    tier2-master/full-unit-tests
      Since 2026-12-25 a push does not run the shards; ci-master-full-tests.yml does, hourly on the
      newest master commit and by hand on any. It runs every shard and records the outcome as the
      commit status `master-full-unit-tests`. The newest master commit with a finished status
      decides, by its place on master and not by when the run ended: a manual run of an older
      commit neither closes nor opens the alert for a newer one.
      failing  that status is not `success`. The alert names the shards and lists the merges since
               the last green full run. Also when that commit did not compile: the status is the
               evidence a deploy needs, so it is red too.
      ok       that status is `success`.
      Shards of a push run count only for commits newer than that one, or while no commit has a
      finished status: the runs from before 2026-12-25, and those with the repository variable
      CI_MASTER_TESTS_EVERY_PUSH. Each is then judged from its most recent run in which master
      compiled, by the verdict file it uploaded (tier2-unit-verdict-<config>-<shard>): anything
      but `pass`, or no file, is failing.
      skip     neither exists.

    tier2-master/hourly-run
      failing  a change to the router's `dotnet_tests` paths has been on master for more than
               -StaleHours, and neither that commit nor a newer one has a finished status: the
               hourly run does not start, does not finish, or skips when it must not. Checked here
               because this runs after every push and after every hourly run, and a push still
               triggers it when GitHub's schedules do not.
      ok       otherwise.

    All statuses are `skip` when the triggering run is not a completed push, hourly or manual run
    on master.
    Every gh call is retried (3 attempts); if one still fails the script throws, and the
    workflow raises the master-ci-alert/evaluation alert instead of staying silent.

    A FAILING JOB THAT LEAVES THE WINDOW STAYS FAILING. The window (default 100 master runs)
    only sees a path-gated job when it executed recently, so a job that failed and was not
    re-executed would drop out and its alert would close as "Recovered" while master is still
    red. To prevent that the script also reads the OPEN alert issue ("Quality alert: <check>",
    the exact title .github/actions/quality-alert writes). Every job that issue lists as failing,
    and that no run in the window executed, is reported as still failing with "has not executed
    since <oldest run in the window>". The alert closes only once the job executes again and
    passes. The same holds for a shard while no commit has a finished full-run status; such a
    status covers every shard. Conversely, a job that failed and was then renamed or removed
    never executes again: close its alert by hand (the alert text says so).

    NEWER RUN STILL RUNNING. If a master push run newer than the evaluated one is queued or in
    progress (a re-run, or an out-of-order finish), `ok` is reported as `skip`: an alert is not
    closed on a state that is about to be superseded. For tier2-master/full-unit-tests that is an
    hourly or manual run, and a push run only while push runs carry shards. `failing` is
    unaffected. Not applied with -AsOf (a replay judges the past).

.PARAMETER RunId
    The triggering run, of "CI" or "Master Full Tests". It is also the window's end with -AsOf.

.PARAMETER Repo
    owner/name. Defaults to $env:GITHUB_REPOSITORY.

.PARAMETER Window
    How many completed master push runs to look back over (default 100, max 100).

.PARAMETER RouterAlertBodyPath
    Test/replay override: read the open router-master alert body from this file instead of
    GitHub. An empty file means "no open alert".

.PARAMETER Tier2AlertBodyPath
    Same, for tier2-master/full-unit-tests.

.PARAMETER StaleHours
    How long a server change may stay on master without a full run (default 4).

.PARAMETER AsOf
    Evaluate master as it was when RunId was created (the window ends at RunId) instead of
    master's current state. For replaying past runs locally. Commit statuses are read as they are
    now: GitHub does not say what they were.

.OUTPUTS
    With $env:GITHUB_OUTPUT set: router_status, router_summary, tier2_status, tier2_summary,
    tier2_run_url, hourly_status, hourly_summary, run_url, note. Without it (local run): the same values printed.

.EXAMPLE
    pwsh scripts/ci/master-ci-verdict.ps1 -RunId 37775675230 -Repo spaarke-dev/spaarke -AsOf

.NOTES
    Requires gh (authenticated; GH_TOKEN in CI with actions: read and statuses: read).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [long] $RunId,
    [string] $Repo = $env:GITHUB_REPOSITORY,
    [ValidateRange(1, 100)] [int] $Window = 100,
    [ValidateRange(1, 48)] [int] $StaleHours = 4,
    [switch] $AsOf,
    [string] $RouterAlertBodyPath,
    [string] $Tier2AlertBodyPath
)

$ErrorActionPreference = 'Stop'
if (-not $Repo) { throw 'Repo is required (or set GITHUB_REPOSITORY).' }
. (Join-Path $PSScriptRoot 'master-full-tests-lib.ps1')   # gh calls, commit statuses, the dotnet_tests paths
$RouterWorkflow = 'ci-router.yml'

$out = [ordered]@{
    router_status  = 'skip'
    router_summary = ''
    tier2_status   = 'skip'
    tier2_summary  = ''
    tier2_run_url  = ''
    hourly_status  = 'skip'
    hourly_summary = ''
    run_url        = ''
    note           = ''
}

function Write-VerdictOutput {
    if ($env:GITHUB_OUTPUT) {
        foreach ($k in $out.Keys) {
            $delim = "EOF_$([guid]::NewGuid().ToString('N'))"
            Add-Content -Path $env:GITHUB_OUTPUT -Value "$k<<$delim`n$($out[$k])`n$delim" -Encoding utf8
        }
    }
    foreach ($k in $out.Keys) { Write-Output "---- $k`n$($out[$k])" }
}

function Get-RunJob([long] $Id) {
    $r = Invoke-Gh -GhArgs @('api', '--paginate', "repos/$Repo/actions/runs/$Id/jobs?per_page=100&filter=latest",
        '--jq', '.jobs[] | {name, conclusion, html_url}')
    $list = @()
    foreach ($line in $r.Lines) {
        if ($line -is [string] -and $line.Trim()) { $list += ($line | ConvertFrom-Json) }
    }
    return , $list
}

function Get-RunLabel($r) {
    $sha = $r.head_sha.Substring(0, 9)
    $title = (($r.head_commit.message -split "`n")[0]).Trim()
    return "``$sha`` ($title)"
}

# The body of the OPEN quality-alert issue for a check, or '' when none is open. The title is
# the one .github/actions/quality-alert writes: "<emoji> Quality alert: <check>" (matched by its
# stable suffix so the emoji's console encoding cannot matter). OverridePath: a file to read
# instead (tests and replays). An unreadable GitHub listing throws, so the evaluation alert is raised.
$script:openAlerts = $null
function Get-OpenAlertBody([string] $Check, [string] $OverridePath) {
    if ($OverridePath) { return ((Get-Content -Path $OverridePath -Raw -ErrorAction Stop) + '').Trim() }
    if ($null -eq $script:openAlerts) {
        $script:openAlerts = @(Invoke-GhJson @('issue', 'list', '-R', $Repo, '--label', 'quality-alert', '--state', 'open',
            '--limit', '300', '--json', 'number,title,body'))
    }
    $mine = @($script:openAlerts | Where-Object { $_.title -like "*Quality alert: $Check" } | Sort-Object -Property number)
    if ($mine.Count -eq 0) { return '' }
    return ([string]$mine[0].body)
}

# Names the alert body lists as failing: lines of the form  - <Kind> `name` ...  (Kind = Job | Shard).
# Our own summaries are the only writer, and they always use this shape.
function Get-FailingName([string] $Body, [string] $Kind) {
    $names = @()
    foreach ($m in [regex]::Matches($Body, "(?m)^- $Kind ``(?<n>[^``]+)``")) { $names += $m.Groups['n'].Value }
    return @($names | Select-Object -Unique)
}

# ------------------------------------------------------------------ the triggering run
$trigger = Invoke-GhJson @('api', "repos/$Repo/actions/runs/$RunId")
if ($trigger.head_branch -ne 'master' -or $trigger.event -notin 'push', 'schedule', 'workflow_dispatch') {
    $out.run_url = $trigger.html_url
    $out.note = "Run $RunId is $($trigger.event) on $($trigger.head_branch), not a run on master; nothing to decide."
    Write-VerdictOutput; exit 0
}
if ($trigger.status -ne 'completed') {
    $out.run_url = $trigger.html_url
    $out.note = "Run $RunId is $($trigger.status), not completed; nothing to decide."
    Write-VerdictOutput; exit 0
}

# ------------------------------------------------------------------ the window
$query = "repos/$Repo/actions/workflows/$RouterWorkflow/runs?branch=master&event=push&status=completed&per_page=$Window"
if ($AsOf) {
    # ConvertFrom-Json turns timestamps into DateTime; the API wants ISO 8601 UTC.
    $end = ([datetime]$trigger.created_at).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    $query += '&created=' + [uri]::EscapeDataString("<=$end")
}
$runs = @((Invoke-GhJson @('api', $query)).workflow_runs | Sort-Object -Property created_at -Descending)
if ($runs.Count -eq 0) { throw "No completed push run of $RouterWorkflow on master was listed." }
$newest = $runs[0]
$out.run_url = $newest.html_url
$out.note = "Evaluated the $($runs.Count) newest completed master push runs (newest: run $($newest.id), $(Get-RunLabel $newest)); each check is judged from the most recent run that executed it."

$oldest = $runs[$runs.Count - 1]
$windowLabel = "the newest $($runs.Count) master runs (back to $(Get-RunLabel $oldest))"

# A newer master run that is still queued or running will supersede this verdict. Closing an
# alert now would be undone (or wrongly stand) a few minutes later, so `ok` is held back below.
# Runs older than 3 h are ignored so a stuck run cannot hold alerts open forever. Not with -AsOf.
$newerPending = @()
$fullPending = @()
if (-not $AsOf) {
    foreach ($st in 'queued', 'pending', 'in_progress') {
        # 404: the workflow is not on master yet (a local replay from a branch).
        $pr = Invoke-Gh -GhArgs @('api', "repos/$Repo/actions/workflows/$FullTestWorkflow/runs?branch=master&status=$st&per_page=20") -AllowPattern 'HTTP 404'
        if (-not $pr.Ok) { break }
        $fullPending += @(($pr.Lines | Out-String | ConvertFrom-Json).workflow_runs | Where-Object {
            $_.id -ne $RunId -and ([datetime]$_.created_at) -gt (Get-Date).AddHours(-3)
        })
    }
    foreach ($st in 'queued', 'in_progress') {
        $pr = Invoke-GhJson @('api', "repos/$Repo/actions/workflows/$RouterWorkflow/runs?branch=master&event=push&status=$st&per_page=20")
        $newerPending += @($pr.workflow_runs | Where-Object {
            ([datetime]$_.created_at) -gt ([datetime]$newest.created_at) -and ([datetime]$_.created_at) -gt (Get-Date).AddHours(-3)
        })
    }
}

# ------------------------------------------------------------------ the full runs
# Newest first, back to the last green full run. $full: the newest commit with a finished result.
$history = Get-MasterTestHistory -Repo $Repo -Revision $(if ($AsOf) { $trigger.head_sha } else { 'refs/heads/master' })
$green = if ($history[-1].State -eq 'SUCCESS') { $history[-1] } else { $null }
$untested = @(); $full = $null
foreach ($c in $history) {
    if ($c.State -and $c.State -notin 'PENDING', 'EXPECTED') { $full = $c; break }
    $untested += $c
}

$passing = @('success', 'neutral')
# The prefix is the calling job: `Tier 2 (Advisory)` in ci-router.yml, `Unit tests of <sha>` in ci-master-full-tests.yml.
$shardPattern = '^[^/]+ / Full Unit Tests \((?<config>[^)]+)\) / (?<shard>.+)$'
$jobState = [ordered]@{}     # job name   -> latest execution (outside Tier 2)
$shardState = [ordered]@{}   # shard name -> latest execution in a run where master compiled
$startupProblem = $null

for ($i = 0; $i -lt $runs.Count; $i++) {
    $r = $runs[$i]
    $jobs = Get-RunJob ([long]$r.id)
    if ($i -eq 0 -and $jobs.Count -eq 0 -and $r.conclusion -notin @('success', 'neutral', 'skipped')) {
        $startupProblem = "The newest master run $(Get-RunLabel $r) concluded **$($r.conclusion)** before any job started ([run]($($r.html_url)))."
    }
    $compileBroken = @($jobs | Where-Object {
        $_.name -like '*Compile*' -and $_.conclusion -ne 'skipped' -and $_.conclusion -notin $passing
    }).Count -gt 0
    foreach ($j in $jobs) {
        if ($j.conclusion -eq 'skipped') { continue }   # did not execute in this run
        if ($j.name -like 'Tier 2 (Advisory)*') {
            if (-not $compileBroken -and $j.name -match $shardPattern -and -not $shardState.Contains($j.name) -and
                (-not $full -or $r.head_sha -in $untested.Sha)) {
                $shardState[$j.name] = [pscustomobject]@{
                    Config = $Matches['config']; Shard = $Matches['shard']; Job = $j; Run = $r
                }
            }
            continue
        }
        if (-not $jobState.Contains($j.name)) {
            $jobState[$j.name] = [pscustomobject]@{ Job = $j; Run = $r }
        }
    }
}

# ---------------------------------------------------------------- router-master
$reasons = @()
if ($startupProblem) { $reasons += $startupProblem }
foreach ($name in $jobState.Keys) {
    $s = $jobState[$name]
    if ($s.Job.conclusion -notin $passing) {
        $c = if ($s.Job.conclusion) { $s.Job.conclusion } else { 'no conclusion' }
        $reasons += "Job ``$name`` concluded **$c** on its most recent master run, $(Get-RunLabel $s.Run) ([log]($($s.Job.html_url)))."
    }
}

# A job the open alert lists as failing that no run in the window executed: its last known
# state is red, so it stays red. (The window would otherwise forget it and close the alert.)
$routerBody = Get-OpenAlertBody 'router-master' $RouterAlertBodyPath
$carriedJobs = @(Get-FailingName $routerBody 'Job' | Where-Object { -not $jobState.Contains($_) })
foreach ($name in $carriedJobs) {
    $reasons += "Job ``$name`` was failing and has **not executed since** $windowLabel; its last known result is still red. It needs a run that executes it and passes. If the job was renamed or removed, close this alert by hand."
}

if ($reasons.Count -gt 0) {
    $out.router_status = 'failing'
    $out.router_summary = @(
        'Master is red in the CI Router, the required check.'
        ''
        ($reasons | ForEach-Object { "- $_" })
        ''
        'Every branch cut from master now starts red. A cancelled job is what a timeout reports and counts as failing.'
        'This alert closes itself once every job listed has executed again and passed on a later master run. A path-gated job runs only when its paths change, so it can stay listed for a long time; it is never dropped just because it has not run. A job that was renamed or removed never runs again: close the alert by hand.'
    ) -join "`n"
} elseif ($jobState.Count -gt 0) {
    $out.router_status = 'ok'
    $out.router_summary = "All $($jobState.Count) Router and Tier 1 jobs passed on their most recent master run (newest master run: $(Get-RunLabel $newest))."
}

# ---------------------------------------------------- tier2-master/full-unit-tests
$pushShards = $shardState.Count
$tier2Pending = @($fullPending) + @(if (-not $full -or $pushShards) { $newerPending })
$bad = @(); $merges = @()
$out.tier2_run_url = $out.run_url
if ($full -and $full.State -ne 'SUCCESS') {
    if ($full.Url) { $out.tier2_run_url = $full.Url }
    $bad += "The full run on ``$($full.Sha.Substring(0, 9))`` (``$($full.Title)``) ended **$($full.State.ToLowerInvariant())**: $($full.Description) ([run]($($full.Url)))"
    # Its shards go through the same verdict files as those of a push run, to be named below.
    if ($full.Url -match '/actions/runs/(\d+)') {
        $fullRun = [pscustomobject]@{ id = $Matches[1]; head_sha = $full.Sha; head_commit = [pscustomobject]@{ message = $full.Title }; html_url = $full.Url }
        foreach ($j in (Get-RunJob ([long]$fullRun.id))) {
            if ($j.conclusion -ne 'skipped' -and $j.name -match $shardPattern) {
                $shardState["$($fullRun.id) $($j.name)"] = [pscustomobject]@{ Config = $Matches['config']; Shard = $Matches['shard']; Job = $j; Run = $fullRun }
            }
        }
    }
    $since = @($history | Select-Object -Skip $untested.Count | Where-Object { $_.State -ne 'SUCCESS' })
    $shown = 50
    $merges = @(
        ''
        if ($green) { "Merges since the last green full run (``$($green.Sha.Substring(0, 9))``), newest first:" }
        else { 'No green full run was found; the newest merges up to the tested commit:' }
        ''
        $since | Select-Object -First $shown | ForEach-Object { "- ``$($_.Sha.Substring(0, 9))`` ``$($_.Title)``" }
        if ($since.Count -gt $shown) { "- and $($since.Count - $shown) more" }
    )
}
$tier2Body = Get-OpenAlertBody 'tier2-master/full-unit-tests' $Tier2AlertBodyPath
$shardNames = @($shardState.Values | ForEach-Object { $_.Shard })
# A finished full run covers every shard, so names are carried over only while there is none.
$carriedShards = if ($full) { @() } else { @(Get-FailingName $tier2Body 'Shard' | Where-Object { $_ -notin $shardNames }) }
if (-not $full -and $shardState.Count -eq 0 -and $carriedShards.Count -eq 0) {
    $out.note += ' No master commit has a finished full unit-test run, and no push run in this window ran the shards; the tier2 alert is left as is.'
} else {
    foreach ($name in $carriedShards) {
        $bad += "Shard ``$name`` was failing and has **not executed since** $windowLabel; its last known verdict is still not pass."
    }
    foreach ($group in ($shardState.Values | Group-Object { $_.Run.id })) {
        $rid = $group.Name
        $dir = Join-Path ([IO.Path]::GetTempPath()) "tier2-verdicts-$rid-$([guid]::NewGuid().ToString('N').Substring(0,8))"
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        # "no valid artifacts" is a real answer (every shard of that run lost its verdict); any
        # other failure, after retries, throws and raises the evaluation alert instead of
        # being misreported as crashed shards.
        $dl = Invoke-Gh -GhArgs @('run', 'download', $rid, '-R', $Repo, '-p', 'tier2-unit-verdict-*', '-D', $dir) -AllowPattern 'no valid artifacts'
        if (-not $dl.Ok) { Write-Verbose "run $rid has no tier2 verdict artifacts" }
        foreach ($s in $group.Group) {
            $where = "on $(Get-RunLabel $s.Run) ([log]($($s.Job.html_url)))"
            $file = Get-ChildItem -Path $dir -Recurse -File -Filter "verdict-$($s.Config)-$($s.Shard).txt" -ErrorAction SilentlyContinue | Select-Object -First 1
            if (-not $file) {
                $bad += "Shard ``$($s.Shard)`` has no verdict file $where. The job concluded **$($s.Job.conclusion)**; a missing verdict means the shard was cancelled or crashed before reporting."
                continue
            }
            $v = (Get-Content -Path $file.FullName -Raw).Trim()
            if ($v -ne 'pass') {
                $bad += "Shard ``$($s.Shard)`` verdict **$v** ${where}: a test failed both passes, a failed test was not re-run, or the test host crashed."
            }
        }
        Remove-Item -Recurse -Force -Path $dir -ErrorAction SilentlyContinue
    }

    if ($bad.Count -gt 0) {
        $out.tier2_status = 'failing'
        $out.tier2_summary = @(
            'The full unit tests are not green on master.'
            ''
            ($bad | ForEach-Object { "- $_" })
            $merges
            ''
            'The shard log names the failing tests. On master the tests run hourly on the newest commit and not after every merge, so any merge listed can be the cause.'
            "This alert closes itself once a full run passes on this commit or a newer one. The hourly run repeats until then; to test one commit now: ``gh workflow run $FullTestWorkflow --ref master -f sha=<full SHA>``."
        ) -join "`n"
    } else {
        $out.tier2_status = 'ok'
        $out.tier2_summary = if ($full) { "Every unit-test shard passed in the full run on ``$($full.Sha.Substring(0, 9))`` (``$($full.Title)``)." }
            else { "All $($shardState.Count) Tier 2 unit-test shards passed on their most recent master run." }
    }
}

# ---------------------------------------------------- tier2-master/hourly-run
$now = if ($AsOf) { ([datetime]$trigger.created_at).ToUniversalTime() } else { (Get-Date).ToUniversalTime() }
$old = @($untested | Where-Object { $_.Committed -lt $now.AddHours(-$StaleHours) })
$stale = $false
if ($old.Count -gt 0 -and $full) {
    # The compare API lists at most 300 files; a longer list counts as a change.
    $files = @((Invoke-Gh -GhArgs @('api', "repos/$Repo/compare/$($full.Sha)...$($old[0].Sha)?per_page=1", '--jq', '.files[] | .filename, (.previous_filename // empty)')).Lines |
        Where-Object { $_ -is [string] -and $_ })
    $paths = Get-DotnetTestPath (Join-Path $PSScriptRoot '..' '..' '.github' 'workflows' $RouterWorkflow)
    $stale = $files.Count -ge 300 -or @($files | Where-Object { Test-DotnetTestPath $_ $paths }).Count -gt 0
} elseif ($old.Count -gt 0 -and -not $AsOf) {
    # Never a result: late only once the workflow itself has been on master that long.
    $wf = Invoke-Gh -GhArgs @('api', "repos/$Repo/actions/workflows/$FullTestWorkflow") -AllowPattern 'HTTP 404'
    $stale = $wf.Ok -and ([datetime]($wf.Lines | Out-String | ConvertFrom-Json).created_at).ToUniversalTime() -lt $now.AddHours(-$StaleHours)
}
if ($stale) {
    $out.hourly_status = 'failing'
    $out.hourly_summary = @(
        "Master commit ``$($old[0].Sha.Substring(0, 9))`` (``$($old[0].Title)``) is more than $StaleHours hours old, and neither it nor a newer commit has a finished full unit-test run."
        if ($full) { "Server code or tests changed since the last tested commit, ``$($full.Sha.Substring(0, 9))``." }
        ''
        "The hourly run of ``$FullTestWorkflow`` does not start, does not finish, or skips when it must not. Its newest runs, and the summary that says why each one tested nothing: ``gh run list --workflow $FullTestWorkflow``."
        "To test the newest commit now: ``gh workflow run $FullTestWorkflow --ref master -f sha=$($history[0].Sha)``. This alert closes itself after the next finished full run."
    ) -join "`n"
} else {
    $out.hourly_status = 'ok'
    $out.hourly_summary = "No server change on master has waited more than $StaleHours hours for a full unit-test run."
}

if ($newerPending.Count -gt 0 -and $out.router_status -eq 'ok') {
    $out.router_status = 'skip'
    $out.note += " Not closing router-master: master run $($newerPending[0].id) ($($newerPending[0].status)) is newer than the evaluated run and will re-evaluate when it completes."
}
if ($tier2Pending.Count -gt 0 -and $out.tier2_status -eq 'ok') {
    $out.tier2_status = 'skip'
    $out.note += " Not closing tier2-master/full-unit-tests: run $($tier2Pending[0].id) ($($tier2Pending[0].status)) runs the unit tests and will re-evaluate when it completes."
}
# A re-test replaces the commit's `failure` with `pending`. If that run then ends without a result, the red state must
# not close as recovered; the next hourly run tests again.
$unfinished = @($untested | Where-Object { $_.State })
if ($unfinished.Count -gt 0 -and $out.tier2_status -eq 'ok') {
    $out.tier2_status = 'skip'
    $out.note += " Not closing tier2-master/full-unit-tests: the full run on $($unfinished[0].Sha) has no result yet."
}

Write-VerdictOutput
