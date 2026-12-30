<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 021 (FR-29, NFR-08) - creates, verifies or removes the Dataverse application user of the onboarding
    job's managed identity, holding ONLY the "Spaarke Onboarding Migration" role.

.DESCRIPTION
    DRY RUN BY DEFAULT: with no mode switch it only reads and prints what -Apply would do.
      -Apply    creates the application user (or reactivates it) in the customer's main business unit and assigns the migration role's
                copy in that unit. Reads every change back.
      -Verify   read-only; exit 0 when the user exists, is enabled, sits in the unit, carries the identity's object id, holds exactly the
                migration role, is in no team but the unit's default team, and the default-team Read preflight passes; exit 1 naming
                each gap. It includes the -VerifyRoles check. Run it AND Deploy-OnboardingMigrationRole.ps1 -Verify: this script trusts
                the role's fixed id and does not compare the migration role's privileges with the plan.
      -VerifyRoles  read-only, by itself, needs only -ClientId (task 037 needs it to pass in an environment before the first load there).
                Reads every role the identity holds, itself and through its teams (its unit's default team included), and compares by
                ROOT role id with the planned roles and their routes: the migration role held directly, and "Spaarke Basic User" through
                the default Owner team of the unit the identity is in now. Also: a team's role adds no Create, Write, Delete, Share or
                Assign on a table the job writes, except the module's closed list; and the identity's effective Read on the three
                mapping tables is Global. Exit 0 = passed; exit 1 = refused, with every finding; whatever cannot be read is a finding.
                A role or right it names goes to uac-r2. It never assigns or removes anything.

    Which roles an identity or a team holds stays out of git: do not commit this script's output.
      -Remove   removes the migration role from the user and disables it, and prints what it removed. A role this script did not add is
                never touched; if the user holds one, it is not disabled either (exit 2, owner decision).

    Rules (uac-r2 rulings 2026-12-08; H10's DataverseWebApiAppUserCreator):
      - The user goes in the customer's MAIN business unit: exactly one unit of -BusinessUnitName, a direct child of the root, never the
        root and never a reserved unit. On DEV that is "Spaarke Business Unit 1". As provisioning decides it (H10's
        EnsureCustomerBusinessUnitAsync): the reserved NAMES are resolved in Dataverse and the IDS compared; every unit answering a
        reserved name is reserved (capped read of 50; reaching it refuses). The names are not parameters: config/
        secure-record-owner-role.json (Secure Record), config/external-collaborator-role.json (External Collaborators), provisioning's
        'Spaarke Direct Messages' and 'Spaarke Ontology Writer' (the last may be absent). A required name that answers nothing refuses.
        LIMIT: a renamed reserved unit must be renamed in config too, or the script refuses.
      - The user is in no team but the target unit's default team (a reserved-unit team or any other team refuses; -Verify: a gap).
      - The default team's roles give no Delete or Share on an R1 table or sprk_processingjob, at any depth and whatever the role's
        member inheritance is (a member reaches the rows the team owns): refused; -Verify: a gap per role and privilege.
      - The batch approver team (the BFF's OnboardingAdmin:BatchApproverTeamId, or BatchApproverTeamName + BatchApproverBusinessUnitId;
        pass the same values) is one Owner team, not a default team, and holds Read on sprk_processingjob (it owns the stage runs).
      - An existing user in another unit is never moved (a move strips every role): exit 2.
      - auth-v4 section 10.4: the row's azureactivedirectoryobjectid is the identity's OBJECT (principal) id, written in the same POST as
        applicationid (the CLIENT id). An existing row whose object id differs is refused, never rewritten. Pass both task 018 outputs:
        customer.bicep onboardingJobIdentityClientId and onboardingJobIdentityObjectId.
      - An existing user with any other role: exit 2 in every writing or dry run (POML escalation 3); nothing is removed.
      - Preflight: the unit's default team must hold Read on every R1 table through its roles (a row assigned to it would fail
        otherwise). A gap refuses -Apply before any write; the load stage refuses the batch on the same rule.

    Environments: DEV needs nothing extra. Any other environment needs a separate owner OK, -Environment <host label> for -Apply and
    -Remove, and -BusinessUnitName (no default there). Credentials: the operator's own az token; no secret, certificate or Key Vault value
    is read or stored.

.EXAMPLE
    pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <onboardingJobIdentityClientId> -ObjectId <onboardingJobIdentityObjectId> -ApproverTeamId <OnboardingAdmin:BatchApproverTeamId>
    pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <id> -ObjectId <id> -ApproverTeamId <id> -Apply      # owner OK first (task 022)
    pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <id> -ObjectId <id> -ApproverTeamId <id> -Verify
    pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <id> -VerifyRoles     # read-only, before the first load
    pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <id> -ObjectId <id> -Remove     # after the final batch is Released

.NOTES
    Project: spaarke-data-onboarding-r1, task 021. Logic: OnboardingMigrationRole.psm1 Invoke-OnboardingMigrationUser (Pester-tested
    through its Dataverse seam). Exit codes: 0 = done / no drift, 1 = error or drift (-Verify, -VerifyRoles), 2 = refusal (nothing
    further written).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$Environment,
    [Parameter(Mandatory)][string]$ClientId,
    # Required in every mode but -VerifyRoles.
    [string]$ObjectId,
    [string]$BusinessUnitName,
    # The BFF settings OnboardingAdmin:BatchApproverTeamId, or BatchApproverTeamName + BatchApproverBusinessUnitId, with the same values.
    [string]$ApproverTeamId,
    [string]$ApproverTeamName,
    [string]$ApproverBusinessUnitId,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$VerifyRoles,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'OnboardingMigrationRole.psm1') -Force
$C = Get-OnboardingMigrationRoleConstants

try {
    if (@($Apply, $Verify, $VerifyRoles, $Remove | Where-Object { $_ }).Count -gt 1) { throw (New-OnboardingRefusal 'onboarding.args.modes' '-Apply, -Verify, -VerifyRoles and -Remove are exclusive.') }
    if (-not $VerifyRoles -and -not $ObjectId) { throw (New-OnboardingRefusal 'onboarding.args.object_id' '-ObjectId (onboardingJobIdentityObjectId) is required in every mode but -VerifyRoles.') }
    $EnvironmentUrl = Assert-OnboardingEnvironmentGuard -EnvironmentUrl $EnvironmentUrl -Environment $Environment -Writes:($Apply -or $Remove)
    if (-not $BusinessUnitName -and -not $VerifyRoles) {
        if ($EnvironmentUrl -ne $C.DevUrl) { throw (New-OnboardingRefusal 'onboarding.args.business_unit' "-BusinessUnitName (the customer's main unit) is required outside DEV.") }
        $BusinessUnitName = 'Spaarke Business Unit 1'
    }
}
catch {
    Write-Host "REFUSED - nothing was read or written: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

$Mode = if ($Apply) { 'Apply' } elseif ($Verify) { 'Verify' } elseif ($VerifyRoles) { 'VerifyRoles' } elseif ($Remove) { 'Remove' } else { 'DryRun' }
$null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'SpaarkeMaster' -DryRun:($Mode -in 'DryRun', 'Verify', 'VerifyRoles')
# The one seam: every call of the module goes through EbillingSchema's Invoke-Dv (az token, Strong consistency, retries).
Set-OnboardingDvTransport { param($Method, $Path, $Body) Invoke-Dv -Path $Path -Method $Method -Body $Body }

Write-Host ""
Write-Host "spaarke-data-onboarding-r1 task 021 - migration application user, role '$($C.RoleName)'" -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Mode: $Mode$(if ($Mode -in 'DryRun', 'Verify', 'VerifyRoles') { ' (read-only)' })   Unit: $(if ($Remove -or $VerifyRoles) { '(not used)' } else { $BusinessUnitName })"
Write-Host "Client id: $ClientId   Object id: $(if ($ObjectId) { $ObjectId } else { '(not used)' })"
Write-Host "Plan file: config/onboarding-migration-role.json   sha256 $($C.PlanFileHash)"
Write-Host $C.OutputNotice -ForegroundColor Yellow
Write-Host ""

try {
    $r = if ($VerifyRoles) { Test-OnboardingIdentityRoles -ClientId $ClientId } else { Invoke-OnboardingMigrationUser -Mode $Mode -ClientId $ClientId -ObjectId $ObjectId -BusinessUnitName $BusinessUnitName -ApproverTeamId $ApproverTeamId -ApproverTeamName $ApproverTeamName -ApproverBusinessUnitId $ApproverBusinessUnitId -EnvironmentUrl $EnvironmentUrl }
}
catch {
    if (Get-OnboardingRefusalCode $_) {
        Write-Host "REFUSED - nothing further was written: $($_.Exception.Message)" -ForegroundColor Red
        exit 2
    }
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "The script is re-runnable (it reads, compares, then writes only what is missing)." -ForegroundColor Red
    exit 1
}

foreach ($l in $r.Lines) { Write-Host "  $l" }
if ($Remove) {
    Write-Host ""
    if ($r.Removed.Count) { Write-Host "REMOVED:" -ForegroundColor Green; foreach ($x in $r.Removed) { Write-Host "  $x" -ForegroundColor Green } }
    else { Write-Host "REMOVED: nothing" -ForegroundColor Yellow }
    exit 0
}
if ($Verify -or $VerifyRoles) {
    if ($r.Gaps.Count -eq 0) { Write-Host "VERIFY PASS" -ForegroundColor Green; exit 0 }
    foreach ($g in $r.Gaps) { Write-Host "  GAP  $g" -ForegroundColor Red }
    Write-Host "VERIFY FAIL: $($r.Gaps.Count) gap(s)." -ForegroundColor Red
    exit 1
}
if ($Mode -eq 'DryRun') { Write-Host ""; Write-Host "DRY RUN: nothing was written. -Apply writes (owner OK first)." -ForegroundColor Cyan }
exit 0
