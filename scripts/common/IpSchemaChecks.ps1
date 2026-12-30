# scripts/common/IpSchemaChecks.ps1
# ---------------------------------------------------------------------------
# The checks the IP schema scripts (scripts/Set-Ip*Schema.ps1) share: the list a "there is no ..." check is made on, the list a write
# depends on, the plug-in steps of a table in -Verify, the refusal of a duplicate and the end of a test row in -Probe, and what is printed of a failed call. A check
# passes only on a proof, and a printed failure names the step or table and the HTTP status only.
#
# Dot-sourced. The caller supplies Invoke-Dv (scripts/ebilling/EbillingSchema.psm1) and Report ('OK' | 'FAIL', text), where FAIL
# counts toward the exit code. No Set-StrictMode here: it would change the CALLING script's mode.
#
# Enforced by: tests/scripts/IpSchemaChecks.Tests.ps1.

# What is printed of a failed call: its HTTP status. The status is 0 or empty when there was no answer.
function Get-IpStatusText($Status) {
    if ($Status) { "HTTP $([int]$Status)" } else { 'no HTTP status' }
}

# What is printed of a failure: the step, its table or column, and the HTTP status; nothing else of the error. A text that a script or the
# shared module throws itself is kept whole. A failed Invoke-Dv call carries its status in Data.
function Get-DvFailure($Failure, [string]$Step) {
    $x = $Failure.Exception
    $fromInvokeDv = $x.Data.Contains('Status')
    if (-not $fromInvokeDv -and ($x.GetType().Name -eq 'EscalationException' -or $x.WasThrownFromThrowStatement)) {
        # Two texts of the shared module quote another error; the quotation is left out.
        return $x.Message -replace '(?s)^(Could not get a Dataverse token from Azure CLI) \(.*\)(\. Run ''az login''\.)$', '$1$2' `
            -replace '(?s)^(\S+ create was refused as a duplicate) \(.*\)( but the column is not readable after 60 s\.)$', '$1$2'
    }
    $status = if ($fromInvokeDv) { $x.Data['Status'] } else { $x.Response.StatusCode }
    "$(if ($Step) { "$Step failed: " })$(Get-IpStatusText $status)"
}

# Every page of one list query, for Get-IpList and Get-IpListOrStop: .Rows when every page returned a list, else .Problem. A page that
# fails is read once more after 3 s.
function Read-IpListPages([string]$Path, [string]$Property) {
    $rows = @(); $next = $Path
    try {
        while ($next) {
            try { $page = Invoke-Dv $next } catch { Start-Sleep -Seconds 3; $page = Invoke-Dv $next }
            if ($page.$Property -isnot [array]) { return [pscustomobject]@{ Rows = $null; Problem = 'returned no list' } }
            $rows += $page.$Property
            $next = $page.'@odata.nextLink'
        }
    }
    catch { return [pscustomobject]@{ Rows = $null; Problem = "failed: $(Get-IpStatusText $_.Exception.Data['Status'])" } }
    [pscustomobject]@{ Rows = $rows; Problem = '' }
}

# The rows of a list query (every page), as an object with .Rows, for a check that there is none of something. A read that fails twice
# (one re-read after 3 s) or an answer without a list is a FAIL and returns nothing: the caller then judges nothing.
function Get-IpList {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$What)
    $read = Read-IpListPages $Path 'value'
    if ($read.Problem) { Report 'FAIL' "reading $What $($read.Problem)"; return }
    [pscustomobject]@{ Rows = $read.Rows }
}

# The rows of a list query (every page) that the caller can't go on without, for example because a write depends on them. A list that is
# not returned is an error that carries Data['IpList']; Get-DvFailure prints its text whole. -Property names the list in the answer.
function Get-IpListOrStop {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$What, [string]$Property = 'value')
    $read = Read-IpListPages $Path $Property
    if ($read.Problem) {
        $failure = [System.Management.Automation.RuntimeException]::new("reading $What $($read.Problem)")
        $failure.Data['IpList'] = $true
        throw $failure
    }
    $read.Rows
}

# One check, in a run that only reads from here on: a list it needs that is not returned (Get-IpListOrStop) is a FAIL, and the next check
# runs. Any other error goes on.
function Invoke-IpCheck([scriptblock]$Check) {
    try { & $Check } catch { if (-not $_.Exception.Data['IpList']) { throw }; Report 'FAIL' $_.Exception.Message }
}

# The plug-in steps of one table (ADR-002: none but the platform's). OK needs a list that was returned. A read that fails twice
# (one re-read after 3 s) or an answer without a list is a FAIL.
function Test-IpPluginSteps {
    param([Parameter(Mandatory)][string]$Table)
    $query = "sdkmessageprocessingsteps?`$select=name&`$expand=plugintypeid(`$select=assemblyname)&`$filter=sdkmessagefilterid/primaryobjecttypecode eq '$Table'"
    try {
        try { $answer = Invoke-Dv $query } catch { Start-Sleep -Seconds 3; $answer = Invoke-Dv $query }
        if ($answer.value -isnot [array]) { Report 'FAIL' "$Table`: the plugin-step query returned no list"; return }
        $steps = @($answer.value)
        $custom = @($steps | Where-Object { "$($_.plugintypeid.assemblyname)" -notlike 'Microsoft.*' })
        if ($custom.Count -gt 0) { Report 'FAIL' "$Table has $($custom.Count) non-platform plugin step(s) registered (ADR-002)" }
        else { Report 'OK' "$Table`: no plugin step registered$(if ($steps.Count) { " (only the $($steps.Count) platform steps)" })" }
    }
    catch { Report 'FAIL' "checking the plugin steps of $Table failed: $(Get-IpStatusText $_.Exception.Data['Status'])" }
}

# Whether a write of a duplicate was refused by the alternate key: HTTP 412 or platform code 0x80060892, and nothing else.
# $Message is the failed write's own text, empty when the write was accepted. It is read here and never printed.
function Test-IpKeyRefusal($Status, [string]$Message) {
    [bool]($Message -and ($Status -eq 412 -or $Message -match '0x80060892'))
}

# Whether a deleted test row reads as gone: HTTP 404, and nothing else.
function Test-IpRowGone([string]$Path) {
    try { Invoke-Dv -Path "$Path`?`$select=createdon" -NoRetry | Out-Null; $false } catch { $_.Exception.Data['Status'] -eq 404 }
}
