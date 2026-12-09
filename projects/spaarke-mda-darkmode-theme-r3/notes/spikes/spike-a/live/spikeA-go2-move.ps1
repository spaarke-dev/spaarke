param([switch]$Apply)
# Spike A: move the host row from the hidden tab_overview_section_9 to the visible tab_overview_section_matterinformation (copy form only).
$ErrorActionPreference = 'Stop'
. 'C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3\scripts\lib\Publish-SolutionComponents.ps1'
$org = 'https://spaarkedev1.crm.dynamics.com'; $api = "$org/api/data/v9.2"
$formId = '4e939b06-38ef-f111-a5ed-00224829aef9'
$t = az account get-access-token --resource $org --query accessToken -o tsv
$h = @{ Authorization = "Bearer $t"; Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
$f = Invoke-RestMethod -Headers $h -Uri "$api/systemforms($formId)?`$select=name,formxml"
if ($f.name -ne 'Matter main form (Spike A)') { throw "Unexpected form name '$($f.name)'." }
[xml]$x = $f.formxml
$hostCtl = $x.SelectSingleNode("//control[@id='sprk_regardingrecordnumber']")
$row = $hostCtl.ParentNode.ParentNode
$from = $row.ParentNode.ParentNode.name
$target = $x.SelectSingleNode("//section[@name='tab_overview_section_matterinformation']/rows")
if (-not $target) { throw 'Target section not found.' }
"moving host row from $from to tab_overview_section_matterinformation (target visible='$($target.ParentNode.visible)')"
[void]$row.ParentNode.RemoveChild($row)
[void]$target.AppendChild($row)
"rows now in target: $(@($target.row).Count); host section: $($x.SelectSingleNode("//control[@id='sprk_regardingrecordnumber']").ParentNode.ParentNode.ParentNode.ParentNode.name)"
$ctx = @{ Api = $api; Headers = $h }
$pending = @(Get-EntityPublishCollateral -Context $ctx -Entity sprk_matter -ExcludeIds @($formId))
"pending Matter changes from others: $($pending.Count)"; $pending | ForEach-Object { "  $_" }
if ($pending.Count -gt 0) { throw 'Others have pending Matter changes; stopping before any write.' }
if (-not $Apply) { 'Dry run: nothing sent.'; return }
Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/systemforms($formId)" -Body ([Text.Encoding]::UTF8.GetBytes((@{ formxml = $x.OuterXml } | ConvertTo-Json -Depth 3))) | Out-Null
'form updated'
$px = '<importexportxml><entities><entity>sprk_matter</entity></entities></importexportxml>'
Invoke-RestMethod -Method Post -Headers $h -Uri "$api/PublishXml" -Body (@{ ParameterXml = $px } | ConvertTo-Json) | Out-Null
"published: $px"
