# Deploy all Wizard Code Page Web Resources to Dataverse.
# -Name limits the run to the listed web resources (for example -Name sprk_agentprofile); without it every page below
# is deployed from whatever dist/ build is on disk.
param(
    [string]$DataverseUrl = $env:DATAVERSE_URL,
    [string[]]$Name
)

if (-not $DataverseUrl) {
    Write-Error "DataverseUrl is required. Set DATAVERSE_URL env var or pass -DataverseUrl parameter."
    exit 1
}

$ErrorActionPreference = 'Stop'
$orgUrl = $DataverseUrl
$solutionName = 'spaarke_core'

Write-Host '==========================================='
Write-Host 'Wizard Code Pages - Full Deployment'
Write-Host '==========================================='

# Get access token
Write-Host '[AUTH] Getting access token...'
$accessToken = az account get-access-token --resource $orgUrl --query accessToken -o tsv
if ([string]::IsNullOrEmpty($accessToken)) {
    Write-Host 'Error: Failed to get access token' -ForegroundColor Red
    exit 1
}
Write-Host '       Token acquired' -ForegroundColor Green

$apiUrl = "$orgUrl/api/data/v9.2"
$headers = @{
    'Authorization' = "Bearer $accessToken"
    'Content-Type'  = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version' = '4.0'
    'Accept' = 'application/json'
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir

# Define all web resources to deploy
$webResources = @(
    # New Code Pages (HTML)
    @{ Name = 'sprk_creatematterwizard';             DisplayName = 'Create New Matter';              Type = 1; Path = 'src\solutions\CreateMatterWizard\dist\index.html' }
    @{ Name = 'sprk_createprojectwizard';            DisplayName = 'Create New Project';             Type = 1; Path = 'src\solutions\CreateProjectWizard\dist\index.html' }
    @{ Name = 'sprk_createeventwizard';              DisplayName = 'Create New Event';               Type = 1; Path = 'src\solutions\CreateEventWizard\dist\index.html' }
    @{ Name = 'sprk_createinvoicewizard';            DisplayName = 'Create Invoice';                 Type = 1; Path = 'src\solutions\CreateInvoiceWizard\dist\index.html' }
    @{ Name = 'sprk_createreportcardwizard';         DisplayName = 'Create Report Card';             Type = 1; Path = 'src\solutions\CreateReportCardWizard\dist\index.html' }
    @{ Name = 'sprk_createiprightwizard';            DisplayName = 'Create IP Right';                Type = 1; Path = 'src\solutions\CreateIpRightWizard\dist\index.html' }
    # Id = the id of this page in the SpaarkeMaster package, so an environment where this script creates it first matches a later import.
    @{ Name = 'sprk_iprightactions';                 DisplayName = 'IP Right Actions';               Type = 1; Path = 'src\solutions\IpRightActions\dist\index.html'; Id = '342399bd-399c-4184-a992-922dae86ab48'; SkipWhenNotBuilt = $true }
    @{ Name = 'sprk_createtodowizard';               DisplayName = 'Create New To Do';               Type = 1; Path = 'src\solutions\CreateTodoWizard\dist\index.html' }
    @{ Name = 'sprk_createworkassignmentwizard';     DisplayName = 'Create Work Assignment';         Type = 1; Path = 'src\solutions\CreateWorkAssignmentWizard\dist\index.html' }
    @{ Name = 'sprk_summarizefileswizard';           DisplayName = 'Summarize Files';                Type = 1; Path = 'src\solutions\SummarizeFilesWizard\dist\index.html' }
    @{ Name = 'sprk_findsimilar';                    DisplayName = 'Find Similar Documents';         Type = 1; Path = 'src\solutions\FindSimilarCodePage\dist\index.html' }
    @{ Name = 'sprk_playbooklibrary';                DisplayName = 'Playbook Library';               Type = 1; Path = 'src\solutions\PlaybookLibrary\dist\index.html' }
    @{ Name = 'sprk_recordfamily';                   DisplayName = 'Record Family';                  Type = 1; Path = 'src\solutions\RecordFamily\dist\index.html' }
    @{ Name = 'sprk_recorddecisions';                DisplayName = 'Record Decisions';               Type = 1; Path = 'src\solutions\RecordDecisions\dist\index.html' }
    # JS command handler
    @{ Name = 'sprk_wizard_commands';                DisplayName = 'Wizard Command Handlers';        Type = 3; Path = 'src\client\webresources\js\sprk_wizard_commands.js' }
    # Updated existing
    @{ Name = 'sprk_documentuploadwizard';           DisplayName = 'Upload Documents';               Type = 1; Path = 'src\solutions\DocumentUploadWizard\dist\index.html' }
    @{ Name = 'sprk_alldocuments';                   DisplayName = 'Document List';                  Type = 1; Path = 'src\solutions\AllDocuments\dist\alldocuments.html' }
    # RETIRED 2026-05-26 (R4 task 041 / OC-R4-05) — sprk_corporateworkspace web resource no longer deployed.
    # See docs/architecture/LEGALWORKSPACE-RETIREMENT.md. Re-enable ONLY for emergency rollback.
    # @{ Name = 'sprk_corporateworkspace';             DisplayName = 'Corporate Workspace';            Type = 1; Path = 'src\solutions\LegalWorkspace\dist\corporateworkspace.html' }
    @{ Name = 'sprk_workspacelayoutwizard';          DisplayName = 'Workspace Layout Wizard';        Type = 1; Path = 'src\solutions\WorkspaceLayoutWizard\dist\sprk_workspacelayoutwizard.html' }
    # specialist-legal-agents-contracts-r2 task 031 (deployed by task 042): the attorney's Agent Profile page.
    @{ Name = 'sprk_agentprofile';                   DisplayName = 'Agent Profile';                  Type = 1; Path = 'src\solutions\AgentProfile\dist\sprk_agentprofile.html' }
    # #3691 (ISS-066), DEV ONLY (stamps get these pages from SpaarkeMaster; an unmanaged copy here would sit over the
    # managed one): MSAL sign-in redirect pages used by @spaarke/auth inside Dataverse. Deploy them, and register
    # both URLs as SPA redirect URIs on the environment's BFF app registration, BEFORE any page built with the new
    # @spaarke/auth reaches the environment (src/client/shared/Spaarke.Auth/src/redirectPage.ts). Id = the SpaarkeMaster
    # webresourceid (src/dataverse/solutions/SpaarkeMaster/WebResources/*.data.xml), so a later SpaarkeMaster import matches.
    # The bridge page deploys from its committed SpaarkeMaster copy (the AuthRedirectBridge build writes it; dist/ is
    # gitignored).
    @{ Name = 'sprk_authredirect.html';              DisplayName = 'Spaarke sign-in (redirect)';     Type = 1; Path = 'src\solutions\webresources\sprk_authredirect.html'; Id = 'fac66699-a7cd-4f87-aa06-7a2efa1b8b06' }
    @{ Name = 'sprk_authbridge.html';                DisplayName = 'Spaarke sign-in (bridge)';       Type = 1; Path = 'src\dataverse\solutions\SpaarkeMaster\WebResources\sprk_authbridge.html'; Id = '1d7029cc-c57b-4cb1-a682-5c37334ff941' }

)

if ($Name) {
    $unknown = @($Name | Where-Object { $_ -notin $webResources.Name })
    if ($unknown) { throw "Unknown web resource name(s): $($unknown -join ', '). Known: $($webResources.Name -join ', ')" }
    $webResources = @($webResources | Where-Object { $_.Name -in $Name })
}

$publishIds = @()
$step = 0
$total = $webResources.Count

foreach ($wr in $webResources) {
    $step++
    $filePath = Join-Path $repoRoot $wr.Path

    if (-not (Test-Path $filePath)) {
        # Entries pinned to a SpaarkeMaster id are committed files the environment's sign-in depends on (#3691): a
        # missing one is an error, never a skip.
        # A page named with -Name was asked for explicitly: a missing build is an error too.
        # A built page with a fixed id (SkipWhenNotBuilt) is skipped in a full run while it is not built, like the other built pages.
        if (($wr.Id -and -not $wr.SkipWhenNotBuilt) -or $Name) { throw "Required web resource file not found: $($wr.Path)" }
        Write-Host "[$step/$total] SKIP $($wr.Name) - file not found: $($wr.Path)" -ForegroundColor Yellow
        continue
    }

    $fileBytes = [System.IO.File]::ReadAllBytes($filePath)
    $fileContent = [Convert]::ToBase64String($fileBytes)
    $fileSize = [math]::Round((Get-Item $filePath).Length / 1KB)

    # Check if web resource exists
    $searchUrl = "$apiUrl/webresourceset?`$filter=name eq '$($wr.Name)'"
    $searchResponse = Invoke-RestMethod -Uri $searchUrl -Headers $headers -Method Get

    if ($searchResponse.value.Count -gt 0) {
        # UPDATE existing
        $webResourceId = $searchResponse.value[0].webresourceid
        Write-Host "[$step/$total] UPDATE $($wr.Name) ($fileSize KB)" -ForegroundColor Cyan
        $updateUrl = "$apiUrl/webresourceset($webResourceId)"
        $updateBody = @{ content = $fileContent } | ConvertTo-Json
        Invoke-RestMethod -Uri $updateUrl -Headers $headers -Method Patch -Body $updateBody | Out-Null
    } else {
        # CREATE new
        Write-Host "[$step/$total] CREATE $($wr.Name) ($fileSize KB)" -ForegroundColor Green
        $createBody = @{
            name = $wr.Name
            displayname = $wr.DisplayName
            webresourcetype = $wr.Type
            content = $fileContent
        }
        if ($wr.Id) { $createBody.webresourceid = $wr.Id }
        $createBody = $createBody | ConvertTo-Json
        $createHeaders = @{
            'Authorization' = "Bearer $accessToken"
            'Content-Type'  = 'application/json'
            'OData-MaxVersion' = '4.0'
            'OData-Version' = '4.0'
            'Accept' = 'application/json'
            'Prefer' = 'return=representation'
        }
        $createResponse = Invoke-RestMethod -Uri "$apiUrl/webresourceset" -Headers $createHeaders -Method Post -Body $createBody
        $webResourceId = $createResponse.webresourceid

        # Add to solution
        Write-Host "         Adding to $solutionName solution..."
        $addBody = @{
            ComponentId = $webResourceId
            ComponentType = 61  # WebResource
            SolutionUniqueName = $solutionName
            AddRequiredComponents = $false
        } | ConvertTo-Json
        Invoke-RestMethod -Uri "$apiUrl/AddSolutionComponent" -Headers $headers -Method Post -Body $addBody | Out-Null
    }

    $publishIds += $webResourceId
    Write-Host "         Done: $webResourceId" -ForegroundColor DarkGray
}

# Publish all at once
Write-Host ''
Write-Host "[PUBLISH] Publishing $($publishIds.Count) web resources..."
$wrXml = ($publishIds | ForEach-Object { "<webresource>{$_}</webresource>" }) -join ''
$publishXml = "<importexportxml><webresources>$wrXml</webresources></importexportxml>"
$publishBody = @{ ParameterXml = $publishXml } | ConvertTo-Json
Invoke-RestMethod -Uri "$apiUrl/PublishXml" -Headers $headers -Method Post -Body $publishBody | Out-Null
Write-Host '           Published!' -ForegroundColor Green

Write-Host ''
Write-Host '==========================================='
Write-Host 'Deployment Complete!' -ForegroundColor Green
Write-Host '==========================================='
