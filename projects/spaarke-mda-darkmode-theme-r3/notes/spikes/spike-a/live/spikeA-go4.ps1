param([switch]$Apply)
# Spike A GO 4: revert every spike change on spaarkedev1.
$ErrorActionPreference = 'Stop'
$org = 'https://spaarkedev1.crm.dynamics.com'; $api = "$org/api/data/v9.2"
$live = 'C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3\projects\spaarke-mda-darkmode-theme-r3\notes\spikes\spike-a\revert\sprk_wizard_commands.live.js'
$wrId = 'e03039e0-d523-f111-88b5-7c1e520aa4df'
$formId = 'b132b039-5cef-f111-a5ed-002248359bb2'
$appId = '729afe6d-ca73-f011-b4cb-6045bdd8b757'
$expectedLive = 'b47c44d19413f5a4b787bccfdcc1f234d19bb8fd18474b2e52c23ed0995b7362'
$expectedSpike = '8a6c3aa0325cf5b987ff8a29a1796ac739adc49c9784981285deb72dc33521c1'  # variant B; first spike copy was 605d0f2d...
$expectedSpikeA = '605d0f2deac12124975a76e728ee51f7e5df967fb1b4585a78e4fd740c8ee312'
$sha = { param([byte[]]$b) ([Security.Cryptography.SHA256]::Create().ComputeHash($b) | ForEach-Object { $_.ToString('x2') }) -join '' }
$t = az account get-access-token --resource $org --query accessToken -o tsv
$h = @{ Authorization = "Bearer $t"; Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
$get = { param($u) Invoke-RestMethod -Headers $h -Uri "$api/$u" }
$publish = { param($px) Invoke-RestMethod -Method Post -Headers $h -Uri "$api/PublishXml" -Body (@{ ParameterXml = $px } | ConvertTo-Json) | Out-Null; "  published: $px" }

# Pre-checks
$bytes = [IO.File]::ReadAllBytes($live)
if ((& $sha $bytes) -ne $expectedLive) { throw 'Revert copy on disk does not match its recorded SHA.' }
$cur = & $get "webresourceset($wrId)?`$select=content,modifiedon"
$curSha = & $sha ([Convert]::FromBase64String($cur.content))
"script now: $curSha (modified $($cur.modifiedon))"
if ($curSha -ne $expectedSpike -and $curSha -ne $expectedSpikeA -and $curSha -ne $expectedLive) { throw 'sprk_wizard_commands changed since the spike upload; stopping.' }
$form = @((& $get "systemforms?`$select=formid,name&`$filter=formid eq $formId").value)
"copy form present: $($form.Count) $(if ($form.Count) { $form[0].name })"
if ($form.Count -and $form[0].name -ne 'Matter main form (Spike A)') { throw 'Form id does not hold the spike copy.' }
$cc = @((& $get "customcontrols?`$select=customcontrolid,name&`$filter=name eq 'sprk_Spaarke.Spike.SpikeAWizardHost'").value)
$wrs = @((& $get "webresourceset?`$select=webresourceid,name&`$filter=startswith(name,'cc_Spaarke.Spike.SpikeAWizardHost/')").value)
$sol = @((& $get "solutions?`$select=solutionid,uniquename&`$filter=uniquename eq 'SpaarkeSpikeAWizardHost'").value)
"control: $($cc.Count); bundle web resources: $(@($wrs | ForEach-Object { $_.name }) -join ', '); solution: $($sol.Count)"
if (-not $Apply) { 'Dry run: nothing sent.'; return }

# 1. Script back to the live copy.
if ($curSha -ne $expectedLive) {
    Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/webresourceset($wrId)" -Body (@{ content = [Convert]::ToBase64String($bytes) } | ConvertTo-Json) | Out-Null
    & $publish "<importexportxml><webresources><webresource>{$wrId}</webresource></webresources></importexportxml>"
}
$after = & $sha ([Convert]::FromBase64String((& $get "webresourceset($wrId)?`$select=content").content))
"1. script sha after: $after (expected $expectedLive)"
if ($after -ne $expectedLive) { throw 'Script restore did not read back.' }

# 2. Copy form (drops its app component); publish Matter and the app.
if ($form.Count) {
    # The app component blocks the delete (0x8004f01f): remove it from the app first.
    $rm = @{ AppId = $appId; Components = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.systemform'; formid = $formId }) } | ConvertTo-Json -Depth 4
    try { Invoke-RestMethod -Method Post -Headers $h -Uri "$api/RemoveAppComponents" -Body $rm | Out-Null; '2. copy removed from the app' } catch { "2. RemoveAppComponents: $($_.Exception.Message)" }
    & $publish "<importexportxml><appmodules><appmodule>{$appId}</appmodule></appmodules></importexportxml>"
    Invoke-RestMethod -Method Delete -Headers $h -Uri "$api/systemforms($formId)" | Out-Null; '2. copy form deleted' }
& $publish '<importexportxml><entities><entity>sprk_matter</entity></entities></importexportxml>'
& $publish "<importexportxml><appmodules><appmodule>{$appId}</appmodule></appmodules></importexportxml>"

# 3. Control, its bundle web resources, then the solution record.
foreach ($c in $cc) { Invoke-RestMethod -Method Delete -Headers $h -Uri "$api/customcontrols($($c.customcontrolid))" | Out-Null; "3. control deleted: $($c.name)" }
foreach ($w in $wrs) {
    $still = @((& $get "webresourceset?`$select=webresourceid&`$filter=webresourceid eq $($w.webresourceid)").value)
    if ($still.Count) { Invoke-RestMethod -Method Delete -Headers $h -Uri "$api/webresourceset($($w.webresourceid))" | Out-Null; "3. web resource deleted: $($w.name)" } else { "3. web resource already gone with the control: $($w.name)" }
}
foreach ($s in $sol) { Invoke-RestMethod -Method Delete -Headers $h -Uri "$api/solutions($($s.solutionid))" | Out-Null; "3. solution deleted: $($s.uniquename)" }
'done'
