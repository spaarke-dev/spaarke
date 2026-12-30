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
  $l.SetAttribute('description', $want)   # in memory only; written by -Apply
}
"labels to restore: $($changes.Count)"
$changes | ForEach-Object { "  $($_.Key) = $($_.Text)" }

# uac-r2 condition: the write changes ONLY label text. Script/event/control inventory, and a whole-document compare with labels blanked.
function Get-FormInventory([xml]$x) {
  $libs = @($x.SelectNodes('//formLibraries/Library') | ForEach-Object { $_.GetAttribute('name') }) -join ', '
  $evts = @($x.SelectNodes('//events/event') | ForEach-Object {
      $e = $_; @($e.SelectNodes('.//Handler') | ForEach-Object { '{0}/{1}: {2}!{3} enabled={4} params=[{5}]' -f $e.GetAttribute('name'), $e.GetAttribute('attribute'), $_.GetAttribute('libraryName'), $_.GetAttribute('functionName'), $_.GetAttribute('enabled'), $_.GetAttribute('parameters') }) })
  $ctls = @($x.SelectNodes('//control') | ForEach-Object { '{0}|{1}|disabled={2}' -f $_.GetAttribute('id'), $_.GetAttribute('datafieldname'), $_.GetAttribute('disabled') }) | Sort-Object
  [pscustomobject]@{ Libraries = $libs; Events = $evts; Controls = $ctls }
}
function Get-NoLabelLines([string]$xmlText) {
  [xml]$d = $xmlText; foreach ($l in $d.SelectNodes('//label')) { $l.SetAttribute('description', '') }
  $s = New-Object IO.StringWriter; $w = New-Object Xml.XmlTextWriter($s); $w.Formatting = 'Indented'; $d.WriteTo($w); $s.ToString() -split "`r?`n"
}
function Compare-Forms([string]$before, [string]$after, [string]$what) {
  $ib = Get-FormInventory $before; $ia = Get-FormInventory $after
  $d = @(Compare-Object (Get-NoLabelLines $before) (Get-NoLabelLines $after))
  $ok = ($d.Count -eq 0) -and ($ib.Libraries -eq $ia.Libraries) -and (-not (Compare-Object @($ib.Events) @($ia.Events))) -and (-not (Compare-Object @($ib.Controls) @($ia.Controls)))
  "[$what] libraries same: $($ib.Libraries -eq $ia.Libraries) ($($ib.Libraries)); handlers: $(@($ib.Events).Count) -> $(@($ia.Events).Count); controls: $(@($ib.Controls).Count) -> $(@($ia.Controls).Count); non-label lines differing: $($d.Count) => $(if ($ok) { 'ONLY LABEL TEXT CHANGES' } else { 'OTHER CHANGES - STOP' })"
  return $ok
}
$before = $f.formxml
$inv = Get-FormInventory $before
'form libraries: ' + $inv.Libraries
'handlers:'; $inv.Events | ForEach-Object { "  $_" }
'access-group controls: ' + (@($inv.Controls | Where-Object { $_ -match 'sprk_issecure|sprk_accesspermission' }) -join '; ')
$pre = Compare-Forms $before $live.OuterXml 'planned write'
if (-not $pre[-1]) { throw 'Planned write changes more than label text; stop.' }
$pre[0..($pre.Count - 2)]
if (-not $Apply) { 'Dry run: nothing written.'; return }
if ($changes.Count -eq 0) { 'Nothing to restore.'; return }
Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/systemforms($formId)" -Body ([Text.Encoding]::UTF8.GetBytes((@{ formxml = $live.OuterXml } | ConvertTo-Json -Depth 3))) | Out-Null
$px = '<importexportxml><entities><entity>sprk_matter</entity></entities></importexportxml>'
Invoke-RestMethod -Method Post -Headers $h -Uri "$api/PublishXml" -Body (@{ ParameterXml = $px } | ConvertTo-Json) | Out-Null
# Reads right after a publish can come from a server that has not caught up (2026-12-04: the first read still had all 51 old
# labels, the next three none), so re-read up to 6 times, 20 s apart, before calling it a failure.
for ($try = 1; $try -le 6; $try++) {
  $afterText = (Invoke-RestMethod -Headers $h -Uri "$api/systemforms($formId)?`$select=formxml").formxml
  [xml]$after = $afterText
  $wrong = @(foreach ($l in $after.SelectNodes('//label')) { $k = & $key $l; if ($l.GetAttribute('description') -ne $text[$k]) { $k } })
  if ($wrong.Count -eq 0) { break }
  if ($try -lt 6) { Start-Sleep -Seconds 20 }
}
$post = Compare-Forms $before $afterText 'published result'
$post[0..($post.Count - 2)]
"patched and published sprk_matter; labels differing from the 2026-12-03 snapshot now: $($wrong.Count) (read $try)"
if (-not $post[-1] -or $wrong.Count) { exit 1 }