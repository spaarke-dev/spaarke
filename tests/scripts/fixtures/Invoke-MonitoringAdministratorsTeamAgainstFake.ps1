<#
.SYNOPSIS
    Test fixture for tests/scripts/Setup-MonitoringAdministratorsTeam.Tests.ps1 (spaarke-data-onboarding-r1 task 043): runs the script in
    THIS process against a fake, stateful Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod, az and Start-Sleep are replaced by global functions, so the shared module's Invoke-Dv reaches the fake. A call the
    fake does not know throws. Every collection comes one row per page. A user has a name in the fake, and a read that asks for it throws.
    Prints the script's output, then per run "RUNNER-RUN-n-EXIT: code", then "RUNNER-WRITE: method path body" per write and "RUNNER-TEAMS: count".

.PARAMETER Teams
    The teams that exist: "id|type|isdefault|unit|members", separated by ";".

.PARAMETER AddsCaller
    The create makes the caller a member, as Dataverse does.
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [string]$Teams = '',
    [string]$Unit = '00000000-0000-4000-8000-0000000000b1',
    [string]$TeamName = '',
    [string]$FailRead = '',
    [int]$Runs = 1,
    [switch]$AddsCaller,
    [switch]$Apply,
    [switch]$Verify
)

function global:az { $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

$url = 'https://spaarkedev1.crm.dynamics.com'
$expectedName = if ($TeamName) { $TeamName } else { 'Monitoring administrators' }
$global:W = @{
    Base = "$url/api/data/v9.2/"; Name = $expectedName; FailRead = $FailRead; AddsCaller = [bool]$AddsCaller
    Units = @{ '00000000-0000-4000-8000-0000000000b0' = $null; '00000000-0000-4000-8000-0000000000b1' = '00000000-0000-4000-8000-0000000000b0' }
    Teams = [System.Collections.Generic.List[object]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
}
foreach ($t in @($Teams -split ';' | Where-Object { $_ })) {
    $f = $t -split '\|'
    $global:W.Teams.Add([pscustomobject]@{ Id = $f[0]; Name = $expectedName; Type = [int]$f[1]; Default = $f[2] -eq 'true'; Unit = $f[3]; Members = [int]$f[4]; Caller = $false })
}

function global:Invoke-RestMethod {
    param($Uri, $Method = 'GET', $Headers, $Body, $ContentType)
    $w = $global:W
    if (-not ([string]$Uri).StartsWith($w.Base)) { throw "FAKE: unexpected address $Uri" }
    $p = ([string]$Uri).Substring($w.Base.Length)
    if ($Method -ne 'GET') {
        $w.Writes.Add("$Method $p $Body")
        if ($Method -ne 'POST' -or $p -ne 'teams') { throw "FAKE: unexpected $Method $p" }
        $b = $Body | ConvertFrom-Json
        $w.Teams.Add([pscustomobject]@{ Id = "new-$($w.Teams.Count)"; Name = $b.name; Type = $b.teamtype; Default = $false
                Unit = ($b.'businessunitid@odata.bind' -replace '^/businessunits\(|\)$', ''); Members = $(if ($w.AddsCaller) { 1 } else { 0 }); Caller = $w.AddsCaller })
        return
    }
    if ($w.FailRead -and $p -match $w.FailRead) { throw 'FAKE: HTTP 403' }
    if ($p -match 'fullname|firstname|lastname|domainname|emailaddress') { throw "FAKE: a read of a person's name: $p" }
    $number = 0
    if ($p -match '^(.*)&page=(\d+)$') { $p = $Matches[1]; $number = [int]$Matches[2] }
    if ($p -eq 'WhoAmI') { return [pscustomobject]@{ UserId = 'the-caller' } }
    $rows = if ($p -match '^businessunits\?.*businessunitid eq ([\w-]+)$') {
        $id = $Matches[1]
        if ($w.Units.ContainsKey($id)) { [pscustomobject]@{ businessunitid = $id; _parentbusinessunitid_value = $w.Units[$id] } }
    }
    elseif ($p -match "^teams\?.*\`$filter=name eq '(.*)' and _businessunitid_value eq ([\w-]+)$") {
        $name = [Uri]::UnescapeDataString($Matches[1]).Replace("''", "'"); $unit = $Matches[2]
        $w.Teams | Where-Object { $_.Name -eq $name -and $_.Unit -eq $unit } | ForEach-Object { [pscustomobject]@{ teamid = $_.Id; teamtype = $_.Type; isdefault = $_.Default } }
    }
    elseif ($p -match '^teams\(([\w-]+)\)/teammembership_association\?\$select=systemuserid$') {
        $id = $Matches[1]
        $team = @($w.Teams | Where-Object { $_.Id -eq $id })[0]
        for ($i = 1; $i -le $team.Members; $i++) { [pscustomobject]@{ systemuserid = $(if ($i -eq 1 -and $team.Caller) { 'the-caller' } else { "member-$i" }) } }
    }
    else { throw "FAKE: unexpected GET $p" }
    $rows = @($rows)
    $answer = [pscustomobject]@{ value = @($rows | Select-Object -Skip $number -First 1) }
    if ($rows.Count -gt $number + 1) { $answer | Add-Member -NotePropertyName '@odata.nextLink' -NotePropertyValue "$($w.Base)$p&page=$($number + 1)" }
    return $answer
}

$call = @{ EnvironmentUrl = $url; BusinessUnitId = $Unit }
if ($TeamName) { $call.TeamName = $TeamName }
if ($Apply) { $call.Apply = $true }
if ($Verify) { $call.Verify = $true }
for ($run = 1; $run -le $Runs; $run++) {
    & $ScriptPath @call
    "RUNNER-RUN-$run-EXIT: $LASTEXITCODE"
}
$global:W.Writes | ForEach-Object { "RUNNER-WRITE: $_" }
"RUNNER-TEAMS: $($global:W.Teams.Count)"
