# tests/scripts/Master-Ci-Verdict.Tests.ps1
# ---------------------------------------------------------------------------
# scripts/ci/master-ci-verdict.ps1 decides whether the router-master and the two tier2-master quality alerts
# open, stay open or close. These tests run the real script against a fake `gh` (a PowerShell function
# that shadows the gh executable and serves canned runs / jobs / issues), so no network call is made.
#
# Must-fire controls (each fails if the guard it protects is removed):
#   - a job the OPEN alert lists as failing, absent from the whole window -> still `failing`
#     ("not executed since"), never `ok` (the false "Recovered" of a path-gated job aging out)
#   - the same for a Tier 2 shard
#   - a newer queued / in-progress master run -> `ok` is held back as `skip`; `failing` is not
#   - a full unit-test run that is not green on the newest tested commit -> `failing`, with the merges since
#     the last green one; a green run of an OLDER commit does not close it
#   - a server change older than 4 hours without a finished full run -> hourly-run `failing`
# Must-not-fire controls: no open alert -> ok; the listed job executed and passed in the window -> ok; a full run
# green on the newest tested commit -> ok; only documentation waits for a full run -> hourly-run ok.
#
# Pester 5+:  Invoke-Pester tests/scripts/Master-Ci-Verdict.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:Verdict = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' 'scripts' 'ci' 'master-ci-verdict.ps1')).Path

    # Fixture state the fake gh serves. Set per test by Use-Fixture.
    $global:FakeGh = @{}

    function global:gh {
        $global:LASTEXITCODE = 0
        $a = $args -join ' '
        $f = $global:FakeGh
        if ($a -match '^api graphql') {
            $nodes = @($f.History)
            return (@{ data = @{ repository = @{ object = @{ oid = $nodes[0].oid; history = @{ pageInfo = @{ hasNextPage = $false }; nodes = $nodes } } } } } | ConvertTo-Json -Depth 12 -Compress)
        }
        if ($a -match '/compare/([^?]+)') { $global:FakeCompare = $Matches[1]; return @($f.Files) }
        if ($a -match 'ci-master-full-tests\.yml/runs\?.*status=(\w+)') {
            $status = $Matches[1]
            return (@{ workflow_runs = @($f.FullPending | Where-Object { $_.status -eq $status }) } | ConvertTo-Json -Depth 5 -Compress)
        }
        if ($a -match 'ci-master-full-tests\.yml$') {
            if (-not $f.WorkflowCreated) { $global:LASTEXITCODE = 1; return 'gh: Not Found (HTTP 404)' }
            return (@{ created_at = $f.WorkflowCreated.ToString('yyyy-MM-ddTHH:mm:ssZ') } | ConvertTo-Json -Compress)
        }
        if ($a -match '^run download (\d+) .* -D (.+)$') {
            $run = $Matches[1]; $dir = $Matches[2]
            if (-not $f.Verdicts -or -not $f.Verdicts[$run]) { $global:LASTEXITCODE = 1; return 'no valid artifacts found to download' }
            foreach ($v in $f.Verdicts[$run]) { Set-Content -LiteralPath (Join-Path $dir "verdict-Debug-$($v.Shard).txt") -Value $v.Value -NoNewline }
            return
        }
        if ($a -match 'actions/runs/900$') { return ($f.Trigger | ConvertTo-Json -Depth 5 -Compress) }
        if ($a -match 'actions/runs/(\d+)/jobs') {
            # `gh api --jq '.jobs[] | {...}'` prints one JSON object per line.
            return @($f.Jobs[[string]$Matches[1]] | ForEach-Object { $_ | ConvertTo-Json -Compress })
        }
        if ($a -match 'status=(queued|in_progress)') {
            return (@{ workflow_runs = @($f.Pending | Where-Object { $_.status -eq $Matches[1] }) } | ConvertTo-Json -Depth 5 -Compress)
        }
        if ($a -match 'status=completed') {
            return (@{ workflow_runs = @($f.Runs) } | ConvertTo-Json -Depth 5 -Compress)
        }
        if ($a -match 'actions/runs/(\d+)$') {
            return ($f.Runs | Where-Object { [string]$_.id -eq $Matches[1] } | Select-Object -First 1 | ConvertTo-Json -Depth 5 -Compress)
        }
        if ($a -match '^issue list') { return '[]' }
        $global:LASTEXITCODE = 1
        return "fake gh: unexpected call: $a"
    }

    function New-Run([long] $Id, [datetime] $Created) {
        @{
            id = $Id; workflow_id = 7; head_branch = 'master'; event = 'push'; status = 'completed'; conclusion = 'success'
            created_at = $Created.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); head_sha = ('a' * 40)
            head_commit = @{ message = "commit $Id" }; html_url = "https://example.test/runs/$Id"
        }
    }

    function New-Job([string] $Name, [string] $Conclusion = 'success') {
        @{ name = $Name; conclusion = $Conclusion; html_url = "https://example.test/job/$([uri]::EscapeDataString($Name))" }
    }

    # One first-parent commit of master. $Id: one hex digit, repeated.
    function New-Commit([string] $Id, $State, [double] $AgeHours = 1) {
        $c = @{
            oid = $Id * 40; committedDate = (Get-Date).ToUniversalTime().AddHours(-$AgeHours).ToString('yyyy-MM-ddTHH:mm:ssZ')
            message = "Merge pull request #10$([Convert]::ToInt32($Id, 16)) from o/b`n`nchange $Id"; parents = @{ nodes = @() }; status = $null
        }
        if ($State) { $c.status = @{ context = @{ state = $State; targetUrl = 'https://example.test/actions/runs/500'; description = 'text' } } }
        return $c
    }
    # Newest first.
    function Set-History([object[]] $Commits) {
        for ($i = 0; $i -lt $Commits.Count - 1; $i++) { $Commits[$i].parents = @{ nodes = @(@{ oid = $Commits[$i + 1].oid }) } }
        $global:FakeGh.History = $Commits
    }

    # Two completed master runs; every job in `$Jobs` ran in the newest one (the window never sees any other job).
    function Use-Fixture($Jobs, $Pending = @()) {
        $now = (Get-Date).ToUniversalTime()
        $global:FakeGh = @{
            Runs    = @((New-Run 200 $now.AddHours(-5)), (New-Run 100 $now.AddHours(-6)))
            Jobs    = @{ '200' = $Jobs; '100' = $Jobs }
            Pending = $Pending
            History = @(New-Commit 'f' $null)   # no full run yet
        }
    }

    function Invoke-Verdict([string] $RouterBody = '', [string] $Tier2Body = '', [long] $RunId = 200) {
        $r = Join-Path $TestDrive 'router-alert.md'; $t = Join-Path $TestDrive 'tier2-alert.md'
        Set-Content -Path $r -Value $RouterBody; Set-Content -Path $t -Value $Tier2Body
        $env:GITHUB_OUTPUT = $null
        $text = (& $script:Verdict -RunId $RunId -Repo 'o/r' -RouterAlertBodyPath $r -Tier2AlertBodyPath $t) | Out-String
        $res = @{}
        foreach ($m in [regex]::Matches($text, '(?ms)^---- (?<k>\w+)\r?\n(?<v>.*?)(?=^---- |\z)')) { $res[$m.Groups['k'].Value] = $m.Groups['v'].Value.Trim() }
        return $res
    }
}

AfterAll {
    Remove-Item function:global:gh -ErrorAction SilentlyContinue
    Remove-Variable -Name FakeGh, FakeCompare -Scope Global -ErrorAction SilentlyContinue
}

Describe 'router-master' {
    BeforeEach { Use-Fixture @((New-Job 'Router'), (New-Job 'Tier 1 (Blocking) / Arch Tests')) }

    It 'is ok when no alert is open and every job passed' {
        (Invoke-Verdict).router_status | Should -Be 'ok'
    }

    It 'MUST FIRE: a job the open alert lists as failing, absent from the whole window, stays failing' {
        $body = "- Job ``Tier 1 (Blocking) / Auth Smoke`` concluded **failure** on its most recent master run, ``abc`` ([log](x))."
        $r = Invoke-Verdict -RouterBody $body
        $r.router_status | Should -Be 'failing'
        $r.router_summary | Should -Match 'Tier 1 \(Blocking\) / Auth Smoke'
        $r.router_summary | Should -Match 'not executed since'
    }

    It 'keeps a carried-over job failing on the next evaluation (our own wording is parseable)' {
        $first = Invoke-Verdict -RouterBody "- Job ``Tier 1 (Blocking) / Auth Smoke`` concluded **failure** on its most recent master run."
        (Invoke-Verdict -RouterBody $first.router_summary).router_status | Should -Be 'failing'
    }

    It 'MUST NOT FIRE: a listed job that executed and passed in the window no longer holds the alert' {
        $body = "- Job ``Tier 1 (Blocking) / Arch Tests`` concluded **failure** on its most recent master run."
        (Invoke-Verdict -RouterBody $body).router_status | Should -Be 'ok'
    }

    It 'is failing when a job in the window failed, with no alert open' {
        Use-Fixture @((New-Job 'Router'), (New-Job 'Tier 1 (Blocking) / Compile (Debug)' 'failure'))
        (Invoke-Verdict).router_status | Should -Be 'failing'
    }
}

Describe 'tier2-master/full-unit-tests' {
    BeforeEach { Use-Fixture @((New-Job 'Router')) }

    It 'MUST FIRE: a shard the open alert lists as failing, with no shard run in the window, stays failing' {
        $r = Invoke-Verdict -Tier2Body "- Shard ``api-seam`` verdict **fail** on ``abc`` ([log](x))."
        $r.tier2_status | Should -Be 'failing'
        $r.tier2_summary | Should -Match 'api-seam'
        $r.tier2_summary | Should -Match 'not executed since'
    }

    It 'MUST NOT FIRE: no open alert and no shard in the window leaves the alert alone (skip)' {
        (Invoke-Verdict).tier2_status | Should -Be 'skip'
    }
}

Describe 'tier2-master/full-unit-tests: hourly and manual full runs' {
    BeforeEach { Use-Fixture @((New-Job 'Router')) }

    It 'is ok when the newest tested commit is green, also with untested commits above it' {
        Set-History @((New-Commit 'c' $null), (New-Commit 'b' 'SUCCESS'))
        $r = Invoke-Verdict
        $r.tier2_status | Should -Be 'ok'
        $r.tier2_summary | Should -Match 'bbbbbbbbb'
    }

    It 'MUST FIRE: a failed full run lists every merge since the last green one, and nothing else' {
        Set-History @((New-Commit 'e' $null), (New-Commit 'd' 'FAILURE'), (New-Commit 'c' $null), (New-Commit 'b' 'FAILURE'), (New-Commit 'a' 'SUCCESS'))
        $global:FakeGh.Jobs['500'] = @((New-Job 'Unit tests of cccc / Full Unit Tests (Debug) / rest'), (New-Job 'Unit tests of cccc / Full Unit Tests (Debug) / other'))
        $global:FakeGh.Verdicts = @{ '500' = @(@{ Shard = 'rest'; Value = 'fail' }, @{ Shard = 'other'; Value = 'pass' }) }
        $r = Invoke-Verdict
        $r.tier2_status | Should -Be 'failing'
        $r.tier2_run_url | Should -Be 'https://example.test/actions/runs/500'
        $r.tier2_summary | Should -Match 'Shard `rest` verdict \*\*fail\*\*'
        $r.tier2_summary | Should -Not -Match 'Shard `other`'
        $r.tier2_summary | Should -Match 'since the last green full run \(`aaaaaaaaa`\)'
        foreach ($m in '`ddddddddd` `#1013 change d`', '`ccccccccc` `#1012 change c`', '`bbbbbbbbb` `#1011 change b`') { $r.tier2_summary | Should -Match $m }
        $r.tier2_summary | Should -Not -Match 'change [ae]'
    }

    It 'MUST FIRE: a timed-out shard (no verdict file) is named' {
        Set-History @((New-Commit 'b' 'FAILURE'), (New-Commit 'a' 'SUCCESS'))
        $global:FakeGh.Jobs['500'] = @((New-Job 'Unit tests of cccc / Full Unit Tests (Debug) / rest' 'cancelled'))
        $r = Invoke-Verdict
        $r.tier2_status | Should -Be 'failing'
        $r.tier2_summary | Should -Match 'Shard `rest` has no verdict file'
    }

    It 'MUST FIRE: a failed status without any job to name, and no green run before it' {
        Set-History @((New-Commit 'b' 'ERROR'), (New-Commit 'a' $null))
        $r = Invoke-Verdict
        $r.tier2_status | Should -Be 'failing'
        $r.tier2_summary | Should -Match 'No green full run was found'
    }

    It 'MUST FIRE: a later green run of an older commit does not close the alert' {
        Set-History @((New-Commit 'c' 'FAILURE'), (New-Commit 'b' 'SUCCESS'))
        (Invoke-Verdict).tier2_status | Should -Be 'failing'
    }

    It 'MUST NOT FIRE: a failed run of a commit older than the newest green one' {
        Set-History @((New-Commit 'c' 'SUCCESS'), (New-Commit 'b' 'FAILURE'))
        (Invoke-Verdict).tier2_status | Should -Be 'ok'
    }

    It 'a green full run closes an alert whose shard only ever failed in push runs' {
        Set-History @(New-Commit 'c' 'SUCCESS')
        (Invoke-Verdict -Tier2Body "- Shard ``api-seam`` verdict **fail** on ``abc`` ([log](x)).").tier2_status | Should -Be 'ok'
    }

    It 'a running full run is not a result: the last finished one decides' {
        Set-History @((New-Commit 'c' 'PENDING'), (New-Commit 'b' 'FAILURE'), (New-Commit 'a' 'SUCCESS'))
        (Invoke-Verdict).tier2_status | Should -Be 'failing'
    }

    It 'does not close the alert when a re-test of the failed commit ended without a result' {
        Set-History @((New-Commit 'c' 'PENDING'), (New-Commit 'b' 'SUCCESS'))
        $r = Invoke-Verdict
        $r.tier2_status | Should -Be 'skip'
        $r.note | Should -Match 'has no result yet'
    }

    It 'holds ok back, but not failing, while a full run is <_>' -ForEach 'queued', 'pending', 'in_progress' {
        $global:FakeGh.FullPending = @(@{ id = 901; status = $_; created_at = (Get-Date).ToUniversalTime().AddMinutes(-9).ToString('yyyy-MM-ddTHH:mm:ssZ') })
        Set-History @(New-Commit 'c' 'SUCCESS')
        $r = Invoke-Verdict
        $r.tier2_status, $r.router_status | Should -Be 'skip', 'ok'
        Set-History @(New-Commit 'c' 'FAILURE')
        (Invoke-Verdict).tier2_status | Should -Be 'failing'
    }

    It 'does not hold ok back for a push run, which runs no shards' {
        $push = (New-Run 300 (Get-Date).ToUniversalTime().AddMinutes(-10)); $push.status = 'in_progress'
        $global:FakeGh.Pending = @($push)
        Set-History @(New-Commit 'c' 'SUCCESS')
        $r = Invoke-Verdict
        $r.tier2_status, $r.router_status | Should -Be 'ok', 'skip'
    }

    It 'decides all alerts when a <_> run is the trigger, and none for a run on another branch' -ForEach 'schedule', 'workflow_dispatch' {
        Set-History @(New-Commit 'c' 'FAILURE')
        $global:FakeGh.Trigger = New-Run 900 (Get-Date).ToUniversalTime()
        $global:FakeGh.Trigger.event = $_
        $r = Invoke-Verdict -RunId 900
        $r.router_status, $r.tier2_status, $r.hourly_status | Should -Be 'ok', 'failing', 'ok'
        $global:FakeGh.Trigger.head_branch = 'work/x'
        $r = Invoke-Verdict -RunId 900
        $r.router_status, $r.tier2_status, $r.hourly_status | Should -Be 'skip', 'skip', 'skip'
    }
}

Describe 'tier2-master/full-unit-tests: push runs with shards (before 2026-12-25, or CI_MASTER_TESTS_EVERY_PUSH)' {
    BeforeEach {
        # The runs of Use-Fixture are on commit aaaa.
        Use-Fixture @((New-Job 'Router'), (New-Job 'Tier 2 (Advisory) / Full Unit Tests (Debug) / rest'))
        $global:FakeGh.Verdicts = @{ '200' = @(@{ Shard = 'rest'; Value = 'fail' }) }
    }

    It 'MUST FIRE: they decide while no commit has a full run' {
        $r = Invoke-Verdict
        $r.tier2_status | Should -Be 'failing'
        $r.tier2_summary | Should -Match 'Shard `rest` verdict \*\*fail\*\*'
    }

    It 'are ok when they passed' {
        $global:FakeGh.Verdicts = @{ '200' = @(@{ Shard = 'rest'; Value = 'pass' }) }
        (Invoke-Verdict).tier2_status | Should -Be 'ok'
    }

    It 'MUST FIRE: they count for a commit newer than the last full run' {
        Set-History @((New-Commit 'a' $null), (New-Commit 'b' 'SUCCESS'))
        (Invoke-Verdict).tier2_status | Should -Be 'failing'
    }

    It 'MUST NOT FIRE: a full run on a newer commit replaces them' {
        Set-History @((New-Commit 'b' 'SUCCESS'), (New-Commit 'a' $null))
        (Invoke-Verdict).tier2_status | Should -Be 'ok'
    }
}

Describe 'tier2-master/hourly-run' {
    BeforeEach { Use-Fixture @((New-Job 'Router')) }

    It 'MUST FIRE: a server change without a finished full run for more than 4 hours (status: <state>)' -ForEach @(@{ state = $null; tier2 = 'ok' }, @{ state = 'PENDING'; tier2 = 'skip' }) {
        Set-History @((New-Commit 'd' $null 1), (New-Commit 'c' $state 5), (New-Commit 'b' 'SUCCESS' 9))
        $global:FakeGh.Files = @('docs/a.md', 'src/server/api/x.cs')
        $r = Invoke-Verdict
        $r.hourly_status, $r.tier2_status | Should -Be 'failing', $tier2
        $r.hourly_summary | Should -Match 'ccccccccc'
        $global:FakeCompare | Should -Be "$('b' * 40)...$('c' * 40)"
    }

    It 'MUST FIRE: the file list is cut off at 300' {
        Set-History @((New-Commit 'c' $null 5), (New-Commit 'b' 'SUCCESS' 9))
        $global:FakeGh.Files = @(1..300 | ForEach-Object { "docs/$_.md" })
        (Invoke-Verdict).hourly_status | Should -Be 'failing'
    }

    It 'MUST FIRE: no full run ever, although the workflow is more than 4 hours old' {
        Set-History @(New-Commit 'c' $null 9)
        $global:FakeGh.WorkflowCreated = (Get-Date).ToUniversalTime().AddHours(-5)
        (Invoke-Verdict).hourly_status | Should -Be 'failing'
    }

    It 'MUST NOT FIRE: only documentation and client code wait' {
        Set-History @((New-Commit 'c' $null 50), (New-Commit 'b' 'SUCCESS' 60))
        $global:FakeGh.Files = @('docs/src/server/a.md', 'src/client/b.ts')
        (Invoke-Verdict).hourly_status | Should -Be 'ok'
    }

    It 'MUST NOT FIRE: the change is less than 4 hours old, or its full run finished (even red)' {
        $global:FakeGh.Files = @('src/server/api/x.cs')
        Set-History @((New-Commit 'c' $null 3), (New-Commit 'b' 'SUCCESS' 9))
        (Invoke-Verdict).hourly_status | Should -Be 'ok'
        Set-History @((New-Commit 'c' 'FAILURE' 9), (New-Commit 'b' 'SUCCESS' 10))
        (Invoke-Verdict).hourly_status | Should -Be 'ok'
    }

    It 'MUST NOT FIRE: the workflow is new, or not on master yet' {
        Set-History @(New-Commit 'c' $null 9)
        (Invoke-Verdict).hourly_status | Should -Be 'ok'
        $global:FakeGh.WorkflowCreated = (Get-Date).ToUniversalTime().AddHours(-1)
        (Invoke-Verdict).hourly_status | Should -Be 'ok'
    }
}

Describe 'a newer master run still running' {
    It 'holds ok back as skip' {
        $newer = (New-Run 300 (Get-Date).ToUniversalTime().AddMinutes(-10)); $newer.status = 'in_progress'; $newer.conclusion = $null
        Use-Fixture @((New-Job 'Router'), (New-Job 'Tier 1 (Blocking) / Arch Tests')) @($newer)
        $r = Invoke-Verdict
        $r.router_status | Should -Be 'skip'
        $r.note | Should -Match 'Not closing router-master'
    }

    It 'does not hold failing back' {
        $newer = (New-Run 300 (Get-Date).ToUniversalTime().AddMinutes(-10)); $newer.status = 'queued'; $newer.conclusion = $null
        Use-Fixture @((New-Job 'Router' 'failure')) @($newer)
        (Invoke-Verdict).router_status | Should -Be 'failing'
    }

    It 'ignores a pending run older than the evaluated one' {
        $older = (New-Run 50 (Get-Date).ToUniversalTime().AddHours(-7)); $older.status = 'in_progress'
        Use-Fixture @((New-Job 'Router')) @($older)
        (Invoke-Verdict).router_status | Should -Be 'ok'
    }
}
