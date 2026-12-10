# Task 031 notes: run-row read rule (admins, starter, document or matter access)

FR-15; owner decision 2026-12-06 (`notes/decisions.md#spec-interview`); ADR-008 tension Path C. Owner's go 2026-12-10 ("Yes start them"). Branch `task/consolidation-031`, cut from the project work branch at `70ca87fc77` (contains 030 and 061). No push, no PR in this session: mcp-r2 gets the PR number when it opens (POML constraint).

## Design

**One decision, in the store.** `PlaybookRunRecordStore.DecideReadAsync(runId, row, caller, ct)` is the only place the rule lives. The three owner reads call it after reading the row and before anything else: `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync`. REST reaches it through `PlaybookOrchestrationService.ReadOwnedStoredRunAsync` (status, stream, detail). MCP reaches it through `DetachedPlaybookRunner`: the engine's status read, then the coded-run read and the results link. This meets mcp-r2's condition 1 (the decision sits in the store reads, not only in the REST path).

The reads now take the request's `ClaimsPrincipal`, never a token. REST gets it from `IHttpContextAccessor`; MCP passes `http.User`, which is the accessor's context in production. The Dataverse row reads stay app-only, as before (ADR-028).

The decision runs in this order, cheapest first:

1. **Starter.** The `sprk_triggeredby` oid equals the caller's oid. This is the same lookup and comparison as before, so the starter's queries and answers are unchanged and no further call is made.
2. **"On behalf of" (seam for task 062).** `PersonReaderColumns` lists the `systemuser` lookups whose person reads as the starter does. Today it holds `sprk_triggeredby` only. Task 062 appends its column there; every read then selects it (`ReadColumns`) and the decision grants `OnBehalfOf`. Task 031 adds no column.
3. **Admin.** The registered `"SystemAdmin"` policy (`AuthorizationModule`: the Admin or SystemAdmin app role), evaluated through ASP.NET `IAuthorizationService` on the principal's claims. No new algorithm, and no Dataverse call.
4. **Runs no person started.** This branch applies only when `IsUnattended` holds: the trigger source is Schedule, Intake, AppOnly or System, and the row has no `sprk_triggeredby`. A row with no source reads as Person (030), so every older row stays starter-and-admins only.
   - The caller must be able to open the run's subject (`SubjectOf`). That is the first document id from `sprk_inputcontextjson` (read with `RunInputContext.Read`, v0 and v1). With no document, it is the regarding record, when that record is a document or one of the entities the existing allow-list covers: matter, project, work assignment or invoice (`SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet`).
   - **Exactly one check per read**, as the caller:
     - a document goes through `IAiAuthorizationService.AuthorizeAsync` (Read plus the external document narrowing);
     - a record goes through Spaarke.Core `AuthorizationService.GetCallerRecordAccessAsync` (Read). This is the record-parameter check that `PlaybookAuthorizationFilter` already uses.
   - Each check takes the caller's token from the request itself (`AiAuthorizationService` does this internally; for the record check, `TokenHelper.ExtractBearerTokenOrNull` passes it, exactly as the filter does). The token is never passed to the store or kept by it.
   - The check is bounded by `ReadAccessCheckBudget` = 3 s. A fault or timeout counts as "may not read" and is logged with the outcome code `playbook_run_read_check_failed`, the run id, the check and the error type only (ADR-015).

Anything else gets `PlaybookRunReadGrant.None`. The read then returns `null`, which is today's unknown-run answer: REST answers 404, and MCP answers `DocumentToolSupport.NotFound`, the #3178 not-found sentence. A refused caller's read costs no node query.

The admin and subject steps ask in the current request (`IHttpContextAccessor`). They only run when that request's principal has the caller's oid. The policy and the checks resolve from that request's services. With no request (a fixture or a background scope), only the starter reads, which is the pre-031 behaviour.

**Cancel stays the starter's.** `DetachedPlaybookRunner.ReadAsync(http, runId, starterOnly, ct)` serves both read and cancel:
- `ReadAsCallerAsync` uses `starterOnly: false`;
- `CancelAsCallerAsync` (MCP, and the REST cancel route) uses `starterOnly: true`. It compares `status.StartedByOid`, or for a coded run the new `StoredCodedRun.StartedByOid`.

An administrator or document reader can read a running run but cannot stop it.

**Defence in depth kept on the MCP read.** The runner used to re-check the starter after the engine answered. That check stays. A non-starter is accepted only when the store's decision granted the read for this caller, which the engine reports through `PlaybookRunStatus.ReadGrantedToNonStarter` (`[JsonIgnore]`, so it is never in a response body). A status the engine did not decide that way is still refused. mcp-r2's test `030 get auth: another user's durable run record and a random id are the same not-found` exercises exactly this, with a mocked engine.

**Review-run reads.** `GetOwnedReviewRunAsync`, `FindOwnedReviewRunsByRouteCodeAsync` and `FindOwnedReviewRunsInConversationAsync` are not on this branch or on master (checked `origin/master` 2026-12-10). They exist only on `work/specialist-legal-agents-contracts-r2`, where they filter by `callerOid` in their own queries. Nothing here touches them: `ReadTriggeredByOidAsync` and `IsSameOid` keep their signatures, and `DecideReadAsync` is private. contracts-r2 must not route them through it.

**uac-r2 (#4013).** No role grant. End users still hold no privilege on `sprk_playbookrun`; the rule lives only in the BFF's app-only read. #4013 merged 2026-12-09T22:39Z.

### Placement Justification (`.claude/constraints/bff-extensions.md`)

- **Existing:** `PlaybookRunRecordStore` (the one reader and writer of the run row), `IAiAuthorizationService`, Spaarke.Core `AuthorizationService`, the `SystemAdmin` policy, `RunInputContext`.
- **Extension:**
  - the store's three reads gain the read decision and two optional constructor parameters (`IHttpContextAccessor`, `ILogger`);
  - the runner splits its read into read and starter-only;
  - one `[JsonIgnore]` flag is added to `PlaybookRunStatus` and one init property to `StoredCodedRun`.
- **Not added:** no new endpoint, DI registration, interface, package, options class, Dataverse column or role grant.
- **Cost of doing nothing:** System run rows (030) are readable by nobody, so a user cannot see why their document's profile failed.

### Publish size (`.claude/constraints/azure-deployment.md`, NFR-01)

No new package, asset or reference; code only. Measured the same way as task 030.

| | |
|---|---|
| Command | `dotnet publish -c Release src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj -o pub -p:NuGetAudit=false`, from two fresh trees in the session scratchpad. **Before**: `git archive` of `HEAD` (`70ca87fc77`) `src/server` plus `Directory.Build.props`, `global.json`, `config/secure-record-owner-role.json`. **After**: the same tree with this task's 5 `src` files overlaid. |
| RID and mode | Framework-dependent (no `runtimes/` folder). |
| Configuration | Release. |
| Compression | PowerShell `Compress-Archive -CompressionLevel Optimal` over `pub/*`, same tool both sides. |
| PDBs | Included (4 `.pdb` files). |

| Side | Files | Compressed | `Sprk.Bff.Api.dll` |
|---|---|---|---|
| Before (HEAD `70ca87fc77`) | 185 | 42.266 MB (44,318,148 bytes) | 31,951,872 bytes |
| After | 185 | 42.270 MB (44,322,916 bytes) | 31,962,112 bytes |
| Delta | 0 | **+0.005 MB (+4,768 bytes)** | +10,240 bytes |

That is 42.27 MB against the 60 MB ceiling, so it passes, and the delta is far below the +5 MB escalation. The before figure is higher than 030's 42.234 MB because 030 and 061 are now in `HEAD`.

## Tests

`tests/integration/auth/Ai/PlaybookRunReadAccessTests.cs`: **24 cases, all pass.**

**What is real:**
- the store, the engine's REST reads, `DetachedPlaybookRunner` and the two MCP tools' `RunAsync`;
- the app's own `AddAuthorizationModule` (so the `SystemAdmin` policy is the deployed one);
- `AiAuthorizationService` with the external narrowing for an internal caller;
- `AuthorizationService` with `OperationAccessRule`.

**What is substituted:** the app-only Dataverse seam, `IAccessDataSource`, `IDataverseUserClient`, the clock, and the engine's node collaborators.

| Acceptance criterion | Test |
|---|---|
| Admin reads any run, including another user's Person run | `Admin_ReadsEveryRun` (SystemAdmin and Admin roles; REST status, detail and MCP); `AdminScope_IsNotAnAdministrator` (negative) |
| Starter reads their run; answer unchanged | `Starter_RestAnswer_IsUnchanged` (status and detail JSON equal to a pre-031 store's; same Dataverse query sequence; no access call); `Starter_McpAnswers_AreUnchanged` (status tool, which is what the widget renders, and results tool: serialized results equal to the pre-031 world's) |
| Document or matter reader reads a System run's status and failure category | `DocumentReader_ReadsASystemRun` (Schedule, AppOnly, System, Intake; v0 and v1 input context; REST status, detail, MCP status, `failureCategory`, results); `MatterReader_ReadsASystemRun` (asserts the check ran with the caller's own token); `CodedSystemRun_UsesTheSameDecision` |
| Negative: no access means the unknown-run answer for a System run | `Stranger_GetsTheUnknownRunAnswer_ForASystemRun` (REST null for status and detail; both MCP tools' serialized answers equal to an unknown id's; no node query) |
| Negative: a non-admin non-starter is refused on a Person run even with document access | `DocumentReader_CannotReadAPersonRun` (REST and both tools; no access call made); `OnlyARunNoPersonStarted_GetsTheDocumentBranch` (System source but with a starter, and a legacy row with no source) |
| Seeding proof | `SeedingProof_TheDenialDependsOnTheDocumentCheck` (in-test, with the document check forced to allow). Also done by hand on the production code: `CanOpenDocumentAsync` forced to `return true` turned 2 tests red (`Stranger_...` and the seeding proof's restored half); restored, all 24 pass. The Person-run denial held while forced. |
| Each MCP surface: starter unchanged, denied gets unknown, document reader gets status | status tool and widget, plus results tool, in the starter, stranger and reader tests above |
| REST and MCP give the same answer per caller | `RestAndMcp_AnswerTheSameCallerTheSameWay` (starter, admin, reader, stranger, across 3 runs) |
| Review-run reads cannot be resolved by an admin or document reader | Not applicable: those reads are not on master (see Design) |

Beyond the stated contract (one-line justifications):
- `Cancel_StaysStarterOnly`: the read is wider now, and cancel shares the runner's read path, so this pins that FR-15 is read-only.
- `OneAccessCheckPerRead`: mcp-r2's budget condition (8 documents, exactly 1 access question, about the first document).
- `AHungAccessCheck_IsARefusal`: mcp-r2's budget condition; a hung check must refuse within the 5 s store bound, not fault (a fault would be an existence oracle).
- `SubjectOf_PicksOneRecord`: pins the subject choice (v0 and v1, regarding fallback, analysis excluded).
- `OnBehalfOfSeam_AddsNoColumn`: pins the 062 seam, so "no column" cannot drift silently.

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false` | Build succeeded, 0 errors |
| `PlaybookRunReadAccessTests` | **24 passed**, 0 failed |
| Affected BFF tests (`Sprk.Bff.Api.Tests`, filter `PlaybookRun`, `RunPlaybookTool`, `GetPlaybookRunTool`, `Issue3178`, `Issue3615`, `RouteAuthorization`, `DetachedPlaybook`, `DetachedBinding`, `PlaybookOrchestration`, `MatterSummary`) | **836 passed**, 1 skipped (`PlaybookRunWidgetResourceTests.ResourcesRead_WhenTheWidgetIsBuilt...`: the widget is not built in this tree; pre-existing), 0 failed |
| Wider sweep (`AppOnlyAnalysis`, `AnalysisServicesModule`, `DependencyInjection`, `ServiceRegistration`, `Startup`, `McpAuth`, `Mcp.Playbooks`, `InsightsOrchestrator`, `PlaybookScheduler`, `RunArgument`, `RunInputContext`) | **440 passed**, 1 skipped (same), 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | **3319 passed**, 0 failed (6 m 29 s, on the final code, with the ledger citations at `PlaybookRunRecordStore.cs:582`, `DetachedPlaybookRunner.cs:839` and `:912`, and `PlaybookOrchestrationService.cs:688`) |
| `RouteAuthorizationGuardTests.Mcp*.cs` | **Unchanged** (no diff) |

## Deviations

1. **Files beyond the POML's two code outputs.**
   - `DetachedPlaybookRunner.cs`: the MCP read path; cancel stays starter-only; the coded-run read passes the principal.
   - `IPlaybookOrchestrationService.cs`: `PlaybookRunStatus.ReadGrantedToNonStarter`, `[JsonIgnore]`.
   - `IPlaybookRunAi.cs`: doc comments only.
   - `PlaybookRunEveryKindTests.cs`: four calls now pass a principal.
   - `RouteAuthorizationGuardTests.Ledger.cs`: the reason text of the four `/api/ai/playbooks/runs/{runId}` waivers, plus a comment. The basis stays `CallerScopedOnly` (the guard pins it at `RouteAuthorizationGuardTests.cs:6960`), so no guard rule changed. uac-r2 should review the text.
2. **Signature change.** `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync` take `ClaimsPrincipal caller` instead of `string callerOid` (mcp-r2's condition: pass the principal).
   - Merge note: contracts-r2's `EngineNodeRunStoreTests` (on its branch) calls `GetOwnedRunAsync(runId, oid.ToString("D"), ...)` in 7 places. Whichever merges second must pass a principal there, e.g. `new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", oid)], "Test"))`.
   - The store's own conflict with contracts-r2 grows beyond 061's one line: both edit the three read methods.
3. **One subject per read.** A System run is decided on its first document, or, with no document, on its regarding record. A run with both a document and a matter is decided on the document only, so a reader of the matter alone is refused. No writer produces such a System row today:
   - app-only analysis writes the document as both its document and its regarding record;
   - Insights runs carry the matter parameter.
4. **Scheduled per-user runs** (`PlaybookSchedulerJob`) carry no document and no matter (`DocumentIds` is empty and the parameters are the target user and windows). Only administrators read them, until task 062 records the target user as "on behalf of". This is a consequence of FR-15's wording, not a choice here.
5. **The detail route returns the same thing as the status route** to a document reader: node names, timings, tokens and redacted node errors, never content (ADR-015). FR-15 says "status and failure reason". One decision for all three reads seemed better than a second, narrower one; the owner may want detail restricted to starter and admins.
6. **A live run in this process**, read by a non-starter, now falls through to the durable record instead of returning `null` at once, so an administrator reads it whichever instance holds it. A denied caller still gets `null`; the starter's path is unchanged.
7. **The 3 s check budget** is a judgement call, inside the 5 s REST store bound and the 30 s MCP tool budget. A results-tool call makes at most 2 store reads, so at most 2 checks.
8. **The two MCP ledger reasons are now stale.** In `RouteAuthorizationGuardTests.Mcp.Playbooks.cs`, the reasons for `GetPlaybookRunTool` and `GetPlaybookRunResultsTool` still say "returns a run only to the caller whose oid started it". The file was not changed, per the instruction. No test needs the change. mcp-r2 should update the text (see below).

## Not verified

- Nothing ran against dev Dataverse. The admin policy, `RetrievePrincipalAccess` for documents and matters, and the OBO exchange are exercised only through their test seams.
- uac-r2's #4013 dev apply `-Verify` was not checked by me (#4013 is merged).
- Timing: a refused non-starter on an existing System run costs one access check more than an unknown id. This is the same class as the existing starter lookup, which only runs for an existing row, and is not equalised.
- A slow Dataverse can still make the 5 s REST store bound fire (500), as for any stored-run read.
- The whole `Sprk.Bff.Api.Tests` project was not run, only the filters above.

## For mcp-r2 (before the PR)

Their read methods changed:
- `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync` take `ClaimsPrincipal caller` in place of `string callerOid`.
- Each now returns the row to the starter (unchanged), to a `SystemAdmin`, and, for a run no person started, to a caller with Read on its first document or its matter, project, work assignment or invoice. That is one access check per read, at most 3 s, and a fault refuses.
- `StoredCodedRun` gains `StartedByOid`.
- `PlaybookRunStatus` gains `[JsonIgnore] ReadGrantedToNonStarter`.

What they will see on their side:
- `DetachedPlaybookRunner.ReadAsCallerAsync` (`spaarke_get_playbook_run`, the widget, and the replay reads in `RunPlaybookTool` and `GetMatterSummaryTool`) and `ReadResultsAsCallerAsync` (`spaarke_get_playbook_run_results`) apply the rule.
- The starter's answers are byte-identical (tested).
- A denied caller gets the same #3178 not-found as an unknown id (tested).
- `CancelAsCallerAsync` stays starter-only.
- All their tests in the filters above pass unchanged, including `PlaybookRunToolsAuthTests`.

Asks:
1. Update the two stale reasons in `RouteAuthorizationGuardTests.Mcp.Playbooks.cs`, or say I may.
2. Confirm the detail-route scope (deviation 5).
3. Confirm they accept the signature change before the PR.
4. Send them the PR number when it opens.
