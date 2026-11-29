# DemoBffClient.ps1 - the stamp BFF calls behind scripts/Load-DemoSampleData.ps1 -Files (demo environment plan W3).
#
# Dot-sourced by the loader. Every call here is one the Console itself makes for a user who uploads a document
# (src/solutions/DocumentUploadWizard, Spaarke.SdapClient), made with the operator's own user token from
# DemoBffAuth.ps1. Nothing here writes Dataverse or SharePoint Embedded directly: the BFF owns the storage pointer
# columns (field security lets only its identity write them) and decides the container from the parent record.
#
#   1. PUT  /api/obo/records/{parentEntity}/{parentId}/files/{fileName}   upload the bytes under the row's matter/project
#   2. POST /api/v1/documents/{id}/file  {driveId,itemId}                 attach that file to the row (creator only)
#   3. POST /api/documents/{id}/analyze                                   queue the Document Profile (app-only job)
#   4. POST /api/ai/rag/send-to-index  {documentIds,tenantId}             index the files for search (app-only read)
#   R. DELETE /api/documents/{id}                                         reset: delete the file AND the row
#
# The only HTTP call is inside Invoke-DemoBff. It refuses to write under -WhatIf, even if a caller forgot to ask.

$script:DemoBffSession = $null   # @{ BaseUrl; Token (Get-DemoBffUserToken result) }

function Resolve-DemoBffBaseUrl {
    <#
      https://<host> from an explicit URL, or from the registry row's App Service name (Model 1 stamps use the default
      host). The operator's token is sent to this host, so it must be an App Service default host
      (<name>.azurewebsites.net, with a valid App Service name): a typo or a bad registry value is refused, never sent to.
    #>
    param([string]$BffUrl, [string]$AppServiceName)
    $hostPattern = '^[a-z0-9][a-z0-9-]{0,58}[a-z0-9]\.azurewebsites\.net$'
    if ($BffUrl) {
        $u = $null
        if (-not [uri]::TryCreate($BffUrl, [UriKind]::Absolute, [ref]$u) -or $u.Scheme -ne 'https' -or -not $u.Host) { throw "-BffUrl must be https://<host> (got '$BffUrl')." }
        if ($u.UserInfo -or -not $u.IsDefaultPort) { throw "-BffUrl must be https://<host> with no user name or port (got '$BffUrl')." }
        $h = $u.Host.ToLowerInvariant()
        if ($h -notmatch $hostPattern) { throw "-BffUrl host '$h' is not an App Service default host (<name>.azurewebsites.net); the sign-in token is sent only there." }
        return "https://$h"
    }
    if (-not $AppServiceName) { throw "The registry row names no App Service (sprk_appservicename); pass -BffUrl." }
    $h = "$($AppServiceName.Trim().ToLowerInvariant()).azurewebsites.net"
    if ($h -notmatch $hostPattern) { throw "The registry row's App Service name is not a valid App Service name; pass -BffUrl." }
    return "https://$h"
}

function Format-DemoBffError {
    param($ErrorRecord)
    $status = $null
    try { $status = [int]$ErrorRecord.Exception.Response.StatusCode } catch { $null = $_ }
    $text = $ErrorRecord.Exception.Message
    $codes = @()
    try {
        $p = $ErrorRecord.ErrorDetails.Message | ConvertFrom-Json
        $parts = @($p.title, $p.detail) | Where-Object { $_ }
        if ($parts) { $text = $parts -join ': ' }
        $codes = @($p.errorCode, $p.reasonCode, $p.code) | Where-Object { $_ }
    }
    catch { $null = $_ }
    return [pscustomobject]@{ Status = $status; Message = "HTTP $status $text$(if ($codes) { " [$($codes -join '/')]" })" }
}

function Invoke-DemoBff {
    <#
      One BFF call with the signed-in operator's token. -Body is JSON-serialised; -Bytes is sent raw (an upload).
      Retries 429 (honouring Retry-After: the request was not processed) and, except for a PUT, 503/504. A PUT is an
      upload, which a gateway timeout may have stored anyway: a retry would meet its own file (409), so it is not retried.
      Throws a terminating error whose message is the HTTP status and the problem details, with .Status on the
      exception's Data.
    #>
    param(
        [Parameter(Mandatory)][ValidateSet('GET', 'POST', 'PUT', 'DELETE')][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        $Body,
        [byte[]]$Bytes,
        [string]$ContentType = 'application/json; charset=utf-8'
    )
    if ($Method -ne 'GET' -and $WhatIfPreference) { throw 'Internal error: a BFF write was attempted under -WhatIf.' }
    if (-not $script:DemoBffSession) { throw 'Internal error: no BFF session (sign in first).' }
    if ($script:DemoBffSession.Token.ExpiresOn -lt [DateTimeOffset]::UtcNow.AddMinutes(2)) { throw 'The BFF sign-in has expired; run -Files again (it resumes where it stopped).' }
    $params = @{
        Uri     = "$($script:DemoBffSession.BaseUrl)$Path"
        Method  = $Method
        Headers = @{ Authorization = "Bearer $($script:DemoBffSession.Token.AccessToken)"; Accept = 'application/json' }
    }
    if ($null -ne $Bytes) { $params['Body'] = $Bytes; $params['ContentType'] = $ContentType }
    elseif ($null -ne $Body) { $params['Body'] = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 6 -Compress)); $params['ContentType'] = $ContentType }
    for ($attempt = 1; ; $attempt++) {
        try { return Invoke-RestMethod @params -TimeoutSec 300 }
        catch {
            $e = Format-DemoBffError $_
            $retryable = ($e.Status -eq 429) -or ($e.Status -in 503, 504 -and $Method -ne 'PUT')
            if ($retryable -and $attempt -lt 5) {
                $wait = [math]::Min(60, 5 * $attempt)
                try { $ra = $_.Exception.Response.Headers.RetryAfter.Delta; if ($ra) { $wait = [math]::Min(120, [int]$ra.TotalSeconds + 1) } } catch { $null = $_ }
                Start-Sleep -Seconds $wait
                continue
            }
            $ex = [System.InvalidOperationException]::new($e.Message)
            $ex.Data['Status'] = $e.Status
            throw $ex
        }
    }
}

function Send-DemoDocumentFile {
    <#
      Steps 1 and 2 for one plan item: upload the .docx under the parent record, then attach it to the row. A name that
      already exists in the container means an earlier run uploaded it and never attached it (or something else put it
      there). The run does NOT upload a renamed copy: each re-run would leave one more file that no row points at, and
      a reset cannot find those. It stops for this document and names the file, for the operator to attach or remove.
      An attach that fails also names the uploaded file. Returns the attach response plus UploadedName.
    #>
    param([Parameter(Mandatory)]$Item, [Parameter(Mandatory)][byte[]]$Bytes)
    $docx = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'
    $base = "/api/obo/records/$($Item.ParentEntity)/$($Item.ParentId)/files/$([uri]::EscapeDataString($Item.FileName))"
    try { $drive = Invoke-DemoBff -Method PUT -Path $base -Bytes $Bytes -ContentType $docx }
    catch {
        if ($_.Exception.Data['Status'] -eq 409 -and "$($_.Exception.Message)" -match '(?i)nameAlreadyExists|already exists') {
            throw "A file named '$($Item.FileName)' is already in the $($Item.ParentEntity) record's container but no document points at it (an earlier upload that was never attached). Remove it from the container, or attach it, then run -Files again."
        }
        throw
    }
    $driveId = if ($drive.driveId) { "$($drive.driveId)" } else { "$($drive.parentReference.driveId)" }
    if (-not "$($drive.id)" -or -not $driveId) { throw "The upload answered without a drive and item id (fields: $(@($drive.PSObject.Properties.Name) -join ', '))." }
    try { $attached = Invoke-DemoBff -Method POST -Path "/api/v1/documents/$($Item.DocumentId)/file" -Body @{ driveId = $driveId; itemId = $drive.id } }
    catch { throw "The file was uploaded as '$($drive.name)' (drive item $($drive.id)) but the attach failed: $($_.Exception.Message) Remove that file from the container before running -Files again." }
    # The attach writes only the pointer. The caller writes sprk_filename from the name the file actually got (the one
    # SharePoint Embedded reports), as the Console's create does: the profile and the index read the file type from it.
    $uploadedName = if ("$($drive.name)") { "$($drive.name)" } else { "$($Item.FileName)" }
    if ($null -eq $attached) { $attached = [pscustomobject]@{} }
    $attached | Add-Member -NotePropertyName UploadedName -NotePropertyValue $uploadedName -Force
    return $attached
}

function Request-DemoDocumentProfile {
    <# Step 3: queue the Document Profile (202). The server's idempotency key skips a repeat for the same document. #>
    param([Parameter(Mandatory)][string]$DocumentId)
    return Invoke-DemoBff -Method POST -Path "/api/documents/$DocumentId/analyze"
}

function Request-DemoDocumentIndex {
    <# Step 4: index documents by id (the "Send to Index" route). Returns the per-document results. #>
    param([Parameter(Mandatory)][string[]]$DocumentIds, [Parameter(Mandatory)][string]$TenantId)
    return Invoke-DemoBff -Method POST -Path '/api/ai/rag/send-to-index' -Body @{ documentIds = @($DocumentIds); tenantId = $TenantId }
}

function Invoke-DemoDocumentDelete {
    <# Reset: delete a document that has a file through the BFF, which removes the SharePoint Embedded file and the row. #>
    param([Parameter(Mandatory)][string]$DocumentId)
    return Invoke-DemoBff -Method DELETE -Path "/api/documents/$DocumentId"
}
