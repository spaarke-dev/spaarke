<#
.SYNOPSIS
    After a dev BFF deploy: confirms which build is live and that it answers.

.DESCRIPTION
    Read-only. Prints the live Sprk.Bff.Api.dll ProductVersion (it carries the commit SHA; compare it with the SHA the
    owner approved) and whether that commit is on origin/master, then the status codes of /healthz (expect 200), /healthz/dataverse (expect 200) and an anonymous
    /api/me (expect 401: auth is enforced). Exits 1 when the live commit is not on origin/master (dev once ran a branch
    build for ten days unnoticed) or cannot be read; the other lines are for the operator to compare. The access token is held in memory only and never printed.
    Procedure: docs/procedures/dev-bff-deploy-coordination.md.

.EXAMPLE
    pwsh -File scripts/Test-BffDevDeployReadback.ps1
#>
param(
    [string]$AppName = 'spaarke-bff-dev'
)
$ErrorActionPreference = 'Stop'

$tok = az account get-access-token --query accessToken -o tsv
$h = @{ Authorization = "Bearer $tok" }
$dll = Join-Path ([System.IO.Path]::GetTempPath()) "readback-$([guid]::NewGuid()).dll"
Invoke-WebRequest -Headers $h -Uri "https://$AppName.scm.azurewebsites.net/api/vfs/site/wwwroot/Sprk.Bff.Api.dll" -OutFile $dll
$version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
Remove-Item $dll
"LIVE ProductVersion: $version  at " + (Get-Date).ToUniversalTime().ToString('HH:mm:ssZ')

$onMaster = $false
if ($version -match '\+([0-9a-f]{7,40})') {
    $sha = $Matches[1]
    git -C $PSScriptRoot fetch --quiet origin master
    if ($LASTEXITCODE -ne 0) { throw 'git fetch origin master failed: cannot tell whether the live commit is on master.' }
    git -C $PSScriptRoot merge-base --is-ancestor $sha origin/master 2>$null
    $onMaster = $LASTEXITCODE -eq 0
    "on origin/master: " + $(if ($onMaster) { 'yes' } else { "NO: $sha is not on origin/master (or not in this clone)" })
} else {
    'on origin/master: UNKNOWN: the ProductVersion carries no commit'
}

$b = "https://$AppName.azurewebsites.net"
"healthz " + (curl.exe -s -o NUL -w "%{http_code}" "$b/healthz")
"healthz/dataverse " + (curl.exe -s -o NUL -w "%{http_code}" "$b/healthz/dataverse")
"api/me anon " + (curl.exe -s -o NUL -w "%{http_code}" "$b/api/me")
exit [int](-not $onMaster)
