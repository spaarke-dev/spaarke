<#
.SYNOPSIS
    Test fixture for tests/scripts/Deploy-EbillingBillingAdminRole.Tests.ps1 (ebilling-r1 ISS-084): runs
    scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 in THIS process against a fake Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod (and `az`, Start-Sleep) are replaced by global functions, so the module's own Invoke-Dv reaches the fake. The
    fake holds the state the script leaves on dev: the Billing Administrator with every grant of
    config/billing-admin-role-grants.json, Core User with the O-6 Reads, nobody reading rule sets but the Billing Administrator, and one
    flagged-external user holding no role. -Change alters what the Billing Administrator holds. AddPrivilegesRole is applied to the
    state; any other write, and any GET the fake does not know, throws.

    Prints the script's output, then "RUNNER-EXIT: n", one "RUNNER-ADD: name depth" per privilege added and one
    "RUNNER-HOLDS: name depth" per privilege of the Billing Administrator on a rate card table at the end.

.PARAMETER Change
    'name=Depth' gives the Billing Administrator that privilege at that depth; 'name=' takes it away. Comma-separated.

.PARAMETER TimekeeperSchema
    The schema name the fake gives sprk_timekeeper.
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('Apply', 'WhatIf', 'Verify')][string]$Mode = 'Verify',
    [string]$Change = '',
    [string]$TimekeeperSchema = 'sprk_Timekeeper'
)

function global:az { $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

$grants = Get-Content -Raw (Join-Path $PSScriptRoot '..' '..' '..' 'config' 'billing-admin-role-grants.json') | ConvertFrom-Json
$global:FakeRoot = '00000000-0000-4000-8000-000000000001'
$global:FakeRoles = [ordered]@{
    $grants.role.name     = $grants.role.id
    'Spaarke Core User'   = '00000000-0000-4000-8000-0000000000a1'
    'Spaarke Basic User'  = '00000000-0000-4000-8000-0000000000a2'
}
$global:FakeBillingRole = $grants.role.id
$global:FakeSchemas = @{
    sprk_ruleset = 'sprk_ruleset'; sprk_policy = 'sprk_Policy'; sprk_policyversion = 'sprk_PolicyVersion'; sprk_procedure = 'sprk_procedure'
    sprk_procedureversion = 'sprk_procedureversion'; sprk_procedureassignment = 'sprk_procedureassignment'; sprk_storedfile = 'sprk_storedfile'
    sprk_ratecard = 'sprk_ratecard'; sprk_ratecardrate = 'sprk_ratecardrate'; sprk_timekeeper = $TimekeeperSchema
}
# privilege name (any casing) <-> id
$global:FakePrivileges = @{}
$global:FakeNames = @{}
$n = 0
foreach ($schema in $global:FakeSchemas.Values) {
    foreach ($verb in 'Create', 'Read', 'Write', 'Delete', 'Append', 'AppendTo', 'Assign', 'Share') {
        $id = '00000000-0000-4000-9000-{0:x12}' -f (++$n)
        $global:FakePrivileges["prv$verb$schema"] = $id; $global:FakeNames[$id] = "prv$verb$schema"
    }
}
$global:FakeHeld = @{}   # role id -> privilege id -> depth
foreach ($r in $global:FakeRoles.Values) { $global:FakeHeld[$r] = @{} }
$billing = $global:FakeHeld[$global:FakeBillingRole]
foreach ($t in $grants.adminTables) { foreach ($v in $grants.adminVerbs) { $billing[$global:FakePrivileges["prv$($v.verb)$($t.schemaName)"]] = $v.depth } }
foreach ($g in @($grants.procedureGrants) + @($grants.rateCardGrants)) { $billing[$global:FakePrivileges["prv$($g.verb)$($g.table)"]] = $g.depth }
foreach ($g in $grants.coreUser.grants) { $global:FakeHeld[$global:FakeRoles['Spaarke Core User']][$global:FakePrivileges["prv$($g.verb)$($g.table)"]] = $g.depth }
foreach ($c in @($Change -split ',' | Where-Object { $_ })) {
    $name, $depth = $c -split '=', 2
    $id = $global:FakePrivileges[$name]
    if (-not $id) { throw "FAKE: unknown privilege '$name'" }
    if ($depth) { $billing[$id] = $depth } else { $billing.Remove($id) }
}
$global:FakeAdds = [System.Collections.Generic.List[string]]::new()

function global:New-FakeRoleRow([string]$Name) {
    $id = $global:FakeRoles[$Name]
    [pscustomobject]@{ roleid = $id; name = $Name; description = 'fake'; _businessunitid_value = $global:FakeRoot; _parentrootroleid_value = $id }
}
function global:New-FakePage($Rows) { [pscustomobject]@{ value = @($Rows) } }

function global:Invoke-RestMethod {
    [CmdletBinding()]
    param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, [string]$ContentType)
    $p = $Uri -replace '^https://[^/]+/api/data/v9\.2/', ''
    if ($Method -ne 'GET') {
        if ($p -match '^roles\(([0-9a-f-]+)\)/Microsoft\.Dynamics\.CRM\.AddPrivilegesRole$') {
            foreach ($a in ($Body | ConvertFrom-Json).Privileges) {
                $global:FakeHeld[$Matches[1]][$a.PrivilegeId] = $a.Depth
                $global:FakeAdds.Add("$($global:FakeNames[$a.PrivilegeId]) $($a.Depth)")
            }
            return $null
        }
        throw "FAKE: unexpected $Method $p"
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)" -and $global:FakeSchemas.ContainsKey($Matches[1])) {
        return [pscustomobject]@{ SchemaName = $global:FakeSchemas[$Matches[1]]; OwnershipType = 'UserOwned' }
    }
    if ($p -match "^privileges\?.*endswith\(name,'(\w+)'\)$") {
        $end = $Matches[1]
        return New-FakePage @($global:FakeNames.Keys | Where-Object { $global:FakeNames[$_] -like "*$end" } | ForEach-Object {
                [pscustomobject]@{ name = $global:FakeNames[$_]; privilegeid = $_; canbebasic = $true; canbedeep = $true; canbeglobal = $true } })
    }
    if ($p -match '^RetrieveRolePrivilegesRole\(RoleId=([0-9a-f-]+)\)$') {
        $held = $global:FakeHeld[$Matches[1]]
        return [pscustomobject]@{ RolePrivileges = @($held.Keys | ForEach-Object { [pscustomobject]@{ PrivilegeId = $_; PrivilegeName = $global:FakeNames[$_]; Depth = $held[$_] } }) }
    }
    if ($p -like 'businessunits?*') { return New-FakePage @([pscustomobject]@{ businessunitid = $global:FakeRoot }) }
    if ($p -like 'solutions?*') { return New-FakePage @([pscustomobject]@{ solutionid = '00000000-0000-4000-8000-0000000000f1'; ismanaged = $false }) }
    if ($p -like 'solutioncomponents?*') { return New-FakePage @([pscustomobject]@{ objectid = $global:FakeBillingRole; componenttype = 20; rootcomponentbehavior = 0 }) }
    if ($p -match "^roles\?.*name eq '([^']+)'$") { return New-FakePage @(if ($global:FakeRoles.Contains($Matches[1])) { New-FakeRoleRow $Matches[1] }) }
    if ($p -match '^roles\?.*_parentrootroleid_value eq') { return New-FakePage @() }   # no business-unit copies
    if ($p -match '^roles\(([0-9a-f-]+)\)/(team|systemuser)roles_association\?') { return New-FakePage @() }
    if ($p -match '^roles\(([0-9a-f-]+)\)\?') { $id = $Matches[1]; return New-FakeRoleRow @($global:FakeRoles.Keys | Where-Object { $global:FakeRoles[$_] -eq $id })[0] }
    if ($p -like 'systemusers?*sprk_isexternal eq true') { return New-FakePage @([pscustomobject]@{ systemuserid = 'external-1'; _businessunitid_value = 'external-bu' }) }
    if ($p -match '^systemusers\(external-1\)/') { return New-FakePage @() }
    if ($p -like 'teams?*') { return New-FakePage @() }
    if ($p -match '^roleprivilegescollection\?\$filter=privilegeid eq ([0-9a-f-]+)&') {
        $priv = $Matches[1]
        $mask = @{ Basic = 1; Local = 2; Deep = 4; Global = 8 }
        return New-FakePage @($global:FakeHeld.Keys | Where-Object { $global:FakeHeld[$_].ContainsKey($priv) } | ForEach-Object {
                [pscustomobject]@{ roleid = $_; privilegedepthmask = $mask[$global:FakeHeld[$_][$priv]] } })
    }
    throw "FAKE: unexpected GET $p"
}

switch ($Mode) {
    'Apply' { & $ScriptPath }
    'WhatIf' { & $ScriptPath -WhatIf }
    'Verify' { & $ScriptPath -Verify }
}
"RUNNER-EXIT: $LASTEXITCODE"
$global:FakeAdds | ForEach-Object { "RUNNER-ADD: $_" }
foreach ($id in $billing.Keys) { if ($global:FakeNames[$id] -match 'sprk_(ratecard|ratecardrate|timekeeper)$') { "RUNNER-HOLDS: $($global:FakeNames[$id]) $($billing[$id])" } }
