#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Field-level security for the IP columns that only the application writes, one target at a time (spaarke-ip-module-r1
    DEF-40, #4405). Everyone who can read the record keeps reading the columns. Dry run by default; -Apply writes; -Verify checks;
    -Revert takes one target back.

.DESCRIPTION
    This is the named entry point; the ONE mechanism is scripts/Set-DocumentPointerFieldSecurity.ps1: the two profiles of
    scripts/Set-RecordCreatorPersonSchema.ps1 ("Spaarke BFF-Managed Field Readers" on every business unit's default team but the
    reserved units', "Spaarke BFF-Managed Field Writers" on the named writer application users only), the same preconditions, and the
    same steps: secure a column, grant both profiles at once, and make the column unsecured again if a grant fails.

    THE COLUMNS: scripts/common/IpRenewalExpectedSecuredColumns.psd1, one block per target, pinned both ways to the BFF's
    writer-only columns by tests/Spaarke.ArchTests/IpFieldSecurityTargetsGuardTests.cs.

    TARGETS, each its own live step on its own go:
      IpRenewalRow          14 columns of sprk_iprenewal. Needs -BffWritesRenewalRowAsApp (build with bb3a7fb971). Refuses while the
                            retired alternate key sprk_iprenewal_rightperiod exists, and while Set-IpRenewalSchema.ps1 -CheckRowIds
                            does not answer 0.
      IpRenewalInstruction  the six renewal instruction columns of sprk_ipright and of sprk_ipfamily. Needs
                            -BffRefusesGenericInstructionWrites (build with bb3a7fb971). NOBODY CAN SET A RENEWAL INSTRUCTION in the
                            environment until the typed instruction path (task 064c) ships there; the go must say so.
      IpRightStatus         stage, lifecycle and closed reason of sprk_ipright. Needs -BffStageChangeWritesAsApp (build with
                            7be44e7caf) and -OntologyWriterApplicationId.
      IpRightLastChangedBy  sprk_ipright.sprk_keychangebyid. Needs -BffWritesKeyChangePersonAsApp (build with ff27cade44) and
                            -OntologyWriterApplicationId.

    THE DRY RUN lists every form, view, flow, workflow, business rule and web resource that writes one of the target's columns. A web
    resource, or an active flow, workflow, action or business rule, is a FAIL that -Apply refuses on. Forms, views and business process
    flows are listed as information: they show a secured column read-only. The output holds counts, column names and the technical
    names or ids of components; it never names a person, a team or a business unit.

    -VERIFY fails unless: every column is secured; the reader and writer profiles hold exactly their permissions; no other profile
    grants create or update; the writer profile is held by the named application users and nobody else; the platform answers that the
    writer application users and every holder of Spaarke IP User and Spaarke IP Administrator can read each column; and every column
    that a change compares with the caller's own read (ComparedOnTheCallersRead in the list) is not secured.

    ORDER, per target: deploy the build the target needs -> dry run, every precondition OK -> the owner's go -> -Apply with the
    confirmation switch -> -Verify. IpRenewalRow comes after the key removal. Run -Verify again after every SpaarkeMaster import: the
    solution source keeps IsSecured 0 for these columns, so an environment is never locked ahead of its BFF.

    ROLLBACK, per target: -Revert -Apply FIRST, then deploy the older BFF.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER Target
    IpRenewalRow, IpRenewalInstruction, IpRightStatus or IpRightLastChangedBy.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF's Dataverse application users. Per-customer input, never hard-coded.

.PARAMETER OntologyWriterApplicationId
    Application (client) id of the Ontology writer's Dataverse application user. It writes the right's status and the person who
    changed it when a close needs a Decision Record, so IpRightStatus and IpRightLastChangedBy require it with -Apply and -Verify. When
    it is passed, it must hold the writer profile; when it is not, it counts as another member. This script changes no membership.

.PARAMETER SolutionUniqueName
    The unmanaged solution carrying the profiles and the IP tables. Default SpaarkeMaster.

.PARAMETER BffWritesRenewalRowAsApp
    IpRenewalRow: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffRefusesGenericInstructionWrites
    IpRenewalInstruction: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffStageChangeWritesAsApp
    IpRightStatus: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffWritesKeyChangePersonAsApp
    IpRightLastChangedBy: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER Apply
    Write mode. Without it the script never writes.

.PARAMETER Verify
    Read-only check with a pass/fail exit code (1 names each gap). Cannot be combined with -Apply or -Revert.

.PARAMETER Revert
    Makes this target's columns, and no others, not field-secured again, and publishes. A dry run unless -Apply is also passed. The
    profiles, their members and their permission rows stay.

.EXAMPLE
    .\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target IpRenewalRow -BffApplicationIds <ids>
    Dry run: every precondition, everything that writes one of the columns, and each step's state; zero writes.

.EXAMPLE
    .\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target IpRightStatus -BffApplicationIds <ids> `
        -OntologyWriterApplicationId <id> -BffStageChangeWritesAsApp -Apply

.EXAMPLE
    .\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target IpRightStatus -BffApplicationIds <ids> -Revert -Apply

.NOTES
    projects/spaarke-ip-module-r1/notes/defer-issues.md, DEF-40. Live -Apply and -Revert -Apply = owner-approved steps. Auth: the
    operator's own az CLI identity (System Administrator in the environment). No secrets.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [Parameter(Mandatory)][ValidateSet('IpRenewalRow', 'IpRenewalInstruction', 'IpRightStatus', 'IpRightLastChangedBy')][string]$Target,
    [Parameter(Mandatory)][string[]]$BffApplicationIds,
    [string]$OntologyWriterApplicationId,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$BffWritesRenewalRowAsApp,
    [switch]$BffRefusesGenericInstructionWrites,
    [switch]$BffStageChangeWritesAsApp,
    [switch]$BffWritesKeyChangePersonAsApp,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Revert
)

$ErrorActionPreference = 'Stop'
$engine = Join-Path $PSScriptRoot 'Set-DocumentPointerFieldSecurity.ps1'
$arguments = @{
    EnvironmentUrl     = $EnvironmentUrl
    BffApplicationIds  = $BffApplicationIds
    Target             = $Target
    SolutionUniqueName = $SolutionUniqueName
}
if ($OntologyWriterApplicationId) { $arguments.OntologyWriterApplicationId = $OntologyWriterApplicationId }
if ($BffWritesRenewalRowAsApp) { $arguments.BffWritesRenewalRowAsApp = $true }
if ($BffRefusesGenericInstructionWrites) { $arguments.BffRefusesGenericInstructionWrites = $true }
if ($BffStageChangeWritesAsApp) { $arguments.BffStageChangeWritesAsApp = $true }
if ($BffWritesKeyChangePersonAsApp) { $arguments.BffWritesKeyChangePersonAsApp = $true }
if ($Apply) { $arguments.Apply = $true }
if ($Verify) { $arguments.Verify = $true }
if ($Revert) { $arguments.Revert = $true }

& $engine @arguments
exit $LASTEXITCODE
