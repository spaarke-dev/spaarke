# scripts/common/IpSchemaChecks.ps1
# ---------------------------------------------------------------------------
# The checks the IP schema scripts (scripts/Set-Ip*Schema.ps1) share: the plug-in steps of a table in -Verify and the refusal of a
# duplicate in -Probe. A check passes only on a proof, and a printed failure names the step or table and the HTTP status only.
#
# Dot-sourced. The caller supplies Invoke-Dv (scripts/ebilling/EbillingSchema.psm1) and Report ('OK' | 'FAIL', text), where FAIL
# counts toward the exit code. No Set-StrictMode here: it would change the CALLING script's mode.
#
# Enforced by: tests/scripts/IpSchemaChecks.Tests.ps1.

# What is printed of a failed call: its HTTP status. The status is 0 or empty when there was no answer.
function Get-IpStatusText($Status) {
    if ($Status) { "HTTP $([int]$Status)" } else { 'no HTTP status' }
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
