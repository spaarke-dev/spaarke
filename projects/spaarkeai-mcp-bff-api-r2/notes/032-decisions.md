# Task 032 - spaarke_get_matter_summary: STOPPED at the POML escalation (2026-11-26)

No code was written. The POML escalation ("if 030's path cannot target the matter-summary Binding, STOP and escalate") fires.

## Finding: 030's run path cannot start a matter summary

| Fact | Evidence |
|---|---|
| 030's start takes a JPS playbook id plus document ids: `IPlaybookRunAi.StartAsCallerAsync(http, playbookId, documentIds, parameters, ct)` builds a `PlaybookRunRequest { PlaybookId, DocumentIds, Parameters }` and runs `IPlaybookOrchestrationService`. | `Services/Ai/PublicContracts/IPlaybookRunAi.cs`, `Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs:205` |
| The `matter-summary` Binding is a chat capability, not a playbook: `sprk_playbook` is null, action SUM-CHAT@v1, disposition work_product. There is no playbook id to pass. | `notes/012-matter-summary-topic.md` section 1 |
| Its only producer is the chat dispatch seam: `SessionDispatchOrchestrator.DispatchAsync` requires an existing chat session (`GetSessionAsync(tenant, sessionId)`; not-found throws), summarizes the session's files (`FetchAsync` session-file text), and `OutputRouter` then calls `TopicRegistryWorkProductPersister.PersistAsync` with the session's host record (the matter). | `Services/Ai/Chat/SessionDispatchOrchestrator.cs:199-231, 830-920`; `Services/Ai/WorkProductRecordPersister.cs`; `Api/Ai/SummarizeSessionEndpoint.cs` |
| An MCP call has no chat session and no session files. Creating one would be a new session store (FR-10 / ADR-052 forbid) and would summarize no files. | - |
| The persisted value is the `WorkProductEnvelope` JSON (the persister writes the envelope into `sprk_recordsummary`), so the column carries its own generated date; a playbook `UpdateRecord` node would write plain text with no date. | `WorkProductRecordPersister.cs:230-247` |
| `TopicRegistryTtlLookup` keys on `sprk_playbookname` (`chat-summarize` on dev), so a by-name lookup of `matter-summary` misses until the owner approves the 012 PATCH. | `notes/012` section 4 |
| The matter form's insight card (MatterHeader sparkle) does read `sprk_recordsummary`, so "matches the card" holds for the read half. | `src/client/pcf/MatterHeader/control/MatterHeaderView.tsx` |

The read half (column read as the caller, freshness vs registry TTL, uniform not-found) does not depend on 030. The start half does.

## Options for the owner

1. **Author a matter-subject JPS playbook** (data, no engine edit; ADR-039 allows playbook authoring), modelled on `matter-health-single`: a `matterId` record parameter, a prompted node, an `UpdateRecord` node writing `sprk_matter.sprk_recordsummary`. The tool then calls `StartAsCallerAsync(playbookId, [], { matterId })`; 007's record-parameter policy already authorizes a matter parameter (Read, Write when a node writes through it). Costs: (a) an authoring task plus a registry/Binding decision (a second summary producer next to the chat one, or the chat Binding retargeted at the playbook); (b) the `UpdateRecord` node writes plain text, so the column has no date: freshness would need the envelope shape, or the Insights cache (spec FR-10's original wording; `InsightsPlaybookExecutionCache` is synchronous GetOrExecute, so it needs a peek-only read); (c) the facade/tool path takes at least one document id today (`RunPlaybookTool` caps), so confirm an empty `documentIds` run is accepted; (d) in-flight lookup by (caller, playbook, matterId): a small extension of the runner's in-memory table through `IPlaybookRunAi`, with tests (no new store).
2. **Read-only v1 now**: build `spaarke_get_matter_summary` as the read half only. Fresh column returns `{ summary, generatedOn }`; missing or expired returns a not-generated result with the Console link (the summary is generated from the matter's chat). Meets the cached-path and not-found criteria; drops the "starts exactly one run" criterion, so FR-10 and acceptance criterion 2 need an owner amendment. Needs the 012 PATCH (or a direct registry read) for the TTL key.
3. **Chat-session start** (a detached `SessionDispatchOrchestrator` run on an ephemeral session with host context = the matter). Not recommended: needs a session store entry (a new store), summarizes session files not matter data, and is a second ADR-052 detached shape.

Recommendation: option 2 if the owner wants the tool this wave; option 1 if FR-10's "start a run" must hold. They compose (2 first, 1 later adds the start branch).

---

# Task 032 completion record (2026-11-30)

The escalation above was resolved by the owner (D-032-adr052, "Yes option A") and the task was rebuilt to `notes/032-design.md`, in four parts merged into `work/spaarkeai-mcp-bff-api-r2`. Code is complete at `c3414e7af7` plus this record.

| Part | What | Merge |
|---|---|---|
| a | Read half: `IInsightsAi.ReadRecordTopicAsCallerAsync` (`RecordTopicReader`), `GetMatterSummaryTool`, ledger partial, pins | 43f0bcb4c4 |
| d | Card + data: `parseRecordSummary`, MatterHeader 1.0.23 / RecordHeader 1.1.14, `scripts/dataverse/Set-MatterSummaryCapability.ps1` (not run), seed retarget | 960f0a1efc |
| b | Capability: `MatterSummaryWorkflow` (`SUM-MATTER@v1`, narrated by `SUM-MATTER-NARRATE@v1`), `CodedWorkflowContext.HostRecord` | c3dbf38905 |
| c | Detached start: `IPlaybookRunAi.StartBindingRunAsCallerAsync` (ADR-052 row 1b), per-caller in-flight dedupe, Kind=Coded run record, tool start branch, NFR-06 write declaration | 106d5364c4 |
| Fixes | Shared registry row (reader = persister), safe failure code in logs, mid-run token expiry ends `auth_expired` (all save calls), scope inside the try, no-Spaarke-user reason, signed-in finance tests, app-only wording | 95f219af93, e11526878d, c3414e7af7 |

## Reviews

- **Two opus adversarial passes** (security; correctness). Fix-now findings fixed: reader/persister registry-row drift (F2), discarded workflow failure code (F2), mid-run token expiry never `auth_expired` plus a test that could not fail (F2+F4). K-class items fixed anyway: scope outside the try, `RunUserUnresolved` said "try again".
- **Security F1** (stored summary readable more widely than its inputs): closed by owner decisions D-032-internal (external users have no access to these surfaces) and D-032-internal-gaps (internal matter readers share one summary). See `notes/decisions.md`.
- **Scoped re-check (sonnet)** of the fix diff: one more F2 (the save's registry and entity-set reads did not carry the token failure) fixed in e11526878d, with fail-before proof (3 of 4 theory cases failed on the old persister).
- **uac-r2 access review** (opus, row 1b caller path): F1 closed by D-032-internal-gaps; F2 (finance tested only without a signed-in user) closed by `tests/integration/auth/Ai/MatterSummaryFinanceAuthorizationTests.cs`; K1 (ledger entry written app-side) wording corrected. Re-check at c3414e7af7: PASS.

## Remaining known limits (K)

- The rights probe answers `None` on an outage, so an editor gets `write-required` during one (fails closed).
- The client parser treats `{schemaVersion}` without `payload` as an envelope; the server needs both. No writer emits that shape.
- The Binding has no host match condition, so a Console session on a non-matter host can pick it and gets the workflow's `host-not-matter` refusal (pre-existing for the old SUM-CHAT leg).
- Dedupe and the per-caller cap are per BFF instance (ADR-052 row 1b states it).
- A server-side token-exchange fault (not caller-fixable) ends as a plain failure with `matter-summary.caller-token-failed`, not `auth_expired`.
- Finance during a token outage is marked unavailable rather than failing the run (`FinanceAuthorizationFilter` reports it as a system refusal; that filter is shared with REST).
- Owner-less run sessions are kept in Redis/Cosmos for the normal retention, unreachable by any route.

## ADR check (adr-check skill, diff 693aa85140..c3414e7af7)

ADRs considered: 001, 002, 006, 007, 008, 009, 010, 012, 013, 015, 021, 028, 038, 039, 040, 050, 052; INDEX pass added none.

- **Compliant:** ADR-001 (no Functions); ADR-002 (no plugins; the summary write is server-side as the caller); ADR-006/021 (PCF changes use Fluent v9, no hard-coded colours); ADR-007 (no Graph types); ADR-008 (the MCP route chain is unchanged; ledger partial); ADR-009 (no `IMemoryCache`; dedupe is in-process by design, row 1b); ADR-010 (no new interface; `DataverseCallerTokenException` is a type, not a seam; ceiling unchanged); ADR-012 (`parseRecordSummary` in the sanctioned shared library); ADR-013 (the tool reaches AI only through `IInsightsAi` / `IPlaybookRunAi`; the ADR-013 guard passes); ADR-015 (logs carry ids and codes only; NFR-05 test); ADR-028 A10 (caller token for every user read and the summary write; no app-only fallback; finance is the established filter-then-service path); ADR-038 (new tests under KEEP paths, FakeTimeProvider, no `Mock<HttpMessageHandler>`); ADR-039 (coded Action, no engine edit, no new node graph); ADR-040 (ledger store before persist); ADR-052 row 1b (same `Detach()` helper and runner, `DetachedHttpContextGuardTests` passes with no new baseline entry, `Task.Run` under `SuppressFlow`, bounded, authorized first, visible run record).
- **Warnings:** the 9 `catch (Exception)` blocks are filtered (`when` on cancellation or auth) and end in a recorded state or a tool answer. They match the existing runner and tool pattern, so no change.
- **Violations:** none.

## BFF hygiene

- **Placement:** in the BFF (an MCP tool plus an AI capability on the existing detached-run helper; ADR-052 row 1b).
- **Publish size** (`Compress-Archive` Optimal, Release, fresh `origin/master` ad2b0401ba vs this branch at 106d5364c4): 43,954,373 → 44,708,059 bytes compressed (+0.75 MB for the whole r2 branch, of which 032 is C# only); 145.5 → 148.7 MB uncompressed. Under +5 MB, 55 MB and 60 MB.
- **CVE:** `dotnet list package --vulnerable --include-transitive`: no vulnerable packages. No package added.

## Owner go still needed (deploy time)

1. Run `scripts/dataverse/Set-MatterSummaryCapability.ps1 -NarrateSystemPromptFile infra/dataverse/actions/sum-matter-narrate-v1.prompt.json` on dev (two Actions + the Binding retarget). **Behaviour change:** the Console's "summarize this document and save the summary to the matter" will then produce a whole-matter summary (the Binding's one producer). Narrate tier defaults to Standard. Afterwards re-export the `scripts/seed-data/ai-content` rows.
2. Deploy MatterHeader 1.0.23 and RecordHeader 1.1.14 (the card renders the envelope instead of raw JSON).
3. The BFF itself ships with the next dev candidate through uac-r2, on the owner's go for that SHA.

## Dev data, 2026-11-30 (owner: "Yes, run it")

- Ran `scripts/dataverse/Set-MatterSummaryCapability.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com` (after `-WhatIf`), WITHOUT `-NarrateSystemPromptFile`, so only steps (a) and (b) ran:
  - (a) CREATED `SUM-MATTER@v1` `d5d9887e-e7ec-f111-84ea-002248359bb2` (Coded, `MatterSummaryWorkflow`);
  - (b) CREATED `SUM-MATTER-NARRATE@v1` `4f9cdb7a-e7ec-f111-84ea-7ced8dda31f8` (Prompted, Standard), no system prompt yet;
  - (c) SKIPPED by the script's own guard. The Binding `05618e5d-…` still targets `SUM-CHAT@v1` (`eeb05bfd-…`), so the Console's behaviour on dev is unchanged.
- **Why (c) waits:** dev's BFF (`e3f9a78279`) has no `MatterSummaryWorkflow`; retargeting before r2's BFF is live would break the Console's "save the summary to the matter" on dev. A re-run `-WhatIf` reports no change for (a) and (b).
- **To finish, after r2's BFF is live on dev:** re-run with `-NarrateSystemPromptFile infra/dataverse/actions/sum-matter-narrate-v1.prompt.json` (patches the prompt into (b), then retargets the Binding), then run `scripts/seed-data/ai-content/Export-AiContent.ps1` and commit the reviewed diff. Not exported now: a half-applied set would ship a narrate Action with no prompt to new stamps.
