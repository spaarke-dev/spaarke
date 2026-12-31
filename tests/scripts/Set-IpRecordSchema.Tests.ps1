# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Set-IpRecordSchema.Tests.ps1
# spaarke-ip-module-r1: the right's priority claim column. Set-IpRecordSchema.ps1 talks to Dataverse at top level, so this test lifts the column
# specification out of its syntax tree, and holds it against the SpaarkeMaster solution source. No test reaches an environment.
# ADR-038 class: MAINTAIN (the script creates the column; the solution source ships it: the two are one definition).

BeforeAll {
    $root = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root 'scripts' 'Set-IpRecordSchema.ps1'), [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "Set-IpRecordSchema.ps1 does not parse: $($errors[0].Message)" }

    foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in 'S', 'Dt', 'G', 'L', 'Get-CommonColumns', 'Get-RightColumns' }, $false)) {
        . ([scriptblock]::Create(($f.Extent.Text -replace '^function\s+', 'function script:')))
    }
    foreach ($a in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        $name = "$($a.Left)" -replace '^\$', ''
        if ($name -in 'Family', 'Right', 'MarkFormLabels', 'KindOfMarkLabels', 'EntitySizeLabels', 'PriorityClaimLabels') {
            . ([scriptblock]::Create('$script:' + $name + ' = ' + $a.Right.Extent.Text))
        }
    }
    $script:Column = @(Get-RightColumns) | Where-Object { $_.N -eq 'sprk_priorityclaim' }
    $entity = [xml](Get-Content (Join-Path $root 'src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ipright/Entity.xml') -Raw)
    $script:Attribute = @($entity.SelectNodes('//attribute')) | Where-Object { $_.LogicalName -eq 'sprk_priorityclaim' }
}

Describe 'sprk_ipright.sprk_priorityclaim' {
    It 'is a local choice of the right with the two options in order, and no default' {
        @($script:Column).Count | Should -Be 1
        $script:Column.K | Should -Be 'Local'
        $script:Column.S | Should -Be 'sprk_PriorityClaim'
        $script:Column.D | Should -Be 'Priority Claim'
        $script:Column.Labels | Should -Be @('Priority claimed', 'No priority claimed')
        $script:Column.ContainsKey('Default') | Should -BeFalse
    }

    It 'is in the solution source as the script creates it: audited, not secured, no default' {
        @($script:Attribute).Count | Should -Be 1
        $script:Attribute.PhysicalName | Should -BeExactly $script:Column.S
        $script:Attribute.Type | Should -Be 'picklist'
        $script:Attribute.IsAuditEnabled | Should -Be '1'
        $script:Attribute.IsSecured | Should -Be '0'
        $script:Attribute.AppDefaultValue | Should -Be '-1'
        $script:Attribute.displaynames.displayname.description | Should -BeExactly $script:Column.D
        $script:Attribute.Descriptions.Description.description | Should -BeExactly $script:Column.Desc
        $options = @($script:Attribute.optionset.options.option)
        @($options | ForEach-Object { $_.value }) | Should -Be @('100000000', '100000001')
        @($options | ForEach-Object { $_.labels.label.description }) | Should -Be $script:Column.Labels
    }
}
