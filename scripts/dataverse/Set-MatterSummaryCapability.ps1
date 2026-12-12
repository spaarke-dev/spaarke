<#
.SYNOPSIS
    Creates the matter-summary capability rows and retargets the matter-summary Binding onto them.

.DESCRIPTION
    spaarkeai-mcp-bff-api-r2 task 032d (design: projects/spaarkeai-mcp-bff-api-r2/notes/032-design.md, item 7).
    One producer for a matter's AI summary: the matter-summary Binding. This script makes three data changes, in order:

      (a) UPSERT sprk_analysisaction "SUM-MATTER@v1"          coded; sprk_workflowclass = MatterSummaryWorkflow;
                                                              input schema {} (the matter is the session's host record);
                                                              output schema = sum-chat-v1.
      (b) UPSERT sprk_analysisaction "SUM-MATTER-NARRATE@v1"  prompted; output schema = sum-chat-v1 (tldr[1..3], summary,
                                                              keywords, entities). The system prompt is NOT authored here:
                                                              another part of task 032 drafts it. Pass it with
                                                              -NarrateSystemPromptFile.
      (c) RETARGET Binding sprk_playbookconsumer 05618e5d-ab79-f111-ab0e-7ced8ddc4cc6 (chat-summarize / matter-summary)
                                                              from action SUM-CHAT@v1 to SUM-MATTER@v1, and reword its name and
                                                              tool description to "Summarize the current matter".
                                                              sprk_playbook stays null (ADR-039: no new node graph).

    Idempotent: a row already at the wanted value reports "no change", and re-running a converged environment writes
    nothing. It never deletes. Name, tool description and the other Binding fields come from the repo seed
    infra/dataverse/sprk_playbookconsumer-rows.json (the row consumerType chat-summarize, consumerCode matter-summary), so the
    seed and the environment cannot drift apart. The input schema comes from infra/dataverse/inputschemas/sum-matter-v1.input.schema.json.

    GUARD (step c): the Binding is retargeted only when SUM-MATTER-NARRATE@v1 has a system prompt (already on the row, or supplied
    with -NarrateSystemPromptFile). Retargeting earlier would route every "summarize the matter" call into a workflow whose
    narrate step has no prompt. Steps (a) and (b) still run, so the rows exist and the prompt can be added later.

    OWNER-GATED: this changes data on a live environment. Run it only with the owner's go, and run -WhatIf first.

.PARAMETER EnvironmentUrl
    Dataverse environment URL, e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER NarrateSystemPromptFile
    Path to the JPS system prompt for SUM-MATTER-NARRATE@v1 (the file's whole text is the column value). PLACEHOLDER: the prompt is
    drafted by another part of task 032 and is not in this script. Omit to leave the row's prompt untouched.

.PARAMETER NarrateModelTier
    Fast, Standard or Reasoning. Applied to SUM-MATTER-NARRATE@v1. Default Standard (the narrate step reads a whole matter's
    facts, a heavier input than SUM-CHAT@v1's Fast file summary).

.PARAMETER WhatIf
    Print what would change; write nothing.

.EXAMPLE
    pwsh scripts/dataverse/Set-MatterSummaryCapability.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -WhatIf

.EXAMPLE
    pwsh scripts/dataverse/Set-MatterSummaryCapability.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -NarrateSystemPromptFile ./sum-matter-narrate.prompt.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$EnvironmentUrl,
    [string]$NarrateSystemPromptFile,
    [ValidateSet('Fast', 'Standard', 'Reasoning')][string]$NarrateModelTier = 'Standard',
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$BaseUrl = "$EnvironmentUrl/api/data/v9.2"

# ---------------------------------------------------------------------------
# Constants
# ---------------------------------------------------------------------------
$BindingId = '05618e5d-ab79-f111-ab0e-7ced8ddc4cc6'
$BindingConsumerType = 'chat-summarize'
$BindingConsumerCode = 'matter-summary'
$CodedActionCode = 'SUM-MATTER@v1'
$NarrateActionCode = 'SUM-MATTER-NARRATE@v1'
$OldActionCode = 'SUM-CHAT@v1'
$WorkflowClass = 'MatterSummaryWorkflow'
$KindPrompted = 100000000   # sprk_kind Choice: Prompted
$KindCoded = 100000001      # sprk_kind Choice: Coded
$TierValues = @{ 'Fast' = 100000000; 'Standard' = 100000001; 'Reasoning' = 100000002 }   # sprk_modeltier Choice

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$InputSchemaFile = Join-Path $RepoRoot 'infra/dataverse/inputschemas/sum-matter-v1.input.schema.json'
$OutputSchemaFile = Join-Path $RepoRoot 'infra/dataverse/outputschemas/sum-chat-v1.schema.json'
$SeedFile = Join-Path $RepoRoot 'infra/dataverse/sprk_playbookconsumer-rows.json'

# ---------------------------------------------------------------------------
# Auth + HTTP
# ---------------------------------------------------------------------------
$token = (az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv).Trim()
if ($LASTEXITCODE -ne 0 -or -not $token) { throw "az account get-access-token failed (run 'az login')" }
$headers = @{
    Authorization = "Bearer $token"; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'
    Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'
    Consistency = 'Strong'
}

function Invoke-DvGet([string]$Path) {
    return Invoke-RestMethod -Headers $headers -Uri "$BaseUrl/$Path" -Method Get
}

function Invoke-DvWrite([string]$Method, [string]$Path, [hashtable]$Body) {
    # UTF-8 bytes, not a string: Invoke-RestMethod would otherwise re-encode the JSON as ISO-8859-1.
    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 30))
    return Invoke-RestMethod -Headers $headers -Uri "$BaseUrl/$Path" -Method $Method -Body $bytes
}

# ---------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------

# Compact JSON text for a JSON file's whole content, or a member of it. Used for schema columns, which Dataverse stores as text.
function ConvertTo-CompactJson($Value) { return ($Value | ConvertTo-Json -Depth 30 -Compress) }

# Equality for text columns: ignore CRLF vs LF, and compare JSON documents structurally when both sides parse.
function Test-SameText($Current, $Wanted, [bool]$AsJson) {
    if ([string]::IsNullOrEmpty([string]$Current) -and [string]::IsNullOrEmpty([string]$Wanted)) { return $true }
    $a = ([string]$Current).Replace("`r`n", "`n").Trim()
    $b = ([string]$Wanted).Replace("`r`n", "`n").Trim()
    if ($AsJson) {
        try { return (ConvertTo-CompactJson ($a | ConvertFrom-Json)) -eq (ConvertTo-CompactJson ($b | ConvertFrom-Json)) } catch { Write-Verbose "Not comparable as JSON, comparing as text: $($_.Exception.Message)" }
    }
    return $a -ceq $b
}

# Upsert one sprk_analysisaction by sprk_actioncode. $Wanted maps column -> value. $JsonColumns names the columns compared as JSON.
# Returns @{ Id = <guid or $null when WhatIf creates>; Row = <existing row or $null> }.
function Set-ActionRow([string]$Code, [hashtable]$Wanted, [string[]]$JsonColumns, [string]$Label) {
    $escaped = $Code.Replace("'", "''")
    $cols = @('sprk_analysisactionid') + @($Wanted.Keys)
    $existing = @((Invoke-DvGet "sprk_analysisactions?`$select=$($cols -join ',')&`$filter=sprk_actioncode eq '$escaped'").value)
    if ($existing.Count -gt 1) { throw "More than one sprk_analysisaction has sprk_actioncode '$Code' (found $($existing.Count)). Resolve by hand." }

    if ($existing.Count -eq 0) {
        $body = @{ sprk_actioncode = $Code; sprk_allowsknowledge = $false }
        foreach ($k in $Wanted.Keys) { if ($null -ne $Wanted[$k]) { $body[$k] = $Wanted[$k] } }
        if ($WhatIf) {
            Write-Host "[$Label] would CREATE $Code ($($body.Keys | Sort-Object | Join-String -Separator ', '))" -ForegroundColor Gray
            return @{ Id = $null; Row = $null }
        }
        $resp = Invoke-RestMethod -Headers ($headers + @{ Prefer = 'return=representation' }) -Uri "$BaseUrl/sprk_analysisactions?`$select=sprk_analysisactionid" -Method Post `
            -Body ([System.Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 30)))
        Write-Host "[$Label] CREATED $Code [$($resp.sprk_analysisactionid)]" -ForegroundColor Green
        return @{ Id = $resp.sprk_analysisactionid; Row = $null }
    }

    $row = $existing[0]
    $patch = @{}
    foreach ($k in $Wanted.Keys) {
        if ($null -eq $Wanted[$k]) { continue }   # null = "leave as is"
        $same = if ($Wanted[$k] -is [string]) { Test-SameText $row.$k $Wanted[$k] ($JsonColumns -contains $k) } else { $row.$k -eq $Wanted[$k] }
        if (-not $same) { $patch[$k] = $Wanted[$k] }
    }
    if ($patch.Count -eq 0) {
        Write-Host "[$Label] no change ($Code [$($row.sprk_analysisactionid)] already matches)" -ForegroundColor Yellow
    }
    elseif ($WhatIf) {
        Write-Host "[$Label] would PATCH $Code [$($row.sprk_analysisactionid)]: $($patch.Keys | Sort-Object | Join-String -Separator ', ')" -ForegroundColor Gray
    }
    else {
        Invoke-DvWrite 'Patch' "sprk_analysisactions($($row.sprk_analysisactionid))" $patch | Out-Null
        Write-Host "[$Label] PATCHED $Code [$($row.sprk_analysisactionid)]: $($patch.Keys | Sort-Object | Join-String -Separator ', ')" -ForegroundColor Green
    }
    return @{ Id = $row.sprk_analysisactionid; Row = $row }
}

# ---------------------------------------------------------------------------
# Inputs from the repo (single sources)
# ---------------------------------------------------------------------------
foreach ($f in @($InputSchemaFile, $OutputSchemaFile, $SeedFile)) { if (-not (Test-Path $f)) { throw "Missing repo file: $f" } }

$inputSchemaText = ConvertTo-CompactJson ((Get-Content $InputSchemaFile -Raw -Encoding UTF8 | ConvertFrom-Json).inputSchema)

# Output schema: the live SUM-CHAT@v1 value when present (known to work with Structured Outputs on this environment), else the repo mirror
# without its documentation-only members.
$outputSchemaText = $null
$oldRows = @((Invoke-DvGet "sprk_analysisactions?`$select=sprk_analysisactionid,sprk_outputschemajson&`$filter=sprk_actioncode eq '$OldActionCode'").value)
if ($oldRows.Count -eq 1 -and $oldRows[0].sprk_outputschemajson) { $outputSchemaText = [string]$oldRows[0].sprk_outputschemajson }
if (-not $outputSchemaText) {
    $schema = Get-Content $OutputSchemaFile -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($doc in @('$id', 'title', 'description')) { $schema.PSObject.Properties.Remove($doc) }
    $outputSchemaText = ConvertTo-CompactJson $schema
    Write-Host "Output schema: repo mirror sum-chat-v1.schema.json (live $OldActionCode value not found)" -ForegroundColor DarkGray
}
else { Write-Host "Output schema: copied from the live $OldActionCode row" -ForegroundColor DarkGray }

$narratePrompt = $null
if ($NarrateSystemPromptFile) {
    if (-not (Test-Path $NarrateSystemPromptFile)) { throw "-NarrateSystemPromptFile not found: $NarrateSystemPromptFile" }
    $narratePrompt = Get-Content $NarrateSystemPromptFile -Raw -Encoding UTF8
    if ([string]::IsNullOrWhiteSpace($narratePrompt)) { throw "-NarrateSystemPromptFile is empty: $NarrateSystemPromptFile" }
}

$seedRow = @((Get-Content $SeedFile -Raw -Encoding UTF8 | ConvertFrom-Json).rows |
        Where-Object { $_.consumerType -eq $BindingConsumerType -and $_.consumerCode -eq $BindingConsumerCode -and $_.environment -eq '*' })
if ($seedRow.Count -ne 1) { throw "Expected exactly one seed row $BindingConsumerType/$BindingConsumerCode in $SeedFile, found $($seedRow.Count)." }
$seedRow = $seedRow[0]
if ($seedRow.actionCode -ne $CodedActionCode) { throw "Seed row actionCode is '$($seedRow.actionCode)', expected '$CodedActionCode'. Fix the seed before running." }

Write-Host "Environment: $EnvironmentUrl$(if ($WhatIf) { '   (WhatIf: nothing is written)' })" -ForegroundColor Cyan

# ---------------------------------------------------------------------------
# (a) SUM-MATTER@v1 - coded
# ---------------------------------------------------------------------------
$codedWanted = @{
    sprk_name            = 'Summarize Matter (Coded Composite)'
    sprk_description     = "SUM-MATTER@v1: the matter-summary capability. Executes the registered ICodedWorkflow class $WorkflowClass, which reads the matter's non-secured fields, health grade, latest events, latest document summaries and finance rollup as the caller, then narrates through the $NarrateActionCode Action (output schema sum-chat-v1: tldr, summary, keywords, entities). The matter is the session's host record, so the input schema is empty. The result is persisted to sprk_matter.sprk_recordsummary through OutputRouter as a work-product envelope. Dispatched through the chat-summarize/matter-summary Binding. Control flow is code; behavior is data (ADR-039)."
    sprk_kind            = $KindCoded
    sprk_workflowclass   = $WorkflowClass
    sprk_inputschema     = $inputSchemaText
    sprk_outputschemajson = $outputSchemaText
}
$coded = Set-ActionRow $CodedActionCode $codedWanted @('sprk_inputschema', 'sprk_outputschemajson') 'a'

# ---------------------------------------------------------------------------
# (b) SUM-MATTER-NARRATE@v1 - prompted
# ---------------------------------------------------------------------------
$narrateWanted = @{
    sprk_name             = 'Summarize Matter - Narrate'
    sprk_description      = "SUM-MATTER-NARRATE@v1: the narration step of $CodedActionCode. A prompted Action that turns the matter facts the $WorkflowClass workflow gathers (fields, health, events, documents, finances) into the structured summary (output schema sum-chat-v1: tldr 1-3 bullets, summary up to 2000 characters, keywords, entities). Its system prompt is hot-editable on this row."
    sprk_kind             = $KindPrompted
    sprk_modeltier        = $TierValues[$NarrateModelTier]
    sprk_outputschemajson = $outputSchemaText
    sprk_systemprompt     = $narratePrompt   # $null = leave the row's prompt as it is
}
$narrate = Set-ActionRow $NarrateActionCode $narrateWanted @('sprk_outputschemajson') 'b'

$narrateHasPrompt = [bool]$narratePrompt
if (-not $narrateHasPrompt -and $narrate.Id) {
    $p = (Invoke-DvGet "sprk_analysisactions($($narrate.Id))?`$select=sprk_systemprompt").sprk_systemprompt
    $narrateHasPrompt = -not [string]::IsNullOrWhiteSpace([string]$p)
}

# ---------------------------------------------------------------------------
# (c) Retarget the Binding
# ---------------------------------------------------------------------------
$binding = Invoke-DvGet "sprk_playbookconsumers($BindingId)?`$select=sprk_name,sprk_consumertype,sprk_consumercode,sprk_tooldescription,_sprk_action_value,_sprk_playbook_value"
if ($binding.sprk_consumertype -ne $BindingConsumerType -or $binding.sprk_consumercode -ne $BindingConsumerCode) {
    throw "Binding $BindingId is $($binding.sprk_consumertype)/$($binding.sprk_consumercode), expected $BindingConsumerType/$BindingConsumerCode. Refusing to touch it."
}
if ($binding._sprk_playbook_value) {
    Write-Host "[c] WARNING: Binding has sprk_playbook [$($binding._sprk_playbook_value)] set. The design keeps it null (ADR-039: no new node graph); this script does not clear it. Review by hand." -ForegroundColor Yellow
}

if (-not $narrateHasPrompt) {
    Write-Host "[c] SKIPPED: $NarrateActionCode has no system prompt, so the Binding is NOT retargeted (it would route into a workflow whose narrate step has no prompt). Re-run with -NarrateSystemPromptFile once the prompt is drafted." -ForegroundColor Yellow
    return
}

$wantedActionId = $coded.Id
$bindingPatch = @{}
if ($wantedActionId -and $binding._sprk_action_value -ne $wantedActionId) { $bindingPatch['sprk_Action@odata.bind'] = "/sprk_analysisactions($wantedActionId)" }
if (-not $wantedActionId) { $bindingPatch['sprk_Action@odata.bind'] = "/sprk_analysisactions(<id of $CodedActionCode, created in step a>)" }
if (-not (Test-SameText $binding.sprk_name $seedRow.name $false)) { $bindingPatch['sprk_name'] = [string]$seedRow.name }
if (-not (Test-SameText $binding.sprk_tooldescription $seedRow.toolDescription $false)) { $bindingPatch['sprk_tooldescription'] = [string]$seedRow.toolDescription }

if ($bindingPatch.Count -eq 0) {
    Write-Host "[c] no change (Binding $BindingId already targets $CodedActionCode with the wanted name and description)" -ForegroundColor Yellow
}
elseif ($WhatIf) {
    Write-Host "[c] would PATCH Binding $BindingId (currently action [$($binding._sprk_action_value)], name '$($binding.sprk_name)'): $($bindingPatch.Keys | Sort-Object | Join-String -Separator ', ')" -ForegroundColor Gray
}
else {
    Invoke-DvWrite 'Patch' "sprk_playbookconsumers($BindingId)" $bindingPatch | Out-Null
    Write-Host "[c] PATCHED Binding $BindingId : $($bindingPatch.Keys | Sort-Object | Join-String -Separator ', ')" -ForegroundColor Green
}
