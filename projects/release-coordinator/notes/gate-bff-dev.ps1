param([Parameter(Mandatory)][string]$Start, [string]$End = '')
# Read-only gate query for the dev BFF (App Insights). Copied from unified-access-control-r2 notes/gate-bff-dev.ps1 on
# 2026-12-24, plus the checks the peers asked for at build 98. Ids and mail addresses are masked in the output, but it
# can still name roles: never copy its lines into the repo.
$appId = '6a76b012-46d9-412f-b4ab-4905658a9559'
$token = az account get-access-token --resource https://api.applicationinsights.io --query accessToken -o tsv
$endExpr = if ($End) { "datetime($End)" } else { 'now()' }
$win = "timestamp between (datetime($Start) .. $endExpr) and cloud_RoleName has 'bff'"
$queries = [ordered]@{
  'starts'                 = "traces | where $win | where message has 'Application started' | project timestamp"
  'requests'               = "requests | where $win | summarize n=count(), p50=round(percentile(duration,50)), p95=round(percentile(duration,95)), errors5xx=countif(toint(resultCode) >= 500)"
  'requests by status'     = "requests | where $win | summarize n=count() by resultCode | order by resultCode asc"
  '5xx by route'           = "requests | where $win | where toint(resultCode) >= 500 | summarize n=count(), firstAt=min(timestamp) by name, resultCode"
  '401/403 by route'       = "requests | where $win | where resultCode in ('401','403') | summarize n=count() by name, resultCode"
  'watched routes'         = "requests | where $win | where name has_any ('agent-profile','office/todo','communication','external','decision') | summarize n=count() by name, resultCode | order by n desc | take 40"
  'exceptions'             = "exceptions | where $win | summarize n=count(), firstAt=min(timestamp), msg=take_any(substring(outerMessage,0,200)) by type=substring(type,0,60), op=operation_Name | order by n desc | take 25"
  'job failures'           = "traces | where $win | where message has_any ('job failed','Job failed','failed after','Poisoned','dead-letter','DeadLetter') | summarize n=count(), firstAt=min(timestamp), sample=take_any(substring(message,0,200)) | where n > 0"
  'errors by category'     = "traces | where $win | where severityLevel >= 3 | summarize n=count(), sample=take_any(substring(message,0,160)) by tostring(customDimensions.CategoryName) | order by n desc | take 30"
  'named signals'          = "traces | where $win | summarize ownershipRefused=countif(message has 'OWNERSHIP-REFUSED'), secureCensus=countif(message has 'SECURE-CENSUS'), rulesCodes=countif(message has '[RULES-'), externalFlagUnread=countif(message has 'external flag could not be read'), modifierColumnMissing=countif(message has 'DocumentModifiedByPersonColumnMissing'), unableToResolve=countif(message has 'Unable to resolve service')"
  'rules codes in errors'  = "union (exceptions | where $win | extend m=outerMessage), (traces | where $win and severityLevel >= 2 | extend m=message) | where m has '[RULES-' | summarize n=count(), sample=take_any(substring(m,0,160))  | where n > 0"
  'refused share writes'   = "traces | where $win | where severityLevel >= 2 and message has 'share' and message has_any ('refused','error code','ErrorCode') | summarize n=count(), firstAt=min(timestamp), sample=take_any(substring(message,0,200)) by tostring(customDimensions.CategoryName) | take 10"
  'switched-off jobs'      = "traces | where $win | where message has_any ('ReminderSweep','reminder sweep','MissSweep','miss sweep','IpRenewal','EngineOperations') | summarize n=count(), sample=take_any(substring(message,0,180)) by tostring(customDimensions.CategoryName) | take 10"
  'engine dispatch errors' = "traces | where $win and severityLevel >= 2 | where tostring(customDimensions.CategoryName) has_any ('Intake','Engine') | summarize n=count(), sample=take_any(substring(message,0,180)) by tostring(customDimensions.CategoryName) | take 10"
  'filing and saves'       = "requests | where $win and name has 'office' | join kind=leftouter (dependencies | where $win | summarize calls=count() by operation_Id) on operation_Id | summarize n=count(), avgCalls=round(avg(calls)), avgSeconds=round(avg(duration)/1000,1) by name, resultCode | order by n desc | take 15"
  'finance, family, rules' = "requests | where $win | where name has_any ('api/finance','family','api/rules') | summarize n=count() by name, resultCode | order by n desc | take 40"
  'mcp and record links'   = "requests | where $win | where name has '/mcp/' or name has 'child-records' | summarize n=count(), p95ms=round(percentile(duration,95),0) by name, resultCode | order by n desc | take 30"
  'unknown outcomes'       = "traces | where $win | where message has_any ('_unknown','outcome unknown','outcome is unknown') | summarize n=count(), sample=take_any(substring(message,0,160)) by severityLevel | take 10"
  'record tools messages'  = "union traces, exceptions | where $win | extend m=coalesce(message, outerMessage) | where m has_any ('widget is not embedded','RecordPrefill','RecordDraftStore','RecordUpdateService','Lookup read:','[record.update]','[dataverse.update_record]') and (itemType == 'exception' or severityLevel >= 2) | summarize n=count(), sample=take_any(substring(m,0,180)) by itemType, severityLevel | take 15"
  'no-access job runs'     = "traces | where $win | where message startswith '[NO-ACCESS-RECON] heartbeat' | extend runStatus=extract('status=([a-zA-Z]+)',1,message) | summarize runs=count(), newest=max(timestamp) by runStatus"
  'rate card messages'     = "traces | where $win and severityLevel >= 2 and message startswith 'Rate card' | summarize n=count(), firstAt=min(timestamp), sample=take_any(substring(message,0,160)) by severityLevel | take 10"
  'failed dependencies'    = "dependencies | where $win | where success == false | summarize n=count() by target, resultCode | order by n desc | take 20"
}
$queries.GetEnumerator() | ForEach-Object -ThrottleLimit 6 -Parallel {
  $name = $_.Key; $lines = @("== $name")
  try {
    $r = Invoke-RestMethod -Method Post -Uri "https://api.applicationinsights.io/v1/apps/$using:appId/query" -Headers @{ Authorization = "Bearer $using:token" } -ContentType 'application/json' -Body (@{ query = $_.Value } | ConvertTo-Json -Compress)
    $t = $r.tables[0]; $cols = $t.columns.name
    foreach ($row in $t.rows) { $i = 0; $lines += (($cols | ForEach-Object { "$_=$($row[$i])"; $i++ }) -join ' | ') }
    if (-not $t.rows) { $lines += '(none)' }
  } catch { $lines += "QUERY FAILED (not a pass): $($_.ErrorDetails.Message)" }
  $lines -join "`n"
} | ForEach-Object { $_ -replace '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}', '<id>' -replace '[\w.+-]+@[\w.-]+', '<mail>' }
