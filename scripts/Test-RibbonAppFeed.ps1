# Read-only. Checks the ribbon the APP serves (GetClientMetadata), which lags separately from RetrieveEntityRibbon,
# the one the deploy scripts' -Verify reads. Exit 0 only when every rule has the expected InvertResult in every copy.
# Example: Test-RibbonAppFeed.ps1 -Entity sprk_procedure -Rules @{ 'sprk.sprk_procedure.FormExisting.DisplayRule' = $true }
param(
    [Parameter(Mandatory)][string]$Entity,
    [Parameter(Mandatory)][hashtable]$Rules,
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [string]$AppUniqueName = 'sprk_MatterManagement'
)
$ErrorActionPreference = 'Stop'
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json' }
$app = (Invoke-RestMethod -Headers $headers -Uri "$EnvironmentUrl/api/data/v9.2/appmodules?`$select=appmoduleid&`$filter=uniquename eq '$AppUniqueName'").value
if (@($app).Count -ne 1) { 'FAIL: app not found'; exit 1 }
$query = @{ MetadataType = 'ribbon'; MetadataSubtype = 'Form'; MetadataNames = @($Entity); GetDefault = $false; AppId = $app[0].appmoduleid } | ConvertTo-Json -Compress
$feed = (Invoke-WebRequest -Headers $headers -UseBasicParsing -Uri ("$EnvironmentUrl/api/data/v9.0/GetClientMetadata(ClientMetadataQuery=@q)?@q=" + [uri]::EscapeDataString($query))).Content.Replace('\"', '"')
$bad = 0
foreach ($id in $Rules.Keys) {
    $found = [regex]::Matches($feed, '"' + [regex]::Escape($id) + '":\{"Id":"[^"]+","Rules":\[\{[^\]]*?"InvertResult":(true|false)')
    $values = @($found | ForEach-Object { $_.Groups[1].Value })
    $ok = $values.Count -gt 0 -and -not ($values | Where-Object { $_ -ne "$($Rules[$id])".ToLower() })
    if (-not $ok) { $bad++ }
    "$(if ($ok) { 'PASS' } else { 'FAIL' }): $id InvertResult in the app feed: $(if ($values) { $values -join ', ' } else { '(rule not found)' }); expected $($Rules[$id])"
}
exit [int]($bad -gt 0)
