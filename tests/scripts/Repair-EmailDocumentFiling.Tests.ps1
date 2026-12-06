# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Repair-EmailDocumentFiling.Tests.ps1
# ---------------------------------------------------------------------------
# spaarkeai-word-add-in-r1 task 158 part 2D: scripts/Repair-EmailDocumentFiling.ps1 drives the BFF's email-document filing manual run
# (POST /api/admin/jobs/email-document-filing-alignment/runs, polled on the status route) and writes two report files. These tests
# prove, with no live call (az and Invoke-RestMethod are mocked):
#   1. the default run sends mode 'report'; -Apply sends mode 'apply' and only after the typed confirmation;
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

    function script:Invoke-Script([hashtable] $Parameters) {
        $out = Join-Path ([IO.Path]::GetTempPath()) ('repair-email-' + [guid]::NewGuid().ToString('N'))
        $script:OutDir = $out
        $splat = @{ BffBaseUrl = $script:Base; BffApiClientId = 'fake-client-id'; OutputPath = $out }
        foreach ($k in $Parameters.Keys) { $splat[$k] = $Parameters[$k] }
        $information = & $script:Script @splat 6>&1
        return $information
    }
}

Describe 'Repair-EmailDocumentFiling.ps1' {
    BeforeEach {
        Mock Start-Sleep { }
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
        Remove-Item function:global:az -ErrorAction SilentlyContinue
        Remove-Variable -Scope Global -Name RepairCalls, RepairQueue, RepairCurrent, RepairRunSeq -ErrorAction SilentlyContinue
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

        It '-Apply sends mode apply once the exact typed confirmation is given' {
            Initialize-Bff @(New-Result 'report' @() $null $true)
            $real = [regex]::Match((Invoke-Script @{} | Out-String), 'blob SHA: ([0-9a-f]{40})').Groups[1].Value
            $real | Should -Not -BeNullOrEmpty
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)

            Invoke-Script @{ Apply = $true; ConfirmApply = "APPLY $($real.Substring(0, 12))" } | Out-Null

            $posts = @($global:RepairCalls | Where-Object Method -eq 'Post')
            $posts.Count | Should -Be 1
            ($posts[0].Body | ConvertFrom-Json).mode | Should -Be 'apply'
        }

        It '-Apply without the typed confirmation sends NOTHING' {
            Initialize-Bff @(New-Result 'apply' @(New-Communication $script:A) $script:A $true)
            Mock Read-Host { 'yes' }

            { Invoke-Script @{ Apply = $true } } | Should -Throw '*not confirmed*'
            { Invoke-Script @{ Apply = $true; ConfirmApply = 'APPLY' } } | Should -Throw '*not confirmed*'

            $global:RepairCalls.Count | Should -Be 0
        }

        It 'prints its own git blob SHA at the start' {
            Initialize-Bff @(New-Result 'report' @() $null $true)

            $text = (Invoke-Script @{} | Out-String)

            $text | Should -Match 'git blob SHA: [0-9a-f]{40}'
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
}
