<#
.SYNOPSIS
    spaarke-rules-engine-r1 task 407b, uac-r2 pass 1 F1-a: the DEV probe of the create-only write (If-None-Match: *) on sprk_communication.
    Dry run by default (prints what it would do, no network, no token). -Apply runs it and ALWAYS deletes the probe row in a finally block.

.DESCRIPTION
    WRITTEN ONLY; the live run is the coordinator's. It answers three questions the BFF's create-only write depends on
    (DataverseWebApiService.CreateRecordFieldsOnlyAsync, DataverseWebApiService.CreateOnlyIdTakenErrorCode):

      1. PATCH sprk_communications(<new id>) with If-None-Match: *  -> expect 204 and a created row.
      2. PATCH the same id again with If-None-Match: *               -> expect 412; record the Dataverse error code and message.
      3. Read the row's createdby and compare it with WhoAmI on this connection, and (when -SdkWhoAmIUserId is given) with WhoAmI on the
         BFF's SDK connection (K3: the handler's "is it ours" check compares createdby with the SDK identity).
      4. DELETE the probe row (in a finally block; only a row this run created).

    Identity: the CURRENT Azure CLI identity (az account get-access-token). To probe what the BFF does, sign in first as the BFF's own
    app registration (az login --service-principal ...; the operator's step, so this script holds no secret). WhoAmI tells which identity
    ran it, and the output prints it. The probe row is an unfiled Draft communication named "407b create-only probe <id>"; nothing sends
    a row by its status.

    Output: one line per step, then a summary. The access token is never printed. Exit 0 = every expectation met; 1 = an expectation
    failed or a call faulted (the row is still deleted); 2 = bad arguments.

.PARAMETER EnvironmentUrl
    The Dataverse environment, e.g. https://spaarkedev1.crm.dynamics.com (https, no path).

.PARAMETER Apply
    Run the probe. Without it, the plan is printed and nothing is called.

.PARAMETER SdkWhoAmIUserId
    Optional: the systemuserid WhoAmI returns on the BFF's SDK connection (IGenericEntityService.GetCurrentIdentityIdAsync), to compare
    with the row's createdby.

.EXAMPLE
    pwsh scripts/Probe-CreateOnlyCommunication.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
    pwsh scripts/Probe-CreateOnlyCommunication.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply -SdkWhoAmIUserId <guid>
#>
[CmdletBinding()]
param(
    [string]$EnvironmentUrl,
    [switch]$Apply,
    [string]$SdkWhoAmIUserId
)

Set-StrictMode -Version Latest

$script:ProbeTable = 'sprk_communications'
$script:ProbeNamePrefix = '407b create-only probe'

function Test-ProbeEnvironmentUrl {
    <# An absolute https URL with no path, query or fragment; returns the trimmed base or $null. #>
    param([string]$Url)
    $uri = $null
    if (-not [Uri]::TryCreate("$Url".Trim().TrimEnd('/'), [UriKind]::Absolute, [ref]$uri)) { return $null }
    if ($uri.Scheme -ne 'https' -or $uri.AbsolutePath -ne '/' -or $uri.Query -or $uri.Fragment) { return $null }
    return $uri.GetLeftPart([UriPartial]::Authority)
}

function Get-ProbePlan {
    <# The four steps, as text, for the dry run and the -Apply header. #>
    param([string]$BaseUrl, [Guid]$ProbeId)
    $row = "$BaseUrl/api/data/v9.2/$script:ProbeTable($ProbeId)"
    @(
        "Step 1: PATCH $row  If-None-Match: *  body {sprk_name='$script:ProbeNamePrefix $ProbeId', statuscode=1 (Draft)}  -> expect 204 (created)",
        "Step 2: PATCH $row  If-None-Match: *  (same body)  -> expect 412; record error.code and error.message",
        "Step 3: GET $($row)?`$select=_createdby_value  and  GET $BaseUrl/api/data/v9.2/WhoAmI  -> compare createdby with WhoAmI UserId (and -SdkWhoAmIUserId)",
        "Step 4 (finally): DELETE $row  -> only when step 1 created it"
    )
}

function Invoke-ProbeAz {
    <# The one Azure CLI call: a token for -Resource. #>
    param([Parameter(Mandatory)][string]$Resource)
    $out = & az account get-access-token --resource $Resource --query accessToken -o tsv 2>$null
    if ($LASTEXITCODE -ne 0 -or -not "$out".Trim()) { throw "az account get-access-token failed for $Resource (sign in first)." }
    return "$out".Trim()
}

function Invoke-ProbeDv {
    <# One Dataverse Web API call. Returns @{ Status; Json; ErrorCode; ErrorMessage } and does not throw on a non-2xx answer. #>
    param(
        [Parameter(Mandatory)][ValidateSet('GET', 'PATCH', 'DELETE')][string]$Method,
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$Token,
        $Body,
        [switch]$IfNoneMatchAny
    )
    $headers = @{ Authorization = "Bearer $Token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
    if ($IfNoneMatchAny) { $headers['If-None-Match'] = '*' }
    $params = @{ Method = $Method; Uri = $Url; Headers = $headers; SkipHttpErrorCheck = $true; TimeoutSec = 60 }
    if ($null -ne $Body) { $params['Body'] = ($Body | ConvertTo-Json -Compress); $params['ContentType'] = 'application/json; charset=utf-8' }
    $response = Invoke-WebRequest @params
    $json = $null
    if ($response.Content) { try { $json = $response.Content | ConvertFrom-Json } catch { $json = $null } }
    $code = $null; $message = $null
    if ($json -and ($json.PSObject.Properties.Name -contains 'error')) { $code = $json.error.code; $message = $json.error.message }
    return [pscustomobject]@{ Status = [int]$response.StatusCode; Json = $json; ErrorCode = $code; ErrorMessage = $message }
}

function Invoke-CreateOnlyProbe {
    param([string]$EnvironmentUrl, [switch]$Apply, [string]$SdkWhoAmIUserId)

    $base = Test-ProbeEnvironmentUrl $EnvironmentUrl
    if (-not $base) { Write-Host "Refused: -EnvironmentUrl must be an absolute https URL with no path (got '$EnvironmentUrl')."; return 2 }
    $sdkUser = [Guid]::Empty
    if ($SdkWhoAmIUserId -and -not [Guid]::TryParse($SdkWhoAmIUserId, [ref]$sdkUser)) {
        Write-Host "Refused: -SdkWhoAmIUserId must be a Guid (got '$SdkWhoAmIUserId')."; return 2
    }

    $probeId = [Guid]::NewGuid()
    $plan = Get-ProbePlan -BaseUrl $base -ProbeId $probeId
    if (-not $Apply) {
        Write-Host "DRY RUN (no call made, no token requested). Re-run with -Apply to probe $base as the current az identity."
        foreach ($line in $plan) { Write-Host $line }
        return 0
    }

    Write-Host "APPLY: probing $base with probe id $probeId"
    $row = "$base/api/data/v9.2/$script:ProbeTable($probeId)"
    $body = @{ sprk_name = "$script:ProbeNamePrefix $probeId"; statuscode = 1 }
    $created = $false
    $ok = $true
    $token = $null
    try {
        $token = Invoke-ProbeAz -Resource $base
        $who = Invoke-ProbeDv -Method GET -Url "$base/api/data/v9.2/WhoAmI" -Token $token
        $webApiUser = if ($who.Status -eq 200) { "$($who.Json.UserId)" } else { $null }
        Write-Host "WhoAmI (this connection): status $($who.Status), UserId $webApiUser"

        $first = Invoke-ProbeDv -Method PATCH -Url $row -Token $token -Body $body -IfNoneMatchAny
        $created = $first.Status -in 200, 201, 204
        Write-Host "Step 1: PATCH If-None-Match:* on a new id -> $($first.Status) (expect 204)$(if (-not $created) { "; error $($first.ErrorCode): $($first.ErrorMessage)" })"
        if ($first.Status -ne 204) { $ok = $false }
        if (-not $created) { return 1 }

        $second = Invoke-ProbeDv -Method PATCH -Url $row -Token $token -Body $body -IfNoneMatchAny
        Write-Host "Step 2: PATCH If-None-Match:* again -> $($second.Status) (expect 412); error.code $($second.ErrorCode); error.message $($second.ErrorMessage)"
        if ($second.Status -ne 412) { $ok = $false }

        $read = Invoke-ProbeDv -Method GET -Url "$($row)?`$select=_createdby_value" -Token $token
        $createdBy = if ($read.Status -eq 200) { "$($read.Json._createdby_value)" } else { $null }
        $sameAsWebApi = $createdBy -and $webApiUser -and ($createdBy -eq $webApiUser)
        Write-Host "Step 3: createdby $createdBy; equals WhoAmI (this connection): $sameAsWebApi"
        if (-not $sameAsWebApi) { $ok = $false }
        if ($sdkUser -ne [Guid]::Empty) {
            $sameAsSdk = $createdBy -and ($createdBy -eq $sdkUser.ToString())
            Write-Host "Step 3: createdby equals -SdkWhoAmIUserId ($sdkUser): $sameAsSdk"
            if (-not $sameAsSdk) { $ok = $false }
        }
        else {
            Write-Host "Step 3: -SdkWhoAmIUserId not given; the SDK comparison (K3) is not made."
        }
    }
    catch {
        $message = "$($_.Exception.Message)"
        if ($token) { $message = $message.Replace($token, '<token>') }
        Write-Host "Faulted: $message"
        $ok = $false
    }
    finally {
        if ($created) {
            try {
                $gone = Invoke-ProbeDv -Method DELETE -Url $row -Token $token
                Write-Host "Step 4: DELETE the probe row -> $($gone.Status) (expect 204)"
                if ($gone.Status -ne 204) { $ok = $false; Write-Host "WARNING: delete $row by hand." }
            }
            catch { $ok = $false; Write-Host "WARNING: the probe row was NOT deleted; delete $row by hand." }
        }
        else {
            Write-Host "Step 4: nothing to delete (step 1 created no row)."
        }
    }

    Write-Host "Result: $(if ($ok) { 'every expectation met' } else { 'an expectation failed' })"
    return $(if ($ok) { 0 } else { 1 })
}

if ($MyInvocation.InvocationName -eq '.') { return }   # dot-sourced: functions only

exit (Invoke-CreateOnlyProbe -EnvironmentUrl $EnvironmentUrl -Apply:$Apply -SdkWhoAmIUserId $SdkWhoAmIUserId)
