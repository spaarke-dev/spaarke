# Task 055 — dev Dataverse change (needs the owner's go; not run)

Environment: dev (`https://spaarkedev1.crm.dynamics.com`) only. The owner (or uac-r2 on the owner's go) runs it with their own `az login`; no session handles credentials. Every step can be undone (shown per step).

## Why

Every Console chat turn builds its tool list from `sprk_analysistool` rows available in Chat or Both (`AgentToolCatalogProjector.ResolveToolsAsync`). On dev:

- **3 rows** name handlers that support Playbook only. Each turn logged an `InvalidOperationException` per row (#4234). After the BFF change in task 055, each turn logs one warning per row and no exception. The data change removes the warning.
- **5 rows** name handlers deleted in July 2026. Each turn logs a warning per row (#4235).

`AnalysisToolService.ListToolsAsync` does not filter on `statecode`, so deactivating a row alone does **not** take it out of the chat list. Each orphan row is therefore both set to Playbook and deactivated.

## Step 1 — the 3 Playbook-only rows: re-seed from the corrected JSON

The seed files now say `sprk_availableincontexts = 100000000` (Playbook). `scripts/Seed-TypedHandlers.ps1` upserts by `sprk_toolcode`.

```powershell
.\scripts\Seed-TypedHandlers.ps1 -OnlyHandler ClauseComparisonHandler -WhatIf
.\scripts\Seed-TypedHandlers.ps1 -OnlyHandler ClauseComparisonHandler
.\scripts\Seed-TypedHandlers.ps1 -OnlyHandler FinancialCalculationToolHandler
.\scripts\Seed-TypedHandlers.ps1 -OnlyHandler FinancialCalculatorHandler
```

Undo: set `sprk_availableincontexts` back to `100000002` on the row.

## Step 2 — the 5 orphan rows: Playbook + inactive

| Row | id | HandlerClass (deleted) |
|---|---|---|
| SYS-Analysis Query | 8e33860b-3d63-f111-ab0c-70a8a53ec687 | AnalysisQueryHandler |
| SYS-Invoke Playbook | 7389739e-ec6d-f111-ab0e-7ced8ddc4a05 | InvokePlaybookHandler |
| SYS-Close Workspace Tab | cc930271-0e71-f111-ab0e-7ced8ddc4a05 | CloseWorkspaceTabHandler |
| SYS-Get Workspace Tab Content | cb930271-0e71-f111-ab0e-7ced8ddc4a05 | GetWorkspaceTabContentHandler |
| SYS-Update Workspace Tab | 806162a3-ec6d-f111-ab0e-7ced8ddc4cc6 | UpdateWorkspaceTabHandler |

```powershell
$org = "https://spaarkedev1.crm.dynamics.com"
$token = az account get-access-token --resource $org --query accessToken -o tsv
$h = @{ Authorization = "Bearer $token"; "Content-Type" = "application/json"; "OData-Version" = "4.0" }
$ids = "8e33860b-3d63-f111-ab0c-70a8a53ec687","7389739e-ec6d-f111-ab0e-7ced8ddc4a05","cc930271-0e71-f111-ab0e-7ced8ddc4a05","cb930271-0e71-f111-ab0e-7ced8ddc4a05","806162a3-ec6d-f111-ab0e-7ced8ddc4cc6"
# Pre-check: each row exists and names the deleted handler
foreach ($id in $ids) { Invoke-RestMethod -Headers $h "$org/api/data/v9.2/sprk_analysistools($id)?`$select=sprk_name,sprk_handlerclass,sprk_availableincontexts,statecode" }
# Change
$body = '{"sprk_availableincontexts":100000000,"statecode":1,"statuscode":2}'
foreach ($id in $ids) { Invoke-RestMethod -Method Patch -Headers $h -Body $body "$org/api/data/v9.2/sprk_analysistools($id)" }
```

Undo: PATCH `{"statecode":0,"statuscode":1,"sprk_availableincontexts":<previous value from the pre-check>}`.

No seed or solution in the repo recreates these rows (`scripts/Seed-TypedHandlers.ps1` records their retirement; the only other mention is an archived project script, `projects/x-ai-spaarke-platform-enhancements-r1/scripts/Create-ToolSeedRecords.ps1`, which is not run).

## New environments

The AI content set that customer provisioning (H12a) writes, `scripts/seed-data/ai-content/sprk_analysistool.json`, carried the same three rows as Both; task 055 set them to Playbook in the repo, and `AnalysisToolSeedRowHandlerGuardTests` now scans that file too. The five orphan rows are not in it. If the set is re-exported from dev (`Export-AiContent.ps1`) before step 1 runs, the three rows would come back as Both and the ArchTest would fail: run step 1 first.

## Check afterwards

One Console chat turn on dev: App Insights for that operation shows no `[FR-10]` / `[FR-11]` tool-row warnings and no `FormatException` (the latter needs the task 055 BFF build).
