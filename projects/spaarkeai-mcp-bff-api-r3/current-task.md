# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-12
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none — `/project-pipeline` Step 5, wave 2 (owner said "Start" 2026-12-12) |
| **Step** | Wave 2: 012 + 020 committed/pushed (284ef21b82). 021, 022, 041 code done, UNCOMMITTED in this tree, each waiting on an owner answer |
| **Status** | blocked on owner answers (asked in chat 2026-12-13) |
| **Next Action** | Act on the owner's answers: (1) 041 — review + run the guard-repoint script (shared notes folder `mcp-r3-task-041-archtest-repoint.py`; 14 ArchTests; loosens InvoiceFamilyFieldLockGuardTests 0->1 and adds a 3rd RequestScope.Of caller) and 022 — add the 2 SinkSite rows to `SpeWriteSinkContainerProvenanceGuardTests` AllowList (text in `notes/task-022-notes.md`); then full ArchTests, adversarial passes for 041, commit 041 and 022 separately. (2) 021 log lines: A = drop model output from MatterPreFillService:355 / ProjectPreFillService:335 (+ :434 documentType), add PARSE_FAILED sentinel tests, fix the remark at :134/:128; B = known limit + issue. Then commit 021. (3) 020 memory: concurrency cap vs accept until 039. Then wave 3 (013, 023, 025, 027). |

### Uncommitted files (by task)
- 021: Services/Workspace/{PreFillStagedFile.cs (new), MatterPreFillService.cs, ProjectPreFillService.cs}, tests/unit/.../Services/Workspace/{Matter,Project}PreFillServiceTests.cs, notes/021-task-notes.md. Review: F4/F2 log lines (owner question).
- 022: Services/Documents/StagedDocumentPersistService.cs (new), DI/DocumentsModule.cs, Api/{DataverseDocumentsEndpoints,DocumentOperationsEndpoints,OBOEndpoints}.cs, tests/integration/{data-mutation/DocumentContainer/StagedDocumentPersistServiceTests.cs, auth/Documents/, contract/Api/Documents/DocumentProfileAnalyzeContractTests.cs, contract/Api/Documents/DocumentFileAttachContractTests.cs}, notes/task-022-notes.md. Two adversarial passes done, all F fixed; 226 tests green. Needs: 2 roster rows; publish size at commit; format the modified endpoint files (LF vs CRLF hits outside its lines).
- 041: Services/Records/RecordUpdateService.cs (new), Services/Ai/Handlers/DataverseUpdateRecordHandler.cs, DI/AnalysisServicesModule.cs, tests/unit/.../Services/Records/RecordUpdateServiceTests.cs, tests/Spaarke.ArchTests/RecordUpdateRulesSingleOwnerGuardTests.cs, notes/task-041-notes.md. Gates (code-review, adr-check, 2 adversarial) NOT run yet — run after the roster script.
- Known: full ArchTests fail 15 until 041 script + 022 rows land.

### To file at wave end (/project-defer-issue-tracking)
- Pre-fill ParseAiResponse logs model output (if owner picks B); 400 message omits .eml.
- UploadSessionManager.UploadSmallAsync logs file names at Information (NFR-05 vs ADR-015).
- DecideRouteRecordAsync folds probe faults into not-found (012 K2); 012 other-tenant test gap.
- MCP 413 still writes one framework Error line (filter variant needs a RouteAuthorizationGuard ledger row).

### Open owner / peer items
- gh `project` scope for Board #2 fields; Redis capacity before 019; 20-page pre-fill timing before 039; 020 memory cap.
- mcp-r2, consolidation-r1, uac-r2 sessions not accepting messages; owner approved 012/020/021/022 in their place. uac-r2 caller-path review owed at PR.
## Blockers

**Status**: None for Step 4.2.

---

## Parallel Execution

No agents running. Session cap 4. Commits so far: wave 1 + 012/020 (284ef21b82).

---

## Quick Reference

- **Project**: spaarkeai-mcp-bff-api-r3 · `CLAUDE.md` · `tasks/TASK-INDEX.md`
