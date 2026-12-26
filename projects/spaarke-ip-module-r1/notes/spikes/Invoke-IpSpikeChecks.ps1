#!/usr/bin/env pwsh
#Requires -Version 7
<#
.SYNOPSIS
    THROWAWAY Phase 0 spike checks for spaarke-ip-module-r1 task 001 (FR-01 items a, b, c, e). Writes test rows into
    the spike tables created by Set-IpSpikeSchema.ps1 -Apply (and ONE sprk_event test row for item c), runs the checks
    and writes the evidence as JSON. Dev only. Set-IpSpikeSchema.ps1 -Remove deletes every row this script writes.

.DESCRIPTION
    (e) loads the design 5.5.4 worked examples from tests/fixtures/ip-module (patent-family, trademark-madrid,
        design-hague-eu): one spike right per fixture right, each with exactly ONE filing-type option and no text
        classification; names any row that cannot be written.
    (a) FetchXML under / eq-or-under / above over the hierarchical parent: PCT -> national phase, EP -> validation,
        Madrid IR -> designations, Hague IR -> designations; plus a loop refusal check.
    (b) upsert, update and retrieve by the identity key (office + normalised number + type) for US 17/123,456
        (normalised 17123456); the same through the printed-number key (negative control); a duplicate refusal; two
        null-number rows (Planned rights) under the identity key.
    (c) one sprk_event row regarding a spike right; the family stamp is derived with ONE read of the right
        (CoreAncestorResolver's intermediate rule, mirrored here: read the target's root column and stop).

.NOTES
    Auth: the operator's own az CLI identity. No secrets are read, printed or stored. Row names are fixture keys.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^https://spaarkedev1\.crm\.dynamics\.com/?$')][string]$EnvironmentUrl,
    [Parameter(Mandatory)][string]$FixtureRoot,
    [Parameter(Mandatory)][string]$EvidencePath
)
$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'
              'Content-Type' = 'application/json; charset=utf-8' }

# Every call returns status + body; nothing throws on an HTTP error, so refusals are evidence, not crashes.
function Invoke-DvRaw([string]$Method, [string]$Path, $Body = $null, [hashtable]$Extra = @{}) {
    $h = $headers.Clone(); foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $json = if ($null -eq $Body) { $null } else { $Body | ConvertTo-Json -Depth 20 -Compress }
    $r = Invoke-WebRequest -Uri "$Api/$Path" -Headers $h -Method $Method -Body $json -SkipHttpErrorCheck
    $parsed = $null
    if ($r.Content) { try { $parsed = $r.Content | ConvertFrom-Json } catch { $parsed = $null } }
    $entityId = if ($r.Headers['OData-EntityId']) { ([string]$r.Headers['OData-EntityId'][0]) -replace '^.*\(([0-9a-f-]{36})\)$', '$1' } else { $null }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Body = $parsed; EntityId = $entityId
                       Error = if ($parsed.error) { "$($parsed.error.code): $($parsed.error.message)" } else { $null } }
}
function Get-Ok([string]$Path) {
    $r = Invoke-DvRaw GET $Path
    if ($r.Status -ge 400) { throw "GET $Path -> $($r.Status) $($r.Error)" }
    $r.Body
}
function Get-Options([string]$Attribute) {
    $m = Get-Ok "EntityDefinitions(LogicalName='sprk_ipspikeright')/Attributes(LogicalName='$Attribute')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options)"
    $map = @{}
    foreach ($o in $m.OptionSet.Options) { $map[$o.Label.UserLocalizedLabel.Label] = [int]$o.Value }
    $map
}

$evidence = [ordered]@{ ranAt = (Get-Date).ToUniversalTime().ToString('o'); environment = $EnvironmentUrl }

# ── Reference maps (read from the live choice metadata) ─────────────────────────────────────────────────────────
$ftByLabel = Get-Options 'sprk_filingtype'
$ft = @{}; foreach ($l in $ftByLabel.Keys) { $ft[($l -split ' ')[0]] = $ftByLabel[$l] }
$ipt = Get-Options 'sprk_iptype'
$ipTypeOf = @{ patent = $ipt['Patent']; utilityModel = $ipt['Utility model']; design = $ipt['Design']; trademark = $ipt['Trademark']; spc = $ipt['SPC'] }
$size = Get-Options 'sprk_entitysize'; $markForm = Get-Options 'sprk_markform'
$evidence.filingTypeOptions = $ft.Count

# ── (e) worked examples ───────────────────────────────────────────────────────────────────────────────────────
$files = 'patent-family.json', 'trademark-madrid.json', 'design-hague-eu.json'
$famId = @{}; $rightId = @{}; $rows = [System.Collections.Generic.List[object]]::new()
foreach ($f in $files) {
    $fx = Get-Content (Join-Path $FixtureRoot $f) -Raw | ConvertFrom-Json
    foreach ($fam in $fx.families) {
        $id = [guid]::NewGuid().ToString()
        $r = Invoke-DvRaw POST 'sprk_ipspikefamilies' @{ sprk_ipspikefamilyid = $id; sprk_name = "spike $($fam.key)" }
        if ($r.Status -ge 400) { throw "family $($fam.key): $($r.Error)" }
        $famId[$fam.key] = $id
    }
    $pending = [System.Collections.Generic.List[object]]::new(); $fx.rights | ForEach-Object { $pending.Add($_) }
    while ($pending.Count) {
        $next = $pending | Where-Object { -not $_.parent -or $rightId.ContainsKey($_.parent) } | Select-Object -First 1
        if (-not $next) { foreach ($p in $pending) { $rows.Add([ordered]@{ file = $f; key = $p.key; ok = $false; why = "parent $($p.parent) never written" }) }; break }
        [void]$pending.Remove($next)
        $id = [guid]::NewGuid().ToString()
        $row = [ordered]@{ file = $f; key = $next.key; filingType = $next.filingType; office = $next.office; ipType = $next.ipType }
        $why = @()
        if (-not $ft.ContainsKey($next.filingType)) { $why += "filing type $($next.filingType) is not an option" }
        if (-not $ipTypeOf[$next.ipType]) { $why += "IP type $($next.ipType) is not an option" }
        if ($why.Count) { $row.ok = $false; $row.why = $why -join '; '; $rows.Add($row); continue }
        $body = @{
            sprk_ipspikerightid = $id; sprk_name = "spike $($next.key)"
            'sprk_regardingipspikefamily@odata.bind' = "/sprk_ipspikefamilies($($famId[$next.family]))"
            sprk_iptype = $ipTypeOf[$next.ipType]; sprk_officecode = $next.office; sprk_filingtype = $ft[$next.filingType]
        }
        if ($next.parent) { $body['sprk_parentright@odata.bind'] = "/sprk_ipspikerights($($rightId[$next.parent]))" }
        if ($next.applicationNumber) { $body.sprk_applicationnumber = $next.applicationNumber.printed; $body.sprk_applicationnumbernorm = $next.applicationNumber.normalised }
        if ($next.facts.entitySize) { $body.sprk_entitysize = $size[(Get-Culture).TextInfo.ToTitleCase($next.facts.entitySize)] }
        if ($next.facts.markForm -and $markForm[(Get-Culture).TextInfo.ToTitleCase($next.facts.markForm)]) { $body.sprk_markform = $markForm[(Get-Culture).TextInfo.ToTitleCase($next.facts.markForm)] }
        $r = Invoke-DvRaw POST 'sprk_ipspikerights' $body
        if ($r.Status -ge 400) { $row.ok = $false; $row.why = $r.Error } else { $row.ok = $true; $rightId[$next.key] = $id }
        $rows.Add($row)
    }
}
# Read back: every written right has exactly one filing type; list the text columns on the table (classification must not be text).
$back = (Get-Ok "sprk_ipspikerights?`$select=sprk_name,sprk_filingtype,sprk_iptype,sprk_officecode&`$filter=startswith(sprk_name,'spike ')").value
$textCols = (Get-Ok "EntityDefinitions(LogicalName='sprk_ipspikeright')/Attributes?`$select=LogicalName,AttributeType&`$filter=IsCustomAttribute eq true").value |
    Where-Object { $_.AttributeType -in 'String', 'Memo' } | ForEach-Object LogicalName
$evidence.e = [ordered]@{
    rowsAttempted = $rows.Count; rowsWritten = @($rows | Where-Object ok).Count
    failedRows = @($rows | Where-Object { -not $_.ok })
    readBackWithoutFilingType = @($back | Where-Object { $null -eq $_.sprk_filingtype } | ForEach-Object sprk_name)
    customTextColumns = @($textCols)
    rows = $rows
}

# ── (a) hierarchy ──────────────────────────────────────────────────────────────────────────────────────────────
function Invoke-Hierarchy([string]$Operator, [string]$Key) {
    $fetch = "<fetch><entity name='sprk_ipspikeright'><attribute name='sprk_name'/><filter><condition attribute='sprk_ipspikerightid' operator='$Operator' value='$($rightId[$Key])'/></filter></entity></fetch>"
    $r = Invoke-DvRaw GET "sprk_ipspikerights?fetchXml=$([uri]::EscapeDataString($fetch))"
    if ($r.Status -ge 400) { return [ordered]@{ operator = $Operator; anchor = $Key; error = $r.Error } }
    [ordered]@{ operator = $Operator; anchor = $Key; returned = @($r.Body.value.sprk_name | ForEach-Object { $_ -replace '^spike ', '' } | Sort-Object) }
}
$hq = @(
    @{ op = 'under'; key = 'pat-wo-pct'; expect = 'pat-cn-div', 'pat-cn-np', 'pat-ep-epct', 'pat-ep-up', 'pat-gb-val', 'pat-us-con', 'pat-us-ns' },
    @{ op = 'under'; key = 'pat-ep-epct'; expect = 'pat-ep-up', 'pat-gb-val' },
    @{ op = 'above'; key = 'pat-cn-div'; expect = 'pat-cn-np', 'pat-wo-pct' },
    @{ op = 'eq-or-under'; key = 'tm-wo-ir'; expect = 'tm-cn-md', 'tm-em-md', 'tm-jp-md', 'tm-wo-ir' },
    @{ op = 'under'; key = 'dsg-wo-ir'; expect = 'dsg-jp-hd', 'dsg-us-hd' }
)
$evidence.a = @(foreach ($q in $hq) {
    $res = Invoke-Hierarchy $q.op $q.key
    $res.expected = @($q.expect | Sort-Object)
    $res.pass = (-not $res.error) -and ((@($res.returned) -join ',') -eq (@($res.expected) -join ','))
    $res
})
# Loop refusal: make the PCT a child of its own grandchild. Expected: refused. Reverted if it is not.
$loop = Invoke-DvRaw PATCH "sprk_ipspikerights($($rightId['pat-wo-pct']))" @{ 'sprk_parentright@odata.bind' = "/sprk_ipspikerights($($rightId['pat-cn-div']))" }
if ($loop.Status -lt 400) { Invoke-DvRaw DELETE "sprk_ipspikerights($($rightId['pat-wo-pct']))/sprk_parentright/`$ref" | Out-Null }
$evidence.aLoopRefusal = [ordered]@{ status = $loop.Status; error = $loop.Error; refused = $loop.Status -ge 400 }

# ── (b) alternate keys ─────────────────────────────────────────────────────────────────────────────────────────
$pat = $ipTypeOf['patent']
$idKey = "sprk_officecode='US',sprk_applicationnumbernorm='17123456',sprk_iptype=$pat"
$b = [ordered]@{}
$up1 = Invoke-DvRaw PATCH "sprk_ipspikerights($idKey)" @{ sprk_name = 'spike b US 17/123,456 (upsert create)'; sprk_applicationnumber = '17/123,456'
        sprk_filingtype = $ft['US-PAT-UTIL']; 'sprk_regardingipspikefamily@odata.bind' = "/sprk_ipspikefamilies($($famId['fam-pat']))" }
$b.upsertCreate = [ordered]@{ status = $up1.Status; id = $up1.EntityId; error = $up1.Error }
$up2 = Invoke-DvRaw PATCH "sprk_ipspikerights($idKey)" @{ sprk_name = 'spike b US 17/123,456 (upsert update)' }
$b.upsertUpdate = [ordered]@{ status = $up2.Status; id = $up2.EntityId; sameRow = $up2.EntityId -eq $up1.EntityId; error = $up2.Error }
$get = Invoke-DvRaw GET "sprk_ipspikerights($idKey)?`$select=sprk_name,sprk_applicationnumber,sprk_applicationnumbernorm"
$b.retrieveByIdentityKey = [ordered]@{ status = $get.Status; id = $get.Body.sprk_ipspikerightid; name = $get.Body.sprk_name; printed = $get.Body.sprk_applicationnumber; error = $get.Error }
$printedRaw = "sprk_officecode='US',sprk_applicationnumber='17/123,456',sprk_iptype=$pat"
$printedEnc = "sprk_officecode='US',sprk_applicationnumber='$([uri]::EscapeDataString('17/123,456'))',sprk_iptype=$pat"
$g1 = Invoke-DvRaw GET "sprk_ipspikerights($printedRaw)?`$select=sprk_name"
$g2 = Invoke-DvRaw GET "sprk_ipspikerights($printedEnc)?`$select=sprk_name"
$u1 = Invoke-DvRaw PATCH "sprk_ipspikerights($printedEnc)" @{ sprk_name = 'spike b printed-key upsert (should not exist)' }
$b.printedKey = [ordered]@{
    retrieveRawSlash = [ordered]@{ status = $g1.Status; error = $g1.Error; found = $g1.Body.sprk_name }
    retrieveEncodedSlash = [ordered]@{ status = $g2.Status; error = $g2.Error; found = $g2.Body.sprk_name }
    upsertEncodedSlash = [ordered]@{ status = $u1.Status; error = $u1.Error; id = $u1.EntityId }
}
$dup = Invoke-DvRaw POST 'sprk_ipspikerights' @{ sprk_name = 'spike b duplicate identity'; sprk_officecode = 'US'; sprk_applicationnumbernorm = '17123456'; sprk_iptype = $pat }
$b.duplicateCreate = [ordered]@{ status = $dup.Status; refused = $dup.Status -ge 400; error = $dup.Error }
$n1 = Invoke-DvRaw POST 'sprk_ipspikerights' @{ sprk_name = 'spike b planned 1 (no number)'; sprk_officecode = 'US'; sprk_iptype = $pat; sprk_filingtype = $ft['US-PAT-UTIL'] }
$n2 = Invoke-DvRaw POST 'sprk_ipspikerights' @{ sprk_name = 'spike b planned 2 (no number)'; sprk_officecode = 'US'; sprk_iptype = $pat; sprk_filingtype = $ft['US-PAT-UTIL'] }
$b.twoNullNumbers = [ordered]@{ first = $n1.Status; second = $n2.Status; secondError = $n2.Error; bothWritten = ($n1.Status -lt 400 -and $n2.Status -lt 400) }
$evidence.b = $b

# ── (c) one-hop family stamp ───────────────────────────────────────────────────────────────────────────────────
$target = $rightId['pat-us-con']
$ev = Invoke-DvRaw POST 'sprk_events' @{ sprk_eventname = 'IP SPIKE TEST event regarding spike right (delete)'; 'sprk_regardingipspikeright@odata.bind' = "/sprk_ipspikerights($target)" }
$c = [ordered]@{ eventCreate = [ordered]@{ status = $ev.Status; id = $ev.EntityId; error = $ev.Error } }
if ($ev.Status -lt 400) {
    $evRow = Get-Ok "sprk_events($($ev.EntityId))?`$select=_sprk_regardingipspikeright_value,_sprk_regardingmatter_value,_sprk_regardingproject_value,_sprk_regardingworkassignment_value,_sprk_regardingservicerequest_value"
    $c.eventRegardingRight = $evRow._sprk_regardingipspikeright_value
    $c.eventCoreStampsBefore = @($evRow._sprk_regardingmatter_value, $evRow._sprk_regardingproject_value, $evRow._sprk_regardingworkassignment_value, $evRow._sprk_regardingservicerequest_value | Where-Object { $_ }).Count
    # The resolver's intermediate rule: ONE read of the target's root column(s), then stop. Counted here.
    $reads = 0
    $rightRow = Get-Ok "sprk_ipspikerights($($c.eventRegardingRight))?`$select=_sprk_regardingipspikefamily_value"; $reads++
    $c.derivedFamilyStamp = $rightRow._sprk_regardingipspikefamily_value
    $c.expectedFamily = $famId['fam-pat']
    $c.readsToDerive = $reads
    $c.derivedEqualsFamily = $c.derivedFamilyStamp -eq $c.expectedFamily
    $evCols = (Get-Ok "EntityDefinitions(LogicalName='sprk_event')/Attributes?`$select=LogicalName&`$filter=AttributeType eq Microsoft.Dynamics.CRM.AttributeTypeCode'Lookup'").value.LogicalName
    $c.eventHasFamilyStampColumn = [bool]($evCols | Where-Object { $_ -like '*ipspikefamily*' -or $_ -like '*ipfamily*' })
}
$evidence.c = $c

$evidence | ConvertTo-Json -Depth 12 | Set-Content -Path $EvidencePath -Encoding utf8
Write-Output "Evidence written: $EvidencePath"
Write-Output ("(e) {0}/{1} rows written; failed: {2}" -f $evidence.e.rowsWritten, $evidence.e.rowsAttempted, @($evidence.e.failedRows).Count)
foreach ($q in $evidence.a) { Write-Output ("(a) {0} {1}: {2} -> {3}" -f $q.operator, $q.anchor, $(if ($q.pass) { 'PASS' } else { 'FAIL' }), $(if ($q.error) { $q.error } else { $q.returned -join ', ' })) }
Write-Output ("(a) loop refused: {0} ({1})" -f $evidence.aLoopRefusal.refused, $evidence.aLoopRefusal.error)
Write-Output ("(b) upsert create {0}, update {1} same row {2}, retrieve {3}; printed raw {4}, printed encoded {5}, printed upsert {6}; duplicate {7}; two nulls {8}/{9}" -f `
    $b.upsertCreate.status, $b.upsertUpdate.status, $b.upsertUpdate.sameRow, $b.retrieveByIdentityKey.status, $b.printedKey.retrieveRawSlash.status, $b.printedKey.retrieveEncodedSlash.status, $b.printedKey.upsertEncodedSlash.status, $b.duplicateCreate.status, $b.twoNullNumbers.first, $b.twoNullNumbers.second)
Write-Output ("(c) event {0}; one-hop reads {1}; derived = family {2}; event has a family stamp column {3}" -f $c.eventCreate.status, $c.readsToDerive, $c.derivedEqualsFamily, $c.eventHasFamilyStampColumn)
