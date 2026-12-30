<#
.SYNOPSIS
    The screen for sprk_systemalert (admin-monitoring-list-r1 task 003, spec FR-16 and FR-17): three views, the main form, the table
    in the app and the "System alerts" entry in the ADMIN area of the model-driven app. DRY RUN by default; -Apply writes;
    -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    Run after scripts/Set-SystemAlertSchema.ps1 -Apply, which creates the table. A dry run works before that and says so.

    What it writes (each item is checked against the live copy and written only when it does not pass):
      1. Views of sprk_systemalert. "Active system alerts" (default): Open and Acknowledged rows, sorted by severity (Critical
         first) and then last seen, newest first, without the rows of single held e-mails. "All system alerts": every row, newest
         last seen first. Columns of both: title, area, severity, status, last seen, times seen, affected, handled by.
         "Held e-mails" (FR-27): the Open and Acknowledged rows of single held e-mails, oldest first. The link of the alert
         "Inbound e-mail is held" opens it by its id, so this view always has the id this script gives it. A view filter is for
         reading only: the readers of every view are those of the table.
         Severity is a choice, and FetchXML sorts a choice by its label unless the fetch carries useraworderby="true"; the first
         view carries it.
      2. The main form of sprk_systemalert. The link can be clicked (the column has the format URL since task 023c:
         run scripts/Set-SystemAlertSchema.ps1 first). Status, handled by and note can be edited; every other field is read-only. The text
         "Don't enter client or matter names" is the label of the section directly under the note, and the label of "affected"
         says "may include records you can't open".
      3. The table as a component of the app sprk_MatterManagement.
      4. One sub area, "System alerts", at the end of the existing group group_admin of the app's site map. It is inserted into
         the site map text, so every other byte stays as it was. The script proves that before writing, reads the site map back
         after writing, and stops when anything but the new entry would differ. An entry for the table that is already there and
         differs is never rewritten.
      5. The views and the form are added to -SolutionUniqueName (default SpaarkeMaster) unless they are in it through the table.
      6. PublishXml scoped to what this run has to make live: the table, the site map, the app module.

    It stops before the first write (exit 2) when a write or publish would carry someone else's unpublished change: on the site
    map, on a view or form of the table, or on the app when the table has to be added to it.

    Before the first write, the site map, the form and the views are saved under -BackupPath. To undo the menu entry, write the
    saved site map back to the sitemapxml column of the site map record and publish that site map.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. -Apply runs on the dev environment only;
    other environments get these parts through the SpaarkeMaster package (ADR-027).

.PARAMETER SolutionUniqueName
    Unmanaged solution the views and the form belong to. Default SpaarkeMaster.

.PARAMETER Apply
    Write what differs, publish, then run the checks.

.PARAMETER Verify
    Read-only check of the published views, form and menu entry, the table in the app, and solution membership.

.PARAMETER BackupPath
    Folder for the copies saved before the first write. Default scripts/logs (ignored by git).

.EXAMPLE
    pwsh scripts/Deploy-SystemAlertUi.ps1               # dry run
    pwsh scripts/Deploy-SystemAlertUi.ps1 -Apply        # only with the owner's OK for the environment
    pwsh scripts/Deploy-SystemAlertUi.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login`. No secrets.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = stopped, a person has to look.
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [string]$BackupPath = (Join-Path $PSScriptRoot 'logs')
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and ([uri]$EnvironmentUrl).Host -ne 'spaarkedev1.crm.dynamics.com') {
    throw "Refusing -Apply on $EnvironmentUrl : this script writes to the dev environment only. Other environments get these parts through the SpaarkeMaster package."
}
. (Join-Path $PSScriptRoot 'lib/Publish-SolutionComponents.ps1')
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')

# ── Specification ────────────────────────────────────────────────────────────────────────────────────────────────
$Table = 'sprk_systemalert'
$EntitySet = 'sprk_systemalerts'
$PrimaryKey = 'sprk_systemalertid'
$AppUniqueName = 'sprk_MatterManagement'
$MenuGroupId = 'group_admin'
$SubAreaId = 'subarea_sprk_systemalert'
$EntryTitle = 'System alerts'
$FormName = 'System Alert'
$NoteText = "Don't enter client or matter names"
$AffectedText = "may include records you can't open"
$EditableFields = @('sprk_alertstatus', 'sprk_handledby', 'sprk_note')

# Column -> view cell width; the order is the column order. For a view without columns of its own.
$ViewColumns = [ordered]@{
    sprk_name = 260; sprk_area = 130; sprk_severity = 100; sprk_alertstatus = 120; sprk_lastseen = 140; sprk_timesseen = 100
    sprk_affected = 100; sprk_handledby = 160
}
# The rows of single held e-mails: the key of SystemAlertCode.CommunicationsHeldEmail (Services/SystemAlerts/SystemAlertCodes.cs).
$HeldEmailKeys = 'communications:held-email:%'
# Open = 100000000, Acknowledged = 100000001 (scripts/Set-SystemAlertSchema.ps1).
$Views = @(
    @{ Key = 'active'; Name = 'Active system alerts'; IsDefault = $true; Statuses = @('100000000', '100000001'); KeyRule = @{ Operator = 'not-like'; Value = $HeldEmailKeys }
        Order = @(@{ Column = 'sprk_severity'; Descending = $false }, @{ Column = 'sprk_lastseen'; Descending = $true })
        Desc = 'Open and acknowledged system alerts: most severe first, then last seen, newest first. Single held e-mails are in the view "Held e-mails".' }
    @{ Key = 'all'; Name = 'All system alerts'; IsDefault = $false; Statuses = @()
        Order = @(@{ Column = 'sprk_lastseen'; Descending = $true })
        Desc = 'Every system alert, newest last seen first.' }
    # FixedId: SystemAlertLinks.HeldEmailsViewId in the BFF is the id made from this key.
    @{ Key = 'held-emails'; Name = 'Held e-mails'; IsDefault = $false; Statuses = @('100000000', '100000001'); FixedId = $true
        KeyRule = @{ Operator = 'like'; Value = $HeldEmailKeys }
        Order = @(@{ Column = 'sprk_firstseen'; Descending = $false })
        Columns = [ordered]@{ sprk_name = 340; sprk_reasoncode = 180; sprk_firstseen = 140; sprk_correlationid = 420; sprk_affected = 100; sprk_alertstatus = 120; sprk_handledby = 160 }
        Desc = 'The inbound e-mails that are held, oldest first. A copy of the queue for reading; the admin commands settle an e-mail.' }
)

$ClassId = @{
    Text = '{4273EDBD-AC1D-40D3-9FB2-095C621B552D}'; Lookup = '{270BD3DB-D9AF-4782-9025-509E298DEC0A}'
    Choice = '{3EF39988-22BB-4F0B-BBBE-64B5A3748AEE}'; DateTime = '{5B773807-9FB2-42DB-97C3-7A91EFF8ADFF}'
    Url = '{71716B6C-711E-476C-8AB8-5D11542BFB47}'
    Whole = '{C6D124CA-7EDA-4A60-AEA9-7FB8D318B68F}'; Memo = '{E0DECE4B-6FC8-4A8F-A065-082708572369}'
}
$FormFields = [ordered]@{
    sprk_name          = @{ Label = 'Title'; Class = 'Text' }
    sprk_severity      = @{ Label = 'Severity'; Class = 'Choice' }
    sprk_area          = @{ Label = 'Area'; Class = 'Choice' }
    sprk_whattodo      = @{ Label = 'What To Do'; Class = 'Text' }
    sprk_link          = @{ Label = 'Link'; Class = 'Url' }
    sprk_alertstatus   = @{ Label = 'Alert Status'; Class = 'Choice' }
    sprk_handledby     = @{ Label = 'Handled By'; Class = 'Lookup' }
    sprk_note          = @{ Label = 'Note'; Class = 'Memo' }
    sprk_firstseen     = @{ Label = 'First Seen'; Class = 'DateTime' }
    sprk_lastseen      = @{ Label = 'Last Seen'; Class = 'DateTime' }
    sprk_timesseen     = @{ Label = 'Times Seen'; Class = 'Whole' }
    sprk_affected      = @{ Label = "Affected ($AffectedText)"; Class = 'Whole' }
    sprk_reasoncode    = @{ Label = 'Reason Code'; Class = 'Text' }
    sprk_correlationid = @{ Label = 'Correlation Id'; Class = 'Text' }
    sprk_key           = @{ Label = 'Key'; Class = 'Text' }
}
# The section without fields is the text under the note, so it has to stay directly after the section that ends with the note.
$FormSections = @(
    @{ Name = 'sec_alert'; Title = 'Alert'; Fields = @('sprk_name', 'sprk_severity', 'sprk_area', 'sprk_whattodo', 'sprk_link') }
    @{ Name = 'sec_handling'; Title = 'Handling'; Fields = @('sprk_alertstatus', 'sprk_handledby', 'sprk_note') }
    @{ Name = 'sec_notehint'; Title = $NoteText; Fields = @() }
    @{ Name = 'sec_occurrences'; Title = 'Occurrences'; Fields = @('sprk_firstseen', 'sprk_lastseen', 'sprk_timesseen', 'sprk_affected', 'sprk_reasoncode', 'sprk_correlationid', 'sprk_key') }
)

class RefusedException : System.Exception { RefusedException([string]$Message) : base($Message) {} }
function Stop-Refused([string]$Reason) { throw [RefusedException]::new($Reason) }

function New-StableGuid([string]$Seed) {
    $md5 = [Security.Cryptography.MD5]::Create()
    return ([guid]::new($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes("spaarke-system-alert-ui/$Seed")))).ToString()
}
function Format-Xml([string]$Text) { return [System.Security.SecurityElement]::Escape($Text) }
function ConvertTo-XmlDoc([string]$Xml) {
    $doc = [System.Xml.XmlDocument]::new()
    $doc.PreserveWhitespace = $true
    $doc.XmlResolver = $null
    $doc.LoadXml($Xml)
    return $doc
}

# ── Views ────────────────────────────────────────────────────────────────────────────────────────────────────────
function Get-SpecColumns([hashtable]$Spec) { if ($Spec.Columns) { return $Spec.Columns } return $ViewColumns }
function New-ViewXml([hashtable]$Spec, [int]$ObjectTypeCode) {
    $rawOrder = if (@($Spec.Order | Where-Object { $_.Column -eq 'sprk_severity' }).Count -gt 0) { ' useraworderby="true"' } else { '' }
    $fetch = "<fetch version=`"1.0`" mapping=`"logical`"$rawOrder><entity name=`"$Table`"><attribute name=`"$PrimaryKey`" />"
    $columns = Get-SpecColumns $Spec
    foreach ($c in $columns.Keys) { $fetch += "<attribute name=`"$c`" />" }
    foreach ($o in $Spec.Order) { $fetch += "<order attribute=`"$($o.Column)`" descending=`"$("$($o.Descending)".ToLowerInvariant())`" />" }
    if (@($Spec.Statuses).Count -gt 0) {
        $fetch += '<filter type="and"><condition attribute="sprk_alertstatus" operator="in">' +
        ((@($Spec.Statuses) | ForEach-Object { "<value>$_</value>" }) -join '') + '</condition>'
        if ($Spec.KeyRule) { $fetch += "<condition attribute=`"sprk_key`" operator=`"$($Spec.KeyRule.Operator)`" value=`"$($Spec.KeyRule.Value)`" />" }
        $fetch += '</filter>'
    }
    $fetch += '</entity></fetch>'
    $cells = ($columns.Keys | ForEach-Object { "<cell name=`"$_`" width=`"$($columns[$_])`" />" }) -join ''
    $layout = "<grid name=`"resultset`" object=`"$ObjectTypeCode`" jump=`"sprk_name`" select=`"1`" icon=`"1`" preview=`"1`">" +
    "<row name=`"result`" id=`"$PrimaryKey`">$cells</row></grid>"
    return @{ Fetch = $fetch; Layout = $layout }
}

# What differs between a view row and its specification, one line each; nothing when equal. Compared by meaning, not by text:
# Dataverse adds attributes of its own when it saves a view.
function Get-ViewProblems([hashtable]$Spec, $View) {
    if ("$($View.name)" -cne $Spec.Name) { "the name is '$($View.name)', expected '$($Spec.Name)'" }
    if ([int]$View.statecode -ne 0) { 'the view is deactivated' }
    if ([bool]$View.isdefault -ne $Spec.IsDefault) { if ($Spec.IsDefault) { 'it is not the default view' } else { 'it is the default view' } }
    $fetch = ConvertTo-XmlDoc "$($View.fetchxml)"
    $have = @($fetch.SelectNodes('//order') | ForEach-Object { "$($_.GetAttribute('attribute')) $(if ($_.GetAttribute('descending') -eq 'true') { 'descending' } else { 'ascending' })" })
    $want = @($Spec.Order | ForEach-Object { "$($_.Column) $(if ($_.Descending) { 'descending' } else { 'ascending' })" })
    if (($have -join ', ') -ne ($want -join ', ')) { "the sort order is [$($have -join ', ')], expected [$($want -join ', ')]" }
    if (@($Spec.Order | Where-Object { $_.Column -eq 'sprk_severity' }).Count -gt 0 -and $fetch.DocumentElement.GetAttribute('useraworderby') -notin @('true', '1')) {
        'the sort order is by the severity label, not its value (useraworderby is missing)'
    }
    $conditions = @($fetch.SelectNodes('//condition'))
    $links = @($fetch.SelectNodes('//link-entity'))
    if (@($Spec.Statuses).Count -eq 0) {
        if ($conditions.Count -gt 0 -or $links.Count -gt 0) { 'the view filters rows; it must show every row' }
    }
    else {
        $status = @($conditions | Where-Object { $_.GetAttribute('attribute') -eq 'sprk_alertstatus' })
        $keys = @($conditions | Where-Object { $_.GetAttribute('attribute') -eq 'sprk_key' })
        $orFilters = @($fetch.SelectNodes('//filter') | Where-Object { $_.GetAttribute('type') -eq 'or' })
        $keyOk = if ($Spec.KeyRule) { $keys.Count -eq 1 -and $keys[0].GetAttribute('operator') -eq $Spec.KeyRule.Operator -and $keys[0].GetAttribute('value') -eq $Spec.KeyRule.Value } else { $keys.Count -eq 0 }
        $filterOk = $links.Count -eq 0 -and $orFilters.Count -eq 0 -and $keyOk -and $status.Count -eq 1 -and $conditions.Count -eq ($status.Count + $keys.Count) -and
        $status[0].GetAttribute('operator') -eq 'in' -and
        ((@($status[0].SelectNodes('value') | ForEach-Object { $_.InnerText.Trim() } | Sort-Object) -join ',') -eq ((@($Spec.Statuses) | Sort-Object) -join ','))
        if (-not $filterOk) { "the filter is not 'Alert Status is Open or Acknowledged'$(if ($Spec.KeyRule) { " and 'Key $($Spec.KeyRule.Operator) $($Spec.KeyRule.Value)'" }) alone" }
    }
    $cells = @((ConvertTo-XmlDoc "$($View.layoutxml)").SelectNodes('//cell') | Where-Object { $_.GetAttribute('ishidden') -ne '1' } | ForEach-Object { $_.GetAttribute('name') })
    $columns = Get-SpecColumns $Spec
    if (($cells -join ', ') -ne (@($columns.Keys) -join ', ')) { "the columns are [$($cells -join ', ')], expected [$(@($columns.Keys) -join ', ')]" }
    $selected = @($fetch.SelectNodes('//entity/attribute') | ForEach-Object { $_.GetAttribute('name') })
    $unread = @($columns.Keys | Where-Object { $selected -notcontains $_ })
    if ($unread.Count -gt 0) { "the query does not read the column(s) $($unread -join ', ')" }
    if ($Spec.FixedId -and "$($View.savedqueryid)" -ne (New-StableGuid "view/$($Spec.Key)")) { "its id is $($View.savedqueryid), expected $(New-StableGuid "view/$($Spec.Key)"), which the link of the alert opens" }
}

# ── Form ─────────────────────────────────────────────────────────────────────────────────────────────────────────
function New-FormXml {
    $sections = ''
    foreach ($s in $FormSections) {
        $rows = ''
        foreach ($f in $s.Fields) {
            $disabled = if ($EditableFields -contains $f) { '' } else { ' disabled="true"' }
            # A cell that spans rows is followed by that many empty rows less one.
            $height = if ($FormFields[$f].Class -eq 'Memo') { 4 } else { 1 }
            $rows += "<row><cell id=`"{$(New-StableGuid "cell/$f")}`" showlabel=`"true`" rowspan=`"$height`"><labels><label description=`"$(Format-Xml $FormFields[$f].Label)`" languagecode=`"1033`" /></labels>" +
            "<control id=`"$f`" classid=`"$($ClassId[$FormFields[$f].Class])`" datafieldname=`"$f`"$disabled /></cell></row>" + ('<row />' * ($height - 1))
        }
        if (@($s.Fields).Count -eq 0) {
            # An empty section is not drawn; a spacer keeps the section, and so its label, on the form.
            $rows = "<row><cell id=`"{$(New-StableGuid "cell/$($s.Name)")}`" userspacer=`"true`" showlabel=`"false`"><labels><label description=`"`" languagecode=`"1033`" /></labels></cell></row>"
        }
        $sections += "<section name=`"$($s.Name)`" id=`"{$(New-StableGuid "section/$($s.Name)")}`" IsUserDefined=`"1`" showlabel=`"true`" showbar=`"false`" layout=`"varwidth`" celllabelalignment=`"Left`" celllabelposition=`"Top`" columns=`"1`" labelwidth=`"115`">" +
        "<labels><label description=`"$(Format-Xml $s.Title)`" languagecode=`"1033`" /></labels><rows>$rows</rows></section>"
    }
    return "<form shownavigationbar=`"true`"><tabs><tab name=`"tab_general`" id=`"{$(New-StableGuid 'tab/general')}`" IsUserDefined=`"1`" verticallayout=`"true`" expanded=`"true`" showlabel=`"false`">" +
    "<labels><label description=`"General`" languagecode=`"1033`" /></labels><columns><column width=`"100%`"><sections>$sections</sections></column></columns></tab></tabs></form>"
}

# What is wrong with a main form of the table (header and footer included), one line each; nothing when it passes.
function Get-FormProblems([string]$FormXml) {
    $doc = ConvertTo-XmlDoc $FormXml
    foreach ($control in @($doc.SelectNodes('//control[@datafieldname]'))) {
        $field = $control.GetAttribute('datafieldname').ToLowerInvariant()
        $disabled = $control.GetAttribute('disabled') -eq 'true'
        if ($EditableFields -notcontains $field -and -not $disabled) { "the field $field can be edited; only $($EditableFields -join ', ') may be" }
        if ($EditableFields -contains $field -and $disabled) { "the field $field is read-only; it must be editable" }
    }
    foreach ($field in $FormFields.Keys) {
        $controls = @($doc.SelectNodes("/form/tabs//control[@datafieldname='$field']"))
        if ($controls.Count -eq 0) { "the field $field is not on the form"; continue }
        if (@($controls | Where-Object { -not $_.SelectSingleNode("ancestor-or-self::*[@visible='false']") }).Count -eq 0) { "the field $field is hidden" }
    }
    $link = $doc.SelectSingleNode("/form/tabs//control[@datafieldname='sprk_link']")
    if ($link -and $link.GetAttribute('classid') -ne $ClassId.Url) { 'the link cannot be clicked' }
    $affected = @($doc.SelectNodes("/form/tabs//cell[control[@datafieldname='sprk_affected']]"))
    if ($affected.Count -gt 0) {
        $without = @($affected | Where-Object { $label = $_.SelectSingleNode('labels/label'); -not $label -or -not $label.GetAttribute('description').Contains($AffectedText) -or $_.GetAttribute('showlabel') -eq 'false' })
        if ($without.Count -gt 0) { "the label of the affected field does not say '$AffectedText'" }
    }
    $note = $doc.SelectSingleNode("/form/tabs//control[@datafieldname='sprk_note']")
    if ($note) {
        $section = $note.SelectSingleNode('ancestor::section[1]')
        $last = @($section.SelectNodes('.//control'))[-1]
        $next = $section.SelectSingleNode('following-sibling::section[1]')
        $label = if ($next) { $next.SelectSingleNode('labels/label') } else { $null }
        $under = $last.GetAttribute('datafieldname') -eq 'sprk_note' -and $label -and $label.GetAttribute('description') -ceq $NoteText -and
        $next.GetAttribute('showlabel') -ne 'false' -and $next.GetAttribute('visible') -ne 'false'
        if (-not $under) { "the text '$NoteText' does not stand under the note" }
    }
}

# ── Menu (site map) ──────────────────────────────────────────────────────────────────────────────────────────────
function New-SubAreaXml {
    return "<SubArea Id=`"$SubAreaId`" Icon=`"/_imgs/imagestrips/transparent_spacer.gif`" Entity=`"$Table`" " +
    'Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" AvailableOffline="true" PassParams="false" Sku="All,OnPremise,Live,SPLA">' +
    "<Titles><Title LCID=`"1033`" Title=`"$EntryTitle`" /></Titles><Privilege Entity=`"$Table`" Privilege=`"Read`" /></SubArea>"
}

# Every sub area that stands for the table or uses this script's id.
function Get-AlertSubAreas([System.Xml.XmlDocument]$Doc) {
    return @($Doc.SelectNodes('//SubArea') | Where-Object {
            $_.GetAttribute('Id') -eq $SubAreaId -or $_.GetAttribute('Entity') -eq $Table -or $_.GetAttribute('Url') -match "[?&]etn=$Table(&|$)"
        })
}

# The site map text without this script's entry, byte for byte otherwise.
function Remove-AlertEntry([string]$Xml) {
    return [regex]::Replace($Xml, "(?s)<SubArea\b(?=[^>]*?\sId=`"$SubAreaId`")[^>]*?(?:/>|>.*?</SubArea>)", '')
}

function Test-SameText([string]$Left, [string]$Right) { return [string]::Equals($Left, $Right, [StringComparison]::Ordinal) }

# Proof that $After is $Before plus the new entry in the group, and nothing else.
function Get-SiteMapChangeProblems([string]$Before, [string]$After) {
    if (-not (Test-SameText (Remove-AlertEntry $After) $Before)) { 'the site map text outside the new entry differs' }
    $beforeDoc = ConvertTo-XmlDoc $Before
    $afterDoc = ConvertTo-XmlDoc $After
    $old = @($beforeDoc.SelectNodes('//SubArea') | ForEach-Object { $_.OuterXml })
    $kept = @($afterDoc.SelectNodes('//SubArea') | Where-Object { $_.GetAttribute('Id') -ne $SubAreaId } | ForEach-Object { $_.OuterXml })
    if (-not (Test-SameText ($old -join "`n") ($kept -join "`n"))) { 'a menu entry other than the new one would change' }
    $new = @($afterDoc.SelectNodes("//SubArea[@Id='$SubAreaId']"))
    if ($new.Count -ne 1 -or $new[0].ParentNode.GetAttribute('Id') -ne $MenuGroupId) { "the new entry is not once in $MenuGroupId" }
}

# What is wrong with the menu entry of a site map, one line each; nothing when it passes.
function Get-MenuProblems([string]$Xml) {
    $entries = @(Get-AlertSubAreas (ConvertTo-XmlDoc $Xml))
    if ($entries.Count -eq 0) { "the menu has no '$EntryTitle' entry"; return }
    if ($entries.Count -gt 1) { "the menu has $($entries.Count) entries for $Table, expected one"; return }
    $entry = $entries[0]
    if ($entry.ParentNode.GetAttribute('Id') -ne $MenuGroupId) { "the entry is in group '$($entry.ParentNode.GetAttribute('Id'))', expected $MenuGroupId" }
    if ($entry.GetAttribute('Entity') -ne $Table) { "the entry does not open the table $Table" }
    $title = $entry.SelectSingleNode("Titles/Title[@LCID='1033']")
    if (-not $title -or $title.GetAttribute('Title') -cne $EntryTitle) { "the entry is not titled '$EntryTitle'" }
}

# The site map with the entry. Unchanged when the entry is already right; stops when anything else would have to change.
function Add-AlertEntry([string]$Xml) {
    $doc = ConvertTo-XmlDoc $Xml
    $groups = @($doc.SelectNodes("//Group[@Id='$MenuGroupId']"))
    if ($groups.Count -ne 1) { Stop-Refused "the site map has $($groups.Count) groups with id $MenuGroupId, expected one." }
    if (@(Get-AlertSubAreas $doc).Count -gt 0) {
        $problems = @(Get-MenuProblems $Xml)
        if ($problems.Count -eq 0) { return $Xml }
        Stop-Refused "the site map already has an entry for $Table that differs ($($problems -join '; ')). The script does not change an existing entry: correct it in the app designer, then run again."
    }
    $open = [regex]::Matches($Xml, "<Group\b[^>]*?\sId=`"$MenuGroupId`"[^>]*>")
    if ($open.Count -ne 1 -or $open[0].Value.EndsWith('/>')) { Stop-Refused "the opening tag of $MenuGroupId could not be located in the site map text." }
    $close = $Xml.IndexOf('</Group>', $open[0].Index + $open[0].Length, [StringComparison]::Ordinal)
    if ($close -lt 0) { Stop-Refused "the closing tag of $MenuGroupId could not be located in the site map text." }
    $merged = $Xml.Insert($close, (New-SubAreaXml))
    $problems = @(Get-SiteMapChangeProblems $Xml $merged)
    if ($problems.Count -gt 0) { Stop-Refused "the menu change would alter more than the new entry: $($problems -join '; ')." }
    return $merged
}

# ── Dataverse reads ──────────────────────────────────────────────────────────────────────────────────────────────
function Invoke-Dv {
    param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$Extra = @{})
    if ($Method -ne 'GET' -and -not $Apply) { throw "Internal check failed: $Method $Path without -Apply." }
    $headers = @{} + $ctx.Headers
    foreach ($k in $Extra.Keys) { $headers[$k] = $Extra[$k] }
    $request = @{ Method = $Method; Headers = $headers; Uri = "$($ctx.Api)/$Path" }
    if ($null -ne $Body) {
        $request.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 20 -Compress))
        $request.ContentType = 'application/json; charset=utf-8'
    }
    try { return Invoke-RestMethod @request }
    catch {
        $message = $_.Exception.Message
        if ($_.ErrorDetails.Message) { $message = "$message :: $($_.ErrorDetails.Message)" }
        throw "Dataverse $Method $Path failed: $message"
    }
}

# A plain read returns the published copy; RetrieveUnpublishedMultiple returns the saved one. Both are needed: users see the
# first, a write and a publish act on the second.
function Get-Published([string]$Set, [string]$Query) { return @((Invoke-Dv "${Set}?$Query").value | Where-Object { $_ }) }
function Get-Saved([string]$Set, [string]$Query) { return @((Invoke-Dv "$Set/Microsoft.Dynamics.CRM.RetrieveUnpublishedMultiple()?$Query").value | Where-Object { $_ }) }

$ViewQuery = "`$select=savedqueryid,name,fetchxml,layoutxml,isdefault,statecode&`$filter=returnedtypecode eq '$Table' and querytype eq 0"
$FormQuery = "`$select=formid,name,formxml&`$filter=objecttypecode eq '$Table' and type eq 2"

function Get-TableInfo {
    return @((Invoke-Dv "EntityDefinitions?`$select=LogicalName,MetadataId,ObjectTypeCode&`$filter=LogicalName eq '$Table'").value | Where-Object { $_ }) | Select-Object -First 1
}

function Get-MissingColumns {
    $have = @((Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Attributes?`$select=LogicalName").value | ForEach-Object { $_.LogicalName })
    return @($FormFields.Keys | Where-Object { $have -notcontains $_ })
}

# The form's link control needs a column with the format URL, which the schema script sets.
function Get-LinkFormatProblem {
    $format = (Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='sprk_link')/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=FormatName").FormatName.Value
    if ($format -ne 'Url') { "the format of $Table.sprk_link is '$format', expected Url. Run scripts/Set-SystemAlertSchema.ps1 -Apply first." }
}

function Get-SiteMapLayers([string]$SiteMapId) {
    $query = "`$select=sitemapid,sitemapxml&`$filter=sitemapid eq $SiteMapId"
    $published = @(Get-Published 'sitemaps' $query)
    if ($published.Count -ne 1) { throw "Site map $SiteMapId could not be read." }
    $saved = @(Get-Saved 'sitemaps' $query)
    $savedXml = if ($saved.Count -eq 1) { "$($saved[0].sitemapxml)" } else { "$($published[0].sitemapxml)" }
    return @{ Published = "$($published[0].sitemapxml)"; Saved = $savedXml }
}

# An unpublished change on the site map that is not this script's entry would go live with our publish.
function Assert-NoForeignMenuChange($Layers) {
    if (-not (Test-SameText (Remove-AlertEntry $Layers.Published) (Remove-AlertEntry $Layers.Saved))) {
        Stop-Refused "the site map of $AppUniqueName has an unpublished change that this script did not make; publishing would make it live. Publish or discard it, then run again."
    }
}

function Test-TableInApp([string]$AppId, [string]$TableId) {
    $components = @((Invoke-Dv "RetrieveAppComponents(AppModuleId=$AppId)").value | Where-Object { $_.componenttype -eq 1 })
    return @($components | Where-Object { "$($_.objectid)" -eq $TableId }).Count -gt 0
}

# The view a specification stands for: the one with its name (the view Dataverse generates with the table is named
# "Active System Alerts", which matches the first), else the one this script created.
function Find-View([hashtable]$Spec, [object[]]$Rows) {
    $named = @($Rows | Where-Object { "$($_.name)" -eq $Spec.Name })
    if ($named.Count -gt 1) { Stop-Refused "$($named.Count) public views of $Table are named '$($Spec.Name)'." }
    $own = New-StableGuid "view/$($Spec.Key)"
    if ($named.Count -eq 1) {
        if ($Spec.FixedId -and "$($named[0].savedqueryid)" -ne $own) { Stop-Refused "another view of $Table is named '$($Spec.Name)' ($($named[0].savedqueryid)); the link of the alert needs $own." }
        return $named[0]
    }
    return @($Rows | Where-Object { "$($_.savedqueryid)" -eq $own }) | Select-Object -First 1
}

# ── Output ───────────────────────────────────────────────────────────────────────────────────────────────────────
$script:Problems = [System.Collections.Generic.List[string]]::new()
$script:Changed = [System.Collections.Generic.List[string]]::new()
function Write-Step([string]$Text) { Write-Host "`n== $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host "  OK       $Text" -ForegroundColor Green }
function Write-Would([string]$Text) { Write-Host "  WOULD    $Text" -ForegroundColor Yellow }
function Write-Did([string]$Text) { Write-Host "  CHANGED  $Text" -ForegroundColor Magenta; $script:Changed.Add($Text) }
function Write-Warn([string]$Text) { Write-Host "  WARN     $Text" -ForegroundColor DarkYellow }
function Add-Problem([string]$Text) { Write-Host "  FAIL     $Text" -ForegroundColor Red; $script:Problems.Add($Text) }

# ── Checks (-Verify, and the read-back after -Apply) ─────────────────────────────────────────────────────────────
function Invoke-Checks($TableInfo, $App, [string]$SiteMapId, [string]$SolutionId) {
    Write-Step "Views of $Table (published)"
    $published = @(Get-Published 'savedqueries' $ViewQuery)
    $components = @()
    foreach ($spec in $Views) {
        $view = @($published | Where-Object { "$($_.name)" -eq $spec.Name })
        if ($view.Count -ne 1) { Add-Problem "view '$($spec.Name)': found $($view.Count), expected one"; continue }
        $components += @{ Name = "view '$($spec.Name)'"; Id = $view[0].savedqueryid; Table = $TableInfo.MetadataId }
        $problems = @(Get-ViewProblems $spec $view[0])
        foreach ($p in $problems) { Add-Problem "view '$($spec.Name)': $p" }
        if ($problems.Count -eq 0) { Write-Ok "view '$($spec.Name)': filter, sort order and columns" }
        try { Invoke-Dv "${EntitySet}?savedQuery=$($view[0].savedqueryid)" | Out-Null; Write-Ok "view '$($spec.Name)' runs" }
        catch { Add-Problem "view '$($spec.Name)' does not run: $($_.Exception.Message)" }
    }

    Write-Step "Main form of $Table (published)"
    $forms = @(Get-Published 'systemforms' $FormQuery)
    if ($forms.Count -ne 1) { Add-Problem "$Table has $($forms.Count) main forms, expected one" }
    foreach ($form in $forms) {
        $components += @{ Name = "form '$($form.name)'"; Id = $form.formid; Table = $TableInfo.MetadataId }
        $problems = @(Get-FormProblems "$($form.formxml)")
        foreach ($p in $problems) { Add-Problem "form '$($form.name)': $p" }
        if ($problems.Count -eq 0) { Write-Ok "form '$($form.name)': only $($EditableFields -join ', ') can be edited; both texts are there" }
    }

    Write-Step "Menu and app $AppUniqueName"
    $layers = Get-SiteMapLayers $SiteMapId
    $problems = @(Get-MenuProblems $layers.Published)
    foreach ($p in $problems) { Add-Problem "published site map: $p" }
    if ($problems.Count -eq 0) { Write-Ok "'$EntryTitle' is in $MenuGroupId" }
    if (Test-TableInApp $App.appmoduleid $TableInfo.MetadataId) { Write-Ok "$Table is a component of the app" }
    else { Add-Problem "$Table is not a component of the app" }
    $pending = @(Get-AppPendingChanges -Context $ctx -AppId $App.appmoduleid)
    if ($pending.Count -gt 0) { Write-Warn "the app has unpublished changes ($($pending -join '; ')). If they come from an earlier run of this script, publish the app in the app designer." }

    Write-Step "Solution $SolutionUniqueName"
    $membership = Get-DvSolutionMembership -Api $ctx.Api -Headers $ctx.Headers -SolutionId $SolutionId
    $components += @{ Name = "table $Table"; Id = $TableInfo.MetadataId; Table = $null }
    $components += @{ Name = "site map $AppUniqueName"; Id = $SiteMapId; Table = $null }
    $components += @{ Name = "app $AppUniqueName"; Id = $App.appmoduleid; Table = $null }
    foreach ($c in $components) {
        if (Test-DvInSolution -Membership $membership -ComponentId $c.Id -TableMetadataId $c.Table) { Write-Ok "$($c.Name) is in the solution" }
        else { Add-Problem "$($c.Name) is not in $SolutionUniqueName" }
    }
}

function Exit-WithResult([string]$Passed) {
    Write-Host ''
    if ($script:Problems.Count -gt 0) {
        Write-Host "RESULT: FAIL ($($script:Problems.Count) problem(s))" -ForegroundColor Red
        exit 1
    }
    Write-Host "RESULT: $Passed" -ForegroundColor Green
    exit 0
}

# ── Run ──────────────────────────────────────────────────────────────────────────────────────────────────────────
try {
    $mode = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
    Write-Host "Deploy-SystemAlertUi  -  $mode" -ForegroundColor White
    Write-Host "Environment: $EnvironmentUrl   Table: $Table   App: $AppUniqueName   Solution: $SolutionUniqueName"
    $ctx = Get-DataverseApiContext -EnvironmentUrl $EnvironmentUrl

    Write-Step 'Preconditions'
    $tableInfo = Get-TableInfo
    if (-not $tableInfo) {
        $missing = "The table $Table does not exist in $EnvironmentUrl yet. Run scripts/Set-SystemAlertSchema.ps1 -Apply first."
        if ($Verify) { Add-Problem $missing; Exit-WithResult 'VERIFY PASS' }
        if ($Apply) { Stop-Refused $missing }
        Write-Warn $missing
        Write-Warn 'Views, form and app component are listed from the specification; they cannot be compared until the table exists.'
    }
    else {
        Write-Ok "table $Table (type code $($tableInfo.ObjectTypeCode))"
        $missingColumns = @(Get-MissingColumns)
        if ($missingColumns.Count -gt 0) {
            $text = "$Table lacks the column(s) $($missingColumns -join ', '). Run scripts/Set-SystemAlertSchema.ps1 -Apply."
            if ($Verify) { Add-Problem $text; Exit-WithResult 'VERIFY PASS' }
            Stop-Refused $text
        }
        Write-Ok "$($FormFields.Count) columns present"
        $linkProblem = Get-LinkFormatProblem
        if ($linkProblem) {
            if ($Verify) { Add-Problem $linkProblem } elseif ($Apply) { Stop-Refused $linkProblem } else { Write-Warn $linkProblem }
        }
    }
    $solution = @((Invoke-Dv "solutions?`$select=solutionid&`$filter=uniquename eq '$SolutionUniqueName'").value | Where-Object { $_ }) | Select-Object -First 1
    if (-not $solution) { throw "Solution $SolutionUniqueName not found." }
    $app = @((Invoke-Dv "appmodules?`$select=appmoduleid,name&`$filter=uniquename eq '$AppUniqueName'").value | Where-Object { $_ }) | Select-Object -First 1
    if (-not $app) { throw "App $AppUniqueName not found." }
    $siteMaps = @((Invoke-Dv "sitemaps?`$select=sitemapid&`$filter=sitemapnameunique eq '$AppUniqueName'").value | Where-Object { $_ })
    if ($siteMaps.Count -ne 1) { throw "Expected one site map $AppUniqueName, found $($siteMaps.Count)." }
    $siteMapId = "$($siteMaps[0].sitemapid)"
    Write-Ok "solution $SolutionUniqueName, app $($app.name), site map $siteMapId"

    if ($Verify) {
        Invoke-Checks $tableInfo $app $siteMapId $solution.solutionid
        Exit-WithResult 'VERIFY PASS'
    }

    # ---- Plan: everything that can stop the run is checked before the first write -------------------------------
    $viewPlan = @()
    $formPlan = $null
    $addToApp = $false
    Write-Step '1. Views'
    if ($tableInfo) {
        $savedViews = @(Get-Saved 'savedqueries' $ViewQuery)
        $publishedViews = @(Get-Published 'savedqueries' $ViewQuery)
        foreach ($spec in $Views) {
            $saved = Find-View $spec $savedViews
            if (-not $saved) { Write-Would "view '$($spec.Name)': create"; $viewPlan += @{ Spec = $spec; Saved = $null }; continue }
            $live = @($publishedViews | Where-Object { $_.savedqueryid -eq $saved.savedqueryid }) | Select-Object -First 1
            $why = @(Get-ViewProblems $spec $saved)
            if (-not $live) { $why += 'not published' } else { $why += @(Get-ViewProblems $spec $live) }
            if ($why.Count -eq 0) { Write-Ok "view '$($spec.Name)'"; continue }
            Write-Would "view '$($spec.Name)': update '$($saved.name)' ($(@($why | Select-Object -Unique) -join '; '))"
            $viewPlan += @{ Spec = $spec; Saved = $saved }
        }
    }
    else {
        foreach ($spec in $Views) {
            $order = @($spec.Order | ForEach-Object { "$($_.Column) $(if ($_.Descending) { 'descending' } else { 'ascending' })" }) -join ', then '
            $rows = if (@($spec.Statuses).Count -gt 0) { 'Open and Acknowledged' } else { 'every row' }
            if ($spec.KeyRule) { $rows += ", key $($spec.KeyRule.Operator) $($spec.KeyRule.Value)" }
            Write-Would "view '$($spec.Name)'$(if ($spec.IsDefault) { ' (default)' }): $rows; sort $order; columns $(@((Get-SpecColumns $spec).Keys) -join ', ')"
        }
    }

    Write-Step '2. Main form'
    if ($tableInfo) {
        $savedForms = @(Get-Saved 'systemforms' $FormQuery)
        if ($savedForms.Count -ne 1) { Stop-Refused "$Table has $($savedForms.Count) main forms, expected one; the script does not choose between forms." }
        $form = $savedForms[0]
        if ($form.name -notin @('Information', $FormName)) { Stop-Refused "the main form is named '$($form.name)', not 'Information' or '$FormName'; the script does not overwrite it." }
        $live = @(Get-Published 'systemforms' $FormQuery | Where-Object { $_.formid -eq $form.formid }) | Select-Object -First 1
        $why = @(Get-FormProblems "$($form.formxml)")
        if (-not $live) { $why += 'not published' } else { $why += @(Get-FormProblems "$($live.formxml)") }
        if ($why.Count -eq 0) { Write-Ok "form '$($form.name)'" }
        else {
            Write-Would "form '$($form.name)': rewrite as '$FormName' ($(@($why | Select-Object -Unique) -join '; '))"
            $formPlan = $form
        }
    }
    else { Write-Would "main form '$FormName': editable $($EditableFields -join ', '); read-only the other $($FormFields.Count - $EditableFields.Count) fields; '$NoteText' under the note; affected labelled '$($FormFields['sprk_affected'].Label)'" }

    Write-Step "3. App $AppUniqueName"
    if ($tableInfo -and (Test-TableInApp $app.appmoduleid $tableInfo.MetadataId)) { Write-Ok "$Table is a component of the app" }
    else {
        $addToApp = $true
        Write-Would "add $Table to the app"
        $pending = @(Get-AppPendingChanges -Context $ctx -AppId $app.appmoduleid)
        if ($pending.Count -gt 0) { Stop-Refused "the app has unpublished changes ($($pending -join '; ')); publishing it would make them live. Publish or discard them, then run again." }
    }

    Write-Step "4. Menu (group $MenuGroupId)"
    $layers = Get-SiteMapLayers $siteMapId
    Assert-NoForeignMenuChange $layers
    $merged = Add-AlertEntry $layers.Saved
    $writeMenu = -not (Test-SameText $merged $layers.Saved)
    $publishMenu = $writeMenu -or @(Get-MenuProblems $layers.Published).Count -gt 0
    $others = @((ConvertTo-XmlDoc $layers.Saved).SelectNodes('//SubArea') | Where-Object { $_.GetAttribute('Id') -ne $SubAreaId }).Count
    if ($writeMenu) {
        Write-Would "add to ${MenuGroupId}: $(New-SubAreaXml)"
        Write-Ok "compared before and after: without the new entry the site map is byte for byte the same ($others other entries)"
    }
    elseif ($publishMenu) { Write-Would "publish the site map: '$EntryTitle' is saved but not live" }
    else { Write-Ok "'$EntryTitle' is in $MenuGroupId" }

    if ($tableInfo -and ($viewPlan.Count -gt 0 -or $formPlan)) {
        # The views and the form this run rewrites are not left out: a change someone saved on them would be overwritten.
        $collateral = @(Get-EntityPublishCollateral -Context $ctx -Entity $Table)
        if ($collateral.Count -gt 0) { Stop-Refused "$Table has unpublished changes ($($collateral -join '; ')); this run would overwrite or publish them. They can be someone's work, or an earlier run of this script that stopped before publishing. Publish or discard them, then run again." }
    }

    if (-not $Apply) {
        Write-Host "`nRESULT: DRY RUN (nothing written)." -ForegroundColor Green
        exit 0
    }

    # ---- Apply --------------------------------------------------------------------------------------------------
    if ($viewPlan.Count -gt 0 -or $formPlan -or $addToApp -or $writeMenu) {
        $backup = Join-Path $BackupPath "systemalert-ui-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
        New-Item -ItemType Directory -Force -Path $backup | Out-Null
        [IO.File]::WriteAllText((Join-Path $backup 'sitemap-saved.xml'), $layers.Saved)
        [IO.File]::WriteAllText((Join-Path $backup 'sitemap-published.xml'), $layers.Published)
        if ($formPlan) { [IO.File]::WriteAllText((Join-Path $backup "form-$($formPlan.formid).xml"), "$($formPlan.formxml)") }
        foreach ($v in @($viewPlan | Where-Object { $_.Saved })) {
            [IO.File]::WriteAllText((Join-Path $backup "view-$($v.Saved.savedqueryid).json"), ($v.Saved | ConvertTo-Json -Depth 5))
        }
        Write-Host "`nSaved the current site map, form and views to $backup"
    }

    Write-Step 'Writing'
    $membership = Get-DvSolutionMembership -Api $ctx.Api -Headers $ctx.Headers -SolutionId $solution.solutionid
    $written = @()
    foreach ($item in $viewPlan) {
        $spec = $item.Spec
        $xml = New-ViewXml $spec $tableInfo.ObjectTypeCode
        $body = @{ name = $spec.Name; description = $spec.Desc; fetchxml = $xml.Fetch; layoutxml = $xml.Layout; isdefault = $spec.IsDefault }
        if ($item.Saved) {
            $id = "$($item.Saved.savedqueryid)"
            Invoke-Dv "savedqueries($id)" -Method PATCH -Body $body | Out-Null
            Write-Did "view '$($spec.Name)' updated ($id)"
            if (-not (Test-DvInSolution -Membership $membership -ComponentId $id -TableMetadataId $tableInfo.MetadataId)) {
                Invoke-Dv 'AddSolutionComponent' -Method POST -Body @{ ComponentId = $id; ComponentType = 26; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
                Write-Did "view '$($spec.Name)' added to $SolutionUniqueName"
            }
        }
        else {
            $id = New-StableGuid "view/$($spec.Key)"
            $body.savedqueryid = $id; $body.returnedtypecode = $Table; $body.querytype = 0; $body.isquickfindquery = $false
            Invoke-Dv 'savedqueries' -Method POST -Body $body -Extra @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
            Write-Did "view '$($spec.Name)' created ($id)"
        }
        $written += $id
    }
    if ($formPlan) {
        Invoke-Dv "systemforms($($formPlan.formid))" -Method PATCH -Body @{ name = $FormName; description = 'System alert: an administrator edits the status, handled by and the note (admin-monitoring-list-r1).'; formxml = (New-FormXml) } | Out-Null
        Write-Did "form '$FormName' written ($($formPlan.formid))"
        $written += $formPlan.formid
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $formPlan.formid -TableMetadataId $tableInfo.MetadataId)) {
            Invoke-Dv 'AddSolutionComponent' -Method POST -Body @{ ComponentId = $formPlan.formid; ComponentType = 60; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
            Write-Did "form '$FormName' added to $SolutionUniqueName"
        }
    }
    $appChanged = $false
    if ($addToApp) {
        Invoke-Dv 'AddAppComponents' -Method POST -Body @{ AppId = $app.appmoduleid; Components = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.entity'; entityid = $tableInfo.MetadataId }) } | Out-Null
        # AddAppComponents can answer 204 and add nothing (seen on the dev environment): read back before claiming it.
        if (Test-TableInApp $app.appmoduleid $tableInfo.MetadataId) { Write-Did "$Table added to the app"; $appChanged = $true }
        else { Add-Problem "AddAppComponents accepted $Table but the app does not list it: add the table in the app designer, publish the app, then run -Verify" }
    }
    if ($writeMenu) {
        # Read again right before the write, so an edit made meanwhile is kept and compared against.
        $layers = Get-SiteMapLayers $siteMapId
        Assert-NoForeignMenuChange $layers
        $before = $layers.Saved
        $merged = Add-AlertEntry $before
        if (-not (Test-SameText $merged $before)) {
            $beforeFile = Join-Path $backup 'sitemap-before-write.xml'
            [IO.File]::WriteAllText($beforeFile, $before)
            Invoke-Dv "sitemaps($siteMapId)" -Method PATCH -Body @{ sitemapxml = $merged } | Out-Null
            Write-Did "site map: '$EntryTitle' added to $MenuGroupId"
            $readBack = (Get-SiteMapLayers $siteMapId).Saved
            if (Test-SameText (Remove-AlertEntry $readBack) $before) { Write-Ok 'read back: every other byte of the site map is unchanged' }
            else {
                Add-Problem "the saved site map differs from the copy before the write in more than the new entry. It was not published. The earlier copy is $beforeFile"
                $publishMenu = $false
            }
        }
    }

    Write-Step 'Scoped publish'
    $publish = @{}
    if ($written.Count -gt 0) { $publish.Entities = @($Table) }
    if ($publishMenu) { $publish.SiteMaps = @($siteMapId) }
    if ($appChanged) { $publish.AppModules = @("$($app.appmoduleid)") }
    if ($publish.Count -gt 0) {
        $parameterXml = New-PublishParameterXml @publish
        Write-Host "  $parameterXml"
        Invoke-PublishXml -Context $ctx -ParameterXml $parameterXml
        Write-Did 'published'
    }
    else { Write-Ok 'nothing to publish' }

    # Published views, form and site map can read back as before for some minutes (seen on dev), so the read-back is repeated
    # before it counts as a failure. Problems of the writing itself stay.
    $writeProblems = @($script:Problems)
    for ($try = 1; ; $try++) {
        $script:Problems.Clear()
        foreach ($p in $writeProblems) { $script:Problems.Add($p) }
        Invoke-Checks $tableInfo $app $siteMapId $solution.solutionid
        if ($publish.Count -eq 0 -or $script:Problems.Count -eq $writeProblems.Count -or $try -ge 6) { break }
        Write-Host "`nThe read-back differs; publishing can still be running. Reading again in 60 seconds ($try of 5)." -ForegroundColor DarkYellow
        Start-Sleep -Seconds 60
    }
    Exit-WithResult "APPLIED ($($script:Changed.Count) change(s)); read-back clean."
}
catch [RefusedException] {
    Write-Host "STOPPED: $($_.Exception.Message)" -ForegroundColor Red
    if ($script:Changed.Count -eq 0) { Write-Host 'Nothing was written.' -ForegroundColor Red }
    else { Write-Host "Written before the stop (not published): $($script:Changed -join '; ')" -ForegroundColor Red }
    exit 2
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
