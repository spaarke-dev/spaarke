# Pack UpdateRelatedButton Solution
#
# Guard: the control had no pack step, and its committed bundle.js was a dev-mode build from an older
# version. Packing fails unless the Solution manifest, solution.xml and bundle.js all carry $version.
# `-VerifyOnly` runs the guard without creating a zip.
#
# Refresh the Controls folder first:
#   pwsh scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/UpdateRelatedButton
#   copy out/controls/bundle.js, ControlManifest.xml and styles.css into Solution/Controls/<controlName>/
param([switch]$VerifyOnly)
$ErrorActionPreference = 'Stop'

$version = "1.0.2"
$solutionName = "UpdateRelatedButtonSolution"
$controlName = "sprk_Spaarke.Controls.UpdateRelatedButton"

$scriptDir = $PSScriptRoot
$controlDir = Join-Path $scriptDir "Controls/$controlName"
$bundlePath = Join-Path $controlDir 'bundle.js'
$manifestPath = Join-Path $controlDir 'ControlManifest.xml'
$solutionXmlPath = Join-Path $scriptDir 'solution.xml'

# Stale-bundle guard
$problems = @()
if ((Get-Content -LiteralPath $manifestPath -Raw) -notmatch ('<control [^>]*version="' + [regex]::Escape($version) + '"')) {
    $problems += "ControlManifest.xml does not declare version $version"
}
if ((Get-Content -LiteralPath $solutionXmlPath -Raw) -notmatch ('<Version>' + [regex]::Escape($version) + '</Version>')) {
    $problems += "solution.xml does not declare <Version>$version</Version>"
}
# CONTROL_VERSION in UpdateRelatedButtonApp.tsx is the quoted string '1.0.2'; the minifier keeps it as a
# string literal. A bare substring would pass on a longer number such as 11.0.2.
if (-not (Select-String -LiteralPath $bundlePath -Pattern ('["'']' + [regex]::Escape($version) + '["'']') -Quiet)) {
    $problems += "bundle.js does not contain the CONTROL_VERSION literal '$version' (stale build). Run scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/UpdateRelatedButton and copy out/controls/* to Solution/Controls/$controlName/"
}
if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "FAIL  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "OK    manifest, solution.xml and bundle.js all carry $version" -ForegroundColor Green
if ($VerifyOnly) { exit 0 }

Add-Type -AssemblyName System.IO.Compression.FileSystem

$binDir = Join-Path $scriptDir 'bin'
if (-not (Test-Path $binDir)) {
    New-Item -ItemType Directory -Path $binDir | Out-Null
}
$zipPath = Join-Path $binDir "${solutionName}_v$version.zip"
if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}

$zip = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    # The source file is Content_Types.xml; Dataverse needs the archive entry named [Content_Types].xml.
    $entries = [ordered]@{
        'Content_Types.xml'  = '[Content_Types].xml'
        'solution.xml'       = 'solution.xml'
        'customizations.xml' = 'customizations.xml'
    }
    foreach ($source in $entries.Keys) {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, (Join-Path $scriptDir $source), $entries[$source], [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
    foreach ($file in 'ControlManifest.xml', 'bundle.js', 'styles.css') {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, (Join-Path $controlDir $file), "Controls/$controlName/$file", [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
} finally {
    $zip.Dispose()
}

Write-Host "Created: $zipPath" -ForegroundColor Green
Write-Host "To import: pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -ZipPath `"$zipPath`" -SolutionUniqueName $solutionName"
