<#
.SYNOPSIS
    Rules Engine R1 task 702 - imports a docketing rules release (bundle.json + manifest.json) into an environment through
    POST /api/rules/releases, as the signed-in operator. -WhatIf verifies and prints the plan, -Import sends, -Current reads.

.DESCRIPTION
    WRITTEN ONLY IN TASK 702 PREPARATION; NEVER RUN BY IT. The live import is task 702 step 2, with the owner's go.

    1. VERIFY (always, before anything leaves the machine). The bytes of bundle.json must match the manifest: the byte count
       (manifest.bundleBytes) and the SHA-256 (manifest.bundleHash, "sha256:<64 hex>"). The manifest's hash is the RFC 8785
       (canonical JSON) hash of the bundle, and the importer canonicalises what it receives and compares it with the manifest, so the
       FILE on disk must already be the canonical bytes. A mismatch is a refusal (exit 1): this script never re-formats, re-serialises
       or "fixes" a file (a formatter re-wrote an earlier bundle; task 210 deviation 1). Rebuild the release instead.
    2. TOKEN. The operator's own sign-in: `az account get-access-token --resource api://<BFF app id>`. The token lives in memory only:
       it is never printed, logged, written to a file or put on a command line other than az's own. The caller must hold the Admin app
       role on the BFF app (the route's "SystemAdmin" policy); the script warns when the token carries neither Admin nor SystemAdmin.
    3. SEND. One multipart/form-data POST to <BffBaseUrl>/api/rules/releases with the file parts "bundle" and "manifest" (the exact
       bytes read in step 1) and, only when -EffectiveFrom is given, the text field "effectiveFrom" (uuuu-MM-dd).
    4. REPORT the result fields. HandlerFailures must be 0 (a failed after-apply handler, e.g. the event-type catalog sync of task 301,
       leaves the release applied but the sync undone: post the same bundle again to retry it). Anything else exits 1.

    Modes (choose one; none = -WhatIf):
      -WhatIf    verify, then print what would be sent (URL, sizes, hash, audience). No token is requested and nothing is sent.
      -Import    verify, get the token, POST, print the result. Idempotent: the same release again answers alreadyApplied and writes no row.
      -Current   GET /api/rules/releases/current and print the applied release (no files are read).

    -BffBaseUrl is the HOST ONLY, e.g. https://spaarke-bff-dev.azurewebsites.net: no "/api" (the script strips one if it is given, and
    refuses a host that is not <name>.azurewebsites.net, because the operator's token is sent there and nowhere else).

    Exit codes: 0 = done / alreadyApplied / verified, 1 = refused, failed, or HandlerFailures not 0, 2 = pendingScan (stored, not
    applied until the malware scan finishes; run -Import again with the same files).

.PARAMETER ReleaseFolder
    Folder holding bundle.json and manifest.json. Default content/docketing/releases/2027.Q1-full-draft (relative paths resolve
    against the repository root).

.PARAMETER BffBaseUrl
    BFF host only, no /api. Default the DEV BFF (config/environments.json dev.bffApiUrl).

.PARAMETER EffectiveFrom
    Optional uuuu-MM-dd the release takes effect. Sent only when given; never read from manifest.json (the importer ignores it there).

.PARAMETER BffAppId
    The BFF API app registration (client) id; the token audience is api://<BffAppId>. Default the DEV app SDAP-BFF-SPE-API
    (config/environments.json dev.appRegistrations.bffApi.clientId).

.EXAMPLE
    pwsh scripts/rules/Import-RulesRelease.ps1 -WhatIf
    pwsh scripts/rules/Import-RulesRelease.ps1 -Import
    pwsh scripts/rules/Import-RulesRelease.ps1 -Current

.NOTES
    Project: spaarke-rules-engine-r1, task 702 (notes/task-210-release-import.md for the endpoint, Api/Rules/RulesStoreEndpoints.cs).
    Tests: tests/scripts/Import-RulesRelease.Tests.ps1 (Pester 5, HTTP and az mocked).
    Token audience: DEV's SDAP-BFF-SPE-API pre-authorizes the Azure CLI client (04b07795-8ddb-461a-bbee-02f9e1bf7b46) for
    user_impersonation and SDAP.Access (checked read-only 2026-12-09 with `az ad app show`), so `az account get-access-token` works for
    DEV. A demo stamp does NOT pre-authorize it (AADSTS65001; see scripts/demo-data/DemoBffAuth.ps1 for that interactive flow).
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$ReleaseFolder = 'content/docketing/releases/2027.Q1-full-draft',
    [string]$BffBaseUrl = 'https://spaarke-bff-dev.azurewebsites.net',
    [string]$EffectiveFrom,
    [string]$BffAppId = '1e40baad-e065-4aea-a8d4-4b7ab273458c',
    [switch]$Import,
    [switch]$Current,
    [int]$TimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'

# The importer's limits (ReleaseImporter.MaxBundleBytes / MaxManifestBytes).
$script:MaxBundleBytes = 32 * 1024 * 1024
$script:MaxManifestBytes = 1024 * 1024


# ── Pure helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

function ConvertTo-RulesBffBase {
    <# The BFF host only: https://<name>.azurewebsites.net. A trailing slash or /api is stripped; any other host is refused. #>
    param([Parameter(Mandatory)][string]$Url)
    $text = $Url.Trim()
    while ($text -match '/+$' -or $text -match '/api$') { $text = ($text -replace '/api$', '') -replace '/+$', '' }
    $uri = $null
    if (-not [uri]::TryCreate($text, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -ne 'https' -or -not $uri.Host) {
        throw [System.InvalidOperationException]::new("-BffBaseUrl must be https://<host> (got '$Url').")
    }
    if ($uri.UserInfo -or -not $uri.IsDefaultPort -or ($uri.AbsolutePath -ne '/') -or $uri.Query -or $uri.Fragment) {
        throw [System.InvalidOperationException]::new("-BffBaseUrl must be the host only: no user name, port, path or query (got '$Url').")
    }
    $h = $uri.Host.ToLowerInvariant()
    if ($h -notmatch '^[a-z0-9][a-z0-9-]{0,58}[a-z0-9]\.azurewebsites\.net$') {
        throw [System.InvalidOperationException]::new("-BffBaseUrl host '$h' is not an App Service default host (<name>.azurewebsites.net); the sign-in token is sent only there.")
    }
    return "https://$h"
}

function Resolve-RulesReleaseFolder {
    param([Parameter(Mandatory)][string]$Folder)
    $path = if ([System.IO.Path]::IsPathRooted($Folder)) { $Folder } else { Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path $Folder }
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw [System.InvalidOperationException]::new("The release folder '$Folder' does not exist.") }
    return (Resolve-Path -LiteralPath $path).Path
}

function Read-RulesReleaseFiles {
    <# The exact bytes of bundle.json and manifest.json. Nothing is parsed, re-encoded or re-formatted here. #>
    param([Parameter(Mandatory)][string]$Folder)
    $files = [ordered]@{}
    foreach ($name in 'bundle.json', 'manifest.json') {
        $p = Join-Path $Folder $name
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { throw [System.InvalidOperationException]::new("$name is missing from '$Folder'.") }
        $files[$name] = [System.IO.File]::ReadAllBytes($p)
    }
    return [pscustomobject]@{ Bundle = [byte[]]$files['bundle.json']; Manifest = [byte[]]$files['manifest.json'] }
}

function Get-RulesSha256 {
    param([Parameter(Mandatory)][byte[]]$Bytes)
    return ([System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($Bytes))).ToLowerInvariant()
}

function Test-RulesReleaseFiles {
    <#
      Checks the bundle bytes against the manifest and returns what a report needs. Throws (InvalidOperationException) on any mismatch.
      The manifest's hash is the RFC 8785 hash: "sha256:" + 64 lowercase hex over the bundle bytes.
    #>
    param([Parameter(Mandatory)][byte[]]$BundleBytes, [Parameter(Mandatory)][byte[]]$ManifestBytes)
    if ($BundleBytes.Length -eq 0) { throw [System.InvalidOperationException]::new('bundle.json is empty.') }
    if ($BundleBytes.Length -gt $script:MaxBundleBytes) { throw [System.InvalidOperationException]::new("bundle.json is $($BundleBytes.Length) bytes; the importer accepts at most $($script:MaxBundleBytes).") }
    if ($ManifestBytes.Length -eq 0) { throw [System.InvalidOperationException]::new('manifest.json is empty.') }
    if ($ManifestBytes.Length -gt $script:MaxManifestBytes) { throw [System.InvalidOperationException]::new("manifest.json is $($ManifestBytes.Length) bytes; the importer accepts at most $($script:MaxManifestBytes).") }

    $manifest = $null
    try {
        $text = [System.Text.UTF8Encoding]::new($false).GetString($ManifestBytes).TrimStart([char]0xFEFF)
        $manifest = $text | ConvertFrom-Json -Depth 64
    }
    catch { throw [System.InvalidOperationException]::new('manifest.json is not valid JSON.') }

    $expectedBytes = $manifest.bundleBytes
    $expectedHash = "$($manifest.bundleHash)"
    if ($null -eq $expectedBytes -or $expectedBytes -isnot [ValueType]) { throw [System.InvalidOperationException]::new('manifest.json has no numeric bundleBytes.') }
    if ($expectedHash -notmatch '^sha256:[0-9a-fA-F]{64}$') { throw [System.InvalidOperationException]::new("manifest.json bundleHash is not 'sha256:<64 hex>'.") }

    $actualHash = 'sha256:' + (Get-RulesSha256 $BundleBytes)
    $hint = 'The release builder writes the canonical (RFC 8785) bytes the manifest describes; a formatter or an editor changed this file, or it belongs to another build. Rebuild the release (task 212); this script never reformats a file.'
    if ([long]$expectedBytes -ne [long]$BundleBytes.Length) {
        throw [System.InvalidOperationException]::new("bundle.json size mismatch: the file is $($BundleBytes.Length) bytes, the manifest says $expectedBytes. Nothing was sent. $hint")
    }
    if ($actualHash -ne $expectedHash.ToLowerInvariant()) {
        throw [System.InvalidOperationException]::new("bundle.json hash mismatch: the file hashes to $actualHash, the manifest says $($expectedHash.ToLowerInvariant()). Nothing was sent. $hint")
    }

    return [pscustomobject]@{
        ReleaseId     = "$($manifest.releaseId)"
        VersionLabel  = "$($manifest.versionLabel)"
        BundleBytes   = $BundleBytes.Length
        BundleHash    = $actualHash
        ManifestBytes = $ManifestBytes.Length
        Assurance     = if ($manifest.assuranceCounts) { ($manifest.assuranceCounts.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', ' } else { '(none)' }
    }
}

function Test-RulesEffectiveFrom {
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return }
    $parsed = [datetime]::MinValue
    if ($Value -notmatch '^\d{4}-\d{2}-\d{2}$' -or -not [datetime]::TryParseExact($Value, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$parsed)) {
        throw [System.InvalidOperationException]::new("-EffectiveFrom must be a real date as uuuu-MM-dd (got '$Value').")
    }
}

function Get-RulesTokenRoles {
    <# Reads the roles claim of an access token WITHOUT printing it. Returns $null when the token is not a readable JWT. #>
    param([Parameter(Mandatory)][string]$Token)
    $parts = $Token.Split('.')
    if ($parts.Count -ne 3) { return $null }
    try {
        $b64 = $parts[1].Replace('-', '+').Replace('_', '/')
        $b64 = $b64.PadRight($b64.Length + ((4 - $b64.Length % 4) % 4), '=')
        $claims = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($b64)) | ConvertFrom-Json
        return , @($claims.roles | Where-Object { $_ })
    }
    catch { return $null }
}

function Remove-RulesSecret {
    <# The text with the token (and any bearer value) removed: nothing that can carry the token is printed without this. #>
    param([string]$Text, [string]$Token)
    $clean = "$Text"
    if ($Token) { $clean = $clean.Replace($Token, '[token removed]') }
    return [regex]::Replace($clean, '(?i)(bearer\s+)[A-Za-z0-9._~+/=-]{20,}', '${1}[removed]')
}

# ── The two network seams (tests replace both) ─────────────────────────────────────────────────────────────────────────────────

function Invoke-RulesAzToken {
    <# The one call of the Azure CLI. Returns the token text and the exit code; the caller decides what to print. #>
    param([Parameter(Mandatory)][string]$Resource)
    $errFile = [System.IO.Path]::GetTempFileName()
    try {
        $out = & az account get-access-token --resource $Resource --query accessToken -o tsv 2>$errFile
        $code = $LASTEXITCODE
        $err = if (Test-Path -LiteralPath $errFile) { Get-Content -LiteralPath $errFile -Raw } else { '' }
        return [pscustomobject]@{ ExitCode = $code; Token = "$out".Trim(); Error = "$err" }
    }
    finally { Remove-Item -LiteralPath $errFile -Force -ErrorAction SilentlyContinue }
}

function Invoke-RulesBffRequest {
    <#
      The one HTTP call to the BFF. Returns @{ Status; Body } and does NOT throw on a non-2xx answer. -Parts is the multipart form:
      byte[] values are file parts (named <key>.json), strings are plain fields. The bearer token is set on the request only.
    #>
    param(
        [Parameter(Mandatory)][ValidateSet('GET', 'POST')][string]$Method,
        [Parameter(Mandatory)][string]$Uri,
        [Parameter(Mandatory)][string]$Token,
        [System.Collections.IDictionary]$Parts,
        [int]$TimeoutSeconds = 300
    )
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false   # a redirect must never carry the token to another host
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), $Uri)
    $multipart = $null
    try {
        $request.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token)
        $request.Headers.Accept.Add([System.Net.Http.Headers.MediaTypeWithQualityHeaderValue]::new('application/json'))
        if ($Parts) {
            $multipart = [System.Net.Http.MultipartFormDataContent]::new()
            foreach ($key in $Parts.Keys) {
                $value = $Parts[$key]
                if ($value -is [byte[]]) {
                    $file = [System.Net.Http.ByteArrayContent]::new($value)
                    $file.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/json')
                    $multipart.Add($file, $key, "$key.json")
                }
                else { $multipart.Add([System.Net.Http.StringContent]::new([string]$value), $key) }
            }
            $request.Content = $multipart
        }
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        try { $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() } finally { $response.Dispose() }
        return [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $body }
    }
    catch {
        throw [System.InvalidOperationException]::new("The BFF could not be reached ($($_.Exception.GetType().Name)): $(Remove-RulesSecret $_.Exception.Message $Token)")
    }
    finally {
        if ($multipart) { $multipart.Dispose() }
        $request.Dispose(); $client.Dispose(); $handler.Dispose()
    }
}

function Get-RulesBffToken {
    <# The operator's own token for the BFF audience, or a refusal that says what to do. Never prints the token. #>
    param([Parameter(Mandatory)][string]$Audience)
    $result = Invoke-RulesAzToken -Resource $Audience
    if ($result.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($result.Token)) {
        $why = (Remove-RulesSecret $result.Error $null).Trim()
        if ($why.Length -gt 400) { $why = $why.Substring(0, 400) + '...' }
        $advice = if ($why -match 'AADSTS65001|consent|pre-?authori') {
            ' The Azure CLI client is not pre-authorized for this audience on this BFF. Do not work around it here: ask the owner to pre-authorize it (04b07795-8ddb-461a-bbee-02f9e1bf7b46 on the BFF app registration), or sign in with the interactive PKCE flow of scripts/demo-data/DemoBffAuth.ps1 using a client the BFF app pre-authorizes.'
        }
        else { ' Run `az login` as the operator and retry.' }
        throw [System.InvalidOperationException]::new("No token for $Audience (az exit $($result.ExitCode)): $why$advice")
    }
    $script:LastToken = $result.Token   # kept in memory only, so a failure message can be scrubbed of it
    return $result.Token
}

# ── Output ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

function Get-RulesProblemText {
    param($Response, [string]$Token)
    $detail = ''
    try {
        $p = $Response.Body | ConvertFrom-Json
        $bits = @($p.errorCode, $p.reasonCode, $p.detail) | Where-Object { $_ }
        $detail = ($bits -join ' | ')
        if ($p.traceId) { $detail += " (traceId $($p.traceId))" }
    }
    catch { $detail = '(the body is not a problem document)' }
    $clean = Remove-RulesSecret $detail $Token
    if ($clean.Length -gt 600) { $clean = $clean.Substring(0, 600) + '...' }
    return "HTTP $($Response.Status): $clean"
}

function Write-RulesImportResult {
    <# Prints the import result fields. Returns the exit code: 0 done, 2 pendingScan, 1 anything wrong (HandlerFailures included). #>
    param([Parameter(Mandatory)]$Response, [string]$Token)
    if ($Response.Status -notin 200, 202) {
        Write-Host "Import refused. $(Get-RulesProblemText $Response $Token)" -ForegroundColor Red
        return 1
    }
    $r = $Response.Body | ConvertFrom-Json
    Write-Host "Status          : $($r.status)"
    Write-Host "ReleaseId       : $($r.releaseId)"
    Write-Host "VersionLabel    : $($r.versionLabel)"
    Write-Host "ContentHash     : $($r.contentHash)"
    Write-Host "RuleSetId       : $($r.ruleSetId)"
    Write-Host "BundleFileId    : $($r.bundleFileId)"
    Write-Host "AppliedOn       : $($r.appliedOn)"
    Write-Host "HandlerFailures : $($r.handlerFailures)"
    foreach ($f in @($r.findings | Where-Object { $_ })) {
        # A server that sends no findings prints none. RuleKeys holds the first 20.
        # An error is printed only for the applied release posted again: a new import with it is refused.
        Write-Host "Finding         : $($f.severity) $($f.code) x$($f.count) - $($f.summary) Rules: $(@($f.ruleKeys) -join ', ')" -ForegroundColor ($f.severity -eq 'error' ? 'Red' : 'Yellow')
    }
    if ($r.status -eq 'pendingScan') {
        Write-Host 'The release is stored but not applied: the malware scan is still running. Post the same files again (-Import) to finish.' -ForegroundColor Yellow
        return 2
    }
    if ([int]$r.handlerFailures -ne 0) {
        Write-Host "HandlerFailures is $($r.handlerFailures), not 0: the release is applied but an after-apply step (e.g. the event-type catalog sync) failed. Post the same bundle again to retry it; read the BFF log for the handler's code." -ForegroundColor Red
        return 1
    }
    return 0
}

function Write-RulesCurrentResult {
    param([Parameter(Mandatory)]$Response, [string]$Token)
    if ($Response.Status -eq 404) { Write-Host 'No rules release has been applied (404 rules.release.none_applied).' -ForegroundColor Yellow; return 1 }
    if ($Response.Status -ne 200) { Write-Host "The applied release could not be read. $(Get-RulesProblemText $Response $Token)" -ForegroundColor Red; return 1 }
    $r = $Response.Body | ConvertFrom-Json
    foreach ($f in 'ruleSetId', 'releaseId', 'versionLabel', 'contentHash', 'schemaVersion', 'appliedOn', 'appliedBy', 'effectiveFrom') {
        Write-Host ("{0,-15} : {1}" -f $f, $r.$f)
    }
    return 0
}

# ── Main ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

function Invoke-RulesReleaseImport {
    <# The whole run, so a test can drive it with the two seams replaced. Returns the exit code. #>
    param(
        [string]$ReleaseFolder,
        [string]$BffBaseUrl,
        [string]$EffectiveFrom,
        [string]$BffAppId,
        [switch]$Import,
        [switch]$Current,
        [switch]$DryRun,
        [int]$TimeoutSeconds = 300
    )
    try {
        if ($Import -and $Current) { throw [System.InvalidOperationException]::new('-Import and -Current are separate modes: choose one.') }
        if ($BffAppId -notmatch '^[0-9a-fA-F-]{36}$') { throw [System.InvalidOperationException]::new('-BffAppId must be the BFF app registration (client) id, a GUID.') }
        $base = ConvertTo-RulesBffBase $BffBaseUrl
        $audience = "api://$BffAppId"
        $readOnlyMode = -not $Import -and -not $Current
        $dry = $DryRun -or $readOnlyMode

        if ($Current) {
            $uri = "$base/api/rules/releases/current"
            if ($dry) { Write-Host "WhatIf: would GET $uri with the operator's token for $audience. Nothing was sent."; return 0 }
            $token = Get-RulesBffToken -Audience $audience
            $roles = Get-RulesTokenRoles $token
            if ($null -ne $roles -and -not ($roles -contains 'Admin' -or $roles -contains 'SystemAdmin')) { Write-Host 'Warning: the token carries no Admin or SystemAdmin role; the route will answer 403.' -ForegroundColor Yellow }
            Write-Host "GET $uri"
            return (Write-RulesCurrentResult (Invoke-RulesBffRequest -Method GET -Uri $uri -Token $token -TimeoutSeconds $TimeoutSeconds) $token)
        }

        Test-RulesEffectiveFrom $EffectiveFrom
        $folder = Resolve-RulesReleaseFolder $ReleaseFolder
        $files = Read-RulesReleaseFiles $folder
        $check = Test-RulesReleaseFiles -BundleBytes $files.Bundle -ManifestBytes $files.Manifest
        Write-Host "Verified: $($check.ReleaseId) ($($check.VersionLabel)); bundle.json $($check.BundleBytes) bytes, $($check.BundleHash) match the manifest; manifest.json $($check.ManifestBytes) bytes."
        Write-Host "Assurance       : $($check.Assurance) (draft content, unsigned: K-4a-1)"

        $uri = "$base/api/rules/releases"
        $effective = if ([string]::IsNullOrWhiteSpace($EffectiveFrom)) { '(not sent)' } else { $EffectiveFrom }
        if ($dry) {
            Write-Host 'WhatIf: nothing was sent and no token was requested. It would send:'
            Write-Host "  POST $uri   (multipart/form-data)"
            Write-Host "  bundle        $($check.BundleBytes) bytes, $($check.BundleHash) (the file's own bytes, unmodified)"
            Write-Host "  manifest      $($check.ManifestBytes) bytes (the file's own bytes, unmodified)"
            Write-Host "  effectiveFrom $effective"
            Write-Host "  auth          the operator's own token for $audience (Admin app role required); never printed"
            if ($readOnlyMode) { Write-Host 'Choose -Import to send it, or -Current to read the applied release.' }
            return 0
        }

        $token = Get-RulesBffToken -Audience $audience
        $roles = Get-RulesTokenRoles $token
        if ($null -ne $roles -and -not ($roles -contains 'Admin' -or $roles -contains 'SystemAdmin')) {
            Write-Host 'Warning: the token carries no Admin or SystemAdmin role; the route will answer 403.' -ForegroundColor Yellow
        }
        $parts = [ordered]@{ bundle = $files.Bundle; manifest = $files.Manifest }
        if (-not [string]::IsNullOrWhiteSpace($EffectiveFrom)) { $parts['effectiveFrom'] = $EffectiveFrom }
        Write-Host "POST $uri"
        $response = Invoke-RulesBffRequest -Method POST -Uri $uri -Token $token -Parts $parts -TimeoutSeconds $TimeoutSeconds
        return (Write-RulesImportResult $response $token)
    }
    catch [System.InvalidOperationException] {
        Write-Host "Refused: $($_.Exception.Message)" -ForegroundColor Red
        return 1
    }
    catch {
        # Anything unexpected still ends as a clean exit 1 and a message that cannot carry the token.
        Write-Host "Failed ($($_.Exception.GetType().Name)): $(Remove-RulesSecret $_.Exception.Message $script:LastToken)" -ForegroundColor Red
        return 1
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }   # dot-sourced: functions only

$exit = Invoke-RulesReleaseImport -ReleaseFolder $ReleaseFolder -BffBaseUrl $BffBaseUrl -EffectiveFrom $EffectiveFrom -BffAppId $BffAppId `
    -Import:$Import -Current:$Current -DryRun:([bool]$WhatIfPreference) -TimeoutSeconds $TimeoutSeconds
exit $exit
