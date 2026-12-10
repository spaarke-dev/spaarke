# tests/scripts/Invoke-TestLeakCheck.Tests.ps1
# ---------------------------------------------------------------------------
# scripts/quality/Invoke-TestLeakCheck.ps1 is the leak-check evidence every bff-test-host-sharing-r1 conversion PR shows
# (FR-08): normal, reversed and each-test-alone runs must give the same outcome. These tests run the real script against a
# fake `dotnet` (a PowerShell function that shadows the dotnet executable and writes a TRX with canned outcomes), so no
# build and no test run happen.
#
# Must-fire controls (each fails if the guard it protects is removed):
#   - every test failed identically in all three runs -> exit 2 "PROVES NOTHING", never 0 "IDENTICAL"
#   - a -Project that does not exist                   -> exit 2 "could not run", never 1 (= DIFFERENT)
#   - one test passes normally and fails alone         -> exit 1 DIFFERENT
# Must-not-fire controls: all pass -> exit 0; one test failing identically beside a passing one -> exit 0, and the verdict
# line counts it.
#
# Pester 5+:  Invoke-Pester tests/scripts/Invoke-TestLeakCheck.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:Script = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' 'scripts' 'quality' 'Invoke-TestLeakCheck.ps1')).Path
    $script:Class = 'Planted.LeakTests'

    # Outcome per test method and run ("normal", "reversed", "alone"). Set per test.
    $global:FakeLeakOutcomes = @{}
    $global:FakeLeakMalformedTrx = $false   # set per test: the fake then writes an unreadable TRX

    # Fake `dotnet test`: writes the TRX the script asked for, with one result per method the filter selects.
    function global:dotnet {
        $global:LASTEXITCODE = 0
        $trx = (($args | Where-Object { $_ -like 'trx;LogFileName=*' }) -replace '^trx;LogFileName=', '')
        $dir = $args[[array]::IndexOf($args, '--results-directory') + 1]
        $filter = $args[[array]::IndexOf($args, '--filter') + 1]
        $run = if ($trx -like 'alone-*') { 'alone' } else { [IO.Path]::GetFileNameWithoutExtension($trx) }
        if ($global:FakeLeakMalformedTrx) { [IO.File]::WriteAllText((Join-Path $dir $trx), '<TestRun><Results>'); return }
        $results = ''
        $definitions = ''
        $i = 0
        foreach ($method in $global:FakeLeakOutcomes.Keys) {
            if ($filter -like 'FullyQualifiedName=*' -and $filter -ne "FullyQualifiedName=$($script:Class).$method") { continue }
            $i++
            $results += "<UnitTestResult testId=`"id$i`" testName=`"$($script:Class).$method`" outcome=`"$($global:FakeLeakOutcomes[$method][$run])`" />"
            $definitions += "<UnitTest id=`"id$i`" name=`"$method`"><TestMethod className=`"$($script:Class)`" name=`"$method`" /></UnitTest>"
        }
        $xml = "<TestRun xmlns=`"http://microsoft.com/schemas/VisualStudio/TeamTest/2010`"><Results>$results</Results><TestDefinitions>$definitions</TestDefinitions></TestRun>"
        [IO.File]::WriteAllText((Join-Path $dir $trx), $xml)
    }

    function Invoke-LeakCheck([string] $Project) {
        $out = & $script:Script -Class $script:Class -Project $Project -NoBuild -OutputDirectory (Join-Path $TestDrive 'out') 6>&1 2>&1 | Out-String
        [pscustomobject]@{ Exit = $LASTEXITCODE; Output = $out }
    }

    function Set-Outcomes([hashtable] $ByMethod) {
        $global:FakeLeakOutcomes = @{}
        foreach ($m in $ByMethod.Keys) {
            $o = $ByMethod[$m]
            $global:FakeLeakOutcomes[$m] = if ($o -is [string]) { @{ normal = $o; reversed = $o; alone = $o } } else { $o }
        }
    }
}

AfterAll {
    Remove-Item Function:\dotnet -ErrorAction SilentlyContinue
    Remove-Variable FakeLeakOutcomes -Scope Global -ErrorAction SilentlyContinue
}

Describe 'Invoke-TestLeakCheck' {
    BeforeEach {
        $script:Project = Join-Path $TestDrive 'Planted.Tests.csproj'
        Set-Content -LiteralPath $script:Project -Value '<Project />'
    }

    Context 'must fire' {
        It 'exits 2 (proves nothing), not 0, when every test failed identically in all three runs' {
            Set-Outcomes @{ First = 'Failed'; Second = 'Failed' }
            $r = Invoke-LeakCheck $script:Project
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'VERDICT: PROVES NOTHING - no test passed in all three runs \(2 failed in all three runs'
            $r.Output | Should -Not -Match 'VERDICT: IDENTICAL'
        }

        It 'exits 2 (could not run), not 1, when the test project does not exist' {
            Set-Outcomes @{ First = 'Passed' }
            $r = Invoke-LeakCheck (Join-Path $TestDrive 'missing.csproj')
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'LEAK CHECK COULD NOT RUN: test project not found'
        }

        It 'exits 2 (could not run), not 1, when an unexpected error occurs (unreadable TRX)' {
            Set-Outcomes @{ First = 'Passed' }
            $global:FakeLeakMalformedTrx = $true
            try { $r = Invoke-LeakCheck $script:Project } finally { $global:FakeLeakMalformedTrx = $false }
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'LEAK CHECK COULD NOT RUN'
        }

        It 'exits 1 when a test passes in the normal order and fails alone' {
            Set-Outcomes @{ First = 'Passed'; Second = @{ normal = 'Passed'; reversed = 'Passed'; alone = 'Failed' } }
            $r = Invoke-LeakCheck $script:Project
            $r.Exit | Should -Be 1
            $r.Output | Should -Match 'VERDICT: DIFFERENT .*\(0 failed in all three runs\)'
        }
    }

    Context 'must not fire' {
        It 'exits 0 when every test passed in all three runs' {
            Set-Outcomes @{ First = 'Passed'; Second = 'Passed' }
            $r = Invoke-LeakCheck $script:Project
            $r.Exit | Should -Be 0
            $r.Output | Should -Match 'VERDICT: IDENTICAL .*\(0 failed in all three runs\)'
        }

        It 'exits 0 and counts the failure in the verdict line when one test fails identically beside a passing one' {
            Set-Outcomes @{ First = 'Passed'; Second = 'Failed' }
            $r = Invoke-LeakCheck $script:Project
            $r.Exit | Should -Be 0
            $r.Output | Should -Match 'VERDICT: IDENTICAL .*\(1 failed in all three runs\)'
        }
    }
}
