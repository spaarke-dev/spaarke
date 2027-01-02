# spaarke-ip-module-r1 task 060 (FR-21, D-IP-04): Set-IpRenewalSchema.ps1 defines sprk_iprenewal. The script talks to Dataverse at top
# level, so this test loads its pure parts (the column specification, the choice labels and the rule-column detector) from the
# script's syntax tree and runs them on fixtures. The retired period key is tested by running a COPY of the whole script in a child
# pwsh next to a fake EbillingSchema module (an in-memory org that logs every write), so no test reaches an environment.
#
# Must-fire: a column named like a renewal rule, an annuity, a schedule, a term length, a period count or a later period is a
# rule/future-period column (the detector fires on each; the closed column set fails on an extra column); the two engine reference
# columns are the only rule-named columns and only while allowed by name; the R-07 fields, the landing columns, the source key and the
# required members are in the specification with the types the criteria name; -Verify fails while the retired period key exists.
# Must-not-fire: every column the specification holds passes the detector once the two references are allowed; the right's own
# renewal columns pass with their allow-list; sprk_lifecycle (it contains the letters "cycle") is not a rule column; -Verify passes
# without the period key; no run creates it, and only -RemovePeriodKey -Apply deletes it, and nothing else.
# ADR-038 class: MAINTAIN (the closed column set and the detector are what -Verify relies on to keep rules out of this module).

BeforeAll {
    $script:Schema = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Set-IpRenewalSchema.ps1')).Path
    $script:RecordSchema = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Set-IpRecordSchema.ps1')).Path
    $script:Doc = Join-Path $PSScriptRoot '../../docs/data-model/sprk_iprenewal.md'
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:Schema, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "parse errors in $($script:Schema): $($errors[0].Message)" }

    $wantFns = 'S', 'Dt', 'Dtm', 'I', 'B', 'M', 'C', 'L', 'Get-LandingColumns', 'Test-RuleColumn', 'Get-MoneyBaseColumns'
    $wantVars = 'Renewal', 'Right', 'Family', 'DesignItem', 'Invoice', 'Office', 'ImportBatchTable', 'RuleColumnPattern', 'RenewalEngineRefAllowed', 'RightRenewalAllowed',
        'BasisKindLabels', 'DecisionLabels', 'DecisionActorLabels', 'OutcomeLabels', 'PayerKindLabels', 'AmountBasisLabels', 'PipelineLabels', 'EntitySizeLabels',
        'RenewalColumns', 'Tables'
    # Functions first (the column list calls them), then the top-level assignments in source order.
    foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        if ($wantFns -contains $f.Name) { . ([scriptblock]::Create(($f.Extent.Text -replace '^function\s+', 'function script:'))) }
    }
    foreach ($a in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $ast }, $false)) {
        $name = $a.Left.VariablePath.UserPath -replace '^script:', ''
        if ($wantVars -contains $name) { . ([scriptblock]::Create('$script:' + $name + ' = ' + $a.Right.Extent.Text)) }
    }
    $script:Cols = @{}
    foreach ($c in $script:RenewalColumns) { $script:Cols[$c.N] = $c }

    # The entity size labels of the right, read from its own schema script (one value set, not a second opinion).
    $rt = $null; $re = $null
    $rast = [System.Management.Automation.Language.Parser]::ParseFile($script:RecordSchema, [ref]$rt, [ref]$re)
    $script:RightEntitySize = $null
    foreach ($a in $rast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Parent.Parent -eq $rast }, $false)) {
        if (($a.Left.VariablePath.UserPath -replace '^script:', '') -eq 'EntitySizeLabels') { $script:RightEntitySize = @(Invoke-Expression $a.Right.Extent.Text) }
    }
    $script:Text = Get-Content $script:Schema -Raw
}

Describe 'sprk_iprenewal specification: the closed set of columns (design 9.2, R-07, landing contract)' {
    It 'holds exactly these columns, so an extra rule or future-period column fails here' {
        $expected = @(
            # what
            'sprk_rightid', 'sprk_designitemid', 'sprk_classesrenewed', 'sprk_periodnumber', 'sprk_basisdate', 'sprk_basiskind',
            # when (R-07: original due date, manually pinned, due with grant fee, periods covered)
            'sprk_duedate', 'sprk_graceperiodend', 'sprk_instructiondeadline', 'sprk_originalduedate', 'sprk_manuallypinned', 'sprk_duewithgrantfee', 'sprk_periodscovered',
            # decision and outcome
            'sprk_decision', 'sprk_decisionactor', 'sprk_decidedbyid', 'sprk_decidedon', 'sprk_decisionreason', 'sprk_outcome',
            # agent confirmation, payer
            'sprk_agentconfirmation', 'sprk_agentconfirmedby', 'sprk_agentconfirmedon', 'sprk_payerkind', 'sprk_payerreference', 'sprk_paidon',
            # money, pipeline, basis facts
            'sprk_officialfee', 'sprk_servicefee', 'sprk_surcharge', 'sprk_amountbasis', 'sprk_quoteurl', 'sprk_orderurl', 'sprk_invoiceid', 'sprk_pipeline',
            'sprk_entitysizeapplied', 'sprk_claimscount', 'sprk_classordesigncount',
            # engine output reference, office zone (task 064h), creator person (task 063), family stamp, landing
            'sprk_engineruleref', 'sprk_engineruleversion', 'sprk_officetimezone', 'sprk_createdbyperson', 'sprk_regardingipfamily',
            'sprk_sourcesystem', 'sprk_sourceid', 'sprk_sourceetag', 'sprk_sourceasof')
        $actual = @($script:RenewalColumns | ForEach-Object { $_.N })
        @(Compare-Object $expected $actual) | Should -BeNullOrEmpty
        ($actual | Group-Object | Where-Object Count -gt 1) | Should -BeNullOrEmpty
    }

    It 'is one table (no second renewal or schedule table) named sprk_iprenewal' {
        @($script:Tables).Count | Should -Be 1
        $script:Tables[0].Name | Should -Be 'sprk_iprenewal'
    }

    It 'has no column for a later or projected period, and no money other than the three amounts' {
        foreach ($c in $script:RenewalColumns) { $c.N | Should -Not -Match 'next|later|future|project|forecast|following|second|period[0-9]' }
        @($script:RenewalColumns | Where-Object K -eq 'Money' | ForEach-Object { $_.N }) | Should -Be @('sprk_officialfee', 'sprk_servicefee', 'sprk_surcharge')
    }
}

Describe 'R-07 renewal fields (design 9.2 v0.4.3)' {
    It 'outcome is a choice of exactly Paid, Paid by another channel, Not payable, Abandoned, Cancelled, On hold, Not paid' {
        $script:Cols['sprk_outcome'].K | Should -Be 'Local'
        $script:Cols['sprk_outcome'].Labels | Should -Be @('Paid', 'Paid by another channel', 'Not payable', 'Abandoned', 'Cancelled', 'On hold', 'Not paid')
    }
    It 'periods covered is a whole number, original due date a date, manually pinned and due with grant fee are yes/no' {
        $script:Cols['sprk_periodscovered'].K | Should -Be 'Int'
        $script:Cols['sprk_originalduedate'].K | Should -Be 'Date'
        $script:Cols['sprk_manuallypinned'].K | Should -Be 'Bool'
        $script:Cols['sprk_duewithgrantfee'].K | Should -Be 'Bool'
    }
    It 'due date is optional (due with the grant fee has no calendar date)' {
        $script:Cols['sprk_duedate'].K | Should -Be 'Date'
        $script:Cols['sprk_duedate'].ContainsKey('Level') | Should -BeFalse
    }
    It 'agent confirmation has a value, a person and a date' {
        $script:Cols['sprk_agentconfirmation'].K | Should -Be 'Str'
        $script:Cols['sprk_agentconfirmedby'].K | Should -Be 'Str'
        $script:Cols['sprk_agentconfirmedon'].K | Should -Be 'Date'
    }
    It 'the decision actor can record the standing instruction, and the deciding user is a separate optional lookup' {
        $script:Cols['sprk_decisionactor'].Labels | Should -Contain 'Standing instruction'
        $script:Cols['sprk_decidedbyid'].Target | Should -Be 'systemuser'
        $script:Cols['sprk_decidedbyid'].Level | Should -Be 'None'
        $script:Cols['sprk_decision'].Labels | Should -Be @('Undecided', 'Pay', 'Abandon', 'Hold')
    }
    It 'the pipeline has the nine states of design 9.2 and the payer kind the three payers' {
        $script:Cols['sprk_pipeline'].Labels | Should -Be @('Unprocessed', 'Reminder sent', 'Instructed to pay', 'Instructed to abandon', 'Paid, awaiting receipt', 'Receipt received', 'Closed', 'Abandoned', 'Lapsed')
        $script:Cols['sprk_payerkind'].Labels | Should -Be @('Provider', 'Agent', 'In-house')
    }
    It 'the basis kind lists the filing, grant, registration, IR date and the term expiry the engine anchors the next term on' {
        $script:Cols['sprk_basiskind'].Labels | Should -Be @('Filing date', 'Grant date', 'Registration date', 'International registration date', 'Term expiry')
    }
}

Describe 'Global choices (task 010): no local copy of the IP type, lifecycle or ST.27 value sets' {
    It 'has no IP type, lifecycle or ST.27 column of its own' {
        foreach ($n in 'sprk_iptype', 'sprk_lifecycle', 'sprk_st27state', 'sprk_st27stage') { $script:Cols.ContainsKey($n) | Should -BeFalse }
    }
    It 'creates no global choice and binds to none' {
        $script:Text | Should -Not -Match 'GlobalOptionSetDefinitions\)?\s*''?\s*-Method POST'
        $script:Text | Should -Not -Match 'Add-GlobalChoice'
        @($script:RenewalColumns | Where-Object K -eq 'Global') | Should -BeNullOrEmpty
    }
    It 'the entity size applied is the same value set as the right''s entity size' {
        $script:RightEntitySize | Should -Not -BeNullOrEmpty
        $script:Cols['sprk_entitysizeapplied'].Labels | Should -Be $script:RightEntitySize
    }
}

Describe 'Onboarding landing contract and the alternate key' {
    It 'carries source system (50), source id (100), source etag (100) and source as-of (date and time), all optional' {
        $script:Cols['sprk_sourcesystem'].Max | Should -Be 50
        $script:Cols['sprk_sourceid'].Max | Should -Be 100
        $script:Cols['sprk_sourceetag'].Max | Should -Be 100
        $script:Cols['sprk_sourceasof'].K | Should -Be 'DateTime'
        foreach ($n in 'sprk_sourcesystem', 'sprk_sourceid', 'sprk_sourceetag', 'sprk_sourceasof') { $script:Cols[$n].Keys | Should -Not -Contain 'Level' }
    }
    It 'has one alternate key, on source system + source id, and none on a column that is to be field-secured' {
        @($script:Tables[0].Keys).Count | Should -Be 1
        $script:Tables[0].Keys[0].Schema | Should -Be 'sprk_iprenewal_source'
        $script:Tables[0].Keys[0].Attrs | Should -Be @('sprk_sourcesystem', 'sprk_sourceid')
        foreach ($n in 'sprk_rightid', 'sprk_designitemid', 'sprk_periodnumber') { $script:Tables[0].Keys[0].Attrs | Should -Not -Contain $n }
    }
    It 'declares only the source key in the SpaarkeMaster solution source' {
        [xml]$x = Get-Content (Join-Path $PSScriptRoot '../../src/dataverse/solutions/SpaarkeMaster/Entities/sprk_iprenewal/Entity.xml') -Raw
        @($x.SelectNodes('//EntityKeys/EntityKey') | ForEach-Object { $_.Name }) | Should -Be @('sprk_iprenewal_source')
    }
    It 'requires the right and the period but not the design item' {
        $script:Cols['sprk_rightid'].Level | Should -Be 'SystemRequired'
        $script:Cols['sprk_periodnumber'].Level | Should -Be 'SystemRequired'
        $script:Cols['sprk_designitemid'].Level | Should -Be 'None'
        $script:Cols['sprk_periodnumber'].Min | Should -Be 1
    }
    It 'adds the import batch lookup only when onboarding''s table exists, and reports DEFERRED otherwise' {
        $script:ImportBatchTable | Should -Be 'sprk_importbatch'
        $script:Text | Should -Match 'if \(\$importBatchKnown\)'
        $script:Text | Should -Match 'DEFERRED'
    }
    It 'stamps the family on the row (ADR-034) with a plain, non-hierarchical lookup' {
        $script:Cols['sprk_regardingipfamily'].Target | Should -Be 'sprk_ipfamily'
        @($script:RenewalColumns | Where-Object { $_.K -eq 'Lookup' -and $_.Hier }) | Should -BeNullOrEmpty
    }
}

Describe 'The invoice is a lookup to sprk_invoice, not a link column (owner decision 2026-12-11)' {
    It 'declares sprk_invoiceid as a lookup to sprk_invoice, optional, with a RemoveLink delete behaviour and no cascade of its own' {
        $c = $script:Cols['sprk_invoiceid']
        $c.K | Should -Be 'Lookup'
        $c.Target | Should -Be 'sprk_invoice'
        $c.Level | Should -Be 'None'
        $c.Delete | Should -Be 'RemoveLink'
        $c.Rel | Should -Be 'sprk_invoice_iprenewal_invoice'
    }
    It 'has no sprk_invoiceurl column anywhere in the specification, the script or the doc, while the quote and order stay URL text columns' {
        $script:Cols.ContainsKey('sprk_invoiceurl') | Should -BeFalse
        $script:Text | Should -Not -Match 'sprk_invoiceurl'
        (Get-Content $script:Doc -Raw) | Should -Not -Match 'sprk_invoiceurl'
        foreach ($n in 'sprk_quoteurl', 'sprk_orderurl') { $script:Cols[$n].K | Should -Be 'Str'; $script:Cols[$n].Format | Should -Be 'Url' }
    }
    It 'needs sprk_invoice to exist before an -Apply and names it in the prerequisites' {
        $script:Invoice | Should -Be 'sprk_invoice'
        $script:Text | Should -Match '\$need in @\(\$Right, \$Family, \$DesignItem, \$Invoice, ''systemuser''\)'
    }
    It 'has RemoveLink lookups only to the invoice, the deciding user and the creator person; the right, design item and family lookups stay Restrict' {
        @($script:RenewalColumns | Where-Object { $_.K -eq 'Lookup' -and $_.Delete -eq 'RemoveLink' } | ForEach-Object { $_.N } | Sort-Object) | Should -Be @('sprk_createdbyperson', 'sprk_decidedbyid', 'sprk_invoiceid')
        foreach ($n in 'sprk_rightid', 'sprk_designitemid', 'sprk_regardingipfamily') { $script:Cols[$n].Delete | Should -Be 'Restrict' }
    }
}

Describe 'FR-21 rule-column detector' {
    It 'fires on a renewal rule, annuity, schedule, term length, period count, fee table or later-period column (must-fire)' {
        foreach ($name in 'sprk_annuityrule', 'sprk_renewalrule', 'sprk_scheduleid', 'sprk_cycleschedule', 'sprk_termlengthyears', 'sprk_periodcount', 'sprk_nextperiodduedate',
            'sprk_projectedduedate', 'sprk_futureperiods', 'sprk_forecastdate', 'sprk_annuityfeetable', 'sprk_laterperiodnumber') {
            Test-RuleColumn -LogicalName $name -Label '' | Should -BeTrue -Because $name
        }
    }
    It 'fires on a rule-like display label too (must-fire)' {
        Test-RuleColumn -LogicalName 'sprk_x1' -Label 'Annuity Schedule' | Should -BeTrue
    }
    It 'passes every column the specification holds once the two engine reference columns are allowed (must-not-fire)' {
        foreach ($c in $script:RenewalColumns) {
            Test-RuleColumn -LogicalName $c.N -Label $c.D -Allowed $script:RenewalEngineRefAllowed | Should -BeFalse -Because $c.N
        }
    }
    It 'allows exactly two rule-named columns, both plain text references' {
        $script:RenewalEngineRefAllowed | Should -Be @('sprk_engineruleref', 'sprk_engineruleversion')
        foreach ($n in $script:RenewalEngineRefAllowed) { $script:Cols[$n].K | Should -Be 'Str'; $script:Cols[$n].Max | Should -BeLessOrEqual 100 }
        # Without the allow-list the references ARE flagged: the allow-list is by name, not a loophole.
        Test-RuleColumn -LogicalName 'sprk_engineruleref' -Label 'Engine Rule Reference' | Should -BeTrue
    }
    It 'passes the right''s own renewal columns with their allow-list and flags another renewal-named column (must-not-fire / must-fire)' {
        foreach ($n in $script:RightRenewalAllowed) { Test-RuleColumn -LogicalName $n -Label 'Renewal' -Allowed $script:RightRenewalAllowed -AlsoRenewalNamed | Should -BeFalse -Because $n }
        Test-RuleColumn -LogicalName 'sprk_renewalinterval' -Label 'Renewal Interval' -Allowed $script:RightRenewalAllowed -AlsoRenewalNamed | Should -BeTrue
    }
    It 'does not mistake lifecycle (it contains the letters cycle) or a platform base column for a rule (must-not-fire)' {
        Test-RuleColumn -LogicalName 'sprk_lifecycle' -Label 'Lifecycle' -Allowed $script:RightRenewalAllowed -AlsoRenewalNamed | Should -BeFalse
        Test-RuleColumn -LogicalName 'sprk_officialfee_base' -Label 'Official Fee (Base)' | Should -BeFalse
    }
}

Describe 'Platform-generated <name>_base columns of the Money columns (live DEV -Verify, 2026-12-12)' {
    BeforeAll {
        # The negative check's closed set, built the way Read-TableChecks builds it.
        function script:Get-ExtraColumns($Live) {
            $spec = @($script:RenewalColumns | ForEach-Object { $_.N }) + @(Get-MoneyBaseColumns $script:RenewalColumns)
            @($Live | Where-Object { $_ -notin $spec -and $_ -ne 'sprk_name' -and $_ -ne 'sprk_iprenewalid' -and $_ -ne 'sprk_importbatchid' })
        }
    }
    It 'names exactly the _base partner of each declared Money column and nothing broader (must-not-fire)' {
        $money = @($script:RenewalColumns | Where-Object { $_.K -eq 'Money' } | ForEach-Object { $_.N })
        $money | Should -Be @('sprk_officialfee', 'sprk_servicefee', 'sprk_surcharge')
        @(Get-MoneyBaseColumns $script:RenewalColumns) | Should -Be @('sprk_officialfee_base', 'sprk_servicefee_base', 'sprk_surcharge_base')
    }
    It 'does not report the three platform _base columns as drift (must-not-fire)' {
        Get-ExtraColumns @('sprk_officialfee', 'sprk_officialfee_base', 'sprk_servicefee_base', 'sprk_surcharge_base') | Should -BeNullOrEmpty
    }
    It 'still reports a _base column of a column that is not Money, and any other undeclared column (must-fire)' {
        # sprk_claimscount is an Integer: Dataverse makes no _base for it, so a column of that name is drift.
        @(Get-ExtraColumns @('sprk_claimscount_base')) | Should -Be @('sprk_claimscount_base')
        @(Get-ExtraColumns @('sprk_unlisted_base', 'sprk_extra')) | Should -Be @('sprk_unlisted_base', 'sprk_extra')
    }
}

Describe 'Read-Checks must not shadow the Tables specification (live DEV -Verify: "array index evaluated to null")' {
    BeforeAll {
        # PowerShell variable names are case-insensitive: assigning $tables inside a function hides $Tables for the rest of it.
        function script:Get-TablesShadowAssignments([string]$Source) {
            $e = $null; $t = $null
            $a = [System.Management.Automation.Language.Parser]::ParseInput($Source, [ref]$t, [ref]$e)
            @($a.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and
                $n.Left -is [System.Management.Automation.Language.VariableExpressionAst] -and $n.Left.VariablePath.UserPath -ieq 'Tables' }, $true) |
                Where-Object { $p = $_.Parent; while ($p -and $p -isnot [System.Management.Automation.Language.FunctionDefinitionAst]) { $p = $p.Parent }; $null -ne $p })
        }
    }
    It 'detects a case-variant assignment to Tables inside a function (must-fire)' {
        @(Get-TablesShadowAssignments 'function f { $tables = @(1); $x = $Tables[0] }').Count | Should -Be 1
    }
    It 'ignores the top-level specification assignment and other names (must-not-fire)' {
        @(Get-TablesShadowAssignments '$Tables = @(1); function f { $ipTables = @(1) }').Count | Should -Be 0
    }
    It 'has no function in the script that assigns a variable named Tables' {
        @(Get-TablesShadowAssignments (Get-Content $script:Schema -Raw)).Count | Should -Be 0
    }
}

Describe 'The script itself' {
    It 'is a dry run unless -Apply is passed, and writes no plugin, solution ZIP or Custom API' {
        $script:Text | Should -Match '\$DryRun = -not \$Apply'
        $script:Text | Should -Not -Match '(?i)pac solution|ImportSolution|\.zip|sdkmessageprocessingstep[s]?\s*''?\)?\s*-Method POST|Add-PluginStep'
    }
    It 'gives the currency to the platform (no separate currency column) and says so' {
        $script:Cols.ContainsKey('sprk_currency') | Should -BeFalse
        $script:Text | Should -Match 'transactioncurrencyid'
    }
}

Describe 'The retired period key: never created, removed only on request, -Verify fails while it exists' {
    BeforeAll {
        $root = Join-Path $TestDrive 'scripts'
        New-Item -ItemType Directory -Force (Join-Path $root 'ebilling'), (Join-Path $root 'common') | Out-Null
        $script:Copy = Join-Path $root 'Set-IpRenewalSchema.ps1'
        Copy-Item $script:Schema $script:Copy
        $script:OrgFile = Join-Path $TestDrive 'org.json'
        $script:LogFile = Join-Path $TestDrive 'calls.log'

        Copy-Item (Join-Path (Split-Path $script:Schema) 'common' 'IpSchemaChecks.ps1') (Join-Path $root 'common')
        Set-Content (Join-Path $root 'common' 'DataverseSolutionMembership.ps1') -Value @'
function Get-DvSolutionMembership { 'membership' }
function Test-DvInSolution { 'Direct' }
'@
        # The fake org: every metadata read answers from org.json; every write is logged.
        Set-Content (Join-Path $root 'ebilling' 'EbillingSchema.psm1') -Value @'
class EscalationException : System.Exception { EscalationException([string]$m) : base($m) {} }
$script:Org = Get-Content $env:IPR_FAKE_ORG -Raw | ConvertFrom-Json -AsHashtable
function Add-Call([string]$Text) { Add-Content -Path $env:IPR_FAKE_LOG -Value $Text }
function Initialize-EbillingSchema {
    param($EnvironmentUrl, $SolutionUniqueName, [switch]$DryRun, [switch]$UnqualifiedTallies)
    $s = @{ SolutionHeader = @{} }
    foreach ($n in 'Created', 'Changed', 'Skipped', 'Deferred', 'Planned') { $s[$n] = [System.Collections.Generic.List[string]]::new() }
    [pscustomobject]$s
}
function Invoke-Dv {
    param([string]$Path, [string]$Method = 'GET', $Body, [hashtable]$ExtraHeaders, [switch]$NoRetry)
    Add-Call "$Method $Path"
    if ($Path -like 'sdkmessageprocessingsteps*') {
        if ($env:IPR_FAKE_STEPS_STATUS) { $failure = [System.Exception]::new("API error (GET $Path): account some.person@contoso.example"); $failure.Data['Status'] = [int]$env:IPR_FAKE_STEPS_STATUS; throw $failure }
        return [pscustomobject]@{ value = @() }
    }
    if ($Path -match "^EntityDefinitions\(LogicalName='\w+'\)/Keys\?") {
        if ($env:IPR_FAKE_KEYS_STATUS) { $failure = [System.Exception]::new("API error (GET $Path): account some.person@contoso.example"); $failure.Data['Status'] = [int]$env:IPR_FAKE_KEYS_STATUS; throw $failure }
        return [pscustomobject]@{ value = @(Get-Keys) }
    }
    # Every other list of metadata is empty.
    if ($Path -like 'EntityDefinitions*' -and $Method -eq 'GET') { return [pscustomobject]@{ value = @() } }
    if ($Path -like 'http*page2') { return [pscustomobject]@{ value = @($script:Org.rows | Select-Object -Skip 1 | ForEach-Object { [pscustomobject]$_ }) } }
    if ($Path -like 'sprk_iprenewals*') {
        if ($null -eq $script:Org.rows) { return $null }
        $first = [pscustomobject]@{ value = @($script:Org.rows | Select-Object -First 1 | ForEach-Object { [pscustomobject]$_ }) }
        if (@($script:Org.rows).Count -gt 1) { $first | Add-Member -NotePropertyName '@odata.nextLink' -NotePropertyValue 'https://example.invalid/page2' }
        return $first
    }
    if ($Method -eq 'DELETE' -and $Path -match '/Keys\((.+)\)$') { $id = $Matches[1]; $script:Org.keys = @($script:Org.keys | Where-Object { $_.MetadataId -ne $id }) }
}
function Invoke-RestMethod { [pscustomobject]@{ value = @([pscustomobject]@{ solutionid = 'sol'; ismanaged = $false }) } }
function Get-DataverseToken { 'fake' }
function Get-Keys { foreach ($k in $script:Org.keys) { [pscustomobject]$k } }
function Get-Attr($Table, $Column) {
    $c = $script:Org.columns[$Column]
    if ($c) { [pscustomobject]@{ LogicalName = $Column; AttributeType = $c.type; MetadataId = "attr-$Column"; RequiredLevel = [pscustomobject]@{ Value = $c.level }; IsSecured = [bool]$c.secured } }
}
function Get-LookupDeleteGap { }
function Get-PicklistLabels($Table, $Column) { $script:Org.columns[$Column].labels }
function Get-DvOrNull([string]$Path, [int]$Retries) {
    if ($Path -match "Attributes\(LogicalName='(\w+)'\)/Microsoft\.Dynamics\.CRM\.(Lookup|Integer)AttributeMetadata") {
        $c = $script:Org.columns[$Matches[1]]
        return [pscustomobject]@{ Targets = @($c.target); MinValue = $c.min; MaxValue = $c.max }
    }
    if ($Path -match "^EntityDefinitions\(LogicalName='sprk_importbatch'\)") { return $null }
    if ($Path -match "^EntityDefinitions\(LogicalName='sprk_iprenewal'\)(\?\`$select=MetadataId.*)?$") {
        return [pscustomobject]@{ MetadataId = 'table-id'; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name'; IsAuditEnabled = [pscustomobject]@{ Value = $true } }
    }
    [pscustomobject]@{ value = @() }
}
function Test-TableKnown($Table) { $Table -ne 'sprk_importbatch' }
function Add-AlternateKey($Table, $Schema) { Add-Call "KEY $Schema" }
function Format-Tally($Table, $Item) { "$Table.$Item" }
function New-Label { @{} }
function Add-Table { }
function Set-PrimaryNameLength { }
function Set-PrimaryNameRequired { }
function Set-EbEntity { }
function Add-Column { }
function Add-Lookup { }
function Add-LocalChoice { }
function Set-IntegerRequiredLevel { }
function Set-LookupRequiredLevel { }
function New-StringDef { }
function New-MemoDef { }
function New-MoneyDef { }
function New-DateOnlyDef { }
function New-DateTimeDef { }
Export-ModuleMember -Function *
'@

        # A conforming org, built from the specification.
        $type = @{ Str = 'String'; Memo = 'Memo'; Date = 'DateTime'; DateTime = 'DateTime'; Int = 'Integer'; Bool = 'Boolean'; Money = 'Money'; Local = 'Picklist'; Lookup = 'Lookup' }
        $script:FakeColumns = @{ transactioncurrencyid = @{ type = 'Lookup'; level = 'None' } }
        foreach ($c in $script:RenewalColumns) {
            $script:FakeColumns[$c.N] = @{ type = $type[$c.K]; level = $(if ($c.Level) { $c.Level } else { 'None' }); target = $c.Target; min = $c.Min; max = $c.Max; labels = $c.Labels; secured = $false }
        }
        $script:SourceKey = @{ SchemaName = 'sprk_iprenewal_source'; KeyAttributes = @('sprk_sourceid', 'sprk_sourcesystem'); EntityKeyIndexStatus = 'Active'; MetadataId = 'key-source' }
        $script:PeriodKey = @{ SchemaName = 'sprk_iprenewal_rightperiod'; KeyAttributes = @('sprk_designitemid', 'sprk_periodnumber', 'sprk_rightid'); EntityKeyIndexStatus = 'Active'; MetadataId = 'key-period' }

        function script:Invoke-Schema([string[]]$Switches, [object[]]$Keys, [string[]]$Secured = @(), $Rows = $null) {
            foreach ($n in $script:FakeColumns.Keys) { $script:FakeColumns[$n].secured = $n -in $Secured }
            @{ keys = @($Keys); columns = $script:FakeColumns; rows = $Rows } | ConvertTo-Json -Depth 6 | Set-Content $script:OrgFile
            Set-Content $script:LogFile -Value $null
            $env:IPR_FAKE_ORG = $script:OrgFile; $env:IPR_FAKE_LOG = $script:LogFile
            try { $out = & (Get-Process -Id $PID).Path -NoProfile -NonInteractive -File $script:Copy -EnvironmentUrl 'https://example.invalid' @Switches 2>&1 | Out-String; $code = $LASTEXITCODE }
            finally { Remove-Item Env:IPR_FAKE_ORG, Env:IPR_FAKE_LOG }
            $calls = @(Get-Content $script:LogFile | Where-Object { $_ })
            @{ Exit = $code; Out = $out; Writes = @($calls | Where-Object { $_ -notlike 'GET *' }) }
        }
    }

    It '-Verify fails, naming the key, while the period key exists and everything else conforms (must-fire)' {
        $r = Invoke-Schema @('-Verify') @($script:SourceKey, $script:PeriodKey)
        $r.Exit | Should -Be 1 -Because $r.Out
        $r.Out | Should -Match 'FAIL \(1\):'
        $r.Out | Should -Match 'FAIL\s+key sprk_iprenewal_rightperiod exists'
        $r.Writes | Should -BeNullOrEmpty
    }
    It '-Verify passes without the period key and still checks the source key (must-not-fire)' {
        $r = Invoke-Schema @('-Verify') @($script:SourceKey)
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'OK\s+key sprk_iprenewal_rightperiod is absent'
        $r.Out | Should -Match 'OK\s+key sprk_iprenewal_source on .*index Active'
        $r.Writes | Should -BeNullOrEmpty
    }
    It '-Verify still fails when the source key is missing (must-fire)' {
        $r = Invoke-Schema @('-Verify') @()
        $r.Exit | Should -Be 1 -Because $r.Out
        $r.Out | Should -Match 'MISSING\s+key sprk_iprenewal_source'
    }
    It '-Verify fails, with the status only, when the plug-in steps cannot be read (must-fire)' {
        $env:IPR_FAKE_STEPS_STATUS = '403'
        try { $r = Invoke-Schema @('-Verify') @($script:SourceKey) } finally { Remove-Item Env:IPR_FAKE_STEPS_STATUS }
        $r.Exit | Should -Be 1 -Because $r.Out
        $r.Out | Should -Match 'FAIL \(1\):'
        $r.Out | Should -Match 'FAIL\s+checking the plugin steps of sprk_iprenewal failed: HTTP 403'
        $r.Out | Should -Not -Match 'no plugin step registered|some\.person'
        $r.Writes | Should -BeNullOrEmpty
    }
    It '-Verify does not say that the period key is absent when the keys cannot be read (must-fire)' {
        $env:IPR_FAKE_KEYS_STATUS = '403'
        try { $r = Invoke-Schema @('-Verify') @($script:SourceKey) } finally { Remove-Item Env:IPR_FAKE_KEYS_STATUS }
        $r.Exit | Should -Be 1 -Because $r.Out
        $r.Out | Should -Match 'FAIL\s+reading the alternate keys of sprk_iprenewal failed: HTTP 403'
        $r.Out | Should -Not -Match 'is absent|some\.person'
        $r.Writes | Should -BeNullOrEmpty
    }
    It '-Verify reports whether the three columns are field-secured as information, never as a failure' {
        $r = Invoke-Schema @('-Verify') @($script:SourceKey) @('sprk_rightid')
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'INFO\s+sprk_iprenewal\.sprk_rightid field-secured: yes'
        $r.Out | Should -Match 'INFO\s+sprk_iprenewal\.sprk_designitemid field-secured: no'
        $r.Out | Should -Match 'INFO\s+sprk_iprenewal\.sprk_periodnumber field-secured: no'
    }
    It 'a default run (dry run) neither creates nor deletes the period key' {
        foreach ($keys in @(, @($script:SourceKey)) + @(, @($script:SourceKey, $script:PeriodKey))) {
            $r = Invoke-Schema @() $keys
            $r.Exit | Should -Be 0 -Because $r.Out
            @($r.Writes | Where-Object { $_ -notlike 'KEY sprk_iprenewal_source' }) | Should -BeNullOrEmpty
        }
    }
    It '-Apply creates no period key where it is absent' {
        $r = Invoke-Schema @('-Apply') @($script:SourceKey)
        $r.Exit | Should -Be 0 -Because $r.Out
        @($r.Writes | Where-Object { $_ -like 'KEY *' }) | Should -Be @('KEY sprk_iprenewal_source')
        @($r.Writes | Where-Object { $_ -like 'DELETE *' }) | Should -BeNullOrEmpty
    }
    It '-Apply without the opt-in never deletes the period key, and its checks fail while it exists' {
        $r = Invoke-Schema @('-Apply') @($script:SourceKey, $script:PeriodKey)
        $r.Exit | Should -Be 1 -Because $r.Out
        @($r.Writes | Where-Object { $_ -like 'DELETE *' }) | Should -BeNullOrEmpty
        @($r.Writes | Where-Object { $_ -like 'KEY *' }) | Should -Be @('KEY sprk_iprenewal_source')
    }
    It '-RemovePeriodKey without -Apply is a dry run' {
        $r = Invoke-Schema @('-RemovePeriodKey') @($script:SourceKey, $script:PeriodKey)
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD DELETE alternate key sprk_iprenewal_rightperiod'
        $r.Writes | Should -BeNullOrEmpty
    }
    It '-RemovePeriodKey -Apply deletes only the period key, publishes, and creates nothing' {
        $r = Invoke-Schema @('-RemovePeriodKey', '-Apply') @($script:SourceKey, $script:PeriodKey)
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Writes | Should -Be @("DELETE EntityDefinitions(LogicalName='sprk_iprenewal')/Keys(key-period)", 'POST PublishXml')
    }
    It '-RemovePeriodKey -Apply deletes nothing and still publishes when the key is already gone (completes an interrupted run)' {
        $r = Invoke-Schema @('-RemovePeriodKey', '-Apply') @($script:SourceKey)
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'sprk_iprenewal_rightperiod is not present'
        $r.Writes | Should -Be @('POST PublishXml')
    }
    It 'refuses -RemovePeriodKey together with -Verify or -Probe' {
        foreach ($mode in '-Verify', '-Probe') {
            $r = Invoke-Schema @('-RemovePeriodKey', $mode) @($script:SourceKey, $script:PeriodKey)
            $r.Exit | Should -Not -Be 0
            $r.Out | Should -Match 'is its own mode'
            $r.Writes | Should -BeNullOrEmpty
        }
    }

    Context '-CheckRowIds: every renewal row must have its computed id' {
        BeforeAll {
            # RowIdOf compiled from the C# source itself, so the script's function cannot drift from it.
            $cs = Get-Content (Join-Path $PSScriptRoot '../../src/server/shared/Spaarke.Dataverse/Ip/IpRenewalRowId.cs') -Raw
            $body = [regex]::Match($cs, '(?s)public (static Guid RowIdOf\(.*?\n    \})')
            $body.Success | Should -BeTrue
            Add-Type -TypeDefinition "using System; using System.Globalization; using System.Security.Cryptography; using System.Text; public static class IprRowId { public $($body.Groups[1].Value) }"
            . ([scriptblock]::Create(([regex]::Match($script:Text, '(?s)function Get-ComputedRowId.*?\n\}').Value -replace '^function ', 'function script:')))
            $script:RightA = [guid]'11111111-2222-4333-8444-555555555555'
            $script:DesignA = [guid]'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee'
            function script:Row($Right, $Design, $Period, $Id) {
                @{ sprk_iprenewalid = "$(if ($Id) { $Id } else { [IprRowId]::RowIdOf($Right, $Design, $Period) })"; _sprk_rightid_value = "$Right"; _sprk_designitemid_value = $(if ($Design) { "$Design" }); sprk_periodnumber = $Period }
            }
        }
        It 'computes the id the shared C# class computes, with and without a design item' {
            foreach ($period in 1, 3, 20, 200) {
                Get-ComputedRowId $script:RightA $null $period | Should -Be ([IprRowId]::RowIdOf($script:RightA, $null, $period))
                Get-ComputedRowId $script:RightA $script:DesignA $period | Should -Be ([IprRowId]::RowIdOf($script:RightA, $script:DesignA, $period))
            }
        }
        It 'passes when every row has its computed id, on every page, and when there are no rows (must-not-fire)' {
            $r = Invoke-Schema @('-CheckRowIds') @($script:SourceKey) -Rows @((Row $script:RightA $null 3), (Row $script:RightA $script:DesignA 1))
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'Renewal rows: 2\. With another id than the computed one: 0'
            $r.Writes | Should -BeNullOrEmpty
            $r = Invoke-Schema @('-CheckRowIds') @($script:SourceKey) -Rows @()
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'Renewal rows: 0\.'
        }
        It 'fails with the count when a row on a later page has another id, right, design item or period (must-fire)' {
            $good = Row $script:RightA $null 3
            $id = $good.sprk_iprenewalid
            $rows = @($good, (Row $script:RightA $null 4 $id), (Row $script:DesignA $null 3 $id), (Row $script:RightA $script:DesignA 3 $id), (Row $script:RightA $null 5 ([guid]::NewGuid())))
            $r = Invoke-Schema @('-CheckRowIds') @($script:SourceKey) -Rows $rows
            $r.Exit | Should -Be 1 -Because $r.Out
            $r.Out | Should -Match 'Renewal rows: 5\. With another id than the computed one: 4'
            $r.Out | Should -Not -Match $id
            $r.Writes | Should -BeNullOrEmpty
        }
        It 'fails, never passes, when the rows could not be read' {
            $r = Invoke-Schema @('-CheckRowIds') @($script:SourceKey)
            $r.Exit | Should -Not -Be 0
            $r.Out | Should -Not -Match 'PASS'
        }
        It 'is its own mode' {
            $r = Invoke-Schema @('-CheckRowIds', '-Apply') @($script:SourceKey) -Rows @()
            $r.Exit | Should -Not -Be 0
            $r.Out | Should -Match 'is its own mode'
            $r.Writes | Should -BeNullOrEmpty
        }
    }
}

Describe 'Data-model doc' {
    It 'states that only the next period is a row and later periods are projected (FR-21, design 9.3)' {
        $script:Doc | Should -Exist
        $doc = Get-Content $script:Doc -Raw
        $doc | Should -Match '(?i)only the next period'
        $doc | Should -Match '(?i)projected'
        $doc | Should -Match '(?i)no renewal or annuity rule'
    }
    It 'documents every column of the specification' {
        $doc = Get-Content $script:Doc -Raw
        foreach ($c in $script:RenewalColumns) { $doc | Should -Match ([regex]::Escape($c.N)) -Because $c.N }
    }
}
