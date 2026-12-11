# tests/scripts/Compare-TestHostBudget.Tests.ps1
# ---------------------------------------------------------------------------
# scripts/quality/Compare-TestHostBudget.ps1 fails the nightly run when a test class of Sprk.Bff.Api.Tests
# starts more BFF hosts than tests/unit/Sprk.Bff.Api.Tests/host-budget.json allows (bff-test-host-sharing-r1, FR-13).
# These tests run the real script as a child process over ledger files in the format TestHostStartLedger.cs writes.
#
# Must-fire controls (each fails if the guard it protects is removed):
#   - a listed class over its row                      -> exit 1, class named
#   - an unlisted class with 2 hosts (default is 1)    -> exit 1, class named
#   - a ledger with no BFF start line, a missing ledger, a malformed budget -> exit 2 (no data is not a pass)
#   - per-test hosts a test-class constructor built (start "-", stop naming the test) -> charged to that class, exit 1
#   - the ledger's start- or stop-line column order changes -> the format pin below fails
#   - a pattern the shell expanded (one argument per file) -> every file counted, none written to (#4046);
#     a file named twice counts once against MinLedgerFiles; a stray argument naming no file -> exit 2
# Must-not-fire controls: within budget -> exit 0; under budget -> exit 0 and "Can be lowered"; slim hosts and
# hosts of no class never fail; a class-fixture host (start and stop outside every test), a host never stopped and a
# 4-column stop line stay with no class; the checked-in budget accepts a ledger of exactly its own counts.
#
# Pester 5+:  Invoke-Pester tests/scripts/Compare-TestHostBudget.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $script:RepoRoot 'scripts' 'quality' 'Compare-TestHostBudget.ps1'
    $script:RealBudget = Join-Path $script:RepoRoot 'tests' 'unit' 'Sprk.Bff.Api.Tests' 'host-budget.json'
    $script:Pwsh = (Get-Process -Id $PID).Path

    $script:A = 'Sprk.Bff.Api.Tests.Api.Office.AlphaContractTests'
    $script:B = 'Sprk.Bff.Api.Tests.Api.Office.BetaContractTests'
    $script:C = 'Sprk.Bff.Api.Tests.Api.Documents.GammaTests'

    # One ledger "start" line, in the column order TestHostStartLedger.cs writes.
    function New-StartLine([string] $Class, [string] $Kind = 'bff', [int] $Id = 1, [string] $Method = 'Some_test') {
        "start`t$Id`t2026-12-09T14:48:15.4536020Z`t$Kind`t23`t$Class`t$Method"
    }

    # A ledger from { class = bffHostCount } plus the other event lines the real ledger interleaves.
    function New-Ledger([string] $Path, [hashtable] $Bff, [hashtable] $Slim = @{}) {
        $lines = New-Object System.Collections.Generic.List[string]
        $id = 0
        foreach ($k in $Bff.Keys) {
            for ($i = 0; $i -lt $Bff[$k]; $i++) {
                $id++
                $lines.Add((New-StartLine $k 'bff' $id))
                $lines.Add("ready`t$id`t2026-12-09T14:48:15.4795866Z`t49")
                $lines.Add("req1`t$id`t2026-12-09T14:48:15.5`t12`t/api/x")
                $lines.Add("stop`t$id`t2026-12-09T14:48:16.1`t1")
            }
        }
        foreach ($k in $Slim.Keys) {
            for ($i = 0; $i -lt $Slim[$k]; $i++) { $id++; $lines.Add((New-StartLine $k 'slim' $id)) }
        }
        [IO.File]::WriteAllLines($Path, $lines)
    }

    # Host events as TestHostStartLedger.cs writes them: start (class "-" = outside a test) and a 6-column stop line.
    function New-HostLines([int] $Id, [string] $StartClass, [string] $StopClass) {
        "start`t$Id`t2026-12-09T14:48:15.4536020Z`tbff`t23`t$StartClass`t$(if ($StartClass -eq '-') { '-' } else { 'Some_test' })"
        "ready`t$Id`t2026-12-09T14:48:15.4795866Z`t49"
        if ($StopClass) { "stop`t$Id`t2026-12-09T14:48:16.1`t1`t$StopClass`t$(if ($StopClass -eq '-') { '-' } else { 'Some_test' })" }
    }

    function New-Budget([string] $Path, [hashtable] $Rows = @{}, $Default = 1, $Version = 1) {
        $classes = @($Rows.Keys | ForEach-Object { @{ class = $_; maxHosts = $Rows[$_]; reason = 'test row' } })
        @{ version = $Version; defaultMaxHosts = $Default; classes = $classes } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Path -Encoding utf8
    }

    function Invoke-Compare([string[]] $Ledger, [string] $Budget, [int] $MinLedgerFiles = 1) {
        $out = & $script:Pwsh -NoProfile -File $script:Script -LedgerPath $Ledger -BudgetPath $Budget -MinLedgerFiles $MinLedgerFiles 2>&1 | Out-String
        [pscustomobject]@{ Exit = $LASTEXITCODE; Output = $out }
    }

    # As the nightly step calls it: in-process, with a quoted pattern the script resolves itself. Invoke-Compare cannot
    # show that on Linux and macOS: there pwsh expands a wildcard in a native command's arguments, variables included,
    # so the child gets one argument per match (#4046). An encoded command carries no wildcard for the shell to see.
    function Invoke-CompareInProcess([string] $Pattern, [string] $Budget) {
        $q = { param($s) "'" + ($s -replace "'", "''") + "'" }
        $cmd = "& $(& $q $script:Script) -LedgerPath $(& $q $Pattern) -BudgetPath $(& $q $Budget); exit `$LASTEXITCODE"
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
        $out = & $script:Pwsh -NoProfile -EncodedCommand $encoded 2>&1 | Out-String
        [pscustomobject]@{ Exit = $LASTEXITCODE; Output = $out }
    }
}

Describe 'Compare-TestHostBudget' {
    BeforeEach {
        $script:Ledger = Join-Path $TestDrive 'ledger.tsv'
        $script:Budget = Join-Path $TestDrive 'budget.json'
    }

    Context 'must fire' {
        It 'fails and names a listed class that started more hosts than its row' {
            New-Budget $script:Budget @{ $script:A = 3 }
            New-Ledger $script:Ledger @{ $script:A = 4 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match ([regex]::Escape($script:A))
            $r.Output | Should -Match 'OVER BUDGET'
            $r.Output | Should -Match '4 hosts, budget 3'
            $r.Output | Should -Match 'Verdict: FAIL'
        }

        It 'fails and names an unlisted class with 2 hosts (the default is 1)' {
            New-Budget $script:Budget @{ $script:A = 3 }
            New-Ledger $script:Ledger @{ $script:A = 3; $script:B = 2 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match ([regex]::Escape($script:B))
            $r.Output | Should -Match '2 hosts, budget 1 \(default, not listed\)'
            $r.Output | Should -Not -Match "$([regex]::Escape($script:A)): "
        }

        It 'names every over-budget class, not only the first' {
            New-Budget $script:Budget
            New-Ledger $script:Ledger @{ $script:A = 2; $script:B = 5; $script:C = 1 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match ([regex]::Escape($script:A))
            $r.Output | Should -Match ([regex]::Escape($script:B))
            $r.Output | Should -Not -Match "$([regex]::Escape($script:C)): "
        }

        It 'adds up the hosts of one class across several ledger files matched by a pattern (one per shard)' {
            New-Budget $script:Budget @{ $script:A = 3 }
            $l1 = Join-Path $TestDrive 'l1.tsv'
            $l2 = Join-Path $TestDrive 'l2.tsv'
            New-Ledger $l1 @{ $script:A = 2 }
            New-Ledger $l2 @{ $script:A = 2 }
            $r = Invoke-CompareInProcess (Join-Path $TestDrive 'l?.tsv') $script:Budget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match '4 hosts, budget 3'
            $r.Output | Should -Match 'from 2 ledger file\(s\)'
        }

        It 'adds up every file of a pattern the shell expanded into one argument per file (bash; pwsh on Linux), and writes into none of them' {
            New-Budget $script:Budget @{ $script:A = 3 }
            $l1 = Join-Path $TestDrive 'e1.tsv'
            $l2 = Join-Path $TestDrive 'e2.tsv'
            New-Ledger $l1 @{ $script:A = 2 }
            New-Ledger $l2 @{ $script:A = 2 }
            $before = Get-FileHash -LiteralPath $l2
            # An array reaches a native command as one argument per element: -LedgerPath e1.tsv e2.tsv
            $r = Invoke-Compare @($l1, $l2) $script:Budget -MinLedgerFiles 2
            $r.Exit | Should -Be 1
            $r.Output | Should -Match '4 hosts, budget 3'
            $r.Output | Should -Match 'from 2 ledger file\(s\)'
            (Get-FileHash -LiteralPath $l2).Hash | Should -Be $before.Hash
        }

        It 'counts a file named twice once, so it cannot stand in for a shard that left no ledger' {
            New-Budget $script:Budget @{ $script:A = 3 }
            New-Ledger $script:Ledger @{ $script:A = 2 }
            $r = Invoke-Compare @($script:Ledger, $script:Ledger) $script:Budget -MinLedgerFiles 2
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'expected at least 2 ledger file\(s\), found 1'
        }

        It 'exits 2 on a stray argument that names no ledger file' {
            New-Budget $script:Budget @{ $script:A = 3 }
            New-Ledger $script:Ledger @{ $script:A = 2 }
            $r = Invoke-Compare @($script:Ledger, (Join-Path $TestDrive 'no-such-ledger.tsv')) $script:Budget
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'no ledger file matches'
        }

        It 'charges per-test hosts a test-class constructor built (start outside a test, stop naming it) to that class' {
            # xUnit builds the test class before it names the test and disposes it after: CommunicationSetThreadPinnedContractTests shape.
            New-Budget $script:Budget
            [IO.File]::WriteAllLines($script:Ledger, @(
                (New-HostLines 1 '-' $script:A) + (New-HostLines 2 '-' $script:A) + (New-HostLines 3 '-' $script:A) + (New-HostLines 4 $script:B '-')))
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match "$([regex]::Escape($script:A)): 3 hosts, budget 1 \(default, not listed\)"
            $r.Output | Should -Match '3 BFF host\(s\) were started outside a test and charged to the class whose test disposed them'
            $r.Output | Should -Not -Match "$([regex]::Escape($script:B)): "
        }

        It 'charges a constructor-built host by host id, also when other hosts start and stop in between' {
            New-Budget $script:Budget @{ $script:A = 1 }
            [IO.File]::WriteAllLines($script:Ledger, @(
                    "start`t1`tt`tbff`t23`t-`t-", "start`t2`tt`tbff`t23`t-`t-", "stop`t2`tt`t0`t-`t-", "stop`t1`tt`t3`t$($script:A)`tM",
                    "start`t3`tt`tbff`t23`t-`t-", "stop`t3`tt`t1`t$($script:A)`tN"))
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match "$([regex]::Escape($script:A)): 2 hosts, budget 1 \(budget row\)"
        }

        It 'exits 2 (cannot compare, not a pass) when the ledger has no BFF start line' {
            New-Budget $script:Budget
            New-Ledger $script:Ledger @{} @{ $script:A = 3 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'no BFF start line'
        }

        It 'exits 2 when fewer ledger files match than MinLedgerFiles (a shard left no ledger)' {
            New-Budget $script:Budget
            New-Ledger $script:Ledger @{ $script:A = 1 }
            $r = Invoke-Compare $script:Ledger $script:Budget -MinLedgerFiles 2
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'a test shard left no ledger'
        }

        It 'exits 2 when the ledger file does not exist' {
            New-Budget $script:Budget
            $r = Invoke-Compare (Join-Path $TestDrive 'missing.tsv') $script:Budget
            $r.Exit | Should -Be 2
        }

        It 'exits 2 on a start line with the wrong number of columns' {
            New-Budget $script:Budget
            [IO.File]::WriteAllLines($script:Ledger, @("start`t1`t2026-12-09T14:48:15Z`tbff`t23`tOnlySixColumns"))
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 2
            $r.Output | Should -Match 'malformed start line'
        }

        It 'exits 2 on a budget that is not valid JSON, has a wrong version, or a row without a reason' {
            New-Ledger $script:Ledger @{ $script:A = 1 }
            Set-Content -LiteralPath $script:Budget -Value '{ not json'
            (Invoke-Compare $script:Ledger $script:Budget).Exit | Should -Be 2

            New-Budget $script:Budget -Version 2
            (Invoke-Compare $script:Ledger $script:Budget).Exit | Should -Be 2

            '{"version":1,"defaultMaxHosts":1,"classes":[{"class":"X","maxHosts":2}]}' | Set-Content -LiteralPath $script:Budget
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 2
            $r.Output | Should -Match "'reason' is required"
        }

        It 'exits 2 when a class is listed twice' {
            New-Ledger $script:Ledger @{ $script:A = 1 }
            $row = '{"class":"X","maxHosts":2,"reason":"r"}'
            "{`"version`":1,`"defaultMaxHosts`":1,`"classes`":[$row,$row]}" | Set-Content -LiteralPath $script:Budget
            (Invoke-Compare $script:Ledger $script:Budget).Exit | Should -Be 2
        }
    }

    Context 'must not fire' {
        It 'passes when every class is within its budget or the default' {
            New-Budget $script:Budget @{ $script:A = 3 }
            New-Ledger $script:Ledger @{ $script:A = 3; $script:B = 1; $script:C = 1 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 0
            $r.Output | Should -Match 'Verdict: PASS'
            $r.Output | Should -Not -Match 'OVER BUDGET'
            $r.Output | Should -Not -Match 'Can be lowered'
        }

        It 'reports a class under its budget as "can be lowered" and still passes' {
            New-Budget $script:Budget @{ $script:A = 5 }
            New-Ledger $script:Ledger @{ $script:A = 2 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 0
            $r.Output | Should -Match 'Can be lowered'
            $r.Output | Should -Match "$([regex]::Escape($script:A)): 2 hosts, budget 5"
        }

        It 'reports a listed class that started no host as "can be lowered" and still passes' {
            New-Budget $script:Budget @{ $script:A = 5 }
            New-Ledger $script:Ledger @{ $script:B = 1 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 0
            $r.Output | Should -Match "$([regex]::Escape($script:A)): 0 hosts, budget 5"
        }

        It 'does not count slim hosts' {
            New-Budget $script:Budget
            New-Ledger $script:Ledger @{ $script:A = 1 } @{ $script:A = 9; $script:B = 4 }
            (Invoke-Compare $script:Ledger $script:Budget).Exit | Should -Be 0
        }

        It 'reports hosts started outside a test as information and does not fail on them' {
            New-Budget $script:Budget
            New-Ledger $script:Ledger @{ $script:A = 1; '-' = 7 }
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 0
            $r.Output | Should -Match '7 BFF host\(s\) were started outside a test'
        }

        It 'keeps a class-fixture host (started before the first test, disposed after the last) with no class' {
            New-Budget $script:Budget
            [IO.File]::WriteAllLines($script:Ledger, @(
                (New-HostLines 1 '-' '-') + (New-HostLines 2 '-' '-') + (New-HostLines 3 $script:A '-')))
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 0
            $r.Output | Should -Match '2 BFF host\(s\) were started outside a test and belong to no class'
            $r.Output | Should -Not -Match 'charged to the class'
        }

        It 'keeps a host that never stopped, or whose stop line has the older 4-column format, with no class' {
            New-Budget $script:Budget
            [IO.File]::WriteAllLines($script:Ledger, @(
                    (New-HostLines 1 '-' $null) + (New-HostLines 2 '-' $null) + "stop`t2`t2026-12-09T14:48:16.1`t1" + (New-HostLines 3 $script:A $script:A)))
            $r = Invoke-Compare $script:Ledger $script:Budget
            $r.Exit | Should -Be 0
            $r.Output | Should -Match '2 BFF host\(s\) were started outside a test and belong to no class'
        }

        It 'accepts a relative ledger path' {
            New-Budget $script:Budget
            New-Ledger $script:Ledger @{ $script:A = 1 }
            Push-Location $TestDrive
            try { $r = Invoke-Compare 'ledger.tsv' 'budget.json' } finally { Pop-Location }
            $r.Exit | Should -Be 0
        }
    }

    Context 'the checked-in budget' {
        It 'is valid and every row has a reason and a count above the default of 1' {
            $b = Get-Content -LiteralPath $script:RealBudget -Raw | ConvertFrom-Json
            $b.version | Should -Be 1
            $b.defaultMaxHosts | Should -Be 1
            @($b.classes).Count | Should -BeGreaterThan 0
            foreach ($row in $b.classes) {
                $row.reason | Should -Not -BeNullOrEmpty
                $row.maxHosts | Should -BeGreaterThan 1
            }
            @($b.classes.class | Select-Object -Unique).Count | Should -Be @($b.classes).Count
        }

        It 'accepts a ledger with exactly its own counts and rejects the same ledger with one more host in one class' {
            $b = Get-Content -LiteralPath $script:RealBudget -Raw | ConvertFrom-Json
            $exact = @{}
            foreach ($row in $b.classes) { $exact[$row.class] = [int] $row.maxHosts }
            New-Ledger $script:Ledger $exact
            (Invoke-Compare $script:Ledger $script:RealBudget).Exit | Should -Be 0

            $first = @($b.classes)[0].class
            $exact[$first] = $exact[$first] + 1
            New-Ledger $script:Ledger $exact
            $r = Invoke-Compare $script:Ledger $script:RealBudget
            $r.Exit | Should -Be 1
            $r.Output | Should -Match ([regex]::Escape($first))
        }
    }

    Context 'ledger format pin' {
        # The script reads column 4 (kind) and column 6 (test class) of "start" lines. If TestHostStartLedger.cs
        # changes the order, this fails, so the script is changed with it instead of silently counting wrong.
        It 'matches the start line TestHostStartLedger.cs writes' {
            $src = Get-Content -LiteralPath (Join-Path $script:RepoRoot 'tests' 'unit' 'Sprk.Bff.Api.Tests' 'TestInfrastructure' 'TestHostStartLedger.cs') -Raw
            $src | Should -Match ([regex]::Escape('Write($"start\t{record.Id}\t{DateTime.UtcNow:O}\t{kind}\t{buildMs:F0}\t{test}");'))
            # {test} is "<class>\t<method>"; "-\t-" when no test is running.
            $src | Should -Match ([regex]::Escape('$"{methodUnderTest.ReflectedType?.FullName}\t{methodUnderTest.Name}"'))
            $src | Should -Match ([regex]::Escape('?? "-\t-"'))
            $src | Should -Match ([regex]::Escape('? "bff"'))
        }

        # The script reads column 2 (host id) and column 5 (test class) of "stop" lines to charge a host a test-class
        # constructor built to its class. Same rule: a reorder fails here first.
        It 'matches the stop line TestHostStartLedger.cs writes' {
            $src = Get-Content -LiteralPath (Join-Path $script:RepoRoot 'tests' 'unit' 'Sprk.Bff.Api.Tests' 'TestInfrastructure' 'TestHostStartLedger.cs') -Raw
            $src | Should -Match ([regex]::Escape('$"stop\t{id}\t{utc:O}\t{requests}\t{test}"'))
            $src | Should -Match ([regex]::Escape('Write(StopLine(Id, DateTime.UtcNow, Volatile.Read(ref Requests), TestAtStop))'))
        }
    }
}
