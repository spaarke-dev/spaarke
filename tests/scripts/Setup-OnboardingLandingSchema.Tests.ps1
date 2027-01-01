# tests/scripts/Setup-OnboardingLandingSchema.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 012: scripts/dataverse/Setup-OnboardingLandingSchema.ps1 against a STATEFUL fake Dataverse
# (tests/scripts/fixtures/Invoke-OnboardingLandingSchemaAgainstFake.ps1, a child process, no network). They prove:
#   - a dry run unless -Apply: no mode switch and -DryRun write nothing and say so; -Apply writes; -Apply with -DryRun or -Verify is
#     refused (exit 2) before any call;
#   - -DryRun writes nothing and lists, per table, the columns, lookup and key plus the event option, label column and document flag;
#   - sprk_invoice gets the sprk_importbatch lookup ONLY (owner decision E-4), and Verify reads that lookup back;
#   - sprk_externalidentifier is never touched (owner decision Q-O5);
#   - a live run creates everything, waits for every key, verifies, and a SECOND run changes nothing (exit 0, no write);
#   - sprk_sourceasof is created with an explicit DateTimeBehavior, and Verify fails when it reads back otherwise;
#   - the empty-pair check runs after the keys are Active and says PROVEN or NOT PROVABLE per table;
#   - exit 2 (before any write) for a taken option 4, a label at another value, a wrong DateTimeBehavior or length, a missing batch
#     table, a full key table and a key name used on other columns; exit 3 for a Failed key (naming the table) and exit 4 for a
#     key still building when the wait ends; no IP table, _ref table or account is ever written;
#   - the Don't Monitor section (-IncludeDontMonitorFlag, task 041): off, it reads and writes nothing; on, it runs alone; the column is
#     field-secured in the create call; a table is published before its permissions, and a second run completes a stopped one; a failed
#     call is reported without the server's or the Azure CLI's own text; every conflict exits 2 before a write; -Verify fails (1), or says what was not answered (3).
#
# Pester 3.4 under pwsh 7 (not Windows PowerShell 5.1, not Pester 6):  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-OnboardingLandingSchema.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingLandingSchema.ps1'

# Passes -Apply unless the run is a -DryRun, a -Verify, or -NoSwitch (no mode switch at all).
function Invoke-AgainstFake([string]$Scenario, [int]$Runs = 1, [switch]$DryRun, [int]$KeyWaitMinutes = 180, [hashtable]$With, [string]$FlagWorld = 'Empty', [string]$FlagChange = '', [switch]$NoSwitch) {
    $fixture = Join-Path $PSScriptRoot 'fixtures/Invoke-OnboardingLandingSchemaAgainstFake.ps1'
    $a = @('-NoProfile', '-File', $fixture, '-ScriptPath', $script:ScriptPath, '-Scenario', $Scenario, '-Runs', $Runs, '-KeyWaitMinutes', $KeyWaitMinutes)
    if ($DryRun) { $a += '-DryRun' }
    elseif (-not $NoSwitch -and -not ($With -and $With.Verify)) { $a += '-Apply' }
    if ($With) { $a += '-ScriptArgs', ($With | ConvertTo-Json -Compress) }
    $a += '-FlagWorld', $FlagWorld
    if ($FlagChange) { $a += '-FlagChange', $FlagChange }
    $raw = (& pwsh @a 2>&1 | Out-String)
    $text = [regex]::Replace($raw, "\x1b\[[0-9;]*m", '')
    $exits = @(1..$Runs | ForEach-Object { [regex]::Match($text, "RUNNER-EXIT-${_}: (-?\d+)").Groups[1].Value })
    $writes = @(1..$Runs | ForEach-Object { [regex]::Match($text, "RUNNER-NONGET-${_}: (\d+)").Groups[1].Value })
    $writeLines = @([regex]::Matches($text, 'RUNNER-WRITE: (.*)') | ForEach-Object { $_.Groups[1].Value.Trim() })
    return [pscustomobject]@{ Text = $text; Exits = $exits; Writes = $writes; WriteLines = $writeLines }
}

# The seven source-key tables (Q-O5: sprk_externalidentifier is not one) and the lookup-only table (E-4).
$keyTargets = 'sprk_organization', 'contact', 'sprk_matter', 'sprk_project', 'sprk_event', 'sprk_communication', 'sprk_document'
$targets = @($keyTargets) + 'sprk_invoice'

Describe 'the script text' {
    $text = Get-Content -LiteralPath $script:ScriptPath -Raw

    It 'copies Expect from the shared state, as the sibling schema scripts do' {
        $text | Should Match '\$script:Expect\s*=\s*\$State\.Expect'
    }
    It 'names no table outside the R1 targets (no IP table, no _ref table, no account, no sprk_externalidentifier)' {
        $text | Should Not Match "'account'"
        $text | Should Not Match "'sprk_externalidentifier'"
        $text | Should Not Match "'sprk_ip\w*'"
        $text | Should Not Match "'sprk_\w+_ref'"
    }
}

$dryEnd = "DRY RUN: nothing was written\. -Apply writes, after the owner's OK\."

Describe 'a dry run unless -Apply' {
    foreach ($case in @(
            @{ Name = 'the landing contract'; With = $null }
            @{ Name = "the Don't Monitor section"; With = @{ IncludeDontMonitorFlag = $true; BffApplicationIds = @('bff00000-0000-4000-8000-000000000001'); OntologyWriterApplicationId = '00100000-0000-4000-8000-000000000002' } }
        )) {
        It "with no mode switch it writes nothing, plans with WOULD and says so first and last: $($case.Name)" {
            $r = Invoke-AgainstFake 'Fresh' -NoSwitch -With $case.With
            $r.Exits[0] | Should Be '0'
            $r.Writes[0] | Should Be '0'
            $own = @($r.Text -split "`r?`n" | Where-Object { $_.Trim() -and $_ -notmatch '^(===|RUNNER-)' })
            ($own[0..3] -join "`n") | Should Match 'Mode +: DRY-RUN \(the default'
            $own[-1] | Should Match $dryEnd
            $r.Text | Should Match 'Summary: WOULD CREATE \d+'
            $r.Text | Should Not Match '(?m)^\s*(CREATED|INSERTED|GRANTED|published)\b|Summary: created'
        }
        It "-Apply writes and does not call itself a dry run: $($case.Name)" {
            $r = Invoke-AgainstFake 'Fresh' -With $case.With
            $r.Exits[0] | Should Be '0'
            [int]$r.Writes[0] -gt 0 | Should Be $true
            $r.Text | Should Match 'Mode +: APPLY \(writes\)'
            $r.Text | Should Not Match 'DRY.RUN|WOULD'
        }
    }
    It '-DryRun:$false without -Apply writes nothing' {
        $r = Invoke-AgainstFake 'Fresh' -NoSwitch -With @{ DryRun = $false }
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'Summary: WOULD CREATE \d+'
    }
    It '-Apply with -DryRun is refused before any call (exit 2)' {
        $r = Invoke-AgainstFake 'Fresh' -DryRun -With @{ Apply = $true }
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'REFUSED - nothing was read or written'
        $r.Text | Should Match 'RUNNER-READS: 0'
    }
    It '-Apply with -Verify is refused before any call (exit 2)' {
        $r = Invoke-AgainstFake 'Fresh' -With @{ Apply = $true; Verify = $true; IncludeDontMonitorFlag = $true }
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'REFUSED - nothing was read or written'
        $r.Text | Should Match 'RUNNER-READS: 0'
    }
}

Describe '-DryRun' {
    $r = Invoke-AgainstFake 'Fresh' -DryRun
    It 'exits 0 and writes nothing' {
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'DRY-RUN'
        $r.Text | Should Match $dryEnd
    }
    It 'lists, per source-key table, the four landing columns, the lookup and the key' {
        foreach ($t in $keyTargets) {
            $short = $t -replace '^sprk_', ''
            $r.Text | Should Match "WOULD CREATE alternate key sprk_${short}_sourcekey"
            $r.Text | Should Match "1\. $t : landing columns"
        }
        ([regex]::Matches($r.Text, 'WOULD CREATE sprk_sourcesystem \(String\)')).Count | Should Be 7
        ([regex]::Matches($r.Text, 'WOULD CREATE sprk_sourceid \(String\)')).Count | Should Be 7
        ([regex]::Matches($r.Text, 'WOULD CREATE sprk_sourceetag \(String\)')).Count | Should Be 7
        ([regex]::Matches($r.Text, 'WOULD CREATE sprk_sourceasof \(DateTime\)')).Count | Should Be 7
        ([regex]::Matches($r.Text, 'WOULD CREATE sprk_importbatch \(Lookup -> sprk_importbatch')).Count | Should Be 8
        ([regex]::Matches($r.Text, 'WOULD CREATE alternate key')).Count | Should Be 7
    }
    It 'lists sprk_invoice with the lookup only: no landing column and no key (E-4)' {
        $r.Text | Should Match '1\. sprk_invoice : lookup only \(E-4\): lookup sprk_importbatch'
        $section = [regex]::Match($r.Text, '(?s)1\. sprk_invoice :.*?(?=Publish)').Value
        ([regex]::Matches($section, 'WOULD CREATE sprk_importbatch \(Lookup')).Count | Should Be 1
        $section | Should Not Match 'sprk_source(system|id|etag|asof)'
        $r.Text | Should Not Match 'sprk_invoice_sourcekey'
    }
    It 'never reads or plans sprk_externalidentifier (Q-O5)' {
        $r.Text | Should Not Match 'externalidentifier'
    }
    It 'lists the event option and label column and the document flag' {
        $r.Text | Should Match "WOULD INSERT option 4 'Migration' on sprk_event\.sprk_source"
        $r.Text | Should Match 'WOULD CREATE sprk_legacytypelabel \(String\)'
        $r.Text | Should Match 'WOULD CREATE sprk_contentnotmigrated \(Boolean\)'
    }
    It 'plans the keys in design 6.2 order (parents first)' {
        $order = @([regex]::Matches($r.Text, 'WOULD CREATE alternate key sprk_(\w+?)_sourcekey') | ForEach-Object { $_.Groups[1].Value })
        ($order -join ',') | Should Be 'organization,contact,matter,project,event,communication,document'
    }
    It 'notes that sprk_importbatch is not yet there instead of failing' {
        $r = Invoke-AgainstFake 'BatchAbsent' -DryRun
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'sprk_importbatch does not exist yet'
    }
}

Describe 'the live run against a fresh world' {
    $r = Invoke-AgainstFake 'Fresh' -Runs 2

    It 'run 1 creates everything and run 2 changes nothing (idempotent)' {
        $r.Exits[0] | Should Be '0'
        $r.Exits[1] | Should Be '0'
        [int]$r.Writes[0] -gt 0 | Should Be $true
        $r.Writes[1] | Should Be '0'
        $r.Text | Should Match 'Nothing to create or change'
    }
    It 'creates the seven keys, each on sprk_sourcesystem + sprk_sourceid, and waits for each to be Active' {
        foreach ($t in $keyTargets) {
            $short = $t -replace '^sprk_', ''
            $r.Text | Should Match "CREATED  alternate key sprk_${short}_sourcekey"
            $r.Text | Should Match "${t}: key sprk_${short}_sourcekey Active after"
        }
        ([regex]::Matches($r.Text, 'waiting for the key index')).Count -gt 0 | Should Be $true
    }
    It 'creates sprk_sourceasof with an explicit DateTimeBehavior (read back as UserLocal by Verify)' {
        $r.Text | Should Match 'all columns, lengths, DateTimeBehavior, options, lookups and keys read back as planned'
        ([regex]::Matches($r.Text, 'CREATED  sprk_sourceasof \(DateTime\)')).Count | Should Be 7
    }
    It 'inserts option 4 Migration and creates the label column and the flag once' {
        $r.Text | Should Match "INSERTED option 4 'Migration' on sprk_event\.sprk_source"
        ([regex]::Matches($r.Text, 'CREATED  sprk_legacytypelabel')).Count | Should Be 1
        ([regex]::Matches($r.Text, 'CREATED  sprk_contentnotmigrated')).Count | Should Be 1
    }
    It 'creates the sprk_invoice lookup and writes nothing else to sprk_invoice (E-4)' {
        ([regex]::Matches($r.Text, 'CREATED  sprk_importbatch \(Lookup')).Count | Should Be 8
        ($r.WriteLines | Where-Object { $_ -like "*LogicalName='sprk_invoice'*" }).Count | Should Be 0
        $r.Text | Should Not Match 'sprk_invoice: key'
    }
    It 'writes only to the targets (+ the entity-scoped publish and the option insert)' {
        foreach ($w in $r.WriteLines) {
            $w | Should Match "^(POST EntityDefinitions\(LogicalName='($($targets -join '|'))'\)/(Attributes|Keys)|POST RelationshipDefinitions|POST InsertOptionValue|POST PublishXml)$"
        }
    }
    It 'checks the empty pair after the keys are Active and says PROVEN per table' {
        $r.Text | Should Match 'empty-pair check'
        $r.Text | Should Match 'contact : 28 of 28 rows have both empty; key sprk_contact_sourcekey Active; PROVEN'
    }
    It 'reports NOT PROVABLE for a table with fewer than two rows' {
        $r.Text | Should Match 'sprk_organization : 1 of 1 rows have both empty;.*NOT PROVABLE'
    }
}

Describe 'a complete world' {
    $r = Invoke-AgainstFake 'Complete'
    It 'does nothing: exit 0, no write, Verify and the empty-pair check pass' {
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'Nothing to create or change'
        $r.Text | Should Match 'read back as planned'
        foreach ($t in $keyTargets) { $r.Text | Should Match "${t}: key sprk_\w+_sourcekey already Active before this run" }
    }
}

Describe 'escalations (exit 2, before any write)' {
    It 'option 4 taken by another label' {
        $r = Invoke-AgainstFake 'OptionTaken'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match "value 4 is already taken by 'Other'"
    }
    It 'the label Migration already at another value' {
        $r = Invoke-AgainstFake 'LabelElsewhere'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match "already has the label 'Migration' at value 9"
    }
    It 'an existing sprk_sourceasof with another DateTimeBehavior' {
        $r = Invoke-AgainstFake 'WrongBehavior'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match "sprk_matter\.sprk_sourceasof has DateTimeBehavior 'TimeZoneIndependent', expected 'UserLocal'"
    }
    It 'an existing landing column with another length' {
        $r = Invoke-AgainstFake 'WrongLength'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'contact\.sprk_sourceid has length 80, expected 100'
    }
    It 'sprk_importbatch missing on a live run (task 011 not applied)' {
        $r = Invoke-AgainstFake 'BatchAbsent'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'apply task 011'
    }
    It 'a table with no free key slot' {
        $r = Invoke-AgainstFake 'FullKeyTable'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'sprk_event already has 11 alternate keys|sprk_event already has \d+ alternate keys'
    }
    It 'a key name already used on other columns' {
        $r = Invoke-AgainstFake 'NameTaken'
        $r.Exits[0] | Should Be '2'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'sprk_matter key sprk_matter_sourcekey exists on'
    }
}

Describe 'key outcomes' {
    It 'a key that ends Failed stops the run with exit 3 and names the table' {
        $r = Invoke-AgainstFake 'KeyFailedAfterCreate'
        $r.Exits[0] | Should Be '3'
        $r.Text | Should Match 'on table sprk_matter FAILED to build'
        # nothing was deleted: no DELETE call
        ($r.WriteLines | Where-Object { $_ -like 'DELETE*' }).Count | Should Be 0
    }
    It 'a key that already is Failed stops before any write with exit 3' {
        $r = Invoke-AgainstFake 'KeyAlreadyFailed'
        $r.Exits[0] | Should Be '3'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'on table sprk_project is already FAILED'
    }
    It 'a key still building when the wait ends stops with exit 4, never dropping or recreating it' {
        $r = Invoke-AgainstFake 'KeyStuck' -KeyWaitMinutes 1
        $r.Exits[0] | Should Be '4'
        $r.Text | Should Match 'Not every key is Active after 1 minute'
        $r.Text | Should Match 'still building on contact'
        ($r.WriteLines | Where-Object { $_ -like 'DELETE*' }).Count | Should Be 0
        ($r.WriteLines | Where-Object { $_ -like "*LogicalName='contact'*Keys" }).Count | Should Be 1
    }
}

Describe 'the Verify step' {
    It 'fails (exit 1) when a created sprk_sourceasof reads back with another DateTimeBehavior' {
        $r = Invoke-AgainstFake 'CreatedWithWrongBehavior'
        $r.Exits[0] | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match "sprk_\w+\.sprk_sourceasof has DateTimeBehavior 'TimeZoneIndependent', expected 'UserLocal'"
    }
    It 'fails (exit 1) when the created sprk_invoice lookup reads back with another delete behaviour (E-4)' {
        $r = Invoke-AgainstFake 'InvoiceLookupReadsBackWrong'
        $r.Exits[0] | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match "sprk_invoice\.sprk_importbatch delete behaviour is 'Cascade', expected RemoveLink"
    }
}

# ---- The Don't Monitor section (tasks 012 and 041) ------------------------------------------------------------------------------------
$flagTables = 'sprk_matter', 'sprk_project', 'sprk_communication', 'sprk_event', 'sprk_todo', 'sprk_workassignment', 'sprk_invoice', 'sprk_servicerequest', 'sprk_budget', 'sprk_budgetrevision'
$stampTables = 'sprk_matter', 'sprk_project', 'sprk_communication', 'sprk_event'
$bffApp = 'bff00000-0000-4000-8000-000000000001'
$ontologyApp = '00100000-0000-4000-8000-000000000002'
$migrationApp = '31600000-0000-4000-8000-000000000003'

function Get-FlagArgs([hashtable]$More = @{}, [string[]]$Without = @()) {
    $x = @{ IncludeDontMonitorFlag = $true; BffApplicationIds = @($bffApp); OntologyWriterApplicationId = $ontologyApp }
    foreach ($k in $More.Keys) { $x[$k] = $More[$k] }
    foreach ($k in $Without) { $x.Remove($k) }
    return $x
}
function Get-Lines($r, [string]$Tag) { return @([regex]::Matches($r.Text, "RUNNER-${Tag}: (.*)") | ForEach-Object { $_.Groups[1].Value.Trim() }) }

Describe "the Don't Monitor section is off without its switch" {
    It 'a live run and a dry run read, write and publish nothing of it' {
        foreach ($r in @((Invoke-AgainstFake 'Fresh'), (Invoke-AgainstFake 'Fresh' -DryRun))) {
            $r.Exits[0] | Should Be '0'
            Get-Lines $r 'FLAGREADS' | Should Be '0'
            (Get-Lines $r 'FLAGCREATE').Count | Should Be 0
            ($r.WriteLines -join ' ') | Should Not Match 'fieldsecurityprofiles|fieldpermissions'
        }
    }
    It 'one of its other parameters without the switch is refused before any call: the landing run does not start' {
        foreach ($with in @(@{ Verify = $true }, @{ FlagTables = @('sprk_budget') }, @{ BffApplicationIds = @($bffApp) }, @{ ImportWindowOpen = $true })) {
            $r = Invoke-AgainstFake 'Fresh' -With $with
            $r.Exits[0] | Should Be '2'
            $r.Writes[0] | Should Be '0'
            Get-Lines $r 'READS' | Should Be '0'
            $r.Text | Should Match 'belong to -IncludeDontMonitorFlag'
        }
    }
}

Describe "the Don't Monitor section: parameters refused before any call (exit 2)" {
    foreach ($case in @(
            @{ Name = 'no BFF id'; With = (Get-FlagArgs -Without 'BffApplicationIds'); Text = '-BffApplicationIds is required' }
            @{ Name = 'no ontology writer id'; With = (Get-FlagArgs -Without 'OntologyWriterApplicationId'); Text = '-OntologyWriterApplicationId is required' }
            @{ Name = 'an open window without the migration id'; With = (Get-FlagArgs @{ ImportWindowOpen = $true }); Text = '-ImportWindowOpen needs -MigrationClientId' }
            @{ Name = 'an id that is no GUID'; With = (Get-FlagArgs @{ OntologyWriterApplicationId = 'ontology' }); Text = "'ontology' is not an application id" }
            @{ Name = 'the migration id given as the BFF'; With = (Get-FlagArgs @{ MigrationClientId = $bffApp }); Text = 'it is never one of them' }
            @{ Name = 'a table outside the ten: billing event'; With = (Get-FlagArgs @{ FlagTables = @('sprk_budget', 'sprk_billingevent') }); Text = 'names sprk_billingevent, which is not one of the ten' }
            @{ Name = 'a table outside the ten: memo'; With = (Get-FlagArgs @{ FlagTables = @('sprk_memo') }); Text = 'names sprk_memo, which is not one of the ten' }
            @{ Name = 'an empty table list'; With = (Get-FlagArgs @{ FlagTables = @('') }); Text = '-FlagTables names no table' }
            @{ Name = '-Verify limited to a table'; With = (Get-FlagArgs @{ Verify = $true; FlagTables = @('sprk_budget') }); Text = '-Verify covers all ten tables' }
            @{ Name = 'an apply outside dev'; With = (Get-FlagArgs @{ DataverseUrl = 'https://customer1.crm.dynamics.com' }); Text = 'creates items only in' }
        )) {
        It $case.Name {
            $r = Invoke-AgainstFake 'Fresh' -With $case.With
            $r.Exits[0] | Should Be '2'
            $r.Writes[0] | Should Be '0'
            Get-Lines $r 'READS' | Should Be '0'
            $r.Text | Should Match $case.Text
        }
    }
    It 'a plan without the ontology writer id is refused too' {
        (Invoke-AgainstFake 'Fresh' -DryRun -With (Get-FlagArgs -Without 'OntologyWriterApplicationId')).Exits[0] | Should Be '2'
    }
}

Describe "the Don't Monitor section: the plan (-DryRun)" {
    $r = Invoke-AgainstFake 'Fresh' -DryRun -With (Get-FlagArgs)
    It 'writes nothing and lists the column on the ten tables, the three profiles and their permissions' {
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        ([regex]::Matches($r.Text, 'WOULD CREATE sprk_dontmonitor \(Boolean\)')).Count | Should Be 10
        ([regex]::Matches($r.Text, "WOULD CREATE profile '")).Count | Should Be 3
        foreach ($t in $flagTables) {
            $r.Text | Should Match "WOULD GRANT 'Spaarke Monitoring Flag Reader' on $t\.sprk_dontmonitor \(read=4 create=0 update=0\)"
            $r.Text | Should Match "WOULD GRANT 'Spaarke Monitoring Flag Writer' on $t\.sprk_dontmonitor \(read=4 create=4 update=4\)"
        }
        $stamped = @([regex]::Matches($r.Text, "WOULD GRANT 'Spaarke Onboarding Monitoring Flag Stamp' on (\w+)\.sprk_dontmonitor \(read=4 create=4 update=0\)") | ForEach-Object { $_.Groups[1].Value })
        ($stamped -join ',') | Should Be ($stampTables -join ',')
        ([regex]::Matches($r.Text, 'WOULD GRANT')).Count | Should Be 24
    }
    It 'prints the expected members by application id, the Stamp empty without an import window' {
        $r.Text | Should Match "Flag Reader': application $bffApp, application $ontologyApp"
        $r.Text | Should Match "Flag Writer': application $bffApp\s"
        $r.Text | Should Match "Flag Stamp': EMPTY \(no import window stated\)"
    }
    It 'expects the migration application in the Stamp while a window is stated' {
        $w = Invoke-AgainstFake 'Fresh' -DryRun -With (Get-FlagArgs @{ ImportWindowOpen = $true; MigrationClientId = $migrationApp })
        $w.Exits[0] | Should Be '0'
        $w.Text | Should Match "Flag Stamp': application $migrationApp"
    }
    It 'reads nothing of the landing contract, sprk_billingevent or sprk_memo' {
        Get-Lines $r 'EXCLUDEDREADS' | Should Be '0'
    }
}

Describe "the Don't Monitor section: the live run" {
    $r = Invoke-AgainstFake 'Fresh' -Runs 2 -With (Get-FlagArgs)
    It 'creates the column field-secured in the create call itself, default No, on exactly the ten tables' {
        $r.Exits[0] | Should Be '0'
        $made = Get-Lines $r 'FLAGCREATE'
        ($made -join '|') | Should Be (($flagTables | ForEach-Object { "$_ sprk_DontMonitor Boolean default=False secured=True display=Don't Monitor" }) -join '|')
        ($r.WriteLines -join ' ') | Should Not Match 'PUT|PATCH|DELETE'
    }
    It 'gives exactly the planned permissions: the Stamp has no update and no other table' {
        $perms = Get-Lines $r 'PERM'
        $perms.Count | Should Be 24
        foreach ($t in $flagTables) {
            ($perms -contains "Spaarke Monitoring Flag Reader|$t.sprk_dontmonitor|4/0/0") | Should Be $true
            ($perms -contains "Spaarke Monitoring Flag Writer|$t.sprk_dontmonitor|4/4/4") | Should Be $true
        }
        $stamp = @($perms | Where-Object { $_ -like '*Stamp*' })
        ($stamp -join ',') | Should Be (($stampTables | ForEach-Object { "Spaarke Onboarding Monitoring Flag Stamp|$_.sprk_dontmonitor|4/4/0" }) -join ',')
    }
    It 'adds no member and says which ones to add by hand' {
        foreach ($m in (Get-Lines $r 'MEMBERS')) { $m | Should Match '\|\|$' }
        $r.Text | Should Match "BY HAND  add application $ontologyApp to 'Spaarke Monitoring Flag Reader'"
    }
    It 'writes nothing but columns, profiles, permissions and one publish per table' {
        foreach ($w in $r.WriteLines) { $w | Should Match "^POST (EntityDefinitions\(LogicalName='($($flagTables -join '|'))'\)/Attributes|fieldsecurityprofiles|fieldpermissions|PublishXml)$" }
        @($r.WriteLines | Where-Object { $_ -eq 'POST PublishXml' }).Count | Should Be 10
        Get-Lines $r 'EXCLUDEDREADS' | Should Be '0'
    }
    It 'a second run has nothing to do' {
        $r.Exits[1] | Should Be '0'
        $r.Writes[1] | Should Be '0'
        $r.Text | Should Match 'Nothing to create or change'
    }
    It 'limited to named tables it writes only those, and a later run does the rest' {
        $one = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ FlagTables = @('sprk_budget', 'sprk_matter') })
        $one.Exits[0] | Should Be '0'
        (Get-Lines $one 'FLAGCREATE' | ForEach-Object { ($_ -split ' ')[0] }) -join ',' | Should Be 'sprk_matter,sprk_budget'
        (Get-Lines $one 'PERM').Count | Should Be 5
        $rest = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs) -FlagWorld 'Done' -FlagChange 'ColumnMissing'
        $rest.Exits[0] | Should Be '0'
        (Get-Lines $rest 'FLAGCREATE').Count | Should Be 1
    }
    It 'accepts a comma-separated list in one argument' {
        $one = Invoke-AgainstFake 'Fresh' -DryRun -With (Get-FlagArgs @{ FlagTables = @('sprk_budget,sprk_todo') })
        ([regex]::Matches($one.Text, 'WOULD CREATE sprk_dontmonitor')).Count | Should Be 2
    }
    It 'adds a missing permission to a column that is there' {
        $m = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs) -FlagWorld 'Done' -FlagChange 'WriterPermMissing'
        $m.Exits[0] | Should Be '0'
        $m.Writes[0] | Should Be '2'
        (Get-Lines $m 'EVENT') -join ',' | Should Be '1 publish sprk_budget,1 grant sprk_budget'
        ((Get-Lines $m 'PERM') -contains 'Spaarke Monitoring Flag Writer|sprk_budget.sprk_dontmonitor|4/4/4') | Should Be $true
    }
    It 'publishes each table after its column and before its permissions, one table at a time' {
        $want = foreach ($t in $flagTables) { "1 create $t"; "1 publish $t"; "1 grant $t"; "1 grant $t"; if ($t -in $stampTables) { "1 grant $t" } }
        (Get-Lines $r 'EVENT') -join ',' | Should Be ($want -join ',')
    }
    It 'the plan names each table it would publish, and none on a complete world' {
        $plan = Invoke-AgainstFake 'Fresh' -DryRun -With (Get-FlagArgs)
        ([regex]::Matches($plan.Text, 'WOULD PUBLISH (sprk_\w+)') | ForEach-Object { $_.Groups[1].Value }) -join ',' | Should Be ($flagTables -join ',')
        $done = Invoke-AgainstFake 'Fresh' -DryRun -With (Get-FlagArgs) -FlagWorld 'Done'
        $done.Exits[0] | Should Be '0'
        $done.Text | Should Not Match 'WOULD PUBLISH'
    }
    # sprk_matter stops the first run after its column was created. The second run must publish it, though the column is there.
    foreach ($case in @(
            @{ Change = 'ReadBackStops'; First = '1 create sprk_matter'; Step = 'stopped while creating sprk_matter\.sprk_dontmonitor' }
            @{ Change = 'PublishStops'; First = '1 create sprk_matter'; Step = 'sprk_matter could not be published \(the call failed, HTTP 403, 0x80040220\)' }
            @{ Change = 'GrantStops'; First = '1 create sprk_matter,1 publish sprk_matter,1 grant sprk_matter'; Step = "stopped while giving 'Spaarke Monitoring Flag Writer' on sprk_matter\.sprk_dontmonitor" }
        )) {
        It "a second run completes a stopped one, the publish included: $($case.Change)" {
            $m = Invoke-AgainstFake 'Fresh' -Runs 2 -With (Get-FlagArgs @{ FlagTables = @('sprk_matter') }) -FlagChange $case.Change
            $m.Exits -join ',' | Should Be '1,0'
            $m.Text | Should Match $case.Step
            $events = Get-Lines $m 'EVENT'
            @($events | Where-Object { $_ -like '1 *' }) -join ',' | Should Be $case.First
            $grants = if ($case.Change -eq 'GrantStops') { 2 } else { 3 }
            @($events | Where-Object { $_ -like '2 *' }) -join ',' | Should Be ((@('2 publish sprk_matter') + @('2 grant sprk_matter') * $grants) -join ',')
            (Get-Lines $m 'PERM').Count | Should Be 3
        }
    }
    It 'retries a permission the platform refuses because securing is still propagating' {
        $m = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs) -FlagChange 'GrantLate'
        $m.Exits[0] | Should Be '0'
        (Get-Lines $m 'PERM').Count | Should Be 24
    }
    It 'stops (exit 1) without a permission when the created column does not read back as secured' {
        $m = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs) -FlagChange 'CreatedOpen'
        $m.Exits[0] | Should Be '1'
        $m.Text | Should Match 'sprk_matter\.sprk_dontmonitor is not field-secured'
        (Get-Lines $m 'FLAGCREATE').Count | Should Be 1
        (Get-Lines $m 'PERM').Count | Should Be 0
    }
}

# The section prints the step, the status and the error code of a call that fails, never the server's or the Azure CLI's own text: the fake's
# refusals name "Pat Person".
Describe "the Don't Monitor section: a call that fails is reported without its own text (exit 1)" {
    $refused = 'the call failed, HTTP 403, 0x80040220'
    $before = @(
        @{ Change = 'TokenFails'; World = 'Empty'; Text = "stopped while reading sprk_matter\.sprk_dontmonitor \(no Dataverse token; run 'az login'" }
        @{ Change = 'ColumnUnread'; World = 'Empty'; Text = "stopped while reading sprk_invoice\.sprk_dontmonitor \($refused" }
        @{ Change = 'ProfilesUnread'; World = 'Done'; Text = "stopped while reading the profile 'Spaarke Monitoring Flag Reader' and its permissions \($refused" }
        @{ Change = 'MembersUnread'; World = 'Done'; Text = "stopped while reading the members of 'Spaarke Monitoring Flag Reader' \($refused" }
        @{ Change = 'MembersNoList'; World = 'Done'; Text = "stopped while reading the members of 'Spaarke Monitoring Flag Reader' \(the answer is incomplete" }
        @{ Change = 'OthersUnread'; World = 'Done'; Text = "stopped while reading the permissions of other profiles on sprk_dontmonitor \($refused" }
    )
    foreach ($case in $before) {
        foreach ($dry in $true, $false) {
            It "$(if ($dry) { '-DryRun' } else { 'an apply' }), before any write: $($case.Change)" {
                $m = Invoke-AgainstFake 'Fresh' -DryRun:$dry -With (Get-FlagArgs) -FlagWorld $case.World -FlagChange $case.Change
                $m.Exits[0] | Should Be '1'
                $m.Writes[0] | Should Be '0'
                $m.Text | Should Match $case.Text
                $m.Text | Should Not Match 'Pat Person|AADSTS|lacks prv'
            }
        }
    }
    foreach ($case in @(
            @{ Change = 'ProfileCreateStops'; Text = "stopped while creating the profile 'Spaarke Monitoring Flag Reader' and reading it back \($refused" }
            @{ Change = 'CreateStops'; Text = "stopped while creating sprk_matter\.sprk_dontmonitor \($refused" }
            @{ Change = 'PublishStops'; Text = "sprk_matter could not be published \($refused\)" }
            @{ Change = 'GrantStops'; Text = "stopped while giving 'Spaarke Monitoring Flag Writer' on sprk_matter\.sprk_dontmonitor \($refused" }
        )) {
        It "an apply, a refused write: $($case.Change)" {
            $m = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs) -FlagChange $case.Change
            $m.Exits[0] | Should Be '1'
            $m.Text | Should Match $case.Text
            $m.Text | Should Not Match 'Pat Person|AADSTS|lacks prv'
        }
    }
}

Describe "the Don't Monitor section: existing items that conflict (exit 2 before any write)" {
    foreach ($case in @(
            @{ Change = 'ColumnWrongType'; Text = 'sprk_budgetrevision\.sprk_dontmonitor is String, expected Boolean' }
            @{ Change = 'ColumnWrongDefault'; Text = "sprk_budgetrevision\.sprk_dontmonitor defaults to 'True', expected No" }
            @{ Change = 'ColumnNotSecured'; Text = 'sprk_budgetrevision\.sprk_dontmonitor is not field-secured' }
        )) {
        It "an existing column, also with nine tables to do and only another one named: $($case.Change)" {
            $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ FlagTables = @('sprk_matter') }) -FlagChange $case.Change
            $r.Exits[0] | Should Be '2'
            $r.Writes[0] | Should Be '0'
            $r.Text | Should Match $case.Text
        }
    }
    foreach ($case in @(
            @{ Change = 'ReaderWider'; Text = "Reader' on sprk_todo\.sprk_dontmonitor is read=4 create=0 update=4; expected read=4 create=0 update=0" }
            @{ Change = 'WriterNarrower'; Text = "Writer' on sprk_todo\.sprk_dontmonitor is read=4 create=4 update=0; expected read=4 create=4 update=4" }
            @{ Change = 'StampUpdates'; Text = "Stamp' on sprk_event\.sprk_dontmonitor is read=4 create=4 update=4; expected read=4 create=4 update=0" }
            @{ Change = 'StampOtherTable'; Text = "Stamp' holds a permission on sprk_todo\.sprk_dontmonitor that is not planned" }
            @{ Change = 'ReaderOtherColumn'; Text = "Reader' holds a permission on sprk_matter\.sprk_elsewhere that is not planned" }
            @{ Change = 'OtherProfile'; Text = "the profile 'Another profile' holds a permission on sprk_budget\.sprk_dontmonitor that is not planned" }
            @{ Change = 'TwoReaders'; Text = "2 profiles are named 'Spaarke Monitoring Flag Reader'" }
            @{ Change = 'ReaderPerson'; Text = "Reader' has 1 member\(s\) that are not expected" }
            @{ Change = 'WriterTeam'; Text = "Writer' has 1 team\(s\) as a member" }
            @{ Change = 'StampMigration'; Text = "Stamp' has 1 member\(s\) that are not expected" }
        )) {
        It "field security: $($case.Change), in an apply and in -Verify (exit 1)" {
            $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs) -FlagWorld 'Done' -FlagChange $case.Change
            $r.Exits[0] | Should Be '2'
            $r.Writes[0] | Should Be '0'
            $r.Text | Should Match $case.Text
            $v = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ Verify = $true }) -FlagWorld 'Done' -FlagChange $case.Change
            $v.Exits[0] | Should Be '1'
            $v.Text | Should Match "FAIL +.*$($case.Text)"
        }
    }
}

Describe "the Don't Monitor section: -Verify" {
    It 'passes on a complete world, reading only, also outside dev (must-not-fire: the platform profile has its own rows)' {
        $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ Verify = $true; DataverseUrl = 'https://customer1.crm.dynamics.com' }) -FlagWorld 'Done'
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'VERIFY OK'
        $r.Text | Should Not Match 'DRY.RUN'
        Get-Lines $r 'EXCLUDEDREADS' | Should Be '0'
        Get-Lines $r 'SHAREREADS' | Should Be (($flagTables | Sort-Object) -join ',')
    }
    It 'passes with the migration application in the Stamp while a window is stated, and fails without it there' {
        $with = Get-FlagArgs @{ Verify = $true; ImportWindowOpen = $true; MigrationClientId = $migrationApp }
        (Invoke-AgainstFake 'Fresh' -With $with -FlagWorld 'Done' -FlagChange 'StampMigration').Exits[0] | Should Be '0'
        $r = Invoke-AgainstFake 'Fresh' -With $with -FlagWorld 'Done'
        $r.Exits[0] | Should Be '1'
        $r.Text | Should Match "application $migrationApp is not a member of 'Spaarke Onboarding Monitoring Flag Stamp'"
    }
    It 'fails on an empty world: the column on each table and each profile' {
        $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ Verify = $true })
        $r.Exits[0] | Should Be '1'
        foreach ($t in $flagTables) { $r.Text | Should Match "FAIL +$t\.sprk_dontmonitor is missing" }
        ([regex]::Matches($r.Text, "FAIL +the profile '.*' does not exist")).Count | Should Be 3
    }
    foreach ($case in @(
            @{ Change = 'ColumnWrongType'; Text = 'sprk_budgetrevision\.sprk_dontmonitor is String' }
            @{ Change = 'ColumnWrongDefault'; Text = "sprk_budgetrevision\.sprk_dontmonitor defaults to 'True'" }
            @{ Change = 'ColumnNotSecured'; Text = 'sprk_budgetrevision\.sprk_dontmonitor is not field-secured' }
            @{ Change = 'ColumnMissing'; Text = 'sprk_todo\.sprk_dontmonitor is missing' }
            @{ Change = 'SharedOnRecords'; Text = 'sprk_servicerequest\.sprk_dontmonitor is shared on single records \(2 share\(s\)\)' }
            @{ Change = 'ProfileMissing'; Text = "the profile 'Spaarke Onboarding Monitoring Flag Stamp' does not exist" }
            @{ Change = 'WriterPermMissing'; Text = "'Spaarke Monitoring Flag Writer' has no permission on sprk_budget\.sprk_dontmonitor" }
            @{ Change = 'ReaderWithoutOntology'; Text = "application $ontologyApp is not a member of 'Spaarke Monitoring Flag Reader'" }
            @{ Change = 'WriterOtherApp'; Text = "'Spaarke Monitoring Flag Writer' has 1 member\(s\) that are not expected" }
            @{ Change = 'OntologyNoUser'; Text = "no application user carries application id $ontologyApp" }
            @{ Change = 'AskSaysNo'; Text = "the platform answers that application $bffApp cannot read sprk_invoice\.sprk_dontmonitor" }
            @{ Change = 'AskLeavesOut'; Text = "the platform answers that application $ontologyApp cannot read sprk_invoice\.sprk_dontmonitor" }
        )) {
        It "fails (exit 1): $($case.Change)" {
            $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ Verify = $true }) -FlagWorld 'Done' -FlagChange $case.Change
            $r.Exits[0] | Should Be '1'
            $r.Writes[0] | Should Be '0'
            $r.Text | Should Match "FAIL +$($case.Text)"
        }
    }
    foreach ($case in @(
            @{ Change = 'ColumnUnread'; Text = 'sprk_invoice\.sprk_dontmonitor could not be read \(the call failed, HTTP 403, 0x80040220\)' }
            @{ Change = 'SecuredNotAnswered'; Text = 'the answer about sprk_invoice\.sprk_dontmonitor is incomplete' }
            @{ Change = 'SharesUnread'; Text = 'the shares of sprk_servicerequest\.sprk_dontmonitor on single records could not be read \(the call failed, HTTP 403, 0x80040220\)' }
            @{ Change = 'SharesNoList'; Text = 'the shares of sprk_servicerequest\.sprk_dontmonitor on single records could not be read \(the answer is incomplete' }
            @{ Change = 'ProfilesUnread'; Text = "the profile 'Spaarke Monitoring Flag Reader' and its permissions could not be read" }
            @{ Change = 'MembersUnread'; Text = "the members of 'Spaarke Monitoring Flag Reader' could not be read" }
            @{ Change = 'MembersNoList'; Text = "the members of 'Spaarke Monitoring Flag Reader' could not be read \(the answer is incomplete" }
            @{ Change = 'UserUnread'; Text = "application ${bffApp}: its user could not be read" }
            @{ Change = 'AskRefused'; Text = "the platform could not be asked what application $bffApp can read" }
            @{ Change = 'AskNoAnswer'; Text = "the platform's answer for application $bffApp is empty" }
            @{ Change = 'AskEmpty'; Text = "the platform's answer for application $ontologyApp is empty" }
            @{ Change = 'AskUnknown'; Text = "the platform's answer does not say whether application $bffApp can read sprk_invoice\.sprk_dontmonitor" }
        )) {
        It "is never a pass when a question was not asked or answered (exit 3): $($case.Change)" {
            $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ Verify = $true }) -FlagWorld 'Done' -FlagChange $case.Change
            $r.Text | Should Match "NOT ASKED +$($case.Text)"
            $r.Text | Should Not Match 'VERIFY OK'
            $r.Text | Should Not Match 'Pat'
            $r.Exits[0] | Should Be '3'
        }
    }
    It 'reports a person, another application and a team as a count, without a name or an id' {
        foreach ($change in 'ReaderPerson', 'WriterOtherApp', 'WriterTeam', 'SharedOnRecords') {
            $r = Invoke-AgainstFake 'Fresh' -With (Get-FlagArgs @{ Verify = $true }) -FlagWorld 'Done' -FlagChange $change
            $own = $r.Text -replace '(?m)^RUNNER-.*$', ''
            $own | Should Not Match 'Pat|u-person|u-other|team-1|share-\d|07700000'
        }
    }
}
