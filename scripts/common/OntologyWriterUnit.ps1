# scripts/common/OntologyWriterUnit.ps1
# ---------------------------------------------------------------------------
# Reusable helper: keep the RESERVED business units OUT of every "all default teams" field-security profile.
#
# The reserved units (each one's DEFAULT TEAM must be in NO field-security profile, reader or writer; a user inherits its
# unit's default team's profiles):
#   1. "Spaarke Ontology Writer" (customer-provisioning-orchestration-r1 task 267, #2618). The ontology writer's application
#      user sits ALONE in this unit (a direct child of the root). A reader profile on its team would give the writer Read on
#      secured columns it has no business with. H7b (SecureRecordSetupProcedure, procedure version 8) skips the team in
#      S11/S16, refuses it in any profile at S24 (secure_setup.ontology_writer_holds_other_profile, QuarantineRequired) and
#      fails verify when it is in a reader profile. The name is SecureRecordSetupProcedure.OntologyWriterBusinessUnitName
#      (pinned by OntologyWriterUnitScriptGuardTests).
#   2. "External Collaborators" (unified-access-control-r2 task 191d; owner decision OQ-1 (a), 2026-12-06). Every systemuser
#      flagged sprk_isexternal = true sits in this unit. Its team holds no profile at all, not even "Spaarke BFF-Managed
#      Field Readers": flagged users use only the partner SPA, which reads through the BFF app-only, so a reader profile shows
#      them nothing there; the shared reader profile also covers 15 sprk_storedfile columns this team must never read
#      (ebilling 088); and for a licensed user who calls the Web API directly, fewer readable columns is safer. The name is
#      businessUnit.name in config/external-collaborator-role.json (the one place task 191d defines it); a caller that already
#      takes the name (-ExternalBusinessUnitName) passes it through -ExternalCollaboratorsBusinessUnitName.
#   H7b does NOT yet skip unit 2 at S11/S16 (another project's code; reported, not changed here).
#
# The operator scripts that add "every default team" to a profile, or check that every default team holds one, follow the
# same rule through this file:
#   - the apply loop never adds a reserved unit's team;
#   - "every default team is on the profile" does not demand it;
#   - a reserved unit's team found ON a profile is a FAIL in every mode (reported, never removed: removing it is an operator step).
# The function names still say "OntologyWriterUnit" (every caller keeps working unchanged); they cover the whole reserved set.
#
# Usage:
#   . (Join-Path $PSScriptRoot 'common/OntologyWriterUnit.ps1')
#   $split = Split-DvDefaultTeamsByOntologyWriterUnit -Api $Api -Headers $headers `
#       -DefaultTeams @((Invoke-DvGet 'teams?$select=teamid,name,_businessunitid_value&$filter=isdefault eq true').value)
#   $split.ReaderTeams       -> the default teams that belong on a reader profile (every one but the reserved units')
#   $split.WriterUnitTeams   -> the reserved units' default team(s): must NOT be on any profile
#   Get-DvOntologyWriterUnitTeamsOnProfile -Api $Api -Headers $headers -ProfileId $readerId -WriterUnitTeams $split.WriterUnitTeams
#     -> the reserved units' teams that ARE on the profile (each one is a FAIL)
#   Get-DvReservedUnitOfTeam -Split $split -Team $t
#     -> the reserved unit a team belongs to (.Name, .Label, .Reason), for the FAIL line
# Read-only. A failed read throws; two business units with a reserved name throw (which one is reserved is not guessable,
# and the check must not pass on a guess); a reserved unit that does not exist is fine (nothing to leave out). A missing or
# nameless config/external-collaborator-role.json throws (fail closed: without the name the team would be demanded).
# ---------------------------------------------------------------------------

# No Set-StrictMode here: this file is dot-sourced, so it would change the CALLING script's mode.

$OntologyWriterBusinessUnitName = 'Spaarke Ontology Writer'

# The External Collaborators unit's name, from its one definition (task 191d). $ConfigPath overrides the file (tests).
function Get-DvExternalCollaboratorsBusinessUnitName {
    param([string]$ConfigPath)

    if (-not $ConfigPath) {
        $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        $ConfigPath = Join-Path (Join-Path $repoRoot 'config') 'external-collaborator-role.json'
    }
    if (-not (Test-Path -LiteralPath $ConfigPath)) {
        throw "The External Collaborators definition '$ConfigPath' is missing (task 191d): its business unit's default team cannot be kept out of the field-security profiles without its name. Nothing was changed."
    }
    $name = (Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json).businessUnit.name
    if (-not $name) { throw "'$ConfigPath' names no businessUnit.name (task 191d). Nothing was changed." }
    return [string]$name
}

# The id of the ONE business unit with this reserved name (lower case), or $null when none exists. Two or more throw.
function Get-DvReservedBusinessUnitId {
    param(
        [Parameter(Mandatory)][string]$Api,
        [Parameter(Mandatory)][hashtable]$Headers,
        [Parameter(Mandatory)][string]$Name,
        # Who the unit holds, for the duplicate message.
        [Parameter(Mandatory)][string]$Holds
    )

    $filter = "name eq '$($Name.Replace("'", "''"))'"
    $units = @((Invoke-RestMethod -Uri "$Api/businessunits?`$select=businessunitid,name&`$filter=$filter" -Headers $Headers -Method Get).value)
    if ($units.Count -gt 1) {
        throw "Found $($units.Count) business units named '$Name' ($(($units | ForEach-Object { $_.businessunitid }) -join ', ')). Exactly one may exist: it holds $Holds. Resolve the duplicate by hand before running this script; nothing was changed."
    }
    if ($units.Count -eq 0) { return $null }
    return $units[0].businessunitid.ToString().ToLowerInvariant()
}

function Get-DvOntologyWriterBusinessUnitId {
    param(
        [Parameter(Mandatory)][string]$Api,
        [Parameter(Mandatory)][hashtable]$Headers
    )

    return Get-DvReservedBusinessUnitId -Api $Api -Headers $Headers -Name $OntologyWriterBusinessUnitName -Holds 'the ontology writer alone'
}

function Split-DvDefaultTeamsByOntologyWriterUnit {
    param(
        [Parameter(Mandatory)][string]$Api,
        [Parameter(Mandatory)][hashtable]$Headers,
        # Default teams as the Web API returns them; each must carry _businessunitid_value (select it).
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$DefaultTeams,
        # The External Collaborators unit's name; default: businessUnit.name in config/external-collaborator-role.json.
        [string]$ExternalCollaboratorsBusinessUnitName
    )

    if (-not $ExternalCollaboratorsBusinessUnitName) { $ExternalCollaboratorsBusinessUnitName = Get-DvExternalCollaboratorsBusinessUnitName }

    $writerUnitId = Get-DvOntologyWriterBusinessUnitId -Api $Api -Headers $Headers
    $externalUnitId = Get-DvReservedBusinessUnitId -Api $Api -Headers $Headers -Name $ExternalCollaboratorsBusinessUnitName -Holds 'every flagged external user'
    $reservedUnits = @(
        [pscustomobject]@{
            Name = $OntologyWriterBusinessUnitName; BusinessUnitId = $writerUnitId; Label = 'ontology writer business unit'
            Reason = "the ontology writer's unit team must be in NO field-security profile (H7b S24 refuses it)"
        }
        [pscustomobject]@{
            Name = $ExternalCollaboratorsBusinessUnitName; BusinessUnitId = $externalUnitId; Label = 'External Collaborators business unit'
            Reason = "the External Collaborators unit's team must be in NO field-security profile (owner decision OQ-1 (a), 2026-12-06)"
        }
    )

    $readerTeams = [System.Collections.Generic.List[object]]::new()
    $writerUnitTeams = [System.Collections.Generic.List[object]]::new()
    foreach ($t in $DefaultTeams) {
        # A hashtable (as the tests' fakes answer) or the PSCustomObject Invoke-RestMethod returns.
        $unitId = if ($t -is [System.Collections.IDictionary]) { $t['_businessunitid_value'] } elseif ($t.PSObject.Properties['_businessunitid_value']) { $t._businessunitid_value } else { $null }
        if (-not $unitId) { throw "A default team ('$($t.name)', $($t.teamid)) was read without _businessunitid_value; the query must select it." }
        $unitId = $unitId.ToString().ToLowerInvariant()
        if (@($reservedUnits | Where-Object { $_.BusinessUnitId -and $_.BusinessUnitId -eq $unitId }).Count -gt 0) { $writerUnitTeams.Add($t) } else { $readerTeams.Add($t) }
    }

    [pscustomobject]@{
        WriterBusinessUnitId = $writerUnitId
        ExternalCollaboratorsBusinessUnitId = $externalUnitId
        ReservedUnits = $reservedUnits
        ReaderTeams = $readerTeams.ToArray()
        # Every reserved unit's default team (the name is historical: it held the ontology writer unit's only).
        WriterUnitTeams = $writerUnitTeams.ToArray()
    }
}

# The reserved unit (.Name, .Label, .Reason) a team of $Split.WriterUnitTeams belongs to.
function Get-DvReservedUnitOfTeam {
    param(
        [Parameter(Mandatory)]$Split,
        [Parameter(Mandatory)]$Team
    )

    $unitId = if ($Team -is [System.Collections.IDictionary]) { $Team['_businessunitid_value'] } else { $Team._businessunitid_value }
    $unitId = "$unitId".ToLowerInvariant()
    $unit = @($Split.ReservedUnits | Where-Object { $_.BusinessUnitId -and $_.BusinessUnitId -eq $unitId }) | Select-Object -First 1
    if (-not $unit) { throw "Team '$($Team.name)' ($($Team.teamid)) is not a reserved business unit's default team." }
    return $unit
}

function Get-DvOntologyWriterUnitTeamsOnProfile {
    param(
        [Parameter(Mandatory)][string]$Api,
        [Parameter(Mandatory)][hashtable]$Headers,
        # The profile's id; $null (the profile does not exist yet) answers nothing.
        [AllowNull()][AllowEmptyString()]$ProfileId,
        # The reserved units' default teams ($split.WriterUnitTeams).
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$WriterUnitTeams
    )

    if (-not $ProfileId -or $WriterUnitTeams.Count -eq 0) { return @() }
    $onProfile = @((Invoke-RestMethod -Uri "$Api/fieldsecurityprofiles($ProfileId)/teamprofiles_association?`$select=teamid" -Headers $Headers -Method Get).value |
        ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
    return @($WriterUnitTeams | Where-Object { $onProfile -contains $_.teamid.ToString().ToLowerInvariant() })
}
