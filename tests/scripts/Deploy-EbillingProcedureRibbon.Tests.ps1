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
    [xml]$script:Diff = Get-Content -LiteralPath (Join-Path $script:Root 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities' 'sprk_procedure' 'RibbonDiff.xml') -Raw
    $script:Shell = Join-Path $script:Root 'infrastructure' 'dataverse' 'ribbon' 'ProcedureRibbons'
    function Get-Assigned([string]$Name) {
        $a = $script:Ast.EndBlock.Statements | Where-Object {
            $_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Left.VariablePath.UserPath -eq $Name } | Select-Object -First 1
        $a.Right.Extent.Text.Trim("'")
    }
}

Describe 'Deploy-EbillingProcedureRibbon: the script and the checked-in diff agree (196)' {
    It 'parses, and has the dry-run default with -Apply and -Verify as separate switches' {
        $script:ParseErrors.Count | Should -Be 0
        $names = @($script:Ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
        $names | Should -Be @('EnvironmentUrl', 'Apply', 'Verify')
        $script:ScriptText | Should -Match "if \(\`$Apply -and \`$Verify\) \{ throw"
    }

    It 'names the sprk_procedure table, the ProcedureRibbons shell and the page it opens' {
        Get-Assigned 'Table' | Should -Be 'sprk_procedure'
        Get-Assigned 'SolutionName' | Should -Be 'ProcedureRibbons'
        Get-Assigned 'Page' | Should -Be 'sprk_procedurespage'
        Test-Path -LiteralPath (Join-Path $script:Shell 'Entities' 'sprk_procedure' 'Entity.xml') | Should -BeTrue
    }

    It 'its button, command, group and function ids are the ones in RibbonDiff.xml' {
        $button = Get-Assigned 'ButtonId'; $command = Get-Assigned 'CommandId'; $fn = Get-Assigned 'FunctionName'; $lib = Get-Assigned 'Library'
        $script:Diff.SelectSingleNode("//CustomActions/CustomAction//Button[@Id='$button']") | Should -Not -BeNullOrEmpty
        $script:Diff.SelectSingleNode("//CommandDefinitions/CommandDefinition[@Id='$command']") | Should -Not -BeNullOrEmpty
        $script:Diff.SelectSingleNode("//CustomActions/CustomAction[contains(@Location, '$(Get-Assigned 'TargetGroup')._children')]") | Should -Not -BeNullOrEmpty
        $call = $script:Diff.SelectSingleNode("//CommandDefinition[@Id='$command']/Actions/JavaScriptFunction")
        $call.GetAttribute('FunctionName') | Should -Be $fn
        $call.GetAttribute('Library') | Should -Be "`$webresource:$lib"
    }

    It 'the function exists in the ribbon script, in both copies (source and SpaarkeMaster mirror)' {
        $fnName = (Get-Assigned 'FunctionName') -replace '^.*\.', ''
        $fnName | Should -Be 'openProceduresPage'
        foreach ($rel in @('src/client/webresources/js/sprk_apexport_ribbon.js', 'src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_/scripts/apexport_ribbon.js')) {
            [IO.File]::ReadAllText((Join-Path $script:Root $rel)) | Should -Match "ns\.$fnName = function"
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

    It 'the shell solution is ribbon-only: one sprk_procedure root component, behavior 2 (no subcomponents), unique name ProcedureRibbons' {
        [xml]$sol = Get-Content -LiteralPath (Join-Path $script:Shell 'Other' 'Solution.xml') -Raw
        $sol.ImportExportXml.SolutionManifest.UniqueName | Should -Be 'ProcedureRibbons'
        $roots = @($sol.ImportExportXml.SolutionManifest.RootComponents.RootComponent)
        $roots.Count | Should -Be 1
        $roots[0].type | Should -Be '1'
        $roots[0].schemaName | Should -Be 'sprk_procedure'
        $roots[0].behavior | Should -Be '2'
        # The RibbonDiff.xml is copied in at pack time: the shell carries none of its own.
        Test-Path -LiteralPath (Join-Path $script:Shell 'Entities' 'sprk_procedure' 'RibbonDiff.xml') | Should -BeFalse
    }
}