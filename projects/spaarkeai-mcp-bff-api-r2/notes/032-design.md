# Task 032 design — `spaarke_get_matter_summary`, generate-or-start, one producer (2026-11-30)

Owner answer to the 032 escalation (notes/032-decisions.md): "build this so it aligns with the best product solution". The read-only v1 (option 2) is therefore not enough on its own. On dev no matter has a `sprk_recordsummary` value yet, so a read-only tool would answer "not generated" for every matter. This note replaces options 1–3 with the design below. It was produced by an opus planning pass, and the main session spot-checked its key claims.

## Product behaviour
- In Copilot, "summarize matter X" returns the matter's current AI summary, with its date. That is the value the matter card shows: `sprk_matter.sprk_recordsummary`.
- When there is no summary, or it is older than the registry TTL (`matter-summary/single`, 60 min), the tool starts exactly one generation run as the caller and returns a started result the user can follow in the playbook-run widget. A second ask while that run is going attaches to it.
- One producer: the `matter-summary` Binding. Console chat and Copilot use it; the card reads its output.

## Corrections to 032-decisions.md
- **The ADR-039 amendment of 2026-11-25** (owner-approved; PR #3213, still open) freezes `sprk_playbooknode` graphs as well as the engine. New playbooks are Actions plus Bindings, with a coded workflow when they have more than one step. So option 1 (a new JPS node graph like matter-health-single) is blocked.
- **"A run needs a new session store" is wrong.** `DailyBriefingCompositeService` creates an in-memory run `ChatSession` and routes output through `OutputRouter.RouteAsync` into the existing ledger (`Services/Ai/Narrators/DailyBriefingCompositeService.cs:34-39, 321-324, 356-386`).
- **Checked: the matter card shows the column as raw text.** `MatterHeaderView.tsx:257-263` passes `sprk_recordsummary` straight through. Once any envelope is written (chat's included), the card shows JSON. Part 032d fixes this.
- **Checked: matter-health's `"generatedAt":"{{run.startedAtIso}}"`** uses a key `PlaybookTemplateContextBuilder` never sets, so it renders empty. Filed as #3386; not in this project's scope.

## Design
1. **Persist through OutputRouter → `TopicRegistryWorkProductPersister`**, from a run session whose `HostContext` is the matter. That is the same envelope the chat path writes (`schemaVersion`, `generatedAt`, `payload`; `WorkProductRecordPersister.cs:402-466`). No UpdateRecord node.
2. **Generate with a coded composite capability**, not a JPS graph:
   - Action `SUM-MATTER@v1` (coded, `sprk_workflowclass = MatterSummaryWorkflow`, input `{}`; the matter comes from the server-set host record).
   - Action `SUM-MATTER-NARRATE@v1` (prompted; output schema reuses `sum-chat-v1.schema.json`: `tldr[1..3]`, `summary` ≤ 2,000, `keywords`, `entities`).
   - `Services/Ai/Workflows/MatterSummaryWorkflow.cs` (`ICodedWorkflow`, modelled on the Daily Briefing collector and narrator). It reads as the caller: the matter's non-secured fields, the health grade, the latest 20 events, the latest 20 document names with their summaries, and the finance rollup through `FinanceSummaryService`. Then it narrates.
   - `CodedWorkflowContext` gains a server-set `HostRecord`, passed by `SessionDispatchOrchestrator`'s coded leg (`:416-427`).
3. **Start with a new facade member, not by changing `StartAsCallerAsync`.** Empty `documentIds` is refused by 007's rule (`PlaybookAuthorizationFilter.cs:771-774`, the REST 400 whose bytes are frozen) and by 037a's analysis create. New member: `IPlaybookRunAi.StartBindingRunAsCallerAsync(http, consumerType, consumerCode, hostEntity, recordId, ct)`. It uses the same reservation, cap, run table and logging. Authorization: the Binding resolves and is enabled; the caller has Read+Write on the matter through `CallerRecordAccessProbe.GetCallerRightsAsync` (called, not edited, so r1's ISS-010 files stay untouched). The run is recorded through `PlaybookRunRecordStore` as Kind = Coded, regarding the matter.
4. **In-flight dedupe** in the runner's existing in-memory table: `SubjectKey = (bindingId, recordId)` per caller, checked and reserved under `_pendingGate`. New outcome `AlreadyRunning`. Per instance, like the run cap.
5. **Read through a new `IInsightsAi.ReadRecordTopicAsCallerAsync(http, "matter-summary", matterId)`.** It returns Fresh / Stale / Missing / NotFound, `tldr`, `summary` (≤ 2,000), `generatedAt` and `canGenerate`. The TTL and the envelope parsing stay in `Services/Ai` (ADR-013).
6. **Tool results:**

| State | Result |
|---|---|
| Fresh | `{summary, tldr, generatedOn}` |
| Stale | the stale summary with `stale: true`, plus Started |
| Missing | Started |
| In flight | Status with the same runId |
| Read without Write | `not-generated`, reason `matter-summary.write-required` |
| Unreadable or missing matter | the same not-found bytes |
| No caller | `UserContextRequired` |

   The widget `ui://spaarke/playbook-run.html` is reused. `ReadResultsAsCallerAsync` gets a record-subject branch: the result is Available when the column's `generatedAt` is at or after the run start, and Unsaved otherwise.
7. **Single producer, data rows** (owner go per row; no schema change):
   1. New `sprk_analysisaction` row `SUM-MATTER@v1`.
   2. New `sprk_analysisaction` row `SUM-MATTER-NARRATE@v1`.
   3. Binding 05618e5d-ab79-f111-ab0e-7ced8ddc4cc6: Action SUM-CHAT@v1 → SUM-MATTER@v1, the name and description reworded, `sprk_playbook` stays null.
   4. The registry row is unchanged.
   
   Seed: `infra/dataverse/sprk_playbookconsumer-rows.json`. Plain file summaries stay on `chat-summarize/default` (SUM-CHAT@v1).

## ADR check
- **ADR-039:** Path C (comply). No engine edit, no new node graph; the coded workflow is the amended model.
- **ADR-052:** Path B needed. Its "Which work" clause covers only "a JPS playbook run the user started" (ADR-052:57); a detached coded Binding run is a second kind of work in the same helper. Proposed widening: "a playbook run the user started: a JPS engine run, or a Binding's composite capability (ADR-039 2026-11-25 sense)". Same helper, same seven conditions, caps and ArchTests. It is token handling, so it needs the owner's security sign-off. If the owner declines, the fallback is an in-request run within a 25 s budget: a timeout returns "try again" and the user cannot follow the run.
- **ADR-040, ADR-013, ADR-028 A10, ADR-015:** comply.

## Split
- **032a, read half** (no ADR gate). New `IInsightsAi` member, `Api/Mcp/LegalOperations/MatterSummary/GetMatterSummaryTool.cs`, ledger partial `RouteAuthorizationGuardTests.Mcp.MatterSummary.cs`, `tests/integration/contract/Api/Mcp/MatterSummary/GetMatterSummaryToolTests.cs`. Acceptance: fresh → no start; unreadable and missing → identical not-found; no caller → `UserContextRequired`; plain-text legacy value → text; malformed JSON → text; summary capped at 2,000. Until 032c lands, the start branch answers `not-generated`.
- **032b, capability** (no ADR gate). `MatterSummaryWorkflow.cs`, `CodedWorkflowContext.HostRecord`, the `SessionDispatchOrchestrator` coded leg, unit tests, and a Console dispatch contract test. Acceptance: reads only as the caller; a missing or non-matter host is refused; the output validates against sum-chat-v1.
- **032c, detached start** (gated on the ADR-052 Path B sign-off). `IPlaybookRunAi` plus `AlreadyRunning`, `DetachedPlaybookRunner.cs`, `PlaybookRunRecordStore` (Coded kind), `PlaybookRunResultsReader` (record branch), the tool's start branch. Acceptance: missing → one run; second ask → same runId; two concurrent starts → one run; another caller → a separate run; Read without Write → no run; cap, AI-off and auth-expired paths; Available after the save, Unsaved when it fails; `DetachedHttpContextGuardTests` pass with no new baseline.
- **032d, data and card** (owner go per data row). The four rows; an envelope-parse helper in `Spaarke.UI.Components`, used by MatterHeader and RecordHeader (tests: raw text, envelope, malformed); PCF deploy.

## spec.md changes (applied when 032 starts)
- **FR-10:** reads `sprk_matter.sprk_recordsummary` as the caller (the envelope the `matter-summary` Binding persists; `generatedAt` is its date). Freshness comes from the registry TTL. Missing: starts the Binding's capability as a detached caller run (FR-14). Expired: the stale summary flagged stale, plus the start. In flight for the same caller and matter: the same runId. The Binding is the only producer.
- **Decision rows 391 and 393, and the assumption at line 402:** "Insights cache" → "persisted column + registry TTL; one Binding producer".
- **ADR Tensions:** add the ADR-052 Path B.
