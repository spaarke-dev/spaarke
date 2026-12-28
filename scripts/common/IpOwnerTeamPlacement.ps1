# scripts/common/IpOwnerTeamPlacement.ps1
# ---------------------------------------------------------------------------
# IP owner team business-unit placement (spaarke-ip-module-r1 task 046).
#
# Where the owner team "Spaarke IP Users" lives, as pure functions over the business-unit list the Web API returns
# (businessunitid, _parentbusinessunitid_value), so a Pester test can run them on a synthetic tree
# (tests/scripts/IpOwnerTeamPlacement.Tests.ps1) and Set-IpPartySchema.ps1 asks the same code.
#
#   - The team belongs in the environment's customer business unit: a direct child of the root that is none of the
#     reserved units (Secure Record, the ontology writer's, External Collaborators, Direct messages). This is how
#     Set-CustomerOwnerTeams.ps1 finds the customer's top unit; the reserved ids come from the same helpers it uses.
#   - The root is used only when no customer unit exists, and then the team holds no role.
#   - The team's business unit is never the Secure Record unit, one of its ancestors or a unit inside its subtree (Assert-IpOwnerTeamPlacement).
#
# Enforced by: this file's assertion (called by Set-IpPartySchema.ps1 before the team is created, moved or given a role),
# tests/scripts/IpOwnerTeamPlacement.Tests.ps1, and IpOwnerTeamPlacementGuardTests (Spaarke.ArchTests) over the script.
# Read-only: nothing here calls Dataverse.

function ConvertTo-IpBusinessUnitId {
    param($Value)
    if ($null -eq $Value -or "$Value" -eq '') { return $null }
    return ([string]$Value).ToLowerInvariant()
}

# The strict ancestors of a business unit, nearest first, and whether the walk reached the root (a unit with no parent).
# Complete is $false when the unit or one of its parents is not in the list, or the parents loop: the caller fails closed.
function Get-IpBusinessUnitAncestry {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Units, [Parameter(Mandatory)][string]$BusinessUnitId)
    $parent = @{}
    foreach ($u in $Units) { $parent[(ConvertTo-IpBusinessUnitId $u.businessunitid)] = ConvertTo-IpBusinessUnitId $u._parentbusinessunitid_value }
    $ancestors = [System.Collections.Generic.List[string]]::new()
    $seen = @{}
    $current = ConvertTo-IpBusinessUnitId $BusinessUnitId
    $complete = $false
    while ($current) {
        if (-not $parent.ContainsKey($current) -or $seen.ContainsKey($current)) { break }
        $seen[$current] = $true
        $next = $parent[$current]
        if (-not $next) { $complete = $true; break }
        $ancestors.Add($next)
        $current = $next
    }
    return [pscustomobject]@{ Ancestors = $ancestors.ToArray(); Complete = $complete }
}

# The strict ancestors of a business unit, nearest first (see Get-IpBusinessUnitAncestry for an incomplete walk).
function Get-IpBusinessUnitAncestors {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Units, [Parameter(Mandatory)][string]$BusinessUnitId)
    return (Get-IpBusinessUnitAncestry -Units $Units -BusinessUnitId $BusinessUnitId).Ancestors
}

# $true when the team's business unit is acceptable: not the Secure Record unit, not one of its ancestors and not inside its subtree
# (any descendant). Anything that cannot be decided (a missing id, a unit or parent that is not in the list, a parent loop) is $false (fail closed).
function Test-IpOwnerTeamPlacement {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Units,
        [string]$TeamBusinessUnitId,
        [string]$SecureBusinessUnitId
    )
    $team = ConvertTo-IpBusinessUnitId $TeamBusinessUnitId
    $secure = ConvertTo-IpBusinessUnitId $SecureBusinessUnitId
    if (-not $team -or -not $secure) { return $false }
    if ($team -eq $secure) { return $false }
    $secureWalk = Get-IpBusinessUnitAncestry -Units $Units -BusinessUnitId $secure
    $teamWalk = Get-IpBusinessUnitAncestry -Units $Units -BusinessUnitId $team
    if (-not $secureWalk.Complete -or -not $teamWalk.Complete) { return $false }
    if ($team -in @($secureWalk.Ancestors)) { return $false }
    return ($secure -notin @($teamWalk.Ancestors))
}

function Assert-IpOwnerTeamPlacement {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Units,
        [string]$TeamBusinessUnitId,
        [string]$SecureBusinessUnitId
    )
    if (-not (Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $TeamBusinessUnitId -SecureBusinessUnitId $SecureBusinessUnitId)) {
        throw "IP owner team business-unit placement refused: the team's business unit ('$TeamBusinessUnitId') must not be the Secure Record business unit ('$SecureBusinessUnitId'), one of its ancestors or a unit inside it. Nothing was changed."
    }
}

# The business unit the team belongs in.
#   Customer  - exactly one customer top unit (or the requested one): BusinessUnitId is its id.
#   RootOnly  - no customer unit exists: BusinessUnitId is the root; the caller creates the team there and grants no role.
#   Ambiguous - several customer top units and none requested: Candidates lists them; the caller stops.
#   Refused   - the requested unit is not a customer top unit (root, reserved, not a direct child of the root, unknown).
function Resolve-IpTeamBusinessUnit {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Units,
        [Parameter(Mandatory)][string]$RootId,
        [Parameter(Mandatory)][string]$SecureId,
        # The ontology writer's, External Collaborators and Direct-message units (any that exist).
        [string[]]$ReservedIds = @(),
        # -CustomerBusinessUnitId, already resolved by the caller (by id or by Dataverse's own name filter).
        [string]$RequestedId
    )
    $root = ConvertTo-IpBusinessUnitId $RootId
    $excluded = @(@($SecureId) + @($ReservedIds) | ForEach-Object { ConvertTo-IpBusinessUnitId $_ } | Where-Object { $_ })
    $tops = @($Units | Where-Object {
            (ConvertTo-IpBusinessUnitId $_._parentbusinessunitid_value) -eq $root -and (ConvertTo-IpBusinessUnitId $_.businessunitid) -notin $excluded
        } | ForEach-Object { ConvertTo-IpBusinessUnitId $_.businessunitid })

    if ($RequestedId) {
        $requested = ConvertTo-IpBusinessUnitId $RequestedId
        if ($requested -in $tops) { return [pscustomobject]@{ Status = 'Customer'; BusinessUnitId = $requested; Candidates = @($requested); Reason = $null } }
        return [pscustomobject]@{ Status = 'Refused'; BusinessUnitId = $null; Candidates = $tops
            Reason = "business unit $RequestedId is not a customer top unit (a direct child of the root that is not a reserved unit)" }
    }
    if ($tops.Count -eq 1) { return [pscustomobject]@{ Status = 'Customer'; BusinessUnitId = $tops[0]; Candidates = $tops; Reason = $null } }
    if ($tops.Count -gt 1) {
        return [pscustomobject]@{ Status = 'Ambiguous'; BusinessUnitId = $null; Candidates = $tops
            Reason = "$($tops.Count) customer top units exist; name the team's unit with -CustomerBusinessUnitName or -CustomerBusinessUnitId" }
    }
    return [pscustomobject]@{ Status = 'RootOnly'; BusinessUnitId = $root; Candidates = @(); Reason = 'no customer business unit exists' }
}
