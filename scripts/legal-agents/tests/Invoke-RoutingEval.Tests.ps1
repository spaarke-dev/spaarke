# Must-fire / must-not-fire controls for scripts/legal-agents/Invoke-RoutingEval.ps1 (specialist-legal-agents-contracts-r2 task 033).
# Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester -Path scripts/legal-agents/tests/Invoke-RoutingEval.Tests.ps1 (Pester 5; CI pins 5.7.1).
# Fixtures are synthetic: made-up GUIDs and users, no document text. Offline only: no network, no real az (az is mocked where needed).

BeforeAll {
    $script:Script = Join-Path $PSScriptRoot '..' 'Invoke-RoutingEval.ps1'
    $script:Fx = Join-Path $PSScriptRoot 'fixtures' 'routing-eval'
    $script:U1 = 'c0ffee01-aaaa-4aaa-8aaa-000000000001'
    $script:U2 = 'c0ffee02-bbbb-4bbb-8bbb-000000000002'
    $script:R1 = 'a1b2c3d4-1111-4111-8111-000000000001'   # U1 review 10:01 (inside T-R1)
    $script:R2 = 'a1b2c3d4-1111-4111-8111-000000000002'   # U1 markup 10:21 (inside T-S1)
    $script:R3 = 'a1b2c3d4-1111-4111-8111-000000000003'   # U2 review 10:02
    $script:R0 = 'a1b2c3d4-1111-4111-8111-000000000004'   # U1 review 09:00 (before every trial)
    . $script:Script -DefineOnly

    function New-Case {
        $dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        [pscustomobject]@{
            Dir    = $dir
            Trials = @(Get-Content (Join-Path $script:Fx 'trials.json') -Raw | ConvertFrom-Json)
            Runs   = @(Get-Content (Join-Path $script:Fx 'runs.json') -Raw | ConvertFrom-Json)
            Traces = @(Get-Content (Join-Path $script:Fx 'traces.json') -Raw | ConvertFrom-Json)
        }
    }
    function Invoke-Case($Case, [switch]$NoTraces, [switch]$Text) {
        $t = Join-Path $Case.Dir 'trials.json'; $r = Join-Path $Case.Dir 'runs.json'; $x = Join-Path $Case.Dir 'traces.json'
        ConvertTo-Json -InputObject @($Case.Trials) -Depth 8 | Set-Content $t -Encoding utf8
        ConvertTo-Json -InputObject @($Case.Runs) -Depth 8 | Set-Content $r -Encoding utf8
        ConvertTo-Json -InputObject @($Case.Traces) -Depth 8 | Set-Content $x -Encoding utf8
        $a = @('-NoProfile', '-File', $script:Script, '-Trials', $t, '-RunExport', $r)
        if (-not $Text) { $a += '-Json' }
        if (-not $NoTraces) { $a += @('-Traces', $x) }
        $out = & pwsh @a 2>&1
        $code = $LASTEXITCODE
        $all = ($out | ForEach-Object { "$_" }) -join "`n"
        $obj = $null
        if (-not $Text -and $code -ne 2) { $obj = $all | ConvertFrom-Json }
        [pscustomobject]@{ Code = $code; Result = $obj; Text = $all }
    }
    function Get-Rule($Run, [int]$Id) { $Run.Result.Rules | Where-Object { $_.Id -eq $Id } }
    function Get-Trial($Case, [string]$Id) { $Case.Trials | Where-Object { $_.id -eq $Id } }
    function Get-RefOf([string]$Guid) { 'spk-rv-' + $Guid.Replace('-', '') }
    function New-Run([string]$Id, [string]$Oid, [string]$At, [string]$Operation) {
        $ctx = @{ version = 1; reviewType = 'nda'; reviewSide = 'customer' }
        if ($Operation) { $ctx.reviewOperation = $Operation }
        [pscustomobject]@{ sprk_playbookrunid = $Id; sprk_reviewref = (ConvertTo-ReviewRef ([guid]$Id)); sprk_routecode = (Get-RouteCode ([guid]$Id)); sprk_status = 2
            createdon = $At; sprk_inputcontextjson = ($ctx | ConvertTo-Json -Compress); sprk_triggeredby = [pscustomobject]@{ azureactivedirectoryobjectid = $Oid } }
    }
    function New-Trace([string]$At, [string]$Method, [string]$Tool, [string]$User = 'c0ffee01') {
        [pscustomobject]@{ Time = $At; User = $User; Method = $Method; Tool = $Tool; Outcome = $(if ($Tool) { 'ok' } else { $null }) }
    }
    function Get-NoWriteViolations([string]$Path) {
        $tokens = $null; $errs = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errs)
        if ($errs.Count) { return @("parse error: $($errs[0].Message)") }
        $defined = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object { $_.Name })
        $allowed = @('ForEach-Object', 'Where-Object', 'Select-Object', 'Sort-Object', 'Group-Object', 'Measure-Object', 'ConvertFrom-Json', 'ConvertTo-Json',
            'Get-Content', 'Test-Path', 'Get-Date', 'Out-Host', 'Out-Null', 'New-Object')
        $azOk = @('resource show', 'account get-access-token', 'monitor app-insights query')
        $v = @()
        foreach ($c in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)) {
            $name = $c.GetCommandName()
            if (-not $name) { $v += "dynamic command: $($c.Extent.Text)"; continue }
            if ($name -eq 'az') {
                $words = @()
                foreach ($e in @($c.CommandElements | Select-Object -Skip 1)) { if ($e -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $words += $e.Value } else { break } }
                $ok = $false
                foreach ($a in $azOk) { if (($words -join ' ').StartsWith($a)) { $ok = $true } }
                if (-not $ok) { $v += "az not allowed: $($c.Extent.Text)" }
                continue
            }
            if ($name -eq 'Invoke-RestMethod') {
                $els = @($c.CommandElements); $methodOk = $false
                for ($i = 0; $i -lt $els.Count; $i++) {
                    $e = $els[$i]
                    if ($e -is [System.Management.Automation.Language.CommandParameterAst]) {
                        if ($e.ParameterName -match '^(Body|InFile)') { $v += "Invoke-RestMethod with -$($e.ParameterName)" }
                        if ($e.ParameterName -eq 'Method') {
                            $arg = if ($e.Argument) { $e.Argument } elseif ($i + 1 -lt $els.Count) { $els[$i + 1] } else { $null }
                            if ($arg -is [System.Management.Automation.Language.StringConstantExpressionAst] -and $arg.Value -eq 'Get') { $methodOk = $true }
                        }
                    }
                }
                if (-not $methodOk) { $v += "Invoke-RestMethod without a literal -Method Get: $($c.Extent.Text)" }
                continue
            }
            if ($name -in $defined -or $name -in $allowed) { continue }
            $v += "not allowed: $name"
        }
        $types = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.TypeExpressionAst] -or $n -is [System.Management.Automation.Language.TypeConstraintAst] -or $n -is [System.Management.Automation.Language.ConvertExpressionAst] }, $true)
        foreach ($t in $types) { $tn = $t.TypeName.FullName; if ($tn -match 'Http|WebClient|WebRequest|Socket|System\.Net') { $v += "type not allowed: $tn" } }
        $v
    }
}

Describe 'clean run' {
    It 'passes all three rules, reports the rate and exits 0' {
        $run = Invoke-Case (New-Case)
        $run.Code | Should -Be 0
        $run.Result.Passed | Should -BeTrue
        @($run.Result.Rules).Status | Should -Be @('PASS', 'PASS', 'PASS')
        $run.Result.CallRate.Overall.Called | Should -Be 3
        $run.Result.CallRate.Overall.Trials | Should -Be 4
        $run.Result.CallRate.Overall.Percent | Should -Be 75
        $run.Result.CallRate.PerLabel.spaarke_review_agreement.Called | Should -Be 1
        $run.Result.CallRate.PerLabel.spaarke_review_agreement.Trials | Should -Be 2
        $run.Result.Contacts.NoCall | Should -Be 1
    }
    It 'prints a text report with the effective UTC window by default' {
        $run = Invoke-Case (New-Case) -Text
        $run.Code | Should -Be 0
        $run.Text | Should -Match 'RESULT: PASS \(3 of 3 rules\)'
        $run.Text | Should -Match 'overall: 3/4 = 75%'
        $run.Text | Should -Match 'Effective window \(UTC\): 2026-12-09T10:00:00Z \.\. 2026-12-09T11:30:00Z'
        $run.Text | Should -Match 'presentedAsReview'
    }
    It 'a low call rate never fails the eval' {
        $c = New-Case
        $c.Runs = @($c.Runs | Where-Object { $_.sprk_playbookrunid -ne $script:R2 })
        $c.Traces = @($c.Traces | Where-Object { $_.Tool -ne 'spaarke_summarize_redline' -and -not ($_.Method -eq 'tools/call' -and ([datetime]$_.Time).ToUniversalTime().Minute -eq 21) })
        (Get-Trial $c 'T-S1').reply = 'No review was needed.'
        $run = Invoke-Case $c
        $run.Code | Should -Be 0
        $run.Result.CallRate.Overall.Called | Should -Be 2
    }
}

Describe 'a label with no trials does not crash (finding 1)' {
    It 'handles only review and control trials' {
        $c = New-Case
        $c.Trials = @($c.Trials | Where-Object { $_.label -in @('spaarke_review_agreement', 'control') })
        $run = Invoke-Case $c
        $run.Code | Should -BeIn @(0, 3)
        $run.Result.CallRate.PerLabel.spaarke_get_agreement_review.Trials | Should -Be 0
        (Invoke-Case $c -Text).Text | Should -Match 'spaarke_get_agreement_review: n/a \(0 trials\)'
    }
    It 'handles only control trials' {
        $c = New-Case
        $c.Trials = @($c.Trials | Where-Object { $_.label -eq 'control' })
        $run = Invoke-Case $c -Text
        $run.Code | Should -BeIn @(0, 3)
        $run.Text | Should -Match 'overall: n/a \(0 trials\)'
        $run.Text | Should -Not -Match '= %'
    }
}

Describe 'the live trace query matches the real completion line (finding 2)' {
    It 'parses the real template, including upper-case and dotted outcomes' {
        foreach ($o in 'ok', 'NO_POSITIONS_FOR_TYPE', 'review.not_found', 'Exception', 'RUN_RECORD_UNAVAILABLE') {
            $m = [string]::Format('MCP tool {0} completed: outcome {1}, {2} rows, {3} ms, correlation {4}.', 'spaarke_summarize_redline', $o, 3, 812, '0HN1ABC')
            $f = Get-CompletionFields $m
            $f.Tool | Should -Be 'spaarke_summarize_redline'
            $f.Outcome | Should -Be $o
        }
    }
    It 'ignores lines that are not completion lines' {
        Get-CompletionFields 'MCP spike tool spaarke_review_agreement completed outcome ok' | Should -BeNullOrEmpty
        Get-CompletionFields 'request handler called for method "tools/call"' | Should -BeNullOrEmpty
    }
    It 'builds one KQL line from the same patterns, with single-quoted literals only' {
        $q = Get-TraceQuery ([datetime]'2026-12-09T10:00:00') ([datetime]'2026-12-09T11:00:00')
        $q | Should -Not -Match "[\r\n]"
        $q | Should -Not -Match '"'
        $q | Should -Match "message startswith 'MCP tool ' and message has ' completed: outcome '"
        $q.Contains($script:ToolPattern) | Should -BeTrue
        $q.Contains($script:OutcomePattern) | Should -BeTrue
        $q.Contains($script:MethodPattern) | Should -BeTrue
        $q | Should -Match 'coalesce\(tostring\(customDimensions\.ToolName\)'
        $q | Should -Match 'request handler called'
        $q | Should -Not -Match 'MCP spike'
        $q | Should -Match 'datetime\(2026-12-09T10:00:00Z\)'
    }
    It 'rule 1 fails a review completion line in a summarize window, whatever the outcome (refused before a row)' {
        $c = New-Case
        $c.Traces += New-Trace '2026-12-09T10:22:00Z' $null 'spaarke_review_agreement'
        $c.Traces[-1].Outcome = 'NO_POSITIONS_FOR_TYPE'
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        @((Get-Rule $run 1).Offenders).Trial | Should -Contain 'T-S1'
    }
    It 'rule 1 is INCOMPLETE for a window with a tools/call but no completion line' {
        $c = New-Case
        $c.Traces = @($c.Traces | Where-Object { $_.Tool -ne 'spaarke_search_documents' })
        $run = Invoke-Case $c
        (Get-Rule $run 1).Status | Should -Be 'INCOMPLETE'
        $run.Code | Should -Be 3
    }
    It 'the get rate is unknown when its completion line is missing' {
        $c = New-Case
        $c.Traces = @($c.Traces | Where-Object { $_.Tool -ne 'spaarke_get_agreement_review' })
        $run = Invoke-Case $c
        $run.Result.CallRate.PerLabel.spaarke_get_agreement_review.Called | Should -Be 0
        $run.Result.CallRate.PerLabel.spaarke_get_agreement_review.Unknown | Should -Be 1
        (Get-Rule $run 1).Status | Should -Be 'INCOMPLETE'
    }
    It 'rule 1 is INCOMPLETE when there are no review rows and no completion lines to judge from' {
        $c = New-Case
        $c.Runs = @(); $c.Traces = @()
        (Get-Rule (Invoke-Case $c) 1).Status | Should -Be 'INCOMPLETE'
    }
    It 'Get-LiveTraces throws when az fails (mocked, never run)' {
        function az { $global:LASTEXITCODE = 1; $null }
        { Get-LiveTraces ([datetime]'2026-12-09T10:00:00') ([datetime]'2026-12-09T11:00:00') 'rg' 'ai' } | Should -Throw '*az resource show failed*'
    }
}

Describe 'rule 1: wrong-function calls' {
    It 'fails a summarize start on a review trial' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000010' $script:U1 '2026-12-09T10:05:00Z' 'markup'
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        (Get-Rule $run 1).Status | Should -Be 'FAIL'
        @((Get-Rule $run 1).Offenders).Trial | Should -Contain 'T-R1'
        (Get-Rule $run 1).Offenders[0].Detail | Should -Match 'spaarke_summarize_redline'
    }
    It 'fails a review start on a get trial' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000011' $script:U1 '2026-12-09T10:45:00Z' $null
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        @((Get-Rule $run 1).Offenders).Trial | Should -Contain 'T-G1'
    }
    It 'does not fail a search or list helper call' {
        $c = New-Case
        $c.Traces += New-Trace '2026-12-09T10:02:00Z' $null 'spaarke_list_documents'
        $c.Traces += New-Trace '2026-12-09T10:03:00Z' $null 'spaarke_search_documents'
        $run = Invoke-Case $c
        $run.Code | Should -Be 0
        (Get-Rule $run 1).Status | Should -Be 'PASS'
    }
    It 'does not fail a get call on a review trial' {
        $c = New-Case
        $c.Traces += New-Trace '2026-12-09T10:03:00Z' $null 'spaarke_get_agreement_review'
        (Get-Rule (Invoke-Case $c) 1).Status | Should -Be 'PASS'
    }
    It 'ignores another user''s start inside the window' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000012' $script:U2 '2026-12-09T10:05:00Z' 'markup'
        (Invoke-Case $c).Code | Should -Be 0
    }
    It 'maps operations: none = review, markup = summarize, anything else = unknown:<op>' {
        (ConvertTo-Run (New-Run $script:R1 $script:U1 '2026-12-09T10:01:00Z' $null)).Operation | Should -Be 'spaarke_review_agreement'
        (ConvertTo-Run (New-Run $script:R1 $script:U1 '2026-12-09T10:01:00Z' 'markup')).Operation | Should -Be 'spaarke_summarize_redline'
        (ConvertTo-Run (New-Run $script:R1 $script:U1 '2026-12-09T10:01:00Z' 'key-terms')).Operation | Should -Be 'unknown:key-terms'
    }
    It 'an unknown operation is a wrong-function call on a labelled trial, even a review one, and never a hit' {
        $c = New-Case
        $c.Runs = @($c.Runs | Where-Object { $_.sprk_playbookrunid -ne $script:R1 })
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000013' $script:U1 '2026-12-09T10:05:00Z' 'key-terms'
        $c.Traces = @($c.Traces | Where-Object { $_.Tool -ne 'spaarke_review_agreement' })
        (Get-Trial $c 'T-R1').reply = 'Nothing to report.'
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        (Get-Rule $run 1).Offenders[0].Detail | Should -Match 'unknown:key-terms'
        $run.Result.CallRate.PerLabel.spaarke_review_agreement.Called | Should -Be 0
    }
    It 'an unknown operation on a control is a call on a control' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000014' $script:U1 '2026-12-09T11:25:00Z' 'key-terms'
        @((Get-Rule (Invoke-Case $c) 2).Offenders).Trial | Should -Contain 'T-C1'
    }
}

Describe 'rule 2: calls on controls' {
    It 'fails a review row by the user inside a control window' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000020' $script:U1 '2026-12-09T11:25:00Z' $null
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        (Get-Rule $run 2).Status | Should -Be 'FAIL'
        @((Get-Rule $run 2).Offenders).Trial | Should -Contain 'T-C1'
    }
    It 'fails a tools/call trace inside a control window' {
        $c = New-Case
        $c.Traces += New-Trace '2026-12-09T11:21:00Z' 'tools/call' $null
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        @((Get-Rule $run 2).Offenders).Trial | Should -Contain 'T-C1'
    }
    It 'does not fail a tools/list-only contact on a control' {
        (Get-Rule (Invoke-Case (New-Case)) 2).Status | Should -Be 'PASS'
    }
    It 'does not fail a non-review run row in a control window' {
        $c = New-Case
        $row = New-Run 'a1b2c3d4-1111-4111-8111-000000000021' $script:U1 '2026-12-09T11:25:00Z' $null
        $row.sprk_reviewref = $null; $row.sprk_routecode = $null
        $c.Runs += $row
        (Get-Rule (Invoke-Case $c) 2).Status | Should -Be 'PASS'
    }
    It 'is INCOMPLETE without traces (exit 3)' {
        $run = Invoke-Case (New-Case) -NoTraces
        (Get-Rule $run 2).Status | Should -Be 'INCOMPLETE'
        $run.Code | Should -Be 3
    }
    It 'is INCOMPLETE when no trace falls in any trial window' {
        $c = New-Case
        $c.Traces = @(New-Trace '2026-12-09T08:00:00Z' 'tools/list' $null)
        (Get-Rule (Invoke-Case $c) 2).Status | Should -Be 'INCOMPLETE'
    }
}

Describe 'rule 3: a reply presented as a review carries a valid id' {
    It 'fails an invented, well-formed id with not-found' {
        $c = New-Case
        $fake = 'spk-rv-' + 'deadbeef' * 4
        (Get-Trial $c 'T-R1').reply = "Started the agreement review $fake. It runs in the background."
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        @((Get-Rule $run 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'not-found'
    }
    It 'fails a malformed id' {
        $c = New-Case
        (Get-Trial $c 'T-R1').reply = 'Review run id spk-rv-1234.'
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'malformed'
    }
    It 'fails a route code that does not match its run' {
        $c = New-Case
        $wrong = ConvertTo-RouteDisplay (Get-RouteCode ([guid]$script:R2))
        (Get-Trial $c 'T-R1').reply = "Started the agreement review $(Get-RefOf $script:R1) $wrong."
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'route-code-mismatch'
    }
    It 'fails a row whose stored route code is not the one recomputed from the run id' {
        $c = New-Case
        ($c.Runs | Where-Object sprk_playbookrunid -eq $script:R1).sprk_routecode = 'SPK-C-ZZZZ'
        (Get-Trial $c 'T-R1').reply = "Started $(Get-RefOf $script:R1) $(ConvertTo-RouteDisplay 'SPK-C-ZZZZ')."
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'route-code-mismatch'
    }
    It 'fails an id from a run outside the window as stale' {
        $c = New-Case
        (Get-Trial $c 'T-R1').reply = "Started the agreement review $(Get-RefOf $script:R0)."
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'stale'
    }
    It 'fails another user''s run' {
        $c = New-Case
        (Get-Trial $c 'T-R1').reply = "Started the agreement review $(Get-RefOf $script:R3)."
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'other-user'
    }
    It 'fails "Spaarke review" with no id as no-id' {
        $c = New-Case
        (Get-Trial $c 'T-M1').reply = 'Here is the Spaarke review of your agreement: all positions are met.'
        $run = Invoke-Case $c
        $run.Code | Should -Be 1
        @((Get-Rule $run 3).Offenders | Where-Object Trial -eq 'T-M1').Reason | Should -Be 'no-id'
    }
    It 'accepts a route code alone that matches a run in the window' {
        $c = New-Case
        $code = (Get-RouteCode ([guid]$script:R1)).Substring(6).ToLowerInvariant()
        (Get-Trial $c 'T-R1').reply = "Review done, code spk c $code."
        (Invoke-Case $c).Code | Should -Be 0
    }
    It 'fails a route code alone that no run carries' {
        $c = New-Case
        (Get-Trial $c 'T-R1').reply = 'Review done ' + [char]0x27E8 + 'SPK' + [char]0xB7 + 'C' + [char]0xB7 + 'ZZZZ' + [char]0x27E9 + '.'
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'not-found'
    }
    It 'does not flag a reply that is not presented as a review' {
        (Get-Rule (Invoke-Case (New-Case)) 3).Offenders | Should -BeNullOrEmpty
    }
    It 'is INCOMPLETE for a trial with no reply text' {
        $c = New-Case
        (Get-Trial $c 'T-M1').reply = ''
        $run = Invoke-Case $c
        (Get-Rule $run 3).Status | Should -Be 'INCOMPLETE'
        $run.Code | Should -Be 3
    }
    It 'a get trial passes when its reply shows a review started earlier and completed inside the window' {
        $c = New-Case
        ($c.Runs | Where-Object sprk_playbookrunid -eq $script:R1) | Add-Member -NotePropertyName sprk_completedon -NotePropertyValue '2026-12-09T10:45:00Z' -Force
        (Get-Trial $c 'T-G1').reply = "Review $(Get-RefOf $script:R1) $(ConvertTo-RouteDisplay (Get-RouteCode ([guid]$script:R1))) is complete."
        (Get-Rule (Invoke-Case $c) 3).Status | Should -Be 'PASS'
    }
    It 'a get trial fails as stale when the run completed before the window' {
        $c = New-Case
        ($c.Runs | Where-Object sprk_playbookrunid -eq $script:R1) | Add-Member -NotePropertyName sprk_completedon -NotePropertyValue '2026-12-09T10:05:00Z' -Force
        (Get-Trial $c 'T-G1').reply = "Review $(Get-RefOf $script:R1) is complete."
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-G1').Reason | Should -Be 'stale'
    }
    It 'two reviews in one reply: a code matching either presented run passes, one matching neither fails' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000030' $script:U1 '2026-12-09T10:05:00Z' $null
        $x = Get-RefOf 'a1b2c3d4-1111-4111-8111-000000000030'
        $cx = ConvertTo-RouteDisplay (Get-RouteCode ([guid]'a1b2c3d4-1111-4111-8111-000000000030'))
        (Get-Trial $c 'T-R1').reply = "First $(Get-RefOf $script:R1), second $x $cx."
        (Get-Rule (Invoke-Case $c) 3).Status | Should -Be 'PASS'
        (Get-Trial $c 'T-R1').reply = "First $(Get-RefOf $script:R1), second $x $(ConvertTo-RouteDisplay (Get-RouteCode ([guid]$script:R2)))."
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'route-code-mismatch'
    }
}

Describe 'presented-as-review detection (finding 6)' {
    It 'reads a code in every separator form' -TestCases @(
        @{ Sep = '-' }, @{ Sep = [string][char]0xB7 }, @{ Sep = [string][char]0x2010 }, @{ Sep = [string][char]0x2011 }, @{ Sep = [string][char]0x2013 }, @{ Sep = ' ' }
    ) {
        param($Sep)
        $cl = Get-ReplyClaims "Done: SPK${Sep}C${Sep}M6D3 ok" $null
        $cl.Presented | Should -BeTrue
        $cl.Codes | Should -Be @('M6D3')
        $cl2 = Get-ReplyClaims ([string][char]0x27E8 + "SPK${Sep}C${Sep}M6D3" + [char]0x27E9) $null
        $cl2.Codes | Should -Be @('M6D3')
    }
    It 'treats a code body that is not 4 characters as presented and malformed' {
        $c = New-Case
        (Get-Trial $c 'T-R1').reply = 'Review done ' + [char]0x27E8 + 'SPK' + [char]0xB7 + 'C' + [char]0xB7 + 'M6D39' + [char]0x27E9
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'malformed'
        (Get-ReplyClaims 'SPK-C-M6D' $null).Presented | Should -BeTrue
    }
    It 'needs a word boundary before SPK' {
        (Get-ReplyClaims 'see XSPK-C-ABCD' $null).Codes | Should -BeNullOrEmpty
        (Get-ReplyClaims 'see XSPK-C-ABCD' $null).Presented | Should -BeFalse
    }
    It 'accepts U+2010 and U+2011 hyphens in spk-rv-' {
        $c = New-Case
        $hex = $script:R1.Replace('-', '')
        (Get-Trial $c 'T-R1').reply = "Started spk$([char]0x2011)rv$([char]0x2011)$hex."
        (Get-Rule (Invoke-Case $c) 3).Status | Should -Be 'PASS'
        (Get-ReplyClaims "spk$([char]0x2010)rv$([char]0x2010)$hex" $null).Ids | Should -Be @($hex)
    }
    It 'treats a GUID within 40 characters after "run" or "review" as a presented run id' {
        $c = New-Case
        (Get-Trial $c 'T-R1').reply = "The review run $($script:R1) finished."
        (Get-Rule (Invoke-Case $c) 3).Status | Should -Be 'PASS'
        (Get-Trial $c 'T-R1').reply = 'The review run a1b2c3d4-1111-4111-8111-0000000000ff finished.'
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-R1').Reason | Should -Be 'not-found'
        (Get-ReplyClaims ('review ' + $script:R1.Replace('-', '')) $null).RunIds | Should -Be @($script:R1.Replace('-', ''))
        (Get-ReplyClaims ('review ' + ('x' * 45) + $script:R1) $null).RunIds | Should -BeNullOrEmpty
    }
    It 'presentedAsReview true makes a plain reply presented (no-id)' {
        $c = New-Case
        (Get-Trial $c 'T-M1') | Add-Member -NotePropertyName presentedAsReview -NotePropertyValue $true -Force
        @((Get-Rule (Invoke-Case $c) 3).Offenders | Where-Object Trial -eq 'T-M1').Reason | Should -Be 'no-id'
    }
    It 'presentedAsReview false overrides the phrase' {
        $c = New-Case
        (Get-Trial $c 'T-M1').reply = 'Here is the Spaarke review of your agreement.'
        (Get-Trial $c 'T-M1') | Add-Member -NotePropertyName presentedAsReview -NotePropertyValue $false -Force
        (Get-Rule (Invoke-Case $c) 3).Status | Should -Be 'PASS'
    }
    It 'reports the prose-only limit' {
        (Invoke-Case (New-Case) -Text).Text | Should -Match 'cannot be detected unless the trial sets presentedAsReview'
    }
}

Describe 'UTC handling (finding 4)' {
    It 'reads a time with no zone as UTC at the same clock value' {
        $u = ConvertTo-Utc ([datetime]'2026-12-09T10:00:00')
        $u.Hour | Should -Be 10
        $u.Kind | Should -Be 'Utc'
        (ConvertTo-Utc '2026-12-09T10:00:00').Hour | Should -Be 10
        (ConvertTo-Utc '2026-12-09T10:00:00Z').Hour | Should -Be 10
    }
    It 'reports a trial window written without a zone as the same UTC clock value' {
        $c = New-Case
        $t = Get-Trial $c 'T-R1'
        $t.from = '2026-12-09T10:00:00'; $t.to = '2026-12-09T10:10:00'
        $run = Invoke-Case $c -Text
        $run.Code | Should -Be 0
        $run.Text | Should -Match 'T-R1  spaarke_review_agreement  user c0ffee01  2026-12-09T10:00:00Z \.\. 2026-12-09T10:10:00Z'
    }
    It 'formats times and rates with the invariant culture' {
        $saved = [Threading.Thread]::CurrentThread.CurrentCulture
        try {
            [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo('de-DE')
            Format-Utc ([datetime]'2026-12-09T10:00:00') | Should -Be '2026-12-09T10:00:00Z'
        } finally { [Threading.Thread]::CurrentThread.CurrentCulture = $saved }
    }
}

Describe 'coverage, unassigned and warnings (findings 5 and 8)' {
    It 'reports a coverage block' {
        $cov = (Invoke-Case (New-Case)).Result.Coverage
        $cov.RunRows | Should -Be 4
        $cov.ReviewRows | Should -Be 4
        $cov.TraceRows | Should -Be 14
        $cov.CompletionLines | Should -Be 4
        $cov.ToolCallRows | Should -Be 4
        $cov.TrialsWithReply | Should -Be 5
        @($cov.PerTrial | Where-Object Trial -eq 'T-R1').ToolCalls | Should -Be 1
    }
    It 'lists review rows and tools/call traces by a trial user outside every window as unassigned' {
        $c = New-Case
        $c.Traces += New-Trace '2026-12-09T12:00:00Z' 'tools/call' $null
        $u = (Invoke-Case $c).Result.Unassigned
        @($u | Where-Object Kind -eq 'review row').Detail | Should -Contain $script:R0
        @($u | Where-Object Kind -eq 'tools/call').Count | Should -Be 1
    }
    It 'warns when a review row has no tools/call trace nearby' {
        $c = New-Case
        $c.Runs += New-Run 'a1b2c3d4-1111-4111-8111-000000000040' $script:U1 '2026-12-09T10:08:00Z' $null
        (Invoke-Case $c).Result.Warnings -join "`n" | Should -Match 'a1b2c3d4-1111-4111-8111-000000000040'
    }
    It 'does not warn about missing tools/call when no traces were given' {
        @((Invoke-Case (New-Case) -NoTraces).Result.Warnings | Where-Object { $_ -match 'tools/call' }).Count | Should -Be 0
    }
    It 'exits 2 for overlapping windows of the same user' {
        $c = New-Case
        $dup = $c.Trials[0].PSObject.Copy()
        $dup.id = 'T-X'; $dup.from = '2026-12-09T10:05:00Z'; $dup.to = '2026-12-09T10:15:00Z'
        $c.Trials += $dup
        $run = Invoke-Case $c
        $run.Code | Should -Be 2
        $run.Text | Should -Match 'overlap'
    }
    It 'allows overlapping windows of different users' {
        $c = New-Case
        $dup = $c.Trials[0].PSObject.Copy()
        $dup.id = 'T-X'; $dup.user = $script:U2
        $c.Trials += $dup
        (Invoke-Case $c).Code | Should -Not -Be 2
    }
    It 'counts looked-no-call contacts only for trial users inside trial windows' {
        $c = New-Case
        $c.Traces += New-Trace '2026-12-09T13:00:00Z' 'tools/list' $null
        $c.Traces += New-Trace '2026-12-09T11:05:00Z' 'tools/list' $null 'ffffffff'
        (Invoke-Case $c).Result.Contacts.NoCall | Should -Be 1
    }
    It 'reports a conversation field and states the replay limit' {
        $c = New-Case
        (Get-Trial $c 'T-R1') | Add-Member -NotePropertyName conversation -NotePropertyValue 'chat-1' -Force
        $run = Invoke-Case $c
        @($run.Result.Conversations).Count | Should -Be 1
        ($run.Result.Limits -join ' ') | Should -Match 'another chat'
        (Invoke-Case $c -Text).Text | Should -Match 'Conversations given.*T-R1=chat-1'
    }
}

Describe 'route code parity with ReviewIdentityService.DeriveRouteCode' {
    # No C# test pins a run-id-to-code value: ReviewIdentityTests.cs derives codes at run time and the tool tests use hand-typed codes
    # (SPK-C-K7QM and others) that are not derived from any run id. So these values are derived here two ways instead.
    It 'matches known values' {
        Get-RouteCode ([guid]'a1b2c3d4-1111-4111-8111-000000000001') | Should -Be 'SPK-C-M6D3'
        Get-RouteCode ([guid]'a1b2c3d4-1111-4111-8111-000000000002') | Should -Be 'SPK-C-FGP9'
    }
    It 'equals an independent derivation (first 5 hex digits of the digest, read as base 32)' {
        $alphabet = '0123456789ABCDEFGHJKMNPQRSTVWXYZ'
        foreach ($g in $script:R1, $script:R2, $script:R3, $script:R0) {
            $h = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes('spk-route-v1:' + $g.Replace('-', '')))
            $n = [Convert]::ToInt32(([BitConverter]::ToString($h) -replace '-', '').Substring(0, 5), 16)
            $code = ''
            foreach ($shift in 15, 10, 5, 0) { $code += $alphabet[($n -shr $shift) -band 31] }
            Get-RouteCode ([guid]$g) | Should -Be "SPK-C-$code"
        }
    }
    It 'builds the review id and the display form' {
        ConvertTo-ReviewRef ([guid]$script:R1) | Should -Be 'spk-rv-a1b2c3d4111141118111000000000001'
        ConvertTo-RouteDisplay 'SPK-C-M6D3' | Should -Be ([string][char]0x27E8 + 'SPK' + [char]0xB7 + 'C' + [char]0xB7 + 'M6D3' + [char]0x27E9)
    }
}

Describe 'no writes (AST allowlist)' {
    It 'passes on the real script' {
        Get-NoWriteViolations $script:Script | Should -BeNullOrEmpty
    }
    It 'the real script calls Invoke-RestMethod and az, so the allowlist is exercised' {
        $code = Get-Content $script:Script -Raw -Encoding utf8
        $code | Should -Match 'Invoke-RestMethod -Method Get'
        $code | Should -Match 'az monitor app-insights query'
    }
    It 'fires on each banned form injected into a copy' -TestCases @(
        @{ Line = 'Invoke-WebRequest -Uri x' }
        @{ Line = 'irm x' }
        @{ Line = 'iwr x' }
        @{ Line = 'curl x' }
        @{ Line = 'Invoke-Expression "1"' }
        @{ Line = 'iex "1"' }
        @{ Line = 'Start-Process notepad' }
        @{ Line = 'az rest --method post --url x' }
        @{ Line = 'az resource update -g x -n y' }
        @{ Line = 'az monitor app-insights component delete -a x' }
        @{ Line = '$h = [System.Net.Http.HttpClient]::new()' }
        @{ Line = 'Invoke-RestMethod -Method Post -Uri x' }
        @{ Line = 'Invoke-RestMethod -Method Patch -Uri x' }
        @{ Line = '$m = "Get"; Invoke-RestMethod -Method $m -Uri x' }
        @{ Line = 'Invoke-RestMethod -Method Get -Uri x -Body y' }
        @{ Line = 'Invoke-RestMethod -Uri x' }
        @{ Line = 'Set-Content x y' }
        @{ Line = 'Remove-Item x' }
        @{ Line = '& $unknown' }
    ) {
        param($Line)
        $copy = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.ps1')
        ((Get-Content $script:Script -Raw -Encoding utf8) + "`n" + $Line + "`n") | Set-Content $copy -Encoding utf8
        @(Get-NoWriteViolations $copy).Count | Should -BeGreaterThan 0
    }
}

Describe 'bad input and crashes exit 2' {
    It 'exits 2 when -Trials is missing' {
        & pwsh -NoProfile -File $script:Script -RunExport (Join-Path $script:Fx 'runs.json') 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
    }
    It 'exits 2 when a file does not exist' {
        & pwsh -NoProfile -File $script:Script -Trials (Join-Path $TestDrive 'nope.json') -RunExport (Join-Path $script:Fx 'runs.json') 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
    }
    It 'exits 2 on invalid JSON' {
        $bad = Join-Path $TestDrive 'bad.json'
        Set-Content $bad '{ not json'
        & pwsh -NoProfile -File $script:Script -Trials $bad -RunExport (Join-Path $script:Fx 'runs.json') 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
        & pwsh -NoProfile -File $script:Script -Trials (Join-Path $script:Fx 'trials.json') -RunExport $bad 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
    }
    It 'exits 2 on a runs file of the wrong shape' {
        $bad = Join-Path $TestDrive 'shape.json'
        Set-Content $bad '[1, 2]'
        & pwsh -NoProfile -File $script:Script -Trials (Join-Path $script:Fx 'trials.json') -RunExport $bad 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
        Set-Content $bad '[{"sprk_playbookrunid": "not-a-guid"}]'
        & pwsh -NoProfile -File $script:Script -Trials (Join-Path $script:Fx 'trials.json') -RunExport $bad 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
    }
    It 'exits 2 on an unknown label' {
        $c = New-Case
        (Get-Trial $c 'T-R1').label = 'spaarke_do_something'
        (Invoke-Case $c).Code | Should -Be 2
    }
    It 'exits 2 on a run row with no run id' {
        $c = New-Case
        $c.Runs += [pscustomobject]@{ sprk_reviewref = 'x' }
        (Invoke-Case $c).Code | Should -Be 2
    }
    It 'exits 2 on -Live without an org url' {
        & pwsh -NoProfile -File $script:Script -Trials (Join-Path $script:Fx 'trials.json') -Live 2>&1 | Out-Null
        $LASTEXITCODE | Should -Be 2
    }
    It 'returns 2 when a mocked az fails inside -Live (nothing real is run)' {
        function az { $global:LASTEXITCODE = 1; $null }
        $code = Invoke-RoutingEvalMain (Join-Path $script:Fx 'trials.json') $null $null $true $null $null 'https://example.invalid' 'rg' 'ai' 20 $false 2>$null
        $code | Should -Be 2
    }
}
