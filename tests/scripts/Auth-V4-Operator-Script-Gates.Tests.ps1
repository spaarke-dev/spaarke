# tests/scripts/Auth-V4-Operator-Script-Gates.Tests.ps1
# ---------------------------------------------------------------------------
# Row: customer-provisioning-orchestration-r1 punch row A38c
#   (projects/customer-provisioning-orchestration-r1/notes/auth-v4-integration-draft-punch-rows.md)
#
# §11 justification (root CLAUDE.md — Existing / Extension / Cost-of-doing-nothing):
#   Existing  — the only test surface for the shared A38c gate and the three gated operator scripts.
#   Extension — exercises the shared A38c gate (scripts/common/Assert-SpaarkeSecretFreeGate.ps1) that
#               all three gated operator scripts consume, plus source-level regression guards on the
#               three scripts themselves.
#   Cost-of-doing-nothing — without these tests, a future edit to the shared gate function (or an
#               accidental re-introduction of a BFF-API-ClientSecret / Dataverse-ClientSecret write
#               path in one of the three gated scripts) would go undetected until a live rotation /
#               seed run against a secret-free or unmigrated environment produced the exact silent
#               reversal this row was created to close.
#
# Runs in CI: job `verdict-script-tests` in .github/workflows/ci-standalone-checks.yml (#4538). No
# network and no Azure login: every `az` call is shadowed by a PowerShell function.
#
# Pester 5+:  Invoke-Pester tests/scripts/Auth-V4-Operator-Script-Gates.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $gateScript = Join-Path $repoRoot 'scripts/common/Assert-SpaarkeSecretFreeGate.ps1'
    $script:gateScriptForwardSlash = $gateScript -replace '\\', '/'

    . $gateScript

    # ---------------------------------------------------------------------------
    # Helper: shadow the real `az` executable for the duration of one test. A PowerShell function in
    # global scope takes precedence over the external application (`az.cmd` on Windows, `az` on Linux)
    # for unqualified calls. The child process below uses the same technique, so both paths mock `az` in
    # one way. This helper wraps that pattern so callers don't restate it.
    # ---------------------------------------------------------------------------
    function Set-A38cAzShadow {
        param([Parameter(Mandatory = $true)][scriptblock]$Body)
        Set-Item -Path function:global:az -Value $Body
    }
    function Remove-A38cAzShadow {
        Remove-Item -Path function:global:az -ErrorAction SilentlyContinue
    }

    # ---------------------------------------------------------------------------
    # Helper: run a snippet in a CHILD pwsh process. Assert-SpaarkeSecretFreeGateNotTripped calls
    # `exit 7` on refusal, which would terminate the Pester test runner itself if invoked in-process
    # with the marker tripped — spawning a child process is the standard-safe pattern for testing
    # exit-calling code. The child process defines its OWN plain `function az { ... }` shadow (same
    # technique as Set-A38cAzShadow above), since it runs as fresh process state.
    # ---------------------------------------------------------------------------
    function Invoke-A38cGateChildProcess {
        param(
            [Parameter(Mandatory = $true)][string]$AzMockBody,
            [Parameter(Mandatory = $true)][string]$AssertCall
        )

        $tmpScript = Join-Path ([System.IO.Path]::GetTempPath()) ("a38c-child-{0}.ps1" -f ([guid]::NewGuid()))
        $childSource = @"
Set-StrictMode -Version Latest
. '$gateScriptForwardSlash'
function az { $AzMockBody }
$AssertCall
Write-Output '__A38C_TEST_REACHED_END__'
"@
        Set-Content -Path $tmpScript -Value $childSource -Encoding UTF8

        try {
            $output = & pwsh -NoProfile -File $tmpScript 2>&1 | Out-String
            $exitCode = $LASTEXITCODE
            return [PSCustomObject]@{ ExitCode = $exitCode; Output = $output }
        }
        finally {
            Remove-Item -Path $tmpScript -ErrorAction SilentlyContinue
        }
    }
}

Describe "Test-SpaarkeSecretFreeMarker (A38c)" {

    AfterEach {
        Remove-A38cAzShadow
    }

    It "returns true when -CredentialMode is 'secret-free' (case-insensitive), without calling az" {
        Set-A38cAzShadow { throw "az must not be called when CredentialMode short-circuits" }
        $result = Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-test' -CredentialMode 'Secret-Free'
        $result | Should -Be $true
    }

    It "returns true when the KV tag 'spaarke-secret-free-identity' is present" {
        Set-A38cAzShadow { $global:LASTEXITCODE = 0; return "true" }
        $result = Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-test'
        $result | Should -Be $true
    }

    It "returns false when the KV tag is absent (empty tsv output) — backwards compat" {
        Set-A38cAzShadow { $global:LASTEXITCODE = 0; return "" }
        $result = Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-test'
        $result | Should -Be $false
    }

    It "returns false (does not block) when az fails — vault not found / no access" {
        Set-A38cAzShadow { $global:LASTEXITCODE = 1; return $null }
        $result = Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-nonexistent'
        $result | Should -Be $false
    }

    It "is idempotent — repeated calls against a marker-tagged vault return true every time" {
        Set-A38cAzShadow { $global:LASTEXITCODE = 0; return "true" }
        foreach ($i in 1..3) {
            (Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-test') | Should -Be $true
        }
    }

    It "is idempotent — repeated calls against a pre-migration vault return false every time" {
        Set-A38cAzShadow { $global:LASTEXITCODE = 0; return "" }
        foreach ($i in 1..3) {
            (Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-test') | Should -Be $false
        }
    }

    It "works identically across N distinct per-customer (Model 2) vault names" {
        Set-A38cAzShadow {
            # Simulate per-customer vaults: only 'kv-acme-2-kv' carries the marker.
            # $args[1] is the value passed to --name (args[0] is the literal 'show' subcommand
            # is not present here since Test-SpaarkeSecretFreeMarker calls `az keyvault show
            # --name $KeyVaultName --query ... -o tsv`).
            if ($args -contains 'kv-acme-2-kv') { $global:LASTEXITCODE = 0; return "true" }
            $global:LASTEXITCODE = 0
            return ""
        }
        (Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-acme-1-kv' -CustomerId 'acme1') | Should -Be $false
        (Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-acme-2-kv' -CustomerId 'acme2') | Should -Be $true
        (Test-SpaarkeSecretFreeMarker -KeyVaultName 'kv-acme-3-kv' -CustomerId 'acme3') | Should -Be $false
    }
}

Describe "Assert-SpaarkeSecretFreeGateNotTripped (A38c)" {

    Context "marker present (secret-free) — FAIL LOUD" {

        It "exits with code 7 (non-zero) and never proceeds past the gate" {
            $r = Invoke-A38cGateChildProcess `
                -AzMockBody "`$global:LASTEXITCODE = 0; return 'true'" `
                -AssertCall "Assert-SpaarkeSecretFreeGateNotTripped -SecretName 'ServiceBus-ConnectionString' -KeyVaultName 'kv-test'"

            $r.ExitCode | Should -Be 7
            $r.Output   | Should -Not -Match '__A38C_TEST_REACHED_END__'
        }

        It "names the marker and links the A38a omit contract in the refusal message" {
            $r = Invoke-A38cGateChildProcess `
                -AzMockBody "`$global:LASTEXITCODE = 0; return 'true'" `
                -AssertCall "Assert-SpaarkeSecretFreeGateNotTripped -SecretName 'ServiceBus-ConnectionString' -KeyVaultName 'kv-test'"

            $r.Output | Should -Match 'ServiceBus-ConnectionString'
            $r.Output | Should -Match 'spaarke-secret-free-identity'
            $r.Output | Should -Match 'A38a'
            $r.Output | Should -Match 'auth\.md'
        }

        It "is idempotent — repeated invocations against a marker-tagged env refuse consistently (no partial writes)" {
            foreach ($i in 1..3) {
                $r = Invoke-A38cGateChildProcess `
                    -AzMockBody "`$global:LASTEXITCODE = 0; return 'true'" `
                    -AssertCall "Assert-SpaarkeSecretFreeGateNotTripped -SecretName 'ServiceBus-ConnectionString' -KeyVaultName 'kv-test'"
                $r.ExitCode | Should -Be 7
            }
        }
    }

    Context "marker absent — backwards compatible fallthrough" {

        It "returns normally (no exit, no error) and lets the caller's write proceed unchanged" {
            $r = Invoke-A38cGateChildProcess `
                -AzMockBody "`$global:LASTEXITCODE = 0; return ''" `
                -AssertCall "Assert-SpaarkeSecretFreeGateNotTripped -SecretName 'ServiceBus-ConnectionString' -KeyVaultName 'kv-test'"

            $r.ExitCode | Should -Be 0
            $r.Output   | Should -Match '__A38C_TEST_REACHED_END__'
        }

        It "is idempotent — repeated invocations against a pre-migration env behave identically every time" {
            foreach ($i in 1..3) {
                $r = Invoke-A38cGateChildProcess `
                    -AzMockBody "`$global:LASTEXITCODE = 0; return ''" `
                    -AssertCall "Assert-SpaarkeSecretFreeGateNotTripped -SecretName 'AiSearch--AdminKey' -KeyVaultName 'kv-test'"
                $r.ExitCode | Should -Be 0
                $r.Output   | Should -Match '__A38C_TEST_REACHED_END__'
            }
        }
    }
}

Describe "Source-level regression guards (A38c no-regress obligations)" {

    BeforeDiscovery {
        $gatedScripts = @(
            @{ Name = 'Rotate-Secrets.ps1' }
            @{ Name = 'Seed-ProductionKeyVault.ps1' }
            @{ Name = 'Provision-Customer.ps1' }
        )
    }

    # -ErrorAction Stop: a source that cannot be read must fail the tests. An empty source would
    # satisfy every `Should -Not -Match` guard below.
    BeforeAll {
        $rotateSecretsSource  = Get-Content -Raw -ErrorAction Stop (Join-Path $repoRoot 'scripts/Rotate-Secrets.ps1')
        $seedKeyVaultSource   = Get-Content -Raw -ErrorAction Stop (Join-Path $repoRoot 'scripts/Seed-ProductionKeyVault.ps1')
        $provisionCustomerSrc = Get-Content -Raw -ErrorAction Stop (Join-Path $repoRoot 'scripts/Provision-Customer.ps1')
    }

    It "Rotate-Secrets.ps1: BFF-API-ClientSecret rotation remains a documented no-op (not reintroduced)" {
        $rotateSecretsSource | Should -Match 'BFF-API-ClientSecret'
        $rotateSecretsSource | Should -Match 'RETIRED 2026-08-24'
        # NEGATIVE: no actual credential-reset call for the BFF app registration
        $rotateSecretsSource | Should -Not -Match 'az ad app credential reset[^\n]*BFF'
    }

    It "Rotate-Secrets.ps1: no Redis key rotation (task 242: every Spaarke Redis is Entra-only, no key to rotate)" {
        # NEGATIVE: the removed Redis branch must not come back
        $rotateSecretsSource | Should -Not -Match 'function Rotate-RedisKey'
        $rotateSecretsSource | Should -Not -Match 'az redis regenerate-keys'
    }

    It "Rotate-Secrets.ps1: the platform ServiceBus-ConnectionString gate is present" {
        ([regex]::Matches($rotateSecretsSource, 'Assert-SpaarkeSecretFreeGateNotTripped -SecretName "ServiceBus-ConnectionString"')).Count | Should -Be 1
    }

    It "Rotate-Secrets.ps1: customer-scope Storage and Service Bus rotation is retired (task 244: stamps are keyless)" {
        # NEGATIVE: no storage-key renewal anywhere, and the customer branch never calls a rotation function
        $rotateSecretsSource | Should -Not -Match 'function Rotate-StorageKey'
        $rotateSecretsSource | Should -Not -Match 'az storage account keys renew'
        $customerBranch = [regex]::Match($rotateSecretsSource, '(?s)function Rotate-CustomerSecrets.*?\n\}').Value
        $customerBranch | Should -Match 'Retired by task 244'
        $customerBranch | Should -Not -Match 'Rotate-ServiceBusKey `'
    }

    It "Rotate-Secrets.ps1: gate comments document Model 1 vs Model 2 fleet consistency" {
        $rotateSecretsSource | Should -Match 'Model 1'
        $rotateSecretsSource | Should -Match 'Model 2'
        $rotateSecretsSource | Should -Match 'per-customer'
    }

    It "Seed-ProductionKeyVault.ps1: BFF-API-ClientSecret is NOT seeded (verified removed per auth-v4 task 033)" {
        $seedKeyVaultSource | Should -Not -Match 'Set-VaultSecret -Name "BFF-API-ClientSecret"'
    }

    It "Seed-ProductionKeyVault.ps1: both ServiceBus-ConnectionString and AiSearch--AdminKey gates are present" {
        $seedKeyVaultSource | Should -Match 'Assert-SpaarkeSecretFreeGateNotTripped -SecretName "ServiceBus-ConnectionString" -KeyVaultName \$VaultName'
        $seedKeyVaultSource | Should -Match 'Assert-SpaarkeSecretFreeGateNotTripped -SecretName "AiSearch--AdminKey" -KeyVaultName \$VaultName'
    }

    It 'Provision-Customer.ps1: ServiceBus-ConnectionString gate precedes the $secrets hashtable write' {
        $gateIndex = $provisionCustomerSrc.IndexOf('Assert-SpaarkeSecretFreeGateNotTripped -SecretName "ServiceBus-ConnectionString"')
        $hashtableIndex = $provisionCustomerSrc.IndexOf('$secrets = [ordered]@{')
        $gateIndex | Should -Not -Be -1
        $hashtableIndex | Should -Not -Be -1
        ($gateIndex -lt $hashtableIndex) | Should -Be $true
    }

    It "Provision-Customer.ps1 carries an optional deprecation banner naming L2 control-plane supersession" {
        $provisionCustomerSrc | Should -Match 'legacy'
        $provisionCustomerSrc | Should -Match 'provision-environment'
    }

    It '<Name>: Dataverse-ClientSecret is never written (protected under §6.5 Path A through 2027-03-23)' -ForEach $gatedScripts {
        $source = Get-Content -Raw -ErrorAction Stop (Join-Path $repoRoot "scripts/$Name")
        $source | Should -Not -Match 'az keyvault secret set[^\n]*Dataverse-ClientSecret'
        $source | Should -Not -Match 'Set-VaultSecret -Name "Dataverse-ClientSecret"'
        $source | Should -Not -Match '"Dataverse-ClientSecret"\s*=\s*'
    }

    It '<Name>: dot-sources the shared A38c gate module' -ForEach $gatedScripts {
        $source = Get-Content -Raw -ErrorAction Stop (Join-Path $repoRoot "scripts/$Name")
        $source | Should -Match "common/Assert-SpaarkeSecretFreeGate\.ps1"
    }
}
