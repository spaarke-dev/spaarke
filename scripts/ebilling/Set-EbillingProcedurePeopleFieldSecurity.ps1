#!/usr/bin/env pwsh
<#
.SYNOPSIS
    eBilling R1 #4482 - locks who published, re-dated or retired (a Procedure Version, a Procedure, a rate card), and when: every user reads the ten
    columns, only the BFF's application user writes them. A dry run by default; -Apply writes; -Verify checks.

.DESCRIPTION
    The named entry point; the ONE mechanism is scripts/Set-DocumentPointerFieldSecurity.ps1 -Target ProcedurePeople (its help describes the
    profiles, the preconditions and the steps). Nothing but those ten columns is touched.

    ORDER per environment: scripts/ebilling/Deploy-EbillingProcedurePersonColumns.ps1 (columns), this script (dry run, then -Apply, then -Verify),
    then the BFF build that writes them. A customer environment gets the columns and the locks together from the SpaarkeMaster solution: run both
    scripts there with -Verify only.

.PARAMETER EnvironmentUrl
    The Dataverse environment URL.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF's Dataverse application users in that environment.

.PARAMETER SolutionUniqueName
    The solution that carries the profiles and the tables. Default SpaarkeMaster.

.PARAMETER Apply
    Write mode. A live run needs the owner's go. Cannot be combined with -Verify or -WhatIf.

.PARAMETER Verify
    Read-only check: exit 0 = locked as specified, 1 = a gap (each named).

.EXAMPLE
    pwsh scripts/ebilling/Set-EbillingProcedurePeopleFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -BffApplicationIds <ids>
    pwsh scripts/ebilling/Set-EbillingProcedurePeopleFieldSecurity.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -BffApplicationIds <ids> -Verify
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [Parameter(Mandatory)][string[]]$BffApplicationIds,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($WhatIfPreference -and $Apply) { throw '-WhatIf is the dry run (as is a run with no switch); it cannot be combined with -Apply.' }
$arguments = @{
    EnvironmentUrl     = $EnvironmentUrl
    BffApplicationIds  = $BffApplicationIds
    Target             = 'ProcedurePeople'
    SolutionUniqueName = $SolutionUniqueName
}
if ($Apply) { $arguments.Apply = $true }
if ($Verify) { $arguments.Verify = $true }

& (Join-Path $PSScriptRoot '..' 'Set-DocumentPointerFieldSecurity.ps1') @arguments
exit $LASTEXITCODE
