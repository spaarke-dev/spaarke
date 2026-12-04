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
        $out = & $script:Pwsh -NoProfile -File $script:ScriptPath @Arguments 2>&1 | Out-String
        [pscustomobject] @{ ExitCode = $LASTEXITCODE; Output = $out }
    }

    # A table's EFFECTIVE ribbon as RetrieveEntityRibbon returns it, built from the expanded template: -Grid/-Form/-SubGrid = how many
    # theme switches each bar holds; -OldRow adds one per-entity sprk.ThemeMenu.* control; -Commands are extra command ids.
    function New-LiveRibbon([string] $Table, [int] $Grid = 1, [int] $Form = 1, [int] $SubGrid = 0, [switch] $OldRow, [string[]] $Commands = @('sprk.matter.wizard.Command'), [string[]] $Controls = @()) {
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
        $extra = -join ($Controls | ForEach-Object { "<Button Id=`"$_`" />" })
        $commandsXml = (-join @($fragment.SelectSingleNode("*[local-name()='CommandDefinitions']").InnerXml)) + (-join ($Commands | ForEach-Object { "<CommandDefinition Id=`"$_`"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>" }))
        $rules = $fragment.SelectSingleNode("*[local-name()='RuleDefinitions']").OuterXml
        [xml] ('<RibbonDefinitions><UI><Ribbon><Tabs>' +
            "<Tab Id=`"Mscrm.HomepageGrid.$Table.MainTab`"><Groups><Group Id=`"Mscrm.HomepageGrid.$Table.MainTab.Actions`"><Controls Id=`"Mscrm.HomepageGrid.$Table.MainTab.Actions.Controls`">$gridXml$old$extra</Controls></Group></Groups></Tab>" +
            "<Tab Id=`"Mscrm.Form.$Table.MainTab`"><Groups><Group Id=`"Mscrm.Form.$Table.MainTab.Actions`"><Controls Id=`"Mscrm.Form.$Table.MainTab.Actions.Controls`">$formXml</Controls></Group></Groups></Tab>" +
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

    It 'defines exactly the HomepageGrid and Form Actions locations of the table' {
        $locations = @($script:Fragment.SelectNodes('//*[local-name()="CustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
        $locations | Should -HaveCount 2
        $locations | Should -Contain 'Mscrm.HomepageGrid.sprk_matter.MainTab.Actions.Controls._children'
        $locations | Should -Contain 'Mscrm.Form.sprk_matter.MainTab.Actions.Controls._children'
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
        @{ Name = 'a SubGrid location'; Old = 'Mscrm.Form.{table}.MainTab.Actions.Controls._children'; New = 'Mscrm.SubGrid.{table}.MainTab.Actions.Controls._children'; Expect = 'SubGrid' }
        @{ Name = 'an Auto choice'; Old = '"Dark Mode"'; New = '"Auto Dark Mode"'; Expect = 'Auto' }
        @{ Name = 'a new function'; Old = 'FunctionName="Spaarke.Theme.setTheme"'; New = 'FunctionName="Spaarke.Theme.somethingNew"'; Expect = 'only Spaarke.Theme.setTheme' }
        @{ Name = 'a new web resource'; Old = 'sprk_ThemeDark16.svg'; New = 'sprk_ThemeBrandNew16.svg'; Expect = 'not an existing Theme asset' }
        @{ Name = 'no enable rule'; Old = '<EnableRule Id="sprk.ThemeSwitch.{table}.EnableRule" />'; New = ''; Expect = 'Spaarke.Theme.isEnabled' }
    ) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.xml')
        $text = (Get-Content -Raw -LiteralPath $script:Template)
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
        { Merge-Matter (Read-Doc $script:Export) @([pscustomobject] @{ kind = 'group'; row = 'x' }) } | Should -Throw "*not supported*"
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
        @($matter.Apply | Where-Object ownedBy) | Should -HaveCount 1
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

    It 'lists a command-bar change that waits for another project''s agreement as SKIPPED' {
        $r = Get-ChildProcessResult @('-TablesPath', (Join-Path $script:Fx 'tables-two.json'), '-StandardPath', (Join-Path $script:Fx 'standard-sample.json'))
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Match 'SKIPPED sprk_project: project-F01 touches unified-access-control-r2'
        $r.Output | Should -Match '3 change\(s\) to apply, 1 skipped'
    }
}

Describe '-Apply (every outside call mocked)' {
    BeforeAll {
        $script:Config = [pscustomobject] @{ Tables = @('sprk_matter', 'sprk_project'); SourceSolutions = @('SpaarkeMaster') }
        $script:NoStandard = Get-Content -Raw (Join-Path $script:Dir 'command-bar-standard.json') | ConvertFrom-Json -Depth 20
        $script:SolutionXml = '<?xml version="1.0" encoding="utf-8"?><ImportExportXml><SolutionManifest><UniqueName>SpaarkeMaster</UniqueName><LocalizedNames><LocalizedName description="Master" languagecode="1033" /></LocalizedNames><Descriptions /><Version>9.9.9.9</Version><Managed>0</Managed><Publisher><UniqueName>examplepub</UniqueName><CustomizationPrefix>sprk</CustomizationPrefix></Publisher><RootComponents><RootComponent type="1" schemaName="sprk_matter" behavior="0" /></RootComponents><MissingDependencies><MissingDependency /></MissingDependencies></SolutionManifest></ImportExportXml>'
        function Invoke-Apply([string] $Work, $Standard = $script:NoStandard, $Config = $script:Config) {
            Invoke-ThemeSwitchApply $Config $Standard $script:Template @('SpaarkeMaster') 'ApplicationRibbon' 'SpaarkeThemeSwitchRibbons' $Work
        }
    }

    BeforeEach {
        $script:SkipEntities = @()
        $script:Imports = New-Object System.Collections.Generic.List[string]
        Mock Get-DvToken { 'token' }
        Mock Start-Sleep { }
        Mock Get-LiveApplicationRibbon { $script:CleanApplication }
        Mock Get-LiveRibbon { New-LiveRibbon $Table }
        Mock Invoke-Pac { }
        Mock Invoke-ScopedImport { $script:Imports.Add($Solution) }
        Mock Invoke-ExportCurrentCheck { @() }
        Mock Export-UnpackedSolution {
            $dir = Join-Path $Dir "$Name.unpacked"
            New-Item -ItemType Directory -Force -Path (Join-Path $dir 'Other') | Out-Null
            if ($Name -eq 'ApplicationRibbon') {
                Copy-Item -LiteralPath (Join-Path $script:Fx 'application-export.RibbonCustomization.xml') -Destination (Join-Path $dir 'Other/RibbonCustomization.xml')
            }
            else {
                Set-Content -LiteralPath (Join-Path $dir 'Other/Solution.xml') -Value $script:SolutionXml
                foreach ($entity in @{ sprk_Matter = 'export-sprk_matter.RibbonDiff.xml'; sprk_Project = 'export-no-customisation.RibbonDiff.xml' }.GetEnumerator()) {
                    if ($script:SkipEntities -contains $entity.Key) { continue }
                    $folder = Join-Path $dir "Entities/$($entity.Key)"
                    New-Item -ItemType Directory -Force -Path $folder | Out-Null
                    Copy-Item -LiteralPath (Join-Path $script:Fx $entity.Value) -Destination (Join-Path $folder 'RibbonDiff.xml')
                    Set-Content -LiteralPath (Join-Path $folder 'Entity.xml') -Value "<Entity><Name LocalizedName=`"$($entity.Key)`" OriginalName=`"$($entity.Key)`">$($entity.Key)</Name></Entity>"
                }
            }
            $dir
        }
    }

    It 'merges every listed table and the application ribbon, imports the ribbon package then the application ribbon, and verifies' {
        $work = Join-Path $TestDrive 'apply-ok'; New-Item -ItemType Directory $work | Out-Null
        $code = @(Invoke-Apply $work) | Select-Object -Last 1
        $code | Should -Be 0
        $script:Imports | Should -Be @('SpaarkeThemeSwitchRibbons', 'ApplicationRibbon')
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

    It 'builds a ribbon-only package: the publisher from the fresh export, entity shells with behavior 2, no entity definition' {
        $work = Join-Path $TestDrive 'apply-package'; New-Item -ItemType Directory $work | Out-Null
        [void] (Invoke-Apply $work)
        $staging = Join-Path $work 'SpaarkeThemeSwitchRibbons.unpacked'
        [xml] $solution = Get-Content -Raw (Join-Path $staging 'Other/Solution.xml')
        $manifest = $solution.DocumentElement.SelectSingleNode('SolutionManifest')
        $manifest.SelectSingleNode('UniqueName').InnerText | Should -Be 'SpaarkeThemeSwitchRibbons'
        $manifest.SelectSingleNode('Publisher/UniqueName').InnerText | Should -Be 'examplepub'
        $components = @($manifest.SelectNodes('RootComponents/RootComponent'))
        $components | Should -HaveCount 2
        foreach ($c in $components) { $c.GetAttribute('behavior') | Should -Be '2'; $c.GetAttribute('type') | Should -Be '1' }
        [xml] $shell = Get-Content -Raw (Join-Path $staging 'Entities/sprk_Matter/Entity.xml')
        $shell.SelectNodes('//attribute').Count | Should -Be 0
    }

    It 'writes the live before-list first, including the application ribbon' {
        $work = Join-Path $TestDrive 'apply-before'; New-Item -ItemType Directory $work | Out-Null
        [void] (Invoke-Apply $work)
        $before = Get-Content -Raw (Join-Path $work 'before.json') | ConvertFrom-Json
        @($before.sprk_matter) | Should -Contain 'sprk.matter.wizard.Command'
        $before.PSObject.Properties.Name | Should -Contain '(application)'
    }

    It 'REFUSES, importing nothing, when the export lacks or holds an older version of something the environment holds' {
        $work = Join-Path $TestDrive 'apply-stale'; New-Item -ItemType Directory $work | Out-Null
        Mock Invoke-ExportCurrentCheck { @('sprk_Matter: command sprk.matter.live.Only is missing from the export') }
        { Invoke-Apply $work } | Should -Throw '*Nothing was imported*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
        Should -Invoke Invoke-Pac -ParameterFilter { $Arguments[1] -eq 'pack' } -Times 0 -Exactly
    }

    It 'REFUSES, importing nothing, when the application ribbon export lacks a sprk.* command the environment has' {
        $work = Join-Path $TestDrive 'apply-stale-app'; New-Item -ItemType Directory $work | Out-Null
        $live = Read-Doc (Join-Path $script:Fx 'application-export.RibbonCustomization.xml')
        $command = $live.SelectSingleNode('//*[local-name()="CommandDefinitions"]').AppendChild($live.CreateElement('CommandDefinition'))
        $command.SetAttribute('Id', 'sprk.Global.OnlyLive.Command')
        $script:LiveWithExtra = $live
        Mock Get-LiveApplicationRibbon { $script:LiveWithExtra }
        { Invoke-Apply $work } | Should -Throw '*sprk.Global.OnlyLive.Command*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'REFUSES, importing nothing, when a listed table is in none of the exports' {
        $work = Join-Path $TestDrive 'apply-missing'; New-Item -ItemType Directory $work | Out-Null
        $script:SkipEntities = @('sprk_Project')
        { Invoke-Apply $work } | Should -Throw '*sprk_project*Nothing was imported*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'imports nothing when a command-bar change cannot be applied' {
        $work = Join-Path $TestDrive 'apply-badchange'; New-Item -ItemType Directory $work | Out-Null
        $bad = [pscustomobject] @{ tables = [pscustomobject] @{ sprk_matter = @([pscustomobject] @{ kind = 'set'; row = 'x'; control = 'no.such.Button'; attributes = [pscustomobject] @{ LabelText = 'x' } }) } }
        { Invoke-Apply $work $bad } | Should -Throw '*no.such.Button*'
        Should -Invoke Invoke-ScopedImport -Times 0 -Exactly
    }

    It 'retries the verify on a bounded schedule and reports failure when the ribbon never catches up' {
        $work = Join-Path $TestDrive 'apply-lag'; New-Item -ItemType Directory $work | Out-Null
        Mock Get-LiveRibbon { New-LiveRibbon $Table -Form 0 }
        $code = @(Invoke-Apply $work) | Select-Object -Last 1
        $code | Should -Be 1
        Should -Invoke Start-Sleep -Times 5 -Exactly
    }

    It 'passes on a retry when the effective ribbon catches up with the publish' {
        $work = Join-Path $TestDrive 'apply-catchup'; New-Item -ItemType Directory $work | Out-Null
        $script:Reads = 0
        Mock Get-LiveRibbon { $script:Reads++; if ($script:Reads -le 4) { New-LiveRibbon $Table -Form 0 } else { New-LiveRibbon $Table } }
        $code = @(Invoke-Apply $work) | Select-Object -Last 1
        $code | Should -Be 0
        Should -Invoke Start-Sleep -Times 1 -Exactly
    }
}
