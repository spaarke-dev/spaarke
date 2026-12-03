param([switch]$Apply)
# Spike A GO 3: replace sprk_wizard_commands with the spike version and publish that web resource only.
$ErrorActionPreference = 'Stop'
$org = 'https://spaarkedev1.crm.dynamics.com'; $api = "$org/api/data/v9.2"
$spike = 'C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3\projects\spaarke-mda-darkmode-theme-r3\notes\spikes\spike-a\sprk_wizard_commands.spike.js'
$expectedLive = 'b47c44d19413f5a4b787bccfdcc1f234d19bb8fd18474b2e52c23ed0995b7362'
$sha = { param([byte[]]$b) ([Security.Cryptography.SHA256]::Create().ComputeHash($b) | ForEach-Object { $_.ToString('x2') }) -join '' }
$t = az account get-access-token --resource $org --query accessToken -o tsv
$h = @{ Authorization = "Bearer $t"; Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
$wr = @((Invoke-RestMethod -Headers $h -Uri "$api/webresourceset?`$select=webresourceid,name,content,modifiedon&`$filter=name eq 'sprk_wizard_commands'").value)
if ($wr.Count -ne 1) { throw "Expected one sprk_wizard_commands, found $($wr.Count)." }
$liveSha = & $sha ([Convert]::FromBase64String($wr[0].content))
"live: id $($wr[0].webresourceid), modified $($wr[0].modifiedon), sha $liveSha"
# Variant B re-upload: live may already hold the first spike copy (605d0f2d...).
if ($liveSha -ne $expectedLive -and $liveSha -ne '605d0f2deac12124975a76e728ee51f7e5df967fb1b4585a78e4fd740c8ee312') { throw "Live content is neither the pre-spike copy nor the first spike copy. Nothing uploaded." }
$bytes = [IO.File]::ReadAllBytes($spike)
$spikeSha = & $sha $bytes
"spike: $($bytes.Length) bytes, sha $spikeSha"
if (-not $Apply) { 'Dry run: nothing sent.'; return }
$id = $wr[0].webresourceid
Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/webresourceset($id)" -Body (@{ content = [Convert]::ToBase64String($bytes) } | ConvertTo-Json) | Out-Null
$px = "<importexportxml><webresources><webresource>{$id}</webresource></webresources></importexportxml>"
Invoke-RestMethod -Method Post -Headers $h -Uri "$api/PublishXml" -Body (@{ ParameterXml = $px } | ConvertTo-Json) | Out-Null
"published: $px"
$after = @((Invoke-RestMethod -Headers $h -Uri "$api/webresourceset($id)?`$select=content,modifiedon"))
"after: modified $($after[0].modifiedon), sha $(& $sha ([Convert]::FromBase64String($after[0].content))) (expected $spikeSha)"
