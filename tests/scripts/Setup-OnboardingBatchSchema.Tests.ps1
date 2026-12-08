# tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 011: scripts/dataverse/Setup-OnboardingBatchSchema.ps1, LIVE mode against a fake Dataverse
# (tests/scripts/fixtures/Invoke-OnboardingBatchSchemaAgainstFake.ps1, a child process, no network). They prove the final Verify step
# really checks what the run planned:
#   - the world as planned: Verify passes, exit 0, nothing written;
#   - an existing lookup with the wrong delete behaviour (nothing before Verify reads it): exit 1 and the finding names the column;
#   - a created column that reads back with the wrong type: exit 1 and the finding names the column and both types.
# Before the fix (the script never copied Expect from the shared state, so Verify looped over nothing) the two failing worlds exited 0.
#
# Pester 3.4 under pwsh 7 (not Windows PowerShell 5.1, not Pester 6):  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingBatchSchema.ps1'

function Invoke-AgainstFake([string]$Scenario, [switch]$IncludeDecisionRecordLookup) {
    $fixture = Join-Path $PSScriptRoot 'fixtures/Invoke-OnboardingBatchSchemaAgainstFake.ps1'
    $extra = @(if ($IncludeDecisionRecordLookup) { '-IncludeDecisionRecordLookup' })
    $raw = (& pwsh -NoProfile -File $fixture -ScriptPath $script:ScriptPath -Scenario $Scenario @extra 2>&1 | Out-String)
    $text = [regex]::Replace($raw, "\x1b\[[0-9;]*m", '')
    $exit = [regex]::Match($text, 'RUNNER-EXIT: (-?\d+)').Groups[1].Value
    $writes = [regex]::Match($text, 'RUNNER-NONGET: (\d+)').Groups[1].Value
    $drReads = [regex]::Match($text, 'RUNNER-DRLOOKUPREADS: (\d+)').Groups[1].Value
    return [pscustomobject]@{ Text = $text; Exit = $exit; Writes = $writes; DecisionLookupReads = $drReads }
}

Describe 'the script text' {
    $text = Get-Content -LiteralPath $script:ScriptPath -Raw

    It 'copies Expect from the shared state, as the sibling schema scripts do' {
        $text | Should Match '\$script:Expect\s*=\s*\$State\.Expect'
    }
}

Describe 'the Verify step (LIVE run against the fake Dataverse)' {
    It 'passes on the world the script plans (exit 0, nothing written, columns checked)' {
        $r = Invoke-AgainstFake 'Ok'
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'all columns, options, lookups and field security read back as planned'
    }

    It 'fails (exit 1) when an existing lookup has the wrong delete behaviour' {
        $r = Invoke-AgainstFake 'BadCascade'
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match "sprk_importbatch\.sprk_approval delete behaviour is 'Cascade', expected RemoveLink"
    }

    It 'fails (exit 1) when a created column reads back with the wrong type' {
        $r = Invoke-AgainstFake 'WrongTypeAfterCreate'
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'Verification failed'
        $r.Text | Should Match 'sprk_importbatch\.sprk_failurecode is Memo, expected String'
    }
}

# spaarke-data-onboarding-r1 task 036a: section D, the Decision Record subject lookup sprk_regardingimportbatch (behind
# -IncludeDecisionRecordLookup; Delete and Archive RemoveLink, the rest NoCascade).
Describe 'section D: the Decision Record subject lookup (-IncludeDecisionRecordLookup)' {
    It 'is SKIPPED without the switch and reads nothing about the lookup' {
        $r = Invoke-AgainstFake 'Ok'
        $r.Exit | Should Be '0'
        $r.Text | Should Match 'SKIPPED\s+section D is off'
        $r.DecisionLookupReads | Should Be '0'
    }

    It 'with the switch, passes Verify on the world as planned (exit 0, nothing written, the lookup read)' {
        $r = Invoke-AgainstFake 'Ok' -IncludeDecisionRecordLookup
        $r.Exit | Should Be '0'
        $r.Writes | Should Be '0'
        $r.Text | Should Match 'skipped\s+sprk_regardingimportbatch \(exists, Lookup -> sprk_importbatch\)'
        $r.Text | Should Match 'all columns, options, lookups and field security read back as planned'
        [int]$r.DecisionLookupReads | Should BeGreaterThan 0
    }

    It 'with the switch, fails (exit 1) when the lookup''s Archive cascade is not RemoveLink' {
        $r = Invoke-AgainstFake 'BadDecisionArchive' -IncludeDecisionRecordLookup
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
