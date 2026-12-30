# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Invoke-RulesSmokeTest.Tests.ps1
# Rules Engine R1 DEV smoke test: scripts/rules/Invoke-RulesSmokeTest.ps1 creates five synthetic Actions, queues one rules.evaluate job
# per Action, polls the runs and Tasks, and cleans up. The script is written only (the live run needs the owner's go), so it is proved
# here with NO network and NO Azure CLI: its four seams (Invoke-SmokeAz, Invoke-SmokeDv, Send-SmokeQueueMessage, Wait-Smoke) are
# replaced by an in-memory Dataverse and queue that behave like the BFF would, and the real script functions run against them.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Invoke-RulesSmokeTest.ps1'
    $script:Text = Get-Content -Raw $script:ScriptPath
    . $script:ScriptPath   # dot-sourced: the functions only

    $script:DvToken = 'SECRET-DATAVERSE-TOKEN-0123456789ABCDEF'
    $script:SbToken = 'SECRET-SERVICEBUS-TOKEN-0123456789ABCDEF'

    function script:Reset-Fake {
        $global:Fake = [pscustomobject]@{
            Events    = [System.Collections.Generic.List[object]]::new()   # Actions and engine Tasks: @{ id; name; type; base; regarding; source; rulekey }
            Runs      = [System.Collections.Generic.List[object]]::new()   # @{ id; status; payload; result }
            Sent      = [System.Collections.Generic.List[object]]::new()
            Deleted   = [System.Collections.Generic.List[string]]::new()
            DvCalls   = [System.Collections.Generic.List[string]]::new()
            SendCode  = 201
            Simulate  = $true      # the BFF consumes a sent job and writes the run and the Tasks
            FactSource = 'Synthetic'
            Diag      = @('rules.facts.synthetic')
            TasksFor  = $true      # the rule planned its Task(s)
        }
    }

    $script:Run = {
        param([switch]$Status, [switch]$Run, [switch]$Cleanup, [switch]$DryRun, [string]$Url = 'https://spaarkedev1.crm.dynamics.com', [string]$PassKey = 'smoke', [int]$Timeout = 0)
        $global:SmokeOut = & {
            $global:SmokeExit = Invoke-RulesSmokeTest -DataverseUrl $Url -ServiceBusNamespace 'spaarke-servicebus-dev' -QueueName 'sdap-jobs' -PassKey $PassKey `
                -AsOfDate '2026-12-09' -TimeoutSeconds $Timeout -PollSeconds 0 -Status:$Status -Run:$Run -Cleanup:$Cleanup -DryRun:$DryRun
        } *>&1 | Out-String
        return $global:SmokeExit
    }

    function script:Install-Fakes {
        Mock Invoke-SmokeAz { [pscustomobject]@{ ExitCode = 0; Token = $(if ($Resource -like '*servicebus*') { $script:SbToken } else { $script:DvToken }); Error = '' } }
        Mock Wait-Smoke { }
        Mock Send-SmokeQueueMessage {
            $f = $global:Fake
            $f.Sent.Add($Message)
            if ($f.SendCode -notin 200, 201) { return $f.SendCode }
            if ($f.Simulate) {
                $env = $Message.Body | ConvertFrom-Json
                $actionId = $env.payload.actionEventId
                $action = $f.Events | Where-Object { $_.id -eq $actionId }
                $rules = switch ($action.type) {
                    'ASSET.FILING.RECORDED' { @('US-PAT-IDS-FILING', 'US-PAT-PRIORITY-CLAIM') }
                    'US.TM.OA.ISSUED' { @('US-TM-OA-RESPONSE') }
                    'US.TM.PUBLISHED' { @('US-TM-OPPOSITION-PERIOD') }
                    'ASSET.PUBLICATION.RECORDED' { @('EP-PAT-L1403') }
                    default { @('EP-PAT-ART94-3-P2M') }
                }
                if ($f.TasksFor) { foreach ($rule in $rules) { $f.Events.Add(@{ id = [guid]::NewGuid().ToString(); name = "Task $rule"; type = 'TASK'; base = $null; regarding = $actionId; source = 5; rulekey = "$rule@1.0" }) } }
                $result = [ordered]@{ status = 'CompletedWithDiagnostics'; factSource = $f.FactSource; releaseId = 'docketing/full/2027.Q1-full-draft'; diagnostics = @($f.Diag | ForEach-Object { [ordered]@{ kind = $_; severity = 'Review' } }); execution = @{ state = 'Executed' } }
                $f.Runs.Add(@{ id = $env.idempotencyKey.Replace('rules-run-', ''); status = 2; payload = ($env.payload | ConvertTo-Json -Compress); result = ($result | ConvertTo-Json -Compress -Depth 5) })
            }
            return $f.SendCode
        }
        Mock Invoke-SmokeDv {
            $f = $global:Fake
            $f.DvCalls.Add("$Method $Path")
            if ($Token -ne $script:DvToken) { return [pscustomobject]@{ Status = 401; Json = $null } }
            $decoded = [uri]::UnescapeDataString($Path)
            if ($Method -eq 'POST' -and $Path -like 'sprk_events*') {
                $id = [guid]::NewGuid().ToString()
                $f.Events.Add(@{ id = $id; name = $Body.sprk_eventname; type = $Body.sprk_eventtypecode; base = $Body.sprk_basedate; regarding = $null; source = 0; rulekey = $null })
                return [pscustomobject]@{ Status = 201; Json = ([pscustomobject]@{ sprk_eventid = $id }) }
            }
            if ($Method -eq 'DELETE') {
                $id = [regex]::Match($Path, '\(([0-9a-f-]{36})\)').Groups[1].Value
                $setName = $Path.Substring(0, $Path.IndexOf([char]40))   # the entity set: everything before the first (
                $f.Deleted.Add("$setName $id")
                $before = $f.Events.Count + $f.Runs.Count
                $null = $f.Events.RemoveAll([Predicate[object]] { param($e) $e.id -eq $id })
                $null = $f.Runs.RemoveAll([Predicate[object]] { param($e) $e.id -eq $id -or $e.id.Replace('-', '') -eq $id.Replace('-', '') })
                return [pscustomobject]@{ Status = $(if (($f.Events.Count + $f.Runs.Count) -lt $before) { 204 } else { 404 }); Json = $null }
            }
            if ($decoded -match '^sprk_events\?.*\$filter=sprk_eventname eq ''(?<n>[^'']*)'' and sprk_eventtypecode eq ''(?<t>[^'']*)''') {
                $rows = @($f.Events | Where-Object { $_.name -eq $Matches.n -and $_.type -eq $Matches.t -and -not $_.regarding })
                return [pscustomobject]@{ Status = 200; Json = ([pscustomobject]@{ value = @($rows | ForEach-Object { [pscustomobject]@{ sprk_eventid = $_.id; sprk_eventname = $_.name; sprk_eventtypecode = $_.type } }) }) }
            }
            if ($decoded -match '^sprk_events\?.*\$filter=_sprk_regardingevent_value eq (?<a>[0-9a-f-]{36})') {
                $rows = @($f.Events | Where-Object { $_.regarding -eq $Matches.a })
                return [pscustomobject]@{ Status = 200; Json = ([pscustomobject]@{ value = @($rows | ForEach-Object { [pscustomobject]@{ sprk_eventid = $_.id; sprk_eventname = $_.name; sprk_source = $_.source; sprk_rulekey = $_.rulekey; sprk_duedate = '2027-01-01' } }) }) }
            }
            if ($decoded -match '^sprk_processingjobs\((?<r>[0-9a-f-]{36})\)') {
                $run = $f.Runs | Where-Object { $_.id.Replace('-', '') -eq $Matches.r.Replace('-', '') } | Select-Object -First 1
                if (-not $run) { return [pscustomobject]@{ Status = 404; Json = $null } }
                return [pscustomobject]@{ Status = 200; Json = ([pscustomobject]@{ sprk_processingjobid = [guid]::new($run.id.Replace('-', '')).ToString(); sprk_status = $run.status; sprk_result = $run.result }) }
            }
            if ($decoded -match '^sprk_processingjobs\?.*sprk_jobtype eq 9') {
                return [pscustomobject]@{ Status = 200; Json = ([pscustomobject]@{ value = @($f.Runs | ForEach-Object { [pscustomobject]@{ sprk_processingjobid = [guid]::new($_.id.Replace('-', '')).ToString(); sprk_status = $_.status; sprk_payload = $_.payload; sprk_result = $_.result } }) }) }
            }
            return [pscustomobject]@{ Status = 400; Json = ([pscustomobject]@{ error = @{ message = "unmocked $Method $Path" } }) }
        }
    }
}

AfterAll { Remove-Variable -Name Fake, SmokeOut, SmokeExit -Scope Global -ErrorAction SilentlyContinue }

Describe 'the job envelope is the exact CreateJob shape' {
    It 'derives the same run id as RunRecorder.RunIdFor (golden value computed with the BFF algorithm in C#)' {
        (Get-SmokeRunId ([guid]'aaaaaaaa-0000-4000-8000-000000000001') ([guid]'5e7e71c0-0000-4000-8000-000000000101') 'smoke').ToString() | Should -Be '46cce659-4ae3-5ff2-9e53-28461a7c5bdd'
    }

    It 'has the JobContract fields in camelCase, the idempotency key rules-run- plus the run id as 32 hex digits, and the camelCase payload' {
        $a = [guid]'aaaaaaaa-0000-4000-8000-000000000001'; $r = [guid]'5e7e71c0-0000-4000-8000-000000000101'
        $m = New-SmokeJobMessage -ActionId $a -RightId $r -PassKey 'smoke' -AsOfDate '2026-12-09' -CorrelationId 'rules-smoke-abc' -JobId ([guid]'bbbbbbbb-0000-4000-8000-000000000001') -CreatedAt ([datetimeoffset]'2026-12-09T10:00:00Z')
        $b = $m.Body | ConvertFrom-Json
        $b.PSObject.Properties.Name | Should -Be @('jobId', 'jobType', 'subjectId', 'correlationId', 'idempotencyKey', 'attempt', 'maxAttempts', 'payload', 'createdAt')
        $b.jobType | Should -Be 'rules.evaluate'
        $b.subjectId | Should -Be 'aaaaaaaa-0000-4000-8000-000000000001'
        $b.attempt | Should -Be 1
        $b.maxAttempts | Should -Be 5
        $b.idempotencyKey | Should -Be 'rules-run-46cce6594ae35ff29e5328461a7c5bdd'
        $b.payload.PSObject.Properties.Name | Should -Be @('actionEventId', 'rightId', 'passKey', 'asOfDate')
        $b.payload.actionEventId | Should -Be 'aaaaaaaa-0000-4000-8000-000000000001'
        $b.payload.rightId | Should -Be '5e7e71c0-0000-4000-8000-000000000101'
        $b.payload.asOfDate | Should -Be '2026-12-09'
        $bp = $m.BrokerProperties | ConvertFrom-Json
        $bp.MessageId | Should -Be $b.idempotencyKey
        $bp.Label | Should -Be 'rules.evaluate'
        $m.Properties['JobType'] | Should -Be 'rules.evaluate'
        $m.Properties['Attempt'] | Should -Be '1'
        $m.RunId.ToString() | Should -Be '46cce659-4ae3-5ff2-9e53-28461a7c5bdd'
    }

    It 'refuses a pass key the handler would poison' {
        { New-SmokeJobMessage -ActionId ([guid]::NewGuid()) -RightId ([guid]::NewGuid()) -PassKey 'has space' -CorrelationId 'c' } | Should -Throw '*PassKey*'
        { New-SmokeJobMessage -ActionId ([guid]::NewGuid()) -RightId ([guid]::NewGuid()) -PassKey ('x' * 49) -CorrelationId 'c' } | Should -Throw '*PassKey*'
    }

    It 'the five specs match the notes table (names, type codes, base dates, rights)' {
        $specs = Get-SmokeSpecs
        $specs.Count | Should -Be 5
        $specs | ForEach-Object { $_.Name | Should -BeLike 'SMOKE SYNTHETIC-*' }
        ($specs | ForEach-Object { "$($_.TypeCode)|$($_.BaseDate)|$($_.RightId.Substring(24))" }) | Should -Be @(
            'ASSET.FILING.RECORDED|2026-03-02|000000000101', 'US.TM.OA.ISSUED|2026-05-04|000000000102', 'US.TM.PUBLISHED|2026-08-11|000000000102',
            'ASSET.PUBLICATION.RECORDED|2026-12-03|000000000103', 'EP.PAT.EXAM.ART94_3.P2M.RECEIVED|2026-12-01|000000000103')
        $notes = Get-Content -Raw (Join-Path $script:RepoRoot 'projects' 'spaarke-rules-engine-r1' 'notes' 'dev-synthetic-portfolio.md')
        foreach ($s in $specs) { $notes | Should -Match ([regex]::Escape($s.TypeCode)); foreach ($rule in $s.ExpectRules) { $notes | Should -Match ([regex]::Escape($rule)) } }
    }
}

Describe '-WhatIf and the default mode touch nothing' {
    BeforeEach { Reset-Fake; Install-Fakes }

    It '-WhatIf prints the plan and reaches no seam' {
        (& $script:Run -DryRun) | Should -Be 0
        $global:SmokeOut | Should -Match 'WhatIf: no network, no token'
        $global:SmokeOut | Should -Match 'SMOKE SYNTHETIC-US-PAT-0001 filing'
        $global:SmokeOut | Should -Match '"jobType":"rules.evaluate"'
        $global:SmokeOut | Should -Match 'delete, per smoke Action'
        Should -Invoke Invoke-SmokeAz -Times 0 -Exactly
        Should -Invoke Invoke-SmokeDv -Times 0 -Exactly
        Should -Invoke Send-SmokeQueueMessage -Times 0 -Exactly
    }

    It 'no mode is the same plan, and -Run -DryRun / -Cleanup -DryRun also touch nothing' {
        (& $script:Run) | Should -Be 0
        (& $script:Run -Run -DryRun) | Should -Be 0
        (& $script:Run -Cleanup -DryRun) | Should -Be 0
        Should -Invoke Invoke-SmokeAz -Times 0 -Exactly
        Should -Invoke Invoke-SmokeDv -Times 0 -Exactly
        Should -Invoke Send-SmokeQueueMessage -Times 0 -Exactly
    }

    It 'the script passes the real -WhatIf switch through as the dry run' {
        $script:Text | Should -Match '-DryRun:\(\[bool\]\$WhatIfPreference\)'
    }

    It 'refuses any environment but DEV, before any token' {
        (& $script:Run -Run -Url 'https://contoso.crm.dynamics.com') | Should -Be 1
        $global:SmokeOut | Should -Match 'Only DEV'
        Should -Invoke Invoke-SmokeAz -Times 0 -Exactly
    }

    It 'refuses two modes at once and a bad pass key' {
        (& $script:Run -Run -Cleanup) | Should -Be 1
        (& $script:Run -Run -PassKey 'a b') | Should -Be 1
        Should -Invoke Invoke-SmokeDv -Times 0 -Exactly
    }
}

Describe '-Run' {
    BeforeEach { Reset-Fake; Install-Fakes }

    It 'creates the five Actions with the table values, queues five jobs, and reports five passes (exit 0)' {
        (& $script:Run -Run) | Should -Be 0
        $actions = @($global:Fake.Events | Where-Object { -not $_.regarding })
        $actions.Count | Should -Be 5
        ($actions | ForEach-Object { "$($_.name)|$($_.type)|$($_.base)" }) | Should -Be @(
            'SMOKE SYNTHETIC-US-PAT-0001 filing|ASSET.FILING.RECORDED|2026-03-02',
            'SMOKE SYNTHETIC-US-TM-0001 office action|US.TM.OA.ISSUED|2026-05-04',
            'SMOKE SYNTHETIC-US-TM-0001 published|US.TM.PUBLISHED|2026-08-11',
            'SMOKE SYNTHETIC-EP-PAT-0001 publication|ASSET.PUBLICATION.RECORDED|2026-12-03',
            'SMOKE SYNTHETIC-EP-PAT-0001 examination report|EP.PAT.EXAM.ART94_3.P2M.RECEIVED|2026-12-01')
        $global:Fake.Sent.Count | Should -Be 5
        foreach ($m in $global:Fake.Sent) {
            $b = $m.Body | ConvertFrom-Json
            $b.jobType | Should -Be 'rules.evaluate'
            ($actions.id -contains $b.payload.actionEventId) | Should -BeTrue
            $b.payload.passKey | Should -Be 'smoke'
        }
        ([regex]::Matches($global:SmokeOut, 'RESULT    : PASS')).Count | Should -Be 5
        $global:SmokeOut | Should -Match 'rules\.facts\.synthetic'
        $global:SmokeOut | Should -Match 'factSource Synthetic'
        $global:SmokeOut | Should -Match 'US-PAT-IDS-FILING@1.0'
        $global:SmokeOut | Should -Match '5 passed, 0 failed, 0 not final'
    }

    It 'sends the SB token only to Service Bus and the Dataverse token only to Dataverse' {
        (& $script:Run -Run) | Should -Be 0
        Should -Invoke Send-SmokeQueueMessage -Times 5 -Exactly -ParameterFilter { $Token -eq $script:SbToken -and $Uri -eq 'https://spaarke-servicebus-dev.servicebus.windows.net/sdap-jobs/messages' }
        Should -Invoke Invoke-SmokeDv -Times 0 -ParameterFilter { $Token -eq $script:SbToken }
    }

    It 'a second run creates no Action and sends no job (the runs are already Completed)' {
        (& $script:Run -Run) | Should -Be 0
        $sent = $global:Fake.Sent.Count; $events = $global:Fake.Events.Count
        (& $script:Run -Run) | Should -Be 0
        $global:Fake.Sent.Count | Should -Be $sent
        $global:Fake.Events.Count | Should -Be $events
        $global:SmokeOut | Should -Match 'Not re-sent'
    }

    It 'a new pass key sends five more jobs for the same Actions' {
        (& $script:Run -Run) | Should -Be 0
        (& $script:Run -Run -PassKey 'smoke2') | Should -Be 0
        $global:Fake.Sent.Count | Should -Be 10
        @($global:Fake.Events | Where-Object { -not $_.regarding }).Count | Should -Be 5
    }

    It 'fails a row whose facts were not synthetic, whose synthetic diagnostic is missing, or whose rule planned no Task' {
        $global:Fake.FactSource = 'Ip'; (& $script:Run -Run) | Should -Be 1
        $global:SmokeOut | Should -Match "factSource 'Ip' \(expected Synthetic\)"

        Reset-Fake; $global:Fake.Diag = @('FactsUnavailable'); (& $script:Run -Run) | Should -Be 1
        $global:SmokeOut | Should -Match 'rules\.facts\.synthetic is missing'

        Reset-Fake; $global:Fake.TasksFor = $false; (& $script:Run -Run) | Should -Be 1
        $global:SmokeOut | Should -Match 'no Task planned by rule US-PAT-IDS-FILING'
    }

    It 'exits 3 with the hint when no run row appears within the timeout' {
        $global:Fake.Simulate = $false
        (& $script:Run -Run -Timeout 0) | Should -Be 3
        $global:SmokeOut | Should -Match 'NOT FINAL: no run row yet'
        $global:SmokeOut | Should -Match '5 not final'
        $global:SmokeOut | Should -Match '50505'
    }

    It 'a refused first send names the Data Sender role and sends nothing more' {
        $global:Fake.SendCode = 403
        (& $script:Run -Run) | Should -Be 1
        $global:SmokeOut | Should -Match 'Azure Service Bus Data Sender'
        $global:Fake.Sent.Count | Should -Be 1
    }

    It 'a failed az sign-in is a clean exit 1 that says what to do' {
        Mock Invoke-SmokeAz { [pscustomobject]@{ ExitCode = 1; Token = ''; Error = 'Please run az login' } }
        (& $script:Run -Run) | Should -Be 1
        $global:SmokeOut | Should -Match 'az login'
        Should -Invoke Invoke-SmokeDv -Times 0 -Exactly
    }
}

Describe 'no token is ever printed' {
    BeforeEach { Reset-Fake; Install-Fakes }

    It 'a full run prints neither token' {
        (& $script:Run -Run) | Should -Be 0
        $global:SmokeOut | Should -Not -Match 'SECRET'
    }

    It 'an error that echoes a token is scrubbed' {
        Mock Invoke-SmokeDv { throw "request failed for Bearer $($script:DvToken) and $($script:DvToken)" }
        (& $script:Run -Run) | Should -Be 1
        $global:SmokeOut | Should -Not -Match 'SECRET'
        $global:SmokeOut | Should -Match 'Failed'
    }

    It 'the script has no file-writing cmdlet the token could reach, and calls no BFF route' {
        $script:Text | Should -Not -Match '(?i)Set-Content|Out-File|Add-Content|Export-Clixml'
        $script:Text | Should -Not -Match 'azurewebsites\.net'
    }
}

Describe '-Status and -Cleanup' {
    BeforeEach { Reset-Fake; Install-Fakes }

    It '-Status is read-only' {
        (& $script:Run -Run) | Should -Be 0
        $global:Fake.DvCalls.Clear()
        (& $script:Run -Status) | Should -Be 0
        $global:SmokeOut | Should -Match 'run rows 1; children 1 \(1 engine\)'
        ($global:Fake.DvCalls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }

    It '-Cleanup deletes exactly the smoke Tasks, run rows and Actions, and leaves look-alikes alone' {
        (& $script:Run -Run) | Should -Be 0
        # Decoys: an Action with the smoke name but another type code, a real Action, and a run row of the real Action.
        $decoyName = $global:Fake.Events.Add(@{ id = '99999999-0000-4000-8000-000000000001'; name = 'SMOKE SYNTHETIC-US-PAT-0001 filing'; type = 'OTHER.TYPE'; base = $null; regarding = $null; source = 0; rulekey = $null })
        $global:Fake.Events.Add(@{ id = '99999999-0000-4000-8000-000000000002'; name = 'Real client Action'; type = 'ASSET.FILING.RECORDED'; base = $null; regarding = $null; source = 0; rulekey = $null })
        $global:Fake.Runs.Add(@{ id = 'ffffffffffff4000800000000000aaaa'; status = 2; payload = '{"actionEventId":"99999999-0000-4000-8000-000000000002","rightId":"x","passKey":"smoke"}'; result = '{}' })
        $smokeIds = @($global:Fake.Events | Where-Object { -not $_.regarding -and $_.id -notlike '99999999*' } | ForEach-Object { $_.id })
        $smokeIds.Count | Should -Be 5

        (& $script:Run -Cleanup) | Should -Be 0
        @($global:Fake.Events | Where-Object { $_.id -like '99999999*' }).Count | Should -Be 2
        @($global:Fake.Events | Where-Object { $_.id -in $smokeIds }).Count | Should -Be 0
        @($global:Fake.Events | Where-Object { $_.regarding -in $smokeIds }).Count | Should -Be 0
        $global:Fake.Runs.Count | Should -Be 1
        $global:Fake.Runs[0].id | Should -Be 'ffffffffffff4000800000000000aaaa'
        # Tasks first, then run rows, then the Action: the first delete is a Task, the last of each Action is the Action.
        $global:Fake.Deleted.Count | Should -Be (5 + 6 + 5)   # 6 engine Tasks (2 rules on the first Action), 5 run rows, 5 Actions
        $global:Fake.Deleted | Where-Object { $_ -like 'sprk_processingjobs*' } | Measure-Object | ForEach-Object Count | Should -Be 5
    }

    It '-Cleanup leaves an Action alone when a person filed a row under it' {
        (& $script:Run -Run) | Should -Be 0
        $action = $global:Fake.Events | Where-Object { -not $_.regarding } | Select-Object -First 1
        $global:Fake.Events.Add(@{ id = '88888888-0000-4000-8000-000000000001'; name = 'My own note'; type = 'TASK'; base = $null; regarding = $action.id; source = 0; rulekey = $null })
        (& $script:Run -Cleanup) | Should -Be 1
        $global:SmokeOut | Should -Match 'LEFT IN PLACE'
        ($global:Fake.Events | Where-Object { $_.id -eq $action.id }) | Should -Not -BeNullOrEmpty
        ($global:Fake.Events | Where-Object { $_.id -eq '88888888-0000-4000-8000-000000000001' }) | Should -Not -BeNullOrEmpty
        @($global:Fake.Events | Where-Object { -not $_.regarding }).Count | Should -Be 1   # the four others were removed
    }

    It '-Cleanup with nothing to delete says so and deletes nothing' {
        (& $script:Run -Cleanup) | Should -Be 0
        $global:SmokeOut | Should -Match 'nothing to delete'
        $global:Fake.Deleted.Count | Should -Be 0
    }
}
