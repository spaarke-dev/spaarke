<#
.SYNOPSIS
    Leak check for test classes that share state between their tests: runs the classes normally, in
    reversed order, and each test alone, and reports whether the three give the same result.

.DESCRIPTION
    WHY. A test class that shares one host between its tests (bff-test-host-sharing-r1) must not let one test
    leave state behind for the next: a cache entry, a mock setup, an idempotency mark. A test that passes
    only after another test ran (or fails only after one ran) has a leak, and the sharing is wrong.
    This script is the evidence for that (FR-08). Each conversion PR runs it for every class it converts
    and shows the output.

    THE THREE RUNS (all of them `dotnet test` over the given classes, with TRX results):
      1. Normal    - the order xUnit picks by default.
      2. Reversed  - SPRK_TEST_ORDER=reverse, which selects ReverseOrderTestCaseOrderer
                     (tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost): the test cases of each class
                     run in the opposite of the default order.
      3. Alone     - one `dotnet test` per test method, so each test runs with nothing before it. The method
                     list comes from the TRX of run 1. A theory's rows run together as one method.
    Run 1 builds the project (unless -NoBuild); runs 2 and 3 always use --no-build, since nothing changes
    between them.

    HOW DIFFERENCES ARE REPORTED. The outcome of every test (Passed, Failed, NotExecuted, or NotRun when a
    run did not report it) is compared across the three runs. The script prints one line per test whose
    outcome is not the same in all three (columns Normal, Reversed, Alone), a summary, and a verdict:
      IDENTICAL  - every test has the same outcome in all three runs. Exit code 0.
      DIFFERENT  - at least one test differs. Exit code 1. The conversion is wrong or incomplete: find what the
                   first test leaves behind, and reset it in the fixture's BeginTest().
    Exit code 2 means the check itself could not run (no tests matched, a run produced no TRX, bad argument), or
    proves nothing: no test passed in all three runs (every test failed, or was skipped, identically).
    The verdict line also gives the number of tests that failed in all three runs.

    LFS CORPUS FAILURES. About a thousand tests need the Git LFS .docx corpus and fail locally when it is not
    pulled. A test that FAILS IN ALL THREE RUNS is not a leak: it is listed in its own section ("failed
    identically in all three runs") and is not counted as a difference, so it never turns the verdict to
    DIFFERENT. Look at that list when you read the output: a class whose tests all fail identically proves nothing
    about leaks until it can pass. Tests skipped (NotExecuted) in all three runs are counted, not listed. When no test
    passed in all three runs and none differs, the verdict is PROVES NOTHING and the exit code is 2, never 0.

    LIMITS. Only the order of the test cases inside each class is reversed; classes still run in parallel as
    usual, and collections shared by several classes are exercised only when all their classes are given.
    Tests are matched across the runs by display name: a theory whose display name changes from run to run
    (random data in its arguments) shows as NotRun in the runs that lack the name and is reported as DIFFERENT,
    which is loud, not silent; give such a theory fixed data.

    WHEN TO RUN.
      - Before opening a PR that converts a class to a shared host: run it over exactly the converted classes
        and paste the verdict and the summary into the PR (notes/conversion-procedure.md).
      - After a fixture's reset changes.
      - The nightly flake hunt reuses the orderer (reversed leg) for the whole suite; this script is the
        per-class procedure.

    READING THE OUTPUT.
      - A differing test with Normal=Passed, Reversed=Failed: it needs something a test later in the default
        order sets up, or a test that ran before it in the reversed order broke it.
      - Normal=Passed, Alone=Failed: it depends on a test that ran before it (shared state it did not set up).
      - Normal=Failed, Alone=Passed: an earlier test leaks state INTO it.
      - The TRX files and the dotnet output of each run are kept when -KeepResults is given or -OutputDirectory
        is set; the script prints the folder.

    SHARED RESOURCES. None. The script runs in its own process, sets SPRK_TEST_ORDER only for its own child
    processes (and restores the caller's value), and writes only under a folder it creates: -OutputDirectory
    when given, otherwise a per-run folder with a unique name under the system temp directory (deleted at the
    end unless -KeepResults; kept when a run fails or the verdict is DIFFERENT).

.PARAMETER Class
    One or more fully-qualified class names (namespace + class), e.g.
    Sprk.Bff.Api.Tests.TestInfrastructure.OfficeVersionSaveFactoryTests. Matches the class and nothing whose
    name merely starts with it.

.PARAMETER Project
    The test project. Default: tests/unit/Sprk.Bff.Api.Tests/Sprk.Bff.Api.Tests.csproj under the repository
    this script is in.

.PARAMETER NoBuild
    Pass --no-build to run 1 as well (the project is already built).

.PARAMETER Configuration
    Build configuration, passed as -c. Default: the dotnet default (Debug).

.PARAMETER MaxTests
    Run at most this many test methods in run 3 (each test alone). Default 0 = all. A class with hundreds of
    tests makes run 3 slow (one dotnet test per method); with a limit, the tests of the skipped methods are
    left out of the comparison and the output says so. Do not use a limit for the PR evidence.

.PARAMETER OutputDirectory
    Folder for the TRX files and run logs. Created if missing. Default: a unique per-run folder under the
    system temp directory.

.PARAMETER KeepResults
    Keep the per-run folder (when -OutputDirectory is not given) instead of deleting it.

.EXAMPLE
    ./scripts/quality/Invoke-TestLeakCheck.ps1 -Class Sprk.Bff.Api.Tests.Integration.Contract.CommunicationRecordAuthorizationContractTests
    # Normal, reversed and each-test-alone runs of one class; prints the verdict.

.EXAMPLE
    ./scripts/quality/Invoke-TestLeakCheck.ps1 -Class A.B.FirstTests, A.B.SecondTests -NoBuild -KeepResults
    # Two classes, project already built, results kept for the PR.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [string[]]$Class,

    [Parameter()]
    [string]$Project,

    [Parameter()]
    [switch]$NoBuild,

    [Parameter()]
    [string]$Configuration,

    [Parameter()]
    [ValidateRange(0, [int]::MaxValue)]
    [int]$MaxTests = 0,

    [Parameter()]
    [string]$OutputDirectory,

    [Parameter()]
    [switch]$KeepResults
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Any error nobody handled (dotnet missing, an unreadable TRX, ...) means the check could not run: exit 2, never 1,
# because 1 is the DIFFERENT verdict (a leak). The try/finally below still runs before this trap.
trap {
    Write-Host "LEAK CHECK COULD NOT RUN: $_" -ForegroundColor Red
    exit 2
}

$OrderVariable = 'SPRK_TEST_ORDER'   # selects ReverseOrderTestCaseOrderer; keep in step with that file

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $Project) {
    $Project = Join-Path $repoRoot 'tests/unit/Sprk.Bff.Api.Tests/Sprk.Bff.Api.Tests.csproj'
}
if (-not (Test-Path -LiteralPath $Project -PathType Leaf)) {
    # Write-Host, not Write-Error: with ErrorActionPreference=Stop, Write-Error throws and the script exits 1 (= DIFFERENT).
    Write-Host "LEAK CHECK COULD NOT RUN: test project not found: $Project" -ForegroundColor Red
    exit 2
}
$Project = (Resolve-Path -LiteralPath $Project).ProviderPath

# ---------------------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------------------

function Invoke-DotnetTestRun {
    <#
    Runs `dotnet test` for one filter and returns the parsed TRX: @{ Results = name -> outcome; Methods = class.method list }.
    Returns $null when the run wrote no TRX. $Reverse sets SPRK_TEST_ORDER for the child process only.
    #>
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Filter,
        [Parameter(Mandatory)][string]$ResultsDirectory,
        [switch]$Reverse,
        [switch]$SkipBuild
    )

    $trxName = "$Name.trx"
    $dotnetArgs = @('test', $Project, '--nologo', '--filter', $Filter,
        '--logger', "trx;LogFileName=$trxName", '--results-directory', $ResultsDirectory)
    if ($SkipBuild) { $dotnetArgs += '--no-build' }
    if ($Configuration) { $dotnetArgs += @('-c', $Configuration) }

    $previous = [Environment]::GetEnvironmentVariable($OrderVariable)
    try {
        # Every run states the order explicitly, so a value the caller exported cannot turn run 1 or 3 into a reversed run.
        if ($Reverse) { $env:SPRK_TEST_ORDER = 'reverse' } else { Remove-Item "Env:$OrderVariable" -ErrorAction SilentlyContinue }
        & dotnet @dotnetArgs *> (Join-Path $ResultsDirectory "$Name.log")
    }
    finally {
        if ($null -eq $previous) { Remove-Item "Env:$OrderVariable" -ErrorAction SilentlyContinue }
        else { Set-Item "Env:$OrderVariable" $previous }
    }

    $trxPath = Join-Path $ResultsDirectory $trxName
    if (-not (Test-Path -LiteralPath $trxPath -PathType Leaf)) { return $null }
    return Read-Trx -Path $trxPath
}

function Read-Trx {
    param([Parameter(Mandatory)][string]$Path)

    $xml = New-Object System.Xml.XmlDocument
    $xml.Load($Path)
    $ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')

    $methodById = @{}
    foreach ($unit in $xml.SelectNodes('//t:TestDefinitions/t:UnitTest', $ns)) {
        $method = $unit.SelectSingleNode('t:TestMethod', $ns)
        if ($null -ne $method) { $methodById[$unit.GetAttribute('id')] = "$($method.GetAttribute('className')).$($method.GetAttribute('name'))" }
    }

    $results = @{}
    $methods = New-Object System.Collections.Generic.HashSet[string]
    foreach ($result in $xml.SelectNodes('//t:Results/t:UnitTestResult', $ns)) {
        $testName = $result.GetAttribute('testName')
        $outcome = $result.GetAttribute('outcome')
        # Two rows can share a display name; a failure must not be hidden by a pass.
        if ($results.ContainsKey($testName) -and $results[$testName] -ne 'Failed') { $results[$testName] = $outcome }
        elseif (-not $results.ContainsKey($testName)) { $results[$testName] = $outcome }
        $testId = $result.GetAttribute('testId')
        if ($methodById.ContainsKey($testId)) { [void]$methods.Add($methodById[$testId]) }
    }
    return @{ Results = $results; Methods = @($methods | Sort-Object) }
}

function Get-ClassFilter {
    param([string[]]$ClassNames)
    # "~Ns.Class." (trailing dot) matches the class's tests and not another class whose name starts the same.
    return (($ClassNames | ForEach-Object { "FullyQualifiedName~$($_.TrimEnd('.'))." }) -join '|')
}

function Exit-LeakCheck {
    param([string]$Message)
    Write-Host "LEAK CHECK COULD NOT RUN: $Message" -ForegroundColor Red
    $script:exitCode = 2
    exit 2
}

# ---------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------

$callerChoseFolder = [bool]$OutputDirectory
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ("sprk-leakcheck-" + [guid]::NewGuid().ToString('N'))
}
[void](New-Item -ItemType Directory -Force -Path $OutputDirectory)
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).ProviderPath

$script:exitCode = 0
try {
    $classFilter = Get-ClassFilter -ClassNames $Class
    Write-Host "Leak check over: $($Class -join ', ')"
    Write-Host "Results folder:  $OutputDirectory"

    Write-Host '[1/3] Normal order...'
    $normal = Invoke-DotnetTestRun -Name 'normal' -Filter $classFilter -ResultsDirectory $OutputDirectory -SkipBuild:$NoBuild
    if ($null -eq $normal) { Exit-LeakCheck "run 1 wrote no TRX; see $OutputDirectory\normal.log" }
    if ($normal.Results.Count -eq 0) { Exit-LeakCheck "no tests matched $($Class -join ', ') (class names are namespace + class)" }
    Write-Host "      $($normal.Results.Count) test result(s) in $($normal.Methods.Count) method(s)."

    Write-Host '[2/3] Reversed order (SPRK_TEST_ORDER=reverse)...'
    $reversed = Invoke-DotnetTestRun -Name 'reversed' -Filter $classFilter -ResultsDirectory $OutputDirectory -Reverse -SkipBuild
    if ($null -eq $reversed) { Exit-LeakCheck "run 2 wrote no TRX; see $OutputDirectory\reversed.log" }

    $methodsToRun = @($normal.Methods)
    $limited = $false
    if ($MaxTests -gt 0 -and $methodsToRun.Count -gt $MaxTests) {
        $methodsToRun = @($methodsToRun | Select-Object -First $MaxTests)
        $limited = $true
    }
    Write-Host "[3/3] Each test alone ($($methodsToRun.Count) method(s))..."
    $alone = @{}
    $index = 0
    foreach ($method in $methodsToRun) {
        $index++
        # "=" matches the method exactly (a theory's rows share it); the TRX name is "Namespace.Class.Method".
        $run = Invoke-DotnetTestRun -Name ("alone-{0:D4}" -f $index) -Filter "FullyQualifiedName=$method" -ResultsDirectory $OutputDirectory -SkipBuild:$true
        if ($null -eq $run) { Exit-LeakCheck "run 3 ($method) wrote no TRX; see $OutputDirectory" }
        foreach ($entry in $run.Results.GetEnumerator()) { $alone[$entry.Key] = $entry.Value }
    }

    # Tests of methods left out by -MaxTests are not part of the comparison.
    if ($limited) {
        $skippedMethods = @($normal.Methods | Where-Object { $methodsToRun -notcontains $_ })
        Write-Host "      -MaxTests ${MaxTests}: $($skippedMethods.Count) method(s) were NOT run alone and are left out of the comparison." -ForegroundColor Yellow
    }
    $allNames = New-Object System.Collections.Generic.HashSet[string]
    foreach ($source in @($normal.Results, $reversed.Results)) { foreach ($key in $source.Keys) { [void]$allNames.Add($key) } }
    foreach ($key in $alone.Keys) { [void]$allNames.Add($key) }

    $rows = foreach ($name in ($allNames | Sort-Object)) {
        if ($limited -and -not $alone.ContainsKey($name)) { continue }   # a test of a method that was not run alone
        [pscustomobject]@{
            Test     = $name
            Normal   = if ($normal.Results.ContainsKey($name)) { $normal.Results[$name] } else { 'NotRun' }
            Reversed = if ($reversed.Results.ContainsKey($name)) { $reversed.Results[$name] } else { 'NotRun' }
            Alone    = if ($alone.ContainsKey($name)) { $alone[$name] } else { 'NotRun' }
        }
    }
    $rows = @($rows)

    $different = @($rows | Where-Object { $_.Normal -ne $_.Reversed -or $_.Normal -ne $_.Alone })
    $same = @($rows | Where-Object { $_.Normal -eq $_.Reversed -and $_.Normal -eq $_.Alone })
    $sameFailed = @($same | Where-Object { $_.Normal -eq 'Failed' })
    $samePassed = @($same | Where-Object { $_.Normal -eq 'Passed' })
    $sameOther = @($same | Where-Object { $_.Normal -ne 'Failed' -and $_.Normal -ne 'Passed' })

    Write-Host ''
    if ($different.Count -gt 0) {
        Write-Host 'Tests whose outcome is NOT the same in all three runs:' -ForegroundColor Red
        $different | Format-Table -Property Test, Normal, Reversed, Alone -AutoSize -Wrap | Out-String -Width 4096 | Write-Host
    }
    if ($sameFailed.Count -gt 0) {
        Write-Host 'Tests that failed identically in all three runs (listed, not counted as differences; Git LFS corpus, or a failing test):' -ForegroundColor Yellow
        $sameFailed | ForEach-Object { Write-Host "  $($_.Test)" }
        Write-Host ''
    }

    Write-Host "Compared:                       $($rows.Count) test(s)"
    Write-Host "  passed in all three:          $($samePassed.Count)"
    Write-Host "  failed in all three (listed): $($sameFailed.Count)"
    Write-Host "  other, same in all three:     $($sameOther.Count)"
    Write-Host "  DIFFERENT:                    $($different.Count)"

    $failedNote = "$($sameFailed.Count) failed in all three runs"
    if ($different.Count -gt 0) {
        Write-Host "VERDICT: DIFFERENT - state leaks between tests, or a test depends on another ($failedNote)." -ForegroundColor Red
        $script:exitCode = 1
    }
    elseif ($samePassed.Count -eq 0) {
        # Every test failed (or was skipped) the same way in all three runs: nothing shows whether state leaks.
        Write-Host "VERDICT: PROVES NOTHING - no test passed in all three runs ($failedNote, $($sameOther.Count) other); make the tests pass, then run the check again." -ForegroundColor Red
        $script:exitCode = 2
    }
    else {
        Write-Host "VERDICT: IDENTICAL - normal, reversed and each test alone give the same outcome for every test ($failedNote)." -ForegroundColor Green
    }
}
finally {
    # A clean pass in a folder of our own is removed; a difference or a failure to run keeps its logs for diagnosis.
    if (-not $callerChoseFolder -and -not $KeepResults -and $script:exitCode -eq 0) {
        Remove-Item -LiteralPath $OutputDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }
    else {
        Write-Host "Results kept in: $OutputDirectory"
    }
}
exit $script:exitCode
