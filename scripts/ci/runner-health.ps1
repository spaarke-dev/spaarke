<#
.SYNOPSIS
    Decides the quality-alert statuses for the self-hosted CI runners (-Mode Health), or for a production deploy window
    left open (-Mode Window); checks the disks of the runner VM it runs on (-Mode Disk). ci-self-hosting-r1 task 034;
    spec FR-17; design section 6.5.

.DESCRIPTION
    Called by .github/workflows/runner-health.yml, and by runner-disk.yml for -Mode Disk. Read-only: the quality-alert
    action does the writing.

    Each check has a status: ok | failing | skipped. `skipped` means the check could not be made and is expected not to
    be: nothing is opened AND nothing is closed. A GitHub or Azure API error is never `ok` or `skipped`: the script
    throws after three attempts, so the workflow fails. The checks decided before the error are still written; a check
    that was not decided gets no output, so its alert neither opens nor closes.

    HEALTH checks
      runner-offline      a registered runner is offline in this check and was in the previous one. Every slot restarts
                          after each job and is offline for a few seconds, so a runner counts as offline in a check only
                          if it is still not online on each of 3 re-reads, 20 seconds apart.
      public-repo-runner  the repository is public while any runner is registered (NFR-04).
      no-runners          no runner is registered while CI_SELF_HOSTED is `true`.
      queue-time          median above 2 minutes or p90 above 10 minutes, over the jobs on self-hosted labels of the last
                          24 hours.
      runner-version      a runner has been behind the first newer release of actions/runner for more than 14 days
                          (GitHub stops sending jobs at about 30).
      runner-disk         while CI_SELF_HOSTED is `true`, the latest completed run of runner-disk.yml on master did not
                          succeed, is older than 3 hours, or does not exist. Otherwise `skipped`.

    Listing runners needs the repository permission "Administration: read", which GITHUB_TOKEN cannot have. It comes
    from RUNNER_HEALTH_TOKEN (a fine-grained token for this repository with that one permission). Without that token the
    checks are `skipped`, but only while the repository is public and CI_SELF_HOSTED is not `true` (the state before the
    cutover, when no runner is registered). In any other state a missing token is an error.

    State between two checks (offline runners, queue samples) is the artifact `runner-health-state` of the previous
    scheduled run on master.

    DISK mode (on a runner VM; no status outputs, it fails)
      Throws when used space or used inodes of / or /mnt is above 85%, when /mnt is not mounted, or when df cannot be
      read. It sees only the VM whose slot took the job.

    WINDOW check
      prod-window-left-open  a deploy identity holds a role assignment older than 2 hours on a production scope.
    Its summary names no resource id and no object id: the issue and the log can be public.

.PARAMETER Mode
    Health (default), Window or Disk.

.PARAMETER Repo
    owner/name. Defaults to $env:GITHUB_REPOSITORY.

.PARAMETER SelfHosted
    The value of the repository variable CI_SELF_HOSTED. Defaults to $env:CI_SELF_HOSTED.

.PARAMETER StateDir
    Health: where state.json of this check is written.

.PARAMETER MaxJobRequests
    Health: most runs whose jobs are read in one check (GITHUB_TOKEN allows 1,000 requests an hour in the whole
    repository). Runs not read yet are read by later checks.

.OUTPUTS
    With $env:GITHUB_OUTPUT set: <check>_status and <check>_summary for every decided check (hyphens as underscores;
    the window check is window_status, window_summary).

.NOTES
    Window mode reads PROD_WINDOW_SCOPES and PROD_WINDOW_IDENTITY_OBJECT_IDS (comma or space separated) and needs an
    az session that can read role assignments on those scopes.
#>
[CmdletBinding()]
param(
    [ValidateSet('Health', 'Window', 'Disk')] [string] $Mode = 'Health',
    [string] $Repo = $env:GITHUB_REPOSITORY,
    [string] $SelfHosted = $env:CI_SELF_HOSTED,
    [string] $StateDir = (Join-Path ([IO.Path]::GetTempPath()) 'runner-health-state'),
    [ValidateRange(1, 500)] [int] $MaxJobRequests = 100
)

$ErrorActionPreference = 'Stop'

$medianLimitSeconds = 120
$p90LimitSeconds = 600
$versionGraceDays = 14
$offlineRereads = 3
$offlineRereadSeconds = 20
$windowAgeHours = 2
$stateArtifact = 'runner-health-state'
$workflowFile = 'runner-health.yml'
$selfHostedLabel = '^(self-hosted|spaarke-ci(-light)?)$'
$diskWorkflowFile = 'runner-disk.yml'
$diskLimitPercent = 85
$diskRunMaxAgeHours = 3
$diskMounts = '/', '/mnt'
$now = (Get-Date).ToUniversalTime()

$checks = if ($Mode -eq 'Window') { @('window') } else { @('runner-offline', 'public-repo-runner', 'no-runners', 'queue-time', 'runner-version', 'runner-disk') }
$result = [ordered]@{}

function Set-Check([string] $Name, [string] $Status, [string] $Summary) {
    $result[$Name] = [pscustomobject]@{ Status = $Status; Summary = $Summary }
}

# Writes the checks decided so far; the others get no output, so their alerts stay as they are.
function Write-Result {
    $decided = @($checks | Where-Object { $result.Contains($_) })
    foreach ($name in $decided) {
        $check = $result[$name]
        $key = $name -replace '-', '_'
        if ($env:GITHUB_OUTPUT) {
            $delimiter = "EOF_$([guid]::NewGuid().ToString('N'))"
            Add-Content -Path $env:GITHUB_OUTPUT -Value "${key}_status=$($check.Status)" -Encoding utf8
            Add-Content -Path $env:GITHUB_OUTPUT -Value "${key}_summary<<$delimiter`n$($check.Summary)`n$delimiter" -Encoding utf8
        }
        Write-Host "---- $name : $($check.Status)`n$($check.Summary)"
    }
    if ($env:GITHUB_STEP_SUMMARY -and $decided.Count) {
        $rows = foreach ($name in $decided) { "| ``$name`` | $($result[$name].Status) | $(($result[$name].Summary -split "`n")[0]) |" }
        Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value (@('| Check | Status | Detail |', '|---|---|---|') + $rows) -Encoding utf8
    }
}

# Runs gh or az with retries. Returns the standard output as one string; throws after the last failed attempt.
# Azure error text names the scope and the principal, and the log of this repository can be public: it is not printed.
function Invoke-Cli([string] $Tool, [string[]] $Arguments) {
    $text = $null
    foreach ($delay in 0, 5, 15) {
        if ($delay) { Start-Sleep -Seconds $delay }
        $global:LASTEXITCODE = 0
        $text = @(& $Tool @Arguments 2>&1)
        if ($LASTEXITCODE -eq 0) {
            return (@($text | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] }) -join "`n")
        }
    }
    $detail = if ($Tool -eq 'az') { '(output withheld: it names production resources; run the listing locally)' } else { $text -join "`n" }
    throw "$Tool $($Arguments[0..1] -join ' ') failed after 3 attempts: $detail"
}

# A response without the property the caller reads is not an empty list: it is an error.
function Get-Json([string] $Tool, [string[]] $Arguments, [string] $Property) {
    $json = Invoke-Cli $Tool $Arguments | ConvertFrom-Json
    if ($Property -and -not ($json -and $json.PSObject.Properties[$Property])) {
        throw "$Tool $($Arguments[0..1] -join ' ') returned no '$Property'."
    }
    return $json
}

function ConvertTo-Utc($Value) { return ([datetime]$Value).ToUniversalTime() }

function Format-Utc([datetime] $Value) { return $Value.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }

# ---------------------------------------------------------------------------
# Window mode
# ---------------------------------------------------------------------------
function Test-ProdWindow {
    $scopes = @("$env:PROD_WINDOW_SCOPES" -split '[,\s]+' | Where-Object { $_ })
    $identities = @("$env:PROD_WINDOW_IDENTITY_OBJECT_IDS" -split '[,\s]+' | Where-Object { $_ })
    if ($scopes.Count -eq 0 -or $identities.Count -eq 0) {
        throw 'PROD_WINDOW_SCOPES and PROD_WINDOW_IDENTITY_OBJECT_IDS must both be set.'
    }

    # The ARM list returns the assignments at, above and below the scope, so a grant on one secret is seen too.
    $assignments = @{}
    foreach ($scope in $scopes) {
        $url = "https://management.azure.com$($scope.TrimEnd('/'))/providers/Microsoft.Authorization/roleAssignments?api-version=2022-04-01"
        while ($url) {
            $page = Get-Json 'az' @('rest', '--method', 'get', '--url', $url, '-o', 'json') 'value'
            foreach ($item in @($page.value)) {
                if ($identities -contains $item.properties.principalId) { $assignments[$item.id] = $item.properties }
            }
            $url = $page.nextLink
        }
    }

    $old = @($assignments.Values | Where-Object { -not $_.createdOn -or (ConvertTo-Utc $_.createdOn) -lt $now.AddHours(-$windowAgeHours) })
    if ($old.Count -eq 0) {
        Set-Check 'window' 'ok' "No deploy identity holds a role assignment older than $windowAgeHours hours."
        return
    }
    $ages = foreach ($a in $old) {
        if ($a.createdOn) { '{0:n1} hours' -f ($now - (ConvertTo-Utc $a.createdOn)).TotalHours } else { 'unknown' }
    }
    Set-Check 'window' 'failing' (@(
            "$($old.Count) role assignment(s) of a production deploy identity are older than $windowAgeHours hours (age: $($ages -join ', '))."
            ''
            'Act at once. `az login`, then `scripts/deploy/Open-ProdDeployWindow.ps1 -CloseOnly` with that identity''s'
            '`-GitHubEnvironment`, `-ClientId` and `-Scope` (projects/ci-self-hosting-r1/notes/prod-window-owner-steps.md).'
        ) -join "`n")
}

# ---------------------------------------------------------------------------
# Disk mode
# ---------------------------------------------------------------------------
function Test-RunnerDisk {
    $problems = @()
    foreach ($mount in $diskMounts) {
        # A header line, then: mount point of the file system that holds the path, used %, used inode %.
        $line = (Invoke-Cli 'df' @('--output=target,pcent,ipcent', $mount)) -split "`n" | Where-Object { $_.Trim() } | Select-Object -Last 1
        if ($line -notmatch '^\s*(?<target>/\S*)\s+(?<used>\d+)%\s+(?<inodes>\d+)%\s*$') {
            throw "df $mount returned no percentages: '$line'."
        }
        $target = $Matches.target
        $used = [int]$Matches.used
        $inodes = [int]$Matches.inodes
        # An unmounted data disk leaves a directory on the OS disk, and df then answers for /.
        if ($target -ne $mount) {
            $problems += "$mount is not mounted (the path is on $target)."
            continue
        }
        Write-Host "$mount : $used% of the space and $inodes% of the inodes used (limit $diskLimitPercent)."
        if ($used -gt $diskLimitPercent) { $problems += "$mount is $used% full (limit $diskLimitPercent%)." }
        if ($inodes -gt $diskLimitPercent) { $problems += "$mount has $inodes% of its inodes used (limit $diskLimitPercent%)." }
    }
    if ($problems.Count) {
        foreach ($problem in $problems) { Write-Host "::error title=Runner disk::$env:RUNNER_NAME : $problem" }
        throw "Runner disk check failed: $($problems -join ' ')"
    }
}

# ---------------------------------------------------------------------------
# Health mode
# ---------------------------------------------------------------------------
# The result of the latest completed runner-disk run: a run still waiting or running says nothing yet.
function Test-DiskRun {
    if ($SelfHosted -ne 'true') {
        Set-Check 'runner-disk' 'skipped' "CI_SELF_HOSTED is not true: $diskWorkflowFile does not run."
        return
    }
    $runs = @((Get-Json 'gh' @('api', "repos/$Repo/actions/workflows/$diskWorkflowFile/runs?branch=master&per_page=20") 'workflow_runs').workflow_runs)
    $last = $runs | Where-Object { $_.status -eq 'completed' } |
        Sort-Object { ConvertTo-Utc $_.updated_at } -Descending | Select-Object -First 1
    if (-not $last) {
        Set-Check 'runner-disk' 'failing' "No completed run of ``$diskWorkflowFile`` on master: the runner disks are not being checked."
        return
    }
    $age = ($now - (ConvertTo-Utc $last.updated_at)).TotalHours
    $run = '[latest run]({0}), {1:n1} hours ago' -f $last.html_url, $age
    if ($age -gt $diskRunMaxAgeHours) {
        Set-Check 'runner-disk' 'failing' "No ``$diskWorkflowFile`` run has completed for more than $diskRunMaxAgeHours hours ($run, $($last.conclusion)): the runner disks are not being checked."
    } elseif ($last.conclusion -ne 'success') {
        Set-Check 'runner-disk' 'failing' (@(
                "``$diskWorkflowFile`` ended ``$($last.conclusion)`` ($run)."
                ''
                'On `failure` the run names the mount and the percentage (above 85% space or inodes, or /mnt not mounted). `cancelled` usually means no runner took the job.'
            ) -join "`n")
    } else {
        Set-Check 'runner-disk' 'ok' "The disk check succeeded ($run). It covers the one VM that took the job."
    }
}

function Get-Runner([string] $Token) {
    $previous = $env:GH_TOKEN
    try {
        $env:GH_TOKEN = $Token
        $runners = @()
        for ($page = 1; ; $page++) {
            $response = Get-Json 'gh' @('api', "repos/$Repo/actions/runners?per_page=100&page=$page") 'runners'
            $runners += @($response.runners)
            if (@($response.runners).Count -lt 100) { break }
        }
        return , $runners
    } finally {
        $env:GH_TOKEN = $previous
    }
}

# Names of the runners that are offline, and still not online on every re-read. A runner restarts after every job.
function Get-OfflineRunner($Runners, [string] $Token) {
    $offline = @($Runners | Where-Object { $_.status -ne 'online' } | ForEach-Object { $_.name } | Sort-Object)
    for ($read = 1; $read -le $offlineRereads -and $offline.Count -gt 0; $read++) {
        Start-Sleep -Seconds $offlineRereadSeconds
        # Get-Runner returns the list as one object: the parentheses unroll it before the filter.
        $back = @((Get-Runner $Token) | Where-Object { $_.status -eq 'online' } | ForEach-Object { $_.name })
        $offline = @($offline | Where-Object { $back -notcontains $_ })
    }
    return , $offline
}

# The state.json of the newest scheduled check on master, or $null when there is none (first check, or expired).
function Get-PreviousState {
    $runs = @((Get-Json 'gh' @('api', "repos/$Repo/actions/workflows/$workflowFile/runs?branch=master&per_page=50") 'workflow_runs').workflow_runs)
    $artifacts = @((Get-Json 'gh' @('api', "repos/$Repo/actions/artifacts?name=$stateArtifact&per_page=50") 'artifacts').artifacts)
    $ids = @($runs | ForEach-Object { [string]$_.id })
    $newest = $artifacts |
        Where-Object { -not $_.expired -and $ids -contains [string]$_.workflow_run.id } |
        Sort-Object { ConvertTo-Utc $_.created_at } -Descending | Select-Object -First 1
    if (-not $newest) { return $null }

    $dir = Join-Path ([IO.Path]::GetTempPath()) "runner-health-previous-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    try {
        Invoke-Cli 'gh' @('run', 'download', "$($newest.workflow_run.id)", '-R', $Repo, '-n', $stateArtifact, '-D', $dir) | Out-Null
        # gh puts one artifact's files in $dir or in a folder named after it, depending on the version.
        $file = Get-ChildItem -LiteralPath $dir -Recurse -Filter 'state.json' | Select-Object -First 1
        if (-not $file) { throw "The $stateArtifact artifact of run $($newest.workflow_run.id) holds no state.json." }
        return (Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json)
    } finally {
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Test-Offline($Runners, $Offline, $Previous) {
    if ($offline.Count -eq 0) {
        Set-Check 'runner-offline' 'ok' "All $($Runners.Count) registered runner(s) are online."
    } elseif (-not $Previous) {
        Set-Check 'runner-offline' 'skipped' "Offline now: $($offline -join ', '). No previous check to compare with; the next check decides."
    } else {
        $confirmed = @($offline | Where-Object { @($Previous.offline) -contains $_ })
        if ($confirmed.Count -eq 0) {
            Set-Check 'runner-offline' 'ok' "Offline for one check only: $($offline -join ', ')."
        } else {
            Set-Check 'runner-offline' 'failing' (@(
                    "Offline in two consecutive checks: $($confirmed -join ', ')."
                    ''
                    'Restart the runner services with `az vm run-command` (design section 6.3); if that fails, set `CI_SELF_HOSTED` to `false`.'
                ) -join "`n")
        }
    }
}

function Test-RunnerVersion($Runners) {
    $releases = @(Invoke-Cli 'gh' @('api', 'repos/actions/runner/releases?per_page=100') | ConvertFrom-Json |
            Where-Object { -not $_.draft -and -not $_.prerelease -and $_.tag_name -match '^v\d+\.\d+\.\d+$' } |
            ForEach-Object { [pscustomobject]@{ Version = [version]$_.tag_name.Substring(1); Published = ConvertTo-Utc $_.published_at } })
    if ($releases.Count -eq 0) { throw 'No actions/runner release found.' }

    $lines = @()
    $stale = $false
    foreach ($runner in ($Runners | Sort-Object name)) {
        if (-not $runner.version) {
            # An offline runner may never have reported one; runner-offline covers it.
            if ($runner.status -eq 'online') { $stale = $true }
            $lines += "- $($runner.name): version not reported"
            continue
        }
        $installed = [version]$runner.version
        $newer = @($releases | Where-Object { $_.Version -gt $installed })
        if ($newer.Count -eq 0) {
            $lines += "- $($runner.name): $installed (current)"
            continue
        }
        $behind = $now - ($newer | Sort-Object Published | Select-Object -First 1).Published
        if ($behind.TotalDays -gt $versionGraceDays) { $stale = $true }
        $lines += "- $($runner.name): $installed, behind a newer release for $([int][math]::Floor($behind.TotalDays)) day(s)"
    }
    $newest = ($releases | Sort-Object Version -Descending | Select-Object -First 1).Version
    if ($stale) {
        Set-Check 'runner-version' 'failing' (@(
                "A runner is more than $versionGraceDays days behind actions/runner $newest, or reports no version. GitHub stops sending jobs to a runner about 30 days behind."
                ''
                'Update: `scripts/ci-runners/Redeploy-CiRunner.ps1`.'
                ''
                $lines
            ) -join "`n")
    } else {
        Set-Check 'runner-version' 'ok' ((@("Newest release $newest.", '') + $lines) -join "`n")
    }
}

# Queue time of the jobs on self-hosted labels. Completed runs are read once and kept in the state for 24 hours; runs
# still going are read in every check, because their jobs may be waiting now.
function Test-QueueTime($Previous) {
    $since = $now.AddHours(-24)
    $created = [uri]::EscapeDataString(">=$(Format-Utc $since)")
    $runs = @()
    for ($page = 1; $page -le 10; $page++) {
        # The API returns at most 1,000 runs for a filtered listing.
        $response = Get-Json 'gh' @('api', "repos/$Repo/actions/runs?created=$created&per_page=100&page=$page") 'workflow_runs'
        $runs += @($response.workflow_runs)
        if (@($response.workflow_runs).Count -lt 100) { break }
    }

    $done = [ordered]@{}
    foreach ($entry in @($Previous.done)) {
        if ($entry -and (ConvertTo-Utc $entry.created) -ge $since) { $done[$entry.key] = ConvertTo-Utc $entry.created }
    }
    $samples = @($Previous.samples | Where-Object { $_ -and (ConvertTo-Utc $_.created) -ge $since })

    $unread = @($runs | Where-Object { -not $done.Contains("$($_.id):$($_.run_attempt)") } |
            Sort-Object @{ Expression = { $_.status -eq 'completed' } }, @{ Expression = { ConvertTo-Utc $_.created_at }; Descending = $true })
    $live = @()
    foreach ($run in ($unread | Select-Object -First $MaxJobRequests)) {
        $key = "$($run.id):$($run.run_attempt)"
        $text = Invoke-Cli 'gh' @('api', '--paginate', "repos/$Repo/actions/runs/$($run.id)/jobs?per_page=100&filter=latest",
            '--jq', '.jobs[] | {status, conclusion, created_at, started_at, runner_name, labels}')
        foreach ($line in ($text -split "`n" | Where-Object { $_.Trim() })) {
            $job = $line | ConvertFrom-Json
            if (-not (@($job.labels) -match $selfHostedLabel) -or $job.conclusion -eq 'skipped') { continue }
            if ($job.status -eq 'queued') { $start = $now }
            elseif ($job.runner_name) { $start = ConvertTo-Utc $job.started_at }
            else { continue }   # never got a runner (cancelled while waiting), or held by an approval
            $jobCreated = ConvertTo-Utc $job.created_at
            $sample = [pscustomobject]@{ created = $jobCreated; seconds = [math]::Max(0, [int]($start - $jobCreated).TotalSeconds) }
            if ($run.status -eq 'completed') { $samples += $sample } else { $live += $sample }
        }
        if ($run.status -eq 'completed') { $done[$key] = ConvertTo-Utc $run.created_at }
    }

    $seconds = @(@($samples) + @($live) | Where-Object { $_ } | ForEach-Object { [int]$_.seconds } | Sort-Object)
    $backlog = [math]::Max(0, $unread.Count - $MaxJobRequests)
    $note = if ($backlog) { " $backlog run(s) not read yet; later checks read them." } else { '' }
    if ($seconds.Count -eq 0) {
        Set-Check 'queue-time' 'ok' "No job on a self-hosted label in the last 24 hours.$note"
    } else {
        $middle = [int][math]::Floor($seconds.Count / 2)
        $median = if ($seconds.Count % 2) { $seconds[$middle] } else { ($seconds[$middle - 1] + $seconds[$middle]) / 2 }
        $p90 = $seconds[[int][math]::Ceiling(0.9 * $seconds.Count) - 1]
        $status = if ($median -gt $medianLimitSeconds -or $p90 -gt $p90LimitSeconds) { 'failing' } else { 'ok' }
        Set-Check 'queue-time' $status ("$($seconds.Count) self-hosted job(s) in the last 24 hours: median $median s (limit $medianLimitSeconds), " +
            "p90 $p90 s (limit $p90LimitSeconds).$note")
    }

    return [pscustomobject]@{
        done    = @($done.Keys | ForEach-Object { [pscustomobject]@{ key = $_; created = Format-Utc $done[$_] } })
        samples = @($samples | ForEach-Object { [pscustomobject]@{ created = Format-Utc (ConvertTo-Utc $_.created); seconds = $_.seconds } })
    }
}

# Writes state.json for the next check: the runners offline now, and the queue data ($Queue: `done` and `samples`).
function Save-State($Offline, $Queue) {
    New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
    [pscustomobject]@{
        offline = @($Offline)
        done    = @($Queue.done | Where-Object { $_ })
        samples = @($Queue.samples | Where-Object { $_ })
    } | ConvertTo-Json -Depth 4 -Compress | Set-Content -LiteralPath (Join-Path $StateDir 'state.json') -Encoding utf8
}

function Test-Health {
    $visibility = (Get-Json 'gh' @('api', "repos/$Repo") 'visibility').visibility
    if (-not $visibility) { throw "Cannot read the visibility of $Repo." }
    $selfHostedOn = $SelfHosted -eq 'true'

    if (-not $env:RUNNER_HEALTH_TOKEN) {
        if ($selfHostedOn -or $visibility -ne 'public') {
            throw ("RUNNER_HEALTH_TOKEN is not set, so the registered runners cannot be listed (repository $visibility, " +
                "CI_SELF_HOSTED '$SelfHosted'). Create a fine-grained token for this repository with 'Administration: read' " +
                'only and store it as the repository secret RUNNER_HEALTH_TOKEN.')
        }
        Write-Host '::notice title=Runner health::The runners could not be checked: RUNNER_HEALTH_TOKEN is not set. Expected only before the cutover (repository public, CI_SELF_HOSTED not true).'
        foreach ($name in $checks) { Set-Check $name 'skipped' 'The runners could not be checked: RUNNER_HEALTH_TOKEN is not set (expected only before the cutover).' }
        return
    }

    # Decided first: a later API error must not discard it.
    $runners = Get-Runner $env:RUNNER_HEALTH_TOKEN
    if ($runners.Count -gt 0 -and $visibility -eq 'public') {
        Set-Check 'public-repo-runner' 'failing' (@(
                "The repository is PUBLIC while $($runners.Count) self-hosted runner(s) are registered."
                ''
                'Remove every runner registration now, then tell the owner (design section 6.3; NFR-04).'
            ) -join "`n")
    } else {
        Set-Check 'public-repo-runner' 'ok' "Repository $visibility, $($runners.Count) registered runner(s)."
    }

    Test-DiskRun

    if ($runners.Count -eq 0 -and $selfHostedOn) {
        Set-Check 'no-runners' 'failing' 'CI_SELF_HOSTED is `true` but no runner is registered: jobs on self-hosted labels wait forever. Register the runners, or set the variable to `false` and re-run the queued runs.'
    } else {
        Set-Check 'no-runners' 'ok' "$($runners.Count) registered runner(s), CI_SELF_HOSTED '$SelfHosted'."
    }

    if ($runners.Count -eq 0) {
        foreach ($name in 'runner-offline', 'queue-time', 'runner-version') { Set-Check $name 'ok' 'No runner is registered.' }
        return
    }

    $previous = Get-PreviousState
    $offline = Get-OfflineRunner $runners $env:RUNNER_HEALTH_TOKEN
    Test-Offline $runners $offline $previous
    # Saved before the calls below, which can fail: otherwise every check in a long GitHub outage would be the "first" one
    # to see this runner offline, and would call it ok.
    Save-State $offline $previous
    Test-RunnerVersion $runners
    Save-State $offline (Test-QueueTime $previous)
}

if ($Mode -eq 'Disk') {
    Test-RunnerDisk
    return
}
try {
    if ($Mode -eq 'Window') {
        Test-ProdWindow
    } else {
        if (-not $Repo) { throw 'Repo is required (or set GITHUB_REPOSITORY).' }
        Test-Health
    }
} finally {
    Write-Result
}
foreach ($name in $checks) {
    if (-not $result.Contains($name)) { throw "Check '$name' was not decided." }
}
