# Task Index — spaarkeai-mcp-bff-api-r3 (mcp-r3)

> **Generated**: 2026-12-12 by `/project-pipeline` Step 3 (task-create)
> **Spec**: `../spec.md` · **Plan**: `../plan.md` · **Project manual**: `../CLAUDE.md`
> Status cells carry the bracketed ASCII token (task-create Step 5; FAILURE-MODES G-16). After any status write run `pwsh scripts/check-task-status-drift.ps1`.

## Tasks

| ID | Title | Phase | Status | Dependencies | Parallel | Rigor | Tier |
|----|-------|-------|--------|--------------|----------|-------|------|
| 001 | Copilot host file spikes (a, b, d) | 0 | ✅ [done] | none | A | STANDARD | opus |
| 002 | Pre-fill baseline and queue delay (spike e) | 0 | ✅ [done] | none | A | STANDARD | sonnet |
| 003 | Re-check field-set columns on DEV | 0 | ✅ [done] | none | A | MINIMAL | sonnet |
| 010 | `RecordFieldSets` (FR-14) | 0 | ✅ [done] | none | A | FULL | sonnet |
| 011 | Draft store over `ITenantCache` (FR-15) | 0 | ✅ [done] | none | A | FULL | sonnet |
| 012 | `spaarke_show_record` + `spaarke_get_record_card` (FR-07, FR-08) | 0 | ✅ [done] | 010 | B | FULL | sonnet |
| 013 | Record-card widget, summary mode (FR-09) + embed + CI | 0 | ✅ [done] | 012 | C | FULL | sonnet |
| 019 | Deploy Phase 0 to dev; summary card E2E; routing baseline | 0 | 🔲 [open] | 001, 002, 003, 010, 011, 012, 013 | — (serial) | STANDARD | sonnet |
| 020 | Raise MCP request-body limit (FR-17) | 1 | ✅ [done] | none (mcp-r2 OK) | B | FULL | sonnet |
| 021 | Pre-fill entry point taking tenant + staged files | 1 | ✅ [done] | none (consolidation-r1 OK) | B | FULL | opus |
| 022 | Server-side staged-file save to a record (`StagedDocumentPersistService`) | 1 | ✅ [done] | none | B | FULL | opus |
| 023 | Record pre-fill job handler on `sdap-jobs` (FR-03) | 1 | ✅ [done] | 011, 021 | C | FULL | sonnet |
| 024 | `spaarke_create_record` + `spaarke_get_record_draft` (FR-01, FR-02) | 1 | ✅ [done] | 010, 011, 020, 023 | D | FULL | opus |
| 025 | `spaarke_search_record_lookup` (FR-05) | 1 | ✅ [done] | 010, 012 | C | FULL | sonnet |
| 026 | `spaarke_commit_record_create` (FR-06) | 1 | ✅ [done] | 022, 024 | E | FULL | opus |
| 027 | `hideNextSteps` prop + CreateProjectStep fetch fallback (FR-16, part 1) | 1 | ✅ [done] | none | C | FULL | opus |
| 028 | BFF project↔matter link route (caller); move wizard `$ref` writes onto it (FR-16 part 2) | 1 | ✅ [done] | 027 | — (serial) | FULL | opus |
| 030 | Opt-in host-staged files + discovery fetch seam in the Create wizards (FR-04, FR-16) | 1 | ✅ [done] | 027, 028 | — (serial) | FULL | opus |
| 029 | Record-create widget hosting the Create wizards (FR-04) | 1 | ✅ [done] | 024, 025, 026, 027, 028, 030 | E | FULL | opus |
| 039 | Deploy Phase 1 to dev; create E2E; spike (d); routing eval | 1 | 🔲 [open] | 019, 020–027, 029 | — (serial) | STANDARD | sonnet |
| 040 | Frozen-bytes tests for `DataverseUpdateRecordHandler` | 2 | ✅ [done] | none | A | STANDARD | sonnet |
| 041 | Extract `RecordUpdateService` (FR-13) | 2 | ✅ [done] | 040 | B | FULL | opus |
| 042 | `spaarke_update_record` (FR-10) | 2 | ✅ [done] | 010, 011, 023, 024, 041 | E | FULL | opus |
| 043 | `spaarke_save_record_changes` (FR-12) | 2 | ✅ [done] | 022, 041, 042 | F | FULL | sonnet |
| 044 | Record-card confirm mode (FR-11) | 2 | ✅ [done] | 013 | D | FULL | sonnet |
| 049 | Deploy Phase 2 to dev; update E2E; routing eval | 2 | 🔲 [open] | 039, 041–044 | — (serial) | STANDARD | sonnet |
| 080 | Docs and user guidance (FR-19) | 3 | 🔲 [open] | 049 | — (main session; touches `.claude/`) | MINIMAL | sonnet |
| 090 | Project wrap-up | 3 | 🔲 [open] | 080 | — (main session) | STANDARD | sonnet |

**Total**: 26 tasks · FULL 17 · STANDARD 7 · MINIMAL 2.

## Parallel Execution Plan

```
Wave 1 (Group A, parallel, 6 agents): 001, 002, 003, 010, 011, 040            — goal-eligible: NO (research + live reads; tenant-isolation in 011)
Wave 2 (Group B, parallel, 5 agents): 012, 020, 021, 022, 041 — prereq 010 (012), 040 (041)
                                                                                — goal-eligible: NO (caller-path/auth code; 020/021 need other sessions' OK)
Wave 3 (Group C, parallel, 4 agents): 013, 023, 025, 027 — prereq 012, 011+021, 010+012, uac-r2 decision
                                                                                — goal-eligible: NO (tenant-isolation; 027 gated on uac-r2)
Wave 4 (serial): 019 — deploy Phase 0 (owner go per SHA)                        — goal-eligible: NO (deploy)
Wave 5 (Group D, parallel, 2 agents): 024, 044 — prereq 023, 013                — goal-eligible: NO (tenant-isolation; 2-task wave)
Wave 6 (Group E, parallel, 3 agents): 026, 029, 042 — prereq 022+024, 024+025+027, 024+041+023
                                                                                — goal-eligible: NO (tenant-isolation; bundle-size escalation)
Wave 7 (Group F, 1 agent): 043 — prereq 042 (shares the RecordsUpdate ledger partial) — goal-eligible: NO (1 task)
Wave 8 (serial): 039 — deploy Phase 1                                           — goal-eligible: NO (deploy)
Wave 9 (serial): 049 — deploy Phase 2                                           — goal-eligible: NO (deploy)
Wave 10 (serial, main session): 080 — docs (touches .claude/)                    — goal-eligible: NO (1 task)
Wave 11 (serial, main session): 090 — wrap-up                                   — goal-eligible: NO (1 task)
```

Code waves 5–6 can run before 019's deploy completes: Phase 0's deploy is owner-gated and does not block later code. Deploy order stays 019 → 039 → 049.

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 001, 002, 003, 010, 011, 040 | none | notes only (001–003); `Services/Records/RecordFieldSets.cs`; `Services/Records/RecordDraftStore.cs` + `WorkspaceModule.cs`; update-handler test files | ✅ Yes |
| B | 012, 020, 021, 022, 041 | 010 ✅ (012), 040 ✅ (041) | `Api/Mcp/LegalOperations/Records/{ShowRecord,GetRecordCard}Tool.cs` + `.Mcp.RecordsView.cs`; `McpEndpoints.cs`; `Services/Workspace/*PreFillService.cs`; `Api/Ai/ChatDocumentEndpoints.cs` + `Services/Documents/*` + `DocumentsModule.cs`; `Services/Records/RecordUpdateService.cs` + `DataverseUpdateRecordHandler.cs` + `AnalysisServicesModule.cs` | ✅ Yes |
| C | 013, 023, 025, 027 | 012, 011+021, 010+012, uac-r2 | `widgets/spaarke-record-card/` + csproj + workflows; `Services/Records/Jobs/*` + `JobProcessingModule.cs`; `Records/SearchRecordLookupTool.cs` + `.Mcp.RecordsLookup.cs`; UIC wizards | ✅ Yes |
| D | 024, 044 | 010, 011, 023 (024); 013 (044) | `Records/{CreateRecord,GetRecordDraft}Tool.cs` + `.Mcp.RecordsCreate.cs` + area list in `RouteAuthorizationGuardTests.Mcp.cs`; `widgets/spaarke-record-card/` | ✅ Yes |
| E | 026, 029, 042 | 022+024; 024+025+027; 024+041+023 | `Records/CommitRecordCreateTool.cs` + `.Mcp.RecordsCreate.cs`; `widgets/spaarke-record-create/` + `RecordCreateWidgetResource.cs` + csproj + `McpModule.cs` resources + `McpEndpoints.cs` widget warning + `scripts/Deploy-BffApi.ps1` widget list + workflows; `Records/UpdateRecordTool.cs` + `.Mcp.RecordsUpdate.cs` + area list in `RouteAuthorizationGuardTests.Mcp.cs` | ✅ Yes |
| F | 043 | 042 | Records/SaveRecordChangesTool.cs + .Mcp.RecordsUpdate.cs | — (single task) |

**How to execute a group:** confirm all prerequisites are complete → invoke the Agent tool with one task-execute subagent per task in ONE message (model = the POML's `<model-tier>`) → wait for all to finish → build check (`dotnet build src/server/api/Sprk.Bff.Api/`; widget/UIC builds for TS changes) before the next group.

## Critical Path

010 → 012 → 013 → 019 (Phase 0 live) · 021 → 023 → 024 → 026/029 → 039 (Phase 1 live) · 040 → 041 → 042 (after 024) → 043 → 049 (Phase 2 live) → 080 → 090.

## High-Risk Items

- **021** depends on consolidation-r1's OK; **020** on mcp-r2's; **027** on uac-r2's `$ref` decision. Ask early (wave 2/3 escalation triggers).
- **029** create-widget bundle size (3 MB ceiling) — measured first, escalates.
- **041** extraction must keep the Console chat byte for byte (040 first).
- Deploys **019/039/049** need the owner's go per SHA in uac-r2's session; DEV is held on candidate 79.
