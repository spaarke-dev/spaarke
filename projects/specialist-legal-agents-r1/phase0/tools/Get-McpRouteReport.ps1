<#
.SYNOPSIS
  Phase 0 diagnostic report: how Copilot used the Spaarke MCP server in a time window.

.DESCRIPTION
  Reads the dev BFF's App Insights traces (not sampled) and groups MCP requests into
  "contacts": a burst of server/discover, tools/list and tools/call from one user, with
  gaps under -GapSeconds. For each contact it reports whether a tool was called.

  A contact with no call means Copilot looked at the tools and answered without calling one.
  On a real request that is a skip. On a control prompt it is the correct behaviour, so the
  script cannot tell the two apart; label your prompts if you need that split.
  Refusals that never reach the server are invisible here (see phase0/g5/README.md).

  Tool names and outcomes come from the spike tools' "MCP spike tool <name> completed" lines.
  Phase 1 replaces this script with the admin diagnostic tool over sprk_playbookrun
  (phase0/G1-decision.md §3, input 15).

.EXAMPLE
  pwsh projects/specialist-legal-agents-r1/phase0/tools/Get-McpRouteReport.ps1 -From '2026-12-05T10:50' -To '2026-12-05T11:37'
#>
param(
  [Parameter(Mandatory)] [datetime] $From,   # UTC
  [Parameter(Mandatory)] [datetime] $To,     # UTC
  [int] $GapSeconds = 20,
  [string] $ResourceGroup = 'spe-infrastructure-westus2',
  [string] $AppInsights = 'spe-insights-dev-67e2xz'
)
$ErrorActionPreference = 'Stop'

$appId = az resource show -g $ResourceGroup -n $AppInsights --resource-type Microsoft.Insights/components --query properties.AppId -o tsv
$f = $From.ToString('yyyy-MM-ddTHH:mm:ss') + 'Z'
$t = $To.ToString('yyyy-MM-ddTHH:mm:ss') + 'Z'
$q = @'
traces
| where timestamp between (datetime(__FROM__) .. datetime(__TO__))
| where tostring(customDimensions.RequestPath) startswith '/mcp'
| where message has 'request handler called' or (message startswith 'MCP spike tool' and message has ' completed')
| extend method = extract('method .([a-z/_]+).', 1, message),
         tool = extract('MCP spike tool ([a-z_]+) completed', 1, message),
         outcome = extract('outcome ([a-z_]+)', 1, message),
         user = substring(tostring(customDimensions.oid), 0, 8)
| project timestamp, user, method, tool, outcome
| order by timestamp asc
'@
# az.cmd cuts an argument at the first newline and mangles double quotes: send one line, single-quoted literals only.
$q = ($q.Replace('__FROM__', $f).Replace('__TO__', $t) -split "`r?`n" | ForEach-Object { $_.Trim() }) -join ' '
$offsetDays = [Math]::Max(1, [int][Math]::Ceiling(((Get-Date).ToUniversalTime() - $From).TotalDays) + 1)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$r = az monitor app-insights query --apps $appId --offset "$($offsetDays)d" --analytics-query $q -o json | ConvertFrom-Json
# ConvertFrom-Json already turns ISO timestamps into DateTime values; keep them in UTC.
function ConvertTo-Utc($v) { if ($v -is [datetime]) { if ($v.Kind -eq 'Local') { return $v.ToUniversalTime() } return [datetime]::SpecifyKind($v, 'Utc') } return [datetime]::Parse($v, [Globalization.CultureInfo]::InvariantCulture, 'AdjustToUniversal,AssumeUniversal') }
$rows = $r.tables[0].rows | ForEach-Object {
  [pscustomobject]@{ Time = (ConvertTo-Utc $_[0]); User = $_[1]; Method = $_[2]; Tool = $_[3]; Outcome = $_[4] }
}
if (-not $rows) { "No MCP traffic between $f and $t."; return }

# Group into contacts per user. A tool's completion line can arrive long after its call
# (the NDA review takes about a minute), so completion lines never start or extend a contact.
$contacts = @()
foreach ($grp in ($rows | Group-Object User)) {
  $cur = $null
  foreach ($e in $grp.Group) {
    if ($e.Tool) {
      $target = $contacts + @($cur) | Where-Object { $_ -and $_.User -eq $e.User -and $_.Called -and -not $_.Tool -and $_.Start -le $e.Time } | Select-Object -Last 1
      if ($target) { $target.Tool = $e.Tool; $target.Outcome = $e.Outcome; $target.Seconds = [int]($e.Time - $target.CallTime).TotalSeconds }
      continue
    }
    if (-not $cur -or ($e.Time - $cur.Last).TotalSeconds -gt $GapSeconds) {
      if ($cur) { $contacts += $cur }
      $cur = [pscustomobject]@{ User = $e.User; Start = $e.Time; Last = $e.Time; Methods = @(); Called = $false; CallTime = $null; Tool = ''; Outcome = ''; Seconds = $null }
    }
    $cur.Last = $e.Time
    $cur.Methods += $e.Method
    if ($e.Method -eq 'tools/call' -and -not $cur.Called) { $cur.Called = $true; $cur.CallTime = $e.Time }
  }
  if ($cur) { $contacts += $cur }
}
$contacts = $contacts | Sort-Object Start

"Spaarke MCP route report  $f .. $t  (user = first 8 chars of the Entra object id)"
""
$contacts | ForEach-Object {
  $route = if ($_.Called) { if ($_.Tool) { "CALL  $($_.Tool) [$($_.Outcome), $($_.Seconds)s]" } else { 'CALL  (tool not named in logs)' } } else { 'LOOKED, NO CALL' }
  '{0:HH:mm:ss}  {1}  {2}' -f $_.Start, $_.User, $route
}
""
$n = @($contacts).Count
$called = @($contacts | Where-Object Called).Count
"Contacts: $n   with a call: $called   looked, no call: $($n - $called)"
$contacts | Where-Object Tool | Group-Object Tool | ForEach-Object {
  $ok = @($_.Group | Where-Object Outcome -eq 'ok').Count
  $secs = $_.Group.Seconds | Sort-Object
  $median = $secs[[int][Math]::Floor(($secs.Count - 1) / 2)]
  '  {0}: {1} calls, {2} ok, median {3}s' -f $_.Name, $_.Count, $ok, $median
}
"Not visible here: refusals that never reached the server, and whether a no-call contact was a control prompt."
