# Pester 5 (fails under Pester 6). Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1
# spaarke-mda-darkmode-theme-r3 task 040 (FR-18): infrastructure/dataverse/ribbon/ThemeSwitch/Set-ThemeSwitchRibbon.ps1 merges ONE Theme
# switch definition into each listed table's own entity ribbon. An unmanaged ribbon import REPLACES a table's whole ribbon customisation, so
# the merge must keep every command it did not own, and nothing may be imported from a stale export.
#
# No network, no Dataverse, no pac call. Two kinds of test:
#   1. The script is dot-sourced (it returns before its main section) and its merge / verify / apply functions run over the fixtures in
#      infrastructure/dataverse/ribbon/ThemeSwitch/fixtures; every outside call (token, live read, export, import, pac) is mocked.
#   2. The whole script runs as a child process for the parameter guards, -Verify over offline live-ribbon fixtures (-LiveRibbonDir), and
#      the default dry run.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Dir = Join-Path $script:RepoRoot 'infrastructure' 'dataverse' 'ribbon' 'ThemeSwitch'
    $script:ScriptPath = Join-Path $script:Dir 'Set-ThemeSwitchRibbon.ps1'
    $script:Template = Join-Path $script:Dir 'theme-switch.template.xml'
    $script:Fx = Join-Path $script:Dir 'fixtures'
    $script:Expected = Join-Path $script:Fx 'expected'
    $script:Pwsh = (Get-Process -Id $PID).Path

    . $script:ScriptPath
    $script:EnvUrl = 'https://example.invalid'

    function Read-Doc([string] $Path) { [xml] (Get-Content -Raw -LiteralPath $Path) }
    function Get-Text([string] $Path) { (Get-Content -Raw -LiteralPath $Path) -replace "`r`n", "`n" }
    function Save-ToText([xml] $Doc) {
        $p = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.xml')
        Save-RibbonXml $Doc $p
        Get-Text $p
    }
    function Get-Ids([xml] $Doc) { @($Doc.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') }) }
    # Every top-level CustomAction/Command/rule/LocLabel whose id is NOT a theme id, as Id -> OuterXml.
    function Get-OwnedNodes([xml] $Doc) {
        $map = @{}
        foreach ($n in @($Doc.DocumentElement.SelectNodes("*[local-name()='CustomActions']/*[@Id] | *[local-name()='CustomActions']/*[@HideActionId] | *[local-name()='CommandDefinitions']/*[@Id] | *[local-name()='RuleDefinitions']/*/*[@Id] | *[local-name()='LocLabels']/*[@Id]"))) {
            $id = if ($n.GetAttribute('Id')) { $n.GetAttribute('Id') } else { $n.GetAttribute('HideActionId') }
            if (-not (Test-ThemeId $id)) { $map[$id] = $n.OuterXml }
        }
        $map
    }
    function Get-ChildProcessResult([string[]] $Arguments) {
        # A run that swaps in a fixture table list must swap in a standard too: the real standard names the real tables, and the loader
        # refuses a standard that names a table the list does not hold.
        if (($Arguments -contains '-TablesPath') -and ($Arguments -notcontains '-StandardPath')) { $Arguments = @($Arguments) + @('-StandardPath', (Join-Path $script:Fx 'command-bar' 'empty.json')) }
        $out = & $script:Pwsh -NoProfile -File $script:ScriptPath @Arguments 2>&1 | Out-String
        [pscustomobject] @{ ExitCode = $LASTEXITCODE; Output = $out }
    }

    # A table's EFFECTIVE ribbon as RetrieveEntityRibbon returns it, built from the expanded template: -Grid/-Form/-SubGrid = how many
    # theme switches each bar holds; -OldRow adds one per-entity sprk.ThemeMenu.* control; -Commands are extra command ids.
    function New-LiveRibbon([string] $Table, [int] $Grid = 1, [int] $Form = 1, [int] $SubGrid = 0, [switch] $OldRow, [string[]] $Commands = @('sprk.matter.wizard.Command'), [string[]] $Controls = @(), [string[]] $DropGroups = @(), [string] $ExtraGridXml = '', [string] $ExtraFormXml = '', [string] $ExtraGridGroupsXml = '') {
        $fragment = (Get-ThemeSwitchFragment $Table $script:Template).DocumentElement
        $flyouts = @($fragment.SelectNodes('//*[local-name()="FlyoutAnchor"]'))
        $repeat = {
            param($flyout, $bar, $count)
            -join (1..$count | ForEach-Object {
                    $i = $_
                    $flyout.OuterXml -replace "sprk\.ThemeSwitch\.$Table\.$bar\.", "sprk.ThemeSwitch.$Table.$bar$i."
                })
        }
        $gridXml = if ($Grid -gt 0) { & $repeat $flyouts[0] 'Grid' $Grid } else { '' }
        $formXml = if ($Form -gt 0) { & $repeat $flyouts[1] 'Form' $Form } else { '' }
        $subXml = if ($SubGrid -gt 0) { & $repeat $flyouts[0] 'Grid' $SubGrid } else { '' }
        $old = if ($OldRow) { "<Button Id=`"sprk.ThemeMenu.$Table.SetAuto`" Command=`"sprk.ThemeMenu.$Table.SetAuto.Command`" />" } else { '' }
        $extra = (-join ($Controls | ForEach-Object { "<Button Id=`"$_`" />" })) + $ExtraGridXml
        $gridGroup = if ($DropGroups -contains 'Grid') { "Mscrm.HomepageGrid.$Table.MainTab.Other" } else { "Mscrm.HomepageGrid.$Table.MainTab.ExportData" }
        $formGroup = if ($DropGroups -contains 'Form') { "Mscrm.Form.$Table.MainTab.Other" } else { "Mscrm.Form.$Table.MainTab.ExportData" }
        $commandsXml = (-join @($fragment.SelectSingleNode("*[local-name()='CommandDefinitions']").InnerXml)) + (-join ($Commands | ForEach-Object { "<CommandDefinition Id=`"$_`"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>" }))
        $rules = $fragment.SelectSingleNode("*[local-name()='RuleDefinitions']").OuterXml
        [xml] ('<RibbonDefinitions><UI><Ribbon><Tabs>' +
            "<Tab Id=`"Mscrm.HomepageGrid.$Table.MainTab`"><Groups><Group Id=`"$gridGroup`"><Controls Id=`"Mscrm.HomepageGrid.$Table.MainTab.ExportData.Controls`">$gridXml$old$extra</Controls></Group>$ExtraGridGroupsXml</Groups></Tab>" +
            "<Tab Id=`"Mscrm.Form.$Table.MainTab`"><Groups><Group Id=`"$formGroup`"><Controls Id=`"Mscrm.Form.$Table.MainTab.ExportData.Controls`">$formXml$ExtraFormXml</Controls></Group></Groups></Tab>" +
            "<Tab Id=`"Mscrm.SubGrid.$Table.MainTab`"><Groups><Group Id=`"Mscrm.SubGrid.$Table.MainTab.Actions`"><Controls Id=`"Mscrm.SubGrid.$Table.MainTab.Actions.Controls`">$subXml</Controls></Group></Groups></Tab>" +
            "</Tabs></Ribbon></UI><CommandDefinitions>$commandsXml</CommandDefinitions>$rules</RibbonDefinitions>")
    }

    # A folder of live-ribbon fixtures for -LiveRibbonDir: one file per table plus _application.xml.
    function New-LiveDir([hashtable] $Tables, [xml] $Application) {
        $dir = Join-Path $TestDrive ('live-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        foreach ($name in $Tables.Keys) { ([xml] $Tables[$name]).Save((Join-Path $dir "$name.xml")) }
        $Application.Save((Join-Path $dir '_application.xml'))
        $dir
    }
    $script:CleanApplication = Read-Doc (Join-Path $script:Expected 'application.merged.xml')
    function New-GoodLiveDir { New-LiveDir @{ sprk_matter = (New-LiveRibbon 'sprk_matter').OuterXml; sprk_project = (New-LiveRibbon 'sprk_project').OuterXml } $script:CleanApplication }
}

Describe 'the Theme switch definition (acceptance: two locations, Light and Dark only)' {
    BeforeAll {
        $script:Fragment = Get-ThemeSwitchFragment 'sprk_matter' $script:Template
        $script:FragmentText = $script:Fragment.OuterXml
    }

    It 'defines exactly the HomepageGrid and Form ExportData locations of the table' {
        $locations = @($script:Fragment.SelectNodes('//*[local-name()="CustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
        $locations | Should -HaveCount 2
        $locations | Should -Contain 'Mscrm.HomepageGrid.sprk_matter.MainTab.ExportData.Controls._children'
        $locations | Should -Contain 'Mscrm.Form.sprk_matter.MainTab.ExportData.Controls._children'
    }

    It 'offers exactly Light and Dark in each flyout, with no SubGrid location, no leftover placeholder and no Auto' {
        $labels = @{}
        foreach ($l in $script:Fragment.SelectNodes('//*[local-name()="LocLabel"]')) { $labels[$l.GetAttribute('Id')] = $l.SelectSingleNode('.//*[local-name()="Title"]').GetAttribute('description') }
        foreach ($flyout in $script:Fragment.SelectNodes('//*[local-name()="FlyoutAnchor"]')) {
            $names = @($flyout.SelectNodes('.//*[local-name()="Button"]') | ForEach-Object { $labels[$_.GetAttribute('LabelText').Replace('$LocLabels:', '')] })
            $names | Should -Be @('Light', 'Dark')
        }
        $script:FragmentText | Should -Not -Match 'SubGrid'
        $script:FragmentText | Should -Not -Match '[{}]'
        $script:FragmentText | Should -Not -CMatch 'Auto'
    }

    It 'puts the Spaarke.Theme.isEnabled enable rule on the command both placements share' {
        $commands = @($script:Fragment.SelectNodes('//*[local-name()="FlyoutAnchor"]') | ForEach-Object { $_.GetAttribute('Command') } | Sort-Object -Unique)
        $commands | Should -HaveCount 1
        $command = $script:Fragment.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='$($commands[0])']")
        $ruleId = $command.SelectSingleNode('.//*[local-name()="EnableRule"]').GetAttribute('Id')
        $rule = $script:Fragment.SelectSingleNode("//*[local-name()='RuleDefinitions']//*[local-name()='EnableRule' and @Id='$ruleId']/*[local-name()='CustomRule']")
        $rule.GetAttribute('FunctionName') | Should -Be 'Spaarke.Theme.isEnabled'
        $rule.GetAttribute('Library') | Should -Be '$webresource:sprk_ThemeMenu.js'
    }

    It 'uses only the existing Theme icons and the existing setTheme function (no new web resource, no new logic)' {
        $used = @([regex]::Matches($script:FragmentText, '\$webresource:([^"]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        $used | Should -Be @('sprk_ThemeDark16.svg', 'sprk_ThemeLight16.svg', 'sprk_ThemeMenu.js', 'sprk_ThemeMenu16.svg', 'sprk_ThemeMenu32.svg')
        foreach ($f in $script:Fragment.SelectNodes('//*[local-name()="JavaScriptFunction"]')) { $f.GetAttribute('FunctionName') | Should -Be 'Spaarke.Theme.setTheme' }
    }

    It 'prefixes every id with sprk.ThemeSwitch.<table>. so a re-run can find its own nodes' {
        foreach ($e in $script:Fragment.SelectNodes('//*[@Id]')) { $e.GetAttribute('Id') | Should -BeLike 'sprk.ThemeSwitch.sprk_matter.*' }
    }

    It 'passes its own check for every listed table' {
        $config = Read-ThemeSwitchTables (Join-Path $script:Dir 'theme-switch.tables.json')
        $config.Tables.Count | Should -BeGreaterThan 0
        foreach ($table in $config.Tables) { (Test-ThemeSwitchFragment (Get-ThemeSwitchFragment $table $script:Template) $table).Count | Should -Be 0 }
    }

    It 'fails its own check when the template gains a SubGrid location, an Auto choice or a new function' -ForEach @(
        @{ Name = 'a SubGrid location'; Old = 'Mscrm.Form.{table}.MainTab.ExportData.Controls._children'; New = 'Mscrm.SubGrid.{table}.MainTab.ExportData.Controls._children'; Expect = 'SubGrid' }
        @{ Name = 'an Auto choice'; Old = '"Dark Mode"'; New = '"Auto Dark Mode"'; Expect = 'Auto' }
        @{ Name = 'a new function'; Old = 'FunctionName="Spaarke.Theme.setTheme"'; New = 'FunctionName="Spaarke.Theme.somethingNew"'; Expect = 'only Spaarke.Theme.setTheme' }
        @{ Name = 'a new web resource'; Old = 'sprk_ThemeDark16.svg'; New = 'sprk_ThemeBrandNew16.svg'; Expect = 'not an existing Theme asset' }
        @{ Name = 'no enable rule'; Old = '<EnableRule Id="sprk.ThemeSwitch.{table}.EnableRule" />'; New = ''; Expect = 'Spaarke.Theme.isEnabled' }
        @{ Name = 'a switch with no modern icon'; Old = ' ModernImage="$webresource:sprk_ThemeMenu16.svg"'; New = ''; Expect = 'no $webresource: ModernImage' }
        @{ Name = 'a menu choice with no modern icon'; Old = ' ModernImage="$webresource:sprk_ThemeDark16.svg"'; New = ''; Expect = 'no $webresource: ModernImage' }
        @{ Name = 'a named modern icon'; Old = 'ModernImage="$webresource:sprk_ThemeLight16.svg"'; New = 'ModernImage="Permissions"'; Expect = 'no $webresource: ModernImage' }
        @{ Name = 'a switch with no Sequence of its own'; Old = 'Id="sprk.ThemeSwitch.{table}.Form.Flyout" Sequence="1000"'; New = 'Id="sprk.ThemeSwitch.{table}.Form.Flyout"'; Expect = "must carry its CustomAction's Sequence" }
        @{ Name = 'a switch whose Sequence differs from its CustomAction'; Old = 'Id="sprk.ThemeSwitch.{table}.Grid.Flyout" Sequence="1000"'; New = 'Id="sprk.ThemeSwitch.{table}.Grid.Flyout" Sequence="5"'; Expect = "must carry its CustomAction's Sequence" }
        @{ Name = 'a choice that does not pass the form'; Old = "<StringParameter Value=`"dark`" />`n          <CrmParameter Value=`"PrimaryControl`" />"; New = '<StringParameter Value="dark" />'; Expect = 'must pass exactly the theme and then CrmParameter PrimaryControl' }
        @{ Name = 'a choice that passes the grid instead of the form'; Old = '<CrmParameter Value="PrimaryControl" />'; New = '<CrmParameter Value="SelectedControl" />'; Expect = 'must pass exactly the theme and then CrmParameter PrimaryControl' }
    ) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.xml')
        $text = (Get-Content -Raw -LiteralPath $script:Template).Replace("`r`n", "`n")
        $text.Contains($Old) | Should -BeTrue
        Set-Content -LiteralPath $path -Value $text.Replace($Old, $New) -NoNewline
        $failures = Test-ThemeSwitchFragment (Get-ThemeSwitchFragment 'sprk_matter' $path) 'sprk_matter'
        ($failures -join ' | ') | Should -Match ([regex]::Escape($Expect))
    }
}

Describe 'the table list' {
    It 'lists lower-case logical names, once each, and includes the tables that already had the switch' {
        $config = Read-ThemeSwitchTables (Join-Path $script:Dir 'theme-switch.tables.json')
        foreach ($t in 'sprk_matter', 'sprk_project', 'sprk_document', 'sprk_workassignment', 'sprk_event', 'sprk_communication', 'sprk_invoice') { $config.Tables | Should -Contain $t }
        @($config.Tables | Select-Object -Unique) | Should -HaveCount $config.Tables.Count
    }

    It 'refuses a list with a duplicate, an empty list and a name that is not a lower-case logical name' -ForEach @(
        @{ Json = '{"tables":["sprk_a","sprk_a"]}'; Expect = 'twice' }
        @{ Json = '{"tables":[]}'; Expect = 'lists no table' }
        @{ Json = '{"tables":["Sprk_A"]}'; Expect = 'lower-case' }
    ) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
        Set-Content -LiteralPath $path -Value $Json
        { Read-ThemeSwitchTables $path } | Should -Throw "*$Expect*"
    }
}

Describe 'merging the switch into a table export (acceptance: remove the old, keep the rest)' {
    BeforeAll {
        $script:Export = Join-Path $script:Fx 'export-sprk_matter.RibbonDiff.xml'
        function Merge-Matter([xml] $Doc = (Read-Doc $script:Export), [object[]] $Changes = @()) { Merge-TableRibbonDiff $Doc 'sprk_matter' $script:Template $Changes }
    }

    It 'the fixture holds the old per-entity nodes and the unrelated commands the merge must not touch' {
        $ids = Get-Ids (Read-Doc $script:Export)
        @($ids | Where-Object { $_ -like 'sprk.ThemeMenu.*' }).Count | Should -BeGreaterThan 5
        foreach ($id in 'sprk.Access.Matter.Form.CustomAction', 'sprk.CreatePrivilege.Matter.NewCommand', 'sprk.matter.wizard.Command') { $ids | Should -Contain $id }
    }

    It 'removes every sprk.ThemeMenu.* node' {
        $doc = Read-Doc $script:Export
        $result = Merge-Matter $doc
        @(Get-Ids $doc | Where-Object { $_ -like 'sprk.ThemeMenu.*' }) | Should -HaveCount 0
        $result.Removed.Count | Should -Be 8
    }

    It 'keeps every unrelated CustomAction, CommandDefinition, rule, LocLabel and HideCustomAction unchanged' {
        $before = Get-OwnedNodes (Read-Doc $script:Export)
        $doc = Read-Doc $script:Export
        [void] (Merge-Matter $doc)
        $after = Get-OwnedNodes $doc
        $before.Count | Should -BeGreaterThan 10
        foreach ($id in $before.Keys) {
            $after.ContainsKey($id) | Should -BeTrue -Because "$id must survive"
            $after[$id] | Should -BeExactly $before[$id] -Because "$id must be unchanged"
        }
        @($after.Keys | Where-Object { -not $before.ContainsKey($_) }) | Should -HaveCount 0
    }

    It 'adds the table''s switch nodes exactly once' {
        $doc = Read-Doc $script:Export
        [void] (Merge-Matter $doc)
        $ids = Get-Ids $doc
        @($ids | Where-Object { $_ -eq 'sprk.ThemeSwitch.sprk_matter.Grid.CustomAction' }) | Should -HaveCount 1
        @($ids | Where-Object { $_ -eq 'sprk.ThemeSwitch.sprk_matter.Form.CustomAction' }) | Should -HaveCount 1
        @($doc.SelectNodes('//*[local-name()="RuleDefinitions"]//*[@Id="sprk.ThemeSwitch.sprk_matter.EnableRule"]')) | Should -HaveCount 1
        @($ids | Where-Object { $_ -like 'sprk.ThemeSwitch.*' -and $_ -notlike 'sprk.ThemeSwitch.sprk_matter.*' }) | Should -HaveCount 0
    }

    It 'is idempotent: merging the output again gives the same output, and the nodes stay single' {
        $doc = Read-Doc $script:Export
        [void] (Merge-Matter $doc)
        $first = Save-ToText $doc
        $again = Read-Doc (Join-Path $TestDrive 'first.xml' | ForEach-Object { Set-Content -LiteralPath $_ -Value $first -NoNewline; $_ })
        $result = Merge-Matter $again
        (Save-ToText $again) | Should -BeExactly $first
        $result.Removed.Count | Should -Be $result.Added.Count
        @(Get-Ids $again | Where-Object { $_ -eq 'sprk.ThemeSwitch.sprk_matter.Command' }) | Should -HaveCount 1
    }

    It 'matches the checked-in expected output (with the sample command-bar standard applied)' {
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        $doc = Read-Doc $script:Export
        [void] (Merge-Matter $doc @((Get-CommandBarChanges $standard 'sprk_matter').Apply))
        (Save-ToText $doc) | Should -BeExactly (Get-Text (Join-Path $script:Expected 'sprk_matter.merged.xml'))
    }

    It 'gives a table with no ribbon customisation the switch and its changes, and changes nothing else' {
        $doc = Read-Doc (Join-Path $script:Fx 'export-no-customisation.RibbonDiff.xml')
        $result = New-Object psobject
        $result = Merge-TableRibbonDiff $doc 'sprk_project' $script:Template @()
        $result.Removed | Should -HaveCount 0
        @(Get-Ids $doc | Where-Object { $_ -notlike 'sprk.ThemeSwitch.sprk_project.*' -and $_ -ne 'Mscrm.Templates' }) | Should -HaveCount 0
        @(Get-Ids $doc | Where-Object { $_ -like '*CustomAction' }) | Should -HaveCount 2
        (Save-ToText $doc) | Should -BeExactly (Get-Text (Join-Path $script:Expected 'no-customisation.merged.xml'))
    }

    It 'applies the table''s command-bar changes in the same pass: hide, set, remove' {
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        $changes = (Get-CommandBarChanges $standard 'sprk_matter').Apply
        $changes | Should -HaveCount 3
        $doc = Read-Doc $script:Export
        [void] (Merge-Matter $doc $changes)
        $doc.SelectSingleNode('//*[@HideActionId="sprk.Mscrm.HomepageGrid.sprk_matter.Charts.Hide"]').GetAttribute('Location') | Should -Be 'Mscrm.HomepageGrid.sprk_matter.Charts'
        $button = $doc.SelectSingleNode('//*[@Id="sprk.matter.wizard.Button"]')
        $button.GetAttribute('Sequence') | Should -Be '5'
        $doc.SelectSingleNode('//*[@Id="sprk.Access.Matter.Form.CustomAction"]') | Should -BeNullOrEmpty
        # the command that action used is still defined (a removed button never removes a command)
        $doc.SelectSingleNode('//*[local-name()="CommandDefinition" and @Id="sprk.Access.Matter.Update.Command"]') | Should -Not -BeNullOrEmpty
    }

    It 'a second merge with the same changes does not stack a second hide' {
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        $changes = @((Get-CommandBarChanges $standard 'sprk_matter').Apply | Where-Object kind -eq 'hide')
        $doc = Read-Doc $script:Export
        [void] (Merge-Matter $doc $changes)
        [void] (Merge-Matter $doc $changes)
        @($doc.SelectNodes('//*[@HideActionId="sprk.Mscrm.HomepageGrid.sprk_matter.Charts.Hide"]')) | Should -HaveCount 1
    }

    It 'refuses a set on a control the table''s RibbonDiff does not define, and a kind it does not support' {
        { Merge-Matter (Read-Doc $script:Export) @([pscustomobject] @{ kind = 'set'; row = 'x'; control = 'no.such.Button'; attributes = [pscustomobject] @{ LabelText = 'x' } }) } | Should -Throw "*no.such.Button*"
        { Merge-Matter (Read-Doc $script:Export) @([pscustomobject] @{ kind = 'explode'; row = 'x' }) } | Should -Throw "*not supported*"
    }

    It 'a table with no customisation also gets a command-bar fix (a hide row) in the same pass, and nothing else changes' {
        $hide = [pscustomobject] @{ kind = 'hide'; bar = 'HomepageGrid'; row = 'project-hide'; location = 'Mscrm.HomepageGrid.sprk_project.Charts' }
        $doc = Read-Doc (Join-Path $script:Fx 'export-no-customisation.RibbonDiff.xml')
        $result = Merge-TableRibbonDiff $doc 'sprk_project' $script:Template @($hide)
        $hideNode = $doc.SelectSingleNode('//*[local-name()="HideCustomAction"]')
        $hideNode.GetAttribute('HideActionId') | Should -Be 'sprk.Mscrm.HomepageGrid.sprk_project.Charts.Hide'
        $hideNode.GetAttribute('Location') | Should -Be 'Mscrm.HomepageGrid.sprk_project.Charts'
        @($doc.SelectNodes('//*[local-name()="HideCustomAction"]')) | Should -HaveCount 1
        @(Get-Ids $doc | Where-Object { $_ -notlike 'sprk.ThemeSwitch.sprk_project.*' -and $_ -ne 'Mscrm.Templates' }) | Should -HaveCount 0
        @(Get-Ids $doc | Where-Object { $_ -like '*CustomAction' }) | Should -HaveCount 2
        $result.Removed | Should -HaveCount 0
    }

    It 'throws, so nothing is imported, when a per-entity theme node would survive the merge' {
        $doc = Read-Doc $script:Export
        $templates = $doc.SelectSingleNode('//*[local-name()="RibbonTemplates"]')
        $templates.SetAttribute('Id', 'sprk.ThemeMenu.Matter.Hidden')
        { Merge-Matter $doc } | Should -Throw '*survived the merge*'
    }

    It 'refuses a document whose root is not a RibbonDiffXml' {
        { Merge-TableRibbonDiff ([xml] '<Entity />') 'sprk_matter' $script:Template } | Should -Throw '*RibbonDiffXml*'
    }
}

Describe 'merging the application ribbon' {
    BeforeAll {
        $script:AppExport = Join-Path $script:Fx 'application-export.RibbonCustomization.xml'
    }

    It 'the fixture holds the global theme action and the two other global actions' {
        $ids = Get-Ids (Read-Doc $script:AppExport)
        @($ids | Where-Object { $_ -like 'sprk.Global.ThemeMenu.*' }).Count | Should -BeGreaterThan 3
        @($ids | Where-Object { $_ -like 'sprk.Global.SidePaneManager.*' }).Count | Should -BeGreaterThan 0
        @($ids | Where-Object { $_ -like 'sprk.Global.SprkChat.*' }).Count | Should -BeGreaterThan 0
    }

    It 'removes the global theme action and adds no sprk.ThemeSwitch node' {
        $doc = Read-Doc $script:AppExport
        $result = Merge-ApplicationRibbonDiff $doc
        $result.Removed.Count | Should -BeGreaterThan 3
        @(Get-Ids $doc | Where-Object { $_ -like '*ThemeMenu*' -or $_ -like 'sprk.ThemeSwitch.*' }) | Should -HaveCount 0
    }

    It 'keeps the SidePaneManager and SprkChat nodes exactly as exported (a lost global action is gone from every page)' {
        $before = Get-OwnedNodes (Read-Doc $script:AppExport)
        $doc = Read-Doc $script:AppExport
        [void] (Merge-ApplicationRibbonDiff $doc)
        $after = Get-OwnedNodes $doc
        @($before.Keys | Where-Object { $_ -like 'sprk.Global.SidePaneManager.*' }).Count | Should -BeGreaterThan 0
        @($before.Keys | Where-Object { $_ -like 'sprk.Global.SprkChat.*' }).Count | Should -BeGreaterThan 0
        foreach ($id in $before.Keys) { $after[$id] | Should -BeExactly $before[$id] -Because "$id must be unchanged" }
        $after.Count | Should -Be $before.Count
    }

    It 'matches the checked-in expected output and is idempotent' {
        $doc = Read-Doc $script:AppExport
        [void] (Merge-ApplicationRibbonDiff $doc)
        $first = Save-ToText $doc
        $first | Should -BeExactly (Get-Text (Join-Path $script:Expected 'application.merged.xml'))
        $again = Read-Doc (Join-Path $script:Expected 'application.merged.xml')
        $result = Merge-ApplicationRibbonDiff $again
        $result.Removed | Should -HaveCount 0
        (Save-ToText $again) | Should -BeExactly $first
    }
}

Describe 'the command-bar standard' {
    It 'the checked-in file and the sample both match the schema, and every table in the sample is a listed one in the test list' {
        $config = Read-ThemeSwitchTables (Join-Path $script:Dir 'theme-switch.tables.json')
        $schema = Join-Path $script:Dir 'command-bar-standard.schema.json'
        { Read-CommandBarStandard (Join-Path $script:Dir 'command-bar-standard.json') $schema $config.Tables } | Should -Not -Throw
        $sample = Read-CommandBarStandard (Join-Path $script:Fx 'standard-sample.json') $schema $config.Tables
        @($sample.tables.PSObject.Properties.Name) | Should -Be @('sprk_matter', 'sprk_project')
    }

    It 'a change that touches another project''s control waits until the agreement is recorded' {
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        $project = Get-CommandBarChanges $standard 'sprk_project'
        $project.Apply | Should -HaveCount 0
        $project.Waiting | Should -HaveCount 1
        $project.Waiting[0].ownedBy | Should -Be 'unified-access-control-r2'
        # with the agreement recorded, the same kind of change applies (sprk_matter's remove carries ownedBy + agreement)
        $matter = Get-CommandBarChanges $standard 'sprk_matter'
        $matter.Waiting | Should -HaveCount 0
        @($matter.Apply | Where-Object ownedBy) | Should -HaveCount 2
    }

    It 'a table with no entry has no changes' {
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        (Get-CommandBarChanges $standard 'sprk_event').Apply | Should -HaveCount 0
        (Get-CommandBarChanges $null 'sprk_event').Apply | Should -HaveCount 0
    }

    It 'refuses a file that breaks the schema, and a table that is not in the switch list' -ForEach @(
        @{ Json = '{"version":1,"tables":{"sprk_matter":[{"kind":"explode","bar":"Form","row":"r"}]}}'; Expect = 'does not match' }
        @{ Json = '{"version":1,"tables":{"sprk_matter":[{"kind":"hide","bar":"Sidebar","row":"r","location":"Mscrm.X"}]}}'; Expect = 'does not match' }
        @{ Json = '{"version":1,"tables":{"sprk_matter":[{"kind":"hide","bar":"Form","location":"Mscrm.X"}]}}'; Expect = 'does not match' }
        @{ Json = '{"version":2,"tables":{}}'; Expect = 'does not match' }
        @{ Json = '{"version":1,"tables":{"sprk_not_listed":[]}}'; Expect = 'not in theme-switch.tables.json' }
    ) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
        Set-Content -LiteralPath $path -Value $Json
        { Read-CommandBarStandard $path (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter') } | Should -Throw "*$Expect*"
    }
}

Describe 'command-bar ownership (the loader requires ownedBy; the agreement must be a GitHub issue-comment URL)' {
    BeforeAll {
        $script:Schema = Join-Path $script:Dir 'command-bar-standard.schema.json'
        function Read-StandardText([string] $Json) {
            $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
            Set-Content -LiteralPath $path -Value $Json
            Read-CommandBarStandard $path $script:Schema @('sprk_matter')
        }
        function New-StandardJson([string] $Row) { "{`"version`":1,`"tables`":{`"sprk_matter`":[$Row]}}" }
    }

    It 'refuses, naming ownedBy, a row on a control another project owns that does not name its owner: <Name>' -ForEach @(
        @{ Name = 'set on a sprk.* control'; Row = '{"kind":"set","bar":"Form","row":"r","control":"sprk.Wizard.Matter.CreateEvent.Button","attributes":{"LabelText":"x"}}' }
        @{ Name = 'remove of a sprk.* CustomAction'; Row = '{"kind":"remove","bar":"Form","row":"r","customAction":"sprk.Wizard.Matter.PlaybookLibrary.CustomAction"}' }
        @{ Name = 'group'; Row = '{"kind":"group","bar":"Form","row":"r","menu":{"id":"sprk.CommandBar.sprk_matter.Form.Create","label":"Create","location":"Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children","sequence":"60"},"members":["sprk.Wizard.Matter.CreateEvent.Button"]}' }
        @{ Name = 'unhide of a HideCustomAction'; Row = '{"kind":"unhide","bar":"Form","row":"r","hideAction":"sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide","location":"Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo"}' }
        @{ Name = 'hide of a sprk.* control'; Row = '{"kind":"hide","bar":"Form","row":"r","location":"sprk.Wizard.Matter.CreateEvent.Button"}' }
    ) {
        { Read-StandardText (New-StandardJson $Row) } | Should -Throw '*ownedBy*'
    }

    It 'accepts a row that needs no owner: a hide of a platform or AccessChecker control, and a set on the switch''s own node' -ForEach @(
        @{ Row = '{"kind":"hide","bar":"HomepageGrid","row":"r","location":"Mscrm.HomepageGrid.sprk_matter.Charts"}' }
        @{ Row = '{"kind":"hide","bar":"Form","row":"r","location":"AccessChecker.OpenDialog.sprk_matter.Button"}' }
        @{ Row = '{"kind":"set","bar":"Form","row":"r","control":"sprk.ThemeSwitch.sprk_matter.Form.Flyout","attributes":{"Sequence":"900"}}' }
    ) {
        { Read-StandardText (New-StandardJson $Row) } | Should -Not -Throw
    }

    It 'accepts the same rows once they name an owner' {
        $row = '{"kind":"set","bar":"Form","row":"r","control":"sprk.Wizard.Matter.CreateEvent.Button","attributes":{"LabelText":"x"},"ownedBy":"wizard ribbon family"}'
        { Read-StandardText (New-StandardJson $row) } | Should -Not -Throw
    }

    It 'never lets a Theme switch control be hidden, and refuses an id that is not a plain ribbon id' -ForEach @(
        @{ Row = '{"kind":"hide","bar":"Form","row":"r","location":"sprk.ThemeSwitch.sprk_matter.Form.Flyout","ownedBy":"x"}' }
        @{ Row = '{"kind":"hide","bar":"Form","row":"r","location":"Mscrm.X'' or ''a''=''a"}' }
        @{ Row = '{"kind":"group","bar":"Form","row":"r","menu":{"id":"sprk.CommandBar.sprk_matter.Form.Create","label":"Create","location":"Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children","sequence":"60"},"members":[],"ownedBy":"x"}' }
    ) {
        { Read-StandardText (New-StandardJson $Row) } | Should -Throw '*does not match*'
    }

    It 'a row that bypasses the loader is still refused at the merge (Get-CommandBarChanges asserts the same rule)' {
        $standard = [pscustomobject] @{ tables = [pscustomobject] @{ sprk_matter = @([pscustomobject] @{ kind = 'remove'; row = 'r'; customAction = 'sprk.Wizard.Matter.PlaybookLibrary.CustomAction' }) } }
        { Get-CommandBarChanges $standard 'sprk_matter' } | Should -Throw '*ownedBy*'
    }

    It 'applies a row whose agreement is a GitHub issue-comment URL; skips and reports one whose agreement is missing or is anything else' -ForEach @(
        @{ Agreement = 'https://github.com/spaarke-dev/spaarke/issues/3000#issuecomment-4000000001'; Applied = $true }
        @{ Agreement = 'https://example.invalid/agreed'; Applied = $false }
        @{ Agreement = 'https://github.com/other-org/spaarke/issues/3000#issuecomment-1'; Applied = $false }
        @{ Agreement = 'https://github.com/spaarke-dev/spaarke/issues/3000'; Applied = $false }
        @{ Agreement = 'https://github.com/spaarke-dev/spaarke/pull/3000#issuecomment-1'; Applied = $false }
        @{ Agreement = 'agreed on the call'; Applied = $false }
        @{ Agreement = $null; Applied = $false }
    ) {
        $row = [pscustomobject] @{ kind = 'remove'; row = 'r1'; customAction = 'sprk.Wizard.Matter.PlaybookLibrary.CustomAction'; ownedBy = 'wizard ribbon family' }
        if ($Agreement) { $row | Add-Member agreement $Agreement }
        $changes = Get-CommandBarChanges ([pscustomobject] @{ tables = [pscustomobject] @{ sprk_matter = @($row) } }) 'sprk_matter'
        $changes.Apply.Count | Should -Be ([int] $Applied)
        $changes.Waiting.Count | Should -Be ([int] (-not $Applied))
        if (-not $Applied) {
            $message = Format-SkippedChange 'sprk_matter' $changes.Waiting[0]
            $message | Should -Match "^SKIPPED sprk_matter: r1 touches wizard ribbon family's control; "
            if ($Agreement) { $message | Should -Match 'is not a GitHub issue-comment URL' } else { $message | Should -Match 'no recorded agreement' }
        }
    }

    It 'the dry run lists a row with a malformed agreement as SKIPPED' {
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', (Join-Path $script:Fx 'command-bar' 'bad-agreement.json'))
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match "SKIPPED sprk_matter: fx-bad-agreement touches wizard ribbon family's control; its agreement 'https://example.invalid/agreed' is not a GitHub issue-comment URL"
        $r.Output | Should -Match '0 change\(s\) to apply, 1 skipped'
    }
}

Describe 'command-bar change kinds (one fixture and test per kind; the input task 044 writes)' {
    BeforeAll {
        $script:CbDir = Join-Path $script:Fx 'command-bar'
        $script:CbExport = Join-Path $script:CbDir 'ribbondiff-matter-form.xml'
        function Merge-CommandBar([string] $Kind, [xml] $Doc = (Read-Doc $script:CbExport)) {
            $standard = Read-CommandBarStandard (Join-Path $script:CbDir "$Kind.json") (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter')
            $changes = Get-CommandBarChanges $standard 'sprk_matter'
            if ($changes.Waiting.Count -gt 0) { throw "fixture $Kind.json has a row that waits for an agreement" }
            $result = Merge-TableRibbonDiff $Doc 'sprk_matter' $script:Template $changes.Apply
            [pscustomobject] @{ Doc = $Doc; Result = $result; Changes = $changes.Apply; Standard = $standard }
        }
        # Everything except the listed ids is exactly as exported (theme ids aside, which the merge owns).
        function Assert-OthersUnchanged([xml] $After, [string[]] $Except = @(), [string[]] $Added = @()) {
            $before = Get-OwnedNodes (Read-Doc $script:CbExport)
            $now = Get-OwnedNodes $After
            foreach ($id in $before.Keys) {
                if ($Except -contains $id) { continue }
                $now.ContainsKey($id) | Should -BeTrue -Because "$id must survive"
                $now[$id] | Should -BeExactly $before[$id] -Because "$id must be unchanged"
            }
            @($now.Keys | Where-Object { -not $before.ContainsKey($_) } | Sort-Object) | Should -Be @($Added | Sort-Object)
        }
    }

    It 'the fixture holds what the kinds act on' {
        $ids = Get-Ids (Read-Doc $script:CbExport)
        foreach ($id in 'sprk.Wizard.Matter.CreateEvent.Button', 'sprk.Wizard.Matter.PlaybookLibrary.CustomAction', 'sprk.Matter.NewWizard.Grid.Button') { $ids | Should -Contain $id }
        (Read-Doc $script:CbExport).SelectSingleNode('//*[@HideActionId="sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide"]') | Should -Not -BeNullOrEmpty
    }

    It 'hide: adds a HideCustomAction for a platform control, an AccessChecker control and a sprk.* control; nothing else changes' {
        $r = Merge-CommandBar 'hide'
        $expected = @{
            'sprk.Mscrm.HomepageGrid.sprk_matter.Charts.Hide'               = 'Mscrm.HomepageGrid.sprk_matter.Charts'
            'sprk.AccessChecker.OpenDialog.sprk_matter.Button.Hide'         = 'AccessChecker.OpenDialog.sprk_matter.Button'
            'sprk.sprk.Wizard.Matter.CreateEvent.Button.Hide'               = 'sprk.Wizard.Matter.CreateEvent.Button'
        }
        foreach ($id in $expected.Keys) { $r.Doc.SelectSingleNode("//*[@HideActionId='$id']").GetAttribute('Location') | Should -Be $expected[$id] }
        Assert-OthersUnchanged $r.Doc -Added $expected.Keys
        # a second pass does not stack a second hide
        [void] (Merge-TableRibbonDiff $r.Doc 'sprk_matter' $script:Template $r.Changes)
        @($r.Doc.SelectNodes('//*[local-name()="HideCustomAction"]')) | Should -HaveCount 5
    }

    It 'unhide: removes the named dead HideCustomAction only, reports it as touched (not lost), and is idempotent' {
        $r = Merge-CommandBar 'unhide'
        $r.Doc.SelectSingleNode('//*[@HideActionId="sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide"]') | Should -BeNullOrEmpty
        $r.Result.Touched | Should -Contain 'sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide'
        Assert-OthersUnchanged $r.Doc -Except @('sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide')
        $again = Merge-TableRibbonDiff $r.Doc 'sprk_matter' $script:Template $r.Changes
        $again.Touched | Should -HaveCount 0
        @($r.Doc.SelectNodes('//*[local-name()="HideCustomAction"]')) | Should -HaveCount 1
    }

    It 'set: relabels, re-icons and re-sequences a control the RibbonDiff defines, and changes nothing else' {
        $r = Merge-CommandBar 'set'
        $button = $r.Doc.SelectSingleNode('//*[@Id="sprk.Matter.NewWizard.Grid.Button"]')
        $button.GetAttribute('LabelText') | Should -Be 'New Matter'
        $button.GetAttribute('ModernImage') | Should -Be 'Add'
        $button.GetAttribute('Sequence') | Should -Be '1'
        $button.GetAttribute('Command') | Should -Be 'sprk.Matter.NewWizard.Grid.Command'
        Assert-OthersUnchanged $r.Doc -Except @('sprk.Matter.NewWizard.Grid.CustomAction')
    }

    It 'set: fails with a clear error naming the control and the table when the RibbonDiff does not define it' {
        $change = [pscustomobject] @{ kind = 'set'; row = 'fx-set-missing'; control = 'sprk.No.Such.Button'; attributes = [pscustomobject] @{ LabelText = 'x' }; ownedBy = 'x'; agreement = 'https://github.com/spaarke-dev/spaarke/issues/1#issuecomment-1' }
        { Merge-TableRibbonDiff (Read-Doc $script:CbExport) 'sprk_matter' $script:Template @($change) } | Should -Throw "*fx-set-missing*sprk.No.Such.Button*not defined in this table's RibbonDiff*"
    }

    It 'group: adds the Create menu and moves the named buttons into its section, in the listed order; nothing else changes' {
        $r = Merge-CommandBar 'group'
        $menu = 'sprk.CommandBar.sprk_matter.Form.Create'
        $action = $r.Doc.SelectSingleNode("//*[local-name()='CustomAction'][@Id='$menu.CustomAction']")
        $action.GetAttribute('Location') | Should -Be 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'
        $action.GetAttribute('Sequence') | Should -Be '60'
        $flyout = $action.SelectSingleNode('.//*[local-name()="FlyoutAnchor"]')
        $flyout.GetAttribute('Id') | Should -Be $menu
        # the menu button carries the position itself: the modern bar orders by the control's Sequence (Project form, 2026-12-06)
        $flyout.GetAttribute('Sequence') | Should -Be '60'
        $flyout.GetAttribute('ModernImage') | Should -Be 'Add'
        $flyout.GetAttribute('LabelText') | Should -Be "`$LocLabels:$menu.Label"
        $flyout.SelectSingleNode('Menu').GetAttribute('Id') | Should -Be "$menu.Menu"
        $flyout.SelectSingleNode('Menu/MenuSection').GetAttribute('Id') | Should -Be "$menu.Section"
        $flyout.SelectSingleNode('Menu/MenuSection/Controls').GetAttribute('Id') | Should -Be "$menu.Controls"
        $r.Doc.SelectSingleNode("//*[local-name()='CommandDefinition'][@Id='$menu.Command']") | Should -Not -BeNullOrEmpty
        $r.Doc.SelectSingleNode("//*[local-name()='LocLabel'][@Id='$menu.Label']//*[local-name()='Title']").GetAttribute('description') | Should -Be 'Create'

        $members = 'CreateEvent', 'CreateProject', 'CreateTodo', 'SummarizeFiles', 'FindSimilar'
        for ($i = 0; $i -lt $members.Count; $i++) {
            $moved = $r.Doc.SelectSingleNode("//*[local-name()='CustomAction'][@Id='sprk.Wizard.Matter.$($members[$i]).CustomAction']")
            $moved.GetAttribute('Location') | Should -Be "$menu.Controls._children"
            $moved.GetAttribute('Sequence') | Should -Be ([string] (10 * ($i + 1)))
            $moved.SelectSingleNode('.//*[local-name()="Button"]').HasAttribute('TemplateAlias') | Should -BeFalse
        }
        # the Create To Do button keeps its own icon; the Playbook Library CustomAction (not a member) is untouched
        $r.Doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateTodo.Button"]').GetAttribute('Image16by16') | Should -Be '$webresource:sprk_ToDoCheckmark32.svg'
        $movedIds = $members | ForEach-Object { "sprk.Wizard.Matter.$_.CustomAction" }
        Assert-OthersUnchanged $r.Doc -Except $movedIds -Added @("$menu.CustomAction", "$menu.Command", "$menu.Label")
        $r.Result.Touched | Should -Contain $menu
    }

    It 'group: is idempotent (a second merge of the output gives the same output and one menu)' {
        $r = Merge-CommandBar 'group'
        $first = Save-ToText $r.Doc
        $again = Read-Doc (Join-Path $TestDrive 'group-first.xml' | ForEach-Object { Set-Content -LiteralPath $_ -Value $first -NoNewline; $_ })
        [void] (Merge-TableRibbonDiff $again 'sprk_matter' $script:Template $r.Changes)
        (Save-ToText $again) | Should -BeExactly $first
        @($again.SelectNodes('//*[@Id="sprk.CommandBar.sprk_matter.Form.Create"]')) | Should -HaveCount 1
    }

    It 'group: fails naming the member when it is not defined in the RibbonDiff, and changes nothing' {
        $r = Read-Doc $script:CbExport
        $before = Save-ToText $r
        $change = [pscustomobject] @{ kind = 'group'; bar = 'Form'; row = 'fx-group-missing'; menu = [pscustomobject] @{ id = 'sprk.CommandBar.sprk_matter.Form.Create'; label = 'Create'; location = 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'; sequence = '60' }; members = @('sprk.Wizard.Matter.CreateEvent.Button', 'sprk.Wizard.Matter.Nope.Button'); ownedBy = 'x' }
        { Invoke-CommandBarChange $r.DocumentElement $change } | Should -Throw "*fx-group-missing*sprk.Wizard.Matter.Nope.Button*"
        (Save-ToText $r) | Should -BeExactly $before
    }

    Context 'group: placement and guards' {
        BeforeAll {
            $script:Menu = 'sprk.CommandBar.sprk_matter.Form.Create'
            function New-GroupChange([string[]] $Members, [string] $Bar = 'Form', [string] $MenuId = $script:Menu, [string] $Location = 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children') {
                [pscustomobject] @{ kind = 'group'; bar = $Bar; row = 'fx-group-guard'; menu = [pscustomobject] @{ id = $MenuId; label = 'Create'; location = $Location; sequence = '60' }; members = $Members; ownedBy = 'x' }
            }
            function Get-ActionOrder([xml] $Doc) { @($Doc.DocumentElement.SelectNodes("*[local-name()='CustomActions']/*[@Id]") | ForEach-Object { $_.GetAttribute('Id') }) }
        }

        It 'A: the menu CustomAction goes before the member that is first IN THE DOCUMENT, whatever order the members are listed in' {
            $doc = Read-Doc $script:CbExport
            $inFile = 'CreateEvent', 'CreateProject', 'CreateTodo', 'SummarizeFiles', 'FindSimilar'
            $reversed = @($inFile | Sort-Object { [array]::IndexOf($inFile, $_) } -Descending | ForEach-Object { "sprk.Wizard.Matter.$_.Button" })
            [void] (Invoke-CommandBarChange $doc.DocumentElement (New-GroupChange $reversed))
            $order = Get-ActionOrder $doc
            $menuAt = $order.IndexOf("$script:Menu.CustomAction")
            $menuAt | Should -BeGreaterOrEqual 0
            foreach ($name in $inFile) { $order.IndexOf("sprk.Wizard.Matter.$name.CustomAction") | Should -BeGreaterThan $menuAt -Because "$name targets $script:Menu.Controls._children, so the menu must be defined first" }
            # the listed order is still the menu order
            $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Sequence') | Should -Be '10'
            $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateEvent.CustomAction"]').GetAttribute('Sequence') | Should -Be '50'
        }

        It 'C: a member nested inside another flyout/menu is refused, naming the row and the member, and nothing changes' {
            $doc = Read-Doc $script:CbExport
            $before = Save-ToText $doc
            { Invoke-CommandBarChange $doc.DocumentElement (New-GroupChange @('sprk.Wizard.Matter.CreateEvent.Button', 'sprk.Wizard.Matter.PlaybookLibrary.Button')) } |
                Should -Throw "*fx-group-guard*sprk.Wizard.Matter.PlaybookLibrary.Button*nested inside another flyout or menu*"
            (Save-ToText $doc) | Should -BeExactly $before
        }

        It 'C: a member whose CustomAction is on another bar than the menu''s is refused, naming the row and the member; a member on the menu''s own bar is not' {
            $doc = Read-Doc $script:CbExport
            $before = Save-ToText $doc
            { Invoke-CommandBarChange $doc.DocumentElement (New-GroupChange @('sprk.Wizard.Matter.CreateEvent.Button', 'sprk.Matter.NewWizard.Grid.Button')) } |
                Should -Throw "*fx-group-guard*sprk.Matter.NewWizard.Grid.Button*HomepageGrid bar*Form bar*"
            (Save-ToText $doc) | Should -BeExactly $before
            { Invoke-CommandBarChange $doc.DocumentElement (New-GroupChange @('sprk.Matter.NewWizard.Grid.Button') -Bar HomepageGrid -MenuId 'sprk.CommandBar.sprk_matter.Grid.More' -Location 'Mscrm.HomepageGrid.sprk_matter.MainTab.Actions.Controls._children') } | Should -Not -Throw
        }

        It 'C: a menu id that is, or derives into, an id already in the RibbonDiff is refused and nothing changes; a re-run of the change itself is not a collision' -ForEach @(
            @{ MenuId = 'sprk.Wizard.Matter.PlaybookLibrary.Flyout'; Collides = 'sprk.Wizard.Matter.PlaybookLibrary.Flyout' }
            @{ MenuId = 'sprk.Wizard.Matter.CreateEvent'; Collides = 'sprk.Wizard.Matter.CreateEvent.CustomAction' }
            @{ MenuId = 'sprk.Wizard.Matter.CreateEvent.Label'; Collides = 'sprk.Wizard.Matter.CreateEvent.Label' }
            @{ MenuId = 'sprk.Wizard.Matter.PlaybookLibrary.Button'; Collides = 'sprk.Wizard.Matter.PlaybookLibrary.Button' }
        ) {
            $doc = Read-Doc $script:CbExport
            $before = Save-ToText $doc
            { Invoke-CommandBarChange $doc.DocumentElement (New-GroupChange @('sprk.Wizard.Matter.CreateProject.Button') -MenuId $MenuId) } | Should -Throw "*fx-group-guard*'$Collides'*already belongs to an existing*"
            (Save-ToText $doc) | Should -BeExactly $before
        }

        It 'C: running the same group change twice is not a collision (its own output is replaced)' {
            $doc = Read-Doc $script:CbExport
            $change = New-GroupChange @('sprk.Wizard.Matter.CreateEvent.Button', 'sprk.Wizard.Matter.CreateProject.Button')
            [void] (Invoke-CommandBarChange $doc.DocumentElement $change)
            $first = Save-ToText $doc
            { Invoke-CommandBarChange $doc.DocumentElement $change } | Should -Not -Throw
            (Save-ToText $doc) | Should -BeExactly $first
        }
    }

    Context 'set: Sequence is placement' {
        BeforeAll {
            function New-SetChange([string] $Control, [hashtable] $Attributes) {
                [pscustomobject] @{ kind = 'set'; bar = 'Form'; row = 'fx-set-seq'; control = $Control; attributes = [pscustomobject] $Attributes; ownedBy = 'x'; agreement = 'https://github.com/spaarke-dev/spaarke/issues/1#issuecomment-1' }
            }
        }

        It 'D: a Sequence aimed at a Button inside a CustomAction is applied to that CustomAction (the placement), and the other attributes still go to the Button' {
            $doc = Read-Doc $script:CbExport
            [void] (Invoke-CommandBarChange $doc.DocumentElement (New-SetChange 'sprk.Wizard.Matter.CreateEvent.Button' @{ Sequence = '7'; LabelText = 'Make Event' }))
            $action = $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateEvent.CustomAction"]')
            $action.GetAttribute('Sequence') | Should -Be '7'
            $action.GetAttribute('Location') | Should -Be 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'
            $button = $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateEvent.Button"]')
            $button.GetAttribute('LabelText') | Should -Be 'Make Event'
            $action.GetAttribute('LabelText') | Should -BeNullOrEmpty
            Assert-OthersUnchanged $doc -Except @('sprk.Wizard.Matter.CreateEvent.CustomAction')
        }

        It 'D: a Sequence aimed at the CustomAction id still sets that CustomAction, and leaves the Button inside alone' {
            $doc = Read-Doc $script:CbExport
            [void] (Invoke-CommandBarChange $doc.DocumentElement (New-SetChange 'sprk.Wizard.Matter.CreateEvent.CustomAction' @{ Sequence = '9' }))
            $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateEvent.CustomAction"]').GetAttribute('Sequence') | Should -Be '9'
            $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateEvent.Button"]').HasAttribute('Sequence') | Should -BeFalse
        }

        It 'D: a Sequence aimed at a Button nested in a flyout''s menu changes that Button only (the menu places it; the flyout''s CustomAction keeps its own place)' {
            $doc = Read-Doc $script:CbExport
            [void] (Invoke-CommandBarChange $doc.DocumentElement (New-SetChange 'sprk.Wizard.Matter.PlaybookLibrary.Button' @{ Sequence = '25' }))
            $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.PlaybookLibrary.Button"]').GetAttribute('Sequence') | Should -Be '25'
            $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.PlaybookLibrary.CustomAction"]').GetAttribute('Sequence') | Should -Be '55'
        }
    }

    Context 'unhide: the row names the hide''s location' {
        It 'E: refuses a HideCustomAction that hides something other than the row''s location, and changes nothing' {
            $doc = Read-Doc $script:CbExport
            $before = Save-ToText $doc
            $row = [pscustomobject] @{ kind = 'unhide'; bar = 'HomepageGrid'; row = 'fx-unhide-wrong'; hideAction = 'sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide'; location = 'Mscrm.HomepageGrid.sprk_matter.Other'; ownedBy = 'x' }
            { Invoke-CommandBarChange $doc.DocumentElement $row } | Should -Throw "*fx-unhide-wrong*hides 'Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo'*'Mscrm.HomepageGrid.sprk_matter.Other'*"
            (Save-ToText $doc) | Should -BeExactly $before
        }

        It 'E: a row without a location is refused by the loader (schema) and by the merge''s own check' {
            $row = [pscustomobject] @{ kind = 'unhide'; bar = 'HomepageGrid'; row = 'fx-unhide-nolocation'; hideAction = 'sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide'; ownedBy = 'x'; agreement = 'https://github.com/spaarke-dev/spaarke/issues/1#issuecomment-1' }
            { Assert-CommandBarRow $row 'sprk_matter' } | Should -Throw '*fx-unhide-nolocation*location*'
            $path = Join-Path $TestDrive 'unhide-nolocation.json'
            Set-Content -LiteralPath $path -Value '{"version":1,"tables":{"sprk_matter":[{"kind":"unhide","bar":"HomepageGrid","row":"r","hideAction":"sprk.X.Hide","ownedBy":"x"}]}}'
            { Read-CommandBarStandard $path (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter') } | Should -Throw '*does not match*'
        }
    }

    It 'remove: removes the CustomAction and everything in it, keeps the command and label, reports the ids as touched; idempotent' {
        $r = Merge-CommandBar 'remove'
        $r.Doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.PlaybookLibrary.CustomAction"]') | Should -BeNullOrEmpty
        $r.Doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.PlaybookLibrary.Flyout"]') | Should -BeNullOrEmpty
        $r.Doc.SelectSingleNode('//*[local-name()="CommandDefinition"][@Id="sprk.Wizard.Matter.PlaybookLibrary.Command"]') | Should -Not -BeNullOrEmpty
        $r.Result.Touched | Should -Contain 'sprk.Wizard.Matter.PlaybookLibrary.Button'
        Assert-OthersUnchanged $r.Doc -Except @('sprk.Wizard.Matter.PlaybookLibrary.CustomAction')
        $again = Merge-TableRibbonDiff $r.Doc 'sprk_matter' $script:Template $r.Changes
        $again.Touched | Should -HaveCount 0
    }

    It 'refuses a kind it does not support' {
        { Invoke-CommandBarChange (Read-Doc $script:CbExport).DocumentElement ([pscustomobject] @{ kind = 'explode'; row = 'x' }) } | Should -Throw '*not supported*'
    }

    It 'the merge guard: a control the merge loses that no change explains stops it, naming the control (control ids, not only command ids)' {
        Mock Invoke-CommandBarChange {
            $victim = $Root.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.PlaybookLibrary.CustomAction"]')
            [void] $victim.ParentNode.RemoveChild($victim)
            @()
        }
        $change = [pscustomobject] @{ kind = 'hide'; row = 'x'; location = 'Mscrm.X' }
        { Merge-TableRibbonDiff (Read-Doc $script:CbExport) 'sprk_matter' $script:Template @($change) } | Should -Throw '*dropped existing control*sprk.Wizard.Matter.PlaybookLibrary.CustomAction*'
    }

    It 'the merge guard does not fire when a change explains the loss (remove) or when only theme nodes go' {
        { Merge-CommandBar 'remove' } | Should -Not -Throw
        { Merge-TableRibbonDiff (Read-Doc (Join-Path $script:Fx 'export-sprk_matter.RibbonDiff.xml')) 'sprk_matter' $script:Template } | Should -Not -Throw
    }
}

Describe 'command-bar relabel, icon and move (task 044 fixtures: the shapes the owner-approved standard uses)' {
    BeforeAll {
        $script:CbDir = Join-Path $script:Fx 'command-bar'
        $script:CbExport = Join-Path $script:CbDir 'ribbondiff-matter-form.xml'
        function Merge-Fixture([string] $Kind, [xml] $Doc = (Read-Doc $script:CbExport)) {
            $standard = Read-CommandBarStandard (Join-Path $script:CbDir "$Kind.json") (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter')
            $changes = (Get-CommandBarChanges $standard 'sprk_matter').Apply
            [void] (Merge-TableRibbonDiff $Doc 'sprk_matter' $script:Template $changes)
            [pscustomobject] @{ Doc = $Doc; Changes = $changes }
        }
        function Get-Attrs($Doc, [string] $Id) {
            $node = $Doc.SelectSingleNode("//*[@Id='$Id']")
            $map = @{}
            foreach ($a in $node.Attributes) { $map[$a.Name] = $a.Value }
            $map
        }
        # Every owned node except the named ones is byte-identical to the export.
        function Assert-Untouched([xml] $After, [string[]] $Except) {
            $before = Get-OwnedNodes (Read-Doc $script:CbExport)
            $now = Get-OwnedNodes $After
            @($now.Keys | Sort-Object) | Should -Be @($before.Keys | Sort-Object)
            foreach ($id in $before.Keys) { if ($Except -notcontains $id) { $now[$id] | Should -BeExactly $before[$id] -Because "$id must be unchanged" } }
        }
    }

    It 'relabel: LabelText and Alt change on the named button, every other attribute and node stay as exported, and a second pass changes nothing' {
        $was = Get-Attrs (Read-Doc $script:CbExport) 'sprk.Matter.NewWizard.Grid.Button'
        $r = Merge-Fixture 'relabel'
        $now = Get-Attrs $r.Doc 'sprk.Matter.NewWizard.Grid.Button'
        $now['LabelText'] | Should -Be 'New Matter'
        $now['Alt'] | Should -Be 'New Matter'
        foreach ($name in $was.Keys | Where-Object { $_ -ne 'LabelText' }) { $now[$name] | Should -Be $was[$name] -Because "$name was not part of the relabel" }
        @($now.Keys | Where-Object { -not $was.ContainsKey($_) } | Sort-Object) | Should -Be @('Alt')
        Assert-Untouched $r.Doc -Except @('sprk.Matter.NewWizard.Grid.CustomAction')
        $once = $r.Doc.OuterXml
        [void] (Merge-TableRibbonDiff $r.Doc 'sprk_matter' $script:Template $r.Changes)
        $r.Doc.OuterXml | Should -BeExactly $once
    }

    It 'icon: all three image attributes are set to the web resource, an existing ModernImage is replaced, and nothing else on the control changes' {
        $was = Get-Attrs (Read-Doc $script:CbExport) 'sprk.Matter.NewWizard.Grid.Button'
        $was['ModernImage'] | Should -Be 'CommandBarNewIcon'
        $r = Merge-Fixture 'icon'
        $event = Get-Attrs $r.Doc 'sprk.Wizard.Matter.CreateEvent.Button'
        foreach ($name in 'Image16by16', 'Image32by32', 'ModernImage') { $event[$name] | Should -Be '$webresource:sprk_/icons/cmd/calendar-add.svg' }
        $new = Get-Attrs $r.Doc 'sprk.Matter.NewWizard.Grid.Button'
        foreach ($name in 'Image16by16', 'Image32by32', 'ModernImage') { $new[$name] | Should -Be '$webresource:sprk_/icons/cmd/add.svg' }
        foreach ($name in 'Command', 'LabelText', 'Sequence', 'TemplateAlias') { $new[$name] | Should -Be $was[$name] }
        Assert-Untouched $r.Doc -Except @('sprk.Wizard.Matter.CreateEvent.CustomAction', 'sprk.Matter.NewWizard.Grid.CustomAction')
        $once = $r.Doc.OuterXml
        [void] (Merge-TableRibbonDiff $r.Doc 'sprk_matter' $script:Template $r.Changes)
        $r.Doc.OuterXml | Should -BeExactly $once
    }

    It 'move within a group: a Sequence change reorders the control and nothing else, and is idempotent' {
        $before = Read-Doc $script:CbExport
        $before.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Sequence') | Should -Be '54'
        $r = Merge-Fixture 'move'
        $r.Doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Sequence') | Should -Be '49'
        $r.Doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Location') | Should -Be 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'
        Assert-Untouched $r.Doc -Except @('sprk.Wizard.Matter.FindSimilar.CustomAction')
        $once = $r.Doc.OuterXml
        [void] (Merge-TableRibbonDiff $r.Doc 'sprk_matter' $script:Template $r.Changes)
        $r.Doc.OuterXml | Should -BeExactly $once
    }

    It 'a move across groups cannot be written: Location is not an attribute set may change, so the schema refuses it' {
        $path = Join-Path $TestDrive 'move-location.json'
        Set-Content -LiteralPath $path -Value '{"version":1,"tables":{"sprk_matter":[{"kind":"set","bar":"Form","row":"r","control":"sprk.Wizard.Matter.FindSimilar.Button","attributes":{"Location":"Mscrm.Form.sprk_matter.MainTab.Management.Controls._children"},"ownedBy":"x"}]}}'
        { Read-CommandBarStandard $path (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter') } | Should -Throw '*does not match*'
    }
}

Describe 'command-bar move (a CustomAction changes group on the SAME bar and gets a new Sequence; task 044 follow-up)' {
    BeforeAll {
        $script:CbDir = Join-Path $script:Fx 'command-bar'
        $script:CbExport = Join-Path $script:CbDir 'ribbondiff-matter-form.xml'
        $script:SaveGroup = 'Mscrm.Form.sprk_matter.MainTab.Save.Controls._children'
        $script:ManagementGroup = 'Mscrm.HomepageGrid.sprk_matter.MainTab.Management.Controls._children'
        $script:ActionsGroup = 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'
        $script:MoveAgreement = 'https://github.com/spaarke-dev/spaarke/issues/3000#issuecomment-1'
        function New-MoveRow([string] $Control, [string] $Bar, [string] $Location, [string] $Sequence = '11', [switch] $NoOwner) {
            $row = [ordered] @{ kind = 'move'; bar = $Bar; row = 'fx-move'; control = $Control; location = $Location; sequence = $Sequence }
            if (-not $NoOwner) { $row.ownedBy = 'x'; $row.agreement = $script:MoveAgreement }
            [pscustomobject] $row
        }
        # Every owned node except the named ones is byte-identical to the export.
        function Assert-OnlyChanged([xml] $After, [string[]] $Except) {
            $before = Get-OwnedNodes (Read-Doc $script:CbExport)
            $now = Get-OwnedNodes $After
            @($now.Keys | Sort-Object) | Should -Be @($before.Keys | Sort-Object)
            foreach ($id in $before.Keys) { if ($Except -notcontains $id) { $now[$id] | Should -BeExactly $before[$id] -Because "$id must be unchanged" } }
        }
        # A ribbon fragment holding one group with the given controls (what -Verify reads).
        function New-GroupRibbon([string] $GroupId, [string] $ControlsXml) { [xml] "<R><Group Id=`"$GroupId`"><Controls Id=`"$GroupId.Controls`">$ControlsXml</Controls></Group></R>" }
    }

    It 'must fire: the CustomAction of the named Button goes to the destination group at the new Sequence, the Button carries the Sequence too, the id is reported as touched, and nothing else changes' {
        $doc = Read-Doc $script:CbExport
        $wasButton = @{}; foreach ($a in $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.Button"]').Attributes) { $wasButton[$a.Name] = $a.Value }
        $touched = Invoke-CommandBarChange $doc.DocumentElement (New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:SaveGroup) 'sprk_matter'
        $touched | Should -Be @('sprk.Wizard.Matter.FindSimilar.CustomAction')
        $action = $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]')
        $action.GetAttribute('Location') | Should -Be $script:SaveGroup
        $action.GetAttribute('Sequence') | Should -Be '11'
        $button = $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.Button"]')
        $button.GetAttribute('Sequence') | Should -Be '11'
        foreach ($name in $wasButton.Keys) { $button.GetAttribute($name) | Should -Be $wasButton[$name] -Because "$name is not part of the move" }
        Assert-OnlyChanged $doc -Except @('sprk.Wizard.Matter.FindSimilar.CustomAction')
    }

    It 'must fire: the same move named by the CustomAction id moves it and leaves the Button''s own Sequence alone' {
        $doc = Read-Doc $script:CbExport
        [void] (Invoke-CommandBarChange $doc.DocumentElement (New-MoveRow 'sprk.Wizard.Matter.FindSimilar.CustomAction' 'Form' $script:SaveGroup) 'sprk_matter')
        $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Location') | Should -Be $script:SaveGroup
        $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.Button"]').HasAttribute('Sequence') | Should -BeFalse
    }

    It 'must fire on both bars through the loader and the merge: a list view button goes to the Management group, a form button to the Save group, and a second pass changes nothing' {
        $standard = Read-CommandBarStandard (Join-Path $script:CbDir 'move-kind.json') (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter')
        $changes = (Get-CommandBarChanges $standard 'sprk_matter').Apply
        $changes | Should -HaveCount 2
        $doc = Read-Doc $script:CbExport
        $result = Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes
        $result.Touched | Should -Contain 'sprk.Matter.NewWizard.Grid.CustomAction'
        $result.Touched | Should -Contain 'sprk.Wizard.Matter.FindSimilar.CustomAction'
        $doc.SelectSingleNode('//*[@Id="sprk.Matter.NewWizard.Grid.CustomAction"]').GetAttribute('Location') | Should -Be $script:ManagementGroup
        $doc.SelectSingleNode('//*[@Id="sprk.Matter.NewWizard.Grid.CustomAction"]').GetAttribute('Sequence') | Should -Be '3'
        $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Location') | Should -Be $script:SaveGroup
        Assert-OnlyChanged $doc -Except @('sprk.Matter.NewWizard.Grid.CustomAction', 'sprk.Wizard.Matter.FindSimilar.CustomAction')
        $once = $doc.OuterXml
        [void] (Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes)
        $doc.OuterXml | Should -BeExactly $once
    }

    It 'must not fire against a legitimate reorder: the destination may be the control''s own group (new Sequence only)' {
        $doc = Read-Doc $script:CbExport
        [void] (Invoke-CommandBarChange $doc.DocumentElement (New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:ActionsGroup '49') 'sprk_matter')
        $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Location') | Should -Be $script:ActionsGroup
        $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.FindSimilar.CustomAction"]').GetAttribute('Sequence') | Should -Be '49'
    }

    It 'refuses and changes nothing: <Name>' -ForEach @(
        @{ Name = 'a destination on the other bar'; Control = 'sprk.Wizard.Matter.FindSimilar.Button'; Bar = 'Form'; Location = 'Mscrm.HomepageGrid.sprk_matter.MainTab.Management.Controls._children'; Seq = '11'; Expect = '*never leaves its bar*' }
        @{ Name = 'a destination inside another menu'; Control = 'sprk.Wizard.Matter.FindSimilar.Button'; Bar = 'Form'; Location = 'sprk.CommandBar.sprk_matter.Form.Create.Controls._children'; Seq = '11'; Expect = '*never leaves its bar*' }
        @{ Name = 'a destination on another table'; Control = 'sprk.Wizard.Matter.FindSimilar.Button'; Bar = 'Form'; Location = 'Mscrm.Form.sprk_project.MainTab.Save.Controls._children'; Seq = '11'; Expect = "*not on this table's Form bar*" }
        @{ Name = 'a destination that is a group, not its Controls._children'; Control = 'sprk.Wizard.Matter.FindSimilar.Button'; Bar = 'Form'; Location = 'Mscrm.Form.sprk_matter.MainTab.Save'; Seq = '11'; Expect = "*not a group's Controls._children*" }
        @{ Name = 'a form button on a row that says list view (the control is on the wrong bar)'; Control = 'sprk.Wizard.Matter.FindSimilar.Button'; Bar = 'HomepageGrid'; Location = 'Mscrm.HomepageGrid.sprk_matter.MainTab.Management.Controls._children'; Seq = '5'; Expect = "*not on the row's HomepageGrid bar*" }
        @{ Name = 'a list view button on a row that says form (the control is on the wrong bar)'; Control = 'sprk.Matter.NewWizard.Grid.Button'; Bar = 'Form'; Location = 'Mscrm.Form.sprk_matter.MainTab.Save.Controls._children'; Seq = '11'; Expect = "*not on the row's Form bar*" }
        @{ Name = 'a control nested in a flyout (its CustomAction would take the flyout along)'; Control = 'sprk.Wizard.Matter.PlaybookLibrary.Button'; Bar = 'Form'; Location = 'Mscrm.Form.sprk_matter.MainTab.Save.Controls._children'; Seq = '11'; Expect = '*nested inside another flyout or menu*' }
        @{ Name = 'a control the RibbonDiff does not define'; Control = 'sprk.No.Such.Button'; Bar = 'Form'; Location = 'Mscrm.Form.sprk_matter.MainTab.Save.Controls._children'; Seq = '11'; Expect = "*not defined in this table's RibbonDiff*" }
        @{ Name = 'a sequence that is not a number'; Control = 'sprk.Wizard.Matter.FindSimilar.Button'; Bar = 'Form'; Location = 'Mscrm.Form.sprk_matter.MainTab.Save.Controls._children'; Seq = 'first'; Expect = '*numeric sequence*' }
    ) {
        $doc = Read-Doc $script:CbExport
        $before = Save-ToText $doc
        { Invoke-CommandBarChange $doc.DocumentElement (New-MoveRow $Control $Bar $Location $Seq) 'sprk_matter' } | Should -Throw $Expect
        (Save-ToText $doc) | Should -BeExactly $before
    }

    It 'refuses a row that names no owner, naming ownedBy (a move touches another project''s control)' {
        { Assert-CommandBarRow (New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:SaveGroup -NoOwner) 'sprk_matter' } | Should -Throw '*ownedBy*'
        { Assert-CommandBarRow (New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:SaveGroup) 'sprk_matter' } | Should -Not -Throw
    }

    It 'refuses any row on a New button or Push Updates node: only the native-create merge writes those (one writer, 2026-12-06)' {
        $rows = @(
            (New-MoveRow 'sprk.NativeCreate.sprk_matter.Form.New' 'Form' $script:SaveGroup)
            [pscustomobject] @{ kind = 'set'; bar = 'Form'; row = 'fx-set-push'; control = 'sprk.matter.fieldmapping.push.Button'; attributes = [pscustomobject] @{ LabelText = 'x' }; ownedBy = 'x' }
            [pscustomobject] @{ kind = 'hide'; bar = 'Form'; row = 'fx-hide-new'; location = 'sprk.NativeCreate.sprk_matter.Form.New' }
        )
        foreach ($row in $rows) { { Assert-CommandBarRow $row 'sprk_matter' } | Should -Throw '*only NativeCreateRibbons/Merge-NativeCreateRibbon.ps1 writes*' -Because $row.row }
    }

    It 'still accepts a row next to them: the platform New on a table, and a Spaarke button whose id only mentions push' {
        { Assert-CommandBarRow ([pscustomobject] @{ kind = 'hide'; bar = 'Form'; row = 'fx-hide-oob'; location = 'Mscrm.Form.sprk_matter.Deactivate' }) 'sprk_matter' } | Should -Not -Throw
        { Assert-CommandBarRow (New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:SaveGroup) 'sprk_matter' } | Should -Not -Throw
    }

    It 'the schema refuses a move row with no sequence, a non-numeric one, and a location that is not a bar''s Controls._children' -ForEach @(
        @{ Row = '{"kind":"move","bar":"Form","row":"r","control":"sprk.A.Button","location":"Mscrm.Form.sprk_matter.MainTab.Save.Controls._children","ownedBy":"x"}' }
        @{ Row = '{"kind":"move","bar":"Form","row":"r","control":"sprk.A.Button","location":"Mscrm.Form.sprk_matter.MainTab.Save.Controls._children","sequence":"first","ownedBy":"x"}' }
        @{ Row = '{"kind":"move","bar":"Form","row":"r","control":"sprk.A.Button","location":"Mscrm.Form.sprk_matter.MainTab.Save","sequence":"11","ownedBy":"x"}' }
        @{ Row = '{"kind":"move","bar":"Form","row":"r","control":"sprk.A.Button","location":"sprk.Menu.Controls._children","sequence":"11","ownedBy":"x"}' }
        @{ Row = '{"kind":"move","bar":"Form","row":"r","control":"sprk.A.Button","location":"Mscrm.Form.sprk_matter.MainTab.Save.Controls._children","sequence":"11","ownedBy":"x","attributes":{"Location":"y"}}' }
    ) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
        Set-Content -LiteralPath $path -Value "{`"version`":1,`"tables`":{`"sprk_matter`":[$Row]}}"
        { Read-CommandBarStandard $path (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter') } | Should -Throw '*does not match*'
    }

    It 'a move row waits for its agreement like any row on another project''s control, and the dry run says so' {
        $waiting = Get-CommandBarChanges ([pscustomobject] @{ tables = [pscustomobject] @{ sprk_matter = @(New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:SaveGroup) } } ) 'sprk_matter'
        $waiting.Apply | Should -HaveCount 1
        $row = New-MoveRow 'sprk.Wizard.Matter.FindSimilar.Button' 'Form' $script:SaveGroup; $row.PSObject.Properties.Remove('agreement')
        $waiting = Get-CommandBarChanges ([pscustomobject] @{ tables = [pscustomobject] @{ sprk_matter = @($row) } }) 'sprk_matter'
        $waiting.Apply | Should -HaveCount 0
        $waiting.Waiting | Should -HaveCount 1
        $path = Join-Path $TestDrive 'move-waiting.json'
        Set-Content -LiteralPath $path -Value '{"version":1,"tables":{"sprk_matter":[{"kind":"move","bar":"Form","row":"fx-move-waiting","control":"sprk.Wizard.Matter.FindSimilar.Button","location":"Mscrm.Form.sprk_matter.MainTab.Save.Controls._children","sequence":"11","ownedBy":"wizard ribbon family"}]}}'
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', $path)
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match "SKIPPED sprk_matter: fx-move-waiting touches wizard ribbon family's control; no recorded agreement"
        $r.Output | Should -Match '0 change\(s\) to apply, 1 skipped'
    }

    Context '-Verify checks the control''s parent group and its order, positively' {
        BeforeAll {
            $script:Row = New-MoveRow 'sprk.Matter.NewWizard.Grid.Button' 'HomepageGrid' $script:ManagementGroup '3'
            $script:Group = 'Mscrm.HomepageGrid.sprk_matter.MainTab.Management'
            function Test-Move([xml] $Ribbon) { Test-StandardChange $Ribbon $script:Row }
        }

        It 'passes: the control is in the destination Controls, in Sequence order' {
            Test-Move (New-GroupRibbon $script:Group '<Button Id="a" Sequence="1" /><Button Id="sprk.Matter.NewWizard.Grid.Button" Sequence="3" /><Button Id="b" Sequence="20" /><Button Id="c" />') | Should -BeNullOrEmpty
        }

        It 'passes a control that carries no Sequence of its own, so long as its place agrees with the siblings'' Sequences' {
            Test-Move (New-GroupRibbon $script:Group '<Button Id="a" Sequence="1" /><Button Id="sprk.Matter.NewWizard.Grid.Button" /><Button Id="b" Sequence="20" />') | Should -BeNullOrEmpty
        }

        It 'fails: the control is missing' {
            Test-Move (New-GroupRibbon $script:Group '<Button Id="a" Sequence="1" />') | Should -BeLike '*sprk.Matter.NewWizard.Grid.Button is not on the HomepageGrid bar*'
        }

        It 'fails: the control is in another group' {
            Test-Move (New-GroupRibbon 'Mscrm.HomepageGrid.sprk_matter.MainTab.Actions' '<Button Id="sprk.Matter.NewWizard.Grid.Button" Sequence="3" />') | Should -BeLike "*in 'Mscrm.HomepageGrid.sprk_matter.MainTab.Actions.Controls', expected 'Mscrm.HomepageGrid.sprk_matter.MainTab.Management.Controls'*"
        }

        It 'fails: the control comes after a sibling with a higher Sequence, and before one with a lower' {
            Test-Move (New-GroupRibbon $script:Group '<Button Id="b" Sequence="20" /><Button Id="sprk.Matter.NewWizard.Grid.Button" Sequence="3" />') | Should -BeLike '*comes after b (Sequence 20)*'
            Test-Move (New-GroupRibbon $script:Group '<Button Id="sprk.Matter.NewWizard.Grid.Button" Sequence="3" /><Button Id="a" Sequence="1" />') | Should -BeLike '*comes before a (Sequence 1)*'
        }

        It 'fails: the control''s own Sequence is not the row''s' {
            Test-Move (New-GroupRibbon $script:Group '<Button Id="sprk.Matter.NewWizard.Grid.Button" Sequence="9" />') | Should -BeLike "*Sequence is '9', expected '3'*"
        }

        It 'is part of -Verify of a table: a table whose control sits in the destination group passes, one whose control is still in Actions fails naming it' {
            $group = "<Group Id=`"$script:Group`"><Controls Id=`"$script:Group.Controls`"><Button Id=`"sprk.Matter.NewWizard.Grid.Button`" Sequence=`"3`" /></Controls></Group>"
            (Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $group) -Changes @($script:Row)).Count | Should -Be 0
            $failures = Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -ExtraGridXml '<Button Id="sprk.Matter.NewWizard.Grid.Button" Sequence="3" />') -Changes @($script:Row)
            @($failures) | Should -HaveCount 1
            $failures[0] | Should -BeLike "*sprk.Matter.NewWizard.Grid.Button is in 'Mscrm.HomepageGrid.sprk_matter.MainTab.ExportData.Controls'*"
        }
    }
}

Describe 'command-bar add (deploys a button that exists only in a checked-in source fragment; decision 8)' {
    BeforeAll {
        $script:CbDir = Join-Path $script:Fx 'command-bar'
        $script:CbExport = Join-Path $script:CbDir 'ribbondiff-matter-form.xml'
        $script:AddFragment = 'infrastructure/dataverse/ribbon/ThemeSwitch/fixtures/command-bar/add-fragment.xml'
        $script:AddAgreement = 'https://github.com/spaarke-dev/spaarke/issues/3000#issuecomment-1'
        function New-AddRow([string[]] $CustomActions = @('sprk.Fx.Matter.AddTodo.CustomAction'), [string] $Fragment = $script:AddFragment, [string] $Bar = 'Form') {
            [pscustomobject] @{ kind = 'add'; bar = $Bar; row = 'fx-add'; fragment = $Fragment; customActions = $CustomActions; ownedBy = 'smart-todo'; agreement = $script:AddAgreement }
        }
        function Get-AddStandard {
            $standard = Read-CommandBarStandard (Join-Path $script:CbDir 'add.json') (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter')
            Get-CommandBarChanges $standard 'sprk_matter'
        }
        # A rule element added to the target before the merge (to show a skip or a refusal).
        function Add-TargetRule([xml] $Doc, [string] $Section, [string] $Xml) {
            $container = $Doc.DocumentElement.SelectSingleNode("*[local-name()='RuleDefinitions']/*[local-name()='$Section']")
            [void] $container.AppendChild($Doc.ImportNode(([xml] $Xml).DocumentElement, $true))
        }
        function Assert-OthersUnchangedAdd([xml] $After, [string[]] $Added) {
            $before = Get-OwnedNodes (Read-Doc $script:CbExport)
            $now = Get-OwnedNodes $After
            foreach ($id in $before.Keys) { $now[$id] | Should -BeExactly $before[$id] -Because "$id must be unchanged" }
            @($now.Keys | Where-Object { -not $before.ContainsKey($_) } | Sort-Object) | Should -Be @($Added | Sort-Object)
        }
        $script:AddedIds = @('sprk.Fx.Matter.AddTodo.CustomAction', 'sprk.Fx.Matter.AddTodo.Command', 'sprk.Fx.Matter.Form.DisplayRule', 'sprk.CreatePrivilege.sprk_todo.DisplayRule', 'sprk.Fx.Matter.Form.EnableRule', 'sprk.Fx.AddTodo.Label', 'sprk.Fx.AddTodo.ToolTipTitle')
    }

    It 'the fixture fragment holds the listed CustomAction, one that is never listed, and a platform rule reference' {
        [xml] $f = Get-Content -Raw -LiteralPath (Join-Path $script:RepoRoot $script:AddFragment)
        $f.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.CustomAction"]') | Should -Not -BeNullOrEmpty
        $f.SelectSingleNode('//*[@Id="sprk.Fx.Matter.NotListed.CustomAction"]') | Should -Not -BeNullOrEmpty
        $f.SelectSingleNode('//*[local-name()="EnableRule" and @Id="Mscrm.AvailableOnForm"]') | Should -Not -BeNullOrEmpty
        (Read-Doc $script:CbExport).SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.CustomAction"]') | Should -BeNullOrEmpty
    }

    It 'must fire: adds the CustomAction, its command, the rules the command names and the labels the button names, once each; nothing else changes' {
        $doc = Read-Doc $script:CbExport
        $result = Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template @(New-AddRow)
        foreach ($id in $script:AddedIds) { @($doc.SelectNodes("//*[@Id='$id'][not(ancestor::*[local-name()='CommandDefinition'])]")) | Should -HaveCount 1 -Because "$id is merged once" }
        @($doc.SelectNodes('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]')) | Should -HaveCount 1
        $doc.SelectSingleNode('//*[local-name()="CustomAction" and @Id="sprk.Fx.Matter.AddTodo.CustomAction"]').ParentNode.LocalName | Should -Be 'CustomActions'
        $doc.SelectSingleNode('//*[local-name()="RuleDefinitions"]/*[local-name()="DisplayRules"]/*[@Id="sprk.CreatePrivilege.sprk_todo.DisplayRule"]') | Should -Not -BeNullOrEmpty
        $doc.SelectSingleNode('//*[local-name()="RuleDefinitions"]/*[local-name()="EnableRules"]/*[@Id="sprk.Fx.Matter.Form.EnableRule"]') | Should -Not -BeNullOrEmpty
        # the platform rule stays a reference; the CustomAction that is not listed, and what only it names, are not merged
        $doc.SelectSingleNode('//*[local-name()="RuleDefinitions"]//*[@Id="Mscrm.AvailableOnForm"]') | Should -BeNullOrEmpty
        $doc.SelectSingleNode('//*[local-name()="CommandDefinition" and @Id="sprk.Fx.Matter.AddTodo.Command"]//*[local-name()="EnableRule" and @Id="Mscrm.AvailableOnForm"]') | Should -Not -BeNullOrEmpty
        foreach ($id in 'sprk.Fx.Matter.NotListed.CustomAction', 'sprk.Fx.Matter.NotListed.Command', 'sprk.Fx.Matter.NotListed.DisplayRule', 'sprk.Fx.NotListed.Label') { $doc.SelectSingleNode("//*[@Id='$id']") | Should -BeNullOrEmpty -Because "$id is not listed" }
        # the fragment's comments are not carried into the export
        @($doc.SelectNodes('//comment()') | Where-Object { $_.Value -match 'only on saved records|the button the tests add' }) | Should -HaveCount 0
        $result.Touched | Should -Contain 'sprk.Fx.Matter.AddTodo.Button'
        $result.Touched | Should -Not -Contain 'Mscrm.AvailableOnForm'
        Assert-OthersUnchangedAdd $doc $script:AddedIds
    }

    It 'must fire: set and group rows act on the added button in the same pass, though the add row is listed after them' {
        $changes = Get-AddStandard
        $changes.Waiting | Should -HaveCount 0
        @($changes.Apply)[-1].kind | Should -Be 'add'
        $doc = Read-Doc $script:CbExport
        [void] (Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes.Apply)
        $button = $doc.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]')
        foreach ($a in 'Image16by16', 'Image32by32', 'ModernImage') { $button.GetAttribute($a) | Should -Be '$webresource:sprk_/icons/apps/microsoft-to-do.svg' }
        $menu = 'sprk.CommandBar.sprk_matter.Form.Create'
        $action = $doc.SelectSingleNode('//*[local-name()="CustomAction" and @Id="sprk.Fx.Matter.AddTodo.CustomAction"]')
        $action.GetAttribute('Location') | Should -Be "$menu.Controls._children"
        $action.GetAttribute('Sequence') | Should -Be '10'
        $button.HasAttribute('TemplateAlias') | Should -BeFalse
        $doc.SelectSingleNode('//*[local-name()="CustomAction" and @Id="sprk.Wizard.Matter.CreateEvent.CustomAction"]').GetAttribute('Sequence') | Should -Be '20'
        # the menu comes before its first member in the document
        $ids = @($doc.DocumentElement.SelectNodes("*[local-name()='CustomActions']/*[local-name()='CustomAction']") | ForEach-Object { $_.GetAttribute('Id') })
        [array]::IndexOf($ids, "$menu.CustomAction") | Should -BeLessThan ([array]::IndexOf($ids, 'sprk.Wizard.Matter.CreateEvent.CustomAction'))
    }

    It 'must fire: a repeat pass over the output is stable, and so is one over a re-export (labels renamed, Sequence reset): the deployed CustomAction is kept' {
        $changes = Get-AddStandard
        $doc = Read-Doc $script:CbExport
        [void] (Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes.Apply)
        [void] (Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes.Apply)
        $second = $doc.OuterXml
        [void] (Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes.Apply)
        $doc.OuterXml | Should -BeExactly $second
        @($doc.SelectNodes('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]')) | Should -HaveCount 1
        # what an export does to a deployed button: its labels get per-button ids and its Sequence is rewritten
        $button = $doc.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]')
        $button.SetAttribute('LabelText', '$LocLabels:sprk.Fx.Matter.AddTodo.Button.LabelText')
        $button.ParentNode.ParentNode.SetAttribute('Sequence', '0')
        { Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes.Apply } | Should -Not -Throw
        $doc.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]').GetAttribute('LabelText') | Should -Be '$LocLabels:sprk.Fx.Matter.AddTodo.Button.LabelText' -Because 'a deployed CustomAction is never overwritten'
    }

    It 'must not fire: a rule, command or label already in the RibbonDiff with the same canonical content is skipped (attribute order and whitespace differ)' {
        $doc = Read-Doc $script:CbExport
        Add-TargetRule $doc 'DisplayRules' "<DisplayRule Id='sprk.CreatePrivilege.sprk_todo.DisplayRule'>`n   <EntityPrivilegeRule PrivilegeDepth='Basic' EntityName='sprk_todo' PrivilegeType='Create'></EntityPrivilegeRule>`n</DisplayRule>"
        $before = $doc.SelectSingleNode('//*[@Id="sprk.CreatePrivilege.sprk_todo.DisplayRule"]').OuterXml
        $result = Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template @(New-AddRow)
        @($doc.SelectNodes('//*[local-name()="DisplayRule" and @Id="sprk.CreatePrivilege.sprk_todo.DisplayRule"][not(ancestor::*[local-name()="CommandDefinition"])]')) | Should -HaveCount 1
        $doc.SelectSingleNode('//*[local-name()="RuleDefinitions"]//*[@Id="sprk.CreatePrivilege.sprk_todo.DisplayRule"]').OuterXml | Should -BeExactly $before
        $result.Touched | Should -Not -Contain 'sprk.CreatePrivilege.sprk_todo.DisplayRule'
        $doc.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]') | Should -Not -BeNullOrEmpty
    }

    It 'must not fire: refuses, and changes nothing, when the RibbonDiff defines the same id differently: <Name>' -ForEach @(
        @{ Name = 'an enable rule'; Section = 'EnableRules'; Xml = '<EnableRule Id="sprk.Fx.Matter.Form.EnableRule"><FormStateRule State="Create" Default="true" /></EnableRule>'; Expect = "*EnableRule 'sprk.Fx.Matter.Form.EnableRule' differently*" }
        @{ Name = 'a create-privilege display rule with an InvertResult'; Section = 'DisplayRules'; Xml = '<DisplayRule Id="sprk.CreatePrivilege.sprk_todo.DisplayRule"><EntityPrivilegeRule EntityName="sprk_todo" PrivilegeType="Create" PrivilegeDepth="Basic" InvertResult="true" /></DisplayRule>'; Expect = "*DisplayRule 'sprk.CreatePrivilege.sprk_todo.DisplayRule' differently*" }
    ) {
        $doc = Read-Doc $script:CbExport
        Add-TargetRule $doc $Section $Xml
        $snapshot = $doc.OuterXml
        { [void] (Invoke-CommandBarChange $doc.DocumentElement (New-AddRow) 'sprk_matter') } | Should -Throw $Expect
        $doc.OuterXml | Should -BeExactly $snapshot
    }

    It 'must not fire: refuses a same-id command or label with different content, and a CustomAction already there with other controls or commands' {
        $doc = Read-Doc $script:CbExport
        $commands = $doc.DocumentElement.SelectSingleNode("*[local-name()='CommandDefinitions']")
        [void] $commands.AppendChild($doc.ImportNode(([xml] '<CommandDefinition Id="sprk.Fx.Matter.AddTodo.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>').DocumentElement, $true))
        { Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template @(New-AddRow) } | Should -Throw "*CommandDefinition 'sprk.Fx.Matter.AddTodo.Command' differently*"

        $doc = Read-Doc $script:CbExport
        $labels = $doc.DocumentElement.SelectSingleNode("*[local-name()='LocLabels']")
        [void] $labels.AppendChild($doc.ImportNode(([xml] '<LocLabel Id="sprk.Fx.AddTodo.Label"><Titles><Title description="Something else" languagecode="1033" /></Titles></LocLabel>').DocumentElement, $true))
        { Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template @(New-AddRow) } | Should -Throw "*LocLabel 'sprk.Fx.AddTodo.Label' differently*"

        $doc = Read-Doc $script:CbExport
        $actions = $doc.DocumentElement.SelectSingleNode("*[local-name()='CustomActions']")
        [void] $actions.AppendChild($doc.ImportNode(([xml] '<CustomAction Id="sprk.Fx.Matter.AddTodo.CustomAction" Location="Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children" Sequence="1"><CommandUIDefinition><Button Id="sprk.Fx.Matter.AddTodo.Button" Command="sprk.Other.Command" /></CommandUIDefinition></CustomAction>').DocumentElement, $true))
        $snapshot = $doc.OuterXml
        { [void] (Invoke-CommandBarChange $doc.DocumentElement (New-AddRow) 'sprk_matter') } | Should -Throw "*already has a CustomAction 'sprk.Fx.Matter.AddTodo.CustomAction' whose controls or commands differ*"
        $doc.OuterXml | Should -BeExactly $snapshot

        # a control id of the new CustomAction that another node already holds
        $doc = Read-Doc $script:CbExport
        $other = $doc.SelectSingleNode('//*[@Id="sprk.Wizard.Matter.CreateEvent.Button"]')
        $other.SetAttribute('Id', 'sprk.Fx.Matter.AddTodo.Button')
        { [void] (Invoke-CommandBarChange $doc.DocumentElement (New-AddRow) 'sprk_matter') } | Should -Throw "*'sprk.Fx.Matter.AddTodo.Button' of CustomAction 'sprk.Fx.Matter.AddTodo.CustomAction' already belongs*"
    }

    It 'must not fire: refuses, naming it, a listed CustomAction missing from the fragment, a fragment with no Entity for the table, a missing file and a CustomAction on another bar' {
        { Merge-TableRibbonDiff (Read-Doc $script:CbExport) 'sprk_matter' $script:Template @(New-AddRow -CustomActions 'sprk.Fx.Matter.Missing.CustomAction') } | Should -Throw "*CustomAction 'sprk.Fx.Matter.Missing.CustomAction' is not in the fragment*for sprk_matter*"
        { Merge-TableRibbonDiff (New-EmptyRibbonDiff) 'sprk_budget' $script:Template @(New-AddRow) } | Should -Throw "*has no <Entity> with a RibbonDiffXml for sprk_budget*"
        { Merge-TableRibbonDiff (Read-Doc $script:CbExport) 'sprk_matter' $script:Template @(New-AddRow -Fragment 'infrastructure/dataverse/ribbon/ThemeSwitch/fixtures/command-bar/no-such.xml') } | Should -Throw "*fragment*no-such.xml' does not exist*"
        { Merge-TableRibbonDiff (Read-Doc $script:CbExport) 'sprk_matter' $script:Template @(New-AddRow -Bar 'HomepageGrid') } | Should -Throw "*is at 'Mscrm.Form.sprk_matter.*not on this table's HomepageGrid bar*"
        # the Entity is chosen by the table: the sprk_project Entity's CustomAction with the same id is the one merged there
        $doc = New-EmptyRibbonDiff
        [void] (Merge-TableRibbonDiff $doc 'sprk_project' $script:Template @(New-AddRow))
        $doc.SelectSingleNode('//*[@Id="sprk.Fx.Project.AddTodo.Button"]') | Should -Not -BeNullOrEmpty
        $doc.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.Button"]') | Should -BeNullOrEmpty
    }

    It 'the loader and the schema refuse an add row with no owner, a fragment outside the repository, no CustomAction, or a Theme switch id' -ForEach @(
        @{ Row = '{"kind":"add","bar":"Form","row":"r","fragment":"infrastructure/dataverse/ribbon/ThemeSwitch/fixtures/command-bar/add-fragment.xml","customActions":["sprk.Fx.Matter.AddTodo.CustomAction"]}'; Expect = '*ownedBy*' }
        @{ Row = '{"kind":"add","bar":"Form","row":"r","fragment":"infrastructure/../../outside.xml","customActions":["sprk.Fx.Matter.AddTodo.CustomAction"],"ownedBy":"x"}'; Expect = '*inside the repository*' }
        @{ Row = '{"kind":"add","bar":"Form","row":"r","fragment":"C:/outside.xml","customActions":["sprk.Fx.Matter.AddTodo.CustomAction"],"ownedBy":"x"}'; Expect = '*does not match*' }
        @{ Row = '{"kind":"add","bar":"Form","row":"r","fragment":"infrastructure/x.xml","customActions":[],"ownedBy":"x"}'; Expect = '*does not match*' }
        @{ Row = '{"kind":"add","bar":"Form","row":"r","fragment":"infrastructure/x.xml","customActions":["sprk.ThemeSwitch.sprk_matter.Form.CustomAction"],"ownedBy":"x"}'; Expect = '*does not match*' }
    ) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
        Set-Content -LiteralPath $path -Value "{`"version`":1,`"tables`":{`"sprk_matter`":[$Row]}}"
        { Read-CommandBarStandard $path (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter') } | Should -Throw $Expect
    }

    It 'without an agreement the add row waits, is not merged, and the dry run lists it as SKIPPED' {
        $standard = Read-CommandBarStandard (Join-Path $script:CbDir 'add-no-agreement.json') (Join-Path $script:Dir 'command-bar-standard.schema.json') @('sprk_matter')
        $changes = Get-CommandBarChanges $standard 'sprk_matter'
        $changes.Apply | Should -HaveCount 0
        $changes.Waiting | Should -HaveCount 1
        $doc = Read-Doc $script:CbExport
        [void] (Merge-TableRibbonDiff $doc 'sprk_matter' $script:Template $changes.Apply)
        $doc.SelectSingleNode('//*[@Id="sprk.Fx.Matter.AddTodo.CustomAction"]') | Should -BeNullOrEmpty
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', (Join-Path $script:CbDir 'add-no-agreement.json'))
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match "SKIPPED sprk_matter: fx-add-waiting touches smart-todo's control; no recorded agreement"
        $r.Output | Should -Match '0 change\(s\) to apply, 1 skipped'
    }

    It 'the dry run merges an agreed add row and fails, naming it, when its fragment lacks the CustomAction' {
        $ok = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', (Join-Path $script:CbDir 'add.json'))
        $ok.Output | Should -Match 'Add rows: 1;'
        $ok.ExitCode | Should -Be 0 -Because $ok.Output
        $bad = Join-Path $TestDrive 'add-missing.json'
        (Get-Content -Raw -LiteralPath (Join-Path $script:CbDir 'add.json')).Replace('"customActions": ["sprk.Fx.Matter.AddTodo.CustomAction"]', '"customActions": ["sprk.Fx.Matter.Missing.CustomAction"]') | Set-Content -LiteralPath $bad
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', $bad)
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match "an add row does not merge for sprk_matter: .*sprk.Fx.Matter.Missing.CustomAction"
    }

    It '-Verify: an add row is a gap until every control of its CustomActions is in the effective ribbon, and it explains those controls appearing' {
        $row = New-AddRow
        Test-StandardChange ([xml] '<R><Controls Id="x"></Controls></R>') $row | Should -Match 'the added control sprk.Fx.Matter.AddTodo.Button is not on the Form bar'
        Test-StandardChange ([xml] '<R><Controls Id="x"><Button Id="sprk.Fx.Matter.AddTodo.Button" /></Controls></R>') $row | Should -BeNullOrEmpty
        $live = Get-LiveControls ([xml] '<R><Controls Id="x"><Button Id="sprk.Fx.Matter.AddTodo.Button" /></Controls></R>')
        (Get-ExplainedControlIds @($row) ([ordered] @{}) $live).Contains('sprk.Fx.Matter.AddTodo.Button') | Should -BeTrue
        $failures = Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -ExtraFormXml '<Button Id="sprk.Fx.Matter.AddTodo.Button" />') @() @($row) ((Get-LiveControls (New-LiveRibbon 'sprk_matter')))
        @($failures) | Should -HaveCount 0 -Because ($failures -join '; ')
        $failures = Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -ExtraFormXml '<Button Id="sprk.Fx.Matter.AddTodo.Button" />') @() @() ((Get-LiveControls (New-LiveRibbon 'sprk_matter')))
        ($failures -join '; ') | Should -Match 'sprk.Fx.Matter.AddTodo.Button' -Because 'without the add row the new control is unexplained'
    }

    It 'the real Project form: the added commands call the four wizard functions from sprk_wizard_commands with exactly these create-privilege rules (unified-access-control-r2 -Verify)' {
        $config = Read-ThemeSwitchTables (Join-Path $script:Dir 'theme-switch.tables.json')
        $standard = Read-CommandBarStandard (Join-Path $script:Dir 'command-bar-standard.json') (Join-Path $script:Dir 'command-bar-standard.schema.json') $config.Tables
        $doc = New-Object xml; $doc.PreserveWhitespace = $true
        $doc.Load((Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities' 'sprk_Project' 'RibbonDiff.xml'))
        $changes = Get-CommandBarChanges $standard 'sprk_project'
        $changes.Waiting | Should -HaveCount 0
        [void] (Merge-TableRibbonDiff $doc 'sprk_project' $script:Template $changes.Apply)
        $expected = [ordered] @{
            'sprk.Wizard.Project.CreateTodo.Command'      = @('Spaarke.Commands.Wizards.openCreateTodoWizard', 'sprk.CreatePrivilege.sprk_todo.DisplayRule')
            'sprk.Wizard.Project.UploadDocuments.Command' = @('Spaarke.Commands.Wizards.openDocumentUploadWizard', 'sprk.CreatePrivilege.sprk_document.DisplayRule')
            'sprk.Wizard.Project.SummarizeFiles.Command'  = @('Spaarke.Commands.Wizards.openSummarizeFilesWizard', $null)
            'sprk.Wizard.Project.FindSimilar.Command'     = @('Spaarke.Commands.Wizards.openFindSimilarDialog', $null)
        }
        $root = $doc.DocumentElement
        foreach ($id in $expected.Keys) {
            $command = @($root.SelectNodes("*[local-name()='CommandDefinitions']/*[local-name()='CommandDefinition' and @Id='$id']"))
            $command | Should -HaveCount 1 -Because $id
            $functions = @($command[0].SelectNodes('.//*[local-name()="JavaScriptFunction"]'))
            $functions | Should -HaveCount 1
            $functions[0].GetAttribute('FunctionName') | Should -BeExactly $expected[$id][0]
            $functions[0].GetAttribute('Library') | Should -BeExactly '$webresource:sprk_wizard_commands'
            $privilege = @($command[0].SelectNodes('*[local-name()="DisplayRules"]/*[local-name()="DisplayRule"]') | ForEach-Object { $_.GetAttribute('Id') } | Where-Object { $_ -like 'sprk.CreatePrivilege.*' })
            if ($expected[$id][1]) { $privilege | Should -Be @($expected[$id][1]) -Because $id } else { $privilege | Should -HaveCount 0 -Because "$id has no create-privilege rule" }
        }
        foreach ($entity in 'sprk_todo', 'sprk_document') {
            $rules = @($root.SelectNodes("*[local-name()='RuleDefinitions']/*[local-name()='DisplayRules']/*[local-name()='DisplayRule' and @Id='sprk.CreatePrivilege.$entity.DisplayRule']"))
            $rules | Should -HaveCount 1
            ConvertTo-CanonicalXml $rules[0] | Should -BeExactly "<DisplayRule Id=`"sprk.CreatePrivilege.$entity.DisplayRule`"><EntityPrivilegeRule EntityName=`"$entity`" PrivilegeDepth=`"Basic`" PrivilegeType=`"Create`"></EntityPrivilegeRule></DisplayRule>"
        }
        # every command any wizard add row of the real standard deploys calls one of the four wizard functions, from the extension-less library;
        # decision 14's Event status row (Complete, Reschedule, Reassign) loads the two BFF helper libraries, then its Spaarke.Event handler
        $allowed = 'Spaarke.Commands.Wizards.openCreateTodoWizard', 'Spaarke.Commands.Wizards.openDocumentUploadWizard', 'Spaarke.Commands.Wizards.openSummarizeFilesWizard', 'Spaarke.Commands.Wizards.openFindSimilarDialog'
        $statusHandlers = 'Spaarke.Event.CompleteEvent', 'Spaarke.Event.RescheduleEvent', 'Spaarke.Event.ReassignEvent'
        foreach ($p in $standard.tables.PSObject.Properties) {
            foreach ($add in @($p.Value | Where-Object kind -eq 'add')) {
                $fragment = Get-AddFragmentRibbon $add $p.Name
                if ($add.row -like 'd14:*') {
                    $p.Name | Should -Be 'sprk_event'
                    $handlers = foreach ($ca in $add.customActions) {
                        foreach ($commandId in @($fragment.SelectNodes("*[local-name()='CustomActions']/*[@Id='$ca']//*[@Command]") | ForEach-Object { $_.GetAttribute('Command') })) {
                            $fs = @($fragment.SelectNodes("*[local-name()='CommandDefinitions']/*[@Id='$commandId']//*[local-name()='JavaScriptFunction']"))
                            @($fs | ForEach-Object { $_.GetAttribute('Library') }) | Should -Be @('$webresource:sprk_/scripts/bff_auth.js', '$webresource:sprk_/scripts/assignedaccess_postsave.js', '$webresource:sprk_event_ribbon_commands.js') -Because $commandId
                            $fs[2].GetAttribute('FunctionName')
                        }
                    }
                    @($handlers | Sort-Object) | Should -Be @($statusHandlers | Sort-Object)
                    continue
                }
                foreach ($ca in $add.customActions) {
                    foreach ($commandId in @($fragment.SelectNodes("*[local-name()='CustomActions']/*[@Id='$ca']//*[@Command]") | ForEach-Object { $_.GetAttribute('Command') })) {
                        $f = $fragment.SelectSingleNode("*[local-name()='CommandDefinitions']/*[@Id='$commandId']//*[local-name()='JavaScriptFunction']")
                        $allowed | Should -Contain $f.GetAttribute('FunctionName') -Because "$($p.Name) $commandId"
                        $f.GetAttribute('Library') | Should -BeExactly '$webresource:sprk_wizard_commands' -Because "$($p.Name) $commandId"
                    }
                }
            }
        }
    }
}

Describe 'the checked-in command-bar standard (task 044: the owner-approved review page, source only)' {
    BeforeAll {
        $script:Schema = Join-Path $script:Dir 'command-bar-standard.schema.json'
        $script:Config = Read-ThemeSwitchTables (Join-Path $script:Dir 'theme-switch.tables.json')
        $script:RealStandard = Read-CommandBarStandard (Join-Path $script:Dir 'command-bar-standard.json') $script:Schema $script:Config.Tables
        $script:Entries = @(foreach ($p in $script:RealStandard.tables.PSObject.Properties) { foreach ($e in @($p.Value)) { [pscustomobject] @{ Table = $p.Name; Entry = $e } } })
        $script:ReviewPath = Join-Path $script:RepoRoot 'projects' 'spaarke-mda-darkmode-theme-r3' 'notes' 'ribbon-review' 'command-bars.json'
        $script:SourceEntities = Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities'
        $script:EntityFolders = @{}
        foreach ($d in Get-ChildItem -LiteralPath $script:SourceEntities -Directory) { $script:EntityFolders[$d.Name.ToLowerInvariant()] = $d.FullName }
        function Get-TableSourceDoc([string] $Table) {
            $doc = New-Object xml
            $doc.PreserveWhitespace = $true
            if ($script:EntityFolders.ContainsKey($Table) -and (Test-Path (Join-Path $script:EntityFolders[$Table] 'RibbonDiff.xml'))) { $doc.Load((Join-Path $script:EntityFolders[$Table] 'RibbonDiff.xml')); return $doc }
            New-EmptyRibbonDiff
        }
        function Get-NodeSet([xml] $Doc) { @($Doc.SelectNodes('//*[@Id or @HideActionId]') | ForEach-Object { $_.OuterXml } | Sort-Object) -join "`n" }
    }

    It 'covers the 32 customized tables, and its entries are hide plus add, set, move, group and remove (each agreed by its owner)' {
        @($script:RealStandard.tables.PSObject.Properties).Count | Should -Be 32
        ($script:Entries | Group-Object { $_.Entry.kind } | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ',' | Should -Be 'add=17,group=3,hide=344,move=6,remove=7,set=41'
        foreach ($e in $script:Entries) { $e.Entry.kind -in 'add', 'hide', 'set', 'move', 'group', 'remove' | Should -BeTrue -Because "task 044 writes no unhide: $($e.Entry.row)" }
    }

    It 'every approved review row maps to an entry, and every entry traces to a review row or a numbered owner decision' -Skip:(-not (Test-Path (Join-Path $PSScriptRoot '..' '..' 'projects' 'spaarke-mda-darkmode-theme-r3' 'notes' 'ribbon-review' 'command-bars.json'))) {
        $review = Get-Content -Raw $script:ReviewPath | ConvertFrom-Json -Depth 30
        $expected = [System.Collections.Generic.HashSet[string]]::new()
        $tables = @($review.tables | Where-Object { @($_.bars.PSObject.Properties.Value | Where-Object { $_.currentKind -ne 'platform-default' }).Count -gt 0 })
        $tables.Count | Should -Be 32
        foreach ($t in $tables) {
            foreach ($bar in 'HomepageGrid', 'Form', 'SubGrid') {
                foreach ($row in @($t.bars.$bar.proposed | Where-Object { $_ -and $_.change -ne 'keep' })) { [void] $expected.Add("$($t.table)/$bar/$($row.id)") }
            }
        }
        $expected.Count | Should -Be 510
        # the 10 native-create New review rows (relabel + icon + move) are handed to field-mapping-server-write-path-r1 (#3643), whose ribbon
        # generator emits them; the standard must not carry them, or two writers would own one button
        $handedOff = @($expected | Where-Object { $_ -match '/sprk\.NativeCreate\.[a-z_]+\.(Form|Grid)\.New$' })
        $handedOff | Should -HaveCount 10
        foreach ($h in $handedOff) { [void] $expected.Remove($h) }
        $rows = @($script:Entries | ForEach-Object { $_.Entry.row -split ' \+ ' })
        @($rows | Where-Object { $handedOff -contains $_ }) | Should -HaveCount 0 -Because 'a handed-off row is written by its owner''s generator, not by this standard'
        $decision = @($rows | Where-Object { $_ -match '^d\d+:' })
        $plain = @($rows | Where-Object { $_ -notmatch '^d\d+:' })
        @($plain | Where-Object { -not $expected.Contains($_) }) | Should -HaveCount 0 -Because 'an entry with no review row behind it'
        @($expected | Where-Object { $plain -notcontains $_ }) | Should -HaveCount 0 -Because 'a review row with no entry'
        # the group row repeats its members' codes (they also have their own icon rows) and a move row repeats its set row's code (the review row is relabel + icon + move), so uniqueness is checked over the other kinds
        $single = @($script:Entries | Where-Object { $_.Entry.kind -notin 'group', 'move' } | ForEach-Object { $_.Entry.row -split ' \+ ' } | Where-Object { $_ -notmatch '^d\d+:' })
        ($single | Sort-Object -Unique).Count | Should -Be $single.Count -Because 'a review row is mapped once'
        # the decision-numbered rows: d2 one per table form (Email a Link), d4 one (Create To Do icon), d6 two (Project and Event Playbook Library),
        # d8 38 codes (decision 8: Create To Do add + icon on ten forms = 20; Upload, Summarize, Find Similar add + icon on Project and Event = 12;
        # the Project and Event Create menus, three member codes each = 6)
        @($decision | Where-Object { $_ -like 'd2:*' }) | Should -HaveCount 32
        @($decision | Where-Object { $_ -like 'd4:*' }) | Should -HaveCount 1
        @($decision | Where-Object { $_ -like 'd6:*' } | Sort-Object) | Should -Be @('d6:sprk_event/Form/sprk.Wizard.Event.PlaybookLibrary.Button', 'd6:sprk_project/Form/sprk.Wizard.Project.PlaybookLibrary.Button')
        @($decision | Where-Object { $_ -like 'd8:*' }) | Should -HaveCount 38
        @($decision | Where-Object { $_ -like 'd8:*' } | ForEach-Object { ($_ -split '/')[0].Substring(3) } | Sort-Object -Unique) | Should -Be @('contact', 'sprk_analysis', 'sprk_budget', 'sprk_communication', 'sprk_document', 'sprk_event', 'sprk_invoice', 'sprk_organization', 'sprk_project', 'sprk_workassignment')
        @($decision | Where-Object { $_ -like 'd9:*' }) | Should -Be @('d9:sprk_event/Form/Spaarke.Event.AddMemo.Button')
        @($decision | Where-Object { $_ -like 'd10:*' }) | Should -Be @('d10:sprk_document/SubGrid/Spaarke.Document.AddMultiple.Button')
        # decision 14 (owner, 2026-12-11; decisions.md#command-bar-d14): the Document form's platform Delete and Refresh hidden, modern icons on
        # 12 Document buttons, and the Event status commands (one add row)
        @($decision | Where-Object { $_ -like 'd14:*' }) | Should -HaveCount 15
        @($decision | Where-Object { $_ -like 'd14:*' } | ForEach-Object { ($_ -split '/')[0].Substring(4) } | Sort-Object -Unique) | Should -Be @('sprk_document', 'sprk_event')
        # decision 10 (#3644, 2026-12-06): the dev button's icon paths lacked the $webresource: prefix, so the modern bar drew a placeholder
        $d10 = @($script:Entries | Where-Object { $_.Entry.row -like 'd10:*' })[0].Entry
        $d10.kind | Should -Be 'set'
        foreach ($name in 'Image16by16', 'Image32by32') { $d10.attributes.$name | Should -Be '$webresource:sprk_/icons/cmd/add.svg' }
        $d10.attributes.ModernImage | Should -BeExactly 'Add'
        @($d10.attributes.PSObject.Properties.Name) | Should -HaveCount 3 -Because 'icons only: label, command and placement stay'
        @($decision | Where-Object { $_ -like 'd11:*' }) | Should -HaveCount 10
        $decision.Count | Should -Be 100
        # each entry is tied to its review row's target and approved change, not only to its code string
        $byCode = @{}
        foreach ($t in $tables) { foreach ($bar in 'HomepageGrid', 'Form', 'SubGrid') { foreach ($row in @($t.bars.$bar.proposed | Where-Object { $_ })) { $byCode["$($t.table)/$bar/$($row.id)"] = $row } } }
        foreach ($e in $script:Entries) {
            $entry = $e.Entry
            $first = ($entry.row -split ' \+ ')[0]
            if ($first -match '^d\d+:') { continue }
            $review = $byCode[$first]
            $id = $first.Substring($first.IndexOf('/', $first.IndexOf('/') + 1) + 1)
            $first | Should -BeLike "$($e.Table)/$($entry.bar)/*" -Because 'the row code names this table and bar'
            switch ($entry.kind) {
                'hide' { $entry.location | Should -Be $id -Because $first; $review.change | Should -Be 'hide' -Because $first }
                'set' {
                    $entry.control | Should -Be $id -Because $first
                    $review.changes | Should -Contain ($(if ($entry.attributes.PSObject.Properties.Name -contains 'LabelText') { 'relabel' } else { 'icon' })) -Because $first
                    if ($entry.attributes.PSObject.Properties.Name -contains 'LabelText') { $entry.attributes.LabelText | Should -Be $review.newLabel -Because $first }
                    elseif ($review.newIcon) { $entry.attributes.ModernImage | Should -Be "`$webresource:sprk_/icons/cmd/$((($review.newIcon -creplace '(?<!^)([A-Z])', '-$1')).ToLowerInvariant()).svg" -Because $first }
                }
                'remove' { $entry.control | Should -Be $id -Because $first; $review.change | Should -Be 'remove' -Because $first }
                'group' { foreach ($m in $entry.members) { $byCode["$($e.Table)/$($entry.bar)/$m"].changes | Should -Contain 'group' -Because $m } }
                'move' {
                    $entry.control | Should -Be $id -Because $first
                    $review.changes | Should -Contain 'move' -Because $first
                    @($script:Entries | Where-Object { $_.Entry.kind -eq 'set' -and $_.Entry.row -eq $entry.row -and $_.Entry.control -eq $entry.control -and $_.Entry.ownedBy -eq $entry.ownedBy }) | Should -HaveCount 1 -Because "${first}: the move row sits beside its relabel+icon row, same owner"
                }
            }
        }
    }

    It 'decision 7: Check Access is hidden on every table''s form; decision 2: Email a Link on every form; decision 6: Playbook Library is removed on Matter, Project and Event' {
        foreach ($p in $script:RealStandard.tables.PSObject.Properties) {
            $list = @($p.Value)
            @($list | Where-Object { $_.kind -eq 'hide' -and $_.bar -eq 'Form' -and $_.location -eq "AccessChecker.OpenDialog.$($p.Name).Button" }) | Should -HaveCount 1 -Because $p.Name
            @($list | Where-Object { $_.kind -eq 'hide' -and $_.bar -eq 'Form' -and $_.location -eq "Mscrm.Form.$($p.Name).SendSelected" }) | Should -HaveCount 1 -Because $p.Name
        }
        foreach ($t in 'sprk_matter', 'sprk_project', 'sprk_event') {
            @(@($script:RealStandard.tables.$t) | Where-Object { $_.kind -eq 'remove' -and $_.control -like 'sprk.Wizard.*.PlaybookLibrary.Button' }) | Should -HaveCount 1 -Because $t
        }
    }

    It 'the Matter form Create menu is a group after New Matter holding the five owner-named commands, agreed for #3642 and #3641 in the #3642 comment' {
        $group = @($script:RealStandard.tables.sprk_matter | Where-Object kind -eq 'group')
        $group | Should -HaveCount 1
        $group[0].menu.label | Should -Be 'Create'
        $group[0].menu.location | Should -Be 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'
        @($group[0].members) | Should -Be @('CreateEvent', 'CreateProject', 'CreateTodo', 'SummarizeFiles', 'FindSimilar' | ForEach-Object { "sprk.Wizard.Matter.$_.Button" })
        $group[0].ownedBy | Should -BeLike '*#3642*'
        $group[0].ownedBy | Should -BeLike '*#3641*'
        $group[0].agreement | Should -Be 'https://github.com/spaarke-dev/spaarke/issues/3642#issuecomment-7440515121'
    }

    It 'a platform hide applies without anyone''s agreement; every other row names its owner, applies only with an issue-comment agreement, and each carries its owner''s agreement' {
        $apply = @(); $waiting = @()
        foreach ($p in $script:RealStandard.tables.PSObject.Properties) {
            $c = Get-CommandBarChanges $script:RealStandard $p.Name
            $apply += @($c.Apply)
            $waiting += @($c.Waiting)
        }
        ($apply.Count + $waiting.Count) | Should -Be $script:Entries.Count
        @($apply | Where-Object { $_.kind -ne 'hide' -and $_.agreement -notmatch '^https://github\.com/spaarke-dev/spaarke/issues/\d+#issuecomment-\d+$' }) | Should -HaveCount 0 -Because 'a non-hide row applies only with an agreement'
        @($apply | Where-Object { $_.kind -eq 'hide' -and $_.ownedBy }) | Should -HaveCount 0 -Because 'a platform hide has no other owner'
        @($waiting | Where-Object { $_.kind -eq 'hide' }) | Should -HaveCount 0
        $owned = @($script:Entries | Where-Object { $_.Entry.kind -ne 'hide' } | ForEach-Object { $_.Entry })
        $owned | Should -HaveCount 74
        @($owned | Where-Object { -not $_.ownedBy }) | Should -HaveCount 0
        # #3643 (native-create New label, icon and placement) left the standard 2026-12-04: field-mapping-server-write-path-r1's generator emits it
        $owners = $owned | Group-Object { if ($_.row -like 'd10:*') { '#3644 d10' } elseif ($_.row -like 'd14:*' -and $_.ownedBy -like '*#3642*') { '#3642 d14' } elseif ($_.row -like 'd14:*') { '#3644 d14' } elseif ($_.row -like 'd11:*') { '#3642 d11' } elseif ($_.ownedBy -like '*#3642*' -and $_.ownedBy -like '*#3641*') { '#3642+#3641' } elseif ($_.ownedBy -like '*#3642*') { '#3642' } elseif ($_.ownedBy -like '*#3641*') { '#3641' } elseif ($_.ownedBy -like '*#3644*') { '#3644' } elseif ($_.ownedBy -like '*#3375*') { '#3375' } else { 'unknown' } }
        ($owners | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ',' | Should -Be '#3375=1,#3641=21,#3642=27,#3642 d11=6,#3642 d14=1,#3642+#3641=3,#3644=2,#3644 d10=1,#3644 d14=12'
        # 2026-12-05: every owner agreed in an issue comment; a row naming both #3642 and #3641 uses the #3642 comment
        $urls = @{ '#3641' = 'https://github.com/spaarke-dev/spaarke/issues/3641#issuecomment-7440514847'; '#3642' = 'https://github.com/spaarke-dev/spaarke/issues/3642#issuecomment-7440515121'; '#3642+#3641' = 'https://github.com/spaarke-dev/spaarke/issues/3642#issuecomment-7440515121'; '#3644' = 'https://github.com/spaarke-dev/spaarke/issues/3644#issuecomment-7440515401'; '#3644 d10' = 'https://github.com/spaarke-dev/spaarke/issues/3644#issuecomment-7451379884'; '#3642 d11' = 'https://github.com/spaarke-dev/spaarke/issues/3642#issuecomment-7460395630'; '#3375' = 'https://github.com/spaarke-dev/spaarke/issues/3375#issuecomment-7445897628'; '#3644 d14' = 'https://github.com/spaarke-dev/spaarke/issues/3644#issuecomment-7612010183'; '#3642 d14' = 'https://github.com/spaarke-dev/spaarke/issues/3642#issuecomment-7612010500' }
        foreach ($g in $owners) { foreach ($row in $g.Group) { $row.agreement | Should -Be $urls[$g.Name] -Because $row.row } }
        $waiting | Should -HaveCount 0
        # the Create menu names two owners and the schema holds one agreement URL: the row is applied by one comment, so both owners must have agreed in it
        @($owned | Where-Object { $_.kind -eq 'group' -and $_.ownedBy -like '*#3642*' -and $_.ownedBy -like '*#3641*' }) | Should -HaveCount 3
    }

    It 'native-create, wizard and Document New buttons are relabelled with the owner-approved label and the Add icon, with no leading "+"' {
        foreach ($e in $script:Entries | Where-Object { $_.Entry.kind -eq 'set' -and $_.Entry.attributes.PSObject.Properties.Name -contains 'LabelText' }) {
            $e.Entry.attributes.LabelText | Should -Match '^[A-Z][a-z]+ \S' -Because $e.Entry.row
            $e.Entry.attributes.LabelText | Should -Not -Match '^\+'
            $e.Entry.attributes.Alt | Should -Be $e.Entry.attributes.LabelText
            foreach ($name in 'Image16by16', 'Image32by32') { $e.Entry.attributes.$name | Should -Be '$webresource:sprk_/icons/cmd/add.svg' }
            # The modern bar's named Add icon, as on the form New buttons: the add.svg web resource drew a plain glyph that did not follow the dark theme (owner, 2026-12-05).
            $e.Entry.attributes.ModernImage | Should -BeExactly 'Add' -Because $e.Entry.row
        }
    }

    It 'dry run over the real standard exits 0, counts the applied and skipped rows, and names every skipped row''s table' {
        $apply = 0; $waiting = @()
        foreach ($p in $script:RealStandard.tables.PSObject.Properties) { $c = Get-CommandBarChanges $script:RealStandard $p.Name; $apply += @($c.Apply).Count; $waiting += @($c.Waiting | ForEach-Object { [pscustomobject] @{ Table = $p.Name; Row = $_.row } }) }
        $r = Get-ChildProcessResult @()
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match "$apply change\(s\) to apply, $($waiting.Count) skipped"
        foreach ($w in $waiting) { $r.Output | Should -Match ('SKIPPED ' + [regex]::Escape($w.Table) + ': ' + [regex]::Escape($w.Row)) }
        $r.Output | Should -Match 'DRY RUN PASSED'
    }

    It 'merges into every table''s checked-in RibbonDiff: all rows land as written, the owners'' rows are the only difference between "agreed" and "waiting", and a repeat pass is stable' {
        $failures = [System.Collections.Generic.List[string]]::new()
        @($script:RealStandard.tables.PSObject.Properties).Count | Should -Be 32 -Because 'an empty standard would make this loop pass without checking anything'
        foreach ($p in $script:RealStandard.tables.PSObject.Properties) {
            $table = $p.Name
            $c = Get-CommandBarChanges $script:RealStandard $table
            $all = @($c.Apply) + @($c.Waiting)
            try {
                # applying only what is agreed leaves every waiting target as exported
                $now = Get-TableSourceDoc $table
                $source = Get-TableSourceDoc $table
                [void] (Merge-TableRibbonDiff $now $table $script:Template @($c.Apply))
                foreach ($w in @($c.Waiting)) {
                    $ids = @(@($w.control, $w.customAction, $w.menu.id) + @($w.customActions) | Where-Object { $_ })
                    foreach ($id in $ids) {
                        $a = $now.SelectSingleNode("//*[@Id='$id']"); $b = $source.SelectSingleNode("//*[@Id='$id']")
                        if (($null -eq $a) -ne ($null -eq $b) -or ($a -and $a.OuterXml -ne $b.OuterXml)) { $failures.Add("$table : waiting row changed '$id' before its agreement") }
                    }
                }
                # applying everything: each row lands
                $doc = Get-TableSourceDoc $table
                [void] (Merge-TableRibbonDiff $doc $table $script:Template $all)
                foreach ($row in $all) {
                    switch ($row.kind) {
                        'hide' { if (-not $doc.SelectSingleNode("//*[@HideActionId='sprk.$($row.location).Hide' and @Location='$($row.location)']")) { $failures.Add("$table : missing hide of $($row.location)") } }
                        'add' {
                            foreach ($ca in $row.customActions) { if (@($doc.SelectNodes("//*[local-name()='CustomAction' and @Id='$ca']")).Count -ne 1) { $failures.Add("$table : $ca is not added exactly once") } }
                            foreach ($id in @(Get-AddedControlIds $row)) { if (@($doc.SelectNodes("//*[@Id='$id']")).Count -ne 1) { $failures.Add("$table : the added control $id is not there exactly once") } }
                        }
                        'set' {
                            $node = $doc.SelectSingleNode("//*[@Id='$($row.control)']")
                            foreach ($a in $row.attributes.PSObject.Properties) {
                                $actual = if ($a.Name -eq 'Sequence') { $doc.SelectSingleNode("//*[@Id='$($row.control)']/ancestor::*[local-name()='CustomAction'][1]").GetAttribute('Sequence') } else { $node.GetAttribute($a.Name) }
                                if ($actual -ne $a.Value) { $failures.Add("$table : $($row.control) $($a.Name) is '$actual', wanted '$($a.Value)'") }
                            }
                        }
                        'remove' { if ($doc.SelectSingleNode("//*[@Id='$($row.customAction)' or @Id='$($row.control)']")) { $failures.Add("$table : $($row.control) is still present after remove") } }
                        'move' {
                            $ca = $doc.SelectSingleNode("//*[local-name()='CustomAction'][.//*[@Id='$($row.control)']]")
                            if (-not $ca -or $ca.GetAttribute('Location') -ne $row.location -or $ca.GetAttribute('Sequence') -ne $row.sequence) { $failures.Add("$table : $($row.control) is not at $($row.location) / $($row.sequence)") }
                            if ($doc.SelectSingleNode("//*[@Id='$($row.control)']").GetAttribute('Sequence') -ne $row.sequence) { $failures.Add("$table : the control $($row.control) does not carry Sequence $($row.sequence)") }
                        }
                        'group' {
                            $menu = $doc.SelectSingleNode("//*[@Id='$($row.menu.id)']")
                            if (-not $menu) { $failures.Add("$table : Create menu missing") } else { foreach ($m in $row.members) { $loc = $doc.SelectSingleNode("//*[local-name()='CustomAction'][.//*[@Id='$m']]"); if (-not $loc -or $loc.GetAttribute('Location') -ne "$($row.menu.id).Controls._children") { $failures.Add("$table : $m is not placed in the Create menu") } } }
                        }
                    }
                }
                # a repeat pass leaves the same nodes (the theme CustomAction may be re-ordered by the second pass, so compare the node set), and later passes are byte-stable
                $first = Get-NodeSet $doc
                [void] (Merge-TableRibbonDiff $doc $table $script:Template $all)
                $second = $doc.OuterXml
                [void] (Merge-TableRibbonDiff $doc $table $script:Template $all)
                if ($first -ne (Get-NodeSet $doc)) { $failures.Add("$table : a repeat pass changed the node set") }
                if ($second -ne $doc.OuterXml) { $failures.Add("$table : the merge is not stable after the second pass") }
            } catch { $failures.Add("$table : $($_.Exception.Message)") }
        }
        $failures | Should -HaveCount 0 -Because ($failures -join '; ')
    }

    It 'every web resource a row names has a source file under the SpaarkeMaster WebResources (ADR-025: sprk_/icons/cmd/<name>.svg with a .data.xml beside it)' {
        $names = @($script:Entries | Where-Object { $_.Entry.kind -in 'set', 'group' } | ForEach-Object { @($_.Entry.attributes.PSObject.Properties.Value) + @($_.Entry.menu.icon) } | Where-Object { $_ -like '$webresource:*' } | ForEach-Object { $_.Substring('$webresource:'.Length) } | Sort-Object -Unique)
        $names.Count | Should -BeGreaterThan 6
        $webResources = Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'WebResources'
        foreach ($n in $names) {
            $n | Should -Match '^sprk_/icons/(cmd|apps)/[a-z0-9-]+\.svg$' -Because 'the flat sprk_<Name>.svg precedent is not used for these rows (ADR-025)'
            (Test-Path (Join-Path $webResources $n)) | Should -BeTrue -Because "$n has no source file"
            (Test-Path (Join-Path $webResources "$n.data.xml")) | Should -BeTrue -Because "$n has no .data.xml"
        }
    }

    It 'the five new command icons follow ADR-025 and the ribbon-icon rules: cmd/<kebab>.svg + .data.xml in the shape of add.svg, a solution component entry, viewBox 0 0 20 20, currentColor, no width or height, and no flat copy left behind' {
        $webResources = Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'WebResources'
        $cmd = Join-Path $webResources 'sprk_' 'icons' 'cmd'
        $solution = Get-Content -Raw -LiteralPath (Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Other' 'Solution.xml')
        $referenced = @($script:Entries | Where-Object { $_.Entry.kind -eq 'set' } | ForEach-Object { $_.Entry.attributes.PSObject.Properties.Value } | Where-Object { $_ -like '$webresource:*' })
        $ids = @{}
        foreach ($f in Get-ChildItem -LiteralPath (Join-Path $webResources 'sprk_') -Recurse -Filter '*.data.xml') { $ids[(([xml] (Get-Content -Raw -LiteralPath $f.FullName)).WebResource.WebResourceId).Trim('{', '}').ToLowerInvariant()] += 1 }
        $template = [xml] (Get-Content -Raw -LiteralPath (Join-Path $cmd 'add.svg.data.xml'))
        $icons = [ordered] @{ ArrowUpload = 'arrow-upload'; CalendarAdd = 'calendar-add'; DocumentSearch = 'document-search'; FolderAdd = 'folder-add'; TextDescription = 'text-description' }
        foreach ($old in $icons.Keys) {
            $kebab = $icons[$old]
            $name = "sprk_/icons/cmd/$kebab.svg"
            $referenced | Should -Contain "`$webresource:$name"
            (Test-Path (Join-Path $script:RepoRoot 'src' 'client' 'assets' 'icons' "sprk_$old.svg")) | Should -BeFalse -Because 'moved, not copied'
            $doc = [xml] (Get-Content -Raw -LiteralPath (Join-Path $cmd "$kebab.svg"))
            $doc.svg.viewBox | Should -Be '0 0 20 20'
            $doc.svg.fill | Should -Be 'currentColor'
            $doc.svg.width | Should -BeNullOrEmpty
            $doc.svg.height | Should -BeNullOrEmpty
            @($doc.svg.path).Count | Should -BeGreaterThan 0
            $data = [xml] (Get-Content -Raw -LiteralPath (Join-Path $cmd "$kebab.svg.data.xml"))
            $data.WebResource.Name | Should -Be $name
            $data.WebResource.WebResourceType | Should -Be '11'
            $data.WebResource.DisplayName | Should -Not -BeNullOrEmpty
            $data.WebResource.Description | Should -BeLike "Fluent UI icon: ${old}20Regular - *"
            foreach ($field in 'IntroducedVersion', 'IsEnabledForMobileClient', 'IsAvailableForMobileOffline', 'IsCustomizable', 'CanBeDeleted', 'IsHidden') { $data.WebResource.$field | Should -Be $template.WebResource.$field -Because "$field as add.svg" }
            $guid = $data.WebResource.WebResourceId.Trim('{', '}')
            $ids[$guid.ToLowerInvariant()] | Should -Be 1 -Because "$name's WebResourceId is unique"
            $guid | Should -Not -Be $template.WebResource.WebResourceId.Trim('{', '}')
            $data.WebResource.FileName | Should -Be "/WebResources/sprk_iconscmd${kebab}svg$($guid.ToUpperInvariant())"
            $solution | Should -Match ([regex]::Escape("<RootComponent type=`"61`" schemaName=`"$name`" behavior=`"0`" />"))
        }
    }
}

Describe '-Verify checks (offline live-ribbon fixtures)' {
    It 'passes a table with one switch on each of its HomepageGrid and Form bars' {
        (Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter')).Count | Should -Be 0
    }

    It 'fails a per-entity sprk.ThemeMenu.* row, naming it' {
        $failures = Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -OldRow)
        ($failures -join '|') | Should -Match 'per-entity sprk\.ThemeMenu\.\* node.*sprk\.ThemeMenu\.sprk_matter\.SetAuto'
    }

    It 'fails a theme switch on a SubGrid bar' {
        ((Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -SubGrid 1)) -join '|') | Should -Match 'SubGrid bar'
    }

    It 'fails two switches on one bar, and names the bar' {
        ((Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -Grid 2)) -join '|') | Should -Match 'two theme switches on the HomepageGrid bar'
        ((Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -Form 2)) -join '|') | Should -Match 'two theme switches on the Form bar'
    }

    It 'fails a missing switch on the HomepageGrid bar or the Form bar' {
        ((Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -Grid 0)) -join '|') | Should -Match 'no theme switch on the HomepageGrid bar'
        ((Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -Form 0)) -join '|') | Should -Match 'no theme switch on the Form bar'
    }

    It 'fails a switch whose enable rule is not wired' {
        $ribbon = New-LiveRibbon 'sprk_matter'
        foreach ($rule in @($ribbon.SelectNodes('//*[local-name()="RuleDefinitions"]//*[local-name()="EnableRule"]'))) { [void] $rule.ParentNode.RemoveChild($rule) }
        ((Test-LiveTable 'sprk_matter' $ribbon) -join '|') | Should -Match 'no Spaarke\.Theme\.isEnabled enable rule'
    }

    It 'fails a live switch or menu choice with no $webresource: modern icon, naming it' {
        $ribbon = New-LiveRibbon 'sprk_matter'
        $flyout = $ribbon.SelectSingleNode('//*[local-name()="FlyoutAnchor" and starts-with(@Id, "sprk.ThemeSwitch.sprk_matter.Form")]')
        $flyout.SetAttribute('ModernImage', '$webresource:sprk_ThemeMenu16.svg')
        foreach ($b in @($flyout.SelectNodes('.//*[local-name()="Button"]'))) { $b.SetAttribute('ModernImage', '$webresource:x.svg') }
        $flyout.RemoveAttribute('ModernImage')
        $failures = (Test-LiveTable 'sprk_matter' $ribbon) -join '|'
        $failures | Should -Match "$([regex]::Escape($flyout.GetAttribute('Id'))): no \`$webresource: ModernImage"
        $failures | Should -Not -Match 'Form\.Light: no|Form\.Dark: no'
    }

    It 'fails a ribbon that could not be read' {
        ((Test-LiveTable 'sprk_matter' ([xml] '<RibbonDefinitions />')) -join '|') | Should -Match 'could not be read'
    }

    It 'fails a command that was in the before-list and is gone, naming it; a theme command that went is fine' {
        $failures = Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter') @('sprk.matter.wizard.Command', 'sprk.matter.lost.Command', 'sprk.ThemeMenu.Matter.SetAuto.Command')
        $failures.Count | Should -Be 1
        $failures[0] | Should -Match 'sprk\.matter\.lost\.Command'
    }

    It 'fails a command-bar standard gap and passes when the change is in place' {
        $hide = [pscustomobject] @{ kind = 'hide'; bar = 'HomepageGrid'; row = 'matter-F01'; location = 'Mscrm.HomepageGrid.sprk_matter.Charts' }
        ((Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -Controls 'Mscrm.HomepageGrid.sprk_matter.Charts') @() @($hide)) -join '|') | Should -Match 'matter-F01.*still on the HomepageGrid bar'
        (Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter') @() @($hide)).Count | Should -Be 0
    }

    It 'the application ribbon passes when no theme node is left and fails when one is' {
        (Test-LiveApplication $script:CleanApplication).Count | Should -Be 0
        ((Test-LiveApplication (Read-Doc (Join-Path $script:Fx 'application-export.RibbonCustomization.xml'))) -join '|') | Should -Match 'still in the application ribbon'
        ((Test-LiveApplication $script:CleanApplication @('sprk.Global.Gone.Command')) -join '|') | Should -Match 'sprk\.Global\.Gone\.Command'
    }
}

Describe '-Verify compares control ids too (a lost control, or a hidden control that reappears, fails unless a row or the theme change explains it)' {
    BeforeAll {
        $script:SendMenu = '<FlyoutAnchor Id="Mscrm.HomepageGrid.sprk_matter.Send"><Menu><MenuSection><Controls><Button Id="Mscrm.HomepageGrid.sprk_matter.Send.Selected" /></Controls></MenuSection></Menu></FlyoutAnchor>'
        $script:PlaybookMenu = '<FlyoutAnchor Id="sprk.Wizard.Matter.PlaybookLibrary.Flyout"><Menu><MenuSection><Controls><Button Id="sprk.Wizard.Matter.PlaybookLibrary.Button" /></Controls></MenuSection></Menu></FlyoutAnchor>'
        $script:Url = 'https://github.com/spaarke-dev/spaarke/issues/3000#issuecomment-1'
        function Get-Failures($Live, $BeforeRibbon, [object[]] $Changes = @(), [string[]] $Explained = @()) {
            Test-LiveTable 'sprk_matter' $Live @() $Changes (Get-LiveControls $BeforeRibbon) $Explained (Get-LiveAncestors $BeforeRibbon)
        }
    }

    It 'records Button, FlyoutAnchor and SplitButton ids with the control above each' {
        $map = Get-LiveControls (New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu)
        $map['Mscrm.HomepageGrid.sprk_matter.Send'] | Should -Be ''
        $map['Mscrm.HomepageGrid.sprk_matter.Send.Selected'] | Should -Be 'Mscrm.HomepageGrid.sprk_matter.Send'
        $map.Contains('sprk.ThemeSwitch.sprk_matter.Grid1.Light') | Should -BeTrue
        $map['sprk.ThemeSwitch.sprk_matter.Grid1.Light'] | Should -Be 'sprk.ThemeSwitch.sprk_matter.Grid1.Flyout'
    }

    It 'passes when every control is as before' {
        $ribbon = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu
        (Get-Failures $ribbon $ribbon).Count | Should -Be 0
    }

    It 'fails a control that was visible before and is gone, naming it' {
        $before = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu
        $failures = Get-Failures (New-LiveRibbon 'sprk_matter') $before
        ($failures -join '|') | Should -Match 'a control present before the import is gone.*: Mscrm\.HomepageGrid\.sprk_matter\.Send(\||$)'
        ($failures -join '|') | Should -Match 'Mscrm\.HomepageGrid\.sprk_matter\.Send\.Selected'
    }

    It 'fails a hidden control that is visible again (a lost hide), naming it' {
        $live = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu
        $failures = Get-Failures $live (New-LiveRibbon 'sprk_matter')
        ($failures -join '|') | Should -Match 'visible that was not before.*: Mscrm\.HomepageGrid\.sprk_matter\.Send(\||$)'
    }

    It 'a hide row explains a control (and the controls below it) that went' {
        $before = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu
        $hide = [pscustomobject] @{ kind = 'hide'; bar = 'HomepageGrid'; row = 'r'; location = 'Mscrm.HomepageGrid.sprk_matter.Send' }
        (Get-Failures (New-LiveRibbon 'sprk_matter') $before @($hide)).Count | Should -Be 0
    }

    It 'a hide row does not excuse a different control that went' {
        $before = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu -Controls 'Mscrm.HomepageGrid.sprk_matter.Other'
        $hide = [pscustomobject] @{ kind = 'hide'; bar = 'HomepageGrid'; row = 'r'; location = 'Mscrm.HomepageGrid.sprk_matter.Send' }
        ((Get-Failures (New-LiveRibbon 'sprk_matter') $before @($hide)) -join '|') | Should -Match 'Mscrm\.HomepageGrid\.sprk_matter\.Other'
    }

    It 'a remove row explains the CustomAction''s control and what is below it' {
        $before = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:PlaybookMenu
        $remove = [pscustomobject] @{ kind = 'remove'; bar = 'Form'; row = 'r'; customAction = 'sprk.Wizard.Matter.PlaybookLibrary.CustomAction'; control = 'sprk.Wizard.Matter.PlaybookLibrary.Flyout'; ownedBy = 'x' }
        (Get-Failures (New-LiveRibbon 'sprk_matter') $before @($remove)).Count | Should -Be 0
        (Get-Failures (New-LiveRibbon 'sprk_matter') $before @()).Count | Should -BeGreaterThan 0
    }

    It 'an unhide row explains a control that appears (the hide it removed was hiding it); without the row it fails' {
        $live = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu
        $unhide = [pscustomobject] @{ kind = 'unhide'; bar = 'HomepageGrid'; row = 'r'; hideAction = 'sprk.Mscrm.HomepageGrid.sprk_matter.Send.Hide'; location = 'Mscrm.HomepageGrid.sprk_matter.Send'; ownedBy = 'x' }
        (Get-Failures $live (New-LiveRibbon 'sprk_matter') @($unhide)).Count | Should -Be 0
        (Get-Failures $live (New-LiveRibbon 'sprk_matter') @()).Count | Should -BeGreaterThan 0
    }

    It 'a group row explains the new menu; the theme switch explains its own controls; ids the merge recorded as touched are explained' {
        $menu = '<FlyoutAnchor Id="sprk.CommandBar.sprk_matter.Form.Create"><Menu><MenuSection><Controls><Button Id="sprk.Wizard.Matter.CreateEvent.Button" /></Controls></MenuSection></Menu></FlyoutAnchor>'
        $before = New-LiveRibbon 'sprk_matter' -Grid 0 -Form 0 -Controls 'sprk.Wizard.Matter.CreateEvent.Button'
        $live = New-LiveRibbon 'sprk_matter' -ExtraFormXml $menu
        $group = [pscustomobject] @{ kind = 'group'; bar = 'Form'; row = 'r'; menu = [pscustomobject] @{ id = 'sprk.CommandBar.sprk_matter.Form.Create' }; members = @('sprk.Wizard.Matter.CreateEvent.Button'); ownedBy = 'x' }
        (Get-Failures $live $before @($group)).Count | Should -Be 0 -Because 'the theme switch (new) and the menu (group row) are both explained'
        ((Get-Failures $live $before @()) -join '|') | Should -Match 'sprk\.CommandBar\.sprk_matter\.Form\.Create'
        (Get-Failures $live $before @() @('sprk.CommandBar.sprk_matter.Form.Create')).Count | Should -Be 0
    }

    It 'a before-list with no controls (the old shape) skips the control comparison; an empty control list does not' {
        $live = New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendMenu
        (Test-LiveTable 'sprk_matter' $live @() @() $null).Count | Should -Be 0
        (Test-LiveTable 'sprk_matter' $live @() @() ([ordered] @{})).Count | Should -BeGreaterThan 0
    }

    It 'reads a before-list entry in either shape' {
        (ConvertTo-BeforeEntry @('a', 'b')).Commands | Should -Be @('a', 'b')
        (ConvertTo-BeforeEntry @('a', 'b')).Controls | Should -BeNullOrEmpty
        $object = '{"commands":["c1"],"controls":{"x":"","y":"x"},"explained":["e1"]}' | ConvertFrom-Json
        $entry = ConvertTo-BeforeEntry $object
        $entry.Commands | Should -Be @('c1')
        $entry.Controls['y'] | Should -Be 'x'
        $entry.Explained | Should -Be @('e1')
        (ConvertTo-BeforeEntry $null).Commands | Should -HaveCount 0
    }

    It 'checks a group row in the live ribbon: the menu must hold every member' {
        $menu = '<FlyoutAnchor Id="sprk.CommandBar.sprk_matter.Form.Create"><Menu><MenuSection><Controls><Button Id="sprk.Wizard.Matter.CreateEvent.Button" /></Controls></MenuSection></Menu></FlyoutAnchor>'
        $group = [pscustomobject] @{ kind = 'group'; bar = 'Form'; row = 'r-group'; menu = [pscustomobject] @{ id = 'sprk.CommandBar.sprk_matter.Form.Create' }; members = @('sprk.Wizard.Matter.CreateEvent.Button'); ownedBy = 'x' }
        Test-StandardChange (New-LiveRibbon 'sprk_matter' -ExtraFormXml $menu) $group | Should -BeNullOrEmpty
        Test-StandardChange (New-LiveRibbon 'sprk_matter') $group | Should -Match 'r-group.*menu sprk\.CommandBar\.sprk_matter\.Form\.Create is not on the Form bar'
        Test-StandardChange (New-LiveRibbon 'sprk_matter' -ExtraFormXml $menu.Replace('sprk.Wizard.Matter.CreateEvent.Button', 'sprk.Other.Button')) $group | Should -Match 'sprk\.Wizard\.Matter\.CreateEvent\.Button is not inside the menu'
    }

    It 'C: -Verify of a group fails when the menu is on another bar than the row says, and when a member is also still outside the menu' {
        $menu = '<FlyoutAnchor Id="sprk.CommandBar.sprk_matter.Form.Create"><Menu><MenuSection><Controls><Button Id="sprk.Wizard.Matter.CreateEvent.Button" /></Controls></MenuSection></Menu></FlyoutAnchor>'
        $group = [pscustomobject] @{ kind = 'group'; bar = 'Form'; row = 'r-group'; menu = [pscustomobject] @{ id = 'sprk.CommandBar.sprk_matter.Form.Create' }; members = @('sprk.Wizard.Matter.CreateEvent.Button'); ownedBy = 'x' }
        Test-StandardChange (New-LiveRibbon 'sprk_matter' -ExtraGridXml $menu) $group | Should -Match 'r-group.*is on the HomepageGrid bar, expected the Form bar'
        $copy = New-LiveRibbon 'sprk_matter' -ExtraFormXml $menu -ExtraGridXml '<Button Id="sprk.Wizard.Matter.CreateEvent.Button" />'
        Test-StandardChange $copy $group | Should -Match 'r-group.*sprk\.Wizard\.Matter\.CreateEvent\.Button is inside the menu .* but also still outside it'
    }

    Context 'B: a hide of a container (Group or Tab) explains the controls below it' {
        BeforeAll {
            $script:ChartsGroup = '<Group Id="Mscrm.HomepageGrid.sprk_matter.Charts"><Controls Id="Mscrm.HomepageGrid.sprk_matter.Charts.Controls"><Button Id="Mscrm.HomepageGrid.sprk_matter.Charts.Show" /><Button Id="Mscrm.HomepageGrid.sprk_matter.Charts.Hide" /></Controls></Group>'
            $script:HideGroup = [pscustomobject] @{ kind = 'hide'; bar = 'HomepageGrid'; row = 'r-hide-group'; location = 'Mscrm.HomepageGrid.sprk_matter.Charts' }
        }

        It 'records every ancestor id of each control (Group and Tab included), nearest first' {
            $ancestors = Get-LiveAncestors (New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $script:ChartsGroup)
            @($ancestors['Mscrm.HomepageGrid.sprk_matter.Charts.Show'])[0..2] | Should -Be @('Mscrm.HomepageGrid.sprk_matter.Charts.Controls', 'Mscrm.HomepageGrid.sprk_matter.Charts', 'Mscrm.HomepageGrid.sprk_matter.MainTab.Groups' -replace '\.Groups$', '')
        }

        It 'a hidden group holding two buttons verifies clean' {
            $before = New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $script:ChartsGroup
            (Get-Failures (New-LiveRibbon 'sprk_matter') $before @($script:HideGroup)).Count | Should -Be 0
        }

        It 'the same two buttons lost WITHOUT a hide row still fail, each named' {
            $before = New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $script:ChartsGroup
            $failures = (Get-Failures (New-LiveRibbon 'sprk_matter') $before @()) -join '|'
            $failures | Should -Match 'is gone.*: Mscrm\.HomepageGrid\.sprk_matter\.Charts\.Show'
            $failures | Should -Match 'is gone.*: Mscrm\.HomepageGrid\.sprk_matter\.Charts\.Hide'
        }

        It 'a hide of one group does not excuse a button lost from another' {
            $before = New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $script:ChartsGroup -Controls 'Mscrm.HomepageGrid.sprk_matter.Other'
            $failures = (Get-Failures (New-LiveRibbon 'sprk_matter') $before @($script:HideGroup)) -join '|'
            $failures | Should -Match 'Mscrm\.HomepageGrid\.sprk_matter\.Other'
            $failures | Should -Not -Match 'Charts\.Show'
        }

        It 'the before-list round-trips the ancestors through JSON, and the merge-time apply records them' {
            $ribbon = New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $script:ChartsGroup
            $json = [ordered] @{ commands = @('c'); controls = (Get-LiveControls $ribbon); ancestors = (Get-LiveAncestors $ribbon); explained = @() } | ConvertTo-Json -Depth 6
            $entry = ConvertTo-BeforeEntry ($json | ConvertFrom-Json -Depth 20)
            @($entry.Ancestors['Mscrm.HomepageGrid.sprk_matter.Charts.Show']) | Should -Contain 'Mscrm.HomepageGrid.sprk_matter.Charts'
            (Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter') @() @($script:HideGroup) $entry.Controls @() $entry.Ancestors).Count | Should -Be 0
            (ConvertTo-BeforeEntry @('a')).Ancestors | Should -BeNullOrEmpty
        }
    }

    Context 'E: unhide is verified positively, from the row''s own location' {
        BeforeAll {
            $script:UnhideRow = [pscustomobject] @{ kind = 'unhide'; bar = 'HomepageGrid'; row = 'r-unhide'; hideAction = 'custom.NotTheConvention'; location = 'Mscrm.HomepageGrid.sprk_matter.Send'; ownedBy = 'x' }
            $script:SendButton = '<Button Id="Mscrm.HomepageGrid.sprk_matter.Send" />'
        }

        It 'must fire: the uncovered control is not in the effective ribbon' {
            Test-StandardChange (New-LiveRibbon 'sprk_matter') $script:UnhideRow | Should -Match 'r-unhide.*Mscrm\.HomepageGrid\.sprk_matter\.Send.*not on the HomepageGrid bar'
        }

        It 'must not fire: the uncovered control is there (the HideActionId does not follow the sprk.<location>.Hide convention)' {
            Test-StandardChange (New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendButton) $script:UnhideRow | Should -BeNullOrEmpty
        }

        It 'does not take the location from the HideActionId: a conventional name pointing elsewhere is ignored' {
            $row = $script:UnhideRow.PSObject.Copy(); $row.hideAction = 'sprk.Mscrm.HomepageGrid.sprk_matter.Other.Hide'
            Test-StandardChange (New-LiveRibbon 'sprk_matter' -ExtraGridXml '<Button Id="Mscrm.HomepageGrid.sprk_matter.Other" />') $row | Should -Match 'Mscrm\.HomepageGrid\.sprk_matter\.Send'
        }

        It 'a row with no location fails -Verify rather than passing' {
            $row = $script:UnhideRow.PSObject.Copy(); $row.location = $null
            Test-StandardChange (New-LiveRibbon 'sprk_matter') $row | Should -Match 'names no location'
        }

        It 'Test-LiveTable carries it: the failure appears with the row and the control, and goes when the control is back' {
            $failures = Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter') @() @($script:UnhideRow)
            ($failures -join '|') | Should -Match 'r-unhide'
            (Test-LiveTable 'sprk_matter' (New-LiveRibbon 'sprk_matter' -ExtraGridXml $script:SendButton) @() @($script:UnhideRow)).Count | Should -Be 0
        }

        It 'the control comparison explains an uncovered container and its controls through the row''s location, not the id''s name' {
            $live = New-LiveRibbon 'sprk_matter' -ExtraGridGroupsXml $script:ChartsGroup
            $row = [pscustomobject] @{ kind = 'unhide'; bar = 'HomepageGrid'; row = 'r'; hideAction = 'custom.NotTheConvention'; location = 'Mscrm.HomepageGrid.sprk_matter.Charts'; ownedBy = 'x' }
            (Get-Failures $live (New-LiveRibbon 'sprk_matter') @($row)).Count | Should -Be 0
            $noLocation = $row.PSObject.Copy(); $noLocation.location = $null
            $noLocation.hideAction = 'sprk.Mscrm.HomepageGrid.sprk_matter.Charts.Hide'
            ((Get-Failures $live (New-LiveRibbon 'sprk_matter') @($noLocation)) -join '|') | Should -Match 'visible that was not before'
        }
    }
}

Describe '-Verify as a command (child process, offline fixtures)' {
    BeforeAll {
        $script:TwoTables = Join-Path $script:Fx 'tables-two.json'
        function Invoke-VerifyRun([string] $LiveDir, [string] $Before) {
            $arguments = @('-Verify', '-LiveRibbonDir', $LiveDir, '-TablesPath', $script:TwoTables)
            if ($Before) { $arguments += @('-BeforeList', $Before) }
            Get-ChildProcessResult $arguments
        }
    }

    It 'exits 0 and says PASS for both tables and the application ribbon' {
        $r = Invoke-VerifyRun (New-GoodLiveDir)
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match '\[PASS\] sprk_matter'
        $r.Output | Should -Match '\[PASS\] sprk_project'
        $r.Output | Should -Match '\[PASS\] \(application\)'
    }

    It 'exits non-zero naming the table and the reason: <Name>' -ForEach @(
        @{ Name = 'a per-entity ThemeMenu row'; Matter = { New-LiveRibbon 'sprk_matter' -OldRow }; Expect = 'FAIL\] sprk_matter: per-entity sprk\.ThemeMenu' }
        @{ Name = 'a SubGrid theme location'; Matter = { New-LiveRibbon 'sprk_matter' -SubGrid 1 }; Expect = 'FAIL\] sprk_matter: a theme switch sits on a SubGrid bar' }
        @{ Name = 'two switches on one bar'; Matter = { New-LiveRibbon 'sprk_matter' -Form 2 }; Expect = 'FAIL\] sprk_matter: two theme switches on the Form bar' }
        @{ Name = 'no switch on the grid'; Matter = { New-LiveRibbon 'sprk_matter' -Grid 0 }; Expect = 'FAIL\] sprk_matter: no theme switch on the HomepageGrid bar' }
    ) {
        $dir = New-LiveDir @{ sprk_matter = (& $Matter).OuterXml; sprk_project = (New-LiveRibbon 'sprk_project').OuterXml } $script:CleanApplication
        $r = Invoke-VerifyRun $dir
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match $Expect
        $r.Output | Should -Match '\[PASS\] sprk_project'
    }

    It 'with -BeforeList, reports FAIL naming a command that was there before the import and is gone' {
        $dir = New-GoodLiveDir
        $before = Join-Path $TestDrive 'before.json'
        [ordered] @{ sprk_matter = @('sprk.matter.wizard.Command', 'sprk.matter.lost.Command'); sprk_project = @('sprk.matter.wizard.Command'); '(application)' = @() } | ConvertTo-Json | Set-Content -LiteralPath $before
        $r = Invoke-VerifyRun $dir $before
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'FAIL\] sprk_matter: a command present before the import is gone: sprk\.matter\.lost\.Command'
        $r.Output | Should -Match '\[PASS\] sprk_project.*all 1 before-commands present'
    }

    It 'with a before-list that records controls (the shape -Apply writes), passes when they are all accounted for' {
        $dir = New-GoodLiveDir
        $before = Join-Path $TestDrive 'before-controls.json'
        $entry = { param($t) [ordered] @{ commands = @('sprk.matter.wizard.Command'); controls = (Get-LiveControls (New-LiveRibbon $t)); explained = @() } }
        [ordered] @{ sprk_matter = (& $entry 'sprk_matter'); sprk_project = (& $entry 'sprk_project'); '(application)' = @() } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $before
        $r = Invoke-VerifyRun $dir $before
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match '\[PASS\] sprk_matter.*all 1 before-commands present; all \d+ before-controls accounted for'
    }

    It 'with a before-list that records controls, fails a control that was visible and is gone, naming it' {
        $dir = New-GoodLiveDir
        $before = Join-Path $TestDrive 'before-lost-control.json'
        $controls = Get-LiveControls (New-LiveRibbon 'sprk_matter')
        $controls['Mscrm.HomepageGrid.sprk_matter.Send'] = ''
        [ordered] @{ sprk_matter = [ordered] @{ commands = @(); controls = $controls; explained = @() }; '(application)' = @() } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $before
        $r = Invoke-VerifyRun $dir $before
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'FAIL\] sprk_matter: a control present before the import is gone and no standard row explains it: Mscrm\.HomepageGrid\.sprk_matter\.Send'
    }

    It 'fails when the application ribbon still holds the global theme action' {
        $dir = New-LiveDir @{ sprk_matter = (New-LiveRibbon 'sprk_matter').OuterXml; sprk_project = (New-LiveRibbon 'sprk_project').OuterXml } (Read-Doc (Join-Path $script:Fx 'application-export.RibbonCustomization.xml'))
        $r = Invoke-VerifyRun $dir
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'FAIL\] \(application\): theme node'
    }
}

Describe 'parameter guards (each throws before any network call)' {
    It '-Apply with -Verify' {
        $r = Get-ChildProcessResult @('-Apply', '-Verify', '-EnvironmentUrl', 'https://example.invalid')
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'Use -Apply OR -Verify'
    }

    It '-Apply without -EnvironmentUrl' {
        $r = Get-ChildProcessResult @('-Apply')
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match '-EnvironmentUrl is required'
    }

    It '-Verify without -EnvironmentUrl and without offline fixtures' {
        $r = Get-ChildProcessResult @('-Verify')
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match '-EnvironmentUrl is required'
    }

    It 'SpaarkeCore in -Solutions, -ApplicationSolution or -RibbonSolution' -ForEach @(
        @{ Arguments = @('-Solutions', 'SpaarkeMaster,SpaarkeCore') }
        @{ Arguments = @('-ApplicationSolution', 'SpaarkeCore') }
        @{ Arguments = @('-RibbonSolution', 'SpaarkeCore') }
    ) {
        $r = Get-ChildProcessResult (@('-Apply', '-EnvironmentUrl', 'https://example.invalid') + $Arguments)
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'SpaarkeCore'
        $r.Output | Should -Not -Match 'APPLY to'
    }

    It 'SpaarkeCore in sourceSolutions of the table list (read after the parameters): -Apply and the dry run both refuse, before any network call' -ForEach @(
        @{ Arguments = @('-Apply', '-EnvironmentUrl', 'https://example.invalid') }
        @{ Arguments = @() }
    ) {
        $r = Get-ChildProcessResult (@('-TablesPath', (Join-Path $script:Fx 'tables-spaarkecore.json')) + $Arguments)
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match '(?s)SpaarkeCore.*sourceSolutions'   # (?s): the error view wraps lines on narrow consoles (CI)
        $r.Output | Should -Not -Match 'APPLY to'
        $r.Output | Should -Not -Match 'DRY RUN PASSED'
    }

    It 'G: the generated staging solution in -Solutions or in sourceSolutions of the table list: -Apply and the dry run both refuse, before any network call' -ForEach @(
        @{ Arguments = @('-Apply', '-EnvironmentUrl', 'https://example.invalid', '-Solutions', 'SpaarkeMaster,SpaarkeThemeSwitchRibbons') }
        @{ Arguments = @('-Solutions', 'SpaarkeThemeSwitchRibbons') }
        @{ Arguments = @('-Apply', '-EnvironmentUrl', 'https://example.invalid', '-TablesPath', 'STAGING') }
        @{ Arguments = @('-TablesPath', 'STAGING') }
    ) {
        $arguments = @($Arguments | ForEach-Object { if ($_ -eq 'STAGING') { Join-Path $script:Fx 'tables-staging.json' } else { $_ } })
        if ($arguments -notcontains '-TablesPath') { $arguments += @('-TablesPath', (Join-Path $script:Fx 'tables-two.json')) }
        $r = Get-ChildProcessResult $arguments
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match 'never a source'
        $r.Output | Should -Not -Match 'APPLY to'
        $r.Output | Should -Not -Match 'DRY RUN PASSED'
    }

    It 'does not refuse a table list that names other solutions (the guard is not a blanket stop)' {
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'))
        $r.ExitCode | Should -Be 0
    }

    It '-Apply with -LiveRibbonDir: throws before anything runs (the offline fixtures would feed the checks while export and import hit the environment)' {
        $r = Get-ChildProcessResult @('-Apply', '-EnvironmentUrl', 'https://example.invalid', '-LiveRibbonDir', (New-GoodLiveDir), '-TablesPath', (Join-Path $script:Fx 'tables-two.json'))
        $r.ExitCode | Should -Not -Be 0
        $r.Output | Should -Match '-LiveRibbonDir is for offline -Verify and dry runs'
        $r.Output | Should -Not -Match 'APPLY to'
    }

    It '-Verify and the dry run still accept -LiveRibbonDir (the guard is for -Apply only)' {
        (Get-ChildProcessResult @('-Verify', '-LiveRibbonDir', (New-GoodLiveDir), '-TablesPath', (Join-Path $script:Fx 'tables-two.json')) ).ExitCode | Should -Be 0
        (Get-ChildProcessResult @('-LiveRibbonDir', (New-GoodLiveDir), '-TablesPath', (Join-Path $script:Fx 'tables-two.json'))).ExitCode | Should -Be 0
    }
}

Describe 'the default invocation (dry run)' {
    It 'performs no write and exits 0 on the checked-in sources' {
        $before = (& git -C $script:RepoRoot status --porcelain) -join "`n"
        $r = Get-ChildProcessResult @()
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'DRY RUN - nothing is written'
        $r.Output | Should -Match 'DRY RUN PASSED'
        ((& git -C $script:RepoRoot status --porcelain) -join "`n") | Should -BeExactly $before
    }

    It 'reads the offline live fixtures when given -LiveRibbonDir and lists the theme menus it finds' {
        $dir = New-GoodLiveDir
        $r = Get-ChildProcessResult @('-LiveRibbonDir', $dir, '-TablesPath', (Join-Path $script:Fx 'tables-two.json'))
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'sprk_matter\s+per-entity menus 0, ThemeSwitch menus 2'
        $r.Output | Should -Match '\(application\)\s+theme node\(s\): 0'
    }

    It 'with a live read, fails and names a table whose ribbon lacks the Actions group the switch goes in: <Name>' -ForEach @(
        @{ Name = 'no HomepageGrid ExportData group'; Drop = @('Grid'); Group = 'Mscrm.HomepageGrid.sprk_project.MainTab.ExportData' }
        @{ Name = 'no Form ExportData group'; Drop = @('Form'); Group = 'Mscrm.Form.sprk_project.MainTab.ExportData' }
    ) {
        $dir = New-LiveDir @{ sprk_matter = (New-LiveRibbon 'sprk_matter').OuterXml; sprk_project = (New-LiveRibbon 'sprk_project' -DropGroups $Drop).OuterXml } $script:CleanApplication
        $r = Get-ChildProcessResult @('-LiveRibbonDir', $dir, '-TablesPath', (Join-Path $script:Fx 'tables-two.json'))
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match ('\[FAIL\] sprk_project: the live ribbon has no ' + [regex]::Escape($Group) + ' group')
        $r.Output | Should -Not -Match '\[FAIL\] sprk_matter'
        $r.Output | Should -Match 'DRY RUN FAILED'
    }

    It 'lists a command-bar change that waits for another project''s agreement as SKIPPED' {
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', (Join-Path $script:Fx 'standard-sample.json'))
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'SKIPPED sprk_project: project-F01 touches unified-access-control-r2'
        $r.Output | Should -Match '3 change\(s\) to apply, 1 skipped'
    }
}

Describe 'pac output never becomes a function''s return value (a leaked line made -Apply crash at the export, and exit (array) exits 0)' {
    BeforeEach {
        $script:FakePac = Join-Path $TestDrive ('fakepac-' + [guid]::NewGuid().ToString('N') + '.ps1')
        Set-Content -LiteralPath $script:FakePac -Value "'pac says hello'; 'and a second line'; exit 0"
        $script:PacExe = $script:FakePac
    }

    It 'Invoke-Pac returns nothing, whatever pac prints' {
        @(Invoke-Pac @('solution', 'export')) | Should -HaveCount 0
    }

    It 'Invoke-Pac still throws with pac''s exit code when pac fails' {
        Set-Content -LiteralPath $script:FakePac -Value "'boom'; exit 7"
        { Invoke-Pac @('solution', 'export') } | Should -Throw '*solution export failed (7)*'
    }

    It 'Export-UnpackedSolution returns exactly one value: the unpacked folder' {
        $out = @(Export-UnpackedSolution 'SpaarkeMaster' $TestDrive)
        $out | Should -HaveCount 1
        $out[0] | Should -Be (Join-Path $TestDrive 'SpaarkeMaster.unpacked')
    }

    It 'Export-UnpackedSolution returns one value even when its caller''s pac wrapper prints (it guards its own return value)' {
        Mock Invoke-Pac { 'noisy line 1'; 'noisy line 2' }
        $out = @(Export-UnpackedSolution 'SpaarkeMaster' $TestDrive)
        $out | Should -HaveCount 1
    }

    It 'Resolve-ExitCode: exactly one integer is the exit code; anything else is a failure (2), never 0' {
        Resolve-ExitCode @(0) | Should -Be 0
        Resolve-ExitCode @(1) | Should -Be 1
        Resolve-ExitCode @('a leaked line', 0) | Should -Be 2
        Resolve-ExitCode @('a leaked line', 1) | Should -Be 2
        Resolve-ExitCode @() | Should -Be 2
        Resolve-ExitCode @('1') | Should -Be 2
    }
}

Describe 'Invoke-ScopedImport hands -AllowPendingCollateral to scripts/Import-SolutionScoped.ps1, and nothing it prints becomes a return value' {
    BeforeAll {
        $script:FakeRepo = Join-Path $TestDrive 'fakerepo'
        New-Item -ItemType Directory -Force -Path (Join-Path $script:FakeRepo 'scripts') | Out-Null
        Set-Content -LiteralPath (Join-Path $script:FakeRepo 'scripts' 'Import-SolutionScoped.ps1') -Value @'
param([string] $EnvironmentUrl, [string] $ZipPath, [string] $SolutionUniqueName, [switch] $AllowPendingCollateral)
[pscustomobject] @{ Allow = [bool] $AllowPendingCollateral; Zip = $ZipPath; Solution = $SolutionUniqueName; Url = $EnvironmentUrl } | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'called.json')
'import script noise'
'more noise'
'@
    }

    It 'passes the switch only when asked, and returns nothing' -ForEach @(
        @{ Ask = $false }
        @{ Ask = $true }
    ) {
        Mock git { $script:FakeRepo }
        $out = @(if ($Ask) { Invoke-ScopedImport 'x.zip' 'SpaarkeThemeSwitchRibbons' -AllowPendingCollateral } else { Invoke-ScopedImport 'x.zip' 'SpaarkeThemeSwitchRibbons' })
        $out | Should -HaveCount 0
        $called = Get-Content -Raw (Join-Path $script:FakeRepo 'scripts' 'called.json') | ConvertFrom-Json
        $called.Allow | Should -Be $Ask
        $called.Solution | Should -Be 'SpaarkeThemeSwitchRibbons'
        $called.Url | Should -Be 'https://example.invalid'
    }
}

Describe '-Apply (every outside call mocked; pac prints noise and its export, unpack and pack run through the real wrappers)' {
    BeforeAll {
        $script:Config = [pscustomobject] @{ Tables = @('sprk_matter', 'sprk_project'); SourceSolutions = @('SpaarkeMaster') }
        $script:NoStandard = Get-Content -Raw (Join-Path $script:Fx 'command-bar' 'empty.json') | ConvertFrom-Json -Depth 20
        $script:SolutionXml = '<?xml version="1.0" encoding="utf-8"?><ImportExportXml><SolutionManifest><UniqueName>SpaarkeMaster</UniqueName><LocalizedNames><LocalizedName description="Master" languagecode="1033" /></LocalizedNames><Descriptions /><Version>9.9.9.9</Version><Managed>0</Managed><Publisher><UniqueName>examplepub</UniqueName><CustomizationPrefix>sprk</CustomizationPrefix></Publisher><RootComponents><RootComponent type="1" schemaName="sprk_matter" behavior="0" /></RootComponents><MissingDependencies><MissingDependency /></MissingDependencies></SolutionManifest></ImportExportXml>'
        function Invoke-Apply([string] $Work, $Standard = $script:NoStandard, $Config = $script:Config, [switch] $AllowPendingCollateral) {
            Invoke-ThemeSwitchApply $Config $Standard $script:Template @('SpaarkeMaster') 'ApplicationRibbon' 'SpaarkeThemeSwitchRibbons' $Work -AllowPendingCollateral:$AllowPendingCollateral
        }
        function New-WorkDir([string] $Name) { $dir = Join-Path $TestDrive $Name; New-Item -ItemType Directory $dir | Out-Null; $dir }
        # What `pac solution unpack` leaves in --folder for each solution.
        function Write-FakeUnpack([string] $Zip, [string] $Folder) {
            New-Item -ItemType Directory -Force -Path (Join-Path $Folder 'Other') | Out-Null
            if ([IO.Path]::GetFileNameWithoutExtension($Zip) -eq 'ApplicationRibbon') {
                Copy-Item -LiteralPath (Join-Path $script:Fx 'application-export.RibbonCustomization.xml') -Destination (Join-Path $Folder 'Other/RibbonCustomization.xml')
                return
            }
            Set-Content -LiteralPath (Join-Path $Folder 'Other/Solution.xml') -Value $script:SolutionXml
            foreach ($entity in @{ sprk_Matter = 'export-sprk_matter.RibbonDiff.xml'; sprk_Project = 'export-no-customisation.RibbonDiff.xml' }.GetEnumerator()) {
                if ($script:SkipEntities -contains $entity.Key) { continue }
                $entityDir = Join-Path $Folder "Entities/$($entity.Key)"
                New-Item -ItemType Directory -Force -Path $entityDir | Out-Null
                Copy-Item -LiteralPath (Join-Path $script:Fx $entity.Value) -Destination (Join-Path $entityDir 'RibbonDiff.xml')
                Set-Content -LiteralPath (Join-Path $entityDir 'Entity.xml') -Value "<Entity><Name LocalizedName=`"$($entity.Key)`" OriginalName=`"$($entity.Key)`">$($entity.Key)</Name></Entity>"
            }
        }
    }

    BeforeEach {
        $script:SkipEntities = @()
        $script:FailPack = $null
        $script:FailImport = $null
        $script:FailImportMessage = 'publish failed.'
        $script:Events = New-Object System.Collections.Generic.List[string]
        $script:ImportFlags = New-Object System.Collections.Generic.List[bool]
        $script:ExportChecks = New-Object System.Collections.Generic.List[object]
        $script:AppReads = 0
        $script:LiveDir = $null
        Mock Get-DvToken { 'token' }
        Mock Start-Sleep { }
        Mock Get-LiveApplicationRibbon { $script:CleanApplication }
        Mock Get-LiveRibbon { New-LiveRibbon $Table }
        # pac prints; a real pac does too. The wrappers must keep that out of their return values.
        Mock Invoke-Pac {
            Write-Output "pac noise: $($Arguments -join ' ')"
            Write-Output 'pac noise: second line'
            $arg = { param($name) $Arguments[[array]::IndexOf($Arguments, $name) + 1] }
            switch ($Arguments[1]) {
                'export' { Set-Content -LiteralPath (& $arg '--path') -Value 'zip' }
                'unpack' { Write-FakeUnpack (& $arg '--zipfile') (& $arg '--folder') }
                'pack' {
                    $zip = & $arg '--zipfile'
                    if ($script:FailPack -and (Split-Path -Leaf $zip) -like "$script:FailPack*") { throw "pac solution pack failed (1)." }
                    Set-Content -LiteralPath $zip -Value 'packed'
                    $script:Events.Add("pack:$([IO.Path]::GetFileNameWithoutExtension($zip).Replace('.merged', ''))")
                }
            }
        }
        Mock Invoke-ScopedImport {
            Write-Output 'import noise'
            if ($script:FailImport -eq $Solution) { throw $script:FailImportMessage }
            $script:Events.Add("import:$Solution")
            $script:ImportFlags.Add([bool] $AllowPendingCollateral)
        }
        Mock Invoke-ExportCurrentCheck { $script:ExportChecks.Add($UnpackedDir); @() }
    }

    It 'returns exactly one value (the exit code) although pac and the import print: merges every listed table and the application ribbon, imports, verifies' {
        $work = New-WorkDir 'apply-ok'
        $out = @(Invoke-Apply $work)
        $out | Should -HaveCount 1
        $out[0] | Should -BeOfType [int]
        $out[0] | Should -Be 0
        Resolve-ExitCode $out | Should -Be 0
        ($script:Events | Where-Object { $_ -like 'import:*' }) | Should -Be @('import:SpaarkeThemeSwitchRibbons', 'import:ApplicationRibbon')
        Should -Invoke Invoke-Pac -ParameterFilter { $Arguments[1] -eq 'export' } -Times 2 -Exactly
        Should -Invoke Invoke-Pac -ParameterFilter { $Arguments[1] -eq 'unpack' } -Times 2 -Exactly
        Should -Invoke Invoke-Pac -ParameterFilter { $Arguments[1] -eq 'pack' } -Times 2 -Exactly

        $matter = Read-Doc (Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked/Entities/sprk_Matter/RibbonDiff.xml')
        (Get-Ids $matter) | Should -Contain 'sprk.ThemeSwitch.sprk_matter.Grid.CustomAction'
        (Get-Ids $matter) | Should -Contain 'sprk.matter.wizard.Command'
        @(Get-Ids $matter | Where-Object { $_ -like 'sprk.ThemeMenu.*' }) | Should -HaveCount 0
        $project = Read-Doc (Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked/Entities/sprk_Project/RibbonDiff.xml')
        (Get-Ids $project) | Should -Contain 'sprk.ThemeSwitch.sprk_project.Form.CustomAction'
        $application = Read-Doc (Join-Path $work 'ApplicationRibbon.unpacked/Other/RibbonCustomization.xml')
        @(Get-Ids $application | Where-Object { $_ -like '*ThemeMenu*' }) | Should -HaveCount 0
        (Get-Ids $application) | Should -Contain 'sprk.Global.SidePaneManager.Button'
    }

    It 'a failed verify gives exit code 1, from exactly one value; the process would not exit 0' {
        $work = New-WorkDir 'apply-verify-fails'
        Mock Get-LiveRibbon { New-LiveRibbon $Table -Form 0 }
        $out = @(Invoke-Apply $work)
        $out | Should -HaveCount 1
        $out[0] | Should -Be 1
        Resolve-ExitCode $out | Should -Be 1
        Should -Invoke Start-Sleep -Times 5 -Exactly
    }

    It 'passes on a retry when the effective ribbon catches up with the publish' {
        $work = New-WorkDir 'apply-catchup'
        $script:Reads = 0
        Mock Get-LiveRibbon { $script:Reads++; if ($script:Reads -le 4) { New-LiveRibbon $Table -Form 0 } else { New-LiveRibbon $Table } }
        $out = @(Invoke-Apply $work)
        $out | Should -HaveCount 1
        $out[0] | Should -Be 0
        Should -Invoke Start-Sleep -Times 1 -Exactly
    }

    It 'packs BOTH packages before it imports either, then imports the ribbon package and the application ribbon' {
        $work = New-WorkDir 'apply-order'
        [void] (Invoke-Apply $work)
        @($script:Events | Where-Object { $_ -like 'pack:*' -or $_ -like 'import:*' }) | Should -Be @('pack:SpaarkeThemeSwitchRibbons', 'pack:ApplicationRibbon', 'import:SpaarkeThemeSwitchRibbons', 'import:ApplicationRibbon')
    }

    It 'imports nothing when the second package cannot be packed' {
        $work = New-WorkDir 'apply-packfail'
        $script:FailPack = 'ApplicationRibbon'
        { Invoke-Apply $work } | Should -Throw '*pac solution pack failed*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'says which imports completed and which did not when an import fails' -ForEach @(
        @{ Fails = 'ApplicationRibbon'; Expect = '*Scoped import of ApplicationRibbon failed: publish failed.*Imports completed: SpaarkeThemeSwitchRibbons.*Not imported: ApplicationRibbon.*' }
        @{ Fails = 'SpaarkeThemeSwitchRibbons'; Expect = '*Scoped import of SpaarkeThemeSwitchRibbons failed*Imports completed: none.*Not imported: SpaarkeThemeSwitchRibbons, ApplicationRibbon.*' }
    ) {
        $work = New-WorkDir "apply-importfail-$Fails"
        $script:FailImport = $Fails
        { Invoke-Apply $work } | Should -Throw $Expect
    }

    It 'F: an import that got as far as its publish step says so, names the -PublishOnly resume and does not call the solution "not imported"' -ForEach @(
        @{ Fails = 'ApplicationRibbon'; Expect = '*Scoped import of ApplicationRibbon failed AT THE PUBLISH STEP*ApplicationRibbon IS imported*-PublishOnly*Imports completed: SpaarkeThemeSwitchRibbons.*Imported, publish pending: ApplicationRibbon.*Not imported: none.*' }
        @{ Fails = 'SpaarkeThemeSwitchRibbons'; Expect = '*Scoped import of SpaarkeThemeSwitchRibbons failed AT THE PUBLISH STEP*SpaarkeThemeSwitchRibbons IS imported*-PublishOnly*Imports completed: none.*Imported, publish pending: SpaarkeThemeSwitchRibbons.*Not imported: ApplicationRibbon.*' }
    ) {
        $work = New-WorkDir "apply-publishfail-$Fails"
        $script:FailImport = $Fails
        $script:FailImportMessage = "Publish request 1 of 1 for $Fails failed: boom. The solution is already imported; resume WITHOUT re-importing: pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://example.invalid -SolutionUniqueName $Fails -PublishOnly"
        { Invoke-Apply $work } | Should -Throw $Expect
        try { Invoke-Apply (New-WorkDir "apply-publishfail2-$Fails") } catch { $_.Exception.Message | Should -Not -Match "Not imported: [^.]*$Fails" }
    }

    It 'F: a failure before the import (no -PublishOnly resume in its message) still reads "Not imported", never "publish step"' {
        $work = New-WorkDir 'apply-preimportfail'
        $script:FailImport = 'ApplicationRibbon'
        $script:FailImportMessage = 'pac solution import failed (1).'
        try { Invoke-Apply $work; throw 'did not throw' } catch { $message = $_.Exception.Message }
        $message | Should -Match 'Not imported: ApplicationRibbon\.'
        $message | Should -Not -Match 'PUBLISH STEP|IS imported|-PublishOnly'
    }

    It 'G: refuses, before any token, export or import, a source solution that is the generated staging solution' -ForEach @(
        @{ Name = 'in the list'; Solutions = @('SpaarkeMaster', 'SpaarkeThemeSwitchRibbons'); Staging = 'SpaarkeThemeSwitchRibbons' }
        @{ Name = 'as a comma-joined value'; Solutions = @('SpaarkeMaster,SpaarkeThemeSwitchRibbons'); Staging = 'SpaarkeThemeSwitchRibbons' }
        @{ Name = 'the package is named otherwise but the default staging name is still never a source'; Solutions = @('SpaarkeThemeSwitchRibbons'); Staging = 'OtherRibbons' }
        @{ Name = 'the (non-default) -RibbonSolution name'; Solutions = @('OtherRibbons'); Staging = 'OtherRibbons' }
    ) {
        { Invoke-ThemeSwitchApply $script:Config $script:NoStandard $script:Template $Solutions 'ApplicationRibbon' $Staging (New-WorkDir "apply-staging-$([guid]::NewGuid().ToString('N'))") } | Should -Throw '*the solution this script generates*never a source*Nothing was exported or imported*'
        Should -Invoke Get-DvToken -Times 0 -Exactly
        Should -Invoke Invoke-Pac -Times 0 -Exactly
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'G: does not refuse a source that merely resembles the staging name' {
        { Invoke-ThemeSwitchApply $script:Config $script:NoStandard $script:Template @('SpaarkeMaster') 'ApplicationRibbon' 'SpaarkeThemeSwitchRibbons' (New-WorkDir 'apply-staging-ok') } | Should -Not -Throw
    }

    It 'passes -AllowPendingCollateral to both imports only when asked' {
        [void] (Invoke-Apply (New-WorkDir 'apply-collateral-default'))
        $script:ImportFlags | Should -Be @($false, $false)
        $script:ImportFlags.Clear()
        [void] (Invoke-Apply (New-WorkDir 'apply-collateral-on') -AllowPendingCollateral)
        $script:ImportFlags | Should -Be @($true, $true)
    }

    It 'builds a ribbon-only package: the publisher from the fresh export, lower-case RootComponent names, behavior 2, no entity definition' {
        $work = New-WorkDir 'apply-package'
        [void] (Invoke-Apply $work)
        $staging = Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked'
        [xml] $solution = Get-Content -Raw (Join-Path $staging 'Other/Solution.xml')
        $manifest = $solution.DocumentElement.SelectSingleNode('SolutionManifest')
        $manifest.SelectSingleNode('UniqueName').InnerText | Should -Be 'SpaarkeThemeSwitchRibbons'
        $manifest.SelectSingleNode('Publisher/UniqueName').InnerText | Should -Be 'examplepub'
        $components = @($manifest.SelectNodes('RootComponents/RootComponent'))
        $components | Should -HaveCount 2
        foreach ($c in $components) { $c.GetAttribute('behavior') | Should -Be '2'; $c.GetAttribute('type') | Should -Be '1' }
        $names = @($components | ForEach-Object { $_.GetAttribute('schemaName') })
        $names | Should -Be @('sprk_matter', 'sprk_project')
        foreach ($name in $names) { $name | Should -BeExactly $name.ToLowerInvariant() }
        [xml] $shell = Get-Content -Raw (Join-Path $staging 'Entities/sprk_Matter/Entity.xml')
        $shell.SelectNodes('//attribute').Count | Should -Be 0
    }

    It 'empties the staging folder first: a reused -WorkDir does not carry a table or a file an earlier run left' {
        $work = New-WorkDir 'apply-reused'
        $staging = Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked'
        New-Item -ItemType Directory -Force -Path (Join-Path $staging 'Entities/sprk_OldTable') | Out-Null
        Set-Content -LiteralPath (Join-Path $staging 'Entities/sprk_OldTable/RibbonDiff.xml') -Value '<RibbonDiffXml />'
        Set-Content -LiteralPath (Join-Path $staging 'leftover.txt') -Value 'x'
        [void] (Invoke-Apply $work)
        Test-Path (Join-Path $staging 'Entities/sprk_OldTable') | Should -BeFalse
        Test-Path (Join-Path $staging 'leftover.txt') | Should -BeFalse
        @(Get-ChildItem (Join-Path $staging 'Entities') -Directory | ForEach-Object Name | Sort-Object) | Should -Be @('sprk_Matter', 'sprk_Project')
        [xml] $solution = Get-Content -Raw (Join-Path $staging 'Other/Solution.xml')
        @($solution.SelectNodes('//RootComponent')) | Should -HaveCount 2
    }

    It 'New-RibbonPackage refuses to empty a folder that is not a <solution>.unpacked staging folder' {
        { New-RibbonPackage @() @() (Join-Path $TestDrive 'important-files') 'X' } | Should -Throw '*Refusing to clear*'
    }

    It 'refuses -LiveRibbonDir: with offline fixtures its checks would not read the environment' {
        $script:LiveDir = 'C:\somewhere\fixtures'
        try { { Invoke-Apply (New-WorkDir 'apply-livedir') } | Should -Throw '*-LiveRibbonDir is for offline*' }
        finally { $script:LiveDir = $null }
        Should -Invoke Get-DvToken -Times 0 -Exactly
        Should -Invoke Invoke-Pac -Times 0 -Exactly
    }

    It 'writes the live before-list first: commands and visible controls per table, and the application ribbon''s commands' {
        $work = New-WorkDir 'apply-before'
        [void] (Invoke-Apply $work)
        $before = Get-Content -Raw (Join-Path $work 'before.json') | ConvertFrom-Json
        @($before.sprk_matter.commands) | Should -Contain 'sprk.matter.wizard.Command'
        @($before.sprk_matter.controls.PSObject.Properties.Name) | Should -Contain 'sprk.ThemeSwitch.sprk_matter.Grid1.Flyout'
        @($before.sprk_matter.ancestors.'sprk.ThemeSwitch.sprk_matter.Grid1.Flyout') | Should -Contain 'Mscrm.HomepageGrid.sprk_matter.MainTab.ExportData'
        $before.PSObject.Properties.Name | Should -Contain '(application)'
        @($before.'(application)') | Should -Not -BeNullOrEmpty
    }

    It 'REFUSES, importing nothing, when a listed table''s live ribbon lacks the Actions group the switch goes in, before any export' -ForEach @(
        @{ Drop = @('Form'); Group = 'Mscrm.Form.sprk_project.MainTab.ExportData' }
        @{ Drop = @('Grid'); Group = 'Mscrm.HomepageGrid.sprk_project.MainTab.ExportData' }
    ) {
        $work = New-WorkDir "apply-nogroup-$($Drop[0])"
        $script:DropGroups = $Drop
        Mock Get-LiveRibbon { if ($Table -eq 'sprk_project') { New-LiveRibbon $Table -DropGroups $script:DropGroups } else { New-LiveRibbon $Table } }
        { Invoke-Apply $work } | Should -Throw "*sprk_project: $Group*Nothing was imported*"
        Should -Invoke Invoke-Pac -Times 0 -Exactly
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'REFUSES, importing nothing, when the export lacks or holds an older version of something the environment holds' {
        $work = New-WorkDir 'apply-stale'
        Mock Invoke-ExportCurrentCheck { @('sprk_Matter: command sprk.matter.live.Only is missing from the export') }
        { Invoke-Apply $work } | Should -Throw '*Nothing was imported*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
        Should -Invoke Invoke-Pac -ParameterFilter { $Arguments[1] -eq 'pack' } -Times 0 -Exactly
    }

    It 'REFUSES, importing nothing, when the application ribbon export lacks a sprk.* command the environment has' {
        $work = New-WorkDir 'apply-stale-app'
        $live = Read-Doc (Join-Path $script:Fx 'application-export.RibbonCustomization.xml')
        $command = $live.SelectSingleNode('//*[local-name()="CommandDefinitions"]').AppendChild($live.CreateElement('CommandDefinition'))
        $command.SetAttribute('Id', 'sprk.Global.OnlyLive.Command')
        $script:LiveWithExtra = $live
        Mock Get-LiveApplicationRibbon { $script:LiveWithExtra }
        { Invoke-Apply $work } | Should -Throw '*sprk.Global.OnlyLive.Command*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'REFUSES, importing nothing, when a listed table is in none of the exports' {
        $work = New-WorkDir 'apply-missing'
        $script:SkipEntities = @('sprk_Project')
        { Invoke-Apply $work } | Should -Throw '*sprk_project*Nothing was imported*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'imports nothing when a command-bar change cannot be applied' {
        $work = New-WorkDir 'apply-badchange'
        $bad = [pscustomobject] @{ tables = [pscustomobject] @{ sprk_matter = @([pscustomobject] @{ kind = 'set'; row = 'x'; control = 'no.such.Button'; attributes = [pscustomobject] @{ LabelText = 'x' }; ownedBy = 'x'; agreement = 'https://github.com/spaarke-dev/spaarke/issues/1#issuecomment-1' }) } }
        { Invoke-Apply $work $bad } | Should -Throw '*no.such.Button*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'applies a command-bar row with its agreement and skips (reports) one without, in the same pass' {
        $work = New-WorkDir 'apply-rows'
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        $standard.tables.PSObject.Properties.Remove('sprk_project')
        $standard.tables.sprk_matter[2].agreement = 'https://example.invalid/agreed'
        @(Invoke-Apply $work $standard) | Should -HaveCount 1
        $matter = Read-Doc (Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked/Entities/sprk_Matter/RibbonDiff.xml')
        $matter.SelectSingleNode('//*[@HideActionId="sprk.Mscrm.HomepageGrid.sprk_matter.Charts.Hide"]') | Should -Not -BeNullOrEmpty
        $matter.SelectSingleNode('//*[@Id="sprk.matter.wizard.Button"]').GetAttribute('LabelText') | Should -Be 'New Matter'
        $matter.SelectSingleNode('//*[@Id="sprk.Access.Matter.Form.CustomAction"]') | Should -Not -BeNullOrEmpty -Because 'its agreement is not a GitHub issue-comment URL, so the remove row waits'
    }

    It 're-runs the export-current check on the MERGED content right before it packs, and refuses what it finds that nothing explains' {
        $work = New-WorkDir 'apply-merged-check'
        $script:ExportChecks.Clear()
        $script:MergedSeen = $null
        Mock Invoke-ExportCurrentCheck {
            $script:ExportChecks.Add($UnpackedDir)
            if ($script:ExportChecks.Count -eq 2) {
                $script:MergedSeen = (Get-Content -Raw (Join-Path $UnpackedDir 'Entities/sprk_Matter/RibbonDiff.xml')) -match 'sprk\.ThemeSwitch\.sprk_matter\.Grid\.CustomAction'
                return @('sprk_Matter: custom/hide action or label sprk.Late.Added.CustomAction missing')
            }
            @()
        }
        { Invoke-Apply $work } | Should -Throw '*merged package*sprk.Late.Added.CustomAction*Nothing was imported*'
        $script:ExportChecks | Should -HaveCount 2
        $script:ExportChecks[1] | Should -Be (Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked')
        $script:MergedSeen | Should -BeTrue -Because 'the second check reads the staging folder after the merge was saved'
        Should -Invoke Invoke-Pac -ParameterFilter { $Arguments[1] -eq 'pack' } -Times 0 -Exactly
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'the merged-content check ignores theme ids and ids a command-bar change touched, and nothing else' {
        $work = New-WorkDir 'apply-merged-ignored'
        $standard = Get-Content -Raw (Join-Path $script:Fx 'standard-sample.json') | ConvertFrom-Json -Depth 20
        $standard.tables.PSObject.Properties.Remove('sprk_project')
        Mock Invoke-ExportCurrentCheck {
            $script:ExportChecks.Add($UnpackedDir)
            if ($script:ExportChecks.Count -eq 2) {
                return @(
                    'sprk_Matter: custom/hide action or label sprk.ThemeMenu.Matter.FlyoutAnchor.CustomAction missing'
                    'sprk_Matter: command sprk.ThemeMenu.Matter.SetAuto.Command missing'
                    'sprk_Matter: custom/hide action or label sprk.ThemeSwitch.sprk_matter.Grid.CustomAction changed (the live content differs from the export)'
                    'sprk_Matter: custom/hide action or label sprk.Access.Matter.Form.CustomAction missing'
                    'sprk_Matter: custom/hide action or label sprk.matter.wizard.CustomAction changed (the live content differs from the export)'
                )
            }
            @()
        }
        $script:ExportChecks.Clear()
        # the remove row (sprk.Access.Matter.Form.CustomAction) and the set row (sprk.matter.wizard.Button, in sprk.matter.wizard.CustomAction) are touched; nothing else is
        { Invoke-Apply $work $standard } | Should -Not -Throw
        $script:ExportChecks | Should -HaveCount 2
    }

    It 'refuses a merged application ribbon that lacks a sprk.* command the environment gained since the export; the theme commands it dropped are not that' {
        $work = New-WorkDir 'apply-merged-app'
        $script:AppReads = 0
        $script:WithTheme = Read-Doc (Join-Path $script:Fx 'application-export.RibbonCustomization.xml')
        Mock Get-LiveApplicationRibbon { $script:AppReads++; if ($script:AppReads -le 3) { $script:WithTheme } else { $script:CleanApplication } }
        $out = @(Invoke-Apply $work)
        $out[0] | Should -Be 0 -Because 'the live ribbon still held the global theme action when it was checked; the merge removes it on purpose'

        $script:Events.Clear()
        $work2 = New-WorkDir 'apply-merged-app-late'
        $script:AppReads = 0
        $late = Read-Doc (Join-Path $script:Fx 'application-export.RibbonCustomization.xml')
        $late.SelectSingleNode('//*[local-name()="CommandDefinitions"]').AppendChild($late.CreateElement('CommandDefinition')).SetAttribute('Id', 'sprk.Global.AddedLate.Command')
        $script:LateApp = $late
        Mock Get-LiveApplicationRibbon { $script:AppReads++; if ($script:AppReads -eq 3) { $script:LateApp } else { $script:WithTheme } }
        { Invoke-Apply $work2 } | Should -Throw '*merged application ribbon*sprk.Global.AddedLate.Command*Nothing was imported*'
        @($script:Events | Where-Object { $_ -like 'import:*' -or $_ -like 'pack:*' }) | Should -HaveCount 0
    }
}
