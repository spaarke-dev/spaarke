# tests/scripts/Select-BlockingFailures.Tests.ps1
# ---------------------------------------------------------------------------
# scripts/ci/select-blocking-failures.ps1 decides which twice-failed unit tests fail the
# unit-test verdict, and so the required `CI / Router` check.
#
# Must-fire controls (the gate blocks): a failed test that is not listed; a listed test's
# namesake in another class; a malformed list (throws, which the workflow reads as fail).
# Must-not-fire controls: no failures; a listed test; a [Theory] row of a listed test.
#
# Pester 5+:  Invoke-Pester tests/scripts/Select-BlockingFailures.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:Sut = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' 'scripts' 'ci' 'select-blocking-failures.ps1')).Path
    function New-List([object[]]$Entries) {
        $p = Join-Path $TestDrive ("known-" + [guid]::NewGuid().ToString('N') + ".json")
        @{ entries = @($Entries) } | ConvertTo-Json -Depth 5 | Set-Content -Path $p
        $p
    }
    $script:Listed = @{ test = 'Ns.Area.FooTests.Breaks_OnMaster'; issue = 4512; reason = 'fails on master' }
}

Describe 'select-blocking-failures' {
    It 'blocks a failed test that is not listed' {
        $r = & $Sut -FailedTest 'Ns.Area.BarTests.New_Failure' -KnownFailuresPath (New-List @($Listed))
        $r.Blocking | Should -Be @('Ns.Area.BarTests.New_Failure')
        $r.Known.Count | Should -Be 0
    }
    It 'does not block a listed test' {
        $r = & $Sut -FailedTest 'Ns.Area.FooTests.Breaks_OnMaster' -KnownFailuresPath (New-List @($Listed))
        $r.Blocking.Count | Should -Be 0
        $r.Known[0].Issue | Should -Be 4512
    }
    It 'does not block a theory row of a listed test' {
        $r = & $Sut -FailedTest 'Ns.Area.FooTests.Breaks_OnMaster(x: 1)' -KnownFailuresPath (New-List @($Listed))
        $r.Blocking.Count | Should -Be 0
    }
    It 'blocks a test whose name only starts like a listed one' {
        $r = & $Sut -FailedTest 'Ns.Area.FooTests.Breaks_OnMasterToo', 'Ns.Other.FooTests.Breaks_OnMaster' -KnownFailuresPath (New-List @($Listed))
        $r.Blocking.Count | Should -Be 2
    }
    It 'returns nothing when no test failed' {
        $r = & $Sut -FailedTest @() -KnownFailuresPath (New-List @($Listed))
        $r.Blocking.Count | Should -Be 0
        $r.Known.Count | Should -Be 0
    }
    It 'splits a mixed set' {
        $r = & $Sut -FailedTest 'Ns.Area.FooTests.Breaks_OnMaster', 'Ns.Area.BarTests.New_Failure' -KnownFailuresPath (New-List @($Listed))
        $r.Blocking | Should -Be @('Ns.Area.BarTests.New_Failure')
        $r.Known.Count | Should -Be 1
    }
    It 'refuses an entry that names a class or namespace, not a method' -ForEach @('Ns.FooTests', 'Ns', 'Ns.Area.*', '') {
        { & $Sut -FailedTest 'Ns.Area.BarTests.X' -KnownFailuresPath (New-List @(@{ test = $_; issue = 1; reason = 'r' })) } | Should -Throw
    }
    It 'refuses an entry without an issue or a reason' {
        { & $Sut -FailedTest 'a' -KnownFailuresPath (New-List @(@{ test = 'Ns.Area.FooTests.M'; reason = 'r' })) } | Should -Throw
        { & $Sut -FailedTest 'a' -KnownFailuresPath (New-List @(@{ test = 'Ns.Area.FooTests.M'; issue = 5; reason = ' ' })) } | Should -Throw
    }
    It 'throws when the list is missing or has no entries array' {
        { & $Sut -FailedTest 'a' -KnownFailuresPath (Join-Path $TestDrive 'absent.json') } | Should -Throw
        $p = Join-Path $TestDrive 'noentries.json'; '{}' | Set-Content $p
        { & $Sut -FailedTest 'a' -KnownFailuresPath $p } | Should -Throw
    }
    It 'accepts the list checked into the repo' {
        $repoList = Join-Path $PSScriptRoot '..' '.known-unit-test-failures.json'
        $r = & $Sut -FailedTest 'Ns.Area.BarTests.New_Failure' -KnownFailuresPath $repoList
        $r.Blocking.Count | Should -Be 1
    }
}
