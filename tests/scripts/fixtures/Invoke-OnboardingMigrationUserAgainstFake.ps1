<#
.SYNOPSIS
    Test fixture for tests/scripts/OnboardingMigrationRole.Tests.ps1 (spaarke-data-onboarding-r1 task 021): runs
    scripts/onboarding/Set-OnboardingMigrationUser.ps1 -VerifyRoles in THIS process against a fake Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod, az and Start-Sleep are replaced by global functions, so the shared module's Invoke-Dv reaches the fake. A GET the
    fake does not know throws; every other method is counted and refused. Prints the script's output, then "RUNNER-EXIT: code",
    "RUNNER-GET: count" and "RUNNER-NONGET: count".

.PARAMETER With
    ''               the planned world: the migration role held directly, "Spaarke Basic User" through the unit's default team.
    ExtraOnPage2     a role that is not planned, on the second page of the default team's roles.
    RolesUnreadable  the default team's roles answer HTTP 403.
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('', 'ExtraOnPage2', 'RolesUnreadable')][string]$With = '',
    [string]$Url = 'https://spaarkedev1.crm.dynamics.com',
    [switch]$Apply,
    [switch]$NoVerifyRoles
)

function global:az { $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

$global:W = @{
    Get = 0; NonGet = 0; With = $With; Base = "$Url/api/data/v9.2/"
    Migration = '743346f6-f4ef-4fcc-b6b0-b7185a301e82'; Basic = '11f93c04-ddf6-f011-8406-7c1e520aa4df'
    Unit = '00000000-0000-0000-0000-0000000000b1'; Team = '00000000-0000-0000-0000-0000000000d0'
}

function global:Invoke-RestMethod {
    param($Uri, $Method = 'GET', $Headers, $Body, $ContentType)
    $w = $global:W
    if ($Method -ne 'GET') { $w.NonGet++; throw "FAKE: $Method refused" }
    $w.Get++
    if (-not ([string]$Uri).StartsWith($w.Base)) { throw "FAKE: unexpected address $Uri" }
    $p = ([string]$Uri).Substring($w.Base.Length)
    $page = { param($rows) [pscustomobject]@{ value = @($rows) } }
    $role = { param($id, $name, $root) [pscustomobject]@{ roleid = $id; name = $name; _parentrootroleid_value = $root; isinherited = 1; _businessunitid_value = $global:W.Unit } }
    $team = [pscustomobject]@{ teamid = $w.Team; name = 'Main unit'; isdefault = $true; teamtype = 0; _businessunitid_value = $w.Unit }
    if ($p -match '^systemusers\?') { return & $page ([pscustomobject]@{ systemuserid = 'u-1'; fullname = 'onboarding job'; _businessunitid_value = $w.Unit; azureactivedirectoryobjectid = 'o-1'; isdisabled = $false }) }
    if ($p -match '/systemuserroles_association') { return & $page (& $role 'mig-copy' 'Spaarke Onboarding Migration' $w.Migration) }
    if ($p -match '/teammembership_association' -or $p -match '^teams\?') { return & $page $team }
    if ($p -match '/teamroles_association') {
        if ($w.With -eq 'RolesUnreadable') { throw 'FAKE: HTTP 403' }
        $answer = & $page (& $role 'basic-copy' 'Spaarke Basic User' $w.Basic)
        if ($w.With -eq 'ExtraOnPage2') { $answer | Add-Member -NotePropertyName '@odata.nextLink' -NotePropertyValue "$($w.Base)page2" }
        return $answer
    }
    if ($p -eq 'page2') { return & $page (& $role 'extra-copy' 'Extra Role' 'extra-root') }
    if ($p -match "^EntityDefinitions\?.*LogicalName eq '([^']+)'") { return & $page ([pscustomobject]@{ LogicalName = $Matches[1]; SchemaName = $Matches[1] }) }
    if ($p -match '^RetrieveRolePrivilegesRole\(') { return [pscustomobject]@{ RolePrivileges = @([pscustomobject]@{ PrivilegeName = 'prvReadcontact'; Depth = 'Deep' }) } }
    if ($p -match '/Microsoft\.Dynamics\.CRM\.RetrieveUserSetOfPrivilegesByNames\(PrivilegeNames=@p1\)\?@p1=(.+)$') {
        return [pscustomobject]@{ RolePrivileges = @([Uri]::UnescapeDataString($Matches[1]) | ConvertFrom-Json | ForEach-Object { [pscustomobject]@{ PrivilegeName = $_; Depth = 'Global' } }) }
    }
    throw "FAKE: unexpected GET $p"
}

$call = @{ EnvironmentUrl = $Url; ClientId = '11111111-1111-1111-1111-111111111111' }
if (-not $NoVerifyRoles) { $call.VerifyRoles = $true }
if ($Apply) { $call.Apply = $true }
& $ScriptPath @call
"RUNNER-EXIT: $LASTEXITCODE"
"RUNNER-GET: $($global:W.Get)"
"RUNNER-NONGET: $($global:W.NonGet)"
