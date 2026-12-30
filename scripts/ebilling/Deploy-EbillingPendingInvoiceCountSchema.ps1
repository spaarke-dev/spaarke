<#
.SYNOPSIS
    eBilling R1 task 205 (owner decision EB-D-280) - the stored Pending Invoice Count column on sprk_matter and sprk_project.

.DESCRIPTION
    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second run reports every
    item as skipped and makes no write (no publish either).

    Items:
      1  sprk_matter.sprk_pendinginvoicecount  - Whole Number, 0 .. 2147483647.
      2  sprk_project.sprk_pendinginvoicecount - the same column on the project.

    Pending Invoice Count is the number of invoices counted in Pending Spend (sprk_pendingspend, D-104): the parent's
    In Review invoices that are NOT held. A plain stored column; its ONLY writer is FinanceRollupService, which writes it
    in the same update as Pending Spend from the same read (FinanceBaseValues), so the two never disagree.

    Total Incurred Spend (sprk_totalincurredspend, EB-D-280) is NOT created here: it is a Dataverse formula column and
    formulas can only be defined in the Power Apps maker portal (Microsoft Learn, "Specialized columns using code").

    NEVER deletes or renames anything. A same-name column of another type STOPS the script with exit code 2 and an
    ESCALATION message. Publish is entity-scoped (PublishXml for the two tables), and only when this run wrote metadata.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to (header MSCRM.SolutionUniqueName).

.EXAMPLE
    pwsh scripts/ebilling/Deploy-EbillingPendingInvoiceCountSchema.ps1 -WhatIf
    pwsh scripts/ebilling/Deploy-EbillingPendingInvoiceCountSchema.ps1

.NOTES
    Project: ebilling-r1, task 205 (EB-D-280). Pattern: scripts/ebilling/Deploy-EbillingPendingSpendSchema.ps1.
    Exit codes: 0 = done (created / skipped), 1 = error, 2 = escalation (conflicting).
#>

using module .\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster'
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity 'sprk_matter'
$script:Created = $State.Created
$script:Changed = $State.Changed
$script:Skipped = $State.Skipped

$Parents = 'sprk_matter', 'sprk_project'
$Description = 'Pending Invoice Count: the number of this record''s In Review invoices that are not held, the invoices summed in Pending Spend. Written server-side only, by the finance rollup, together with Pending Spend (EB-D-280).'

Write-Host ""
Write-Host "eBilling task 205 - Pending Invoice Count rollup column (EB-D-280)" -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Solution: $SolutionUniqueName   Mode: $(if ($DryRun) { 'WHATIF (no writes)' } else { 'APPLY' })"
Write-Host ""

try {
    foreach ($t in $Parents) {
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=LogicalName" -Retries 4)) { throw "$t does not exist in $EnvironmentUrl." }
    }

    $n = 1
    foreach ($t in $Parents) {
        Write-Host "$n. $t.sprk_pendinginvoicecount" -ForegroundColor Cyan
        Set-EbEntity $t
        $def = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'
            SchemaName    = 'sprk_PendingInvoiceCount'
            DisplayName   = New-Label 'Pending Invoice Count'
            Description   = New-Label $Description
            RequiredLevel = @{ Value = 'None' }
            Format        = 'None'
            MinValue      = 0
            MaxValue      = 2147483647
        }
        Add-Column 'sprk_pendinginvoicecount' $def 'Integer'
        $n++
    }

    Write-Host "Publish" -ForegroundColor Cyan
    $wrote = ($script:Created.Count + $script:Changed.Count) -gt 0
    if ($DryRun) {
        Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan
    } elseif (-not $wrote) {
        Write-Host "  nothing changed - no publish" -ForegroundColor Yellow
    } else {
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{
            ParameterXml = '<importexportxml><entities><entity>sprk_matter</entity><entity>sprk_project</entity></entities></importexportxml>'
        } | Out-Null
        Write-Host "  published sprk_matter, sprk_project" -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ""
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Items already created stay (the script is re-runnable)." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $script:Changed.Count, ($script:Changed -join ', '))
Write-Host ("skipped : {0}" -f $script:Skipped.Count)
if ($DryRun) { Write-Host "WhatIf run: nothing was written." -ForegroundColor Cyan }
exit 0
