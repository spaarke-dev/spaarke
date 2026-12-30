# spaarke-ip-module-r1 task 037b (slice b1): Set-IpWizardRunSchema.ps1 defines sprk_ipwizardrun, the family wizard commit run row. The
# script talks to Dataverse at top level, so this test loads only its pure parts (the column specification, the status labels, the
# table and key, the free-text detector) from the script's syntax tree and runs them on fixtures.
#
# Must-fire: a column named like free text (a title, an abstract, a claim, a note) is a free-text column; a column the writer writes and
# the specification lacks, or the reverse, fails the closed set; a status label order other than the writer's enum fails.
# Must-not-fire: every specification column passes the detector; sprk_name (the primary name the writer sets to the run id) passes.
# ADR-038 class: MAINTAIN (the closed column set, the run id key and the read-only IP role grant are what keeps the run row the
# writer's audit anchor).

BeforeAll {
    $script:Schema = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Set-IpWizardRunSchema.ps1')).Path
    $script:PartySchema = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Set-IpPartySchema.ps1')).Path
    $script:Writer = (Resolve-Path (Join-Path $PSScriptRoot '../../src/server/api/Sprk.Bff.Api/Services/Ip/IpWizardRunWriter.cs')).Path
    $script:Doc = Join-Path $PSScriptRoot '../../docs/data-model/sprk_ipwizardrun.md'
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:Schema, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "parse errors in $($script:Schema): $($errors[0].Message)" }

    $wantFns = 'S', 'Mm', 'Dtm', 'I', 'B', 'C', 'L', 'Test-FreeTextColumn'
    $wantVars = 'Run', 'Right', 'Family', 'StatusLabels', 'FreeTextColumnPattern', 'RunColumns', 'Tables'
    foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        if ($wantFns -contains $f.Name) { . ([scriptblock]::Create(($f.Extent.Text -replace '^function\s+', 'function script:'))) }
    }
    foreach ($a in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        $name = $a.Left.VariablePath.UserPath -replace '^script:', ''
        if ($wantVars -contains $name) { . ([scriptblock]::Create('$script:' + $name + ' = ' + $a.Right.Extent.Text)) }
    }
    $script:Cols = @{}
    foreach ($c in $script:RunColumns) { $script:Cols[$c.N] = $c }
    $script:Text = Get-Content $script:Schema -Raw
    $script:WriterText = Get-Content $script:Writer -Raw
}

Describe 'sprk_ipwizardrun specification: the closed set of columns' {
    It 'holds exactly the columns IpWizardRunWriter writes' {
        $expected = @(
            'sprk_runid', 'sprk_regardingipfamily', 'sprk_basisrightid', 'sprk_action', 'sprk_createdbyperson', 'sprk_completedbyid',
            'sprk_inputs', 'sprk_inputshash', 'sprk_members', 'sprk_membercount', 'sprk_createdcount', 'sprk_status', 'sprk_statusreason',
            'sprk_linkspending', 'sprk_attempts', 'sprk_redrivecount', 'sprk_completedon'
        )
        @($script:RunColumns | ForEach-Object { $_.N } | Sort-Object) | Should -Be @($expected | Sort-Object)
        # The writer's own constants name the same columns (the family column is IpFamilyInvariant.StampColumn; the starter is
        # RecordCreatorPerson.Column, the standard creator-person column).
        $writerCols = @([regex]::Matches($script:WriterText, 'internal const string \w+Column = "(sprk_[a-z]+)"') | ForEach-Object { $_.Groups[1].Value } |
            Where-Object { $_ -notin 'sprk_ipwizardrunid', 'sprk_name' }) + 'sprk_regardingipfamily' + 'sprk_createdbyperson'
        $script:WriterText | Should -Match 'internal const string RequestedByColumn = RecordCreatorPerson\.Column;'
        @($writerCols | Sort-Object -Unique) | Should -Be @($expected | Sort-Object)
    }

    It 'has no landing column (a run is never imported) and no owner, access or secure column' {
        foreach ($n in 'sprk_sourcesystem', 'sprk_sourceid', 'sprk_sourceetag', 'sprk_sourceasof', 'sprk_importbatchid', 'sprk_issecure', 'sprk_accesspermission') {
            $script:Cols.ContainsKey($n) | Should -BeFalse -Because "$n is not a run column"
        }
        $script:Text | Should -Not -Match 'sprk_importbatchid'
    }

    It 'binds the run to its family (required, Restrict) and cites the basis right and the users (RemoveLink)' {
        $f = $script:Cols['sprk_regardingipfamily']
        $f.K | Should -Be 'Lookup'; $f.Target | Should -Be 'sprk_ipfamily'; $f.Level | Should -Be 'SystemRequired'; $f.Delete | Should -Be 'Restrict'
        $b = $script:Cols['sprk_basisrightid']
        $b.Target | Should -Be 'sprk_ipright'; $b.Delete | Should -Be 'RemoveLink'
        foreach ($u in 'sprk_createdbyperson', 'sprk_completedbyid') { $script:Cols[$u].Target | Should -Be 'systemuser'; $script:Cols[$u].Delete | Should -Be 'RemoveLink' }
    }

    It 'keys the row on the run id alone, so one run id names one row in the environment' {
        $script:Tables[0].Keys.Count | Should -Be 1
        $script:Tables[0].Keys[0].Attrs | Should -Be @('sprk_runid')
        $script:Tables[0].Ownership | Should -Be 'UserOwned'
    }

    It 'lists the status labels in the order of the writer''s enum values (100000000 + index)' {
        $script:StatusLabels | Should -Be @('Started', 'Completing', 'Completed', 'Failed')
        $i = 0
        foreach ($label in $script:StatusLabels) {
            $script:WriterText | Should -Match ("\b$label = $(100000000 + $i),")
            $i++
        }
        $script:Cols['sprk_status'].Default | Should -Be 100000000
    }

    It 'sizes the memo columns to the writer''s JSON limit' {
        foreach ($n in 'sprk_inputs', 'sprk_members') { $script:Cols[$n].K | Should -Be 'Memo'; $script:Cols[$n].Max | Should -Be 100000 }
        $script:WriterText | Should -Match 'MaxJsonLength = 100_000;'
    }
}

Describe 'free-text detector (ADR-015: ids, codes, dates and counts only)' {
    It 'fires on <name>' -ForEach @(@{ name = 'sprk_title' }, @{ name = 'sprk_abstract' }, @{ name = 'sprk_claimtext' }, @{ name = 'sprk_inventorname' }, @{ name = 'sprk_note' }, @{ name = 'sprk_description' }) {
        Test-FreeTextColumn $name | Should -BeTrue
    }
    It 'passes every specification column and the primary name' {
        foreach ($c in $script:RunColumns) { Test-FreeTextColumn $c.N | Should -BeFalse -Because $c.N }
        Test-FreeTextColumn 'sprk_name' | Should -BeFalse
    }
}

Describe 'the script is safe by default' {
    It 'is a dry run unless -Apply is passed, and has no probe that writes rows' {
        $script:Text | Should -Match '\$DryRun = -not \$Apply'
        $script:Text | Should -Not -Match '\[switch\]\$Probe'
        # The only POST is the scoped PublishXml (metadata publish); no POST to an entity set, so no row is ever written.
        $posts = @([regex]::Matches($script:Text, "Invoke-Dv[^\r\n]*-Method POST") | ForEach-Object { $_.Value })
        foreach ($p in $posts) { $p | Should -Match "-Path 'PublishXml'" }
    }
}

Describe 'the publish step calls functions that exist (live DEV -Apply: "Publish-EbCustomizations is not recognized")' {
    BeforeAll {
        Import-Module (Join-Path $PSScriptRoot '../../scripts/ebilling/EbillingSchema.psm1') -Force
        $t = $null; $e = $null
        $script:SchemaAst = [System.Management.Automation.Language.Parser]::ParseFile($script:Schema, [ref]$t, [ref]$e)
        $membership = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/common/DataverseSolutionMembership.ps1')).Path
        $mast = [System.Management.Automation.Language.Parser]::ParseFile($membership, [ref]$t, [ref]$e)
        $script:Defined = @($script:SchemaAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object { $_.Name }) +
            @($mast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object { $_.Name })
        $checks = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/common/IpSchemaChecks.ps1')).Path
        $cast = [System.Management.Automation.Language.Parser]::ParseFile($checks, [ref]$t, [ref]$e)
        $script:Defined += @($cast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object { $_.Name })
        function script:Test-CommandResolves([string]$Name) {
            ($script:Defined -contains $Name) -or [bool](Get-Command $Name -ErrorAction SilentlyContinue)
        }
        function script:Get-CommandNames($Ast) {
            @($Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true) |
                ForEach-Object { $_.GetCommandName() } | Where-Object { $_ -and $_ -match '^[A-Za-z]+-[A-Za-z]+$' } | Sort-Object -Unique)
        }
    }
    It 'recognises an undefined helper (must-fire)' {
        Test-CommandResolves 'Publish-EbCustomizations' | Should -BeFalse
    }
    It 'recognises the module and script helpers (must-not-fire)' {
        foreach ($n in 'Invoke-Dv', 'Get-DvOrNull', 'Set-TableAudit', 'Get-DvSolutionMembership', 'Write-Host') { Test-CommandResolves $n | Should -BeTrue -Because $n }
    }
    It 'publishes the table through a PublishXml call to a command that exists' {
        $publish = @($script:SchemaAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.Extent.Text -match "PublishXml" }, $true))
        $publish.Count | Should -BeGreaterThan 0
        foreach ($c in $publish) { Test-CommandResolves $c.GetCommandName() | Should -BeTrue -Because $c.GetCommandName() }
        $publish[0].Extent.Text | Should -Match '<entity>\$Run</entity>'
        $script:Text | Should -Not -Match 'Publish-EbCustomizations'
    }
    It 'calls only commands that are defined, dot-sourced, exported by the module or built in (the whole script)' {
        $missing = @(Get-CommandNames $script:SchemaAst | Where-Object { -not (Test-CommandResolves $_) })
        $missing | Should -BeNullOrEmpty
    }
}

Describe 'IP roles: no privilege on the run table (the BFF reads and writes it as the application; uac-r2 pass 2 K7)' {
    BeforeAll {
        $pt = $null; $pe = $null
        $past = [System.Management.Automation.Language.Parser]::ParseFile($script:PartySchema, [ref]$pt, [ref]$pe)
        $script:PartyVars = @{}
        foreach ($a in $past.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $past }, $false)) {
            $name = $a.Left.VariablePath.UserPath -replace '^script:', ''
            if ($name -in 'ServerWrittenTables', 'CoreTables') { $script:PartyVars[$name] = $a.Right.Extent.Text }
        }
        $script:PartyText = Get-Content $script:PartySchema -Raw
    }
    It 'lists sprk_ipwizardrun as server-written and not as a core table' {
        $script:PartyVars['ServerWrittenTables'] | Should -Match "'sprk_ipwizardrun'"
        $script:PartyVars['CoreTables'] | Should -Not -Match 'sprk_ipwizardrun'
    }
    It 'grants a server-written table nothing: every privilege on it is asserted absent' {
        $script:PartyText | Should -Not -Match "isServerWritten -and \`$v"
        $script:PartyText | Should -Match '\(\$isCore -or \$isEngineCreated -or \$isServerWritten\) -and \$tp.Ownership'
    }
}

Describe 'data-model doc' {
    It 'documents every column' {
        Test-Path $script:Doc | Should -BeTrue
        $doc = Get-Content $script:Doc -Raw
        foreach ($c in $script:RunColumns) { $doc | Should -Match ([regex]::Escape($c.N)) }
        $doc | Should -Match 'sprk_ipwizardrun_runid'
    }
}
