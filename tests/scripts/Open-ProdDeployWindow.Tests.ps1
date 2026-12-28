# Tests for scripts/deploy/Open-ProdDeployWindow.ps1 (ci-self-hosting-r1 task 026).
# Run: Invoke-Pester -Path tests/scripts/Open-ProdDeployWindow.Tests.ps1 (Pester 5; CI pins 5.7.1).
#
# `az` and `gh` are functions that stand in for Azure and GitHub and keep state: a role assignment exists until it is
# deleted, so "the window is closed" is asserted on what is left in the fake Azure, not on which calls were made.
# The clock is faked too: no test signs in or uses the network. Only the context 'In a console of its own' runs the real
# script with real child processes and real Ctrl+C signals; it takes about 25 seconds. It needs Windows and python on PATH.

BeforeAll {
    $script:ScriptPath = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' 'scripts' 'deploy' 'Open-ProdDeployWindow.ps1')).Path
    $script:SavedClaudeCode = $env:CLAUDECODE
    $env:CLAUDECODE = $null
    . $script:ScriptPath
    $script:RealInvokeTool = ${function:Invoke-Tool}

    $script:Sub = '11111111-1111-1111-1111-111111111111'
    $script:AppId = '22222222-2222-2222-2222-222222222222'
    $script:Sha = 'abcdef0123456789abcdef0123456789abcdef01'
    $script:ProdScope = "/subscriptions/$Sub/resourceGroups/rg-spaarke-example-prod"
    $script:ProofScope = "/subscriptions/$Sub/resourceGroups/rg-spaarke-window-proof"

    # A script block, so that the pipeline-stop test can load the same stand-ins in its own runspace.
    $script:Fakes = {
        # --- clock and console ---
        # A loop that no longer moves the clock would hang the suite; it fails instead.
        function Get-UtcNow {
            if (++$script:ClockReads -gt 500) { throw 'The fake clock stands still: a loop does not end.' }
            $script:Now
        }
        function Start-Sleep { param([double]$Seconds) $script:ClockReads = 0; $script:Now = $script:Now.AddSeconds($Seconds); Skip-MachineSleep }
        # The machine sleeps once: the clock jumps from SleepAt to WakeAt.
        function Skip-MachineSleep {
            if ($script:SleepAt -and $script:Now -ge $script:SleepAt) { $script:SleepAt = $null; $script:Now = $script:WakeAt; $script:CallsAtWake = $script:Calls.Count }
        }
        function Test-InteractiveConsole { $script:Interactive }
        function Enable-CancelKey { $script:CancelKey = $true }
        function Disable-CancelKey { $script:CancelKey = $false }
        function Test-CancelRequested { [bool]($script:CancelKey -and $script:CancelAt -and $script:Now -ge $script:CancelAt) }
        function Read-Host { param($Prompt) $script:Prompts++; $script:Typed }
        function Write-Host { param([Parameter(Position = 0)]$Object = '', $ForegroundColor) $script:Screen.Add("$Object") }

        function New-StdErr([string]$Text) {
            [System.Management.Automation.ErrorRecord]::new([Exception]::new($Text), 'NativeCommandError', 'NotSpecified', $null)
        }

        # The stand-ins below are functions, so they are called in this process. The real one: 'In a console of its own'.
        function Invoke-Tool([string]$Name, [string[]]$Arguments) {
            $global:LASTEXITCODE = 0
            $lines = @(& $Name @Arguments 2>&1)
            $code = $LASTEXITCODE
            $err = @($lines | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" })
            $out = @($lines | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] })
            [pscustomobject]@{ Code = $code; Out = ($out -join "`n"); Err = ($err -join "`n") }
        }

        # --- Azure ---
        function az {
            $line = $args -join ' '
            $script:Calls.Add("az $line")
            $script:AzCalls.Add($line)
            $global:LASTEXITCODE = 0
            switch -Regex ($line) {
                '^ad app show' {
                    return (@{ displayName = 'deploy-identity'; passwordCredentials = $script:Passwords; keyCredentials = $script:Certificates } | ConvertTo-Json -Depth 5)
                }
                '^ad app federated-credential list' {
                    return (ConvertTo-Json -InputObject @($script:Subjects | ForEach-Object {
                                @{ subject = $_; issuer = $script:Issuer } }) -Depth 5)
                }
                '^ad sp show' {
                    return (@{ id = '33333333-3333-3333-3333-333333333333'; passwordCredentials = $script:SpPasswords
                            keyCredentials = $script:SpCertificates } | ConvertTo-Json -Depth 5)
                }
                '^role assignment list' {
                    if ($script:OtherWindowAt -and $script:Now -ge $script:OtherWindowAt) { Add-Leftover -CreatedOn $script:OtherWindowAt }
                    if ($script:ListFailures -gt 0) { $script:ListFailures--; $global:LASTEXITCODE = 1; return (New-StdErr 'service unavailable') }
                    return (ConvertTo-Json -InputObject @($script:Assignments.Values | Where-Object { -not $_.hidden -and -not ($_.appliesAt -and $script:Now -lt $_.appliesAt) }) -Depth 5)
                }
                '^role assignment create' {
                    $name = $args[$args.IndexOf('--name') + 1]
                    $scope = $args[$args.IndexOf('--scope') + 1]
                    $id = "$scope/providers/Microsoft.Authorization/roleAssignments/$name"
                    if ($script:DenyCreate -contains $scope) {
                        $global:LASTEXITCODE = 1
                        return (New-StdErr "(AuthorizationFailed) The client does not have authorization to perform action 'Microsoft.Authorization/roleAssignments/write'")
                    }
                    if ($script:CreateError) { $global:LASTEXITCODE = 1; return (New-StdErr $script:CreateError) }
                    $script:Assignments[$id] = @{
                        id = $id; scope = $scope; roleDefinitionName = $args[$args.IndexOf('--role') + 1]
                        principalId = $args[$args.IndexOf('--assignee-object-id') + 1]; hidden = $script:CreateTimesOut
                    }
                    $script:Assignments[$id].createdOn = $script:Now.ToString('o')
                    # Azure takes the grant but applies it later: until then a list misses it and a delete does nothing.
                    if ($script:AppliesAfter) { $script:Assignments[$id].appliesAt = $script:Now.AddSeconds($script:AppliesAfter) }
                    $script:GrantedAt = $script:Now
                    if ($script:CreateTimesOut) { $global:LASTEXITCODE = 1; return (New-StdErr 'The request timed out') }
                    if ($script:ThrowAfterGrant) { throw 'unexpected failure right after the grant' }
                    return
                }
                '^role assignment delete' {
                    if ($script:DeleteFailures -gt 0) { $script:DeleteFailures--; $global:LASTEXITCODE = 1; return (New-StdErr 'delete failed') }
                    if ($script:DeletesWithoutEffect -gt 0) { $script:DeletesWithoutEffect--; return }
                    $target = $script:Assignments[$args[$args.IndexOf('--ids') + 1]]
                    if ($target -and $target.appliesAt -and $script:Now -lt $target.appliesAt) { return }
                    if (-not $script:RemovedAt) { $script:ScreenAtRemoval = $script:Screen.Count }
                    $script:Assignments.Remove($args[$args.IndexOf('--ids') + 1])
                    $script:RemovedAt = $script:Now
                    return
                }
                default { throw "unexpected az call: $line" }
            }
        }

        # --- GitHub ---
        function gh {
            $line = $args -join ' '
            $script:Calls.Add("gh $line")
            if ($script:GrantedAt -and $script:SleepsInCall) { $script:SleepsInCall = $false; $script:SleepAt = $script:Now; Skip-MachineSleep }
            $global:LASTEXITCODE = 0
            switch -Regex ($line) {
                '/compare/' { $script:Compared.Add($line); return (@{ status = $script:CompareStatus } | ConvertTo-Json) }
                '/commits/' { return '{"commit":{"message":"fix: something\n\nbody","author":{"name":"Dev","date":"2026-12-23T10:00:00Z"}}}' }
                '/workflows/[^/]+/runs' {
                    $runs = @()
                    if ($script:RunAppearsAt -and $script:Now -ge $script:RunAppearsAt) {
                        $runs = @(@{ id = 777; run_started_at = $script:Now.ToString('o'); display_title = $script:Title; html_url = 'https://example.invalid/777' })
                    }
                    if ($script:OldRun) {
                        $runs += @{ id = 776; run_started_at = $script:T0.AddHours(-1).ToString('o'); display_title = $script:Title; html_url = 'https://example.invalid/776' }
                    }
                    return (@{ workflow_runs = $runs } | ConvertTo-Json -Depth 5)
                }
                '/actions/runs/' {
                    $done = $script:RunCompletesAt -and $script:Now -ge $script:RunCompletesAt
                    return (@{
                            id = 777; status = $(if ($done) { 'completed' } else { 'in_progress' }); conclusion = $(if ($done) { $script:Conclusion })
                            head_sha = $(if ($script:HeadChangesAt -and $script:Now -ge $script:HeadChangesAt) { 'f' * 40 } else { $script:HeadSha })
                            head_branch = 'master'; path = $script:RunPath; display_title = $script:Title
                            html_url = 'https://example.invalid/777'; actor = @{ login = 'someone' }
                        } | ConvertTo-Json -Depth 5)
                }
                default { throw "unexpected gh call: $line" }
            }
        }
    }
    . $script:Fakes

    function New-Options([hashtable]$Change = @{}) {
        $o = @{
            GitHubEnvironment = 'production'; ClientId = $script:AppId; Scope = @($script:ProdScope); Role = 'Website Contributor'
            RunId = 777; Workflow = ''; Commit = ''; DelayMinutes = 5; MaxMinutes = 60; LogPath = $script:Log
            CloseOnly = $false; AllowAgent = $false; Repository = 'spaarke-dev/spaarke'
        }
        foreach ($k in $Change.Keys) { $o[$k] = $Change[$k] }
        $o
    }

    # Runs a step of a workflow once per case, all cases in one bash (starting one is slow on Windows). A case is a name
    # and the step's environment; the result has the exit code and the lines written to GITHUB_OUTPUT.
    function Invoke-Step([string]$Step, [string]$Stub, [System.Collections.IDictionary]$Cases) {
        # Git's bash on Windows: the bash first on PATH there can be WSL.
        $bash = if ($IsWindows) { Join-Path (& git --exec-path) '../../../bin/bash.exe' } else { 'bash' }
        $folder = (New-Item -ItemType Directory -Path (Join-Path $TestDrive ([guid]::NewGuid()))).FullName -replace '\\', '/'
        $body = ($Step -split "`n" | ForEach-Object { $_ -replace '^ {10}', '' }) -join "`n"
        $text = "$Stub`n"
        $i = 0
        foreach ($name in $Cases.Keys) {
            $i++
            $set = ($Cases[$name].Keys | ForEach-Object { "export $_='$($Cases[$name][$_] -replace "'", "'\''")'" }) -join "`n"
            $text += "(`nset -e`n$set`nexport GITHUB_OUTPUT='$folder/out$i' GITHUB_STEP_SUMMARY='$folder/sum$i'`n$body`n) > /dev/null`necho `$? > '$folder/code$i'`n"
        }
        [IO.File]::WriteAllText("$folder/run.sh", $text)
        & $bash "$folder/run.sh"
        $results = @{}
        $i = 0
        foreach ($name in $Cases.Keys) {
            $i++
            $lines = if (Test-Path "$folder/out$i") { @(Get-Content "$folder/out$i" | Where-Object { $_ }) } else { @() }
            $results[$name] = [pscustomobject]@{ Code = [int](Get-Content "$folder/code$i"); Output = $lines }
        }
        $results
    }

    # Three hours old: older than any window can be.
    function Add-Leftover([DateTime]$CreatedOn = $script:T0.AddHours(-3)) {
        $id = "$script:ProdScope/providers/Microsoft.Authorization/roleAssignments/left"
        $script:Assignments[$id] = @{ id = $id; scope = $script:ProdScope; roleDefinitionName = 'Website Contributor'; createdOn = $CreatedOn.ToString('o') }
    }
}

AfterAll { $env:CLAUDECODE = $script:SavedClaudeCode }

Describe 'Open-ProdDeployWindow' {
    BeforeEach {
        $script:T0 = [DateTime]::new(2026, 12, 23, 12, 0, 0, [DateTimeKind]::Utc)
        $script:Now = $script:T0
        $script:Interactive = $true
        $script:CancelAt = $null
        $script:Typed = $script:Sha.Substring(0, 7)
        $script:Prompts = 0
        $script:Screen = [System.Collections.Generic.List[string]]::new()
        $script:AzCalls = [System.Collections.Generic.List[string]]::new()
        $script:Calls = [System.Collections.Generic.List[string]]::new()
        $script:SleepAt = $null
        $script:WakeAt = $null
        $script:SleepsInCall = $false
        $script:CallsAtWake = $null
        $script:ScreenAtRemoval = $null
        $script:DeletesWithoutEffect = 0
        $script:OldRun = $false
        $script:Assignments = @{}
        $script:Passwords = @()
        $script:Certificates = @()
        $script:SpPasswords = @()
        $script:SpCertificates = @()
        $script:Issuer = 'https://token.actions.githubusercontent.com'
        $script:ClockReads = 0
        $script:CancelKey = $false
        $script:OtherWindowAt = $null
        $script:HeadSha = $script:Sha
        $script:HeadChangesAt = $null
        $script:RunPath = '.github/workflows/deploy-bff-api.yml'
        $script:Title = "Promote to production: artifact $script:Sha"
        $script:Compared = [System.Collections.Generic.List[string]]::new()
        $script:Subjects = @('repo:spaarke-dev/spaarke:environment:production')
        $script:DenyCreate = @()
        $script:CreateTimesOut = $false
        $script:CreateError = $null
        $script:AppliesAfter = 0
        $script:ThrowAfterGrant = $false
        $script:DeleteFailures = 0
        $script:ListFailures = 0
        $script:GrantedAt = $null
        $script:RemovedAt = $null
        $script:CompareStatus = 'ahead'
        $script:RunAppearsAt = $null
        $script:RunCompletesAt = $script:T0.AddMinutes(12)
        $script:Conclusion = 'success'
        $script:Log = Join-Path $TestDrive 'deploy-log.md'
        Set-Content -LiteralPath $script:Log -Value '# Deploy log'
        $env:CLAUDECODE = $null
    }

    Context 'The window opens late and closes always' {
        It 'grants only after the delay, holds until the run completes, and leaves nothing assigned' {
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 0
            $GrantedAt | Should -Be $T0.AddMinutes(5)
            $RemovedAt | Should -BeGreaterOrEqual $RunCompletesAt
            ($RemovedAt - $RunCompletesAt).TotalSeconds | Should -BeLessOrEqual 20
            $Assignments.Count | Should -Be 0
            $Now | Should -Be $RemovedAt -Because 'a grant that Azure confirmed long ago needs no second look'
            @($AzCalls | Where-Object { $_ -like 'role assignment delete*' }).Count | Should -Be 1
        }
        It 'grants the requested role, on the requested scope, to the identity' {
            Invoke-ProdDeployWindow -Options (New-Options) | Out-Null
            $create = @($AzCalls | Where-Object { $_ -like 'role assignment create*' })
            $create.Count | Should -Be 1
            $create[0] | Should -Match "--assignee-object-id 33333333-3333-3333-3333-333333333333 .*--role Website Contributor --scope $([regex]::Escape($ProdScope)) "
        }
        It 'appends one line to the deploy log' {
            Invoke-ProdDeployWindow -Options (New-Options) | Out-Null
            $lines = @(Get-Content -LiteralPath $Log)
            $lines.Count | Should -Be 2
            $lines[1] | Should -Match 'opened 2026-12-23T12:05:00Z, closed 2026-12-23T12:12.*run 777, commit abcdef0123;.*rg-spaarke-example-prod; result: success; role removed'
            $lines[1] | Should -Not -Match $Sub
        }
        It 'closes after -MaxMinutes when the run never completes' {
            $script:RunCompletesAt = $null
            Invoke-ProdDeployWindow -Options (New-Options @{ MaxMinutes = 7 }) | Should -Be 2
            $RemovedAt | Should -Be $T0.AddMinutes(12)
            $Assignments.Count | Should -Be 0
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'result: timeout; role removed'
        }
        It 'closes on Ctrl+C while the window is open' {
            $script:CancelAt = $T0.AddMinutes(8)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            $RemovedAt | Should -Be $CancelAt
            $Assignments.Count | Should -Be 0
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'result: cancelled; role removed'
            $CancelKey | Should -BeFalse -Because 'the console gets its own Ctrl+C back'
        }
        It 'grants nothing on Ctrl+C during the wait' {
            $script:CancelAt = $T0.AddMinutes(3)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $GrantedAt | Should -BeNullOrEmpty
        }
        It 'closes on an unexpected error after the grant' {
            $script:ThrowAfterGrant = $true
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            $Assignments.Count | Should -Be 0
        }
        It 'closes when PowerShell itself is stopped, where only the finally block runs' {
            # What Ctrl+C does when it cannot be read as a key: the pipeline is stopped for real, in its own runspace, so
            # no catch block and nothing after finally runs.
            $held = [System.Threading.ManualResetEventSlim]::new($false)
            $ps = [powershell]::Create()
            try {
                foreach ($name in 'ScriptPath', 'Now', 'Interactive', 'Typed', 'Sha', 'Subjects', 'Passwords', 'Assignments', 'AzCalls', 'Calls', 'Screen', 'CompareStatus', 'Issuer', 'HeadSha', 'RunPath', 'Title', 'Compared') {
                    $ps.Runspace.SessionStateProxy.SetVariable($name, (Get-Variable $name -Scope Script -ValueOnly))
                }
                $ps.Runspace.SessionStateProxy.SetVariable('Held', $held)
                $ps.Runspace.SessionStateProxy.SetVariable('FakeText', $Fakes.ToString())
                $ps.Runspace.SessionStateProxy.SetVariable('WindowOptions', (New-Options))
                [void]$ps.AddScript({
                        . $ScriptPath
                        . ([scriptblock]::Create($FakeText))
                        function Wait-Until([DateTime]$Until) {
                            if ($script:GrantedAt) { $Held.Set(); Microsoft.PowerShell.Utility\Start-Sleep -Seconds 30 }
                            $script:Now = $Until
                        }
                        Invoke-ProdDeployWindow -Options $WindowOptions
                    }.ToString())
                [void]$ps.BeginInvoke()
                $held.Wait(15000) | Should -BeTrue -Because 'the window must be open before the stop'
                $Assignments.Count | Should -Be 1
                $ps.Stop()
                $ps.InvocationStateInfo.State | Should -Be 'Stopped'
            }
            finally { $ps.Dispose(); $held.Dispose() }
            $Assignments.Count | Should -Be 0
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'result: interrupted; role removed'
        }
        It 'removes an assignment whose create call timed out and which the list does not show yet' {
            $script:CreateTimesOut = $true
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            $GrantedAt | Should -Not -BeNullOrEmpty
            $Assignments.Count | Should -Be 0
        }
        It 'removes a role that appears <After> s after its create call timed out, also when Ctrl+C is pressed meanwhile' -ForEach @(@{ After = 3 }, @{ After = 29 }) {
            $script:CreateTimesOut = $true
            $script:AppliesAfter = $After
            $script:CancelAt = $T0.AddMinutes(5).AddSeconds(2)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            $GrantedAt | Should -Be $T0.AddMinutes(5)
            $Assignments.Count | Should -Be 0
            ($Screen -join "`n") | Should -Match '(?s)Azure may still be applying the grant.*at least 30 seconds.*Ctrl\+C does not shorten this.*is CLOSED'
        }
        It 'does the same for a grant that was confirmed only seconds before the close' {
            $second = "/subscriptions/$Sub/resourceGroups/rg-spaarke-second-prod"
            $script:DenyCreate = @($second)
            $script:AppliesAfter = 20
            Invoke-ProdDeployWindow -Options (New-Options @{ Scope = @($ProdScope, $second) }) | Should -Be 2
            $Assignments.Count | Should -Be 0
        }
        It 'exits 3 when a create call timed out and the removal cannot be confirmed' {
            $script:CreateTimesOut = $true
            $script:AppliesAfter = 20
            $script:DeleteFailures = 100
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 3
            ($Screen -join "`n") | Should -Match 'MAY STILL BE IN PLACE'
            ($Screen -join "`n") | Should -Not -Match 'is CLOSED'
        }
        It 'ends with exit 2 after the second look when a create call failed and nothing ever appears' {
            $script:CreateError = '(InternalServerError) try again later'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            ($Now - $T0.AddMinutes(5)).TotalSeconds | Should -BeGreaterOrEqual 30
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'opened not confirmed, .*result: error; role removed'
        }
        It 'keeps trying when the removal fails at first' {
            $script:DeleteFailures = 3
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 0
            $Assignments.Count | Should -Be 0
        }
        It 'reads back: a delete that reports success but leaves the role is done again, and is never called closed' {
            $script:DeletesWithoutEffect = 1
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 0
            $Assignments.Count | Should -Be 0
            $script:Now = $T0
            $script:DeletesWithoutEffect = 100
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 3
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'ROLE REMOVAL NOT CONFIRMED'
        }
        It 'removes the role before it writes anything to the screen' {
            $script:CancelAt = $T0.AddMinutes(8)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            $Screen[$ScreenAtRemoval - 1] | Should -Match 'Closing takes up to a minute' -Because 'that is the last line of the open window'
            ($Screen[$ScreenAtRemoval..($Screen.Count - 1)] -join "`n") | Should -Match '(?s)Cancelled with Ctrl\+C.*CLOSED'
        }
        It 'exits 3 and names the command to run when the removal cannot be confirmed' {
            $script:DeleteFailures = 100
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 3
            ($Screen -join "`n") | Should -Match 'MAY STILL BE IN PLACE'
            ($Screen -join "`n") | Should -Match '(?s)First run: az login.*-CloseOnly -GitHubEnvironment production'
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'ROLE REMOVAL NOT CONFIRMED'
        }
        It 'does not report a run that failed as a success' {
            $script:Conclusion = 'failure'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 2
            $Assignments.Count | Should -Be 0
        }
        It 'removes the first grant when the second scope is refused' {
            $second = "/subscriptions/$Sub/resourceGroups/rg-spaarke-second-prod"
            $script:DenyCreate = @($second)
            Invoke-ProdDeployWindow -Options (New-Options @{ Scope = @($ProdScope, $second) }) | Should -Be 2
            $GrantedAt | Should -Not -BeNullOrEmpty
            $Assignments.Count | Should -Be 0
        }
    }

    Context 'The machine sleeps' {
        It 'grants nothing when it wakes <Late> minutes after the planned moment' -ForEach @(@{ Late = 3 }, @{ Late = 300 }) {
            $script:SleepAt = $T0.AddMinutes(4)
            $script:WakeAt = $T0.AddMinutes(5 + $Late)
            $script:RunCompletesAt = $null
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $GrantedAt | Should -BeNullOrEmpty
            ($Screen -join "`n") | Should -Match 'past the planned moment'
        }
        It 'still grants when it wakes a minute late' {
            $script:SleepAt = $T0.AddMinutes(4)
            $script:WakeAt = $T0.AddMinutes(6)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 0
            $GrantedAt | Should -Be $WakeAt
        }
        It 'closes first when it wakes after the limit: <Name>' -ForEach @(
            @{ Name = 'asleep between two looks at GitHub'; InCall = $false }
            @{ Name = 'asleep during a call to GitHub'; InCall = $true }
        ) {
            $script:RunAppearsAt = $T0.AddMinutes(5)
            $script:RunCompletesAt = $null
            $script:WakeAt = $T0.AddHours(6)
            if ($InCall) { $script:SleepsInCall = $true } else { $script:SleepAt = $T0.AddMinutes(7.1) }
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Sha }) | Should -Be 2
            $Calls[$CallsAtWake] | Should -Match '^az role assignment delete'
            $RemovedAt | Should -Be $WakeAt
            $Assignments.Count | Should -Be 0
        }
    }

    Context 'Opening before the dispatch (-Workflow with -Commit)' {
        It 'finds the run started after the window opened and closes when it completes' {
            $script:RunAppearsAt = $T0.AddMinutes(8)
            $script:RunCompletesAt = $T0.AddMinutes(20)
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Sha }) | Should -Be 0
            $RemovedAt | Should -BeGreaterOrEqual $RunCompletesAt
            $Assignments.Count | Should -Be 0
        }
        It 'closes at the time limit when no run appears' {
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Sha; MaxMinutes = 10 }) | Should -Be 2
            $RemovedAt | Should -Be $T0.AddMinutes(15)
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'run none seen'
        }
        It 'does not take a run that started before the window for the one to watch' {
            $script:OldRun = $true
            $script:RunCompletesAt = $T0
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Sha; MaxMinutes = 10 }) | Should -Be 2
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'run none seen; .*result: timeout'
        }
        It 'tells a caller with -RunId that a refused run ends the window, and does not advise a re-run in it' {
            Invoke-ProdDeployWindow -Options (New-Options) | Out-Null
            ($Screen -join "`n") | Should -Match 'the run ends and this window closes with it'
            ($Screen -join "`n") | Should -Match 'open a new window with -Workflow and -Commit'
        }
    }

    Context 'deploy-promote.yml ships a stored build, not the commit it is dispatched on' {
        BeforeAll { $script:Build = '0123456789abcdef0123456789abcdef01234567' }
        BeforeEach {
            $script:RunPath = '.github/workflows/deploy-promote.yml'
            $script:Title = "Promote to production: artifact $Build"
        }
        It 'with -RunId: shows, checks, asks for and logs the commit of the build' {
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1 -Because 'the dispatched commit was typed'
            $GrantedAt | Should -BeNullOrEmpty
            $script:Typed = $Build.Substring(0, 7)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 0
            ($Screen -join "`n") | Should -Match "Ships commit: $Build \(a stored build; the workflow runs from $Sha\)"
            ($Compared -join "`n") | Should -Match "(?s)$Build\.\.\.refs/heads/master.*$Sha\.\.\.refs/heads/master"
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'commit 0123456789;'
        }
        It 'with -RunId: refuses the title <Name>' -ForEach @(
            @{ Name = 'of a dev promotion'; Text = 'Promote to dev: artifact 0123456789abcdef0123456789abcdef01234567' }
            @{ Name = 'without a commit'; Text = 'Promote to production: artifact latest' }
        ) {
            $script:Title = $Text
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            ($Screen -join "`n") | Should -Match 'not a promotion to production that names its build'
        }
        It 'with -Commit: holds the window for the run that ships that build' {
            $script:Typed = $Build.Substring(0, 7)
            $script:RunAppearsAt = $T0.AddMinutes(8)
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Build }) | Should -Be 0
            ($Screen -join "`n") | Should -Match "artifact_sha=$Build"
        }
        It 'with -Commit: closes at once when a run ships another build' {
            $script:RunAppearsAt = $T0.AddMinutes(8)
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Sha }) | Should -Be 2
            ($RemovedAt - $RunAppearsAt).TotalSeconds | Should -BeLessOrEqual 20
            ($Screen -join "`n") | Should -Match 'does not ship commit'
            $Assignments.Count | Should -Be 0
        }
        It 'with -Commit: does not take a dev promotion for the production run' {
            $script:RunAppearsAt = $T0.AddMinutes(8)
            $script:Title = "Promote to dev: artifact $Sha"
            Invoke-ProdDeployWindow -Options (New-Options @{ RunId = 0; Workflow = 'deploy-promote.yml'; Commit = $Sha; MaxMinutes = 10 }) | Should -Be 2
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'run none seen; .*result: timeout'
        }
    }

    Context 'deploy-external-spa.yml deploys to dev and to production from the same commit' {
        BeforeAll { $script:Spa = @{ RunId = 0; Workflow = 'deploy-external-spa.yml'; Commit = $script:Sha; MaxMinutes = 10 } }
        It 'with -Commit: does not take a dev deployment for the production run' {
            $script:RunAppearsAt = $T0.AddMinutes(6)
            $script:RunCompletesAt = $T0.AddMinutes(7)
            $script:Title = 'Deploy external SPA to dev'
            Invoke-ProdDeployWindow -Options (New-Options $Spa) | Should -Be 2
            $RemovedAt | Should -Be $T0.AddMinutes(15)
            (Get-Content -LiteralPath $Log)[-1] | Should -Match 'run none seen; .*result: timeout'
        }
        It 'with -Commit: holds the window for the production run' {
            $script:RunAppearsAt = $T0.AddMinutes(6)
            $script:Title = 'Deploy external SPA to prod'
            Invoke-ProdDeployWindow -Options (New-Options $Spa) | Should -Be 0
            $RemovedAt | Should -BeGreaterOrEqual $RunCompletesAt
        }
        It 'with -RunId: refuses a dev deployment and accepts a production one' {
            $script:RunPath = '.github/workflows/deploy-external-spa.yml'
            $script:Title = 'Deploy external SPA to dev'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $GrantedAt | Should -BeNullOrEmpty
            ($Screen -join "`n") | Should -Match 'is not a deployment to production'
            $script:Title = 'Deploy external SPA to prod'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 0
        }
        It 'has the run title the window script reads' -Skip:(-not (Test-Path (Join-Path $PSScriptRoot '../../.github/workflows/deploy-external-spa.yml'))) {
            $yaml = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../.github/workflows/deploy-external-spa.yml') -Raw
            $line = [regex]::Match($yaml, '(?m)^run-name: (.*?)\r?$').Groups[1].Value
            $line.Replace('${{ inputs.environment }}', 'prod') | Should -BeExactly $ProductionTitles['deploy-external-spa.yml']
        }
    }

    # Needs the workflow file: skipped where the checkout leaves .github out.
    Context 'The build check in deploy-promote.yml' -Skip:(-not (Test-Path (Join-Path $PSScriptRoot '../../.github/workflows/deploy-promote.yml'))) {
        BeforeAll {
            $script:Yaml = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../../.github/workflows/deploy-promote.yml')) -replace "`r`n", "`n"
            $script:Prod = $Yaml.Substring($Yaml.IndexOf("`n  deploy-prod:`n"))
            $step = [regex]::Match($Prod, '(?s)      - name: Check which build is deployed\n.*?        run: \|\n(.*?)\n\n      - name:').Groups[1].Value
            $built = '0123456789abcdef0123456789abcdef01234567'
            $ci = '.github/workflows/ci-standalone-checks.yml'
            $good = @{ REPO = 'o/r'; ARTIFACT_SHA = $built; RUN_ID = '42'; RUN_IS = "$built push master $ci"; FOUND = ''; COMPARE = 'ahead' }
            $cases = [ordered]@{}
            foreach ($c in @(
                    @{ Name = 'good, by run id' }
                    @{ Name = 'good, by commit'; RUN_ID = ''; FOUND = '43' }
                    @{ Name = 'good, newest commit'; COMPARE = 'identical' }
                    @{ Name = 'no artifact_sha'; ARTIFACT_SHA = '' }
                    @{ Name = 'a build of another commit'; RUN_IS = "$('f' * 40) push master $ci" }
                    @{ Name = 'a build of a branch'; RUN_IS = "$built push work/x $ci" }
                    @{ Name = 'a pull request run'; RUN_IS = "$built pull_request master $ci" }
                    @{ Name = 'another workflow'; RUN_IS = "$built push master .github/workflows/other.yml" }
                    @{ Name = 'a commit without a build'; RUN_ID = ''; RUN_IS = '' }
                    @{ Name = 'a commit that is not part of the branch master'; COMPARE = 'diverged' }
                    @{ Name = 'a commit that is ahead of master'; COMPARE = 'behind' }
                    @{ Name = 'an error from GitHub about the branch'; COMPARE = '' }
                )) {
                $values = $good.Clone()
                foreach ($k in $c.Keys) { if ($k -cne 'Name') { $values[$k] = $c[$k] } }
                $cases[$c.Name] = $values
            }
            # The compare answers only for the branch by its full name; an empty COMPARE is an API error.
            $stub = 'gh() { case "$2" in */runs\?*) echo "$FOUND";; */compare/$ARTIFACT_SHA...refs/heads/master\?*) [ -n "$COMPARE" ] && echo "$COMPARE";; */actions/runs/*) echo "$RUN_IS";; *) return 1;; esac; }'
            $script:Checked = Invoke-Step $step $stub $cases
            $script:Built = $built
        }
        It 'runs before the download and the sign-in, and the download uses its answer' {
            $check = $Prod.IndexOf('id: build')
            $check | Should -BeGreaterThan 0
            $check | Should -BeLessThan $Prod.IndexOf('dawidd6/action-download-artifact')
            $check | Should -BeLessThan $Prod.IndexOf('azure/login')
            $Prod | Should -Match ([regex]::Escape('run_id: ${{ steps.build.outputs.run_id }}'))
        }
        It 'gives the run the title the window script reads' {
            $line = [regex]::Match($Yaml, '(?m)^run-name: "(.*)"$').Groups[1].Value
            $title = $line.Replace('${{ inputs.target_environment }}', 'production') -replace '\$\{\{ inputs\.artifact_sha \|\|.*\}\}', $Built
            $title | Should -Match $PromoteTitlePattern
        }
        It 'accepts the master build of the named commit, given by run id or found by commit' {
            foreach ($name in 'good, by run id', 'good, by commit', 'good, newest commit') { $Checked[$name].Code | Should -Be 0 -Because $name }
            $Checked['good, by run id'].Output | Should -Be 'run_id=42'
            $Checked['good, by commit'].Output | Should -Be 'run_id=43'
        }
        It 'fails for <_>' -ForEach 'no artifact_sha', 'a build of another commit', 'a build of a branch', 'a pull request run', 'another workflow',
        'a commit without a build', 'a commit that is not part of the branch master', 'a commit that is ahead of master', 'an error from GitHub about the branch' {
            $Checked[$_].Code | Should -Be 1
            $Checked[$_].Output | Should -BeNullOrEmpty
        }
    }

    # Needs the workflow files: skipped where the checkout leaves .github out.
    Context 'Inputs of the deploy workflows' -Skip:(-not (Test-Path (Join-Path $PSScriptRoot '../../.github/workflows/deploy-promote.yml'))) {
        BeforeAll {
            $script:Workflows = @(Get-ChildItem (Join-Path $PSScriptRoot '../../.github/workflows') -Filter 'deploy-*.yml')
            # The lines of run: blocks that hold an expression reading an input.
            function Find-InputInRun([string]$Text) {
                $runIndent = -1
                foreach ($line in $Text -split "`r?`n") {
                    if ($line -match '^(\s*(?:- )?)run:(.*)$') { $runIndent = $Matches[1].Length; $body = $Matches[2] }
                    elseif ($runIndent -ge 0 -and ($line -match '^\s*$' -or $line -match "^\s{$($runIndent + 1)}")) { $body = $line }
                    else { $runIndent = -1; continue }
                    if ($body -match '\$\{\{((?!\}\}).)*\binputs\b') { $body.Trim() }
                }
            }
            $script:Promote = (Get-Content -Raw -LiteralPath ($Workflows | Where-Object Name -EQ 'deploy-promote.yml').FullName) -replace "`r`n", "`n"
            $step = [regex]::Match($Promote, '(?s)      - name: Determine promotion path\n.*?        run: \|\n(.*?)\n\n  # =').Groups[1].Value
            $script:Planned = Invoke-Step $step '' ([ordered]@{
                    'production'            = @{ TARGET = 'production'; ARTIFACT_RUN = ''; EVENT_NAME = 'workflow_dispatch' }
                    'dev'                   = @{ TARGET = 'dev'; ARTIFACT_RUN = '42'; EVENT_NAME = 'workflow_dispatch' }
                    'a run id that is a word' = @{ TARGET = 'dev'; ARTIFACT_RUN = 'latest'; EVENT_NAME = 'workflow_dispatch' }
                    'a run id of two lines' = @{ TARGET = 'dev'; ARTIFACT_RUN = "42`n43"; EVENT_NAME = 'workflow_dispatch' }
                    'an unknown target'     = @{ TARGET = 'prod'; ARTIFACT_RUN = '42'; EVENT_NAME = 'workflow_dispatch' }
                })
        }
        It 'reach no run: block as an expression, in any deploy workflow' {
            $Workflows.Count | Should -BeGreaterThan 5
            foreach ($file in $Workflows) { @(Find-InputInRun (Get-Content -Raw -LiteralPath $file.FullName)) | Should -BeNullOrEmpty -Because "$($file.Name) passes inputs through env:" }
        }
        It 'the check above fires on <Text>' -ForEach @(
            @{ Text = "      - run: echo `${{ inputs.x }}" }
            @{ Text = "      - name: a`n        run: |`n          one`n`n          echo `${{ github.event.inputs.x || 'y' }}" }
            @{ Text = "      - name: a`n        run: |`n          echo `${{ toJSON(inputs) }}" }
        ) { @(Find-InputInRun $Text).Count | Should -Be 1 }
        It 'the check above does not fire on env:, with: and other expressions' {
            $text = "        env:`n          X: `${{ inputs.x }}`n        run: |`n          echo `"`$X`" `${{ env.Y }} inputs.x`n        with:`n          x: `${{ inputs.x }}"
            @(Find-InputInRun $text) | Should -BeNullOrEmpty
        }
        It 'deploy-promote.yml puts no output of the plan job into a script either' {
            # Same check: the outputs are derived from the inputs.
            @(Find-InputInRun ($Promote -replace 'needs\.plan\.outputs', 'inputs')) | Should -BeNullOrEmpty
        }
        It 'deploy-promote.yml plans exactly the target' {
            $Planned['production'].Code | Should -Be 0
            $Planned['production'].Output | Should -Be 'artifact_run_id=', 'deploy_dev=false', 'deploy_staging=false', 'deploy_prod=true', 'promotion_path=production'
            $Planned['dev'].Output | Should -Be 'artifact_run_id=42', 'deploy_dev=true', 'deploy_staging=false', 'deploy_prod=false', 'promotion_path=dev'
        }
        It 'deploy-promote.yml plans nothing for <_>' -ForEach 'a run id that is a word', 'a run id of two lines', 'an unknown target' {
            $Planned[$_].Code | Should -Be 1
            @($Planned[$_].Output | Where-Object { $_ -match '^deploy_' }) | Should -BeNullOrEmpty
        }
        It 'deploy-promote.yml: the job <Job> also reads the target itself' -ForEach @(
            @{ Job = 'deploy-dev'; Flag = 'deploy_dev'; Target = 'dev' }
            @{ Job = 'deploy-staging'; Flag = 'deploy_staging'; Target = 'staging' }
            @{ Job = 'deploy-prod'; Flag = 'deploy_prod'; Target = 'production' }
        ) {
            [regex]::Match($Promote, "(?s)\n  ${Job}:\n.*?\n    if: ([^\n]*)\n").Groups[1].Value |
                Should -BeExactly "needs.plan.outputs.$Flag == 'true' && inputs.target_environment == '$Target'"
        }
    }

    Context 'A leftover window' {
        BeforeEach { Add-Leftover }
        It '-CloseOnly removes it, grants nothing and needs no log or confirmation' {
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0; LogPath = '' }) | Should -Be 0
            $Assignments.Count | Should -Be 0
            $GrantedAt | Should -BeNullOrEmpty
            $Prompts | Should -Be 0
        }
        It '-CloseOnly still works when the identity has gained a client secret' {
            $script:Passwords = @(@{ keyId = 'x' })
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0 }) | Should -Be 0
            $Assignments.Count | Should -Be 0
        }
        It '-CloseOnly exits 3 when it cannot confirm the removal' {
            $script:DeleteFailures = 100
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0 }) | Should -Be 3
        }
        It '-CloseOnly exits 3 and names az login when Azure or the identity cannot be read' {
            $script:ListFailures = 100
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0 }) | Should -Be 3
            ($Screen -join "`n") | Should -Match 'First run: az login'
        }
        It 'a new window removes an old one, after the confirmation' {
            $script:Typed = 'no'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $Assignments.Count | Should -Be 1 -Because 'nothing was confirmed'
            $script:Typed = $Sha.Substring(0, 7)
            $script:CancelAt = $T0.AddMinutes(3)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $Assignments.Count | Should -Be 0
            $GrantedAt | Should -BeNullOrEmpty
        }
    }

    Context 'Another window is open for the same identity' {
        It 'refuses, changes nothing, asks nothing and points to -CloseOnly when the role is <Name>' -ForEach @(
            @{ Name = 'one minute old'; Minutes = 1 }
            @{ Name = 'as old as the longest window'; Minutes = 120 }
        ) {
            Add-Leftover -CreatedOn $T0.AddMinutes(-$Minutes)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $Assignments.Count | Should -Be 1
            $GrantedAt | Should -BeNullOrEmpty
            $Prompts | Should -Be 0
            ($Screen -join "`n") | Should -Match '(?s)Another window may be open.*-CloseOnly'
        }
        It 'refuses when the age of the role cannot be read' {
            Add-Leftover
            foreach ($a in $Assignments.Values) { $a.Remove('createdOn') }
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $Assignments.Count | Should -Be 1
        }
        It 'grants nothing, and leaves the other role, when that window opened during the wait' {
            $script:OtherWindowAt = $T0.AddMinutes(2)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $GrantedAt | Should -BeNullOrEmpty
            $Assignments.Count | Should -Be 1
        }
        It '-CloseOnly removes a recent role too' {
            Add-Leftover -CreatedOn $T0
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0 }) | Should -Be 0
            $Assignments.Count | Should -Be 0
        }
    }

    Context 'Refused before anything is granted' {
        AfterEach { $GrantedAt | Should -BeNullOrEmpty }

        It 'refuses: <Name>' -ForEach @(
            @{ Name = '-DelayMinutes 0 on a production scope'; Change = @{ DelayMinutes = 0 }; Match = '-DelayMinutes must be at least 5' }
            @{ Name = '-DelayMinutes 4 on a production scope'; Change = @{ DelayMinutes = 4 }; Match = '-DelayMinutes must be at least 5' }
            @{ Name = '-MaxMinutes 121'; Change = @{ MaxMinutes = 121 }; Match = '-MaxMinutes must be between 1 and 120' }
            @{ Name = '-MaxMinutes 0'; Change = @{ MaxMinutes = 0 }; Match = '-MaxMinutes must be between 1 and 120' }
            @{ Name = 'a subscription scope'; Change = @{ Scope = @('/subscriptions/11111111-1111-1111-1111-111111111111') }; Match = 'subscription or management group is refused' }
            @{ Name = 'a management group scope'; Change = @{ Scope = @('/providers/Microsoft.Management/managementGroups/x') }; Match = 'subscription or management group is refused' }
            @{ Name = 'no scope'; Change = @{ Scope = @() }; Match = '-Scope is required' }
            @{ Name = 'the Key Vault role on a whole resource group'; Change = @{ Role = 'Key Vault Secrets User' }; Match = 'granted on one secret only' }
            @{ Name = 'neither a run nor a commit'; Change = @{ RunId = 0 }; Match = 'Pass either -RunId' }
            @{ Name = 'a run and a commit'; Change = @{ Workflow = 'x.yml'; Commit = 'abcdef0123456789abcdef0123456789abcdef01' }; Match = 'Pass either -RunId' }
            @{ Name = 'a short commit'; Change = @{ RunId = 0; Workflow = 'x.yml'; Commit = 'abcdef0' }; Match = 'full 40-character SHA' }
            @{ Name = 'no log path'; Change = @{ LogPath = '' }; Match = '-LogPath is required' }
        ) {
            Invoke-ProdDeployWindow -Options (New-Options $Change) | Should -Be 1
            ($Screen -join "`n") | Should -Match ([regex]::Escape($Match))
            $AzCalls.Count | Should -Be 0
        }
        It 'refuses without an interactive console' {
            $script:Interactive = $false
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $AzCalls.Count | Should -Be 0
        }
        It 'refuses in a Claude Code session without -AllowAgent, before any az call, also for -CloseOnly' {
            $env:CLAUDECODE = '1'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0 }) | Should -Be 1
            $AzCalls.Count | Should -Be 0
        }
        It 'refuses when the typed confirmation is wrong' {
            $script:Typed = 'yes'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $Prompts | Should -Be 1
        }
        It 'refuses an identity with a stored credential: <Name>' -ForEach @(
            @{ Name = 'client secret on the app registration'; List = 'Passwords'; Holder = 'app registration' }
            @{ Name = 'certificate on the app registration'; List = 'Certificates'; Holder = 'app registration' }
            @{ Name = 'client secret on the service principal'; List = 'SpPasswords'; Holder = 'service principal' }
            @{ Name = 'certificate on the service principal'; List = 'SpCertificates'; Holder = 'service principal' }
        ) {
            Set-Variable -Name $List -Scope Script -Value @(@{ keyId = 'x' })
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            ($Screen -join "`n") | Should -Match "The $Holder of 'deploy-identity' has 1 client secret.*A deploy identity has none"
        }
        It 'refuses an identity that trusts the right subject from another issuer' {
            $script:Issuer = 'https://token.actions.githubusercontent.com.example.invalid'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            ($Screen -join "`n") | Should -Match 'is not the deploy identity'
        }
        It 'refuses a run whose commit changed during the wait' {
            $script:HeadChangesAt = $T0.AddMinutes(2)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            ($Screen -join "`n") | Should -Match 'is no longer on commit'
        }
        It 'refuses an identity that trusts another subject, and removes nothing from it' {
            Add-Leftover
            $script:Subjects = @('repo:spaarke-dev/spaarke:environment:production', 'repo:spaarke-dev/spaarke:ref:refs/heads/master')
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            Invoke-ProdDeployWindow -Options (New-Options @{ CloseOnly = $true; RunId = 0 }) | Should -Be 3 -Because 'the role is still there'
            $Assignments.Count | Should -Be 1
        }
        It 'refuses a commit that is not on master' {
            $script:CompareStatus = 'diverged'
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
        }
        It 'refuses a run that is already completed, or completes during the wait' {
            $script:RunCompletesAt = $T0
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            $script:RunCompletesAt = $T0.AddMinutes(2)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
        }
        It 'reports the Azure authorization error for a caller who cannot create role assignments' {
            $script:DenyCreate = @($ProdScope)
            Invoke-ProdDeployWindow -Options (New-Options) | Should -Be 1
            ($Screen -join "`n") | Should -Match 'AuthorizationFailed'
            $Assignments.Count | Should -Be 0
            $Now | Should -Be $T0.AddMinutes(5) -Because 'a refusal by Azure leaves nothing to wait for'
        }
        It 'changes nothing with -WhatIf, a leftover included' {
            Add-Leftover
            Invoke-ProdDeployWindow -Options (New-Options) -WhatIf | Should -Be 0
            $Assignments.Count | Should -Be 1
            $Prompts | Should -Be 0
            $Now | Should -Be $T0
        }
    }

    Context 'Allowed variations' {
        It 'opens at once on the proof scope with -DelayMinutes 0' {
            $script:Subjects = @('repo:spaarke-dev/spaarke:environment:prod-window-proof')
            Invoke-ProdDeployWindow -Options (New-Options @{ GitHubEnvironment = 'prod-window-proof'; Scope = @($ProofScope); DelayMinutes = 0 }) | Should -Be 0
            $GrantedAt | Should -Be $T0
        }
        It 'treats a proof scope as production under another environment, and another scope as production under the proof environment' {
            Test-ProductionScope $ProofScope 'production' | Should -BeTrue
            Test-ProductionScope $ProdScope 'prod-window-proof' | Should -BeTrue
            Test-ProductionScope "$ProofScope/providers/Microsoft.Web/sites/x" 'prod-window-proof' | Should -BeFalse
            Test-ProductionScope "/subscriptions/$Sub/resourceGroups/rg-spaarke-window-proofread-prod" 'prod-window-proof' | Should -BeTrue
        }
        It 'accepts the Key Vault role on one secret' {
            $script:Subjects = @('repo:spaarke-dev/spaarke:environment:external-spa-prod')
            $secret = "$ProdScope/providers/Microsoft.KeyVault/vaults/some-kv/secrets/some-token"
            Invoke-ProdDeployWindow -Options (New-Options @{ GitHubEnvironment = 'external-spa-prod'; Role = 'Key Vault Secrets User'; Scope = @($secret) }) | Should -Be 0
            $GrantedAt | Should -Not -BeNullOrEmpty
        }
        It 'runs in a Claude Code session with -AllowAgent, after the full wait, without a prompt' {
            $env:CLAUDECODE = '1'
            $script:Interactive = $false
            Invoke-ProdDeployWindow -Options (New-Options @{ AllowAgent = $true }) | Should -Be 0
            $GrantedAt | Should -Be $T0.AddMinutes(5)
            $Prompts | Should -Be 0
        }
    }

    Context 'In a console of its own' {
        BeforeAll {
            # Ends the test. The CI job only looks at failures, so what is a skip on a developer's machine fails there.
            function Stop-Test([string]$Because) {
                if ($env:GITHUB_ACTIONS -eq 'true') { throw "This test may not be skipped on GitHub Actions: $Because" }
                Set-ItResult -Skipped -Because $Because
            }
            # The stand-ins are real processes: az.cmd has the batch structure of the installed one, because it is cmd.exe
            # that changes the console and asks 'Terminate batch job'.
            $script:Python = if ($IsWindows) { Get-Command python -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source }
            $script:NoConsole = if (-not $IsWindows) { 'it needs a Windows console' } elseif (-not $Python) { 'it needs python on PATH' }
            $script:Stand = Join-Path $TestDrive 'stand-in'
            New-Item -ItemType Directory -Path $Stand | Out-Null
            foreach ($tool in 'az', 'gh') {
                Set-Content -LiteralPath (Join-Path $Stand "$tool.cmd") -Value "@IF EXIST `"$Python`" (`r`n  SET AZ_INSTALLER=MSI`r`n  `"$Python`" -I `"%~dp0tool.py`" $tool %*`r`n) ELSE (`r`n  echo Failed to load python executable.`r`n  exit /b 1`r`n)"
            }
            Set-Content -LiteralPath (Join-Path $Stand 'tool.py') -Value @'
import datetime, glob, json, os, sys, time
state, args = os.environ['STANDIN_STATE'], sys.argv[1:]
line = ' '.join(args)
def note(what):
    with open(os.path.join(state, 'calls.log'), 'a') as f: f.write(what + ' ' + line + '\n')
def role(name): return os.path.join(state, 'role-' + name + '.json')
note('start')
if line.startswith(('az role assignment delete', 'az role assignment list')) and os.path.exists(os.path.join(state, 'granted')): time.sleep(1.2)
out = None
if line.startswith('az ad app show'): out = {'displayName': 'deploy-identity', 'passwordCredentials': [], 'keyCredentials': []}
elif line.startswith('az ad app federated-credential'): out = [{'subject': 'repo:spaarke-dev/spaarke:environment:prod-window-proof', 'issuer': 'https://token.actions.githubusercontent.com'}]
elif line.startswith('az ad sp show'): out = {'id': '33333333-3333-3333-3333-333333333333', 'passwordCredentials': [], 'keyCredentials': []}
elif line.startswith('az role assignment list'): out = [json.load(open(f)) for f in glob.glob(role('*'))]
elif line.startswith('az role assignment create'):
    name, scope = args[args.index('--name') + 1], args[args.index('--scope') + 1]
    assert args[args.index('--role') + 1] == 'Website Contributor'
    with open(role(name), 'w') as f: json.dump({'id': scope + '/providers/Microsoft.Authorization/roleAssignments/' + name, 'scope': scope}, f)
    open(os.path.join(state, 'granted'), 'w').close()
elif line.startswith('az role assignment delete'):
    f = role(args[args.index('--ids') + 1].split('/')[-1])
    if os.path.exists(f): os.remove(f)
elif '/commits/' in line: out = {'commit': {'message': 'm', 'author': {'name': 'n', 'date': '2026-12-23T10:00:00Z'}}}
elif '/runs?' in line: out = {'workflow_runs': []}
elif line == 'az hang': time.sleep(60)
elif line == 'az fail':
    print('half an answer')
    print('(Refused) by the stand-in', file=sys.stderr)
    sys.exit(7)
else: sys.exit(9)
if out is not None: print(json.dumps(out))
note('end')
'@
            $native = @'
Add-Type -Namespace N -Name C -MemberDefinition @"
[DllImport("kernel32.dll")] public static extern bool AttachConsole(uint p);
[DllImport("kernel32.dll")] public static extern bool FreeConsole();
[DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(System.IntPtr h, bool add);
[DllImport("kernel32.dll")] public static extern bool GenerateConsoleCtrlEvent(uint e, uint group);
[StructLayout(LayoutKind.Explicit, Size = 20)] public struct KeyInput {
    [FieldOffset(0)] public ushort Type; [FieldOffset(4)] public int Down; [FieldOffset(8)] public ushort Repeat;
    [FieldOffset(10)] public ushort Key; [FieldOffset(12)] public ushort Scan; [FieldOffset(14)] public ushort Char; [FieldOffset(16)] public uint Modifiers;
}
[DllImport("kernel32.dll")] public static extern bool WriteConsoleInput(System.IntPtr h, KeyInput[] keys, uint n, out uint written);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern System.IntPtr CreateFile(string n, uint a, uint s, System.IntPtr x, uint c, uint f, System.IntPtr t);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool WriteConsole(System.IntPtr h, string t, uint n, out uint w, System.IntPtr r);
public static bool PressPause() {
    var key = new KeyInput { Type = 1, Down = 1, Repeat = 1, Key = 0x13, Scan = 0x45 }; uint w;
    return WriteConsoleInput(CreateFile("CONIN$", 0xC0000000, 3, System.IntPtr.Zero, 3, 0, System.IntPtr.Zero), new[] { key }, 1, out w);
}
public static bool OutputIsHeld() {
    var t = new System.Threading.Thread(() => { uint w; WriteConsole(CreateFile("CONOUT$", 0xC0000000, 3, System.IntPtr.Zero, 3, 0, System.IntPtr.Zero), "probe", 5, out w, System.IntPtr.Zero); });
    t.IsBackground = true; t.Start(); return !t.Join(1500);
}
"@
'@
            # The real script, with one constant shortened: the 30 seconds before the second look.
            $real = Get-Content -Raw -LiteralPath $ScriptPath
            $script:ShortScript = Join-Path $Stand 'Open-ProdDeployWindow.ps1'
            Set-Content -NoNewline -LiteralPath $ShortScript -Value ($real -replace '(?m)^\$script:SettleSeconds = 30(?=\r?$)', '$script:SettleSeconds = 4')
            if ((Get-Content -Raw -LiteralPath $ShortScript) -ceq $real) { throw 'SettleSeconds was not found in the script.' }
            # The owner's side: runs that script. A parent can have Ctrl+C switched off, and a child inherits that.
            Set-Content -LiteralPath (Join-Path $Stand 'window.ps1') -Value ($native + @'

[void][N.C]::SetConsoleCtrlHandler([IntPtr]::Zero, $false)
& $env:STANDIN_SCRIPT -GitHubEnvironment prod-window-proof -ClientId 22222222-2222-2222-2222-222222222222 -Scope /subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/rg-spaarke-window-proof -Workflow x.yml -Commit abcdef0123456789abcdef0123456789abcdef01 -DelayMinutes 0 -MaxMinutes 2 -AllowAgent -LogPath "$env:STANDIN_STATE/log.md"
exit $LASTEXITCODE
'@)
            # The keyboard's side: joins that console and signals Ctrl+C at the moments named in the call log.
            Set-Content -LiteralPath (Join-Path $Stand 'keys.ps1') -Value ($native + @'

$log = "$env:STANDIN_STATE/calls.log"; $told = "$env:STANDIN_STATE/keys.log"
[void][N.C]::FreeConsole(); $joined = [N.C]::AttachConsole([int]$args[0]); [void][N.C]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)
"joined $joined" | Add-Content $told
function Wait-Call([string]$Pattern) {
    $end = [DateTime]::UtcNow.AddSeconds(45)
    while ([DateTime]::UtcNow -lt $end) {
        if ((Test-Path $log) -and (Get-Content -Raw $log) -match "(?sm)$Pattern") { return $true }
        Start-Sleep -Milliseconds 50
    }
    return $false
}
function Send-CtrlC([string]$When, [int]$Times) {
    foreach ($i in 1..$Times) { "$When $([N.C]::GenerateConsoleCtrlEvent(0, 0))" | Add-Content $told; Start-Sleep -Milliseconds 200 }
}
$open = Wait-Call '^end gh .*/runs\?'
if ($args[1] -eq 'pause') {
    # The Pause key holds back what is written to the console the way a text selection does, and needs no window.
    [void][N.C]::PressPause()
    Start-Sleep -Milliseconds 500
    "held $([N.C]::OutputIsHeld())" | Add-Content $told
    Send-CtrlC 'hold' 1
}
else {
    if ($open) { Send-CtrlC 'hold' 2 }
    if (Wait-Call '^start az role assignment delete') { Send-CtrlC 'delete' 3 }
    if (Wait-Call '^start az role assignment delete.*^start az role assignment list') { Send-CtrlC 'list' 3 }
    if (Wait-Call '^start az role assignment delete(.*?^end az role assignment list){2}') { Send-CtrlC 'wait' 3 }
}
'@)
            function Start-ConsoleWindow([string]$Name, [string]$Keys) {
                $state = Join-Path $TestDrive "state-$Name"
                New-Item -ItemType Directory -Path $state | Out-Null
                $saved = $env:PATH
                try {
                    $env:PATH = "$Stand;$saved"; $env:STANDIN_STATE = $state; $env:STANDIN_SCRIPT = $ShortScript
                    $pwsh = (Get-Process -Id $PID).Path
                    $window = Start-Process $pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-File', "`"$Stand\window.ps1`""
                    [void]$window.Handle   # without it the exit code is lost
                    $sender = Start-Process $pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-File', "`"$Stand\keys.ps1`"", $window.Id, $Keys
                }
                finally { $env:PATH = $saved; Remove-Item Env:STANDIN_STATE, Env:STANDIN_SCRIPT -ErrorAction SilentlyContinue }
                [pscustomobject]@{ State = $state; Window = $window; Sender = $sender }
            }
            function Read-State($Run, [string]$File) { "$(Get-Content -Raw -LiteralPath (Join-Path $Run.State $File) -ErrorAction SilentlyContinue)" }
            # Both at once, to save time.
            if (-not $NoConsole) { $script:Pressed = Start-ConsoleWindow 'pressed' 'press'; $script:Held = Start-ConsoleWindow 'held' 'pause' }
        }
        AfterAll {
            foreach ($run in $Pressed, $Held) {
                foreach ($p in $run.Window, $run.Sender) { if ($p -and -not $p.HasExited) { $p.Kill($true); $p.WaitForExit() } }
            }
        }

        It 'removes the role to the end when Ctrl+C is pressed in the hold, the delete, the read-back and the wait for the second look' {
            if ($NoConsole) { Stop-Test $NoConsole }
            $ended = $Pressed.Window.WaitForExit(90000)
            [void]$Pressed.Sender.WaitForExit(5000)
            $keys = Read-State $Pressed 'keys.log'
            if ($keys -match 'joined False') { Stop-Test 'this machine gives no console to signal Ctrl+C in' }
            foreach ($moment in 'hold', 'delete', 'list', 'wait') { $keys | Should -Match "(?m)^$moment True" -Because "Ctrl+C was pressed during: $moment" }
            $ended | Should -BeTrue -Because 'nothing may hang'
            Test-Path (Join-Path $Pressed.State 'granted') | Should -BeTrue
            @(Get-ChildItem $Pressed.State -Filter 'role-*').Count | Should -Be 0
            [regex]::Matches((Read-State $Pressed 'calls.log'), '(?m)^end az role assignment delete').Count | Should -Be 3 -Because 'the grant was seconds old, and Ctrl+C does not cut the second look short'
            $Pressed.Window.ExitCode | Should -Be 2
            Read-State $Pressed 'log.md' | Should -Match 'result: cancelled; role removed'
        }
        It 'removes the role while the console holds back all output, as it does during a text selection' {
            if ($NoConsole) { Stop-Test $NoConsole }
            [void]$Held.Sender.WaitForExit(60000)
            if ((Read-State $Held 'keys.log') -notmatch 'held True') { Stop-Test 'the output of a console cannot be held back on this machine' }
            $end = [DateTime]::UtcNow.AddSeconds(45)
            while (-not (Read-State $Held 'log.md') -and [DateTime]::UtcNow -lt $end) { [System.Threading.Thread]::Sleep(200) }
            $Held.Window.HasExited | Should -BeFalse -Because 'its last lines still wait for the console'
            Test-Path (Join-Path $Held.State 'granted') | Should -BeTrue
            @(Get-ChildItem $Held.State -Filter 'role-*').Count | Should -Be 0
            Read-State $Held 'log.md' | Should -Match 'result: cancelled; role removed'
        }
        It 'ends a call that hangs, with everything it started, and reports it as failed' {
            if ($NoConsole) { Stop-Test $NoConsole }
            $savedPath, $savedLimit = $env:PATH, $ToolTimeoutSeconds
            try {
                $env:PATH = "$Stand;$savedPath"; $env:STANDIN_STATE = $TestDrive
                $script:ToolTimeoutSeconds = 2
                $clock = [System.Diagnostics.Stopwatch]::StartNew()
                $r = & $RealInvokeTool 'az' @('hang')
                $clock.Elapsed.TotalSeconds | Should -BeLessThan 15
                $r.Code | Should -Be -1
                $r.Err | Should -Match 'did not answer within 2 seconds'
                Get-Content -Raw (Join-Path $TestDrive 'calls.log') | Should -Match 'start az hang'
                @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object CommandLine -Match ([regex]::Escape($Stand)) | Where-Object CommandLine -Match 'az\W+hang').Count | Should -Be 0
            }
            finally { $env:PATH = $savedPath; $script:ToolTimeoutSeconds = $savedLimit; Remove-Item Env:STANDIN_STATE }
        }
        It 'passes on the exit code, the output and the error text of a call' {
            if ($NoConsole) { Stop-Test $NoConsole }
            $savedPath = $env:PATH
            try {
                $env:PATH = "$Stand;$savedPath"; $env:STANDIN_STATE = $TestDrive
                $r = & $RealInvokeTool 'az' @('fail')
                $r.Code | Should -Be 7
                $r.Err | Should -Be '(Refused) by the stand-in'
                $r.Out | Should -Be 'half an answer'
                (& $RealInvokeTool 'az' @('ad', 'sp', 'show')).Code | Should -Be 0
            }
            finally { $env:PATH = $savedPath; Remove-Item Env:STANDIN_STATE }
        }
        It 'refuses an argument that a batch file would read differently' {
            if ($NoConsole) { Stop-Test $NoConsole }
            $savedPath = $env:PATH
            try {
                $env:PATH = "$Stand;$savedPath"
                { & $RealInvokeTool 'az' @('x', 'a"b') } | Should -Throw '*cannot be passed on safely*'
                { & $RealInvokeTool 'az' @('x', '%PATH%') } | Should -Throw '*cannot be passed on safely*'
            }
            finally { $env:PATH = $savedPath }
        }
    }

    Context 'The script as a process' {
        It 'exits non-zero in a Claude Code session and never starts az' {
            # A stand-in az that leaves a trace, first on PATH.
            $bin = Join-Path $TestDrive 'bin'
            New-Item -ItemType Directory -Path $bin | Out-Null
            $trace = Join-Path $TestDrive 'az-was-called.txt'
            if ($IsWindows) { Set-Content -LiteralPath (Join-Path $bin 'az.cmd') -Value "@echo called> `"$trace`"" }
            else {
                Set-Content -LiteralPath (Join-Path $bin 'az') -Value "#!/bin/sh`necho called > '$trace'"
                & chmod +x (Join-Path $bin 'az')
            }
            $savedPath = $env:PATH
            try {
                $env:PATH = "$bin$([IO.Path]::PathSeparator)$savedPath"
                $env:CLAUDECODE = '1'
                $pwsh = (Get-Process -Id $PID).Path
                $out = & $pwsh -NoProfile -File $ScriptPath -GitHubEnvironment production -ClientId $AppId -Scope $ProdScope -RunId 1 -LogPath $Log 2>&1
                $LASTEXITCODE | Should -Be 1
                ($out -join "`n") | Should -Match 'Claude Code session'
                Test-Path -LiteralPath $trace | Should -BeFalse
            }
            finally { $env:PATH = $savedPath }
        }
    }
}
