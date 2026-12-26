# tests/scripts/Unit-Test-Verdict.Tests.ps1
# ---------------------------------------------------------------------------
# The unit-test gate: scripts/ci/classify-and-retry.ps1 (which methods to re-run),
# scripts/ci/unit-test-verdict.ps1 (one shard: pass | fail) and
# scripts/ci/aggregate-unit-test-verdicts.ps1 (all shards: pass | fail | no-verdict | cancelled).
# Every result but `pass` fails the required `CI / Router` check when tests were due (the last Describe runs
# that step of ci-router.yml). Synthetic TRX files, no dotnet.
#
# Must-fire controls (the gate blocks): a method failing both passes; a pass-1 failure that did
# not re-run; no test run; an aborted host; an unparsable TRX; a malformed known-failures list;
# a `fail` shard beside a timed-out one; a verdict file missing with no shard cancelled.
# Must-not-fire controls: a flaky failure that passes on retry, including a test with a display
# name containing quotes; a neighbour that fails only in pass 2; a known failure; tests
# that were not due.
#
# Pester 5+:  Invoke-Pester tests/scripts/Unit-Test-Verdict.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $ci = Join-Path $PSScriptRoot '..' '..' 'scripts' 'ci'
    $script:Verdict = (Resolve-Path (Join-Path $ci 'unit-test-verdict.ps1')).Path
    $script:Aggregate = (Resolve-Path (Join-Path $ci 'aggregate-unit-test-verdicts.ps1')).Path
    $script:Classify = (Resolve-Path (Join-Path $ci 'classify-and-retry.ps1')).Path
    $script:Shards = @('a', 'b', 'c')

    # $Tests: @{ Class; Method; Display (optional); Outcome }
    function New-Trx([string]$Dir, [object[]]$Tests, [string]$SummaryOutcome = 'Completed', [string]$Name = 'r.trx') {
        New-Item -ItemType Directory -Force -Path $Dir | Out-Null
        $defs = ''; $results = ''; $i = 0
        foreach ($t in $Tests) {
            $i++; $id = "00000000-0000-0000-0000-{0:d12}" -f $i
            $display = if ($t.Display) { $t.Display } else { "$($t.Class).$($t.Method)" }
            $d = [System.Security.SecurityElement]::Escape($display)
            $defs += "<UnitTest name=`"$d`" id=`"$id`"><TestMethod className=`"$($t.Class)`" name=`"$($t.Method)`" /></UnitTest>"
            $results += "<UnitTestResult testId=`"$id`" testName=`"$d`" outcome=`"$($t.Outcome)`" />"
        }
        $xml = "<?xml version=`"1.0`" encoding=`"utf-8`"?><TestRun xmlns=`"http://microsoft.com/schemas/VisualStudio/TeamTest/2010`"><Results>$results</Results><TestDefinitions>$defs</TestDefinitions><ResultSummary outcome=`"$SummaryOutcome`" /></TestRun>"
        Set-Content -Path (Join-Path $Dir $Name) -Value $xml -Encoding utf8
    }
    function New-Case {
        $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        @{ Root = $root; P1 = Join-Path $root 'p1'; P2 = Join-Path $root 'p2'; File = Join-Path $root 'verdict' 'v.txt'; Known = Join-Path $root 'known.json' }
    }
    function Set-Known($Case, [object[]]$Entries = @()) {
        New-Item -ItemType Directory -Force -Path $Case.Root | Out-Null
        @{ entries = @($Entries) } | ConvertTo-Json -Depth 5 | Set-Content -Path $Case.Known
    }
    function Get-Verdict($Case, [string]$Pass1Outcome = 'failure', [string]$RetryNeeded = 'true', [string]$RetryMethods = '') {
        if (-not (Test-Path $Case.Known)) { Set-Known $Case }
        & $Verdict -Pass1Directory $Case.P1 -Pass2Directory $Case.P2 -VerdictFile $Case.File -Pass1Outcome $Pass1Outcome `
            -RetryNeeded $RetryNeeded -RetryMethods $RetryMethods -KnownFailuresPath $Case.Known 6>$null | Out-Null
        Get-Content $Case.File -Raw
    }
    function Get-Aggregate([hashtable]$Files, [string]$ShardJobResult = 'success') {
        $dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        foreach ($k in $Files.Keys) { Set-Content -Path (Join-Path $dir "verdict-Debug-$k.txt") -Value $Files[$k] -NoNewline }
        & $Aggregate -VerdictDirectory $dir -ExpectedShard $Shards -ShardJobResult $ShardJobResult 6>$null | Select-Object -Last 1
    }
    $script:Ok = @{ Class = 'Ns.Area.FooTests'; Method = 'Works'; Outcome = 'Passed' }
    function T([string]$Method, [string]$Outcome, [string]$Display) { @{ Class = 'Ns.Area.FooTests'; Method = $Method; Outcome = $Outcome; Display = $Display } }
}

Describe 'unit-test-verdict (one shard)' {
    It 'passes when pass 1 is clean' {
        $c = New-Case; New-Trx $c.P1 @($Ok)
        Get-Verdict $c -Pass1Outcome success -RetryNeeded false | Should -Be 'pass'
    }
    It 'passes when the failure passes on retry' {
        $c = New-Case; New-Trx $c.P1 @($Ok, (T Save Failed)); New-Trx $c.P2 @((T Save Passed))
        Get-Verdict $c -RetryMethods 'Ns.Area.FooTests.Save' | Should -Be 'pass'
    }
    It 'passes when a flaky test has a display name with quotes' {
        $n = 'T252: the "Save" button works; really'
        $c = New-Case; New-Trx $c.P1 @($Ok, (T Save Failed $n)); New-Trx $c.P2 @((T Save Passed $n))
        Get-Verdict $c -RetryMethods 'Ns.Area.FooTests.Save' | Should -Be 'pass'
    }
    It 'FAILS when a method fails both passes' {
        $c = New-Case; New-Trx $c.P1 @($Ok, (T Save Failed)); New-Trx $c.P2 @((T Save Failed))
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when one theory row fails both passes' {
        $c = New-Case
        New-Trx $c.P1 @((T Save Failed 'Ns.Area.FooTests.Save(x: 1)'), (T Save Passed 'Ns.Area.FooTests.Save(x: 2)'))
        New-Trx $c.P2 @((T Save Failed 'Ns.Area.FooTests.Save(x: 1)'), (T Save Passed 'Ns.Area.FooTests.Save(x: 2)'))
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'does not count a neighbour that fails only in pass 2' {
        $c = New-Case
        New-Trx $c.P1 @((T Save Failed), (T SaveAll Passed))
        New-Trx $c.P2 @((T Save Passed), (T SaveAll Failed))
        Get-Verdict $c | Should -Be 'pass'
    }
    It 'FAILS when a pass-1 failure did not run in pass 2' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed), (T Load Failed)); New-Trx $c.P2 @((T Save Passed))
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when the classifier asked for a method that did not run in pass 2' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save Passed))
        Get-Verdict $c -RetryMethods 'Ns.Area.FooTests.Save;Ns.Area.FooTests.Gone' | Should -Be 'fail'
    }
    It 'passes when the method that fails both passes is a known failure' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save Failed))
        Set-Known $c @(@{ test = 'Ns.Area.FooTests.Save'; issue = 4512; reason = 'fails on master' })
        Get-Verdict $c | Should -Be 'pass'
    }
    It 'FAILS when a known failure and a new failure both fail twice' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed), (T Load Failed)); New-Trx $c.P2 @((T Save Failed), (T Load Failed))
        Set-Known $c @(@{ test = 'Ns.Area.FooTests.Save'; issue = 4512; reason = 'fails on master' })
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when the known-failures list is malformed' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save Failed))
        New-Item -ItemType Directory -Force -Path $c.Root | Out-Null; '{ not json' | Set-Content $c.Known
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when no test ran (build failure, empty filter)' {
        $c = New-Case
        Get-Verdict $c -Pass1Outcome failure -RetryNeeded false | Should -Be 'fail'
    }
    It 'FAILS when the test host aborted' {
        $c = New-Case; New-Trx $c.P1 @($Ok) -SummaryOutcome Aborted
        Get-Verdict $c -Pass1Outcome failure -RetryNeeded false | Should -Be 'fail'
    }
    It 'FAILS when pass 1 exited with an error and no test is marked failed' {
        $c = New-Case; New-Trx $c.P1 @($Ok)
        Get-Verdict $c -Pass1Outcome failure -RetryNeeded false | Should -Be 'fail'
    }
    It 'FAILS when a TRX cannot be parsed' {
        $c = New-Case; New-Trx $c.P1 @($Ok); '<TestRun><broken' | Set-Content (Join-Path $c.P1 'bad.trx')
        Get-Verdict $c -Pass1Outcome success -RetryNeeded false | Should -Be 'fail'
    }
    It 'FAILS when pass 2 produced no results' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed))
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when the host aborts in pass 2 after some rows passed' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save Passed)) -SummaryOutcome Aborted
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when a test host never started, even beside a flaky failure that passed on retry' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save Passed))
        New-Trx $c.P1 @() -SummaryOutcome Failed -Name 'hostless.trx'
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'FAILS when the failed test is skipped in pass 2' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save NotExecuted))
        Get-Verdict $c | Should -Be 'fail'
    }
    It 'does not read a normal failing run as an aborted host' {
        $c = New-Case; New-Trx $c.P1 @($Ok, (T Save Failed)) -SummaryOutcome Failed; New-Trx $c.P2 @((T Save Passed))
        Get-Verdict $c | Should -Be 'pass'
    }
    It 'FAILS when failures exist but no retry was requested' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed))
        Get-Verdict $c -RetryNeeded '' | Should -Be 'fail'
    }
}

Describe 'the number of retried tests (information only)' {
    BeforeAll {
        function Get-Retried($Case) { Get-Content (Join-Path $Case.Root 'verdict' 'retried-v.txt') -Raw -ErrorAction SilentlyContinue }
        function Get-AggregateOutput([hashtable]$Files) {
            $dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('N')); $out = "$dir.out"
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            foreach ($s in $Shards) { Set-Content -Path (Join-Path $dir "verdict-Debug-$s.txt") -Value 'pass' -NoNewline }
            foreach ($k in $Files.Keys) { Set-Content -Path (Join-Path $dir $k) -Value $Files[$k] -NoNewline }
            $saved = $env:GITHUB_OUTPUT; $env:GITHUB_OUTPUT = $out
            try { & $Aggregate -VerdictDirectory $dir -ExpectedShard $Shards -ShardJobResult success *>$null } finally { $env:GITHUB_OUTPUT = $saved }
            (Get-Content $out) -join ';'
        }
    }
    It 'counts the methods that passed on retry, not the known failures' {
        $c = New-Case
        New-Trx $c.P1 @((T Save Failed), (T Load Failed), (T Old Failed)); New-Trx $c.P2 @((T Save Passed), (T Load Passed), (T Old Failed))
        Set-Known $c @(@{ test = 'Ns.Area.FooTests.Old'; issue = 4512; reason = 'fails on master' })
        Get-Verdict $c | Should -Be 'pass'
        Get-Retried $c | Should -Be '2'
    }
    It 'writes nothing for a clean pass or a failure' {
        $c = New-Case; New-Trx $c.P1 @($Ok)
        Get-Verdict $c -Pass1Outcome success -RetryNeeded false | Should -Be 'pass'
        Get-Retried $c | Should -BeNullOrEmpty
        $c = New-Case; New-Trx $c.P1 @((T Save Failed), (T Load Failed)); New-Trx $c.P2 @((T Save Passed), (T Load Failed))
        Get-Verdict $c | Should -Be 'fail'
        Get-Retried $c | Should -BeNullOrEmpty
    }
    It 'cannot turn a pass into a fail when it cannot be written' {
        $c = New-Case; New-Trx $c.P1 @((T Save Failed)); New-Trx $c.P2 @((T Save Passed))
        New-Item -ItemType Directory -Force -Path (Join-Path $c.Root 'verdict' 'retried-v.txt') | Out-Null
        Get-Verdict $c | Should -Be 'pass'
    }
    It 'is summed over the shards, and never changes the result' {
        Get-AggregateOutput @{} | Should -Be 'result=pass;retried=0'
        Get-AggregateOutput @{ 'retried-verdict-Debug-a.txt' = '1'; 'retried-verdict-Debug-c.txt' = '2' } | Should -Be 'result=pass;retried=3'
        Get-AggregateOutput @{ 'retried-verdict-Debug-a.txt' = 'x'; 'retried-verdict-Debug-b.txt' = '' } | Should -Be 'result=pass;retried=0'
    }
}

Describe 'aggregate-unit-test-verdicts (all shards)' {
    It 'passes when every shard passed' { Get-Aggregate @{ a = 'pass'; b = 'pass'; c = 'pass' } | Should -Be 'pass' }
    It 'FAILS when a shard failed' { Get-Aggregate @{ a = 'pass'; b = 'fail'; c = 'pass' } | Should -Be 'fail' }
    It 'FAILS when one shard failed and another timed out' { Get-Aggregate @{ a = 'fail'; b = 'pass' } -ShardJobResult cancelled | Should -Be 'fail' }
    It 'gives no-verdict when a shard timed out and the rest passed' { Get-Aggregate @{ a = 'pass'; b = 'pass' } -ShardJobResult cancelled | Should -Be 'no-verdict' }
    It 'gives cancelled when nothing reported and the job was cancelled' { Get-Aggregate @{} -ShardJobResult cancelled | Should -Be 'cancelled' }
    It 'FAILS when a verdict is missing and no shard was cancelled' { Get-Aggregate @{ a = 'pass'; b = 'pass' } -ShardJobResult success | Should -Be 'fail' }
    It 'FAILS when nothing reported and no shard was cancelled' { Get-Aggregate @{} -ShardJobResult failure | Should -Be 'fail' }
    It 'FAILS on a shard the list does not know' { Get-Aggregate @{ a = 'pass'; b = 'pass'; c = 'pass'; zz = 'pass' } | Should -Be 'fail' }
    It 'FAILS on an empty or unknown verdict value' {
        Get-Aggregate @{ a = 'pass'; b = ''; c = 'pass' } | Should -Be 'fail'
        Get-Aggregate @{ a = 'pass'; b = 'PASS '; c = 'passed' } | Should -Be 'fail'
    }
}

Describe 'ci-router.yml: Unit-test verdict step' {
    BeforeAll {
        # The step's own script, read from the workflow, so the controls test what CI runs.
        $lines = (Get-Content -Raw (Join-Path $PSScriptRoot '..' '..' '.github' 'workflows' 'ci-router.yml')) -replace "`r" -split "`n"
        $at = [array]::FindIndex($lines, [Predicate[string]] { param($l) $l -match '^      - name: Unit-test verdict' })
        $run = [array]::FindIndex($lines, $at, [Predicate[string]] { param($l) $l -eq '        run: |' })
        $script:Step = @(foreach ($l in $lines[($run + 1)..($lines.Count - 1)]) { if ($l -and $l -notmatch '^ {10}') { break }; $l -replace '^ {10}' }) -join "`n"
        # On Windows the first `bash` on PATH can be WSL; Git's own is next to git.
        $script:Bash = if ($IsWindows) { Join-Path (git --exec-path) '..' '..' '..' 'bin' 'bash.exe' } else { 'bash' }
        function Get-RouterStep([string]$Verdict, [string]$Expected, [string]$Tier2, [string]$EventName = 'pull_request') {
            $saved = $env:GITHUB_STEP_SUMMARY
            $script:StepSummary = (Join-Path $TestDrive 'router-summary.md') -replace '\\', '/'
            Set-Content -LiteralPath $StepSummary -Value '' -NoNewline
            $env:UNIT_TESTS = $Verdict; $env:TESTS_EXPECTED = $Expected; $env:TIER2_RESULT = $Tier2; $env:EVENT_NAME = $EventName
            $env:COMMIT_URL = 'https://example.test/commit/abc'; $env:GITHUB_STEP_SUMMARY = $StepSummary
            try { $Step | & $Bash -e -s *>$null; $LASTEXITCODE }
            finally {
                Remove-Item Env:UNIT_TESTS, Env:TESTS_EXPECTED, Env:TIER2_RESULT, Env:EVENT_NAME, Env:COMMIT_URL -ErrorAction SilentlyContinue
                $env:GITHUB_STEP_SUMMARY = $saved
            }
        }
    }
    It 'BLOCKS: <why>' -ForEach @(
        @{ why = 'a failed test'; v = 'fail'; due = 'true'; t = 'success' }
        @{ why = 'one shard cancelled or timed out'; v = 'no-verdict'; due = 'true'; t = 'success' }
        @{ why = 'every shard cancelled or timed out'; v = 'cancelled'; due = 'true'; t = 'success' }
        @{ why = 'tests due, Tier 2 cancelled, no result'; v = ''; due = 'true'; t = 'cancelled' }
        @{ why = 'tests due, no result'; v = ''; due = 'true'; t = 'success' }
        @{ why = 'an unknown verdict'; v = 'passed'; due = 'true'; t = 'success' }
    ) { Get-RouterStep $v $due $t | Should -Be 1 }
    It 'does not block: <why>' -ForEach @(
        @{ why = 'every shard passed'; v = 'pass'; due = 'true'; t = 'success' }
        @{ why = 'tests passed, another advisory job was cancelled'; v = 'pass'; due = 'true'; t = 'cancelled' }
        @{ why = 'no tests due'; v = ''; due = 'false'; t = 'success' }
        @{ why = 'no tests due, Tier 2 cancelled'; v = ''; due = 'false'; t = 'cancelled' }
        @{ why = 'Tier 2 skipped (documentation only, or a draft)'; v = ''; due = 'true'; t = 'skipped' }
    ) { Get-RouterStep $v $due $t | Should -Be 0 }
    It 'says on a push that the tests were not run, and where the result is' {
        Get-RouterStep '' 'false' 'success' 'push' | Should -Be 0
        $text = Get-Content -Raw $StepSummary
        $text | Should -Match 'NOT RUN for this commit'
        $text | Should -Match '`master-full-unit-tests` on \[this commit\]\(https://example.test/commit/abc\)'
    }
    It 'does not say so when a push ran them (CI_MASTER_TESTS_EVERY_PUSH), and blocks when they did not pass' {
        Get-RouterStep 'pass' 'true' 'success' 'push' | Should -Be 0
        "$(Get-Content -Raw $StepSummary)" | Should -Not -Match 'NOT RUN'
        Get-RouterStep 'fail' 'true' 'success' 'push' | Should -Be 1
        Get-RouterStep '' 'true' 'success' 'push' | Should -Be 1
    }
    It 'does not say so on a pull request without unit tests' {
        Get-RouterStep '' 'false' 'success' | Should -Be 0
        "$(Get-Content -Raw $StepSummary)" | Should -Not -Match 'NOT RUN'
    }
}

Describe 'classify-and-retry (which methods to re-run)' {
    BeforeEach {
        $script:Out = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.out')
        $script:Reg = Join-Path $TestDrive 'registry.json'
        '{ "TimingSensitive": [], "ConcurrencySensitive": [] }' | Set-Content $Reg
        $script:SavedOut = $env:GITHUB_OUTPUT; $env:GITHUB_OUTPUT = $Out
    }
    AfterEach { $env:GITHUB_OUTPUT = $SavedOut }
    It 'asks for the method name, not the display name' {
        $c = New-Case; New-Trx $c.P1 @($Ok, (T Save Failed 'T252: the "Save" button works'), (T Load Failed 'Ns.Area.FooTests.Load(x: 1)'))
        & $Classify -TrxDirectory $c.P1 -RegistryPath $Reg *>$null
        $o = Get-Content $Out -Raw
        $o | Should -Match 'retry_needed=true'
        $o | Should -Match 'retry_methods=Ns\.Area\.FooTests\.Load;Ns\.Area\.FooTests\.Save'
        $o | Should -Match 'retry_filter=FullyQualifiedName~Ns\.Area\.FooTests\.Load\|FullyQualifiedName~Ns\.Area\.FooTests\.Save'
        $o | Should -Not -Match 'T252'
    }
    It 'asks for no retry when nothing failed' {
        $c = New-Case; New-Trx $c.P1 @($Ok)
        & $Classify -TrxDirectory $c.P1 -RegistryPath $Reg *>$null
        Get-Content $Out -Raw | Should -Match 'retry_needed=false'
    }
}
