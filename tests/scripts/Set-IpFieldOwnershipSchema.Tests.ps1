# spaarke-ip-module-r1 DEF-31: Set-IpFieldOwnershipSchema.ps1 declares sprk_ipright.sprk_familyvalues (Text 4000, optional, not audited) and
# checks it. The script talks to Dataverse at top level, so this test loads its column list and its checks from the syntax tree and runs the
# checks on made-up metadata. No network.
#
# Must-fire: a missing column, another type or length, a required column, auditing on, auditing not in the answer, a column outside the solution.
# Must-not-fire: the column as declared; auditing on the retired sprk_localfields.
# ADR-038 class: MAINTAIN (auditing off is what keeps the record out of the audit history).

BeforeAll {
    $path = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Set-IpFieldOwnershipSchema.ps1')).Path
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "parse errors in ${path}: $($errors[0].Message)" }
    foreach ($a in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        $name = $a.Left.Extent.Text.TrimStart('$')
        if ($name -in 'Table', 'MaxLength', 'Columns') { . ([scriptblock]::Create('$script:' + $name + ' = ' + $a.Right.Extent.Text)) }
    }
    $fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Read-Checks' }, $false)
    # The membership helper is a file beside the script; its two functions are the fakes below.
    $body = $fn.Extent.Text -replace '(?m)^\s*\. \(Join-Path \$PSScriptRoot .*$', '' -replace '^function\s+', 'function script:'
    . ([scriptblock]::Create($body))

    $script:EnvironmentUrl = 'https://example.invalid'; $script:SolutionUniqueName = 'SpaarkeMaster'
    function script:Get-DataverseToken { 'none' }
    function script:Invoke-RestMethod { [pscustomobject]@{ value = @([pscustomobject]@{ solutionid = 's' }) } }
    function script:Get-DvSolutionMembership { 'm' }
    function script:Test-DvInSolution($Membership, $ComponentId, $TableMetadataId) { $ComponentId -ne $script:NotInSolution }
    function script:Get-DvOrNull([string]$Path) {
        if ($Path -match "Attributes\(LogicalName='(\w+)'\)") { return [pscustomobject]@{ MaxLength = $script:Attrs[$Matches[1]].Length } }
        [pscustomobject]@{ MetadataId = 't'; LogicalName = $script:Table }
    }
    function script:Get-Attr($Table, $Column) {
        $a = $script:Attrs[$Column]
        if (-not $a) { return $null }
        [pscustomobject]@{ LogicalName = $Column; AttributeType = $a.Type; MetadataId = $Column
            RequiredLevel = [pscustomobject]@{ Value = $a.Level }; IsAuditEnabled = [pscustomobject]@{ Value = $a.Audited } }
    }
}

Describe 'Set-IpFieldOwnershipSchema: the record of the family''s values' {
    BeforeEach {
        $script:NotInSolution = $null
        $script:Attrs = @{
            sprk_familyvalues = @{ Type = 'String'; Length = 4000; Level = 'None'; Audited = $false }
            sprk_localfields  = @{ Type = 'String'; Length = 4000; Level = 'None'; Audited = $true }
        }
    }

    It 'declares it as text without auditing' {
        $spec = $script:Columns | Where-Object { $_.Name -eq 'sprk_familyvalues' }
        $spec.Audited | Should -BeExactly $false
        $script:MaxLength | Should -Be 4000
    }

    It 'passes the column as declared' { (Read-Checks).Count | Should -Be 0 }

    It 'fails when <Key> is <Value>' -ForEach @(
        @{ Key = 'Type'; Value = 'Memo' }, @{ Key = 'Length'; Value = 100 }, @{ Key = 'Level'; Value = 'ApplicationRequired' }
        @{ Key = 'Audited'; Value = $true }, @{ Key = 'Audited'; Value = $null }
    ) {
        $script:Attrs.sprk_familyvalues[$Key] = $Value
        $bad = Read-Checks
        $bad.Count | Should -Be 1
        $bad[0] | Should -Match '^sprk_familyvalues'
    }

    It 'fails when the column is missing' { $script:Attrs.Remove('sprk_familyvalues'); (Read-Checks)[0] | Should -Be 'sprk_familyvalues is missing' }

    It 'fails when the column is not in the solution' { $script:NotInSolution = 'sprk_familyvalues'; (Read-Checks)[0] | Should -Match 'is not in SpaarkeMaster' }
}
