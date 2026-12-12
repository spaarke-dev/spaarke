# Export a ribbon solution (by name) to check a ribbon definition.
# Read-only against Dataverse: the only call is ExportSolution.
# The default name, ThemeMenuRibbons, is the dev solution that held the per-entity Theme menus; the Theme switch is now one
# definition in infrastructure/dataverse/ribbon/ThemeSwitch/ (Set-ThemeSwitchRibbon.ps1 exports what it needs itself, and
# its generated solution is SpaarkeThemeSwitchRibbons). Pass -SolutionName for anything else; the script is generic.

param(
    [string]$DataverseUrl = $env:DATAVERSE_URL,
    # Solution to export; the default keeps the original behaviour
    [string]$SolutionName = "ThemeMenuRibbons",
    # Scratch folder for the zip and its extraction; resolves relative to this script, never to another checkout
    [string]$OutputDir = (Join-Path $PSScriptRoot '..\infrastructure\dataverse\ribbon\temp')
)

if (-not $DataverseUrl) {
    Write-Error "DataverseUrl is required. Set DATAVERSE_URL env var or pass -DataverseUrl parameter."
    exit 1
}

$orgUrl = $DataverseUrl
$solutionName = $SolutionName
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outputPath = Join-Path $OutputDir "$($solutionName)_current.zip"

Write-Host "====================================="
Write-Host "Exporting $solutionName Solution"
Write-Host "====================================="

# Get access token
$accessToken = (& az account get-access-token --resource "$orgUrl/" --query accessToken -o tsv 2>$null)
if ([string]::IsNullOrEmpty($accessToken)) {
    Write-Host "Error: Failed to get access token" -ForegroundColor Red
    exit 1
}

$headers = @{
    "Authorization" = "Bearer $accessToken"
    "Content-Type" = "application/json"
    "OData-MaxVersion" = "4.0"
    "OData-Version" = "4.0"
}

$apiUrl = "$orgUrl/api/data/v9.2"

# Export solution
Write-Host "Exporting solution..."
$exportUrl = "$apiUrl/ExportSolution"
$exportBody = @{
    SolutionName = $solutionName
    Managed = $false
} | ConvertTo-Json

try {
    $response = Invoke-RestMethod -Uri $exportUrl -Headers $headers -Method Post -Body $exportBody
    $solutionBytes = [Convert]::FromBase64String($response.ExportSolutionFile)
    [System.IO.File]::WriteAllBytes($outputPath, $solutionBytes)
    Write-Host "Solution exported to: $outputPath"

    # Extract and show customizations.xml
    Write-Host ""
    Write-Host "Extracting customizations.xml..."
    $extractPath = Join-Path $OutputDir "$($solutionName)_current_extracted"
    if (Test-Path $extractPath) {
        Remove-Item -Recurse -Force $extractPath
    }
    Expand-Archive -Path $outputPath -DestinationPath $extractPath -Force

    $customizationsPath = Join-Path $extractPath "customizations.xml"
    if (Test-Path $customizationsPath) {
        Write-Host "Found customizations.xml"
        Write-Host ""
        Write-Host "Ribbon XML Content (searching for Image references):"
        Write-Host "====================================="
        $content = Get-Content $customizationsPath -Raw
        # Find lines with Image references
        $content -split "`n" | Where-Object { $_ -match "Image\d+by\d+" -or $_ -match "webresource:" } | ForEach-Object { Write-Host $_.Trim() }
    } else {
        Write-Host "customizations.xml not found in extracted solution"
    }
} catch {
    Write-Host "Error exporting solution: $_" -ForegroundColor Red
    exit 1
}
