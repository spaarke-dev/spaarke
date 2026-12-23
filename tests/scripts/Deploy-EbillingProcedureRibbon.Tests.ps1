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
