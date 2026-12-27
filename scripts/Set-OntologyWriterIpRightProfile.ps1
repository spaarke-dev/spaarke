#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Puts the field-security profile "Spaarke Ontology Writer IP Right Writers" into an environment that holds SpaarkeMaster unmanaged,
    under its fixed id, in the solution, with the Ontology writer as its one member (spaarke-ip-module-r1 DEF-40). Dry run by default.

.DESCRIPTION
    An environment that imports SpaarkeMaster gets the profile from the package and the member from a provisioning run (step S24). The
    environment where the unmanaged solution lives imports nothing, so it needs this script once, before
    Set-IpFieldSecurity.ps1 -Target IpRightStatus, which requires the profile and never creates it.

    The profile is created WITHOUT permissions: Set-IpFieldSecurity.ps1 grants them, column by column, as it secures the columns.
    Name, description and id are read from src/dataverse/solutions/SpaarkeMaster/Other/FieldSecurityProfiles.xml.

    MODES
      (default)  Dry run: checks everything and prints what -Apply would write. Zero writes.
      -Apply     Creates the profile, puts it into the solution and adds the member: only what is missing. Refuses, with nothing written,
                 when any check fails. Then reads everything back.
      -Verify    Read-only. Exit 0 when nothing is missing and no check fails; exit 1 otherwise.

    WHAT IT CHECKS
      (p1) The solution source has exactly one profile of the name, with an id.
      (p2) The solution exists and is unmanaged.
      (p3) No other profile has the name, and no other profile has the id.
      (p4) The application id belongs to exactly one enabled application user, that user itself holds the role 'Spaarke Ontology Service',
           and it is none of -BffApplicationIds: the role alone does not tell the two identities apart.
      (p5) Nobody else is a member: no other user, no team.
      (p6) A profile without its member has no permissions yet: adding the member would hand them over unseen.

    The output holds counts and codes, never the name of a person, a team or an application user.

.PARAMETER EnvironmentUrl
    Dataverse environment URL, e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER OntologyWriterApplicationId
    The application (client) id of the Ontology writer's application user in this environment.

.PARAMETER BffApplicationIds
    The application (client) ids of the BFF in this environment, all of them. None may be the Ontology writer's.

.PARAMETER SolutionUniqueName
    The unmanaged solution that carries the profile. Default SpaarkeMaster.

.EXAMPLE
    .\Set-OntologyWriterIpRightProfile.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -OntologyWriterApplicationId <client id> -BffApplicationIds <client id>, <client id>
    Dry run.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [Parameter(Mandatory)][Guid]$OntologyWriterApplicationId,
    [Parameter(Mandatory)][Guid[]]$BffApplicationIds,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
if ($OntologyWriterApplicationId -in $BffApplicationIds) { throw '-OntologyWriterApplicationId is also one of the -BffApplicationIds: the BFF and the Ontology writer are two identities.' }
if ($SolutionUniqueName -notmatch '^[A-Za-z0-9_]+$') { throw '-SolutionUniqueName is not a solution name.' }
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')

$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$ProfileName = 'Spaarke Ontology Writer IP Right Writers'
$WriterRoleName = 'Spaarke Ontology Service'
$ProfileComponentType = 70

# (p1) The profile as the package ships it.
$sourcePath = Join-Path $PSScriptRoot '../src/dataverse/solutions/SpaarkeMaster/Other/FieldSecurityProfiles.xml'
$source = @(([xml](Get-Content -LiteralPath $sourcePath -Raw -Encoding UTF8)).FieldSecurityProfiles.FieldSecurityProfile | Where-Object { $_.name -ceq $ProfileName })
if ($source.Count -ne 1) { throw "(p1) the solution source has $($source.Count) profile(s) named '$ProfileName'; exactly one is required." }
$ProfileId = ([Guid]$source[0].fieldsecurityprofileid).ToString()

$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for this environment. Run 'az login' and retry." }
$headers = @{
    Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'
    'Content-Type' = 'application/json; charset=utf-8'; Consistency = 'Strong' # a read after a write must see it
}
function Get-DvAll([string]$Path) {
    $next = "$Api/$Path"
    while ($next) {
        $page = Invoke-RestMethod -Uri $next -Headers $headers -Method Get
        if ($null -eq $page -or $null -eq $page.PSObject.Properties['value']) { throw 'Dataverse answered a read without a list.' }
        $page.value
        $link = $page.PSObject.Properties['@odata.nextLink']
        $next = if ($link) { $link.Value } else { $null }
    }
}
function Invoke-DvPost([string]$Path, $Body, [hashtable]$Extra = @{}) {
    Invoke-RestMethod -Uri "$Api/$Path" -Headers ($headers + $Extra) -Method Post -Body ($Body | ConvertTo-Json -Depth 5) | Out-Null
}

# Reads the environment once: what fails, and which of the three things are missing.
function Read-State {
    $state = @{ Failed = 0; Missing = [System.Collections.Generic.List[string]]::new(); WriterId = $null }
    function Report([string]$Level, [string]$Text) {
        Write-Host ('{0,-8} {1}' -f $Level, $Text)
        if ($Level -eq 'FAIL') { $state.Failed++ }
    }
    Report 'OK' "(p1) the solution source has the profile once, id $ProfileId"

    $solution = @(Get-DvAll "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'")
    if ($solution.Count -ne 1) { Report 'FAIL' "(p2) solution '$SolutionUniqueName' not found" }
    elseif ($solution[0].ismanaged) { Report 'FAIL' "(p2) solution '$SolutionUniqueName' is managed here: this environment gets the profile from the package" }
    else { Report 'OK' "(p2) solution '$SolutionUniqueName' is unmanaged" }

    $found = @(Get-DvAll "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$ProfileName' or fieldsecurityprofileid eq $ProfileId")
    $own = @($found | Where-Object { [Guid]$_.fieldsecurityprofileid -eq [Guid]$ProfileId -and $_.name -ceq $ProfileName })
    if ($found.Count -gt $own.Count) { Report 'FAIL' "(p3) $($found.Count - $own.Count) other profile(s) have this name or this id; nothing is changed until that is settled" }
    else { Report 'OK' '(p3) no other profile has the name or the id' }

    $users = @(Get-DvAll "systemusers?`$select=systemuserid,isdisabled&`$filter=applicationid eq $OntologyWriterApplicationId")
    if ($users.Count -ne 1) { Report 'FAIL' "(p4) $($users.Count) application user(s) have -OntologyWriterApplicationId; exactly one is required" }
    elseif ($users[0].isdisabled) { Report 'FAIL' '(p4) the application user is disabled' }
    elseif (@(Get-DvAll "systemusers($($users[0].systemuserid))/systemuserroles_association?`$select=name" | Where-Object { $_.name -ceq $WriterRoleName }).Count -eq 0) {
        Report 'FAIL' "(p4) the application user does not hold '$WriterRoleName': it is not the Ontology writer"
    }
    else { $state.WriterId = "$($users[0].systemuserid)"; Report 'OK' "(p4) one enabled application user, and it holds '$WriterRoleName'" }

    if ($own.Count -eq 0) {
        $state.Missing.AddRange([string[]]('Profile', 'Solution', 'Member'))
        return $state
    }
    Report 'OK' 'the profile exists under its fixed id'

    if ($solution.Count -eq 1) {
        $membership = Get-DvSolutionMembership -Api $Api -Headers $headers -SolutionId $solution[0].solutionid
        if (Test-DvInSolution -Membership $membership -ComponentId $ProfileId) { Report 'OK' "the profile is in '$SolutionUniqueName'" }
        else { $state.Missing.Add('Solution') }
    }

    $members = @(Get-DvAll "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association?`$select=systemuserid" | ForEach-Object { "$($_.systemuserid)" })
    $teams = @(Get-DvAll "fieldsecurityprofiles($ProfileId)/teamprofiles_association?`$select=teamid").Count
    $others = @($members | Where-Object { $_ -ne $state.WriterId }).Count
    if ($others -or $teams) { Report 'FAIL' "(p5) $others user(s) that are not the Ontology writer and $teams team(s) hold the profile; none may" }
    else { Report 'OK' '(p5) nobody but the Ontology writer holds the profile' }

    $rows = @(Get-DvAll "fieldpermissions?`$select=fieldpermissionid&`$filter=_fieldsecurityprofileid_value eq $ProfileId").Count
    if ($state.WriterId -and $state.WriterId -in $members) {
        Report 'OK' "the Ontology writer holds the profile, which has $rows permission(s); Set-IpFieldSecurity.ps1 judges those"
    }
    else {
        $state.Missing.Add('Member')
        if ($rows) { Report 'FAIL' "(p6) the profile has $rows permission(s) but not its member; check them before anybody is added" }
        else { Report 'OK' '(p6) the profile has no permissions yet' }
    }
    $state
}

$steps = [ordered]@{
    Profile  = "create profile '$ProfileName' with id $ProfileId, without permissions"
    Solution = "put the profile into '$SolutionUniqueName'"
    Member   = 'add the Ontology writer as its member'
}
Write-Host ('Mode     {0}' -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }))
$before = Read-State

if (-not $Apply) {
    foreach ($m in $before.Missing) { Write-Host ('{0,-8} {1}' -f $(if ($Verify) { 'MISSING' } else { 'WOULD' }), $steps[$m]) }
    if ($Verify) {
        $pass = $before.Failed -eq 0 -and $before.Missing.Count -eq 0
        Write-Host "`nVERIFY $(if ($pass) { 'PASS' } else { "FAIL: $($before.Failed) check(s) failed, $($before.Missing.Count) thing(s) missing" })"
        exit $(if ($pass) { 0 } else { 1 })
    }
    Write-Host "`nDRY RUN: $($before.Failed) check(s) failed, $($before.Missing.Count) thing(s) to write. Nothing was written."
    exit $(if ($before.Failed) { 1 } else { 0 })
}

if ($before.Failed) { Write-Host "`nREFUSED: $($before.Failed) check(s) failed. Nothing was written."; exit 1 }
if ('Profile' -in $before.Missing) {
    # The solution header puts the new profile into the solution with the same write.
    Invoke-DvPost 'fieldsecurityprofiles' @{ fieldsecurityprofileid = $ProfileId; name = $ProfileName; description = $source[0].description } @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName }
    Write-Host ('{0,-8} {1}' -f 'DONE', $steps.Profile)
}
elseif ('Solution' -in $before.Missing) {
    Invoke-DvPost 'AddSolutionComponent' @{ ComponentId = $ProfileId; ComponentType = $ProfileComponentType; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false }
    Write-Host ('{0,-8} {1}' -f 'DONE', $steps.Solution)
}
if ('Member' -in $before.Missing) {
    Invoke-DvPost "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association/`$ref" @{ '@odata.id' = "$Api/systemusers($($before.WriterId))" }
    Write-Host ('{0,-8} {1}' -f 'DONE', $steps.Member)
}

Write-Host "`nReading back"
$after = Read-State
foreach ($m in $after.Missing) { Write-Host ('{0,-8} {1}' -f 'MISSING', $steps[$m]) }
$pass = $after.Failed -eq 0 -and $after.Missing.Count -eq 0
Write-Host "`nAPPLY $(if ($pass) { 'DONE: everything reads back' } else { 'NOT COMPLETE: run it again, it writes only what is missing' })"
exit $(if ($pass) { 0 } else { 1 })
