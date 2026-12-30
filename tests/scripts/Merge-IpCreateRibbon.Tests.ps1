# spaarke-ip-module-r1 task 042 (FR-25, DEF-19 #4021): Merge-IpCreateRibbon.ps1 routes the IP "New" to the wizard and hides the
# subgrid Add / Delete that would write an IP row outside the BFF. Pure file transformation, dry run by default.
#
# Task 054 adds the trademark class and design item tables to the hide list (their subgrids are on the trademark and design forms).
# The right's sub-lists offer no Add Existing: a right is filed under a family or a parent right only through Spaarke's own dialogs.
# Must-fire: the right and family New are hidden and replaced by a wizard button carrying the create privilege rule; a link,
# inventor and owner table loses Add New / Add Existing / New and every Delete; a second -Apply gives the same file (idempotent);
# an existing command survives.
# Must-not-fire: the dry run writes nothing; a table outside the config is refused; the hide tables get no replacement button.
# ADR-038 class: MAINTAIN (the table list and the Location ids are what the ribbon import depends on).

BeforeAll {
    $script:Merge = Join-Path $PSScriptRoot '../../infrastructure/dataverse/ribbon/IpRibbons/Merge-IpCreateRibbon.ps1'
    $script:Config = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../../infrastructure/dataverse/ribbon/IpRibbons/ip-create-surfaces.json') | ConvertFrom-Json
    $script:Fixture = @'
<RibbonDiffXml>
  <CustomActions>
    <CustomAction Id="existing.CustomAction" Location="Mscrm.Form.x.MainTab.Save.Controls._children" Sequence="40"><CommandUIDefinition><Button Id="existing.Button" Command="existing.Command" Sequence="40" /></CommandUIDefinition></CustomAction>
  </CustomActions>
  <Templates><RibbonTemplates Id="Mscrm.Templates" /></Templates>
  <CommandDefinitions><CommandDefinition Id="existing.Command"><EnableRules /><DisplayRules /><Actions /></CommandDefinition></CommandDefinitions>
  <RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions>
  <LocLabels />
</RibbonDiffXml>
'@
    function script:New-Ribbon { $p = Join-Path ([IO.Path]::GetTempPath()) "ipribbon-$([guid]::NewGuid().ToString('N')).xml"; Set-Content -LiteralPath $p -Value $script:Fixture -Encoding utf8; $p }
    function script:Merge([string] $path, [string] $entity, [switch] $apply) {
        if ($apply) { & pwsh -NoProfile -File $script:Merge -RibbonDiff $path -Entity $entity -Out $path -Apply | Out-Null } else { & pwsh -NoProfile -File $script:Merge -RibbonDiff $path -Entity $entity | Out-Null }
        if ($LASTEXITCODE -ne 0) { throw "merge failed for $entity" }
    }
    function script:Hides([string] $path) { @(([xml](Get-Content -Raw -LiteralPath $path)).SelectNodes("//*[local-name()='HideCustomAction']") | ForEach-Object { $_.GetAttribute('Location') }) }
}

Describe 'Merge-IpCreateRibbon.ps1' {
    It 'lists exactly the IP tables the task names' {
        ($script:Config.tables.table | Sort-Object) | Should -Be @('sprk_ipfamily', 'sprk_ipinventor', 'sprk_ipinventorlink', 'sprk_iprightlink', 'sprk_ipownership', 'sprk_ipright', 'sprk_iptrademarkclass', 'sprk_ipdesignitem', 'sprk_iprenewal' | Sort-Object)
    }

    It 'dry run writes nothing' {
        $p = New-Ribbon
        $before = Get-Content -Raw -LiteralPath $p
        Merge $p 'sprk_ipright'
        Get-Content -Raw -LiteralPath $p | Should -Be $before
        Remove-Item $p
    }

    It 'hides the platform New of the right on the grid, the form and the subgrid, and adds the wizard buttons with the create privilege rule' {
        $p = New-Ribbon
        Merge $p 'sprk_ipright' -apply
        $hides = Hides $p
        $hides | Should -Contain 'Mscrm.HomepageGrid.sprk_ipright.NewRecord'
        $hides | Should -Contain 'Mscrm.Form.sprk_ipright.NewRecord'
        $hides | Should -Contain 'Mscrm.Form.sprk_ipright.SaveAndNew'
        $hides | Should -Contain 'Mscrm.SubGrid.sprk_ipright.AddNewStandard'
        $doc = [xml](Get-Content -Raw -LiteralPath $p)
        foreach ($surface in 'Form', 'Grid', 'SubGrid') {
            $doc.SelectSingleNode("//*[local-name()='Button' and @Id='sprk.IpCreate.sprk_ipright.$surface.New']") | Should -Not -BeNullOrEmpty
            $cmd = $doc.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='sprk.IpCreate.sprk_ipright.$surface.New.Command']")
            $cmd.SelectSingleNode(".//*[local-name()='DisplayRule']").GetAttribute('Id') | Should -Be 'sprk.CreatePrivilege.sprk_ipright.DisplayRule'
        }
        $doc.SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='sprk.IpCreate.sprk_ipright.SubGrid.New.Command']//*[local-name()='JavaScriptFunction']").GetAttribute('FunctionName') | Should -Be 'Spaarke.Commands.Wizards.openCreateIpRightFromForm'
        Remove-Item $p
    }

    It 'hides the platform Add Existing on the sub-lists of the right' {
        $p = New-Ribbon
        Merge $p 'sprk_ipright' -apply
        (Hides $p) | Should -Contain 'Mscrm.SubGrid.sprk_ipright.AddExistingStandard'
        Remove-Item $p
    }

    It 'the SpaarkeMaster ribbon of the right carries exactly the hides the script writes' {
        $p = New-Ribbon
        Merge $p 'sprk_ipright' -apply
        $source = Join-Path $PSScriptRoot '../../src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ipright/RibbonDiff.xml'
        (Hides $source | Sort-Object) | Should -Be (Hides $p | Sort-Object)
        (Hides $source) | Should -Contain 'Mscrm.SubGrid.sprk_ipright.AddExistingStandard'
        Remove-Item $p
    }

    It 'hides no Add Existing of a table that does not ask for it' {
        $p = New-Ribbon
        Merge $p 'sprk_ipfamily' -apply
        (Hides $p) | Should -Not -Contain 'Mscrm.SubGrid.sprk_ipfamily.AddExistingStandard'
        Remove-Item $p
    }

    It 'keeps an existing command and is idempotent' {
        $p = New-Ribbon
        Merge $p 'sprk_ipright' -apply
        $once = Get-Content -Raw -LiteralPath $p
        Merge $p 'sprk_ipright' -apply
        Get-Content -Raw -LiteralPath $p | Should -Be $once
        ([xml]$once).SelectSingleNode("//*[local-name()='CommandDefinition' and @Id='existing.Command']") | Should -Not -BeNullOrEmpty
        Remove-Item $p
    }

    It 'a family New opens the wizard too (a family is created with its first right)' {
        $p = New-Ribbon
        Merge $p 'sprk_ipfamily' -apply
        (Hides $p) | Should -Contain 'Mscrm.HomepageGrid.sprk_ipfamily.NewRecord'
        ([xml](Get-Content -Raw -LiteralPath $p)).SelectSingleNode("//*[local-name()='Button' and @Id='sprk.IpCreate.sprk_ipfamily.Grid.New']") | Should -Not -BeNullOrEmpty
        Remove-Item $p
    }

    It 'hides subgrid Add, the New of the list page and the form and every Delete of a link, inventor, inventor link, owner, trademark class, design item or renewal table, with no replacement button' -ForEach @('sprk_iprightlink', 'sprk_ipinventorlink', 'sprk_ipinventor', 'sprk_ipownership', 'sprk_iptrademarkclass', 'sprk_ipdesignitem', 'sprk_iprenewal') {
        $p = New-Ribbon
        Merge $p $_ -apply
        $hides = Hides $p
        foreach ($loc in "Mscrm.SubGrid.$_.AddNewStandard", "Mscrm.SubGrid.$_.AddExistingStandard", "Mscrm.SubGrid.$_.NewRecord", "Mscrm.HomepageGrid.$_.NewRecord", "Mscrm.Form.$_.NewRecord", "Mscrm.Form.$_.SaveAndNew", "Mscrm.Form.$_.Delete", "Mscrm.HomepageGrid.$_.DeleteMenu", "Mscrm.SubGrid.$_.Delete", "Mscrm.SubGrid.$_.BulkDelete") { $hides | Should -Contain $loc }
        ([xml](Get-Content -Raw -LiteralPath $p)).SelectNodes("//*[local-name()='Button' and starts-with(@Id,'sprk.IpCreate.')]").Count | Should -Be 0
        Remove-Item $p
    }

    It 'the SpaarkeMaster ribbon of every hide table carries exactly the hides the script writes' -ForEach @('sprk_iprightlink', 'sprk_ipinventorlink', 'sprk_ipinventor', 'sprk_ipownership', 'sprk_iptrademarkclass', 'sprk_ipdesignitem', 'sprk_iprenewal') {
        $p = New-Ribbon
        Merge $p $_ -apply
        $source = Join-Path $PSScriptRoot "../../src/dataverse/solutions/SpaarkeMaster/Entities/$_/RibbonDiff.xml"
        (Hides $source | Sort-Object) | Should -Be (Hides $p | Sort-Object)
        Remove-Item $p
    }

    It 'refuses a table outside the config' {
        $p = New-Ribbon
        { Merge $p 'sprk_matter' } | Should -Throw
        Remove-Item $p
    }
}
