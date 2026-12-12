#!/usr/bin/env pwsh
#Requires -Version 7.3
<#
.SYNOPSIS
    One-time rewrite of sprk_communication.sprk_associationprovenance to the id-only form (provenance version 2):
    provenance stores ids, not display values; names are resolved for the reader at display time.
    Dry run by default (counts only); -Apply writes; -SelfTest checks the transform offline. Idempotent.

.DESCRIPTION
    WHY. From provenance version 2 the inbound association engine writes ids, entities, rung, location and engine reasons
    into sprk_associationprovenance, and no candidate display values. Rows written before that carry the earlier format.
    This script rewrites those rows to the version-2 form so every stored row has the same shape.

    What it changes, per contributor/signal provenance string (nothing else in the document, nothing else on the row):
      record-name-match:…   removes the name="…" and number="…" segments (where/matched/reason are kept)
      contact-name-match:…  removes the name="…" segment (where/matched/reason are kept)
      attachment-document:… removes the name="…" segment (document id, link, target are kept) and appends
                            targetid=<the candidate's target id> when the candidate has one and the row still fits
      semantic:…            keeps the record type and score; the reason text becomes "hybrid record-index match"
    Per candidate entry it removes a stored "targetName" property (the engine never writes one; the run reports how many
    rows had one, as a count only).
    A row that changes also gets "version": 2. The AI classification (ai-classify:…) signal is NOT changed: its inputs
    are the email's own subject and body (and the configured triage taxonomy), not other records.

    Rows are read in pages (sprk_associationprovenance ne null), transformed with System.Text.Json (the same escaping
    the BFF writes; numbers are kept exactly as stored), and only rows whose JSON changes are PATCHed, with the row's
    own ETag (If-Match), so a row the engine rewrote after it was read is not overwritten (counted as "conflict";
    re-run to pick it up). A row whose JSON does not parse, or whose document is not the expected shape, is skipped and
    counted. Output is counts only: no names, no values, no record ids.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER Apply
    Write mode. Without it the script never writes.

.PARAMETER PageSize
    Rows per page (the column holds up to 10,000 characters per row). Default 500.

.PARAMETER SelfTest
    Runs the transform against built-in cases (no environment, no network) and exits 0 on pass, 1 on failure.

.EXAMPLE
    .\Repair-AssociationProvenanceDisplayValues.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
    Dry run: how many rows would change, are already id-only, or are malformed; zero writes.

.EXAMPLE
    .\Repair-AssociationProvenanceDisplayValues.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply

.EXAMPLE
    .\Repair-AssociationProvenanceDisplayValues.ps1 -SelfTest

.NOTES
    Code: AssociationProvenance.CurrentVersion (2), RecordNameMatchRung, ContactNameMatchRung,
    AttachmentDocumentAssociationRung, SemanticMatchRung. Auth: the operator's own az CLI identity. No secrets.
    PowerShell 7.3+ (generic method calls such as GetValue[string]()).

    Exit code: 0 when every row was handled. 1 when a row is still over the column cap after relaxed escaping (dry run
    and -Apply), or under -Apply when a write failed or a row changed since it was read.
#>

[CmdletBinding(DefaultParameterSetName = 'Run')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Run')][string]$EnvironmentUrl,
    [Parameter(ParameterSetName = 'Run')][switch]$Apply,
    [Parameter(ParameterSetName = 'Run')][ValidateRange(1, 5000)][int]$PageSize = 500,
    [Parameter(Mandatory, ParameterSetName = 'SelfTest')][switch]$SelfTest
)

$ErrorActionPreference = 'Stop'

# ── Constants (AssociationProvenance.CurrentVersion; IncomingAssociationResolver.ProvenanceMaxLength) ──────────────────
$TargetVersion = 2
$ColumnMaxLength = 10000
$SemanticReason = 'hybrid record-index match'

# A quote-delimited value runs lazily up to the NEXT KNOWN KEY (or the end of the string), not up to the next quote.
# Rows written before quotes were neutralized (d94781eaa5; rows from 2026-07-17 to 2026-07-22) can hold a raw double
# quote inside a name, e.g. name="Smith "Slippery" Co"; "[^"]*" would stop at the first inner quote and keep the rest of
# the name. The keys that follow name= / number= in every v1 form: number=, reason=, link=, target=.
$NameSegment = '(?s):name=".*?"(?=:(?:number|reason|link|target)=|$)'
$NumberSegment = '(?s):number=".*?"(?=:(?:reason|link|target)=|$)'

# Re-serialising with the default encoder escapes every non-ASCII character (é) and every quote ("), so a row
# the client saved with raw non-ASCII text and \" grows. A row that overflows the cap is retried with relaxed escaping
# (still valid JSON; the same text, written the way the client wrote it).
$RelaxedJsonOptions = [System.Text.Json.JsonSerializerOptions]::new()
$RelaxedJsonOptions.Encoder = [System.Text.Encodings.Web.JavaScriptEncoder]::UnsafeRelaxedJsonEscaping

# ── Transform (pure: string in, result out; no I/O) ────────────────────────────────────────────────────────────────
function ConvertTo-IdOnlyProvenanceString {
    <# Rewrites ONE contributor/signal provenance string. $TargetId is the owning candidate's target id (or $null). #>
    param([string]$Text, [string]$TargetId, [bool]$AddTargetId)

    if ([string]::IsNullOrEmpty($Text)) { return $Text }

    if ($Text.StartsWith('record-name-match:', [StringComparison]::Ordinal)) {
        return ($Text -replace $NameSegment, '' -replace $NumberSegment, '')
    }
    if ($Text.StartsWith('contact-name-match:', [StringComparison]::Ordinal)) {
        return ($Text -replace $NameSegment, '')
    }
    if ($Text.StartsWith('attachment-document:', [StringComparison]::Ordinal)) {
        $out = $Text -replace $NameSegment, ''
        if ($AddTargetId -and $TargetId -and $out -notmatch ':targetid=') { $out = "${out}:targetid=$TargetId" }
        return $out
    }
    if ($Text.StartsWith('semantic:', [StringComparison]::Ordinal)) {
        # semantic:{recordType}:score={n.nn}:{reasons}
        $m = [regex]::Match($Text, '^(semantic:[^:]*:score=[^:]*)(?::(.*))?$', [Text.RegularExpressions.RegexOptions]::Singleline)
        if ($m.Success) { return "$($m.Groups[1].Value):$SemanticReason" }
        return $Text
    }
    return $Text
}

function Get-JsonString($Node) {
    if ($null -eq $Node) { return $null }
    if ($Node -isnot [System.Text.Json.Nodes.JsonValue]) { throw 'not a string value' }
    return $Node.GetValue[string]()
}

function Convert-ProvenanceJson {
    <#
    Returns @{ Status = 'Changed' | 'Unchanged' | 'Malformed'; Json = <new json or $null>; HadTargetName = <bool> }.
    HadTargetName = a candidate entry carried a 'targetName' (removed).
    Malformed = does not parse, or is not an object with array 'candidates'/'signals' of objects with string 'provenance'.
    #>
    param([string]$Json, [bool]$AddTargetId = $true, [bool]$Relaxed = $false)

    try {
        $root = [System.Text.Json.Nodes.JsonNode]::Parse($Json)
        if ($root -isnot [System.Text.Json.Nodes.JsonObject]) { return @{ Status = 'Malformed'; Json = $null } }
        $changed = $false
        $hadTargetName = $false

        $candidates = $root['candidates']
        if ($null -ne $candidates) {
            if ($candidates -isnot [System.Text.Json.Nodes.JsonArray]) { return @{ Status = 'Malformed'; Json = $null } }
            foreach ($candidate in $candidates) {
                if ($candidate -isnot [System.Text.Json.Nodes.JsonObject]) { return @{ Status = 'Malformed'; Json = $null } }
                $targetId = Get-JsonString $candidate['targetId']
                if ($candidate.ContainsKey('targetName')) {
                    [void]$candidate.Remove('targetName')
                    $hadTargetName = $true
                    $changed = $true
                }
                $contributors = $candidate['contributors']
                if ($null -eq $contributors) { continue }
                if ($contributors -isnot [System.Text.Json.Nodes.JsonArray]) { return @{ Status = 'Malformed'; Json = $null } }
                foreach ($contributor in $contributors) {
                    if ($contributor -isnot [System.Text.Json.Nodes.JsonObject]) { return @{ Status = 'Malformed'; Json = $null } }
                    $before = Get-JsonString $contributor['provenance']
                    $after = ConvertTo-IdOnlyProvenanceString -Text $before -TargetId $targetId -AddTargetId $AddTargetId
                    if ($after -cne $before) {
                        $contributor['provenance'] = [System.Text.Json.Nodes.JsonValue]::Create([string]$after)
                        $changed = $true
                    }
                }
            }
        }

        $signals = $root['signals']
        if ($null -ne $signals) {
            if ($signals -isnot [System.Text.Json.Nodes.JsonArray]) { return @{ Status = 'Malformed'; Json = $null } }
            foreach ($signal in $signals) {
                if ($signal -isnot [System.Text.Json.Nodes.JsonObject]) { return @{ Status = 'Malformed'; Json = $null } }
                $before = Get-JsonString $signal['provenance']
                $after = ConvertTo-IdOnlyProvenanceString -Text $before -TargetId $null -AddTargetId $false
                if ($after -cne $before) {
                    $signal['provenance'] = [System.Text.Json.Nodes.JsonValue]::Create([string]$after)
                    $changed = $true
                }
            }
        }

        if (-not $changed) { return @{ Status = 'Unchanged'; Json = $null; HadTargetName = $false } }
        $root['version'] = [System.Text.Json.Nodes.JsonValue]::Create([int]$TargetVersion)
        $out = if ($Relaxed) { $root.ToJsonString($RelaxedJsonOptions) } else { $root.ToJsonString() }
        return @{ Status = 'Changed'; Json = $out; Relaxed = $Relaxed; HadTargetName = $hadTargetName }
    }
    catch {
        return @{ Status = 'Malformed'; Json = $null; Error = $_.Exception.Message }
    }
}

function Convert-ProvenanceJsonToFit {
    <#
    The transform, keeping the row under the column cap. Attempts, in order, until one fits: with targetid and the
    BFF's default escaping; with targetid and relaxed escaping; without targetid (default, then relaxed). targetid is
    kept ahead of the escaping style because it lets the suggestions preview drop the contributor with its target; the
    escaping style changes only how the same text is written. TooLong when no attempt fits (the row is left as it is).
    #>
    param([string]$Json)
    $result = $null
    foreach ($attempt in @(@($true, $false), @($true, $true), @($false, $false), @($false, $true))) {
        $result = Convert-ProvenanceJson -Json $Json -AddTargetId $attempt[0] -Relaxed $attempt[1]
        if ($result.Status -ne 'Changed' -or $result.Json.Length -le $ColumnMaxLength) { return $result }
    }
    return @{ Status = 'TooLong'; Json = $null }
}

function Get-RunExitCode {
    <# 1 when a row is still over the cap (dry run and -Apply), or under -Apply when a write failed or conflicted. #>
    param($Counts, [bool]$IsDryRun)
    if ($Counts.tooLong -gt 0) { return 1 }
    if (-not $IsDryRun -and ($Counts.failed -gt 0 -or $Counts.conflict -gt 0)) { return 1 }
    return 0
}

# ── Self-test (offline) ───────────────────────────────────────────────────────────────────────────────────────────
if ($SelfTest) {
    $failures = [System.Collections.Generic.List[string]]::new()
    function Assert-True([bool]$Condition, [string]$What) { if (-not $Condition) { $failures.Add($What) } }

    $target = '11111111-1111-1111-1111-111111111111'
    $doc = '22222222-2222-2222-2222-222222222222'
    # Synthetic display values only. Quotes are written escaped as the BFF writes them (").
    $q = [string][char]92 + 'u0022'   # the JSON escape for a double quote, as the BFF writes it
    $v1 = '{"version":1,"direction":"Incoming","decision":{"status":"Suggested","autoFiled":false,"killSwitchEnabled":true,' +
        '"autoFileThreshold":0.85,"topDeterministicConfidence":0.9500,"topConfidence":0.97,"aiInvolved":false,"reason":"engine reason"},' +
        '"rungsFired":["RecordNameMatch"],"candidates":[{"field":"sprk_regardingmatter","targetEntity":"sprk_matter","targetId":"' + $target + '",' +
        '"reinforcedConfidence":0.97,"deterministicConfidence":0.95,"written":false,"conflict":false,"contributors":[' +
        '{"rung":"RecordNameMatch","confidence":0.95,"provenance":"record-name-match:sprk_matter:where=subject:matched=name:name=' + $q + 'Synthetic: Alpha v Beta' + $q + ':number=' + $q + 'SYN-000001' + $q + ':reason=' + $q + 'name in subject' + $q + '"},' +
        '{"rung":"ContactNameMatch","confidence":0.72,"provenance":"contact-name-match:where=subject:matched=fullname:name=' + $q + 'Synthetic Person' + $q + ':reason=' + $q + 'name in subject' + $q + '"},' +
        '{"rung":"DocumentAssociation","confidence":0.65,"provenance":"attachment-document:document=' + $doc + ':name=' + $q + 'Synthetic file.pdf' + $q + ':link=sprk_matter:target=sprk_matter"},' +
        '{"rung":"SemanticMatch","confidence":0.72,"provenance":"semantic:sprk_matter:score=0.72:Name match: Synthetic Alpha; Description match: synthetic text"},' +
        '{"rung":"ThreadContinuity","confidence":1.0,"provenance":"thread:ancestor:<m@x>-parent:' + $doc + ':sprk_regardingmatter:parent=resolved"}]}],' +
        '"signals":[{"category":"court-notice","confidence":0.6,"provenance":"ai-classify:category=court-notice:urgency=urgent:types=[sprk_matter]:actions=[x]:Rationale text.","obligations":["respond"]}]}'

    $r = Convert-ProvenanceJsonToFit -Json $v1
    Assert-True ($r.Status -eq 'Changed') 'v1 row with display values is Changed'
    $out = "$($r.Json)"
    foreach ($needle in 'Synthetic: Alpha', 'SYN-000001', 'Synthetic Person', 'Synthetic file', 'Synthetic Alpha', 'synthetic text', ('name=' + $q), ('number=' + $q), 'name="', 'number="') {
        Assert-True (-not $out.Contains($needle, [StringComparison]::Ordinal)) "output must not contain '$needle'"
    }
    $parsed = [System.Text.Json.Nodes.JsonNode]::Parse($out)
    $contribs = @($parsed['candidates'][0]['contributors'] | ForEach-Object { $_['provenance'].GetValue[string]() })
    Assert-True ($contribs[0] -ceq 'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"') 'record-name-match id-only form'
    Assert-True ($contribs[1] -ceq 'contact-name-match:where=subject:matched=fullname:reason="name in subject"') 'contact-name-match id-only form'
    Assert-True ($contribs[2] -ceq "attachment-document:document=${doc}:link=sprk_matter:target=sprk_matter:targetid=$target") 'attachment-document id-only form + targetid'
    Assert-True ($contribs[3] -ceq "semantic:sprk_matter:score=0.72:$SemanticReason") 'semantic id-only form'
    Assert-True ($contribs[4].StartsWith('thread:ancestor:<m@x>', [StringComparison]::Ordinal)) 'other contributors untouched'
    Assert-True ($parsed['signals'][0]['provenance'].GetValue[string]().EndsWith(':Rationale text.', [StringComparison]::Ordinal)) 'ai-classify signal untouched'
    Assert-True ($parsed['version'].GetValue[int]() -eq 2) 'version becomes 2'
    Assert-True ($out.Contains('"topDeterministicConfidence":0.9500', [StringComparison]::Ordinal)) 'numbers kept exactly as stored'
    Assert-True ($out.Contains('"reason":"engine reason"', [StringComparison]::Ordinal)) 'decision untouched'
    Assert-True ($out.Contains($q + 'name in subject' + $q, [StringComparison]::Ordinal)) 'escaping matches the BFF writer'

    $again = Convert-ProvenanceJsonToFit -Json $out
    Assert-True ($again.Status -eq 'Unchanged') 'idempotent: a rewritten row is Unchanged'

    $clean = '{"version":1,"direction":"Incoming","decision":{"status":"Resolved","reason":"r"},"rungsFired":[],"candidates":[{"targetId":"' + $target + '","contributors":[{"rung":"ThreadContinuity","confidence":1,"provenance":"thread:ancestor:x"}]}],"signals":[]}'
    Assert-True ((Convert-ProvenanceJsonToFit -Json $clean).Status -eq 'Unchanged') 'a row with no display values is Unchanged'

    foreach ($bad in '{"version":1,"candidates":[', 'not json', '[]', '{"candidates":{}}', '{"candidates":[{"contributors":[{"provenance":5}]}]}') {
        Assert-True ((Convert-ProvenanceJsonToFit -Json $bad).Status -eq 'Malformed') "malformed is skipped: $bad"
    }

    # Near the column cap: targetid is not appended when it would push the row over.
    $pad = 'x' * ($ColumnMaxLength - $v1.Length - 30)
    $nearCap = $v1.Replace('"reason":"engine reason"', '"reason":"' + $pad + '"')
    $capped = Convert-ProvenanceJsonToFit -Json $nearCap
    Assert-True ($capped.Status -eq 'Changed' -and $capped.Json.Length -le $ColumnMaxLength) 'near-cap row still fits'

    # A short file name on a row 10 characters under the cap: appending targetid would overflow, so it is left out and
    # the file name is still removed.
    $short = '{"version":1,"direction":"Incoming","decision":{"status":"Suggested","reason":"PAD"},"rungsFired":[],' +
        '"candidates":[{"targetId":"' + $target + '","contributors":[{"rung":"DocumentAssociation","confidence":0.65,' +
        '"provenance":"attachment-document:document=' + $doc + ':name=' + $q + 'a' + $q + ':link=sprk_matter:target=sprk_matter"}]}],"signals":[]}'
    $short = $short.Replace('PAD', 'y' * ($ColumnMaxLength - 10 - ($short.Length - 3)))
    Assert-True ($short.Length -eq $ColumnMaxLength - 10) 'fixture is 10 under the cap'
    $fallback = Convert-ProvenanceJsonToFit -Json $short
    Assert-True ($fallback.Status -eq 'Changed' -and $fallback.Json.Length -le $ColumnMaxLength) 'over-cap targetid falls back and fits'
    Assert-True (-not "$($fallback.Json)".Contains('targetid=', [StringComparison]::Ordinal)) 'targetid left out when it would overflow'
    Assert-True (-not "$($fallback.Json)".Contains(':name=', [StringComparison]::Ordinal)) 'file name removed in the fallback'

    # Raw double quotes inside a stored value (rows from before quotes were neutralized): the whole value goes, up to the
    # next known key, and nothing of it is left behind.
    $rawQuoteCases = [ordered]@{
        'record-name-match:sprk_matter:where=subject:matched=name:name="Smith "Slippery" Co":number="N-1":reason="name in subject"' =
            'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"'
        'record-name-match:sprk_matter:where=body:matched=number:name="Plain":number="N "7" B":reason="reference number in body"' =
            'record-name-match:sprk_matter:where=body:matched=number:reason="reference number in body"'
        'record-name-match:sprk_matter:where=subject:matched=name:name="Ends "quoted""' =
            'record-name-match:sprk_matter:where=subject:matched=name'
        'contact-name-match:where=body:matched=fullname:name="Ann "AJ" Lee":reason="name in body"' =
            'contact-name-match:where=body:matched=fullname:reason="name in body"'
        'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"' =
            'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"'
        'contact-name-match:where=subject:matched=fullname:reason="name in subject"' =
            'contact-name-match:where=subject:matched=fullname:reason="name in subject"'
    }
    foreach ($case in $rawQuoteCases.GetEnumerator()) {
        $got = ConvertTo-IdOnlyProvenanceString -Text $case.Key -TargetId $null -AddTargetId $false
        Assert-True ($got -ceq $case.Value) "raw-quote value removed whole: '$($case.Key)' -> '$got'"
    }
    $attachmentRaw = "attachment-document:document=${doc}:name=`"Draft `"v2`" final.pdf`":link=sprk_matter:target=sprk_matter"
    $gotAttachment = ConvertTo-IdOnlyProvenanceString -Text $attachmentRaw -TargetId $target -AddTargetId $true
    Assert-True ($gotAttachment -ceq "attachment-document:document=${doc}:link=sprk_matter:target=sprk_matter:targetid=$target") "attachment-document raw-quote file name removed whole: '$gotAttachment'"
    $attachmentClean = "attachment-document:document=${doc}:link=sprk_matter:target=sprk_matter:targetid=$target"
    Assert-True ((ConvertTo-IdOnlyProvenanceString -Text $attachmentClean -TargetId $target -AddTargetId $true) -ceq $attachmentClean) 'clean attachment-document unchanged'

    # The same raw-quote row through the JSON path (stored escaped as "), and an already id-only row that must not change.
    $rawRow = '{"version":1,"direction":"Incoming","decision":{"status":"Suggested","reason":"r"},"rungsFired":[],"candidates":[{"targetId":"' + $target + '","contributors":[' +
        '{"rung":"RecordNameMatch","confidence":0.95,"provenance":"record-name-match:sprk_matter:where=subject:matched=name:name=' + $q + 'Smith ' + $q + 'Slippery' + $q + ' Co' + $q + ':number=' + $q + 'N-1' + $q + ':reason=' + $q + 'name in subject' + $q + '"}]}],"signals":[]}'
    $rawResult = Convert-ProvenanceJsonToFit -Json $rawRow
    Assert-True ($rawResult.Status -eq 'Changed') 'raw-quote row is Changed'
    $rawOut = [System.Text.Json.Nodes.JsonNode]::Parse("$($rawResult.Json)")['candidates'][0]['contributors'][0]['provenance'].GetValue[string]()
    Assert-True ($rawOut -ceq 'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"') "raw-quote row id-only form: '$rawOut'"
    foreach ($needle in 'Slippery', 'Smith', 'N-1') { Assert-True (-not "$($rawResult.Json)".Contains($needle, [StringComparison]::Ordinal)) "raw-quote row output must not contain '$needle'" }

    $alreadyClean = '{"version":2,"direction":"Incoming","decision":{"status":"Suggested","reason":"r"},"rungsFired":[],"candidates":[{"targetId":"' + $target + '","contributors":[' +
        '{"rung":"RecordNameMatch","confidence":0.95,"provenance":"record-name-match:sprk_matter:where=subject:matched=name:reason=' + $q + 'name in subject' + $q + '"},' +
        '{"rung":"ContactNameMatch","confidence":0.72,"provenance":"contact-name-match:where=subject:matched=fullname:reason=' + $q + 'name in subject' + $q + '"},' +
        '{"rung":"DocumentAssociation","confidence":0.65,"provenance":"attachment-document:document=' + $doc + ':link=sprk_matter:target=sprk_matter:targetid=' + $target + '"},' +
        '{"rung":"SemanticMatch","confidence":0.72,"provenance":"semantic:sprk_matter:score=0.72:' + $SemanticReason + '"}]}],"signals":[]}'
    Assert-True ((Convert-ProvenanceJsonToFit -Json $alreadyClean).Status -eq 'Unchanged') 'an already id-only row is Unchanged'

    # Overflow, then relaxed escaping: a row the client saved with raw non-ASCII text and \" fits the cap as stored, grows
    # past it under the default encoder (é, →, "), and fits again with relaxed escaping.
    $bs = [string][char]92
    $clientRow = '{"version":1,"direction":"Incoming","decision":{"status":"Suggested","reason":"PAD"},"rungsFired":[],"candidates":[{"targetId":"' + $target + '","contributors":[' +
        '{"rung":"RecordNameMatch","confidence":0.95,"provenance":"record-name-match:sprk_matter:where=subject:matched=name:name=' + $bs + '"Caf' + [char]0xE9 + ' ' + [char]0x2192 + ' Synthetic' + $bs + '":reason=' + $bs + '"name in subject' + $bs + '""}]}],"signals":[]}'
    $clientRow = $clientRow.Replace('PAD', ([string][char]0xE9) * ($ColumnMaxLength - ($clientRow.Length - 3)))
    Assert-True ($clientRow.Length -eq $ColumnMaxLength) 'client-saved fixture is exactly at the cap'
    $defaultOnly = Convert-ProvenanceJson -Json $clientRow -AddTargetId $false -Relaxed $false
    Assert-True ($defaultOnly.Status -eq 'Changed' -and $defaultOnly.Json.Length -gt $ColumnMaxLength) 'fixture overflows under the default encoder'
    $relaxedFit = Convert-ProvenanceJsonToFit -Json $clientRow
    Assert-True ($relaxedFit.Status -eq 'Changed') "overflowing row is rewritten with relaxed escaping (status $($relaxedFit.Status))"
    Assert-True ($relaxedFit.Relaxed -eq $true) 'relaxed escaping was used'
    Assert-True ("$($relaxedFit.Json)".Length -le $ColumnMaxLength) 'relaxed row fits the cap'
    Assert-True ("$($relaxedFit.Json)".Contains([string][char]0xE9, [StringComparison]::Ordinal)) 'relaxed row keeps raw non-ASCII text'
    Assert-True (-not "$($relaxedFit.Json)".Contains('Synthetic', [StringComparison]::Ordinal)) 'relaxed row has no display value'
    $relaxedProv = if ($relaxedFit.Status -eq 'Changed') { [System.Text.Json.Nodes.JsonNode]::Parse("$($relaxedFit.Json)")['candidates'][0]['contributors'][0]['provenance'].GetValue[string]() } else { $null }
    Assert-True ($relaxedProv -ceq 'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"') "relaxed row id-only form: '$relaxedProv'"

    # Still over the cap after relaxed escaping (characters outside the Basic Multilingual Plane are escaped by both
    # encoders): TooLong, and the run's exit code is non-zero in the dry run and under -Apply.
    $wide = [char]::ConvertFromUtf32(0x1F600)
    $stuckRow = $clientRow.Replace(([string][char]0xE9) * 10, $wide * 5)
    $stuck = Convert-ProvenanceJsonToFit -Json $stuckRow
    Assert-True ($stuck.Status -eq 'TooLong') "row over the cap after relaxed escaping is TooLong (status $($stuck.Status))"
    $base = @{ scanned = 1; alreadyIdOnly = 0; wouldChange = 0; changed = 0; conflict = 0; failed = 0; malformed = 0; tooLong = 0 }
    Assert-True ((Get-RunExitCode -Counts $base -IsDryRun $true) -eq 0) 'exit 0: dry run, nothing over the cap'
    Assert-True ((Get-RunExitCode -Counts $base -IsDryRun $false) -eq 0) 'exit 0: apply, nothing over the cap'
    $over = $base.Clone(); $over.tooLong = 1
    Assert-True ((Get-RunExitCode -Counts $over -IsDryRun $true) -eq 1) 'exit 1: dry run with a row over the cap'
    Assert-True ((Get-RunExitCode -Counts $over -IsDryRun $false) -eq 1) 'exit 1: apply with a row over the cap'
    $conflicted = $base.Clone(); $conflicted.conflict = 1
    Assert-True ((Get-RunExitCode -Counts $conflicted -IsDryRun $false) -eq 1) 'exit 1: apply with a conflict'

    # A stored candidate targetName is a display value: removed from every candidate entry, and the row is counted.
    $named = '{"version":1,"direction":"Incoming","decision":{"status":"Suggested","reason":"r"},"rungsFired":[],"candidates":[' +
        '{"field":"sprk_regardingmatter","targetEntity":"sprk_matter","targetId":"' + $target + '","targetName":"Synthetic Named Matter","contributors":[{"rung":"ThreadContinuity","confidence":1,"provenance":"thread:ancestor:x"}]},' +
        '{"field":"sprk_regardingproject","targetEntity":"sprk_project","targetId":"' + $doc + '","targetName":"Synthetic Named Project"}],"signals":[]}'
    $namedResult = Convert-ProvenanceJsonToFit -Json $named
    Assert-True ($namedResult.Status -eq 'Changed') "a row with a candidate targetName is Changed (status $($namedResult.Status))"
    Assert-True ($namedResult.HadTargetName -eq $true) 'a row with a candidate targetName is counted'
    Assert-True (-not "$($namedResult.Json)".Contains('targetName', [StringComparison]::Ordinal)) 'targetName removed from every candidate'
    Assert-True (-not "$($namedResult.Json)".Contains('Synthetic Named', [StringComparison]::Ordinal)) 'no stored candidate name is left'
    # (assigned inside the if: an if-expression would enumerate the JsonObject into its key/value pairs)
    $namedParsed = $null
    if ($namedResult.Status -eq 'Changed') { $namedParsed = [System.Text.Json.Nodes.JsonNode]::Parse("$($namedResult.Json)") }
    Assert-True ($null -ne $namedParsed -and $namedParsed['version'].GetValue[int]() -eq 2) 'a row cleaned of targetName becomes version 2'
    Assert-True ($null -ne $namedParsed -and $namedParsed['candidates'][1]['targetId'].GetValue[string]() -ceq $doc) 'candidate ids kept'
    Assert-True ((Convert-ProvenanceJsonToFit -Json "$($namedResult.Json)").Status -eq 'Unchanged') 'idempotent: a row cleaned of targetName is Unchanged'
    $unnamed = Convert-ProvenanceJsonToFit -Json $alreadyClean
    Assert-True ($unnamed.Status -eq 'Unchanged' -and $unnamed.HadTargetName -ne $true) 'a row with no targetName is Unchanged and not counted'

    if ($failures.Count -eq 0) { Write-Host 'SELF-TEST PASS' -ForegroundColor Green; exit 0 }
    Write-Host "SELF-TEST FAIL ($($failures.Count)):" -ForegroundColor Red
    $failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}

# ── Run ─────────────────────────────────────────────────────────────────────────────────────────────────────────────
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$IsDryRun = -not $Apply.IsPresent

$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
}

$org = (Invoke-RestMethod -Uri "$Api/organizations?`$select=name" -Headers $headers -Method Get).value[0].name
Write-Host "Environment : $EnvironmentUrl (org '$org')"
Write-Host ("Mode        : {0}" -f $(if ($IsDryRun) { 'DRY RUN (no writes)' } else { 'APPLY' }))

$counts = [ordered]@{ scanned = 0; alreadyIdOnly = 0; wouldChange = 0; changed = 0; conflict = 0; failed = 0; malformed = 0; tooLong = 0; relaxed = 0; targetName = 0 }
$readHeaders = $headers.Clone(); $readHeaders['Prefer'] = "odata.maxpagesize=$PageSize"
$next = "$Api/sprk_communications?`$select=sprk_communicationid,sprk_associationprovenance&`$filter=sprk_associationprovenance ne null"

while ($next) {
    $page = Invoke-RestMethod -Uri $next -Headers $readHeaders -Method Get
    foreach ($row in @($page.value)) {
        $counts.scanned++
        $result = Convert-ProvenanceJsonToFit -Json $row.sprk_associationprovenance
        # (if/elseif, not switch: inside a switch, 'continue' would only leave the switch, not skip the row)
        if ($result.Status -eq 'Unchanged') { $counts.alreadyIdOnly++; continue }
        elseif ($result.Status -eq 'Malformed') { $counts.malformed++; continue }
        elseif ($result.Status -eq 'TooLong') { $counts.tooLong++; continue }

        $counts.wouldChange++
        if ($result.Relaxed) { $counts.relaxed++ }
        if ($result.HadTargetName) { $counts.targetName++ }
        if ($IsDryRun) { continue }

        $h = $headers.Clone()
        $h['If-Match'] = $row.'@odata.etag'
        try {
            Invoke-RestMethod -Uri "$Api/sprk_communications($($row.sprk_communicationid))" -Headers $h -Method Patch `
                -Body (@{ sprk_associationprovenance = $result.Json } | ConvertTo-Json -Compress) | Out-Null
            $counts.changed++
        }
        catch {
            $status = $_.Exception.Response.StatusCode.value__
            if ($status -eq 412) { $counts.conflict++ } else { $counts.failed++ }
        }
    }
    $next = $page.'@odata.nextLink'
    Write-Host ("  ... scanned {0}" -f $counts.scanned) -ForegroundColor Gray
}

Write-Host ''
Write-Host ("Rows with provenance : {0}" -f $counts.scanned)
Write-Host ("Already id-only      : {0}" -f $counts.alreadyIdOnly)
Write-Host ("{0,-21}: {1}" -f $(if ($IsDryRun) { 'Would rewrite' } else { 'To rewrite' }), $counts.wouldChange)
Write-Host ("Malformed (skipped)  : {0}" -f $counts.malformed)
Write-Host ("Over the cap (skip)  : {0}" -f $counts.tooLong)
Write-Host ("Relaxed escaping     : {0}  (rewritten rows that fit the cap only with relaxed escaping)" -f $counts.relaxed)
Write-Host ("Candidate targetName : {0}  (rewritten rows that had a stored candidate targetName; expected 0)" -f $counts.targetName)
if ($counts.tooLong -gt 0) {
    Write-Host ("{0} row(s) are still over the {1}-character cap after relaxed escaping; they were skipped and keep the earlier format." -f $counts.tooLong, $ColumnMaxLength) -ForegroundColor Yellow
}
$exitCode = Get-RunExitCode -Counts $counts -IsDryRun $IsDryRun
if (-not $IsDryRun) {
    Write-Host ("Rewritten            : {0}" -f $counts.changed)
    Write-Host ("Changed since read   : {0}  (re-run to pick these up)" -f $counts.conflict)
    Write-Host ("Failed               : {0}" -f $counts.failed)
    if ($exitCode -ne 0) { Write-Host "`nAPPLY finished with rows not rewritten (exit 1)." -ForegroundColor Yellow; exit $exitCode }
    Write-Host "`nAPPLY complete." -ForegroundColor Green
    exit 0
}
Write-Host "`nDRY RUN complete — nothing was written. Re-run with -Apply." -ForegroundColor Cyan
exit $exitCode
