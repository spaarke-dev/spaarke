#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Backfill the filing of existing email documents (spaarkeai-word-add-in-r1 task 158 part 2D): drives the BFF's
    `email-document-filing-alignment` manual run — report (dry run) by default, -Apply to write — and writes two report files.

.DESCRIPTION
    Email documents (the .eml archive, its attachments and the documents saved under it) follow their communication's filing
    from task 154 on. The documents of communications filed BEFORE that stay filed to nothing. This script asks the BFF to
    report (or, with -Apply, to do) the backfill for them. IT DECIDES NOTHING and calls NO Dataverse API: the rules, the writes
    and the reads are the BFF's (EmailDocumentFilingMirror.StampArchiveChildrenAsync and BackfillAsync, run by the job
    `email-document-filing-alignment`). The script only
      - gets a token for the BFF (az account get-access-token --resource api://<BFF_API_CLIENT_ID>),
      - POSTs /api/admin/jobs/email-document-filing-alignment/runs ({ mode, afterId }), polls
        /api/admin/jobs/email-document-filing-alignment/status for the run's ResultJson, and repeats with afterId = resumeAfter
        until a run reports passComplete,
      - merges the runs and writes two files under -OutputPath:
          1. the FULL REPORT (JSON, for uac-r2): every count per target table and per outcome, the skips, the stamp counts, the
             external / Restricted / container findings, the ids per outcome and the exact columns a write changes;
          2. the COUNTS-ONLY SUMMARY (markdown, for spa-r4): numbers only, no ids and no names.

    WHAT THE BACKFILL DOES (owner rulings 2026-12-06): fill EMPTY only. A document filed to no record gets its communication's
    filing; one filed to exactly the communication's records gets the create-path columns; every other document is left. A
    hand-linked document (linked to a communication with no email archive, archive parent or email source type) is never
    written. A communication that is not Resolved (Suggested, Pending Review, Unresolved, Ambiguous or no status; each counted), carries the retry marker, is no email, or has an invoice-submission document is
    skipped and counted. For a communication skipped for its retry marker, the report counts the pending documents the marker
    lists, per communication and in total, and of them pendingOnSecure (proxy: may over-count; a person may be needed): those
    owned in the Secure Record business unit, which the scheduled retry (no person) may not be able to move (the BFF reads
    them; nothing is written), and pendingOnRestricted (proxy: may over-count; a person may be needed): those filed to an
    effectively Restricted record, which the scheduled retry holds for a person. A document saved under an .eml archive with no
    communication link is linked to its communication.
    A write can change the document's owner (a Secure team or the parents' team) and the file may move containers afterwards
    (the relocator moves it); the report counts both.

    SAFETY MODEL
      - Report is the DEFAULT: a run with neither -Apply nor anything else sends mode 'report' and writes nothing.
      - RUN IT FROM A GIT CHECKOUT OF THE DEPLOYED COMMIT. The script identifies itself by the commit of the checkout it sits
        in: `git -C <the script's repo root> rev-parse HEAD`, where the repo root is found from the script's own folder, so the
        current directory does not matter. A copy of the script outside a git checkout is refused, in every mode, before any
        call. It prints that commit (and its own git blob SHA) first.
      - -Apply runs ONLY FROM A CLEAN CHECKOUT OF A COMMIT ON origin/master (an Apply never runs from an unmerged branch), and
        is confirmed with `APPLY <first 12 characters of the commit>` (-ConfirmApply, or typed at the prompt); the owner's
        Apply go is for that exact commit. Before any call, -Apply is refused when:
          - the script has local changes against the commit (the commit would not name the script that runs);
          - the checkout is not clean anywhere (`git -C <root> status --porcelain` lists a change or an untracked file, or
            cannot be read);
          - the commit is not on origin/master (`git -C <root> fetch origin master --quiet`, then
            `git -C <root> merge-base --is-ancestor <commit> origin/master`);
          - origin/master cannot be fetched or the check cannot be made (fail closed).
        Report mode makes none of these checks and fetches nothing.
      - The BFF's manual run writes only when EmailDocumentFilingAlignment:WritesEnabled is exactly true on the app (absent
        or unparsable = off); otherwise -Apply is answered 409 writes_disabled.
      - Idempotent and resumable: every step is keyed on observed state in the BFF; a re-run changes nothing already done.
      - A run that could not list the communications, or a pass that stops making progress, is an error, never "complete".

.PARAMETER BffBaseUrl
    The BFF's base URL (HOST ONLY, no /api), e.g. https://spe-api-dev-67e2xz.azurewebsites.net

.PARAMETER BffApiClientId
    The BFF API's application (client) id. The token is minted with `az account get-access-token --resource
    api://<BffApiClientId>`, so the Azure CLI login must be a user the BFF's SystemAdmin policy admits. Defaults to the
    BFF_API_CLIENT_ID environment variable.

.PARAMETER Apply
    Write. Runs only from a clean checkout of a commit on origin/master, and needs the typed confirmation (see -ConfirmApply).

.PARAMETER ConfirmApply
    The typed confirmation for -Apply: "APPLY <first 12 characters of the checkout's commit>". Without it the script asks.

.PARAMETER OutputPath
    Where the two report files go (default .\email-document-filing-<timestamp>).

.PARAMETER MaxRuns
    Safety cap on the number of runs of one pass (default 200).

.EXAMPLE
    .\Repair-EmailDocumentFiling.ps1 -BffBaseUrl https://spe-api-dev-67e2xz.azurewebsites.net -BffApiClientId <id>

.EXAMPLE
    .\Repair-EmailDocumentFiling.ps1 -BffBaseUrl https://spe-api-dev-67e2xz.azurewebsites.net -BffApiClientId <id> `
        -Apply -ConfirmApply "APPLY 0123456789ab"

.NOTES
    Must be run from a git checkout of the deployed commit (issue #3877); see SAFETY MODEL.
    Task note: projects/spaarkeai-word-add-in-r1/notes/158-notes.md. Live runs are manual gates (the main session runs them).
    The job runs on the App Service instance that serves the request; run it against a single-instance app (dev).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $BffBaseUrl,
    [string] $BffApiClientId = $env:BFF_API_CLIENT_ID,
    [switch] $Apply,
    [string] $ConfirmApply,
    [string] $OutputPath,
    [int] $MaxRuns = 200
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$JobId = 'email-document-filing-alignment'
$base = $BffBaseUrl.TrimEnd('/')
$mode = if ($Apply) { 'apply' } else { 'report' }
$Outcomes = 'filled', 'wouldFill', 'reshaped', 'wouldReshape', 'leftEqual', 'leftFiled', 'linkedOnly', 'heldSecureExit', 'conflict', 'failed'
$WrittenOutcomes = 'filled', 'wouldFill', 'reshaped', 'wouldReshape'
# Task 158 round 5e (item 2, uac-r2 option b): the label of the pending-on-secure sub-count, as the BFF names it.
$PendingOnSecureLabel = 'pendingOnSecure (proxy: may over-count; a person may be needed)'
# Task 158 round 6 (item 3, uac-r2): the label of the pending-on-Restricted sub-count, as the BFF names it.
$PendingOnRestrictedLabel = 'pendingOnRestricted (proxy: may over-count; a person may be needed)'
$TypedRootColumns = 'sprk_matter', 'sprk_project', 'sprk_workassignment', 'sprk_relatedmatter', 'sprk_relatedproject', 'sprk_relatedworkassignment'
$SummaryColumns = 'sprk_matter', 'sprk_project', 'sprk_workassignment', 'sprk_invoice', 'sprk_relatedmatter', 'sprk_relatedproject',
    'sprk_relatedworkassignment', 'sprk_relatedinvoice', 'sprk_relatedevent', 'sprk_relatedorganization', 'sprk_relatedcontact',
    'sprk_relatedservicerequest'

function Get-ScriptRepoRoot {
    # The root of the git checkout this script sits in, found from the script's own folder (never the current directory).
    # No checkout: refused, so the commit printed and confirmed always names the script that runs (issue #3877).
    $root = $null
    try {
        $out = & git -C $PSScriptRoot rev-parse --show-toplevel 2>$null
        if ($LASTEXITCODE -eq 0 -and $out) { $root = ([string]$out).Trim() }
    } catch { $root = $null }
    if (-not $root) {
        throw "Repair-EmailDocumentFiling.ps1 must be run from a git checkout of the deployed commit; no git repository was found at '$PSScriptRoot' (or git is not installed). Nothing was sent."
    }
    return $root
}

function Assert-CommitOnOriginMaster([string] $Root, [string] $Commit) {
    # uac-r2 (2026-12-07): an Apply never runs from an unmerged branch. Fail closed: a failed fetch or check refuses.
    & git -C $Root fetch origin master --quiet 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Apply refused: origin/master could not be fetched (git fetch origin master exited $LASTEXITCODE), so commit $Commit cannot be checked as merged. Nothing was sent."
    }
    & git -C $Root merge-base --is-ancestor $Commit origin/master 2>$null | Out-Null
    $code = $LASTEXITCODE
    if ($code -eq 1) {
        throw "Apply refused: commit $Commit is not on origin/master. Apply runs only from a clean checkout of a commit on origin/master. Nothing was sent."
    }
    if ($code -ne 0) {
        throw "Apply refused: whether commit $Commit is on origin/master could not be checked (git merge-base exited $code). Nothing was sent."
    }
}

function Get-ScriptIdentity([string] $Root) {
    # The checkout's commit (what the owner's Apply go names), this file's git blob SHA, and whether this file differs from
    # that commit. Every git call names the repo root, so the current directory does not matter.
    $commit = ([string](& git -C $Root rev-parse HEAD 2>$null)).Trim()
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') {
        throw "The checkout at '$Root' has no commit (git rev-parse HEAD failed). Run from a checkout of the deployed commit. Nothing was sent."
    }
    $blob = ([string](& git -C $Root hash-object $PSCommandPath 2>$null)).Trim()
    if ($LASTEXITCODE -ne 0 -or $blob -notmatch '^[0-9a-f]{40}$') { $blob = $null }
    $changes = & git -C $Root status --porcelain -- $PSCommandPath 2>$null
    $modified = ($LASTEXITCODE -ne 0) -or [bool]$changes
    # Task 158 round 6 (item 5, uac-r2 condition n): -Apply needs the WHOLE checkout clean, not only this file — any tracked change
    # or untracked file anywhere in it (git status --porcelain not empty), or a status that cannot be read, is not clean.
    $anywhere = & git -C $Root status --porcelain 2>$null
    $dirty = ($LASTEXITCODE -ne 0) -or [bool]$anywhere
    return [pscustomobject]@{ Commit = $commit; BlobSha = $blob; Modified = $modified; Dirty = $dirty }
}

function Get-BffToken {
    if (-not $BffApiClientId) { throw 'Set -BffApiClientId (or the BFF_API_CLIENT_ID environment variable).' }
    $token = az account get-access-token --resource "api://$BffApiClientId" --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0 -or -not $token) { throw "Could not get a token for api://$BffApiClientId (az login as a SystemAdmin user)." }
    return $token
}

function Invoke-Bff([string] $Method, [string] $Path, $Body = $null) {
    $headers = @{ Authorization = "Bearer $(Get-BffToken)" }
    $arguments = @{ Method = $Method; Uri = "$base$Path"; Headers = $headers }
    if ($null -ne $Body) {
        $arguments.ContentType = 'application/json'
        $arguments.Body = ($Body | ConvertTo-Json -Compress)
    }
    return Invoke-RestMethod @arguments
}

function Invoke-OneRun([string] $AfterId) {
    $body = @{ mode = $mode }
    if ($AfterId) { $body.afterId = $AfterId }
    $trigger = Invoke-Bff 'Post' "/api/admin/jobs/$JobId/runs" $body
    $runId = $trigger.runId
    for ($i = 0; $i -lt 360; $i++) {
        Start-Sleep -Seconds 5
        $status = Invoke-Bff 'Get' "/api/admin/jobs/$JobId/status"
        $run = @($status.recentRuns) | Where-Object { $_ -and $_.runId -eq $runId } | Select-Object -First 1
        if ($run -and $run.status -ne 'InProgress') {
            if (-not $run.resultJson) { throw "Run $runId ended '$($run.status)' with no report: $($run.errorMessage)" }
            return ($run.resultJson | ConvertFrom-Json)
        }
    }
    throw "Run $runId did not finish within 30 minutes."
}

function Get-Prop($Object, [string] $Name, $Default = $null) {
    if ($null -ne $Object -and $null -ne $Object.PSObject.Properties[$Name]) { return $Object.$Name }
    return $Default
}

function New-Counter { return [ordered]@{} }

function Add-Count($Counter, [string] $Key, [int] $By = 1) {
    if (-not $Counter.Contains($Key)) { $Counter[$Key] = 0 }
    $Counter[$Key] += $By
}

function Merge-Runs($Runs) {
    # THE merge: sums each run's totals and walks each run's per-document detail (ids only).
    $m = [ordered]@{
        runs = 0; examined = 0; failed = 0
        skips = [ordered]@{ suggested = 0; pendingReview = 0; unresolved = 0; ambiguous = 0; noStatus = 0; otherStatus = 0; notEmail = 0; submission = 0; marker = 0; listingTooLarge = 0 }
        stamp = [ordered]@{ stamped = 0; wouldStamp = 0; conflict = 0; failed = 0; skippedSubmission = 0; listingTooLarge = 0 }
        backfill = [ordered]@{ filled = 0; wouldFill = 0; reshaped = 0; wouldReshape = 0; leftEqual = 0; leftFiled = 0; linkedOnly = 0
            heldSecureExit = 0; conflict = 0; failed = 0; indexRefreshesPending = 0 }
        enrichment = [ordered]@{ external = 0; externalUnknown = 0; restrictedTarget = 0; restrictedUnknown = 0
            crossSecureContainer = 0; willRelocate = 0; containerUndecided = 0; noFile = 0 }
        definitions = $null
        pending = [ordered]@{ documents = 0; createEntries = 0; pendingOnSecure = 0; pendingOnSecureUnknown = 0; pendingOnRestricted = 0
            pendingOnRestrictedUnknown = 0; overflowMarkers = 0; unreadableMarkers = 0 }
        pendingByCommunication = [ordered]@{}
        ids = [ordered]@{}
        stampIds = [ordered]@{}
        skippedCommunications = [ordered]@{}
        failedCommunications = New-Object System.Collections.Generic.List[string]
        perTable = [ordered]@{}
        perColumn = [ordered]@{}
        columnsWritten = New-Object System.Collections.Generic.HashSet[string]
        owner = [ordered]@{ changed = 0; unchanged = 0; unknown = 0 }
        gainsTypedRootAndServiceRequest = 0
        passComplete = $false
    }
    foreach ($o in $Outcomes) { $m.ids[$o] = New-Object System.Collections.Generic.List[string] }
    foreach ($o in 'stamped', 'wouldStamp', 'conflict', 'failed') { $m.stampIds[$o] = New-Object System.Collections.Generic.List[string] }
    foreach ($o in @($m.skips.Keys)) { $m.skippedCommunications[$o] = New-Object System.Collections.Generic.List[string] }

    foreach ($r in $Runs) {
        $m.runs++
        $m.examined += [int]$r.examined
        $m.failed += [int]$r.failed
        foreach ($id in @($r.failedCommunications)) { if ($id) { $m.failedCommunications.Add([string]$id) } }
        foreach ($k in @($m.skips.Keys)) { $m.skips[$k] += [int](Get-Prop $r.skips $k 0) }
        foreach ($k in @($m.stamp.Keys)) { $m.stamp[$k] += [int](Get-Prop $r.stamp $k 0) }
        foreach ($k in @($m.backfill.Keys)) { $m.backfill[$k] += [int](Get-Prop $r.backfill $k 0) }
        foreach ($k in @($m.enrichment.Keys)) { $m.enrichment[$k] += [int](Get-Prop $r.enrichment $k 0) }
        $runPending = Get-Prop $r 'pending'
        foreach ($k in @($m.pending.Keys)) { $m.pending[$k] += [int](Get-Prop $runPending $k 0) }
        if ($r.enrichment -and $r.enrichment.definitions) { $m.definitions = $r.enrichment.definitions }
        $m.passComplete = [bool]$r.passComplete

        foreach ($c in @($r.communications)) {
            if (-not $c) { continue }
            $skipped = Get-Prop $c 'skipped'
            if ($skipped) { $m.skippedCommunications[$skipped].Add([string]$c.id) }
            if (Get-Prop $c 'listingTooLarge') { $m.skippedCommunications['listingTooLarge'].Add([string]$c.id) }
            $markerPending = Get-Prop $c 'markerPending'
            if ($markerPending) {
                $m.pendingByCommunication[[string]$c.id] = [ordered]@{
                    markerPending = $markerPending
                    pending = Get-Prop $c 'pending'
                    pendingOnSecure = Get-Prop $c 'pendingOnSecure'
                    pendingOnSecureUnknown = Get-Prop $c 'pendingOnSecureUnknown'
                    pendingOnRestricted = Get-Prop $c 'pendingOnRestricted'
                    pendingOnRestrictedUnknown = Get-Prop $c 'pendingOnRestrictedUnknown'
                    createEntries = Get-Prop $c 'createEntries'
                }
            }
            foreach ($s in @(Get-Prop $c 'stamp' @())) { if ($s) { $m.stampIds[$s.outcome].Add([string]$s.id) } }
            foreach ($d in @(Get-Prop $c 'documents' @())) {
                if (-not $d) { continue }
                $m.ids[$d.outcome].Add([string]$d.id)
                $table = Get-Prop $d 'table' '(none)'
                if (-not $m.perTable.Contains($table)) { $m.perTable[$table] = [ordered]@{}; foreach ($o in $Outcomes) { $m.perTable[$table][$o] = 0 } }
                $m.perTable[$table][$d.outcome]++
                if ($WrittenOutcomes -notcontains $d.outcome) { continue }

                $columns = @(Get-Prop $d 'columns' @())
                foreach ($col in $columns) { [void]$m.columnsWritten.Add([string]$col) }
                $isFill = $d.outcome -in 'filled', 'wouldFill'
                $isEml = [bool](Get-Prop $d 'eml' $false)
                $external = @(Get-Prop $d 'externalColumns' @())
                foreach ($col in $columns) {
                    if (-not $m.perColumn.Contains($col)) {
                        $m.perColumn[$col] = [ordered]@{ filledEml = 0; filledAttachment = 0; reshaped = 0; external = 0 }
                    }
                    if ($isFill) { if ($isEml) { $m.perColumn[$col].filledEml++ } else { $m.perColumn[$col].filledAttachment++ } }
                    else { $m.perColumn[$col].reshaped++ }
                    if ($external -contains $col) { $m.perColumn[$col].external++ }
                }
                switch (Get-Prop $d 'owner' 'unknown') {
                    'changed' { $m.owner.changed++ }
                    'unchanged' { $m.owner.unchanged++ }
                    default { $m.owner.unknown++ }
                }
                $typed = @($columns | Where-Object { $TypedRootColumns -contains $_ }).Count -gt 0
                if ($isFill -and $typed -and [bool](Get-Prop $d 'setsRelatedServiceRequest' $false)) { $m.gainsTypedRootAndServiceRequest++ }
            }
        }
    }
    return $m
}

function New-FullReport($M, [string] $Sha, [string] $Commit) {
    $perOutcome = [ordered]@{}
    foreach ($o in $Outcomes) { $perOutcome[$o] = $M.backfill[$o] }
    $written = @($M.columnsWritten | Sort-Object) + @('ownerid', 'sprk_accesspermission') | Select-Object -Unique
    return [ordered]@{
        mode = $mode
        scriptCommit = $Commit
        scriptBlobSha = $Sha
        runs = $M.runs
        communicationsExamined = $M.examined
        communicationsFailed = $M.failed
        passComplete = $M.passComplete
        counts = [ordered]@{
            perOutcome = $perOutcome
            perTargetTable = $M.perTable
            perTargetColumn = $M.perColumn
            skippedCommunications = $M.skips
            pendingInRetryMarkers = [ordered]@{
                documents = $M.pending.documents
                createEntries = $M.pending.createEntries
                pendingOnSecure = $M.pending.pendingOnSecure
                pendingOnSecureLabel = $PendingOnSecureLabel
                pendingOnSecureUnknown = $M.pending.pendingOnSecureUnknown
                pendingOnRestricted = $M.pending.pendingOnRestricted
                pendingOnRestrictedLabel = $PendingOnRestrictedLabel
                pendingOnRestrictedUnknown = $M.pending.pendingOnRestrictedUnknown
                overflowMarkers = $M.pending.overflowMarkers
                unreadableMarkers = $M.pending.unreadableMarkers
            }
            stamp = $M.stamp
            indexRefreshesPending = $M.backfill.indexRefreshesPending
            enrichment = [ordered]@{
                external = $M.enrichment.external; externalUnknown = $M.enrichment.externalUnknown
                restrictedTarget = $M.enrichment.restrictedTarget; restrictedUnknown = $M.enrichment.restrictedUnknown
                crossSecureContainer = $M.enrichment.crossSecureContainer; willRelocate = $M.enrichment.willRelocate
                containerUndecided = $M.enrichment.containerUndecided; noFile = $M.enrichment.noFile
            }
            ownerid = $M.owner
            documentsGainingATypedRootAndAServiceRequestLink = $M.gainsTypedRootAndServiceRequest
        }
        definitions = $M.definitions
        ids = [ordered]@{
            documentsPerOutcome = $M.ids
            stampPerOutcome = $M.stampIds
            skippedCommunications = $M.skippedCommunications
            pendingByCommunication = $M.pendingByCommunication
            failedCommunications = $M.failedCommunications
        }
        columnsWritten = [ordered]@{
            backfill = $written
            note = "The union of the columns each filled or reshaped document's write sets or clears, plus ownerid (the document's owner can change: " +
                'Unknown in report mode, read around the write in apply mode) and sprk_accesspermission (the restamp that follows each write). ' +
                'The parent-only child stamp writes sprk_relatedcommunication only.'
            stamp = @('sprk_relatedcommunication')
        }
    }
}

function New-Summary($M) {
    $mdHeader = if ($mode -eq 'apply') { 'filled' } else { 'would be filled' }
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('# Email document filing backfill: counts only')
    $lines.Add('')
    $lines.Add("Mode: **$mode**. Communications covered: $($M.examined) (runs: $($M.runs); pass complete: $($M.passComplete)). Numbers only: no ids, no names.")
    $lines.Add('')
    $lines.Add('## a. Documents by target column')
    $lines.Add('')
    $lines.Add("A document that $mdHeader gains a record in each column its write sets. Split by .eml archive and attachment (an attachment is any other email document). The reshaped column counts documents that already held the communication's records in other columns and are moved to the create-path columns.")
    $lines.Add('')
    $lines.Add("| Column | $mdHeader (.eml) | $mdHeader (attachment) | reshaped | on a record with an external path (b) |")
    $lines.Add('|---|---:|---:|---:|---:|')
    foreach ($col in ($SummaryColumns + @($M.perColumn.Keys | Where-Object { $SummaryColumns -notcontains $_ } | Sort-Object))) {
        $c = if ($M.perColumn.Contains($col)) { $M.perColumn[$col] } else { [ordered]@{ filledEml = 0; filledAttachment = 0; reshaped = 0; external = 0 } }
        $lines.Add("| ``$col`` | $($c.filledEml) | $($c.filledAttachment) | $($c.reshaped) | $($c.external) |")
    }
    $lines.Add('')
    $lines.Add('## b. External path')
    $lines.Add('')
    $lines.Add("A record has an external path today when it is a matter, project or work assignment with at least one active external access grant, or a service request whose requester holds at least one active external grant. Contacts store no is-external flag, so holding an active grant is what makes a contact external here. A document counts when any record its write sets has such a path. Documents with an external path: **$($M.enrichment.external)** (not known: $($M.enrichment.externalUnknown)).")
    $lines.Add('')
    $lines.Add('## c. Held back')
    $lines.Add('')
    $lines.Add("- **Restricted:** the code has no such veto: a document is written whatever its target's access permission. For information, documents landing on a Restricted record: **$($M.enrichment.restrictedTarget)** (not known: $($M.enrichment.restrictedUnknown)).")
    $lines.Add("- **Invoice submission:** communications skipped: **$($M.skips.submission)**.")
    $lines.Add("- **Retry marker (task 154):** communications skipped, left to the scheduled retry: **$($M.skips.marker)**.")
    $perCommunication = @($M.pendingByCommunication.Values | Where-Object { $_.markerPending -eq 'listed' } | ForEach-Object { [int]$_.pending })
    $perText = if ($perCommunication.Count -gt 0) { $perCommunication -join ', ' } else { 'none' }
    $lines.Add("- **Pending documents in those retry markers:** **$($M.pending.documents)** (per communication: $perText); $($PendingOnSecureLabel): **$($M.pending.pendingOnSecure)** (not known: $($M.pending.pendingOnSecureUnknown)); $($PendingOnRestrictedLabel): **$($M.pending.pendingOnRestricted)** (not known: $($M.pending.pendingOnRestrictedUnknown)); unfiled-at-create entries (documents created unfiled that the retry files; never in pendingOnSecure): **$($M.pending.createEntries)**. Markers that list no documents: overflow $($M.pending.overflowMarkers); unreadable $($M.pending.unreadableMarkers).")
    $lines.Add("- **Fill empty only:** documents left because they are already filed elsewhere: **$($M.backfill.leftFiled)**; already aligned: **$($M.backfill.leftEqual)**; left in all: **$($M.backfill.leftFiled + $M.backfill.leftEqual)**.")
    $lines.Add("- **Hand-linked documents** (never written): **$($M.backfill.linkedOnly)**.")
    $lines.Add("- **Unconfirmed communications** (only Resolved is confirmed; nothing is written for any other status): Suggested **$($M.skips.suggested)**; Pending Review **$($M.skips.pendingReview)**; Unresolved **$($M.skips.unresolved)**; Ambiguous **$($M.skips.ambiguous)**; no status **$($M.skips.noStatus)**; another status value **$($M.skips.otherStatus)**.")
    $lines.Add("- Other skips: not an email $($M.skips.notEmail); listing too large $($M.skips.listingTooLarge). Documents held at a secure exit: $($M.backfill.heldSecureExit); conflicts: $($M.backfill.conflict); failures: $($M.backfill.failed).")
    $lines.Add('')
    $lines.Add('## d. What a write changes')
    $lines.Add('')
    $columns = (@($M.columnsWritten | Sort-Object) | ForEach-Object { "``$_``" }) -join ', '
    if (-not $columns) { $columns = '(none)' }
    $lines.Add("Columns set or cleared on a document: $columns. Besides those, **``ownerid`` can change** (to the Secure team, or to the team of the records the document is now filed to), and the stored access permission (``sprk_accesspermission``) is restamped after each write.")
    $lines.Add('')
    $ownerText = if ($mode -eq 'apply') {
        "Owner changed: **$($M.owner.changed)**; unchanged: **$($M.owner.unchanged)**; not readable: **$($M.owner.unknown)**."
    } else {
        "In report mode nothing is written, so whether a document's owner changes cannot be known: **$($M.owner.unknown)** documents are affected by this question."
    }
    $lines.Add($ownerText)
    $lines.Add('')
    $lines.Add("The file may move containers after the write (the document container relocator moves it, not the backfill): documents whose file will move: **$($M.enrichment.willRelocate)**, of which into a secure container other than where it sits now: **$($M.enrichment.crossSecureContainer)**; container not decidable: $($M.enrichment.containerUndecided); no file: $($M.enrichment.noFile).")
    $lines.Add('')
    $lines.Add('## e. Typed root and service request together')
    $lines.Add('')
    $lines.Add("Documents that gain a matter, project or work assignment **and** a link to a service request in the same write: **$($M.gainsTypedRootAndServiceRequest)**.")
    $lines.Add('')
    $lines.Add('## Also')
    $lines.Add('')
    $lines.Add("- Child documents linked to their email communication (a document saved under an .eml archive): $(if ($mode -eq 'apply') { 'linked' } else { 'would be linked' }) **$(if ($mode -eq 'apply') { $M.stamp.stamped } else { $M.stamp.wouldStamp })**; conflicts: $($M.stamp.conflict); failures: $($M.stamp.failed).")
    return ($lines -join "`n") + "`n"
}

# ---------------------------------------------------------------------------------------------------------------------------
$repoRoot = Get-ScriptRepoRoot
$identity = Get-ScriptIdentity $repoRoot
$sha = $identity.BlobSha
Write-Host "Repair-EmailDocumentFiling.ps1 commit: $($identity.Commit)"
Write-Host "Repair-EmailDocumentFiling.ps1 git blob SHA: $sha$(if ($identity.Modified) { ' (the script has local changes against that commit)' })"
Write-Host "Mode: $mode"

if ($Apply) {
    if ($identity.Modified) {
        throw "Apply refused: the script has local changes against commit $($identity.Commit), so that commit does not name it. Run from a clean checkout of the deployed commit. Nothing was sent."
    }
    if ($identity.Dirty) {
        throw "Apply refused: the checkout at '$repoRoot' is not clean (git status --porcelain lists changes or untracked files, or could not be read), so commit $($identity.Commit) does not name what runs. Run from a clean checkout of the deployed commit. Nothing was sent."
    }
    Assert-CommitOnOriginMaster $repoRoot $identity.Commit
    $expected = "APPLY $($identity.Commit.Substring(0, 12))"
    $typed = if ($ConfirmApply) { $ConfirmApply } else { Read-Host "Apply WRITES to the documents of existing email communications. Type '$expected' to continue" }
    if ($typed -cne $expected) { throw "Apply was not confirmed (expected exactly '$expected'). Nothing was sent." }
}

if (-not $OutputPath) { $OutputPath = Join-Path (Get-Location) ('email-document-filing-{0:yyyyMMdd-HHmmss}' -f (Get-Date)) }
New-Item -ItemType Directory -Force -Path $OutputPath | Out-Null

$runs = New-Object System.Collections.Generic.List[object]
$after = $null
$complete = $false
for ($n = 1; $n -le $MaxRuns; $n++) {
    $r = Invoke-OneRun $after
    if ($r.mode -ne $mode) { throw "The job ran in mode '$($r.mode)', expected '$mode'." }
    if ($r.status -in 'error', 'cancelled' -or $r.enumerationFailed) {
        throw "Run $n ended '$($r.status)' (enumerationFailed=$($r.enumerationFailed)). The pass is not complete; nothing was merged as complete."
    }
    $runs.Add($r)
    Write-Host ("Run {0}: communications {1}, failed {2}, passComplete={3}, resumeAfter={4}" -f $n, $r.examined, $r.failed, $r.passComplete, $r.resumeAfter)
    if ($r.passComplete) { $complete = $true; break }
    if (-not $r.resumeAfter -or $r.resumeAfter -eq $after) { throw "Run $n made no progress (resumeAfter=$($r.resumeAfter)); stopping." }
    $after = [string]$r.resumeAfter
}
if (-not $complete) { throw "The pass did not complete within $MaxRuns runs (raise -MaxRuns or EmailDocumentFilingAlignment__ManualMaxPerRun)." }

$merged = Merge-Runs $runs
$stamp = '{0:yyyyMMdd-HHmmss}' -f (Get-Date)
$fullPath = Join-Path $OutputPath "email-document-filing-$mode-$stamp-full.json"
$summaryPath = Join-Path $OutputPath "email-document-filing-$mode-$stamp-summary.md"
(New-FullReport $merged $sha $identity.Commit) | ConvertTo-Json -Depth 12 | Out-File -FilePath $fullPath -Encoding utf8
(New-Summary $merged) | Out-File -FilePath $summaryPath -Encoding utf8

Write-Host ''
Write-Host ("Communications: {0}  failed: {1}  filled/would fill: {2}/{3}  reshaped/would reshape: {4}/{5}  left: {6}  hand-linked: {7}" -f `
    $merged.examined, $merged.failed, $merged.backfill.filled, $merged.backfill.wouldFill, $merged.backfill.reshaped,
    $merged.backfill.wouldReshape, ($merged.backfill.leftFiled + $merged.backfill.leftEqual), $merged.backfill.linkedOnly)
Write-Host "Full report (ids; for uac-r2): $fullPath"
Write-Host "Counts-only summary (for spa-r4): $summaryPath"
foreach ($id in $merged.failedCommunications) { Write-Warning "Communication $id faulted; run again to retry it." }

if ($merged.failed -gt 0 -or $merged.backfill.failed -gt 0 -or $merged.stamp.failed -gt 0) { exit 1 }
exit 0
