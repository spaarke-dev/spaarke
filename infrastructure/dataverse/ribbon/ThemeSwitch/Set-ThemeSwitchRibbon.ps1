<#
.SYNOPSIS
    The Light/Dark Theme switch on every listed table's own command bars, from ONE definition - dry run (default), -Apply,
    -Verify.

.DESCRIPTION
    spaarke-mda-darkmode-theme-r3 task 040 (FR-18). Spike B showed that a template-location action in the application ribbon
    never reaches the app, so the switch is merged into each table's own entity ribbon. It sits last on each bar: in
    Mscrm.HomepageGrid.<table>.MainTab.ExportData and Mscrm.Form.<table>.MainTab.ExportData at Sequence 1000, after Word
    Templates and Reports (owner decision 11, 2026-12-06; before that it was in the MainTab.Actions groups at 900).

      theme-switch.template.xml      the one definition ({table} placeholder)
      theme-switch.tables.json       the tables that get it (adding a table is one line)
      command-bar-standard.json      per-table command-bar changes (add / hide / unhide / set / move / group / remove), merged in the SAME
                                     pass so each table is imported once (content: task 044; schema: command-bar-standard.schema.json);
                                     add rows (buttons that exist only in a checked-in source fragment) are applied first, so the
                                     table's other rows can re-icon or group the buttons they deploy

      DRY RUN (default; writes nothing, exit 0 = pass): validates the template, the table list and the command-bar standard
        (changes that touch another project's control without a recorded agreement are listed as SKIPPED); git-greps the
        checked-in ribbon sources for leftover sprk.ThemeMenu.* nodes (the SpaarkeMaster exports are re-exported by task 041
        and are only listed). With -EnvironmentUrl it also reads each listed table's effective ribbon (RetrieveEntityRibbon,
        read-only) and lists the theme nodes found.

      -Apply (LIVE WRITE - the main session runs it, after the owner's go): records every listed table's and the application
        ribbon's live command list (before.json); exports the application ribbon solution and the source solution(s) FRESH
        (never a checked-in copy: those lag the environment, and an unmanaged ribbon import REPLACES a table's whole ribbon
        customisation); builds a ribbon-only package holding the listed tables' exported RibbonDiffs; refuses, writing
        nothing, when a listed table is in none of the exports or an export lacks, or holds a different version of, anything
        the environment holds (../Test-RibbonExportCurrent.ps1; for the application ribbon, a sprk.* command the live ribbon
        has); per table removes every node whose Id starts with sprk.ThemeMenu. / sprk.Global.ThemeMenu. / sprk.ThemeSwitch.
        and nothing else, adds the expanded template and that table's command-bar changes; removes the sprk.Global.ThemeMenu.*
        action from the application ribbon (it never rendered: its location is absent) and keeps every other global action;
        packs and imports each package with scripts/Import-SolutionScoped.ps1 (publishes only that solution's components,
        D-83); then runs -Verify with the same bounded retry as Set-CreatePrivilegeRibbon.ps1.

      -Verify (read-only; exit 0 = PASS): FAILS on a per-entity sprk.ThemeMenu.* node, a theme switch on a SubGrid bar, two
        switches on one bar, a missing switch on the HomepageGrid or Form bar of a listed table, a switch whose command or
        enable rule is not wired, a command-bar standard gap on a listed table, a theme node left in the application ribbon,
        or (with -BeforeList) a command present before the import that is gone.

    Never run -Apply at the same time as Set-AccessRibbon.ps1, Set-CreatePrivilegeRibbon.ps1 or
    scripts/Deploy-SecureChildNewCommands.ps1: each one exports, merges and re-imports the whole ribbon of a table, so two
    interleaved runs lose one run's change (unified-access-control-r2 owns entity-ribbon sequencing). Never import a ribbon
    through SpaarkeCore.

.PARAMETER EnvironmentUrl
    The Dataverse org URL (https://<org>.crm.dynamics.com). Required for -Apply and -Verify (unless -LiveRibbonDir).

.PARAMETER Solutions
    -Apply: the unmanaged solution(s) whose export supplies each listed table's current ribbon (every listed table must be
    in one of them). Default: sourceSolutions of theme-switch.tables.json. Never SpaarkeCore.

.PARAMETER ApplicationSolution
    -Apply: the solution holding only the application ribbon. Default ApplicationRibbon.

.PARAMETER RibbonSolution
    -Apply: the ribbon-only solution the script generates from the listed tables and imports. Default
    SpaarkeThemeSwitchRibbons (created by the first -Apply; each later run regenerates it from the table list).

.PARAMETER BeforeList
    -Verify only: the before.json -Apply wrote.

.PARAMETER WorkDir
    Where the exports, the package and before.json go. Default: a new folder under the temp directory.

.PARAMETER LiveRibbonDir
    Offline fixtures: a folder with <table>.xml (an effective ribbon) per table and _application.xml. -Verify and the dry
    run read these instead of the environment. Used by the tests. Never with -Apply (the script throws: the export and the
    import would hit the environment while the checks read the fixtures).

.PARAMETER AllowPendingCollateral
    -Apply: passed to scripts/Import-SolutionScoped.ps1 -AllowPendingCollateral (D-103: publishing would also publish someone
    else's pending, unpublished changes). Off by default: the import stops and lists them.

.EXAMPLE
    pwsh ./Set-ThemeSwitchRibbon.ps1                                                       # dry run, sources only
    pwsh ./Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # + live read
    pwsh ./Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply
    pwsh ./Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify -BeforeList <WorkDir>/before.json
#>
[CmdletBinding()]
param(
    [string] $EnvironmentUrl,
    [string[]] $Solutions,
    [string] $ApplicationSolution = 'ApplicationRibbon',
    [string] $RibbonSolution = 'SpaarkeThemeSwitchRibbons',
    [switch] $Apply,
    [switch] $Verify,
    [string] $BeforeList,
    [string] $WorkDir,
    [string] $LiveRibbonDir,
    [switch] $AllowPendingCollateral,
    [string] $TablesPath,
    [string] $StandardPath,
    [string] $TemplatePath
)

$ErrorActionPreference = 'Stop'
$script:Here = $PSScriptRoot
$script:EnvUrl = $null
$script:LiveDir = $null
# Every node whose Id starts with one of these is a theme node: the earlier per-table menus, the global action, and this
# script's own output. Nothing else is ever removed.
$script:ThemePrefixes = @('sprk.ThemeMenu.', 'sprk.Global.ThemeMenu.', 'sprk.ThemeSwitch.')
$script:AllowedWebResources = @('sprk_ThemeMenu.js', 'sprk_ThemeMenu16.svg', 'sprk_ThemeMenu32.svg', 'sprk_ThemeLight16.svg', 'sprk_ThemeDark16.svg')
$script:SectionOrder = @('CustomActions', 'Templates', 'CommandDefinitions', 'RuleDefinitions', 'LocLabels')
$script:RuleOrder = @('TabDisplayRules', 'DisplayRules', 'EnableRules')

# -- Inputs ----------------------------------------------------------------------------------------------------------

function Read-ThemeSwitchTables([string] $Path) {
    $cfg = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
    $tables = @($cfg.tables)
    if ($tables.Count -eq 0) { throw "${Path} lists no table." }
    foreach ($t in $tables) {
        if ($t -cnotmatch '^[a-z][a-z0-9_]*$') { throw "${Path}: '$t' is not a lower-case logical name." }
    }
    $dupes = @($tables | Group-Object | Where-Object Count -gt 1 | ForEach-Object Name)
    if ($dupes.Count -gt 0) { throw "${Path} lists a table twice: $($dupes -join ', ')." }
    [pscustomobject] @{ Tables = $tables; SourceSolutions = @($cfg.sourceSolutions) }
}

# Loader for command-bar-standard.json: schema check, then every table must be one the switch is merged into, then every row's
# ownership (a row that touches a control this script does not own must name its owner).
function Read-CommandBarStandard([string] $Path, [string] $SchemaPath, [string[]] $Tables) {
    $text = Get-Content -Raw -LiteralPath $Path
    $errors = $null
    $valid = Test-Json -Json $text -SchemaFile $SchemaPath -ErrorVariable errors -ErrorAction SilentlyContinue
    if (-not $valid) { throw "$Path does not match $SchemaPath`: $(@($errors | ForEach-Object { $_.ToString() }) -join '; ')" }
    $standard = $text | ConvertFrom-Json -Depth 20
    foreach ($entry in @($standard.tables.PSObject.Properties)) {
        if ($Tables -notcontains $entry.Name) { throw "${Path}: table '$($entry.Name)' is not in theme-switch.tables.json." }
        foreach ($row in @($entry.Value)) { Assert-CommandBarRow $row $entry.Name }
    }
    return $standard
}

# The ids a change touches (what ownership is judged on).
function Get-ChangeTargets($Change) {
    switch ($Change.kind) {
        'hide' { return @($Change.location) }
        'unhide' { return @($Change.hideAction) }
        'set' { return @($Change.control) }
        'remove' { return @($Change.customAction) }
        'group' { return @($Change.members) }
        'move' { return @($Change.control) }
        'add' { return @($Change.customActions) }
        default { return @() }
    }
}

function Test-OwnId([string] $Id) { return $Id.StartsWith('sprk.ThemeSwitch.', [StringComparison]::Ordinal) }

# Ownership never depends on the author remembering: set / remove / group / unhide on anything but this script's own
# sprk.ThemeSwitch.* nodes, and a hide of a sprk.* control, require ownedBy. A hide of a Theme switch control is never allowed
# (the merge removes and re-adds those). Throws; the schema holds the same shape rules for the file, this holds them for any caller.
function Assert-CommandBarRow($Change, [string] $Table = '') {
    $where = "command-bar change '$($Change.row)'$(if ($Table) { " ($Table)" })"
    if ($Change.kind -eq 'unhide' -and -not $Change.location) { throw "${where}: an unhide row must name the location of the control it uncovers (the Location of that HideCustomAction), so -Verify can check the control is back." }
    foreach ($id in @(@(Get-ChangeTargets $Change) + @($Change.menu.id) + @($Change.location)) | Where-Object { $_ }) {
        if ($id -cnotmatch '^[A-Za-z][A-Za-z0-9_.]*$') { throw "${where}: '$id' is not a valid ribbon id." }
    }
    if ($Change.kind -eq 'hide' -and (Test-OwnId $Change.location)) { throw "${where}: a Theme switch control (sprk.ThemeSwitch.*) is never hidden." }
    if ($Change.kind -eq 'group' -and (Test-OwnId $Change.menu.id)) { throw "${where}: the menu id must not start with sprk.ThemeSwitch.; that namespace is the switch's." }
    if ($Change.kind -eq 'move') {
        # The destination must be a group's Controls._children on the SAME bar (and, when the table is known, the same table): a move
        # never leaves its bar, and never lands inside another menu or a Theme switch node.
        $destination = [string] $Change.location
        if (-not $destination) { throw "${where}: a move row must name the location (the destination group's Controls._children)." }
        if (-not $destination.EndsWith('.Controls._children', [StringComparison]::Ordinal)) { throw "${where}: the destination '$destination' is not a group's Controls._children location." }
        $destinationBar = Get-LocationBar $destination
        if ($destinationBar -cne [string] $Change.bar) { throw "${where}: the destination '$destination' is on the $destinationBar bar but the row's bar is $($Change.bar); a move never leaves its bar." }
        if ($Table -and -not $destination.StartsWith("Mscrm.$($Change.bar).$Table.", [StringComparison]::Ordinal)) { throw "${where}: the destination '$destination' is not on this table's $($Change.bar) bar (expected it to start Mscrm.$($Change.bar).$Table.)." }
        if ("$($Change.sequence)" -cnotmatch '^[0-9]+$') { throw "${where}: a move row must carry a numeric sequence." }
    }
    if ($Change.kind -eq 'add') {
        # The fragment is a checked-in source file, named repo-relative, never outside the repository; the CustomActions it adds are
        # never Theme switch nodes (the merge removes and re-adds those itself).
        $fragment = [string] $Change.fragment
        if (-not $fragment) { throw "${where}: an add row must name the fragment (a repo-relative ImportExportXml / RibbonDiffXml file)." }
        if ([IO.Path]::IsPathRooted($fragment) -or @($fragment -split '[\\/]') -contains '..' -or -not $fragment.EndsWith('.xml', [StringComparison]::Ordinal)) { throw "${where}: the fragment '$fragment' must be a repo-relative .xml path inside the repository." }
        if (@($Change.customActions | Where-Object { $_ }).Count -eq 0) { throw "${where}: an add row must list at least one CustomAction id." }
        if (@($Change.customActions | Where-Object { Test-ThemeId $_ }).Count -gt 0) { throw "${where}: an add row never adds a Theme switch node; the merge owns those." }
    }
    # One writer per node (agreed with field-mapping-r1, 2026-12-06): the New buttons (sprk.NativeCreate.*) and Push Updates
    # (sprk.<table>.fieldmapping.*) are written only by NativeCreateRibbons/Merge-NativeCreateRibbon.ps1 from
    # native-create-surfaces.json; a row here would be undone by its next import. A New-button position goes there instead.
    foreach ($id in @(@(Get-ChangeTargets $Change) + @($Change.location)) | Where-Object { $_ }) {
        if ("$id".StartsWith('sprk.NativeCreate.', [StringComparison]::Ordinal) -or "$id" -cmatch '^sprk\.[a-z0-9_]+\.fieldmapping\.') {
            throw "${where}: '$id' is a New button or Push Updates node, which only NativeCreateRibbons/Merge-NativeCreateRibbon.ps1 writes (native-create-surfaces.json); change it there, not in the command-bar standard."
        }
    }
    $targets = @(Get-ChangeTargets $Change)
    $needsOwner =if ($Change.kind -eq 'hide') { "$($Change.location)".StartsWith('sprk.', [StringComparison]::Ordinal) }
    else { @($targets | Where-Object { -not (Test-OwnId $_) }).Count -gt 0 }
    if ($needsOwner -and -not $Change.ownedBy) {
        throw "${where}: kind '$($Change.kind)' on $($targets -join ', ') touches a control this script does not own, so the row must name ownedBy (the project or family that owns it)."
    }
}

$script:AgreementPattern = '^https://github\.com/spaarke-dev/spaarke/issues/\d+#issuecomment-\d+$'

# A change that touches a control another project owns is applied only once that project's agreement is recorded as a GitHub
# issue-comment URL; anything else (absent, or not such a URL) leaves the row waiting, and it is reported as skipped.
function Get-CommandBarChanges($Standard, [string] $Table) {
    $apply = New-Object System.Collections.Generic.List[object]
    $waiting = New-Object System.Collections.Generic.List[object]
    $entry = if ($Standard) { $Standard.tables.PSObject.Properties[$Table] }
    foreach ($change in @(if ($entry) { $entry.Value })) {
        Assert-CommandBarRow $change $Table
        if ($change.ownedBy -and "$($change.agreement)" -cnotmatch $script:AgreementPattern) { $waiting.Add($change) } else { $apply.Add($change) }
    }
    [pscustomobject] @{ Apply = $apply.ToArray(); Waiting = $waiting.ToArray() }
}

function Format-SkippedChange([string] $Table, $Change) {
    $reason = if ($Change.agreement) { "its agreement '$($Change.agreement)' is not a GitHub issue-comment URL" } else { 'no recorded agreement' }
    "SKIPPED ${Table}: $($Change.row) touches $($Change.ownedBy)'s control; $reason"
}

# -- The definition --------------------------------------------------------------------------------------------------

function Get-ThemeSwitchFragment([string] $Table, [string] $TemplatePath) {
    [xml] $doc = (Get-Content -Raw -LiteralPath $TemplatePath).Replace('{table}', $Table)
    return $doc
}

# What the expanded template must be (acceptance: two locations, Light and Dark only, no sub-grid, no placeholder, the
# enable rule on the shared command, existing resources only, ADR-006 commands only). Returns a list of failures.
function Test-ThemeSwitchFragment([xml] $Fragment, [string] $Table) {
    $failures = New-Object System.Collections.Generic.List[string]
    $root = $Fragment.DocumentElement
    $text = $Fragment.OuterXml
    $prefix = "sprk.ThemeSwitch.$Table."

    $actions = @($root.SelectNodes("*[local-name()='CustomActions']/*[local-name()='CustomAction']"))
    $locations = @($actions | ForEach-Object { $_.GetAttribute('Location') })
    $expected = @("Mscrm.HomepageGrid.$Table.MainTab.ExportData.Controls._children", "Mscrm.Form.$Table.MainTab.ExportData.Controls._children")
    if ($actions.Count -ne 2 -or @($expected | Where-Object { $locations -notcontains $_ }).Count -gt 0) {
        $failures.Add("must define exactly the HomepageGrid and Form Actions locations of $Table (found: $($locations -join ', '))")
    }
    if ($text -match 'SubGrid') { $failures.Add('names a SubGrid location') }
    if ($text -cmatch 'Auto') { $failures.Add('offers or mentions Auto') }
    if ($text -match '[{}]') { $failures.Add('a placeholder was left unexpanded') }
    foreach ($e in @($root.SelectNodes('//*[@Id]'))) {
        if (-not $e.GetAttribute('Id').StartsWith($prefix, [StringComparison]::Ordinal)) { $failures.Add("id '$($e.GetAttribute('Id'))' does not start with $prefix") }
    }

    foreach ($m in [regex]::Matches($text, '\$webresource:([^"]+)')) {
        if ($script:AllowedWebResources -notcontains $m.Groups[1].Value) { $failures.Add("uses a web resource that is not an existing Theme asset: $($m.Groups[1].Value)") }
    }
    $labels = @{}
    foreach ($l in @($root.SelectNodes("//*[local-name()='LocLabel']"))) { $labels[$l.GetAttribute('Id')] = $l.SelectSingleNode('.//*[local-name()="Title"]').GetAttribute('description') }
    foreach ($flyout in @($root.SelectNodes('//*[local-name()="FlyoutAnchor"]'))) {
        $buttons = @($flyout.SelectNodes('.//*[local-name()="Button"]'))
        $names = @($buttons | ForEach-Object { $labels[$_.GetAttribute('LabelText').Replace('$LocLabels:', '')] })
        if ($names.Count -ne 2 -or $names[0] -ne 'Light' -or $names[1] -ne 'Dark') { $failures.Add("flyout $($flyout.GetAttribute('Id')) must offer exactly Light and Dark (found: $($names -join ', '))") }
        $command = $root.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='$($flyout.GetAttribute('Command'))']")
        $enableRef = if ($command) { $command.SelectSingleNode('.//*[local-name()="EnableRule"]') }
        $ruleId = if ($enableRef) { $enableRef.GetAttribute('Id') }
        $rule = if ($ruleId) { $root.SelectSingleNode("//*[local-name()='RuleDefinitions']//*[local-name()='EnableRule' and @Id='$ruleId']/*[local-name()='CustomRule']") }
        if (-not $rule -or $rule.GetAttribute('FunctionName') -ne 'Spaarke.Theme.isEnabled' -or $rule.GetAttribute('Library') -ne '$webresource:sprk_ThemeMenu.js') {
            $failures.Add("flyout $($flyout.GetAttribute('Id')) has no Spaarke.Theme.isEnabled enable rule")
        }
        # The modern bar orders a control by its own Sequence; one without falls back to file order (041, 2026-12-06: the Project
        # form's Create menu showed after Upload Documents). The switch carries its CustomAction's Sequence itself.
        $ownerAction = $flyout.SelectSingleNode('ancestor::*[local-name()="CustomAction"][1]')
        if (-not $ownerAction -or $flyout.GetAttribute('Sequence') -cne $ownerAction.GetAttribute('Sequence')) { $failures.Add("flyout $($flyout.GetAttribute('Id')) must carry its CustomAction's Sequence (found '$($flyout.GetAttribute('Sequence'))')") }
        # The modern command bar draws only ModernImage; without one it shows a puzzle-piece placeholder (041, 2026-12-05).
        foreach ($c in @($flyout) + $buttons) {
            if (-not $c.GetAttribute('ModernImage').StartsWith('$webresource:', [StringComparison]::Ordinal)) { $failures.Add("$($c.GetAttribute('Id')) has no `$webresource: ModernImage; the modern command bar would show a placeholder icon") }
        }
    }
    foreach ($f in @($root.SelectNodes('//*[local-name()="JavaScriptFunction"]'))) {
        $value = $f.SelectSingleNode('*[local-name()="StringParameter"]').GetAttribute('Value')
        if ($f.GetAttribute('FunctionName') -ne 'Spaarke.Theme.setTheme' -or @('light', 'dark') -notcontains $value) { $failures.Add("command calls $($f.GetAttribute('FunctionName'))($value); only Spaarke.Theme.setTheme('light'|'dark') is allowed") }
        # setTheme reopens a record dialog the reload closes only when it is handed the form (owner, 2026-12-06).
        $parameters = @($f.SelectNodes('*') | ForEach-Object { "$($_.LocalName)=$($_.GetAttribute('Value'))" })
        if ($parameters.Count -ne 2 -or $parameters[1] -ne 'CrmParameter=PrimaryControl') { $failures.Add("command Spaarke.Theme.setTheme($value) must pass exactly the theme and then CrmParameter PrimaryControl (found: $($parameters -join ', '))") }
    }
    return , $failures
}

# -- Ribbon XML merge (pure: no Dataverse call) -----------------------------------------------------------------------

function Test-ThemeId([string] $Id) {
    foreach ($p in $script:ThemePrefixes) { if ($Id.StartsWith($p, [StringComparison]::Ordinal)) { return $true } }
    return $false
}

function New-EmptyRibbonDiff {
    [xml] '<RibbonDiffXml xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><CustomActions /><Templates><RibbonTemplates Id="Mscrm.Templates"></RibbonTemplates></Templates><CommandDefinitions /><RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions><LocLabels /></RibbonDiffXml>'
}

# Gets a child section, creating it where RibbonDiffXml's schema order wants it.
function Get-RibbonSection([System.Xml.XmlElement] $Parent, [string] $Name, [string[]] $Order) {
    $existing = $Parent.SelectSingleNode("*[local-name()='$Name']")
    if ($existing) { return $existing }
    $element = $Parent.OwnerDocument.CreateElement($Name)
    $index = [array]::IndexOf($Order, $Name)
    $next = $Parent.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] -and [array]::IndexOf($Order, $_.LocalName) -gt $index } | Select-Object -First 1
    if ($next) { [void] $Parent.InsertBefore($element, $next) } else { [void] $Parent.AppendChild($element) }
    return $element
}

function Get-RuleSection([System.Xml.XmlElement] $Root, [string] $Name) {
    $rules = Get-RibbonSection $Root 'RuleDefinitions' $script:SectionOrder
    Get-RibbonSection $rules $Name $script:RuleOrder
}

function Get-CommandIds([System.Xml.XmlElement] $Root) {
    @($Root.SelectNodes("*[local-name()='CommandDefinitions']/*[local-name()='CommandDefinition']") | ForEach-Object { $_.GetAttribute('Id') } | Sort-Object -Unique)
}

# The Id of every CustomAction, CommandDefinition, rule and LocLabel of a RibbonDiffXml (what must survive a merge).
function Get-RibbonNodeIds([System.Xml.XmlElement] $Root) {
    @($Root.SelectNodes("*[local-name()='CustomActions']/*[@Id] | *[local-name()='CommandDefinitions']/*[@Id] | *[local-name()='RuleDefinitions']/*/*[@Id] | *[local-name()='LocLabels']/*[@Id]") |
            ForEach-Object { $_.GetAttribute('Id') } | Sort-Object -Unique)
}

# Removes the theme nodes (top-level CustomActions, CommandDefinitions, rules and LocLabels whose Id has a theme prefix).
# A document loaded with PreserveWhitespace also loses the indentation in front of each removed node.
function Remove-ThemeNodes([System.Xml.XmlElement] $Root) {
    $removed = New-Object System.Collections.Generic.List[string]
    $containers = @()
    foreach ($n in 'CustomActions', 'CommandDefinitions', 'LocLabels') {
        $c = $Root.SelectSingleNode("*[local-name()='$n']"); if ($c) { $containers += $c }
    }
    foreach ($n in $script:RuleOrder) {
        $c = $Root.SelectSingleNode("*[local-name()='RuleDefinitions']/*[local-name()='$n']"); if ($c) { $containers += $c }
    }
    foreach ($container in $containers) {
        foreach ($node in @($container.ChildNodes)) {
            if ($node -isnot [System.Xml.XmlElement] -or -not (Test-ThemeId $node.GetAttribute('Id'))) { continue }
            $previous = $node.PreviousSibling
            if ($previous -and $previous.NodeType -in 'Whitespace', 'SignificantWhitespace') { [void] $container.RemoveChild($previous) }
            [void] $container.RemoveChild($node)
            $removed.Add($node.GetAttribute('Id'))
        }
    }
    return , $removed
}

# Every id (Id and HideActionId) in a node and below it.
function Get-NodeIds([System.Xml.XmlNode] $Node) {
    @($Node.SelectNodes('descendant-or-self::*[@Id or @HideActionId]') |
            ForEach-Object { if ($_.HasAttribute('Id')) { $_.GetAttribute('Id') } else { $_.GetAttribute('HideActionId') } })
}

# The ids a RibbonDiffXml's CustomActions define: each CustomAction, each Button / FlyoutAnchor / SplitButton in them and each
# HideCustomAction's HideActionId (what a merge must not lose unless a command-bar change says so).
function Get-RibbonControlIds([System.Xml.XmlElement] $Root) {
    $actions = $Root.SelectSingleNode("*[local-name()='CustomActions']")
    if (-not $actions) { return @() }
    $ids = @($actions.SelectNodes('*[@Id]') | ForEach-Object { $_.GetAttribute('Id') })
    $ids += @($actions.SelectNodes(".//*[local-name()='Button' or local-name()='FlyoutAnchor' or local-name()='SplitButton'][@Id]") | ForEach-Object { $_.GetAttribute('Id') })
    $ids += @($actions.SelectNodes('*[@HideActionId]') | ForEach-Object { $_.GetAttribute('HideActionId') })
    @($ids | Sort-Object -Unique)
}

function Remove-RibbonNode([System.Xml.XmlNode] $Node) {
    $parent = $Node.ParentNode
    $previous = $Node.PreviousSibling
    if ($previous -and $previous.NodeType -in 'Whitespace', 'SignificantWhitespace') { [void] $parent.RemoveChild($previous) }
    [void] $parent.RemoveChild($Node)
}

function ConvertTo-XmlText([string] $Text) { [Security.SecurityElement]::Escape($Text) }

# The bar a CustomAction Location names ('unknown' for anything else, e.g. a location inside another menu).
function Get-LocationBar([string] $Location) {
    if ($Location.StartsWith('Mscrm.HomepageGrid.', [StringComparison]::Ordinal)) { return 'HomepageGrid' }
    if ($Location.StartsWith('Mscrm.Form.', [StringComparison]::Ordinal)) { return 'Form' }
    if ($Location.StartsWith('Mscrm.SubGrid.', [StringComparison]::Ordinal)) { return 'SubGrid' }
    return 'unknown'
}

# A control that is the CustomAction's own top-level control (CustomAction > CommandUIDefinition > control), not one nested in a
# flyout or menu of it.
function Test-TopLevelControl([System.Xml.XmlElement] $Control, [System.Xml.XmlElement] $Owner) {
    $parent = $Control.ParentNode
    return ($parent -is [System.Xml.XmlElement] -and $parent.LocalName -eq 'CommandUIDefinition' -and [object]::ReferenceEquals($parent.ParentNode, $Owner))
}

# group: a new FlyoutAnchor menu (id, label, icon, location, sequence) and the named existing buttons moved into it. A moved
# button keeps its CustomAction and its command; the CustomAction is re-targeted into the menu's section (and re-sequenced in the
# listed order). A menu item takes no group template alias, so TemplateAlias is dropped from the moved controls.
function Invoke-GroupChange([System.Xml.XmlElement] $Root, [System.Xml.XmlElement] $Actions, $Change) {
    $menu = $Change.menu
    $menuId = [string] $menu.id
    $touched = New-Object System.Collections.Generic.List[string]
    $commands = Get-RibbonSection $Root 'CommandDefinitions' $script:SectionOrder
    $labels = Get-RibbonSection $Root 'LocLabels' $script:SectionOrder

    $memberActions = New-Object System.Collections.Generic.List[System.Xml.XmlElement]
    foreach ($member in @($Change.members)) {
        $owner = $Actions.SelectSingleNode("*[local-name()='CustomAction' and @Id!='$menuId.CustomAction' and .//*[@Id='$member']]")
        if (-not $owner) { throw "command-bar change '$($Change.row)': member '$member' is not defined in a CustomAction of this table's RibbonDiff, so it cannot be moved into $menuId." }
        # Guards, all before any change: a member nested in another flyout/menu would be dragged out of it with its CustomAction (and
        # a member's own CustomAction cannot carry just the nested control); a member on another bar would leave its bar.
        $control = $owner.SelectSingleNode(".//*[@Id='$member']")
        if (-not (Test-TopLevelControl $control $owner)) {
            throw "command-bar change '$($Change.row)': member '$member' is nested inside another flyout or menu of CustomAction $($owner.GetAttribute('Id')), not a top-level button of its own CustomAction, so it cannot be moved into $menuId."
        }
        # (A member already moved into this menu by an earlier run sits at <menu>.Controls._children: that is this change's own
        # output, so the bar check does not apply to it.)
        $memberBar = Get-LocationBar $owner.GetAttribute('Location')
        if ($owner.GetAttribute('Location') -cne "$menuId.Controls._children" -and $memberBar -cne [string] $Change.bar) {
            throw "command-bar change '$($Change.row)': member '$member' is on the $memberBar bar (CustomAction $($owner.GetAttribute('Id')) is at '$($owner.GetAttribute('Location'))') but the menu $menuId is on the $($Change.bar) bar, so it cannot be moved into it."
        }
        $memberActions.Add($owner)
    }
    # The menu's ids must not already belong to something else. Ids this change itself made on an earlier run are replaced below and
    # are not a collision: its CustomAction (recognised by the FlyoutAnchor with the menu's id in it, not by the CustomAction's id
    # alone) with everything in it, and then its command and its label.
    $previous = @()
    $mine = @($Actions.SelectNodes("*[local-name()='CustomAction' and @Id='$menuId.CustomAction'][.//*[local-name()='FlyoutAnchor' and @Id='$menuId']]"))
    if ($mine.Count -gt 0) {
        $previous = @($mine) + @($commands.SelectNodes("*[local-name()='CommandDefinition' and @Id='$menuId.Command']")) + @($labels.SelectNodes("*[local-name()='LocLabel' and @Id='$menuId.Label']"))
    }
    foreach ($id in $menuId, "$menuId.CustomAction", "$menuId.Command", "$menuId.Label", "$menuId.Menu", "$menuId.Section", "$menuId.Controls") {
        foreach ($existing in @($Root.SelectNodes("//*[@Id='$id']"))) {
            $ours = $false
            for ($n = $existing; $n -is [System.Xml.XmlElement]; $n = $n.ParentNode) { if ($previous -contains $n) { $ours = $true; break } }
            if (-not $ours) { throw "command-bar change '$($Change.row)': the menu's id '$id' (menu.id '$menuId' and the ids derived from it) already belongs to an existing <$($existing.LocalName)> in this table's RibbonDiff." }
        }
    }
    foreach ($old in $previous) { Remove-RibbonNode $old }

    $images = ''
    if ($menu.icon) {
        $icon = ConvertTo-XmlText $menu.icon
        $images = if ("$($menu.icon)".StartsWith('$webresource:', [StringComparison]::Ordinal)) { " Image16by16=`"$icon`" Image32by32=`"$icon`"" } else { " ModernImage=`"$icon`"" }
    }
    $action = ('<CustomAction Id="{id}.CustomAction" Location="{location}" Sequence="{sequence}"><CommandUIDefinition>' +
        '<FlyoutAnchor Id="{id}" Sequence="{sequence}" Command="{id}.Command" LabelText="$LocLabels:{id}.Label" Alt="$LocLabels:{id}.Label" ToolTipTitle="$LocLabels:{id}.Label"{images} PopulateDynamically="false" TemplateAlias="o1">' +
        '<Menu Id="{id}.Menu"><MenuSection Id="{id}.Section" Sequence="10" DisplayMode="Menu16"><Controls Id="{id}.Controls" /></MenuSection></Menu>' +
        '</FlyoutAnchor></CommandUIDefinition></CustomAction>').Replace('{id}', $menuId).Replace('{location}', (ConvertTo-XmlText $menu.location)).Replace('{sequence}', (ConvertTo-XmlText $menu.sequence)).Replace('{images}', $images)
    $command = '<CommandDefinition Id="{id}.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>'.Replace('{id}', $menuId)
    $label = ('<LocLabel Id="{id}.Label"><Titles><Title description="{text}" languagecode="1033" /></Titles></LocLabel>').Replace('{id}', $menuId).Replace('{text}', (ConvertTo-XmlText $menu.label))

    $newAction = $Root.OwnerDocument.ImportNode(([xml] $action).DocumentElement, $true)
    # The menu's CustomAction goes before the member that comes FIRST IN THE DOCUMENT (the list order is the menu order, not the file
    # order): a member's CustomAction targets <menu>.Controls._children and must come after the CustomAction that creates the menu.
    $earliest = $null
    foreach ($candidate in $Actions.ChildNodes) { if ($candidate -is [System.Xml.XmlElement] -and $memberActions.Contains($candidate)) { $earliest = $candidate; break } }
    if ($earliest) { [void] $Actions.InsertBefore($newAction, $earliest) } else { [void] $Actions.AppendChild($newAction) }
    [void] $commands.AppendChild($Root.OwnerDocument.ImportNode(([xml] $command).DocumentElement, $true))
    [void] $labels.AppendChild($Root.OwnerDocument.ImportNode(([xml] $label).DocumentElement, $true))
    foreach ($id in "$menuId.CustomAction", "$menuId.Command", "$menuId.Label", $menuId) { $touched.Add($id) }

    for ($i = 0; $i -lt $memberActions.Count; $i++) {
        $moved = $memberActions[$i]
        $moved.SetAttribute('Location', "$menuId.Controls._children")
        $moved.SetAttribute('Sequence', [string] (10 * ($i + 1)))
        foreach ($control in @($moved.SelectNodes(".//*[local-name()='Button' or local-name()='FlyoutAnchor' or local-name()='SplitButton'][@TemplateAlias]"))) { $control.RemoveAttribute('TemplateAlias') }
        $touched.Add($moved.GetAttribute('Id'))
    }
    return $touched.ToArray()
}

# move: a top-level CustomAction (named by its own id, or by the id of the top-level Button / FlyoutAnchor in it) goes to another
# group's Controls._children on the SAME bar, at a new Sequence. Both the CustomAction and (when named through it) its control carry
# the Sequence, as `set` does. Guards, all before any change: the control must be defined in this RibbonDiff; a control nested in a
# flyout or menu would drag the flyout's CustomAction with it, so it is refused; the CustomAction must now be on the row's bar (a
# CustomAction already at the destination is this change's own earlier output, so a second run passes and changes nothing).
function Invoke-MoveChange([System.Xml.XmlElement] $Actions, $Change) {
    $row = "command-bar change '$($Change.row)'"
    $control = $Actions.SelectSingleNode(".//*[@Id='$($Change.control)']")
    if (-not $control) { throw "${row}: control '$($Change.control)' is not defined in this table's RibbonDiff, so it cannot be moved." }
    $owner = $control
    while ($owner.ParentNode -and -not [object]::ReferenceEquals($owner.ParentNode, $Actions)) { $owner = $owner.ParentNode }
    if ($owner.LocalName -ne 'CustomAction') { throw "${row}: '$($Change.control)' is not inside a CustomAction of this table's RibbonDiff, so it cannot be moved." }
    $named = -not [object]::ReferenceEquals($control, $owner)
    if ($named -and -not (Test-TopLevelControl ([System.Xml.XmlElement] $control) ([System.Xml.XmlElement] $owner))) {
        throw "${row}: '$($Change.control)' is nested inside another flyout or menu of CustomAction $($owner.GetAttribute('Id')), not a top-level control of its own CustomAction, so it cannot be moved on its own."
    }
    $destination = [string] $Change.location
    $current = $owner.GetAttribute('Location')
    if ($current -cne $destination -and (Get-LocationBar $current) -cne [string] $Change.bar) {
        throw "${row}: CustomAction $($owner.GetAttribute('Id')) is at '$current' ($(Get-LocationBar $current) bar), not on the row's $($Change.bar) bar, so it cannot be moved to '$destination'."
    }
    $owner.SetAttribute('Location', $destination)
    $owner.SetAttribute('Sequence', [string] $Change.sequence)
    if ($named) { $control.SetAttribute('Sequence', [string] $Change.sequence) }
    return @($owner.GetAttribute('Id'))
}

# A node as canonical text: element name, attributes sorted by name (namespace declarations dropped), child elements in order and
# trimmed text; comments and whitespace are ignored. Two definitions with the same canonical text are the same however they were
# written or exported (attribute order, indentation, self-closing or not).
function ConvertTo-CanonicalXml([System.Xml.XmlNode] $Node) {
    if ($Node -is [System.Xml.XmlElement]) {
        $names = [string[]] @($Node.Attributes | Where-Object { $_.Name -cne 'xmlns' -and -not $_.Name.StartsWith('xmlns:', [StringComparison]::Ordinal) } | ForEach-Object { $_.Name })
        [Array]::Sort($names, [StringComparer]::Ordinal)
        $attributes = -join @($names | ForEach-Object { " $_=`"$(ConvertTo-XmlText $Node.GetAttribute($_))`"" })
        $children = -join @($Node.ChildNodes | ForEach-Object { ConvertTo-CanonicalXml $_ })
        return "<$($Node.LocalName)$attributes>$children</$($Node.LocalName)>"
    }
    if ($Node.NodeType -in 'Text', 'CDATA') { $text = $Node.Value.Trim(); if ($text) { return (ConvertTo-XmlText $text) } }
    return ''
}

# The repository root (the fragments of add rows are named relative to it).
$script:RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..' '..' '..'))

# An add row's fragment: the RibbonDiffXml of the <Entity> whose <Name> is the table (an ImportExportXml with Entities, as the
# per-family ribbon sources are written). Throws when the file or the table's Entity is missing.
function Get-AddFragmentRibbon($Change, [string] $Table) {
    $row = "command-bar change '$($Change.row)'"
    $path = Join-Path $script:RepoRoot ([string] $Change.fragment)
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "${row}: the fragment '$($Change.fragment)' does not exist." }
    [xml] $doc = Get-Content -Raw -LiteralPath $path
    foreach ($entity in @($doc.SelectNodes("//*[local-name()='Entity']"))) {
        $name = $entity.SelectSingleNode("*[local-name()='Name']")
        $ribbon = $entity.SelectSingleNode("*[local-name()='RibbonDiffXml']")
        if ($name -and $ribbon -and $name.InnerText.Trim() -ieq $Table) { return $ribbon }
    }
    throw "${row}: the fragment '$($Change.fragment)' has no <Entity> with a RibbonDiffXml for $Table."
}

# The control ids (Button / FlyoutAnchor / SplitButton) an add row's CustomActions carry, read from its fragment (any Entity: a
# CustomAction id is unique in a fragment). What -Verify looks for, and what an add explains when it appears.
function Get-AddedControlIds($Change) {
    $path = Join-Path $script:RepoRoot ([string] $Change.fragment)
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "command-bar change '$($Change.row)': the fragment '$($Change.fragment)' does not exist." }
    [xml] $doc = Get-Content -Raw -LiteralPath $path
    foreach ($id in @($Change.customActions)) {
        $action = $doc.SelectSingleNode("//*[local-name()='CustomActions']/*[local-name()='CustomAction' and @Id='$id']")
        if ($action) { @($action.SelectNodes(".//*[local-name()='Button' or local-name()='FlyoutAnchor' or local-name()='SplitButton'][@Id]") | ForEach-Object { $_.GetAttribute('Id') }) }
    }
}

# add: deploys buttons that exist only in a checked-in source fragment. For each listed CustomAction it merges the CustomAction,
# the CommandDefinition(s) its controls name, the DisplayRule / EnableRule definitions those commands name (only rules the fragment
# defines; a Mscrm.* platform rule stays a reference) and the LocLabels its attributes name through $LocLabels:. A command, rule or
# label already in the RibbonDiff with the same canonical content is skipped; with different content the change throws (nothing is
# overwritten). A CustomAction already in the RibbonDiff is the button already deployed (an earlier run, re-exported): it is kept as
# it is, because the export renames its LocLabels and the table's set / group rows re-icon and re-place it, so its content is not
# compared; its identity is: it must hold the same controls with the same commands, or the change throws. Every check runs before
# anything changes. Returns the ids it added.
function Invoke-AddChange([System.Xml.XmlElement] $Root, $Change, [string] $Table) {
    $row = "command-bar change '$($Change.row)'"
    if (-not $Table) { throw "${row}: an add row needs the table it is merged into (to find that table's Entity in the fragment)." }
    $source = Get-AddFragmentRibbon $Change $Table
    $actions = Get-RibbonSection $Root 'CustomActions' $script:SectionOrder
    $sections = @{
        CommandDefinitions = @{ Source = "*[local-name()='CommandDefinitions']/*[local-name()='CommandDefinition']"; Target = "*[local-name()='CommandDefinitions']/*[local-name()='CommandDefinition']"; Kind = 'CommandDefinition' }
        DisplayRules       = @{ Source = "*[local-name()='RuleDefinitions']/*[local-name()='DisplayRules']/*[local-name()='DisplayRule']"; Target = "*[local-name()='RuleDefinitions']/*[local-name()='DisplayRules']/*[local-name()='DisplayRule']"; Kind = 'DisplayRule' }
        EnableRules        = @{ Source = "*[local-name()='RuleDefinitions']/*[local-name()='EnableRules']/*[local-name()='EnableRule']"; Target = "*[local-name()='RuleDefinitions']/*[local-name()='EnableRules']/*[local-name()='EnableRule']"; Kind = 'EnableRule' }
        LocLabels          = @{ Source = "*[local-name()='LocLabels']/*[local-name()='LocLabel']"; Target = "*[local-name()='LocLabels']/*[local-name()='LocLabel']"; Kind = 'LocLabel' }
    }
    $plan = New-Object System.Collections.Generic.List[object]
    $seen = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::Ordinal)
    # A definition a merged node names: from the fragment (skipped when the RibbonDiff already holds it identically, refused when it
    # holds it differently), or a platform Mscrm.* rule or one the RibbonDiff already defines (left as a reference). Returns the
    # fragment's node, or $null when nothing is merged.
    $resolve = {
        param([string] $Section, [string] $Id, [string] $NamedBy)
        if (-not $Id -or -not $seen.Add("$Section|$Id")) { return $null }
        $s = $sections[$Section]
        $mine = $source.SelectSingleNode("$($s.Source)[@Id='$Id']")
        $theirs = $Root.SelectSingleNode("$($s.Target)[@Id='$Id']")
        if (-not $mine) {
            if ($Id.StartsWith('Mscrm.', [StringComparison]::Ordinal) -or $theirs) { return $null }
            throw "${row}: $NamedBy names $($s.Kind) '$Id', which neither the fragment '$($Change.fragment)' nor this table's RibbonDiff defines."
        }
        if ($theirs) {
            if ((ConvertTo-CanonicalXml $theirs) -cne (ConvertTo-CanonicalXml $mine)) { throw "${row}: this table's RibbonDiff already defines $($s.Kind) '$Id' differently from the fragment '$($Change.fragment)'; nothing is overwritten. Nothing was changed." }
            return $null
        }
        $plan.Add([pscustomobject] @{ Section = $Section; Node = $mine })
        return $mine
    }
    $signature = { param([System.Xml.XmlNode] $Node) (@($Node.SelectNodes('.//*[@Id]') | ForEach-Object { "$($_.GetAttribute('Id'))|$($_.GetAttribute('Command'))" } | Sort-Object) -join ';') }

    foreach ($id in @($Change.customActions)) {
        $action = $source.SelectSingleNode("*[local-name()='CustomActions']/*[local-name()='CustomAction' and @Id='$id']")
        if (-not $action) { throw "${row}: CustomAction '$id' is not in the fragment '$($Change.fragment)' for $Table." }
        $location = $action.GetAttribute('Location')
        if (-not $location.StartsWith("Mscrm.$($Change.bar).$Table.", [StringComparison]::Ordinal)) { throw "${row}: CustomAction '$id' is at '$location', not on this table's $($Change.bar) bar (expected it to start Mscrm.$($Change.bar).$Table.)." }
        $existing = $actions.SelectSingleNode("*[local-name()='CustomAction' and @Id='$id']")
        if ($existing) {
            if ((& $signature $existing) -cne (& $signature $action)) { throw "${row}: this table's RibbonDiff already has a CustomAction '$id' whose controls or commands differ from the fragment '$($Change.fragment)'; nothing is overwritten. Nothing was changed." }
        }
        else {
            foreach ($control in @($action.SelectNodes('descendant-or-self::*[@Id]'))) {
                $clash = $Root.SelectSingleNode("//*[@Id='$($control.GetAttribute('Id'))']")
                if ($clash) { throw "${row}: the id '$($control.GetAttribute('Id'))' of CustomAction '$id' already belongs to an existing <$($clash.LocalName)> in this table's RibbonDiff. Nothing was changed." }
            }
            if (-not $seen.Add("CustomActions|$id")) { continue }
            $plan.Add([pscustomobject] @{ Section = 'CustomActions'; Node = $action })
            # Labels only for a CustomAction that is added: a deployed one names the labels its export gave it.
            foreach ($a in @($action.SelectNodes('descendant-or-self::*/@*'))) {
                if ($a.Value -cmatch '^\$LocLabels:(.+)$') { [void] (& $resolve 'LocLabels' $Matches[1] "CustomAction '$id'") }
            }
        }
        foreach ($command in @($action.SelectNodes('.//*[@Command]') | ForEach-Object { $_.GetAttribute('Command') } | Select-Object -Unique)) {
            $definition = & $resolve 'CommandDefinitions' $command "CustomAction '$id'"
            if (-not $definition) { $definition = $source.SelectSingleNode("$($sections.CommandDefinitions.Source)[@Id='$command']") }
            if (-not $definition) { continue }
            foreach ($ref in @($definition.SelectNodes("*[local-name()='DisplayRules']/*[local-name()='DisplayRule']"))) { [void] (& $resolve 'DisplayRules' $ref.GetAttribute('Id') "command '$command'") }
            foreach ($ref in @($definition.SelectNodes("*[local-name()='EnableRules']/*[local-name()='EnableRule']"))) { [void] (& $resolve 'EnableRules' $ref.GetAttribute('Id') "command '$command'") }
        }
    }

    $added = New-Object System.Collections.Generic.List[string]
    foreach ($item in $plan) {
        $target = switch ($item.Section) {
            'CustomActions' { $actions }
            'CommandDefinitions' { Get-RibbonSection $Root 'CommandDefinitions' $script:SectionOrder }
            'DisplayRules' { Get-RuleSection $Root 'DisplayRules' }
            'EnableRules' { Get-RuleSection $Root 'EnableRules' }
            'LocLabels' { Get-RibbonSection $Root 'LocLabels' $script:SectionOrder }
        }
        $node = $Root.OwnerDocument.ImportNode($item.Node, $true)
        # The fragment's comments are not carried into the export.
        foreach ($comment in @($node.SelectNodes('.//comment()'))) { [void] $comment.ParentNode.RemoveChild($comment) }
        [void] $target.AppendChild($node)
        # What the change added: a CustomAction with every control in it; otherwise the definition itself (not the rule references a
        # command holds).
        foreach ($id in @(if ($item.Section -eq 'CustomActions') { Get-NodeIds $node } else { $node.GetAttribute('Id') })) { $added.Add($id) }
    }
    return $added.ToArray()
}

# One command-bar change. Returns the ids it deliberately touched (removed, replaced or modified): a merge never loses an id
# outside that list. $Table (optional) lets a row's destination be checked against the table it is merged into.
function Invoke-CommandBarChange([System.Xml.XmlElement] $Root, $Change, [string] $Table = '') {
    Assert-CommandBarRow $Change $Table
    $actions = Get-RibbonSection $Root 'CustomActions' $script:SectionOrder
    $touched = New-Object System.Collections.Generic.List[string]
    switch ($Change.kind) {
        'hide' {
            $id = "sprk.$($Change.location).Hide"
            foreach ($old in @($actions.SelectNodes("*[local-name()='HideCustomAction' and @HideActionId='$id']"))) { Remove-RibbonNode $old }
            $hide = $Root.OwnerDocument.CreateElement('HideCustomAction')
            $hide.SetAttribute('HideActionId', $id)
            $hide.SetAttribute('Location', $Change.location)
            [void] $actions.AppendChild($hide)
        }
        'unhide' {
            # Removes an existing HideCustomAction by its HideActionId (a dead hide). Already gone is fine: a re-run on a fresh export.
            foreach ($old in @($actions.SelectNodes("*[local-name()='HideCustomAction' and @HideActionId='$($Change.hideAction)']"))) {
                # The row names the Location -Verify will look for; a HideCustomAction that hides something else is not the one meant.
                if ($old.GetAttribute('Location') -cne [string] $Change.location) {
                    throw "command-bar change '$($Change.row)': HideCustomAction '$($Change.hideAction)' hides '$($old.GetAttribute('Location'))', but the row says its location is '$($Change.location)'. Nothing was changed."
                }
                $touched.Add($Change.hideAction); Remove-RibbonNode $old
            }
        }
        'set' {
            $control = $actions.SelectSingleNode(".//*[@Id='$($Change.control)']")
            if (-not $control) { throw "command-bar change '$($Change.row)': control '$($Change.control)' is not defined in this table's RibbonDiff." }
            $owner = $control
            while ($owner.ParentNode -and $owner.ParentNode -ne $actions) { $owner = $owner.ParentNode }
            $touched.Add($owner.GetAttribute('Id'))
            # Placement comes from the CustomAction's Sequence, not from the control's: a Sequence aimed at a top-level control of a
            # CustomAction goes on that CustomAction too (a control nested in a flyout's menu is placed by its own Sequence).
            $placedByOwner = -not [object]::ReferenceEquals($control, $owner) -and (Test-TopLevelControl ([System.Xml.XmlElement] $control) ([System.Xml.XmlElement] $owner))
            foreach ($a in $Change.attributes.PSObject.Properties) {
                if ($a.Name -ceq 'Sequence' -and $placedByOwner) { $owner.SetAttribute('Sequence', [string] $a.Value) }
                $control.SetAttribute($a.Name, [string] $a.Value)
            }
        }
        'remove' {
            foreach ($old in @($actions.SelectNodes("*[local-name()='CustomAction' and @Id='$($Change.customAction)']"))) {
                foreach ($id in @(Get-NodeIds $old)) { $touched.Add($id) }
                Remove-RibbonNode $old
            }
        }
        'group' { foreach ($id in @(Invoke-GroupChange $Root $actions $Change)) { $touched.Add($id) } }
        'move' { foreach ($id in @(Invoke-MoveChange $actions $Change)) { $touched.Add($id) } }
        'add' { foreach ($id in @(Invoke-AddChange $Root $Change $Table)) { $touched.Add($id) } }
        default { throw "command-bar change '$($Change.row)': kind '$($Change.kind)' is not supported by this script." }
    }
    return $touched.ToArray()
}

# One table: remove the theme nodes, add the expanded definition, apply the table's command-bar changes. Fails closed: a
# command or a control that was there and is neither theme nor deliberately changed is never allowed to disappear.
function Merge-TableRibbonDiff([xml] $Doc, [string] $Table, [string] $TemplatePath, [object[]] $Changes = @()) {
    $root = $Doc.DocumentElement
    if ($root.LocalName -ne 'RibbonDiffXml') { throw "Expected a RibbonDiffXml root for $Table, found '$($root.LocalName)'." }
    $beforeCommands = Get-CommandIds $root
    $beforeControls = Get-RibbonControlIds $root
    $removed = Remove-ThemeNodes $root

    $fragment = (Get-ThemeSwitchFragment $Table $TemplatePath).DocumentElement
    $targets = @{
        CustomActions      = Get-RibbonSection $root 'CustomActions' $script:SectionOrder
        CommandDefinitions = Get-RibbonSection $root 'CommandDefinitions' $script:SectionOrder
        EnableRules        = Get-RuleSection $root 'EnableRules'
        LocLabels          = Get-RibbonSection $root 'LocLabels' $script:SectionOrder
    }
    $sources = @{
        CustomActions      = $fragment.SelectSingleNode("*[local-name()='CustomActions']")
        CommandDefinitions = $fragment.SelectSingleNode("*[local-name()='CommandDefinitions']")
        EnableRules        = $fragment.SelectSingleNode("*[local-name()='RuleDefinitions']/*[local-name()='EnableRules']")
        LocLabels          = $fragment.SelectSingleNode("*[local-name()='LocLabels']")
    }
    $added = New-Object System.Collections.Generic.List[string]
    foreach ($name in 'CustomActions', 'CommandDefinitions', 'EnableRules', 'LocLabels') {
        foreach ($node in @($sources[$name].ChildNodes)) {
            if ($node -isnot [System.Xml.XmlElement]) { continue }
            [void] $targets[$name].AppendChild($Doc.ImportNode($node, $true))
            $added.Add($node.GetAttribute('Id'))
        }
    }
    $touched = New-Object System.Collections.Generic.List[string]
    # add rows go first, so a set / move / group / remove row can act on a button an add row deployed in the same pass.
    $ordered = @(@($Changes | Where-Object { $_ -and $_.kind -eq 'add' }) + @($Changes | Where-Object { $_ -and $_.kind -ne 'add' }))
    foreach ($change in $ordered) { foreach ($id in @(Invoke-CommandBarChange $root $change $Table)) { $touched.Add($id) } }

    $afterCommands = Get-CommandIds $root
    $lost = @($beforeCommands | Where-Object { -not (Test-ThemeId $_) -and $afterCommands -notcontains $_ })
    if ($lost.Count -gt 0) { throw "The merge dropped existing command(s) of ${Table}: $($lost -join ', '). Nothing should be imported." }
    $afterControls = Get-RibbonControlIds $root
    $lostControls = @($beforeControls | Where-Object { -not (Test-ThemeId $_) -and $afterControls -notcontains $_ -and $touched -notcontains $_ })
    if ($lostControls.Count -gt 0) { throw "The merge dropped existing control(s) of ${Table} that no command-bar change explains: $($lostControls -join ', '). Nothing should be imported." }
    $stale = @($root.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') } |
            Where-Object { $_.StartsWith('sprk.ThemeMenu.', [StringComparison]::Ordinal) -or $_.StartsWith('sprk.Global.ThemeMenu.', [StringComparison]::Ordinal) })
    if ($stale.Count -gt 0) { throw "A per-entity theme node survived the merge of ${Table}: $($stale -join ', ')." }
    $unique = @($added | Sort-Object -Unique).Count
    if ($added.Count -ne $unique) { throw "The template defines an id twice for $Table." }
    [pscustomobject] @{ Table = $Table; Removed = $removed.ToArray(); Added = $added.ToArray(); Commands = $afterCommands; Touched = @($touched | Sort-Object -Unique) }
}

# The application ribbon: only the theme action goes. An application ribbon import replaces the whole ribbon, so every
# other node (the other global actions) must be exactly as exported.
function Merge-ApplicationRibbonDiff([xml] $Doc) {
    $root = $Doc.DocumentElement
    if ($root.LocalName -ne 'RibbonDiffXml') { throw "Expected a RibbonDiffXml root for the application ribbon, found '$($root.LocalName)'." }
    $before = Get-RibbonNodeIds $root
    $removed = Remove-ThemeNodes $root
    $after = Get-RibbonNodeIds $root
    $lost = @($before | Where-Object { -not (Test-ThemeId $_) -and $after -notcontains $_ })
    if ($lost.Count -gt 0) { throw "The application ribbon merge dropped: $($lost -join ', '). Nothing should be imported." }
    [pscustomobject] @{ Removed = $removed.ToArray() }
}

function Save-RibbonXml([xml] $Doc, [string] $Path) {
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Indent = $true
    $settings.Encoding = New-Object System.Text.UTF8Encoding($false)
    $writer = [System.Xml.XmlWriter]::Create($Path, $settings)
    try { $Doc.Save($writer) } finally { $writer.Dispose() }
}

# -- Live reads --------------------------------------------------------------------------------------------------------

function Get-DvToken {
    $token = & az account get-access-token --resource "$script:EnvUrl/" --query accessToken -o tsv 2>$null
    if (-not $token) { throw "No token for $script:EnvUrl. Run: az login" }
    return $token
}

function Invoke-Dv([string] $Relative, [string] $Token) {
    Invoke-RestMethod -Uri "$script:EnvUrl/api/data/v9.2/$Relative" -Method Get -Headers @{
        Authorization = "Bearer $Token"; Accept = 'application/json'; 'OData-Version' = '4.0'; 'OData-MaxVersion' = '4.0'
    }
}

function Expand-RibbonXml([string] $Base64) {
    Add-Type -AssemblyName System.IO.Compression
    $bytes = [Convert]::FromBase64String($Base64)
    $stream = New-Object System.IO.MemoryStream(, $bytes)
    try {
        $zip = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Read)
        $reader = New-Object System.IO.StreamReader($zip.Entries[0].Open())
        try { return $reader.ReadToEnd() } finally { $reader.Dispose(); $zip.Dispose() }
    }
    catch [System.IO.InvalidDataException] {
        $stream = New-Object System.IO.MemoryStream(, $bytes)
        $gzip = New-Object System.IO.Compression.GZipStream($stream, [System.IO.Compression.CompressionMode]::Decompress)
        $reader = New-Object System.IO.StreamReader($gzip)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
}

# The EFFECTIVE ribbon of a table (home grid, form and sub-grid bars).
function Get-LiveRibbon([string] $Table, [string] $Token) {
    if ($script:LiveDir) { return [xml] (Get-Content -Raw -LiteralPath (Join-Path $script:LiveDir "$Table.xml")) }
    $response = Invoke-Dv ("RetrieveEntityRibbon(EntityName='$Table',RibbonLocationFilter=Microsoft.Dynamics.CRM.RibbonLocationFilters'All')") $Token
    [xml] (Expand-RibbonXml $response.CompressedEntityXml)
}

function Get-LiveApplicationRibbon([string] $Token) {
    if ($script:LiveDir) { return [xml] (Get-Content -Raw -LiteralPath (Join-Path $script:LiveDir '_application.xml')) }
    $response = Invoke-Dv 'RetrieveApplicationRibbon()' $Token
    [xml] (Expand-RibbonXml $response.CompressedApplicationRibbonXml)
}

function Get-LiveCommandIds([System.Xml.XmlNode] $Ribbon) {
    @($Ribbon.SelectNodes('//*[local-name()="CommandDefinition"]') | ForEach-Object { $_.GetAttribute('Id') }) | Sort-Object -Unique
}

# The visible controls of an effective ribbon (Button, FlyoutAnchor, SplitButton): id -> the id of the nearest control above it
# ('' at the top). A hidden control is absent from the effective ribbon, so this is what the user can see.
function Get-LiveControls([System.Xml.XmlNode] $Ribbon) {
    $map = [ordered] @{}
    foreach ($e in @($Ribbon.SelectNodes('//*[local-name()="Button" or local-name()="FlyoutAnchor" or local-name()="SplitButton"][@Id]'))) {
        $parent = ''
        for ($n = $e.ParentNode; $n -is [System.Xml.XmlElement]; $n = $n.ParentNode) {
            if ($n.LocalName -in 'Button', 'FlyoutAnchor', 'SplitButton' -and $n.GetAttribute('Id')) { $parent = $n.GetAttribute('Id'); break }
        }
        $map[$e.GetAttribute('Id')] = $parent
    }
    return $map
}

# Every control below $RootId in a Get-LiveControls map.
function Get-ControlDescendants($Map, [string] $RootId) {
    if ($null -eq $Map) { return }
    foreach ($id in @($Map.Keys)) {
        $p = [string] $Map[$id]
        for ($depth = 0; $p -and $depth -lt 50; $depth++) {
            if ($p -ceq $RootId) { $id; break }
            $p = if ($Map.Contains($p)) { [string] $Map[$p] } else { '' }
        }
    }
}

# For each visible control (as Get-LiveControls), the ids of EVERY element above it, nearest first: a Group or a Tab can be hidden
# by its id, and a control below it then goes too, though neither is a control. -Apply records this next to the control map.
function Get-LiveAncestors([System.Xml.XmlNode] $Ribbon) {
    $map = [ordered] @{}
    foreach ($e in @($Ribbon.SelectNodes('//*[local-name()="Button" or local-name()="FlyoutAnchor" or local-name()="SplitButton"][@Id]'))) {
        $chain = New-Object System.Collections.Generic.List[string]
        for ($n = $e.ParentNode; $n -is [System.Xml.XmlElement]; $n = $n.ParentNode) {
            if ($n.GetAttribute('Id')) { $chain.Add($n.GetAttribute('Id')) }
        }
        $map[$e.GetAttribute('Id')] = $chain.ToArray()
    }
    return $map
}

# Every control below $RootId, a control or a container: by the control-parent map, and by the ancestor lists when there are any.
function Get-ControlsUnder($Map, $Ancestors, [string] $RootId) {
    $set = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::Ordinal)
    foreach ($d in @(Get-ControlDescendants $Map $RootId)) { [void] $set.Add($d) }
    if ($null -ne $Ancestors) {
        foreach ($id in @($Ancestors.Keys)) { if (@($Ancestors[$id]) -ccontains $RootId) { [void] $set.Add($id) } }
    }
    return $set
}

# The bar a control sits on, from the nearest ancestor whose Id names one (Mscrm.HomepageGrid. / Mscrm.Form. / Mscrm.SubGrid.).
function Get-ControlBar([System.Xml.XmlNode] $Control) {
    for ($n = $Control.ParentNode; $n -is [System.Xml.XmlElement]; $n = $n.ParentNode) {
        $id = $n.GetAttribute('Id')
        if ($id.StartsWith('Mscrm.HomepageGrid.', [StringComparison]::Ordinal)) { return 'HomepageGrid' }
        if ($id.StartsWith('Mscrm.Form.', [StringComparison]::Ordinal)) { return 'Form' }
        if ($id.StartsWith('Mscrm.SubGrid.', [StringComparison]::Ordinal)) { return 'SubGrid' }
    }
    return 'unknown'
}

# The two command-bar groups the switch is placed in. A table whose live ribbon lacks one cannot take the switch there.
function Get-MissingActionGroups([System.Xml.XmlNode] $Ribbon, [string] $Table) {
    foreach ($id in "Mscrm.HomepageGrid.$Table.MainTab.ExportData", "Mscrm.Form.$Table.MainTab.ExportData") {
        if (-not $Ribbon.SelectSingleNode("//*[@Id='$id']")) { $id }
    }
}

# A command-bar standard gap, or $null.
function Test-StandardChange([System.Xml.XmlNode] $Ribbon, $Change) {
    switch ($Change.kind) {
        'hide' {
            if ($Ribbon.SelectSingleNode("//*[@Id='$($Change.location)']")) { return "command-bar standard ($($Change.row)): $($Change.location) is still on the $($Change.bar) bar" }
        }
        'set' {
            $control = $Ribbon.SelectSingleNode("//*[@Id='$($Change.control)']")
            if (-not $control) { return "command-bar standard ($($Change.row)): control $($Change.control) is not on the $($Change.bar) bar" }
            foreach ($a in $Change.attributes.PSObject.Properties) {
                if ($control.GetAttribute($a.Name) -ne [string] $a.Value) { return "command-bar standard ($($Change.row)): $($Change.control) $($a.Name) is '$($control.GetAttribute($a.Name))', expected '$($a.Value)'" }
            }
        }
        'remove' {
            if ($Change.control -and $Ribbon.SelectSingleNode("//*[@Id='$($Change.control)']")) { return "command-bar standard ($($Change.row)): control $($Change.control) is still on the $($Change.bar) bar" }
        }
        'group' {
            $menu = $Ribbon.SelectSingleNode("//*[@Id='$($Change.menu.id)']")
            if (-not $menu) { return "command-bar standard ($($Change.row)): menu $($Change.menu.id) is not on the $($Change.bar) bar" }
            $menuBar = Get-ControlBar $menu
            if ($menuBar -cne [string] $Change.bar) { return "command-bar standard ($($Change.row)): menu $($Change.menu.id) is on the $menuBar bar, expected the $($Change.bar) bar" }
            foreach ($member in @($Change.members)) {
                if (-not $menu.SelectSingleNode(".//*[@Id='$member']")) { return "command-bar standard ($($Change.row)): $member is not inside the menu $($Change.menu.id)" }
                # moved, not copied: the member must not also be on the bar outside the menu
                foreach ($copy in @($Ribbon.SelectNodes("//*[@Id='$member']"))) {
                    if (-not $copy.SelectSingleNode("ancestor::*[@Id='$($Change.menu.id)']")) { return "command-bar standard ($($Change.row)): $member is inside the menu $($Change.menu.id) but also still outside it" }
                }
            }
        }
        'move' {
            # Positive: the control is in the destination group (the Controls element the row's location names) and its place among that
            # group's controls follows the Sequences. The effective ribbon holds the control (Button / FlyoutAnchor), not its CustomAction,
            # so the row names the control id.
            $control = $Ribbon.SelectSingleNode("//*[@Id='$($Change.control)']")
            if (-not $control) { return "command-bar standard ($($Change.row)): control $($Change.control) is not on the $($Change.bar) bar (a move row is checked by the id of the Button or FlyoutAnchor, which is what the effective ribbon holds)" }
            $expectedGroup = ([string] $Change.location) -replace '\._children$', ''
            $controls = $control.ParentNode
            while ($controls -is [System.Xml.XmlElement] -and $controls.LocalName -ne 'Controls') { $controls = $controls.ParentNode }
            $actualGroup = if ($controls -is [System.Xml.XmlElement]) { $controls.GetAttribute('Id') } else { '(none)' }
            if ($actualGroup -cne $expectedGroup) { return "command-bar standard ($($Change.row)): $($Change.control) is in '$actualGroup', expected '$expectedGroup'" }
            $own = $control.GetAttribute('Sequence')
            if ($own -and $own -cne [string] $Change.sequence) { return "command-bar standard ($($Change.row)): $($Change.control) Sequence is '$own', expected '$($Change.sequence)'" }
            $wanted = [int] $Change.sequence
            $passed = $false
            foreach ($sibling in @($controls.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] })) {
                if ([object]::ReferenceEquals($sibling, $control) -or ($sibling.SelectSingleNode(".//*[@Id='$($Change.control)']"))) { $passed = $true; continue }
                $s = $sibling.GetAttribute('Sequence')
                if ($s -notmatch '^[0-9]+$') { continue }
                if (-not $passed -and [int] $s -gt $wanted) { return "command-bar standard ($($Change.row)): in '$actualGroup', $($Change.control) (Sequence $wanted) comes after $($sibling.GetAttribute('Id')) (Sequence $s)" }
                if ($passed -and [int] $s -lt $wanted) { return "command-bar standard ($($Change.row)): in '$actualGroup', $($Change.control) (Sequence $wanted) comes before $($sibling.GetAttribute('Id')) (Sequence $s)" }
            }
        }
        'unhide' {
            # The control the removed HideCustomAction was hiding (the row's location) must be in the effective ribbon: positive, and
            # independent of how the hide was named. A hide left in place, or one the platform itself holds, keeps it out.
            if (-not $Change.location) { return "command-bar standard ($($Change.row)): the unhide row names no location to look for" }
            if (-not $Ribbon.SelectSingleNode("//*[@Id='$($Change.location)']")) { return "command-bar standard ($($Change.row)): $($Change.location) (uncovered by removing $($Change.hideAction)) is not on the $($Change.bar) bar" }
        }
        'add' {
            # Every control the added CustomActions carry is in the effective ribbon (wherever a later group row placed it).
            foreach ($id in @(Get-AddedControlIds $Change)) {
                if (-not $Ribbon.SelectSingleNode("//*[@Id='$id']")) { return "command-bar standard ($($Change.row)): the added control $id is not on the $($Change.bar) bar" }
            }
        }
    }
    return $null
}

# Control ids a standard row or the theme change accounts for, so that a lost or a newly visible control they explain is not a
# failure. $BeforeControls / $Live are Get-LiveControls maps (what was there, what is there); $Applied are ids the merge recorded.
function Get-ExplainedControlIds([object[]] $Changes, $BeforeControls, $Live, [string[]] $Applied = @(), $BeforeAncestors = $null, $LiveAncestors = $null) {
    $set = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::Ordinal)
    foreach ($id in @($Applied | Where-Object { $_ })) { [void] $set.Add($id) }
    foreach ($change in $Changes) {
        switch ($change.kind) {
            # A hide of a container (a Group or Tab) takes every control below it: the recorded ancestor lists say which.
            'hide' { [void] $set.Add($change.location); foreach ($d in @(Get-ControlsUnder $BeforeControls $BeforeAncestors $change.location)) { [void] $set.Add($d) } }
            'remove' {
                foreach ($id in $change.customAction, $change.control | Where-Object { $_ }) { [void] $set.Add($id) }
                if ($change.control) { foreach ($d in @(Get-ControlsUnder $BeforeControls $BeforeAncestors $change.control)) { [void] $set.Add($d) } }
            }
            'unhide' {
                # the row's own location, never a name derived from the HideActionId
                if ($change.location) {
                    [void] $set.Add($change.location)
                    foreach ($d in @(Get-ControlsUnder $Live $LiveAncestors $change.location)) { [void] $set.Add($d) }
                }
            }
            'group' { [void] $set.Add($change.menu.id) }
            # an add row deploys its controls: they appear
            'add' { foreach ($id in @(Get-AddedControlIds $change)) { [void] $set.Add($id) } }
        }
    }
    return , $set
}

# -Verify for one table. Returns the failures. $BeforeControls is the Get-LiveControls map -Apply recorded (or $null: a before-list
# from before controls were recorded); with it, a visible control that went and a control that appeared, neither explained by a
# standard row or by the theme switch, fail (a hide that was lost makes a hidden control reappear).
function Test-LiveTable([string] $Table, [System.Xml.XmlNode] $Ribbon, [string[]] $Before = @(), [object[]] $Changes = @(), $BeforeControls = $null, [string[]] $Explained = @(), $BeforeAncestors = $null) {
    $failures = New-Object System.Collections.Generic.List[string]
    $ids = @(Get-LiveCommandIds $Ribbon)
    if ($ids.Count -eq 0) { $failures.Add('the effective ribbon could not be read (no command definitions)') }

    $old = @($Ribbon.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') } |
            Where-Object { $_.StartsWith('sprk.ThemeMenu.', [StringComparison]::Ordinal) -or $_.StartsWith('sprk.Global.ThemeMenu.', [StringComparison]::Ordinal) })
    if ($old.Count -gt 0) { $failures.Add("per-entity sprk.ThemeMenu.* node(s) are still in the ribbon: $(@($old | Select-Object -First 3) -join ', ')$(if ($old.Count -gt 3) { " (+$($old.Count - 3) more)" })") }

    $flyouts = @($Ribbon.SelectNodes('//*[local-name()="FlyoutAnchor"]') | Where-Object { Test-ThemeId $_.GetAttribute('Id') })
    $byBar = @{ HomepageGrid = @(); Form = @(); SubGrid = @(); unknown = @() }
    foreach ($f in $flyouts) { $byBar[(Get-ControlBar $f)] += $f }
    if ($byBar.SubGrid.Count -gt 0) { $failures.Add("a theme switch sits on a SubGrid bar ($($byBar.SubGrid[0].GetAttribute('Id'))); the switch never goes on a sub-grid") }
    foreach ($bar in 'HomepageGrid', 'Form') {
        if ($byBar[$bar].Count -eq 0) { $failures.Add("no theme switch on the $bar bar") }
        elseif ($byBar[$bar].Count -gt 1) { $failures.Add("two theme switches on the $bar bar ($(@($byBar[$bar] | ForEach-Object { $_.GetAttribute('Id') }) -join ', '))") }
    }
    foreach ($f in @($byBar.HomepageGrid + $byBar.Form | Where-Object { $_.GetAttribute('Id').StartsWith("sprk.ThemeSwitch.$Table.", [StringComparison]::Ordinal) })) {
        $command = $Ribbon.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='$($f.GetAttribute('Command'))']")
        $enableRef = if ($command) { $command.SelectSingleNode('.//*[local-name()="EnableRule"]') }
        $ruleId = if ($enableRef) { $enableRef.GetAttribute('Id') }
        $rule = if ($ruleId) { $Ribbon.SelectSingleNode("//*[local-name()='RuleDefinitions']//*[local-name()='EnableRule' and @Id='$ruleId']/*[local-name()='CustomRule']") }
        if (-not $rule -or $rule.GetAttribute('FunctionName') -ne 'Spaarke.Theme.isEnabled') { $failures.Add("$($f.GetAttribute('Id')): the switch command has no Spaarke.Theme.isEnabled enable rule") }
        foreach ($c in @($f) + @($f.SelectNodes('.//*[local-name()="Button"]'))) {
            if (-not $c.GetAttribute('ModernImage').StartsWith('$webresource:', [StringComparison]::Ordinal)) { $failures.Add("$($c.GetAttribute('Id')): no `$webresource: ModernImage, so the modern command bar shows a placeholder icon") }
        }
        foreach ($b in @($f.SelectNodes('.//*[local-name()="Button"]'))) {
            if (-not $Ribbon.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='$($b.GetAttribute('Command'))']//*[@FunctionName='Spaarke.Theme.setTheme']")) {
                $failures.Add("$($b.GetAttribute('Id')): its command does not call Spaarke.Theme.setTheme")
            }
        }
    }
    foreach ($change in $Changes) { $gap = Test-StandardChange $Ribbon $change; if ($gap) { $failures.Add($gap) } }
    foreach ($command in @($Before | Where-Object { $_ })) {
        if (-not (Test-ThemeId $command) -and $ids -notcontains $command) { $failures.Add("a command present before the import is gone: $command") }
    }
    if ($null -ne $BeforeControls) {
        $live = Get-LiveControls $Ribbon
        $explained = Get-ExplainedControlIds $Changes $BeforeControls $live $Explained $BeforeAncestors (Get-LiveAncestors $Ribbon)
        foreach ($id in @($BeforeControls.Keys)) {
            if (-not (Test-ThemeId $id) -and -not $live.Contains($id) -and -not $explained.Contains($id)) { $failures.Add("a control present before the import is gone and no standard row explains it: $id") }
        }
        foreach ($id in @($live.Keys)) {
            if (-not (Test-ThemeId $id) -and -not $BeforeControls.Contains($id) -and -not $explained.Contains($id)) {
                $failures.Add("a control is visible that was not before the import and no standard row or theme change explains it (an un-hidden control, or one added meanwhile): $id")
            }
        }
    }
    return , $failures
}

# -Verify for the application ribbon.
function Test-LiveApplication([System.Xml.XmlNode] $Ribbon, [string[]] $Before = @()) {
    $failures = New-Object System.Collections.Generic.List[string]
    $ids = @(Get-LiveCommandIds $Ribbon)
    if ($ids.Count -eq 0) { $failures.Add('the application ribbon could not be read (no command definitions)') }
    $theme = @($Ribbon.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') } | Where-Object { Test-ThemeId $_ })
    if ($theme.Count -gt 0) { $failures.Add("theme node(s) are still in the application ribbon: $(@($theme | Select-Object -First 3) -join ', ')") }
    foreach ($command in @($Before | Where-Object { $_ })) {
        if (-not (Test-ThemeId $command) -and $ids -notcontains $command) { $failures.Add("a command present before the import is gone: $command") }
    }
    return , $failures
}

# A before-list entry is either the old shape (an array of command ids) or { commands, controls, explained }.
function ConvertTo-BeforeEntry($Value) {
    $entry = [pscustomobject] @{ Commands = @(); Controls = $null; Explained = @(); Ancestors = $null }
    if ($null -eq $Value) { return $entry }
    if ($Value -is [System.Collections.IDictionary] -or $Value -is [pscustomobject]) {
        $get = { param($name) if ($Value -is [System.Collections.IDictionary]) { $Value[$name] } else { $Value.$name } }
        $entry.Commands = @(& $get 'commands' | Where-Object { $_ })
        $controls = & $get 'controls'
        if ($null -ne $controls) {
            $map = [ordered] @{}
            if ($controls -is [System.Collections.IDictionary]) { foreach ($k in @($controls.Keys)) { $map[$k] = [string] $controls[$k] } }
            else { foreach ($p in @($controls.PSObject.Properties)) { $map[$p.Name] = [string] $p.Value } }
            $entry.Controls = $map
        }
        $entry.Explained = @(& $get 'explained' | Where-Object { $_ })
        $ancestors = & $get 'ancestors'
        if ($null -ne $ancestors) {
            $chains = [ordered] @{}
            if ($ancestors -is [System.Collections.IDictionary]) { foreach ($k in @($ancestors.Keys)) { $chains[$k] = [string[]] @($ancestors[$k]) } }
            else { foreach ($p in @($ancestors.PSObject.Properties)) { $chains[$p.Name] = [string[]] @($p.Value) } }
            $entry.Ancestors = $chains
        }
    }
    else { $entry.Commands = @($Value | Where-Object { $_ }) }
    return $entry
}

function Invoke-Verify($Tables, $Standard, [System.Collections.IDictionary] $BeforeByTable) {
    $token = if ($script:LiveDir) { $null } else { Get-DvToken }
    $failed = 0
    foreach ($table in $Tables) {
        $entry = ConvertTo-BeforeEntry $(if ($BeforeByTable -and $BeforeByTable.Contains($table)) { $BeforeByTable[$table] })
        $changes = (Get-CommandBarChanges $Standard $table).Apply
        $failures = Test-LiveTable $table (Get-LiveRibbon $table $token) $entry.Commands $changes $entry.Controls $entry.Explained $entry.Ancestors
        if ($failures.Count -eq 0) { Write-Host "[PASS] ${table}: one switch on the HomepageGrid and Form bars, none on a SubGrid$(if ($changes.Count) { "; $($changes.Count) command-bar change(s) in place" })$(if ($entry.Commands.Count) { "; all $($entry.Commands.Count) before-commands present" })$(if ($null -ne $entry.Controls) { "; all $($entry.Controls.Count) before-controls accounted for" })" }
        else { $failed++; foreach ($f in $failures) { Write-Host "[FAIL] ${table}: $f" -ForegroundColor Red } }
    }
    $beforeApp = @((ConvertTo-BeforeEntry $(if ($BeforeByTable -and $BeforeByTable.Contains('(application)')) { $BeforeByTable['(application)'] })).Commands)
    $appFailures = Test-LiveApplication (Get-LiveApplicationRibbon $token) $beforeApp
    if ($appFailures.Count -eq 0) { Write-Host "[PASS] (application): no theme node$(if ($beforeApp.Count) { "; all $($beforeApp.Count) before-commands present" })" }
    else { $failed++; foreach ($f in $appFailures) { Write-Host "[FAIL] (application): $f" -ForegroundColor Red } }
    return $failed
}

# -- Apply ---------------------------------------------------------------------------------------------------------------

# Every function on the -Apply path returns exactly what it is documented to return: pac prints a lot, and anything a native
# command writes to the pipeline would become part of a function's return value (and make `exit (array)` exit 0), so native and
# child-script output goes to the host.
function Invoke-Pac([string[]] $Arguments) {
    & $script:PacExe @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "pac $($Arguments[0..1] -join ' ') failed ($LASTEXITCODE)." }
}

function Export-UnpackedSolution([string] $Name, [string] $Dir) {
    $zip = Join-Path $Dir "$Name.zip"
    $unpacked = Join-Path $Dir "$Name.unpacked"
    Invoke-Pac @('solution', 'export', '--environment', $script:EnvUrl, '--name', $Name, '--path', $zip, '--overwrite') | Out-Host
    Invoke-Pac @('solution', 'unpack', '--zipfile', $zip, '--folder', $unpacked, '--packagetype', 'Unmanaged', '--allowDelete', 'true') | Out-Host
    return $unpacked
}

function Invoke-ExportCurrentCheck([string] $UnpackedDir, [string] $Token) {
    @(& (Join-Path (Split-Path -Parent $script:Here) 'Test-RibbonExportCurrent.ps1') -EnvironmentUrl $script:EnvUrl -Token $Token -UnpackedDir $UnpackedDir)
}

function Invoke-ScopedImport([string] $Zip, [string] $Solution, [switch] $AllowPendingCollateral) {
    $repoRoot = (& git -C $script:Here rev-parse --show-toplevel).Trim()
    & (Join-Path $repoRoot 'scripts/Import-SolutionScoped.ps1') -EnvironmentUrl $script:EnvUrl -ZipPath $Zip -SolutionUniqueName $Solution -AllowPendingCollateral:$AllowPendingCollateral | Out-Host
}

# The application ribbon's own stale-export guard (Test-RibbonExportCurrent.ps1 reads per-table folders only): a sprk.*
# command the live application ribbon has and the export lacks would be deleted by the import. -IgnoreTheme: the merged
# content, which has deliberately lost the theme action.
function Test-ApplicationExportCurrent([xml] $Export, [xml] $Live, [switch] $IgnoreTheme) {
    $have = @(Get-CommandIds $Export.DocumentElement)
    @(Get-LiveCommandIds $Live | Where-Object { $_.StartsWith('sprk.', [StringComparison]::Ordinal) -and $have -notcontains $_ -and -not ($IgnoreTheme -and (Test-ThemeId $_)) } |
            ForEach-Object { "(application): command $_ missing" })
}

# The export-current check run on MERGED content: a line about a theme id (the merge replaced it) or an id a command-bar change
# deliberately touched is expected; anything else is something the merge would delete or overwrite. A line this cannot read stays.
function Select-UnexplainedGaps([string[]] $Lines, [string[]] $Touched = @()) {
    foreach ($line in @($Lines | Where-Object { $_ })) {
        if ($line -cmatch '^[^:]+: (?:.+ )?(?<id>\S+) (?:missing|changed)(?:\s|$)' -and ((Test-ThemeId $Matches.id) -or $Touched -contains $Matches.id)) { continue }
        $line
    }
}

# A ribbon-only package (the unpacked layout pac solution pack reads) holding each listed table as an entity shell with its
# exported RibbonDiff. Tables found in none of the exports are returned in Missing; nothing is built for them. The staging folder
# is emptied first: a reused -WorkDir must not carry a table an earlier run put there.
function New-RibbonPackage([string[]] $SourceDirs, [string[]] $Tables, [string] $Staging, [string] $UniqueName) {
    if ((Split-Path -Leaf $Staging) -notlike '*.unpacked') { throw "Refusing to clear '$Staging': a staging folder is named <solution>.unpacked." }
    if (Test-Path -LiteralPath $Staging) { Remove-Item -LiteralPath $Staging -Recurse -Force }
    $missing = New-Object System.Collections.Generic.List[string]
    $shells = New-Object System.Collections.Generic.List[object]
    foreach ($table in $Tables) {
        $folder = $null
        foreach ($dir in $SourceDirs) {
            $entities = Join-Path $dir 'Entities'
            if (-not (Test-Path -LiteralPath $entities)) { continue }
            $folder = Get-ChildItem -LiteralPath $entities -Directory | Where-Object { $_.Name.ToLowerInvariant() -eq $table } | Select-Object -First 1
            if ($folder) { break }
        }
        if (-not $folder) { $missing.Add($table); continue }
        $target = Join-Path $Staging "Entities/$($folder.Name)"
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        $diffPath = Join-Path $folder.FullName 'RibbonDiff.xml'
        if (Test-Path -LiteralPath $diffPath) { Copy-Item -LiteralPath $diffPath -Destination (Join-Path $target 'RibbonDiff.xml') -Force }
        else { Save-RibbonXml (New-EmptyRibbonDiff) (Join-Path $target 'RibbonDiff.xml') }
        [xml] $source = Get-Content -Raw -LiteralPath (Join-Path $folder.FullName 'Entity.xml')
        $name = $source.DocumentElement.SelectSingleNode('Name')
        $shell = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<Entity xmlns:xsi=`"http://www.w3.org/2001/XMLSchema-instance`">`n" +
            "  <Name LocalizedName=`"$([Security.SecurityElement]::Escape($name.GetAttribute('LocalizedName')))`" OriginalName=`"$([Security.SecurityElement]::Escape($name.GetAttribute('OriginalName')))`">$($name.InnerText)</Name>`n" +
            "  <EntityInfo>`n    <entity Name=`"$($name.InnerText)`" unmodified=`"1`">`n      <attributes />`n    </entity>`n  </EntityInfo>`n  <RibbonDiffXml />`n</Entity>`n"
        [IO.File]::WriteAllText((Join-Path $target 'Entity.xml'), $shell, (New-Object System.Text.UTF8Encoding($false)))
        $shells.Add([pscustomobject] @{ Table = $table; Folder = $folder.Name; SchemaName = $name.InnerText.ToLowerInvariant() })
    }
    if ($missing.Count -eq 0) {
        $other = Join-Path $Staging 'Other'
        New-Item -ItemType Directory -Force -Path $other | Out-Null
        [IO.File]::WriteAllText((Join-Path $other 'Customizations.xml'),
            "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<ImportExportXml xmlns:xsi=`"http://www.w3.org/2001/XMLSchema-instance`">`n  <Entities />`n  <Roles />`n  <Workflows />`n  <FieldSecurityProfiles />`n  <Templates />`n  <EntityMaps />`n  <EntityRelationships />`n  <OrganizationSettings />`n  <optionsets />`n  <CustomControls />`n  <EntityDataProviders />`n  <Languages>`n    <Language>1033</Language>`n  </Languages>`n</ImportExportXml>`n",
            (New-Object System.Text.UTF8Encoding($false)))
        # The publisher block comes from a fresh export, never a checked-in copy (the publisher can change on the environment).
        [xml] $solution = Get-Content -Raw -LiteralPath (Join-Path $SourceDirs[0] 'Other/Solution.xml')
        $manifest = $solution.DocumentElement.SelectSingleNode('SolutionManifest')
        $manifest.SelectSingleNode('UniqueName').InnerText = $UniqueName
        $manifest.SelectSingleNode('Version').InnerText = '1.0.0.0'
        $names = $manifest.SelectSingleNode('LocalizedNames'); $names.RemoveAll()
        $label = $solution.CreateElement('LocalizedName'); $label.SetAttribute('description', 'Spaarke Theme Switch Ribbons'); $label.SetAttribute('languagecode', '1033'); [void] $names.AppendChild($label)
        $descriptions = $manifest.SelectSingleNode('Descriptions'); $descriptions.RemoveAll()
        $note = $solution.CreateElement('Description'); $note.SetAttribute('description', 'Generated by Set-ThemeSwitchRibbon.ps1: the Light/Dark Theme switch and command-bar standard on each listed table. Ribbon only.'); $note.SetAttribute('languagecode', '1033'); [void] $descriptions.AppendChild($note)
        $components = $manifest.SelectSingleNode('RootComponents'); $components.RemoveAll()
        foreach ($shell in $shells) {
            $c = $solution.CreateElement('RootComponent'); $c.SetAttribute('type', '1'); $c.SetAttribute('schemaName', $shell.SchemaName); $c.SetAttribute('behavior', '2'); [void] $components.AppendChild($c)
        }
        $manifest.SelectSingleNode('MissingDependencies').RemoveAll()
        Save-RibbonXml $solution (Join-Path $other 'Solution.xml')
    }
    [pscustomobject] @{ Missing = $missing.ToArray(); Shells = $shells.ToArray() }
}

# Returns exactly one value: the exit code (0 applied and verified, 1 applied but verify failed). Throws before any import on a
# refusal.
function Invoke-ThemeSwitchApply($Config, $Standard, [string] $TemplatePath, [string[]] $Solutions, [string] $ApplicationSolution, [string] $RibbonSolution, [string] $WorkDir, [switch] $AllowPendingCollateral) {
    if ($script:LiveDir) { throw '-LiveRibbonDir is for offline -Verify and dry runs. -Apply exports and imports on the environment, so its checks must read the environment too: nothing was done.' }
    Assert-NotStagingSolution $Solutions $RibbonSolution 'the solution list'
    $token = Get-DvToken
    $tables = $Config.Tables
    Write-Host "APPLY to $script:EnvUrl`: $($tables.Count) table(s) from $($Solutions -join ', '), application ribbon from $ApplicationSolution, package $RibbonSolution. Work folder: $WorkDir"

    # 1. The live command and control lists before anything changes, and the check that every table has the two groups the switch
    #    goes into (a table without one would get a switch that never renders).
    $beforeByTable = [ordered] @{}
    $noGroup = New-Object System.Collections.Generic.List[string]
    foreach ($table in $tables) {
        $ribbon = Get-LiveRibbon $table $token
        $beforeByTable[$table] = [ordered] @{ commands = @(Get-LiveCommandIds $ribbon); controls = (Get-LiveControls $ribbon); ancestors = (Get-LiveAncestors $ribbon); explained = @() }
        foreach ($group in @(Get-MissingActionGroups $ribbon $table)) { $noGroup.Add("${table}: $group") }
    }
    $beforeByTable['(application)'] = @(Get-LiveCommandIds (Get-LiveApplicationRibbon $token))
    $beforePath = Join-Path $WorkDir 'before.json'
    $beforeByTable | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $beforePath -Encoding utf8
    Write-Host "Recorded the live before-list: $beforePath"
    if ($noGroup.Count -gt 0) { throw "The live ribbon of these table(s) lacks the command-bar group the switch goes in, so it cannot be placed: $($noGroup -join '; '). Remove the table from theme-switch.tables.json or fix its ribbon. Nothing was imported." }

    # 2. Export fresh, build the package, check everything. Nothing is imported unless all of it passes.
    $applicationDir = Export-UnpackedSolution $ApplicationSolution $WorkDir
    $sourceDirs = @(foreach ($solution in $Solutions) { Export-UnpackedSolution $solution $WorkDir })
    $staging = Join-Path $WorkDir "$RibbonSolution.unpacked"
    $package = New-RibbonPackage $sourceDirs $tables $staging $RibbonSolution
    if ($package.Missing.Count -gt 0) { throw "Table(s) in none of the exported solution(s) ($($Solutions -join ', ')): $($package.Missing -join ', '). Nothing was imported." }
    $lost = @(Invoke-ExportCurrentCheck $staging $token)
    if ($lost.Count -gt 0) { throw "The export lacks, or holds an older version of, what the environment holds ($($lost -join '; ')); importing it would delete them. Nothing was imported." }
    $applicationFile = Join-Path $applicationDir 'Other/RibbonCustomization.xml'
    [xml] $applicationRibbon = Get-Content -Raw -LiteralPath $applicationFile
    $lostApplication = @(Test-ApplicationExportCurrent $applicationRibbon (Get-LiveApplicationRibbon $token))
    if ($lostApplication.Count -gt 0) { throw "The application ribbon export lacks what the environment holds ($($lostApplication -join '; ')); importing it would delete them. Nothing was imported." }

    # 3. Merge (still nothing imported; a merge that would drop a command or a control throws here).
    $touched = New-Object System.Collections.Generic.List[string]
    foreach ($table in $tables) {
        $diffPath = Join-Path $staging "Entities/$(($package.Shells | Where-Object Table -eq $table).Folder)/RibbonDiff.xml"
        [xml] $doc = Get-Content -Raw -LiteralPath $diffPath
        $changes = Get-CommandBarChanges $Standard $table
        foreach ($w in $changes.Waiting) { Write-Host "  $(Format-SkippedChange $table $w)" -ForegroundColor Yellow }
        $result = Merge-TableRibbonDiff $doc $table $TemplatePath $changes.Apply
        Save-RibbonXml $doc $diffPath
        $beforeByTable[$table].explained = @($result.Touched)
        foreach ($id in $result.Touched) { $touched.Add($id) }
        Write-Host "  $($table.PadRight(30)) removed $($result.Removed.Count) theme node(s), added $($result.Added.Count)"
    }
    $applicationResult = Merge-ApplicationRibbonDiff $applicationRibbon
    Save-RibbonXml $applicationRibbon $applicationFile
    Write-Host "  (application) removed: $($applicationResult.Removed -join ', ')"
    $beforeByTable | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $beforePath -Encoding utf8

    # The export-current check again, on the MERGED content, right before it is packed: it must still hold everything the
    # environment holds, apart from the theme nodes and what a command-bar change deliberately touched.
    $token = Get-DvToken   # the exports and merge take 15-20 minutes; do not run these reads on the token taken before them
    $mergedGaps = @(Select-UnexplainedGaps (Invoke-ExportCurrentCheck $staging $token) $touched.ToArray())
    if ($mergedGaps.Count -gt 0) { throw "The merged package lacks, or holds a different version of, what the environment holds ($($mergedGaps -join '; ')); importing it would delete or overwrite them. Nothing was imported." }
    $mergedApplicationGaps = @(Test-ApplicationExportCurrent $applicationRibbon (Get-LiveApplicationRibbon $token) -IgnoreTheme)
    if ($mergedApplicationGaps.Count -gt 0) { throw "The merged application ribbon lacks what the environment holds ($($mergedApplicationGaps -join '; ')); importing it would delete them. Nothing was imported." }

    # 4. Pack BOTH packages, then import them (D-83: each import publishes only its own solution's components). A pack failure
    #    leaves nothing imported; an import failure names what already went in.
    $packed = @(foreach ($p in @(@{ Name = $RibbonSolution; Folder = $staging }, @{ Name = $ApplicationSolution; Folder = $applicationDir })) {
            $zip = Join-Path $WorkDir "$($p.Name).merged.zip"
            Invoke-Pac @('solution', 'pack', '--zipfile', $zip, '--folder', $p.Folder, '--packagetype', 'Unmanaged') | Out-Host
            [pscustomobject] @{ Name = $p.Name; Zip = $zip }
        })
    $done = New-Object System.Collections.Generic.List[string]
    foreach ($p in $packed) {
        try { Invoke-ScopedImport $p.Zip $p.Name -AllowPendingCollateral:$AllowPendingCollateral | Out-Host }
        catch {
            # Import-SolutionScoped.ps1 imports first and publishes second. Its publish-step failures say the solution is already
            # imported and print the `-PublishOnly` resume command; a failure before the import (pre-flight, pac) prints neither.
            $imported = $_.Exception.Message -cmatch '-PublishOnly'
            $notYet = @($packed | Where-Object { $done -notcontains $_.Name -and -not ($imported -and $_.Name -eq $p.Name) } | ForEach-Object { $_.Name })
            $doneText = if ($done.Count) { $done -join ', ' } else { 'none' }
            if ($imported) {
                throw "Scoped import of $($p.Name) failed AT THE PUBLISH STEP: $($_.Exception.Message) $($p.Name) IS imported (do not import it again), its publish is pending: resume it with scripts/Import-SolutionScoped.ps1 -EnvironmentUrl $script:EnvUrl -SolutionUniqueName $($p.Name) -PublishOnly (the message above carries the full command). Imports completed: $doneText. Imported, publish pending: $($p.Name). Not imported: $(if ($notYet.Count) { $notYet -join ', ' } else { 'none' }). After the resume, re-run -Apply for any solution not imported: it exports fresh and is idempotent."
            }
            throw "Scoped import of $($p.Name) failed: $($_.Exception.Message) Imports completed: $doneText. Not imported: $($notYet -join ', '). Re-run -Apply: it exports fresh and is idempotent."
        }
        $done.Add($p.Name)
    }

    # 5. Verify, retrying while the effective ribbon catches up with the publish.
    $failed = Invoke-Verify $tables $Standard $beforeByTable
    $attempt = 1
    foreach ($delay in @(15, 30, 45, 60, 30)) {
        if ($failed -eq 0) { break }
        Write-Host "Verify attempt $attempt failed on $failed table(s); the effective ribbon can lag the publish - retrying in $delay s." -ForegroundColor Yellow
        Start-Sleep -Seconds $delay
        $attempt++
        $failed = Invoke-Verify $tables $Standard $beforeByTable
    }
    if ($failed -gt 0) { Write-Host "APPLIED, but VERIFY FAILED on $failed table(s) after $attempt attempts - see above." -ForegroundColor Red; return 1 }
    Write-Host 'APPLIED and VERIFIED.' -ForegroundColor Green
    return 0
}

# The process exit code from a function's output: exactly one integer, or 2 (`exit` of an array would otherwise exit 0).
function Resolve-ExitCode($Result) {
    $values = @($Result)
    if ($values.Count -ne 1 -or $values[0] -isnot [int]) {
        Write-Host "INTERNAL ERROR: expected one exit code, got $($values.Count) value(s); treating it as a failure." -ForegroundColor Red
        return 2
    }
    return [int] $values[0]
}

# -- Dry run ---------------------------------------------------------------------------------------------------------------

function Invoke-ThemeSwitchDryRun($Config, $Standard, [string] $TemplatePath) {
    $problems = New-Object System.Collections.Generic.List[string]
    Write-Host "DRY RUN - nothing is written. $($Config.Tables.Count) table(s) in theme-switch.tables.json."

    $sample = Get-ThemeSwitchFragment $Config.Tables[0] $TemplatePath
    foreach ($f in (Test-ThemeSwitchFragment $sample $Config.Tables[0])) { $problems.Add("template: $f") }
    foreach ($table in $Config.Tables) {
        $doc = New-EmptyRibbonDiff
        try { [void] (Merge-TableRibbonDiff $doc $table $TemplatePath) } catch { $problems.Add("template does not merge for ${table}: $($_.Exception.Message)") }
    }
    Write-Host "Template: $(if ($problems.Count -eq 0) { 'valid; expands and merges for every listed table' } else { 'INVALID' })"

    $skipped = 0; $applied = 0; $addRows = 0
    foreach ($table in $Config.Tables) {
        $changes = Get-CommandBarChanges $Standard $table
        $applied += $changes.Apply.Count
        foreach ($w in $changes.Waiting) { $skipped++; Write-Host "  $(Format-SkippedChange $table $w)" -ForegroundColor Yellow }
        # An add row's fragment must hold its CustomActions and everything they name: merged into an empty RibbonDiff here.
        $adds = @($changes.Apply | Where-Object { $_.kind -eq 'add' })
        $addRows += $adds.Count
        if ($adds.Count -gt 0) {
            try { [void] (Merge-TableRibbonDiff (New-EmptyRibbonDiff) $table $TemplatePath $adds) } catch { $problems.Add("an add row does not merge for ${table}: $($_.Exception.Message)") }
        }
    }
    Write-Host "Command-bar standard: $applied change(s) to apply, $skipped skipped (waiting for another project's agreement)."
    if ($addRows -gt 0) { Write-Host "Add rows: $addRows; each fragment holds its CustomActions and the commands, rules and labels they name." }

    # Leftover theme nodes in the checked-in sources. SpaarkeMaster's exports are re-exported from dev by task 041.
    $repoRoot = (& git -C $script:Here rev-parse --show-toplevel).Trim()
    $files = @(& git -C $repoRoot grep -l -F -e 'sprk.ThemeMenu.' -- '*.xml' ':!projects/**' ':!tests/**' ':!infrastructure/dataverse/ribbon/ThemeSwitch/**' | Where-Object { $_ })
    $pending = @($files | Where-Object { $_ -like 'src/dataverse/solutions/SpaarkeMaster/Entities/*' })
    foreach ($f in @($files | Where-Object { $_ -notlike 'src/dataverse/solutions/SpaarkeMaster/Entities/*' })) { $problems.Add("stale theme ribbon source still holds sprk.ThemeMenu.* nodes: $f") }
    Write-Host "Checked-in ribbon sources with sprk.ThemeMenu.* nodes outside this folder: $($files.Count - $pending.Count) stale; $($pending.Count) SpaarkeMaster RibbonDiff export(s) pending the task 041 re-export."
    $global = @(& git -C $repoRoot grep -l -F -e 'sprk.Global.ThemeMenu.' -- '*.xml' ':!projects/**' ':!tests/**' ':!infrastructure/dataverse/ribbon/ThemeSwitch/**' | Where-Object { $_ })
    if ($global.Count -gt 0) { Write-Host "Application ribbon snapshot(s) still showing the global theme action (removed on dev by -Apply; refresh after task 041): $($global -join ', ')" }

    if ($script:LiveDir -or $script:EnvUrl) {
        Write-Host "Live theme nodes ($(if ($script:LiveDir) { "fixtures in $script:LiveDir" } else { "RetrieveEntityRibbon on $script:EnvUrl, read-only" })):"
        $token = if ($script:LiveDir) { $null } else { Get-DvToken }
        foreach ($table in $Config.Tables) {
            $ribbon = Get-LiveRibbon $table $token
            foreach ($group in @(Get-MissingActionGroups $ribbon $table)) { $problems.Add("${table}: the live ribbon has no $group group, so the switch cannot be placed there") }
            $ids = @($ribbon.SelectNodes('//*[local-name()="FlyoutAnchor"]') | ForEach-Object { $_.GetAttribute('Id') } | Where-Object { Test-ThemeId $_ })
            $old = @($ids | Where-Object { -not $_.StartsWith('sprk.ThemeSwitch.', [StringComparison]::Ordinal) }).Count
            Write-Host ("  {0,-30} per-entity menus {1}, ThemeSwitch menus {2}" -f $table, $old, ($ids.Count - $old))
        }
        $app = Get-LiveApplicationRibbon $token
        $appTheme = @($app.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') } | Where-Object { Test-ThemeId $_ })
        Write-Host "  (application)                  theme node(s): $($appTheme.Count)"
    }

    if ($problems.Count -gt 0) {
        foreach ($p in $problems) { Write-Host "[FAIL] $p" -ForegroundColor Red }
        Write-Host "DRY RUN FAILED: $($problems.Count) problem(s)." -ForegroundColor Red
        return 1
    }
    Write-Host 'DRY RUN PASSED.' -ForegroundColor Green
    return 0
}

# -- Main ------------------------------------------------------------------------------------------------------------------

# The Solution guard: a ribbon is never imported through SpaarkeCore. pwsh -File passes -Solutions A,B as one string: split on commas.
function Assert-NoSpaarkeCore([string[]] $Names, [string] $Source) {
    $named = @($Names | ForEach-Object { "$_" -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($named -contains 'SpaarkeCore') { throw "Never import a ribbon through SpaarkeCore (ribbon-edit skill); $Source names it." }
}

# The ribbon-only solution this script generates is never a source: it holds only the listed tables' RibbonDiffs as of the last run, so
# a table missing from it, or one it holds stale, would be exported as if it were the environment's current ribbon.
function Assert-NotStagingSolution([string[]] $Names, [string] $Staging, [string] $Source) {
    $named = @($Names | ForEach-Object { "$_" -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    $staged = @(@($Staging, 'SpaarkeThemeSwitchRibbons') | Where-Object { $_ } | Select-Object -Unique)
    foreach ($name in $named) {
        if ($staged -contains $name) { throw "$Source names '$name', the solution this script generates and imports its ribbon-only package into; it is never a source of a table's current ribbon. Nothing was exported or imported." }
    }
}

# Dot-sourcing (the tests) loads the functions only.
if ($MyInvocation.InvocationName -eq '.') { return }

if ($Apply -and $Verify) { throw 'Use -Apply OR -Verify (-Apply runs -Verify itself).' }
if (($Apply -or $Verify) -and -not $EnvironmentUrl -and -not ($Verify -and $LiveRibbonDir)) { throw '-EnvironmentUrl is required for -Apply and -Verify.' }
if ($Apply -and $LiveRibbonDir) { throw '-LiveRibbonDir is for offline -Verify and dry runs. -Apply exports and imports on the environment, so its checks must read the environment too.' }
Assert-NoSpaarkeCore (@($Solutions) + $ApplicationSolution + $RibbonSolution) '-Solutions, -ApplicationSolution or -RibbonSolution'
if ($Solutions) { $Solutions = @($Solutions | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
if ($EnvironmentUrl) { $script:EnvUrl = $EnvironmentUrl.TrimEnd('/') }
if ($LiveRibbonDir) { $script:LiveDir = $LiveRibbonDir }
if (-not $TablesPath) { $TablesPath = Join-Path $PSScriptRoot 'theme-switch.tables.json' }
if (-not $StandardPath) { $StandardPath = Join-Path $PSScriptRoot 'command-bar-standard.json' }
if (-not $TemplatePath) { $TemplatePath = Join-Path $PSScriptRoot 'theme-switch.template.xml' }

$config = Read-ThemeSwitchTables $TablesPath
if (-not $Solutions) { $Solutions = $config.SourceSolutions }
Assert-NoSpaarkeCore $Solutions 'the solution list (-Solutions or sourceSolutions of theme-switch.tables.json)'
Assert-NotStagingSolution $Solutions $RibbonSolution 'the solution list (-Solutions or sourceSolutions of theme-switch.tables.json)'
$standard = Read-CommandBarStandard $StandardPath (Join-Path $PSScriptRoot 'command-bar-standard.schema.json') $config.Tables

if ($Verify) {
    $beforeByTable = $null
    if ($BeforeList) {
        $beforeByTable = @{}
        (Get-Content -Raw -LiteralPath $BeforeList | ConvertFrom-Json -Depth 20).PSObject.Properties | ForEach-Object { $beforeByTable[$_.Name] = $_.Value }
    }
    $failed = Invoke-Verify $config.Tables $standard $beforeByTable
    if ($failed -gt 0) { Write-Host "VERIFY FAILED on $failed table(s)." -ForegroundColor Red; exit 1 }
    Write-Host 'VERIFY PASSED.' -ForegroundColor Green
    exit 0
}

if (-not $Apply) { exit (Resolve-ExitCode @(Invoke-ThemeSwitchDryRun $config $standard $TemplatePath)) }

if (-not $WorkDir) { $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ('theme-switch-ribbon-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
$script:PacExe = (Get-Command pac -CommandType Application -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.cmd', '.exe', '.bat' } | Select-Object -First 1).Source
if (-not $script:PacExe) { throw 'pac CLI not found: need pac.cmd or pac.exe on PATH.' }
# The exit code is explicit: exactly one integer from Invoke-ThemeSwitchApply, else 2.
exit (Resolve-ExitCode @(Invoke-ThemeSwitchApply $config $standard $TemplatePath $Solutions $ApplicationSolution $RibbonSolution $WorkDir -AllowPendingCollateral:$AllowPendingCollateral))
