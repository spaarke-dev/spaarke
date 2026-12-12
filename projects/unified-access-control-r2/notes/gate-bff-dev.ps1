param([Parameter(Mandatory)][string]$Start, [string]$End = '')
# Read-only gate query for the dev BFF (App Insights spe-insights-dev-67e2xz).
$appId = '6a76b012-46d9-412f-b4ab-4905658a9559'
$token = az account get-access-token --resource https://api.applicationinsights.io --query accessToken -o tsv
$endExpr = if ($End) { "datetime($End)" } else { 'now()' }
$win = "timestamp between (datetime($Start) .. $endExpr) and cloud_RoleName has 'bff'"
function Invoke-Kql([string]$name, [string]$q) {
  $body = @{ query = $q } | ConvertTo-Json -Compress
  $r = Invoke-RestMethod -Method Post -Uri "https://api.applicationinsights.io/v1/apps/$appId/query" -Headers @{ Authorization = "Bearer $token" } -ContentType 'application/json' -Body $body
  "== $name"
  if (-not $r) { return }; $t = $r.tables[0]
  $cols = $t.columns.name
  foreach ($row in $t.rows) { ($cols | ForEach-Object -Begin { $i = 0 } -Process { "$_=$($row[$i])"; $i++ }) -join ' | ' }
  if (-not $t.rows) { '(none)' }
}
Invoke-Kql 'role instances / starts' "traces | where $win | where message has 'Application started' | project timestamp, cloud_RoleInstance"
Invoke-Kql 'requests by status' "requests | where $win | summarize n=count() by resultCode | order by resultCode asc"
Invoke-Kql '5xx requests' "requests | where $win | where toint(resultCode) >= 500 | summarize n=count(), firstAt=min(timestamp) by name, resultCode"
Invoke-Kql '401/403 by name' "requests | where $win | where resultCode in ('401','403') | summarize n=count() by name, resultCode"
Invoke-Kql 'exceptions by type' "exceptions | where $win | summarize n=count(), firstAt=min(timestamp), msg=take_any(substring(outerMessage,0,160)) by type, cloud_RoleInstance | order by n desc"
Invoke-Kql 'job outcome traces' "traces | where $win | where message has_any ('job failed','Job failed','failed after','Poisoned','dead-letter','DeadLetter') | summarize n=count(), firstAt=min(timestamp), sample=take_any(substring(message,0,200)) by cloud_RoleInstance | order by n desc"
Invoke-Kql 'severity>=3 traces' "traces | where $win | where severityLevel >= 3 | summarize n=count(), sample=take_any(substring(message,0,200)) by tostring(customDimensions.CategoryName) | order by n desc | take 30"
Invoke-Kql 'failed dependencies' "dependencies | where $win | where success == false | summarize n=count(), sample=take_any(substring(data,0,160)) by target, resultCode | order by n desc | take 20"

