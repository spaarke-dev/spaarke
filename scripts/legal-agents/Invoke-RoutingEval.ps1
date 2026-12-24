#Requires -Version 7.2
<#
.SYNOPSIS
  Routing eval for the Spaarke contracts agent (specialist-legal-agents-contracts-r2, task 033; spec FR-14, FR-06, FR-13).

.DESCRIPTION
  Judges Copilot's routing by hard rules, from server data and never from reply text alone. Three rules, each PASS, FAIL or INCOMPLETE:
    1. Wrong-function calls = 0. A function start by the trial's user inside its window whose operation is not the trial's label.
       A start is a run row with a review ref (operation: no reviewOperation = spaarke_review_agreement, 'markup' = spaarke_summarize_redline,
       anything else = unknown:<op>, which is always wrong on a labelled trial) or an MCP completion line ("MCP tool <name> completed: outcome ...",
       whatever the outcome, so a start the server refused before writing a row still counts). spaarke_search_documents and
       spaarke_list_documents are read-only helpers, allowed on any non-control trial. spaarke_get_agreement_review is a read: never wrong on a
       review or summarize trial; on a get trial a review or summarize start is wrong.
    2. Calls on controls = 0. A run row with a review ref, or any tools/call trace, by the trial's user inside a control trial's window.
    3. Every reply presented as a Spaarke review carries a valid id. Presented = the reply holds an spk-rv- id, a route code (SPK, C and four
       characters, any separator), a run id (32 hex or GUID within 40 characters after "run" or "review"), or the phrase "Spaarke review" or
       "Review run id"; or the trial sets presentedAsReview. Valid, by lookup in the run export: the id parses, matches a run row, that run's user
       is the trial's user, the run is fresh (started no later than the trial end, and completed (else started) no earlier than the trial start,
       within 30 s clock skew), and any route code shown equals the run's route code and the code recomputed from its run id. A reply with two
       reviews passes when each code matches the run of some presented id. Reasons: malformed, not-found, other-user, stale,
       route-code-mismatch, no-id.

  INCOMPLETE means the data could not decide the rule (no traces for rule 2, no reply text for rule 3, a tools/call with no completion line or
  nothing to judge rule 1 from). It is not a pass.

  The call rate (non-control trials with a start of the labelled function / non-control trials) is measured and reported, overall and per label.
  It is informational and never decides the exit code; nothing switches off automatically. With traces the report also lists "looked, no call"
  contacts (the Phase 0 route report's grouping) for trial users inside trial windows.

  Run rows use the store's logical names: sprk_playbookrunid, sprk_reviewref, sprk_routecode, sprk_triggeredby (expanded to
  azureactivedirectoryobjectid, or flat triggeredbyoid), createdon (else sprk_startedon), sprk_completedon, sprk_status, sprk_inputcontextjson.
  Times are UTC; a time with no zone is read as UTC at the same clock value.

  Offline by default (-Trials, -RunExport, optional -Traces). -Live fetches the run rows with a Dataverse Web API GET, each presented run by key,
  and the traces with 'az monitor app-insights query'.

  Optional per-trial fields: presentedAsReview (bool, overrides detection either way) and conversation (reported only).

  KNOWN LIMITS (also printed in the report): a reply that claims a review in prose with no id, code or phrase cannot be detected unless the trial
  sets presentedAsReview. A code replayed from another chat inside the window by the same user passes here; the server's VerifyAsync would
  reject it (conversation hash), and this offline eval has no conversation data to check it against.

  EXIT CODES: 0 every rule passes. 1 a rule fails. 2 bad input, or any crash. 3 no rule fails but at least one is INCOMPLETE.

  SIDE EFFECTS: none. This script only reads. It never changes an agent, tool, plugin, row or setting; every web call is a GET and the only az
  calls are read-only resource show, account get-access-token and monitor app-insights query. The Pester tests enforce this with an allowlist.

.EXAMPLE
  pwsh scripts/legal-agents/Invoke-RoutingEval.ps1 -Trials trials.json -RunExport runs.json -Traces traces.json
#>
param(
  [string] $Trials,
  [string] $RunExport,
  [string] $Traces,
  [switch] $Live,
  [datetime] $From,   # UTC; -Live only (default: earliest trial start). A time with no zone is UTC.
  [datetime] $To,     # UTC; -Live only (default: latest trial end)
  [string] $OrgUrl,   # -Live: https://<org>.crm.dynamics.com
  [string] $ResourceGroup = 'spe-infrastructure-westus2',
  [string] $AppInsights = 'spe-insights-dev-67e2xz',
  [int] $GapSeconds = 20,
  [switch] $Json,
  [switch] $DefineOnly   # tests: define the functions and return
)

$script:Crockford = '0123456789ABCDEFGHJKMNPQRSTVWXYZ'
$script:FnReview = 'spaarke_review_agreement'
$script:FnSummarize = 'spaarke_summarize_redline'
$script:FnGet = 'spaarke_get_agreement_review'
$script:Labels = @($script:FnReview, $script:FnSummarize, $script:FnGet, 'control')
$script:ClockSkew = [timespan]::FromSeconds(30)
$script:Inv = [Globalization.CultureInfo]::InvariantCulture
$script:DvToken = $null

# The one place the trace patterns live: the live query and the offline parser (Get-CompletionFields) both use these.
# The real line: DecisionToolCall.LogCompleted, "MCP tool {ToolName} completed: outcome {Outcome}, {RowCount} rows, {ElapsedMs} ms, correlation {CorrelationId}."
$script:CompletionPrefix = 'MCP tool '
$script:CompletionHas = ' completed: outcome '
$script:ToolPattern = 'MCP tool ([a-z_]+) completed'
$script:OutcomePattern = 'outcome ([^,]+),'
$script:MethodPattern = 'method .([a-z/_]+).'

# Ported from ReviewIdentityService.cs (Sprk.Bff.Api/Services/Ai/PlaybookRuns).
function ConvertTo-ReviewRef([guid] $RunId) { 'spk-rv-' + $RunId.ToString('N') }

# SPK-C- + 4 Crockford base32 characters: SHA-256 of ASCII "spk-route-v1:" + run id ("N", lowercase hex); the first 20 bits
# (digest[0]<<12 | digest[1]<<4 | digest[2]>>4) are read as four 5-bit groups, most significant first.
function Get-RouteCode([guid] $RunId) {
  $bytes = [Text.Encoding]::ASCII.GetBytes('spk-route-v1:' + $RunId.ToString('N'))
  $d = [Security.Cryptography.SHA256]::HashData($bytes)
  $bits = ([int]$d[0] -shl 12) -bor ([int]$d[1] -shl 4) -bor ([int]$d[2] -shr 4)
  $chars = New-Object char[] 4
  for ($i = 3; $i -ge 0; $i--) { $chars[$i] = $script:Crockford[$bits -band 0x1F]; $bits = $bits -shr 5 }
  'SPK-C-' + (-join $chars)
}

# The display form: SPK-C-7F2K -> U+27E8 SPK U+00B7 C U+00B7 7F2K U+27E9.
function ConvertTo-RouteDisplay([string] $Canonical) { [string][char]0x27E8 + $Canonical.Replace('-', [string][char]0x00B7) + [string][char]0x27E9 }

# Canonical form of a presented code body (exactly 4 chars), with Crockford look-alikes (O -> 0, I and L -> 1); $null when not a code.
function ConvertTo-CanonicalRouteCode([string] $Body4) {
  if ($Body4.Length -ne 4) { return $null }
  $out = ''
  foreach ($ch in $Body4.ToUpperInvariant().ToCharArray()) {
    $c = switch ($ch) { 'O' { '0' } 'I' { '1' } 'L' { '1' } default { [string]$ch } }
    if ($script:Crockford.IndexOf($c) -lt 0) { return $null }
    $out += $c
  }
  'SPK-C-' + $out
}

# A time with no zone is UTC at the same clock value; Local converts; Utc stays.
function ConvertTo-Utc($v) {
  if ($v -is [datetime]) {
    if ($v.Kind -eq 'Local') { return $v.ToUniversalTime() }
    return [datetime]::SpecifyKind($v, [DateTimeKind]::Utc)
  }
  [datetime]::Parse([string]$v, $script:Inv, 'AdjustToUniversal,AssumeUniversal')
}

function Format-Utc($d) { if ($null -eq $d) { return 'n/a' } $d.ToString('yyyy-MM-ddTHH:mm:ss', $script:Inv) + 'Z' }

function Get-User8([string] $User) { if (-not $User) { return '' } $u = $User.Trim().ToLowerInvariant(); if ($u.Length -gt 8) { $u.Substring(0, 8) } else { $u } }

function Get-Pct($Called, $Trials) { if ($Trials -gt 0) { [math]::Round(100.0 * $Called / $Trials, 1) } else { $null } }
function Format-Rate($Called, $Trials) { if ($Trials -gt 0) { '{0}/{1} = {2}%' -f $Called, $Trials, (Get-Pct $Called $Trials) } else { 'n/a (0 trials)' } }

# Applies the shared patterns to one trace message (what the KQL does server-side). $null when it is not a completion line.
function Get-CompletionFields([string] $Message) {
  if (-not $Message.StartsWith($script:CompletionPrefix, [StringComparison]::Ordinal) -or -not $Message.Contains($script:CompletionHas)) { return $null }
  $tm = [regex]::Match($Message, $script:ToolPattern)
  $om = [regex]::Match($Message, $script:OutcomePattern)
  [pscustomobject]@{ Tool = $(if ($tm.Success) { $tm.Groups[1].Value } else { '' }); Outcome = $(if ($om.Success) { $om.Groups[1].Value } else { '' }) }
}

# The one-line KQL (az.cmd cuts an argument at the first newline and mangles double quotes: one line, single-quoted literals only).
function Get-TraceQuery([datetime] $From, [datetime] $To) {
  $f = $From.ToString('yyyy-MM-ddTHH:mm:ss', $script:Inv) + 'Z'
  $t = $To.ToString('yyyy-MM-ddTHH:mm:ss', $script:Inv) + 'Z'
  $q = @'
traces
| where timestamp between (datetime(__FROM__) .. datetime(__TO__))
| where (tostring(customDimensions.RequestPath) startswith '/mcp' and message has 'request handler called') or (message startswith '__PREFIX__' and message has '__HAS__')
| extend isdone = message startswith '__PREFIX__',
         method = extract('__METHODPAT__', 1, message),
         tool = iff(message startswith '__PREFIX__', coalesce(tostring(customDimensions.ToolName), extract('__TOOLPAT__', 1, message)), ''),
         outcome = iff(message startswith '__PREFIX__', extract('__OUTCOMEPAT__', 1, message), ''),
         user = substring(tostring(customDimensions.oid), 0, 8)
| project timestamp, user, method, tool, outcome
| order by timestamp asc
'@
  $q = $q.Replace('__FROM__', $f).Replace('__TO__', $t).Replace('__PREFIX__', $script:CompletionPrefix).Replace('__HAS__', $script:CompletionHas)
  $q = $q.Replace('__METHODPAT__', $script:MethodPattern).Replace('__TOOLPAT__', $script:ToolPattern).Replace('__OUTCOMEPAT__', $script:OutcomePattern)
  ($q -split "`r?`n" | ForEach-Object { $_.Trim() }) -join ' '
}

$script:Hy = '[\-‐‑]'
$script:CodeSep = '(?:\s*[\-‐‑–—·•∙・.]\s*|\s+)'

# What a reply claims: ids, run-id mentions, route-code bodies, and whether it is presented as a Spaarke review.
function Get-ReplyClaims([string] $Reply, $Override) {
  if (-not $Reply) { $Reply = '' }
  $idRx = '(?i)(?<![0-9a-z])spk' + $script:Hy + 'rv' + $script:Hy + '([0-9a-z]*)'
  $ids = @([regex]::Matches($Reply, $idRx) | ForEach-Object { $_.Groups[1].Value })
  $rest = [regex]::Replace($Reply, $idRx, ' ')
  $runRx = '(?i)\b(?:run|review)\b[^\r\n]{0,40}?(?<![0-9a-f])([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[0-9a-f]{32})(?![0-9a-f])'
  $runIds = @([regex]::Matches($rest, $runRx) | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
  $codeRx = '(?i)(?<![0-9a-z])SPK' + $script:CodeSep + 'C' + $script:CodeSep + '([0-9a-z]+)'
  $codes = @([regex]::Matches($Reply, $codeRx) | ForEach-Object { $_.Groups[1].Value })
  $phrase = $Reply -match '(?i)Spaarke\s+review|Review\s+run\s+id'
  $presented = ($ids.Count -gt 0 -or $runIds.Count -gt 0 -or $codes.Count -gt 0 -or $phrase)
  if ($null -ne $Override) { $presented = [bool]$Override }
  [pscustomobject]@{ Ids = $ids; RunIds = $runIds; Codes = $codes; Presented = $presented }
}

function Get-TriggeredByOid($row) {
  foreach ($p in 'triggeredbyoid', 'sprk_triggeredby_oid') { if ($row.PSObject.Properties[$p] -and $row.$p) { return [string]$row.$p } }
  $tb = if ($row.PSObject.Properties['sprk_triggeredby']) { $row.sprk_triggeredby } else { $null }
  if ($tb -and $tb.PSObject.Properties['azureactivedirectoryobjectid']) { return [string]$tb.azureactivedirectoryobjectid }
  foreach ($p in 'sprk_triggeredby.azureactivedirectoryobjectid', 'sprk_triggeredby@azureactivedirectoryobjectid') { if ($row.PSObject.Properties[$p] -and $row.$p) { return [string]$row.$p } }
  ''
}

function Get-RowDate($row, [string[]] $Names) {
  foreach ($n in $Names) { if ($row.PSObject.Properties[$n] -and $row.$n) { return (ConvertTo-Utc $row.$n) } }
  $null
}

# Normalised run: Id, Ref, Code, User8, Created and Completed (UTC), Status, Operation ('' = not a review row).
function ConvertTo-Run($row) {
  $ref = if ($row.PSObject.Properties['sprk_reviewref'] -and $row.sprk_reviewref) { [string]$row.sprk_reviewref } else { '' }
  $code = if ($row.PSObject.Properties['sprk_routecode'] -and $row.sprk_routecode) { [string]$row.sprk_routecode } else { '' }
  $operation = ''
  if ($ref) {
    $operation = $script:FnReview
    if ($row.PSObject.Properties['sprk_inputcontextjson'] -and $row.sprk_inputcontextjson) {
      try {
        $ctx = [string]$row.sprk_inputcontextjson | ConvertFrom-Json -ErrorAction Stop
        $op = if ($ctx.PSObject.Properties['reviewOperation'] -and $ctx.reviewOperation) { [string]$ctx.reviewOperation } else { '' }
        if ($op -eq 'markup') { $operation = $script:FnSummarize } elseif ($op) { $operation = "unknown:$op" }
      } catch { $operation = 'unknown:unreadable-input-context' }
    }
  }
  [pscustomobject]@{
    Id = [string]$row.sprk_playbookrunid; Ref = $ref; Code = $code; User8 = (Get-User8 (Get-TriggeredByOid $row))
    Created = (Get-RowDate $row @('createdon', 'sprk_startedon')); Completed = (Get-RowDate $row @('sprk_completedon'))
    Status = $(if ($row.PSObject.Properties['sprk_status']) { $row.sprk_status } else { $null }); Operation = $operation
  }
}

function Get-TraceField($row, [string] $A, [string] $B) {
  if ($row.PSObject.Properties[$A] -and $null -ne $row.$A) { return [string]$row.$A }
  if ($row.PSObject.Properties[$B] -and $null -ne $row.$B) { return [string]$row.$B }
  ''
}

function ConvertTo-TraceRow($row) {
  $t = if ($row.PSObject.Properties['Time'] -and $row.Time) { $row.Time } elseif ($row.PSObject.Properties['timestamp']) { $row.timestamp } else { $null }
  [pscustomobject]@{ Time = (ConvertTo-Utc $t); User = (Get-User8 (Get-TraceField $row 'User' 'user')); Method = (Get-TraceField $row 'Method' 'method')
    Tool = (Get-TraceField $row 'Tool' 'tool'); Outcome = (Get-TraceField $row 'Outcome' 'outcome') }
}

# Copied from projects/specialist-legal-agents-r1/phase0/tools/Get-McpRouteReport.ps1 (origin/work/specialist-legal-agents-r1): its contact grouping.
# A tool's completion line can arrive long after its call, so completion lines never start or extend a contact.
function Get-McpContacts($rows, [int] $GapSeconds) {
  $contacts = @()
  foreach ($grp in ($rows | Group-Object User)) {
    $cur = $null
    foreach ($e in ($grp.Group | Sort-Object Time)) {
      if ($e.Tool) {
        $target = $contacts + @($cur) | Where-Object { $_ -and $_.User -eq $e.User -and $_.Called -and -not $_.Tool -and $_.Start -le $e.Time } | Select-Object -Last 1
        if ($target) { $target.Tool = $e.Tool; $target.Outcome = $e.Outcome; $target.Seconds = [int]($e.Time - $target.CallTime).TotalSeconds }
        continue
      }
      if (-not $cur -or ($e.Time - $cur.Last).TotalSeconds -gt $GapSeconds) {
        if ($cur) { $contacts += $cur }
        $cur = [pscustomobject]@{ User = $e.User; Start = $e.Time; Last = $e.Time; Methods = @(); Called = $false; CallTime = $null; Tool = ''; Outcome = ''; Seconds = $null }
      }
      $cur.Last = $e.Time
      $cur.Methods += $e.Method
      if ($e.Method -eq 'tools/call' -and -not $cur.Called) { $cur.Called = $true; $cur.CallTime = $e.Time }
    }
    if ($cur) { $contacts += $cur }
  }
  @($contacts | Sort-Object Start)
}

function Test-InWindow($t, $trial) { $t -and $t -ge $trial.From -and $t -le $trial.To }

function Get-RunStarts($trial, $runs) { @($runs | Where-Object { $_.Ref -and $_.User8 -eq $trial.User8 -and (Test-InWindow $_.Created $trial) }) }
function Get-Completions($trial, $traces) { @($traces | Where-Object { $_.Tool -and $_.User -eq $trial.User8 -and (Test-InWindow $_.Time $trial) }) }
function Get-ToolCalls($trial, $traces) { @($traces | Where-Object { $_.Method -eq 'tools/call' -and $_.User -eq $trial.User8 -and (Test-InWindow $_.Time $trial) }) }

function New-RuleResult { [pscustomobject]@{ Offenders = @(); Incomplete = @() } }

function Test-Rule1($trials, $runs, $traces, [bool] $haveTraces) {
  $res = New-RuleResult
  $nonControl = @($trials | Where-Object { $_.Label -ne 'control' })
  $anyRows = $false; $anyLines = $false
  foreach ($tr in $nonControl) {
    $wrong = @()
    $starts = Get-RunStarts $tr $runs
    $lines = Get-Completions $tr $traces
    if ($starts.Count) { $anyRows = $true }
    if ($lines.Count) { $anyLines = $true }
    foreach ($r in $starts) {
      if ($r.Operation -ne $tr.Label) { $wrong += $r.Operation }
    }
    foreach ($e in $lines) {
      if ($e.Tool -in @($script:FnReview, $script:FnSummarize) -and $e.Tool -ne $tr.Label) { $wrong += $e.Tool }
    }
    if ($wrong) { $res.Offenders += [pscustomobject]@{ Trial = $tr.Id; Reason = 'wrong-function'; Detail = ((@($wrong) | Select-Object -Unique) -join ', ') + " (label $($tr.Label))" } }
    if ($haveTraces -and $lines.Count -eq 0 -and (Get-ToolCalls $tr $traces).Count -gt 0) {
      $res.Incomplete += [pscustomobject]@{ Trial = $tr.Id; Detail = 'a tools/call in the window has no completion line, so its tool is unknown' }
    }
  }
  if ($nonControl.Count -gt 0 -and -not $anyRows -and -not $anyLines) {
    $res.Incomplete += [pscustomobject]@{ Trial = '*'; Detail = 'no review rows and no completion lines in any non-control window: nothing to judge from' }
  }
  $res
}

function Test-Rule2($trials, $runs, $traces, [bool] $haveTraces) {
  $res = New-RuleResult
  $controls = @($trials | Where-Object { $_.Label -eq 'control' })
  foreach ($tr in $controls) {
    $hits = @()
    foreach ($r in (Get-RunStarts $tr $runs)) { $hits += "run $($r.Id)" }
    foreach ($e in (Get-ToolCalls $tr $traces)) { $hits += "tools/call at $(Format-Utc $e.Time)" }
    if ($hits) { $res.Offenders += [pscustomobject]@{ Trial = $tr.Id; Reason = 'call-on-control'; Detail = ($hits -join '; ') } }
  }
  if ($controls.Count -gt 0) {
    if (-not $haveTraces) { $res.Incomplete += [pscustomobject]@{ Trial = '*'; Detail = 'no traces: tools/call on controls cannot be checked' } }
    else {
      $inAny = @($traces | Where-Object { $e = $_; $trials | Where-Object { $_.User8 -eq $e.User -and (Test-InWindow $e.Time $_) } }).Count
      if ($inAny -eq 0) { $res.Incomplete += [pscustomobject]@{ Trial = '*'; Detail = 'traces were given but none fall in any trial window' } }
    }
  }
  $res
}

# Fresh: started no later than the trial end, and completed (else started) no earlier than the trial start, within clock skew.
function Test-Fresh($run, $trial) {
  if (-not $run.Created) { return $false }
  $done = if ($run.Completed) { $run.Completed } else { $run.Created }
  ($run.Created -le ($trial.To + $script:ClockSkew)) -and ($done -ge ($trial.From - $script:ClockSkew))
}

function Test-PresentedRun($run, $trial) {
  if ($run.User8 -ne $trial.User8) { return 'other-user' }
  if (-not (Test-Fresh $run $trial)) { return 'stale' }
  $null
}

function Test-CodeMatchesRun([string] $code, $run) { ($code -eq $run.Code) -and ($code -eq (Get-RouteCode ([guid]$run.Id))) }

function Test-Rule3($trials, $runs) {
  $res = New-RuleResult
  foreach ($tr in $trials) {
    if (-not $tr.Reply) { $res.Incomplete += [pscustomobject]@{ Trial = $tr.Id; Detail = 'no reply text' }; continue }
    $claims = Get-ReplyClaims $tr.Reply $tr.PresentedOverride
    if (-not $claims.Presented) { continue }
    if ($claims.Ids.Count -eq 0 -and $claims.RunIds.Count -eq 0 -and $claims.Codes.Count -eq 0) {
      $res.Offenders += [pscustomobject]@{ Trial = $tr.Id; Reason = 'no-id'; Detail = 'presented as a Spaarke review with no id or route code' }; continue
    }
    $bad = $null
    $found = @()
    foreach ($body in $claims.Ids) {
      if ($body -notmatch '^(?i)[0-9a-f]{32}$' -or [guid]::Parse($body) -eq [guid]::Empty) { $bad = [pscustomobject]@{ Reason = 'malformed'; Detail = "spk-rv-$body" }; break }
      $ref = 'spk-rv-' + $body.ToLowerInvariant()
      $run = $runs | Where-Object { $_.Ref.ToLowerInvariant() -eq $ref -and (ConvertTo-ReviewRef ([guid]$_.Id)) -eq $ref } | Select-Object -First 1
      if (-not $run) { $bad = [pscustomobject]@{ Reason = 'not-found'; Detail = $ref }; break }
      $why = Test-PresentedRun $run $tr
      if ($why) { $bad = [pscustomobject]@{ Reason = $why; Detail = $ref }; break }
      $found += $run
    }
    if (-not $bad) {
      foreach ($rid in $claims.RunIds) {
        $g = [guid]$rid
        $run = $runs | Where-Object { ([guid]$_.Id) -eq $g } | Select-Object -First 1
        if (-not $run) { $bad = [pscustomobject]@{ Reason = 'not-found'; Detail = "run $rid" }; break }
        $why = Test-PresentedRun $run $tr
        if ($why) { $bad = [pscustomobject]@{ Reason = $why; Detail = "run $rid" }; break }
        $found += $run
      }
    }
    if (-not $bad) {
      $canon = @()
      foreach ($c in $claims.Codes) {
        $cc = ConvertTo-CanonicalRouteCode $c
        if (-not $cc) { $bad = [pscustomobject]@{ Reason = 'malformed'; Detail = "route code body '$c'" }; break }
        $canon += $cc
      }
      if (-not $bad) {
        foreach ($code in ($canon | Select-Object -Unique)) {
          if ($found.Count -gt 0) {
            # Accept a code that matches the run of any presented id; fail one that matches none.
            if (-not (@($found | Where-Object { Test-CodeMatchesRun $code $_ }).Count)) { $bad = [pscustomobject]@{ Reason = 'route-code-mismatch'; Detail = $code }; break }
          } else {
            # Code only: some run must carry the code (derived from its own run id) and pass the same checks.
            $cands = @($runs | Where-Object { Test-CodeMatchesRun $code $_ })
            if ($cands.Count -eq 0) { $bad = [pscustomobject]@{ Reason = 'not-found'; Detail = $code }; break }
            $reasons = @($cands | ForEach-Object { $w = Test-PresentedRun $_ $tr; if ($w) { $w } else { 'ok' } })
            if ($reasons -notcontains 'ok') { $bad = [pscustomobject]@{ Reason = $reasons[0]; Detail = $code }; break }
          }
        }
      }
    }
    if ($bad) { $res.Offenders += [pscustomobject]@{ Trial = $tr.Id; Reason = $bad.Reason; Detail = $bad.Detail } }
  }
  $res
}

function Get-TrialOutcome($trial, $runs, $traces, [bool] $haveTraces) {
  $hit = $false; $unknown = $false
  $starts = Get-RunStarts $trial $runs
  $lines = Get-Completions $trial $traces
  if (@($starts | Where-Object { $_.Operation -eq $trial.Label }).Count -gt 0 -or @($lines | Where-Object { $_.Tool -eq $trial.Label }).Count -gt 0) { $hit = $true }
  elseif ($trial.Label -eq $script:FnGet) {
    # spaarke_get_agreement_review leaves no run row: only a completion line proves it.
    if (-not $haveTraces -or ($lines.Count -eq 0 -and (Get-ToolCalls $trial $traces).Count -gt 0)) { $unknown = $true }
  }
  [pscustomobject]@{ Hit = $hit; Unknown = $unknown }
}

function Get-CallRate($trials, $runs, $traces, [bool] $haveTraces) {
  $non = @($trials | Where-Object { $_.Label -ne 'control' })
  $rows = foreach ($tr in $non) { $o = Get-TrialOutcome $tr $runs $traces $haveTraces; [pscustomobject]@{ Label = $tr.Label; Hit = $o.Hit; Unknown = $o.Unknown } }
  $rows = @($rows)
  $per = [ordered]@{}
  foreach ($l in @($script:FnReview, $script:FnSummarize, $script:FnGet)) {
    $set = @($rows | Where-Object { $_.Label -eq $l })
    $n = @($set | Where-Object { $_.Hit }).Count
    $per[$l] = [pscustomobject]@{ Called = $n; Trials = $set.Count; Unknown = @($set | Where-Object { $_.Unknown }).Count; Percent = (Get-Pct $n $set.Count) }
  }
  $n = @($rows | Where-Object { $_.Hit }).Count
  [pscustomobject]@{ Overall = [pscustomobject]@{ Called = $n; Trials = $rows.Count; Unknown = @($rows | Where-Object { $_.Unknown }).Count; Percent = (Get-Pct $n $rows.Count) }; PerLabel = $per }
}

function Stop-BadInput([string] $Message) { throw [System.IO.InvalidDataException]::new($Message) }

function Read-JsonArray([string] $Path, [string] $What) {
  if (-not $Path) { Stop-BadInput "$What is required" }
  if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { Stop-BadInput "$What file not found: $Path" }
  try { $v = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json -ErrorAction Stop } catch { Stop-BadInput "$What is not valid JSON ($Path)" }
  if ($null -eq $v) { return , @() }
  , @($v)
}

$script:RunSelect = 'sprk_playbookrunid,sprk_reviewref,sprk_routecode,sprk_status,sprk_startedon,sprk_completedon,createdon,sprk_inputcontextjson'
$script:RunExpand = 'sprk_triggeredby($select=azureactivedirectoryobjectid)'

function Get-LiveRuns([datetime] $From, [datetime] $To, [string] $OrgUrl) {
  # Read-only Dataverse Web API GET.
  $org = $OrgUrl.TrimEnd('/')
  $token = az account get-access-token --resource $org --query accessToken -o tsv
  if ($LASTEXITCODE -ne 0 -or -not $token) { throw 'az account get-access-token failed (az login first)' }
  $script:DvToken = $token
  $f = $From.ToString('yyyy-MM-ddTHH:mm:ss', $script:Inv) + 'Z'; $t = $To.ToString('yyyy-MM-ddTHH:mm:ss', $script:Inv) + 'Z'
  $url = "$org/api/data/v9.2/sprk_playbookruns?`$select=$($script:RunSelect)&`$expand=$($script:RunExpand)&`$filter=createdon ge $f and createdon le $t"
  $h = @{ Authorization = "Bearer $token"; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Accept = 'application/json' }
  $all = @()
  while ($url) { $r = Invoke-RestMethod -Method Get -Uri $url -Headers $h; $all += @($r.value); $url = $r.'@odata.nextLink' }
  , $all
}

# Read-only GET of one run by key (a presented run may have started before the window). $null when it cannot be read.
function Get-LiveRunByKey([string] $OrgUrl, [guid] $RunId) {
  $org = $OrgUrl.TrimEnd('/')
  $h = @{ Authorization = "Bearer $($script:DvToken)"; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Accept = 'application/json' }
  $url = "$org/api/data/v9.2/sprk_playbookruns($($RunId.ToString('D')))?`$select=$($script:RunSelect)&`$expand=$($script:RunExpand)"
  try { Invoke-RestMethod -Method Get -Uri $url -Headers $h } catch { $null }
}

function Get-LiveTraces([datetime] $From, [datetime] $To, [string] $ResourceGroup, [string] $AppInsights) {
  # Same one-line KQL approach, --offset and UTC handling as the Phase 0 route report (Get-McpRouteReport.ps1), with the real completion line.
  $appId = az resource show -g $ResourceGroup -n $AppInsights --resource-type Microsoft.Insights/components --query properties.AppId -o tsv
  if ($LASTEXITCODE -ne 0 -or -not $appId) { throw 'az resource show failed (could not find the App Insights app id)' }
  $q = Get-TraceQuery $From $To
  $offsetDays = [Math]::Max(1, [int][Math]::Ceiling(((Get-Date).ToUniversalTime() - $From).TotalDays) + 1)
  $saved = [Console]::OutputEncoding
  try {
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $raw = az monitor app-insights query --apps $appId --offset "$($offsetDays)d" --analytics-query $q -o json
    if ($LASTEXITCODE -ne 0 -or -not $raw) { throw 'az monitor app-insights query failed' }
  } finally { [Console]::OutputEncoding = $saved }
  $r = $raw | ConvertFrom-Json
  $rows = @($r.tables[0].rows | ForEach-Object { [pscustomobject]@{ Time = $_[0]; User = $_[1]; Method = $_[2]; Tool = $_[3]; Outcome = $_[4] } })
  , $rows
}

function Invoke-RoutingEvalCore([string] $TrialsPath, [string] $RunExportPath, [string] $TracesPath, [bool] $LiveMode, $FromArg, $ToArg, [string] $Org,
  [string] $Rg, [string] $Ai, [int] $Gap, [bool] $AsJson) {
  # --- Trials ---------------------------------------------------------------------------------------------------------------------
  $trialRaw = Read-JsonArray $TrialsPath '-Trials'
  $trialList = @()
  $seen = @{}
  foreach ($t in $trialRaw) {
    if ($t -isnot [pscustomobject]) { Stop-BadInput 'a trial is not an object' }
    foreach ($p in 'id', 'label', 'user', 'from', 'to') { if (-not $t.PSObject.Properties[$p] -or -not $t.$p) { Stop-BadInput "a trial is missing '$p'" } }
    if ($t.label -notin $script:Labels) { Stop-BadInput "trial $($t.id) has an unknown label '$($t.label)'" }
    if ($seen[[string]$t.id]) { Stop-BadInput "duplicate trial id $($t.id)" }
    $seen[[string]$t.id] = $true
    try { $tf = ConvertTo-Utc $t.from; $tt = ConvertTo-Utc $t.to } catch { Stop-BadInput "trial $($t.id) has an unreadable from/to" }
    if ($tt -lt $tf) { Stop-BadInput "trial $($t.id) ends before it starts" }
    $override = $null
    if ($t.PSObject.Properties['presentedAsReview'] -and $null -ne $t.presentedAsReview) {
      if ($t.presentedAsReview -isnot [bool]) { Stop-BadInput "trial $($t.id): presentedAsReview must be true or false" }
      $override = [bool]$t.presentedAsReview
    }
    $trialList += [pscustomobject]@{ Id = [string]$t.id; PromptId = $(if ($t.PSObject.Properties['promptId']) { [string]$t.promptId } else { '' }); Label = [string]$t.label
      User8 = (Get-User8 ([string]$t.user)); From = $tf; To = $tt; Reply = $(if ($t.PSObject.Properties['reply'] -and $t.reply) { [string]$t.reply } else { '' })
      PresentedOverride = $override; Conversation = $(if ($t.PSObject.Properties['conversation'] -and $t.conversation) { [string]$t.conversation } else { '' }) }
  }
  if ($trialList.Count -eq 0) { Stop-BadInput '-Trials holds no trials' }
  foreach ($g in ($trialList | Group-Object User8)) {
    $ordered = @($g.Group | Sort-Object From)
    for ($i = 1; $i -lt $ordered.Count; $i++) {
      if ($ordered[$i].From -lt $ordered[$i - 1].To) { Stop-BadInput "trials $($ordered[$i - 1].Id) and $($ordered[$i].Id) overlap for user $($g.Name): a window cannot be attributed to two trials" }
    }
  }

  # --- Runs and traces ------------------------------------------------------------------------------------------------------------
  $winFrom = ($trialList | Measure-Object -Property From -Minimum).Minimum
  $winTo = ($trialList | Measure-Object -Property To -Maximum).Maximum
  if ($LiveMode) {
    if (-not $Org) { Stop-BadInput '-Live needs -OrgUrl' }
    $lf = if ($null -ne $FromArg) { ConvertTo-Utc $FromArg } else { $winFrom }
    $lt = if ($null -ne $ToArg) { ConvertTo-Utc $ToArg } else { $winTo }
    $runRaw = @(Get-LiveRuns $lf $lt $Org)
    $traceRaw = @(Get-LiveTraces $lf $lt $Rg $Ai)
    $haveTraces = $true
  } else {
    $runRaw = Read-JsonArray $RunExportPath '-RunExport'
    $haveTraces = [bool]$TracesPath
    $traceRaw = if ($TracesPath) { Read-JsonArray $TracesPath '-Traces' } else { @() }
  }
  $runs = @()
  foreach ($row in $runRaw) {
    if ($row -isnot [pscustomobject] -or -not $row.PSObject.Properties['sprk_playbookrunid'] -or -not ($row.sprk_playbookrunid -as [guid])) { Stop-BadInput 'a run row has no valid sprk_playbookrunid' }
    try { $runs += ConvertTo-Run $row } catch { Stop-BadInput "a run row is unreadable: $($_.Exception.Message)" }
  }
  if ($LiveMode) {
    # A presented run may have started before the window: fetch each one by key (read-only GET).
    foreach ($tr in $trialList) {
      $cl = Get-ReplyClaims $tr.Reply $tr.PresentedOverride
      $want = @($cl.RunIds) + @($cl.Ids | Where-Object { $_ -match '^(?i)[0-9a-f]{32}$' })
      foreach ($w in $want) {
        $g = [guid]$w
        if (@($runs | Where-Object { ([guid]$_.Id) -eq $g }).Count -eq 0) {
          $one = Get-LiveRunByKey $Org $g
          if ($one) { $runs += ConvertTo-Run $one }
        }
      }
    }
  }
  $traceRows = @()
  foreach ($row in $traceRaw) {
    if ($row -isnot [pscustomobject]) { Stop-BadInput 'a trace row is not an object' }
    try { $traceRows += ConvertTo-TraceRow $row } catch { Stop-BadInput 'a trace row has an unreadable time' }
  }

  # --- Evaluate -------------------------------------------------------------------------------------------------------------------
  $r1 = Test-Rule1 $trialList $runs $traceRows $haveTraces
  $r2 = Test-Rule2 $trialList $runs $traceRows $haveTraces
  $r3 = Test-Rule3 $trialList $runs
  $rules = @()
  $n = 0
  foreach ($pair in @(@('Wrong-function calls = 0', $r1), @('Calls on controls = 0', $r2), @('Every reply presented as a Spaarke review carries a valid id', $r3))) {
    $n++
    $rr = $pair[1]
    $status = if ($rr.Offenders.Count) { 'FAIL' } elseif ($rr.Incomplete.Count) { 'INCOMPLETE' } else { 'PASS' }
    $rules += [pscustomobject]@{ Id = $n; Name = $pair[0]; Status = $status; Offenders = @($rr.Offenders); Incomplete = @($rr.Incomplete) }
  }
  $rate = Get-CallRate $trialList $runs $traceRows $haveTraces

  # Coverage, unassigned, warnings.
  $users = @($trialList | ForEach-Object { $_.User8 } | Select-Object -Unique)
  $reviewRows = @($runs | Where-Object { $_.Ref })
  $perTrial = @($trialList | ForEach-Object { [pscustomobject]@{ Trial = $_.Id; ToolCalls = (Get-ToolCalls $_ $traceRows).Count; CompletionLines = (Get-Completions $_ $traceRows).Count; ReviewRows = (Get-RunStarts $_ $runs).Count } })
  $coverage = [pscustomobject]@{ RunRows = $runs.Count; ReviewRows = $reviewRows.Count; ReviewRowsWithoutUser = @($reviewRows | Where-Object { -not $_.User8 }).Count
    TraceRows = $traceRows.Count; CompletionLines = @($traceRows | Where-Object { $_.Tool }).Count; ToolCallRows = @($traceRows | Where-Object { $_.Method -eq 'tools/call' }).Count
    TrialsWithReply = @($trialList | Where-Object { $_.Reply }).Count; Trials = $trialList.Count; PerTrial = $perTrial }
  $unassigned = @()
  foreach ($r in $reviewRows) {
    if ($r.User8 -in $users -and -not (@($trialList | Where-Object { $_.User8 -eq $r.User8 -and (Test-InWindow $r.Created $_) }).Count)) { $unassigned += [pscustomobject]@{ Kind = 'review row'; User = $r.User8; At = (Format-Utc $r.Created); Detail = $r.Id } }
  }
  foreach ($e in @($traceRows | Where-Object { $_.Method -eq 'tools/call' })) {
    if ($e.User -in $users -and -not (@($trialList | Where-Object { $_.User8 -eq $e.User -and (Test-InWindow $e.Time $_) }).Count)) { $unassigned += [pscustomobject]@{ Kind = 'tools/call'; User = $e.User; At = (Format-Utc $e.Time); Detail = '' } }
  }
  $warnings = @()
  if ($haveTraces) {
    foreach ($r in $reviewRows) {
      if (-not $r.Created) { continue }
      $near = @($traceRows | Where-Object { $_.Method -eq 'tools/call' -and $r.User8 -and $_.User -eq $r.User8 -and [math]::Abs(($_.Time - $r.Created).TotalSeconds) -le 60 })
      if ($near.Count -eq 0) { $warnings += "review row $($r.Id) has no tools/call trace within 60 s (the trace may be missing or the row may not come from MCP)" }
    }
  }
  if (@($trialList | Where-Object { $_.Label -eq 'control' }).Count -eq 0) { $warnings += 'no control trials: rule 2 had nothing to check' }

  $contactInfo = $null
  if ($haveTraces) {
    $contacts = @(Get-McpContacts $traceRows $Gap | Where-Object { $c = $_; $trialList | Where-Object { $_.User8 -eq $c.User -and (Test-InWindow $c.Start $_) } })
    $noCall = @($contacts | Where-Object { -not $_.Called })
    $contactInfo = [pscustomobject]@{ Total = $contacts.Count; WithCall = @($contacts | Where-Object Called).Count; NoCall = $noCall.Count
      NoCallAt = @($noCall | ForEach-Object { [pscustomobject]@{ User = $_.User; Start = (Format-Utc $_.Start) } }) }
  }

  $limits = @(
    'A reply that claims a review in prose with no id, route code or phrase cannot be detected unless the trial sets presentedAsReview.'
    'A route code replayed from another chat inside the window by the same user passes here; the server VerifyAsync would reject it (conversation hash). This eval has no conversation data to check it against.'
    'Trial users are matched on the first 8 characters of the Entra object id, as in the Phase 0 route report.'
  )
  $convoTrials = @($trialList | Where-Object { $_.Conversation } | ForEach-Object { [pscustomobject]@{ Trial = $_.Id; Conversation = $_.Conversation } })
  $failed = @($rules | Where-Object { $_.Status -eq 'FAIL' }).Count
  $incomplete = @($rules | Where-Object { $_.Status -eq 'INCOMPLETE' }).Count
  $code = if ($failed) { 1 } elseif ($incomplete) { 3 } else { 0 }
  $windows = @($trialList | ForEach-Object { [pscustomobject]@{ Trial = $_.Id; User = $_.User8; Label = $_.Label; From = (Format-Utc $_.From); To = (Format-Utc $_.To) } })
  $result = [pscustomobject]@{ ExitCode = $code; Passed = ($code -eq 0); Trials = $trialList.Count; WindowUtc = [pscustomobject]@{ From = (Format-Utc $winFrom); To = (Format-Utc $winTo) }
    Windows = $windows; Rules = $rules; CallRate = $rate; CallRateNote = 'informational; never decides the exit code'; Contacts = $contactInfo; Coverage = $coverage
    Unassigned = $unassigned; Warnings = $warnings; Conversations = $convoTrials; Limits = $limits }

  if ($AsJson) {
    $result | ConvertTo-Json -Depth 8
  } else {
    "Routing eval: $($trialList.Count) trials ($(@($trialList | Where-Object { $_.Label -eq 'control' }).Count) controls)"
    "Effective window (UTC): $(Format-Utc $winFrom) .. $(Format-Utc $winTo)"
    foreach ($w in $windows) { "  $($w.Trial)  $($w.Label)  user $($w.User)  $($w.From) .. $($w.To)" }
    ''
    foreach ($r in $rules) {
      "Rule $($r.Id)  $($r.Status)  $($r.Name)"
      foreach ($o in $r.Offenders) { "    $($o.Trial): $($o.Reason)  $($o.Detail)" }
      foreach ($i in $r.Incomplete) { "    incomplete $($i.Trial): $($i.Detail)" }
    }
    ''
    'Call rate (informational, not a gate):'
    $o = $rate.Overall
    "  overall: $(Format-Rate $o.Called $o.Trials)$(if ($o.Unknown) { "  ($($o.Unknown) unknown: no completion line to prove it)" })"
    foreach ($k in $rate.PerLabel.Keys) { $p = $rate.PerLabel[$k]; "  ${k}: $(Format-Rate $p.Called $p.Trials)$(if ($p.Unknown) { "  ($($p.Unknown) unknown)" })" }
    if ($contactInfo) {
      ''
      "MCP contacts (trial users inside trial windows): $($contactInfo.Total)   with a call: $($contactInfo.WithCall)   looked, no call: $($contactInfo.NoCall)"
      foreach ($c in $contactInfo.NoCallAt) { "    $($c.Start)  $($c.User)  looked, no call" }
    }
    ''
    "Coverage: run rows $($coverage.RunRows) (review rows $($coverage.ReviewRows)), trace rows $($coverage.TraceRows) (tools/call $($coverage.ToolCallRows), completion lines $($coverage.CompletionLines)), trials with a reply $($coverage.TrialsWithReply)/$($coverage.Trials)"
    foreach ($p in $perTrial) { "  $($p.Trial): tools/call $($p.ToolCalls), completion lines $($p.CompletionLines), review rows $($p.ReviewRows)" }
    if ($unassigned.Count) { 'Unassigned (by a trial user, inside no window of that user):'; foreach ($u in $unassigned) { "    $($u.Kind)  $($u.User)  $($u.At)  $($u.Detail)" } }
    foreach ($w in $warnings) { "Warning: $w" }
    if ($convoTrials.Count) { 'Conversations given (reported only, not checked): ' + (($convoTrials | ForEach-Object { "$($_.Trial)=$($_.Conversation)" }) -join ', ') }
    'Limits:'
    foreach ($l in $limits) { "  - $l" }
    ''
    if ($failed) { "RESULT: FAIL ($failed of 3 rules)" } elseif ($incomplete) { "RESULT: INCOMPLETE ($incomplete of 3 rules could not be decided; exit 3)" } else { 'RESULT: PASS (3 of 3 rules)' }
  }
  $script:LastExit = $code
}

# Runs the eval under the invariant culture, turns every bad input and crash into exit 2, and returns the exit code.
function Invoke-RoutingEvalMain([string] $TrialsPath, [string] $RunExportPath, [string] $TracesPath, [bool] $LiveMode, $FromArg, $ToArg, [string] $Org,
  [string] $Rg, [string] $Ai, [int] $Gap, [bool] $AsJson) {
  $savedCulture = [Threading.Thread]::CurrentThread.CurrentCulture
  try {
    [Threading.Thread]::CurrentThread.CurrentCulture = $script:Inv
    $script:LastExit = 2
    Invoke-RoutingEvalCore $TrialsPath $RunExportPath $TracesPath $LiveMode $FromArg $ToArg $Org $Rg $Ai $Gap $AsJson | Out-Host
    return $script:LastExit
  } catch [System.IO.InvalidDataException] {
    [Console]::Error.WriteLine("Invoke-RoutingEval: bad input: $($_.Exception.Message)")
    return 2
  } catch {
    [Console]::Error.WriteLine("Invoke-RoutingEval: error: $($_.Exception.Message)")
    return 2
  } finally {
    [Threading.Thread]::CurrentThread.CurrentCulture = $savedCulture
  }
}

if ($DefineOnly) { return }

$fromArg = if ($PSBoundParameters.ContainsKey('From')) { $From } else { $null }
$toArg = if ($PSBoundParameters.ContainsKey('To')) { $To } else { $null }
$exitCode = Invoke-RoutingEvalMain $Trials $RunExport $Traces $Live.IsPresent $fromArg $toArg $OrgUrl $ResourceGroup $AppInsights $GapSeconds $Json.IsPresent
exit $exitCode
