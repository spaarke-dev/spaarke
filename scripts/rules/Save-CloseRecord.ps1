<#
.SYNOPSIS
    Rules Engine R1 task 405o - saves one close record (a row of sprk_processingjob that keeps the Tasks a person left out at a close) as a JSON
    file, for a support case. Read only.

.DESCRIPTION
    The daily renewal check names a close record that it cannot use in its log. This script saves the whole row of that one record before anybody
    acts on it: every column with its formatted value, among them who modified it (modifiedby and modifiedonbehalfby), its times and its
    versionnumber. The steps around it are in docs/guides/MONITORING-AND-ALERTING-GUIDE.md, "Close records that the renewal check can't use".

    IT WRITES NOTHING TO DATAVERSE. It sends one GET for the row and one for the list of the table's columns, and shows the id and the path of
    the file, never what the row holds.

    The signed-in account has to be a System Administrator of the environment: only then does the copy hold the reasons of the person who closed
    the Task (sprk_taskchoicereasons, a secured column). A copy without reasons is saved with a warning, because a close can have none.

    REFUSED (exit 1, no file):
      - no record id, more than one, or text that is not an id;
      - a row that is not a close record: another job type, or a row that has neither the name of one, nor the id that belongs to the close in its
        correlation id, nor the choice of a close in its document;
      - a row that came without one of the columns of the table;
      - an output folder that does not exist, or that is in a git work tree: the file belongs in the support case, where only administrators
        can read it;
      - a file that is there already: an earlier copy is never replaced.
    When the file cannot be written whole, it is removed again.

.PARAMETER EnvironmentUrl
    Dataverse environment URL, https.

.PARAMETER RecordId
    The id of the one record, as the log of the check gives it.

.PARAMETER OutputFolder
    An existing folder outside every git work tree. The file is close-record-<id>.json.

.EXAMPLE
    pwsh scripts/rules/Save-CloseRecord.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -RecordId <id> -OutputFolder <folder> -WhatIf
    pwsh scripts/rules/Save-CloseRecord.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -RecordId <id> -OutputFolder <folder>

.NOTES
    Project: spaarke-rules-engine-r1, task 405o. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    -WhatIf reads the row and checks everything, and writes no file. Proved by tests/scripts/Save-CloseRecord.Tests.ps1, without an environment.
    Auth: the operator's own az CLI identity. No secrets. Exit codes: 0 = saved, or -WhatIf found nothing to refuse; 1 = refused or an error.
#>

using module ../ebilling/EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl,
    [string[]]$RecordId,
    [string]$OutputFolder
)

$ErrorActionPreference = 'Stop'

$Table = 'sprk_processingjob'
$EntitySet = 'sprk_processingjobs'
$IdColumn = 'sprk_processingjobid'
# Must equal ProcessingJobType.RulesEvaluation (src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs).
$RulesEvaluation = 9
# Must equal RunRecorder.CloseChoiceNamePrefix (src/server/api/Sprk.Bff.Api/Services/Rules/Evaluation/RunRecorder.CloseChoice.cs).
$NamePrefix = 'Rules close with list '
$ReasonsColumn = 'sprk_taskchoicereasons'
# A copy without one of these is not whole, whatever the list of the table's columns says; nor is one without a column of that list.
$Needed = @('_createdby_value', '_modifiedby_value', '_modifiedonbehalfby_value', 'createdon', 'modifiedon', 'versionnumber', $ReasonsColumn)
# Columns of these types are no property of a row in the answer of Dataverse.
$NoProperty = @('Virtual', 'EntityName', 'ManagedProperty', 'PartyList', 'CalendarRules')

# The id of the record of a close. Must equal RunRecorder.CloseChoiceRunIdFor; both tests hold the same pair.
function Get-CloseRecordId([guid]$CloseId) {
    $name = 'rules-run|{0:N}|{0:N}|close-choice|{1:N}' -f [guid]::Empty, $CloseId
    $bytes = [byte[]]([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($name))[0..15])
    $bytes[7] = ($bytes[7] -band 0x0F) -bor 0x50
    $bytes[8] = ($bytes[8] -band 0x3F) -bor 0x80
    return [guid]::new($bytes)
}

# Whether a row is a close record: by its name, by the id of the close in its correlation id, or by its document. The renewal check asks the same
# (RunRecorder.CloseChoice.cs).
function Test-CloseRecord($Row, [guid]$Id) {
    if ([string]$Row.sprk_jobtype -ne "$RulesEvaluation") { return $false }
    if (([string]$Row.sprk_name).StartsWith($NamePrefix, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    $closeId = [guid]::Empty
    if ([guid]::TryParse([string]$Row.sprk_correlationid, [ref]$closeId) -and (Get-CloseRecordId $closeId) -eq $Id) { return $true }
    try { return $null -ne ([string]$Row.sprk_result | ConvertFrom-Json).closeChoice } catch { return $false }
}

# The columns of the table as the properties of a row.
function Get-RowProperties {
    $columns = @((Invoke-Dv -Path "EntityDefinitions(LogicalName='$Table')/Attributes?`$select=LogicalName,AttributeType,AttributeOf,IsValidForRead").value)
    if ($columns.Count -eq 0) { throw "The columns of $Table could not be read. Nothing was saved." }
    return @($columns | Where-Object { -not $_.AttributeOf -and $_.IsValidForRead -and $_.AttributeType -notin $NoProperty } |
            ForEach-Object { if ($_.AttributeType -in 'Lookup', 'Owner', 'Customer') { "_$($_.LogicalName)_value" } else { [string]$_.LogicalName } })
}

# Whether a folder, or one it is a link to, is in a git work tree.
function Test-InGitWorkTree([string]$Folder) {
    $at = [System.IO.DirectoryInfo]::new([System.IO.Path]::GetFullPath($Folder))
    while ($at) {
        if (Test-Path -LiteralPath (Join-Path $at.FullName '.git')) { return $true }
        if ($at.LinkTarget -and (Test-InGitWorkTree $at.ResolveLinkTarget($true).FullName)) { return $true }
        $at = $at.Parent
    }
    return $false
}

$created = $false
Write-Host ''
Write-Host 'Rules Engine R1 task 405o - save one close record (read only)' -ForegroundColor Cyan
try {
    $EnvironmentUrl = "$EnvironmentUrl".TrimEnd('/')
    if ($EnvironmentUrl -notmatch '^https://[A-Za-z0-9][A-Za-z0-9.-]*$') { throw '-EnvironmentUrl is not an https environment URL.' }
    if (@($RecordId | Where-Object { $_ }).Count -ne 1) { throw 'Give exactly one record id with -RecordId.' }
    $id = [guid]::Empty
    if (-not [guid]::TryParseExact(@($RecordId | Where-Object { $_ })[0].Trim(), 'D', [ref]$id) -or $id -eq [guid]::Empty) { throw '-RecordId is not the id of one record.' }
    if ([string]::IsNullOrWhiteSpace($OutputFolder) -or -not (Test-Path -LiteralPath $OutputFolder -PathType Container)) { throw '-OutputFolder is not an existing folder.' }
    $folder = (Resolve-Path -LiteralPath $OutputFolder).ProviderPath
    if (Test-InGitWorkTree $folder) { throw "-OutputFolder is in a git work tree. Use a folder of the support case: $folder" }
    $file = Join-Path $folder "close-record-$($id.ToString('D')).json"
    if (Test-Path -LiteralPath $file) { throw "The file is there already, and is not replaced: $file" }

    $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun
    $row = Invoke-Dv -Path "$EntitySet($($id.ToString('D')))" -ExtraHeaders @{ Prefer = 'odata.include-annotations="*"' }

    if ([string]$row.$IdColumn -ne $id.ToString('D')) { throw "The answer is not the row $id." }
    if (-not (Test-CloseRecord $row $id)) { throw "The row $id is not a close record. Nothing was saved." }
    $missing = @(@($Needed) + @(Get-RowProperties) | Where-Object { $_ -notin $row.PSObject.Properties.Name } | Select-Object -Unique)
    if ($missing.Count -gt 0) { throw "The row $id came without $($missing -join ', '). Nothing was saved." }
    if ([string]::IsNullOrEmpty([string]$row.$ReasonsColumn)) {
        Write-Host "WARNING: the row has no reasons in $ReasonsColumn. The signed-in account may not be able to read that column: a System Administrator has to save the record, to another folder if it is saved here." -ForegroundColor Yellow
    }

    if ($PSCmdlet.ShouldProcess($file, 'save the close record')) {
        $text = $row | ConvertTo-Json -Depth 20
        [System.IO.File]::Open($file, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write).Dispose()   # refuses a file made since the check
        $created = $true
        Set-Content -LiteralPath $file -Value $text -Encoding utf8NoBOM -NoNewline
        Write-Host "SAVED record $id to $file" -ForegroundColor Green
    } else {
        Write-Host "WOULD SAVE record $id to $file" -ForegroundColor Cyan
    }
    exit 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if ($created) {
        Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $file) { Write-Host "The file is not whole and could not be removed: $file" -ForegroundColor Red }
    }
    exit 1
}
