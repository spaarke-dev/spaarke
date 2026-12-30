<#
.SYNOPSIS
    Rules Engine R1 DEV smoke test - creates the five synthetic Actions, queues one rules.evaluate job per Action, waits for the runs,
    and reports run status, diagnostics and the engine Tasks. -Cleanup deletes exactly the smoke rows. -WhatIf prints the plan only.

.DESCRIPTION
    WRITTEN ONLY IN THE DEV RELEASE-IMPORT / SMOKE PREPARATION; NEVER RUN BY IT. Every live step needs the owner's go.

    What it exercises: the BFF's rules.evaluate job handler (EvaluateActionJobHandler) with the DEV-only synthetic IP portfolio
    (notes/dev-synthetic-portfolio.md, "Smoke-test Actions"), against the applied release 2027.Q1-full-draft.

    Nothing in the BFF enqueues rules.evaluate yet, and no admin route accepts an arbitrary job type (/api/admin/jobs/{id}/trigger only
    runs registered IScheduledJob classes), so this script does what scripts/ebilling/Invoke-EbillingInvoiceReindexSweep.ps1 does: it
    sends the job to the BFF's Service Bus queue with the OPERATOR'S OWN az identity (Azure Service Bus Data Sender on the namespace;
    the operator holds it, checked read-only 2026-12-09). The message is the exact JobContract envelope of
    EvaluateActionJobHandler.CreateJob. No BFF endpoint is added or needed.

    Modes (choose one; none = -WhatIf):
      -WhatIf    No network at all, no token. Prints the five Actions, the job envelope and what -Run / -Cleanup would do.
      -Status    Read-only: finds the smoke Actions, their run rows and engine Tasks, and prints them (this is what -Cleanup would delete).
      -Run       Creates the Actions that do not exist yet (name SMOKE SYNTHETIC-..., type code and base date from the notes' table),
                 queues one job per Action (skipped when its run is already Completed), polls until every run is final or -TimeoutSeconds
                 passes, then prints per Action: run status, the run's status, fact source, diagnostics kinds and the Tasks planned
                 against the rule that must plan one. Exit 0 = every row passed, 1 = a row failed, 3 = still waiting at the timeout.
      -Cleanup   Deletes exactly the smoke rows, in this order: the engine Tasks filed under each smoke Action (sprk_regardingevent, only
                 rows the engine made: sprk_source 5 and a rule key), the run rows of those Actions (sprk_processingjob, job type 9, whose
                 payload names the Action), then the Actions themselves. An Action is a smoke Action only when its name AND its type code
                 are exactly one row of the table. Anything else under an Action (a person's Task) stops the cleanup for that Action.

    A smoke row passes when: the run row is Completed, the run's own status is Completed or CompletedWithDiagnostics, its factSource is
    Synthetic, its diagnostics include rules.facts.synthetic, and every rule the table names planned at least one Task.

    Identities: Dataverse is read and written as the operator (az token for the environment URL); the job is sent as the operator. The
    BFF then runs the evaluation as itself. Tokens live in memory only and are never printed.

    Scope: DEV only. Any other -DataverseUrl is refused.

.PARAMETER DataverseUrl
    The environment. Only https://spaarkedev1.crm.dynamics.com is accepted. Defaults to $env:DATAVERSE_URL, else that.

.PARAMETER ServiceBusNamespace
    Default spaarke-servicebus-dev (the BFF's ServiceBus__FullyQualifiedNamespace on spaarke-bff-dev).

.PARAMETER QueueName
    Default sdap-jobs (the BFF's ServiceBus__QueueName).

.PARAMETER PassKey
    The evaluation's pass key (1 to 48 of letters, digits and _ . : -). Default smoke. A new value forces a fresh run for Actions that
    already have a Completed one.

.PARAMETER AsOfDate
    The run's as-of date, yyyy-MM-dd. Default 2026-12-09, the date SyntheticPortfolioSmokeTests evaluates the same rows at.

.PARAMETER TimeoutSeconds
    How long -Run waits for the runs. Default 300. A failing job is retried by the BFF after 1, 2, 4 and 8 minutes, so raise it to see those.

.EXAMPLE
    pwsh scripts/rules/Invoke-RulesSmokeTest.ps1 -WhatIf
    pwsh scripts/rules/Invoke-RulesSmokeTest.ps1 -Status
    pwsh scripts/rules/Invoke-RulesSmokeTest.ps1 -Run
    pwsh scripts/rules/Invoke-RulesSmokeTest.ps1 -Cleanup

.NOTES
    Tests: tests/scripts/Invoke-RulesSmokeTest.Tests.ps1 (Pester 5; Dataverse, Service Bus and az are replaced).
    Removal: this script and its rows go with the synthetic portfolio (notes/dev-synthetic-portfolio.md, "Removal", step 3).
    Exit codes: 0 pass / done, 1 a failure or refusal, 3 timeout.
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$DataverseUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$ServiceBusNamespace = 'spaarke-servicebus-dev',
    [string]$QueueName = 'sdap-jobs',
    [string]$PassKey = 'smoke',
    [string]$AsOfDate = '2026-12-09',
    [int]$TimeoutSeconds = 300,
    [int]$PollSeconds = 10,
    [switch]$Status,
    [switch]$Run,
    [switch]$Cleanup
)

$ErrorActionPreference = 'Stop'

$script:DevDataverseUrl = 'https://spaarkedev1.crm.dynamics.com'
$script:JobType = 'rules.evaluate'                 # EvaluateActionJobHandler.JobTypeName
$script:MaxAttempts = 5                            # JobContract.MaxDeliveryCount
$script:RunJobTypeValue = 9                        # ProcessingJobType.RulesEvaluation
$script:EngineSourceValue = 5                      # EngineEventColumns.EngineSourceValue
$script:SyntheticDiagnostic = 'rules.facts.synthetic'
$script:StatusCompleted = 2; $script:StatusFailed = 3; $script:StatusCancelled = 4

# ── The table (notes/dev-synthetic-portfolio.md, "Smoke-test Actions"; mirrored by SyntheticPortfolioSmokeTests) ─────────────────

function Get-SmokeSpecs {
    return @(
        [pscustomobject]@{ Name = 'SMOKE SYNTHETIC-US-PAT-0001 filing'; RightId = '5e7e71c0-0000-4000-8000-000000000101'; TypeCode = 'ASSET.FILING.RECORDED'; BaseDate = '2026-03-02'; ExpectRules = @('US-PAT-IDS-FILING', 'US-PAT-PRIORITY-CLAIM') }
        [pscustomobject]@{ Name = 'SMOKE SYNTHETIC-US-TM-0001 office action'; RightId = '5e7e71c0-0000-4000-8000-000000000102'; TypeCode = 'US.TM.OA.ISSUED'; BaseDate = '2026-05-04'; ExpectRules = @('US-TM-OA-RESPONSE') }
        [pscustomobject]@{ Name = 'SMOKE SYNTHETIC-US-TM-0001 published'; RightId = '5e7e71c0-0000-4000-8000-000000000102'; TypeCode = 'US.TM.PUBLISHED'; BaseDate = '2026-08-11'; ExpectRules = @('US-TM-OPPOSITION-PERIOD') }
        [pscustomobject]@{ Name = 'SMOKE SYNTHETIC-EP-PAT-0001 publication'; RightId = '5e7e71c0-0000-4000-8000-000000000103'; TypeCode = 'ASSET.PUBLICATION.RECORDED'; BaseDate = '2026-12-03'; ExpectRules = @('EP-PAT-L1403') }
        [pscustomobject]@{ Name = 'SMOKE SYNTHETIC-EP-PAT-0001 examination report'; RightId = '5e7e71c0-0000-4000-8000-000000000103'; TypeCode = 'EP.PAT.EXAM.ART94_3.P2M.RECEIVED'; BaseDate = '2026-12-01'; ExpectRules = @('EP-PAT-ART94-3-P2M') }
    )
}

# ── Pure helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

function Get-SmokeRunId {
    <# RunRecorder.RunIdFor: a name-based Guid (version 5 layout) over "rules-run|<action N>|<right N>|<pass key>". #>
    param([Parameter(Mandatory)][guid]$ActionId, [Parameter(Mandatory)][guid]$RightId, [Parameter(Mandatory)][string]$PassKey)
    $text = "rules-run|$($ActionId.ToString('N'))|$($RightId.ToString('N'))|$PassKey"
    $hash = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($text))
    $bytes = [byte[]]$hash[0..15]
    $bytes[7] = ($bytes[7] -band 0x0F) -bor 0x50
    $bytes[8] = ($bytes[8] -band 0x3F) -bor 0x80
    return [guid]::new($bytes)
}

function New-SmokeJobMessage {
    <#
      The Service Bus message of EvaluateActionJobHandler.CreateJob as JobSubmissionService sends it: the JobContract in camelCase
      (jobId, jobType, subjectId, correlationId, idempotencyKey, attempt, maxAttempts, payload, createdAt), the payload as the handler's
      Web serializer writes EvaluateActionPayload (camelCase), MessageId = the idempotency key, Subject = the job type, and the
      JobType / Attempt / CreatedAt application properties.
    #>
    param(
        [Parameter(Mandatory)][guid]$ActionId, [Parameter(Mandatory)][guid]$RightId, [Parameter(Mandatory)][string]$PassKey,
        [string]$AsOfDate, [Parameter(Mandatory)][string]$CorrelationId, [guid]$JobId = [guid]::NewGuid(), [datetimeoffset]$CreatedAt = [datetimeoffset]::UtcNow
    )
    if ($PassKey -notmatch '^[A-Za-z0-9_.:-]{1,48}$') { throw "-PassKey must be 1 to 48 of letters, digits and _ . : - (got '$PassKey')." }
    $payload = [ordered]@{ actionEventId = $ActionId.ToString('D'); rightId = $RightId.ToString('D'); passKey = $PassKey }
    if ($AsOfDate) { $payload['asOfDate'] = $AsOfDate }
    $runId = Get-SmokeRunId $ActionId $RightId $PassKey
    $key = "rules-run-$($runId.ToString('N'))"
    $created = $CreatedAt.ToString('o')
    $body = [ordered]@{
        jobId          = $JobId.ToString('D')
        jobType        = $script:JobType
        subjectId      = $ActionId.ToString('D')
        correlationId  = $CorrelationId
        idempotencyKey = $key
        attempt        = 1
        maxAttempts    = $script:MaxAttempts
        payload        = $payload
        createdAt      = $created
    }
    return [pscustomobject]@{
        RunId            = $runId
        Body             = ($body | ConvertTo-Json -Compress -Depth 5)
        BrokerProperties = ([ordered]@{ MessageId = $key; CorrelationId = $CorrelationId; Label = $script:JobType } | ConvertTo-Json -Compress)
        Properties       = [ordered]@{ JobType = $script:JobType; Attempt = '1'; CreatedAt = $created }
    }
}

function Test-SmokeInputs {
    param([string]$DataverseUrl, [string]$PassKey, [string]$AsOfDate)
    if ($DataverseUrl.TrimEnd('/') -ne $script:DevDataverseUrl) { throw "Only DEV ($script:DevDataverseUrl) is accepted; the synthetic portfolio is a development switch and these rows must never exist elsewhere." }
    if ($PassKey -notmatch '^[A-Za-z0-9_.:-]{1,48}$') { throw "-PassKey must be 1 to 48 of letters, digits and _ . : - (got '$PassKey')." }
    $d = [datetime]::MinValue
    if ($AsOfDate -notmatch '^\d{4}-\d{2}-\d{2}$' -or -not [datetime]::TryParseExact($AsOfDate, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$d)) { throw "-AsOfDate must be a real date as yyyy-MM-dd (got '$AsOfDate')." }
}

function ConvertTo-ODataText { param([string]$Text) return $Text.Replace("'", "''") }

function Read-SmokeRunResult {
    <# The run's sprk_result JSON: status, factSource, diagnostics kinds, execution state, error code. Null when it is not JSON. #>
    param([string]$Json)
    if ([string]::IsNullOrWhiteSpace($Json)) { return $null }
    try { $r = $Json | ConvertFrom-Json } catch { return $null }
    return [pscustomobject]@{
        Status      = "$($r.status)"
        FactSource  = "$($r.factSource)"
        ReleaseId   = "$($r.releaseId)"
        Diagnostics = @($r.diagnostics | Where-Object { $_ } | ForEach-Object { "$($_.kind)" } | Select-Object -Unique)
        Execution   = if ($r.execution) { "$($r.execution.state)" } else { '' }
        ErrorCode   = "$($r.errorCode)"
    }
}

function Get-SmokeVerdict {
    <# Pure: the verdict of one row from what was read. Returns @{ Passed; Reasons } (Reasons is empty on a pass). #>
    param([Parameter(Mandatory)]$Spec, $Run, $Result, [object[]]$Tasks)
    $reasons = [System.Collections.Generic.List[string]]::new()
    if (-not $Run) { $reasons.Add('no run row') }
    else {
        if ($Run.Status -ne $script:StatusCompleted) { $reasons.Add("run row status $($Run.Status) (expected 2 Completed)") }
        if (-not $Result) { $reasons.Add('the run has no readable result') }
        else {
            if ($Result.Status -notin 'Completed', 'CompletedWithDiagnostics') { $reasons.Add("run status $($Result.Status)$(if ($Result.ErrorCode) { " ($($Result.ErrorCode))" })") }
            if ($Result.FactSource -ne 'Synthetic') { $reasons.Add("factSource '$($Result.FactSource)' (expected Synthetic)") }
            if ($Result.Diagnostics -notcontains $script:SyntheticDiagnostic) { $reasons.Add("diagnostic $script:SyntheticDiagnostic is missing") }
        }
    }
    foreach ($rule in $Spec.ExpectRules) {
        $hit = @($Tasks | Where-Object { $_ -and "$($_.sprk_rulekey)".IndexOf($rule, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 })
        if ($hit.Count -eq 0) { $reasons.Add("no Task planned by rule $rule") }
    }
    return [pscustomobject]@{ Passed = ($reasons.Count -eq 0); Reasons = @($reasons) }
}

function Remove-SmokeSecret {
    param([string]$Text, [string[]]$Secrets)
    $clean = "$Text"
    foreach ($s in $Secrets) { if ($s) { $clean = $clean.Replace($s, '[token removed]') } }
    return [regex]::Replace($clean, '(?i)(bearer\s+)[A-Za-z0-9._~+/=-]{20,}', '${1}[removed]')
}

# ── The three network seams (tests replace all three, and az) ──────────────────────────────────────────────────────────────────

function Invoke-SmokeAz {
    <# The one call of the Azure CLI: a token for -Resource. #>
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

function Invoke-SmokeDv {
    <# One Dataverse Web API call as the operator. Returns @{ Status; Json } and does not throw on a non-2xx answer. -Path is relative to /api/data/v9.2/. #>
    param(
        [Parameter(Mandatory)][ValidateSet('GET', 'POST', 'DELETE')][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Token,
        $Body,
        [string]$Prefer
    )
    $headers = @{ Authorization = "Bearer $Token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
    if ($Prefer) { $headers['Prefer'] = $Prefer }
    $params = @{ Method = $Method; Uri = "$script:DevDataverseUrl/api/data/v9.2/$Path"; Headers = $headers; SkipHttpErrorCheck = $true; TimeoutSec = 60 }
    if ($null -ne $Body) { $params['Body'] = ($Body | ConvertTo-Json -Depth 5 -Compress); $params['ContentType'] = 'application/json; charset=utf-8' }
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try { $r = Invoke-WebRequest @params }
        catch { throw "Dataverse could not be reached ($($_.Exception.GetType().Name)): $(Remove-SmokeSecret $_.Exception.Message @($Token))" }
        if (([int]$r.StatusCode -in 429, 503) -and $attempt -lt 3) { Start-Sleep -Seconds ([Math]::Min(30, 5 * $attempt)); continue }
        $json = $null
        if ($r.Content) { try { $json = $r.Content | ConvertFrom-Json -Depth 20 } catch { $json = $null } }
        return [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $json }
    }
}

function Send-SmokeQueueMessage {
    <# One Service Bus REST send (POST <queue>/messages) as the operator. Returns the status code; does not throw on a refusal. #>
    param([Parameter(Mandatory)][string]$Uri, [Parameter(Mandatory)][string]$Token, [Parameter(Mandatory)]$Message)
    $headers = @{ Authorization = "Bearer $Token"; BrokerProperties = $Message.BrokerProperties }
    foreach ($p in $Message.Properties.GetEnumerator()) { $headers[$p.Key] = $p.Value }
    $r = Invoke-WebRequest -Method Post -Uri $Uri -Headers $headers -ContentType 'application/json' -Body $Message.Body -SkipHttpErrorCheck -TimeoutSec 60
    return [int]$r.StatusCode
}

function Wait-Smoke { param([int]$Seconds) Start-Sleep -Seconds $Seconds }

function Get-SmokeToken {
    param([Parameter(Mandatory)][string]$Resource)
    $r = Invoke-SmokeAz -Resource $Resource
    if ($r.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($r.Token)) {
        $why = (Remove-SmokeSecret $r.Error @()).Trim()
        if ($why.Length -gt 300) { $why = $why.Substring(0, 300) + '...' }
        throw "No token for $Resource (az exit $($r.ExitCode)): $why Run ``az login`` as the operator and retry."
    }
    return $r.Token
}

# ── Dataverse reads and writes of the smoke rows ───────────────────────────────────────────────────────────────────────────────

function Find-SmokeAction {
    <# The one Action row of a spec (by exact name AND exact type code), or $null. Two matches is a refusal. #>
    param($Spec, [string]$Token)
    $filter = "sprk_eventname eq '$(ConvertTo-ODataText $Spec.Name)' and sprk_eventtypecode eq '$(ConvertTo-ODataText $Spec.TypeCode)'"
    $r = Invoke-SmokeDv -Method GET -Token $Token -Path ("sprk_events?`$select=sprk_eventid,sprk_eventname,sprk_eventtypecode,sprk_basedate,statecode&`$filter=" + [uri]::EscapeDataString($filter))
    if ($r.Status -ne 200) { throw "Reading the Action '$($Spec.Name)' failed (HTTP $($r.Status))." }
    $rows = @($r.Json.value)
    if ($rows.Count -gt 1) { throw "Found $($rows.Count) Actions named '$($Spec.Name)'; refusing to guess. Remove the extras by hand." }
    return $rows | Select-Object -First 1
}

function New-SmokeAction {
    param($Spec, [string]$Token)
    $body = [ordered]@{ sprk_eventname = $Spec.Name; sprk_eventtypecode = $Spec.TypeCode; sprk_basedate = $Spec.BaseDate }
    $r = Invoke-SmokeDv -Method POST -Token $Token -Path 'sprk_events?$select=sprk_eventid' -Body $body -Prefer 'return=representation'
    if ($r.Status -notin 200, 201 -or -not $r.Json.sprk_eventid) {
        $msg = if ($r.Json.error.message) { $r.Json.error.message } else { '' }
        throw "Creating the Action '$($Spec.Name)' failed (HTTP $($r.Status)). $msg"
    }
    return [guid]$r.Json.sprk_eventid
}

function Get-SmokeRunRow {
    <# The run row by its deterministic id, or $null. #>
    param([guid]$RunId, [string]$Token)
    $r = Invoke-SmokeDv -Method GET -Token $Token -Path "sprk_processingjobs($($RunId.ToString('D')))?`$select=sprk_processingjobid,sprk_status,sprk_jobtype,sprk_result,sprk_errorcode"
    if ($r.Status -eq 404) { return $null }
    if ($r.Status -ne 200) { throw "Reading the run $RunId failed (HTTP $($r.Status))." }
    return [pscustomobject]@{ Id = [guid]$r.Json.sprk_processingjobid; Status = [int]$r.Json.sprk_status; Result = "$($r.Json.sprk_result)"; ErrorCode = "$($r.Json.sprk_errorcode)" }
}

function Get-SmokeRunRowsOfActions {
    <# Every rules run row (job type 9) whose payload names one of the Actions - whatever its pass key. Paged, capped at 20 pages. #>
    param([guid[]]$ActionIds, [string]$Token)
    $found = [System.Collections.Generic.List[object]]::new()
    $path = "sprk_processingjobs?`$select=sprk_processingjobid,sprk_status,sprk_payload,sprk_result&`$filter=sprk_jobtype eq $script:RunJobTypeValue"
    $set = @($ActionIds | ForEach-Object { $_.ToString('D') })
    for ($page = 0; $path -and $page -lt 20; $page++) {
        $r = Invoke-SmokeDv -Method GET -Token $Token -Path $path -Prefer 'odata.maxpagesize=500'
        if ($r.Status -ne 200) { throw "Reading the run rows failed (HTTP $($r.Status))." }
        foreach ($row in @($r.Json.value)) {
            $actionId = $null
            try { $actionId = ("$($row.sprk_payload)" | ConvertFrom-Json).actionEventId } catch { $actionId = $null }
            if ($actionId -and ($set -contains "$actionId".ToLowerInvariant())) {
                $found.Add([pscustomobject]@{ Id = [guid]$row.sprk_processingjobid; Status = [int]$row.sprk_status; ActionId = [guid]$actionId; Result = "$($row.sprk_result)" })
            }
        }
        $next = $r.Json.'@odata.nextLink'
        $path = if ($next) { $next.Substring($next.IndexOf('/api/data/v9.2/') + '/api/data/v9.2/'.Length) } else { $null }
    }
    return , @($found)
}

function Get-SmokeChildren {
    <# Every sprk_event filed under the Action (sprk_regardingevent). #>
    param([guid]$ActionId, [string]$Token)
    $filter = "_sprk_regardingevent_value eq $($ActionId.ToString('D'))"
    $r = Invoke-SmokeDv -Method GET -Token $Token -Path ("sprk_events?`$select=sprk_eventid,sprk_eventname,sprk_eventtypecode,sprk_duedate,sprk_finalduedate,sprk_rulekey,sprk_source&`$filter=" + [uri]::EscapeDataString($filter))
    if ($r.Status -ne 200) { throw "Reading the Tasks under Action $ActionId failed (HTTP $($r.Status))." }
    return , @($r.Json.value)
}

function Remove-SmokeRow {
    param([string]$EntitySet, [guid]$Id, [string]$Token)
    $r = Invoke-SmokeDv -Method DELETE -Token $Token -Path "$EntitySet($($Id.ToString('D')))"
    if ($r.Status -notin 204, 404) { throw "Deleting $EntitySet($Id) failed (HTTP $($r.Status))." }
    return ($r.Status -eq 204)
}

# ── Modes ──────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

function Write-SmokePlan {
    param([string]$ServiceBusNamespace, [string]$QueueName, [string]$PassKey, [string]$AsOfDate, [int]$TimeoutSeconds)
    Write-Host "WhatIf: no network, no token. Environment $script:DevDataverseUrl; queue $ServiceBusNamespace/$QueueName; pass key '$PassKey'; as-of $AsOfDate."
    Write-Host '-Run would, per Action (create it when no Action with that exact name and type code exists):'
    foreach ($s in Get-SmokeSpecs) {
        Write-Host ("  create  sprk_event  sprk_eventname='{0}'  sprk_eventtypecode={1}  sprk_basedate={2}   (rule(s) that must plan a Task: {3})" -f $s.Name, $s.TypeCode, $s.BaseDate, ($s.ExpectRules -join ', '))
    }
    $first = (Get-SmokeSpecs)[0]
    $example = New-SmokeJobMessage -ActionId ([guid]'00000000-0000-0000-0000-00000000aaaa') -RightId ([guid]$first.RightId) -PassKey $PassKey -AsOfDate $AsOfDate -CorrelationId 'rules-smoke-example' -JobId ([guid]'00000000-0000-0000-0000-00000000bbbb') -CreatedAt ([datetimeoffset]'2026-12-09T00:00:00Z')
    Write-Host "  enqueue one rules.evaluate job per Action to $ServiceBusNamespace/$QueueName (POST https://$ServiceBusNamespace.servicebus.windows.net/$QueueName/messages), e.g. (Action id is a placeholder):"
    Write-Host "    BrokerProperties: $($example.BrokerProperties)"
    Write-Host "    body: $($example.Body)"
    Write-Host "  poll each run row (sprk_processingjob, job type 9; id derived from Action, right, pass key) and the Tasks under the Action, up to $TimeoutSeconds s; print status, diagnostics and Tasks."
    Write-Host '-Cleanup would delete, per smoke Action (name and type code exactly as above): its engine Tasks (sprk_source 5 with a rule key), its run rows (job type 9 whose payload names it), then the Action. Nothing else.'
    Write-Host 'Choose -Status (read-only), -Run or -Cleanup to act.'
}

function Find-AllSmokeActions {
    param([string]$Token)
    $rows = [System.Collections.Generic.List[object]]::new()
    foreach ($spec in Get-SmokeSpecs) {
        $a = Find-SmokeAction $spec $Token
        $rows.Add([pscustomobject]@{ Spec = $spec; Action = $a; ActionId = if ($a) { [guid]$a.sprk_eventid } else { $null } })
    }
    return , @($rows)
}

function Invoke-SmokeStatus {
    param([string]$DvToken, [string]$PassKey)
    $rows = Find-AllSmokeActions $DvToken
    $ids = @($rows | Where-Object { $_.ActionId } | ForEach-Object { $_.ActionId })
    $runs = if ($ids.Count) { Get-SmokeRunRowsOfActions $ids $DvToken } else { @() }
    foreach ($r in $rows) {
        if (-not $r.ActionId) { Write-Host ("{0,-48} no Action" -f $r.Spec.Name); continue }
        $myRuns = @($runs | Where-Object { $_.ActionId -eq $r.ActionId })
        $tasks = Get-SmokeChildren $r.ActionId $DvToken
        Write-Host ("{0,-48} Action {1}; run rows {2}; children {3} ({4} engine)" -f $r.Spec.Name, $r.ActionId, $myRuns.Count, $tasks.Count, @($tasks | Where-Object { $_.sprk_source -eq $script:EngineSourceValue }).Count)
    }
    return 0
}

function Invoke-SmokeRun {
    param([string]$DvToken, [string]$SbToken, [string]$ServiceBusNamespace, [string]$QueueName, [string]$PassKey, [string]$AsOfDate, [int]$TimeoutSeconds, [int]$PollSeconds)
    $queueUri = "https://$ServiceBusNamespace.servicebus.windows.net/$QueueName/messages"
    $correlation = "rules-smoke-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
    $rows = [System.Collections.Generic.List[object]]::new()

    # 1. Actions: reuse an exact match, else create.
    foreach ($spec in Get-SmokeSpecs) {
        $existing = Find-SmokeAction $spec $DvToken
        if ($existing) { $id = [guid]$existing.sprk_eventid; Write-Host "Action exists   : $($spec.Name) ($id)" }
        else { $id = New-SmokeAction $spec $DvToken; Write-Host "Action created  : $($spec.Name) ($id)" }
        $rows.Add([pscustomobject]@{ Spec = $spec; ActionId = $id; RunId = (Get-SmokeRunId $id ([guid]$spec.RightId) $PassKey); Sent = $false; Final = $false; Run = $null; Result = $null; Tasks = @() })
    }

    # 2. One job per Action, unless its run is already Completed.
    $first = $true
    foreach ($row in $rows) {
        $run = Get-SmokeRunRow $row.RunId $DvToken
        if ($run -and $run.Status -eq $script:StatusCompleted) { Write-Host "Not re-sent     : $($row.Spec.Name) (run $($row.RunId) is already Completed; use a new -PassKey to evaluate again)"; continue }
        $message = New-SmokeJobMessage -ActionId $row.ActionId -RightId ([guid]$row.Spec.RightId) -PassKey $PassKey -AsOfDate $AsOfDate -CorrelationId $correlation
        $code = Send-SmokeQueueMessage -Uri $queueUri -Token $SbToken -Message $message
        if ($code -notin 200, 201) {
            if ($first -and $code -in 401, 403) { throw "The first send was refused (HTTP $code): the signed-in identity needs 'Azure Service Bus Data Sender' on $ServiceBusNamespace. Nothing was sent." }
            throw "Queueing the job for '$($row.Spec.Name)' failed (HTTP $code)."
        }
        $first = $false
        $row.Sent = $true
        Write-Host "Queued          : $($row.Spec.Name) -> run $($row.RunId)"
    }

    # 3. Poll until every run is final or the time is up.
    $deadline = [datetime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        foreach ($row in $rows | Where-Object { -not $_.Final }) {
            $row.Run = Get-SmokeRunRow $row.RunId $DvToken
            if ($row.Run -and $row.Run.Status -in $script:StatusCompleted, $script:StatusFailed, $script:StatusCancelled) {
                $row.Result = Read-SmokeRunResult $row.Run.Result
                $row.Tasks = Get-SmokeChildren $row.ActionId $DvToken
                if (@($row.Tasks).Count -eq 0 -and $row.Run.Status -eq $script:StatusCompleted) {
                    Wait-Smoke -Seconds 3   # the Tasks are written just before the run closes; one more look before saying none
                    $row.Tasks = Get-SmokeChildren $row.ActionId $DvToken
                }
                $row.Final = $true
            }
        }
        $waiting = @($rows | Where-Object { -not $_.Final })
        if ($waiting.Count -eq 0 -or [datetime]::UtcNow -ge $deadline) { break }
        Write-Host "Waiting         : $($waiting.Count) of $($rows.Count) run(s) not final yet..."
        Wait-Smoke -Seconds $PollSeconds
    } while ($true)

    # 4. Report.
    $failed = 0; $pending = 0
    Write-Host ''
    foreach ($row in $rows) {
        Write-Host "== $($row.Spec.Name)  [$($row.Spec.TypeCode), base $($row.Spec.BaseDate)]"
        if (-not $row.Final) {
            $pending++
            $why = if ($row.Run) { "run row status $($row.Run.Status), still not final" } else { 'no run row yet. The job may be waiting or retrying (1, 2, 4, 8 minutes); an owner refusal for the Action (event 50505) or a missing applied release also leaves no final row. Check the BFF log for [RULES-EVAL] and re-run with a larger -TimeoutSeconds.' }
            Write-Host "   NOT FINAL: $why" -ForegroundColor Yellow
            continue
        }
        $v = Get-SmokeVerdict -Spec $row.Spec -Run $row.Run -Result $row.Result -Tasks $row.Tasks
        $res = $row.Result
        Write-Host "   run row   : status $($row.Run.Status) ($(@{2 = 'Completed'; 3 = 'Failed'; 4 = 'Cancelled'}[$row.Run.Status]))$(if ($row.Run.ErrorCode) { ", error $($row.Run.ErrorCode)" })"
        if ($res) {
            Write-Host "   run       : $($res.Status); factSource $($res.FactSource); release $($res.ReleaseId); execution $($res.Execution)$(if ($res.ErrorCode) { "; error $($res.ErrorCode)" })"
            Write-Host "   diagnostics: $(if ($res.Diagnostics.Count) { $res.Diagnostics -join ', ' } else { '(none)' })"
        }
        $engine = @($row.Tasks | Where-Object { $_.sprk_source -eq $script:EngineSourceValue })
        Write-Host "   Tasks     : $($engine.Count) engine Task(s)$(if ($engine.Count) { ': ' + (($engine | ForEach-Object { "$($_.sprk_rulekey) due $($_.sprk_duedate)" }) -join '; ') })"
        if ($v.Passed) { Write-Host '   RESULT    : PASS' -ForegroundColor Green }
        else { $failed++; Write-Host "   RESULT    : FAIL - $($v.Reasons -join '; ')" -ForegroundColor Red }
    }
    Write-Host ''
    Write-Host "Smoke test: $($rows.Count - $failed - $pending) passed, $failed failed, $pending not final. Correlation id $correlation. Remove the rows with -Cleanup when done."
    if ($failed -gt 0) { return 1 }
    if ($pending -gt 0) { return 3 }
    return 0
}

function Invoke-SmokeCleanup {
    param([string]$DvToken)
    $rows = Find-AllSmokeActions $DvToken
    $present = @($rows | Where-Object { $_.ActionId })
    if ($present.Count -eq 0) { Write-Host 'No smoke Actions exist; nothing to delete.'; return 0 }
    $runs = Get-SmokeRunRowsOfActions @($present | ForEach-Object { $_.ActionId }) $DvToken
    $exit = 0
    foreach ($r in $present) {
        Write-Host "== $($r.Spec.Name) ($($r.ActionId))"
        $children = Get-SmokeChildren $r.ActionId $DvToken
        $foreign = @($children | Where-Object { $_.sprk_source -ne $script:EngineSourceValue -or [string]::IsNullOrWhiteSpace("$($_.sprk_rulekey)") })
        if ($foreign.Count -gt 0) {
            Write-Host "   LEFT IN PLACE: $($foreign.Count) row(s) under this Action are not engine Tasks (a person made them). Nothing of this Action was deleted; remove them by hand first." -ForegroundColor Yellow
            $exit = 1
            continue
        }
        $n = 0; foreach ($t in $children) { if (Remove-SmokeRow 'sprk_events' ([guid]$t.sprk_eventid) $DvToken) { $n++ } }
        Write-Host "   deleted $n engine Task(s)"
        $mine = @($runs | Where-Object { $_.ActionId -eq $r.ActionId })
        $n = 0; foreach ($run in $mine) { if (Remove-SmokeRow 'sprk_processingjobs' $run.Id $DvToken) { $n++ } }
        Write-Host "   deleted $n run row(s)"
        if (Remove-SmokeRow 'sprk_events' $r.ActionId $DvToken) { Write-Host '   deleted the Action' }
    }
    return $exit
}

# ── Main ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

function Invoke-RulesSmokeTest {
    param(
        [string]$DataverseUrl, [string]$ServiceBusNamespace, [string]$QueueName, [string]$PassKey, [string]$AsOfDate,
        [int]$TimeoutSeconds = 300, [int]$PollSeconds = 10, [switch]$Status, [switch]$Run, [switch]$Cleanup, [switch]$DryRun
    )
    $secrets = @()
    try {
        $modes = @(@([bool]$Status, [bool]$Run, [bool]$Cleanup) | Where-Object { $_ })
        if ($modes.Count -gt 1) { throw '-Status, -Run and -Cleanup are separate modes: choose one.' }
        Test-SmokeInputs $DataverseUrl $PassKey $AsOfDate
        if ($DryRun -or $modes.Count -eq 0) { Write-SmokePlan $ServiceBusNamespace $QueueName $PassKey $AsOfDate $TimeoutSeconds; return 0 }

        $dv = Get-SmokeToken -Resource $script:DevDataverseUrl; $secrets += $dv
        if ($Status) { return (Invoke-SmokeStatus $dv $PassKey) }
        if ($Cleanup) { return (Invoke-SmokeCleanup $dv) }
        $sb = Get-SmokeToken -Resource 'https://servicebus.azure.net'; $secrets += $sb
        return (Invoke-SmokeRun $dv $sb $ServiceBusNamespace $QueueName $PassKey $AsOfDate $TimeoutSeconds $PollSeconds)
    }
    catch {
        Write-Host "Failed: $(Remove-SmokeSecret $_.Exception.Message $secrets)" -ForegroundColor Red
        return 1
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }   # dot-sourced: functions only

$exit = Invoke-RulesSmokeTest -DataverseUrl $DataverseUrl -ServiceBusNamespace $ServiceBusNamespace -QueueName $QueueName -PassKey $PassKey -AsOfDate $AsOfDate `
    -TimeoutSeconds $TimeoutSeconds -PollSeconds $PollSeconds -Status:$Status -Run:$Run -Cleanup:$Cleanup -DryRun:([bool]$WhatIfPreference)
exit $exit
