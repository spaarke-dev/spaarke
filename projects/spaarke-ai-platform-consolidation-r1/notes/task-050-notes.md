# Task 050 notes: converge document search on one component (FR-23, NFR-06, #3664)

Status for the caller: the Assistant's `SearchDiscovery` now answers through
`SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync` (CAPABILITY-INDEX row 43). The parity test passed on the recorded inputs before the
switch. The `IRagService` discovery query is gone. **The FR-08 baseline entry `DocumentSearchHandler -> IRagService` is NOT removed:**
`SearchDocuments` in the same class still reads `IRagService`, because it cannot move (see "Step 1"). Its reason is rewritten instead. TASK-INDEX row
050 is left `🔲 [open]` for the main session, because the "baseline entry removed" goal is not met.

## Step 1: which index each method queries

| | Old `SearchDiscovery` / `SearchDocuments` | Copilot (`spaarke_search_documents`) |
|---|---|---|
| Component | `IRagService.SearchAsync` through `ReadableRagSearch.SearchReadableAsync` (an `IRetrievalAccessTrim` extension) | `SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync` → `ISemanticSearchService.SearchAsync` |
| Index | `IKnowledgeDeploymentService.GetSearchClientAsync(tenantId)`, the tenant's default knowledge index | same client, same index |
| Parent filter fields | `parentEntityType` / `parentEntityId` | same fields (`SearchFilterBuilder` also matches the `sprk_` prefixed type) |
| Unit of a hit | a chunk | a document (`SemanticSearchService` dedupes chunks per document) |

- **`SearchDiscovery` duplicates Copilot's search.** Both query the same index over the same fields, but the old path makes its own access decision. That is the pair, so it was switched.
- **`SearchDocuments` cannot converge, even though step 1 shows the same index.**
  - It is scoped to the playbook's knowledge sources: `KnowledgeScope.RagKnowledgeSourceIds`, from `PlaybookChatContextProvider`, becomes the `knowledgeSourceId` index filter.
  - `SemanticSearchRequest` has no knowledge-source filter. `scope=all` would widen it to every document the caller may open, and `scope=entity` is a different boundary.
  - Moving it needs a new filter on the shared request. That is a contract change in mcp-r2's component, so it is not done here.
  - The POML's step 5 ("keep `SearchDocuments` unless step 1 showed the same index") assumed the index alone settles this. It does not: the scope can't be expressed.

## Step 2: recorded inputs (synthetic, ADR-015)

All of these live in `DocumentSearchParityTests`:

- **Documents.** Six fixed ids `d0500000-…-00000000000N`:
  - D1, D2 and D6 are filed under matter A.
  - D3 is filed under matter B.
  - D4 is filed under project C.
  - D5 has no parent.
  - D2 is secure (not readable to the partial and external callers).
  - D6 is an internal-only email.
- **Three queries:**
  - "indemnity cap": six chunks, D1 twice.
  - "engagement letter": the same ranking, but D5 replaces the second D1 chunk.
  - "window": D3 twice, then D4.
- **Five callers:**
  - internal with everything;
  - internal-partial (matter A and project C; documents D1, D3, D4, D5, D6);
  - external (matter A and project C; D1, D4, D6, external narrowing on);
  - no access;
  - the document check failing (HTTP 500 on the caller-scoped read).
- **Scopes:** tenant-wide, matter A host, matter B host, and a page of one.
- **The test world.** One world serves both paths:
  - the real `AuthorizationService` (`OperationAccessRule`);
  - the real `RetrievalAccessTrim` with the real external narrowing seam;
  - a recording Dataverse access source for parents and a recording caller-scoped client for documents;
  - a simulated index that applies the parent filter: a strict `IRagService` mock for the old path and an `ISemanticSearchService` for the new one.

## Step 3: parity results

Recorded answers:

| # | Case | Old | New | Difference |
|---|---|---|---|---|
| 1 | internal-all / tenant-wide | D1, D3, D2, D4, D6 | same | none |
| 2 | internal-all / tenant-wide / an unfiled document | D1, D3, D2, D4, D5, D6 | D1, D3, D2, D4, D6 | **narrower**: D5 has no parent record, so `scope=all` cannot authorize it |
| 3 | internal-all / matter A host | D1, D2, D6 | same | none |
| 4 | internal-partial / tenant-wide | D1, D3, D4, D6 | D1, D4, D6 | **narrower**: D3 is readable but filed under matter B, which the caller cannot read |
| 5 | internal-partial / matter A host | D1, D6 | same | none |
| 6 | internal-partial / matter B host | D3 | refused `ENTITY_ACCESS_DENIED` | **narrower**: the host's Read is now checked |
| 7 | external / tenant-wide | D1, D4 | same | none (D6 is withheld by the external narrowing on both paths) |
| 8 | external / matter A host | D1 | same | none |
| 9 | no access / tenant-wide | none | none | none |
| 10 | no access / matter A host | none | refused `ENTITY_ACCESS_DENIED` | **narrower** |
| 11 | document check fails / tenant-wide | withheld (check failed) | withheld (check failed) | none |
| 12 | internal-partial / tenant-wide / a window of one | D3 | D4 | **deeper window** (see below) |

**Never wider, for any access decision.**
- `TheNewPath_NeverReturnsADocumentTheOldAccessDecisionWithholds` runs every case at the widest window (topK 20). Every id the new path returns is one the old path also returns.
- `TheRecording_IsSameOrSafelyNarrower` classifies each recorded pair.

**The one case where the new path returns a document the old path did not: case 12.**
- This is a recall difference, not an access widening.
- The old path fetched 2 × topK *chunks* (2 here), and both were D3's. D3 sits under matter B, which the caller cannot read, so after the new parent check D3 is out. The old path never saw D4.
- The new path fetches 3 × limit *documents* (capped at 150), so it reaches D4. D4 is readable, under a readable parent, and the old path returns it too once its window covers it (case 4).
- uac-r2 should still look at it: the new path can surface a readable document ranked below the old path's window.

**Run before the switch.** Run on `ce25bdb14e` (origin/master) with the handler unchanged: **38 passed, 0 failed** (commit `2e19c72b66`).

**Seeding proof (before the switch).**
- I replaced `TrimToReadableDocumentsAsync` in `SemanticSearchAuthorizationFilter.SearchAndAuthorizeResultsAsync` with a no-op: **10 failed, 28 passed**.
  - 5 "reproduce" failures and 5 "never wider" failures, for: document check fails, external tenant-wide, external matter A, internal-partial tenant-wide, internal-partial matter A.
- I then restored the filter byte-for-byte; the rerun gave 38 passed.
- My first seeding attempt did not change the file (an LF match on a CRLF file), so its green run proved nothing and is not counted.

**The replica (commit `3fe5b48c15`, still before the switch).** The switch deletes the old discovery code, so the parity test keeps the old path as `OldDiscoveryReplicaAsync`:
- It builds the exact options the old handler built (tenant, clamped topK, MinScore 0.5, hybrid + semantic, the canonical host scope) and runs them through the same `ReadableRagSearch.SearchReadableAsync`.
- `TheReplica_IsTheOldHandler` proved the replica gives the old handler's answer, and sends the index the handler's options, for every case at the recorded window and at topK 20: **50 passed**.
- Seeding: replica MinScore 0.7 failed the 12 replica facts.
- The fact was removed in the switch commit along with the old code.

## Step 4: the switch

`DocumentSearchHandler.ExecuteSearchDiscoveryAsync`:

1. **Query check.** Trims the query. Over 1000 characters (the REST/MCP limit) → `ValidationFailed`. Empty or missing → `ValidationFailed`, as before (dispatcher).
2. **No verified caller.** If there is no verified caller (`IRetrievalAccessTrim.CanEvaluate` is false, i.e. no user id or one that is not the request's principal), the result is withheld with the same message as before and nothing is searched.
   - The playbook (app-only) path has the run principal as `CallerObjectId`. A run with no HTTP principal is withheld exactly as before; no app-only search path was added (escalation trigger 2 does not fire).
3. **Request.** Builds a `SemanticSearchRequest`:
   - a matter, project or invoice host (canonicalized as before) is `scope=entity`;
   - anything else, or no host, is `scope=all`;
   - `Limit` = topK clamped to 1..20 (default 10).
   - It then calls the 3-argument `SearchDocumentsAsCallerAsync(HttpContext, request, ct)`. The access decision is entirely the shared method's (ADR-028): nothing is copied, and `ISemanticSearchService` is never called directly.
4. **Refusal mapping.**
   - A refusal → `ToolResult.Error` with `ErrorCode = ReasonCode` (e.g. `ENTITY_ACCESS_DENIED`) and the method's `Detail`.
   - `AccessCheckUnavailable`, or the `ACCESS_CHECK_UNAVAILABLE` warning → the existing "withheld" result and the empty widget with the warning.
   - `PARTIAL_RESULTS` → the results text notes that some may be missing.
5. **Output.** Hits are documents:
   - The citation key is the document id.
   - The excerpt is the first index highlight with the markup removed, else the TL;DR, else the summary, truncated to 300 characters.
   - Widget items keep `id`, `title`, `excerpt` and `score` (CombinedScore, already 0..1), plus `documentId`, `parentEntityType`, `parentEntityName` and `citationMarker`.
   - `TotalCount` is the shown count (#1533: no index total exposed).
6. **Logs.** Query length, counts, outcome and reason code only (ADR-015).

**Behaviour differences besides the access narrowing above:**
- MinScore 0.5 is gone: discovery uses the shared method's ranking, like `spaarke_search_documents`.
- The tenant comes from the caller's token `tid`, not `ChatInvocationContext.TenantId`.
- Creator names are not resolved (`includeCreatorNames: false`, as in the MCP tool).

**Unchanged:**
- The tool name and argument shape (`query`, `topK`) (ADR-039).
- `SearchDocuments`.
- `ChatEndpoints.cs`, `Services/Intake/**` and every `Api/Mcp/**` file.
- No MCP tool output changes.

**Escalation trigger 3** (an Api-layer call from `Services/Ai/Handlers` failing an ArchTest): see Checks.

## Step 5: deletions and the FR-08 baseline

**Deleted:**
- the `IRagService` discovery query, `DiscoveryMinScore`, and the chunk-based discovery formatting;
- discovery unit tests that pinned `RagSearchOptions` (MinScore, TopK pool, parent options, tenant id).

**Rewritten** over the shared `DocumentSearchWorld` (real authorization and trim):
- `DocumentSearchHandlerTests` discovery facts;
- `Issue1511_AiRetrievalAccessTrimTests` discovery cases;
- `Issue3863_ChatSearchWidgetPayloadTests` discovery cases.

**The baseline entry stays.** Its reason now says discovery moved in task 050 and only `SearchDocuments` (knowledge-source scope) still reads `IRagService`. `ReadableRagSearch` is still used by eight other callers and stays.

**Not done here, and flagged:** the other three baseline entries also name task 050 as their remover, but they are outside this POML's scope:
- `KnowledgeRetrievalHandler`;
- `RecallSessionFileHandler`;
- `Tools.DocumentClassifierHandler`.

## Checks

- **Related tests** (`Sprk.Bff.Api.Tests`, filters: parity, DocumentSearchHandlerTests, Issue1511, Issue3863, SearchAuthorizationSharedMethodTests, SearchTools*, ToolHandler*, PhaseAVerticalSlice): **417 passed, 0 failed, 1 skipped** (the skip is pre-existing: `ToolHandlerToAIFunctionAdapterTests.InvokeAsync_CancellationRequested...`, a CI timing flake). The four discovery suites alone: 148 passed.
- **Seeding proof after the switch** (each seed restored from a saved copy; `git diff HEAD -- src` empty afterwards; rerun 148 passed):
  - **Seed A:** the shared method skips the caller's document trim (`TrimToReadableDocumentsAsync` replaced with a no-op). **23 of 148 failed:**
    - the switched-handler facts for internal-partial (tenant-wide and matter A), external (both), and check-failed;
    - the external-withholding fact;
    - the playbook run-principal fact;
    - #3863 check-failed discovery;
    - #1511 secure-document, host-dropped, and the three unbound-host cases;
    - parity reproduce and never-wider, 5 each.
    - `TheSwitchedHandler_MatchesSpaarkeSearchDocuments` stayed green, as expected: both sides run the same, bypassed, method. That fact proves equivalence, not access.
  - **Seed B:** the handler skips its verified-caller guard. **3 failed:**
    - #1511 `NoCallerIdentity_ReturnsNoRows_SaysSo_AndDoesNotSearch`;
    - `ADeclaredCallerThatIsNotThePrincipal_IsWithheld_BeforeAnySearch`;
    - `ExecuteAsync_PlaybookContext_SearchDiscovery_WithNoRunPrincipal_IsWithheld_WithoutASearch`.
- **ArchTests** (full `tests/Spaarke.ArchTests`, including the FR-08 ratchet and the search phase-caller guard): **3409 passed, 0 failed** (17 min 54 s), on the switch commit's tree. Escalation trigger 3 does not fire: calling the Api-layer filter from `Services/Ai/Handlers` breaks no ArchTest, and no allow-list entry was added.
- **Formatting:** `dotnet format whitespace . --folder --include <6 changed .cs> --verify-no-changes`: exit 0. All files CRLF, no BOM.
- **Publish size** (BFF Hygiene §10 + NFR-01):
  - Method: fresh detached worktrees at `C:\wt50m` (base `ce25bdb14e`) and `C:\wt50b` (switch commit `9f659782f2`). `dotnet publish -c Release <abs csproj> -o <abs>\deploy\api-publish --disable-build-servers`, then `Compress-Archive -CompressionLevel Optimal` over `deploy\api-publish\*`. **PDBs included** (5 files, about 5.94 MB).
  - Result: master **45,204,845 bytes (45.20 MB / 43.11 MiB)**; branch **45,208,550 bytes (45.21 MB / 43.11 MiB)**; **delta +3,705 bytes (+0.004 MB)**.
  - 188 files on each side; the `Sprk.Bff.Api.dll` delta is +7,168 bytes. That is far below the ≤60 MB ceiling, and no package was added.
  - A first attempt with relative paths is void, not counted: the reused MSBuild server resolved the branch's project and output against the master worktree. Both worktrees were removed with `Remove-WorktreeSafe.ps1`.
- **Not run here:** `/conflict-check` (the PR owner runs it). PR #1507 was not checked: `AnalysisServicesModule.cs` is not touched.

## Acceptance criteria

1. **Parity passed before the switch, run recorded:** met (above).
2. **Same hit ids and order as `spaarke_search_documents`:** met. `TheSwitchedHandler_MatchesSpaarkeSearchDocuments` runs the real `SearchDocumentsTool.RunAsync` and the switched handler on the same world, for every recorded case (internal, external, no-access, refused, check failed). It compares the hit ids and order, or the refusal `reasonCode`.
3. **Denial reason; external caller withholding:** met.
   - `ExecuteChatAsync_SearchDiscovery_HostTheCallerCannotRead_ReturnsTheDenialReason` (`ENTITY_ACCESS_DENIED`).
   - `AnExternalCaller_GetsNoHitTheCopilotPathWithholds` (D6, D2 and D3 absent from text, citations and widget).
4. **Empty or over-long query:** met. Validation errors in both theories, with no search.
5. **No `IRagService` discovery query; baseline; ratchet; tool name:**
   - No `IRagService` discovery query remains, the ratchet passes and the tool name is unchanged: met.
   - **The baseline entry is not removed** (see Step 5).
6. **Beyond the contract, one line each:**
   - `ADeclaredCallerThatIsNotThePrincipal_IsWithheld` keeps the #1511 "no verified caller" guarantee.
   - The `PARTIAL_RESULTS` and shared-method-throws facts cover the two outcomes the switch newly maps.

## Deviations and POML errors

1. **Goal "its FR-08 baseline entry is removed": not met.** The entry is per class, and `SearchDocuments` stays on `IRagService` (knowledge-source scope; step 5's "same index" test does not decide it). Options for the owner:
   - (a) add a knowledge-source filter to `SemanticSearchRequest`. This is mcp-r2's contract, so that team must agree; then switch `SearchDocuments` in a follow-up;
   - (b) accept the entry with the new reason until (a).
2. **The POML names the notes output `notes/050-document-search-parity.md`.** The instruction named `notes/task-050-notes.md`, which this file is.
3. **Background error:** the POML says both methods use `IRetrievalAccessTrim.SearchReadableAsync` over `IRagService`. That is right, but "tenant-wide" `SearchDiscovery` was already host-bound for a matter, project or invoice host (task 176).
4. **Baseline ownership:** the other three baseline entries name 050 as remover but are not in this POML. Re-point them to a task that owns them.
5. **TASK-INDEX row 050 left open** (step 7 not done) because of deviation 1. The main session decides.
6. **Tool-row metadata:** `infra/dataverse/sprk_analysistool-document-discovery-row.json` `_comment_scope` still says "MinScore=0.5". It is a comment, seeded to Dataverse only by the script, and was not changed here (ADR-039: tool row untouched).

## Review round 1 (uac-r2, PR #4148): FIX, then known limits accepted

uac-r2 found the production change sound, with one test fix (F3) and the known limits below accepted as they stand.

### F3: the #1533 count assertion could not fail (fixed)

- **The problem.** `ExecuteChatAsync_SearchDiscovery_ReturnsDocumentCitationsAndWidget` asserted `TotalCount == 5` at scope=all.
  - There the shared method already sets `TotalResults = sanitized.Count`, and the test index reported `TotalResults = rows.Count`.
  - So a handler that exposed `response.Metadata.TotalResults` would have stayed green.
  - In production, a matter-host (scope=entity) search passes the index total through, less only the rows the trim removed. Exposing it would reveal how many documents, secure ones included, lie beyond the page (#1533).
- **The fix (test only).**
  - `DocumentSearchWorld.IndexTotalExtra` (default 0, so every recorded case is unchanged) makes the simulated index report that many extra matches.
  - `ExecuteChatAsync_SearchDiscovery_MatterHost_IsScopeEntity_WithTheCanonicalId` sets it to 7 and asserts the rows shown (D1, D2, D6), with `ResultCount == TotalCount == 3`.
- **Seeding proof.** `TotalCount = results.Count` was changed to `TotalCount = response.Metadata.TotalResults`, then restored byte for byte. Results:
  - Green before the seed: 417 passed, 0 failed, 1 pre-existing skip.
  - Seeded: **1 failed** (only `ExecuteChatAsync_SearchDiscovery_MatterHost_IsScopeEntity_WithTheCanonicalId`, "expected `payload.TotalCount` to be 3 ... but found 10").
  - Restored: `git diff HEAD -- src` empty; 417 passed.
  - `dotnet format whitespace --verify-no-changes` on the two test files: exit 0, CRLF.
  - ArchTests were not rerun, because only tests and notes changed.

### Known limits (accepted by uac-r2; no code change)

- **K1, the PARTIAL_RESULTS note is a weak existence signal.**
  - The note says some results are "filed under records you cannot open". With MinScore 0 and RRF ranking, the candidate pool fills for almost any query once the tenant is big enough.
  - So the note tracks tenant size, not the query.
  - REST `/api/ai/search` and MCP `spaarke_search_documents` already send the same warning; discovery adds no new signal.
- **K2, scope=all timing.**
  - Parent checks run in index order until the page fills, capped at 25 checks and 10 s, with a per-caller cache.
  - This behaviour is the shared method's and is the same for REST and MCP.
- **K3, the declared narrowing fails safe.** Cases 2, 4, 6, 10 and 12 (unfiled document, readable document under an unreadable parent, unreadable host refused twice, the deeper window) never widen access. Each one either removes a row or returns a row the old path also returns for the same caller.
- **Layering: the Services-to-Api call stays.**
  - `Services/Ai/Handlers/DocumentSearchHandler` calls `Api/Filters/SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync`, and uac-r2 accepts this.
  - The method needs only the request's `User`, its `Authorization` header and `RequestServices`, and fails closed with `UserContextRequired` without them.
  - It does not need to move to `PublicContracts`. ArchTests are green with no allow-list entry.

## Review round 2 (uac-r2, PR #4148 accepted at `8ee85deb98`): K1 test gap closed, K2 recorded

### K1: an external caller and a Restricted document (gap closed by a test)

Before this round no discovery test put a Restricted document in front of an external caller. The world wired THE visibility
predicate as `ExternalVisibilitySeams.AllVisible`, and the only external fixture hidden by the veto was D6, an internal-only email.

**Fixture.** `D7` is filed under matter A with `sprk_accesspermission` Restricted (100000002).
- It appears on no recorded page, so all 12 recorded cases and every other fact are unchanged.
- The app-only world seeds it as Restricted for task 188's narrowing.

**Opt-in predicate.** A second factory, `DocumentSearchWorld.For(profile, visibility)`, lets one test pass the real predicate in place of `AllVisible`. Every recorded case still uses `For(profile)`.

**Fact.** `AnExternalCaller_NeverGetsARestrictedDocument`:
- **Setup.**
  - The external caller searches a page ranked D7 first, then D1.
  - The caller's own (OBO) read is told to allow D7, so only the external veto can stop it.
  - The veto runs for real, wired as `RetrievalAccessTrimTests` wires it: the 188 narrowing over `AppOnlyDocumentWorld`, and THE predicate (`ExternalVisibilitySeams.Over`, via `ExternalVisibilityLeakWorld.Seam`) over uac-r2's leak world, where D1 is open and D7 is Restricted under the open matter.
- **It asserts:**
  - D7's id is absent from the text, the citations and the widget payload, and from the whole serialized result and metadata;
  - the text, citations and widget hold exactly D1, with `ResultCount` 1;
  - the narrowing ran;
  - THE predicate was asked about `("sprk_document", D7)`.

**Seeding proof.** I made the veto let everything through: in `RetrievalAccessTrim.NarrowDocumentKeysForExternalCallerAsync`, `BothShow` returned `true`. Then I restored it byte for byte.

| Run | Result |
|---|---|
| Before the seed | 451 passed, 0 failed, 1 pre-existing skip (the related suites plus `RetrievalAccessTrimTests`) |
| Seeded | **25 failed** |
| Restored (`git diff HEAD -- src` empty) | 451 passed, 0 failed |

- The seeded failures include the new fact, which failed on the text: "found 2 document(s)", with D7 in it.
- They also include the external parity and switched cases (D6 leaks) and the uac-r2 trim suites' 188/191h facts.
- `dotnet format whitespace --verify-no-changes` on the parity file: exit 0, CRLF. ArchTests were not rerun, because only tests and notes changed.
- D7 is seeded Restricted in both the app-only world (188) and the leak world (THE predicate), so either half is expected to hide it alone. That is why the seed opens the whole veto (`BothShow`) rather than one half. Each half alone was not seeded separately.

### K2: the discovery citation key is a document id (recorded, no change)

- Since the switch, a discovery citation's `ChunkId` carries the document id, because a hit is a document, not a chunk.
- I confirmed it flows through `CitationContext` into two places:
  - the SSE `citations` event (`ChatSseCitationItem.ChunkId`, which the client maps to the optional `chunkId`);
  - the tool-call ledger (`BudgetedAIFunction` → `SessionToolCall.Citations` → session persistence and trace).
- Per uac-r2's review, the only reader dedupes on it, so a document id in that field harms nothing.
- The consumer line below now says so.

## CAPABILITY-INDEX row 43: consumer update (for the main session)

Add to row 43's notes: "Assistant consumer: `Services/Ai/Handlers/DocumentSearchHandler` (`SearchDiscovery`, consolidation-r1 task 050) calls the 3-argument overload with the request's `HttpContext` through `IHttpContextAccessor`, and maps `ReasonCode` to `ToolResult.ErrorCode`. Hits are documents, so the discovery citation's `ChunkId` carries the document id. It flows into the SSE citations and the tool-call ledger, whose only reader dedupes on it. Parity: `tests/integration/seam/Ai/Convergence/DocumentSearchParityTests.cs`."

## Placement Justification (bff-extensions)

- **Existing:** CAPABILITY-INDEX row 43 is the target. No new service, endpoint, DI registration or package was added. The handler takes one new constructor dependency, `IHttpContextAccessor`, which `AddToolFramework` already registers.
- **Extension, not new:** the change re-points an existing handler method at an existing shared method. The only new file is the parity test.
- **Cost of doing nothing:** NFR-06 blocks the switch, so the Assistant keeps returning different documents than Copilot (#3664) and keeps its own access decision beside the shared one.
