# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Repair-EmailDocumentFiling.Unconfirmed.Tests.ps1
# ---------------------------------------------------------------------------
# spaarkeai-word-add-in-r1 task 158 part 3b, owner ruling 1 ("only Resolved is confirmed"): the BFF's manual run skips every
# communication that is not Resolved and counts each status on its own. scripts/Repair-EmailDocumentFiling.ps1 merges those counts
# across runs and writes each one to BOTH files: the full report (counts and the skipped ids per status) and the counts-only summary
# (numbers only). No live call: az and Invoke-RestMethod are mocked.
# ---------------------------------------------------------------------------

BeforeAll {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $repoRoot 'scripts/Repair-EmailDocumentFiling.ps1'
    $script:Base = 'https://bff.example.test'
    $script:Pending = '15415415-0000-4000-8000-000000000c01'
    $script:Ambiguous = '15415415-0000-4000-8000-000000000c02'
    $script:NoStatus = '15415415-0000-4000-8000-000000000c03'

    function global:az { $global:LASTEXITCODE = 0; return 'fake-token' }

    function script:New-Result([object[]] $Communications, [string] $ResumeAfter, [bool] $Complete) {
        return [ordered]@{
            status = 'ok'; mode = 'report'; manual = $true; passComplete = $Complete; enumerationFailed = $false
            resumeAfter = $ResumeAfter; examined = @($Communications).Count; failed = 0; failedCommunications = @()
            skips = [ordered]@{ suggested = 1; pendingReview = 2; unresolved = 3; ambiguous = 4; noStatus = 5; otherStatus = 0
                notEmail = 0; submission = 0; marker = 0; listingTooLarge = 0 }
            stamp = [ordered]@{ stamped = 0; wouldStamp = 0; conflict = 0; failed = 0; skippedSubmission = 0; listingTooLarge = 0 }
            backfill = [ordered]@{ filled = 0; wouldFill = 0; reshaped = 0; wouldReshape = 0; leftEqual = 0; leftFiled = 0; linkedOnly = 0
                heldSecureExit = 0; conflict = 0; failed = 0; indexRefreshesPending = 0 }
            enrichment = [ordered]@{ external = 0; externalUnknown = 0; restrictedTarget = 0; restrictedUnknown = 0
                crossSecureContainer = 0; willRelocate = 0; containerUndecided = 0; noFile = 0
                definitions = [ordered]@{ externalPath = 'e'; restricted = 'r'; container = 'c' } }
            communications = $Communications
        }
    }

    function script:Skipped([string] $Id, [string] $Why) {
        return [ordered]@{ id = $Id; skipped = $Why; targets = @(); stamp = @(); documents = @() }
    }
}

Describe 'Repair-EmailDocumentFiling.ps1: unconfirmed statuses (ruling 1)' {
    BeforeEach {
        Mock Start-Sleep { }
        $global:UnconfirmedQueue = New-Object System.Collections.Generic.Queue[object]
        $global:UnconfirmedQueue.Enqueue((New-Result @((Skipped $script:Pending 'pendingReview'), (Skipped $script:Ambiguous 'ambiguous')) $script:Ambiguous $false))
        $global:UnconfirmedQueue.Enqueue((New-Result @(Skipped $script:NoStatus 'noStatus') $script:NoStatus $true))
        $global:UnconfirmedCurrent = $null
        Mock Invoke-RestMethod {
            if ($Method -eq 'Post') {
                $global:UnconfirmedCurrent = $global:UnconfirmedQueue.Dequeue()
                return [pscustomobject]@{ runId = 'run-x'; status = 'Running' }
            }
            $json = $global:UnconfirmedCurrent | ConvertTo-Json -Depth 12 -Compress
            return ([pscustomobject]@{ recentRuns = @([pscustomobject]@{ runId = 'run-x'; status = 'Succeeded'; resultJson = $json }) })
        }

        $script:OutDir = Join-Path ([IO.Path]::GetTempPath()) ('repair-email-' + [guid]::NewGuid().ToString('N'))
        & $script:Script -BffBaseUrl $script:Base -BffApiClientId 'fake-client-id' -OutputPath $script:OutDir 6>&1 | Out-Null
        $script:Summary = Get-ChildItem $script:OutDir -Filter '*-summary.md' | Get-Content -Raw
        $script:Full = Get-ChildItem $script:OutDir -Filter '*-full.json' | Get-Content -Raw | ConvertFrom-Json
    }

    AfterAll {
        Remove-Item -Path Function:\az -ErrorAction SilentlyContinue # (function:global:az does not remove it)
        Remove-Variable -Scope Global -Name UnconfirmedQueue, UnconfirmedCurrent -ErrorAction SilentlyContinue
    }

    It 'sums each status on its own across the runs in the full report' {
        $s = $script:Full.counts.skippedCommunications
        $s.suggested | Should -Be 2
        $s.pendingReview | Should -Be 4
        $s.unresolved | Should -Be 6
        $s.ambiguous | Should -Be 8
        $s.noStatus | Should -Be 10
        $s.otherStatus | Should -Be 0
    }

    It 'lists the skipped ids under their own status' {
        $ids = $script:Full.ids.skippedCommunications
        @($ids.pendingReview) | Should -Be @($script:Pending)
        @($ids.ambiguous) | Should -Be @($script:Ambiguous)
        @($ids.noStatus) | Should -Be @($script:NoStatus)
        @($ids.suggested).Count | Should -Be 0
    }

    It 'counts each status separately in the counts-only summary, with no id' {
        $script:Summary | Should -Match 'Suggested \*\*2\*\*; Pending Review \*\*4\*\*; Unresolved \*\*6\*\*; Ambiguous \*\*8\*\*; no status \*\*10\*\*; another status value \*\*0\*\*'
        $script:Summary | Should -Not -Match '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}'
    }
}
