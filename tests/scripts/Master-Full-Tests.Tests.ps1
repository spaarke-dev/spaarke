# tests/scripts/Master-Full-Tests.Tests.ps1
# ---------------------------------------------------------------------------
# scripts/ci/master-full-tests.ps1: which master commit the hourly and manual unit-test runs test, and the commit
# status they write. The real script runs against a small real git repository and a fake `gh` that serves commit
# statuses and records what is written. No network.
#
# Must-fire controls (the tests run): never tested; a server change since the last green run; a newer result that is
#   not green; an unreadable history or path list. The status is `failure` for every outcome but a pass.
# Must-not-fire controls: the newest commit is green; only documentation changed since. Neither writes a status.
#
# Pester 5+:  Invoke-Pester tests/scripts/Master-Full-Tests.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Saved = @{}
    foreach ($n in 'GITHUB_OUTPUT', 'GITHUB_STEP_SUMMARY', 'TEST_SHA', 'VERDICT', 'TESTS_RESULT', 'RETRIED', 'GITHUB_EVENT_NAME', 'GITHUB_REF', 'GITHUB_REPOSITORY') {
        $Saved[$n] = [Environment]::GetEnvironmentVariable($n); [Environment]::SetEnvironmentVariable($n, $null)
    }

    # The script reads the router next to it, so it runs from a copy inside the test repository.
    $script:Work = Join-Path $TestDrive 'repo'
    New-Item -ItemType Directory -Force -Path (Join-Path $Work 'scripts/ci'), (Join-Path $Work '.github/workflows') | Out-Null
    Copy-Item (Join-Path $RepoRoot 'scripts/ci/master-full-tests*.ps1') (Join-Path $Work 'scripts/ci')
    $script:RouterSource = Join-Path $RepoRoot '.github/workflows/ci-router.yml'
    $script:Router = Join-Path $Work '.github/workflows/ci-router.yml'
    $script:FullTests = Join-Path $Work 'scripts/ci/master-full-tests.ps1'

    function Invoke-Git {
        $o = git -C $Work -c user.name=t -c user.email=t@example.test -c core.autocrlf=false -c commit.gpgsign=false -c core.hooksPath=no-hooks @args 2>&1
        if ($LASTEXITCODE) { throw "git $args`: $o" }
        return $o
    }
    function Add-Commit([string] $File, [string] $Message) {
        $p = Join-Path $Work $File
        New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
        Add-Content -LiteralPath $p -Value $Message
        Invoke-Git add $File | Out-Null
        Invoke-Git commit -q -m $Message | Out-Null
        return "$(Invoke-Git rev-parse HEAD)"
    }
    Invoke-Git init -q -b master | Out-Null
    $script:C1 = Add-Commit 'src/server/a.cs' 'one'
    Invoke-Git checkout -q -b side | Out-Null
    $script:Side = Add-Commit 'src/server/side.cs' 'not on master'
    Invoke-Git checkout -q master | Out-Null

    function global:gh {
        $global:LASTEXITCODE = 0
        $a = $args -join ' '
        if ($a -match '^api graphql') {
            if ($global:FakeStatuses -eq 'broken') { $global:LASTEXITCODE = 1; return 'HTTP 502' }
            $nodes = @(git -C $global:FakeRepo log --first-parent --format='%H %P' HEAD | ForEach-Object {
                    $sha, $parent = $_ -split ' '
                    $state = $global:FakeStatuses[$sha]
                    @{ oid = $sha; committedDate = '2026-12-25T10:00:00Z'; message = 'm'; parents = @{ nodes = @(if ($parent) { @{ oid = $parent } }) }
                        status = $(if ($state) { @{ context = @{ state = $state; targetUrl = 'u'; description = 'd' } } })
                    }
                })
            return (@{ data = @{ repository = @{ object = @{ oid = $nodes[0].oid; history = @{ pageInfo = @{ hasNextPage = $false }; nodes = $nodes } } } } } | ConvertTo-Json -Depth 12 -Compress)
        }
        if ($a -match '^api -X POST ') { $global:FakePosts += @($a); return '{}' }
        $global:LASTEXITCODE = 1
        return "fake gh: unexpected call: $a"
    }
    $global:FakeRepo = $Work

    # One run of the script: Run, Sha, Summary, Error, Exit.
    function Invoke-FullTests([hashtable] $Parameters) {
        $env:GITHUB_OUTPUT = Join-Path $TestDrive 'out.txt'; $env:GITHUB_STEP_SUMMARY = Join-Path $TestDrive 'summary.md'
        foreach ($f in $env:GITHUB_OUTPUT, $env:GITHUB_STEP_SUMMARY) { Set-Content -LiteralPath $f -Value '' -NoNewline }
        $r = @{ Error = ''; Exit = 0 }
        Push-Location $Work
        try { & $FullTests -Repo 'o/r' -RunUrl 'https://example.test/runs/1' @Parameters *>$null; $r.Exit = $LASTEXITCODE }
        catch { $r.Error = $_.Exception.Message }
        finally { Pop-Location }
        $o = "$(Get-Content -Raw $env:GITHUB_OUTPUT)"
        $r.Run = [regex]::Match($o, '(?m)^run=(\w+)').Groups[1].Value
        $r.Sha = [regex]::Match($o, '(?m)^sha=(\w+)').Groups[1].Value
        $r.Summary = "$(Get-Content -Raw $env:GITHUB_STEP_SUMMARY)"
        return $r
    }
    function Invoke-Hourly { Invoke-FullTests @{ Mode = 'Decide'; EventName = 'schedule'; Ref = 'refs/heads/master' } }
    function Invoke-Manual([string] $Sha, [string] $Ref = 'refs/heads/master') {
        Invoke-FullTests @{ Mode = 'Decide'; EventName = 'workflow_dispatch'; Ref = $Ref; Sha = $Sha }
    }
}

AfterAll {
    Remove-Item -LiteralPath $Work -Recurse -Force   # git's read-only objects: Pester cannot delete them on Windows
    foreach ($n in $Saved.Keys) { [Environment]::SetEnvironmentVariable($n, $Saved[$n]) }
    Remove-Item function:global:gh -ErrorAction SilentlyContinue
    Remove-Variable -Name FakeRepo, FakeStatuses, FakePosts -Scope Global -ErrorAction SilentlyContinue
}

Describe 'the hourly run' {
    BeforeEach {
        Mock Start-Sleep {}
        $global:FakeStatuses = @{}; $global:FakePosts = @()
        Invoke-Git reset -q --hard $C1 | Out-Null
        Copy-Item $RouterSource $Router
    }
    AfterEach { $global:FakePosts | Should -BeNullOrEmpty -Because 'deciding never writes a status' }

    It 'tests the newest commit when no commit was ever tested' {
        $new = Add-Commit 'docs/a.md' 'docs'
        $r = Invoke-Hourly
        $r.Run, $r.Sha, $r.Exit | Should -Be 'true', $new, 0
        $r.Summary | Should -Match 'No green full run found'
    }
    It 'tests nothing when the newest commit is green, and says so' {
        $global:FakeStatuses = @{ $C1 = 'SUCCESS' }
        $r = Invoke-Hourly
        $r.Run, $r.Exit | Should -Be 'false', 0
        $r.Summary | Should -Match 'Nothing was tested'
        $r.Summary | Should -Match "No new commit since the last green run \($C1\)"
        $r.Summary | Should -Match 'not evidence for any commit'
    }
    It 'tests nothing when only other files changed since the last green run, and says the newest commit is untested' {
        $global:FakeStatuses = @{ $C1 = 'SUCCESS' }
        Add-Commit 'docs/a.md' 'docs' | Out-Null
        $new = Add-Commit 'src/server-notes.txt' 'a neighbour of src/server'
        $r = Invoke-Hourly
        $r.Run | Should -Be 'false'
        $r.Summary | Should -Match "No server change since the last green run \($C1\).*$new, was not tested itself"
    }
    It 'tests the newest commit when a server file changed anywhere since the last green run: <file>' -ForEach @(
        @{ file = 'src/server/b.cs' }, @{ file = 'tests/unit/x.cs' }, @{ file = 'scripts/x.ps1' }, @{ file = 'global.json' }
    ) {
        $global:FakeStatuses = @{ $C1 = 'SUCCESS' }
        Add-Commit $file 'server' | Out-Null
        $new = Add-Commit 'docs/a.md' 'docs on top'
        $r = Invoke-Hourly
        $r.Run, $r.Sha, $r.Exit | Should -Be 'true', $new, 0
        $r.Summary | Should -Match 'Server code or tests changed'
    }
    It 'tests when a server file was moved out of the server folder' {
        $global:FakeStatuses = @{ $C1 = 'SUCCESS' }
        New-Item -ItemType Directory -Force -Path (Join-Path $Work 'docs') | Out-Null
        Invoke-Git mv src/server/a.cs docs/a.cs | Out-Null
        Invoke-Git commit -q -m move | Out-Null
        (Invoke-Hourly).Summary | Should -Match 'Server code or tests changed'
    }
    It 'tests again when the newest commit is <_>' -ForEach 'FAILURE', 'ERROR', 'PENDING' {
        $new = Add-Commit 'docs/a.md' 'docs'
        $global:FakeStatuses = @{ $C1 = 'SUCCESS'; $new = $_ }
        (Invoke-Hourly).Run | Should -Be 'true'
    }
    It 'tests when a commit between the last green and the newest one is red, although no server file changed' {
        $mid = Add-Commit 'docs/a.md' 'docs'
        Add-Commit 'docs/a.md' 'docs again' | Out-Null
        $global:FakeStatuses = @{ $C1 = 'SUCCESS'; $mid = 'FAILURE' }
        $r = Invoke-Hourly
        $r.Run | Should -Be 'true'
        $r.Summary | Should -Match "$mid is failure"
    }
    It 'tests when the statuses cannot be read' {
        $global:FakeStatuses = 'broken'
        $r = Invoke-Hourly
        $r.Run, $r.Sha, $r.Exit | Should -Be 'true', $C1, 0
        $r.Summary | Should -Match 'could not be determined'
    }
    It 'tests when the path list holds an entry it cannot read' {
        $global:FakeStatuses = @{ $C1 = 'SUCCESS' }
        Add-Commit 'docs/a.md' 'docs' | Out-Null
        (Get-Content -Raw $Router).Replace("- 'global.json'", "- 'src/**/*.json'") | Set-Content $Router
        (Invoke-Hourly).Summary | Should -Match 'could not be determined'
    }
    It 'tests nothing and fails when started from another branch' {
        $r = Invoke-FullTests @{ Mode = 'Decide'; EventName = 'schedule'; Ref = 'refs/heads/side' }
        $r.Run | Should -Be ''
        $r.Error | Should -Match 'on master'
    }
}

Describe 'a manual run' {
    BeforeEach {
        $global:FakeStatuses = @{ $C1 = 'SUCCESS' }; $global:FakePosts = @()
        Invoke-Git reset -q --hard $C1 | Out-Null
    }

    It 'always tests the given commit, also when it is green already and not the newest' {
        Add-Commit 'docs/a.md' 'docs' | Out-Null
        $r = Invoke-Manual $C1
        $r.Run, $r.Sha, $r.Error | Should -Be 'true', $C1, ''
    }
    It 'refuses <why>' -ForEach @(
        @{ why = 'a short SHA'; f = { $C1.Substring(0, 9) } }, @{ why = 'an empty value'; f = { '' } }, @{ why = 'a branch name'; f = { 'master' } }
        @{ why = 'a SHA and a newline'; f = { "$C1`n" } }, @{ why = 'an option'; f = { '--all' } }, @{ why = 'script text'; f = { "$C1; whoami" } }
        @{ why = 'a commit that does not exist'; f = { 'a' * 40 } }, @{ why = 'a commit that is not on master'; f = { $Side } }
    ) {
        $r = Invoke-Manual (& $f)
        $r.Run, $r.Sha | Should -Be '', ''
        $r.Error | Should -Match 'full 40-character|not on master'
    }
    It 'refuses to start from another branch' {
        (Invoke-Manual $C1 'refs/heads/side').Error | Should -Match 'on master'
    }
    It 'refuses an event it has no rule for' {
        (Invoke-FullTests @{ Mode = 'Decide'; EventName = 'push'; Ref = 'refs/heads/master' }).Error | Should -Match "No rule for event 'push'"
    }
}

Describe 'the commit status' {
    BeforeEach { Mock Start-Sleep {}; $global:FakePosts = @() }

    It 'is pending on the tested commit while the tests run' {
        Invoke-FullTests @{ Mode = 'Pending'; Sha = $C1 } | Out-Null
        $global:FakePosts | Should -HaveCount 1
        $global:FakePosts[0] | Should -Match "repos/o/r/statuses/$C1 -f state=pending -f context=master-full-unit-tests .*target_url=https://example.test/runs/1"
    }
    It 'is <state> for <why>' -ForEach @(
        @{ why = 'every shard passed'; v = 'pass'; t = 'success'; state = 'success' }
        @{ why = 'a failed shard'; v = 'fail'; t = 'success'; state = 'failure' }
        @{ why = 'a timed-out shard'; v = 'no-verdict'; t = 'success'; state = 'failure' }
        @{ why = 'every shard cancelled'; v = 'cancelled'; t = 'cancelled'; state = 'failure' }
        @{ why = 'no verdict at all'; v = ''; t = 'success'; state = 'failure' }
        @{ why = 'tests that were skipped'; v = ''; t = 'skipped'; state = 'failure' }
        @{ why = 'a pass in a call that did not succeed'; v = 'pass'; t = 'cancelled'; state = 'failure' }
        @{ why = 'an unknown verdict'; v = 'Pass'; t = 'success'; state = 'failure' }
    ) {
        $r = Invoke-FullTests @{ Mode = 'Result'; Sha = $C1; Verdict = $v; TestsResult = $t }
        $global:FakePosts | Should -HaveCount 1
        $global:FakePosts[0] | Should -Match "statuses/$C1 -f state=$state -f context=master-full-unit-tests"
        $r.Exit | Should -Be $(if ($state -eq 'success') { 0 } else { 1 })
        $r.Summary | Should -Match "${C1}: $state"
    }
    It 'says how many tests needed a retry, and stays <state>: <v>, "<n>"' -ForEach @(
        @{ v = 'pass'; n = '1'; state = 'success'; text = 'shard passed; 1 test needed a retry\.' }
        @{ v = 'pass'; n = '3'; state = 'success'; text = 'shard passed; 3 tests needed a retry\.' }
        @{ v = 'pass'; n = '0'; state = 'success'; text = 'shard ran and passed\.' }
        @{ v = 'pass'; n = ''; state = 'success'; text = 'shard ran and passed\.' }
        @{ v = 'pass'; n = '2 x'; state = 'success'; text = 'shard ran and passed\.' }
        @{ v = 'fail'; n = '2'; state = 'failure'; text = 'failed or lost its verdict\.' }
    ) {
        Invoke-FullTests @{ Mode = 'Result'; Sha = $C1; Verdict = $v; TestsResult = 'success'; Retried = $n } | Out-Null
        $global:FakePosts | Should -HaveCount 1
        $global:FakePosts[0] | Should -Match "-f state=$state .*-f description=[^=]*$text"
    }
    It 'is written for a full SHA only' {
        (Invoke-FullTests @{ Mode = 'Result'; Sha = ''; Verdict = 'pass'; TestsResult = 'success' }).Error | Should -Match 'full 40-character'
        $global:FakePosts | Should -BeNullOrEmpty
    }
}

Describe 'the shared helpers' {
    BeforeAll { . (Join-Path $RepoRoot 'scripts/ci/master-full-tests-lib.ps1') }

    It 'read the router path list, and match folders and files exactly' {
        $paths = Get-DotnetTestPath $RouterSource
        $paths.Count | Should -BeGreaterThan 10
        foreach ($f in 'src/server/api/x.cs', 'global.json', '.github/workflows/ci-tier2-advisory.yml') { Test-DotnetTestPath $f $paths | Should -BeTrue -Because $f }
        foreach ($f in 'src/server-notes.txt', 'docs/src/server/a.md', 'x/global.json', 'global.json/x') { Test-DotnetTestPath $f $paths | Should -BeFalse -Because $f }
    }
    It 'follow only the first parent, across pages, and stop at the last green commit' {
        $script:Pages = @(
            @{ next = $true; nodes = @(@('d', 'c', $null), @('9', '8', 'SUCCESS'), @('c', 'b', 'FAILURE')) }   # 9: a pull request commit
            @{ next = $true; nodes = @(@('8', 'a', $null), @('b', 'a', 'SUCCESS'), @('a', '7', 'SUCCESS')) }
        )
        Mock Invoke-GhJson {
            $page = $Pages[$(if ($GhArgs -contains 'after=x') { 1 } else { 0 })]
            $nodes = @($page.nodes | ForEach-Object { @{ oid = $_[0]; committedDate = '2026-12-25T10:00:00Z'; message = "Merge pull request #1 from o/b`n`nfix ``x`` for @y"; parents = @{ nodes = @(@{ oid = $_[1] }) }
                        status = $(if ($_[2]) { @{ context = @{ state = $_[2] } } }) } })
            @{ data = @{ repository = @{ object = @{ oid = 'd'; history = @{ pageInfo = @{ hasNextPage = $page.next; endCursor = 'x' }; nodes = $nodes } } } } } | ConvertTo-Json -Depth 12 | ConvertFrom-Json
        }
        $h = Get-MasterTestHistory -Repo 'o/r' -Revision 'refs/heads/master'
        $h.Sha -join '' | Should -Be 'dcb'
        $h[0].Title | Should -Be "#1 fix 'x' for @y"
        Should -Invoke Invoke-GhJson -Times 2 -Exactly
    }
}
