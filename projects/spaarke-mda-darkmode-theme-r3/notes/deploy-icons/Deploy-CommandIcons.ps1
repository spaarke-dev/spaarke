param([string] $EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com', [switch] $Apply)
# Deploys the five Fluent command icons the command-bar standard names (task 044) and that the environment lacks:
# creates each SVG web resource in SpaarkeMaster with the id, name and display name of its checked-in .data.xml, or
# updates its content when it already exists, then publishes ONLY these web resources (scripts/lib Invoke-PublishXml)
# and reads the published content back. Dry run by default.
$ErrorActionPreference = 'Stop'
$repo = (& git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
. (Join-Path $repo 'scripts/lib/Publish-SolutionComponents.ps1')
$dir = Join-Path $repo 'src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_/icons/cmd'
$names = 'calendar-add', 'folder-add', 'document-search', 'text-description', 'arrow-upload'
$ctx = Get-DataverseApiContext -EnvironmentUrl $EnvironmentUrl
$h = $ctx.Headers; $api = $ctx.Api
$plan = foreach ($n in $names) {
    [xml] $meta = Get-Content -Raw (Join-Path $dir "$n.svg.data.xml")
    $wr = $meta.WebResource
    if ([int] $wr.WebResourceType -ne 11) { throw "$n is not an SVG web resource (type $($wr.WebResourceType))." }
    $id = $wr.WebResourceId.Trim('{', '}').ToLowerInvariant()
    $content = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $dir "$n.svg")))
    $byName = @((Invoke-RestMethod -Headers $h -Uri "$api/webresourceset?`$select=webresourceid,content&`$filter=name eq '$($wr.Name)'").value | Where-Object { $_ })
    [pscustomobject]@{ Name = $wr.Name; Display = $wr.DisplayName; Description = $wr.Description; Id = $id; Content = $content
        Action = $(if ($byName.Count -eq 0) { 'create' } elseif ($byName[0].content -eq $content) { 'same' } else { 'update' }); LiveId = $(if ($byName.Count) { $byName[0].webresourceid }) }
}
$plan | ForEach-Object { '{0,-40} {1}' -f $_.Name, $_.Action }
if (-not $Apply) { 'Dry run: nothing written.'; return }
$create = $h.Clone(); $create['MSCRM.SolutionUniqueName'] = 'SpaarkeMaster'
foreach ($p in $plan) {
    if ($p.Action -eq 'create') {
        $body = @{ webresourceid = $p.Id; name = $p.Name; displayname = $p.Display; description = $p.Description; webresourcetype = 11; content = $p.Content } | ConvertTo-Json
        Invoke-RestMethod -Method Post -Headers $create -Uri "$api/webresourceset" -Body $body -TimeoutSec 120 | Out-Null
        $p.LiveId = $p.Id; "created $($p.Name)"
    } elseif ($p.Action -eq 'update') {
        Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/webresourceset($($p.LiveId))" -Body (@{ content = $p.Content } | ConvertTo-Json) -TimeoutSec 120 | Out-Null
        "updated $($p.Name)"
    }
}
$ids = @($plan | ForEach-Object { $_.LiveId })
Invoke-PublishXml -Context $ctx -ParameterXml (New-PublishParameterXml -WebResources $ids)
"published $($ids.Count) web resource(s), nothing else"
$bad = @(foreach ($p in $plan) { $pub = Invoke-RestMethod -Headers $h -Uri "$api/webresourceset($($p.LiveId))?`$select=content"; if ($pub.content -ne $p.Content) { $p.Name } })
if ($bad.Count) { "published content differs: $($bad -join ', ')"; exit 1 }
'read-back: all five published with the checked-in content'
