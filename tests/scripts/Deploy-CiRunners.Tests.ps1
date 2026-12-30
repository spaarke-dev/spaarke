# Tests for scripts/ci-runners/Deploy-CiRunners.ps1 (ci-self-hosting-r1 task 030).
# Run: Invoke-Pester -Path tests/scripts/Deploy-CiRunners.Tests.ps1 (Pester 5; CI pins 5.7.1).
#
# `az` is a function that stands in for Azure and records every call: no sign-in, no network, no Bicep compiler.
# "Nothing was deployed" is asserted on the recorded calls: every call must be on the list of read-only ones.

BeforeAll {
    $script:ScriptPath = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' 'scripts' 'ci-runners' 'Deploy-CiRunners.ps1')).Path
    $script:KeyFile = Join-Path $TestDrive 'id.pub'
    Set-Content -LiteralPath $script:KeyFile -Value 'ssh-ed25519 AAAATESTKEY test@example'
    $script:SavedKey = $env:CI_RUNNERS_ADMIN_PUBLIC_KEY
    $script:SavedNumbers = $env:CI_RUNNERS_VM_NUMBERS

    # Global, because the script under test runs in its own scope.
    function global:az {
        $line = $args -join ' '
        $global:CiAz.Calls.Add($line)
        $global:LASTEXITCODE = 0
        switch -Regex ($line) {
            '^bicep build-params ' {
                $compiled = @{ parameters = @{
                        location = @{ value = 'eastus' }; vmSize = @{ value = 'Standard_D16ads_v5' }; vmCount = @{ value = $global:CiAz.VmCount }
                    }
                } | ConvertTo-Json -Depth 5
                # Not Set-Content: under -WhatIf it would write nothing, unlike az.
                [System.IO.File]::WriteAllText($args[$args.IndexOf('--outfile') + 1], $compiled)
                return
            }
            '^account show ' { return 'Test subscription' }
            '^group exists ' { return "$($global:CiAz.GroupExists)".ToLowerInvariant() }
            '^vm list-skus ' {
                return '[{"name":"Standard_D16ads_v5","family":"standardDADSv5Family","capabilities":[{"name":"vCPUs","value":"16"}]}]'
            }
            '^vm list-usage ' {
                return ConvertTo-Json -Depth 5 -InputObject @(
                    @{ name = @{ value = 'standardDADSv5Family' }; limit = $global:CiAz.FamilyLimit; currentValue = $global:CiAz.Used }
                    @{ name = @{ value = 'cores' }; limit = $global:CiAz.RegionLimit; currentValue = $global:CiAz.Used })
            }
            '^vm list ' {
                return ConvertTo-Json -Depth 5 -InputObject @($global:CiAz.Vms | ForEach-Object { @{ name = $_; provisioningState = 'Succeeded' } })
            }
            '^deployment group (what-if|create) ' {
                $global:CiAz.DeployedNumbers = $env:CI_RUNNERS_VM_NUMBERS
                $global:CiAz.DeployedKey = $env:CI_RUNNERS_ADMIN_PUBLIC_KEY
                return
            }
            '^group create ' { return }
            default { throw "Unexpected az call: $line" }
        }
    }

    function Invoke-Deploy([hashtable]$Parameters = @{}) {
        $script:Output = & $script:ScriptPath -AdminPublicKeyPath $script:KeyFile @Parameters *>&1 | Out-String
        $script:ExitCode = $LASTEXITCODE
    }

    function Get-Write {
        $global:CiAz.Calls | Where-Object {
            $_ -notmatch '^(bicep build-params|account show|group exists|vm list|vm list-skus|vm list-usage|deployment group what-if) '
        }
    }
}

AfterAll {
    Remove-Item Function:\az -ErrorAction SilentlyContinue
    Remove-Variable -Name CiAz -Scope Global -ErrorAction SilentlyContinue
    $env:CI_RUNNERS_ADMIN_PUBLIC_KEY = $script:SavedKey
    $env:CI_RUNNERS_VM_NUMBERS = $script:SavedNumbers
}

Describe 'Deploy-CiRunners.ps1' {
    BeforeEach {
        $global:CiAz = @{
            Calls = [System.Collections.Generic.List[string]]::new(); VmCount = 1; GroupExists = $true; Vms = @()
            FamilyLimit = 100; RegionLimit = 100; Used = 0; DeployedNumbers = $null; DeployedKey = $null
        }
        $env:CI_RUNNERS_ADMIN_PUBLIC_KEY = 'before'
        $env:CI_RUNNERS_VM_NUMBERS = 'before'
    }

    Context 'quota' {
        It 'stops before any write when the VM family quota is short' {
            $global:CiAz.FamilyLimit = 20
            $global:CiAz.Used = 10

            Invoke-Deploy @{ Confirm = $false }

            $ExitCode | Should -Be 4
            $Output | Should -Match 'quota short in eastus for family standardDADSv5Family: need 16 vCPUs, 10 available'
            Get-Write | Should -BeNullOrEmpty
            $global:CiAz.Calls -match '^deployment ' | Should -BeNullOrEmpty
        }

        It 'stops before any write when the regional quota is short' {
            $global:CiAz.RegionLimit = 15

            Invoke-Deploy @{ Confirm = $false }

            $ExitCode | Should -Be 4
            $Output | Should -Match 'total regional vCPUs\): need 16 vCPUs, 15 available'
            Get-Write | Should -BeNullOrEmpty
            $global:CiAz.Calls -match '^deployment ' | Should -BeNullOrEmpty
        }

        It 'stops a what-if as well' {
            $global:CiAz.FamilyLimit = 0

            Invoke-Deploy @{ WhatIf = $true }

            $ExitCode | Should -Be 4
            $global:CiAz.Calls -match '^deployment ' | Should -BeNullOrEmpty
        }

        It 'asks only for the vCPUs of the VMs it will create' {
            $global:CiAz.VmCount = 2
            $global:CiAz.Vms = @('vm-ci-runner-01')
            $global:CiAz.Used = 16
            $global:CiAz.FamilyLimit = 32
            $global:CiAz.RegionLimit = 32

            Invoke-Deploy @{ Confirm = $false }

            $ExitCode | Should -Be 0
            $global:CiAz.DeployedNumbers | Should -Be '[2]'
        }

        It 'needs the sum for several VMs' {
            $global:CiAz.VmCount = 2
            $global:CiAz.FamilyLimit = 31

            Invoke-Deploy @{ Confirm = $false }

            $ExitCode | Should -Be 4
            $Output | Should -Match 'need 32 vCPUs, 31 available'
        }
    }

    Context '-WhatIf' {
        It 'runs what-if and performs no write' {
            Invoke-Deploy @{ WhatIf = $true }

            $ExitCode | Should -Be 0
            @($global:CiAz.Calls -match '^deployment group what-if ').Count | Should -Be 1
            Get-Write | Should -BeNullOrEmpty
        }

        It 'does not create a missing resource group' {
            $global:CiAz.GroupExists = $false

            Invoke-Deploy @{ WhatIf = $true }

            $ExitCode | Should -Be 5
            Get-Write | Should -BeNullOrEmpty
        }
    }

    Context 'VM selection' {
        It 'deploys every VM into a new resource group' {
            $global:CiAz.GroupExists = $false
            $global:CiAz.VmCount = 2

            Invoke-Deploy @{ Confirm = $false }

            $ExitCode | Should -Be 0
            Get-Write | Should -HaveCount 2
            @(Get-Write)[0] | Should -Match '^group create '
            @(Get-Write)[1] | Should -Match '^deployment group create '
            $global:CiAz.DeployedNumbers | Should -Be '[1,2]'
            $global:CiAz.DeployedKey | Should -Be 'ssh-ed25519 AAAATESTKEY test@example'
        }

        It 'passes a single VM as an array' {
            Invoke-Deploy @{ Confirm = $false }

            $global:CiAz.DeployedNumbers | Should -Be '[1]'
        }

        It 'deploys the one that was deleted, and leaves the other alone' {
            $global:CiAz.VmCount = 2
            $global:CiAz.Vms = @('vm-ci-runner-02', 'vm-something-else')

            Invoke-Deploy @{ Confirm = $false }

            $global:CiAz.DeployedNumbers | Should -Be '[1]'
            $Output | Should -Match 'vm-ci-runner-02 \(Succeeded\); not changed'
        }

        It 'does nothing when every VM exists' {
            $global:CiAz.Vms = @('vm-ci-runner-01')

            Invoke-Deploy @{ Confirm = $false }

            $ExitCode | Should -Be 0
            $Output | Should -Match 'nothing to deploy'
            $global:CiAz.Calls -match '^deployment ' | Should -BeNullOrEmpty
        }

        It 'deploys only the VM named with -VmNumber' {
            $global:CiAz.VmCount = 3

            Invoke-Deploy @{ Confirm = $false; VmNumber = '2' }

            $global:CiAz.DeployedNumbers | Should -Be '[2]'
        }

        It 'reads a comma-separated -VmNumber as a list, as pwsh -File passes it' {
            $global:CiAz.VmCount = 12

            Invoke-Deploy @{ Confirm = $false; VmNumber = '1,2' }

            $global:CiAz.DeployedNumbers | Should -Be '[1,2]'
        }

        It 'refuses a named VM that already exists' {
            $global:CiAz.VmCount = 2
            $global:CiAz.Vms = @('vm-ci-runner-01')

            Invoke-Deploy @{ Confirm = $false; VmNumber = '1,2' }

            $ExitCode | Should -Be 6
            $Output | Should -Match 'vm-ci-runner-01 already exists'
            $global:CiAz.Calls -match '^deployment ' | Should -BeNullOrEmpty
        }

        It 'refuses a number above vmCount' {
            Invoke-Deploy @{ Confirm = $false; VmNumber = '2' }

            $ExitCode | Should -Be 6
            $global:CiAz.Calls -match '^deployment ' | Should -BeNullOrEmpty
        }
    }

    It 'restores the environment variables it sets, also after a refusal' {
        Invoke-Deploy @{ Confirm = $false }
        $env:CI_RUNNERS_ADMIN_PUBLIC_KEY, $env:CI_RUNNERS_VM_NUMBERS | Should -Be @('before', 'before')

        $global:CiAz.FamilyLimit = 0
        Invoke-Deploy @{ Confirm = $false }
        $env:CI_RUNNERS_ADMIN_PUBLIC_KEY, $env:CI_RUNNERS_VM_NUMBERS | Should -Be @('before', 'before')
    }

    It 'refuses a private key file' {
        $private = Join-Path $TestDrive 'id'
        Set-Content -LiteralPath $private -Value "-----BEGIN OPENSSH PRIVATE KEY-----`nx`n-----END OPENSSH PRIVATE KEY-----"

        & $script:ScriptPath -AdminPublicKeyPath $private -Confirm:$false *>&1 | Out-Null

        $LASTEXITCODE | Should -Be 2
        $global:CiAz.Calls | Should -BeNullOrEmpty
    }
}
