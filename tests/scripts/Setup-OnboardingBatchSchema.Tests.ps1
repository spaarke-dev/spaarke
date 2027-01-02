# tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 011: scripts/dataverse/Setup-OnboardingBatchSchema.ps1 against a fake, stateful Dataverse
# (tests/scripts/fixtures/Invoke-OnboardingBatchSchemaAgainstFake.ps1, a child process, no network, no authentication). They prove:
#   - the mode switches: a dry run unless -Apply; -Apply with -DryRun or -VerifyOnly is refused before any call;
#   - the final Verify step really checks what the run planned (a wrong cascade, a wrong type after a create);
#   - section D (task 036a), the Decision Record subject lookup;
#   - the D-ON-23 amendment: the Baselining status, the policy / count / time columns and the four field-secured person lookups are
#     created on the first run and nothing is left to do on the second; a dry run writes nothing; every conflicting existing item
#     (another label at 100000010, a column of another type, a lookup to another table, the migration identity in a profile by a refused route,
#     a processingjob person column that is missing) exits 2 before any write;
#   - -VerifyOnly (D-242, the customer stamp after the SpaarkeMaster export): read calls only; passes on a complete world, fails loudly
#     (exit 1, every missing item listed) on any missing column, option, secured lookup or permission row, and works on a non-DEV URL;
#   - section G (task 046), the Decision Record's budget subjects and the record type row of sprk_budgetrevision, only behind its switch;
#   - -RecordTypeRowOnly: that row alone in an existing environment, with its refusals, its stop cases and its read-back;
#   - section F (task 041), the Baselined option of sprk_signal.sprk_resolutiontype, only behind its switch.
#
# Pester 3.4 under pwsh 7 (not Windows PowerShell 5.1, not Pester 6):  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingBatchSchema.ps1'
$script:CustomerUrl = 'https://customer1.crm.dynamics.com'

# Column auditing (owner decision 2026-12-08) is part of the world "as planned": the fake starts the ten audited lookups ON (-Audited)
# unless the caller passes -AuditOff (DEV today), so every older test keeps asserting what it always did. -AuditOffKey 'table.column'
# starts ONE audited lookup off.
function Invoke-AgainstFake([string]$Scenario, [switch]$IncludeDecisionRecordLookup, [switch]$IncludeStoredFile, [switch]$AuditOff, [string]$AuditOffKey = '', [int]$Runs = 1, [switch]$Apply, [switch]$DryRun, [switch]$VerifyOnly, [switch]$MigrationClientId, [string]$Url = '', [switch]$IncludeSignalBaselinedValue, [string]$SignalWorld = 'Five', [switch]$IncludeDecisionRecordBudgetLookups, [string]$BudgetWorld = 'Absent', [switch]$RecordTypeRowOnly, [switch]$NoUrl, [string]$EnvUrl = '') {
    $fixture = Join-Path $PSScriptRoot 'fixtures/Invoke-OnboardingBatchSchemaAgainstFake.ps1'
    $extra = @(
        if ($IncludeDecisionRecordLookup) { '-IncludeDecisionRecordLookup' }
        if ($IncludeStoredFile) { '-IncludeStoredFile' }
        if ($IncludeSignalBaselinedValue) { '-IncludeSignalBaselinedValue' }
        '-SignalWorld'; $SignalWorld
        if ($IncludeDecisionRecordBudgetLookups) { '-IncludeDecisionRecordBudgetLookups' }
        '-BudgetWorld'; $BudgetWorld
        if (-not $AuditOff) { '-Audited' }
        if ($AuditOffKey) { '-AuditOffKey'; $AuditOffKey }
        if ($Apply) { '-Apply' }
        if ($DryRun) { '-DryRun' }
        if ($VerifyOnly) { '-VerifyOnly' }
        if ($MigrationClientId) { '-MigrationClientId' }
        if ($Url) { '-Url'; $Url }
        if ($RecordTypeRowOnly) { '-RecordTypeRowOnly' }
        if ($NoUrl) { '-NoUrl' }
        if ($EnvUrl) { '-EnvUrl'; $EnvUrl }
    )
    $raw = (& pwsh -NoProfile -File $fixture -ScriptPath $script:ScriptPath -Scenario $Scenario -Runs $Runs @extra 2>&1 | Out-String)
    $text = [regex]::Replace($raw, "\x1b\[[0-9;]*m", '')
    $exit = [regex]::Match($text, 'RUNNER-EXIT: (-?\d+)').Groups[1].Value
    $writes = [regex]::Match($text, 'RUNNER-NONGET: (\d+)').Groups[1].Value
    $drReads = [regex]::Match($text, 'RUNNER-DRLOOKUPREADS: (\d+)').Groups[1].Value
    # The text of run n (the script's own output between the run markers).
    $runText = @{}
    foreach ($m in [regex]::Matches($text, '(?s)RUNNER-RUN-BEGIN: (\d+)(.*?)RUNNER-RUN-\1-EXIT')) { $runText[[int]$m.Groups[1].Value] = $m.Groups[2].Value }
    return [pscustomobject]@{ Text = $text; Exit = $exit; Writes = $writes; DecisionLookupReads = $drReads; RunText = $runText }
}

function Get-RunExit($r, [int]$n) { return [regex]::Match($r.Text, "RUNNER-RUN-$n-EXIT: (-?\d+)").Groups[1].Value }
function Get-RunWrites($r, [int]$n) { return [regex]::Match($r.Text, "RUNNER-RUN-$n-NONGET: (\d+)").Groups[1].Value }
function Get-RunPublished($r, [int]$n) { return [regex]::Match($r.Text, "RUNNER-RUN-$n-PUBLISHED: (.*)").Groups[1].Value.Trim() }
function Get-RunAuditPuts($r, [int]$n) { return [regex]::Match($r.Text, "RUNNER-RUN-$n-AUDITPUTS: (\d+)").Groups[1].Value }

# The ten audited lookups (owner decision 2026-12-08), in the script's order, as the fake names them (table.column).
$script:AuditedKeys = @(
    'sprk_importbatch.sprk_approval', 'sprk_importbatch.sprk_crosswalksignoff', 'sprk_importbatch.sprk_createdbyperson', 'sprk_importbatch.sprk_stagedby',
    'sprk_importbatch.sprk_releasedby', 'sprk_importbatch.sprk_rolledbackby', 'sprk_importbatch.sprk_triggerpolicyrequestedby', 'sprk_processingjob.sprk_importbatch', 'sprk_storedfile.sprk_importbatch',
    'sprk_decisionrecord.sprk_regardingimportbatch'
)

$script:PersonColumns = @('sprk_createdbyperson', 'sprk_stagedby', 'sprk_releasedby', 'sprk_rolledbackby', 'sprk_triggerpolicyrequestedby')
# name, type: what the amendment adds to sprk_importbatch (the data model: docs/data-model/sprk_importbatch.md).
$script:AddedColumns = @(
    @('sprk_triggerpolicyrequest', 'Memo'), @('sprk_triggerpolicy', 'Memo'), @('sprk_triggerpolicyhash', 'String'),
    @('sprk_flaggedrowcount', 'Integer'), @('sprk_baselinedcount', 'Integer'), @('sprk_willraisecount', 'Integer'), @('sprk_baselinepasscompletedon', 'DateTime'),
    @('sprk_createdbyperson', 'Lookup'), @('sprk_stagedby', 'Lookup'), @('sprk_releasedby', 'Lookup'), @('sprk_rolledbackby', 'Lookup'), @('sprk_triggerpolicyrequestedby', 'Lookup')
)

Describe 'the script text' {
    $text = Get-Content -LiteralPath $script:ScriptPath -Raw

    It 'copies Expect from the shared state, as the sibling schema scripts do' {
        $text | Should Match '\$script:Expect\s*=\s*\$State\.Expect'
    }

    It 'declares the status labels as ONE single-line list ending in the appended Baselining (the C# enum test parses this line)' {
        $text | Should Match "(?m)^\`$BatchStatusLabels = @\('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back', 'Baselining'\)\s*$"
    }

    It 'has no four-eyes column (four-eyes is server config, D-ON-18)' {
        $text | Should Not Match "(?i)'sprk_\w*eyes\w*'"
        $text | Should Not Match '(?i)Schema\s*=\s*''sprk_\w*Eyes'
    }

    It 'names the processingjob person columns it only verifies' {
        $text | Should Match '\$JobPersonColumns = @\(''sprk_createdbyperson'', ''sprk_initiatedby''\)'
    }
}

Describe 'mode switches: nothing is written without -Apply' {
    function Get-Calls($r) { return [regex]::Match($r.Text, 'RUNNER-CALLS: (\d+)').Groups[1].Value }

    It 'with no mode switch is a dry run: writes nothing, and says so first and last' {
        $r = Invoke-AgainstFake 'Legacy'
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        (($r.RunText[1] -split "`r?`n" | Select-Object -First 6) -join "`n") | Should Match 'Mode\s+: DRY-RUN \(the default'
        $r.RunText[1] | Should Match "DRY RUN: nothing was written\. -Apply writes, after the owner's OK\."
        $r.Text | Should Match 'WOULD CREATE sprk_triggerpolicy'
        $r.Text | Should Match 'Summary: WOULD CREATE \d+, WOULD CHANGE \d+'
        $r.Text | Should Not Match '(?-i)\b(CREATED|CHANGED|INSERTED|DONE)\b'
        $r.Text | Should Not Match 'Summary: created|customizations published'
    }

    It 'with no mode switch does not say an existing table was completed' {
        $r = Invoke-AgainstFake 'Ok'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'ALREADY EXISTS - WOULD BE verified and completed'
    }

    It 'with -Apply writes' {
        $r = Invoke-AgainstFake 'Legacy' -Apply
        $r.Exit | Should Be '0'
        [int]$r.Writes | Should BeGreaterThan 0
        $r.Text | Should Match 'Mode\s+: APPLY'
        $r.Text | Should Match 'customizations published'
        $r.Text | Should Not Match 'DRY RUN: nothing was written'
    }

    It 'with -DryRun writes nothing' {
        $r = Invoke-AgainstFake 'Legacy' -DryRun
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
    }

    It 'refuses -Apply with <Other>, with no call' -TestCases @(@{ Other = '-DryRun' }, @{ Other = '-VerifyOnly' }) {
        param($Other)
        $with = @{ $Other.TrimStart('-') = $true }
        $r = Invoke-AgainstFake 'Legacy' -Apply @with
        $r.Exit | Should Be '2'
        Get-Calls $r | Should Be '0'
        $r.Text | Should Match 'REFUSED - nothing was read or written'
    }

    It 'counts the calls of a run that is not refused (control)' {
        [int](Get-Calls (Invoke-AgainstFake 'Ok' -DryRun)) | Should BeGreaterThan 0
    }
}

Describe 'the Verify step (LIVE run against the fake Dataverse)' {
    It 'passes on the world the script plans (exit 0, nothing written, columns checked)' {
        $r = Invoke-AgainstFake 'Ok' -Apply
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'all columns, options, lookups and field security read back as planned'
        $r.Text | Should Match 'Nothing to create or change'
    }

    It 'fails (exit 1) when an existing lookup has the wrong delete behaviour' {
        $r = Invoke-AgainstFake 'BadCascade' -Apply
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match "sprk_importbatch\.sprk_approval delete behaviour is 'Cascade', expected RemoveLink"
    }

    It 'fails (exit 1) when a created column reads back with the wrong type' {
        $r = Invoke-AgainstFake 'WrongTypeAfterCreate' -Apply
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match 'sprk_importbatch\.sprk_failurecode is Memo, expected String'
    }
}

# spaarke-data-onboarding-r1 task 036a: section D, the Decision Record subject lookup sprk_regardingimportbatch (behind
# -IncludeDecisionRecordLookup; Delete and Archive RemoveLink, the rest NoCascade).
Describe 'section D: the Decision Record subject lookup (-IncludeDecisionRecordLookup)' {
    It 'is SKIPPED without the switch and reads nothing about the lookup' {
        $r = Invoke-AgainstFake 'Ok' -Apply
        $r.Exit | Should Be '0'
        $r.Text | Should Match 'SKIPPED\s+section D is off'
        $r.DecisionLookupReads | Should Be '0'
    }

    It 'with the switch, passes Verify on the world as planned (exit 0, nothing written, the lookup read)' {
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeDecisionRecordLookup
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'skipped\s+sprk_regardingimportbatch \(exists, Lookup -> sprk_importbatch\)'
        $r.Text | Should Match 'all columns, options, lookups and field security read back as planned'
        [int]$r.DecisionLookupReads | Should BeGreaterThan 0
    }

    It 'with the switch, fails (exit 1) when the lookup''s Archive cascade is not RemoveLink' {
        $r = Invoke-AgainstFake 'BadDecisionArchive' -Apply -IncludeDecisionRecordLookup
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match "sprk_decisionrecord\.sprk_regardingimportbatch cascade Archive is 'NoCascade', expected RemoveLink"
    }

    It 'declares the *_reginvoice cascade shape in the script text' {
        $text = Get-Content -LiteralPath $script:ScriptPath -Raw
        $text | Should Match "Delete = 'RemoveLink'; Archive = 'RemoveLink'"
        $text | Should Match "-RelSchema 'sprk_decisionrecord_regimportbatch' -Target \`$Batch"
    }
}

# Task 046: section G, the budget and budget revision lookups of sprk_decisionrecord and the record type row of sprk_budgetrevision.
Describe 'section G: the budget subjects of a Decision Record (-IncludeDecisionRecordBudgetLookups)' {
    $table = 'sprk_decisionrecord'
    function Get-Reads($r, [string]$of) { return [regex]::Match($r.Text, "RUNNER-${of}READS: (\d+)").Groups[1].Value }
    function Get-Planned([string]$text) { return @([regex]::Matches($text, 'WOULD (CREATE|SET|INSERT|SECURE) (?!\d)([^\r\n]+)') | ForEach-Object { $_.Value.Trim() }) }
    function Get-Sent([string]$text, [string]$what) { return @([regex]::Matches($text, "RUNNER-${what}: (\{.*\})") | ForEach-Object { $_.Groups[1].Value | ConvertFrom-Json }) }

    It 'is SKIPPED without the switch and reads nothing about its items' {
        $r = Invoke-AgainstFake 'Ok' -Apply
        $r.Exit | Should Be '0'
        $r.Text | Should Match 'SKIPPED\s+section G is off'
        Get-Reads $r 'BUDGET' | Should Be '0'
    }

    It 'a dry run lists exactly the two lookups with their auditing, and the record type row; it writes nothing and touches no Signal table' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordBudgetLookups -DryRun
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $cascade = ', custom cascade: delete RemoveLink, assign/share/unshare/reparent NoCascade/NoCascade/NoCascade/NoCascade'
        (Get-Planned $r.Text) -join '|' | Should BeExactly (@(
                "WOULD CREATE sprk_regardingbudget (Lookup -> sprk_budget$cascade)"
                "WOULD CREATE sprk_regardingbudgetrevision (Lookup -> sprk_budgetrevision$cascade)"
                "WOULD CREATE sprk_recordtype_ref[sprk_budgetrevision] ('Budget Revision')"
                "WOULD SET auditing on $table.sprk_regardingbudget (after the create)"
                "WOULD SET auditing on $table.sprk_regardingbudgetrevision (after the create)") -join '|')
        Get-Reads $r 'SIGNAL' | Should Be '0'
        $r.Text | Should Match 'Summary: WOULD CREATE 3, WOULD CHANGE 2'
    }

    Context 'a live run on the world without them, twice' {
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeDecisionRecordBudgetLookups -Runs 2

        It 'the first run creates and audits them, and the verify step passes' {
            Get-RunExit $r 1 | Should Be '0'
            Get-RunWrites $r 1 | Should Be '6'   # two lookups, the row, two audit updates, the publish
            $r.RunText[1] | Should Match 'Summary: created 3, changed 2'
            $r.RunText[1] | Should Match 'all columns, options, lookups and field security read back as planned'
            foreach ($c in 'sprk_regardingbudget', 'sprk_regardingbudgetrevision') { $r.Text | Should Match "RUNNER-AUDIT: $table\.$c on" }
            Get-RunPublished $r 1 | Should Not Match 'sprk_signal'
            Get-Reads $r 'SIGNAL' | Should Be '0'
        }

        It 'sends the names, targets and cascade of the list' {
            $sent = Get-Sent $r.RunText[1] 'RELATIONSHIP'
            $sent.Count | Should Be 2
            ($sent | ForEach-Object { "$($_.SchemaName) $($_.ReferencingEntity).$($_.Lookup.SchemaName) -> $($_.ReferencedEntity)" }) -join '|' | Should BeExactly (
                "sprk_decisionrecord_regbudget $table.sprk_RegardingBudget -> sprk_budget|sprk_decisionrecord_regbudgetrevision $table.sprk_RegardingBudgetRevision -> sprk_budgetrevision")
            foreach ($s in $sent) {
                (@($s.CascadeConfiguration.PSObject.Properties | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ',') |
                    Should BeExactly 'Archive=RemoveLink,Assign=NoCascade,Delete=RemoveLink,Merge=NoCascade,Reparent=NoCascade,RollupView=NoCascade,Share=NoCascade,Unshare=NoCascade'
            }
        }

        It 'sends one record type row, without a record number field' {
            $sent = Get-Sent $r.RunText[1] 'RECORDTYPE'
            $sent.Count | Should Be 1
            $sent[0].sprk_recordlogicalname | Should BeExactly 'sprk_budgetrevision'
            $sent[0].sprk_recordtypecode | Should BeExactly 'BDRV'
            $sent[0].sprk_regardingfield | Should BeExactly 'sprk_regardingbudgetrevision'
            $sent[0].sprk_regardingrecordnumberfield | Should Be $null
        }

        It 'the second run changes nothing' {
            Get-RunExit $r 2 | Should Be '0'
            Get-RunWrites $r 2 | Should Be '0'
            $r.RunText[2] | Should Match 'Nothing to create or change'
        }
    }

    It 'stops before any write on <World>' -TestCases @(
        @{ World = 'TwoRows'; Why = '2 sprk_recordtype_ref rows name sprk_budgetrevision' }
        @{ World = 'OtherRow'; Why = 'has other values \(sprk_regardingrecordnumberfield\)' }
        @{ World = 'InactiveRow'; Why = 'has other values \(statecode\)' }
        @{ World = 'OtherTarget'; Why = "sprk_regardingbudget already exists as a lookup to 'sprk_matter'" }
        @{ World = 'CodeElsewhere'; Why = 'found by name or code BDRV\) has other values \(sprk_recordlogicalname, ' }
    ) {
        param($World, $Why)
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeDecisionRecordBudgetLookups -BudgetWorld $World
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match $Why
    }

    It '-VerifyOnly passes on the complete world, read calls only (must-not-fire)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordBudgetLookups -BudgetWorld 'Present' -VerifyOnly -Url $script:CustomerUrl
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'VERIFY-ONLY OK: every item exists as planned'
    }

    It '-VerifyOnly names every missing item (must-fire)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordBudgetLookups -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        foreach ($m in "$table\.sprk_regardingbudget", "$table\.sprk_regardingbudgetrevision", 'sprk_recordtype_ref\[sprk_budgetrevision\]') { $r.Text | Should Match "- $m\s" }
    }

    It '-VerifyOnly fails on another cascade (must-fire)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordBudgetLookups -BudgetWorld 'BadArchive' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Text | Should Match "$table\.sprk_regardingbudgetrevision cascade Archive is 'NoCascade', expected RemoveLink"
    }

    It '-VerifyOnly fails when one of them is not audited (must-fire)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordBudgetLookups -BudgetWorld 'Present' -AuditOffKey "$table.sprk_regardingbudget" -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'VERIFY-ONLY FAILED: 1 item\(s\)'
        $r.Text | Should Match "- $table\.sprk_regardingbudget auditing"
    }
}

# Task 046: the row alone, for an existing environment that gets the columns by solution import.
Describe '-RecordTypeRowOnly: the record type row of sprk_budgetrevision alone' {
    $row = 'sprk_recordtype_ref[sprk_budgetrevision]'
    function Invoke-RowOnly([string]$World, [switch]$Apply, [switch]$DryRun, [switch]$VerifyOnly, [int]$Runs = 1) {
        return Invoke-AgainstFake 'Ok' -RecordTypeRowOnly -Url $script:CustomerUrl -BudgetWorld $World -Apply:$Apply -DryRun:$DryRun -VerifyOnly:$VerifyOnly -Runs $Runs
    }
    function Get-Reads($r) { return @([regex]::Matches($r.Text, 'RUNNER-READ: ([^\r\n]+)') | ForEach-Object { $_.Groups[1].Value.Trim() }) }
    function Get-Calls($r) { return [regex]::Match($r.Text, 'RUNNER-CALLS: (\d+)').Groups[1].Value }
    $columnRead = "EntityDefinitions\(LogicalName='sprk_decisionrecord'\)/Attributes\(LogicalName='sprk_regardingbudgetrevision'\)"

    It 'a dry run in another environment says it would create the row, and writes nothing' {
        $r = Invoke-RowOnly 'ColumnsOnly'
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $head = ($r.RunText[1].Trim() -split "`r?`n" | Select-Object -First 3) -join "`n"
        $head | Should Match 'Environment : https://customer1\.crm\.dynamics\.com'
        $head | Should Match 'Mode\s+: DRY-RUN \(the default'
        $r.Text | Should Match "WOULD CREATE $([regex]::Escape($row))"
        $r.Text | Should Match 'DRY RUN: nothing was written'
        $reads = @(Get-Reads $r)
        $reads.Count | Should Be 2
        $reads[0] | Should Match $columnRead
        $reads[1] | Should Match "^sprk_recordtype_refs\?.*sprk_recordlogicalname eq 'sprk_budgetrevision' or sprk_recordtypecode eq 'BDRV'$"
    }

    Context '-Apply, twice' {
        $r = Invoke-RowOnly 'ColumnsOnly' -Apply -Runs 2

        It 'the first run sends exactly one POST of the row and nothing else, after it named the environment' {
            Get-RunExit $r 1 | Should Be '0'
            Get-RunWrites $r 1 | Should Be '1'
            Get-RunPublished $r 1 | Should Be ''
            @([regex]::Matches($r.RunText[1], 'RUNNER-RECORDTYPE: ')).Count | Should Be 1
            $r.RunText[1] | Should Match '(?s)Environment : https://customer1.*Mode\s+: APPLY.*RUNNER-RECORDTYPE: .*CREATED .*read back'
        }

        It 'sends the same values as the provisioning seed row of sprk_budgetrevision' {
            $seeder = Join-Path $repoRoot 'src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/DataverseWebApiRecordTypeSeeder.cs'
            $line = @(Get-Content -LiteralPath $seeder | Where-Object { $_ -match 'new RecordTypeSeedItem\("sprk_budgetrevision",' })
            $line.Count | Should Be 1
            # The seed's constructor order: logical name, type name, display name, code, display name field, regarding field, number field.
            $seed = @([regex]::Matches(($line[0] -replace '^.*?RecordTypeSeedItem\(', ''), '"([^"]*)"|\bnull\b') | ForEach-Object { if ($_.Groups[1].Success) { $_.Groups[1].Value } else { '<null>' } })
            $columns = 'sprk_recordlogicalname', 'sprk_recordtypename', 'sprk_recorddisplayname', 'sprk_recordtypecode', 'sprk_recorddisplaynamefield', 'sprk_regardingfield', 'sprk_regardingrecordnumberfield'
            $sent = [regex]::Match($r.RunText[1], 'RUNNER-RECORDTYPE: (\{.*\})').Groups[1].Value | ConvertFrom-Json
            (@($sent.PSObject.Properties.Name | Sort-Object) -join ',') | Should BeExactly (@($columns | Sort-Object) -join ',')
            (@($columns | ForEach-Object { if ($null -eq $sent.$_) { '<null>' } else { $sent.$_ } }) -join '|') | Should BeExactly ($seed -join '|')
        }

        It 'the second run writes nothing' {
            Get-RunExit $r 2 | Should Be '0'
            Get-RunWrites $r 2 | Should Be '0'
            $r.RunText[2] | Should Match "exists\s+$([regex]::Escape($row))"
        }
    }

    It 'a dry run on an existing row says it exists' {
        $r = Invoke-RowOnly 'Present' -DryRun
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "exists\s+$([regex]::Escape($row))"
        $r.Text | Should Not Match 'WOULD CREATE'
    }

    It 'stops with exit 2 and writes nothing on <World> (<Mode>)' -TestCases @(
        @{ World = 'TwoRows'; Mode = 'Apply'; Why = '2 sprk_recordtype_ref rows name sprk_budgetrevision or use the code BDRV' }
        @{ World = 'OtherRow'; Mode = 'Apply'; Why = 'has other values \(sprk_regardingrecordnumberfield\)' }
        @{ World = 'InactiveRow'; Mode = 'Apply'; Why = 'has other values \(statecode\)' }
        @{ World = 'CodeElsewhere'; Mode = 'Apply'; Why = 'found by name or code BDRV\) has other values \(sprk_recordlogicalname, ' }
        @{ World = 'TwoRows'; Mode = 'DryRun'; Why = '2 sprk_recordtype_ref rows' }
        @{ World = 'InactiveRow'; Mode = 'VerifyOnly'; Why = 'has other values \(statecode\)' }
    ) {
        param($World, $Mode, $Why)
        $switches = @{ $Mode = $true }
        $r = Invoke-RowOnly $World @switches
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match $Why
    }

    It 'exits 1 when the row does not read back as exactly one matching row (<World>)' -TestCases @(
        @{ World = 'NotKept'; Why = 'does not read back as one matching row: no row is found' }
        @{ World = 'StoredTwice'; Why = 'does not read back as one matching row: 2 sprk_recordtype_ref rows' }
    ) {
        param($World, $Why)
        $r = Invoke-RowOnly $World -Apply
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '1'
        $r.Text | Should Match $Why
        $r.Text | Should Not Match 'Nothing was changed'
        $r.Text | Should Not Match '(?-i)\bCREATED\b'
    }

    It 'refuses an environment without the column: exit 2, one metadata read, no write' {
        $r = Invoke-RowOnly 'Absent' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'has no column sprk_regardingbudgetrevision in https://customer1\.crm\.dynamics\.com; import the solution first'
        $reads = @(Get-Reads $r)
        $reads.Count | Should Be 1
        $reads[0] | Should Match $columnRead
    }

    It '-VerifyOnly exits 1 when the row is missing, and 0 when it is there' {
        $missing = Invoke-RowOnly 'ColumnsOnly' -VerifyOnly
        $missing.Exit | Should Be '1'
        $missing.Writes | Should Be '0'
        $missing.Text | Should Match "VERIFY-ONLY FAILED: $([regex]::Escape($row)) is missing"
        $there = Invoke-RowOnly 'Present' -VerifyOnly
        $there.Exit | Should Be '0'
        $there.Writes | Should Be '0'
    }

    It 'refuses without -DataverseUrl on the command line, also with $env:DATAVERSE_URL set (<Env>): exit 2, no call' -TestCases @(
        @{ Env = '' }
        @{ Env = 'https://customer1.crm.dynamics.com' }
    ) {
        param($Env)
        $r = Invoke-AgainstFake 'Ok' -RecordTypeRowOnly -NoUrl -EnvUrl $Env -BudgetWorld 'ColumnsOnly' -Apply
        $r.Exit | Should Be '2'
        Get-Calls $r | Should Be '0'
        $r.Text | Should Match 'REFUSED - nothing was read or written: -RecordTypeRowOnly needs -DataverseUrl'
    }

    It 'refuses a URL that is not an https environment URL: exit 2, no call' {
        $r = Invoke-AgainstFake 'Ok' -RecordTypeRowOnly -Url 'http://customer1.crm.dynamics.com' -BudgetWorld 'ColumnsOnly' -Apply
        $r.Exit | Should Be '2'
        Get-Calls $r | Should Be '0'
        $r.Text | Should Match 'is not an https environment URL'
    }

    It 'refuses together with <Switch>: exit 2, no call' -TestCases @(
        @{ Switch = 'IncludeStoredFile' }
        @{ Switch = 'IncludeDecisionRecordLookup' }
        @{ Switch = 'IncludeDecisionRecordBudgetLookups' }
        @{ Switch = 'IncludeSignalBaselinedValue' }
        @{ Switch = 'MigrationClientId' }
    ) {
        param($Switch)
        $other = @{ $Switch = $true }
        $r = Invoke-AgainstFake 'Ok' -RecordTypeRowOnly -Url $script:CustomerUrl -BudgetWorld 'ColumnsOnly' -Apply @other
        $r.Exit | Should Be '2'
        Get-Calls $r | Should Be '0'
        $r.Text | Should Match 'REFUSED - nothing was read or written: -RecordTypeRowOnly runs alone'
    }

    It 'still refuses -Apply with -DryRun: exit 2, no call' {
        $r = Invoke-RowOnly 'ColumnsOnly' -Apply -DryRun
        $r.Exit | Should Be '2'
        Get-Calls $r | Should Be '0'
    }

    It 'without the switch the script still creates items only in DEV (must-not-fire)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordBudgetLookups -BudgetWorld 'ColumnsOnly' -Url $script:CustomerUrl -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'creates items only in https://spaarkedev1\.crm\.dynamics\.com'
    }
}

# spaarke-data-onboarding-r1 task 011, D-ON-23 amendment. The Legacy world is the batch table as the script created it BEFORE the
# amendment: ten statuses, none of the new columns, none of the person lookups.
Describe 'D-ON-23 amendment: a live run on the pre-amendment world, twice' {
    $r = Invoke-AgainstFake 'Legacy' -Apply -Runs 2
    $first = $r.RunText[1]
    $second = $r.RunText[2]

    It 'the first run succeeds and writes' {
        Get-RunExit $r 1 | Should Be '0'
        [int](Get-RunWrites $r 1) | Should BeGreaterThan 0
    }

    It 'the second run exits 0, writes nothing and reports nothing to do' {
        Get-RunExit $r 2 | Should Be '0'
        Get-RunWrites $r 2 | Should Be '0'
        $second | Should Match 'Nothing to create or change'
        $second | Should Match 'Summary: created 0, changed 0'
        $second | Should Match 'nothing changed - no publish'
    }

    It 'inserts Baselining 100000010 as one option insert, and 100000000 to 100000009 are unchanged' {
        $first | Should Match "INSERTED option 100000010 'Baselining' on sprk_importbatch\.sprk_batchstatus"
        $second | Should Match "skipped\s+sprk_batchstatus \(exists, choice with 11 options\)"
        ([regex]::Matches($r.Text, 'RUNNER-WRITE: POST .*InsertOptionValue')).Count | Should Be 0   # the last run (the second) wrote nothing
        $statuses = @([regex]::Matches($r.Text, 'RUNNER-STATUS: (\d+=[^\r\n]+)') | ForEach-Object { $_.Groups[1].Value.Trim() })
        ($statuses -join ',') | Should Be '100000000=Draft,100000001=Staged,100000002=Validated,100000003=Approved,100000004=Loading,100000005=Loaded,100000006=Verified,100000007=Released,100000008=Failed,100000009=Rolled back,100000010=Baselining'
    }

    foreach ($c in $script:AddedColumns) {
        It "creates $($c[0]) as $($c[1])" {
            $first | Should Match "CREATED\s+$($c[0]) \($($c[1])"
            $r.Text | Should Match "RUNNER-ATTR: sprk_importbatch\.$($c[0]) $($c[1])"
        }
    }

    It 'creates the five person lookups to systemuser with RemoveLink, field-secured, in the first run' {
        foreach ($p in $script:PersonColumns) {
            $first | Should Match "CREATED\s+$p \(Lookup -> systemuser\)"
            $first | Should Match "DONE\s+secured sprk_importbatch\.$p"
            $r.Text | Should Match "RUNNER-ATTR: sprk_importbatch\.$p Lookup secured"
        }
    }

    It 'grants the writer profile read/create/update and the reader profile read, on each person lookup and nowhere else' {
        foreach ($p in $script:PersonColumns) {
            $r.Text | Should Match "RUNNER-PERM: Spaarke BFF-Managed Field Writers sprk_importbatch\.$p 4/4/4"
            $r.Text | Should Match "RUNNER-PERM: Spaarke BFF-Managed Field Readers sprk_importbatch\.$p 4/0/0"
        }
        ([regex]::Matches($r.Text, 'RUNNER-PERM: ')).Count | Should Be 10
    }

    It 'creates no column for four-eyes' {
        $r.Text | Should Not Match '(?i)RUNNER-ATTR: \S*eyes'
    }

    It 'verifies the processingjob person columns without creating them' {
        $first | Should Match 'sprk_processingjob\.sprk_createdbyperson present \(lookup -> systemuser; verified only\)'
        $first | Should Match 'sprk_processingjob\.sprk_initiatedby present \(lookup -> systemuser; verified only\)'
        $first | Should Not Match 'CREATED\s+sprk_initiatedby'
        $first | Should Not Match 'WOULD CREATE sprk_initiatedby'
    }
}

Describe 'D-ON-23 amendment: -DryRun on the pre-amendment world' {
    $r = Invoke-AgainstFake 'Legacy' -DryRun

    It 'makes no write call and exits 0' {
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
    }

    It 'lists Baselining, the policy / count / time columns, the five person lookups and their field security' {
        $r.Text | Should Match "WOULD INSERT option 100000010 'Baselining'"
        foreach ($c in $script:AddedColumns) { $r.Text | Should Match "WOULD CREATE $($c[0]) \($($c[1])" }
        foreach ($p in $script:PersonColumns) {
            $r.Text | Should Match "WOULD SECURE sprk_importbatch\.$p after it is created, then grant: Spaarke BFF-Managed Field Writers \(read=4 create=4 update=4\); Spaarke BFF-Managed Field Readers \(read=4 create=0 update=0\)"
        }
        $r.Text | Should Match 'Summary: WOULD CREATE \d+, WOULD CHANGE \d+'
    }

    It 'leaves the world as it was (ten statuses, no new column)' {
        $r.Text | Should Not Match 'RUNNER-STATUS: 100000010'
        $r.Text | Should Not Match 'RUNNER-ATTR: sprk_importbatch\.sprk_stagedby'
    }
}

Describe 'D-ON-23 amendment: an existing status column with only the ten original values (all other columns present)' {
    $r = Invoke-AgainstFake 'NoBaselining' -Apply -Runs 2

    It 'inserts only the option on the first run (no column is created) and finds nothing on the second' {
        Get-RunExit $r 1 | Should Be '0'
        $r.RunText[1] | Should Match "INSERTED option 100000010 'Baselining'"
        $r.RunText[1] | Should Not Match '(?-i)CREATED\s+sprk_'
        $r.RunText[1] | Should Match 'Summary: created 1, changed 0'
        Get-RunExit $r 2 | Should Be '0'
        Get-RunWrites $r 2 | Should Be '0'
        $r.RunText[2] | Should Match 'Nothing to create or change'
    }
}

Describe 'D-ON-23 amendment: conflicts exit 2 before any write' {
    It 'refuses 100000010 pre-seeded with another label' {
        $r = Invoke-AgainstFake 'BaseliningTaken' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "ESCALATION: sprk_importbatch\.sprk_batchstatus value 100000010 is already taken by 'Archived', not 'Baselining'"
    }

    It 'refuses the label Baselining at another value' {
        $r = Invoke-AgainstFake 'BaseliningElsewhere' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "already has the label 'Baselining' at value 100000011, not 100000010"
    }

    It 'refuses an existing new column of the wrong type, and changes nothing' {
        $r = Invoke-AgainstFake 'ExistingTypeWrong' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'sprk_importbatch\.sprk_triggerpolicyhash exists as Integer, expected String'
    }

    It 'refuses an existing person lookup that targets another table' {
        $r = Invoke-AgainstFake 'PersonWrongTarget' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "sprk_importbatch\.sprk_stagedby is a lookup to 'contact', expected systemuser"
    }

    It 'refuses a missing processingjob person column and never creates it' {
        $r = Invoke-AgainstFake 'JobPersonMissing' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'sprk_processingjob\.sprk_initiatedby does not exist'
        $r.Text | Should Match 'this script never creates it'
    }

    It 'refuses a processingjob person column of the wrong type' {
        $r = Invoke-AgainstFake 'JobPersonWrongType' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'sprk_processingjob\.sprk_createdbyperson exists as String, expected a lookup to systemuser'
    }

    It 'refuses a permission row that differs from the plan, and does not change it' {
        $r = Invoke-AgainstFake 'WrongPermission' -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'Spaarke BFF-Managed Field Readers on sprk_importbatch\.sprk_releasedby is read=4 create=4 update=4; expected read=4 create=0 update=0'
    }

    It 'refuses on the writer profile, whatever page shows it: <Scenario>' -TestCases @(
        @{ Scenario = 'WriterHumanLater'; Why = "'Spaarke BFF-Managed Field Writers' has a HUMAN member 'A person'" }
        @{ Scenario = 'WriterMembersCut'; Why = "the members of 'Spaarke BFF-Managed Field Writers' could not be read completely .*FAKE: 403 members, page 2" }
        @{ Scenario = 'WriterMembersNoList'; Why = "the members of 'Spaarke BFF-Managed Field Writers' could not be read completely .*it holds no list" }
        @{ Scenario = 'WriterTeamsCut'; Why = "the members of 'Spaarke BFF-Managed Field Writers' could not be read completely .*it holds no list" }
    ) {
        param($Scenario, $Why)
        $r = Invoke-AgainstFake $Scenario -Apply
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match $Why
    }

    # The rule is scripts/dataverse/OnboardingFieldSecurity.psm1's, shared with Setup-OnboardingBatchSecurity.ps1.
    $routes = @(
        @{ Scenario = 'MigrationOnWriter'; Why = "holds 'Spaarke BFF-Managed Field Writers' as a direct member" }
        @{ Scenario = 'MigrationByWriterTeam'; Why = "holds 'Spaarke BFF-Managed Field Writers' through the team 'Main unit'" }
        @{ Scenario = 'MigrationOnReader'; Why = "holds 'Spaarke BFF-Managed Field Readers' as a direct member" }
        @{ Scenario = 'MigrationByOtherUnit'; Why = "holds 'Spaarke BFF-Managed Field Readers' through 'Other unit', the default team of another business unit" }
        @{ Scenario = 'MigrationByPlainTeam'; Why = "holds 'Spaarke BFF-Managed Field Readers' through the team 'Plain team', which is no default Owner team" }
        @{ Scenario = 'MigrationByTwoTeams'; Why = "holds 'Spaarke BFF-Managed Field Readers' through 2 teams" }
        @{ Scenario = 'MigrationReaderWrites'; Why = 'the profile gives more than read on sprk_matter\.sprk_elsewhere \(create=0 update=4\)' }
        @{ Scenario = 'MigrationReaderEmpty'; Why = "the profile's permissions were not read" }
        @{ Scenario = 'MigrationTeamsUnread'; Why = 'how the migration identity reaches the profiles could not be read' }
    )
    It 'refuses the migration identity in <Scenario>' -TestCases $routes {
        param($Scenario, $Why)
        $r = Invoke-AgainstFake $Scenario -Apply -MigrationClientId
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "the migration identity"
        $r.Text | Should Match $Why
    }

    It 'accepts the reader profile through the default team of its own business unit (must-not-fire)' {
        $r = Invoke-AgainstFake 'MigrationByTeam' -Apply -MigrationClientId
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "only as a member of its own business unit's default team"
    }

    It 'accepts the reads of sprk_stagedby and sprk_rolledbackby that Setup-OnboardingBatchSecurity.ps1 gives, and leaves them (must-not-fire)' {
        $r = Invoke-AgainstFake 'MigrationReaderRow' -Apply -MigrationClientId
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        foreach ($c in 'sprk_stagedby', 'sprk_rolledbackby') { $r.Text | Should Match "RUNNER-PERM: Spaarke Onboarding Migration Field Readers sprk_importbatch\.$c 4/0/0" }
        (Invoke-AgainstFake 'MigrationReaderRow' -VerifyOnly).Exit | Should Be '0'
    }

    It 'does not refuse when the migration identity holds neither profile (must-not-fire)' {
        $r = Invoke-AgainstFake 'Ok' -Apply -MigrationClientId
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
    }
}

Describe 'D-ON-23 amendment: a live run completes an existing person lookup that is not secured or not granted' {
    It 'secures an unsecured person lookup and grants both profiles' {
        $r = Invoke-AgainstFake 'UnsecuredPerson' -Apply
        $r.Exit | Should Be '0'
        $r.Text | Should Match 'DONE\s+secured sprk_importbatch\.sprk_stagedby'
        $r.Text | Should Match 'RUNNER-ATTR: sprk_importbatch\.sprk_stagedby Lookup secured'
        $r.Text | Should Match 'RUNNER-PERM: Spaarke BFF-Managed Field Writers sprk_importbatch\.sprk_stagedby 4/4/4'
        $r.Text | Should Match 'RUNNER-PERM: Spaarke BFF-Managed Field Readers sprk_importbatch\.sprk_stagedby 4/0/0'
    }

    It 'grants a missing writer row' {
        $r = Invoke-AgainstFake 'MissingPermission' -Apply
        $r.Exit | Should Be '0'
        $r.Text | Should Match 'DONE\s+granted Spaarke BFF-Managed Field Writers on sprk_importbatch\.sprk_rolledbackby'
        $r.Text | Should Match 'RUNNER-PERM: Spaarke BFF-Managed Field Writers sprk_importbatch\.sprk_rolledbackby 4/4/4'
    }

    # A column that is secured without its grants is closed to the BFF, and an update can be stored although its answer is an error.
    It 'sends the unsecuring update after a securing one that fails: <Scenario>' -TestCases @(
        @{ Scenario = 'SecuringTimesOut'; Why = 'The operation has timed out' }
        @{ Scenario = 'SecuringRefused'; Why = 'the securing update is refused' }
    ) {
        param($Scenario, $Why)
        $r = Invoke-AgainstFake $Scenario -Apply
        $r.Exit | Should Be '1'
        $r.Text | Should Match "FAIL\s+securing sprk_importbatch\.sprk_stagedby or granting its profiles failed: .*$Why"
        $r.Text | Should Match 'REVERTED sprk_importbatch\.sprk_stagedby is NOT field-secured again'
        $r.Text | Should Not Match 'RUNNER-ATTR: sprk_importbatch\.sprk_stagedby Lookup secured'
        $r.Text | Should Not Match 'RECOVERY REQUIRED|RUNNER-PERM: .* sprk_importbatch\.sprk_stagedby '
    }

    It 'asks for recovery when the unsecuring update is refused or not confirmed: <Scenario>' -TestCases @(
        @{ Scenario = 'UnsecuringRefused'; Why = 'the unsecuring update is refused' }
        @{ Scenario = 'UnsecuringNotKept'; Why = 'does not read back as IsSecured=False' }
        @{ Scenario = 'GrantNotUndone'; Why = 'does not read back as IsSecured=False' }
    ) {
        param($Scenario, $Why)
        $r = Invoke-AgainstFake $Scenario -Apply
        $r.Exit | Should Be '1'
        $r.Text | Should Match "RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_stagedby may be secured WITHOUT its grants: .*$Why"
        $r.Text | Should Match 'RUNNER-ATTR: sprk_importbatch\.sprk_stagedby Lookup secured'
        $r.Text | Should Not Match 'REVERTED'
    }
}

# The 2026-12-08 DEV apply created the batch table with the entity set Dataverse derives ('sprk_importbatchs'); the C#
# StoredFileSchema pins 'sprk_importbatches'. The script now sets it, so a re-run corrects it.
Describe 'entity set name: the batch table is addressed as sprk_importbatches' {
    It 'a live run sets the derived name, and a second run finds nothing to do' {
        $r = Invoke-AgainstFake 'DerivedEntitySet' -Apply -Runs 2
        Get-RunExit $r 1 | Should Be '0'
        $r.RunText[1] | Should Match 'CHANGED\s+sprk_importbatch entity set sprk_importbatchs -> sprk_importbatches'
        Get-RunWrites $r 1 | Should Be '2'   # the table definition PUT, then the publish that follows any change
        Get-RunExit $r 2 | Should Be '0'
        Get-RunWrites $r 2 | Should Be '0'
        $r.RunText[2] | Should Match 'skipped\s+sprk_importbatch entity set already sprk_importbatches'
    }

    It 'a dry run reports the change and writes nothing' {
        $r = Invoke-AgainstFake 'DerivedEntitySet' -DryRun
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "WOULD SET entity set name of sprk_importbatch 'sprk_importbatchs' -> sprk_importbatches"
    }

    It '-VerifyOnly fails on the derived name and writes nothing (must-fire)' {
        $r = Invoke-AgainstFake 'DerivedEntitySet' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        $r.Text | Should Match '- sprk_importbatch entity set'
    }

    It 'leaves a correct name alone (must-not-fire)' {
        $r = Invoke-AgainstFake 'Ok' -Apply
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'skipped\s+sprk_importbatch entity set already sprk_importbatches'
    }
}

# D-242: after the DEV apply the SpaarkeMaster export carries everything; a customer stamp imports it and runs -VerifyOnly.
Describe '-VerifyOnly (D-242): the customer stamp after the SpaarkeMaster export' {
    It 'passes on a complete world: exit 0, read calls only (must-not-fire)' {
        $r = Invoke-AgainstFake 'Ok' -VerifyOnly
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'Mode\s+: VERIFY-ONLY'
        $r.Text | Should Match 'VERIFY-ONLY OK: every item exists as planned'
        $r.Text | Should Match 'Nothing to create or change'
    }

    It 'passes on a complete world in a non-DEV environment, where the create path is refused' {
        $ok = Invoke-AgainstFake 'Ok' -VerifyOnly -Url $script:CustomerUrl
        $ok.Exit | Should Be '0'
        $ok.Writes | Should Be '0'
        $live = Invoke-AgainstFake 'Ok' -Apply -Url $script:CustomerUrl
        $live.Exit | Should Be '2'
        $live.Writes | Should Be '0'
        $live.Text | Should Match 'creates items only in https://spaarkedev1\.crm\.dynamics\.com'
        $live.Text | Should Match 'Use -VerifyOnly to check another environment'
    }

    It 'fails loudly, listing every missing item, on the pre-amendment world, and creates nothing (must-fire)' {
        $r = Invoke-AgainstFake 'Legacy' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'VERIFY-ONLY FAILED: \d+ item\(s\) are missing'
        $r.Text | Should Match 'sprk_importbatch\.sprk_batchstatus=100000010'
        foreach ($c in $script:AddedColumns) { $r.Text | Should Match "- sprk_importbatch\.$($c[0])\s" }
        $r.Text | Should Not Match 'RUNNER-ATTR: sprk_importbatch\.sprk_stagedby'
        $r.Text | Should Not Match 'VERIFY-ONLY OK'
    }

    It 'fails when one column is missing (must-fire)' {
        $r = Invoke-AgainstFake 'MissingColumn' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'VERIFY-ONLY FAILED: 1 item\(s\)'
        $r.Text | Should Match '- sprk_importbatch\.sprk_willraisecount'
    }

    It 'fails when only the Baselining option is missing from an existing status column (must-fire)' {
        $r = Invoke-AgainstFake 'NoBaselining' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'VERIFY-ONLY FAILED: 1 item\(s\)'
        $r.Text | Should Match '- sprk_importbatch\.sprk_batchstatus=100000010'
    }

    It 'fails when a person lookup is not field-secured (must-fire)' {
        $r = Invoke-AgainstFake 'UnsecuredPerson' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        $r.Text | Should Match '- secure sprk_importbatch\.sprk_stagedby'
    }

    It 'fails when a profile permission row is missing (must-fire)' {
        $r = Invoke-AgainstFake 'MissingPermission' -VerifyOnly
        $r.Exit | Should Be '1'
        $r.Writes | Should Be '0'
        $r.Text | Should Match '- field permission Spaarke BFF-Managed Field Writers on sprk_importbatch\.sprk_rolledbackby'
    }

    It 'still exits 2 for a conflicting item, and a missing processingjob person column' {
        (Invoke-AgainstFake 'BaseliningTaken' -VerifyOnly).Exit | Should Be '2'
        $j = Invoke-AgainstFake 'JobPersonMissing' -VerifyOnly
        $j.Exit | Should Be '2'
        $j.Writes | Should Be '0'
    }

    It 'with the Decision Record switch, reads the lookup and fails on a wrong cascade (the deep checks run, read-only)' {
        $ok = Invoke-AgainstFake 'Ok' -VerifyOnly -IncludeDecisionRecordLookup
        $ok.Exit | Should Be '0'
        [int]$ok.DecisionLookupReads | Should BeGreaterThan 0
        $bad = Invoke-AgainstFake 'BadDecisionArchive' -VerifyOnly -IncludeDecisionRecordLookup
        $bad.Exit | Should Be '1'
        $bad.Writes | Should Be '0'
        $bad.Text | Should Match "sprk_decisionrecord\.sprk_regardingimportbatch cascade Archive is 'NoCascade', expected RemoveLink"
    }

    It 'declares the switch in the script text' {
        $text = Get-Content -LiteralPath $script:ScriptPath -Raw
        $text | Should Match '\[switch\]\$VerifyOnly'
    }
}

# Owner decision 2026-12-08: the ten lookups the script creates are audited at the column level (section E). The fake starts them OFF
# with -AuditOff (DEV today); the helper starts them ON otherwise.
Describe 'column auditing of the lookups (section E)' {
    It 'declares the audited list once, with the person lookups taken from $PersonLookups' {
        $text = Get-Content -LiteralPath $script:ScriptPath -Raw
        $text | Should Match '(?m)^\$AuditedLookups = @\('
        $text | Should Match 'ForEach-Object \{ @\{ Table = \$Batch; Column = \$_\.Column'
        $text | Should Match "Table = \`$StoredFile; Column = \`$Batch; Section = 'C'"
        $text | Should Match "Table = \`$Decision; Column = \`$DecisionBatchLookup; Section = 'D'"
    }

    Context 'a live run on the world as DEV is today (all ten off), twice' {
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeStoredFile -IncludeDecisionRecordLookup -AuditOff -Runs 2
        $first = $r.RunText[1]
        $second = $r.RunText[2]

        It 'the first run exits 0 and turns auditing on with exactly ten audit PUTs (plus the publish)' {
            Get-RunExit $r 1 | Should Be '0'
            Get-RunAuditPuts $r 1 | Should Be '10'
            Get-RunWrites $r 1 | Should Be '11'   # ten lookup PUTs, then the publish that follows any change
            foreach ($k in $script:AuditedKeys) { $first | Should Match "CHANGED\s+$([regex]::Escape($k)) auditing off -> on" }
            $first | Should Match 'Summary: created 0, changed 10'
        }

        It 'publishes the tables whose only change was a column audit (processingjob, storedfile, decisionrecord)' {
            $first | Should Match 'customizations published \(sprk_importbatch, sprk_processingjob, sprk_decisionrecord, sprk_storedfile'
        }

        It 'leaves all ten on, and the verify step passes' {
            foreach ($k in $script:AuditedKeys) { $r.Text | Should Match "RUNNER-AUDIT: $([regex]::Escape($k)) on" }
            $first | Should Match 'all columns, options, lookups and field security read back as planned'
        }

        It 'the second run makes zero audit writes and skips all ten' {
            Get-RunExit $r 2 | Should Be '0'
            Get-RunAuditPuts $r 2 | Should Be '0'
            Get-RunWrites $r 2 | Should Be '0'
            foreach ($k in $script:AuditedKeys) { $second | Should Match "skipped\s+$([regex]::Escape($k)) auditing already on" }
            $second | Should Match 'Nothing to create or change'
        }
    }

    Context 'the section switches decide which lookups are audited (must-not-fire)' {
        It 'without -IncludeStoredFile and -IncludeDecisionRecordLookup audits only the eight always-present lookups' {
            $r = Invoke-AgainstFake 'Ok' -Apply -AuditOff
            $r.Exit | Should Be '0'
            Get-RunAuditPuts $r 1 | Should Be '8'
            $r.Text | Should Not Match 'sprk_storedfile\.sprk_importbatch auditing'
            $r.Text | Should Not Match 'sprk_decisionrecord\.sprk_regardingimportbatch auditing'
        }
    }

    Context '-DryRun on the world as DEV is today' {
        $r = Invoke-AgainstFake 'Ok' -IncludeStoredFile -IncludeDecisionRecordLookup -AuditOff -DryRun

        It 'writes nothing and prints one WOULD SET line for each of the ten' {
            $r.Exit | Should Be '0'
            $r.Writes | Should Be '0'
            ([regex]::Matches($r.Text, 'WOULD SET auditing on sprk_\w+\.sprk_\w+')).Count | Should Be 10
            foreach ($k in $script:AuditedKeys) { $r.Text | Should Match "WOULD SET auditing on $([regex]::Escape($k))" }
        }

        It 'leaves every one off' {
            foreach ($k in $script:AuditedKeys) { $r.Text | Should Match "RUNNER-AUDIT: $([regex]::Escape($k)) off" }
        }
    }

    Context '-DryRun on a world that lacks the lookups (before the create)' {
        It 'plans the audit after the create, for the person lookups, and writes nothing' {
            $r = Invoke-AgainstFake 'Legacy' -DryRun
            $r.Exit | Should Be '0'
            $r.Writes | Should Be '0'
            foreach ($c in $script:PersonColumns) { $r.Text | Should Match "WOULD SET auditing on sprk_importbatch\.$c \(after the create\)" }
        }
    }

    Context 'a live run on a pre-amendment world audits the lookups it creates' {
        It 'creates the five person lookups and audits them in the same run; the second run is silent' {
            $r = Invoke-AgainstFake 'Legacy' -Apply -AuditOff -Runs 2
            Get-RunExit $r 1 | Should Be '0'
            Get-RunAuditPuts $r 1 | Should Be '8'
            foreach ($c in $script:PersonColumns) { $r.RunText[1] | Should Match "CHANGED\s+sprk_importbatch\.$c auditing off -> on" }
            Get-RunExit $r 2 | Should Be '0'
            Get-RunWrites $r 2 | Should Be '0'
        }
    }

    Context 'a single lookup with auditing off among audited ones' {
        It 'a live run audits just that one (one PUT)' {
            $r = Invoke-AgainstFake 'Ok' -Apply -AuditOffKey 'sprk_importbatch.sprk_stagedby'
            $r.Exit | Should Be '0'
            Get-RunAuditPuts $r 1 | Should Be '1'
            $r.Text | Should Match 'RUNNER-AUDITPUT: sprk_importbatch\.sprk_stagedby'
        }
    }

    Context '-VerifyOnly' {
        It 'fails when auditing is off and names every column (must-fire)' {
            $r = Invoke-AgainstFake 'Ok' -AuditOff -VerifyOnly -IncludeStoredFile -IncludeDecisionRecordLookup
            $r.Exit | Should Be '1'
            $r.Writes | Should Be '0'
            $r.Text | Should Not Match 'VERIFY-ONLY OK'
            foreach ($k in $script:AuditedKeys) { $r.Text | Should Match "- $([regex]::Escape($k)) auditing" }
        }

        It 'fails on ONE lookup with auditing off and names only that column (must-fire)' {
            $r = Invoke-AgainstFake 'Ok' -AuditOffKey 'sprk_processingjob.sprk_importbatch' -VerifyOnly -IncludeStoredFile -IncludeDecisionRecordLookup
            $r.Exit | Should Be '1'
            $r.Writes | Should Be '0'
            $r.Text | Should Match 'VERIFY-ONLY FAILED: 1 item\(s\)'
            $r.Text | Should Match '- sprk_processingjob\.sprk_importbatch auditing'
            $r.Text | Should Not Match '- sprk_importbatch\.sprk_\w+ auditing'
        }

        It 'passes when all ten are audited (must-not-fire)' {
            $r = Invoke-AgainstFake 'Ok' -VerifyOnly -IncludeStoredFile -IncludeDecisionRecordLookup
            $r.Exit | Should Be '0'
            $r.Writes | Should Be '0'
            $r.Text | Should Match 'VERIFY-ONLY OK: every item exists as planned'
        }
    }
}

# Task 048 schema run (2026-12-09): DEV's shared purpose choice also holds rules-engine-r1's values 100000005 and 100000006.
Describe 'other projects'' values on sprk_storedfilepurpose' {
    It 'tolerates rules-engine-r1''s values when present, with their labels (must-not-fire)' {
        $r = Invoke-AgainstFake 'RulesPurposes' -IncludeStoredFile -IncludeDecisionRecordLookup -DryRun
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Not Match 'values this task does not know'
    }

    It 'does not require them: the world without them still passes (must-not-fire)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeStoredFile -IncludeDecisionRecordLookup -DryRun
        $r.Exit | Should Be '0'
    }

    It 'escalates when one of them carries another label, and writes nothing (must-fire)' {
        $r = Invoke-AgainstFake 'RulesPurposeRelabelled' -Apply -IncludeStoredFile -IncludeDecisionRecordLookup
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "sprk_storedfilepurpose value 100000006 is 'Something else', expected 'Rules simulation report'"
    }

    It 'still escalates on a value nobody registered, and writes nothing (must-fire)' {
        $r = Invoke-AgainstFake 'UnknownPurpose' -Apply -IncludeStoredFile -IncludeDecisionRecordLookup
        $r.Exit | Should Be '2'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'values this task does not know: 100000007=Mystery'
    }
}

# Section F (task 041): option 100000005 "Closed - before monitoring" on the local choice sprk_signal.sprk_resolutiontype.
Describe 'section F: the Baselined resolution (-IncludeSignalBaselinedValue)' {
    $five = '100000000=Acted', '100000001=Dismissed', '100000002=Condition Cleared', '100000003=Superseded', '100000004=Policy Retired'
    function Get-Resolutions($r) { return @([regex]::Matches($r.Text, 'RUNNER-RESOLUTION: (.*)') | ForEach-Object { $_.Groups[1].Value.Trim() }) }
    function Get-SignalReads($r) { return [regex]::Match($r.Text, 'RUNNER-SIGNALREADS: (\d+)').Groups[1].Value }

    It 'without the switch sprk_signal is neither read, written nor published, even when the value is taken' {
        $r = Invoke-AgainstFake 'Legacy' -Apply -SignalWorld 'Taken'
        $r.Exit | Should Be '0'
        Get-SignalReads $r | Should Be '0'
        $r.Text | Should Match 'section F is off'
        @([regex]::Matches($r.Text, 'RUNNER-WRITE: .*signal')).Count | Should Be 0
        $r.Text | Should Not Match 'customizations published \(.*sprk_signal'
        (Get-Resolutions $r) -join ',' | Should Be (($five + '100000005=Archived') -join ',')
    }
    It 'a dry run plans the option and writes nothing' {
        $r = Invoke-AgainstFake 'Ok' -IncludeSignalBaselinedValue -DryRun
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match "WOULD INSERT option 100000005 'Closed - before monitoring' on sprk_signal\.sprk_resolutiontype"
    }
    It 'the first run inserts the option, keeps the five others and publishes sprk_signal; the second only publishes sprk_signal again' {
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeSignalBaselinedValue -Runs 2
        Get-RunExit $r 1 | Should Be '0'
        Get-RunExit $r 2 | Should Be '0'
        Get-RunWrites $r 1 | Should Be '2'
        Get-RunWrites $r 2 | Should Be '1'
        Get-RunPublished $r 1 | Should Be 'sprk_importbatch,sprk_processingjob,sprk_decisionrecord,sprk_signal'
        Get-RunPublished $r 2 | Should Be 'sprk_signal'
        $r.RunText[1] | Should Match "INSERTED option 100000005 'Closed - before monitoring' on sprk_signal\.sprk_resolutiontype"
        $r.RunText[1] | Should Match 'RUNNER-OPTIONDESCRIPTION: No one decided\. This was already so when monitoring started\.'
        $r.RunText[1] | Should Match 'customizations published \(.*sprk_signal\)'
        $r.RunText[2] | Should Match 'Nothing to create or change'
        (Get-Resolutions $r) -join ',' | Should Be (($five + '100000005=Closed - before monitoring') -join ',')
    }
    It 'a second run publishes the option when the first stopped after the insert' {
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeSignalBaselinedValue -SignalWorld 'PublishStops' -Runs 2
        Get-RunExit $r 1 | Should Be '1'
        Get-RunPublished $r 1 | Should Be ''
        Get-RunExit $r 2 | Should Be '0'
        $r.RunText[2] | Should Match "skipped  option 100000005 'Closed - before monitoring' \(present\)"
        Get-RunPublished $r 2 | Should Be 'sprk_signal'
        (Get-Resolutions $r) -join ',' | Should Be (($five + '100000005=Closed - before monitoring') -join ',')
    }
    It 'a dry run and -VerifyOnly publish nothing, also when the option is there; without the switch a complete world is not published' {
        foreach ($r in (Invoke-AgainstFake 'Ok' -IncludeSignalBaselinedValue -SignalWorld 'Present' -DryRun),
            (Invoke-AgainstFake 'Ok' -IncludeSignalBaselinedValue -SignalWorld 'Present' -VerifyOnly -Url $script:CustomerUrl),
            (Invoke-AgainstFake 'Ok' -Apply -SignalWorld 'Present')) {
            $r.Exit | Should Be '0'
            $r.Writes | Should Be '0'
        }
    }
    foreach ($case in @(
            @{ World = 'Taken'; Text = "value 100000005 is already taken by 'Archived'" }
            @{ World = 'Elsewhere'; Text = "already has the label 'Closed - before monitoring' at value 100000006" }
            @{ World = 'Global'; Text = 'sprk_signal\.sprk_resolutiontype is a global choice' }
            @{ World = 'Missing'; Text = 'sprk_signal\.sprk_resolutiontype could not be read as a choice' }
        )) {
        It "exits 2 before any write, also with other work to do: $($case.World)" {
            $r = Invoke-AgainstFake 'Legacy' -Apply -IncludeSignalBaselinedValue -SignalWorld $case.World
            $r.Exit | Should Be '2'
            $r.Writes | Should Be '0'
            $r.Text | Should Match $case.Text
        }
    }
    It '-VerifyOnly passes with the option and fails without it, reading only' {
        $ok = Invoke-AgainstFake 'Ok' -IncludeSignalBaselinedValue -SignalWorld 'Present' -VerifyOnly -Url $script:CustomerUrl
        $ok.Exit | Should Be '0'
        $ok.Writes | Should Be '0'
        $bad = Invoke-AgainstFake 'Ok' -IncludeSignalBaselinedValue -VerifyOnly -Url $script:CustomerUrl
        $bad.Exit | Should Be '1'
        $bad.Writes | Should Be '0'
        $bad.Text | Should Match 'sprk_signal\.sprk_resolutiontype=100000005'
    }
    It 'a live run fails when an option that was there is gone afterwards' {
        $r = Invoke-AgainstFake 'Ok' -Apply -IncludeSignalBaselinedValue -SignalWorld 'LosesOption'
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'sprk_signal\.sprk_resolutiontype lacks 100000004=Policy Retired'
    }
}
