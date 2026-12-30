<#
.SYNOPSIS
    Merges ip-create-surfaces.json into ONE IP table's RibbonDiff.xml: routes the platform "New" to the Create IP Right wizard and
    hides the subgrid Add / Delete that would write an IP row outside the BFF (spaarke-ip-module-r1 task 042; FR-25, DEF-19 #4021).
    Hiding a command is a UX steer, not enforcement: the BFF write path owns every invariant (ADR-002, FR-07).

.DESCRIPTION
    Pure file transformation: reads the config and a RibbonDiff.xml (a FRESH export of the table, or the SpaarkeMaster copy) and calls
    no environment. DRY RUN BY DEFAULT: without -Apply it reports what it would change and writes nothing. -Apply writes -Out (a
    temporary file beside it is checked first; a failed check THROWS and leaves -Out as it was). Importing the result into an
    environment is a separate, owner-approved live step (ribbon-edit skill: export, merge, import, publish).

    For -Entity with wizardNew:
      * hides the platform New on the home grid (Mscrm.HomepageGrid.<t>.NewRecord), the form (Mscrm.Form.<t>.NewRecord and
        Mscrm.Form.<t>.SaveAndNew) and the subgrid (Mscrm.SubGrid.<t>.AddNewStandard and Mscrm.SubGrid.<t>.NewRecord);
      * adds a Spaarke "New <label>" button: on the form after Refresh (MainTab.ModernClient, Sequence 18), on the home grid first
        (MainTab.Management, Sequence 5) when gridButton, and on the subgrid (MainTab.Management, Sequence 5) when subgridButton.
        Every command carries sprk.CreatePrivilege.<t>.DisplayRule (Create at Basic depth), as every create button does (task 180).
      * hides the subgrid Add Existing (Mscrm.SubGrid.<t>.AddExistingStandard), with no replacement, when hideAddExisting.
    For -Entity with hideWrites: hides the subgrid Add New / Add Existing / New, the New of the home grid and of the form (New and
    Save & New) and every Delete (Mscrm.Form.<t>.Delete,
    Mscrm.HomepageGrid.<t>.DeleteMenu, Mscrm.SubGrid.<t>.Delete, Mscrm.SubGrid.<t>.BulkDelete), with no replacement.

    Idempotent: every earlier sprk.IpCreate.* node is removed first, and a hide whose Location is already hidden is not added twice.
    LIVE CHECK before an import: the Location ids above follow the platform's naming (the same family native-create-surfaces.json
    uses); confirm each against RetrieveEntityRibbon for the table in the target environment.

.PARAMETER RibbonDiff  The table's RibbonDiff.xml.
.PARAMETER Entity      A table of ip-create-surfaces.json.
.PARAMETER Out         Where -Apply writes the merged file (normally back over -RibbonDiff).
.PARAMETER Apply       Write -Out. Without it nothing is written.
.PARAMETER Config      Defaults to ip-create-surfaces.json beside this script.

.EXAMPLE
    pwsh ./Merge-IpCreateRibbon.ps1 -RibbonDiff ./export/Entities/sprk_ipright/RibbonDiff.xml -Entity sprk_ipright            # dry run
    pwsh ./Merge-IpCreateRibbon.ps1 -RibbonDiff ./export/Entities/sprk_ipright/RibbonDiff.xml -Entity sprk_ipright -Out ./export/Entities/sprk_ipright/RibbonDiff.xml -Apply
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $RibbonDiff,
    [Parameter(Mandatory)] [string] $Entity,
    [string] $Out,
    [switch] $Apply,
    [string] $Config = (Join-Path $PSScriptRoot 'ip-create-surfaces.json')
)

$ErrorActionPreference = 'Stop'
if ($Apply -and -not $Out) { throw '-Apply needs -Out.' }

$cfg = Get-Content -Raw -LiteralPath $Config | ConvertFrom-Json
$entry = @($cfg.tables | Where-Object { $_.table -eq $Entity }) | Select-Object -First 1
if (-not $entry) { throw "$Entity is not a table of $Config." }

[xml] $ribbon = Get-Content -Raw -LiteralPath $RibbonDiff
$root = $ribbon.DocumentElement
if ($root.LocalName -ne 'RibbonDiffXml') { throw "Expected a RibbonDiffXml root in $RibbonDiff, found '$($root.LocalName)'." }

function Get-CommandIds([xml] $doc) {
    @($doc.SelectNodes('//*[local-name()="CommandDefinition"]') | ForEach-Object { $_.GetAttribute('Id') }) | Sort-Object
}
function Get-OrCreateChild([System.Xml.XmlElement] $parent, [string] $name) {
    $child = $parent.SelectSingleNode("*[local-name()='$name']")
    if (-not $child) {
        $child = $parent.OwnerDocument.CreateElement($name, $parent.NamespaceURI)
        [void] $parent.AppendChild($child)
    }
    return $child
}
function Add-Fragment([System.Xml.XmlElement] $parent, [string] $xml) {
    $fragment = New-Object System.Xml.XmlDocument
    $fragment.LoadXml($xml)
    [void] $parent.AppendChild($parent.OwnerDocument.ImportNode($fragment.DocumentElement, $true))
}
function Esc([string] $text) { [System.Security.SecurityElement]::Escape($text) }

$before = Get-CommandIds $ribbon
$t = $Entity
$customActions = Get-OrCreateChild $root 'CustomActions'
$commandDefinitions = Get-OrCreateChild $root 'CommandDefinitions'
$ruleDefinitions = Get-OrCreateChild $root 'RuleDefinitions'
$displayRules = Get-OrCreateChild $ruleDefinitions 'DisplayRules'
$locLabels = Get-OrCreateChild $root 'LocLabels'

# Idempotent: drop every earlier sprk.IpCreate node first.
foreach ($section in @($customActions, $commandDefinitions, $locLabels)) {
    foreach ($node in @($section.ChildNodes)) {
        if ($node -is [System.Xml.XmlElement] -and $node.GetAttribute('Id').StartsWith('sprk.IpCreate.')) { [void] $section.RemoveChild($node) }
    }
}

# A hide, once per Location (an existing hide of the same Location, under any id, is kept and not repeated).
$hidden = New-Object System.Collections.Generic.List[string]
function Add-Hide([string] $location) {
    foreach ($existing in @($customActions.SelectNodes("*[local-name()='HideCustomAction']"))) {
        if ($existing.GetAttribute('Location') -eq $location) { return }
    }
    $hide = $ribbon.CreateElement('HideCustomAction', $customActions.NamespaceURI)
    $hide.SetAttribute('HideActionId', "sprk.$location.Hide")
    $hide.SetAttribute('Location', $location)
    [void] $customActions.AppendChild($hide)
    $hidden.Add($location)
}

$added = @()
if ($entry.wizardNew) {
    foreach ($location in "Mscrm.HomepageGrid.$t.NewRecord", "Mscrm.Form.$t.NewRecord", "Mscrm.Form.$t.SaveAndNew",
        "Mscrm.SubGrid.$t.AddNewStandard", "Mscrm.SubGrid.$t.NewRecord") { Add-Hide $location }
    if ($entry.hideAddExisting) { Add-Hide "Mscrm.SubGrid.$t.AddExistingStandard" }

    $label = $entry.label
    $ruleId = "sprk.CreatePrivilege.$t.DisplayRule"
    if (-not $displayRules.SelectSingleNode("*[local-name()='DisplayRule' and @Id='$ruleId']")) {
        Add-Fragment $displayRules "<DisplayRule Id=`"$ruleId`"><EntityPrivilegeRule EntityName=`"$t`" PrivilegeType=`"Create`" PrivilegeDepth=`"Basic`" /></DisplayRule>"
    }
    # The form and subgrid commands pass the form (PrimaryControl) and, on a subgrid, the grid (SelectedControl), so the launcher
    # can seed the wizard from the record it sits on and refresh the list afterwards. The home-grid command passes nothing.
    $surfaces = @(
        @{ Name = 'Form'; Location = "Mscrm.Form.$t.MainTab.ModernClient.Controls._children"; Sequence = 18; Launcher = $entry.launcher; Params = '<CrmParameter Value="PrimaryControl" />' }
    )
    if ($entry.gridButton) {
        $surfaces += @{ Name = 'Grid'; Location = "Mscrm.HomepageGrid.$t.MainTab.Management.Controls._children"; Sequence = 5; Launcher = $entry.gridLauncher; Params = '' }
    }
    if ($entry.subgridButton) {
        $surfaces += @{ Name = 'SubGrid'; Location = "Mscrm.SubGrid.$t.MainTab.Management.Controls._children"; Sequence = 5; Launcher = $entry.launcher; Params = '<CrmParameter Value="PrimaryControl" /><CrmParameter Value="SelectedControl" />' }
    }
    foreach ($s in $surfaces) {
        $id = "sprk.IpCreate.$t.$($s.Name).New"
        Add-Fragment $commandDefinitions @"
<CommandDefinition Id="$id.Command">
  <EnableRules />
  <DisplayRules>
    <DisplayRule Id="$ruleId" />
  </DisplayRules>
  <Actions>
    <JavaScriptFunction FunctionName="$($s.Launcher.function)" Library="`$webresource:$($s.Launcher.library)">$($s.Params)</JavaScriptFunction>
  </Actions>
</CommandDefinition>
"@
        Add-Fragment $customActions @"
<CustomAction Id="$id.CustomAction" Location="$($s.Location)" Sequence="$($s.Sequence)">
  <CommandUIDefinition>
    <Button Id="$id" Command="$id.Command" Alt="`$LocLabels:sprk.IpCreate.$t.New.Alt" LabelText="`$LocLabels:sprk.IpCreate.$t.New.LabelText" ToolTipTitle="`$LocLabels:sprk.IpCreate.$t.New.ToolTipTitle" ToolTipDescription="`$LocLabels:sprk.IpCreate.$t.New.ToolTipDescription" Image32by32="/_imgs/ribbon/newrecord32.png" Image16by16="/_imgs/ribbon/newrecord16.png" ModernImage="Add" Sequence="$($s.Sequence)" TemplateAlias="o1" />
  </CommandUIDefinition>
</CustomAction>
"@
        $added += $id
    }
    $text = @{
        Alt = "New $label"; LabelText = "New $label"; ToolTipTitle = "New $label"
        ToolTipDescription = 'Create a new IP right in Spaarke, so it is filed, numbered and checked by the server'
    }
    foreach ($key in 'Alt', 'LabelText', 'ToolTipTitle', 'ToolTipDescription') {
        Add-Fragment $locLabels "<LocLabel Id=`"sprk.IpCreate.$t.New.$key`"><Titles><Title description=`"$(Esc $text[$key])`" languagecode=`"1033`" /></Titles></LocLabel>"
    }
}
elseif ($entry.hideWrites) {
    foreach ($location in "Mscrm.SubGrid.$t.AddNewStandard", "Mscrm.SubGrid.$t.AddExistingStandard", "Mscrm.SubGrid.$t.NewRecord",
        "Mscrm.HomepageGrid.$t.NewRecord", "Mscrm.Form.$t.NewRecord", "Mscrm.Form.$t.SaveAndNew",
        "Mscrm.Form.$t.Delete", "Mscrm.HomepageGrid.$t.DeleteMenu", "Mscrm.SubGrid.$t.Delete", "Mscrm.SubGrid.$t.BulkDelete") { Add-Hide $location }
}

$settings = New-Object System.Xml.XmlWriterSettings
$settings.Indent = $true
$settings.Encoding = New-Object System.Text.UTF8Encoding($false)

# Check the merged document in memory first (dry run and apply alike).
$checkPath = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "ipcreate.$([guid]::NewGuid().ToString('N')).tmp")
try {
    $writer = [System.Xml.XmlWriter]::Create($checkPath, $settings)
    try { $ribbon.Save($writer) } finally { $writer.Dispose() }
    [xml] $merged = Get-Content -Raw -LiteralPath $checkPath
    $after = Get-CommandIds $merged
    $lost = @($before | Where-Object { $_ -notlike 'sprk.IpCreate.*' -and $after -notcontains $_ })
    if ($lost.Count -gt 0) { throw "The merge dropped existing command(s): $($lost -join ', '). Nothing was written." }
    foreach ($id in $added) {
        if (-not $merged.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='$id.Command']")) { throw "The merged file does not carry $id.Command. Nothing was written." }
    }
    if ($Apply) {
        $temp = "$Out.$([guid]::NewGuid().ToString('N')).tmp"
        Copy-Item -LiteralPath $checkPath -Destination $temp
        Move-Item -LiteralPath $temp -Destination $Out -Force
    }
}
finally {
    if (Test-Path -LiteralPath $checkPath) { Remove-Item -LiteralPath $checkPath -Force }
}

$mode = if ($Apply) { "wrote $Out" } else { 'DRY RUN, nothing written' }
Write-Host "$Entity ($mode): hides added: $(if ($hidden.Count) { $hidden -join ', ' } else { 'none (already present)' }); buttons: $(if ($added) { $added -join ', ' } else { 'none' })"
