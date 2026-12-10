<#
.SYNOPSIS
    Fails when an environment lacks the MSAL sign-in redirect pages that @spaarke/auth uses inside Dataverse (#3691).

.DESCRIPTION
    Since #3691, every page built with @spaarke/auth signs in through /WebResources/sprk_authredirect.html
    (msal-browser 3.x/4.x) or /WebResources/sprk_authbridge.html (5.x) instead of the org root. A page deployed to an
    environment that lacks either web resource cannot complete a cold sign-in, so deploy workflows run this check
    BEFORE they deploy. Read-only: it queries webresourceset and changes nothing.

    Create the pages with scripts/Deploy-WizardCodePages.ps1 (dev) or a SpaarkeMaster import (stamps), and register
    both URLs as SPA redirect URIs on the environment's BFF app registration.

.PARAMETER DataverseUrl
    The environment's Dataverse URL, e.g. https://spaarkedev1.crm.dynamics.com
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DataverseUrl
)

$ErrorActionPreference = 'Stop'
$DataverseUrl = $DataverseUrl.TrimEnd('/')
$pages = @('sprk_authredirect.html', 'sprk_authbridge.html')

$token = az account get-access-token --resource $DataverseUrl --query accessToken -o tsv
if (-not $token) { throw "Failed to acquire a Dataverse access token for $DataverseUrl" }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-Version' = '4.0' }

$missing = @()
foreach ($page in $pages) {
    $uri = "$DataverseUrl/api/data/v9.2/webresourceset?`$filter=name eq '$page'&`$select=name"
    $resp = Invoke-RestMethod -Uri $uri -Headers $headers -Method Get
    if ($resp.value.Count -lt 1) { $missing += $page }
}

if ($missing.Count -gt 0) {
    throw ("Sign-in redirect page(s) missing on ${DataverseUrl}: $($missing -join ', '). Deploy them and register " +
        "their URLs on the BFF app registration before deploying pages built with @spaarke/auth (#3691; " +
        ".claude/patterns/auth/spaarke-sso-binding.md INV-9).")
}
Write-Output "Sign-in redirect pages present on ${DataverseUrl}: $($pages -join ', ')"
