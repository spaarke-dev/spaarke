# DemoDataLib.ps1 - the pure (no network, no az) functions behind scripts/Load-DemoSampleData.ps1.
#
# Dot-sourced by the loader and by tests/scripts/Load-DemoSampleData.Tests.ps1. Everything here takes its inputs as
# parameters and returns data, so the rules that protect a stamp (the tag, the demo guard, the reset order, what a reset
# may delete) are unit-tested without a Dataverse. The loader owns every HTTP call.
#
# THE TAG. Every row the loader creates carries the standard column importsequencenumber = Get-DemoImportSequenceNumber.
# Why this column: it exists on every user-owned table (standard and custom), takes a value on create, is filterable,
# is not on any form or view (a user cannot clear or rename it by accident, unlike a name prefix), and no Spaarke code
# reads or writes it. A real data import numbers its batches 1, 2, 3 ..., so the large constant below cannot collide.
# Reset deletes only rows that carry it. A row without it is never deleted, never updated.

function Get-DemoImportSequenceNumber {
    # yyyyMMdd + 01: the day the tag was fixed (2026-11-25). Never change it: rows already loaded carry it.
    return [int]2026112501
}

function Get-DemoTaxonomyTables {
    <# Reference tables the dataset names by NAME (or code), with how to find a row. #>
    return [ordered]@{
        sprk_mattertype_ref       = @{ EntitySet = 'sprk_mattertype_refs'; IdColumn = 'sprk_mattertype_refid'; NameColumn = 'sprk_mattertypename'; Label = 'matter type' }
        sprk_practicearea_ref     = @{ EntitySet = 'sprk_practicearea_refs'; IdColumn = 'sprk_practicearea_refid'; NameColumn = 'sprk_practiceareaname'; Label = 'practice area' }
        sprk_projecttype_ref      = @{ EntitySet = 'sprk_projecttype_refs'; IdColumn = 'sprk_projecttype_refid'; NameColumn = 'sprk_name'; Label = 'project type' }
        sprk_contacttype_ref      = @{ EntitySet = 'sprk_contacttype_refs'; IdColumn = 'sprk_contacttype_refid'; NameColumn = 'sprk_contacttypename'; Label = 'contact type' }
        sprk_organizationtype_ref = @{ EntitySet = 'sprk_organizationtype_refs'; IdColumn = 'sprk_organizationtype_refid'; NameColumn = 'sprk_name'; Label = 'organization type' }
        sprk_eventtype_ref        = @{ EntitySet = 'sprk_eventtype_refs'; IdColumn = 'sprk_eventtype_refid'; NameColumn = 'sprk_eventtypecode'; Label = 'event type (by code)' }
        sprk_recordtype_ref       = @{ EntitySet = 'sprk_recordtype_refs'; IdColumn = 'sprk_recordtype_refid'; NameColumn = 'sprk_recordlogicalname'; Label = 'record type (by table)' }
    }
}

function Get-DemoTableSpecs {
    <#
      The tables the dataset writes, IN CREATE ORDER (parents first). Reset walks it backwards.
      Fields     - literal columns a dataset row may set under "fields" (anything else is a validation error).
      Dates      - columns a row may set under "dates" as a day offset ("-3d", "+14d", "-3d 14:30").
      Reference  - friendly name -> lookup column + the reference table that names the target (see Get-DemoTaxonomyTables).
      Options    - friendly name -> picklist or status-reason (statuscode) column (the dataset gives the LABEL; the loader reads the
                   value from metadata). A statuscode label resolves only to an Active-state reason: a create cannot carry an
                   Inactive one without its statecode.
      Links      - friendly name -> lookup column + the dataset section the target row lives in.
      Required   - friendly names every row must give (Reference, Options or Links).
      Regarding  - links that file the row under a matter or project; the row then also gets the regarding stamp columns.
      OneParent  - (optional) links of which a row must give exactly one (a budget is under a matter or a project, not both).
    #>
    $regardingStamp = @{ RecordType = 'sprk_regardingrecordtype'; Id = 'sprk_regardingrecordid'; Name = 'sprk_regardingrecordname'; Number = 'sprk_regardingrecordnumber' }
    return @(
        @{
            Section = 'organizations'; Logical = 'sprk_organization'; EntitySet = 'sprk_organizations'; IdColumn = 'sprk_organizationid'
            NaturalKey = 'sprk_organizationname'; DisplayName = 'sprk_organizationname'; DisplayNumber = $null
            Fields = @('sprk_organizationname', 'sprk_domain'); Dates = @()
            Reference = @{ organizationType = @{ Column = 'sprk_organizationtype'; Table = 'sprk_organizationtype_ref' } }
            Options = @{}; Links = @{}; Required = @('organizationType'); Regarding = @()
        }
        @{
            Section = 'contacts'; Logical = 'contact'; EntitySet = 'contacts'; IdColumn = 'contactid'
            NaturalKey = 'emailaddress1'; DisplayName = $null; DisplayNumber = $null
            Fields = @('firstname', 'lastname', 'emailaddress1', 'telephone1', 'mobilephone', 'jobtitle'); Dates = @()
            Reference = @{ contactType = @{ Column = 'sprk_contacttype'; Table = 'sprk_contacttype_ref' } }
            Options = @{}
            Links = @{ organization = @{ Column = 'sprk_organization'; Section = 'organizations' } }
            Required = @('contactType', 'organization'); Regarding = @()
        }
        @{
            Section = 'matters'; Logical = 'sprk_matter'; EntitySet = 'sprk_matters'; IdColumn = 'sprk_matterid'
            NaturalKey = 'sprk_matternumber'; DisplayName = 'sprk_mattername'; DisplayNumber = 'sprk_matternumber'
            Fields = @('sprk_matternumber', 'sprk_mattername', 'sprk_matterdescription', 'sprk_highpriority'); Dates = @('sprk_openeddate', 'sprk_nextreviewdate')
            Reference = @{
                matterType   = @{ Column = 'sprk_mattertype'; Table = 'sprk_mattertype_ref' }
                practiceArea = @{ Column = 'sprk_practicearea'; Table = 'sprk_practicearea_ref' }
            }
            Options = @{}
            Links = @{
                assignedLawFirm1   = @{ Column = 'sprk_assignedlawfirm1'; Section = 'organizations' }
                assignedAttorney1  = @{ Column = 'sprk_assignedattorney1'; Section = 'contacts' }
                assignedAttorney2  = @{ Column = 'sprk_assignedattorney2'; Section = 'contacts' }
                assignedParalegal1 = @{ Column = 'sprk_assignedparalegal1'; Section = 'contacts' }
                assignedToInternal = @{ Column = 'sprk_assignedtointernal'; Section = 'contacts' }
            }
            Required = @('matterType', 'practiceArea'); Regarding = @()
        }
        @{
            Section = 'projects'; Logical = 'sprk_project'; EntitySet = 'sprk_projects'; IdColumn = 'sprk_projectid'
            NaturalKey = 'sprk_projectnumber'; DisplayName = 'sprk_projectname'; DisplayNumber = 'sprk_projectnumber'
            Fields = @('sprk_projectnumber', 'sprk_projectname', 'sprk_projectdescription', 'sprk_highpriority'); Dates = @('sprk_openeddate', 'sprk_nextreviewdate')
            Reference = @{
                projectType  = @{ Column = 'sprk_projecttype_ref'; Table = 'sprk_projecttype_ref' }
                practiceArea = @{ Column = 'sprk_practicearea'; Table = 'sprk_practicearea_ref' }
            }
            Options = @{}
            Links = @{
                assignedLawFirm1   = @{ Column = 'sprk_assignedlawfirm1'; Section = 'organizations' }
                assignedAttorney1  = @{ Column = 'sprk_assignedattorney1'; Section = 'contacts' }
                assignedToInternal = @{ Column = 'sprk_assignedtointernal'; Section = 'contacts' }
            }
            Required = @('projectType'); Regarding = @()
        }
        @{
            # W5: a budget per matter (sprk_budget). An ordinary tagged row, like an event: the table carries no server-side rule a
            # direct create skips (CoreAncestorResolver lists it as an intermediate with no stamp; its number is Dataverse's own
            # autonumber, never written here). The BFF's child-record create refuses importsequencenumber, so a budget made there
            # could not be tagged, reset or redated. See scripts/demo-data/README.md "eBilling".
            Section = 'budgets'; Logical = 'sprk_budget'; EntitySet = 'sprk_budgets'; IdColumn = 'sprk_budgetid'
            NaturalKey = 'sprk_name'; DisplayName = 'sprk_name'; DisplayNumber = $null
            Fields = @('sprk_name', 'sprk_totalbudget', 'sprk_currency'); Dates = @('sprk_budgetstartdate', 'sprk_budgetenddate')
            Reference = @{}
            Options = @{
                budgetStatus = @{ Column = 'sprk_budgetstatus' }
                budgetPeriod = @{ Column = 'sprk_budgetperiod' }
            }
            Links = @{
                matter  = @{ Column = 'sprk_matter'; Section = 'matters' }
                project = @{ Column = 'sprk_project'; Section = 'projects' }
            }
            Required = @('budgetStatus'); Regarding = @(); OneParent = @('matter', 'project')
        }
        @{
            Section = 'events'; Logical = 'sprk_event'; EntitySet = 'sprk_events'; IdColumn = 'sprk_eventid'
            NaturalKey = 'sprk_eventname'; DisplayName = 'sprk_eventname'; DisplayNumber = $null
            Fields = @('sprk_eventname', 'sprk_description', 'sprk_highpriority'); Dates = @('sprk_duedate', 'sprk_completeddate', 'sprk_plannedstart', 'sprk_plannedend')
            Reference = @{ eventTypeCode = @{ Column = 'sprk_eventtype_ref'; Table = 'sprk_eventtype_ref'; CodeColumn = 'sprk_eventtypecode' } }
            Options = @{
                status   = @{ Column = 'statuscode' }  # D-28 (#3246): statuscode is authoritative; only Active-state reasons resolve
                priority = @{ Column = 'sprk_priority' }
            }
            Links = @{
                regardingMatter  = @{ Column = 'sprk_regardingmatter'; Section = 'matters'; Regarding = 'sprk_matter' }
                regardingProject = @{ Column = 'sprk_regardingproject'; Section = 'projects'; Regarding = 'sprk_project' }
                assignedTo       = @{ Column = 'sprk_assignedto'; Section = 'contacts' }
            }
            Required = @('eventTypeCode', 'status', 'priority'); Regarding = $regardingStamp
        }
        @{
            Section = 'todos'; Logical = 'sprk_todo'; EntitySet = 'sprk_todos'; IdColumn = 'sprk_todoid'
            NaturalKey = 'sprk_name'; DisplayName = 'sprk_name'; DisplayNumber = $null
            Fields = @('sprk_name', 'sprk_description', 'sprk_highpriority'); Dates = @('sprk_duedate')
            Reference = @{}
            Options = @{ priority = @{ Column = 'sprk_priority' } }
            Links = @{
                regardingMatter  = @{ Column = 'sprk_regardingmatter'; Section = 'matters'; Regarding = 'sprk_matter' }
                regardingProject = @{ Column = 'sprk_regardingproject'; Section = 'projects'; Regarding = 'sprk_project' }
                assignedTo       = @{ Column = 'sprk_assignedto'; Section = 'contacts' }
            }
            Required = @('priority'); Regarding = $regardingStamp
        }
        @{
            Section = 'communications'; Logical = 'sprk_communication'; EntitySet = 'sprk_communications'; IdColumn = 'sprk_communicationid'
            NaturalKey = 'sprk_name'; DisplayName = 'sprk_name'; DisplayNumber = $null
            Fields = @('sprk_name', 'sprk_subject', 'sprk_body', 'sprk_from', 'sprk_to', 'sprk_cc'); Dates = @('sprk_sentat', 'sprk_receiveddate')
            Reference = @{}
            Options = @{
                direction         = @{ Column = 'sprk_direction' }
                communicationType = @{ Column = 'sprk_communicationtype' }
                bodyFormat        = @{ Column = 'sprk_bodyformat' }
            }
            Links = @{
                regardingMatter  = @{ Column = 'sprk_regardingmatter'; Section = 'matters'; Regarding = 'sprk_matter' }
                regardingProject = @{ Column = 'sprk_regardingproject'; Section = 'projects'; Regarding = 'sprk_project' }
            }
            Required = @('direction', 'communicationType', 'bodyFormat'); Regarding = $regardingStamp
        }
        @{
            Section = 'documents'; Logical = 'sprk_document'; EntitySet = 'sprk_documents'; IdColumn = 'sprk_documentid'
            NaturalKey = 'sprk_documentname'; DisplayName = 'sprk_documentname'; DisplayNumber = $null
            Fields = @('sprk_documentname', 'sprk_documentdescription'); Dates = @()
            Reference = @{}
            Options = @{
                documentType   = @{ Column = 'sprk_documenttype' }
                documentStatus = @{ Column = 'sprk_documentstatus' }
            }
            Links = @{
                matter  = @{ Column = 'sprk_matter'; Section = 'matters' }
                project = @{ Column = 'sprk_project'; Section = 'projects' }
            }
            Required = @('documentType', 'documentStatus'); Regarding = @()
            # Metadata only: sprk_hasfile is written false and no pointer column (driveitemid, graphitemid ...) is ever written.
            # See scripts/demo-data/README.md "Documents and files".
        }
    )
}

function Get-DemoSectionOrder {
    return @(Get-DemoTableSpecs | ForEach-Object { $_.Section })
}

function Get-DemoResetOrder {
    <# Reset deletes children before parents: the create order, reversed. #>
    $order = @(Get-DemoSectionOrder)
    [array]::Reverse($order)
    return $order
}

function Get-DemoReservedColumns {
    <# Columns the loader owns: a dataset row may not set them. #>
    return @(
        'importsequencenumber', 'ownerid', 'owningbusinessunit', 'owninguser', 'owningteam', 'createdon', 'modifiedon', 'createdby', 'modifiedby',
        'overriddencreatedon', 'statecode', 'statuscode', 'sprk_hasfile', 'sprk_graphitemid', 'sprk_graphdriveid', 'sprk_driveitemid',
        'sprk_graphitemidbound', 'sprk_containerid', 'sprk_searchindexname', 'sprk_ai_search_index'
    )
}

function Get-DemoSpecColumns {
    <# Every column the loader writes on a table: used to check the target's schema before anything is written. #>
    param([Parameter(Mandatory)][hashtable]$Spec)
    $cols = New-Object System.Collections.Generic.List[string]
    $cols.Add('importsequencenumber'); $cols.Add('ownerid')
    foreach ($c in $Spec.Fields) { $cols.Add($c) }
    foreach ($c in $Spec.Dates) { $cols.Add($c) }
    foreach ($d in $Spec.Reference.Values) { $cols.Add($d.Column); if ($d.Contains('CodeColumn')) { $cols.Add($d.CodeColumn) } }
    foreach ($d in $Spec.Options.Values) { $cols.Add($d.Column) }
    foreach ($d in $Spec.Links.Values) { $cols.Add($d.Column) }
    if ($Spec.Regarding -is [hashtable] -and $Spec.Regarding.Count -gt 0) { foreach ($c in $Spec.Regarding.Values) { $cols.Add($c) } }
    if ($Spec.Section -eq 'documents') { $cols.Add('sprk_hasfile') }
    return @($cols | Select-Object -Unique)
}

function Get-DemoLookupColumns {
    <# The lookup columns the loader binds on a table (their navigation property names are read from the target). #>
    param([Parameter(Mandatory)][hashtable]$Spec)
    $cols = New-Object System.Collections.Generic.List[string]
    foreach ($d in $Spec.Reference.Values) { $cols.Add($d.Column) }
    foreach ($d in $Spec.Links.Values) { $cols.Add($d.Column) }
    if ($Spec.Regarding -is [hashtable] -and $Spec.Regarding.Count -gt 0) { $cols.Add($Spec.Regarding.RecordType) }
    return @($cols | Select-Object -Unique)
}

function ConvertTo-DemoODataString {
    <# Single quotes doubled, the OData string-literal rule. The caller URL-encodes the whole $filter. #>
    param([Parameter(Mandatory)][string]$Value)
    return $Value.Replace("'", "''")
}

function ConvertTo-DemoQuery {
    <# 'set?$select=...&$filter=...' with the filter URL-encoded. The one place a Web API path is assembled. #>
    param([Parameter(Mandatory)][string]$Set, [string]$Select, [string]$Filter)
    $q = $Set
    $sep = '?'
    if ($Select) { $q += $sep + '$select=' + $Select; $sep = '&' }
    if ($Filter) { $q += $sep + '$filter=' + [uri]::EscapeDataString($Filter) }
    return $q
}

function Get-DemoOptionMap {
    <#
      A picklist's options as English label -> value. Labels are matched on the 1033 (English) entry of LocalizedLabels,
      NOT UserLocalizedLabel: that one follows the signed-in operator's language, so a French-speaking operator would
      see no 'Open' and the load would stop. Input is the Options array of OptionSet metadata. An option with no 1033
      label is left out; a label two options share is reported as ambiguous (value -1) rather than guessed.
    #>
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Options)
    $map = @{}
    foreach ($opt in $Options) {
        $en = @($opt.Label.LocalizedLabels | Where-Object { $_.LanguageCode -eq 1033 }) | Select-Object -First 1
        if ($null -eq $en -or [string]::IsNullOrEmpty("$($en.Label)")) { continue }
        $label = "$($en.Label)"
        if ($map.ContainsKey($label)) { $map[$label] = -1 } else { $map[$label] = [int]$opt.Value }
    }
    return $map
}

function ConvertFrom-DemoDateOffset {
    <# The one parser of a dataset date offset ("-3d", "+14d", "14d", "-3d 14:30"): Days, HasTime, Hour, Minute. Throws on any other shape. #>
    param([Parameter(Mandatory)][string]$Offset)
    if ($Offset -notmatch '^(?<days>[+-]?\d{1,4})d(?: (?<h>[01]\d|2[0-3]):(?<m>[0-5]\d))?$') {
        throw "Date offset '$Offset' is not '<n>d' or '<n>d HH:mm' (for example '-3d' or '+14d 09:30')."
    }
    $hasTime = [bool]$Matches['h']
    return [pscustomobject]@{
        Days    = [int]$Matches['days']
        HasTime = $hasTime
        Hour    = $(if ($hasTime) { [int]$Matches['h'] } else { 0 })
        Minute  = $(if ($hasTime) { [int]$Matches['m'] } else { 0 })
    }
}

function ConvertTo-DemoDateValue {
    <#
      "-3d" / "+14d" / "14d" -> 'yyyy-MM-dd'; "-3d 14:30" -> 'yyyy-MM-ddTHH:mm:00Z' (UTC). Offsets are from -Today, so a
      dataset loaded in a year still looks current. Throws on any other shape.
    #>
    param([Parameter(Mandatory)][string]$Offset, [Parameter(Mandatory)][datetime]$Today)
    $o = ConvertFrom-DemoDateOffset -Offset $Offset
    $day = $Today.Date.AddDays($o.Days)
    if ($o.HasTime) {
        return $day.AddHours($o.Hour).AddMinutes($o.Minute).ToString("yyyy-MM-dd'T'HH:mm:00'Z'", [System.Globalization.CultureInfo]::InvariantCulture)
    }
    return $day.ToString('yyyy-MM-dd', [System.Globalization.CultureInfo]::InvariantCulture)
}

function ConvertFrom-DemoDateColumnValue {
    <#
      A date column as Dataverse returns it: 'yyyy-MM-dd' (date-only column), 'yyyy-MM-ddTHH:mm:ssZ' (date-time column), or,
      because Invoke-RestMethod converts ISO strings, a [datetime] / [datetimeoffset]. Returns Date (UTC day, midnight),
      TimeOfDay (UTC) and DateOnly (true when the column came back without a time). Throws on a value it cannot read.
    #>
    param([Parameter(Mandatory)]$Value)
    $ci = [System.Globalization.CultureInfo]::InvariantCulture
    if ($Value -is [datetimeoffset]) { $utc = $Value.UtcDateTime; return [pscustomobject]@{ Date = $utc.Date; TimeOfDay = $utc.TimeOfDay; DateOnly = $false } }
    if ($Value -is [datetime]) {
        # Unspecified = a date-only value some PowerShell versions convert; Local = a Z value converted to the machine's zone.
        $utc = if ($Value.Kind -eq [System.DateTimeKind]::Local) { $Value.ToUniversalTime() } else { $Value }
        return [pscustomobject]@{ Date = $utc.Date; TimeOfDay = $utc.TimeOfDay; DateOnly = ($Value.Kind -eq [System.DateTimeKind]::Unspecified -and $Value.TimeOfDay -eq [timespan]::Zero) }
    }
    $s = "$Value".Trim()
    if ($s -match '^\d{4}-\d{2}-\d{2}$') { return [pscustomobject]@{ Date = [datetime]::ParseExact($s, 'yyyy-MM-dd', $ci); TimeOfDay = [timespan]::Zero; DateOnly = $true } }
    $dto = [datetimeoffset]::MinValue
    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
    if (-not [datetimeoffset]::TryParse($s, $ci, $styles, [ref]$dto)) { throw "'$s' is not a date Dataverse would return." }
    return [pscustomobject]@{ Date = $dto.UtcDateTime.Date; TimeOfDay = $dto.UtcDateTime.TimeOfDay; DateOnly = $false }
}

function Get-DemoRowProperty {
    <# A dataset row's optional object property as a hashtable (empty when absent). #>
    param($Row, [Parameter(Mandatory)][string]$Name)
    $result = [ordered]@{}
    if ($null -eq $Row) { return $result }
    $prop = $Row.PSObject.Properties[$Name]
    if ($null -eq $prop -or $null -eq $prop.Value) { return $result }
    foreach ($p in $prop.Value.PSObject.Properties) { $result[$p.Name] = $p.Value }
    return $result
}

function Get-DemoSeedReference {
    <#
      The reference values the dataset may name, READ FROM THE SEED FILES THEMSELVES so they cannot drift:
        taxonomy names  - scripts/seed-data/reference/packs/legal-standard/<table>.json (the D4 pack; the name column
                          each pack file declares in "nameColumn"),
        event types     - scripts/seed-data/reference/sprk_eventtype_ref.json (code, name, id, requires*Date),
        choice labels and record types - scripts/demo-data/reference-names.json (a metadata snapshot: no seed file
                          carries them).
      Returns an object shaped like the old snapshot (taxonomy, eventTypes, options, recordTypes) for Test-DemoDataset.
      Throws when a seed file is missing: a missing file is a failure, never an empty list.
    #>
    param(
        [string]$ScriptsRoot = (Join-Path $PSScriptRoot '..'),
        [string]$OptionsFile = (Join-Path $PSScriptRoot 'reference-names.json')
    )
    $packDir = Join-Path $ScriptsRoot 'seed-data' 'reference' 'packs' 'legal-standard'
    $eventSeed = Join-Path $ScriptsRoot 'seed-data' 'reference' 'sprk_eventtype_ref.json'
    foreach ($f in $packDir, $eventSeed, $OptionsFile) {
        if (-not (Test-Path $f)) { throw "Reference source not found: $f (the demo dataset is checked against the D4 taxonomy pack, the event-type seed and reference-names.json)." }
    }

    $taxonomy = [ordered]@{}
    foreach ($table in 'sprk_mattertype_ref', 'sprk_practicearea_ref', 'sprk_projecttype_ref', 'sprk_contacttype_ref', 'sprk_organizationtype_ref') {
        $file = Join-Path $packDir "$table.json"
        if (-not (Test-Path $file)) { throw "Taxonomy pack file not found: $file" }
        $pack = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
        $nameColumn = "$($pack.nameColumn)"
        if (-not $nameColumn) { throw "Taxonomy pack file $file declares no nameColumn." }
        $taxonomy[$table] = @($pack.rows | ForEach-Object { "$($_.$nameColumn)" })
    }

    $seed = Get-Content $eventSeed -Raw -Encoding UTF8 | ConvertFrom-Json
    $eventTypes = @($seed.rows | ForEach-Object {
            [pscustomobject]@{
                id               = "$($_.sprk_eventtype_refid)"
                code             = "$($_.sprk_eventtypecode)"
                name             = "$($_.sprk_name)"
                requiresDueDate  = [bool]$_.sprk_requiredduedate
                requiresBaseDate = [bool]$_.sprk_requiresbasedate
            }
        })

    $opts = Get-Content $OptionsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    return [pscustomobject]@{
        taxonomy    = [pscustomobject]$taxonomy
        eventTypes  = $eventTypes
        options     = $opts.options
        recordTypes = @($opts.recordTypes)
    }
}

function Test-DemoDataset {
    <#
      Validates the dataset against the table specs and, when -Reference (Get-DemoSeedReference) is given, against
      the reference values. Returns an array of error strings (empty = valid). Never throws on bad data.
    #>
    param([Parameter(Mandatory)]$Dataset, $Reference)

    $errors = New-Object System.Collections.Generic.List[string]
    $specs = @(Get-DemoTableSpecs)

    if (-not $Dataset.datasetVersion -or "$($Dataset.datasetVersion)" -notmatch '^\d+\.\d+\.\d+$') {
        $errors.Add("datasetVersion is missing or not 'major.minor.patch'.")
    }

    $allKeys = @{}
    $sectionKeys = @{}
    foreach ($spec in $specs) { $sectionKeys[$spec.Section] = @{} }

    # Pass 1: shape, keys, natural keys.
    foreach ($spec in $specs) {
        $rows = @($Dataset.($spec.Section))
        if ($rows.Count -eq 0 -or $null -eq $rows[0]) { $errors.Add("Section '$($spec.Section)' is missing or empty."); continue }
        $naturalKeys = @{}
        foreach ($row in $rows) {
            $key = "$($row.key)"
            if (-not $key) { $errors.Add("$($spec.Section): a row has no 'key'."); continue }
            $where = "$($spec.Section)/$key"
            if ($allKeys.ContainsKey($key)) { $errors.Add("$where : duplicate key (first used in $($allKeys[$key]))."); continue }
            $allKeys[$key] = $spec.Section
            $sectionKeys[$spec.Section][$key] = $row

            $fields = Get-DemoRowProperty $row 'fields'
            $nk = $fields[$spec.NaturalKey]
            if ([string]::IsNullOrWhiteSpace("$nk")) { $errors.Add("$where : fields.$($spec.NaturalKey) (the natural key) is missing.") }
            else {
                $nkLower = "$nk".ToLowerInvariant()
                if ($naturalKeys.ContainsKey($nkLower)) { $errors.Add("$where : natural key '$nk' ($($spec.NaturalKey)) duplicates $($naturalKeys[$nkLower]).") }
                else { $naturalKeys[$nkLower] = $key }
            }
            foreach ($f in $fields.Keys) {
                if ($f -in (Get-DemoReservedColumns)) { $errors.Add("$where : fields.$f is set by the loader and must not appear in the dataset.") }
                elseif ($f -notin $spec.Fields) { $errors.Add("$where : fields.$f is not a column the loader writes for $($spec.Section) (allowed: $($spec.Fields -join ', ')).") }
            }
        }
    }

    # Pass 2: references, options, links, dates, per-type rules.
    foreach ($spec in $specs) {
        foreach ($row in @($Dataset.($spec.Section))) {
            if ($null -eq $row -or -not $row.key) { continue }
            $where = "$($spec.Section)/$($row.key)"
            $rowRefs = Get-DemoRowProperty $row 'reference'
            $options = Get-DemoRowProperty $row 'options'
            $links = Get-DemoRowProperty $row 'links'
            $dates = Get-DemoRowProperty $row 'dates'

            foreach ($name in $spec.Required) {
                if (-not ($rowRefs.Contains($name) -or $options.Contains($name) -or $links.Contains($name))) { $errors.Add("$where : '$name' is required.") }
            }
            foreach ($name in $rowRefs.Keys) {
                if (-not $spec.Reference.Contains($name)) { $errors.Add("$where : reference.$name is not valid for $($spec.Section)."); continue }
                if ($Reference) {
                    $table = $spec.Reference[$name].Table
                    if ($table -eq 'sprk_eventtype_ref') {
                        if (-not (@($Reference.eventTypes) | Where-Object { $_.code -ceq "$($rowRefs[$name])" })) { $errors.Add("$where : event type code '$($rowRefs[$name])' is not an event type in scripts/seed-data/reference/sprk_eventtype_ref.json.") }
                    }
                    elseif ($Reference.taxonomy.PSObject.Properties.Name -notcontains $table -or @($Reference.taxonomy.$table) -cnotcontains "$($rowRefs[$name])") {
                        $errors.Add("$where : $name '$($rowRefs[$name])' is not a $table name in the D4 pack (scripts/seed-data/reference/packs/legal-standard/$table.json).")
                    }
                }
            }
            foreach ($name in $options.Keys) {
                if (-not $spec.Options.Contains($name)) { $errors.Add("$where : options.$name is not valid for $($spec.Section)."); continue }
                if ($Reference) {
                    $optKey = "$($spec.Logical).$($spec.Options[$name].Column)"
                    $labels = if ($Reference.options.PSObject.Properties.Name -contains $optKey) { @($Reference.options.$optKey) } else { @() }
                    if ($labels -cnotcontains "$($options[$name])") { $errors.Add("$where : $name '$($options[$name])' is not an option label of $optKey.") }
                }
            }
            $regardingCount = 0
            foreach ($name in $links.Keys) {
                if (-not $spec.Links.Contains($name)) { $errors.Add("$where : links.$name is not valid for $($spec.Section)."); continue }
                $target = $spec.Links[$name]
                if (-not $sectionKeys[$target.Section].ContainsKey("$($links[$name])")) { $errors.Add("$where : links.$name '$($links[$name])' is not a row key in section '$($target.Section)'.") }
                if ($target.Contains('Regarding')) { $regardingCount++ }
            }
            if ($spec.Contains('OneParent')) {
                $parents = @($spec.OneParent | Where-Object { $links.Contains($_) })
                if ($parents.Count -ne 1) { $errors.Add("$where : must name exactly one of links.$($spec.OneParent -join ' / links.'); it names $($parents.Count).") }
            }
            if ($spec.Regarding -is [hashtable] -and $spec.Regarding.Count -gt 0 -and $regardingCount -ne 1) {
                $errors.Add("$where : must be filed under exactly one matter or project (links.regardingMatter or links.regardingProject); it has $regardingCount.")
            }
            foreach ($col in $dates.Keys) {
                if ($col -notin $spec.Dates) { $errors.Add("$where : dates.$col is not a date column the loader writes for $($spec.Section) (allowed: $($spec.Dates -join ', ')).") }
                try { $null = ConvertTo-DemoDateValue -Offset "$($dates[$col])" -Today ([datetime]'2026-01-01') } catch { $errors.Add("$where : dates.$col - $($_.Exception.Message)") }
            }
            if ($spec.Section -eq 'events' -and $Reference -and $rowRefs.Contains('eventTypeCode')) {
                $et = @($Reference.eventTypes) | Where-Object { $_.code -ceq "$($rowRefs['eventTypeCode'])" } | Select-Object -First 1
                if ($et -and $et.requiresDueDate -and -not $dates.Contains('sprk_duedate')) { $errors.Add("$where : event type $($et.code) requires a due date (dates.sprk_duedate).") }
                if ($et -and $et.requiresBaseDate) { $errors.Add("$where : event type $($et.code) requires a base date, which the loader does not write.") }
            }
            $fileProp = $row.PSObject.Properties['file']
            if ($fileProp) {
                if ($spec.Section -ne 'documents') { $errors.Add("$where : 'file' belongs to documents only.") }
                elseif ("$($fileProp.Value)" -notmatch (Get-DemoDocumentSourcePattern)) { $errors.Add("$where : file '$($fileProp.Value)' must be a Markdown file name under scripts/demo-data/documents/ (letters, digits, '.', '-', '_'; ending .md).") }
            }
        }
    }
    foreach ($e in @(Test-DemoPersonas -Dataset $Dataset)) { $errors.Add($e) }
    foreach ($e in @(Test-DemoBilling -Dataset $Dataset)) { $errors.Add($e) }
    return $errors.ToArray()
}

function Get-DemoReferenceRequirements {
    <#
      Every reference value the dataset needs from the TARGET stamp, de-duplicated: taxonomy names, event type codes,
      record types (by table), option labels. Used by the loader to resolve everything before it writes.
    #>
    param([Parameter(Mandatory)]$Dataset)
    $found = [ordered]@{}
    foreach ($spec in (Get-DemoTableSpecs)) {
        $anyRegarding = $false
        foreach ($row in @($Dataset.($spec.Section))) {
            if ($null -eq $row) { continue }
            $rowRefs = Get-DemoRowProperty $row 'reference'
            $options = Get-DemoRowProperty $row 'options'
            $links = Get-DemoRowProperty $row 'links'
            foreach ($name in $rowRefs.Keys) {
                if (-not $spec.Reference.Contains($name)) { continue }
                $table = $spec.Reference[$name].Table
                $found["T|$table|$($rowRefs[$name])"] = [pscustomobject]@{ Kind = 'taxonomy'; Table = $table; Entity = $null; Column = $null; Name = "$($rowRefs[$name])" }
            }
            foreach ($name in $options.Keys) {
                if (-not $spec.Options.Contains($name)) { continue }
                $col = $spec.Options[$name].Column
                $found["O|$($spec.Logical)|$col|$($options[$name])"] = [pscustomobject]@{ Kind = 'option'; Table = $null; Entity = $spec.Logical; Column = $col; Name = "$($options[$name])" }
            }
            foreach ($name in $links.Keys) {
                if ($spec.Links.Contains($name) -and $spec.Links[$name].Contains('Regarding')) {
                    $logical = $spec.Links[$name].Regarding
                    $found["T|sprk_recordtype_ref|$logical"] = [pscustomobject]@{ Kind = 'taxonomy'; Table = 'sprk_recordtype_ref'; Entity = $null; Column = $null; Name = $logical }
                }
            }
        }
    }
    return @($found.Values)
}

function New-DemoPayload {
    <#
      Builds the POST body for one dataset row. Pure: the Context carries everything resolved from the target.
        Context.Today        [datetime]   the day date offsets count from
        Context.OwnerTeamId  [string]     the team that owns the row (null = leave the operator as owner; the loader warns)
        Context.Nav          hashtable    entity logical name -> (lookup column -> navigation property name)
        Context.RefIds       hashtable    reference table -> (name or code -> id)
        Context.OptionValues hashtable    'entity.column' -> (label -> int value)
        Context.KeyIds       hashtable    section -> (row key -> id of the created or existing row)
        Context.KeyInfo      hashtable    section -> (row key -> @{ Name; Number }), for the regarding stamp
      The payload always carries the tag, and always carries a team owner when one is given.
    #>
    param(
        [Parameter(Mandatory)][hashtable]$Spec,
        [Parameter(Mandatory)]$Row,
        [Parameter(Mandatory)][hashtable]$Context
    )
    $payload = [ordered]@{}
    $payload['importsequencenumber'] = Get-DemoImportSequenceNumber

    foreach ($kv in (Get-DemoRowProperty $Row 'fields').GetEnumerator()) { $payload[$kv.Key] = $kv.Value }
    foreach ($kv in (Get-DemoRowProperty $Row 'dates').GetEnumerator()) { $payload[$kv.Key] = ConvertTo-DemoDateValue -Offset "$($kv.Value)" -Today $Context.Today }

    function Add-Bind([string]$Column, [string]$TargetSet, [string]$Id) {
        $nav = $Context.Nav[$Spec.Logical][$Column]
        if (-not $nav) { throw "No navigation property known for $($Spec.Logical).$Column on the target; the schema check should have caught this." }
        $payload["$nav@odata.bind"] = "/$TargetSet($Id)"
    }

    $taxonomy = Get-DemoTaxonomyTables
    foreach ($kv in (Get-DemoRowProperty $Row 'reference').GetEnumerator()) {
        $def = $Spec.Reference[$kv.Key]
        $id = $Context.RefIds[$def.Table]["$($kv.Value)"]
        if (-not $id) { throw "$($Spec.Section): $($def.Table) '$($kv.Value)' was not resolved." }
        Add-Bind $def.Column $taxonomy[$def.Table].EntitySet $id
        if ($def.Contains('CodeColumn')) { $payload[$def.CodeColumn] = "$($kv.Value)" }
    }
    foreach ($kv in (Get-DemoRowProperty $Row 'options').GetEnumerator()) {
        $def = $Spec.Options[$kv.Key]
        $map = $Context.OptionValues["$($Spec.Logical).$($def.Column)"]
        if ($null -eq $map -or -not $map.ContainsKey("$($kv.Value)")) { throw "$($Spec.Section): option '$($kv.Value)' of $($Spec.Logical).$($def.Column) was not resolved." }
        $payload[$def.Column] = [int]$map["$($kv.Value)"]
    }

    $allSpecs = @{}
    foreach ($s in (Get-DemoTableSpecs)) { $allSpecs[$s.Section] = $s }
    foreach ($kv in (Get-DemoRowProperty $Row 'links').GetEnumerator()) {
        $def = $Spec.Links[$kv.Key]
        $id = $Context.KeyIds[$def.Section]["$($kv.Value)"]
        if (-not $id) { throw "$($Spec.Section): link '$($kv.Key)' -> '$($kv.Value)' has no row id (the parent was not created)." }
        Add-Bind $def.Column $allSpecs[$def.Section].EntitySet $id
        if ($def.Contains('Regarding') -and $Spec.Regarding -is [hashtable] -and $Spec.Regarding.Count -gt 0) {
            $info = $Context.KeyInfo[$def.Section]["$($kv.Value)"]
            $recordTypeId = $Context.RefIds['sprk_recordtype_ref'][$def.Regarding]
            if (-not $recordTypeId) { throw "$($Spec.Section): record type for table '$($def.Regarding)' was not resolved." }
            Add-Bind $Spec.Regarding.RecordType 'sprk_recordtype_refs' $recordTypeId
            $payload[$Spec.Regarding.Id] = "$id"
            if ($info.Name) { $payload[$Spec.Regarding.Name] = $info.Name }
            if ($info.Number) { $payload[$Spec.Regarding.Number] = $info.Number }
        }
    }

    if ($Spec.Section -eq 'documents') { $payload['sprk_hasfile'] = $false }

    if ($Context.OwnerTeamId) { $payload['ownerid@odata.bind'] = "/teams($($Context.OwnerTeamId))" }
    return $payload
}

function Get-DemoNaturalKeyValue {
    param([Parameter(Mandatory)][hashtable]$Spec, [Parameter(Mandatory)]$Row)
    return "$((Get-DemoRowProperty $Row 'fields')[$Spec.NaturalKey])"
}

# --- The guard ---------------------------------------------------------------------------------------------------------

function Resolve-DemoDataverseUrl {
    <# 'https://x.crm.dynamics.com/' -> 'https://x.crm.dynamics.com'. Refuses anything that is not a Dataverse org URL. #>
    param([Parameter(Mandatory)][string]$Url)
    $u = $Url.Trim().TrimEnd('/')
    if ($u -notmatch '^https://[a-z0-9][a-z0-9-]*\.crm\d*\.dynamics\.com$') {
        throw "'$Url' is not a Dataverse environment URL (expected https://<org>.crm.dynamics.com, host only)."
    }
    return $u.ToLowerInvariant()
}

function Get-DemoEnvironmentTypeName {
    param($Value)
    $names = @{ 0 = 'Development'; 1 = 'Demo'; 2 = 'Sandbox'; 3 = 'Trial'; 4 = 'Partner'; 5 = 'Training'; 6 = 'Production' }
    if ($null -eq $Value -or "$Value" -eq '') { return '(not set)' }
    if ($names.ContainsKey([int]$Value)) { return $names[[int]$Value] }
    return "unknown($Value)"
}

function Test-DemoTargetAllowed {
    <#
      The demo guard (data plan Tier 4: never a production customer). The registry row (sprk_dataverseenvironment) of the
      target must be marked Environment Type = Demo (1) and be active. -AllowNonDemo is the operator's explicit override
      for any other row, or for a URL with no row, and always comes with a warning. A Production row (6) is refused even
      with the override: demo records on a paying customer's stamp are never the intent.
      Returns Allowed, Reasons (why refused) and Warnings (what the override accepted).
    #>
    param($RegistryRow, [switch]$AllowNonDemo)
    $reasons = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]

    if ($null -eq $RegistryRow) {
        # Only reached after a SUCCESSFUL registry read (a failed read throws in Get-DemoRegistryRowForUrl and never gets here).
        $reasons.Add('The registry was read successfully but has no row (sprk_dataverseenvironment) for this URL, so the target cannot be shown to be a demo stamp.')
    }
    else {
        $type = $RegistryRow.sprk_environmenttype
        $typeName = Get-DemoEnvironmentTypeName $type
        if ($null -ne $type -and "$type" -ne '' -and [int]$type -eq 6) {
            return [pscustomobject]@{ Allowed = $false; Reasons = @("The registry marks '$($RegistryRow.sprk_name)' as Production. Demo data is never loaded into a production environment, with or without -AllowNonDemo."); Warnings = @() }
        }
        if ($null -eq $type -or "$type" -eq '' -or [int]$type -ne 1) { $reasons.Add("The registry marks '$($RegistryRow.sprk_name)' as Environment Type '$typeName', not Demo.") }
        if ($RegistryRow.sprk_isactive -ne $true) { $reasons.Add("The registry row '$($RegistryRow.sprk_name)' is not active.") }
    }

    if ($reasons.Count -eq 0) { return [pscustomobject]@{ Allowed = $true; Reasons = @(); Warnings = @() } }
    if ($AllowNonDemo) {
        foreach ($r in $reasons) { $warnings.Add("-AllowNonDemo: $r") }
        return [pscustomobject]@{ Allowed = $true; Reasons = @(); Warnings = $warnings.ToArray() }
    }
    return [pscustomobject]@{ Allowed = $false; Reasons = $reasons.ToArray(); Warnings = @() }
}

function ConvertTo-DemoComparableHost {
    <#
      The host of a registry or target URL in one canonical form: 'https://X.crm.dynamics.com./main.aspx?a=1' ->
      'x.crm.dynamics.com'. Lower case, a trailing dot (a fully qualified name) removed, and the Web API alias host
      'x.api.crm.dynamics.com' mapped to the organization host 'x.crm.dynamics.com' (same environment). Used on BOTH sides
      of a registry comparison, so a trailing slash, a path, upper case, a port, a trailing dot or the api host never
      makes a Production row "not match". $null when no host can be read.
    #>
    param([string]$Url)
    if ([string]::IsNullOrWhiteSpace($Url)) { return $null }
    if ($Url.Trim() -match '^(?i:(?:https?://)?)([a-z0-9][a-z0-9.-]*)(?::\d+)?(?:[/?#].*)?$') { return (ConvertTo-DemoCanonicalHost $Matches[1]) }
    return $null
}

function ConvertTo-DemoCanonicalHost {
    <# Lower case, no trailing dot, '<org>.api.crm<N>.dynamics.com' -> '<org>.crm<N>.dynamics.com'. #>
    param([Parameter(Mandatory)][string]$HostName)
    $h = $HostName.Trim().ToLowerInvariant().TrimEnd('.')
    return ($h -replace '^([a-z0-9][a-z0-9-]*)\.api\.(crm\d*\.dynamics\.com)$', '$1.$2')
}

function Test-DemoRegistryUrlMatch {
    <# Does a registry row's sprk_dataverseurl name the target? A value whose shape cannot be read still matches when it mentions the target host (fail towards refusing). #>
    param([string]$RowUrl, [Parameter(Mandatory)][string]$Target)
    $t = ConvertTo-DemoComparableHost $Target
    if (-not $t) { throw "Target '$Target' has no readable host." }
    $h = ConvertTo-DemoComparableHost $RowUrl
    if ($h) { return ($h -eq $t) }
    # Unreadable shape: look for the host inside the text, with the same normalisation (api alias, trailing dot) as above.
    $text = $RowUrl.ToLowerInvariant() -replace '\.api\.(crm\d*\.dynamics\.com)', '.$1' -replace '(dynamics\.com)\.(?=[^a-z0-9-]|$)', '$1'
    return $text.Contains($t)
}

function Get-DemoRegistryRowForUrl {
    <#
      The registry row for a target URL. -ReadRows returns every registry row (the loader's reader calls Dataverse).
      A FAILED READ THROWS: it is never "no row", because "no row" lets -AllowNonDemo through. Precedence among rows that
      name the URL: a Production row (always, active or not) > the one active row (two active rows throw) > the first
      inactive row. $null only when the registry was read and no row names the URL.
    #>
    param([Parameter(Mandatory)][scriptblock]$ReadRows, [Parameter(Mandatory)][string]$Target)
    try { $rows = @(& $ReadRows) }
    catch { throw "The environment registry could not be read ($_). Refusing: a failed read is never treated as 'no registry row'." }
    $match = @($rows | Where-Object { $_.sprk_dataverseurl -and (Test-DemoRegistryUrlMatch -RowUrl "$($_.sprk_dataverseurl)" -Target $Target) })
    $production = @($match | Where-Object { $null -ne $_.sprk_environmenttype -and "$($_.sprk_environmenttype)" -ne '' -and [int]$_.sprk_environmenttype -eq 6 })
    if ($production.Count -ge 1) { return $production[0] }
    $active = @($match | Where-Object { $_.sprk_isactive -eq $true })
    if ($active.Count -gt 1) { throw "$($active.Count) active registry rows name the URL $Target; refusing to guess." }
    if ($active.Count -eq 1) { return $active[0] }
    if ($match.Count -ge 1) { return $match[0] }
    return $null
}

function Resolve-DemoTarget {
    <#
      The guard wiring: registry row + guard verdict for one target. -CustomerRow is the row found by -CustomerId (the
      URL lookup still runs, and a Production row anywhere that names the same URL wins). Throws when the registry
      cannot be read; returns Row and Guard (Test-DemoTargetAllowed) otherwise.
    #>
    param([Parameter(Mandatory)][scriptblock]$ReadRows, [Parameter(Mandatory)][string]$Target, $CustomerRow, [switch]$AllowNonDemo)
    $urlRow = Get-DemoRegistryRowForUrl -ReadRows $ReadRows -Target $Target
    $row = if ($CustomerRow) { $CustomerRow } else { $urlRow }
    if ($CustomerRow -and $urlRow -and "$($urlRow.sprk_environmenttype)" -ne '' -and [int]$urlRow.sprk_environmenttype -eq 6) { $row = $urlRow }
    $guard = Test-DemoTargetAllowed -RegistryRow $row -AllowNonDemo:$AllowNonDemo
    return [pscustomobject]@{ Row = $row; Guard = $guard }
}

function Assert-DemoTargetAllowed {
    <#
      The refusal itself. The loader calls this unconditionally, before anything else touches the target: it THROWS when the
      guard says no (a Production row, a non-Demo or inactive row, no row without -AllowNonDemo) and when the registry
      cannot be read, and returns Row and Guard (with the warnings an -AllowNonDemo override accepted) otherwise. Because
      the refusal is a throw inside this function, a caller cannot "forget" to test a flag: there is no flag to test.
    #>
    param([Parameter(Mandatory)][scriptblock]$ReadRows, [Parameter(Mandatory)][string]$Target, $CustomerRow, [switch]$AllowNonDemo)
    $resolved = Resolve-DemoTarget -ReadRows $ReadRows -Target $Target -CustomerRow $CustomerRow -AllowNonDemo:$AllowNonDemo
    if (-not $resolved.Guard.Allowed) {
        throw ("REFUSED: '$Target' is not a demo stamp. $(@($resolved.Guard.Reasons) -join ' ') " +
            'Mark the environment Demo in the registry, or pass -AllowNonDemo if you are sure (never for Production). Nothing was read from or written to the target.')
    }
    return $resolved
}

function Test-DemoOperatorSeesAllRows {
    <#
      Dataverse silently hides rows the caller cannot read: a reset run by a user who cannot read every row would not see
      an untagged row that points at a demo row, and would delete the demo row anyway. So the operator must be a System
      Administrator on the target. -Get is the loader's reader (path -> rows). Roles come from the user's own role
      assignments and from the roles of the teams the user belongs to. Returns IsSystemAdministrator, Roles and, when the
      roles could not be read, Problem (never "verified" on a failed read).
    #>
    param([Parameter(Mandatory)][scriptblock]$Get, [Parameter(Mandatory)][string]$UserId)
    if ($UserId -notmatch '^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$') { throw "WhoAmI returned '$UserId', which is not a user id." }
    $roles = New-Object System.Collections.Generic.List[string]
    try {
        foreach ($r in @(& $Get "systemusers($UserId)/systemuserroles_association?`$select=name")) { $roles.Add("$($r.name)") }
        foreach ($t in @(& $Get "systemusers($UserId)/teammembership_association?`$select=teamid")) {
            foreach ($r in @(& $Get "teams($($t.teamid))/teamroles_association?`$select=name")) { $roles.Add("$($r.name)") }
        }
    }
    catch { return [pscustomobject]@{ IsSystemAdministrator = $false; Roles = @(); Problem = "the operator's security roles could not be read ($_)" } }
    return [pscustomobject]@{ IsSystemAdministrator = [bool]($roles -contains 'System Administrator'); Roles = @($roles | Select-Object -Unique); Problem = $null }
}

function Test-DemoOperatorIdentity {
    <# The operator signs in as themselves (NFR-11): a service principal is refused. Input is `az account show` as JSON. #>
    param([Parameter(Mandatory)]$Account)
    $type = "$($Account.user.type)"
    if ($type -ieq 'servicePrincipal') { return [pscustomobject]@{ Allowed = $false; Reason = "az is signed in as a service principal ($($Account.user.name)). The demo loader runs under the operator's own user identity (NFR-11)." } }
    if (-not $Account.user.name) { return [pscustomobject]@{ Allowed = $false; Reason = 'az reports no signed-in user. Run az login.' } }
    return [pscustomobject]@{ Allowed = $true; Reason = $null }
}

function Get-DemoOwnerPlan {
    <#
      Which business unit and team own the demo rows. Convention (H10, CustomerBusinessUnitIntake): the customer's business
      unit is named after the customer's display name = the registry row's sprk_name; its default Owner team is the team of
      the same name. A registry row may name a unit or team explicitly (sprk_businessunitname, sprk_teamname); parameters
      override the row. Returns BusinessUnitName, TeamName (null = the unit's default team) and Source.
    #>
    param($RegistryRow, [string]$OwnerBusinessUnitName, [string]$OwnerTeamName)
    $bu = $null; $team = $null; $source = $null
    if ($OwnerBusinessUnitName) { $bu = $OwnerBusinessUnitName; $team = $OwnerTeamName; $source = 'parameter' }
    elseif ($RegistryRow) {
        if ($RegistryRow.sprk_businessunitname) {
            # -OwnerTeamName alone overrides the registry's team (the unit still comes from the registry).
            $bu = "$($RegistryRow.sprk_businessunitname)"; $source = 'registry (sprk_businessunitname)'
            if ($OwnerTeamName) { $team = $OwnerTeamName; $source += ' + -OwnerTeamName' } else { $team = "$($RegistryRow.sprk_teamname)" }
        }
        elseif ($RegistryRow.sprk_name) { $bu = "$($RegistryRow.sprk_name)"; $team = $OwnerTeamName; $source = 'registry (sprk_name = customer display name)' }
    }
    if ($team -eq '') { $team = $null }
    return [pscustomobject]@{ BusinessUnitName = $bu; TeamName = $team; Source = $source }
}

function Test-DemoReservedBusinessUnit {
    <# A customer's demo rows never go to the Secure Record unit or the ontology writer's unit (the same list H10 refuses). #>
    param([Parameter(Mandatory)][string]$Name)
    return @('Secure Record', 'Spaarke Ontology Writer') -contains $Name.Trim()
}

# --- Reset -------------------------------------------------------------------------------------------------------------

function Select-DemoDeletableRows {
    <#
      Reset deletes a tagged row only when no UNTAGGED row points at it: every Spaarke lookup is RemoveLink on delete, so
      deleting a demo matter would silently null the regarding column of a row a user filed under it, which is an edit of
      an untagged row. Rows are @{ Id; Name }. UntaggedReferences maps a parent id (lower case) to the 'table.column'
      strings of untagged rows that point at it. Returns Deletable and Kept (each Kept row carries Reasons).
    #>
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Rows, [hashtable]$UntaggedReferences = @{})
    $deletable = New-Object System.Collections.Generic.List[object]
    $kept = New-Object System.Collections.Generic.List[object]
    foreach ($row in $Rows) {
        $refs = $UntaggedReferences["$($row.Id)".ToLowerInvariant()]
        if ($refs -and @($refs).Count -gt 0) { $kept.Add([pscustomobject]@{ Id = $row.Id; Name = $row.Name; Reasons = @($refs | Select-Object -Unique) }) }
        else { $deletable.Add($row) }
    }
    return [pscustomobject]@{ Deletable = $deletable.ToArray(); Kept = $kept.ToArray() }
}

function Get-DemoTaggedFilter {
    <# The only filter reset ever deletes by. #>
    return "importsequencenumber eq $(Get-DemoImportSequenceNumber)"
}

function Get-DemoTaggedRows {
    <#
      The tagged rows of one table as @{ Id; Name; Raw } (Name = the natural key, Raw = the row as read). -Get takes a Web API
      path and returns every row (paged). A read error throws. -ExtraColumns are selected as well (the redate reads the date columns).
    #>
    param([Parameter(Mandatory)][scriptblock]$Get, [Parameter(Mandatory)][hashtable]$Spec, [string[]]$ExtraColumns = @())
    $select = (@($Spec.IdColumn, $Spec.NaturalKey) + @($ExtraColumns) | Select-Object -Unique) -join ','
    $path = ConvertTo-DemoQuery -Set $Spec.EntitySet -Select $select -Filter (Get-DemoTaggedFilter)
    return @(@(& $Get $path) | ForEach-Object { [pscustomobject]@{ Id = "$($_.($Spec.IdColumn))"; Name = "$($_.($Spec.NaturalKey))"; Raw = $_ } })
}

function Get-DemoBlockingReferences {
    <#
      What stops a tagged row being deleted. A row blocks when it still exists after this run's deletes and points at the
      tagged row through ANY 1:N relationship (every Spaarke lookup is RemoveLink, so the delete would silently edit that
      row; a cascade-delete relationship, e.g. a note or an activity regarding a contact, would silently DELETE it), or
      through a many-to-many association whose other side is not a tagged row.
        -Get   reads a Web API path and returns every row (the loader's reader pages through nextLink). Injectable so the
               tests can fake Dataverse.
        -Gone  lower-case ids of tagged rows this run has deleted or, under -WhatIf, would delete. Those do not block:
               children are deleted before parents, so by the time a parent is checked its tagged children are gone.
               A tagged child that was KEPT is not in the set and does block (its parent is kept too).
      EVERY 1:N relationship into the table is checked except the system plumbing columns (created/modified by,
      owner*): the old filter looked only at sprk_/contact/account tables and missed email, systemuser, notes and the like.
      FAILS CLOSED: a relationship that cannot be read is returned in Unchecked, and the caller keeps every row. So is a
      metadata read that returns NO 1:N relationship at all (every table has some, so zero means the caller cannot see them).
      The one exception is an explicit allow-list of referencing system tables that the platform never lets anyone read (below).
      Returns Refs (parent id lower case -> reason strings), Unchecked and NotRetrievable (strings).
    #>
    param(
        [Parameter(Mandatory)][scriptblock]$Get,
        [Parameter(Mandatory)][string]$Logical,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Ids,
        [System.Collections.Generic.HashSet[string]]$Gone
    )
    if ($null -eq $Gone) { $Gone = New-Object 'System.Collections.Generic.HashSet[string]' }
    $refs = @{}
    $unchecked = New-Object System.Collections.Generic.List[string]
    $parents = @($Ids | ForEach-Object { "$_".ToLowerInvariant() })
    if ($parents.Count -eq 0) { return [pscustomobject]@{ Refs = $refs; Unchecked = @() } }
    $plumbing = @('createdby', 'modifiedby', 'createdonbehalfby', 'modifiedonbehalfby', 'owninguser', 'owningteam', 'owningbusinessunit', 'ownerid')
    $notRetrievable = New-Object System.Collections.Generic.List[string]
    # The ONE read error that is not a failure, and only for these referencing tables: postrole and
    # subscriptionmanuallytrackedobject answer every Web API read with "RetrieveMultiple does not support entities of type"
    # (seen live on the ACME stamp) and hold platform plumbing a user never files (a wall's role grants, auto-follow
    # subscriptions). ANY OTHER table that returns that error is Unchecked, so a table nobody has looked at fails closed.
    # postregarding is deliberately NOT here: it answers the same error, but it is the only way a post on a contact or
    # account wall points at that row ('post' is not a 1:N relationship of contact; checked on ACME), so being unable to
    # read it means a user's post may exist. That keeps contacts and organizations on reset (see scripts/demo-data/README.md).
    $notRetrievablePattern = 'method does not support entities of type'
    $notRetrievableTables = @('postrole', 'subscriptionmanuallytrackedobject')
    $chunkSize = 20
    $infoCache = @{}
    $taggedCache = @{}
    $logicals = @(Get-DemoTableSpecs | ForEach-Object { $_.Logical })

    $entityInfo = {
        param([string]$Name)
        if (-not $infoCache.ContainsKey($Name)) {
            $found = @(& $Get (ConvertTo-DemoQuery -Set 'EntityDefinitions' -Select 'LogicalName,EntitySetName,PrimaryIdAttribute' -Filter "LogicalName eq '$(ConvertTo-DemoODataString $Name)'"))
            if ($found.Count -ne 1 -or -not $found[0].EntitySetName) { throw "metadata for table '$Name' is not readable" }
            $infoCache[$Name] = @{ EntitySet = "$($found[0].EntitySetName)"; PrimaryId = "$($found[0].PrimaryIdAttribute)" }
        }
        return $infoCache[$Name]
    }
    $addRef = {
        param([string]$Parent, [string]$Label)
        if (-not $refs.ContainsKey($Parent)) { $refs[$Parent] = New-Object System.Collections.Generic.List[string] }
        $refs[$Parent].Add($Label)
    }

    # 1:N - every referencing table.
    $oneToMany = @()
    try {
        $oneToMany = @(& $Get (ConvertTo-DemoQuery -Set "EntityDefinitions(LogicalName='$Logical')/OneToManyRelationships" -Select 'SchemaName,ReferencingEntity,ReferencingAttribute'))
    }
    catch { $unchecked.Add("1:N relationships of $Logical ($_)") }
    # Every table has 1:N relationships (at least the created/modified/owner columns). None at all means the metadata was
    # hidden from this caller or the read was cut short: nothing is known about what points at these rows.
    if ($oneToMany.Count -eq 0 -and $unchecked.Count -eq 0) { $unchecked.Add("1:N relationships of $Logical (the metadata read returned none; every table has some, so the operator may not be able to see them)") }
    foreach ($rel in $oneToMany) {
        if ("$($rel.ReferencingAttribute)" -in $plumbing) { continue }
        $label = "$($rel.ReferencingEntity).$($rel.ReferencingAttribute)"
        try {
            $info = & $entityInfo "$($rel.ReferencingEntity)"
            if (-not $info.PrimaryId) { throw "no primary id column for '$($rel.ReferencingEntity)'" }
            $col = "$($rel.ReferencingAttribute)"
            for ($i = 0; $i -lt $parents.Count; $i += $chunkSize) {
                $chunk = @($parents[$i..([math]::Min($i + $chunkSize - 1, $parents.Count - 1))])
                $anyOf = ($chunk | ForEach-Object { "_$($col)_value eq $_" }) -join ' or '
                $rows = @(& $Get (ConvertTo-DemoQuery -Set $info.EntitySet -Select "_$($col)_value,$($info.PrimaryId)" -Filter $anyOf))
                foreach ($r in $rows) {
                    if ($Gone.Contains("$($r.($info.PrimaryId))".ToLowerInvariant())) { continue }
                    $parentId = ("$($r.("_$($col)_value"))").ToLowerInvariant()
                    & $addRef $parentId $label
                }
            }
        }
        catch { if ("$_" -match $notRetrievablePattern -and "$($rel.ReferencingEntity)" -in $notRetrievableTables) { $notRetrievable.Add($label) } else { $unchecked.Add("$label ($_)") } }
    }

    # M:N - every association of the table.
    $manyToMany = @()
    try {
        $manyToMany = @(& $Get (ConvertTo-DemoQuery -Set "EntityDefinitions(LogicalName='$Logical')/ManyToManyRelationships" -Select 'SchemaName,IntersectEntityName,Entity1LogicalName,Entity1IntersectAttribute,Entity2LogicalName,Entity2IntersectAttribute'))
    }
    catch { $unchecked.Add("M:N relationships of $Logical ($_)") }
    foreach ($rel in $manyToMany) {
        $sides = @()
        if ("$($rel.Entity1LogicalName)" -eq $Logical) { $sides += @{ Mine = "$($rel.Entity1IntersectAttribute)"; Other = "$($rel.Entity2IntersectAttribute)"; OtherEntity = "$($rel.Entity2LogicalName)" } }
        if ("$($rel.Entity2LogicalName)" -eq $Logical) { $sides += @{ Mine = "$($rel.Entity2IntersectAttribute)"; Other = "$($rel.Entity1IntersectAttribute)"; OtherEntity = "$($rel.Entity1LogicalName)" } }
        foreach ($side in $sides) {
            $label = "m:n $($rel.SchemaName)"
            try {
                $info = & $entityInfo "$($rel.IntersectEntityName)"
                for ($i = 0; $i -lt $parents.Count; $i += $chunkSize) {
                    $chunk = @($parents[$i..([math]::Min($i + $chunkSize - 1, $parents.Count - 1))])
                    $anyOf = ($chunk | ForEach-Object { "$($side.Mine) eq $_" }) -join ' or '
                    $rows = @(& $Get (ConvertTo-DemoQuery -Set $info.EntitySet -Select "$($side.Mine),$($side.Other)" -Filter $anyOf))
                    if ($rows.Count -eq 0) { continue }
                    # The other side may be a tagged demo row (it goes in this reset or is a demo row anyway): then the
                    # association is demo-to-demo and does not block. Anything else is someone else's link.
                    if (-not $taggedCache.ContainsKey($side.OtherEntity)) {
                        $set = New-Object 'System.Collections.Generic.HashSet[string]'
                        if ($side.OtherEntity -in $logicals) {
                            $oi = & $entityInfo $side.OtherEntity
                            foreach ($t in @(& $Get (ConvertTo-DemoQuery -Set $oi.EntitySet -Select $oi.PrimaryId -Filter (Get-DemoTaggedFilter)))) { $null = $set.Add("$($t.($oi.PrimaryId))".ToLowerInvariant()) }
                        }
                        $taggedCache[$side.OtherEntity] = $set
                    }
                    foreach ($r in $rows) {
                        $other = "$($r.($side.Other))".ToLowerInvariant()
                        if ($Gone.Contains($other) -or $taggedCache[$side.OtherEntity].Contains($other)) { continue }
                        $parentId = ("$($r.($side.Mine))").ToLowerInvariant()
                        & $addRef $parentId $label
                    }
                }
            }
            catch { $unchecked.Add("$label ($_)") }   # no intersect table is on the allow-list: an unreadable association is never skipped
        }
    }
    return [pscustomobject]@{ Refs = $refs; Unchecked = $unchecked.ToArray(); NotRetrievable = $notRetrievable.ToArray() }
}

function Invoke-DemoResetSection {
    <#
      Resets ONE table: reads its tagged rows, keeps every row something else still points at (Get-DemoBlockingReferences;
      fails closed), deletes the rest one by one. Rows are only ever found by the tag filter, so nothing untagged is
      deleted. Injectable so the tests run it without Dataverse:
        -Get      path -> every row.            -Delete   { param($Spec, $Row) } performs one DELETE.
        -Approve  { param($Target, $Action) } returns $false under -WhatIf (the row is counted WouldDelete, never deleted).
        -Gone     shared set of ids deleted or would-be-deleted so far in this run (see Get-DemoBlockingReferences).
        -Say      { param($Text, $Color) } progress output.
      Returns Counts (Deleted / WouldDelete / Kept / Errors) and Kept (Section, Name, Reasons).
    #>
    param(
        [Parameter(Mandatory)][hashtable]$Spec,
        [Parameter(Mandatory)][scriptblock]$Get,
        [Parameter(Mandatory)][scriptblock]$Delete,
        [Parameter(Mandatory)][scriptblock]$Approve,
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.Generic.HashSet[string]]$Gone,
        [scriptblock]$Say = { }
    )
    $counts = [ordered]@{ Deleted = 0; WouldDelete = 0; Kept = 0; Errors = 0 }
    $keptReport = New-Object System.Collections.Generic.List[object]
    $rows = @(Get-DemoTaggedRows -Get $Get -Spec $Spec)
    if ($rows.Count -eq 0) {
        $null = & $Say '  nothing tagged' 'Gray'
        return [pscustomobject]@{ Counts = $counts; Kept = @() }
    }

    $check = Get-DemoBlockingReferences -Get $Get -Logical $Spec.Logical -Ids @($rows | ForEach-Object { $_.Id }) -Gone $Gone
    $blocking = $check.Refs
    if (@($check.NotRetrievable).Count -gt 0) { $null = & $Say "  Not checked (the platform does not allow reading them): $(@($check.NotRetrievable) -join ', ')" 'DarkGray' }
    if ($check.Unchecked.Count -gt 0) {
        $null = & $Say "  Could not check $($check.Unchecked.Count) relationship(s); keeping every row of this table (fail closed):" 'Yellow'
        foreach ($u in $check.Unchecked) { $null = & $Say "    $u" 'Yellow' }
        $blocking = @{}
        foreach ($r in $rows) { $blocking[$r.Id.ToLowerInvariant()] = @("a relationship could not be read ($($check.Unchecked.Count) unreadable)") }
    }
    $plan = Select-DemoDeletableRows -Rows $rows -UntaggedReferences $blocking
    foreach ($k in $plan.Kept) {
        $counts.Kept++
        $keptReport.Add([pscustomobject]@{ Section = $Spec.Section; Name = $k.Name; Reasons = @($k.Reasons) })
        $null = & $Say "  KEEP   '$($k.Name)': still referenced by rows this reset does not delete: $($k.Reasons -join ', ')" 'Yellow'
    }
    foreach ($row in $plan.Deletable) {
        if ([bool](& $Approve "$($Spec.Logical) '$($row.Name)' ($($row.Id))" "Delete tagged demo row (importsequencenumber = $(Get-DemoImportSequenceNumber))")) {
            try {
                & $Delete $Spec $row
                $counts.Deleted++
                $null = $Gone.Add($row.Id.ToLowerInvariant())
                $null = & $Say "  DELETED '$($row.Name)'" 'Green'
            }
            catch { $counts.Errors++; $null = & $Say "  ERROR  '$($row.Name)': $_" 'Red' }
        }
        else {
            $counts.WouldDelete++
            $null = $Gone.Add($row.Id.ToLowerInvariant())
        }
    }
    return [pscustomobject]@{ Counts = $counts; Kept = $keptReport.ToArray() }
}

# --- Redate (-Redate): keep the loaded dates current ---------------------------------------------------------------------
#
# A load writes every date as an offset from the load day ("-3d", "+14d 09:30"). A demo that sits for weeks then shows
# deadlines in the past. -Redate moves each tagged row's loader-written date columns forward by whole days so they read
# the way a load run today would write them.
#
# No stored state, on purpose. The load day of a row is recoverable from the row itself: a column the loader wrote as
# offset N from day D now holds D+N (plus any earlier shifts), so  anchor = current date - N  is the day those dates
# are currently "from", and  shift = today - anchor.  That makes the shift
#   * idempotent by construction (after a shift the anchor is today, the next run finds a shift of 0 and writes nothing),
#   * correct for data loaded before this mode existed (nothing was recorded then, and nothing needs to be),
#   * per row (a row loaded on a later day by a re-run keeps its own anchor).
# A row is only touched when all its date columns agree on one anchor, and the anchor is not in the future; otherwise a
# person edited it and it is skipped and reported (a row with a single date column cannot be told apart from an unedited one).
# Only columns the dataset row sets under "dates" (so only columns the loader wrote) are read or written, and only on
# rows carrying the tag.

function Get-DemoRedateRowPlan {
    <#
      Pure. Decides what -Redate does to ONE tagged row. -DatasetRow is the dataset row that created it (its "dates" give the
      offsets), -Current the row as read from Dataverse (the date columns by logical name). Returns:
        Status   'Shift' (Changes is not empty), 'Current' (already today's dates, nothing to write) or 'Skip' (Reason says why)
        Days     the whole-day shift (today - anchor), Anchor the inferred day the dates are currently counted from
        Changes  @{ Column; From; To } per column; To keeps the time of day, and stays date-only when the column came back date-only
        Cleared  columns the dataset sets that are empty on the row (a person cleared them): never written
    #>
    param(
        [Parameter(Mandatory)][hashtable]$Spec,
        [Parameter(Mandatory)]$DatasetRow,
        [Parameter(Mandatory)]$Current,
        [Parameter(Mandatory)][datetime]$Today
    )
    $ci = [System.Globalization.CultureInfo]::InvariantCulture
    $skip = { param($Reason) [pscustomobject]@{ Status = 'Skip'; Reason = $Reason; Days = 0; Anchor = $null; Changes = @(); Cleared = @() } }
    $parsed = [ordered]@{}
    $anchors = [ordered]@{}
    $cleared = New-Object System.Collections.Generic.List[string]
    foreach ($kv in (Get-DemoRowProperty $DatasetRow 'dates').GetEnumerator()) {
        $col = "$($kv.Key)"
        if ($col -notin $Spec.Dates) { throw "$($Spec.Section): '$col' is not a date column the loader writes on $($Spec.Logical)." }
        $raw = $Current.$col
        if ($null -eq $raw -or "$raw" -eq '') { $cleared.Add($col); continue }
        try { $p = ConvertFrom-DemoDateColumnValue -Value $raw }
        catch { return (& $skip "$col is unreadable ($_)") }
        $parsed[$col] = $p
        $anchors[$col] = $p.Date.AddDays(-(ConvertFrom-DemoDateOffset -Offset "$($kv.Value)").Days)
    }
    if ($parsed.Count -eq 0) { return (& $skip 'every date column the loader wrote is empty') }

    $distinct = @($anchors.Values | ForEach-Object { $_.ToString('yyyy-MM-dd', $ci) } | Select-Object -Unique)
    if ($distinct.Count -gt 1) { return (& $skip "its date columns do not move together ($(($anchors.GetEnumerator() | ForEach-Object { "$($_.Key) counts from $($_.Value.ToString('yyyy-MM-dd', $ci))" }) -join '; ')): edited by hand?") }
    $anchor = @($anchors.Values)[0]
    $days = [int]($Today.Date - $anchor.Date).TotalDays
    if ($days -lt 0) { return (& $skip "its dates are $(-$days) day(s) later than a load today would write (edited by hand, or loaded with a clock ahead of today); a redate only moves dates forward") }

    $changes = New-Object System.Collections.Generic.List[object]
    if ($days -gt 0) {
        foreach ($col in $parsed.Keys) {
            $p = $parsed[$col]
            $format = { param($Day) if ($p.DateOnly) { $Day.ToString('yyyy-MM-dd', $ci) } else { ($Day + $p.TimeOfDay).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", $ci) } }
            $changes.Add([pscustomobject]@{ Column = $col; From = (& $format $p.Date); To = (& $format $p.Date.AddDays($days)) })
        }
    }
    return [pscustomobject]@{ Status = $(if ($days -gt 0) { 'Shift' } else { 'Current' }); Reason = $null; Days = $days; Anchor = $anchor; Changes = $changes.ToArray(); Cleared = $cleared.ToArray() }
}

function Invoke-DemoRedateSection {
    <#
      Redates ONE table: reads its tagged rows (by the tag filter only), matches each to the dataset row that created it by
      natural key, plans the shift (Get-DemoRedateRowPlan) and PATCHes the changed date columns of each row in one call.
      Injectable so the tests run it without Dataverse:
        -Get     path -> every row.              -Patch   { param($Spec, $Row, $Body) } performs one PATCH.
        -Approve { param($Target, $Action) } returns $false when nothing may be written (dry run): counted WouldShift, no -Patch.
        -Say     { param($Text, $Color) } progress output.
      Returns Counts (Shifted / WouldShift / Current / Skipped / Errors) and Plans (Section, Name, Days, Columns) of the rows to shift.
    #>
    param(
        [Parameter(Mandatory)][hashtable]$Spec,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$DatasetRows,
        [Parameter(Mandatory)][scriptblock]$Get,
        [Parameter(Mandatory)][scriptblock]$Patch,
        [Parameter(Mandatory)][scriptblock]$Approve,
        [Parameter(Mandatory)][datetime]$Today,
        [scriptblock]$Say = { }
    )
    $counts = [ordered]@{ Shifted = 0; WouldShift = 0; Current = 0; Skipped = 0; Errors = 0 }
    $plans = New-Object System.Collections.Generic.List[object]
    if ($Spec.Dates.Count -eq 0) { return [pscustomobject]@{ Counts = $counts; Plans = @() } }

    $withDates = @{}
    $known = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($r in $DatasetRows) {
        $k = (Get-DemoNaturalKeyValue -Spec $Spec -Row $r).ToLowerInvariant()
        $null = $known.Add($k)
        if ((Get-DemoRowProperty $r 'dates').Count -gt 0) { $withDates[$k] = $r }
    }
    try { $rows = @(Get-DemoTaggedRows -Get $Get -Spec $Spec -ExtraColumns $Spec.Dates) }
    catch { $null = & $Say "  Could not read the tagged rows ($_)" 'Red'; $counts.Errors++; return [pscustomobject]@{ Counts = $counts; Plans = @() } }
    if ($rows.Count -eq 0) { $null = & $Say '  nothing tagged' 'Gray' }

    foreach ($row in $rows) {
        $k = $row.Name.ToLowerInvariant()
        if (-not $withDates.ContainsKey($k)) {
            # A dataset row with no dates has nothing to shift. A tagged row no dataset row names (renamed since, or dropped from the dataset) cannot be dated.
            if (-not $known.Contains($k)) { $counts.Skipped++; $null = & $Say "  SKIPPED  '$($row.Name)': no dataset row has this key, so its date offsets are unknown" 'Yellow' }
            continue
        }
        $plan = Get-DemoRedateRowPlan -Spec $Spec -DatasetRow $withDates[$k] -Current $row.Raw -Today $Today
        if ($plan.Status -eq 'Skip') { $counts.Skipped++; $null = & $Say "  SKIPPED  '$($row.Name)': $($plan.Reason)" 'Yellow'; continue }
        if ($plan.Status -eq 'Current') { $counts.Current++; $null = & $Say "  CURRENT  '$($row.Name)'" 'DarkGray'; continue }

        $detail = (@($plan.Changes) | ForEach-Object { "$($_.Column) $($_.From) -> $($_.To)" }) -join '; '
        $null = & $Say "  SHIFT    '$($row.Name)' +$($plan.Days)d: $detail" 'Cyan'
        $plans.Add([pscustomobject]@{ Section = $Spec.Section; Name = $row.Name; Days = $plan.Days; Columns = @($plan.Changes).Count })
        if ([bool](& $Approve "$($Spec.Logical) '$($row.Name)' ($($row.Id))" "Shift $(@($plan.Changes).Count) date column(s) by +$($plan.Days) day(s) on a tagged demo row (importsequencenumber = $(Get-DemoImportSequenceNumber))")) {
            $body = [ordered]@{}
            foreach ($c in $plan.Changes) { $body[$c.Column] = $c.To }
            try { & $Patch $Spec $row $body; $counts.Shifted++ }
            catch { $counts.Errors++; $null = & $Say "  ERROR    '$($row.Name)': $_" 'Red' }
        }
        else { $counts.WouldShift++ }
    }
    return [pscustomobject]@{ Counts = $counts; Plans = $plans.ToArray() }
}


# ============================================================================
# DOCUMENT FILES (-Files; demo environment plan W3)
# ============================================================================
# A load writes document rows as metadata only. -Files then gives each tagged document row a real file through the stamp's
# BFF, as the operator, exactly the way the Console's upload wizard does it (scripts/demo-data/DemoBffClient.ps1 makes
# the calls): upload under the row's parent record, attach to the row, queue its Document Profile, index it. These
# functions decide WHAT to do; they make no call.
#
# Why only rows the operator created: POST /api/v1/documents/{id}/file attaches a file only for the row's creator
# (DocumentContainerRelocator.AttachFileAsync, NotTheCreator). The loader creates the rows as the operator, so the same
# operator attaches the files. A row someone else created is reported and left alone.

function Get-DemoDocumentSourcePattern {
    <# A dataset document's 'file': a plain Markdown file name in scripts/demo-data/documents/ (no folder, no '..'). #>
    return '^[A-Za-z0-9][A-Za-z0-9._-]*\.md$'
}

function Get-DemoDocumentFileColumns {
    <# The columns -Files reads on a tagged document row (besides id and name). #>
    return @('_sprk_matter_value', '_sprk_project_value', 'sprk_graphdriveid', 'sprk_graphitemid', '_createdby_value', 'sprk_searchindexed', 'sprk_filename')
}

function ConvertTo-DemoUploadFileName {
    <#
      A document name -> the file name it is uploaded under: '<name>.docx'. Characters SharePoint refuses in a file name
      (" * : < > ? / \ | # %, control characters) become '-', runs of spaces collapse, and leading/trailing dots and spaces
      go. The BFF also refuses '..' and a leading or trailing '/', which this can no longer produce.
    #>
    param([Parameter(Mandatory)][string]$Name)
    $n = [regex]::Replace($Name, '[\x00-\x1f"*:<>?/\\|#%]', '-')
    $n = [regex]::Replace($n, '\s+', ' ').Trim().Trim('.').Trim()
    $n = [regex]::Replace($n, '\.{2,}', '.')
    if (-not $n) { $n = 'document' }
    if ($n.Length -gt 120) { $n = $n.Substring(0, 120).TrimEnd() }
    return "$n.docx"
}

function Get-DemoDocumentParent {
    <#
      The record a document row's file is uploaded under: the row's matter or project (the upload route resolves the
      container from it, and the attach then checks the file sits in the container derived for the row). Exactly one of
      the two must be set. Returns @{ Entity; Id } or @{ Problem }.
    #>
    param([Parameter(Mandatory)]$Raw)
    $matter = "$($Raw._sprk_matter_value)"
    $project = "$($Raw._sprk_project_value)"
    if ($matter -and $project) { return @{ Problem = 'the row names both a matter and a project' } }
    if ($matter) { return @{ Entity = 'sprk_matter'; Id = $matter } }
    if ($project) { return @{ Entity = 'sprk_project'; Id = $project } }
    return @{ Problem = 'the row names neither a matter nor a project' }
}

function Get-DemoDocumentFilePlan {
    <#
      One plan item per dataset document: @{ Key; Name; DocumentId; Action; Reason; ParentEntity; ParentId; Source; FileName;
      SetFileName }. SetFileName is the sprk_filename to write on the row before the profile and index (both read the file
      type from it, as the Console's create writes it), or `$null when the row already has one.
        Action 'Attach'  - upload, attach, queue the profile, index.
               'Finish'  - the row already has a file but is not indexed: queue the profile and index again (a run that
                           stopped after the attach). Both calls are idempotent on the server.
               'Done'    - the row has a file and is indexed.
               'Skip'    - nothing is done; Reason says why.
      -TaggedRows       Get-DemoTaggedRows output for documents, read with Get-DemoDocumentFileColumns.
      -CreatorObjectIds systemuserid -> that user's Entra object id (azureactivedirectoryobjectid).
      -CallerObjectId   the Entra object id of the operator who will sign in.
      -DocumentsRoot    the folder holding the Markdown sources.
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$DatasetDocuments,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$TaggedRows,
        [Parameter(Mandatory)][hashtable]$CreatorObjectIds,
        [Parameter(Mandatory)][string]$CallerObjectId,
        [Parameter(Mandatory)][string]$DocumentsRoot
    )
    $byName = @{}
    foreach ($r in $TaggedRows) {
        $k = "$($r.Name)".ToLowerInvariant()
        if ($byName.ContainsKey($k)) { $byName[$k] = $null } else { $byName[$k] = $r }   # two tagged rows, one name: refuse to guess
    }
    $plan = New-Object System.Collections.Generic.List[object]
    foreach ($doc in $DatasetDocuments) {
        $name = "$($doc.fields.sprk_documentname)"
        $item = [ordered]@{ Key = "$($doc.key)"; Name = $name; DocumentId = $null; Action = 'Skip'; Reason = $null; ParentEntity = $null; ParentId = $null; Source = $null; FileName = $null; SetFileName = $null }
        $plan.Add($item)
        $file = "$($doc.file)"
        if (-not $file) { $item.Reason = "the dataset names no file for it"; continue }
        if ($file -notmatch (Get-DemoDocumentSourcePattern)) { $item.Reason = "file '$file' is not a Markdown file name"; continue }
        $item.Source = Join-Path $DocumentsRoot $file
        $item.FileName = ConvertTo-DemoUploadFileName $name
        $k = $name.ToLowerInvariant()
        if (-not $byName.ContainsKey($k)) { $item.Reason = 'no tagged row has this name on the target (run the load first)'; continue }
        $row = $byName[$k]
        if ($null -eq $row) { $item.Reason = 'two tagged rows have this name; refusing to guess'; continue }
        $item.DocumentId = $row.Id
        $raw = $row.Raw
        $hasFile = [bool]("$($raw.sprk_graphitemid)" -or "$($raw.sprk_graphdriveid)")
        if ($hasFile) {
            $item.Action = if ($raw.sprk_searchindexed -eq $true) { 'Done' } else { 'Finish' }
            if ($item.Action -eq 'Finish' -and -not "$($raw.sprk_filename)") { $item.SetFileName = $item.FileName }
            continue
        }
        $parent = Get-DemoDocumentParent $raw
        if ($parent.Problem) { $item.Reason = $parent.Problem; continue }
        $item.ParentEntity = $parent.Entity
        $item.ParentId = $parent.Id
        $creator = "$($raw._createdby_value)"
        $creatorOid = if ($creator -and $CreatorObjectIds.ContainsKey($creator)) { "$($CreatorObjectIds[$creator])" } else { '' }
        if (-not $creatorOid -or $creatorOid -ne $CallerObjectId) { $item.Reason = 'created by another user: the BFF attaches a file only for the user who created the row'; continue }
        if (-not (Test-Path -LiteralPath $item.Source -PathType Leaf)) { $item.Reason = "source file not found: $($item.Source)"; continue }
        $item.Action = 'Attach'
        $item.SetFileName = $item.FileName
    }
    return @($plan | ForEach-Object { [pscustomobject]$_ })
}

function Invoke-DemoDocumentFiles {
    <#
      Runs the 'Attach' and 'Finish' items of a Get-DemoDocumentFilePlan, through callbacks, so the tests drive the same
      code the loader runs (as Invoke-DemoResetSection does). Per item, in this order and only after -Approve said yes:
        Attach: -Upload (upload + attach; returns @{ UploadedName; Size }) -> -WriteFields @{ sprk_filename; sprk_filesize }
        Finish: -WriteFields @{ sprk_filename } when the plan says the row has none
        both:   -Profile, then the item's id joins the one -Index call made after the loop.
      A failing step ends that item: nothing after it runs for it, and it is not indexed. The profile and the index read
      the file type from sprk_filename, which the attach does not write, so the write comes before either.
      -Connect runs once, before the first approval (the sign-in). Returns @{ Attached; Reindexed; Planned; Errors }.
      -Index returns an object with .results (documentId, success, chunksIndexed, indexName, errorMessage).
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items,
        [Parameter(Mandatory)][scriptblock]$Connect,
        [Parameter(Mandatory)][scriptblock]$Approve,
        [Parameter(Mandatory)][scriptblock]$Upload,
        [Parameter(Mandatory)][scriptblock]$WriteFields,
        [Parameter(Mandatory)][scriptblock]$Profile,
        [Parameter(Mandatory)][scriptblock]$Index,
        [scriptblock]$Say = { param($Text, $Color) }
    )
    $counts = [ordered]@{ Attached = 0; Reindexed = 0; Planned = 0; Errors = 0 }
    $todo = @($Items | Where-Object { $_.Action -in 'Attach', 'Finish' })
    if ($todo.Count -eq 0) { return $counts }
    $null = & $Connect
    $indexIds = New-Object System.Collections.Generic.List[string]
    foreach ($item in $todo) {
        $what = if ($item.Action -eq 'Attach') { 'Upload, attach, queue the profile and index' } else { 'Queue the profile and index again' }
        if (-not (& $Approve "sprk_document '$($item.Name)'" $what)) { $counts.Planned++; continue }
        try {
            $fields = $null
            if ($item.Action -eq 'Attach') {
                $up = & $Upload $item
                $counts.Attached++
                $null = & $Say "  ATTACHED '$($item.Name)'" 'Green'
                $fields = @{ sprk_filename = "$($up.UploadedName)" }
                if ($up.Size) { $fields['sprk_filesize'] = [int]$up.Size }
            }
            else {
                $counts.Reindexed++
                if ($item.SetFileName) { $fields = @{ sprk_filename = "$($item.SetFileName)" } }
            }
            if ($fields) { $null = & $WriteFields $item $fields }
            $null = & $Profile $item
            $indexIds.Add("$($item.DocumentId)")
        }
        catch {
            $counts.Errors++
            $null = & $Say "  ERROR    '$($item.Name)': $($_.Exception.Message)" 'Red'
        }
    }
    if ($indexIds.Count -eq 0) { return $counts }
    try {
        $indexed = & $Index $indexIds.ToArray()
        $seen = @{}
        foreach ($r in @($indexed.results)) {
            $seen["$($r.documentId)"] = $true
            $n = ($todo | Where-Object { "$($_.DocumentId)" -eq "$($r.documentId)" } | Select-Object -First 1).Name
            if ($r.success) { $null = & $Say "  INDEXED  '$n' ($($r.chunksIndexed) chunks, index $($r.indexName))" 'Green' }
            else { $counts.Errors++; $null = & $Say "  ERROR    index '$n': $($r.errorMessage)" 'Red' }
        }
        # A document the index answer leaves out was not indexed: say so rather than count it as done.
        foreach ($id in $indexIds) {
            if (-not $seen.ContainsKey($id)) {
                $counts.Errors++
                $n = ($todo | Where-Object { "$($_.DocumentId)" -eq $id } | Select-Object -First 1).Name
                $null = & $Say "  ERROR    index '$n': the index answer did not mention it" 'Red'
            }
        }
    }
    catch { $counts.Errors++; $null = & $Say "  ERROR    indexing: $($_.Exception.Message)" 'Red' }
    $null = & $Say '  Profiles are queued: the AI summary appears on each document within a few minutes.' 'Gray'
    return $counts
}

# --- Personas (-Personas, demo environment plan W6) --------------------------------------------------------------------
#
# A demo is shown AS someone. The Console decides "mine" by owner (My Work: _ownerid_value = the user) and by the user's
# contact, which the product reads in BOTH directions: the Daily Briefing and the to-do wizard follow
# systemuser.sprk_primarycontact; Smart To Do (useCurrentContactId) and invoice approval (EligibleApproverResolver) follow
# contact.sprk_systemuser. A load gives every row to the customer unit's default team, so nobody has anything of their own.
#
# A persona is one of the dataset's internal people (a contact key) who has a real user on the stamp. -Personas:
#   1. matches each persona to ONE enabled human user of the customer's business unit by name (Dataverse shows guests
#      with no licence as '# Name', so a leading '#' is ignored), or by e-mail / UPN given in -PersonaUser;
#   2. links that user to the persona's tagged contact (sprk_primarycontact), unless the user is linked to some other
#      contact already (either direction): that is left alone and reported; then points the contact back at the user
#      (contact.sprk_systemuser). A contact another user holds in either direction is Taken: nothing is linked;
#   3. gives each tagged row the dataset already files under the persona to the persona's user: matters and projects by
#      links.assignedToInternal, events and to-dos by links.assignedTo, documents by their matter or project.
#      Communications stay with the team (Basic User reads them at Basic depth). Nothing in the dataset changes; a row of
#      an unmatched persona stays with the team.
# Only tagged rows are ever re-owned. A reset keeps a persona's contact while a user links to it (an untagged row points
# at it), which is what lets a reload find the contact and the link again.

function Get-DemoPersonaRules {
    <# Which link names the person a row belongs to (Own), and which rows follow their matter or project (Inherit). #>
    return @{
        Own     = [ordered]@{ matters = 'assignedToInternal'; projects = 'assignedToInternal'; events = 'assignedTo'; todos = 'assignedTo' }
        # Communications stay with the team: Basic User reads sprk_communication at Basic depth (ACME, scripts/demo-data/README.md
        # "Who owns the rows"), so a communication owned by one persona would vanish for every other user of the unit.
        Inherit = [ordered]@{ documents = @('matter', 'project') }
    }
}

function ConvertTo-DemoPersonName {
    <# Comparable form of a person's name: no leading '#' (Dataverse's unlicensed-guest prefix), single spaces, lower case. #>
    param([AllowEmptyString()][string]$Name)
    return (($Name -replace '^[\s#]+', '') -replace '\s+', ' ').Trim().ToLowerInvariant()
}

function Test-DemoPersonas {
    <# Errors in the optional 'personas' section (key, contact = a contacts row key, role). Empty = valid or absent. #>
    param([Parameter(Mandatory)]$Dataset)
    $errors = New-Object System.Collections.Generic.List[string]
    $prop = $Dataset.PSObject.Properties['personas']
    if (-not $prop) { return @() }
    $contactKeys = @{}
    foreach ($c in @($Dataset.contacts)) { if ($c -and $c.key) { $contactKeys["$($c.key)"] = $true } }
    $seenKeys = @{}; $seenContacts = @{}
    foreach ($p in @($prop.Value)) {
        if ($null -eq $p) { continue }
        $k = "$($p.key)"
        if (-not $k) { $errors.Add('personas: an entry has no key.'); continue }
        if ($seenKeys.ContainsKey($k)) { $errors.Add("personas/$k : duplicate persona key."); continue }
        $seenKeys[$k] = $true
        if (-not "$($p.role)") { $errors.Add("personas/$k : role is missing.") }
        $c = "$($p.contact)"
        if (-not $contactKeys.ContainsKey($c)) { $errors.Add("personas/$k : contact '$c' is not a row key in section 'contacts'.") }
        elseif ($seenContacts.ContainsKey($c)) { $errors.Add("personas/$k : contact '$c' is already persona '$($seenContacts[$c])'.") }
        else { $seenContacts[$c] = $k }
    }
    return $errors.ToArray()
}

function Get-DemoPersonaRowOwners {
    <# Section -> @{ row key -> persona key } for every dataset row a persona owns (Get-DemoPersonaRules). #>
    param([Parameter(Mandatory)]$Dataset)
    $rules = Get-DemoPersonaRules
    $byContact = @{}
    foreach ($p in @($Dataset.personas)) { if ($p) { $byContact["$($p.contact)"] = "$($p.key)" } }
    $owners = [ordered]@{}
    foreach ($section in $rules.Own.Keys) {
        $owners[$section] = @{}
        foreach ($row in @($Dataset.$section)) {
            if ($null -eq $row) { continue }
            $c = "$((Get-DemoRowProperty $row 'links')[$rules.Own[$section]])"
            if ($c -and $byContact.ContainsKey($c)) { $owners[$section]["$($row.key)"] = $byContact[$c] }
        }
    }
    $specs = @{}
    foreach ($s in (Get-DemoTableSpecs)) { $specs[$s.Section] = $s }
    foreach ($section in $rules.Inherit.Keys) {
        $owners[$section] = @{}
        foreach ($row in @($Dataset.$section)) {
            if ($null -eq $row) { continue }
            $links = Get-DemoRowProperty $row 'links'
            foreach ($l in $rules.Inherit[$section]) {
                if (-not $links.Contains($l)) { continue }
                $parentSection = $specs[$section].Links[$l].Section
                $pk = $owners[$parentSection]["$($links[$l])"]
                if ($pk) { $owners[$section]["$($row.key)"] = $pk }
                break
            }
        }
    }
    return $owners
}

function Resolve-DemoPersonaUsers {
    <#
      Matches each persona to one user. -Users are the candidate users (enabled, human, in the customer's business unit) as
      read: systemuserid, fullname, internalemailaddress, domainname, _sprk_primarycontact_value. -Overrides maps a persona
      key to an e-mail address or UPN (matched case-insensitively on internalemailaddress or domainname); otherwise the
      user's full name must equal the persona contact's 'firstname lastname'. A persona with no match, two matches, or a
      user another persona also matches gets a Problem and owns nothing. Returns Bindings (Key, Role, ContactKey, Name,
      UserId, UserName, PrimaryContactId, Explicit, Problem) and Problems: override keys that name no persona, and
      overrides that match no user or more than one (the operator named a user; a run that ignores it must not go on).
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Personas,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Contacts,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Users,
        [hashtable]$Overrides = @{}
    )
    $contactByKey = @{}
    foreach ($c in $Contacts) { if ($c) { $contactByKey["$($c.key)"] = $c } }
    $problems = New-Object System.Collections.Generic.List[string]
    $known = @($Personas | ForEach-Object { "$($_.key)" })
    foreach ($k in $Overrides.Keys) { if ("$k" -notin $known) { $problems.Add("-PersonaUser names '$k', which is not a persona (personas: $($known -join ', ')).") } }
    $bindings = New-Object System.Collections.Generic.List[object]
    foreach ($p in $Personas) {
        $f = Get-DemoRowProperty $contactByKey["$($p.contact)"] 'fields'
        $name = ("$($f['firstname']) $($f['lastname'])").Trim()
        $b = [ordered]@{ Key = "$($p.key)"; Role = "$($p.role)"; ContactKey = "$($p.contact)"; Name = $name; UserId = $null; UserName = $null; PrimaryContactId = $null; Explicit = $Overrides.ContainsKey("$($p.key)"); Problem = $null }
        if ($b.Explicit) {
            $want = "$($Overrides[$b.Key])".Trim()
            $found = @($Users | Where-Object { $want -and ("$($_.internalemailaddress)" -ieq $want -or "$($_.domainname)" -ieq $want) })
            $how = "with e-mail or UPN '$want'"
        }
        else {
            $want = ConvertTo-DemoPersonName $name
            $found = @($Users | Where-Object { $want -and (ConvertTo-DemoPersonName "$($_.fullname)") -eq $want })
            $how = "named '$name'"
        }
        if ($found.Count -eq 0) { $b.Problem = "no enabled user $how in the customer's business unit" }
        elseif ($found.Count -gt 1) { $b.Problem = "$($found.Count) users $how; name one with -PersonaUser @{ '$($b.Key)' = '<e-mail or UPN>' }" }
        if ($b.Explicit -and $b.Problem) { $problems.Add("-PersonaUser $($b.Key) = '$want': $($b.Problem).") }
        if (-not $b.Problem) {
            $b.UserId = "$($found[0].systemuserid)".ToLowerInvariant()
            $b.UserName = ("$($found[0].fullname)" -replace '^[\s#]+', '').Trim()
            if ($found[0]._sprk_primarycontact_value) { $b.PrimaryContactId = "$($found[0]._sprk_primarycontact_value)".ToLowerInvariant() }
        }
        $bindings.Add([pscustomobject]$b)
    }
    foreach ($g in @($bindings | Where-Object { $_.UserId } | Group-Object UserId | Where-Object { $_.Count -gt 1 })) {
        $keys = @($g.Group | ForEach-Object { $_.Key }) -join ', '
        foreach ($b in $g.Group) { $b.UserId = $null; $b.UserName = $null; $b.Problem = "the same user matches personas $keys" }
    }
    return [pscustomobject]@{ Bindings = $bindings.ToArray(); Problems = $problems.ToArray() }
}

function Get-DemoPersonaPlan {
    <#
      What -Personas does. -Bindings from Resolve-DemoPersonaUsers; -RowOwners from Get-DemoPersonaRowOwners; -Rows maps
      section -> @{ row key -> @{ Id; Name; OwnerId; EntitySet; Logical } } for the TAGGED rows on the target (a dataset row
      not loaded is absent); -ContactIds maps a contact row key -> the tagged contact's id; -ContactHolders maps a contact
      id -> the ids of EVERY user linked to it (any unit, enabled or not); -ContactUsers maps a persona contact id -> the
      user its sprk_systemuser names (empty when none); -UserContacts maps a bound user id -> the ids of every contact whose
      sprk_systemuser names that user; -LoadOwnerId is the team a load gives rows to.
      Only a row that team still owns is re-owned: one someone gave to another owner by hand is left alone.
      A persona's rows go to its user only when the link is in place or about to be (Link, Done), or when the operator
      named that user with -PersonaUser and the user is linked to a contact of their own (Conflict + Explicit). A user who
      matched by name but is linked to another contact is likely a real person, and a contact another user holds means
      the persona already is someone else: in both cases the rows stay where they are.
      Items, links first:
        Link    Action Link | Done | Conflict (user linked to another contact, in either direction) | Taken (another
                user linked to this contact, in either direction) | Skip (contact not loaded) | Unbound
        BackLink (right after its Link, only when that Link is Link or Done) Action Link | Done: points the contact's
                sprk_systemuser at the user. Either direction counts for Taken and Conflict, so a back-link never
                repoints a contact that names someone else and never gives a user a second contact (Smart To Do takes
                the first of two).
        Assign  Action Assign | Done | Changed (owned by someone else) | Missing (row not loaded) | Unbound (no user, or
                the persona's link blocks it)
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Bindings,
        [Parameter(Mandatory)]$RowOwners,
        [Parameter(Mandatory)][hashtable]$Rows,
        [Parameter(Mandatory)][hashtable]$ContactIds,
        [Parameter(Mandatory)][AllowEmptyCollection()][hashtable]$ContactHolders,
        [Parameter(Mandatory)][AllowEmptyCollection()][hashtable]$ContactUsers,
        [Parameter(Mandatory)][AllowEmptyCollection()][hashtable]$UserContacts,
        [Parameter(Mandatory)][string]$LoadOwnerId
    )
    $items = New-Object System.Collections.Generic.List[object]
    $byKey = @{}
    $linkByKey = @{}
    foreach ($b in $Bindings) {
        $byKey[$b.Key] = $b
        $item = [ordered]@{ Kind = 'Link'; Action = $null; Persona = $b.Key; Name = $b.Name; UserId = $b.UserId; UserName = $b.UserName; ContactId = $null; Reason = $null }
        $cid = $ContactIds[$b.ContactKey]
        if ($b.Problem) { $item.Action = 'Unbound'; $item.Reason = $b.Problem }
        elseif (-not $cid) { $item.Action = 'Skip'; $item.Reason = "the persona's contact ($($b.ContactKey)) is not loaded on the target; run a load first" }
        else {
            $item.ContactId = "$cid".ToLowerInvariant()
            # Both directions count: a user the contact names in sprk_systemuser holds it as much as one whose
            # sprk_primarycontact points at it, and a contact naming this user is this user's own contact.
            $named = "$($ContactUsers[$item.ContactId])".ToLowerInvariant()
            $claims = @(@($UserContacts[$b.UserId]) | Where-Object { $_ } | ForEach-Object { "$_".ToLowerInvariant() } | Where-Object { $_ -ne $item.ContactId })
            $others = @(@(@($ContactHolders[$item.ContactId]) + $named) | Where-Object { $_ } | ForEach-Object { "$_".ToLowerInvariant() } | Where-Object { $_ -ne $b.UserId } | Select-Object -Unique)
            $ownContacts = @(@($b.PrimaryContactId) + $claims | Where-Object { $_ -and $_ -ne $item.ContactId } | Select-Object -Unique)
            if ($others.Count -gt 0) { $item.Action = 'Taken'; $item.Reason = "another user ($($others -join ', ')) is already linked to this contact (its Primary Contact, or the contact's System User); left alone, and the persona's rows stay where they are. Clear that user's Primary Contact and the contact's System User first if this user should be the persona" }
            elseif ($ownContacts.Count -gt 0) {
                $item.Action = 'Conflict'
                $item.Reason = if ($b.Explicit) { "the user is already linked to another contact ($($ownContacts -join ', ')); left alone, so To Do and the Daily Briefing will not show this persona's items (the rows still go to the user -PersonaUser named)" }
                else { "the user is already linked to another contact ($($ownContacts -join ', ')), so is likely a real person; left alone, and the persona's rows stay with the team. Name a user with -PersonaUser to give them the rows anyway" }
            }
            elseif ($b.PrimaryContactId -eq $item.ContactId) { $item.Action = 'Done' }
            else { $item.Action = 'Link' }
        }
        $linkByKey[$b.Key] = [pscustomobject]$item
        $items.Add($linkByKey[$b.Key])
        if ($item.Action -notin 'Link', 'Done') { continue }
        # Only Link or Done reach here, so the contact names nobody else and no other contact names this user (both
        # would have made the link Taken or Conflict above).
        $back = [ordered]@{ Kind = 'BackLink'; Action = $null; Persona = $b.Key; Name = $b.Name; UserId = $b.UserId; UserName = $b.UserName; ContactId = $item.ContactId; Reason = $null }
        $back.Action = if ($named -eq $b.UserId) { 'Done' } else { 'Link' }
        $items.Add([pscustomobject]$back)
    }
    foreach ($section in $RowOwners.Keys) {
        foreach ($rowKey in @($RowOwners[$section].Keys | Sort-Object)) {
            $b = $byKey[$RowOwners[$section][$rowKey]]
            $row = if ($Rows.ContainsKey($section)) { $Rows[$section][$rowKey] } else { $null }
            $item = [ordered]@{ Kind = 'Assign'; Action = $null; Persona = $b.Key; Section = $section; RowKey = $rowKey; Name = $(if ($row) { $row.Name } else { $rowKey }); RowId = $null; EntitySet = $null; Logical = $null; UserId = $b.UserId; UserName = $b.UserName; Reason = $null }
            if (-not $row) { $item.Action = 'Missing'; $item.Reason = 'not loaded on the target' }
            elseif (-not $b.UserId) { $item.Action = 'Unbound'; $item.Reason = "persona '$($b.Key)' has no user" }
            elseif (-not ($linkByKey[$b.Key].Action -in 'Link', 'Done' -or ($linkByKey[$b.Key].Action -eq 'Conflict' -and $b.Explicit))) {
                $item.Action = 'Unbound'; $item.Reason = "persona '$($b.Key)' link is $($linkByKey[$b.Key].Action); its rows stay where they are"
            }
            else {
                $item.RowId = $row.Id; $item.EntitySet = $row.EntitySet; $item.Logical = $row.Logical
                $current = "$($row.OwnerId)".ToLowerInvariant()
                if ($current -eq $b.UserId) { $item.Action = 'Done' }
                elseif ($current -ne $LoadOwnerId.ToLowerInvariant()) { $item.Action = 'Changed'; $item.Reason = "owned by someone other than the load's team ($current); left alone" }
                else { $item.Action = 'Assign' }
            }
            $items.Add([pscustomobject]$item)
        }
    }
    return $items.ToArray()
}

function Invoke-DemoPersonas {
    <#
      Runs a Get-DemoPersonaPlan through callbacks (as Invoke-DemoResetSection does), so the tests drive the same code:
      -Link { param($Item) } writes the user's sprk_primarycontact, -BackLink { param($Item) } the contact's
      sprk_systemuser, -Assign { param($Item) } the row's owner, each only after -Approve said yes for that item. A failed
      link does not stop that persona's assigns (ownership alone already fills My Work). Callback output is discarded.
      Returns Linked / BackLinked / Assigned / Done / Planned / Skipped / Errors.
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items,
        [Parameter(Mandatory)][scriptblock]$Approve,
        [Parameter(Mandatory)][scriptblock]$Link,
        [Parameter(Mandatory)][scriptblock]$BackLink,
        [Parameter(Mandatory)][scriptblock]$Assign,
        [scriptblock]$Say = { param($Text, $Color) }
    )
    $counts = [ordered]@{ Linked = 0; BackLinked = 0; Assigned = 0; Done = 0; Planned = 0; Skipped = 0; Errors = 0 }
    foreach ($item in $Items) {
        if ($item.Action -eq 'Done') { $counts.Done++; continue }
        if ($item.Action -notin 'Link', 'Assign') { $counts.Skipped++; continue }
        if ($item.Kind -eq 'Link') {
            if (-not (& $Approve "systemuser '$($item.UserName)'" "Link to the demo contact '$($item.Name)' (persona $($item.Persona))")) { $counts.Planned++; continue }
            try { $null = & $Link $item; $counts.Linked++; $null = & $Say "  LINKED   $($item.UserName) -> contact '$($item.Name)'" 'Green' }
            catch { $counts.Errors++; $null = & $Say "  ERROR    link $($item.UserName): $($_.Exception.Message)" 'Red' }
        }
        elseif ($item.Kind -eq 'BackLink') {
            if (-not (& $Approve "contact '$($item.Name)'" "Point at user '$($item.UserName)' (persona $($item.Persona))")) { $counts.Planned++; continue }
            try { $null = & $BackLink $item; $counts.BackLinked++; $null = & $Say "  LINKED   contact '$($item.Name)' -> $($item.UserName)" 'Green' }
            catch { $counts.Errors++; $null = & $Say "  ERROR    back-link contact '$($item.Name)': $($_.Exception.Message)" 'Red' }
        }
        else {
            if (-not (& $Approve "$($item.Logical) '$($item.Name)'" "Give to $($item.UserName) (persona $($item.Persona))")) { $counts.Planned++; continue }
            try { $null = & $Assign $item; $counts.Assigned++; $null = & $Say "  ASSIGNED $($item.Section) '$($item.Name)' -> $($item.UserName)" 'Green' }
            catch { $counts.Errors++; $null = & $Say "  ERROR    assign $($item.Section) '$($item.Name)': $($_.Exception.Message)" 'Red' }
        }
    }
    return $counts
}

# --- eBilling (-Billing, demo environment plan W5) -----------------------------------------------------------------------
#
# Budgets are an ordinary tagged section (Get-DemoTableSpecs 'budgets'). Invoices are NOT rows the loader writes: the dataset's
# billing.invoices are rendered as PDFs (DemoPdf.ps1) and submitted, as the operator, to the product's own intake
# (POST /api/finance/{matters|projects}/{id}/invoice-submissions; DemoBffClient.ps1). The BFF's submission job reads each PDF
# and alone writes the invoice, its lines, the findings and the signals. These functions decide WHAT to submit and run the
# submissions through callbacks; they make no call themselves.
#
# What a re-run does: a submission already made for the same record, firm and firm invoice number is never made again
# (Accepted = Done, Received/Processing = Pending, Rejected/Failed = reported and left alone). The intake has no delete, so a
# reset keeps the invoices (scripts/demo-data/README.md, "eBilling").

function Get-DemoBillingPatterns {
    <# The shapes the dataset's invoice values must have. #>
    return @{
        InvoiceNumber = '^[A-Za-z0-9][A-Za-z0-9./_-]{0,39}$'
        Code          = '^[A-Za-z0-9]{2,10}$'
    }
}

function Get-DemoInvoiceParent {
    <# An invoice's record: @{ Section; Key; Entity } for its 'matter' or 'project', or @{ Problem }. Exactly one of the two. #>
    param([Parameter(Mandatory)]$Invoice)
    $m = if ($Invoice.PSObject.Properties['matter']) { "$($Invoice.matter)" } else { '' }
    $p = if ($Invoice.PSObject.Properties['project']) { "$($Invoice.project)" } else { '' }
    if ($m -and $p) { return @{ Problem = 'names both a matter and a project' } }
    if ($m) { return @{ Section = 'matters'; Key = $m; Entity = 'sprk_matter' } }
    if ($p) { return @{ Section = 'projects'; Key = $p; Entity = 'sprk_project' } }
    return @{ Problem = 'names neither a matter nor a project' }
}

function ConvertTo-DemoDecimal {
    <# A dataset number as [decimal] (invariant culture), or $null when it is not a number. #>
    param($Value)
    if ($null -eq $Value) { return $null }
    $d = [decimal]0
    $styles = [System.Globalization.NumberStyles]::Float
    if ([decimal]::TryParse("$Value", $styles, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$d)) { return $d }
    return $null
}

function Test-DemoBilling {
    <#
      Validates the dataset's 'billing' section against the rest of the dataset. Returns error strings (empty = valid). The
      section is optional for a load (no 'billing' = nothing to check); -Billing refuses a dataset without it.
    #>
    param([Parameter(Mandatory)]$Dataset)
    $errors = New-Object System.Collections.Generic.List[string]
    $billingProp = $Dataset.PSObject.Properties['billing']
    if (-not $billingProp -or $null -eq $billingProp.Value) { return $errors.ToArray() }
    $billing = $billingProp.Value
    $pat = Get-DemoBillingPatterns
    $orgs = @{}; foreach ($o in @($Dataset.organizations)) { if ($o) { $orgs["$($o.key)"] = $o } }
    $contacts = @{}; foreach ($c in @($Dataset.contacts)) { if ($c) { $contacts["$($c.key)"] = $c } }
    $rows = @{ matters = @{}; projects = @{} }
    foreach ($s in 'matters', 'projects') { foreach ($r in @($Dataset.$s)) { if ($r) { $rows[$s]["$($r.key)"] = $r } } }
    $dayOf = {
        param($where, $name, $value)
        try {
            $o = ConvertFrom-DemoDateOffset -Offset "$value"
            if ($o.HasTime) { $errors.Add("$where : $name '$value' must be a whole day ('-12d'), not a time."); return $null }
            return $o.Days
        }
        catch { $errors.Add("$where : $name - $($_.Exception.Message)"); return $null }
    }

    $client = if ($billing.PSObject.Properties['clientOrganization']) { "$($billing.clientOrganization)" } else { '' }
    if (-not $client -or -not $orgs.ContainsKey($client)) { $errors.Add("billing: clientOrganization '$client' is not an organization key.") }
    $addressProp = $billing.PSObject.Properties['firmAddresses']
    $addresses = @{}
    if ($addressProp -and $addressProp.Value) {
        foreach ($a in $addressProp.Value.PSObject.Properties) {
            if (-not $orgs.ContainsKey($a.Name)) { $errors.Add("billing.firmAddresses: '$($a.Name)' is not an organization key.") }
            $lines = @($a.Value | Where-Object { "$_".Trim() })
            if ($lines.Count -eq 0) { $errors.Add("billing.firmAddresses: '$($a.Name)' has no address lines.") }
            $addresses[$a.Name] = $lines
        }
    }
    $invoices = @($billing.invoices | Where-Object { $null -ne $_ })
    if ($invoices.Count -eq 0) { $errors.Add('billing: invoices is missing or empty.') }

    $keys = @{}
    $numbers = @{}
    foreach ($inv in $invoices) {
        $key = "$($inv.key)"
        if (-not $key) { $errors.Add('billing.invoices: an invoice has no key.'); continue }
        $where = "billing.invoices/$key"
        if ($keys.ContainsKey($key)) { $errors.Add("$where : duplicate key."); continue }
        $keys[$key] = $true
        if (-not "$($inv.story)".Trim()) { $errors.Add("$where : 'story' (what the invoice shows in the demo) is missing.") }

        $parent = Get-DemoInvoiceParent $inv
        $parentRow = $null
        if ($parent.Problem) { $errors.Add("$where : $($parent.Problem); give exactly one of 'matter' or 'project'.") }
        elseif (-not $rows[$parent.Section].ContainsKey($parent.Key)) { $errors.Add("$where : '$($parent.Key)' is not a row key in section '$($parent.Section)'.") }
        else { $parentRow = $rows[$parent.Section][$parent.Key] }

        $firm = "$($inv.firm)"
        $firmOk = $orgs.ContainsKey($firm)
        if (-not $firmOk) { $errors.Add("$where : firm '$firm' is not an organization key.") }
        else {
            if ("$((Get-DemoRowProperty $orgs[$firm] 'reference')['organizationType'])" -ne 'Law Firm') { $errors.Add("$where : firm '$firm' is not a Law Firm organization.") }
            if (-not $addresses.ContainsKey($firm)) { $errors.Add("$where : billing.firmAddresses has no address for firm '$firm' (printed on the invoice).") }
        }
        if ($parentRow -and $firmOk) {
            # The intake refuses a firm that is not one of the record's assigned law firms (firm_not_linked).
            $links = Get-DemoRowProperty $parentRow 'links'
            if ($firm -notin @("$($links['assignedLawFirm1'])", "$($links['assignedLawFirm2'])")) {
                $errors.Add("$where : firm '$firm' is not an assigned law firm (links.assignedLawFirm1/2) of '$($parent.Key)'; the intake refuses a firm the record does not name.")
            }
        }

        $hasNumber = $inv.PSObject.Properties['firmInvoiceNumber'] -and "$($inv.firmInvoiceNumber)"
        if (-not $hasNumber) { $errors.Add("$where : firmInvoiceNumber is missing.") }
        elseif ("$($inv.firmInvoiceNumber)" -notmatch $pat.InvoiceNumber) { $errors.Add("$where : firmInvoiceNumber '$($inv.firmInvoiceNumber)' must be 1-40 letters, digits, '.', '/', '_' or '-'.") }
        if ($inv.PSObject.Properties['printedInvoiceNumber']) {
            $printed = "$($inv.printedInvoiceNumber)"
            if ($printed -notmatch $pat.InvoiceNumber) { $errors.Add("$where : printedInvoiceNumber '$printed' must be 1-40 letters, digits, '.', '/', '_' or '-'.") }
            # The intake compares the two numbers on letters and digits only, upper-cased: 'BA/260433' matches 'ba-260433'.
            elseif (($printed -replace '[^A-Za-z0-9]').ToUpperInvariant() -eq ("$($inv.firmInvoiceNumber)" -replace '[^A-Za-z0-9]').ToUpperInvariant()) {
                $errors.Add("$where : printedInvoiceNumber is the same number as firmInvoiceNumber once punctuation and case are ignored (the intake would see no mismatch); leave it out or make it differ.")
            }
        }
        if ($hasNumber) {
            $nk = "$firm|$("$($inv.firmInvoiceNumber)".ToLowerInvariant())"
            if ($numbers.ContainsKey($nk)) { $errors.Add("$where : firm invoice number '$($inv.firmInvoiceNumber)' is used twice for firm '$firm' (also $($numbers[$nk])).") } else { $numbers[$nk] = $key }
        }

        $invDay = & $dayOf $where 'invoiceDate' $inv.invoiceDate
        $from = & $dayOf $where 'periodStart' $inv.periodStart
        $to = & $dayOf $where 'periodEnd' $inv.periodEnd
        if ($null -ne $invDay -and $invDay -gt 0) { $errors.Add("$where : invoiceDate '$($inv.invoiceDate)' is in the future.") }
        if ($null -ne $from -and $null -ne $to -and $from -gt $to) { $errors.Add("$where : periodStart is after periodEnd.") }
        if ($null -ne $to -and $null -ne $invDay -and $to -gt $invDay) { $errors.Add("$where : periodEnd is after invoiceDate.") }

        $rates = @{}
        $rp = $inv.PSObject.Properties['rates']
        if (-not $rp -or $null -eq $rp.Value) { $errors.Add("$where : rates is missing.") }
        else {
            foreach ($r in $rp.Value.PSObject.Properties) {
                if (-not $contacts.ContainsKey($r.Name)) { $errors.Add("$where : rates names '$($r.Name)', which is not a contact key."); continue }
                if ("$((Get-DemoRowProperty $contacts[$r.Name] 'links')['organization'])" -ne $firm) { $errors.Add("$where : timekeeper '$($r.Name)' is not a contact of firm '$firm'.") }
                $rate = ConvertTo-DemoDecimal $r.Value
                if ($null -eq $rate -or $rate -le 0) { $errors.Add("$where : rate of '$($r.Name)' must be a positive number.") }
                $rates[$r.Name] = $rate
            }
        }

        $fees = @($inv.fees | Where-Object { $null -ne $_ })
        $expenses = @($inv.expenses | Where-Object { $null -ne $_ })
        if ($fees.Count -eq 0) { $errors.Add("$where : fees is missing or empty (an invoice has at least one time entry).") }
        if ($fees.Count + $expenses.Count -gt 200) { $errors.Add("$where : more than 200 lines.") }
        $i = 0
        foreach ($f in $fees) {
            $i++
            $lw = "$where fees[$i]"
            $d = & $dayOf $lw 'date' $f.date
            if ($null -ne $d -and $null -ne $from -and $null -ne $to -and ($d -lt $from -or $d -gt $to)) { $errors.Add("$lw : date '$($f.date)' is outside the billing period.") }
            if (-not $rates.ContainsKey("$($f.timekeeper)")) { $errors.Add("$lw : timekeeper '$($f.timekeeper)' has no rate in this invoice's rates.") }
            $h = ConvertTo-DemoDecimal $f.hours
            if ($null -eq $h -or $h -le 0 -or $h -gt 24 -or [math]::Round($h, 2) -ne $h) { $errors.Add("$lw : hours '$($f.hours)' must be more than 0 and at most 24, with at most two decimals.") }
            if (-not "$($f.description)".Trim()) { $errors.Add("$lw : description is missing.") }
            foreach ($c in 'task', 'activity') { if ($f.PSObject.Properties[$c] -and "$($f.$c)" -notmatch $pat.Code) { $errors.Add("$lw : $c code '$($f.$c)' is not a code.") } }
            if ($f.PSObject.Properties['unknownCode'] -and $f.unknownCode -and -not $f.PSObject.Properties['task']) { $errors.Add("$lw : unknownCode is set but the line has no task code.") }
        }
        $i = 0
        foreach ($e in $expenses) {
            $i++
            $lw = "$where expenses[$i]"
            $d = & $dayOf $lw 'date' $e.date
            if ($null -ne $d -and $null -ne $from -and $null -ne $to -and ($d -lt $from -or $d -gt $to)) { $errors.Add("$lw : date '$($e.date)' is outside the billing period.") }
            if (-not "$($e.description)".Trim()) { $errors.Add("$lw : description is missing.") }
            foreach ($n in 'quantity', 'unitCost') {
                $v = ConvertTo-DemoDecimal $e.$n
                if ($null -eq $v -or $v -le 0) { $errors.Add("$lw : $n must be a positive number.") }
            }
            if ($e.PSObject.Properties['code'] -and "$($e.code)" -notmatch $pat.Code) { $errors.Add("$lw : code '$($e.code)' is not a code.") }
        }
    }
    return $errors.ToArray()
}

function Get-DemoBillingCodeUse {
    <#
      Every billing code the invoices print, with whether the dataset plants it as unknown (a fee line's 'unknownCode' marks its
      TASK code; its activity code is an ordinary one). Returns @{ Code; Unknown } per distinct code; Unknown is $null when a code
      is planted as unknown on one line and used as an ordinary code on another (a dataset error the preflight reports).
    #>
    param([Parameter(Mandatory)]$Dataset)
    $seen = [ordered]@{}
    $note = {
        param([string]$code, [bool]$unknown)
        if (-not $seen.Contains($code)) { $seen[$code] = $unknown }
        elseif ($null -ne $seen[$code] -and $seen[$code] -ne $unknown) { $seen[$code] = $null }
    }
    foreach ($inv in @($Dataset.billing.invoices | Where-Object { $null -ne $_ })) {
        foreach ($f in @($inv.fees | Where-Object { $null -ne $_ })) {
            $unknown = [bool]($f.PSObject.Properties['unknownCode'] -and $f.unknownCode)
            if ($f.PSObject.Properties['task']) { & $note "$($f.task)" $unknown }
            if ($f.PSObject.Properties['activity']) { & $note "$($f.activity)" $false }
        }
        foreach ($e in @($inv.expenses | Where-Object { $null -ne $_ })) {
            if ($e.PSObject.Properties['code']) { & $note "$($e.code)" $false }
        }
    }
    return @($seen.GetEnumerator() | ForEach-Object { [pscustomobject]@{ Code = $_.Key; Unknown = $_.Value } })
}

function Test-DemoBillingCodes {
    <#
      Preflight of the invoice codes against the target's active billing codes (sprk_billingcode.sprk_code). Returns problem
      strings: an ordinary code the target lacks (UTBMS not seeded, or a dataset typo), a planted unknown code the target HAS (the
      demo would not show the coding finding it is there for), and a code used both ways.
    #>
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Use, [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$TargetCodes)
    $have = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($c in $TargetCodes) { if ("$c") { $null = $have.Add("$c".Trim()) } }
    $problems = New-Object System.Collections.Generic.List[string]
    if ($have.Count -eq 0) { $problems.Add('The target has no active billing codes (sprk_billingcode). Seed the UTBMS codes first.'); return $problems.ToArray() }
    foreach ($u in $Use) {
        if ($null -eq $u.Unknown) { $problems.Add("Code '$($u.Code)' is marked unknownCode on one line and used as an ordinary code on another.") }
        elseif ($u.Unknown -and $have.Contains($u.Code)) { $problems.Add("Code '$($u.Code)' is marked unknownCode (a planted coding finding) but the target has it.") }
        elseif (-not $u.Unknown -and -not $have.Contains($u.Code)) { $problems.Add("Billing code '$($u.Code)' is not an active sprk_billingcode on the target.") }
    }
    return $problems.ToArray()
}

function ConvertTo-DemoInvoiceFileName {
    <# The PDF's file name: the firm invoice number with anything but letters, digits, '.', '_' and '-' replaced. #>
    param([Parameter(Mandatory)][string]$Number)
    return ([regex]::Replace($Number, '[^A-Za-z0-9._-]', '-')) + '.pdf'
}

function Get-DemoInvoiceDocument {
    <#
      One dataset invoice resolved into what ConvertTo-DemoInvoicePdf prints: names from the dataset, dates from -Today, amounts
      computed (hours x rate, quantity x unit cost, rounded to cents) and the totals. Pure. Run Test-DemoBilling first.
    #>
    param([Parameter(Mandatory)]$Invoice, [Parameter(Mandatory)]$Dataset, [Parameter(Mandatory)][datetime]$Today)
    $orgs = @{}; foreach ($o in @($Dataset.organizations)) { $orgs["$($o.key)"] = $o }
    $contacts = @{}; foreach ($c in @($Dataset.contacts)) { $contacts["$($c.key)"] = $c }
    $parent = Get-DemoInvoiceParent $Invoice
    $parentRow = @($Dataset.($parent.Section) | Where-Object { "$($_.key)" -eq $parent.Key })[0]
    $pf = Get-DemoRowProperty $parentRow 'fields'
    $day = { param($o) $Today.Date.AddDays((ConvertFrom-DemoDateOffset -Offset "$o").Days) }
    $money = { param([decimal]$v) [math]::Round($v, 2, [MidpointRounding]::AwayFromZero) }
    $fees = @(foreach ($f in @($Invoice.fees | Where-Object { $null -ne $_ })) {
            $tk = Get-DemoRowProperty $contacts["$($f.timekeeper)"] 'fields'
            $rate = ConvertTo-DemoDecimal $Invoice.rates.("$($f.timekeeper)")
            $hours = ConvertTo-DemoDecimal $f.hours
            $codes = @(@($(if ($f.PSObject.Properties['task']) { "$($f.task)" }), $(if ($f.PSObject.Properties['activity']) { "$($f.activity)" })) | Where-Object { $_ })
            [pscustomobject]@{
                Date = (& $day $f.date); Timekeeper = "$($tk['firstname']) $($tk['lastname'])"; Code = ($codes -join '/')
                Description = "$($f.description)"; Hours = $hours; Rate = $rate; Amount = (& $money ($hours * $rate))
            }
        })
    $expenses = @(foreach ($e in @($Invoice.expenses | Where-Object { $null -ne $_ })) {
            $q = ConvertTo-DemoDecimal $e.quantity
            $u = ConvertTo-DemoDecimal $e.unitCost
            [pscustomobject]@{
                Date = (& $day $e.date); Code = $(if ($e.PSObject.Properties['code']) { "$($e.code)" } else { '' }); Description = "$($e.description)"
                Quantity = $q; UnitCost = $u; Amount = (& $money ($q * $u))
            }
        })
    $feesTotal = [decimal]0; foreach ($f in $fees) { $feesTotal += $f.Amount }
    $expTotal = [decimal]0; foreach ($e in $expenses) { $expTotal += $e.Amount }
    $printed = if ($Invoice.PSObject.Properties['printedInvoiceNumber']) { "$($Invoice.printedInvoiceNumber)" } else { "$($Invoice.firmInvoiceNumber)" }
    $isMatter = $parent.Section -eq 'matters'
    return [pscustomobject]@{
        FirmName            = "$((Get-DemoRowProperty $orgs["$($Invoice.firm)"] 'fields')['sprk_organizationname'])"
        FirmAddress         = @($Dataset.billing.firmAddresses.("$($Invoice.firm)"))
        InvoiceNumber       = $printed
        InvoiceDate         = (& $day $Invoice.invoiceDate)
        PeriodStart         = (& $day $Invoice.periodStart)
        PeriodEnd           = (& $day $Invoice.periodEnd)
        ClientName          = "$((Get-DemoRowProperty $orgs["$($Dataset.billing.clientOrganization)"] 'fields')['sprk_organizationname'])"
        MatterName          = "$($pf[$(if ($isMatter) { 'sprk_mattername' } else { 'sprk_projectname' })])"
        FirmMatterReference = "$($pf[$(if ($isMatter) { 'sprk_matternumber' } else { 'sprk_projectnumber' })])"
        Fees                = $fees
        Expenses            = $expenses
        FeesTotal           = $feesTotal
        ExpensesTotal       = $expTotal
        TotalDue            = $feesTotal + $expTotal
    }
}

function Get-DemoSubmissionStatusName {
    <# sprk_invoicesubmission.sprk_processingstatus value -> name. Unknown -> $null. #>
    param($Value)
    switch ("$Value") { '100000000' { 'Received' } '100000001' { 'Processing' } '100000002' { 'Accepted' } '100000003' { 'Rejected' } '100000004' { 'Failed' } default { $null } }
}

function Get-DemoInvoicePlan {
    <#
      One plan item per dataset invoice:
        @{ Key; FirmInvoiceNumber; ParentEntity; ParentId; ParentName; FirmKey; FirmId; FileName; Action; Reason; SubmissionId; TrackingNumber; Status }
        Action 'Submit'  - render the PDF and submit it.
               'Done'    - a submission for this record, firm and number was Accepted (the invoice exists).
               'Pending' - one is Received or Processing (the job has not finished; nothing is sent again).
               'Skip'    - nothing is done; Reason says why (no tagged record or firm, the firm is not on the record, an earlier
                           submission ended Rejected or Failed).
      -Parents      'matters|<key>' / 'projects|<key>' -> @{ Id; Name; Firm1; Firm2 } for the TAGGED rows found on the target.
      -Firms        organization key -> the tagged organization's id.
      -Submissions  sprk_invoicesubmission rows (sprk_firminvoicenumber, _sprk_vendororg_value, sprk_regardingrecordid,
                    sprk_processingstatus, sprk_trackingnumber, sprk_invoicesubmissionid), whoever made them.
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Invoices,
        [Parameter(Mandatory)][hashtable]$Parents,
        [Parameter(Mandatory)][hashtable]$Firms,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Submissions
    )
    $norm = { param($v) "$v".Trim().Trim('{', '}').ToLowerInvariant() }
    $plan = New-Object System.Collections.Generic.List[object]
    foreach ($inv in $Invoices) {
        $parent = Get-DemoInvoiceParent $inv
        $item = [ordered]@{
            Key = "$($inv.key)"; FirmInvoiceNumber = "$($inv.firmInvoiceNumber)"; ParentEntity = $parent.Entity; ParentId = $null; ParentName = $null
            FirmKey = "$($inv.firm)"; FirmId = $null; FileName = (ConvertTo-DemoInvoiceFileName "$($inv.firmInvoiceNumber)"); Action = 'Skip'; Reason = $null
            SubmissionId = $null; TrackingNumber = $null; Status = $null
        }
        $plan.Add($item)
        if ($parent.Problem) { $item.Reason = $parent.Problem; continue }
        $p = $Parents["$($parent.Section)|$($parent.Key)"]
        if (-not $p) { $item.Reason = "no tagged row for $($parent.Section) '$($parent.Key)' on the target (run the load first)"; continue }
        $item.ParentId = & $norm $p.Id
        $item.ParentName = "$($p.Name)"
        $firmId = $Firms["$($inv.firm)"]
        if (-not $firmId) { $item.Reason = "no tagged organization '$($inv.firm)' on the target (run the load first)"; continue }
        $item.FirmId = & $norm $firmId
        if ($item.FirmId -notin @((& $norm $p.Firm1), (& $norm $p.Firm2))) {
            $item.Reason = 'the firm is not an assigned law firm of the record on the target (it was changed); the intake would refuse it'
            continue
        }
        $mine = @($Submissions | Where-Object {
                (& $norm $_.sprk_firminvoicenumber) -eq $item.FirmInvoiceNumber.ToLowerInvariant() -and
                (& $norm $_._sprk_vendororg_value) -eq $item.FirmId -and
                (& $norm $_.sprk_regardingrecordid) -eq $item.ParentId
            })
        if ($mine.Count -eq 0) { $item.Action = 'Submit'; continue }
        $pick = $null
        foreach ($want in 'Accepted', 'Processing', 'Received', 'Rejected', 'Failed') {
            $pick = @($mine | Where-Object { (Get-DemoSubmissionStatusName $_.sprk_processingstatus) -eq $want }) | Select-Object -First 1
            if ($pick) { break }
        }
        if (-not $pick) { $pick = $mine[0] }
        $item.SubmissionId = "$($pick.sprk_invoicesubmissionid)"
        $item.TrackingNumber = "$($pick.sprk_trackingnumber)"
        $item.Status = Get-DemoSubmissionStatusName $pick.sprk_processingstatus
        switch ($item.Status) {
            'Accepted' { $item.Action = 'Done' }
            'Processing' { $item.Action = 'Pending' }
            'Received' { $item.Action = 'Pending' }
            'Rejected' { $item.Reason = "an earlier submission ($($item.TrackingNumber)) was rejected; look at it in the Console (it is not submitted again)" }
            'Failed' { $item.Reason = "an earlier submission ($($item.TrackingNumber)) failed; look at it in the Console (it is not submitted again)" }
            default { $item.Reason = "an earlier submission ($($item.TrackingNumber)) has a status this script does not know ($($pick.sprk_processingstatus))" }
        }
    }
    return @($plan | ForEach-Object { [pscustomobject]$_ })
}

function Test-DemoSubmissionStop {
    <#
      Whether a refused submission means the NEXT ones cannot succeed either, so the run stops instead of sending each: the
      sign-in is not accepted (401), the route is missing (404 without a product error code: a BFF older than the eBilling
      intake), or the stamp is not set up for eBilling (ebilling.disabled, storage_not_configured, reader_not_configured).
      Returns the reason, or $null.
    #>
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Message, $Status)
    if ($Message -match 'ebilling\.disabled') { return 'eBilling is turned off on this BFF (Ebilling:Enabled)' }
    if ($Message -match 'storage_not_configured') { return 'the invoice file store is not configured on this BFF' }
    if ($Message -match 'reader_not_configured') { return 'the invoice reader (Content Understanding analyzer) is not configured on this BFF' }
    if ("$Status" -eq '401') { return 'the BFF does not accept the sign-in' }
    if ($Message -match 'sign-in has expired') { return 'the BFF sign-in has expired' }
    if ("$Status" -eq '404' -and $Message -notmatch '\[[A-Za-z0-9._/-]+\]$') { return 'the BFF has no invoice submission route (it is older than the eBilling intake)' }
    return $null
}

function Invoke-DemoInvoiceSubmissions {
    <#
      Runs the 'Submit' items of a Get-DemoInvoicePlan through callbacks (the tests drive the same code with fakes). Per item,
      only after -Approve said yes: -Submit (render + POST; returns the 202 body: submissionId, trackingNumber, warning). A refusal
      that means the stamp cannot take any invoice (Test-DemoSubmissionStop) ends the run: the rest are counted NotRun.
      Then, when -WaitSeconds > 0, it polls -Status (the submission's view: status, outcomeReasonCode) every -PollSeconds via
      -Sleep until each is Accepted, Rejected or Failed, or the time is up (still Received/Processing = Pending).
      -Connect runs once, before the first approval. Returns @{ Submitted; Accepted; Rejected; Pending; Planned; NotRun; Errors }.
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items,
        [Parameter(Mandatory)][scriptblock]$Connect,
        [Parameter(Mandatory)][scriptblock]$Approve,
        [Parameter(Mandatory)][scriptblock]$Submit,
        [Parameter(Mandatory)][scriptblock]$Status,
        [scriptblock]$Sleep = { param($Seconds) Start-Sleep -Seconds $Seconds },
        [int]$WaitSeconds = 0,
        [int]$PollSeconds = 15,
        [scriptblock]$Say = { param($Text, $Color) }
    )
    $counts = [ordered]@{ Submitted = 0; Accepted = 0; Rejected = 0; Pending = 0; Planned = 0; NotRun = 0; Errors = 0 }
    $todo = @($Items | Where-Object { $_.Action -eq 'Submit' })
    if ($todo.Count -eq 0) { return $counts }
    $null = & $Connect
    $sent = New-Object System.Collections.Generic.List[object]
    $stop = $null
    foreach ($item in $todo) {
        if ($stop) { $counts.NotRun++; continue }
        if (-not (& $Approve "invoice '$($item.FirmInvoiceNumber)' on $($item.ParentEntity) '$($item.ParentName)'" 'Submit through the invoice intake')) { $counts.Planned++; continue }
        try {
            $r = & $Submit $item
            if (-not "$($r.submissionId)") { throw 'The intake answered without a submissionId.' }
            $counts.Submitted++
            $sent.Add([pscustomobject]@{ Item = $item; SubmissionId = "$($r.submissionId)"; Tracking = "$($r.trackingNumber)" })
            $warn = if ("$($r.warning)") { " (warning: $($r.warning))" } else { '' }
            $null = & $Say "  SUBMITTED '$($item.FirmInvoiceNumber)' -> tracking $($r.trackingNumber)$warn" 'Green'
        }
        catch {
            $counts.Errors++
            $msg = "$($_.Exception.Message)"
            $null = & $Say "  ERROR    '$($item.FirmInvoiceNumber)': $msg" 'Red'
            $st = $null
            if ($_.Exception.Data -and $_.Exception.Data.Contains('Status')) { $st = $_.Exception.Data['Status'] }
            $stop = Test-DemoSubmissionStop -Message $msg -Status $st
            if ($stop) { $null = & $Say "  STOP     $stop. Nothing more is sent." 'Red' }
        }
    }
    if ($sent.Count -eq 0) { return $counts }
    if ($WaitSeconds -le 0) {
        $counts.Pending += $sent.Count
        $null = & $Say '  The intake reads each invoice in the background; run -Billing again to see the outcome.' 'Gray'
        return $counts
    }
    $open = New-Object System.Collections.Generic.List[object]
    foreach ($s in $sent) { $open.Add($s) }
    $waited = 0
    while ($open.Count -gt 0) {
        foreach ($s in $open.ToArray()) {
            try { $v = & $Status $s.SubmissionId }
            catch { $null = & $Say "  WARN     status of '$($s.Item.FirmInvoiceNumber)' not readable: $($_.Exception.Message)" 'Yellow'; continue }
            switch ("$($v.status)") {
                'Accepted' { $counts.Accepted++; $null = $open.Remove($s); $null = & $Say "  ACCEPTED '$($s.Item.FirmInvoiceNumber)' ($($s.Tracking)): the invoice is In Review" 'Green' }
                'Rejected' { $counts.Rejected++; $null = $open.Remove($s); $null = & $Say "  REJECTED '$($s.Item.FirmInvoiceNumber)' ($($s.Tracking)): $($v.outcomeReasonCode)" 'Yellow' }
                'Failed' { $counts.Errors++; $null = $open.Remove($s); $null = & $Say "  FAILED   '$($s.Item.FirmInvoiceNumber)' ($($s.Tracking)): $($v.outcomeReasonCode)" 'Red' }
                default { }
            }
        }
        if ($open.Count -eq 0 -or $waited -ge $WaitSeconds) { break }
        $null = & $Sleep $PollSeconds
        $waited += $PollSeconds
    }
    foreach ($s in $open) { $counts.Pending++; $null = & $Say "  PENDING  '$($s.Item.FirmInvoiceNumber)' ($($s.Tracking)): still being read after $WaitSeconds s; run -Billing again later to see the outcome" 'Yellow' }
    return $counts
}
