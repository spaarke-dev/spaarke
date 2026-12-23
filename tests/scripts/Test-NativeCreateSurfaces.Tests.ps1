# tests/scripts/Test-NativeCreateSurfaces.Tests.ps1
# ---------------------------------------------------------------------------
# field-mapping-server-write-path-r1 task 051 (FR-24). Proves, with no live call:
#   1. the -InputJson judge: a fully closed capture passes (exit 0); each failing capture exits non-zero and NAMES the failing
#      table (Assign still shown, quick create on, platform New still shown on a redirected table, the redirect button missing,
#      a table not observed);
#   2. a "kept" table with the platform New shown is reported, never a failure (owner decision OQ-1 / OQ-2);
#   3. the table list is the sprk_ tables of RecordTableRules.cs, so a table added to the write path cannot be forgotten here;
#   4. Merge-NativeCreateRibbon.ps1: hides Assign x3, is idempotent, keeps every earlier command, hides New only where redirected,
#      hides the HOME-grid New only on a kept table that says so (owner OQ-1), and never leaves -Out half-written;
#   5. r1: -Verify fails and names a table whose subgrid New rule passes no table (the script then never consults its redirect), a
#      redirected table whose home-grid replacement button is missing, and a budget / KPI assessment whose home-grid New is shown;
#   7. task 066: the KPI subgrid has ONE create ("+ New"): -Verify fails and names a KPI ribbon that still shows "Add KPI Assessment"
#      (must-fire) and passes without it (must-not-fire); the merge removes the button, its command and its labels from a fresh
#      export; no SpaarkeMaster ribbon carries a retired button.
#   8. #3643 (task 081): the New buttons the merge owns read "New {label}" (no text "+": the + icon is the plus) and sit first: the form
#      button in MainTab.ModernClient at Sequence 18 (directly after Refresh at 17; owner decision 2026-12-06), the home-grid button in
#      MainTab.Management at Sequence 5. -Verify fails and names a "+New {label}" label, a form New in another group (MainTab.Save, the
#      previous placement, or MainTab.Actions) or outside 18-99, a grid New that is not first and a placement that was not read
#      (must-fire); it passes the generator's output (must-not-fire); and the same judge FAILS the output of each earlier generator
#      (label "+New", MainTab.Actions at Sequence 1; form New in MainTab.Save at 11), rebuilt here from the current script (negative controls).
#   6. r1: the SpaarkeMaster ribbons agree with the config (every redirected table hides its three platform New buttons and carries
#      its launcher buttons; the home-grid New is the launcher on the seven redirected tables).
#
# Pester 5+ (the dash assertion syntax). Run:  Invoke-Pester tests/scripts/Test-NativeCreateSurfaces.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:verify = Join-Path $repoRoot 'scripts/Test-NativeCreateSurfaces.ps1'
    $script:merge = Join-Path $repoRoot 'infrastructure/dataverse/ribbon/NativeCreateRibbons/Merge-NativeCreateRibbon.ps1'
    $script:configPath = Join-Path $repoRoot 'infrastructure/dataverse/ribbon/NativeCreateRibbons/native-create-surfaces.json'
    $script:cfg = Get-Content -Raw $configPath | ConvertFrom-Json

    # The label and position a redirected table's generated New buttons must have (#3643): the oracle of these tests, written out
    # (not read from the script under test). Form: group MainTab.ModernClient, Sequence 18 (Refresh is RefreshModernButton at 17, owner decision 2026-12-06).
    # Grid (gridButton = add only): group MainTab.Management, Sequence 5 (the platform New is at 10).
    function New-GoodPlacement($e) {
        $p = [ordered]@{}
        $p["sprk.NativeCreate.$($e.table).Form.New"] = [ordered]@{ group = "Mscrm.Form.$($e.table).MainTab.ModernClient"; sequence = '18'; label = "New $($e.label)"; alt = "New $($e.label)"; icon = 'Add' }
        if ($e.gridButton -eq 'add') {
            $p["sprk.NativeCreate.$($e.table).Grid.New"] = [ordered]@{ group = "Mscrm.HomepageGrid.$($e.table).MainTab.Management"; sequence = '5'; label = "New $($e.label)"; alt = "New $($e.label)"; icon = 'Add' }
        }
        return $p
    }

    # A closed capture: every table exactly as the config expects.
    function New-ClosedCapture {
        $tables = [ordered]@{}
        foreach ($e in $cfg.tables) {
            $present = @()
            if ($e.alsoPresent) { $present += @($e.alsoPresent) }
            $row = [ordered]@{ quickCreate = 'off'; present = $present; newRule = $(if ($e.subgridRule -eq $true) { 'table' } else { 'absent' }) }
            if ($e.nativeNew -eq 'redirected') {
                $present += "sprk.NativeCreate.$($e.table).Form.New"
                if ($e.gridButton -eq 'add') { $present += "sprk.NativeCreate.$($e.table).Grid.New" }
                if ($e.gridButtonId -and $e.gridButton -ne 'add') { $present += $e.gridButtonId }
                $row.present = $present
                $row.placement = New-GoodPlacement $e
            }
            $tables[$e.table] = $row
        }
        return @{ tables = $tables }
    }

    # The label and position of the generator's New buttons as the judge reads them: from a merged RibbonDiff (the CustomAction's
    # Location is the group's Controls._children, so the group is the Location without that suffix).
    function Get-GeneratedPlacement([string] $generator, $e, [string] $seedPath) {
        $out = Join-Path $TestDrive ("gen-$($e.table)-" + [guid]::NewGuid().ToString('N') + '.xml')
        Copy-Item -LiteralPath $seedPath -Destination $out
        & $generator -RibbonDiff $out -Entity $e.table -Out $out -Config $configPath *>$null
        [xml] $x = Get-Content -Raw -LiteralPath $out
        $text = { param($v) $id = $v -replace '^\$LocLabels:', ''; $x.SelectSingleNode("//*[local-name()='LocLabel' and @Id='$id']//*[local-name()='Title']").GetAttribute('description') }
        $placement = [ordered]@{}
        foreach ($b in @($x.SelectNodes("//*[local-name()='Button' and starts-with(@Id,'sprk.NativeCreate.$($e.table).')]"))) {
            $ca = $b.ParentNode.ParentNode
            $placement[$b.GetAttribute('Id')] = [ordered]@{
                group = ($ca.GetAttribute('Location') -replace '\.Controls\._children$', ''); sequence = $b.GetAttribute('Sequence')
                label = (& $text $b.GetAttribute('LabelText')); alt = (& $text $b.GetAttribute('Alt')); icon = $b.GetAttribute('ModernImage')
            }
        }
        return $placement
    }

    # The generator as it was before #3643, rebuilt from the current script (label "+New {label}", MainTab.Actions at Sequence 1).
    # -Icon: the earlier icon name, CommandBarNewIcon, which the modern bar drew as the fallback puzzle (dev, 2026-12-05).
    # -SavePosition: only the form button goes back to the placement before the 2026-12-06 owner decision (MainTab.Save, Sequence 11, directly after Save).
    function New-EarlierGenerator([switch] $Label, [switch] $Position, [switch] $Icon, [switch] $SavePosition) {
        $text = Get-Content -Raw -LiteralPath $merge
        if ($Icon) {
            $old = $text.Replace('ModernImage="Add"', 'ModernImage="CommandBarNewIcon"')
            $old | Should -Not -Be $text -Because 'the icon of the generator was found and reverted'
            $text = $old
        }
        if ($Label) {
            $old = $text.Replace('Alt = "New $label"; LabelText = "New $label";', 'Alt = "+New $label"; LabelText = "+New $label";')
            $old | Should -Not -Be $text -Because 'the label line of the generator was found and reverted'
            $text = $old
        }
        if ($Position) {
            $old = $text.Replace('MainTab.ModernClient.Controls._children"; Sequence = 18', 'MainTab.Actions.Controls._children"; Sequence = 1').Replace('MainTab.Management.Controls._children"; Sequence = 5', 'MainTab.Actions.Controls._children"; Sequence = 1')
            $old | Should -Not -Be $text -Because 'the position lines of the generator were found and reverted'
            $text = $old
        }
        if ($SavePosition) {
            $old = $text.Replace('MainTab.ModernClient.Controls._children"; Sequence = 18', 'MainTab.Save.Controls._children"; Sequence = 11')
            $old | Should -Not -Be $text -Because 'the form position line of the generator was found and reverted to MainTab.Save at 11'
            $text = $old
        }
        $path = Join-Path $TestDrive ("earlier-generator-" + [guid]::NewGuid().ToString('N') + '.ps1')
        Set-Content -LiteralPath $path -Value $text -Encoding utf8
        return $path
    }
    function Invoke-Verify($capture) {
        $file = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
        $capture | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $file -Encoding utf8
        $out = & pwsh -NoProfile -File $verify -InputJson $file 2>&1 | Out-String
        return [pscustomobject]@{ Exit = $LASTEXITCODE; Out = $out }
    }
}

Describe 'Test-NativeCreateSurfaces -InputJson' {
    It 'passes (exit 0) when every table is closed' {
        $r = Invoke-Verify (New-ClosedCapture)
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'PASS \(29 tables\)'
    }

    It 'fails and names the table when an Assign button is still shown' {
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].present += 'Mscrm.HomepageGrid.sprk_todo.Assign'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_todo: Assign still shown: Mscrm.HomepageGrid.sprk_todo.Assign'
        $r.Out | Should -Match 'NOT MET - 1 of 29 table\(s\): sprk_todo'
    }

    It 'fails and names the table when its subgrid New rule passes no table (the shipped defect)' {
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].newRule = 'no-table'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_todo: the subgrid New rule sprk.SecureChild.sprk_todo.NativeNewAllowed.EnableRule passes no table'
        $r.Out | Should -Match 'NOT MET - 1 of 29 table\(s\): sprk_todo'
    }

    It 'fails and names the table when its subgrid New rule is missing or was not observed' {
        $c = New-ClosedCapture
        $c.tables['sprk_event'].newRule = 'absent'
        $c.tables['sprk_document'].Remove('newRule')
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_event: the subgrid New rule sprk.SecureChild.sprk_event.NativeNewAllowed.EnableRule is missing'
        $r.Out | Should -Match 'FAIL sprk_document: the subgrid New rule was not observed'
    }

    It 'does not look at the subgrid rule of a table the script does not serve (must not fire)' {
        $c = New-ClosedCapture
        $c.tables['sprk_matter'].newRule = 'no-table'
        $c.tables['sprk_servicerequest'].Remove('newRule')
        (Invoke-Verify $c).Exit | Should -Be 0
    }

    It 'fails when a redirected table has lost its home-grid replacement button' {
        $c = New-ClosedCapture
        $c.tables['sprk_event'].present = @('sprk.NativeCreate.sprk_event.Form.New')
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_event: .*the redirect button is missing: sprk.Event.NewWizard.Grid.Button'
    }

    It 'fails when the platform home-grid New is shown on a redirected table, a report card, a budget or a KPI assessment' {
        foreach ($t in 'sprk_matter', 'sprk_reportcard', 'sprk_budget', 'sprk_kpiassessment') {
            $c = New-ClosedCapture
            $c.tables[$t].present += "Mscrm.HomepageGrid.$t.NewRecord"
            $r = Invoke-Verify $c
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "FAIL $($t): platform New still shown: Mscrm.HomepageGrid.$($t).NewRecord"
        }
    }

    It 'fails and names the table when Add Memo is not on its ribbon (it was not live on dev)' {
        $c = New-ClosedCapture
        $c.tables['sprk_event'].present = @($c.tables['sprk_event'].present | Where-Object { $_ -ne 'Spaarke.Event.AddMemo.Button' })
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_event: .*Spaarke.Event.AddMemo.Button'
        $r.Out | Should -Match 'NOT MET - 1 of 29 table\(s\): sprk_event'
    }

    It 'MUST FIRE: fails and names the KPI assessment table when "Add KPI Assessment" is still on its ribbon (task 066)' {
        $c = New-ClosedCapture
        $c.tables['sprk_kpiassessment'].present += 'sprk.matter.subgrid.kpi.AddKpiButton'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_kpiassessment: a retired Spaarke button is still shown: sprk.matter.subgrid.kpi.AddKpiButton'
        $r.Out | Should -Match 'NOT MET - 1 of 29 table\(s\): sprk_kpiassessment'
    }

    It 'MUST NOT FIRE: passes the KPI assessment table without the button, and ignores that id on a table that does not retire it (task 066)' {
        $c = New-ClosedCapture
        @($c.tables['sprk_kpiassessment'].present) | Should -Not -Contain 'sprk.matter.subgrid.kpi.AddKpiButton'
        $c.tables['sprk_matter'].present += 'sprk.matter.subgrid.kpi.AddKpiButton'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'PASS \(29 tables\)'
    }

    It 'fails a report card whose form New is not the wizard launcher' {
        $c = New-ClosedCapture
        $c.tables['sprk_reportcard'].present = @()
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_reportcard: the redirect button is missing: sprk.NativeCreate.sprk_reportcard.Form.New'
    }

    It 'fails and names the table when quick create is on' {
        $c = New-ClosedCapture
        $c.tables['sprk_project'].quickCreate = 'on'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_project: quick create is on'
    }

    It 'fails when the platform New is still shown on a redirected table' {
        $c = New-ClosedCapture
        $c.tables['sprk_matter'].present += 'Mscrm.Form.sprk_matter.NewRecord'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_matter: platform New still shown: Mscrm.Form.sprk_matter.NewRecord'
    }

    It 'fails when a redirected table has lost its replacement button' {
        $c = New-ClosedCapture
        $c.tables['sprk_communication'].present = @()
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_communication: the redirect button is missing'
    }

    It 'fails an invoice table whose subgrid New is shown (hidden outright)' {
        $c = New-ClosedCapture
        $c.tables['sprk_invoice'].present += 'Mscrm.SubGrid.sprk_invoice.NewRecord'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_invoice: platform New still shown'
    }

    It 'treats a table that was not observed as a failure, never a pass' {
        $c = New-ClosedCapture
        $c.tables.Remove('sprk_signal')
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'UNKNOWN sprk_signal: not observed'
    }

    It 'reports but does not fail a kept table that still shows the platform New (must not fire)' {
        $c = New-ClosedCapture
        $c.tables['sprk_servicerequest'].present += 'Mscrm.Form.sprk_servicerequest.NewRecord'
        $c.tables['sprk_budget'].present += 'Mscrm.Form.sprk_budget.NewRecord'   # a kept table's FORM New is reported, not judged
        $c.tables['sprk_memo'].present += 'Mscrm.HomepageGrid.sprk_memo.NewRecord'   # OQ-1: memo New stays native
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'platform New shown'
    }

    It 'exits 2 with no mode and with both modes' {
        & pwsh -NoProfile -File $verify 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
        & pwsh -NoProfile -File $verify -Verify -InputJson x.json -EnvironmentUrl https://x.crm.dynamics.com 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
    }
}

Describe 'Test-NativeCreateSurfaces -InputJson: label and position of the generated New buttons (#3643)' {
    It 'MUST NOT FIRE: passes a capture whose New buttons read "New {label}", the form one at Sequence 18 in MainTab.ModernClient and the grid one at 5 in MainTab.Management' {
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].group | Should -Be 'Mscrm.Form.sprk_todo.MainTab.ModernClient'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'PASS \(29 tables\)'
    }

    It 'MUST NOT FIRE: accepts any form Sequence from 18 to 99 and any grid Sequence from 0 to 9, and does not judge a wizard grid button it does not own' {
        foreach ($seq in '18', '50', '99') {
            $c = New-ClosedCapture
            $c.tables['sprk_matter'].placement['sprk.NativeCreate.sprk_matter.Form.New'].sequence = $seq
            (Invoke-Verify $c).Exit | Should -Be 0
        }
        foreach ($seq in '0', '5', '9') {
            $c = New-ClosedCapture
            $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Grid.New'].sequence = $seq
            (Invoke-Verify $c).Exit | Should -Be 0
        }
        $c = New-ClosedCapture   # the Matter wizard grid button is a "+" label in the capture and sits anywhere: not this merge's button
        $c.tables['sprk_matter'].placement['sprk.Matter.NewWizard.Grid.Button'] = [ordered]@{ group = 'Mscrm.HomepageGrid.sprk_matter.MainTab.Actions'; sequence = '1'; label = '+New Matter'; alt = '+New Matter' }
        (Invoke-Verify $c).Exit | Should -Be 0
    }

    It 'MUST FIRE: fails and names the table and button when the LabelText is "+New {label}" (the shipped defect)' {
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].label = '+New To Do'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_todo: sprk.NativeCreate.sprk_todo.Form.New LabelText is '\+New To Do': a text '\+' repeats the \+ icon"
        $r.Out | Should -Match 'NOT MET - 1 of 29 table\(s\): sprk_todo'
    }

    It 'MUST FIRE: fails when the Alt is "+New {label}", or the grid button label has a "+"' {
        $c = New-ClosedCapture
        $c.tables['sprk_event'].placement['sprk.NativeCreate.sprk_event.Form.New'].alt = '+New Event'
        $c.tables['sprk_communication'].placement['sprk.NativeCreate.sprk_communication.Grid.New'].label = '+New Email'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_event: sprk.NativeCreate.sprk_event.Form.New Alt is '\+New Event'"
        $r.Out | Should -Match "FAIL sprk_communication: sprk.NativeCreate.sprk_communication.Grid.New LabelText is '\+New Email'"
    }

    It 'MUST FIRE: fails a label that is not exactly "New {label}" (wrong case, wrong name, empty, an unresolved reference)' {
        foreach ($bad in 'new Matter', 'New  Matter', 'New Matters', '', '$LocLabels:sprk.NativeCreate.sprk_matter.New.LabelText') {
            $c = New-ClosedCapture
            $c.tables['sprk_matter'].placement['sprk.NativeCreate.sprk_matter.Form.New'].label = $bad
            $r = Invoke-Verify $c
            $r.Exit | Should -Be 1 -Because "'$bad' is not the label"
            $r.Out | Should -Match 'FAIL sprk_matter: sprk.NativeCreate.sprk_matter.Form.New LabelText'
        }
    }

    It 'MUST FIRE: fails a form New in the MainTab.Actions group (the last form group, where the earliest generator put it, so it is not after Refresh)' {
        $c = New-ClosedCapture
        $c.tables['sprk_project'].placement['sprk.NativeCreate.sprk_project.Form.New'].group = 'Mscrm.Form.sprk_project.MainTab.Actions'
        $c.tables['sprk_project'].placement['sprk.NativeCreate.sprk_project.Form.New'].sequence = '1'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_project: sprk.NativeCreate.sprk_project.Form.New is in group 'Mscrm.Form.sprk_project.MainTab.Actions' \(expected Mscrm.Form.sprk_project.MainTab.ModernClient: directly after Refresh\)"
    }

    It 'MUST FIRE: fails a form New in the Save group at any Sequence (the placement before 2026-12-06: directly after Save, at 11)' {
        foreach ($seq in '11', '15', '29', '18', '99') {
            $c = New-ClosedCapture
            $c.tables['sprk_document'].placement['sprk.NativeCreate.sprk_document.Form.New'].group = 'Mscrm.Form.sprk_document.MainTab.Save'
            $c.tables['sprk_document'].placement['sprk.NativeCreate.sprk_document.Form.New'].sequence = $seq
            $r = Invoke-Verify $c
            $r.Exit | Should -Be 1 -Because "a form New in MainTab.Save (Sequence '$seq') is not directly after Refresh"
            $r.Out | Should -Match "FAIL sprk_document: sprk.NativeCreate.sprk_document.Form.New is in group 'Mscrm.Form.sprk_document.MainTab.Save' \(expected Mscrm.Form.sprk_document.MainTab.ModernClient: directly after Refresh\)"
        }
    }

    It 'MUST FIRE: fails a form New in the ModernClient group at a Sequence outside 18-99 (at or before Refresh at 17, or 100 and over)' {
        foreach ($seq in '1', '11', '10', '17', '100', '150', '', 'x') {
            $c = New-ClosedCapture
            $c.tables['sprk_document'].placement['sprk.NativeCreate.sprk_document.Form.New'].sequence = $seq
            $r = Invoke-Verify $c
            $r.Exit | Should -Be 1 -Because "Sequence '$seq' is not directly after Refresh"
            $r.Out | Should -Match "FAIL sprk_document: sprk.NativeCreate.sprk_document.Form.New is at Sequence '$seq' \(expected 18-99: directly after Refresh at 17\)"
        }
    }

    It 'MUST FIRE: fails a form New in the MainTab.Actions group at any Sequence' {
        foreach ($seq in '1', '18', '50') {
            $c = New-ClosedCapture
            $c.tables['sprk_document'].placement['sprk.NativeCreate.sprk_document.Form.New'].group = 'Mscrm.Form.sprk_document.MainTab.Actions'
            $c.tables['sprk_document'].placement['sprk.NativeCreate.sprk_document.Form.New'].sequence = $seq
            (Invoke-Verify $c).Exit | Should -Be 1 -Because "MainTab.Actions at Sequence '$seq' is not directly after Refresh"
        }
    }

    It 'MUST FIRE: fails a home-grid New that is not first (the Actions group, or the Management group at 10 or more)' {
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Grid.New'].group = 'Mscrm.HomepageGrid.sprk_todo.MainTab.Actions'
        $c.tables['sprk_communication'].placement['sprk.NativeCreate.sprk_communication.Grid.New'].sequence = '10'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_todo: sprk.NativeCreate.sprk_todo.Grid.New is in group 'Mscrm.HomepageGrid.sprk_todo.MainTab.Actions' \(expected Mscrm.HomepageGrid.sprk_todo.MainTab.Management: first in the list view\)"
        $r.Out | Should -Match "FAIL sprk_communication: sprk.NativeCreate.sprk_communication.Grid.New is at Sequence '10'"
    }

    It 'MUST FIRE: fails a present New button whose label and position were not read (never a pass)' {
        $c = New-ClosedCapture
        $c.tables['sprk_workassignment'].Remove('placement')
        $c.tables['sprk_reportcard'].placement = [ordered]@{}
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL sprk_workassignment: the label and position of sprk.NativeCreate.sprk_workassignment.Form.New were not observed'
        $r.Out | Should -Match 'FAIL sprk_reportcard: the label and position of sprk.NativeCreate.sprk_reportcard.Form.New were not observed'
    }
}

Describe 'Get-ButtonPlacement (the -Verify read of an effective ribbon)' {
    BeforeAll {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($verify, [ref] $null, [ref] $null)
        $fn = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-ButtonPlacement' }, $true) | Select-Object -First 1
        $fn | Should -Not -BeNullOrEmpty
        . ([scriptblock]::Create($fn.Extent.Text))
        $script:ribbonText = @'
<RibbonDefinitions><RibbonDefinition><UI><Ribbon><Tabs><Tab Id="Mscrm.Form.sprk_todo.MainTab"><Scaling Id="s"/><Groups>
  <Group Id="Mscrm.Form.sprk_todo.MainTab.Save"><Controls Id="Mscrm.Form.sprk_todo.MainTab.Save.Controls">
    <Button Id="Mscrm.Form.sprk_todo.Save" Sequence="10" LabelText="Save" />
  </Controls></Group>
  <Group Id="Mscrm.Form.sprk_todo.MainTab.ModernClient"><Controls Id="Mscrm.Form.sprk_todo.MainTab.ModernClient.Controls">
    <Button Id="Mscrm.Form.sprk_todo.RefreshModernButton" Sequence="17" LabelText="Refresh" />
    <Button Id="sprk.NativeCreate.sprk_todo.Form.New" Sequence="18" ModernImage="Add" LabelText="$LocLabels:sprk.NativeCreate.sprk_todo.New.LabelText" Alt="$LocLabels:sprk.NativeCreate.sprk_todo.New.Alt" />
  </Controls></Group>
  <Group Id="Mscrm.Form.sprk_todo.MainTab.Actions"><Controls Id="x"><Button Id="sprk.NativeCreate.sprk_todo.Grid.New" Sequence="1" LabelText="+New To Do" Alt="New To Do" /></Controls></Group>
</Groups></Tab></Tabs></Ribbon></UI>
<LocLabels>
  <LocLabel Id="sprk.NativeCreate.sprk_todo.New.LabelText"><Titles><Title description="New To Do" languagecode="1033" /></Titles></LocLabel>
  <LocLabel Id="sprk.NativeCreate.sprk_todo.New.Alt"><Titles><Title description="Neuer Eintrag" languagecode="1031" /><Title description="New To Do" languagecode="1033" /></Titles></LocLabel>
</LocLabels></RibbonDefinition></RibbonDefinitions>
'@
    }

    It 'returns the group, the Sequence and the resolved label of each requested button' {
        $p = Get-ButtonPlacement -Text $ribbonText -Ids 'sprk.NativeCreate.sprk_todo.Form.New', 'sprk.NativeCreate.sprk_todo.Grid.New', 'sprk.NativeCreate.sprk_todo.NotThere'
        $p.Keys.Count | Should -Be 2
        $f = $p['sprk.NativeCreate.sprk_todo.Form.New']
        $f.group | Should -Be 'Mscrm.Form.sprk_todo.MainTab.ModernClient'
        $f.sequence | Should -Be '18'
        $f.label | Should -Be 'New To Do'
        $f.alt | Should -Be 'New To Do'
        $f.icon | Should -Be 'Add'
        $g = $p['sprk.NativeCreate.sprk_todo.Grid.New']
        $g.group | Should -Be 'Mscrm.Form.sprk_todo.MainTab.Actions'
        $g.label | Should -Be '+New To Do'
    }

    It 'returns nothing for text that is not XML' {
        (Get-ButtonPlacement -Text 'not xml <' -Ids 'x').Count | Should -Be 0
    }

    It 'accepts an empty id list (a table with no owned New button) and returns nothing, without throwing' {
        { Get-ButtonPlacement -Text $ribbonText -Ids @() } | Should -Not -Throw
        (Get-ButtonPlacement -Text $ribbonText -Ids @()).Count | Should -Be 0
    }

    It 'resolves a $LocLabels reference through -Labels when the ribbon carries no LocLabels (the live effective ribbon)' {
        $live = $ribbonText -replace '(?s)<LocLabels>.*</LocLabels>', ''
        $unresolved = Get-ButtonPlacement -Text $live -Ids 'sprk.NativeCreate.sprk_todo.Form.New'
        $unresolved['sprk.NativeCreate.sprk_todo.Form.New'].label | Should -Be '$LocLabels:sprk.NativeCreate.sprk_todo.New.LabelText'
        $labels = @{ 'sprk.NativeCreate.sprk_todo.New.LabelText' = '+New To Do'; 'sprk.NativeCreate.sprk_todo.New.Alt' = 'New To Do' }
        $p = Get-ButtonPlacement -Text $live -Ids 'sprk.NativeCreate.sprk_todo.Form.New' -Labels $labels
        $p['sprk.NativeCreate.sprk_todo.Form.New'].label | Should -Be '+New To Do'
        $p['sprk.NativeCreate.sprk_todo.Form.New'].alt | Should -Be 'New To Do'
    }
}

Describe 'ConvertFrom-LocLabelDiff (label text from the stored ribbon diff)' {
    BeforeAll {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($verify, [ref] $null, [ref] $null)
        $fn = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'ConvertFrom-LocLabelDiff' }, $true) | Select-Object -First 1
        $fn | Should -Not -BeNullOrEmpty
        . ([scriptblock]::Create($fn.Extent.Text))
    }

    It 'maps each LocLabel row (the shape a ribbondiffs rdx has on dev) to its language-1033 text' {
        $rdx = @(
            '<LocLabel Id="sprk.NativeCreate.sprk_todo.New.LabelText"><Titles><Title description="+New To Do" languagecode="1033" /></Titles></LocLabel>',
            '<LocLabel Id="sprk.NativeCreate.sprk_todo.New.Alt"><Titles><Title description="Neu" languagecode="1031" /><Title description="New To Do" languagecode="1033" /></Titles></LocLabel>'
        )
        $l = ConvertFrom-LocLabelDiff -Rdx $rdx
        $l['sprk.NativeCreate.sprk_todo.New.LabelText'] | Should -Be '+New To Do'
        $l['sprk.NativeCreate.sprk_todo.New.Alt'] | Should -Be 'New To Do'
    }

    It 'skips a CustomAction row, a label with no 1033 title, text that is not XML and an empty list' {
        $rdx = @(
            '<CustomAction Id="sprk.NativeCreate.sprk_todo.Form.New.CustomAction" Location="x" Sequence="11" />',
            '<LocLabel Id="only.german"><Titles><Title description="Neu" languagecode="1031" /></Titles></LocLabel>',
            'not xml <', ''
        )
        (ConvertFrom-LocLabelDiff -Rdx $rdx).Count | Should -Be 0
        (ConvertFrom-LocLabelDiff -Rdx @()).Count | Should -Be 0
    }

    It 'is what the live read uses: -Verify reads ribbondiffs for an owned button and passes the labels to Get-ButtonPlacement' {
        $src = Get-Content -Raw -LiteralPath $verify
        $src | Should -Match "ribbondiffs\?"
        $src | Should -Match 'ConvertFrom-LocLabelDiff -Rdx'
        $src | Should -Match 'Get-ButtonPlacement -Text \$text -Ids @\(\$ownedIds\) -Labels \$labels'
    }
}

Describe 'native-create-surfaces.json' {
    It 'lists exactly the sprk_ tables of RecordTableRules.All' {
        $cs = Get-Content -Raw (Join-Path $repoRoot 'src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs')
        $rules = @([regex]::Matches($cs, 'Table = "(sprk_[a-z]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        $listed = @($cfg.tables | ForEach-Object { $_.table } | Sort-Object -Unique)
        ($listed -join ',') | Should -Be ($rules -join ',')
    }

    It 'expects quick create off and Assign hidden everywhere, and redirects only user-creatable tables' {
        @($cfg.tables | Where-Object { $_.quickCreate -ne 'off' -or $_.assign -ne 'hidden' }).Count | Should -Be 0
        $redirected = @($cfg.tables | Where-Object { $_.nativeNew -eq 'redirected' } | ForEach-Object { $_.table } | Sort-Object)
        ($redirected -join ',') | Should -Be 'sprk_communication,sprk_document,sprk_event,sprk_matter,sprk_project,sprk_reportcard,sprk_todo,sprk_workassignment'
        # Owner OQ-1 (2026-11-26): budget and KPI assessment keep the form / subgrid New and lose only the home-grid New; memo and analysis keep all New.
        $homeHidden = @($cfg.tables | Where-Object { $_.homeGridNew -eq 'hidden' } | ForEach-Object { $_.table } | Sort-Object)
        ($homeHidden -join ',') | Should -Be 'sprk_budget,sprk_kpiassessment'
        # Task 066: the KPI subgrid keeps ONE create (+ New); the second button is retired, and only the KPI assessment retires it.
        $retired = @($cfg.tables | Where-Object { $_.mustBeAbsent } | ForEach-Object { $_.table })
        ($retired -join ',') | Should -Be 'sprk_kpiassessment'
        @(($cfg.tables | Where-Object { $_.table -eq 'sprk_kpiassessment' }).mustBeAbsent) | Should -Be @('sprk.matter.subgrid.kpi.AddKpiButton')
        @($cfg.tables | Where-Object { $_.alsoPresent } | ForEach-Object { $_.table }) | Should -Be @('sprk_event')
        foreach ($kept in 'sprk_memo', 'sprk_analysis') { ($cfg.tables | Where-Object { $_.table -eq $kept }).nativeNew | Should -Be 'kept' }
        foreach ($excluded in 'sprk_invoicesubmission', 'sprk_invoiceapproval', 'sprk_externalidentifier', 'sprk_invoicecorrection', 'sprk_signal', 'sprk_decisionrecord', 'sprk_budgetrevision', 'sprk_servicerequest') {
            ($cfg.tables | Where-Object { $_.table -eq $excluded }).nativeNew | Should -Be 'kept'
        }
    }
}

Describe 'native-create-surfaces.json against the secure-child script and the SpaarkeMaster ribbons' {
    It 'marks subgridRule on exactly the tables sprk_secure_child_ribbon.js serves (ns.TABLES)' {
        $js = Get-Content -Raw (Join-Path $repoRoot 'src/client/webresources/js/sprk_secure_child_ribbon.js')
        $list = [regex]::Match($js, 'ns\.TABLES\s*=\s*\[(?<l>[^\]]*)\]').Groups['l'].Value
        $served = @([regex]::Matches($list, 'sprk_[a-z]+') | ForEach-Object { $_.Value } | Sort-Object -Unique)
        $marked = @($cfg.tables | Where-Object { $_.subgridRule -eq $true } | ForEach-Object { $_.table } | Sort-Object)
        ($marked -join ',') | Should -Be ($served -join ',')
    }

    It 'every SpaarkeMaster ribbon carries what the config says (hides, launcher buttons, the home-grid New)' {
        $entities = Join-Path $repoRoot 'src/dataverse/solutions/SpaarkeMaster/Entities'
        foreach ($e in $cfg.tables) {
            $dir = Get-ChildItem $entities -Directory | Where-Object { $_.Name.ToLower() -eq $e.table } | Select-Object -First 1
            if ($e.live -eq $false) {
                $dir | Should -BeNullOrEmpty -Because "$($e.table) is in SpaarkeMaster now: remove its live flag"
                continue
            }
            $dir | Should -Not -BeNullOrEmpty -Because "$($e.table) has a SpaarkeMaster entity folder"
            [xml]$x = Get-Content -Raw (Join-Path $dir.FullName 'RibbonDiff.xml')
            $hides = @($x.SelectNodes('//*[local-name()="HideCustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
            $ids = @($x.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') })
            foreach ($s in 'Form', 'HomepageGrid', 'SubGrid') { $hides | Should -Contain "Mscrm.$s.$($e.table).Assign" }
            if ($e.nativeNew -eq 'redirected') {
                foreach ($loc in "Mscrm.HomepageGrid.$($e.table).NewRecord", "Mscrm.Form.$($e.table).NewRecord", "Mscrm.Form.$($e.table).SaveAndNew") { $hides | Should -Contain $loc }
                $ids | Should -Contain "sprk.NativeCreate.$($e.table).Form.New"
                if ($e.gridButtonId) { $ids | Should -Contain $e.gridButtonId }
            }
            foreach ($retiredId in @($e.mustBeAbsent)) { if ($retiredId) { $ids | Should -Not -Contain $retiredId -Because "$retiredId is retired (task 066)" } }
            if ($e.nativeNew -eq 'kept' -and $e.homeGridNew -eq 'hidden') { $hides | Should -Contain "Mscrm.HomepageGrid.$($e.table).NewRecord" }
            if ($e.nativeNew -eq 'kept' -and -not $e.homeGridNew) { @($hides | Where-Object { $_ -match '^Mscrm.(Form|HomepageGrid)..*.(NewRecord|SaveAndNew)$' }).Count | Should -Be 0 }   # the analysis ribbon already hides its SUBGRID New (AnalysisRibbons)
        }
    }

    It 'every SpaarkeMaster secure-child rule passes its own table (the shipped defect: seven tables passed none)' {
        $entities = Join-Path $repoRoot 'src/dataverse/solutions/SpaarkeMaster/Entities'
        $missing = @()
        foreach ($e in @($cfg.tables | Where-Object { $_.subgridRule -eq $true })) {
            $dir = Get-ChildItem $entities -Directory | Where-Object { $_.Name.ToLower() -eq $e.table } | Select-Object -First 1
            [xml]$x = Get-Content -Raw (Join-Path $dir.FullName 'RibbonDiff.xml')
            foreach ($rule in 'NativeNewAllowed', 'NewAvailable') {
                $node = $x.SelectSingleNode("//*[local-name()='EnableRule' and @Id='sprk.SecureChild.$($e.table).$rule.EnableRule' and *]")
                $carries = $node -and $node.SelectSingleNode(".//*[local-name()='StringParameter' and @Value='$($e.table)']")
                if (-not $carries) { $missing += "$($e.table).$rule" }
            }
        }
        $missing | Should -BeNullOrEmpty
    }
}

Describe 'Merge-NativeCreateRibbon' {
    BeforeEach {
        $script:seed = Join-Path $TestDrive 'RibbonDiff.xml'
        @'
<?xml version="1.0" encoding="utf-8"?>
<RibbonDiffXml>
  <CustomActions />
  <Templates><RibbonTemplates Id="Mscrm.Templates"></RibbonTemplates></Templates>
  <CommandDefinitions>
    <CommandDefinition Id="sprk.Existing.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>
  </CommandDefinitions>
  <RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions>
  <LocLabels />
</RibbonDiffXml>
'@ | Set-Content -LiteralPath $seed -Encoding utf8
    }

    It 'hides the three Assign buttons, redirects New, keeps the existing command' {
        & $merge -RibbonDiff $seed -Entity sprk_todo -Out $seed | Out-Null
        [xml]$x = Get-Content -Raw $seed
        $hides = @($x.SelectNodes('//*[local-name()="HideCustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
        foreach ($loc in 'Mscrm.Form.sprk_todo.Assign', 'Mscrm.HomepageGrid.sprk_todo.Assign', 'Mscrm.SubGrid.sprk_todo.Assign',
            'Mscrm.HomepageGrid.sprk_todo.NewRecord', 'Mscrm.Form.sprk_todo.NewRecord', 'Mscrm.Form.sprk_todo.SaveAndNew') {
            $hides | Should -Contain $loc
        }
        $x.SelectSingleNode('//*[@Id="sprk.Existing.Command"]') | Should -Not -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.NativeCreate.sprk_todo.New.Command"]') | Should -Not -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.CreatePrivilege.sprk_todo.DisplayRule"]') | Should -Not -BeNullOrEmpty
    }

    It 'is idempotent' {
        & $merge -RibbonDiff $seed -Entity sprk_communication -Out $seed | Out-Null
        $first = (Get-FileHash $seed).Hash
        & $merge -RibbonDiff $seed -Entity sprk_communication -Out $seed | Out-Null
        (Get-FileHash $seed).Hash | Should -Be $first
    }

    It 'hides Assign but leaves the platform New alone on a kept table (must not fire)' {
        & $merge -RibbonDiff $seed -Entity sprk_servicerequest -Out $seed | Out-Null
        [xml]$x = Get-Content -Raw $seed
        $hides = @($x.SelectNodes('//*[local-name()="HideCustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
        $hides | Should -Contain 'Mscrm.Form.sprk_servicerequest.Assign'
        @($hides | Where-Object { $_ -like '*NewRecord*' -or $_ -like '*SaveAndNew*' }).Count | Should -Be 0
        $x.SelectSingleNode('//*[starts-with(@Id,"sprk.NativeCreate.")]') | Should -BeNullOrEmpty
    }

    It 'hides ONLY the home-grid New on a kept table that says homeGridNew = hidden, with no replacement (owner OQ-1)' {
        & $merge -RibbonDiff $seed -Entity sprk_budget -Out $seed | Out-Null
        [xml]$x = Get-Content -Raw $seed
        $hides = @($x.SelectNodes('//*[local-name()="HideCustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
        $hides | Should -Contain 'Mscrm.HomepageGrid.sprk_budget.NewRecord'
        @($hides | Where-Object { $_ -like 'Mscrm.Form.*New*' -or $_ -like 'Mscrm.Form.*SaveAndNew' -or $_ -like 'Mscrm.SubGrid.*New*' }).Count | Should -Be 0
        $x.SelectSingleNode('//*[starts-with(@Id,"sprk.NativeCreate.")]') | Should -BeNullOrEmpty
    }

    It 'gives the report card its form button and no home-grid button' {
        & $merge -RibbonDiff $seed -Entity sprk_reportcard -Out $seed | Out-Null
        [xml]$x = Get-Content -Raw $seed
        $x.SelectSingleNode('//*[@Id="sprk.NativeCreate.sprk_reportcard.Form.New"]') | Should -Not -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.NativeCreate.sprk_reportcard.Grid.New"]') | Should -BeNullOrEmpty
        $hides = @($x.SelectNodes('//*[local-name()="HideCustomAction"]') | ForEach-Object { $_.GetAttribute('Location') })
        $hides | Should -Contain 'Mscrm.HomepageGrid.sprk_reportcard.NewRecord'
        $x.SelectSingleNode('//*[local-name()="JavaScriptFunction" and @FunctionName="Spaarke.Commands.Wizards.openCreateReportCardFromForm"]') | Should -Not -BeNullOrEmpty
    }

    It 'writes -Out only after its checks, through a temporary file that does not linger (K1)' {
        # The earlier script wrote -Out first and checked afterwards, so a failed check left a checked-nothing file in place.
        $text = Get-Content -Raw $merge
        $save = $text.IndexOf('$ribbon.Save($writer)')
        $firstThrow = $text.IndexOf('throw "The merge dropped')
        $move = $text.IndexOf('Move-Item -LiteralPath $temp -Destination $Out')
        $save | Should -BeGreaterThan 0
        $firstThrow | Should -BeGreaterThan $save
        $move | Should -BeGreaterThan $firstThrow
        $text | Should -Not -Match 'XmlWriter\]::Create\(\$Out'
        & $merge -RibbonDiff $seed -Entity sprk_todo -Out $seed | Out-Null
        @(Get-ChildItem (Split-Path $seed) -Filter '*.tmp').Count | Should -Be 0
    }

    It 'MUST FIRE (task 066): removes a retired button, its command and its labels from a fresh export and keeps every other command' {
        @'
<?xml version="1.0" encoding="utf-8"?>
<RibbonDiffXml>
  <CustomActions>
    <CustomAction Id="sprk.matter.subgrid.kpi.AddKpiButton.CustomAction" Location="Mscrm.SubGrid.sprk_kpiassessment.MainTab.Management.Controls._children" Sequence="10">
      <CommandUIDefinition><Button Id="sprk.matter.subgrid.kpi.AddKpiButton" Command="sprk.matter.subgrid.kpi.AddKpiButton.Command" LabelText="$LocLabels:sprk.matter.subgrid.kpi.AddKpiButton.LabelText" TemplateAlias="o1" /></CommandUIDefinition>
    </CustomAction>
  </CustomActions>
  <Templates><RibbonTemplates Id="Mscrm.Templates"></RibbonTemplates></Templates>
  <CommandDefinitions>
    <CommandDefinition Id="sprk.Existing.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>
    <CommandDefinition Id="sprk.matter.subgrid.kpi.AddKpiButton.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>
  </CommandDefinitions>
  <RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions>
  <LocLabels>
    <LocLabel Id="sprk.matter.subgrid.kpi.AddKpiButton.LabelText"><Titles><Title description="+ Add KPI" languagecode="1033" /></Titles></LocLabel>
    <LocLabel Id="sprk.Existing.LabelText"><Titles><Title description="Keep" languagecode="1033" /></Titles></LocLabel>
  </LocLabels>
</RibbonDiffXml>
'@ | Set-Content -LiteralPath $seed -Encoding utf8
        & $merge -RibbonDiff $seed -Entity sprk_kpiassessment -Out $seed | Out-Null
        [xml]$x = Get-Content -Raw $seed
        $x.SelectSingleNode('//*[@Id="sprk.matter.subgrid.kpi.AddKpiButton"]') | Should -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.matter.subgrid.kpi.AddKpiButton.CustomAction"]') | Should -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.matter.subgrid.kpi.AddKpiButton.Command"]') | Should -BeNullOrEmpty
        $x.SelectSingleNode('//*[starts-with(@Id,"sprk.matter.subgrid.kpi.AddKpiButton")]') | Should -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.Existing.Command"]') | Should -Not -BeNullOrEmpty
        $x.SelectSingleNode('//*[@Id="sprk.Existing.LabelText"]') | Should -Not -BeNullOrEmpty
        # Idempotent: a second run changes nothing.
        $first = (Get-FileHash $seed).Hash
        & $merge -RibbonDiff $seed -Entity sprk_kpiassessment -Out $seed | Out-Null
        (Get-FileHash $seed).Hash | Should -Be $first
    }

    It 'MUST NOT FIRE (task 066): leaves the KPI-named nodes of a table that does not retire them untouched' {
        @'
<?xml version="1.0" encoding="utf-8"?>
<RibbonDiffXml>
  <CustomActions />
  <Templates><RibbonTemplates Id="Mscrm.Templates"></RibbonTemplates></Templates>
  <CommandDefinitions>
    <CommandDefinition Id="sprk.matter.subgrid.kpi.AddKpiButton.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition>
  </CommandDefinitions>
  <RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions>
  <LocLabels />
</RibbonDiffXml>
'@ | Set-Content -LiteralPath $seed -Encoding utf8
        & $merge -RibbonDiff $seed -Entity sprk_todo -Out $seed | Out-Null
        [xml]$x = Get-Content -Raw $seed
        $x.SelectSingleNode('//*[@Id="sprk.matter.subgrid.kpi.AddKpiButton.Command"]') | Should -Not -BeNullOrEmpty
    }

    It 'MUST NOT FIRE (#3643): every redirected table gets "New {label}" with no "+", the + icon, the form button at Sequence 18 in MainTab.ModernClient and the grid button at 5 in MainTab.Management' {
        foreach ($e in @($cfg.tables | Where-Object { $_.nativeNew -eq 'redirected' })) {
            $t = $e.table
            $out = Join-Path $TestDrive "gen-$t.xml"
            Copy-Item $seed $out
            & $merge -RibbonDiff $out -Entity $t -Out $out | Out-Null
            [xml]$x = Get-Content -Raw $out
            $buttons = @($x.SelectNodes("//*[local-name()='Button' and starts-with(@Id,'sprk.NativeCreate.$t.')]"))
            $expectedIds = @("sprk.NativeCreate.$t.Form.New") + @($(if ($e.gridButton -eq 'add') { "sprk.NativeCreate.$t.Grid.New" }))
            @($buttons | ForEach-Object { $_.GetAttribute('Id') } | Sort-Object) | Should -Be @($expectedIds | Sort-Object) -Because $t
            foreach ($b in $buttons) {
                $b.GetAttribute('ModernImage') | Should -Be 'Add'
                $ca = $b.ParentNode.ParentNode
                if ($b.GetAttribute('Id') -like '*.Form.New') {
                    $ca.GetAttribute('Location') | Should -Be "Mscrm.Form.$t.MainTab.ModernClient.Controls._children"
                    $ca.GetAttribute('Sequence') | Should -Be '18'
                    $b.GetAttribute('Sequence') | Should -Be '18'
                }
                else {
                    $ca.GetAttribute('Location') | Should -Be "Mscrm.HomepageGrid.$t.MainTab.Management.Controls._children"
                    $ca.GetAttribute('Sequence') | Should -Be '5'
                    $b.GetAttribute('Sequence') | Should -Be '5'
                }
            }
            foreach ($key in 'Alt', 'LabelText', 'ToolTipTitle') {
                $x.SelectSingleNode("//*[@Id='sprk.NativeCreate.$t.New.$key']//*[local-name()='Title']").GetAttribute('description') | Should -BeExactly "New $($e.label)"
            }
        }
        # No "+New" in the generator or in the config text.
        (Get-Content -Raw $merge) | Should -Not -Match '\+New'
        (Get-Content -Raw $configPath) | Should -Not -Match '\+New'
    }

    It 'MUST NOT FIRE (#3643): -Verify passes the generator output of every redirected table' {
        $c = New-ClosedCapture
        foreach ($e in @($cfg.tables | Where-Object { $_.nativeNew -eq 'redirected' })) {
            $c.tables[$e.table].placement = Get-GeneratedPlacement $merge $e $seed
        }
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'PASS \(29 tables\)'
    }

    It 'NEGATIVE CONTROL (#3643): -Verify FAILS the output of the earlier generator (label "+New", MainTab.Actions at Sequence 1) and names every redirected table' {
        $earlier = New-EarlierGenerator -Label -Position
        $c = New-ClosedCapture
        $redirected = @($cfg.tables | Where-Object { $_.nativeNew -eq 'redirected' })
        foreach ($e in $redirected) { $c.tables[$e.table].placement = Get-GeneratedPlacement $earlier $e $seed }
        # The earlier output really is the old one (so the failure below is the judge firing, not a mistaken fixture).
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].label | Should -Be '+New To Do'
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].group | Should -Be 'Mscrm.Form.sprk_todo.MainTab.Actions'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        foreach ($e in $redirected) {
            $r.Out | Should -Match "(FAIL) $($e.table): .*sprk.NativeCreate.$($e.table).Form.New LabelText is '\+New $([regex]::Escape($e.label))'"
            $r.Out | Should -Match "$($e.table): .*sprk.NativeCreate.$($e.table).Form.New is in group 'Mscrm.Form.$($e.table).MainTab.Actions'"
        }
        $r.Out | Should -Match "NOT MET - $($redirected.Count) of 29 table\(s\)"
    }

    It 'NEGATIVE CONTROL (2026-12-06): -Verify FAILS the output of the generator before the owner decision (form New in MainTab.Save at Sequence 11) and names every redirected table' {
        $earlier = New-EarlierGenerator -SavePosition
        $c = New-ClosedCapture
        $redirected = @($cfg.tables | Where-Object { $_.nativeNew -eq 'redirected' })
        foreach ($e in $redirected) { $c.tables[$e.table].placement = Get-GeneratedPlacement $earlier $e $seed }
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].group | Should -Be 'Mscrm.Form.sprk_todo.MainTab.Save'
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].sequence | Should -Be '11'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        foreach ($e in $redirected) {
            $r.Out | Should -Match "FAIL $($e.table): .*sprk.NativeCreate.$($e.table).Form.New is in group 'Mscrm.Form.$($e.table).MainTab.Save' \(expected Mscrm.Form.$($e.table).MainTab.ModernClient: directly after Refresh\)"
        }
        $r.Out | Should -Match "NOT MET - $($redirected.Count) of 29 table\(s\)"
    }

    It 'NEGATIVE CONTROL (#3643): the label alone, and the position alone, are each enough to fail -Verify' {
        $e = $cfg.tables | Where-Object { $_.table -eq 'sprk_todo' }
        $labelOnly = New-EarlierGenerator -Label
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].placement = Get-GeneratedPlacement $labelOnly $e $seed
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_todo: .*LabelText is '\+New To Do'"
        $r.Out | Should -Not -Match 'is in group|is at Sequence'

        $positionOnly = New-EarlierGenerator -Position
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].placement = Get-GeneratedPlacement $positionOnly $e $seed
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_todo: .*Form.New is in group 'Mscrm.Form.sprk_todo.MainTab.Actions'"
        $r.Out | Should -Not -Match 'repeats the'
    }

    It 'NEGATIVE CONTROL: the earlier icon alone (CommandBarNewIcon, drawn as the fallback puzzle) is enough to fail -Verify' {
        $e = $cfg.tables | Where-Object { $_.table -eq 'sprk_todo' }
        $iconOnly = New-EarlierGenerator -Icon
        $c = New-ClosedCapture
        $c.tables['sprk_todo'].placement = Get-GeneratedPlacement $iconOnly $e $seed
        $c.tables['sprk_todo'].placement['sprk.NativeCreate.sprk_todo.Form.New'].icon | Should -Be 'CommandBarNewIcon'
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_todo: .*sprk.NativeCreate.sprk_todo.Form.New icon is 'CommandBarNewIcon'"
        $r.Out | Should -Match "sprk.NativeCreate.sprk_todo.Grid.New icon is 'CommandBarNewIcon'"
        $r.Out | Should -Not -Match 'repeats the|is in group|is at Sequence'
    }

    It 'MUST FIRE: a New button whose icon was not read fails (never a pass)' {
        $c = New-ClosedCapture
        $c.tables['sprk_matter'].placement['sprk.NativeCreate.sprk_matter.Form.New'].Remove('icon')
        $r = Invoke-Verify $c
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "FAIL sprk_matter: .*sprk.NativeCreate.sprk_matter.Form.New icon was not read \(expected 'Add'\)"
    }

    It 'rejects a table that is not in the config' {
        { & $merge -RibbonDiff $seed -Entity sprk_nothere -Out $seed } | Should -Throw
    }
}
