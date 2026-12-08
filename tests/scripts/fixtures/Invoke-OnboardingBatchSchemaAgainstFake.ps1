<#
.SYNOPSIS
    Test fixture for tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1 (spaarke-data-onboarding-r1 task 011): runs
    scripts/dataverse/Setup-OnboardingBatchSchema.ps1 LIVE (no -DryRun, no -IncludeStoredFile) in THIS process against a fake
    Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod (and `az`, Start-Sleep) are replaced by global functions, so the module's own Invoke-Dv reaches the fake. A GET is
    answered from a world in which the batch table, all its columns, the three lookups and the job type option 8 already exist exactly
    as the script plans them (so the run changes nothing and reaches its Verify step). Any GET the fake does not know throws, so a new
    read in the script fails the test loudly instead of being answered with a guess. Every non-GET is recorded.

    Prints the script's output, then "RUNNER-EXIT: n", "RUNNER-NONGET: n" and one "RUNNER-WRITE: METHOD uri" line per non-GET.

.PARAMETER Scenario
    Ok                    the world as planned: Verify must pass (exit 0).
    BadCascade            sprk_importbatch.sprk_approval exists with delete behaviour Cascade instead of RemoveLink. Nothing before
                          Verify reads the cascade of an existing lookup, so only Verify can see it.
    WrongTypeAfterCreate  sprk_importbatch.sprk_failurecode is absent; the create is accepted but the column then reads back as a
                          Memo instead of a String (what a half-propagated or mis-typed create looks like). Only Verify re-checks the type.
    BadDecisionArchive    (task 036a, with -IncludeDecisionRecordLookup) sprk_decisionrecord.sprk_regardingimportbatch exists with
                          Archive NoCascade instead of RemoveLink. Only Verify reads the full cascade.

.PARAMETER IncludeDecisionRecordLookup
    Task 036a: pass -IncludeDecisionRecordLookup to the script (section D), and the world holds the Decision Record subject lookup.
    Without it the world has no such lookup: any read of it would answer 404, and the script must not read it.
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('Ok', 'BadCascade', 'WrongTypeAfterCreate', 'BadDecisionArchive')][string]$Scenario = 'Ok',
    [switch]$IncludeDecisionRecordLookup
)
$global:FakeReads = [System.Collections.Generic.List[string]]::new()

$global:FakeWrites = [System.Collections.Generic.List[string]]::new()

function global:az { $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

$b = 'sprk_importbatch'
$j = 'sprk_processingjob'
$global:FakeAttrs = @{
    "$b.sprk_name"                      = @{ Type = 'String'; MaxLength = 200; Required = 'ApplicationRequired' }
    "$b.sprk_customerid"                = @{ Type = 'String' }
    "$b.sprk_sourcesystem"              = @{ Type = 'String' }
    "$b.sprk_batchkind"                 = @{ Type = 'Picklist'; Options = @('Pre-load', 'Main', 'Delta', 'Correction') }
    "$b.sprk_batchstatus"               = @{ Type = 'Picklist'; Options = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back') }
    "$b.sprk_statuschangedon"           = @{ Type = 'DateTime' }
    "$b.sprk_failurecode"               = @{ Type = 'String' }
    "$b.sprk_cutoverdate"               = @{ Type = 'DateTime' }
    "$b.sprk_extractasof"               = @{ Type = 'DateTime' }
    "$b.sprk_mappingversion"            = @{ Type = 'Integer' }
    "$b.sprk_reporthash"                = @{ Type = 'String' }
    "$b.sprk_approvedmappingversion"    = @{ Type = 'Integer' }
    "$b.sprk_approvedreporthash"        = @{ Type = 'String' }
    "$b.sprk_approval"                  = @{ Type = 'Lookup'; Target = 'sprk_decisionrecord'; Delete = 'RemoveLink' }
    "$b.sprk_crosswalkversion"          = @{ Type = 'Integer' }
    "$b.sprk_crosswalkhash"             = @{ Type = 'String' }
    "$b.sprk_crosswalksignedhash"       = @{ Type = 'String' }
    "$b.sprk_crosswalksignoff"          = @{ Type = 'Lookup'; Target = 'sprk_decisionrecord'; Delete = 'RemoveLink' }
    "$b.sprk_crosswalkopenuncovered"    = @{ Type = 'Integer' }
    "$b.sprk_tablecounts"               = @{ Type = 'Memo' }
    "$b.sprk_runmetrics"                = @{ Type = 'Memo' }
    "$j.sprk_importbatch"               = @{ Type = 'Lookup'; Target = 'sprk_importbatch'; Delete = 'RemoveLink' }
    "$j.sprk_jobtype"                   = @{ Type = 'Picklist'; Options = @('Zero', 'One', 'Two', 'Three', 'Four', 'Five', 'Six', 'Seven', 'Onboarding stage') }
}
if ($Scenario -eq 'BadCascade') { $global:FakeAttrs["$b.sprk_approval"].Delete = 'Cascade' }
if ($Scenario -eq 'WrongTypeAfterCreate') { $global:FakeAttrs.Remove("$b.sprk_failurecode") }
if ($IncludeDecisionRecordLookup) {
    $global:FakeAttrs['sprk_decisionrecord.sprk_regardingimportbatch'] = @{ Type = 'Lookup'; Target = 'sprk_importbatch'; Delete = 'RemoveLink'; Archive = 'RemoveLink' }
    if ($Scenario -eq 'BadDecisionArchive') { $global:FakeAttrs['sprk_decisionrecord.sprk_regardingimportbatch'].Archive = 'NoCascade' }
}

function global:New-FakeLabel([string]$t) { [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $t } } }
function global:New-FakeNotFound {
    $ex = [System.Exception]::new('Not Found')
    $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = 404 })
    throw $ex
}

function global:Invoke-RestMethod {
    [CmdletBinding()]
    param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, [string]$ContentType)
    if ($Method -ne 'GET') {
        $global:FakeWrites.Add("$Method $Uri")
        # An accepted column create: the column now exists. In this scenario it reads back with the wrong type.
        if ($Method -eq 'POST' -and $Uri -match "EntityDefinitions\(LogicalName='(\w+)'\)/Attributes$") {
            $schema = [string](($Body | ConvertFrom-Json).SchemaName)
            $global:FakeAttrs["$($Matches[1]).$($schema.ToLowerInvariant())"] = @{ Type = 'Memo' }
        }
        return $null
    }
    $p = $Uri -replace '^https://[^/]+/api/data/v9\.2/', ''
    $global:FakeReads.Add($p)
    $attrs = $global:FakeAttrs

    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)(?:/Microsoft\.Dynamics\.CRM\.(\w+)AttributeMetadata)?(\?.*)?$") {
        $t = $Matches[1]; $c = $Matches[2]
        $a = $attrs["$t.$c"]
        if (-not $a) { New-FakeNotFound }
        $o = [pscustomobject]@{
            LogicalName = $c; AttributeType = $a.Type; MetadataId = "meta-$c"
            MaxLength = $a.MaxLength; RequiredLevel = [pscustomobject]@{ Value = $(if ($a.Required) { $a.Required } else { 'None' }) }
            Targets = @($a.Target)
        }
        if ($a.Type -eq 'Picklist') {
            $n = 100000000
            $opts = @($a.Options | ForEach-Object { [pscustomobject]@{ Value = $n++; Label = (New-FakeLabel $_) } })
            if ($c -eq 'sprk_jobtype') { $opts = @(0..8 | ForEach-Object { [pscustomobject]@{ Value = $_; Label = (New-FakeLabel $a.Options[$_]) } }) }
            $o | Add-Member -NotePropertyName OptionSet -NotePropertyValue ([pscustomobject]@{ IsGlobal = $false; Options = $opts })
        }
        return $o
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/ManyToOneRelationships\?.*ReferencingAttribute eq '(\w+)'") {
        $a = $attrs["$($Matches[1]).$($Matches[2])"]
        if (-not $a -or $a.Type -ne 'Lookup') { return [pscustomobject]@{ value = @() } }
        return [pscustomobject]@{ value = @([pscustomobject]@{
                    SchemaName = "rel_$($Matches[2])"; ReferencedEntity = $a.Target
                    CascadeConfiguration = [pscustomobject]@{
                        Delete = $a.Delete; Assign = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade'; Reparent = 'NoCascade'
                        Merge = 'NoCascade'; RollupView = 'NoCascade'; Archive = $(if ($a.Archive) { $a.Archive } else { 'NoCascade' })
                    }
                }) }
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)(\?.*)?$") {
        $t = $Matches[1]
        if ($t -in 'sprk_importbatch', 'sprk_processingjob', 'sprk_decisionrecord') {
            return [pscustomobject]@{ LogicalName = $t; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name'; IsAuditEnabled = [pscustomobject]@{ Value = $true }; MetadataId = "meta-$t"; EntitySetName = $(if ($t -eq 'sprk_importbatch') { 'sprk_importbatches' } else { "${t}s" }) }
        }
        New-FakeNotFound
    }
    throw "FAKE: unexpected GET $p"
}

& $ScriptPath -DataverseUrl 'https://spaarkedev1.crm.dynamics.com' -IncludeDecisionRecordLookup:$IncludeDecisionRecordLookup
"RUNNER-EXIT: $LASTEXITCODE"
"RUNNER-DRLOOKUPREADS: $(@($global:FakeReads | Where-Object { $_ -match 'sprk_regardingimportbatch' }).Count)"
"RUNNER-NONGET: $($global:FakeWrites.Count)"
$global:FakeWrites | ForEach-Object { "RUNNER-WRITE: $_" }
