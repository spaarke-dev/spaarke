# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Repair-EmailDocumentFiling.Tests.ps1
# ---------------------------------------------------------------------------
# spaarkeai-word-add-in-r1 task 158 part 2D: scripts/Repair-EmailDocumentFiling.ps1 drives the BFF's email-document filing manual run
# (POST /api/admin/jobs/email-document-filing-alignment/runs, polled on the status route) and writes two report files. These tests
# prove, with no live call (az and Invoke-RestMethod are mocked):
#   1. the default run sends mode 'report'; -Apply sends mode 'apply' and only after the typed confirmation, which names the
#      commit of the checkout the script sits in (git -C <its repo root> rev-parse HEAD, whatever the current directory); a copy
#      outside a git checkout is refused, and -Apply from a script with local changes is refused (issue #3877); -Apply from a
#      commit not on origin/master, or when origin/master cannot be fetched, is refused (uac-r2 2026-12-07; git's fetch and
#      merge-base are mocked, never the real remote);
#   2. no Dataverse URL is ever called, and the script holds no Dataverse Web API address;
#   3. afterId paging continues with the previous run's resumeAfter until passComplete; a failed listing is an error;
#   4. the counts-only summary holds no GUID (and no name); the full report carries the ids, the counts and the columns.
# ---------------------------------------------------------------------------

BeforeAll {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $repoRoot 'scripts/Repair-EmailDocumentFiling.ps1'
    $script:Base = 'https://bff.example.test'
    $script:A = '15415415-0000-4000-8000-000000000a01'
    $script:B = '15415415-0000-4000-8000-000000000a02'
    $script:C = '15415415-0000-4000-8000-000000000a03'
    $script:D1 = '15415415-0000-4000-8000-000000000b01'
    $script:D2 = '15415415-0000-4000-8000-000000000b02'
    $script:D3 = '15415415-0000-4000-8000-000000000b03'
    $script:D4 = '15415415-0000-4000-8000-000000000b04'

    # az is not installed on every machine that runs the tests: a global stand-in the child script sees.
    function global:az { $global:LASTEXITCODE = 0; return 'fake-token' }

    function script:New-Result([string] $Mode, [object[]] $Communications, [string] $ResumeAfter, [bool] $Complete, [hashtable] $Over = @{}) {
        $r = [ordered]@{
            status = 'ok'; mode = $Mode; manual = $true; passComplete = $Complete; enumerationFailed = $false
            resumeAfter = $ResumeAfter; examined = @($Communications).Count; failed = 0; failedCommunications = @()
            skips = [ordered]@{ suggested = 1; notEmail = 0; submission = 2; marker = 3; listingTooLarge = 0 }
            stamp = [ordered]@{ stamped = 0; wouldStamp = 1; conflict = 0; failed = 0; skippedSubmission = 1; listingTooLarge = 0 }
            backfill = [ordered]@{ filled = 0; wouldFill = 3; reshaped = 0; wouldReshape = 1; leftEqual = 2; leftFiled = 4; linkedOnly = 1
                heldSecureExit = 0; conflict = 0; failed = 0; indexRefreshesPending = 0 }
            enrichment = [ordered]@{ external = 2; externalUnknown = 0; restrictedTarget = 1; restrictedUnknown = 0
                crossSecureContainer = 1; willRelocate = 2; containerUndecided = 0; noFile = 0
                definitions = [ordered]@{ externalPath = 'Contacts store no is-external flag.'; restricted = 'The code holds NO Restricted veto.'; container = 'c' } }
            communications = $Communications
        }
        foreach ($k in $Over.Keys) { $r[$k] = $Over[$k] }
        return $r
    }

    function script:New-Communication([string] $Id) {
        return [ordered]@{
            id = $Id
            skipped = $null
            targets = @([ordered]@{ column = 'sprk_matter'; table = 'sprk_matter'; record = $script:C })
            stamp = @([ordered]@{ id = $script:D4; outcome = 'wouldStamp' })
            documents = @(
                [ordered]@{ id = $script:D1; class = 'archive'; outcome = 'wouldFill'; eml = $true; table = 'sprk_matter'; record = $script:C
                    column = 'sprk_matter'; columns = @('sprk_matter', 'sprk_relatedservicerequest'); setsRelatedServiceRequest = $true
                    owner = 'unknown'; externalColumns = @('sprk_matter'); external = $true; restrictedTarget = $true; container = 'relocatesToSecure' },
                [ordered]@{ id = $script:D2; class = 'emailAttachment'; outcome = 'wouldFill'; eml = $false; table = 'sprk_matter'; record = $script:C
                    column = 'sprk_matter'; columns = @('sprk_matter'); setsRelatedServiceRequest = $false
                    owner = 'unknown'; externalColumns = @(); external = $false; restrictedTarget = $false; container = 'relocates' },
                [ordered]@{ id = $script:D3; class = 'emailAttachment'; outcome = 'wouldReshape'; eml = $false; table = 'sprk_matter'; record = $script:C
                    column = 'sprk_matter'; columns = @('sprk_matter', 'sprk_relatedmatter'); setsRelatedServiceRequest = $false
                    owner = 'unknown'; externalColumns = @('sprk_matter'); external = $true; restrictedTarget = $false; container = 'stays' },
                [ordered]@{ id = $script:B; class = 'linkedOnly'; outcome = 'linkedOnly' }
            )
        }
    }

    # The BFF double: one list of calls; each POST of a run answers the next canned result.
    function script:Initialize-Bff([object[]] $Results) {
        $global:RepairCalls = New-Object System.Collections.Generic.List[object]
        $global:RepairQueue = New-Object System.Collections.Generic.Queue[object]
        foreach ($r in $Results) { $global:RepairQueue.Enqueue($r) }
        $global:RepairCurrent = $null
        $global:RepairRunSeq = 0
    }

    # Issue #3877: a throwaway git checkout holding a copy of the script (committed), or a copy outside any checkout.
    function script:New-ScriptCopy([switch] $InACheckout) {
        $dir = Join-Path ([IO.Path]::GetTempPath()) ('repair-email-repo-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path (Join-Path $dir 'scripts') -Force | Out-Null
        $copy = Join-Path $dir 'scripts/Repair-EmailDocumentFiling.ps1'
        Copy-Item $script:Script $copy
        if ($InACheckout) {
            & git -C $dir init -q 2>&1 | Out-Null
            & git -C $dir add -A 2>&1 | Out-Null
            & git -C $dir -c user.name=pester -c user.email= -c commit.gpgsign=false commit -q -m 'fixture' 2>&1 | Out-Null
            $script:CopyCommit = ([string](& git -C $dir rev-parse HEAD)).Trim()
        }
        $script:CopyDirs.Add($dir)
        return $copy
    }

    function script:Invoke-Script([hashtable] $Parameters, [string] $Path = $script:Script) {
        $out = Join-Path ([IO.Path]::GetTempPath()) ('repair-email-' + [guid]::NewGuid().ToString('N'))
        $script:OutDir = $out
        $splat = @{ BffBaseUrl = $script:Base; BffApiClientId = 'fake-client-id'; OutputPath = $out }
        foreach ($k in $Parameters.Keys) { $splat[$k] = $Parameters[$k] }
        $information = & $Path @splat 6>&1
        return $information
    }
}

Describe 'Repair-EmailDocumentFiling.ps1' {
    BeforeAll {
        $script:CopyDirs = New-Object System.Collections.Generic.List[string]
        # A copy outside a checkout must find none above it either (the temp folder is under no repository; this makes sure).
        $script:PriorCeiling = $env:GIT_CEILING_DIRECTORIES
        $env:GIT_CEILING_DIRECTORIES = ([IO.Path]::GetTempPath()).TrimEnd('\', '/')

        # git stand-in: 'fetch' and 'merge-base' answer the exit codes a test sets (recorded, never the real remote); every other
        # call goes to the real git (the throwaway checkouts, rev-parse, hash-object, status).
        $global:RealGit = (Get-Command git -CommandType Application | Select-Object -First 1).Source
        function global:git {
            if ($args -contains 'fetch' -or $args -contains 'merge-base') {
                $global:RepairGitAsked.Add(($args -join ' '))
                $global:LASTEXITCODE = if ($args -contains 'fetch') { $global:RepairFetchExit } else { $global:RepairMergeBaseExit }
                return
            }
            & $global:RealGit @args
        }
    }

    BeforeEach {
        Mock Start-Sleep { }
        # Default: origin/master fetches and holds the commit (a merged checkout).
        $global:RepairGitAsked = New-Object System.Collections.Generic.List[string]
        $global:RepairFetchExit = 0
        $global:RepairMergeBaseExit = 0
        Mock Invoke-RestMethod {
            $global:RepairCalls.Add([pscustomobject]@{ Method = $Method; Uri = [string]$Uri; Body = $Body })
            if ($Method -eq 'Post') {
                $global:RepairRunSeq++
                $global:RepairCurrent = $global:RepairQueue.Dequeue()
                return [pscustomobject]@{ runId = "run-$($global:RepairRunSeq)"; status = 'Running' }
            }
            $json = $global:RepairCurrent | ConvertTo-Json -Depth 12 -Compress
            return ([pscustomobject]@{ recentRuns = @([pscustomobject]@{ runId = "run-$($global:RepairRunSeq)"; status = 'Succeeded'; resultJson = $json }) })
        }
    }

    AfterAll {
        Remove-Item -Path Function:\az -ErrorAction SilentlyContinue # (function:global:az does not remove it)
        Remove-Variable -Scope Global -Name RepairCalls, RepairQueue, RepairCurrent, RepairRunSeq -ErrorAction SilentlyContinue
        $env:GIT_CEILING_DIRECTORIES = $script:PriorCeiling
        # (function:global:git does not remove a global function from this scope; the Function: drive path does.)
        Remove-Item -Path Function:\git -ErrorAction SilentlyContinue
        Remove-Variable -Scope Global -Name RealGit, RepairGitAsked, RepairFetchExit, RepairMergeBaseExit -ErrorAction SilentlyContinue
        foreach ($dir in $script:CopyDirs) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
    }

    Context 'mode' {
        It 'sends mode report by default, and only reads otherwise' {
            Initialize-Bff @(New-Result 'report' @(New-Communication $script:A) $script:A $true)

            Invoke-Script @{} | Out-Null

            $posts = @($global:RepairCalls | Where-Object Method -eq 'Post')
            $posts.Count | Should -Be 1
            $posts[0].Uri | Should -Be "$($script:Base)/api/admin/jobs/email-document-filing-alignment/runs"
            ($posts[0].Body | ConvertFrom-Json).mode | Should -Be 'report'
            ($posts[0].Body | ConvertFrom-Json).PSObject.Properties.Name | Should -Not -Contain 'afterId'
            $global:RepairCalls | Where-Object { $_.Method -eq 'Get' } | ForEach-Object { $_.Uri | Should -Be "$($script:Base)/api/admin/jobs/email-document-filing-alignment/status" }
        }

        It '-Apply sends mode apply once the exact typed confirmation is given, naming the checkout''s commit' {
            $copy = New-ScriptCopy -InACheckout
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy | Out-Null

            $posts = @($global:RepairCalls | Where-Object Method -eq 'Post')
            $posts.Count | Should -Be 1
            ($posts[0].Body | ConvertFrom-Json).mode | Should -Be 'apply'
        }

        It '-Apply confirmed with the blob SHA instead of the commit sends NOTHING' {
            $copy = New-ScriptCopy -InACheckout
            Initialize-Bff @(New-Result 'report' @() $null $true)
            $blob = [regex]::Match((Invoke-Script @{} $copy | Out-String), 'blob SHA: ([0-9a-f]{40})').Groups[1].Value
            $blob | Should -Not -BeNullOrEmpty
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($blob.Substring(0, 12))" } $copy } | Should -Throw '*not confirmed*'

            $global:RepairCalls.Count | Should -Be 0
        }

        It '-Apply without the typed confirmation sends NOTHING' {
            $copy = New-ScriptCopy -InACheckout
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)
            Mock Read-Host { 'yes' }

            { Invoke-Script @{ Apply = $true } $copy } | Should -Throw '*not confirmed*'
            { Invoke-Script @{ Apply = $true; ConfirmApply = 'APPLY' } $copy } | Should -Throw '*not confirmed*'

            $global:RepairCalls.Count | Should -Be 0
        }

        It 'prints its own git blob SHA at the start' {
            Initialize-Bff @(New-Result 'report' @() $null $true)

            $text = (Invoke-Script @{} | Out-String)

            $text | Should -Match 'git blob SHA: [0-9a-f]{40}'
        }
    }

    Context 'the checkout it runs from (issue #3877)' {
        It 'reads the commit of the script''s own checkout, whatever the current directory' {
            $copy = New-ScriptCopy -InACheckout
            Initialize-Bff @(New-Result 'report' @() $null $true)
            # The current directory is this repository (another commit): the copy's own checkout still decides.
            Push-Location $PSScriptRoot
            try { $text = (Invoke-Script @{} $copy | Out-String) } finally { Pop-Location }

            $text | Should -Match "commit: $($script:CopyCommit)"
            $script:CopyCommit | Should -Not -Be ([string](& git -C $PSScriptRoot rev-parse HEAD)).Trim()
            $full = Get-ChildItem $script:OutDir -Filter '*-full.json' | Get-Content -Raw | ConvertFrom-Json
            $full.scriptCommit | Should -Be $script:CopyCommit
        }

        It 'refuses, before any call, a copy that is in no git checkout: in report mode and with -Apply' {
            $copy = New-ScriptCopy
            Initialize-Bff @(New-Result 'report' @() $null $true)
            # The current directory IS a checkout (this repository): it must not stand in for the script's own.
            Push-Location $PSScriptRoot
            try {
                { Invoke-Script @{} $copy } | Should -Throw '*must be run from a git checkout of the deployed commit*'
                { Invoke-Script @{ Apply = $true; ConfirmApply = 'APPLY 000000000000' } $copy } | Should -Throw '*must be run from a git checkout*'
            } finally { Pop-Location }

            $global:RepairCalls.Count | Should -Be 0
        }

        It '-Apply from a commit on origin/master proceeds, after fetching origin master and asking about that commit' {
            $copy = New-ScriptCopy -InACheckout
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy | Out-Null

            @($global:RepairCalls | Where-Object Method -eq 'Post').Count | Should -Be 1
            @($global:RepairGitAsked | Where-Object { $_ -like '-C *repair-email-repo-* fetch origin master --quiet' }).Count | Should -Be 1
            @($global:RepairGitAsked | Where-Object { $_ -like "-C *repair-email-repo-* merge-base --is-ancestor $($script:CopyCommit) origin/master" }).Count |
                Should -Be 1
        }

        It 'refuses -Apply from a commit not on origin/master, before any call' {
            $copy = New-ScriptCopy -InACheckout
            $global:RepairMergeBaseExit = 1
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy } |
                Should -Throw '*is not on origin/master*'

            $global:RepairCalls.Count | Should -Be 0
        }

        It 'refuses -Apply when the merge check itself fails (fail closed), before any call' {
            $copy = New-ScriptCopy -InACheckout
            $global:RepairMergeBaseExit = 128
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy } |
                Should -Throw '*could not be checked*'

            $global:RepairCalls.Count | Should -Be 0
        }

        It 'refuses -Apply when origin/master cannot be fetched (fail closed), before any call; report mode fetches nothing and runs' {
            $copy = New-ScriptCopy -InACheckout
            $global:RepairFetchExit = 128
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy } |
                Should -Throw '*could not be fetched*'
            $global:RepairCalls.Count | Should -Be 0
            @($global:RepairGitAsked | Where-Object { $_ -like '*merge-base*' }).Count | Should -Be 0 -Because 'nothing is checked against a stale origin/master'

            $global:RepairGitAsked.Clear()
            Initialize-Bff @(New-Result 'report' @(New-Communication $script:A) $script:A $true)
            Invoke-Script @{} $copy | Out-Null
            @($global:RepairCalls | Where-Object Method -eq 'Post').Count | Should -Be 1
            $global:RepairGitAsked.Count | Should -Be 0 -Because 'report mode makes no origin check'
        }

        It 'refuses -Apply from a checkout with a change elsewhere (an untracked file, or a modified tracked file), before any call (round 6 item 5)' {
            # uac-r2 condition n: the WHOLE checkout must be clean, not only the script file.
            $copy = New-ScriptCopy -InACheckout
            $root = Split-Path (Split-Path $copy -Parent) -Parent
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)
            Set-Content -LiteralPath (Join-Path $root 'notes.txt') -Value 'untracked'

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy } |
                Should -Throw '*is not clean*'
            $global:RepairCalls.Count | Should -Be 0

            # A tracked file elsewhere, committed and then changed (the script itself untouched).
            & git -C $root add -A 2>&1 | Out-Null
            & git -C $root -c user.name=pester -c user.email= -c commit.gpgsign=false commit -q -m 'notes' 2>&1 | Out-Null
            $commit = ([string](& git -C $root rev-parse HEAD)).Trim()
            Add-Content -LiteralPath (Join-Path $root 'notes.txt') -Value 'changed'

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($commit.Substring(0, 12))" } $copy } |
                Should -Throw '*is not clean*'
            $global:RepairCalls.Count | Should -Be 0
            @($global:RepairGitAsked | Where-Object { $_ -like '*fetch*' }).Count | Should -Be 0 -Because 'refused before the origin check'
        }

        It '-Apply from a clean checkout holding other committed files, on origin/master, proceeds (round 6 item 5, must-not-fire)' {
            $copy = New-ScriptCopy -InACheckout
            $root = Split-Path (Split-Path $copy -Parent) -Parent
            Set-Content -LiteralPath (Join-Path $root 'notes.txt') -Value 'committed'
            & git -C $root add -A 2>&1 | Out-Null
            & git -C $root -c user.name=pester -c user.email= -c commit.gpgsign=false commit -q -m 'notes' 2>&1 | Out-Null
            $commit = ([string](& git -C $root rev-parse HEAD)).Trim()
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($commit.Substring(0, 12))" } $copy | Out-Null

            @($global:RepairCalls | Where-Object Method -eq 'Post').Count | Should -Be 1
            @($global:RepairGitAsked | Where-Object { $_ -like "*merge-base --is-ancestor $commit origin/master" }).Count | Should -Be 1
        }

        It 'refuses -Apply when the script has local changes against the commit, before any call' {
            $copy = New-ScriptCopy -InACheckout
            Add-Content -LiteralPath $copy -Value '# a local change'
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            { Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($script:CopyCommit.Substring(0, 12))" } $copy } |
                Should -Throw '*local changes*'

            $global:RepairCalls.Count | Should -Be 0
        }
    }

    Context 'the BFF only' {
        It 'never calls a Dataverse URL, and holds no Dataverse Web API address' {
            Initialize-Bff @(New-Result 'report' @(New-Communication $script:A) $script:A $true)

            Invoke-Script @{} | Out-Null

            $global:RepairCalls.Count | Should -BeGreaterThan 0
            foreach ($call in $global:RepairCalls) {
                $call.Uri | Should -Match '^https://bff\.example\.test/api/admin/jobs/email-document-filing-alignment/(runs|status)$'
                $call.Uri | Should -Not -Match 'dynamics|crm\d*\.|/api/data/'
            }
            (Get-Content $script:Script -Raw) | Should -Not -Match '/api/data/v|\.crm\d*\.dynamics\.com'
        }
    }

    Context 'paging' {
        It 'continues with afterId = resumeAfter until passComplete' {
            Initialize-Bff @(
                (New-Result 'report' @(New-Communication $script:A) $script:A $false),
                (New-Result 'report' @(New-Communication $script:B) $script:B $false),
                (New-Result 'report' @(New-Communication $script:C) $script:C $true))

            Invoke-Script @{} | Out-Null

            $bodies = @($global:RepairCalls | Where-Object Method -eq 'Post' | ForEach-Object { $_.Body | ConvertFrom-Json })
            $bodies.Count | Should -Be 3
            $bodies[0].PSObject.Properties.Name | Should -Not -Contain 'afterId'
            $bodies[1].afterId | Should -Be $script:A
            $bodies[2].afterId | Should -Be $script:B
            $full = Get-ChildItem $script:OutDir -Filter '*-full.json' | Get-Content -Raw | ConvertFrom-Json
            $full.runs | Should -Be 3
            $full.passComplete | Should -BeTrue
        }

        It 'fails a run that could not list the communications, and a pass that makes no progress' {
            Initialize-Bff @(New-Result 'report' @() $null $false @{ status = 'error'; enumerationFailed = $true })
            { Invoke-Script @{} } | Should -Throw '*not complete*'

            Initialize-Bff @((New-Result 'report' @() $script:A $false), (New-Result 'report' @() $script:A $false))
            { Invoke-Script @{} } | Should -Throw '*no progress*'
        }
    }

    Context 'the two files' {
        BeforeEach {
            Initialize-Bff @(
                (New-Result 'report' @(New-Communication $script:A) $script:A $false),
                (New-Result 'report' @(New-Communication $script:B) $script:B $true))
            Invoke-Script @{} | Out-Null
            $script:Summary = Get-ChildItem $script:OutDir -Filter '*-summary.md' | Get-Content -Raw
            $script:Full = Get-ChildItem $script:OutDir -Filter '*-full.json' | Get-Content -Raw | ConvertFrom-Json
        }

        It 'writes a counts-only summary with no GUID' {
            $guid = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}'
            "an id $($script:A) leaked" | Should -Match $guid   # the control: the pattern does fire on an id
            $script:Full | ConvertTo-Json -Depth 12 | Should -Match $guid   # and the full report does carry ids
            $script:Summary | Should -Not -BeNullOrEmpty
            $script:Summary | Should -Not -Match $guid
            $script:Summary | Should -Not -Match '@'
        }

        It 'summarises items a to e from the merged runs' {
            # two runs, each: D1 (.eml, matter + service request, external), D2 (attachment), D3 reshaped (attachment, external)
            $script:Summary | Should -Match '\| `sprk_matter` \| 2 \| 2 \| 2 \| 4 \|'
            $script:Summary | Should -Match '\| `sprk_relatedservicerequest` \| 2 \| 0 \| 0 \| 0 \|'
            $script:Summary | Should -Match 'no such veto'
            $script:Summary | Should -Match 'documents landing on a Restricted record: \*\*2\*\*'
            $script:Summary | Should -Match 'Invoice submission:\*\* communications skipped: \*\*4\*\*'
            $script:Summary | Should -Match 'Retry marker \(task 154\):\*\* communications skipped, left to the scheduled retry: \*\*6\*\*'
            $script:Summary | Should -Match 'left in all: \*\*12\*\*'
            $script:Summary | Should -Match '`ownerid` can change'
            $script:Summary | Should -Match 'cannot be known'
            $script:Summary | Should -Match 'documents whose file will move: \*\*4\*\*'
            $script:Summary | Should -Match 'service request in the same write: \*\*2\*\*'
            $script:Summary | Should -Match 'Contacts store no is-external flag'
        }

        It 'writes a full report with every count, the ids per outcome and the exact columns' {
            $script:Full.mode | Should -Be 'report'
            $script:Full.counts.perOutcome.wouldFill | Should -Be 6
            $script:Full.counts.perOutcome.wouldReshape | Should -Be 2
            $script:Full.counts.perTargetTable.sprk_matter.wouldFill | Should -Be 4
            $script:Full.ids.documentsPerOutcome.wouldFill | Should -Contain $script:D1
            $script:Full.ids.documentsPerOutcome.linkedOnly | Should -Contain $script:B
            $script:Full.columnsWritten.backfill | Should -Contain 'ownerid'
            $script:Full.columnsWritten.backfill | Should -Contain 'sprk_accesspermission'
            $script:Full.columnsWritten.backfill | Should -Contain 'sprk_relatedmatter'
            $script:Full.columnsWritten.backfill | Should -Contain 'sprk_relatedservicerequest'
            $script:Full.counts.enrichment.crossSecureContainer | Should -Be 2
            $script:Full.counts.ownerid.unknown | Should -Be 6
            $script:Full.scriptBlobSha | Should -Match '^[0-9a-f]{40}$'
        }
    }

    Context 'pending documents in retry markers (task 158 round 5e item 2, uac-r2 option b)' {
        BeforeEach {
            # One run: a marked communication whose marker lists 2 pending documents, 1 owned in the Secure Record unit.
            $marked = [ordered]@{ id = $script:C; skipped = 'marker'; markerPending = 'listed'; pending = 2; pendingOnSecure = 1
                pendingOnSecureUnknown = 0; createEntries = 3; targets = @(); stamp = @(); documents = @() }
            $pending = [ordered]@{ documents = 2; createEntries = 3; pendingOnSecure = 1; pendingOnSecureUnknown = 0
                pendingOnSecureLabel = 'pendingOnSecure (proxy: may over-count; a person may be needed)'; overflowMarkers = 0; unreadableMarkers = 0 }
            Initialize-Bff @((New-Result 'report' @($marked) $script:C $true @{ pending = $pending }))
            Invoke-Script @{} | Out-Null
            $script:Summary = Get-ChildItem $script:OutDir -Filter '*-summary.md' | Get-Content -Raw
            $script:Full = Get-ChildItem $script:OutDir -Filter '*-full.json' | Get-Content -Raw | ConvertFrom-Json
        }

        It 'shows the total, the per-communication counts and the labelled pendingOnSecure sub-count' {
            $script:Summary | Should -Match ([regex]::Escape('**Pending documents in those retry markers:** **2** (per communication: 2); pendingOnSecure (proxy: may over-count; a person may be needed): **1** (not known: 0)'))
            $script:Full.counts.pendingInRetryMarkers.documents | Should -Be 2
            $script:Full.counts.pendingInRetryMarkers.pendingOnSecure | Should -Be 1
            $script:Full.counts.pendingInRetryMarkers.pendingOnSecureLabel | Should -Be 'pendingOnSecure (proxy: may over-count; a person may be needed)'
            $script:Full.ids.pendingByCommunication.$($script:C).pending | Should -Be 2
            $script:Full.ids.pendingByCommunication.$($script:C).pendingOnSecure | Should -Be 1
        }

        It 'shows the unfiled-at-create entries apart, never in pendingOnSecure (round 5f item 1)' {
            $script:Summary | Should -Match ([regex]::Escape('(not known: 0); unfiled-at-create entries (documents created unfiled that the retry files; never in pendingOnSecure): **3**.'))
            $script:Full.counts.pendingInRetryMarkers.createEntries | Should -Be 3
            $script:Full.counts.pendingInRetryMarkers.pendingOnSecure | Should -Be 1
            $script:Full.ids.pendingByCommunication.$($script:C).createEntries | Should -Be 3
        }
    }

    Context 'pending documents on a Restricted record (task 158 round 6 item 3, uac-r2)' {
        BeforeEach {
            # One run: a marked communication whose marker lists 3 pending documents, 1 filed to an effectively Restricted record
            # and 1 whose records could not be read.
            $marked = [ordered]@{ id = $script:C; skipped = 'marker'; markerPending = 'listed'; pending = 3; pendingOnSecure = 0
                pendingOnSecureUnknown = 0; pendingOnRestricted = 1; pendingOnRestrictedUnknown = 1; createEntries = 0; targets = @()
                stamp = @(); documents = @() }
            $pending = [ordered]@{ documents = 3; createEntries = 0; pendingOnSecure = 0; pendingOnSecureUnknown = 0
                pendingOnSecureLabel = 'pendingOnSecure (proxy: may over-count; a person may be needed)'; pendingOnRestricted = 1
                pendingOnRestrictedUnknown = 1; pendingOnRestrictedLabel = 'pendingOnRestricted (proxy: may over-count; a person may be needed)'
                overflowMarkers = 0; unreadableMarkers = 0 }
            Initialize-Bff @((New-Result 'report' @($marked) $script:C $true @{ pending = $pending }))
            Invoke-Script @{} | Out-Null
            $script:Summary = Get-ChildItem $script:OutDir -Filter '*-summary.md' | Get-Content -Raw
            $script:Full = Get-ChildItem $script:OutDir -Filter '*-full.json' | Get-Content -Raw | ConvertFrom-Json
        }

        It 'shows the labelled pendingOnRestricted sub-count and its not-known bucket in the summary and the full report' {
            $script:Summary | Should -Match ([regex]::Escape('pendingOnRestricted (proxy: may over-count; a person may be needed): **1** (not known: 1)'))
            $script:Full.counts.pendingInRetryMarkers.pendingOnRestricted | Should -Be 1
            $script:Full.counts.pendingInRetryMarkers.pendingOnRestrictedUnknown | Should -Be 1
            $script:Full.counts.pendingInRetryMarkers.pendingOnRestrictedLabel | Should -Be 'pendingOnRestricted (proxy: may over-count; a person may be needed)'
            $script:Full.ids.pendingByCommunication.$($script:C).pendingOnRestricted | Should -Be 1
            $script:Full.ids.pendingByCommunication.$($script:C).pendingOnRestrictedUnknown | Should -Be 1
        }
    }
}
