# Shared TRX reading for classify-and-retry.ps1 and unit-test-verdict.ps1 (dot-sourced).
#
# A test is identified by its METHOD name, "Namespace.Class.Method", read from the TRX
# TestDefinitions (TestMethod className + name), never by UnitTestResult/@testName. testName
# is the display name: for a test with [Fact(DisplayName = "...")] it is free text that
# `dotnet test --filter FullyQualifiedName~...` cannot match, so such a test was never
# re-run and one flaky failure read as a real one (run 50146488468).

$script:TrxNs = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

function Get-TrxFiles {
    param([string]$Directory)
    if (-not $Directory -or -not (Test-Path $Directory)) { return @() }
    @(Get-ChildItem -Path $Directory -Filter "*.trx" -Recurse -ErrorAction SilentlyContinue)
}

# One object per UnitTestResult: Method, TestName, Outcome. Throws on a TRX it cannot parse.
function Read-TrxResults {
    param([Parameter(Mandatory)][string]$Path)
    $xml = [xml](Get-Content -LiteralPath $Path -Raw)
    $nsm = New-Object System.Xml.XmlNamespaceManager $xml.NameTable
    $nsm.AddNamespace("x", $script:TrxNs)
    $methods = @{}
    foreach ($d in $xml.SelectNodes("//x:TestDefinitions/x:UnitTest", $nsm)) {
        $tm = $d.SelectSingleNode("x:TestMethod", $nsm)
        if ($null -eq $tm) { continue }
        $class = $tm.GetAttribute("className"); $name = $tm.GetAttribute("name")
        $paren = $name.IndexOf('('); if ($paren -ge 0) { $name = $name.Substring(0, $paren) }
        if (-not $class -or -not $name) { continue }
        # Some adapters put the full name in @name already.
        $methods[$d.GetAttribute("id")] = if ($name.StartsWith("$class.", [StringComparison]::Ordinal)) { $name } else { "$class.$name" }
    }
    foreach ($r in $xml.SelectNodes("//x:UnitTestResult", $nsm)) {
        $testName = $r.GetAttribute("testName")
        $method = $methods[$r.GetAttribute("testId")]
        if (-not $method) {
            # No definition: fall back to the display name without theory arguments.
            $paren = $testName.IndexOf('(')
            $method = if ($paren -ge 0) { $testName.Substring(0, $paren) } else { $testName }
        }
        [pscustomobject]@{ Method = $method; TestName = $testName; Outcome = $r.GetAttribute("outcome") }
    }
}

# True when the run itself aborted or crashed, or a test host never started, whatever the
# individual results say. A host that fails to start (bad runtimeconfig, missing dependency)
# leaves a TRX with no results, ResultSummary outcome="Failed" and a RunInfo "Testhost process
# for source(s) ... exited with error": a summary that failed with no failed test is that case.
function Test-TrxAborted {
    param([Parameter(Mandatory)][string]$Path)
    $xml = [xml](Get-Content -LiteralPath $Path -Raw)
    $nsm = New-Object System.Xml.XmlNamespaceManager $xml.NameTable
    $nsm.AddNamespace("x", $script:TrxNs)
    $summary = $xml.SelectSingleNode("//x:ResultSummary", $nsm)
    $outcome = if ($summary) { $summary.GetAttribute("outcome") } else { '' }
    $runErrors = @($xml.SelectNodes("//x:RunInfos/x:RunInfo[@outcome='Error']/x:Text", $nsm) | Where-Object { $_.InnerText -match 'abort|crash|Testhost process .* exited with error' })
    $failedResults = $xml.SelectNodes("//x:UnitTestResult[@outcome='Failed']", $nsm).Count
    ($outcome -in @('Error', 'Aborted', 'Timeout')) -or ($runErrors.Count -gt 0) -or ($outcome -eq 'Failed' -and $failedResults -eq 0)
}
