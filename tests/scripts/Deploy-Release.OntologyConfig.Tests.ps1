# Pester 5. Run: Invoke-Pester tests/scripts/Deploy-Release.OntologyConfig.Tests.ps1
# Ontology task 164 (D-185, #2285): scripts/Deploy-Release.ps1 applies and verifies the worklist grid configuration
# (scripts/Apply-WorklistGridConfiguration.ps1) after Phase 2 (BFF) and before Phase 3 (SpaarkeMaster import), because the
# SpaarkeMaster import carries the role change that removes policy Read. A configuration failure for an environment
# therefore blocks Phase 3 for that environment, even without -StopOnFailure; an explicit -SkipPhase OntologyConfig does
# not. A FAILED BFF (Phase 2) blocks Phase 2b and Phase 3 too (the old BFF cannot read the new configuration), whatever
# -StopOnFailure says (fix round 1, F1).
#
# D-28 (#2963): Phase 2b also applies and verifies the external record Documents grid configuration
# (scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1), after the worklist step succeeded; a failure of either blocks
# Phase 3 for that environment. Without that row every external record's Documents section shows a load error and no Upload.
#
# Deploy-Release.ps1 deploys on load, so it is never run here. Its functions are read out of the script's own AST, and the
# real per-environment loop (Phases 2 to 3) is cut out of the script and run against fake phase scripts that log their calls
# (no Dataverse, no az, no Azure). The gate is a pure function (Get-OntologyGate) tested as a full truth table.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'Deploy-Release.ps1'
    $script:ScriptText = Get-Content -LiteralPath $script:ScriptPath -Raw
    $errors = $null
    $script:Ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$null, [ref]$errors)
    if ($errors.Count -gt 0) { throw "The script does not parse: $($errors[0].Message)" }

    # The output helpers the script's functions use (the real ones only write to the host).
    function Write-Step { param([string]$Message) }
    function Write-Ok { param([string]$Message) }
    function Write-Warn { param([string]$Message) $script:WarnMessages += $Message }
    function Write-Fail { param([string]$Message) $script:FailMessages += $Message }
    function Write-Phase { param($a, $b) }
    function Write-Host { param([Parameter(ValueFromRemainingArguments)]$Rest) }   # the loop prints a banner
    function Get-ElapsedString { param($s) '0s' }

    function Get-ScriptFunction([string]$Name) {
        $script:Ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $Name }, $true)
    }
    $fn = Get-ScriptFunction 'Invoke-OntologyConfigPhase'
    if ($fn) { . ([scriptblock]::Create($fn.Extent.Text)) }
    $script:PhaseFunction = $fn
    $gridFn = Get-ScriptFunction 'Invoke-GridConfigApplyVerify'
    if ($gridFn) { . ([scriptblock]::Create($gridFn.Extent.Text)) }
    $script:GridFunction = $gridFn
    $gateFn = Get-ScriptFunction 'Get-OntologyGate'
    if ($gateFn) { . ([scriptblock]::Create($gateFn.Extent.Text)) }
    $script:GateFunction = $gateFn
    . ([scriptblock]::Create((Get-ScriptFunction 'Test-PhaseSkipped').Extent.Text))

    # A stand-in for Apply-WorklistGridConfiguration.ps1: records how it was called; exits as the test says.
    function New-FakeApply([string]$Dir, [int]$ApplyExit = 0, [int]$VerifyExit = 0, [switch]$ApplyThrows, [string]$Name = 'Apply-WorklistGridConfiguration.ps1', [string]$Prefix = '') {
        $log = Join-Path $Dir 'calls.log'
        $path = Join-Path $Dir $Name
        $throws = if ($ApplyThrows) { '$true' } else { '$false' }
        @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$DataverseUrl, [switch]`$Verify, [switch]`$RequireRow)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("{0}url={1};verify={2};requireRow={3};whatIf={4}" -f '$Prefix', `$DataverseUrl, [bool]`$Verify, [bool]`$RequireRow, [bool]`$WhatIfPreference)
if (`$Verify) { exit $VerifyExit }
if ($throws) { throw 'apply blew up' }
exit $ApplyExit
"@ | Set-Content -LiteralPath $path -Encoding utf8
        $path
    }
    function Get-Calls([string]$Dir) {
        $log = Join-Path $Dir 'calls.log'
        if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log) } else { @() }
    }
}

Describe 'Deploy-Release.ps1 declares the phase' {
    It 'defines Invoke-OntologyConfigPhase, Invoke-GridConfigApplyVerify and Get-OntologyGate' {
        $script:PhaseFunction | Should -Not -BeNullOrEmpty
        $script:GridFunction | Should -Not -BeNullOrEmpty
        $script:GateFunction | Should -Not -BeNullOrEmpty
    }

    It 'OntologyConfig is in the -SkipPhase ValidateSet' {
        $param = $script:Ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'SkipPhase' }
        $validate = $param.Attributes | Where-Object { $_.TypeName.Name -eq 'ValidateSet' }
        $values = $validate.PositionalArguments | ForEach-Object { $_.Value }
        $values | Should -Contain 'OntologyConfig'
        # the existing phases are still there
        $values | Should -Contain 'BffApi'
        $values | Should -Contain 'Solutions'
    }

    It 'the -SkipPhase help lists OntologyConfig' {
        $script:ScriptText | Should -Match 'Valid values: Build, BffApi, OntologyConfig, Solutions'
    }
}

Describe 'Get-OntologyGate: the full truth table (pure function)' {
    # BffFailed SkipConfig ConfigRan ConfigOk -> RunConfig Phase3Allowed Reason
    It 'BffFailed=<Bff> SkipConfig=<Skip> ConfigRan=<Ran> ConfigOk=<Ok> -> RunConfig=<Run> Phase3Allowed=<P3> (<Reason>)' -ForEach @(
        # a failed BFF dominates everything: no Phase 2b, no Phase 3 (F1)
        @{ Bff = $true; Skip = $false; Ran = $false; Ok = $false; Run = $false; P3 = $false; Reason = 'bff-failed' }
        @{ Bff = $true; Skip = $false; Ran = $true; Ok = $true; Run = $false; P3 = $false; Reason = 'bff-failed' }
        @{ Bff = $true; Skip = $true; Ran = $false; Ok = $false; Run = $false; P3 = $false; Reason = 'bff-failed' }
        @{ Bff = $true; Skip = $true; Ran = $true; Ok = $true; Run = $false; P3 = $false; Reason = 'bff-failed' }
        # an explicit -SkipPhase OntologyConfig (BFF fine) neither runs the phase nor blocks Phase 3 (must-not-fire)
        @{ Bff = $false; Skip = $true; Ran = $false; Ok = $false; Run = $false; P3 = $true; Reason = 'skipped' }
        @{ Bff = $false; Skip = $true; Ran = $true; Ok = $true; Run = $false; P3 = $true; Reason = 'skipped' }
        # the phase is due but has not run: Phase 3 is closed (fail closed)
        @{ Bff = $false; Skip = $false; Ran = $false; Ok = $false; Run = $true; P3 = $false; Reason = 'config-not-run' }
        @{ Bff = $false; Skip = $false; Ran = $false; Ok = $true; Run = $true; P3 = $false; Reason = 'config-not-run' }
        # ran and failed: Phase 3 closed
        @{ Bff = $false; Skip = $false; Ran = $true; Ok = $false; Run = $true; P3 = $false; Reason = 'config-failed' }
        # ran and succeeded: the only open path besides an explicit skip
        @{ Bff = $false; Skip = $false; Ran = $true; Ok = $true; Run = $true; P3 = $true; Reason = 'ok' }
    ) {
        $g = Get-OntologyGate -BffFailed $Bff -SkipConfig $Skip -ConfigRan $Ran -ConfigOk $Ok
        $g.RunConfig | Should -Be $Run
        $g.Phase3Allowed | Should -Be $P3
        $g.Reason | Should -Be $Reason
    }

    It 'F2: FailedStep carries the failed step only for config-failed (default ''unknown'', and '''' for every other reason)' {
        (Get-OntologyGate -BffFailed $false -SkipConfig $false -ConfigRan $true -ConfigOk $false -ConfigFailedStep 'documents').FailedStep | Should -Be 'documents'
        (Get-OntologyGate -BffFailed $false -SkipConfig $false -ConfigRan $true -ConfigOk $false -ConfigFailedStep 'worklist').FailedStep | Should -Be 'worklist'
        (Get-OntologyGate -BffFailed $false -SkipConfig $false -ConfigRan $true -ConfigOk $false).FailedStep | Should -Be 'unknown'
        (Get-OntologyGate -BffFailed $false -SkipConfig $false -ConfigRan $true -ConfigOk $true -ConfigFailedStep 'documents').FailedStep | Should -Be ''
        (Get-OntologyGate -BffFailed $true -SkipConfig $false -ConfigFailedStep 'documents').FailedStep | Should -Be ''
        (Get-OntologyGate -BffFailed $false -SkipConfig $true -ConfigFailedStep 'documents').FailedStep | Should -Be ''
    }

    It 'defaults ConfigRan and ConfigOk to false (the stage-1 call)' {
        $g = Get-OntologyGate -BffFailed $false -SkipConfig $false
        $g.RunConfig | Should -BeTrue
        $g.Phase3Allowed | Should -BeFalse
    }
}

Describe 'the per-environment loop uses the gate (minimal AST checks)' {
    BeforeAll {
        $script:Loop = $script:Ast.Find({ param($n) $n -is [System.Management.Automation.Language.ForStatementAst] -and $n.Extent.Text -match 'targetEnvironments\.Count' -and $n.Extent.Text -match 'Phase 3' }, $true)
        $script:GateCalls = @($script:Loop.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Get-OntologyGate' }, $true))
        $script:Call = $script:Loop.Find({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Invoke-OntologyConfigPhase' }, $true)
        # the outermost if / elseif chain that holds the Phase 3 import
        $script:Phase3 = @($script:Loop.FindAll({ param($n) $n -is [System.Management.Automation.Language.IfStatementAst] -and $n.Extent.Text -match 'Import-SpaarkeMasterPackage' }, $true)) |
            Sort-Object { $_.Extent.Text.Length } -Descending | Select-Object -First 1
    }

    It 'calls Get-OntologyGate twice (before Phase 2b, and after it) and Invoke-OntologyConfigPhase once, all before the Phase 3 chain' {
        $script:Loop | Should -Not -BeNullOrEmpty
        $script:GateCalls.Count | Should -Be 2
        $script:Call | Should -Not -BeNullOrEmpty
        $script:Phase3 | Should -Not -BeNullOrEmpty
        $script:GateCalls[0].Extent.StartOffset | Should -BeLessThan $script:Call.Extent.StartOffset
        $script:GateCalls[1].Extent.StartOffset | Should -BeGreaterThan $script:Call.Extent.StartOffset
        $script:GateCalls[1].Extent.StartOffset | Should -BeLessThan $script:Phase3.Extent.StartOffset
    }

    It 'the first branch of the Phase 3 chain tests only the gate''s Phase3Allowed' {
        $first = $script:Phase3.Clauses[0].Item1.Extent.Text
        $first | Should -Match '\$gate\.Phase3Allowed'
        $first | Should -Not -Match 'StopOnFailure|envFailed'
    }

    It 'no assignment sits between the final gate call and Phase 3 (nothing can override the decision)' {
        $gate2 = $script:GateCalls[1].Extent.EndOffset
        $p3 = $script:Phase3.Extent.StartOffset
        $between = @($script:Loop.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Extent.StartOffset -ge $gate2 -and $n.Extent.EndOffset -le $p3 }, $true))
        $between.Count | Should -Be 0
    }

    It 'the only assignments to $gate are Get-OntologyGate results' {
        $assigns = @($script:Loop.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($n.Left)" -eq '$gate' }, $true))
        $assigns.Count | Should -Be 2
        foreach ($a in $assigns) { $a.Right.Extent.Text | Should -Match '^Get-OntologyGate ' }
    }

    It 'the final gate call passes the bare flags (and the stage-1 call passes $bffFailed)' {
        $t = $script:GateCalls[1].Extent.Text
        $t | Should -Match '-BffFailed \$bffFailed\b'
        $t | Should -Match '-ConfigRan \$configRan\b'
        $t | Should -Match '-ConfigOk \$configOk\b'
        $script:GateCalls[0].Extent.Text | Should -Match '-BffFailed \$bffFailed\b'
    }

    It 'D-28: the Phase 2b call passes the external record Documents apply script, resolved beside the worklist one' {
        $script:Call.Extent.Text | Should -Match '-DocumentsApplyScript \$documentsApplyScript\b'
        $script:Loop.Extent.Text | Should -Match "Join-Path \`$ScriptDir 'Apply-ExternalRecordDocumentsGridConfiguration\.ps1'"
        $script:Loop.Extent.Text | Should -Match "Join-Path \`$ScriptDir 'Apply-WorklistGridConfiguration\.ps1'"
    }

    It '-WhatIfMode receives the bare $WhatIfPreference variable, and DataverseUrl comes from the environment' {
        $arg = $script:Call.CommandElements
        $idx = 0..($arg.Count - 1) | Where-Object { $arg[$_] -is [System.Management.Automation.Language.CommandParameterAst] -and $arg[$_].ParameterName -eq 'WhatIfMode' }
        $value = $arg[$idx + 1]
        $value | Should -BeOfType [System.Management.Automation.Language.VariableExpressionAst]
        $value.VariablePath.UserPath | Should -Be 'WhatIfPreference'
        $script:Call.Extent.Text | Should -Match 'env\.DataverseUrl'
    }

    It '$bffFailed is reset per environment and set only inside the Phase 2 block' {
        $loopStart = $script:Loop.Extent.StartOffset
        $loopText = $script:Loop.Extent.Text
        $phase2 = $loopText.IndexOf('Write-Phase "Phase 2" "BFF API')
        $phase2b = $loopText.IndexOf('Phase 2b: Ontology configuration')
        $sets = @($script:Loop.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($n.Left)" -eq '$bffFailed' }, $true))
        $sets.Count | Should -Be 3     # the reset + the two Phase 2 failure branches
        $sets[0].Right.Extent.Text | Should -Be '$false'
        foreach ($set in $sets[1..2]) {
            $set.Right.Extent.Text | Should -Be '$true'
            ($set.Extent.StartOffset - $loopStart) | Should -BeGreaterThan $phase2
            ($set.Extent.StartOffset - $loopStart) | Should -BeLessThan $phase2b
        }
    }
}

Describe 'the real per-environment loop, run against fake phase scripts (Phases 2 to 3)' {
    # The loop text is cut out of Deploy-Release.ps1 itself (from the top of the loop to the Phase 4 comment), wrapped in a
    # function that supports -WhatIf, and run with fake Deploy-BffApi / Apply-WorklistGridConfiguration /
    # Import-SpaarkeMasterPackage scripts that log their calls. This tests behaviour, not the loop's shape.
    BeforeAll {
        $loop = $script:Ast.Find({ param($n) $n -is [System.Management.Automation.Language.ForStatementAst] -and $n.Extent.Text -match 'targetEnvironments\.Count' -and $n.Extent.Text -match 'Phase 3' }, $true)
        $text = $loop.Extent.Text
        $cut = $text.IndexOf('# ── Phase 4')
        if ($cut -lt 0) { throw 'Phase 4 marker not found in the loop' }
        # The cut sits inside the loop body: record $envFailed (the per-environment failure flag the later phases and the
        # environment status read) at the end of each iteration, so the tests can assert it. Not asserted: only the flag itself.
        $body = $text.Substring(0, $cut) + "`n    `$script:EnvFailedLog += `$envFailed`n}"
        $wrapper = @"
function Invoke-LoopUnderTest {
    [CmdletBinding(SupportsShouldProcess)]
    param(`$targetEnvironments, `$ScriptDir, [string[]]`$SkipPhase = @(), [bool]`$StopOnFailure = `$true)
$body
}
"@
        . ([scriptblock]::Create($wrapper))

        function New-FakeScripts([string]$Dir, [int]$BffExit = 0, [int]$ApplyExit = 0, [int]$VerifyExit = 0, [switch]$ApplyThrows, [int]$DocsApplyExit = 0, [int]$DocsVerifyExit = 0, [switch]$DocsApplyThrows, [int]$InvApplyExit = 0, [int]$InvVerifyExit = 0, [switch]$InvApplyThrows, [int]$EvApplyExit = 0, [int]$EvVerifyExit = 0, [switch]$EvApplyThrows, [int]$FilesApplyExit = 0, [int]$FilesVerifyExit = 0, [switch]$FilesApplyThrows) {
            New-Item -ItemType Directory -Path (Join-Path $Dir 'solution-authoring') -Force | Out-Null
            $log = Join-Path $Dir 'calls.log'
            @"
param(`$Environment, `$ResourceGroupName, `$AppServiceName, `$UseSlotDeploy, `$SkipBuild)
Add-Content -LiteralPath '$log' -Value 'bff'
exit $BffExit
"@ | Set-Content -LiteralPath (Join-Path $Dir 'Deploy-BffApi.ps1') -Encoding utf8
            $throws = if ($ApplyThrows) { '$true' } else { '$false' }
            @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$DataverseUrl, [switch]`$Verify, [switch]`$RequireRow)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("apply url={0};verify={1};whatIf={2}" -f `$DataverseUrl, [bool]`$Verify, [bool]`$WhatIfPreference)
if (`$Verify) { exit $VerifyExit }
if ($throws) { throw 'apply blew up' }
exit $ApplyExit
"@ | Set-Content -LiteralPath (Join-Path $Dir 'Apply-WorklistGridConfiguration.ps1') -Encoding utf8
            $docsThrows = if ($DocsApplyThrows) { '$true' } else { '$false' }
            @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$DataverseUrl, [switch]`$Verify, [switch]`$RequireRow)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("docs url={0};verify={1};requireRow={2};whatIf={3}" -f `$DataverseUrl, [bool]`$Verify, [bool]`$RequireRow, [bool]`$WhatIfPreference)
if (`$Verify) { exit $DocsVerifyExit }
if ($docsThrows) { throw 'docs apply blew up' }
exit $DocsApplyExit
"@ | Set-Content -LiteralPath (Join-Path $Dir 'Apply-ExternalRecordDocumentsGridConfiguration.ps1') -Encoding utf8
            $invThrows = if ($InvApplyThrows) { '$true' } else { '$false' }
            @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$DataverseUrl, [switch]`$Verify, [switch]`$RequireRow)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("inv url={0};verify={1};requireRow={2};whatIf={3}" -f `$DataverseUrl, [bool]`$Verify, [bool]`$RequireRow, [bool]`$WhatIfPreference)
if (`$Verify) { exit $InvVerifyExit }
if ($invThrows) { throw 'invoices apply blew up' }
exit $InvApplyExit
"@ | Set-Content -LiteralPath (Join-Path $Dir 'Apply-ExternalRecordInvoicesGridConfiguration.ps1') -Encoding utf8
            $eventsThrows = if ($EvApplyThrows) { '$true' } else { '$false' }
            @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$DataverseUrl, [switch]`$Verify, [switch]`$RequireRow)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("events url={0};verify={1};requireRow={2};whatIf={3}" -f `$DataverseUrl, [bool]`$Verify, [bool]`$RequireRow, [bool]`$WhatIfPreference)
if (`$Verify) { exit $EvVerifyExit }
if ($eventsThrows) { throw 'events apply blew up' }
exit $EvApplyExit
"@ | Set-Content -LiteralPath (Join-Path $Dir 'Apply-ExternalRecordEventsGridConfiguration.ps1') -Encoding utf8
            $filesThrows = if ($FilesApplyThrows) { '$true' } else { '$false' }
            @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$DataverseUrl, [switch]`$Verify, [switch]`$RequireRow)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("files url={0};verify={1};requireRow={2};whatIf={3}" -f `$DataverseUrl, [bool]`$Verify, [bool]`$RequireRow, [bool]`$WhatIfPreference)
if (`$Verify) { exit $FilesVerifyExit }
if ($filesThrows) { throw 'files apply blew up' }
exit $FilesApplyExit
"@ | Set-Content -LiteralPath (Join-Path $Dir 'Apply-ExternalInvoiceFilesGridConfiguration.ps1') -Encoding utf8
            @"
[CmdletBinding(SupportsShouldProcess)]
param([string]`$EnvironmentUrl, [string]`$PackageType)
Add-Content -WhatIf:`$false -LiteralPath '$log' -Value ("import url={0};whatIf={1}" -f `$EnvironmentUrl, [bool]`$WhatIfPreference)
"@ | Set-Content -LiteralPath (Join-Path $Dir 'solution-authoring/Import-SpaarkeMasterPackage.ps1') -Encoding utf8
        }
        function New-Env([string]$Name) {
            [pscustomobject]@{ Name = $Name; DisplayName = $Name; DataverseUrl = "https://$Name.crm.dynamics.com"; AppServiceName = "app-$Name"; ResourceGroup = "rg-$Name"; AppServiceSlot = 'staging'; SolutionPackageType = 'managed' }
        }
    }
    BeforeEach {
        $script:FailMessages = @()
        $script:WarnMessages = @()
        $script:EnvFailedLog = @()
        $script:Dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $script:Dir | Out-Null
    }

    It 'happy path: bff, apply, verify, import, in that order' {
        New-FakeScripts $script:Dir
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $true
        Get-Calls $script:Dir | Should -Be @('bff', 'apply url=https://a.crm.dynamics.com;verify=False;whatIf=False', 'apply url=https://a.crm.dynamics.com;verify=True;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'inv url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'inv url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'events url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'events url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'files url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'files url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'import url=https://a.crm.dynamics.com;whatIf=False')
        $script:EnvFailedLog | Should -Be @($false)
    }

    It 'F1: a failed BFF with -StopOnFailure $false runs neither Phase 2b nor Phase 3' {
        New-FakeScripts $script:Dir -BffExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff')
        ($script:FailMessages -join "`n") | Should -Match 'did not run'
        # K4: the message names the BFF as the reason, not the ontology configuration
        ($script:FailMessages -join "`n") | Should -Match 'the BFF \(Phase 2\) failed'
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'F1: a failed BFF with -StopOnFailure $true runs neither Phase 2b nor Phase 3' {
        New-FakeScripts $script:Dir -BffExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $true
        Get-Calls $script:Dir | Should -Be @('bff')
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'F1: a missing BFF script counts as a BFF failure (no 2b, no 3)' {
        New-FakeScripts $script:Dir
        Remove-Item -LiteralPath (Join-Path $script:Dir 'Deploy-BffApi.ps1')
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @()
        $script:EnvFailedLog | Should -Be @($true)
    }

    It '-SkipPhase BffApi does not set the BFF flag: 2b and 3 run (must-not-fire)' {
        New-FakeScripts $script:Dir -BffExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -SkipPhase 'BffApi' -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('apply url=https://a.crm.dynamics.com;verify=False;whatIf=False', 'apply url=https://a.crm.dynamics.com;verify=True;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'inv url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'inv url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'events url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'events url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'files url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'files url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'import url=https://a.crm.dynamics.com;whatIf=False')
        $script:EnvFailedLog | Should -Be @($false)
    }

    It 'a Phase 2 that -WhatIf declines does not set the BFF flag: apply and import both run in WhatIf mode (must-not-fire, and M2)' {
        New-FakeScripts $script:Dir -BffExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false -WhatIf
        Get-Calls $script:Dir | Should -Be @('apply url=https://a.crm.dynamics.com;verify=False;whatIf=True', 'docs url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'inv url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'events url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'files url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'import url=https://a.crm.dynamics.com;whatIf=True')
        $script:EnvFailedLog | Should -Be @($false)
    }

    It 'a failing apply blocks Phase 3 even with -StopOnFailure $false' {
        New-FakeScripts $script:Dir -ApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff', 'apply url=https://a.crm.dynamics.com;verify=False;whatIf=False')
        # K4: a configuration failure keeps the D-185 wording and does not blame the BFF
        ($script:FailMessages -join "`n") | Should -Match 'needs the worklist configuration first \(gate: config-failed, step: worklist\)'
        ($script:FailMessages -join "`n") | Should -Not -Match 'the BFF \(Phase 2\) failed'
        # F2: the Phase 3 message names the step that failed (the worklist one), never the Documents one
        $p3 = @($script:FailMessages | Where-Object { $_ -like 'Phase 3 did not run*' })
        $p3.Count | Should -Be 1
        $p3[0] | Should -Match 'the worklist grid configuration \(apply or -Verify -RequireRow\) failed'
        $p3[0] | Should -Not -Match 'Documents'
        # F3: the environment is recorded as failed, so Phase 6 does not tag the release
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'F3: a failing apply marks the environment failed with -StopOnFailure $true too' {
        New-FakeScripts $script:Dir -ApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $true
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'F3: a throwing apply blocks Phase 3 and marks the environment failed (-StopOnFailure $false)' {
        New-FakeScripts $script:Dir -ApplyThrows
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'a failing verify blocks Phase 3 even with -StopOnFailure $false' {
        New-FakeScripts $script:Dir -VerifyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'F3: a failing verify marks the environment failed with -StopOnFailure $true too' {
        New-FakeScripts $script:Dir -VerifyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $true
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-28: a failing Documents apply blocks Phase 3 even with -StopOnFailure $false, and the worklist step still ran first' {
        New-FakeScripts $script:Dir -DocsApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff', 'apply url=https://a.crm.dynamics.com;verify=False;whatIf=False', 'apply url=https://a.crm.dynamics.com;verify=True;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False')
        ($script:FailMessages -join "`n") | Should -Match 'External record documents grid configuration failed'
        ($script:FailMessages -join "`n") | Should -Match 'gate: config-failed, step: documents'
        # F2: the Phase 3 message names the Documents step and NOT the worklist step (the worklist step succeeded)
        $p3 = @($script:FailMessages | Where-Object { $_ -like 'Phase 3 did not run*' })
        $p3.Count | Should -Be 1
        $p3[0] | Should -Match 'the external record Documents grid configuration \(apply or -Verify -RequireRow\) failed'
        $p3[0] | Should -Not -Match -RegularExpression '(?i)worklist'
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-28: a failing Documents apply marks the environment failed with -StopOnFailure $true too' {
        New-FakeScripts $script:Dir -DocsApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $true
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-28: a throwing Documents apply blocks Phase 3 and marks the environment failed' {
        New-FakeScripts $script:Dir -DocsApplyThrows
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-28: a failing Documents verify (-Verify -RequireRow: ABSENT, DRIFT) blocks Phase 3 even with -StopOnFailure $false' {
        New-FakeScripts $script:Dir -DocsVerifyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff', 'apply url=https://a.crm.dynamics.com;verify=False;whatIf=False', 'apply url=https://a.crm.dynamics.com;verify=True;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False')
        $p3 = @($script:FailMessages | Where-Object { $_ -like 'Phase 3 did not run*' })
        $p3[0] | Should -Match 'Documents grid configuration'
        $p3[0] | Should -Not -Match -RegularExpression '(?i)worklist'
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-28: a missing Documents script fails closed (Phase 3 blocked)' {
        New-FakeScripts $script:Dir
        Remove-Item -LiteralPath (Join-Path $script:Dir 'Apply-ExternalRecordDocumentsGridConfiguration.ps1')
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-28: a failed worklist apply does not run the Documents step (and a failed BFF runs neither)' {
        New-FakeScripts $script:Dir -ApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'docs*' }).Count | Should -Be 0
    }

    It 'D-25: a failing Invoices apply blocks Phase 3 even with -StopOnFailure $false; the worklist and Documents steps ran first' {
        New-FakeScripts $script:Dir -InvApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff', 'apply url=https://a.crm.dynamics.com;verify=False;whatIf=False', 'apply url=https://a.crm.dynamics.com;verify=True;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'docs url=https://a.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'inv url=https://a.crm.dynamics.com;verify=False;requireRow=False;whatIf=False')
        ($script:FailMessages -join "`n") | Should -Match 'External record invoices grid configuration failed'
        ($script:FailMessages -join "`n") | Should -Match 'gate: config-failed, step: invoices'
        # the Phase 3 message names the Invoices step and neither of the other two
        $p3 = @($script:FailMessages | Where-Object { $_ -like 'Phase 3 did not run*' })
        $p3.Count | Should -Be 1
        $p3[0] | Should -Match 'the external record Invoices grid configuration \(apply or -Verify -RequireRow\) failed'
        $p3[0] | Should -Not -Match -RegularExpression '(?i)worklist'
        $p3[0] | Should -Not -Match 'Documents'
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-25: a failing Invoices verify (-Verify -RequireRow: ABSENT, DRIFT) blocks Phase 3 and marks the environment failed with -StopOnFailure $true too' {
        New-FakeScripts $script:Dir -InvVerifyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $true
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'inv url=*;verify=True;requireRow=True*' }).Count | Should -Be 1
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-25: a throwing Invoices apply, or a missing Invoices script, fails closed (Phase 3 blocked)' {
        New-FakeScripts $script:Dir -InvApplyThrows
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)

        $script:EnvFailedLog = @()
        $dir2 = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir2 | Out-Null
        New-FakeScripts $dir2
        Remove-Item -LiteralPath (Join-Path $dir2 'Apply-ExternalRecordInvoicesGridConfiguration.ps1')
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $dir2 -StopOnFailure $false
        @(Get-Calls $dir2 | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-25: a failed Documents step does not run the Invoices step (must-not-fire)' {
        New-FakeScripts $script:Dir -DocsApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'inv*' }).Count | Should -Be 0
    }

    It 'D-25: a failing Events apply blocks Phase 3; Files never runs; the Phase 3 message names the Events step only' {
        New-FakeScripts $script:Dir -EvApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'files*' }).Count | Should -Be 0
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        ($script:FailMessages -join "`n") | Should -Match 'gate: config-failed, step: events'
        $p3 = @($script:FailMessages | Where-Object { $_ -like 'Phase 3 did not run*' })
        $p3.Count | Should -Be 1
        $p3[0] | Should -Match 'the external record Events grid configuration \(apply or -Verify -RequireRow\) failed'
        $p3[0] | Should -Not -Match 'Invoices'
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-25: a failing Files verify blocks Phase 3 and names the Files step; the Events step ran first' {
        New-FakeScripts $script:Dir -FilesVerifyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'events url=*;verify=True;requireRow=True*' }).Count | Should -Be 1
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        ($script:FailMessages -join "`n") | Should -Match 'gate: config-failed, step: files'
        $p3 = @($script:FailMessages | Where-Object { $_ -like 'Phase 3 did not run*' })
        $p3[0] | Should -Match 'the external invoice Files grid configuration \(apply or -Verify -RequireRow\) failed'
        $script:EnvFailedLog | Should -Be @($true)
    }

    It 'D-25: a throwing Events apply, or a missing Events or Files script, fails closed (Phase 3 blocked)' {
        New-FakeScripts $script:Dir -EvApplyThrows
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
        foreach ($missing in 'Apply-ExternalRecordEventsGridConfiguration.ps1', 'Apply-ExternalInvoiceFilesGridConfiguration.ps1') {
            $script:EnvFailedLog = @()
            $dirM = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dirM | Out-Null
            New-FakeScripts $dirM
            Remove-Item -LiteralPath (Join-Path $dirM $missing)
            Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $dirM -StopOnFailure $false
            @(Get-Calls $dirM | Where-Object { $_ -like 'import*' }).Count | Should -Be 0
            $script:EnvFailedLog | Should -Be @($true)
        }
    }

    It 'D-25: a failed Invoices step does not run the Events or Files step (must-not-fire)' {
        New-FakeScripts $script:Dir -InvApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'events*' -or $_ -like 'files*' }).Count | Should -Be 0
    }

    It 'F2: the -SkipPhase OntologyConfig warning says it skips the worklist, Documents, Invoices, Events and Files grid configuration rows' {
        New-FakeScripts $script:Dir
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -SkipPhase 'OntologyConfig' -StopOnFailure $false
        $w = @($script:WarnMessages | Where-Object { $_ -like '*-SkipPhase OntologyConfig*' })
        $w.Count | Should -Be 1
        $w[0] | Should -Match 'skips the worklist, the external record Documents, Invoices and Events and the external invoice Files grid configuration rows'
    }

    It 'F2: no skip warning when the phase runs (must-not-fire)' {
        New-FakeScripts $script:Dir
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -StopOnFailure $false
        @($script:WarnMessages | Where-Object { $_ -like '*-SkipPhase OntologyConfig*' }).Count | Should -Be 0
    }

    It '-SkipPhase OntologyConfig skips 2b and does not block Phase 3 (must-not-fire)' {
        New-FakeScripts $script:Dir -ApplyExit 1
        Invoke-LoopUnderTest -targetEnvironments @(New-Env a) -ScriptDir $script:Dir -SkipPhase 'OntologyConfig' -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff', 'import url=https://a.crm.dynamics.com;whatIf=False')
        $script:EnvFailedLog | Should -Be @($false)
    }

    It 'one environment''s failure does not block the next environment''s Phase 2b or 3 (-StopOnFailure $false)' {
        New-FakeScripts $script:Dir
        # the BFF fails for the first environment only
        @"
param(`$Environment, `$ResourceGroupName, `$AppServiceName, `$UseSlotDeploy, `$SkipBuild)
Add-Content -LiteralPath '$(Join-Path $script:Dir 'calls.log')' -Value "bff `$AppServiceName"
if (`$AppServiceName -eq 'app-a') { exit 1 } else { exit 0 }
"@ | Set-Content -LiteralPath (Join-Path $script:Dir 'Deploy-BffApi.ps1') -Encoding utf8
        Invoke-LoopUnderTest -targetEnvironments @((New-Env a), (New-Env b)) -ScriptDir $script:Dir -StopOnFailure $false
        Get-Calls $script:Dir | Should -Be @('bff app-a', 'bff app-b', 'apply url=https://b.crm.dynamics.com;verify=False;whatIf=False', 'apply url=https://b.crm.dynamics.com;verify=True;whatIf=False', 'docs url=https://b.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'docs url=https://b.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'inv url=https://b.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'inv url=https://b.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'events url=https://b.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'events url=https://b.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'files url=https://b.crm.dynamics.com;verify=False;requireRow=False;whatIf=False', 'files url=https://b.crm.dynamics.com;verify=True;requireRow=True;whatIf=False', 'import url=https://b.crm.dynamics.com;whatIf=False')
        $script:EnvFailedLog | Should -Be @($true, $false)   # the flag is reset per environment
    }
}

Describe 'Invoke-OntologyConfigPhase (run against a fake Apply script)' {
    BeforeEach {
        $script:FailMessages = @()
        $script:Dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $script:Dir | Out-Null
    }

    It 'applies, then verifies with -Verify -RequireRow, and succeeds' {
        $apply = New-FakeApply $script:Dir
        $ok = Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false
        $ok | Should -BeTrue
        $calls = @(Get-Calls $script:Dir)
        $calls.Count | Should -Be 2
        $calls[0] | Should -Be 'url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False'
        $calls[1] | Should -Be 'url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False'
    }

    It 'under -WhatIf the apply runs in WhatIf mode and the verify is skipped' {
        $apply = New-FakeApply $script:Dir
        $ok = Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$true
        $ok | Should -BeTrue
        $calls = @(Get-Calls $script:Dir)
        $calls.Count | Should -Be 1
        $calls[0] | Should -Be 'url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True'
    }

    It 'a non-zero exit from the apply fails the phase and the verify never runs' {
        $apply = New-FakeApply $script:Dir -ApplyExit 1
        $ok = Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false
        $ok | Should -BeFalse
        @(Get-Calls $script:Dir).Count | Should -Be 1
        $script:FailMessages.Count | Should -BeGreaterThan 0
    }

    It 'an exception from the apply fails the phase' {
        $apply = New-FakeApply $script:Dir -ApplyThrows
        Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse
    }

    It 'a non-zero exit from the verify (DRIFT, ABSENT, query error) fails the phase' {
        $apply = New-FakeApply $script:Dir -VerifyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse
        @(Get-Calls $script:Dir).Count | Should -Be 2
    }

    It 'D-28: with a Documents script, the worklist apply+verify run first, then the Documents apply+verify with -Verify -RequireRow' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        $ok = Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false
        $ok | Should -BeTrue
        Get-Calls $script:Dir | Should -Be @(
            'url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False',
            'docs url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'docs url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False')
    }

    It 'D-28: under -WhatIf the Documents apply runs in WhatIf mode and its verify is skipped' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$true | Should -BeTrue
        Get-Calls $script:Dir | Should -Be @('url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'docs url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True')
    }

    It 'D-28: a failing Documents apply or verify fails the phase; a failing worklist apply never reaches the Documents step' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs ' -ApplyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse

        $docs2 = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs ' -VerifyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs2 -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse

        Remove-Item -LiteralPath (Join-Path $script:Dir 'calls.log')
        $badApply = New-FakeApply $script:Dir -ApplyExit 1
        $docs3 = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        Invoke-OntologyConfigPhase -ApplyScript $badApply -DocumentsApplyScript $docs3 -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'docs*' }).Count | Should -Be 0
    }

    It 'F2: -FailedStep reports which step failed (worklist, documents, or empty on success)' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs ' -VerifyExit 1
        $step = 'stale'
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeFalse
        $step | Should -Be 'documents'

        $badApply = New-FakeApply $script:Dir -ApplyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $badApply -DocumentsApplyScript $docs -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeFalse
        $step | Should -Be 'worklist'

        $apply = New-FakeApply $script:Dir   # the same path as $badApply: rewrite it as a good one
        $goodDocs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $goodDocs -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeTrue
        $step | Should -Be ''
    }

    It 'D-25: with Documents and Invoices scripts, the steps run worklist, Documents, Invoices (each apply then -Verify -RequireRow); -FailedStep names invoices when it fails' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        $inv = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordInvoicesGridConfiguration.ps1' -Prefix 'inv '
        $step = 'stale'
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -InvoicesApplyScript $inv -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeTrue
        $step | Should -Be ''
        Get-Calls $script:Dir | Should -Be @(
            'url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False',
            'docs url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'docs url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False',
            'inv url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'inv url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False')

        $badInv = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordInvoicesGridConfiguration.ps1' -Prefix 'inv ' -VerifyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -InvoicesApplyScript $badInv -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeFalse
        $step | Should -Be 'invoices'
    }

    It 'D-25: under -WhatIf the Invoices apply runs in WhatIf mode and its verify is skipped; a failed Documents step never reaches Invoices' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        $inv = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordInvoicesGridConfiguration.ps1' -Prefix 'inv '
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -InvoicesApplyScript $inv -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$true | Should -BeTrue
        Get-Calls $script:Dir | Should -Be @('url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'docs url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'inv url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True')

        Remove-Item -LiteralPath (Join-Path $script:Dir 'calls.log')
        $badDocs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs ' -ApplyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $badDocs -InvoicesApplyScript $inv -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'inv*' }).Count | Should -Be 0
    }

    It 'D-25: with every script the steps run worklist, Documents, Invoices, Events, Files; -FailedStep names events or files when that step fails' {
        $apply = New-FakeApply $script:Dir
        $docs = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordDocumentsGridConfiguration.ps1' -Prefix 'docs '
        $inv = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordInvoicesGridConfiguration.ps1' -Prefix 'inv '
        $ev = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordEventsGridConfiguration.ps1' -Prefix 'events '
        $files = New-FakeApply $script:Dir -Name 'Apply-ExternalInvoiceFilesGridConfiguration.ps1' -Prefix 'files '
        $step = 'stale'
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -InvoicesApplyScript $inv -EventsApplyScript $ev -FilesApplyScript $files -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeTrue
        $step | Should -Be ''
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'events*' -or $_ -like 'files*' }) | Should -Be @(
            'events url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'events url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False',
            'files url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=False',
            'files url=https://x.crm.dynamics.com;verify=True;requireRow=True;whatIf=False')

        $badEv = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordEventsGridConfiguration.ps1' -Prefix 'events ' -VerifyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -InvoicesApplyScript $inv -EventsApplyScript $badEv -FilesApplyScript $files -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeFalse
        $step | Should -Be 'events'

        $ev = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordEventsGridConfiguration.ps1' -Prefix 'events '
        $badFiles = New-FakeApply $script:Dir -Name 'Apply-ExternalInvoiceFilesGridConfiguration.ps1' -Prefix 'files ' -ApplyExit 1
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript $docs -InvoicesApplyScript $inv -EventsApplyScript $ev -FilesApplyScript $badFiles -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false -FailedStep ([ref]$step) | Should -BeFalse
        $step | Should -Be 'files'
    }

    It 'D-25: under -WhatIf the Events and Files applies run in WhatIf mode and their verifies are skipped' {
        $apply = New-FakeApply $script:Dir
        $ev = New-FakeApply $script:Dir -Name 'Apply-ExternalRecordEventsGridConfiguration.ps1' -Prefix 'events '
        $files = New-FakeApply $script:Dir -Name 'Apply-ExternalInvoiceFilesGridConfiguration.ps1' -Prefix 'files '
        Invoke-OntologyConfigPhase -ApplyScript $apply -EventsApplyScript $ev -FilesApplyScript $files -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$true | Should -BeTrue
        @(Get-Calls $script:Dir | Where-Object { $_ -like 'events*' -or $_ -like 'files*' }) | Should -Be @('events url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True', 'files url=https://x.crm.dynamics.com;verify=False;requireRow=False;whatIf=True')
    }

    It 'D-28: a missing Documents script fails the phase (fail closed) after a good worklist step' {
        $apply = New-FakeApply $script:Dir
        Invoke-OntologyConfigPhase -ApplyScript $apply -DocumentsApplyScript (Join-Path $script:Dir 'nope.ps1') -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse
    }

    It 'a missing script fails the phase (fail closed)' {
        Invoke-OntologyConfigPhase -ApplyScript (Join-Path $script:Dir 'nope.ps1') -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeFalse
    }

    It 'a stale $LASTEXITCODE from an earlier phase does not fail a good run' {
        $apply = New-FakeApply $script:Dir
        $global:LASTEXITCODE = 5
        try {
            Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false | Should -BeTrue
        } finally { $global:LASTEXITCODE = 0 }
    }

    It 'returns a single boolean (no pipeline noise from the child script)' {
        $apply = New-FakeApply $script:Dir
        $r = @(Invoke-OntologyConfigPhase -ApplyScript $apply -DataverseUrl 'https://x.crm.dynamics.com' -WhatIfMode:$false)
        $r.Count | Should -Be 1
        $r[0] | Should -BeOfType [bool]
    }
}

Describe 'Apply-ExternalRecordDocumentsGridConfiguration.ps1 is drivable by Phase 2b (D-28)' {
    BeforeAll {
        $script:DocsScript = Join-Path $script:RepoRoot 'scripts' 'Apply-ExternalRecordDocumentsGridConfiguration.ps1'
        $script:WorklistScript = Join-Path $script:RepoRoot 'scripts' 'Apply-WorklistGridConfiguration.ps1'
        function Get-ParamNames([string]$Path) {
            $errs = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$errs)
            if ($errs.Count -gt 0) { throw "$Path does not parse: $($errs[0].Message)" }
            @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
        }
    }

    It 'takes every parameter the Phase 2b step passes (-DataverseUrl, -Verify, -RequireRow) and supports -WhatIf' {
        $names = Get-ParamNames $script:DocsScript
        foreach ($p in 'DataverseUrl', 'Verify', 'RequireRow') { $names | Should -Contain $p }
        (Get-Content -LiteralPath $script:DocsScript -Raw) | Should -Match '\[CmdletBinding\(SupportsShouldProcess\)\]'
        # parity with the worklist script: everything it takes, the Documents script takes
        foreach ($p in (Get-ParamNames $script:WorklistScript)) { (Get-ParamNames $script:DocsScript) | Should -Contain $p }
    }

    It 'the offline lint (-LintOnly) of the repo definition succeeds' {
        $out = & pwsh -NoProfile -File $script:DocsScript -LintOnly 2>&1
        $LASTEXITCODE | Should -Be 0
    }
}

Describe 'Apply-ExternalRecordInvoicesGridConfiguration.ps1 is drivable by Phase 2b (D-25)' {
    BeforeAll {
        $script:InvScript = Join-Path $script:RepoRoot 'scripts' 'Apply-ExternalRecordInvoicesGridConfiguration.ps1'
        $script:DocsScript2 = Join-Path $script:RepoRoot 'scripts' 'Apply-ExternalRecordDocumentsGridConfiguration.ps1'
        function Get-InvParamNames([string]$Path) {
            $errs = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$errs)
            if ($errs.Count -gt 0) { throw "$Path does not parse: $($errs[0].Message)" }
            @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
        }
    }

    It 'the Phase 2b call passes the Invoices apply script, resolved beside the others' {
        $script:ScriptText | Should -Match "Join-Path \`$ScriptDir 'Apply-ExternalRecordInvoicesGridConfiguration\.ps1'"
        $script:ScriptText | Should -Match '-InvoicesApplyScript \$invoicesApplyScript\b'
    }

    It 'takes every parameter the Documents script takes (so Phase 2b can drive it the same way) and supports -WhatIf' {
        $names = Get-InvParamNames $script:InvScript
        foreach ($p in 'DataverseUrl', 'Verify', 'RequireRow') { $names | Should -Contain $p }
        (Get-Content -LiteralPath $script:InvScript -Raw) | Should -Match '\[CmdletBinding\(SupportsShouldProcess\)\]'
        foreach ($p in (Get-InvParamNames $script:DocsScript2)) { $names | Should -Contain $p }
    }

    It 'the offline lint (-LintOnly) of the repo definition succeeds' {
        $out = & pwsh -NoProfile -File $script:InvScript -LintOnly 2>&1
        $LASTEXITCODE | Should -Be 0
    }

    It 'the offline lint FAILS (must-fire) on a definition whose FetchXML selects a column the list does not read' {
        $def = Get-Content -LiteralPath (Join-Path $script:RepoRoot 'config' 'external-record-invoices.gridconfiguration.json') -Raw | ConvertFrom-Json -Depth 32
        $def.configJson.source.fetchXml = $def.configJson.source.fetchXml.Replace('<order', "<attribute name='sprk_notonthelist' /><order")
        $bad = Join-Path $TestDrive 'bad-invoices.gridconfiguration.json'
        $def | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath $bad -Encoding utf8
        $null = & pwsh -NoProfile -File $script:InvScript -LintOnly -DefinitionPath $bad 2>&1
        $LASTEXITCODE | Should -Not -Be 0
    }
}

foreach ($case in @(
    @{ Title = 'Apply-ExternalRecordEventsGridConfiguration.ps1'; Script = 'Apply-ExternalRecordEventsGridConfiguration.ps1'; Config = 'external-record-events.gridconfiguration.json'; Param = '-EventsApplyScript $eventsApplyScript'; Var = 'Apply-ExternalRecordEventsGridConfiguration' },
    @{ Title = 'Apply-ExternalInvoiceFilesGridConfiguration.ps1'; Script = 'Apply-ExternalInvoiceFilesGridConfiguration.ps1'; Config = 'external-invoice-files.gridconfiguration.json'; Param = '-FilesApplyScript $filesApplyScript'; Var = 'Apply-ExternalInvoiceFilesGridConfiguration' }
)) {
    Describe "$($case.Title) is drivable by Phase 2b (D-25)" -ForEach @($case) {
        BeforeAll {
            $script:NewScript = Join-Path $script:RepoRoot 'scripts' $Script
            $script:DocsScript3 = Join-Path $script:RepoRoot 'scripts' 'Apply-ExternalRecordDocumentsGridConfiguration.ps1'
            function Get-NewParamNames([string]$Path) {
                $errs = $null
                $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$errs)
                if ($errs.Count -gt 0) { throw "$Path does not parse: $($errs[0].Message)" }
                @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
            }
        }

        It 'the Phase 2b call passes the script, resolved beside the others' {
            $script:ScriptText | Should -Match ([regex]::Escape("Join-Path `$ScriptDir '$Script'"))
            $script:ScriptText | Should -Match ([regex]::Escape($Param))
        }

        It 'takes every parameter the Documents script takes and supports -WhatIf' {
            $names = Get-NewParamNames $script:NewScript
            foreach ($p in 'DataverseUrl', 'Verify', 'RequireRow') { $names | Should -Contain $p }
            (Get-Content -LiteralPath $script:NewScript -Raw) | Should -Match '\[CmdletBinding\(SupportsShouldProcess\)\]'
            foreach ($p in (Get-NewParamNames $script:DocsScript3)) { $names | Should -Contain $p }
        }

        It 'the offline lint (-LintOnly) of the repo definition succeeds' {
            $null = & pwsh -NoProfile -File $script:NewScript -LintOnly 2>&1
            $LASTEXITCODE | Should -Be 0
        }

        It 'the offline lint FAILS (must-fire) on a definition whose FetchXML selects a member the list does not read' {
            $def = Get-Content -LiteralPath (Join-Path $script:RepoRoot 'config' $Config) -Raw | ConvertFrom-Json -Depth 32
            $def.configJson.source.fetchXml = $def.configJson.source.fetchXml.Replace('<order', "<attribute name='sprk_notonthelist' /><order")
            $bad = Join-Path $TestDrive 'bad.gridconfiguration.json'
            $def | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath $bad -Encoding utf8
            $null = & pwsh -NoProfile -File $script:NewScript -LintOnly -DefinitionPath $bad 2>&1
            $LASTEXITCODE | Should -Not -Be 0
        }

        It 'the offline lint FAILS (must-fire) when a column label is changed' {
            $def = Get-Content -LiteralPath (Join-Path $script:RepoRoot 'config' $Config) -Raw | ConvertFrom-Json -Depth 32
            $first = @($def.configJson.columns.PSObject.Properties)[0]
            $first.Value.label = 'Renamed'
            $bad = Join-Path $TestDrive 'bad-label.gridconfiguration.json'
            $def | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath $bad -Encoding utf8
            $null = & pwsh -NoProfile -File $script:NewScript -LintOnly -DefinitionPath $bad 2>&1
            $LASTEXITCODE | Should -Not -Be 0
        }
    }
}
