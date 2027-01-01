<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 043 - creates the owner team "Monitoring administrators" in one business unit: the people who may set
    and clear Don't Monitor.

.DESCRIPTION
    Idempotent: reads, compares, then writes; a second run changes nothing.

    DRY RUN BY DEFAULT. With no mode switch it only reads and prints what -Apply would do.
      -Apply    creates the team when the business unit has none of that name, and reads it back. No role.
      -Verify   read-only; prints the team's id, type and member count. Exit 1 when the team is missing, there are two or more, or it is not
                an owner team.

    This script never adds or removes a member; the owner sets the membership. It reads the ids of the members to count them, never a name.
    Dataverse makes the caller a member of a team at its create. -Apply then ends with exit 1, and every later run by that account says so
    while it is a member: the owner removes it, unless it is wanted, before the setting that gives the team its duty.

    The BFF finds the team by its id: put the printed id in MonitoringAdmin__TeamId. The unit must be the customer's main unit or one below it.

    Environments: any environment but DEV needs its own owner OK, and -Environment <its host label> in the command for -Apply.
    Credentials: the operator's own az token (EbillingSchema.psm1 Get-DataverseToken).

.PARAMETER BusinessUnitId
    The id of the business unit the team is in.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else DEV.

.PARAMETER Environment
    The host label of a non-DEV EnvironmentUrl (https://contoso.crm.dynamics.com -> contoso). Required for -Apply outside DEV.

.EXAMPLE
    pwsh scripts/dataverse/Setup-MonitoringAdministratorsTeam.ps1 -BusinessUnitId <id>
    pwsh scripts/dataverse/Setup-MonitoringAdministratorsTeam.ps1 -BusinessUnitId <id> -Apply     # owner OK first
    pwsh scripts/dataverse/Setup-MonitoringAdministratorsTeam.ps1 -BusinessUnitId <id> -Verify

.NOTES
    Exit codes: 0 = done / no drift, 1 = error or drift, 2 = refusal (nothing was written).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BusinessUnitId,
    [string]$TeamName = 'Monitoring administrators',
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$Environment,
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
# Refusals and the environment guard.
Import-Module (Join-Path $PSScriptRoot '../onboarding/OnboardingMigrationRole.psm1') -Force

# --- Guards: refused before any call ------------------------------------------------------------------------------
try {
    if ($Apply -and $Verify) { throw (New-OnboardingRefusal 'onboarding.args.modes' '-Apply and -Verify are exclusive.') }
    $unit = [guid]::Empty
    if (-not [guid]::TryParse($BusinessUnitId, [ref]$unit) -or $unit -eq [guid]::Empty) { throw (New-OnboardingRefusal 'monitoring.args.business_unit' "-BusinessUnitId '$BusinessUnitId' is not a business unit id.") }
    $TeamName = $TeamName.Trim()
    if (-not $TeamName) { throw (New-OnboardingRefusal 'monitoring.args.team_name' '-TeamName is blank.') }
    $EnvironmentUrl = Assert-OnboardingEnvironmentGuard -EnvironmentUrl $EnvironmentUrl -Environment $Environment -Writes:$Apply
}
catch {
    Write-Host "REFUSED - nothing was read or written: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

$Mode = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only, the default)' }
$null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'SpaarkeMaster' -DryRun:(-not $Apply)

# Every row of a query, all pages.
function Get-Rows([string]$Path) {
    $rows = @()
    while ($Path) {
        $page = Invoke-Dv $Path
        if ($null -eq $page -or $null -eq $page.PSObject.Properties['value']) { throw "'$Path' answered without rows data." }
        $rows += @($page.value)
        $Path = [string]$page.PSObject.Properties['@odata.nextLink'].Value
    }
    return , $rows
}

# Every team of that name in the unit, whatever its type.
function Get-Teams {
    $literal = [Uri]::EscapeDataString($TeamName.Replace("'", "''"))
    return , (Get-Rows "teams?`$select=teamid,teamtype,isdefault&`$filter=name eq '$literal' and _businessunitid_value eq $unit")
}

# What is wrong with the teams found, or nothing.
function Get-Problem($Teams) {
    if ($Teams.Count -eq 0) { return 'the team is missing' }
    if ($Teams.Count -gt 1) { return "$($Teams.Count) teams have this name in the business unit: $(@($Teams | ForEach-Object { $_.teamid }) -join ', ')" }
    if ($Teams[0].teamtype -ne 0) { return "team $($Teams[0].teamid) is no owner team (teamtype $($Teams[0].teamtype))" }
    if ($Teams[0].isdefault) { return "team $($Teams[0].teamid) is the business unit's default team" }
    return $null
}

function Write-Team($Team) {
    $members = Get-Rows "teams($($Team.teamid))/teammembership_association?`$select=systemuserid"
    Write-Host "  team $($Team.teamid)   type: owner team   members: $($members.Count)"
    if (@($members.systemuserid) -contains (Invoke-Dv 'WhoAmI').UserId) {
        Write-Host "  ATTENTION: the account running this script is a member. The owner removes it, unless it is wanted." -ForegroundColor Yellow
    }
    return $members.Count
}

Write-Host ""
Write-Host "spaarke-data-onboarding-r1 task 043 - team '$TeamName'" -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Business unit: $unit   Mode: $Mode"
Write-Host ""

try {
    $units = Get-Rows "businessunits?`$select=businessunitid,_parentbusinessunitid_value&`$filter=businessunitid eq $unit"
    if ($units.Count -ne 1) { throw (New-OnboardingRefusal 'monitoring.business_unit.missing' "The environment has no business unit $unit.") }
    if (-not $units[0]._parentbusinessunitid_value) { throw (New-OnboardingRefusal 'monitoring.business_unit.root' "$unit is the root business unit; the BFF refuses a team there.") }

    $teams = Get-Teams
    $problem = Get-Problem $teams

    if ($Verify) {
        if ($problem) { Write-Host "VERIFY FAIL: $problem." -ForegroundColor Red; exit 1 }
        $null = Write-Team $teams[0]
        Write-Host "VERIFY PASS" -ForegroundColor Green
        exit 0
    }

    if ($teams.Count -gt 0) {
        if ($problem) { throw (New-OnboardingRefusal 'monitoring.team.conflict' "$problem. Take it to the owner.") }
        $null = Write-Team $teams[0]
        Write-Host "No change: the team is there." -ForegroundColor Green
        exit 0
    }

    if (-not $Apply) {
        Write-Host "  WOULD CREATE the owner team '$TeamName' in business unit $unit, with no role"
        Write-Host "  Dataverse makes the account that runs -Apply a member; this script removes nobody."
        Write-Host "DRY RUN: nothing was written. -Apply writes (owner OK first)." -ForegroundColor Cyan
        exit 0
    }

    # Dataverse asks for an administrator of the team; the field gives no right.
    $null = Invoke-Dv 'teams' -Method POST -Body @{
        name                         = $TeamName
        teamtype                     = 0
        'businessunitid@odata.bind'  = "/businessunits($unit)"
        'administratorid@odata.bind' = "/systemusers($((Invoke-Dv 'WhoAmI').UserId))"
        description                  = "Its members may set and clear Don't Monitor. The owner sets the membership."
    }
    $teams = Get-Teams
    $problem = Get-Problem $teams
    if ($problem) { throw "the team was created, but reading it back: $problem." }
    Write-Host "  CREATED" -ForegroundColor Green
    $members = Write-Team $teams[0]
    if ($members -gt 0) {
        Write-Host "The new team already has $members member(s): Dataverse added them at the create, and this script removes none." -ForegroundColor Red
        Write-Host "Set the membership with the owner before MonitoringAdmin__TeamId is set." -ForegroundColor Red
        exit 1
    }
    Write-Host "Next: the owner sets the membership, then MonitoringAdmin__TeamId = $($teams[0].teamid)."
    exit 0
}
catch {
    if (Get-OnboardingRefusalCode $_) { Write-Host "REFUSED - nothing was written: $($_.Exception.Message)" -ForegroundColor Red; exit 2 }
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "The script can be run again (it reads, compares, then writes only what is missing)." -ForegroundColor Red
    exit 1
}
