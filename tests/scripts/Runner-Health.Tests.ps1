# ---------------------------------------------------------------------------
# scripts/ci/runner-health.ps1 decides whether the runner-health quality alerts open, stay open or close
# (ci-self-hosting-r1 task 034). These tests run the real script against fake `gh` and `az` functions that serve
# recorded-shape API answers, so no network call is made.
#
# Must-fire controls: offline in two consecutive checks, public repository with a runner, no runner while
# CI_SELF_HOSTED is true, queue time over either limit, a runner behind for more than 14 days, an old role
# assignment, every API error, a disk above 85% (space or inodes), /mnt not mounted, and a disk run that failed, was
# cancelled or skipped, is stale or missing.
# Must-not-fire controls: offline once, back online, the state before the cutover, hosted jobs that waited, a
# current or recently superseded runner, a young or foreign role assignment, a disk at 85%, a recent successful disk
# run, and no disk run before the cutover.
#
# Pester 5+:  Invoke-Pester tests/scripts/Runner-Health.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:Health = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' 'scripts' 'ci' 'runner-health.ps1')).Path
    $script:SavedEnv = @{}
    foreach ($name in 'RUNNER_HEALTH_TOKEN', 'GITHUB_OUTPUT', 'GITHUB_STEP_SUMMARY', 'CI_SELF_HOSTED', 'GH_TOKEN',
        'PROD_WINDOW_SCOPES', 'PROD_WINDOW_IDENTITY_OBJECT_IDS') {
        $script:SavedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
    }

    $global:FakeHealth = @{}
    # The script pauses before a retry and before re-reading an offline runner; the tests record it and do not wait.
    function global:Start-Sleep { param([int] $Seconds) $global:FakeHealth.Slept += $Seconds }

    function global:gh {
        $global:LASTEXITCODE = 0
        $a = $args -join ' '
        $f = $global:FakeHealth
        $f.Calls += $a
        if ($f.Fail -and $a -match $f.Fail) { $global:LASTEXITCODE = 1; return 'HTTP 403: Resource not accessible by integration' }
        if ($a -match 'actions/runners\?') {
            $f.RunnerTokens += $env:GH_TOKEN
            # LaterRunners, when set, is what every read after the first returns: a runner that changed in between.
            $runners = if ($f.LaterRunners -and $f.RunnerTokens.Count -gt 1) { @($f.LaterRunners) } else { @($f.Runners) }
            return (@{ total_count = @($runners).Count; runners = @($runners) } | ConvertTo-Json -Depth 5 -Compress)
        }
        if ($a -match 'repos/actions/runner/releases') { return (ConvertTo-Json -InputObject @($f.Releases) -Depth 4 -Compress) }
        if ($a -match 'actions/workflows/runner-disk\.yml/runs') { return (@{ workflow_runs = @($f.DiskRuns) } | ConvertTo-Json -Depth 4 -Compress) }
        if ($a -match 'actions/workflows/runner-health\.yml/runs') { return (@{ workflow_runs = @($f.HealthRuns) } | ConvertTo-Json -Depth 4 -Compress) }
        if ($a -match 'actions/artifacts\?') { return (@{ artifacts = @($f.Artifacts) } | ConvertTo-Json -Depth 4 -Compress) }
        if ($a -match '^run download') {
            $dir = $args[[array]::IndexOf($args, '-D') + 1]
            Set-Content -Path (Join-Path $dir 'state.json') -Value $f.State -Encoding utf8
            return
        }
        if ($a -match 'actions/runs\?created=') { return (@{ workflow_runs = @($f.Runs) } | ConvertTo-Json -Depth 4 -Compress) }
        if ($a -match 'actions/runs/(\d+)/jobs') {
            return @($f.Jobs[[string]$Matches[1]] | ForEach-Object { $_ | ConvertTo-Json -Compress })
        }
        if ($a -match '^api repos/o/r$') { return (@{ visibility = $f.Visibility } | ConvertTo-Json -Compress) }
        $global:LASTEXITCODE = 1
        return "fake gh: unexpected call: $a"
    }

    function global:az {
        $global:LASTEXITCODE = 0
        $f = $global:FakeHealth
        $url = $args[[array]::IndexOf($args, '--url') + 1]
        $f.Calls += "az $url"
        if ($f.Fail -and $url -match $f.Fail) { $global:LASTEXITCODE = 1; return "ERROR: AuthorizationFailed over scope '/subscriptions/s/resourceGroups/rg-prod'" }
        if ($url -match 'skiptoken') { return (@{ value = @($f.SecondPage) } | ConvertTo-Json -Depth 5 -Compress) }
        $page = @{ value = @($f.Assignments) }
        if ($f.SecondPage) { $page.nextLink = 'https://management.azure.com/next?skiptoken=1' }
        return ($page | ConvertTo-Json -Depth 5 -Compress)
    }

    # df --output=target,pcent,ipcent <path>: the last argument is the path.
    function global:df {
        $global:LASTEXITCODE = 0
        $path = $args[-1]
        $f = $global:FakeHealth
        $f.Calls += "df $path"
        if (-not $f.Disks.ContainsKey($path)) { $global:LASTEXITCODE = 1; return "df: ${path}: No such file or directory" }
        return @('Mounted on Use% IUse%', $f.Disks[$path])
    }

    function New-DiskRun([double] $HoursAgo, [string] $Conclusion = 'success', [string] $Status = 'completed') {
        @{ status = $Status; conclusion = $(if ($Status -eq 'completed') { $Conclusion } else { $null })
            updated_at = (Get-Stamp ($HoursAgo * 3600)); html_url = 'https://example.test/run' }
    }

    function Get-Stamp([double] $SecondsAgo) { (Get-Date).ToUniversalTime().AddSeconds(-$SecondsAgo).ToString('yyyy-MM-ddTHH:mm:ssZ') }

    function New-Runner([string] $Name, [string] $Status = 'online', [string] $Version = '2.339.1') {
        @{ id = 1; name = $Name; status = $Status; busy = $false; os = 'Linux'; labels = @(); version = $Version }
    }

    function New-Release([string] $Version, [double] $DaysAgo, [bool] $Prerelease = $false) {
        @{ tag_name = "v$Version"; published_at = (Get-Stamp ($DaysAgo * 86400)); draft = $false; prerelease = $Prerelease }
    }

    # A job created $WaitSeconds before it started, on a runner unless -Queued.
    function New-Job([int] $WaitSeconds, [string] $Label = 'spaarke-ci', [switch] $Queued) {
        @{
            status = $(if ($Queued) { 'queued' } else { 'completed' }); conclusion = $(if ($Queued) { $null } else { 'success' })
            created_at = (Get-Stamp ($(if ($Queued) { $WaitSeconds } else { 3600 + $WaitSeconds }))); started_at = (Get-Stamp 3600)
            runner_name = $(if ($Queued) { '' } else { 'r1' }); labels = @($Label)
        }
    }

    function New-WorkflowRunRow([long] $Id, [string] $Status = 'completed') {
        @{ id = $Id; run_attempt = 1; status = $Status; created_at = (Get-Stamp 7200) }
    }

    function New-Assignment([string] $Principal, [double] $AgeHours, [string] $Name = 'a1') {
        @{ id = "/subscriptions/s/providers/Microsoft.Authorization/roleAssignments/$Name"
            properties = @{ principalId = $Principal; createdOn = (Get-Stamp ($AgeHours * 3600)); roleDefinitionId = 'x' } }
    }

    # Sets the offline runners of the previous check, as its artifact would.
    function Set-PreviousOffline([string[]] $Names) {
        $global:FakeHealth.HealthRuns = @(@{ id = 900 })
        $global:FakeHealth.Artifacts = @(@{ expired = $false; created_at = (Get-Stamp 900); workflow_run = @{ id = 900 } })
        $global:FakeHealth.State = (@{ offline = @($Names); done = @(); samples = @() } | ConvertTo-Json -Compress)
    }

    function Invoke-Health([string] $SelfHosted = '', [string] $Mode = 'Health') {
        $output = Join-Path $TestDrive "out-$([guid]::NewGuid().ToString('N')).txt"
        New-Item -ItemType File -Path $output | Out-Null
        $env:GITHUB_OUTPUT = $output
        & $script:Health -Mode $Mode -Repo 'o/r' -SelfHosted $SelfHosted -StateDir $script:StateDir *> $null
        return Read-HealthOutput
    }

    # What the script wrote to GITHUB_OUTPUT, also when it then threw.
    function Read-HealthOutput {
        $result = @{}
        $text = [string](Get-Content -Path $env:GITHUB_OUTPUT -Raw)
        foreach ($m in [regex]::Matches($text, '(?m)^(?<k>\w+)_status=(?<v>\w+)')) { $result[$m.Groups['k'].Value] = $m.Groups['v'].Value }
        foreach ($m in [regex]::Matches($text, '(?ms)^(?<k>\w+)_summary<<(?<d>EOF_\w+)\r?\n(?<v>.*?)\r?\n\k<d>')) {
            $result["$($m.Groups['k'].Value)_text"] = $m.Groups['v'].Value
        }
        return $result
    }

    $script:HealthChecks = 'runner_offline', 'public_repo_runner', 'no_runners', 'queue_time', 'runner_version'
    $script:AllChecks = $script:HealthChecks + 'runner_disk'
}

AfterAll {
    Remove-Item function:global:gh, function:global:az, function:global:df, function:global:Start-Sleep -ErrorAction SilentlyContinue
    Remove-Variable -Name FakeHealth -Scope Global -ErrorAction SilentlyContinue
    foreach ($name in $script:SavedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $script:SavedEnv[$name]) }
}

Describe 'runner-health.ps1' {
    BeforeEach {
        $global:FakeHealth = @{
            Calls = @(); RunnerTokens = @(); Fail = $null; Slept = @(); LaterRunners = $null
            Visibility = 'private'; Runners = @(); Releases = @(New-Release '2.339.1' 30)
            HealthRuns = @(); Artifacts = @(); State = $null
            Runs = @(); Jobs = @{}
            Assignments = @(); SecondPage = $null
            Disks = @{ '/' = '/ 40% 3%'; '/mnt' = '/mnt 20% 1%' }; DiskRuns = @(New-DiskRun 0.5)
        }
        $script:StateDir = Join-Path $TestDrive "state-$([guid]::NewGuid().ToString('N'))"
        $env:RUNNER_HEALTH_TOKEN = 'runner-token'
        $env:GH_TOKEN = 'default-token'
        $env:GITHUB_STEP_SUMMARY = $null
    }

    Context 'offline runner' {
        It 'is failing when the runner was offline in the previous check too' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'offline')
            Set-PreviousOffline 'r1'
            $r = Invoke-Health
            $r.runner_offline | Should -Be 'failing'
            $r.runner_offline_text | Should -Match 'r1'
        }

        It 'is ok when the runner is back on a re-read: it was only restarting after a job' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'offline')
            $global:FakeHealth.LaterRunners = @(New-Runner 'r1' 'online')
            Set-PreviousOffline 'r1'
            (Invoke-Health).runner_offline | Should -Be 'ok'
            @((Get-Content (Join-Path $script:StateDir 'state.json') -Raw | ConvertFrom-Json).offline).Count | Should -Be 0
        }

        It 'counts a runner offline only after re-reading it for a minute' {
            $global:FakeHealth.Runners = @((New-Runner 'r1' 'offline'), (New-Runner 'r2'))
            Set-PreviousOffline 'r1'
            (Invoke-Health).runner_offline | Should -Be 'failing'
            $global:FakeHealth.RunnerTokens.Count | Should -Be 4
            ($global:FakeHealth.Slept | Measure-Object -Sum).Sum | Should -Be 60
        }

        It 'is ok once the runner is back online' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'online')
            Set-PreviousOffline 'r1'
            (Invoke-Health).runner_offline | Should -Be 'ok'
        }

        It 'is ok the first time, and records it for the next check' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'offline')
            Set-PreviousOffline @()
            (Invoke-Health).runner_offline | Should -Be 'ok'
            (Get-Content (Join-Path $script:StateDir 'state.json') -Raw | ConvertFrom-Json).offline | Should -Be 'r1'
        }

        It 'neither raises nor clears when there is no previous check' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'offline')
            (Invoke-Health).runner_offline | Should -Be 'skipped'
        }
    }

    Context 'visibility and registration' {
        It 'is failing on the first check when the repository is public and a runner is registered' {
            $global:FakeHealth.Visibility = 'public'
            $global:FakeHealth.Runners = @(New-Runner 'r1')
            (Invoke-Health).public_repo_runner | Should -Be 'failing'
        }

        It 'lists runners with RUNNER_HEALTH_TOKEN and restores GH_TOKEN' {
            $global:FakeHealth.Runners = @(New-Runner 'r1')
            Invoke-Health | Out-Null
            $global:FakeHealth.RunnerTokens | Should -Be 'runner-token'
            $env:GH_TOKEN | Should -Be 'default-token'
        }

        It 'is failing when CI_SELF_HOSTED is true and no runner is registered' {
            (Invoke-Health -SelfHosted 'true').no_runners | Should -Be 'failing'
        }

        It 'reports every check ok when no runner is registered and CI_SELF_HOSTED is unset' {
            $global:FakeHealth.Visibility = 'public'
            $r = Invoke-Health
            foreach ($check in $script:HealthChecks) { $r[$check] | Should -Be 'ok' -Because $check }
        }

        It 'skips every check, without listing runners, before the cutover without the token' {
            $global:FakeHealth.Visibility = 'public'
            $env:RUNNER_HEALTH_TOKEN = $null
            $r = Invoke-Health
            foreach ($check in $script:AllChecks) { $r[$check] | Should -Be 'skipped' -Because $check }
            @($global:FakeHealth.Calls -match 'actions/runners').Count | Should -Be 0
        }

        It 'fails when the token is missing and <Case>' -ForEach @(
            @{ Case = 'the repository is private'; Visibility = 'private'; SelfHosted = '' }
            @{ Case = 'CI_SELF_HOSTED is true'; Visibility = 'public'; SelfHosted = 'true' }
        ) {
            $global:FakeHealth.Visibility = $Visibility
            $env:RUNNER_HEALTH_TOKEN = $null
            { Invoke-Health -SelfHosted $SelfHosted } | Should -Throw '*RUNNER_HEALTH_TOKEN*'
        }
    }

    Context 'API errors' {
        # A check that was not decided writes nothing, so its alert neither opens nor closes; the run still fails.
        It 'throws and writes only the checks decided before <Call> could not be read' -ForEach @(
            @{ Call = 'visibility'; Pattern = '^api repos/o/r$'; Decided = @() }
            @{ Call = 'the runner list'; Pattern = 'actions/runners'; Decided = @() }
            @{ Call = 'the previous state'; Pattern = 'actions/artifacts'; Decided = 'public_repo_runner', 'runner_disk', 'no_runners' }
            @{ Call = 'the releases'; Pattern = 'runner/releases'; Decided = 'public_repo_runner', 'runner_disk', 'no_runners', 'runner_offline' }
            @{ Call = 'the run list'; Pattern = 'actions/runs\?'; Decided = 'public_repo_runner', 'runner_disk', 'no_runners', 'runner_offline', 'runner_version' }
            @{ Call = 'the jobs of a run'; Pattern = '/jobs'; Decided = 'public_repo_runner', 'runner_disk', 'no_runners', 'runner_offline', 'runner_version' }
        ) {
            $global:FakeHealth.Runners = @(New-Runner 'r1')
            $global:FakeHealth.Runs = @(New-WorkflowRunRow 1)
            $global:FakeHealth.Fail = $Pattern
            { Invoke-Health } | Should -Throw '*after 3 attempts*'
            $r = Read-HealthOutput
            @($r.Keys -notmatch '_text$' | Sort-Object) | Should -Be @($Decided | Sort-Object)
        }

        It 'reports a runner that stays offline while <Call> cannot be read' -ForEach @(
            @{ Call = 'the releases'; Pattern = 'runner/releases' }
            @{ Call = 'the run list'; Pattern = 'actions/runs\?' }
        ) {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'offline')
            Set-PreviousOffline @()
            $global:FakeHealth.State = '{"offline":[],"done":[{"key":"1/1","created":"2026-12-23T00:00:00Z"}],"samples":[]}'
            $global:FakeHealth.Fail = $Pattern
            { Invoke-Health } | Should -Throw '*after 3 attempts*'
            (Read-HealthOutput).runner_offline | Should -Be 'ok'
            $saved = Get-Content (Join-Path $script:StateDir 'state.json') -Raw
            ($saved | ConvertFrom-Json).offline | Should -Be 'r1'
            ($saved | ConvertFrom-Json).done.key | Should -Be '1/1' # the queue data of the previous check is kept

            $global:FakeHealth.State = $saved
            { Invoke-Health } | Should -Throw '*after 3 attempts*'
            (Read-HealthOutput).runner_offline | Should -Be 'failing'
        }

        It 'reports the public repository as failing, and still fails, when <Call> cannot be read' -ForEach @(
            @{ Call = 'the releases'; Pattern = 'runner/releases'; SelfHosted = '' }
            @{ Call = 'the disk runs'; Pattern = 'runner-disk'; SelfHosted = 'true' }
        ) {
            $global:FakeHealth.Visibility = 'public'
            $global:FakeHealth.Runners = @(New-Runner 'r1')
            $global:FakeHealth.Fail = $Pattern
            { Invoke-Health -SelfHosted $SelfHosted } | Should -Throw '*after 3 attempts*'
            (Read-HealthOutput).public_repo_runner | Should -Be 'failing'
        }
    }

    Context 'queue time of self-hosted jobs' {
        BeforeEach {
            $global:FakeHealth.Runners = @(New-Runner 'r1')
            $global:FakeHealth.Runs = @(New-WorkflowRunRow 1)
        }

        It 'is ok at median 2 minutes and p90 10 minutes' {
            $global:FakeHealth.Jobs['1'] = @(@(1..6 | ForEach-Object { New-Job 120 }) + (New-Job 600))
            (Invoke-Health).queue_time | Should -Be 'ok'
        }

        It 'is failing when the median is above 2 minutes' {
            $global:FakeHealth.Jobs['1'] = @((New-Job 30), (New-Job 121), (New-Job 130))
            (Invoke-Health).queue_time | Should -Be 'failing'
        }

        It 'is failing when the p90 is above 10 minutes' {
            $global:FakeHealth.Jobs['1'] = @(@(1..8 | ForEach-Object { New-Job 10 }) + @((New-Job 700), (New-Job 700)))
            (Invoke-Health).queue_time | Should -Be 'failing'
        }

        It 'counts a job that is still waiting' {
            $global:FakeHealth.Runs = @(New-WorkflowRunRow 1 'queued')
            $global:FakeHealth.Jobs['1'] = @(New-Job 900 -Queued)
            (Invoke-Health).queue_time | Should -Be 'failing'
        }

        It 'ignores jobs on hosted runners' {
            $global:FakeHealth.Jobs['1'] = @(New-Job 3000 'ubuntu-latest')
            $r = Invoke-Health
            $r.queue_time | Should -Be 'ok'
            $r.queue_time_text | Should -Match 'No job'
        }

        It 'reads a completed run once and keeps its samples for the next check' {
            $global:FakeHealth.Jobs['1'] = @(New-Job 700)
            Invoke-Health | Out-Null
            $state = Get-Content (Join-Path $script:StateDir 'state.json') -Raw
            Set-PreviousOffline @()
            $global:FakeHealth.State = $state
            $global:FakeHealth.Calls = @()
            (Invoke-Health).queue_time | Should -Be 'failing'
            @($global:FakeHealth.Calls -match '/jobs').Count | Should -Be 0
        }
    }

    Context 'runner version' {
        It 'is failing when a newer release is more than 14 days old, and names the installed version' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'online' '2.338.2')
            $global:FakeHealth.Releases = @((New-Release '2.339.1' 2), (New-Release '2.339.0' 15), (New-Release '2.338.2' 60))
            $r = Invoke-Health
            $r.runner_version | Should -Be 'failing'
            $r.runner_version_text | Should -Match 'r1: 2\.338\.2'
        }

        It 'is ok for a current version, and ignores a pre-release' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'online' '2.339.1')
            $global:FakeHealth.Releases = @((New-Release '2.340.0' 20 $true), (New-Release '2.339.1' 60))
            (Invoke-Health).runner_version | Should -Be 'ok'
        }

        It 'is ok while the newer release is 13 days old' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'online' '2.338.2')
            $global:FakeHealth.Releases = @((New-Release '2.339.0' 13), (New-Release '2.338.2' 60))
            (Invoke-Health).runner_version | Should -Be 'ok'
        }

        It 'is failing when an online runner reports no version' {
            $global:FakeHealth.Runners = @(New-Runner 'r1' 'online' '')
            (Invoke-Health).runner_version | Should -Be 'failing'
        }
    }

    Context 'disk space on the runner VM (-Mode Disk)' {
        It 'passes with 85% of the space and of the inodes used' {
            $global:FakeHealth.Disks = @{ '/' = '/ 85% 85%'; '/mnt' = '/mnt 85% 85%' }
            { & $script:Health -Mode Disk *> $null } | Should -Not -Throw
            @($global:FakeHealth.Calls) | Should -Be 'df /', 'df /mnt'
        }

        It 'fails at 86% and names the mount and the percentage: <Case>' -ForEach @(
            @{ Case = 'OS disk space'; Root = '/ 86% 3%'; Data = '/mnt 20% 1%'; Expected = '*/ is 86% full*' }
            @{ Case = 'data disk space'; Root = '/ 40% 3%'; Data = '/mnt 86% 1%'; Expected = '*/mnt is 86% full*' }
            @{ Case = 'data disk inodes'; Root = '/ 40% 3%'; Data = '/mnt 20% 86%'; Expected = '*/mnt has 86% of its inodes used*' }
        ) {
            $global:FakeHealth.Disks = @{ '/' = $Root; '/mnt' = $Data }
            { & $script:Health -Mode Disk *> $null } | Should -Throw $Expected
        }

        It 'fails when /mnt is not mounted, although the OS disk has room' {
            $global:FakeHealth.Disks['/mnt'] = '/ 40% 3%'
            { & $script:Health -Mode Disk *> $null } | Should -Throw '*/mnt is not mounted*'
        }

        It 'fails when df <Case>' -ForEach @(
            @{ Case = 'cannot read the path'; Line = $null; Expected = '*df*after 3 attempts*' }
            @{ Case = 'reports no inode percentage'; Line = '/mnt 20% -'; Expected = '*no percentages*' }
        ) {
            if ($Line) { $global:FakeHealth.Disks['/mnt'] = $Line } else { $global:FakeHealth.Disks.Remove('/mnt') }
            { & $script:Health -Mode Disk *> $null } | Should -Throw $Expected
        }
    }

    Context 'latest disk run' {
        It 'is ok after a success 2.9 hours ago' {
            $global:FakeHealth.DiskRuns = @(New-DiskRun 2.9)
            (Invoke-Health -SelfHosted 'true').runner_disk | Should -Be 'ok'
        }

        It 'is failing when the latest completed run <Case>' -ForEach @(
            @{ Case = 'failed'; Hours = 0.5; Conclusion = 'failure' }
            @{ Case = 'was cancelled'; Hours = 0.5; Conclusion = 'cancelled' }
            @{ Case = 'was skipped'; Hours = 0.5; Conclusion = 'skipped' }
            @{ Case = 'is a success older than 3 hours'; Hours = 3.1; Conclusion = 'success' }
        ) {
            $global:FakeHealth.DiskRuns = @((New-DiskRun $Hours $Conclusion), (New-DiskRun 10))
            (Invoke-Health -SelfHosted 'true').runner_disk | Should -Be 'failing'
        }

        It 'is failing when there is no run' {
            $global:FakeHealth.DiskRuns = @()
            (Invoke-Health -SelfHosted 'true').runner_disk | Should -Be 'failing'
        }

        It 'looks past a run that is still waiting' {
            $global:FakeHealth.DiskRuns = @((New-DiskRun 0 -Status 'queued'), (New-DiskRun 1 'failure'))
            (Invoke-Health -SelfHosted 'true').runner_disk | Should -Be 'failing'
        }

        It 'is skipped before the cutover, without reading any run' {
            $global:FakeHealth.DiskRuns = @(New-DiskRun 0.5 'failure')
            (Invoke-Health).runner_disk | Should -Be 'skipped'
            @($global:FakeHealth.Calls -match 'runner-disk').Count | Should -Be 0
        }

        It 'throws when the runs cannot be read' {
            $global:FakeHealth.Fail = 'runner-disk'
            { Invoke-Health -SelfHosted 'true' } | Should -Throw '*after 3 attempts*'
        }
    }

    Context 'production window left open' {
        BeforeEach {
            $env:PROD_WINDOW_SCOPES = '/subscriptions/s/resourceGroups/rg-prod'
            $env:PROD_WINDOW_IDENTITY_OBJECT_IDS = 'deploy-1, deploy-2'
        }

        It 'is failing for a deploy identity assignment older than 2 hours, without naming a resource' {
            $global:FakeHealth.Assignments = @(New-Assignment 'deploy-1' 2.1)
            $r = Invoke-Health -Mode Window
            $r.window | Should -Be 'failing'
            $r.window_text | Should -Not -Match 'rg-prod|subscriptions|deploy-1'
        }

        It 'is ok for a younger assignment and for another principal' {
            $global:FakeHealth.Assignments = @((New-Assignment 'deploy-1' 1.9), (New-Assignment 'someone-else' 500 'a2'))
            (Invoke-Health -Mode Window).window | Should -Be 'ok'
        }

        It 'reads the next page' {
            $global:FakeHealth.Assignments = @(New-Assignment 'someone-else' 500)
            $global:FakeHealth.SecondPage = @(New-Assignment 'deploy-2' 5 'a2')
            (Invoke-Health -Mode Window).window | Should -Be 'failing'
        }

        It 'throws when Azure refuses the listing, without printing the text that names production resources' {
            $global:FakeHealth.Fail = 'roleAssignments'
            { Invoke-Health -Mode Window } | Should -Throw '*after 3 attempts*'
            try { Invoke-Health -Mode Window } catch { $message = "$_" }
            $message | Should -Not -Match 'rg-prod|subscriptions'
        }

        It 'throws when it is configured without an identity' {
            $env:PROD_WINDOW_IDENTITY_OBJECT_IDS = ''
            { Invoke-Health -Mode Window } | Should -Throw '*must both be set*'
        }
    }
}
