# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Set-IpImportBatchDelete.Tests.ps1
# spaarke-ip-module-r1 (notes/import-batch-restrict.md): an import batch with IP rows cannot be deleted, so every IP table's
# sprk_importbatchid relationship is Delete = Restrict. The five schema scripts run against the environment at top level, so this test
# lifts the create block and the -Verify block of each out of its syntax tree and runs them with the REAL shared module
# (scripts/ebilling/EbillingSchema.psm1) over an in-memory org that stands in for Invoke-Dv (no environment, no network).
# Must-fire: a new environment creates the lookup with Restrict; an existing RemoveLink relationship is corrected once, published, and
# reported by -Verify; a relationship that cannot be read is a gap. Must-not-fire: a Restrict relationship is not written again
# (it is published, so a re-run completes a run that stopped before its publish); a dry run writes nothing; a caller that does not pass -EnforceDelete leaves an existing relationship alone.
# ADR-038 class: MAINTAIN.

BeforeDiscovery {
    $script:Cases = @(
        @{ Script = 'Set-IpRecordSchema.ps1'; Table = 'sprk_ipfamily' }
        @{ Script = 'Set-IpRecordSchema.ps1'; Table = 'sprk_ipright' }
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Table = 'sprk_iptrademarkclass' }
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Table = 'sprk_ipdesignitem' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Table = 'sprk_iprightlink' }
        @{ Script = 'Set-IpPartySchema.ps1'; Table = 'sprk_ipinventor' }
        @{ Script = 'Set-IpPartySchema.ps1'; Table = 'sprk_ipinventorlink' }
        @{ Script = 'Set-IpPartySchema.ps1'; Table = 'sprk_ipownership' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Table = 'sprk_iprenewal' }
    )
}

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    Import-Module (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1') -Force

    function Get-ScriptAst([string]$Name) {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $script:RepoRoot 'scripts' $Name), [ref]$tokens, [ref]$errors)
        if ($errors.Count -gt 0) { throw "$Name does not parse: $($errors[0].Message)" }
        $ast
    }
    # The smallest `if` that holds the script's Add-Lookup of the import batch column.
    function Get-CreateBlock([string]$Name) {
        $found = (Get-ScriptAst $Name).FindAll({ param($n) $n -is [System.Management.Automation.Language.IfStatementAst] -and $n.Extent.Text -match "Add-Lookup -Column 'sprk_importbatchid'" }, $true) |
            Sort-Object { $_.Extent.Text.Length } | Select-Object -First 1
        if (-not $found) { throw "No import batch Add-Lookup in $Name" }
        $found.Extent.Text
    }
    # In Read-Checks: the `$ib = ...` read of the batch table and the statement that follows it.
    function Get-VerifyBlock([string]$Name) {
        $fn = (Get-ScriptAst $Name).Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Read-Checks' }, $true)
        $statements = @($fn.Body.EndBlock.Statements)
        for ($i = 0; $i -lt $statements.Count - 1; $i++) {
            if ($statements[$i].Extent.Text -like '$ib = *') { return "$($statements[$i].Extent.Text)`n$($statements[$i + 1].Extent.Text)" }
        }
        throw "No onboarding lookup check in $Name"
    }

    function Report([string]$Kind, [string]$What) { $script:Reports.Add("$Kind $What") }

    function New-Relationship([string]$Table, [string]$Delete) {
        [pscustomobject]@{
            '@odata.context'     = 'x'
            MetadataId           = "id-$Table"
            SchemaName           = "sprk_importbatch_${Table}_importbatchid"
            ReferencedEntity     = 'sprk_importbatch'
            ReferencingEntity    = $Table
            ReferencingAttribute = 'sprk_importbatchid'
            CascadeConfiguration = [pscustomobject]@{ Assign = 'NoCascade'; Delete = $Delete; Archive = 'RemoveLink'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade' }
        }
    }
    # The org: $Org[table] is that table's relationship on sprk_importbatchid (absent = the column does not exist yet).
    function Initialize-Org([switch]$DryRun) {
        $script:Org = @{}
        $script:PublishFails = $false
        $script:Writes = [System.Collections.Generic.List[object]]::new()
        $script:Reports = [System.Collections.Generic.List[string]]::new()
        $script:State = Initialize-EbillingSchema -EnvironmentUrl 'https://example.invalid' -SolutionUniqueName 'SpaarkeMaster' -DryRun:$DryRun
    }
    function Invoke-Create([string]$ScriptName, [string]$Table) {
        $t = @{ Name = $Table }; $Link = $Table; $ImportBatchTable = 'sprk_importbatch'; $importBatchKnown = $true
        Set-EbEntity $Table
        . ([scriptblock]::Create((Get-CreateBlock $ScriptName))) 6>$null
    }
    function Invoke-Verify([string]$ScriptName, [string]$Table) {
        $script:Reports.Clear()
        $Tables = @(@{ Name = $Table }); $Link = $Table; $Renewal = $Table; $ImportBatchTable = 'sprk_importbatch'; $hasTable = $true
        . ([scriptblock]::Create((Get-VerifyBlock $ScriptName)))
    }
    function Get-Writes([string]$Method) { @($script:Writes | Where-Object Method -eq $Method) }

    Mock -ModuleName EbillingSchema Start-Sleep {}
    Mock -ModuleName EbillingSchema Invoke-Dv {
        # A mock does not keep the parameter's default: a read arrives with no -Method.
        if ($Path -eq 'PublishXml' -and $script:PublishFails) { throw 'publish failed' }
        if ($Method -and $Method -ne 'GET') {
            $copy = if ($null -ne $Body) { $Body | ConvertTo-Json -Depth 10 | ConvertFrom-Json }
            $script:Writes.Add([pscustomobject]@{ Method = $Method; Path = $Path; Body = $copy })
            if ($Method -eq 'POST' -and $Path -eq 'RelationshipDefinitions') { $script:Org[$copy.ReferencingEntity] = New-Relationship $copy.ReferencingEntity $copy.CascadeConfiguration.Delete }
            if ($Method -eq 'PUT') { $script:Org[$copy.ReferencingEntity] = $copy }
            return
        }
        if ($Path -match "^RelationshipDefinitions\(SchemaName='sprk_importbatch_(\w+)_importbatchid'\)") { return ($script:Org[$Matches[1]] | ConvertTo-Json -Depth 5 | ConvertFrom-Json) }
        if ($Path -match "^EntityDefinitions\(LogicalName='(\w+)'\)/ManyToOneRelationships") { return [pscustomobject]@{ value = @($script:Org[$Matches[1]] | Where-Object { $_ }) } }
        if ($Path -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='sprk_importbatchid'\)(/Microsoft)?") {
            if ($Matches[2]) { return [pscustomobject]@{ Targets = @('sprk_importbatch') } }
            if ($script:Org.ContainsKey($Matches[1])) { return [pscustomobject]@{ LogicalName = 'sprk_importbatchid'; AttributeType = 'Lookup' } }
            # A lookup created by the write above becomes visible; one that was never created reads as absent.
            return $null
        }
        if ($Path -match "^EntityDefinitions\(LogicalName='(\w+)'\)\?") { return [pscustomobject]@{ LogicalName = $Matches[1] } }
        throw "The test org does not answer $Path"
    }
}

AfterAll { Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue }

Describe 'Import batch lookup: create and correct (<Script>, <Table>)' -ForEach $script:Cases {
    It 'creates the lookup with Delete = Restrict where it does not exist yet (must-fire)' {
        Initialize-Org
        Invoke-Create $Script $Table
        $posts = @(Get-Writes 'POST')
        $posts.Count | Should -Be 1
        $posts[0].Body.SchemaName | Should -Be "sprk_importbatch_${Table}_importbatchid"
        $posts[0].Body.CascadeConfiguration.Delete | Should -Be 'Restrict'
        Get-Writes 'PUT' | Should -BeNullOrEmpty
    }

    It 'corrects an existing RemoveLink relationship once, changes only Delete, publishes, and does not change it again' {
        Initialize-Org
        $script:Org[$Table] = New-Relationship $Table 'RemoveLink'
        Invoke-Create $Script $Table

        $puts = @(Get-Writes 'PUT')
        $puts.Count | Should -Be 1
        $puts[0].Path | Should -Be "RelationshipDefinitions(id-$Table)"
        $puts[0].Body.CascadeConfiguration.Delete | Should -Be 'Restrict'
        $puts[0].Body.CascadeConfiguration.Archive | Should -Be 'RemoveLink'
        $puts[0].Body.CascadeConfiguration.Assign | Should -Be 'NoCascade'
        $puts[0].Body.'@odata.type' | Should -Be 'Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata'
        $puts[0].Body.PSObject.Properties.Name | Should -Not -Contain '@odata.context'
        $publish = @(Get-Writes 'POST')
        $publish.Count | Should -Be 1
        $publish[0].Path | Should -Be 'PublishXml'
        $publish[0].Body.ParameterXml | Should -Match "<entity>$Table</entity><entity>sprk_importbatch</entity>"
        $State.Changed.Count | Should -Be 1

        Invoke-Create $Script $Table
        @(Get-Writes 'PUT').Count | Should -Be 1
        $State.Changed.Count | Should -Be 1
    }

    It 'publishes on a re-run when the first run changed the relationship but stopped before its publish (must-fire)' {
        Initialize-Org
        $script:Org[$Table] = New-Relationship $Table 'RemoveLink'
        $script:PublishFails = $true
        { Invoke-Create $Script $Table } | Should -Throw '*publish failed*'
        $script:Org[$Table].CascadeConfiguration.Delete | Should -Be 'Restrict'
        Get-Writes 'POST' | Should -BeNullOrEmpty

        $script:PublishFails = $false
        Invoke-Create $Script $Table
        @(Get-Writes 'PUT').Count | Should -Be 1
        $publish = @(Get-Writes 'POST')
        $publish.Count | Should -Be 1
        $publish[0].Path | Should -Be 'PublishXml'
        $publish[0].Body.ParameterXml | Should -Match "<entity>$Table</entity><entity>sprk_importbatch</entity>"
    }

    It 'writes nothing in a dry run and lists the change it would make' {
        Initialize-Org -DryRun
        $script:Org[$Table] = New-Relationship $Table 'RemoveLink'
        Invoke-Create $Script $Table
        $script:Writes | Should -BeNullOrEmpty
        @($State.Changed) | Should -Be @("$Table.sprk_importbatchid delete Restrict")
    }

    It 'does not write a Restrict relationship, and a dry run does not publish it either (must-not-fire)' {
        Initialize-Org
        $script:Org[$Table] = New-Relationship $Table 'Restrict'
        Invoke-Create $Script $Table
        Get-Writes 'PUT' | Should -BeNullOrEmpty
        @(Get-Writes 'POST').Path | Should -Be @('PublishXml')
        $State.Changed.Count | Should -Be 0

        Initialize-Org -DryRun
        $script:Org[$Table] = New-Relationship $Table 'Restrict'
        Invoke-Create $Script $Table
        $script:Writes | Should -BeNullOrEmpty
    }
}

Describe 'Import batch lookup: -Verify (<Script>, <Table>)' -ForEach $script:Cases {
    It 'fails when the live relationship is not Restrict (must-fire)' {
        Initialize-Org
        $script:Org[$Table] = New-Relationship $Table 'RemoveLink'
        Invoke-Verify $Script $Table
        @($script:Reports) | Should -Be @("FAIL $Table.sprk_importbatchid delete behaviour is RemoveLink, expected Restrict")
        $script:Writes | Should -BeNullOrEmpty
    }

    It 'passes when it is Restrict (must-not-fire)' {
        Initialize-Org
        $script:Org[$Table] = New-Relationship $Table 'Restrict'
        Invoke-Verify $Script $Table
        @($script:Reports) | Should -Be @("OK $Table.sprk_importbatchid (delete Restrict)")
    }

    It 'still reports the column MISSING when it does not exist' {
        Initialize-Org
        Invoke-Verify $Script $Table
        @($script:Reports).Count | Should -Be 1
        $script:Reports[0] | Should -BeLike "MISSING $Table.sprk_importbatchid*"
    }
}

Describe 'The shared helpers' {
    It 'never passes a relationship it cannot read' {
        Initialize-Org
        Get-LookupDeleteGap 'sprk_ipright' 'sprk_importbatchid' 'Restrict' | Should -Match 'could not be read'
        { Set-LookupDeleteBehavior -Table 'sprk_ipright' -Column 'sprk_importbatchid' -Behavior 'Restrict' } | Should -Throw '*cannot be read*'
        $script:Writes | Should -BeNullOrEmpty
    }

    It 'leaves an existing relationship alone for a caller that does not pass -EnforceDelete (must-not-fire)' {
        Initialize-Org
        $script:Org['sprk_ipright'] = New-Relationship 'sprk_ipright' 'RemoveLink'
        Set-EbEntity 'sprk_ipright'
        Add-Lookup -Column 'sprk_importbatchid' -SchemaName 'sprk_ImportBatchId' -Target 'sprk_importbatch' -Display 'x' -Description 'x' -DeleteBehavior 'Restrict' 6>$null
        $script:Writes | Should -BeNullOrEmpty
    }
}

Describe 'Solution source: sprk_importbatch.xml' {
    BeforeAll {
        [xml]$x = Get-Content -Raw -LiteralPath (Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Other' 'Relationships' 'sprk_importbatch.xml')
        $script:IpRelationships = @($x.EntityRelationships.EntityRelationship | Where-Object { $_.ReferencingEntityName -like 'sprk_ip*' })
    }

    It 'holds one import batch relationship for each table the five scripts add the lookup to' {
        $expected = 'sprk_ipdesignitem', 'sprk_ipfamily', 'sprk_ipinventor', 'sprk_ipinventorlink', 'sprk_ipownership', 'sprk_iprenewal', 'sprk_ipright', 'sprk_iprightlink', 'sprk_iptrademarkclass'
        @($script:IpRelationships.ReferencingEntityName | Sort-Object) | Should -Be $expected
    }

    It 'has every one of them Delete = Restrict, so an import cannot put RemoveLink back' {
        @($script:IpRelationships | Where-Object CascadeDelete -ne 'Restrict' | ForEach-Object { $_.Name }) | Should -BeNullOrEmpty
    }
}
