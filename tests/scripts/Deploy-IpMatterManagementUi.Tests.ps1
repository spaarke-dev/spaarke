# spaarke-ip-module-r1 task 054 (FR-24): Deploy-IpMatterManagementUi.ps1 builds the trademark and design sections of the IP Right
# form, the class / design item / designation subgrid views and the site map checks. The script talks to Dataverse at top level, so
# this test loads only its pure parts (the spec variables and functions) from the script's syntax tree and runs them on fixtures.
#
# Must-fire: the right form carries the trademark facts, classes, design items and designations sections, each subgrid on its
# relationship, target table and view; a site map the app designer re-saved (extra areas, extra sub areas, other attribute order)
# still passes the structural check; a missing area, a missing sub area and a sub area on the wrong view are each reported and
# repaired without touching what the designer added; the vocabulary check reports a patent section on a trademark type.
# Must-not-fire: the merge never changes an area it does not own; the form has no patent-only section name inside a trademark or
# design subgrid section; no subgrid asks for quick create; the live filing-type seed has no vocabulary problem.
# ADR-038 class: MAINTAIN (the section vocabulary and the site map check are what -Verify relies on).

BeforeAll {
    $script:Deploy = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Deploy-IpMatterManagementUi.ps1')).Path
    $script:SeedPath = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/seed-data/reference/sprk_ipfilingtype_ref.json')).Path
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:Deploy, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "parse errors in $($script:Deploy): $($errors[0].Message)" }

    # Top-level assignments of the spec (no Dataverse call) and the pure functions.
    $wantVars = 'Right', 'Family', 'Class', 'DesignItem', 'ClassId', 'AttrTypeToClass', 'IpType', 'RightCols', 'PerTypeCols', 'FamilyCols', 'Views', 'ViewPk', 'ViewJump',
        'ViewTables', 'RightSections', 'PatentOnlySections', 'MarkDesignOnlySections', 'RightHeader', 'FamilySections', 'FamilyHeader', 'Areas', 'AppTables',
        'WebResourceName', 'SiteMapClient'
    $wantFns = 'New-StableGuid', 'Esc', 'Get-ViewId', 'New-CellXml', 'New-GridCellXml', 'New-FormXml', 'New-ViewXml', 'New-SubAreaXml', 'New-AreaXml',
        'Test-SubAreaMatches', 'Test-IpAreas', 'Get-MergedSiteMap', 'Get-VocabularyProblems'
    $script:ScriptFile = Join-Path $PSScriptRoot '../../src/client/webresources/js/sprk_ipright_form.js'
    foreach ($a in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        $name = $a.Left.VariablePath.UserPath -replace '^script:', ''
        if ($wantVars -contains $name) { . ([scriptblock]::Create('$script:' + $name + ' = ' + $a.Right.Extent.Text)) }
    }
    foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        # The whole definition (some functions declare their parameters in the signature, outside the body).
        if ($wantFns -contains $f.Name) { . ([scriptblock]::Create(($f.Extent.Text -replace '^function\s+', 'function script:'))) }
    }
    # The two library lists the form reads (the script reads them with Get-LibraryList; same text here).
    $script:RightReadOnly = @('sprk_iptype', 'sprk_markform', 'sprk_kindofmark', 'sprk_register', 'sprk_familyid')

    function script:Cols([string[]]$Names) { $m = @{}; foreach ($n in $Names) { $m[$n] = @{ Type = 'String'; Label = $n; ValidForForm = $true } }; return $m }
    $allFields = @($script:RightSections | ForEach-Object { $_.Fields }) + 'sprk_name'
    $script:FormCols = Cols $allFields
    $script:Built = New-FormXml -FormKey 'form/right' -Sections $script:RightSections -Header $script:RightHeader -Cols $script:FormCols -ReadOnly $script:RightReadOnly -OnLoadFunction 'Spaarke.IpRight.onLoad'
    $script:Form = [xml]$script:Built.Xml
    $script:ViewIds = @{}
    foreach ($v in $script:Views) { $script:ViewIds[$v.Key] = Get-ViewId $v.Key }

    # A site map as the app designer leaves it: another attribute order, our areas, extra areas, extra sub areas inside our own area.
    function script:New-SiteMap([bool]$WithIp = $true, [scriptblock]$Mutate = $null) {
        $x = "<SiteMap><Area Id=`"area_mattermanagement`"><Titles><Title LCID=`"1033`" Title=`"Matter Management`" /></Titles><Group Id=`"g`"><SubArea Id=`"s1`" Entity=`"sprk_matter`" /></Group></Area>"
        if ($WithIp) { foreach ($a in $script:Areas) { $x += New-AreaXml -A $a -ViewIds $script:ViewIds } }
        $x += "<Area Id=`"NewArea_x`"><Group Id=`"gx`"><SubArea Id=`"sx`" Entity=`"sprk_container`" /></Group></Area></SiteMap>"
        return $x
    }
}

Describe 'IP Right form: trademark and design sections (task 054)' {
    It 'carries the trademark facts, classes, design items and designations sections after the patent ones' {
        $names = @($script:Form.SelectNodes('//section') | ForEach-Object { $_.GetAttribute('name') })
        foreach ($n in 'sec_trademarkfacts', 'sec_classes', 'sec_designitems', 'sec_designations') { $names | Should -Contain $n }
        $names.IndexOf('sec_trademarkfacts') | Should -BeGreaterThan $names.IndexOf('sec_pctfacts')
    }

    It 'puts each subgrid on its relationship, target table and view' {
        $expect = @{
            subgrid_classes     = @('sprk_ipright_iptrademarkclass_right', 'sprk_iptrademarkclass', 'class-subgrid')
            subgrid_designitems = @('sprk_ipright_ipdesignitem_right', 'sprk_ipdesignitem', 'designitem-subgrid')
            subgrid_designations = @('sprk_ipright_parentright', 'sprk_ipright', 'designation-subgrid')
        }
        foreach ($id in $expect.Keys) {
            $c = $script:Form.SelectSingleNode("//control[@id='$id']")
            $c | Should -Not -BeNullOrEmpty
            $c.SelectSingleNode('parameters/RelationshipName').InnerText | Should -Be $expect[$id][0]
            $c.SelectSingleNode('parameters/TargetEntityType').InnerText | Should -Be $expect[$id][1]
            $c.SelectSingleNode('parameters/ViewId').InnerText | Should -Be ('{' + (Get-ViewId $expect[$id][2]).ToUpper() + '}')
            $c.SelectSingleNode('parameters/IsUserView').InnerText | Should -Be 'false'
        }
    }

    It 'keeps every control id on the form unique (a second subgrid on parentright must not reuse the first one''s id)' {
        $ids = @($script:Form.SelectNodes('//control') | ForEach-Object { $_.GetAttribute('id') })
        ($ids | Group-Object | Where-Object Count -gt 1) | Should -BeNullOrEmpty
    }

    It 'shows the mark columns disabled (the BFF owns them) and no subgrid section holds a field' {
        foreach ($c in 'sprk_markform', 'sprk_kindofmark', 'sprk_register') { $script:Form.SelectSingleNode("//control[@datafieldname='$c' and @id='$c']").GetAttribute('disabled') | Should -Be 'true' }
        foreach ($s in 'sec_classes', 'sec_designitems', 'sec_designations') {
            $script:Form.SelectNodes("//section[@name='$s']//control[@datafieldname]").Count | Should -Be 0
            $script:Form.SelectNodes("//section[@name='$s']//control[@indicationOfSubgrid='true']").Count | Should -Be 1
        }
    }

    It 'asks for no quick create or editable grid on any subgrid (read-only grids)' {
        foreach ($c in $script:Form.SelectNodes('//control[@indicationOfSubgrid="true"]')) {
            $c.OuterXml | Should -Not -Match '(?i)quickcreate|editable'
            $c.SelectSingleNode('parameters/EnableQuickFind').InnerText | Should -Be 'false'
        }
    }

    It 'registers every subgrid view the form names, on the table the subgrid targets' {
        foreach ($g in @($script:RightSections | ForEach-Object { $_.Grids } | Where-Object { $_ })) {
            $v = $script:Views | Where-Object { $_.Key -eq $g.View }
            $v | Should -Not -BeNullOrEmpty
            $v.Table | Should -Be $g.Target
        }
    }

    It 'every section name is sec_ plus lowercase letters, so the form script can switch it' {
        foreach ($s in $script:RightSections) { $s.Name | Should -Match '^sec_[a-z0-9]+$' }
    }
}

Describe 'Class, design item and designation views' {
    BeforeAll {
        $script:ColMaps = @{
            sprk_iptrademarkclass = (Cols @('sprk_niceclass', 'sprk_name', 'sprk_niceedition', 'sprk_filingbasis', 'sprk_status', 'sprk_firstusedate', 'sprk_firstuseincommercedate'))
            sprk_ipdesignitem     = (Cols @('sprk_itemnumber', 'sprk_name', 'sprk_designnumber', 'sprk_locarnoclass', 'sprk_productindication', 'sprk_status'))
            sprk_ipright          = (Cols @('sprk_name', 'sprk_referencenumber', 'sprk_officeid', 'sprk_filingtypeid', 'sprk_stageid', 'sprk_lifecycle', 'sprk_designationdate', 'sprk_registrationdate', 'sprk_nextrenewaldate', 'sprk_iptype'))
        }
        $script:Codes = @{ sprk_iptrademarkclass = 10001; sprk_ipdesignitem = 10002; sprk_ipright = 10003 }
    }

    It 'the class view shows the Nice class with its filing basis and status, sorted by class, and filters only on state' {
        $v = $script:Views | Where-Object Key -eq 'class-subgrid'
        $x = New-ViewXml -V $v -ObjectCodes $script:Codes -ColMaps $script:ColMaps
        $x.Fetch | Should -Match '<attribute name="sprk_filingbasis" />'
        $x.Fetch | Should -Match '<order attribute="sprk_niceclass" descending="false" />'
        $x.Fetch | Should -Match '<condition attribute="statecode" operator="eq" value="0" />'
        $x.Fetch | Should -Not -Match 'sprk_iptype'
        $x.Layout | Should -Match 'cell name="sprk_filingbasis"'
    }

    It 'the design item view shows number, Locarno class and status' {
        $v = $script:Views | Where-Object Key -eq 'designitem-subgrid'
        $x = New-ViewXml -V $v -ObjectCodes $script:Codes -ColMaps $script:ColMaps
        foreach ($c in 'sprk_itemnumber', 'sprk_designnumber', 'sprk_locarnoclass', 'sprk_status') { $x.Layout | Should -Match "cell name=`"$c`"" }
    }

    It 'the designation view is a view of rights with the designation date, not filtered to a type' {
        $v = $script:Views | Where-Object Key -eq 'designation-subgrid'
        $v.Table | Should -Be 'sprk_ipright'
        $x = New-ViewXml -V $v -ObjectCodes $script:Codes -ColMaps $script:ColMaps
        $x.Layout | Should -Match 'cell name="sprk_designationdate"'
        $x.Fetch | Should -Not -Match 'sprk_iptype" operator'
    }

    It 'the class and design item tables are published and added to the app with the rest' {
        $script:ViewTables | Should -Contain 'sprk_iptrademarkclass'
        $script:ViewTables | Should -Contain 'sprk_ipdesignitem'
        $script:AppTables | Should -Contain 'sprk_iptrademarkclass'
        $script:AppTables | Should -Contain 'sprk_ipdesignitem'
    }
}

Describe 'Site map check and merge' {
    It 'passes a site map with the four IP areas, extra areas and extra sub areas of the designer' {
        $xml = New-SiteMap
        $xml = $xml.Replace('</Group></Area><Area Id="NewArea_x">', '<SubArea Id="designer_added" Entity="sprk_container" /></Group></Area><Area Id="NewArea_x">')
        $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml($xml)
        @(Test-IpAreas -Doc $doc -Specs $script:Areas -ViewIds $script:ViewIds).Count | Should -Be 0
    }

    It 'passes after the designer reorders the attributes and renames a title (only table and view matter)' {
        $xml = New-SiteMap
        $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml($xml)
        $sub = $doc.SelectSingleNode("//SubArea[@Id='area_ip_trademarks_2']")
        $url = $sub.GetAttribute('Url'); $sub.RemoveAttribute('Url'); $sub.SetAttribute('Url', $url.ToLower().Replace('viewid', 'viewid'))
        $sub.SelectSingleNode('Titles/Title').SetAttribute('Title', 'Marks')
        @(Test-IpAreas -Doc $doc -Specs $script:Areas -ViewIds $script:ViewIds).Count | Should -Be 0
    }

    It 'names a missing area, a missing sub area and a sub area on the wrong view' {
        $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml((New-SiteMap))
        [void]$doc.DocumentElement.RemoveChild($doc.SelectSingleNode("//Area[@Id='area_ip_designs']"))
        $sub = $doc.SelectSingleNode("//SubArea[@Id='area_ip_all_3']"); [void]$sub.ParentNode.RemoveChild($sub)
        $wrong = $doc.SelectSingleNode("//SubArea[@Id='area_ip_trademarks_2']"); $wrong.SetAttribute('Url', $wrong.GetAttribute('Url').Replace('viewid=', 'viewid={00000000-0000-0000-0000-000000000000}&x='))
        $p = @(Test-IpAreas -Doc $doc -Specs $script:Areas -ViewIds $script:ViewIds)
        ($p -join '|') | Should -Match 'area_ip_designs'
        ($p -join '|') | Should -Match 'area_ip_all_3'
        ($p -join '|') | Should -Match 'area_ip_trademarks_2'
    }

    It 'does not change a site map that already passes (nothing to write after a designer re-save)' {
        $xml = New-SiteMap
        Get-MergedSiteMap -CurrentXml $xml -ViewIds $script:ViewIds -Specs $script:Areas | Should -Be $xml
    }

    It 'inserts the four areas after the main area when they are missing, and leaves the other areas as they are' {
        $xml = New-SiteMap -WithIp $false
        $merged = Get-MergedSiteMap -CurrentXml $xml -ViewIds $script:ViewIds -Specs $script:Areas
        $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml($merged)
        @(Test-IpAreas -Doc $doc -Specs $script:Areas -ViewIds $script:ViewIds).Count | Should -Be 0
        @($doc.DocumentElement.SelectNodes('Area') | ForEach-Object { $_.GetAttribute('Id') })[0..1] | Should -Be @('area_mattermanagement', 'area_ip_patents')
        $doc.SelectSingleNode("//Area[@Id='NewArea_x']").OuterXml | Should -Be '<Area Id="NewArea_x"><Group Id="gx"><SubArea Id="sx" Entity="sprk_container" /></Group></Area>'
    }

    It 'repairs a missing or wrong sub area in place and keeps the sub area the designer added next to it' {
        $xml = New-SiteMap
        $xml = $xml.Replace('</Group></Area><Area Id="NewArea_x">', '<SubArea Id="designer_added" Entity="sprk_container" /></Group></Area><Area Id="NewArea_x">')
        $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml($xml)
        $gone = $doc.SelectSingleNode("//SubArea[@Id='area_ip_all_3']"); [void]$gone.ParentNode.RemoveChild($gone)
        $wrong = $doc.SelectSingleNode("//SubArea[@Id='area_ip_trademarks_2']"); $wrong.SetAttribute('Url', '/main.aspx?pagetype=entitylist&etn=sprk_ipright&viewid={00000000-0000-0000-0000-000000000000}')
        $merged = Get-MergedSiteMap -CurrentXml $doc.OuterXml -ViewIds $script:ViewIds -Specs $script:Areas
        $out = New-Object System.Xml.XmlDocument; $out.LoadXml($merged)
        @(Test-IpAreas -Doc $out -Specs $script:Areas -ViewIds $script:ViewIds).Count | Should -Be 0
        $out.SelectSingleNode("//SubArea[@Id='designer_added']") | Should -Not -BeNullOrEmpty
        @($out.SelectNodes("//SubArea[@Id='area_ip_trademarks_2']")).Count | Should -Be 1
    }

    It 'refuses to guess when the main area is gone' {
        { Get-MergedSiteMap -CurrentXml '<SiteMap><Area Id="other" /></SiteMap>' -ViewIds $script:ViewIds -Specs $script:Areas } | Should -Throw '*area_mattermanagement*'
    }

    It 'the Trademarks area lists trademark rights and the Designs area designs, by their own view' {
        $tm = $script:Areas | Where-Object Id -eq 'area_ip_trademarks'
        $ds = $script:Areas | Where-Object Id -eq 'area_ip_designs'
        ($script:Views | Where-Object Key -eq ($tm.Items | Where-Object Table -eq 'sprk_ipright').View).Type | Should -Be $script:IpType.Trademark
        ($script:Views | Where-Object Key -eq ($ds.Items | Where-Object Table -eq 'sprk_ipright').View).Type | Should -Be $script:IpType.Design
    }
}

Describe 'Section vocabulary check' {
    It 'finds no problem in the filing-type seed: no patent section on a trademark or design type and the reverse' {
        $seed = Get-Content -Raw -LiteralPath $script:SeedPath | ConvertFrom-Json
        $rows = @($seed.PSObject.Properties | ForEach-Object { $_.Value } | Where-Object { $_.sprk_code })
        if ($rows.Count -lt 40) { $rows = @($seed.rows) }
        $rows.Count | Should -BeGreaterThan 40
        $keys = @($script:RightSections | ForEach-Object { $_.Name -replace '^sec_', '' })
        $r = Get-VocabularyProblems -Rows $rows -FormKeys $keys
        $r.Problems | Should -BeNullOrEmpty
        $r.Reserved | Should -Be @('designfacts')
    }

    It 'reports a trademark type that lists a patent section, a patent type that lists a classes section, and a form section no row lists' {
        $rows = @(
            [pscustomobject]@{ sprk_code = 'X-TM'; sprk_iptype = 659490003; sprk_formsections = 'Core,TrademarkFacts,PatentFacts' }
            [pscustomobject]@{ sprk_code = 'X-PAT'; sprk_iptype = 659490000; sprk_formsections = 'Core,PatentFacts,Classes' }
        )
        $r = Get-VocabularyProblems -Rows $rows -FormKeys @('core', 'patentfacts', 'trademarkfacts', 'madeup')
        ($r.Problems -join '|') | Should -Match 'X-TM lists patentfacts'
        ($r.Problems -join '|') | Should -Match 'X-PAT lists classes'
        ($r.Problems -join '|') | Should -Match 'sec_madeup'
        $r.Reserved | Should -Be @('classes')
    }
}
