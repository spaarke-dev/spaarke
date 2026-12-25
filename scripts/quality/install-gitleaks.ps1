<#
.SYNOPSIS
    Installs the pinned gitleaks release for the current Windows user (ci-self-hosting-r1 task 021).

.DESCRIPTION
    Downloads the release zip from GitHub, checks its SHA-256 against the value below, puts gitleaks.exe in
    InstallDir and adds InstallDir to the user PATH. The husky hooks use it once it is on PATH; open a new terminal
    afterwards. The version is pinned here, in .github/workflows/ci-router.yml and in nightly-health.yml
    (scripts/quality/tests/test_secret_scan.py fails when they differ).

.PARAMETER InstallDir
    Where to put gitleaks.exe. Default: %LOCALAPPDATA%\Programs\gitleaks.

.PARAMETER ArchivePath
    An already downloaded release zip to install instead of downloading. It is checked the same way.

.PARAMETER SkipPath
    Do not change the user PATH.

.EXAMPLE
    pwsh scripts/quality/install-gitleaks.ps1
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\gitleaks'),
    [string]$ArchivePath,
    [switch]$SkipPath
)

$ErrorActionPreference = 'Stop'

if (-not $env:LOCALAPPDATA) {
    throw 'This installer is for Windows. Elsewhere, install gitleaks from your package manager (brew install gitleaks).'
}

$version = '8.30.1'
# From gitleaks_8.30.1_checksums.txt on the release page.
$checksums = @{
    x64   = 'd29144deff3a68aa93ced33dddf84b7fdc26070add4aa0f4513094c8332afc4e'
    arm64 = 'b95f5e4f5c425cedca7ee203d9afd29597e692c4924a12ed42f970537c72cc0f'
}
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$archive = "gitleaks_${version}_windows_$arch.zip"

$work = Join-Path ([IO.Path]::GetTempPath()) "gitleaks-install-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null
try {
    if (-not $ArchivePath) {
        $ArchivePath = Join-Path $work $archive
        $url = "https://github.com/gitleaks/gitleaks/releases/download/v$version/$archive"
        Invoke-WebRequest -Uri $url -OutFile $ArchivePath
    }

    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $ArchivePath).Hash
    if ($actual -ne $checksums[$arch]) {
        throw "Checksum mismatch for $archive (expected $($checksums[$arch]), got $($actual.ToLowerInvariant())). Nothing was installed."
    }

    $unpacked = Join-Path $work 'unpacked'
    Expand-Archive -LiteralPath $ArchivePath -DestinationPath $unpacked
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $unpacked 'gitleaks.exe') -Destination $InstallDir -Force
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $SkipPath) {
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if (($userPath -split ';') -notcontains $InstallDir) {
        [Environment]::SetEnvironmentVariable('Path', (@($userPath, $InstallDir) | Where-Object { $_ }) -join ';', 'User')
        Write-Host "Added $InstallDir to your user PATH. Open a new terminal (and restart your editor) to pick it up."
    }
}

Write-Host "gitleaks $version installed in $InstallDir"
