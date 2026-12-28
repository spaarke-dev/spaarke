#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Splits the tests that failed both passes of a Tier 2 unit-test shard into blocking and known.

.DESCRIPTION
    A test fails the unit-test verdict (which fails the required `CI / Router` check) when it
    failed twice in the same run and is not listed in tests/.known-unit-test-failures.json.
    A listed test already fails on master and is tracked by an issue: it is reported, not blocking.

    A malformed list throws. The caller treats that as a failing verdict, so a broken list
    can never turn the gate off.

.PARAMETER FailedTest
    Method names (Namespace.Class.Method, as unit-test-verdict.ps1 reads them from the TRX
    TestDefinitions) that failed both passes. A name with theory arguments,
    "Ns.Class.Method(x: 1)", is also matched by the entry "Ns.Class.Method".

.OUTPUTS
    A hashtable: Blocking (string[]), Known (objects with Test and Issue).
#>
[CmdletBinding()]
param(
    [AllowEmptyCollection()][string[]]$FailedTest = @(),
    [string]$KnownFailuresPath = "tests/.known-unit-test-failures.json"
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path $KnownFailuresPath)) { throw "Known-failures list not found: $KnownFailuresPath" }
$list = Get-Content $KnownFailuresPath -Raw | ConvertFrom-Json
if ($null -eq $list.PSObject.Properties['entries']) { throw "Known-failures list has no 'entries' array: $KnownFailuresPath" }

$entries = @($list.entries)
foreach ($e in $entries) {
    $name = [string]$e.test
    # A full method name, at least three dotted parts (`+` for a nested class). An entry is
    # matched as a whole method name, so a namespace or class name here would match nothing.
    if ($name -notmatch '^[A-Za-z_][\w`+]*(\.[A-Za-z_][\w`+]*){2,}$') { throw "Known-failures entry needs a full test method name (Namespace.Class.Method): '$name'" }
    if (-not ($e.issue -is [int] -or $e.issue -is [long]) -or $e.issue -le 0) { throw "Known-failures entry '$name' needs a numeric 'issue'" }
    if ([string]::IsNullOrWhiteSpace([string]$e.reason)) { throw "Known-failures entry '$name' needs a 'reason'" }
}

$blocking = New-Object System.Collections.Generic.List[string]
$known = New-Object System.Collections.Generic.List[object]
foreach ($t in @($FailedTest | Where-Object { $_ })) {
    $hit = $entries | Where-Object { $t -ceq $_.test -or $t.StartsWith("$($_.test)(", [StringComparison]::Ordinal) } | Select-Object -First 1
    if ($hit) { $known.Add([pscustomobject]@{ Test = $t; Issue = $hit.issue }) } else { $blocking.Add($t) }
}
@{ Blocking = [string[]]$blocking.ToArray(); Known = [object[]]$known.ToArray() }
