param([switch]$Apply)
# Put back the labels that were blanked or overwritten on "Matter main form" 4fa382f2-c273-f011-b4cb-6045bdd6a665
# (51 on 2026-12-04: 8 tabs and 25 sections blanked; 18 cells blanked or renamed, e.g. People/Invoice/Budgets subgrids -> "Projects").
# Source of the text: the read-only snapshot of the same form taken 2026-12-03 (spike A). Live is identical to it apart from label
# text (checked by comparing both with every label blanked); the script stops if a live label has no counterpart in the snapshot.
# Dry run by default. -Apply patches formxml and publishes sprk_matter only (PublishXml). That publish also publishes anything else
# pending on sprk_matter, so confirm nothing else is pending (and the ribbon slot is clear with uac-r2) before -Apply.
$ErrorActionPreference = 'Stop'
$org = 'https://spaarkedev1.crm.dynamics.com'; $api = "$org/api/data/v9.2"
$formId = '4fa382f2-c273-f011-b4cb-6045bdd6a665'
$snapPath = Join-Path $PSScriptRoot '..\spikes\spike-a\live\matter-form.xml'
$t = az account get-access-token --resource $org --query accessToken -o tsv
$h = @{ Authorization = "Bearer $t"; Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
$f = Invoke-RestMethod -Headers $h -Uri "$api/systemforms($formId)?`$select=name,formxml"
if ($f.name -ne 'Matter main form') { throw "Unexpected form name '$($f.name)'." }
[xml]$live = $f.formxml
[xml]$snap = Get-Content -Raw $snapPath
$key = { param($l) $p = $l.ParentNode.ParentNode; '{0}|{1}|{2}' -f $p.LocalName, $(if ($p.GetAttribute('name')) { $p.GetAttribute('name') } else { $p.GetAttribute('id') }), $l.GetAttribute('languagecode') }
$text = @{}
foreach ($l in $snap.SelectNodes('//label')) { $k = & $key $l; if ($text.ContainsKey($k)) { throw "Duplicate label key $k in snapshot." }; $text[$k] = $l.GetAttribute('description') }
$changes = @()
foreach ($l in $live.SelectNodes('//label')) {
  $k = & $key $l
  if (-not $text.ContainsKey($k)) { throw "Live label $k is not in the snapshot; stop (form changed since the snapshot)." }
  $want = $text[$k]; $have = $l.GetAttribute('description')
  if ($have -eq $want) { continue }
  $changes += [pscustomobject]@{ Key = $k; Text = "'$have' -> '$want'" }
  if ($Apply) { $l.SetAttribute('description', $want) }
}
"labels to restore: $($changes.Count)"
$changes | ForEach-Object { "  $($_.Key) = $($_.Text)" }
if (-not $Apply) { 'Dry run: nothing written.'; return }
if ($changes.Count -eq 0) { 'Nothing to restore.'; return }
Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/systemforms($formId)" -Body ([Text.Encoding]::UTF8.GetBytes((@{ formxml = $live.OuterXml } | ConvertTo-Json -Depth 3))) | Out-Null
$px = '<importexportxml><entities><entity>sprk_matter</entity></entities></importexportxml>'
Invoke-RestMethod -Method Post -Headers $h -Uri "$api/PublishXml" -Body (@{ ParameterXml = $px } | ConvertTo-Json) | Out-Null
[xml]$after = (Invoke-RestMethod -Headers $h -Uri "$api/systemforms($formId)?`$select=formxml").formxml
$blank = @($after.SelectNodes('//tabs/tab/labels/label') | Where-Object { $_.GetAttribute('description') -eq '' }).Count
"patched and published sprk_matter; tabs with a blank label now: $blank"
