param([switch]$Apply)
# Spike A GO 2: copy the Matter main form, add the spike host + OnLoad registration, publish sprk_matter only.
$ErrorActionPreference = 'Stop'
$sp = $PSScriptRoot
$org = 'https://spaarkedev1.crm.dynamics.com'; $api = "$org/api/data/v9.2"
$field = 'sprk_regardingrecordnumber'
$name = 'Matter main form (Spike A)'
# matter-form.xml = formxml of Matter main form 4fa382f2-c273-f011-b4cb-6045bdd6a665, saved by a read-only GET.
[xml]$x = Get-Content -Raw (Join-Path $sp 'matter-form.xml')
$g = { '{' + [guid]::NewGuid().ToString() + '}' }

# 1. New row with the host, in the MatterHeader section (after its row).
# The visible MatterHeader section (tab_overview_section_9 is visible="false": a host there never starts).
$hdr = $x.SelectSingleNode("//section[@name='tab_overview_section_matterinformation']//control[@id='sprk_matternumber']")
$row = $hdr.ParentNode.ParentNode
$uid = & $g
$frag = $x.CreateDocumentFragment()
$frag.InnerXml = "<row><cell locklevel=`"0`" id=`"$(& $g)`" colspan=`"1`" rowspan=`"1`" showlabel=`"false`"><labels><label description=`"Spike A host`" languagecode=`"1033`" /></labels><control id=`"$field`" classid=`"{4273EDBD-AC1D-40d3-9FB2-095C621B552D}`" datafieldname=`"$field`" disabled=`"false`" uniqueid=`"$uid`" /></cell></row>"
[void]$row.ParentNode.InsertAfter($frag, $row)

# 2. Control description (same shape as MatterHeader's).
$cc = "<customControl id=`"{4273EDBD-AC1D-40D3-9FB2-095C621B552D}`"><parameters><datafieldname>$field</datafieldname></parameters></customControl>"
foreach ($ff in 0, 1, 2) { $cc += "<customControl formFactor=`"$ff`" name=`"sprk_Spaarke.Spike.SpikeAWizardHost`"><parameters><boundField type=`"SingleLine.Text`">$field</boundField></parameters></customControl>" }
$descs = $x.SelectSingleNode('/form/controlDescriptions')
$frag = $x.CreateDocumentFragment(); $frag.InnerXml = "<controlDescription forControl=`"$uid`">$cc</controlDescription>"
[void]$descs.AppendChild($frag)

# 3. Library + OnLoad handler (last).
$libs = $x.SelectSingleNode('/form/formLibraries')
$frag = $x.CreateDocumentFragment(); $frag.InnerXml = "<Library name=`"sprk_wizard_commands`" libraryUniqueId=`"$(& $g)`" />"
[void]$libs.AppendChild($frag)
$handlers = $x.SelectSingleNode('/form/events/event[@name="onload"]/Handlers')
$frag = $x.CreateDocumentFragment(); $frag.InnerXml = "<Handler functionName=`"Spaarke.Commands.Wizards.spikeRegisterHost`" libraryName=`"sprk_wizard_commands`" handlerUniqueId=`"$(& $g)`" enabled=`"true`" parameters=`"'$field'`" passExecutionContext=`"true`" />"
[void]$handlers.AppendChild($frag)

$out = Join-Path $sp 'matter-form-spikeA.xml'
$x.OuterXml | Set-Content -Encoding utf8 $out
"control uniqueid $uid; xml $((Get-Item $out).Length) bytes"
if (-not $Apply) { 'Dry run: nothing sent.'; return }

$t = az account get-access-token --resource $org --query accessToken -o tsv
$h = @{ Authorization = "Bearer $t"; Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Prefer = 'return=representation' }
$exists = @((Invoke-RestMethod -Headers $h -Uri "$api/systemforms?`$select=formid&`$filter=objecttypecode eq 'sprk_matter' and name eq '$name'").value)
if ($exists.Count -gt 0) { throw "A form named '$name' already exists ($($exists[0].formid)). Nothing sent." }
$body = @{ name = $name; objecttypecode = 'sprk_matter'; type = 2; formpresentation = 1; description = 'SPIKE ONLY (theme-r3 task 003). Copy of Matter main form with the Spike A wizard host. Removed at the spike revert.'; formxml = $x.OuterXml } | ConvertTo-Json -Depth 3
$created = Invoke-RestMethod -Method Post -Headers $h -Uri "$api/systemforms?`$select=formid,name" -Body ([Text.Encoding]::UTF8.GetBytes($body))
"created form $($created.formid) '$($created.name)'"
$px = '<importexportxml><entities><entity>sprk_matter</entity></entities></importexportxml>'
Invoke-RestMethod -Method Post -Headers $h -Uri "$api/PublishXml" -Body (@{ ParameterXml = $px } | ConvertTo-Json) | Out-Null
"published: $px"
