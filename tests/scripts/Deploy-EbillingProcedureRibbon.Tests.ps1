# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-EbillingProcedureRibbon.Tests.ps1
# ebilling-r1 task 196. Deploy-EbillingProcedureRibbon.ps1 packs src/dataverse/solutions/SpaarkeMaster/Entities/sprk_procedure/RibbonDiff.xml into the
# ribbon-only solution shell infrastructure/dataverse/ribbon/ProcedureRibbons. The script talks to Dataverse, so these tests read only the checked-in
# files and check that the pieces agree (ids, function, library, shell, refusal rules): no environment, no network.

BeforeAll {
    $script:Root = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:Root 'scripts' 'ebilling' 'Deploy-EbillingProcedureRibbon.ps1'
    $script:ScriptText = [IO.File]::ReadAllText($script:ScriptPath)
    $tokens = $null; $errors = $null
    $script:Ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$tokens, [ref]$errors)
    $script:ParseErrors = @($errors)
    # The script's own values for one -Table: its leading assignments, run in order with $Table set (they are literals and lookups only).
    function Get-Values([string]$Table) {
        $values = @{}
        foreach ($name in 'Targets', 'SolutionName', 'FunctionShort', 'ButtonId', 'CommandId', 'TargetGroup', 'Library', 'FunctionName', 'Icon', 'Page') {
            $a = $script:Ast.EndBlock.Statements | Where-Object {
                $_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Left.VariablePath.UserPath -eq $name } | Select-Object -First 1
            if (-not $a) { throw "The script does not assign `$$name." }
            . ([scriptblock]::Create($a.Extent.Text))
            $values[$name] = Get-Variable -Name $name -ValueOnly
        }
        $values
    }
    function Get-Diff([string]$Table) { [xml](Get-Content -LiteralPath (Join-Path $script:Root 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities' $Table 'RibbonDiff.xml') -Raw) }
    function Get-Shell([string]$Solution) { Join-Path $script:Root 'infrastructure' 'dataverse' 'ribbon' $Solution }
}

Describe 'Deploy-EbillingProcedureRibbon: the script and the checked-in diff agree (196)' {
    It 'parses, and has the dry-run default with -Apply and -Verify as separate switches' {
        $script:ParseErrors.Count | Should -Be 0
        $names = @($script:Ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
        $names | Should -Be @('EnvironmentUrl', 'Table', 'Apply', 'Verify')
        $script:ScriptText | Should -Match "if \(\`$Apply -and \`$Verify\) \{ throw"
    }

    It 'defaults to sprk_procedure and takes exactly the two tables it has a target for' {
        $p = $script:Ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'Table' }
        $p.DefaultValue.Value | Should -Be 'sprk_procedure'
        $set = @(($p.Attributes | Where-Object { $_.TypeName.Name -eq 'ValidateSet' }).PositionalArguments | ForEach-Object { $_.Value } | Sort-Object)
        $set | Should -Be @('sprk_procedure', 'sprk_procedureversion')
        @((Get-Values 'sprk_procedure').Targets.Keys | Sort-Object) | Should -Be $set
    }

    It '<table>: names its shell <solution> and the page it opens' -ForEach @(
        @{ table = 'sprk_procedure'; solution = 'ProcedureRibbons' }, @{ table = 'sprk_procedureversion'; solution = 'ProcedureVersionRibbons' }) {
        $v = Get-Values $table
        $v.SolutionName | Should -Be $solution
        $v.Page | Should -Be 'sprk_procedurespage'
        Test-Path -LiteralPath (Join-Path (Get-Shell $solution) 'Entities' $table 'Entity.xml') | Should -BeTrue
    }

    It '<table>: its button, command, group and function ids are the ones in RibbonDiff.xml' -ForEach @(@{ table = 'sprk_procedure' }, @{ table = 'sprk_procedureversion' }) {
        $v = Get-Values $table; $diff = Get-Diff $table
        $diff.SelectSingleNode("//CustomActions/CustomAction//Button[@Id='$($v.ButtonId)']") | Should -Not -BeNullOrEmpty
        $diff.SelectSingleNode("//CustomActions/CustomAction[contains(@Location, '$($v.TargetGroup)._children')]") | Should -Not -BeNullOrEmpty
        $call = $diff.SelectSingleNode("//CommandDefinitions/CommandDefinition[@Id='$($v.CommandId)']/Actions/JavaScriptFunction")
        $call.GetAttribute('FunctionName') | Should -Be $v.FunctionName
        $call.GetAttribute('Library') | Should -Be "`$webresource:$($v.Library)"
    }

    It '<table>: the function <fn> exists in the ribbon script, in both copies (source and SpaarkeMaster mirror)' -ForEach @(
        @{ table = 'sprk_procedure'; fn = 'openProceduresPage' }, @{ table = 'sprk_procedureversion'; fn = 'openProceduresPageFromVersion' }) {
        (Get-Values $table).FunctionShort | Should -Be $fn
        foreach ($rel in @('src/client/webresources/js/sprk_apexport_ribbon.js', 'src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_/scripts/apexport_ribbon.js')) {
            [IO.File]::ReadAllText((Join-Path $script:Root $rel)) | Should -Match "ns\.$fn = function"
        }
    }

    It '<table>: the button shows on every saved record, also on a form the user can only read' -ForEach @(@{ table = 'sprk_procedure' }, @{ table = 'sprk_procedureversion' }) {
        $rules = @((Get-Diff $table).SelectNodes("//RuleDefinitions/DisplayRules/DisplayRule[@Id='sprk.$table.FormExisting.DisplayRule']/*"))
        $rules.Count | Should -Be 1
        # State="Existing" is false on a read-only form (form type 3), and nobody has Write on a version, so it hid the button from everyone.
        $rules[0].OuterXml | Should -Be '<FormStateRule State="Create" InvertResult="true" />'
    }

    It 'sprk_procedure hides the platform New everywhere it can show (the locked form has no field to fill in), and Assign (#4482)' {
        $hidden = @((Get-Diff 'sprk_procedure').SelectNodes('//CustomActions/HideCustomAction') | ForEach-Object { $_.GetAttribute('Location') } | Sort-Object)
        $hidden | Should -Be @('Mscrm.Form.sprk_procedure.Assign', 'Mscrm.Form.sprk_procedure.NewRecord', 'Mscrm.Form.sprk_procedure.SaveAndNew',
            'Mscrm.HomepageGrid.sprk_procedure.Assign', 'Mscrm.HomepageGrid.sprk_procedure.NewRecord',
            'Mscrm.SubGrid.sprk_procedure.AddNewStandard', 'Mscrm.SubGrid.sprk_procedure.Assign', 'Mscrm.SubGrid.sprk_procedure.NewRecord')
    }

    It '<table>: the check passes only with the button, its function, the checked-in display rule and no hidden button left' -ForEach @(@{ table = 'sprk_procedure' }, @{ table = 'sprk_procedureversion' }) {
        $v = Get-Values $table; $diffXml = Get-Diff $table
        foreach ($n in 'ButtonId', 'CommandId', 'Library', 'FunctionName') { Set-Variable -Name $n -Value $v[$n] }
        $SourceDiff = 'RibbonDiff.xml'
        foreach ($f in 'ConvertTo-Canonical', 'Test-Applied') {
            . ([scriptblock]::Create(($script:Ast.Find({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq $f }, $true)).Extent.Text)) }
        foreach ($n in 'RuleId', 'sourceRule', 'HiddenIds', 'Superseded') {
            . ([scriptblock]::Create(($script:Ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Left.VariablePath.UserPath -eq $n } | Select-Object -First 1).Extent.Text)) }

        $good = $diffXml.OuterXml
        Test-Applied ([xml]$good) | Should -BeNullOrEmpty
        $old = $good.Replace('<FormStateRule State="Create" InvertResult="true" />', '<FormStateRule State="Existing" />')
        $old | Should -Not -Be $good
        Test-Applied ([xml]$old) | Should -Match 'display rule .* is not the checked-in one'
        $HiddenIds.Count | Should -BeGreaterThan 0
        Test-Applied ([xml]$good.Replace('</CustomActions>', "<Button Id=`"$($HiddenIds[-1])`" /></CustomActions>")) | Should -Match ([regex]::Escape($HiddenIds[-1]))
        Test-Applied ([xml]$good.Replace($v.FunctionName, 'Other.fn')) | Should -Match 'calls Other.fn'
        Test-Applied ([xml]'<RibbonDefinitions />') | Should -Match 'not in the effective ribbon'

        # Only our own first release of the rule may be replaced; any other stored definition is still drift.
        $canonical = { param($text) ConvertTo-Canonical ([xml]$text).SelectSingleNode("//RuleDefinitions/DisplayRules/DisplayRule[@Id='$RuleId']") }
        $Superseded[$RuleId] -contains (& $canonical $old) | Should -BeTrue
        $Superseded[$RuleId] -contains (& $canonical $good.Replace('State="Create"', 'State="ReadOnly"')) | Should -BeFalse
    }

    It '<table>: -Verify passes only when the effective ribbon is right and the app serves the checked-in rule' -ForEach @(@{ table = 'sprk_procedure' }, @{ table = 'sprk_procedureversion' }) {
        # Runs the script's own -Verify block in a child process, with a stand-in for scripts/Test-RibbonAppFeed.ps1 that records what it was asked.
        $block = ($script:Ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.IfStatementAst] -and $_.Clauses[0].Item1.Extent.Text -eq '$Verify' } | Select-Object -First 1).Extent.Text
        $repo = Join-Path $TestDrive "repo-$table"
        New-Item -ItemType Directory -Path (Join-Path $repo 'scripts') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $repo 'scripts' 'Test-RibbonAppFeed.ps1') -Value 'param($Entity, $Rules, $EnvironmentUrl) "ASKED $Entity $($Rules.Keys) $($Rules.Values) $EnvironmentUrl"; exit [int]$env:FEED_EXIT'
        $run = {
            param($Problem, $FeedExit)
            $file = Join-Path $repo 'run.ps1'
            Set-Content -LiteralPath $file -Value @"
`$Verify = `$true; `$problem = '$Problem'; `$repo = '$repo'; `$Table = '$table'; `$BaseUrl = 'https://example.invalid'; `$FunctionName = 'fn'; `$env:FEED_EXIT = '$FeedExit'
`$RuleId = 'sprk.$table.FormExisting.DisplayRule'
[xml]`$diffXml = Get-Content -LiteralPath '$(Join-Path $script:Root 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities' $table 'RibbonDiff.xml')' -Raw
`$sourceRule = `$diffXml.SelectSingleNode("//RuleDefinitions/DisplayRules/DisplayRule[@Id='`$RuleId']")
$block
exit 99
"@
            $text = (& pwsh -NoProfile -File $file) -join "`n"
            @{ Text = $text; Exit = $LASTEXITCODE }
        }
        $ok = & $run '' 0
        $ok.Exit | Should -Be 0
        $ok.Text | Should -Match ([regex]::Escape("ASKED $table sprk.$table.FormExisting.DisplayRule True https://example.invalid"))
        $ok.Text | Should -Match 'VERIFY PASS'
        $oldApp = & $run '' 1
        $oldApp.Exit | Should -Be 1
        $oldApp.Text | Should -Match 'the app still serves an older copy'
        $oldApp.Text | Should -Not -Match 'VERIFY PASS'
        $oldRibbon = & $run 'button missing' 0
        $oldRibbon.Exit | Should -Be 1
        $oldRibbon.Text | Should -Match 'VERIFY FAIL: button missing'
        $oldRibbon.Text | Should -Not -Match 'ASKED'
    }

    It 'refuses (exit 2, nothing changed) on a library without the function, a missing icon, a missing page, a missing group, stored drift and lost rows' {
        foreach ($needle in @('REFUSED: the web resource', 'REFUSED: the icon web resource', 'REFUSED: the Procedures page web resource', 'REFUSED: the target group', "REFUSED: dev's stored ribbon", 'REFUSED: $Table carries stored ribbon customizations')) {
            $i = $script:ScriptText.IndexOf($needle)
            $i | Should -BeGreaterThan 0
            $script:ScriptText.Substring($i, [Math]::Min(700, $script:ScriptText.Length - $i)) | Should -Match 'exit 2'
        }
    }

    It 'sends Consistency: Strong on its Dataverse reads, and publishes only the scoped entity' {
        $script:ScriptText | Should -Match "Consistency = 'Strong'"
        $script:ScriptText | Should -Match 'New-PublishParameterXml -Entities \$info\.RootEntities'
        $script:ScriptText | Should -Not -Match 'Publish[A]ll'   # character class keeps the repo-wide D-83 lint from matching this line
    }

    It 'the <solution> shell is ribbon-only: one <table> root component, behavior 2 (no subcomponents)' -ForEach @(
        @{ table = 'sprk_procedure'; solution = 'ProcedureRibbons' }, @{ table = 'sprk_procedureversion'; solution = 'ProcedureVersionRibbons' }) {
        $shell = Get-Shell $solution
        [xml]$sol = Get-Content -LiteralPath (Join-Path $shell 'Other' 'Solution.xml') -Raw
        $sol.ImportExportXml.SolutionManifest.UniqueName | Should -Be $solution
        $roots = @($sol.ImportExportXml.SolutionManifest.RootComponents.RootComponent)
        $roots.Count | Should -Be 1
        $roots[0].type | Should -Be '1'
        $roots[0].schemaName | Should -Be $table
        $roots[0].behavior | Should -Be '2'
        # The RibbonDiff.xml is copied in at pack time: the shell carries none of its own.
        Test-Path -LiteralPath (Join-Path $shell 'Entities' $table 'RibbonDiff.xml') | Should -BeFalse
    }
}
