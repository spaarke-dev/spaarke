# Defer / Issue Tracking — spaarke-ai-platform-consolidation-r1

> **Source of truth** for deferred work + newly-discovered issues in this project.
> Each entry has a paired GitHub Issue. See `/project-defer-issue-tracking` skill for the protocol.
>
> **Rollup view**: `gh issue list --label spaarke-ai-platform-consolidation-r1` (visible to whole team via portfolio board)
> **CLAUDE.md §11 rule**: every entry MUST name a concrete behavior or contract that fails without it.

---

## Open (in priority order)

### DEF-001 — Cancel of a tid-less run held by another instance reports success

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-08 |
| **Source** | Task 013 (FR-04, #3658) follow-up `b9c3b3d574`; question raised by mcp-r2 on the detached-run cancel |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3941 |

**Description**

Task 013 records a starter's cancel in the shared tenant cache under the caller's tenant, and the run reads the stop between steps under its own start principal's tenant. When the instance taking the cancel also holds the run, it now compares the two tenants and answers "could not cancel" if they differ or the run has none. When another instance holds the run, the run's tenant is unknown at cancel time: the durable run status carries no tenant.

Concrete failure: a run whose start principal carries no `tid` claim (the default scheme accepts such tokens, `AuthorizationModule.cs:238`, `:257-262`) is held by instance A; its starter cancels on instance B. B writes the stop under the caller's tenant and answers `Cancelled=true`; A reads under no tenant, finds nothing, and the run completes. The caller is told the run was cancelled when it was not.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs` — `CancelAsCallerAsync` (the local tenant comparison) and `Register` (`TenantId`)
- `src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs` — `RequestCancelAsync`, `IsCancelRequestedAsync`
- Pinned by `tests/integration/auth/Ai/DetachedPlaybookRunnerTests.cs` `Cancel_ARemoteRunWithNoTenant_IsAKnownLimit`

**Suggested fix** (if known)

Make the run's tenant knowable at cancel time from any instance: either refuse a detached start whose principal has no `tid` (an MCP start behaviour change — mcp-r2 agrees first), or record the run's tenant with the durable run (task 030's run-row write, or a cache entry keyed by run id) and have the cancel compare it as the local path does.

**mcp-r2 position (2026-12-08)**: prefers refusing a detached start that has no `tid`. Every Entra token reaching `/mcp/legal-operations` carries one, and the refusal fails closed (ADR-028). It would rather not add a run-row column. Conditions:
1. `spaarke_run_playbook` answers isError with the existing `PlaybookRunReasonCodes.AuthUnavailable` (`RunPlaybookTool.cs` ~:322): no new code and no transport error (ADR-019).
2. Nothing is persisted and no run row is written for the refused start.
3. One contract test in `PlaybookRunToolsContractTests`: a tid-less principal gets isError with that reasonCode.
4. The REST start route is refused the same way: one rule in the facade, not in the tool.
5. Log only the outcome code (NFR-05).

mcp-r2 reviews the MCP part. Owner's call whether to do it now or later.

**Estimated effort**: 2–4 hours
**Blockers**: none; natural fit alongside task 030 (run rows for every run kind)
**Related**: FR-04, #3658, task 013, task 030, ADR-009, ADR-008

---

### DEF-002 — An array-valued `keywords` profile output is dropped with a thrown exception

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-08 |
| **Source** | Task 032 review (pre-existing, not introduced by 032) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3968 |

**Description**: `AppOnlyAnalysisService.ExtractStructuredOutputs` (~:1048) calls `GetString()` on `keywords`. A tool returning `"keywords": ["nda","mutual"]` throws `InvalidOperationException`, the generic tool-run catch swallows it, and the profile completes with no Keywords and a log line of only "Error executing tool".
**Suggested fix**: accept a string or an array of strings; add a unit test for both. **Effort**: ~1 h. **Related**: FR-16, task 032.

---

### DEF-003 — Profile status left Pending when the Failed stamp throws

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-08 |
| **Source** | Task 032 review (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3969 |

**Description**: `AppOnlyAnalysisService` (~:303) stamps summary status Pending before the pointer check. If the profile fails and the Failed stamp throws (a transient Dataverse fault), the document stays Pending indefinitely, and the UI shows a profile that never finishes.
**Suggested fix**: stamp Pending after the pre-checks and/or retry the Failed stamp once; task 043's catch-up sweep could reset stale Pending. **Effort**: 1–2 h. **Related**: FR-16, tasks 032 and 043.

---

### DEF-004 — Remove RecordMatchService and stale attachment-classification docs (after #1507)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-08 |
| **Source** | Task 032 (`f359ab1972`) deleted `AttachmentClassificationJobHandler` (no producer) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3970 |

**Description**: `IRecordMatchService` / `RecordMatchService` and the `RecordMatchingEnabled` admin endpoints now have no caller (ADR-010 dead registration, in `AnalysisServicesModule.cs` ~:1895, which open PR #1507 also edits). `EmailAnalysisPlaybookName` and its routing branch remain. Five architecture docs, the INVOICE-CLASSIFY@v1 seed descriptions and eval case GU-142 still describe the deleted handler as live (list in `notes/task-032-notes.md` §Follow-ups).
**Blocker**: PR #1507 merging (for the module part). **Effort**: 2–4 h. **Related**: FR-16, #3653, task 032.

**Hold lifted (2026-12-10, ebilling-r1 via intake-r1):** intake 042 goes with option 1. ebilling-r1 writes one new, single-delivery finance job in `Services/Finance` after its UAT: `IDocumentTextSource`, then `IInvoiceAi.ClassifyAsync`; it writes classification, confidence, `sprk_invoicereviewstatus` = ToReview (when empty) and the four hint columns. The matter suggestion is not needed for eBilling R1 (D-62, D-65), so #3970 may delete `IRecordMatchService` / `RecordMatchService` as planned. In the same change, remove the `sprk_mattersuggestedref` column from the Invoice Review Queue view, or leave it blank. Nothing reads `sprk_invoicehintsjson`. Intake 042 adds only the enqueue at the intake mailbox (`{ DocumentId }`, key `InvoiceClassification:{documentId}`, on a closed list of file types, only when the job type is registered).

### ISS-001 — Copilot search answers come as widget cards plus an improvised table

| Field | Value |
|---|---|
| **Status** | Closed 2026-12-14: PR #4239 merged (`f486aad978`), plugin v1.3.0 ready to upload (register PR #4280); owner uploads |
| **Urgency** | next-round |
| **Filed** | 2026-12-13 |
| **Source** | Task 053 owner test on dev (candidate 81) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4238 |

**Description**: the Spaarke Copilot plugin has no search skill, so after the search results widget the model writes its own grouped table and users get two presentations of one result. Fix: a `spaarke-search` skill in `src/solutions/CopilotPlugins/spaarke/skills/` (one-line summary when the widget shows; otherwise one table: document link, record, type, description, copies combined), optionally the widget as a table. Owner: mcp-r2 (plugin skills and widget); this project tracks it to closure. **Related**: #4237 (the Console side, task 054).

### ISS-002 — PromptShield scan reaches its 500 ms limit and fails open

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-23 |
| **Source** | uac-r2 read-only log check of three chat turns, dev BFF build 97 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4528 |

**Description**: one of three turns timed out, so the message reached the model without a completed injection scan (writes then need confirmation, by design). Recurrence of #4235 item C. Measure the rate first; the limit and fail-open are the owner's security decision.

### ISS-003 — The Assistant's first Dataverse read query on matters is rejected with a 400

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-23 |
| **Source** | uac-r2 read-only log check of three chat turns, dev BFF build 97 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4529 |

**Description**: three 400s on `sprk_matters` over two turns; the model repairs the query at the cost of extra tool calls, and can run out of tries. The rejected part is not known (queries not read).

---

### ISS-004: Web search tool calls the retired Bing Search v7 API

| Field | Value |
|---|---|
| **Filed** | 2026-12-23 |
| **Source** | Prior-art search research; `WebSearchHandler.cs:489` read on master |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4544 |

**Description**: Microsoft retired the service on 2025-08-11, so chat web search cannot return results. Replace it or remove the tool (owner decision).

---

### ISS-005: Chat dispatch runs leave no AI Run record

| Field | Value |
|---|---|
| **Filed** | 2026-12-24 |
| **Source** | Task 015; `SessionDispatchOrchestrator.cs` read on master |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4635 |

**Description**: Prompted Actions and coded workflows started from chat write no `sprk_playbookrun` row, although ADR-039 requires one for every AI run. FR-14 (#3660) did not list this path.

---

### ISS-006: Restored chat tabs return saved widget data without a fresh access check

| Field | Value |
|---|---|
| **Filed** | 2026-12-24 |
| **Source** | `ChatEndpoints.cs` read on master |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4636 |

**Description**: A person who has lost access to a record still sees the content that a tab saved earlier. The approach needs uac-r2.

---

### ISS-007: Four direct IRagService uses have no owner after task 050

| Field | Value |
|---|---|
| **Filed** | 2026-12-27 |
| **Source** | `McpAndAssistantFacadesOnlyRatchetTests.cs` baseline, read on master |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4782 |

**Description**: The guard's baseline names finished task 050 as the remover of four entries (`DocumentSearchHandler.SearchDocuments`, `KnowledgeRetrievalHandler`, `RecallSessionFileHandler`, `DocumentClassifierHandler`). Move each to the shared component or record it as a permanent exception.

---

### ISS-008: Three AI paths write no run row

| Field | Value |
|---|---|
| **Filed** | 2026-12-27 |
| **Source** | Review of the chat run records (#4635) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4784 |

**Description**: `RefusalCapabilityTool`, `EventRulesService` and `AssistantSuggestionService` call a model without a `sprk_playbookrun` row. The owner decides: record them, or narrow ADR-039.

---

### ISS-009: A chat turn drops the workspace tabs saved with the session

| Field | Value |
|---|---|
| **Filed** | 2026-12-28 |
| **Source** | `ChatSessionManager.MapChatSessionToStoredSession`, read in code, not reproduced |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4791 |

**Description**: The chat-turn write replaces the stored session without its tabs, so a chat opened in another browser shows none until a tab changes.

---

## In Progress

*None.*

---

## Closed (Done / Won't Fix / Superseded)

*None.*

---

## Notes

- IDs are sequential per kind: DEF-001, DEF-002, ... ISS-001, ISS-002, ...
- ID never gets reused after closure — preserves traceability.
- When a Closed entry is reopened (rare), file a NEW entry referencing the old ID — don't reopen the original.
