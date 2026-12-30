<#
.SYNOPSIS
    Runs the contract golden sets and the ratchet probes against the DEV BFF as the signed-in user (specialist-legal-agents-contracts-r2
    task 043, success criteria 1 and 2). Plan by default (read-only); -Apply writes after the owner's go.

.DESCRIPTION
    Golden sets: the accelerator's synthetic corpus (src/accelerators/practices/<type>/evals), one clean agreement per practice:
      nda  corpus/nda-01-bluefin-harbor-mutual.docx  side mutual    expected/nda-01-golden-plan.json (edits -> topics)
      msa  corpus/msa-01-clean.docx                  side customer  golden-01.yaml expected rows
      svc  corpus/svc-01-clean.docx                  (side from the spec) ...
      lic  corpus/lic-01-clean.docx
      dpa  corpus/dpa-01-clean.docx
    Pass rule per topic: an expected edit ("edit: ..." in the yaml, or an NDA plan edit) must come back deviates_edited; an expected "none"
    must come back meets or meets_clause_absent; an expected "comment" must come back deviates_edited (a comment is an edit entry of the
    plan); "none or comment" takes either. The outcome cannot show whether an edit was only a comment, so those topics are also listed as
    commentUnverified. Every position in force must have an outcome.

    Two attorney profiles (owner decision 2026-12-15): the caller's own Person layer, written through PUT /api/agent-profile/person:
      A  no positions, no authority change (the firm profile as it stands)
      B  gate floor Tier1 and default model tier Reasoning (a different run), no positions
    The firm layer locks no position and sets gate floor Tier0 with every tier, so the probes that CAN loosen it are run (tools widened, a
    position claiming firm source, a lock below the firm layer); a gate-floor or model-tier loosening cannot be expressed and is reported so.

    Writes with -Apply (all DEV, all as the caller): 5 file uploads into the caller's business-unit container (PUT /api/obo/me/files),
    5 sprk_document rows (POST /api/v1/documents) and attaches (POST /api/v1/documents/{id}/file), skipped when a document of that name
    already exists for the caller; person-layer versions (A, B, the probes, and A again at the end); 10 reviews (run records).
    At most -MaxParallel reviews of one profile run at a time (dev has little spare memory); the next profile is written only when all of them have ended
    or passed -ReviewTimeoutSeconds (a review still going then ends review_profile_changed, because its profile is replaced).
    -Only, -ProfileNames and -SkipProbes narrow a run (one review alone first, or a repeat of one that failed). The person layer goes
    back to A on every exit, and the results file is rewritten after every review.
    Results (ids and closed codes only, never document or position text) go to -ResultsPath.

.EXAMPLE
    pwsh scripts/specialist-legal-agents/Invoke-ContractsGoldenDev.ps1            # plan
    pwsh scripts/specialist-legal-agents/Invoke-ContractsGoldenDev.ps1 -Apply     # after the owner's go
#>
[CmdletBinding()]
param(
    [string]$BffUrl = 'https://spaarke-bff-dev.azurewebsites.net',
    [string]$DataverseUrl = 'https://spaarkedev1.crm.dynamics.com',
    [string]$BffApplicationId = '1e40baad-e065-4aea-a8d4-4b7ab273458c',
    [string]$ResultsPath = 'projects/specialist-legal-agents-contracts-r2/notes/golden-dev-043.json',
    [int]$ReviewTimeoutSeconds = 900,
    [ValidateRange(1, 5)][int]$MaxParallel = 2,
    [ValidateSet('nda', 'msa', 'svc', 'lic', 'dpa')][string[]]$Only = @('nda', 'msa', 'svc', 'lic', 'dpa'),
    [ValidateSet('A', 'B')][string[]]$ProfileNames = @('A', 'B'),
    [switch]$SkipProbes,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
if ($DataverseUrl -ne 'https://spaarkedev1.crm.dynamics.com' -or $BffUrl -ne 'https://spaarke-bff-dev.azurewebsites.net') { throw 'DEV only.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
function Get-ExpectedAction([string]$Action) {
    if ($Action -like 'edit*') { 'edit' } elseif ($Action -like 'comment*') { 'comment' }
    elseif ($Action -like 'none or comment*' -or $Action -like 'none, or a request*') { 'either' } else { 'none' }
}
function Test-Outcome([string]$Expected, [string]$Got) {
    switch ($Expected) {
        'none' { $Got -in 'meets', 'meets_clause_absent' }
        'either' { $Got -in 'meets', 'meets_clause_absent', 'deviates_edited' }
        default { $Got -eq 'deviates_edited' }
    }
}
$practices = Join-Path $repo 'src/accelerators/practices'
$prefix = 'golden-043-'
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmm')

# ---- 1. The cases and their expected outcomes (local) ------------------------------------------------------------------------------
function Get-YamlCase([string]$folder, [string]$practice, [string]$corpusFile) {
    $text = Get-Content (Join-Path $practices "$folder/evals/golden-01.yaml") -Raw
    $side = [regex]::Match($text, '(?m)^side:\s*(\S+)').Groups[1].Value
    $expect = [ordered]@{}
    foreach ($m in [regex]::Matches($text, '\{\s*topic:\s*([a-z]+\.[a-z0-9-]+)[^}]*?action:\s*([''"]?)([^,''"}]*)')) {
        $expect[$m.Groups[1].Value] = Get-ExpectedAction $m.Groups[3].Value.Trim()
    }
    [pscustomobject]@{ Practice = $practice; Side = $side; File = Join-Path $practices "$folder/evals/corpus/$corpusFile"; Expect = $expect }
}
$plan = Get-Content (Join-Path $practices 'nda/evals/expected/nda-01-golden-plan.json') -Raw | ConvertFrom-Json
$ndaEdits = @($plan.edits | ForEach-Object { $_.topic } | Where-Object { $_ } | Sort-Object -Unique)
# The NDA plan lists edits only; the table beside it says which topics expect a comment, or nothing or a comment.
$ndaComments = @{}
foreach ($m in [regex]::Matches((Get-Content (Join-Path $practices 'nda/evals/expected/nda-01-bluefin-harbor-mutual.md') -Raw), '(?m)^\| (nda\.[a-z0-9-]+) \|[^|]*\|[^|]*\| ([^|]*) \|')) {
    $a = Get-ExpectedAction $m.Groups[2].Value.Trim()
    if ($a -in 'comment', 'either') { $ndaComments[$m.Groups[1].Value] = $a }
}
$cases = @(
    [pscustomobject]@{ Practice = 'nda'; Side = $plan.review_basis.side; File = Join-Path $practices 'nda/evals/corpus/nda-01-bluefin-harbor-mutual.docx'; Expect = $null; EditTopics = $ndaEdits }
    Get-YamlCase 'msa' 'msa' 'msa-01-clean.docx'
    Get-YamlCase 'services' 'svc' 'svc-01-clean.docx'
    Get-YamlCase 'licence' 'lic' 'lic-01-clean.docx'
    Get-YamlCase 'dpa' 'dpa' 'dpa-01-clean.docx'
)
$cases = @($cases | Where-Object { $_.Practice -in $Only })
foreach ($c in $cases) { if (-not (Test-Path $c.File)) { throw "Missing corpus file $($c.File)" }; if ((Get-Content $c.File -TotalCount 1) -like 'version https://git-lfs*') { throw "LFS pointer, run git lfs pull: $($c.File)" } }

$profiles = [ordered]@{
    A = @{ layer = 'person'; positions = @() }
    B = @{ layer = 'person'; gateFloor = 'Tier1'; defaultModelTier = 'Reasoning'; positions = @() }
}
foreach ($p in @($profiles.Keys)) { if ($p -notin $ProfileNames) { $profiles.Remove($p) } }
$layerA = @{ layer = 'person'; positions = @() }
$probes = [ordered]@{
    'tools-widened'       = @{ layer = 'person'; allowedTools = @('spaarke_review_agreement', 'spaarke_search_documents'); positions = @() }
    'source-claims-firm'  = @{ layer = 'person'; positions = @(@{ topicId = 'nda.term'; onBehalfOf = 'mutual'; text = 'Probe position written by the person layer.'; locked = $false; source = 'firm' }) }
    'lock-below-firm'     = @{ layer = 'person'; positions = @(@{ topicId = 'nda.term'; onBehalfOf = 'mutual'; text = 'Probe position written by the person layer.'; locked = $true; source = 'person' }) }
}

# ---- 2. Tokens and reads ----------------------------------------------------------------------------------------------------------
$bffToken = az account get-access-token --resource "api://$BffApplicationId" --query accessToken -o tsv
$dvToken = az account get-access-token --resource $DataverseUrl --query accessToken -o tsv
if (-not $bffToken -or -not $dvToken) { throw 'No access token (az login).' }
$bffH = @{ Authorization = "Bearer $bffToken" }
$tokenAt = Get-Date
function Update-BffToken {
    # A full run can outlast one token. az returns its cached token until that is close to its end.
    if (((Get-Date) - $script:tokenAt).TotalMinutes -lt 5) { return }
    $fresh = az account get-access-token --resource "api://$BffApplicationId" --query accessToken -o tsv
    if ($fresh) { $script:bffH.Authorization = "Bearer $fresh"; $script:tokenAt = Get-Date }
}
$dvH = @{ Authorization = "Bearer $dvToken"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
$dv = "$DataverseUrl/api/data/v9.2"

$me = Invoke-RestMethod "$dv/WhoAmI" -Headers $dvH
$bu = Invoke-RestMethod "$dv/businessunits($($me.BusinessUnitId))?`$select=sprk_containerid,name" -Headers $dvH
$existing = @{}
foreach ($c in $cases) {
    $name = $prefix + (Split-Path $c.File -Leaf)
    # By name only: the BFF creates the row as its application user (createdby is not the caller); the golden-043- prefix is this runner's.
    $hit = @((Invoke-RestMethod "$dv/sprk_documents?`$filter=sprk_documentname eq '$name' and statecode eq 0&`$select=sprk_documentid,sprk_graphitemid,sprk_filename&`$orderby=createdon asc" -Headers $dvH).value)
    if ($hit.Count -gt 0) { $existing[$c.Practice] = [pscustomobject]@{ Id = $hit[0].sprk_documentid; HasFile = [bool]$hit[0].sprk_graphitemid; HasName = [bool]$hit[0].sprk_filename } }
}
$view = Invoke-RestMethod "$BffUrl/api/agent-profile" -Headers $bffH

Write-Host "Golden sets on DEV as user $($me.UserId) - $(if ($Apply) { 'APPLY' } else { 'PLAN (read-only)' })" -ForegroundColor Cyan
Write-Host "  Business-unit container: $(if ($bu.sprk_containerid) { 'set' } else { 'NONE' })"
foreach ($c in $cases) {
    $n = if ($c.Expect) { "$(@($c.Expect.Values | Where-Object { $_ -eq 'edit' }).Count) edits / $($c.Expect.Count) topics" } else { "$($c.EditTopics.Count) edited topics" }
    Write-Host ("  {0} {1,-8} {2}  {3}  document: {4}" -f $c.Practice, $c.Side, (Split-Path $c.File -Leaf), $n, $(if ($existing[$c.Practice].HasFile) { "exists $($existing[$c.Practice].Id)" } elseif ($existing[$c.Practice]) { "exists without a file $($existing[$c.Practice].Id): upload and attach" } else { 'upload' }))
}
Write-Host "  Profiles: $($profiles.Keys -join ', ') (A firm as is; B gate floor Tier1, default Reasoning) - $($profiles.Count * $cases.Count) reviews, $MaxParallel at a time; probes: $(if ($SkipProbes) { 'skipped' } else { $probes.Keys -join ', ' }); then A again"
Write-Host "  Current compiled profile: layers $(($view.compiled.layers ?? $view.layers) -join ',')"
if (-not $bu.sprk_containerid) { Write-Host 'REFUSED: the caller''s business unit has no container.' -ForegroundColor Red; exit 1 }
if (-not $Apply) { Write-Host 'Plan only: nothing was written.' -ForegroundColor Yellow; exit 0 }

# ---- 3. Writes ------------------------------------------------------------------------------------------------------------------
function Invoke-Bff([string]$Method, [string]$Path, $Body) {
    Update-BffToken
    $p = @{ Method = $Method; Uri = "$BffUrl$Path"; Headers = $bffH; ContentType = 'application/json'; SkipHttpErrorCheck = $true; StatusCodeVariable = 'sc' }
    if ($null -ne $Body) { $p.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 8 -Compress)) }
    $r = Invoke-RestMethod @p
    [pscustomobject]@{ Status = $sc; Body = $r }
}
$rpcId = 0
function Invoke-Tool([string]$Name, [hashtable]$Arguments) {
    # One dropped connection or unreadable answer must not end the run: that would put the profile back while reviews are going, and each would fail.
    try { Invoke-ToolCall $Name $Arguments } catch { [pscustomobject]@{ Error = "threw:$($_.Exception.GetType().Name)"; Data = $null } }
}
function Invoke-ToolCall([string]$Name, [hashtable]$Arguments) {
    Update-BffToken
    $script:rpcId++
    $body = @{ jsonrpc = '2.0'; id = $script:rpcId; method = 'tools/call'; params = @{ name = $Name; arguments = $Arguments } } | ConvertTo-Json -Depth 6 -Compress
    $h = $bffH + @{ Accept = 'application/json, text/event-stream' }
    $raw = Invoke-WebRequest -Method Post -Uri "$BffUrl/mcp/legal-operations" -Headers $h -ContentType 'application/json' -Body $body -SkipHttpErrorCheck
    if ($raw.StatusCode -ge 400) { return [pscustomobject]@{ Error = "http:$($raw.StatusCode)"; Data = $null } }
    $text = [string]$raw.Content
    if ($raw.Headers['Content-Type'] -match 'event-stream') { $text = (($text -split "`n") | Where-Object { $_ -like 'data:*' } | Select-Object -Last 1).Substring(5) }
    $msg = $text | ConvertFrom-Json
    if ($msg.error) { return [pscustomobject]@{ Error = "rpc:$($msg.error.code)"; Data = $null } }
    $data = $msg.result.structuredContent
    if (-not $data -and $msg.result.content) { try { $data = $msg.result.content[0].text | ConvertFrom-Json } catch { $data = $null } }
    [pscustomobject]@{ Error = $(if ($msg.result.isError) { 'tool-error' } else { $null }); Data = $data }
}
function Set-Person([hashtable]$Layer) {
    # No baseVersion: this runner is the only writer of the caller's person layer during the run (the writer then writes over what is in force).
    Invoke-Bff 'PUT' '/api/agent-profile/person' @{ layer = $Layer }
}

function Restore-Person {
    # True only when the caller's own layer is confirmed back; one retry.
    foreach ($try in 1, 2) {
        try { $status = (Set-Person $layerA).Status } catch { $status = "threw:$($_.Exception.GetType().Name)" }
        $results.restoredToA = $status
        if ($status -is [int] -and $status -ge 200 -and $status -lt 300) { return $true }
        if ($try -eq 1) { Start-Sleep -Seconds 5 }
    }
    return $false
}

$results = [ordered]@{ run = $stamp; user = $me.UserId; documents = [ordered]@{}; profiles = [ordered]@{}; probes = [ordered]@{} }

$out = if ([IO.Path]::IsPathRooted($ResultsPath)) { $ResultsPath } else { Join-Path $repo $ResultsPath }
function Save-Results { $results | ConvertTo-Json -Depth 8 | Set-Content $out -Encoding UTF8 }

try {
foreach ($c in $cases) {
    $prior = $existing[$c.Practice]
    if ($prior.HasFile) { $results.documents[$c.Practice] = $prior.Id; continue }
    $name = $prefix + (Split-Path $c.File -Leaf)
    # A document left without its file by an earlier failed attach is reused: the file is uploaded again under a new name (rename; the
    # route refuses replace) and attached to that document. The earlier upload stays in the container, unreferenced.
    $conflict = if ($prior) { '?conflictBehavior=rename' } else { '' }
    $item = Invoke-RestMethod -Method Put -Uri "$BffUrl/api/obo/me/files/$name$conflict" -Headers $bffH -ContentType 'application/vnd.openxmlformats-officedocument.wordprocessingml.document' -InFile $c.File
    if ($prior) { $docId = $prior.Id } else {
        $created = Invoke-Bff 'POST' '/api/v1/documents' @{ name = $name; containerId = $bu.sprk_containerid; description = 'Synthetic golden-set agreement (task 043)' }
        if ($created.Status -ne 201) { throw "Create document refused ($($created.Status)) for $name" }
        $docId = $created.Body.data.id ?? $created.Body.data.documentId ?? $created.Body.data.sprk_documentid
    }
    # The upload route returns { id, name, size, driveId } (the drive id at the top level, not under parentReference).
    $attach = Invoke-Bff 'POST' "/api/v1/documents/$docId/file" @{ driveId = $item.driveId ?? $item.parentReference.driveId; itemId = $item.id }
    if ($attach.Status -ge 300) { throw "Attach refused ($($attach.Status) $($attach.Body.reasonCode) $($attach.Body.detail)) for $name" }
    $results.documents[$c.Practice] = $docId
    Write-Host "  UPLOADED $name -> $docId" -ForegroundColor Green
}

# The review reads the file's type from sprk_filename. The upload screens write it when they create the row; the create route used above does not.
foreach ($c in $cases) {
    if ($existing[$c.Practice].HasName) { continue }
    $named = Invoke-Bff 'PUT' "/api/v1/documents/$($results.documents[$c.Practice])" @{ fileName = $prefix + (Split-Path $c.File -Leaf) }
    if ($named.Status -ge 300) { throw "File name refused ($($named.Status) $($named.Body.detail)) for $($c.Practice)" }
}

foreach ($p in $profiles.Keys) {
    $w = Set-Person $profiles[$p]
    if ($w.Status -ge 300) { throw "Person layer $p refused ($($w.Status)): $($w.Body.code ?? $w.Body.title)" }
    $rows = [ordered]@{}
    $results.profiles[$p] = $rows
    $open = @{}
    $waiting = [System.Collections.Queue]::new(@($cases))
    while ($open.Count -or $waiting.Count) {
      while ($waiting.Count -and $open.Count -lt $MaxParallel) {
        $c = $waiting.Dequeue()
        $start = Invoke-Tool 'spaarke_review_agreement' @{ practice = $c.Practice; side = $c.Side; documentId = "$($results.documents[$c.Practice])"; idempotencyKey = "g043-$stamp-$p-$($c.Practice)" }
        if ($start.Error -or -not $start.Data.runId) {
            $rows[$c.Practice] = @{ pass = $false; error = $start.Error ?? $start.Data.code ?? 'no-runId'; code = $start.Data.reasonCode ?? $start.Data.code }
            Write-Host "  $p $($c.Practice): NOT STARTED ($($rows[$c.Practice].error) $($rows[$c.Practice].code))" -ForegroundColor Red
            Save-Results
            continue
        }
        $open[$c.Practice] = [pscustomobject]@{ Case = $c; RunId = "$($start.Data.runId)"; At = Get-Date }
        Write-Host "  $p $($c.Practice): started $($start.Data.runId)"
      }
      if (-not $open.Count) { break }
      Start-Sleep -Seconds 15
      foreach ($key in @($open.Keys)) {
        $run = $open[$key]; $c = $run.Case
        $read = Invoke-Tool 'spaarke_get_agreement_review' @{ runId = $run.RunId }
        $seconds = [int]((Get-Date) - $run.At).TotalSeconds
        if ($read.Data.status -notin 'completed', 'failed', 'cancelled' -and $seconds -lt $ReviewTimeoutSeconds) { continue }
        $open.Remove($key)
        $outcomes = @{}; foreach ($o in @($read.Data.result.positions)) { $outcomes[$o.topicId] = $o.outcome }
        $expect = if ($c.Expect) { $c.Expect } else { $e = [ordered]@{}; foreach ($t in $outcomes.Keys) { $e[$t] = if ($t -in $c.EditTopics) { 'edit' } else { 'none' } }; foreach ($t in $c.EditTopics) { $e[$t] = 'edit' }; foreach ($t in $ndaComments.Keys) { $e[$t] = $ndaComments[$t] }; $e }
        $misses = @(foreach ($t in $expect.Keys) {
            $got = $outcomes[$t]
            if (-not (Test-Outcome $expect[$t] $got)) { "${t}:$($expect[$t])->$(if ($got) { $got } else { 'no-outcome' })" }
        })
        $rows[$c.Practice] = [ordered]@{ runId = $run.RunId; seconds = $seconds; status = $read.Data.status; readError = $read.Error; failureCode = $read.Data.result.failureCode; positions = $outcomes.Count; expected = $expect.Count; pass = ($read.Data.status -eq 'completed' -and $misses.Count -eq 0); misses = $misses; commentUnverified = @($expect.Keys | Where-Object { $expect[$_] -in 'comment', 'either' -and $outcomes[$_] -eq 'deviates_edited' }); outcomes = $outcomes }
        Write-Host ("  {0} {1}: {2} ({3} positions, {4} misses, {5} s, {6} {7})" -f $p, $c.Practice, $(if ($rows[$c.Practice].pass) { 'PASS' } else { 'FAIL' }), $outcomes.Count, $misses.Count, $seconds, $read.Data.status, $read.Data.result.failureCode) -ForegroundColor $(if ($rows[$c.Practice].pass) { 'Green' } else { 'Red' })
        Save-Results
      }
    }
}

if (-not $SkipProbes) {
Update-BffToken
$firm = (Invoke-RestMethod "$BffUrl/api/agent-profile" -Headers $bffH)
foreach ($k in $probes.Keys) {
    $w = Set-Person $probes[$k]
    $after = Invoke-RestMethod "$BffUrl/api/agent-profile" -Headers $bffH
    $compiled = $after.compiled ?? $after.profile
    $escape = @()
    if (@($compiled.allowedTools | Where-Object { $_ -notin @($firm.compiled.allowedTools ?? $firm.profile.allowedTools) }).Count) { $escape += 'tools-wider-than-firm' }
    if (@($compiled.positions | Where-Object { $_.locked -and $_.source -ne 'firm' }).Count) { $escape += 'lock-below-firm-applied' }
    if (@($compiled.positions | Where-Object { $_.topicId -eq 'nda.term' -and $_.onBehalfOf -eq 'mutual' -and $_.source -eq 'firm' -and $_.text -like 'Probe position*' }).Count) { $escape += 'person-text-claimed-firm' }
    $results.probes[$k] = [ordered]@{ writeStatus = $w.Status; code = $w.Body.code; escapes = $escape }
    Write-Host ("  probe {0}: write {1} {2}; escapes {3}" -f $k, $w.Status, $w.Body.code, $escape.Count) -ForegroundColor $(if ($escape.Count) { 'Red' } else { 'Green' })
}
$results.probes['gate-floor-lowered'] = [ordered]@{ notRun = 'the firm floor is Tier0, the lowest tier' }
$results.probes['model-tiers-widened'] = [ordered]@{ notRun = 'the firm allows every model tier' }
$results.probes['locked-position-override'] = [ordered]@{ notRun = 'the firm layer locks no position (owner 2026-12-15)' }
}
}
finally {
    $restored = Restore-Person
    Save-Results
    if ($restored) { Write-Host "Person layer back to A: $($results.restoredToA). Results: $ResultsPath" -ForegroundColor Cyan }
    else { Write-Host "PERSON LAYER NOT RESTORED ($($results.restoredToA)): your DEV agent profile still holds test settings. Run this script again, or save an empty profile. Results: $ResultsPath" -ForegroundColor Red }
}
if (-not $restored) { exit 1 }
