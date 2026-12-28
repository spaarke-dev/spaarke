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
    $wantVars = 'Right', 'Family', 'Class', 'DesignItem', 'Renewal', 'RenewalSections', 'RenewalHeader', 'ClassId', 'AttrTypeToClass', 'IpType', 'RightCols', 'PerTypeCols', 'FamilyCols', 'Views', 'ViewPk', 'ViewJump',
        'ViewTables', 'RightSections', 'PatentOnlySections', 'MarkDesignOnlySections', 'RightHeader', 'FamilySections', 'FamilyHeader', 'Areas', 'AppTables',
        'WebResourceName', 'RenewalLibraries', 'SiteMapClient'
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

# ---- Task 060 (FR-21): the renewal pieces -------------------------------------------------------------------------------------------
# Must-fire: the right form's Dates section carries a Renewals subgrid on its relationship, target and view; the IP Renewal form builds the
# renewal sections with the engine-written columns disabled (the exact RENEWAL_READ_ONLY list of the form library) and the payer and money
# columns editable, money on the currency control; the undecided view filters on the decision; All IP lists two renewal sub areas that the
# check can name when they are missing; the script treats the renewal table as a soft dependency (the dry run works before the table exists).
# Must-not-fire: no other view gets a filter, no new filing-type section is needed (the subgrid sits in a section every filing type lists),
# no renewal section is named sec_, no rule, schedule or future-period column is on a form or a view.
Describe 'Renewals: subgrid, views, form and sub areas (task 060)' {
    BeforeAll {
        $script:RenewalColTypes = @{ sprk_officialfee = 'Money'; sprk_servicefee = 'Money'; sprk_surcharge = 'Money'; sprk_rightid = 'Lookup'; sprk_designitemid = 'Lookup'; sprk_invoiceid = 'Lookup'
            sprk_decidedbyid = 'Lookup'; sprk_regardingipfamily = 'Lookup'; transactioncurrencyid = 'Lookup'; ownerid = 'Owner'; sprk_duedate = 'DateTime'; sprk_decision = 'Picklist'
            sprk_periodnumber = 'Integer'; sprk_manuallypinned = 'Boolean'; sprk_decisionreason = 'Memo' }
        $names = @($script:RenewalSections | ForEach-Object { $_.Fields }) + $script:RenewalHeader + 'sprk_name'
        $script:RenewalCols = @{}
        foreach ($n in $names) { $t = if ($script:RenewalColTypes.ContainsKey($n)) { $script:RenewalColTypes[$n] } else { 'String' }; $script:RenewalCols[$n] = @{ Type = $t; Label = $n; ValidForForm = $true } }
        $js = Get-Content -Raw -LiteralPath $script:ScriptFile
        $m = [regex]::Match($js, 'ns\.RENEWAL_READ_ONLY\s*=\s*\[(?<body>[^\]]*)\]')
        $script:RenewalReadOnly = @([regex]::Matches($m.Groups['body'].Value, '"([a-z0-9_]+)"') | ForEach-Object { $_.Groups[1].Value })
        $script:RenewalBuilt = New-FormXml -FormKey 'form/renewal' -Sections $script:RenewalSections -Header $script:RenewalHeader -Cols $script:RenewalCols -ReadOnly $script:RenewalReadOnly -OnLoadFunction 'Spaarke.IpRight.onLoadRenewal' -LibrariesFirst $script:RenewalLibraries
        $script:RenewalForm = [xml]$script:RenewalBuilt.Xml
        $script:ScriptText = Get-Content -Raw -LiteralPath $script:Deploy
    }

    It 'puts the Renewals subgrid in the Dates section on its relationship, target table and view, and adds no new section' {
        $c = $script:Form.SelectSingleNode("//section[@name='sec_dates']//control[@id='subgrid_renewals']")
        $c | Should -Not -BeNullOrEmpty
        $c.SelectSingleNode('parameters/RelationshipName').InnerText | Should -Be 'sprk_ipright_iprenewal_right'
        $c.SelectSingleNode('parameters/TargetEntityType').InnerText | Should -Be 'sprk_iprenewal'
        $c.SelectSingleNode('parameters/ViewId').InnerText | Should -Be ('{' + (Get-ViewId 'renewal-subgrid').ToUpper() + '}')
        $c.SelectSingleNode('parameters/EnableQuickFind').InnerText | Should -Be 'false'
        $c.OuterXml | Should -Not -Match '(?i)quickcreate|editable'
        @($script:Form.SelectNodes('//section') | Where-Object { $_.GetAttribute('name') -match 'renew' }).Count | Should -Be 0
    }

    It 'defines the three renewal views on the renewal table, soonest due first, and the undecided one filters on the decision' {
        $cols = @{ sprk_iprenewal = $script:RenewalCols }
        $codes = @{ sprk_iprenewal = 10010 }
        foreach ($key in 'renewal-subgrid', 'renewal-all', 'renewal-undecided') {
            $v = $script:Views | Where-Object Key -eq $key
            $v | Should -Not -BeNullOrEmpty
            $v.Table | Should -Be 'sprk_iprenewal'
            $x = New-ViewXml -V $v -ObjectCodes $codes -ColMaps $cols
            $x.Fetch | Should -Match '<order attribute="sprk_duedate" descending="false" />'
            $x.Fetch | Should -Match '<condition attribute="statecode" operator="eq" value="0" />'
            $x.Fetch | Should -Match '<attribute name="sprk_iprenewalid" />'
        }
        $undecided = New-ViewXml -V ($script:Views | Where-Object Key -eq 'renewal-undecided') -ObjectCodes $codes -ColMaps $cols
        $undecided.Fetch | Should -Match '<condition attribute="sprk_decision" operator="eq" value="100000000" />'
        $all = New-ViewXml -V ($script:Views | Where-Object Key -eq 'renewal-all') -ObjectCodes $codes -ColMaps $cols
        $all.Fetch | Should -Not -Match 'sprk_decision" operator'
    }

    It 'adds the filter to no other view (a view without a Filter key is built exactly as before)' {
        @($script:Views | Where-Object { $_.ContainsKey('Filter') } | ForEach-Object { $_.Key }) | Should -Be @('renewal-undecided')
        $v = $script:Views | Where-Object Key -eq 'class-subgrid'
        $codes = @{ sprk_iptrademarkclass = 1 }
        $cols = @{ sprk_iptrademarkclass = (Cols @('sprk_niceclass', 'sprk_name')) }
        (New-ViewXml -V $v -ObjectCodes $codes -ColMaps $cols).Fetch | Should -Not -Match 'sprk_decision'
    }

    It 'builds the IP Renewal form: renewal sections, the form library OnLoad, and no sec_ section the filing-type script would switch' {
        $names = @($script:RenewalForm.SelectNodes('//section') | ForEach-Object { $_.GetAttribute('name') })
        $names | Should -Be @('ren_period', 'ren_dates', 'ren_decision', 'ren_payer', 'ren_money', 'ren_basis')
        foreach ($n in $names) { $n | Should -Not -Match '^sec_' }
        $script:RenewalForm.SelectSingleNode("//Handler[@functionName='Spaarke.IpRight.onLoadRenewal' and @libraryName='sprk_ipright_form.js']") | Should -Not -BeNullOrEmpty
        $script:RenewalBuilt.Left | Should -BeNullOrEmpty
    }

    It 'loads the two BFF libraries before the form library on the IP Renewal form, and only there' {
        @($script:RenewalForm.SelectNodes('//formLibraries/Library') | ForEach-Object { $_.GetAttribute('name') }) |
            Should -Be @('sprk_/scripts/bff_auth.js', 'sprk_/scripts/assignedaccess_postsave.js', 'sprk_ipright_form.js')
        @($script:RenewalForm.SelectNodes('//formLibraries/Library') | ForEach-Object { $_.GetAttribute('libraryUniqueId') } | Select-Object -Unique).Count | Should -Be 3
        @($script:Form.SelectNodes('//formLibraries/Library') | ForEach-Object { $_.GetAttribute('name') }) | Should -Be @('sprk_ipright_form.js')
        # The spec of the form names them, so the run writes and verifies them.
        $script:ScriptText | Should -Match 'ReadOnly = \$RenewalReadOnly; LibrariesFirst = \$RenewalLibraries;'
    }

    It 'disables exactly the RENEWAL_READ_ONLY columns of the form library and leaves payer, money and agent confirmation editable' {
        $script:RenewalReadOnly.Count | Should -BeGreaterThan 20
        foreach ($c in $script:RenewalForm.SelectNodes('//section//control[@datafieldname]')) {
            $col = $c.GetAttribute('datafieldname')
            $want = if ($script:RenewalReadOnly -contains $col) { 'true' } else { '' }
            [string]$c.GetAttribute('disabled') | Should -Be $want -Because $col
        }
        foreach ($col in 'sprk_payerkind', 'sprk_officialfee', 'sprk_servicefee', 'sprk_agentconfirmation', 'sprk_quoteurl', 'sprk_invoiceid') {
            $script:RenewalForm.SelectSingleNode("//section//control[@datafieldname='$col']").GetAttribute('disabled') | Should -Be ''
        }
        foreach ($col in 'sprk_decision', 'sprk_decisionactor', 'sprk_decidedbyid', 'sprk_pipeline', 'sprk_outcome', 'sprk_duedate', 'sprk_periodnumber') {
            $script:RenewalForm.SelectSingleNode("//section//control[@datafieldname='$col']").GetAttribute('disabled') | Should -Be 'true'
        }
    }

    It 'puts the money columns on the currency control and keeps every control id on the form unique' {
        $script:RenewalForm.SelectSingleNode("//section//control[@datafieldname='sprk_officialfee']").GetAttribute('classid') | Should -Be $script:ClassId.Money
        $script:ClassId.Money | Should -Be '{533B9E00-756B-4312-95A0-DC888637AC78}'
        $ids = @($script:RenewalForm.SelectNodes('//control') | ForEach-Object { $_.GetAttribute('id') })
        ($ids | Group-Object | Where-Object Count -gt 1) | Should -BeNullOrEmpty
    }

    It 'has no annuity, rule, schedule or future-period column on the form or in a view (FR-21), apart from the two engine reference columns' {
        $pattern = 'rule|schedul|annuit|termlength|periodcount|projected|forecast|futur|laterperiod|nextperiod|followingperiod'
        $columns = @($script:RenewalSections | ForEach-Object { $_.Fields }) + $script:RenewalHeader + @($script:Views | Where-Object Table -eq 'sprk_iprenewal' | ForEach-Object { $_.Cols })
        $hits = @($columns | Where-Object { $_ -match $pattern } | Sort-Object -Unique)
        $hits | Should -Be @('sprk_engineruleref', 'sprk_engineruleversion')
    }

    It 'lists two renewal sub areas at the end of All IP, after the three that were there, on the renewal views' {
        $all = $script:Areas | Where-Object Id -eq 'area_ip_all'
        @($all.Items | ForEach-Object { $_.View }) | Should -Be @('right-portfolio', 'family-all', 'right-familymembers', 'renewal-all', 'renewal-undecided')
        foreach ($i in @($all.Items | Select-Object -Last 2)) { $i.Table | Should -Be 'sprk_iprenewal' }
    }

    It 'names a missing renewal sub area, and repairs it in place without touching the three before it' {
        $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml((New-SiteMap))
        $gone = $doc.SelectSingleNode("//SubArea[@Id='area_ip_all_5']"); [void]$gone.ParentNode.RemoveChild($gone)
        $p = @(Test-IpAreas -Doc $doc -Specs $script:Areas -ViewIds $script:ViewIds)
        $p.Count | Should -Be 1
        $p[0] | Should -Match 'area_ip_all_5'
        $merged = New-Object System.Xml.XmlDocument; $merged.LoadXml((Get-MergedSiteMap -CurrentXml $doc.OuterXml -ViewIds $script:ViewIds -Specs $script:Areas))
        @(Test-IpAreas -Doc $merged -Specs $script:Areas -ViewIds $script:ViewIds).Count | Should -Be 0
        $merged.SelectSingleNode("//SubArea[@Id='area_ip_all_1']").OuterXml | Should -Be $doc.SelectSingleNode("//SubArea[@Id='area_ip_all_1']").OuterXml
    }

    It 'puts the invoice on the form as a person-edited lookup (owner decision 2026-12-11), never as a link column' {
        $script:RenewalSections | ForEach-Object { $_.Fields } | Should -Contain 'sprk_invoiceid'
        $script:RenewalSections | ForEach-Object { $_.Fields } | Should -Not -Contain 'sprk_invoiceurl'
        $script:RenewalReadOnly | Should -Not -Contain 'sprk_invoiceid'
        $script:RenewalForm.SelectSingleNode("//section//control[@datafieldname='sprk_invoiceid']") | Should -Not -BeNullOrEmpty
        $script:RenewalForm.SelectSingleNode("//control[@datafieldname='sprk_invoiceurl']") | Should -BeNullOrEmpty
        $script:AppTables | Should -Contain 'sprk_invoice'
    }

    It 'publishes the renewal table with the rest and adds it to the app' {
        $script:ViewTables | Should -Contain 'sprk_iprenewal'
        $script:AppTables | Should -Contain 'sprk_iprenewal'
        $script:ViewPk['sprk_iprenewal'] | Should -Be 'sprk_iprenewalid'
        $script:ViewJump['sprk_iprenewal'] | Should -Be 'sprk_name'
    }

    It 'treats the renewal table as a soft dependency: an absent table drops every renewal piece, reports PENDING, and writes nothing for it' {
        $script:ScriptText | Should -Match '\$RenewalPresent = @\(\(Invoke-Dv -Path "EntityDefinitions\?'
        foreach ($piece in '$Views = @($Views | Where-Object { $_.Table -ne $Renewal })', '$ViewTables = @($ViewTables | Where-Object { $_ -ne $Renewal })', '$AppTables = @($AppTables | Where-Object { $_ -ne $Renewal })',
            '$Areas = @($Areas | ForEach-Object', '$RightSections = @($RightSections | ForEach-Object', 'if ($RenewalPresent) {') {
            $script:ScriptText.Contains($piece) | Should -BeTrue -Because $piece
        }
        $script:ScriptText | Should -Match 'Add-Pending "\$Renewal does not exist yet'
    }

    It 'the renewal soft-dependency block runs before anything is built from the specs (views ids, forms, site map, publish plan)' {
        $at = $script:ScriptText.IndexOf('$RenewalPresent = @(')
        $at | Should -BeGreaterThan 0
        foreach ($later in '$ViewIds = @{}', '$formSpecs = @(', '$mineIds = @($Areas', 'New-PublishParameterXml') { $script:ScriptText.IndexOf($later) | Should -BeGreaterThan $at -Because $later }
    }
}

# -Verify reads only, so it runs in any environment; -Apply and the dry run stay DEV only. The script is run up to its environment check:
# the first file it loads after that check is replaced by one that ends the run.
Describe 'the environment check' {
    BeforeAll {
        $script:Stub = Join-Path $TestDrive 'scripts'
        New-Item -ItemType Directory -Path (Join-Path $script:Stub 'lib') -Force | Out-Null
        Copy-Item $script:Deploy (Join-Path $script:Stub 'Deploy-IpMatterManagementUi.ps1')
        Set-Content (Join-Path $script:Stub 'lib/Publish-SolutionComponents.ps1') "throw 'PASSED THE ENVIRONMENT CHECK'"
        $script:Copy = Join-Path $script:Stub 'Deploy-IpMatterManagementUi.ps1'
        $script:Other = 'https://example.crm.dynamics.com'
        $script:Dev = 'https://spaarkedev1.crm.dynamics.com'
    }

    It 'lets -Verify run in another environment' {
        { & $script:Copy -EnvironmentUrl $script:Other -Verify } | Should -Throw '*PASSED THE ENVIRONMENT CHECK*'
    }

    It 'refuses -Apply and the dry run in another environment' {
        { & $script:Copy -EnvironmentUrl $script:Other -Apply } | Should -Throw 'Refusing*only -Verify runs outside DEV*'
        { & $script:Copy -EnvironmentUrl $script:Other } | Should -Throw 'Refusing*only -Verify runs outside DEV*'
    }

    It 'lets every mode run in DEV' {
        { & $script:Copy -EnvironmentUrl $script:Dev } | Should -Throw '*PASSED THE ENVIRONMENT CHECK*'
        { & $script:Copy -EnvironmentUrl $script:Dev -Apply } | Should -Throw '*PASSED THE ENVIRONMENT CHECK*'
    }
}
