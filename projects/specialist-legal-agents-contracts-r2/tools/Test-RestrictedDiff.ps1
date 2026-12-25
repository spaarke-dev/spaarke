<#
.SYNOPSIS
  Fails when a git diff references the restricted Phase 0 material (the scoring key folder or the two real third-party NDAs).
.DESCRIPTION
  The pattern is assembled from pieces so this file, and the rules that point at it, never match the scan themselves.
  Prints only file names and line counts, never the matching text.
.PARAMETER Range
  Optional git diff range (for example origin/master...HEAD). Default: the staged diff.
.EXAMPLE
  pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1
#>
param([string]$Range)
$pattern = ('ans' + 'wer[- ]?key') + '|' + ('cor' + 'teva') + '|' + ('\brp' + 'x\b') + '|' + ('hel' + 'ios')
$diff = if ($Range) { git diff $Range } else { git diff --cached }
$file = $null; $hits = @{}
foreach ($line in $diff) {
  if ($line -like 'diff --git *') { $file = ($line -split ' b/', 2)[1]; continue }
  if ($line -match '^[+-][^+-]' -and $line -match $pattern) { $hits[$file] = 1 + [int]$hits[$file] }
}
if ($hits.Count -eq 0) { Write-Host 'Restricted-material scan: clean'; exit 0 }
Write-Host 'Restricted-material scan: HITS - do not commit' -ForegroundColor Red
$hits.GetEnumerator() | ForEach-Object { Write-Host "  $($_.Key): $($_.Value) line(s)" }
exit 1
