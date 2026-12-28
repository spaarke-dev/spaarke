# tests/scripts/Setup-OnboardingLandingSchema.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 012: scripts/dataverse/Setup-OnboardingLandingSchema.ps1 against a STATEFUL fake Dataverse
# (tests/scripts/fixtures/Invoke-OnboardingLandingSchemaAgainstFake.ps1, a child process, no network). They prove:
#   - -DryRun writes nothing and lists, per table, the columns, lookup and key plus the event option, label column and document flag;
#   - sprk_invoice gets the sprk_importbatch lookup ONLY (owner decision E-4), and Verify reads that lookup back;
#   - sprk_externalidentifier is never touched (owner decision Q-O5);
#   - a live run creates everything, waits for every key, verifies, and a SECOND run changes nothing (exit 0, no write);
#   - sprk_sourceasof is created with an explicit DateTimeBehavior, and Verify fails when it reads back otherwise;
#   - the empty-pair check runs after the keys are Active and says PROVEN or NOT PROVABLE per table;
#   - exit 2 (before any write) for a taken option 4, a label at another value, a wrong DateTimeBehavior or length, a missing batch
#     table, a full key table and a key name used on other columns; exit 3 for a Failed key (naming the table) and exit 4 for a
#     key still building when the wait ends; no IP table, _ref table or account is ever written.
#
# Pester 3.4 under pwsh 7 (not Windows PowerShell 5.1, not Pester 6):  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-OnboardingLandingSchema.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingLandingSchema.ps1'

function Invoke-AgainstFake([string]$Scenario, [int]$Runs = 1, [switch]$DryRun, [int]$KeyWaitMinutes = 180) {
    $fixture = Join-Path $PSScriptRoot 'fixtures/Invoke-OnboardingLandingSchemaAgainstFake.ps1'
    $a = @('-NoProfile', '-File', $fixture, '-ScriptPath', $script:ScriptPath, '-Scenario', $Scenario, '-Runs', $Runs, '-KeyWaitMinutes', $KeyWaitMinutes)
    if ($DryRun) { $a += '-DryRun' }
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

Describe '-DryRun' {
    $r = Invoke-AgainstFake 'Fresh' -DryRun
    It 'exits 0 and writes nothing' {
        $r.Exits[0] | Should Be '0'
        $r.Writes[0] | Should Be '0'
        $r.Text | Should Match 'DRY-RUN'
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
