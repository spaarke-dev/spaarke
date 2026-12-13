# Task 065: Move pre-fill off the node engine

FR-28, NFR-06, ADR-039. Issue #3667, Epic #421. Branch `task/consolidation-065` from `origin/master` @ `ce25bdb14e`.

| Commit | What |
|---|---|
| `1824d843b2` | `PrefillParityTests` (seam): both paths, same recorded inputs. 8/8 pass. No production code changed. |
| `67539aa029` | Engine fallback deleted in both services; unit tests updated; parity test now pins the Action path; FR-07 baseline reason rewritten. |
| (this commit) | These notes. |

## Step 1: dev check (NOT RUN, owner action)

This session had no Dataverse access (dispatch rule: no Dataverse or Azure calls), so the dev check was not run. The escalation trigger ("a pre-fill Binding without `sprk_action`") is therefore **not yet cleared**. Before this branch merges, the owner (or uac-r2) should run, read-only on dev:

```
GET sprk_playbookconsumers?$select=sprk_consumertype,sprk_enabled,_sprk_action_value,_sprk_playbook_value
    &$filter=sprk_consumertype eq 'matter-pre-fill' or sprk_consumertype eq 'project-pre-fill'
```

Expected: each consumer type has one enabled row with `_sprk_action_value` set (ACT-023 `89cc641a-df18-f111-8343-7c1e520aa4df` for matter, ACT-024 `1e838114-7919-f111-8343-7ced8d1dc988` for project). If either row has no Action, STOP: after this change that wizard returns the empty not-configured result, and fixing the row is a dev data change that needs the owner's go via uac-r2.

Repo evidence (not a substitute for the dev check): both seed sets bind the Actions. `infra/dataverse/sprk_playbookconsumer-rows.json` (matter-pre-fill `actionCode: ACT-023`, project-pre-fill `actionCode: ACT-024`) and `scripts/seed-data/ai-content/sprk_playbookconsumer.json` (`sprk_action` `89cc641a-…` and `1e838114-…`). With an Action bound, both services already took the Action path before this change, so the deletion does not change their output.

## Step 2: recorded inputs (synthetic, ADR-015)

All inputs are synthetic (no dev recording was possible): six short synthetic documents and the completion JSON, inline in `tests/integration/seam/Ai/EngineCallers/PrefillParityTests.cs`.

| Service | Case | Shape the parser takes |
|---|---|---|
| matter | `direct-schema` | direct schema, confidence 0.86 |
| matter | `direct-schema-null-confidence` | direct schema, `confidence: null` |
| matter | `entity-extraction` | `entities[]` + `keyValuePairs[]`, confidence 0.72 |
| matter | `partial-json` | truncated JSON inside the `rawResponse` envelope, regex salvage |
| project | `direct-schema` | direct schema with `projectDescription` |
| project | `direct-schema-description-alias-null-confidence` | `description` alias, `confidence: null` |
| project | `entity-extraction` | entity shape (project parser finds no fields) |
| project | `partial-json` | `rawResponse` envelope (project parser has no salvage) |

On the engine side the recorded `NodeCompleted` output carries the completion as `StructuredData` and the completion's own confidence (null where the completion has null).

## Step 3: parity run (before the deletion)

Commit `1824d843b2`. The seam drives the real services through the real `WorkspacePrefillAi`; the Action path runs the real `ActionRunner` and `PromptSchemaRenderer` over a doubled `IOpenAiClient`; the engine path doubles `IPlaybookOrchestrationService` with the recorded `NodeCompleted` event. Each case asserts the document reached the completion prompt or the engine request, that each path called only its own AI surface, that the two responses are equal (`BeEquivalentTo`, strict ordering), and that they equal the recorded expected response.

Result on `1824d843b2`: **8/8 passed** (4 matter, 4 project). No field difference, so the "parity shows a difference" trigger did not fire.

Seeding proof: with the matter Action path's confidence read mutated (`confElement.GetDouble() * 0`), the parity test failed 2/8 (`entity-extraction`: expected 0.72, found 0.0; `partial-json`: expected 0.5, found 0.0). The direct-schema cases stayed green because the response takes the confidence from the parsed payload, not the path. Mutation reverted (file byte-identical to the commit).

### What the parity test does not cover (owner to judge)

The parity is at the service seam: both paths hand the service the same payload. Two upstream differences sit below that seam, in the engine's tool handler versus `ActionRunner`. They cannot change output for a Binding with an Action, because such Bindings already ran the Action path before this change:

1. **Default confidence.** When a completion has no numeric `confidence`, `ActionRunner`'s path reports 0, while an engine node using `GenericAnalysisHandler` reports its default (0.8; 0.7 for a non-object; 0.5 for unparseable). This shows only in the response `Confidence` of the entity-extraction and partial-JSON shapes, or a direct schema with no confidence. Which handler the dev pre-fill playbook nodes use could not be read here.
2. **Truncated top-level completion.** `ActionRunner` parses the completion with `JsonDocument.Parse`, so a truncated completion is an exception (`EXCEPTION:` empty result). The engine's `GenericAnalysisHandler` wraps it as `{rawResponse, parseError}` and the matter parser's regex salvage can still recover fields. On the Action path the regex salvage is reached only through a `rawResponse` envelope. ACT-023/ACT-024 use constrained decoding with a 4,000-token ceiling for an eight-field output, so truncation is unlikely.

I judged neither one a parity failure under the escalation trigger, for three reasons: neither is a service-code difference; neither changes output for a configured Binding; and after the change a Binding without an Action gets the not-configured result, not either engine behaviour. The design's risk table (design §10) says "the old path kept until dev parity is shown". If the owner reads that as needing a dev recording, commit `67539aa029` should wait for one.

## Step 4: the deletion (`67539aa029`)

- `MatterPreFillService` and `ProjectPreFillService`: `ExtractFieldsViaPlaybookAsync` deleted, along with its `IPlaybookLookupService` constructor dependency (used only by that path). Neither file references `ExecutePlaybookAsync`, `PlaybookRunRequest` or the playbook lookup any more.
- Flow: extract text, then `NO_TEXT` if nothing was extracted (unchanged). Next `IConsumerRoutingService.ResolveActionAsync(ConsumerTypes.*PreFill)`: null or `Guid.Empty` gives the not-configured result plus a warning log. Otherwise the Action path runs (unchanged: 80 KB truncation, 45 s cap, `ParseAiResponse` and its fallbacks).
- Not-configured result: stable reason code `ACTION_NOT_CONFIGURED` (public const `NotConfiguredReasonCode` on each service).
  - Matter: `PreFillResponse.Empty("ACTION_NOT_CONFIGURED: no Action bound to an enabled sprk_playbookconsumer row for consumerType 'matter-pre-fill'")`. This replaces `ROUTING_MISSING`, because one Binding read now covers both "no row" and "row without an Action".
  - Project: `ProjectPreFillResponse.Empty()`. The record has no reason field, and adding one would change the client contract, so the code is the logged `Outcome`.
  - Both log: `… not configured: no Action bound for consumerType '{ConsumerType}'. Outcome={Outcome}. RequestId={RequestId}` (ids and outcome code only, ADR-015).
- AI disabled (`IWorkspacePrefillAi` not registered): the Action path calls `RequireAi()` inside its try, so the response is the same `EXCEPTION: … requires AI features …` empty result the engine path gave before. The `_prefillAi!` null-forgiving dereference is gone.
- Client contract: `PreFillResponse` and `ProjectPreFillResponse` are unchanged (same records and fields). Only the value of matter's `DebugRawAiResponse` differs, and only in the not-configured case. The endpoints are untouched.

## Step 5: unit tests

`MatterPreFillServiceTests` and `ProjectPreFillServiceTests`:
- Removed: the checks that asserted the deleted path (`RequiresPlaybookLookupService`, `CallsPlaybookLookupGetByIdAsync`, the `ROUTING_MISSING` / routing-null source checks).
- Kept: constructor needs `IConsumerRoutingService`; no storage or `WorkspaceOptions` dependency; 45 s literal; no hard-coded playbook GUID (matter).
- Added: no playbook lookup or engine constructor dependency; source has no `ExecutePlaybookAsync` / `ExtractFieldsViaPlaybookAsync` / `PlaybookRunRequest`; a Binding with no Action (null and `Guid.Empty`) returns the not-configured result, logs the code, and calls neither facade method; no extractable text returns `NO_TEXT` (matter) or the empty result (project) without resolving the Binding; a bound Action runs `RunPrefillActionAsync` with the document text and never `ExecutePlaybookAsync`; for matter, AI disabled keeps the `EXCEPTION:` result.

`PrefillParityTests` after the deletion: the 8 cases pin the Action path to the responses both paths gave, plus one test per service that a Binding with no Action never reaches the engine through the real facade (34 tests across the three classes).

Seeding proof for the new no-engine checks: I added `_ = _prefillAi?.ExecutePlaybookAsync(null!, httpContext, cancellationToken);` to matter's not-configured branch. Four tests failed: the source check, both not-configured behaviour cases, and the seam not-configured test. Reverted; file byte-identical.

Choices beyond the stated contract (one-line justifications):
- `Guid.Empty` Action id is treated as "not configured": the old code already did this (`linearActionId.Value != Guid.Empty`).
- AI-disabled test (matter): the restructure moved `RequireAi()` onto the Action path, so it pins that the old outcome is kept.
- `IPlaybookLookupService` dependency removed: it was read only by the deleted path, and leaving it would inject an unused dependency.
- Seam not-configured tests: the unit tests mock the facade, so only the seam proves the real facade never reaches the engine.

## Step 6: FR-07 baseline

`WorkspacePrefillAi` stays a node-engine caller: `ExecutePlaybookAsync` is still called by `WorkspaceAiService` (AI summary, r2). The entry therefore stays, and only its reason changes. Old reason: `matter and project pre-fill facade; task 065 moves pre-fill off the node engine`. New reason: `ExecutePlaybookAsync for the AI summary (WorkspaceAiService); moves with the node-engine retirement (r2, #3663)`. Only that one line changed (task 066 edits a different entry).

Because the ratchet keys callers by outermost type, it cannot tell a pre-fill call from an AI-summary call on this facade. The pre-fill unit tests and the seam test (above) are what keep pre-fill off the engine. They run in advisory Tier 2; the ratchet itself is blocking.

Seeding proof: with the `WorkspacePrefillAi` entry deleted, the guard failed with `NEW CALLER: Sprk.Bff.Api.Services.Ai.PublicContracts.WorkspacePrefillAi calls IPlaybookOrchestrationService.ExecuteAsync / ExecuteAppOnlyAsync. Call sites: …WorkspacePrefillAi.ExecutePlaybookAsync -> IPlaybookOrchestrationService.ExecuteAsync`. This proves the entry cannot be removed in 065. Entry restored; guard 12/12 green.

## Step 7: verification

- BFF builds (Debug, via the test projects; Release via publish below). No new warnings in the filtered output.
- `PrefillParityTests` + `MatterPreFillServiceTests` + `ProjectPreFillServiceTests`: 34/34 passed. The wider `~PreFill` filter (includes endpoint tests): 112/112 passed.
- `NodeEngineCallerRatchetTests`: 12/12 passed.
- Full `tests/Spaarke.ArchTests`: **3409/3409 passed** (17 m 56 s, on `67539aa029`).
- `dotnet format whitespace . --folder --include <6 changed .cs> --verify-no-changes`: exit 0. All six files are CRLF in the working tree.
- Publish size (`.claude/constraints/azure-deployment.md` procedure, fresh detached worktrees under `C:\tmp\pubsize\065`, `dotnet publish -c Release -p:NuGetAudit=false`, Compress-Archive Optimal, incl. PDBs): master `2e9a5871db` **43.12 MB** (45,213,682 bytes, 188 files) vs branch `67539aa029` **43.11 MB** (45,207,778 bytes, 188 files) = **-0.01 MB** (-5,904 bytes). Caveat: `origin/master` had moved past the branch base `ce25bdb14e` by the time of the fetch, with unrelated BFF changes (Signals, Telemetry; none in the files this task touches). The master side therefore carries code the branch does not, and the true contribution is about -0.01 MB or a little less (the change only deletes code). Both worktrees were removed with `Remove-WorktreeSafe.ps1`, and `C:\tmp\pubsize\065` is gone. BFF Hygiene §10 + NFR-01: within the 60 MB ceiling.

## Coordination (not done here)

- **mcp-r2 and intake-r1 notice** (POML constraint: tell them when the FR-07 baseline shrinks). The baseline does not shrink: the entry count stays 8 and only a reason changes. A notice is still worth sending, because the pre-fill path no longer exists. This sub-session cannot message peers, so the main session must send it.
- **PR #1507 / `AnalysisServicesModule.cs`**: not touched (DI registration is `WorkspaceModule.cs` `AddScoped<…PreFillService>()`, unchanged).
- **`/conflict-check`**: not run in this sub-session; run it before opening the PR. Task 066 edits another line of the same baseline dictionary.
- **Owner dev check** (step 1): outstanding; it gates the merge.

## Deviations and POML corrections

- Notes file is `task-065-notes.md`, per the dispatching session (the POML output says `notes/065-prefill-parity.md`).
- POML status, TASK-INDEX step 8, and the POML/TASK-INDEX updates are left to the main session. The dev check is outstanding, and task 066 edits the adjacent TASK-INDEX row.
- POML goal and spec FR-28 acceptance ("baseline entries removed"): 065 cannot remove the `WorkspacePrefillAi` entry, because `WorkspaceAiService` still calls `ExecutePlaybookAsync`. The POML's own step 6 foresees this, but its goal line, FR-28's acceptance, design §4 (`WorkspacePrefillAi` listed as "Matter and project pre-fill" only) and the task-020 notes ("065 removes `WorkspacePrefillAi`") all assume a removal.
- The FR-07 guard's class summary still says "Tasks 065 and 066 delete their entries". I left that line alone to keep the 066 rebase trivial; the main session or 070 should correct it.
- `IWorkspacePrefillAi` remarks still name matter and project pre-fill as users of `ExecutePlaybookAsync`, and `infra/dataverse/outputschemas/matter-prefill.schema.json` cites `ExtractFieldsViaPlaybookAsync` line numbers. I left both alone: the POML keeps `IWorkspacePrefillAi.ExecutePlaybookAsync` unchanged, and the schema is a seed artifact. Both are stale wording only.
- POML line references are accurate on `ce25bdb14e` (`MatterPreFillService.cs:196-205`, `:216`, `:341`; `ProjectPreFillService.cs:306`; `WorkspaceAiService.cs:405`; `WorkspacePrefillAi.cs:40`, `:69`), except that the project branch starts at `:176`, not `:182`.
- POML step 2 asks for "the completion JSON each path returned". No dev recording was possible, so the inputs are synthetic (see step 2 and "What the parity test does not cover").

## Follow-up: Tier 2 failures on #4146 and merge with 066 (2026-12-11)

- Tier 2 failed `Phase1StableIdMigrationSuite.Consumer02` / `Consumer03` (`tests/integration/Sprk.Bff.Api.IntegrationTests`). They asserted that the pre-fill services depend on `IPlaybookLookupService`, which this task removed. My step 3 search had covered only the unit tests and the seam folder.
- Merged `origin/master` @ `9d06740afc` (066, #4145) with no rebase. The FR-07 baseline auto-merged: 066 removed the `AppOnlyAnalysisService` entry and 065's rewritten `WorkspacePrefillAi` reason was kept. The guard's class summary no longer says 065 deletes its entry.
- Consumers 02/03 were rewritten on 066's model for consumers 6/7. Each service is now checked to:
  - resolve its Action through the Binding table (`IConsumerRoutingService` constructor parameter and private field, plus the `ConsumerTypes.MatterPreFill` / `ProjectPreFill` stable key);
  - run it through `IWorkspacePrefillAi`;
  - take neither `IPlaybookLookupService` nor `IPlaybookOrchestrationService`;
  - hold no constant equal to the retired playbook GUID.
- I swept `tests/` for any other test that still expects pre-fill to use the playbook lookup or `ExecutePlaybookAsync`. There are none; the remaining mentions are comments, the `WorkspaceAiService` (AI summary) tests, and the ArchTest allow-lists, all still valid.
- Verified after the merge: `Phase1StableIdMigrationSuite` 9/9; `PreFill` filter 112/112; FR-07 ratchet 12/12; full `Spaarke.ArchTests` 3413/3413 (18 m 57 s); `dotnet format whitespace --verify-no-changes` clean on the two edited .cs files (CRLF).
