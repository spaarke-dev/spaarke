# Task 031 notes: run-row read rule (admins, starter, document or matter access)

FR-15; owner decision 2026-12-06 (`notes/decisions.md#spec-interview`); ADR-008 tension Path C. Owner's go 2026-12-10 ("Yes start them"). Branch `task/consolidation-031`, cut from the project work branch at `70ca87fc77` (contains 030 and 061). No push, no PR in this session: mcp-r2 gets the PR number when it opens (POML constraint).

**Two commits.**
- `a1206853e6`: the rule.
- The second commit: the coordinator's correction of 2026-12-10. It returns the old deviation 5 to the spec: a document or matter reader gets the **status and failure reason only**. The detail, the results, and anything that returns node outputs stay with the starter and administrators.

## Design

**One decision, in the store.** `PlaybookRunRecordStore.DecideReadAsync(runId, row, caller, scope, ct)` is the only place the rule lives. The three owner reads call it after reading the row and before anything else: `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync`. REST reaches it through `PlaybookOrchestrationService.ReadOwnedStoredRunAsync`. MCP reaches it through `DetachedPlaybookRunner`: the engine's status read, then the coded-run read and the results link. This meets mcp-r2's condition 1 (the decision sits in the store reads, not only in the REST path).

The reads take the request's `ClaimsPrincipal`, never a token. REST gets it from `IHttpContextAccessor`; MCP passes `http.User`, which is the accessor's context in production. The Dataverse row reads stay app-only, as before (ADR-028).

**Read scope: Status or Full.** Every read now says what it answers, through the new public `enum PlaybookRunReadScope { Full = 0, Status = 1 }`.

| Read | Scope | Who gets it |
|---|---|---|
| REST `GET runs/{runId}` and `/stream` (`GetRunStatusAsync`) | Status | starter, admin, document or record reader of a run no person started |
| MCP `spaarke_get_playbook_run` (`ReadAsCallerAsync`), and the widget's progress, which is that tool's result | Status | the same |
| REST `GET runs/{runId}/detail` (`GetRunDetailAsync`) | Full | starter, admin |
| MCP `spaarke_get_playbook_run_results` (`ReadResultsAsCallerAsync`: the run read, the link `GetOwnedRunLinkAsync`, the coded fallback) | Full | starter, admin |
| Cancel, REST and MCP (`CancelAsCallerAsync`) | starter only | starter |

The three-argument overloads of `GetOwnedRunAsync` and `GetOwnedCodedRunAsync` read at **Full** (the safe default). A Status read has to ask for it.

The decision runs in this order, cheapest first:

1. **Starter.** The `sprk_triggeredby` oid equals the caller's oid. This is the same lookup and comparison as before, so the starter's queries and answers are unchanged and no further call is made.
2. **"On behalf of" (seam for task 062).** `PersonReaderColumns` lists the `systemuser` lookups whose person reads as the starter does. Today it holds `sprk_triggeredby` only. Task 062 appends its column there; every read then selects it (`ReadColumns`) and the decision grants `OnBehalfOf`. Task 031 adds no column.
3. **Admin.** The registered `"SystemAdmin"` policy (`AuthorizationModule`: the Admin or SystemAdmin app role), evaluated through ASP.NET `IAuthorizationService` on the principal's claims. No new algorithm, and no Dataverse call.
4. **Runs no person started, Status scope only.** This step applies only when the scope is `Status` and `IsUnattended` holds: the trigger source is Schedule, Intake, AppOnly or System, and the row has no `sprk_triggeredby`. A row with no source reads as Person (030), so every older row stays starter-and-admins only.
   - The caller must be able to open the run's subject (`SubjectOf`). That is the first document id from `sprk_inputcontextjson` (read with `RunInputContext.Read`, v0 and v1). With no document, it is the regarding record, when that record is a document or one of the entities the existing allow-list covers: matter, project, work assignment or invoice (`SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet`).
   - **Exactly one check per read**, as the caller:
     - a document goes through `IAiAuthorizationService.AuthorizeAsync` (Read plus the external document narrowing);
     - a record goes through Spaarke.Core `AuthorizationService.GetCallerRecordAccessAsync` (Read). This is the record-parameter check that `PlaybookAuthorizationFilter` already uses.
   - Each check takes the caller's token from the request itself (`AiAuthorizationService` does this internally; for the record check, `TokenHelper.ExtractBearerTokenOrNull` passes it, exactly as the filter does). The token is never passed to the store or kept by it.
   - The check is bounded by `ReadAccessCheckBudget` = 3 s. A fault or timeout counts as "may not read" and is logged with the outcome code `playbook_run_read_check_failed`, the run id, the check and the error type only (ADR-015).

Anything else gets `PlaybookRunReadGrant.None`. The read then returns `null`, which is today's unknown-run answer: REST answers 404, and MCP answers `DocumentToolSupport.NotFound`, the #3178 not-found sentence. A refused caller's read costs no node query.

The admin and subject steps ask in the current request (`IHttpContextAccessor`). They only run when that request's principal has the caller's oid. The policy and the checks resolve from that request's services. With no request (a fixture or a background scope), only the starter reads, which is the pre-031 behaviour.

### Fields a document or matter reader gets

**REST status body (`PlaybookRunStatus`).** Left out: **`errorMessage`**. Its value is `null`; the key stays, as for any run with no error. It is the only free-text field: the run's error text, which can quote the run's inputs. `StoredPlaybookRun.ToStatus` sets it to null when the grant is `SubjectReader`.

Kept:
- `runId`, `playbookId`, `state`;
- `startedAt`, `completedAt`;
- `currentNodeId`: a node id, not content;
- `metrics`: node counts, token counts, duration;
- `outputs`: always `null` from the durable record, for every caller;
- `failureCategory`: the failure reason as one closed word.

`SubjectReader_Status_LeavesOutTheErrorMessageOnly` pins this: the reader's body equals an administrator's with `errorMessage` set to null, and nothing else differs. The `/stream` route serves the same status body for a finished run. For a running run it sends a snapshot event with metrics only.

**MCP status (`PlaybookRunView`, `spaarke_get_playbook_run`).** Nothing is left out, because the view never had text. It carries:
- phase, progress, node counts;
- reason code (a stable code, e.g. `timed_out`);
- timings, failure category.

The tool's `summary` is a fixed sentence plus counts. A reader gets exactly the starter's view.

**Not given to a document reader:**
- the REST detail (node names, per-node timings and tokens, redacted node errors, output previews for in-memory runs);
- the MCP results (analysis sections, record values).

### The MCP surfaces

- **Widget.** The widget page (`PlaybookRunWidgetResource`) holds no data. Its progress is the `spaarke_get_playbook_run` result, which is status-level. Its results panel calls `spaarke_get_playbook_run_results`, which is now starter-and-admins only. So a document reader sees progress and state in the widget and the same not-found as an unknown run for results.
- **Replay reads.** The replay reads in `RunPlaybookTool` and `GetMatterSummaryTool` are starter-only by construction. `McpIdempotency` keys a replay by the caller's own oid (`{oid}:{hash}`), so a caller only ever replays a run they started. Runs started through those tools are Person runs, which the document branch never covers. Both replays also return the status view only, with no node outputs. Their code was not changed.
- **Runner modes.** `DetachedPlaybookRunner.ReadAsync(http, runId, RunReadMode, ct)` has three modes:
  - `Status` (`ReadAsCallerAsync`);
  - `StarterOrAdmin` (`ReadResultsAsCallerAsync`);
  - `StarterOnly` (`CancelAsCallerAsync`).

  After the engine's status read, a non-starter is accepted only on the store's grant for this caller, carried on the internal `PlaybookRunStatus.ReadGrant`:
  - `Status` accepts `OnBehalfOf`, `Admin` or `SubjectReader`;
  - `StarterOrAdmin` accepts `OnBehalfOf` or `Admin`;
  - `StarterOnly` accepts nobody else.

  The coded fallback reads at the matching scope; in `StarterOnly` it also compares `StoredCodedRun.StartedByOid`. The runner's old starter re-check therefore stays as defence in depth. A status the engine did not decide is still refused; mcp-r2's `030 get auth: another user's durable run record and a random id are the same not-found` covers this with a mocked engine.

**Review-run reads.** `GetOwnedReviewRunAsync`, `FindOwnedReviewRunsByRouteCodeAsync` and `FindOwnedReviewRunsInConversationAsync` are not on this branch or on master (checked `origin/master` 2026-12-10). They exist only on `work/specialist-legal-agents-contracts-r2`, where they filter by `callerOid` in their own queries. Nothing here touches them: `ReadTriggeredByOidAsync` and `IsSameOid` keep their signatures, and `DecideReadAsync` is private. contracts-r2 must not route them through it.

**uac-r2 (#4013).** No role grant. End users still hold no privilege on `sprk_playbookrun`; the rule lives only in the BFF's app-only read. #4013 merged 2026-12-09T22:39Z.

### Placement Justification (`.claude/constraints/bff-extensions.md`)

- **Existing:** `PlaybookRunRecordStore` (the one reader and writer of the run row), `IAiAuthorizationService`, Spaarke.Core `AuthorizationService`, the `SystemAdmin` policy, `RunInputContext`.
- **Extension:**
  - the store's three reads gain the read decision, a scope (`PlaybookRunReadScope`, plus Full-scope three-argument overloads) and two optional constructor parameters (`IHttpContextAccessor`, `ILogger`);
  - the runner gains three read modes;
  - one internal `ReadGrant` is added to `PlaybookRunStatus`, and one init property to `StoredCodedRun`.
- **Not added:** no new endpoint, DI registration, interface, package, options class, Dataverse column or role grant.
- **Cost of doing nothing:** System run rows (030) are readable by nobody, so a user cannot see why their document's profile failed.

### Publish size (`.claude/constraints/azure-deployment.md`, NFR-01)

No new package, asset or reference; code only. Measured the same way as task 030, on the final code (both commits).

| | |
|---|---|
| Command | `dotnet publish -c Release src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj -o pub -p:NuGetAudit=false`, from two fresh trees in the session scratchpad. **Before**: `git archive` of `70ca87fc77` `src/server` plus `Directory.Build.props`, `global.json`, `config/secure-record-owner-role.json`. **After**: the same tree with this task's 5 `src` files overlaid. Both removed after measuring. |
| RID and mode | Framework-dependent (no `runtimes/` folder). |
| Configuration | Release. |
| Compression | PowerShell `Compress-Archive -CompressionLevel Optimal` over `pub/*`, same tool both sides. |
| PDBs | Included (4 `.pdb` files). |

| Side | Files | Compressed | `Sprk.Bff.Api.dll` |
|---|---|---|---|
| Before (`70ca87fc77`) | 185 | 42.266 MB (44,318,152 bytes) | 31,951,872 bytes |
| After | 185 | 42.271 MB (44,323,982 bytes) | 31,962,624 bytes |
| Delta | 0 | **+0.006 MB (+5,830 bytes)** | +10,752 bytes |

That is 42.27 MB against the 60 MB ceiling, so it passes, and the delta is far below the +5 MB escalation. The before figure is higher than 030's 42.234 MB because 030 and 061 are now in the base. The first commit alone measured +4,768 bytes.

## Tests

`tests/integration/auth/Ai/PlaybookRunReadAccessTests.cs`: **28 cases, all pass** (26 at the PR, plus the 2 cases of uac-r2's throwing-check test).

**What is real:**
- the store, the engine's REST reads, `DetachedPlaybookRunner` and the two MCP tools' `RunAsync`;
- the app's own `AddAuthorizationModule` (so the `SystemAdmin` policy is the deployed one);
- `AiAuthorizationService` with the external narrowing for an internal caller;
- `AuthorizationService` with `OperationAccessRule`.

**What is substituted:** the app-only Dataverse seam, `IAccessDataSource`, `IDataverseUserClient`, the clock, and the engine's node collaborators.

| Acceptance criterion | Test |
|---|---|
| Admin reads any run, including another user's Person run | `Admin_ReadsEveryRun` (SystemAdmin and Admin roles; REST status, detail and MCP); `AdminScope_IsNotAnAdministrator` (negative) |
| Starter reads their run; answer unchanged | `Starter_RestAnswer_IsUnchanged` (status and detail JSON equal to a pre-031 store's; same Dataverse query sequence; no access call); `Starter_McpAnswers_AreUnchanged` (status tool, which is the widget's progress, and results tool: serialized answers equal to the pre-031 world's) |
| Document or matter reader reads a System run's status and failure reason | `DocumentReader_ReadsASystemRun` (Schedule, AppOnly, System, Intake; v0 and v1 input context; REST status with `errorMessage` null, MCP status, `failureCategory`); `MatterReader_ReadsASystemRun` (asserts the check ran with the caller's own token); `CodedSystemRun_UsesTheSameDecision` |
| **Document or matter reader: status only** (coordinator) | `DocumentReader_ReadsASystemRun` (REST detail null; MCP results not-found); `SubjectReader_DetailAndResults_AreTheUnknownRunAnswer` (document, matter and coded runs: the status tool answers; the results tool's serialized answer equals an unknown id's; REST status answers; REST detail null); `SubjectReader_Status_LeavesOutTheErrorMessageOnly` (the field list above) |
| Negative: no access means the unknown-run answer for a System run | `Stranger_GetsTheUnknownRunAnswer_ForASystemRun` (REST null for status and detail; both MCP tools' serialized answers equal to an unknown id's; no node query) |
| Negative: a non-admin non-starter is refused on a Person run even with document access | `DocumentReader_CannotReadAPersonRun` (REST and both tools; no access call made); `OnlyARunNoPersonStarted_GetsTheDocumentBranch` (System source but with a starter, and a legacy row with no source) |
| Seeding proof | See below |
| Each MCP surface: starter unchanged, denied gets unknown, document reader gets status | status tool and widget progress, plus the results tool, in the starter, stranger and reader tests above |
| REST and MCP give the same answer per caller | `RestAndMcp_AnswerTheSameCallerTheSameWay` (starter, admin, reader, stranger, across 3 runs, status reads) |
| Review-run reads cannot be resolved by an admin or document reader | Not applicable: those reads are not on master (see Design) |

Seeding proofs:
- **In-test:** `SeedingProof_TheDenialDependsOnTheDocumentCheck` forces the document check to allow.
- **By hand on the production code, first commit:** `CanOpenDocumentAsync` forced to `return true` turned 2 tests red (`Stranger_...` and the seeding proof's restored half). The Person-run denial held while forced. Restored, all tests pass.
- **By hand on the production code, second commit:** the scope gate in `DecideReadAsync` (`scope != PlaybookRunReadScope.Status ||`) forced off, so the document branch also answered Full reads. That turned 5 tests red: the 4 cases of `DocumentReader_ReadsASystemRun` and `SubjectReader_DetailAndResults_AreTheUnknownRunAnswer`. Restored, all 26 pass.

Beyond the stated contract (one-line justifications):
- `Cancel_StaysStarterOnly`: the read is wider now, and cancel shares the runner's read path, so this pins that FR-15 is read-only.
- `OneAccessCheckPerRead`: mcp-r2's budget condition (8 documents, exactly 1 access question, about the first document).
- `AHungAccessCheck_IsARefusal`: mcp-r2's budget condition; a hung check must refuse within the 5 s store bound, not fault (a fault would be an existence oracle).
- `SubjectOf_PicksOneRecord`: pins the subject choice (v0 and v1, regarding fallback, analysis excluded).
- `OnBehalfOfSeam_AddsNoColumn`: pins the 062 seam, so "no column" cannot drift silently.

Test runs (second commit, final code):

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false` | Build succeeded, 0 errors |
| `PlaybookRunReadAccessTests` | **26 passed**, 0 failed |
| Affected BFF tests (`Sprk.Bff.Api.Tests`, filter `PlaybookRun`, `RunPlaybookTool`, `GetPlaybookRunTool`, `Issue3178`, `Issue3615`, `RouteAuthorization`, `DetachedPlaybook`, `DetachedBinding`, `PlaybookOrchestration`, `MatterSummary`) | **838 passed**, 1 skipped (`PlaybookRunWidgetResourceTests.ResourcesRead_WhenTheWidgetIsBuilt...`: the widget is not built in this tree; pre-existing), 0 failed |
| Wider sweep (`AppOnlyAnalysis`, `AnalysisServicesModule`, `DependencyInjection`, `ServiceRegistration`, `Startup`, `McpAuth`, `Mcp.Playbooks`, `InsightsOrchestrator`, `PlaybookScheduler`, `RunArgument`, `RunInputContext`) | **440 passed**, 1 skipped (same), 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | **3319 passed**, 0 failed (6 m 32 s, on the final code, with the ledger citations at `PlaybookRunRecordStore.cs:604`, `DetachedPlaybookRunner.cs:851` and `:935`, and `PlaybookOrchestrationService.cs:694`) |
| `RouteAuthorizationGuardTests.Mcp*.cs` | **Unchanged** (no diff) |

## Deviations

1. **Files beyond the POML's two code outputs.**
   - `DetachedPlaybookRunner.cs`: the MCP read path, three read modes, cancel starter-only, results starter-and-admins.
   - `IPlaybookOrchestrationService.cs`: an internal `PlaybookRunStatus.ReadGrant`, `[JsonIgnore]`.
   - `IPlaybookRunAi.cs`: doc comments only.
   - `PlaybookRunEveryKindTests.cs`: four calls now pass a principal.
   - `RouteAuthorizationGuardTests.Ledger.cs`: the reason text of the four `/api/ai/playbooks/runs/{runId}` waivers, plus a comment.
     - Status and stream are widened at Status scope; detail stays starter and SystemAdmin; cancel stays the starter's.
     - The basis stays `CallerScopedOnly` (the guard pins it at `RouteAuthorizationGuardTests.cs:6960`), so no guard rule changed. **Superseded by uac-r2's F4:** the three read routes are now `HandlerDecision`s (see "Fixed after the review").
     - uac-r2 should review the text.
     - The `PlaybookOrchestrationService.cs:63` citation for `_activeRuns` predates this task and is off by one (the field is at :64). Left as found.
2. **Signature change.** `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync` take `ClaimsPrincipal caller` instead of `string callerOid` (mcp-r2's condition: pass the principal). `GetOwnedRunAsync` and `GetOwnedCodedRunAsync` also have a four-argument overload with a `PlaybookRunReadScope`.
   - Merge note: contracts-r2's `EngineNodeRunStoreTests` (on its branch) calls `GetOwnedRunAsync(runId, oid.ToString("D"), ...)` in 7 places. Whichever merges second must pass a principal there, e.g. `new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", oid)], "Test"))`.
   - The store's own conflict with contracts-r2 grows beyond 061's one line: both edit the three read methods.
3. **One subject per read.** A System run is decided on its first document, or, with no document, on its regarding record. A run with both a document and a matter is decided on the document only, so a reader of the matter alone is refused. No writer produces such a System row today:
   - app-only analysis writes the document as both its document and its regarding record;
   - Insights runs carry the matter parameter.
4. **Scheduled per-user runs** (`PlaybookSchedulerJob`) carry no document and no matter (`DocumentIds` is empty and the parameters are the target user and windows). Only administrators read them, until task 062 records the target user as "on behalf of". This is a consequence of FR-15's wording, not a choice here.
5. **Resolved (second commit).** The first commit gave document readers the detail and results too. The coordinator returned this to the spec: status only, with the fields above.
6. **A live run in this process**, read by a non-starter, now falls through to the durable record instead of returning `null` at once, so an administrator reads it whichever instance holds it. A denied caller still gets `null`; the starter's path is unchanged.
7. **The 3 s check budget** is a judgement call, inside the 5 s REST store bound and the 30 s MCP tool budget. Every read makes at most one access check.
   - The runner's results read goes through the engine's status read, which is at Status scope. So a document reader's results call still runs its one access check before the runner refuses it.
   - I did not add a Full-scope engine read to avoid that check: it would mean a second copy of the #3178 staleness rule.
8. **The two MCP ledger reasons are out of date.** In `RouteAuthorizationGuardTests.Mcp.Playbooks.cs`, the reasons still say "returns a run only to the caller whose oid started it":
   - for `GetPlaybookRunResultsTool` that is now true apart from administrators;
   - for `GetPlaybookRunTool` it misses administrators and status-level document readers.

   The file was not changed, per the instruction. No test needs the change. mcp-r2 should update the text (see below). **Update 2026-12-10:** with mcp-r2's go, the `GetPlaybookRunTool` reason now names all the subject readers (see "Fixed after the review").

## Not verified

- Nothing ran against dev Dataverse. The admin policy, `RetrievePrincipalAccess` for documents and matters, and the OBO exchange are exercised only through their test seams.
- uac-r2's #4013 dev apply `-Verify` was not checked by me (#4013 is merged).
- Timing: a refused non-starter on an existing System run costs one access check more than an unknown id. This is the same class as the existing starter lookup, which only runs for an existing row, and is not equalised.
- A slow Dataverse can still make the 5 s REST store bound fire (500), as for any stored-run read.
- The whole `Sprk.Bff.Api.Tests` project was not run, only the filters above.

## Known limits (uac-r2 review, 2026-12-10)

uac-r2's access review of PR #4086 found the decision logic clean. It asked for F4 and F1 (fixed, below) and recorded these limits. None is fixed here.

- **K1: timing.** A refused non-starter's read of an existing run no person started costs one access check more than a read of an unknown id. The timing difference shows whether a run exists, but the caller must already hold the run's GUID.
- **K2: degraded Dataverse.** The outer 5 s bound on the REST store read can fire before the 3 s check budget answers "refused" (for example, a slow row read followed by a slow check). A not-found can then become a 500 on REST, or `GetFailed` on MCP.
- **K3: first document only.** The subject is the run's first document. A reader of that document sees the status of a run that also covered other documents, which they may not be able to open. They get the status and failure category only: no detail, no results, no error text.
- **K4: admins are not tenant-partitioned.** A `SystemAdmin` reads every run row in the environment. That is safe only while there is one customer per environment and the Admin role is assigned by the hosting tenant.

### Fixed after the review

- **F4 (ledger basis).** The three run read routes (`GET /api/ai/playbooks/runs/{runId}`, `/stream` and `/detail`) no longer claim `Permanent CallerScopedOnly`. An administrator, and for a run no person started a document or record reader, reads by a runId they choose, which that basis does not describe. `CallerScopedOnly` was not widened.
  - **Credit.** Each route is now a verified `HandlerDecision` in `RouteAuthorizationGuardTests.Ledger.cs`, and its waiver is deleted. The handler goes through one hop: `PlaybookOrchestrationService.GetRunStatusAsync` (status and stream) or `GetRunDetailAsync` (detail). The reasons cite `PlaybookRunRecordStore.DecideReadAsync` at `PlaybookRunRecordStore.cs:604`.
  - **One guard vocabulary addition.** `CallerContextSeams` gained `GetOwnedRunAsync` (file `Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs`, with a reason). The presence check expands a body only one level, and at most two hops are allowed. `DecideReadAsync` and the calls that hold the existing seams (`IAiAuthorizationService`, `AuthorizationService`) sit three levels below the handler, and the three-argument `GetOwnedRunAsync` overload never names `DecideReadAsync` itself. So no existing seam verified without a production change. The store read that always applies the decision is the narrowest seam that verifies; `GetOwnedRunAsync` is declared only in `PlaybookRunRecordStore`.
  - **Cancel** stays `Permanent CallerScopedOnly`: it is the starter's only.
  - **Guard pin** (`RouteAuthorizationGuardTests.cs`, the former `:6960` loop): each of the three routes is now `Credit.HandlerDecision` with no waiver and seam `GetOwnedRunAsync`; cancel stays `CallerScopedOnly`.
  - **MCP ledger text.** The `GetPlaybookRunTool` reason in `RouteAuthorizationGuardTests.Mcp.Playbooks.cs` now names "document, matter, project, work assignment and invoice readers of no-starter runs (status only)" (mcp-r2 gave its go). No other text changed.
- **F1 (environment-only role).** On DEV, "Spaarke Internal Contact User (Workforce)" (Global depth) still held Read on `sprk_playbookrun`, `sprk_playbooknoderun`, `sprk_aichatmessage` and `sprk_aichatsummary`. It is not in the solution, so `AppOnlyAiTableRoleGuardTests` cannot see it. `scripts/Remove-AppOnlyAiTableEndUserPrivileges.ps1` (#4013) now covers it by name:
  - four more entries on its closed list (twelve in all);
  - the same method as the two solution roles: every business-unit copy is read, only the root copy is edited, every copy is read back (DIVERGENT fails), and U3 names it;
  - `-Verify` fails if any of the twelve remains, through U3 and the copy read-back.

  An environment with no role of that name is noted and skipped. Nothing else changed for the other roles. The script has no tests. **Not yet applied:** the owner runs it on DEV.
- **Test.** `AThrowingAccessCheck_IsARefusal_AndDoesNotLeak` covers both seams.
  - **Document seam:** `IAiAuthorizationService.AuthorizeAsync` throws.
  - **Record seam:** the access data source under `AuthorizationService.GetCallerRecordAccessAsync` throws (that method has no catch).
  - **What it asserts:**
    - the reader, who holds Read on both subjects, gets the unknown-run answer: REST `null` (the 404, not the 500), and both MCP tools give answers byte-equal to an unknown id's;
    - no node query is made;
    - the exception's text appears in neither answer nor in the store's log;
    - the log carries the outcome code and the error type only.
  - **Seeding proof (by hand):** the store's catch in `CanOpenSubjectAsync` was narrowed to `TimeoutException` only. Both new cases turned red, and the other 26 stayed green. Restored, all 28 pass.

Review-fix test runs (2026-12-10, final code):

| Check | Result |
|---|---|
| `dotnet test tests/Spaarke.ArchTests --filter FullyQualifiedName~RouteAuthorizationGuard` | **117 passed**, 0 failed |
| `Sprk.Bff.Api.Tests`, filters `PlaybookRunReadAccess`, `PlaybookRun`, `GetPlaybookRun`, `DetachedPlaybook`, `PlaybookOrchestration`, `Issue3178` | **538 passed**, 1 skipped (`PlaybookRunWidgetResourceTests.ResourcesRead_WhenTheWidgetIsBuilt...`, pre-existing), 0 failed |
| `PlaybookRunReadAccessTests` | **28 passed** |
| `dotnet test tests/Spaarke.ArchTests` (full) | **3324 passed**, 0 failed (5 m 48 s) |
| `dotnet format whitespace --folder --verify-no-changes` on the 4 changed `.cs` files | no changes |
| Script parse (`[System.Management.Automation.Language.Parser]::ParseFile`) | 0 errors |
| Script run | **Not run** (no Dataverse or Azure call from this session) |

## For mcp-r2 (before the PR)

Their read methods changed:
- `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync` take `ClaimsPrincipal caller` in place of `string callerOid`.
- `GetOwnedRunAsync` and `GetOwnedCodedRunAsync` take an optional `PlaybookRunReadScope` (four-argument overload; the three-argument form is `Full`).
- At `Full` they return the row to the starter (unchanged) and to a `SystemAdmin`. `GetOwnedRunLinkAsync` is always `Full`.
- At `Status` they also return it, for a run no person started, to a caller with Read on its first document or its matter, project, work assignment or invoice. That is one access check per read, at most 3 s, and a fault refuses.
- `StoredCodedRun` gains `StartedByOid`.
- `PlaybookRunStatus` gains an internal `[JsonIgnore] ReadGrant`.

What they will see on their side:
- `ReadAsCallerAsync` (`spaarke_get_playbook_run` and the widget's progress) applies the Status rule.
- The replay reads in `RunPlaybookTool` and `GetMatterSummaryTool` use it too, but are starter-only by construction (keyed by the caller's oid; Person runs).
- `ReadResultsAsCallerAsync` (`spaarke_get_playbook_run_results`) is starter and administrators only.
- `CancelAsCallerAsync` stays starter-only.
- The starter's answers are byte-identical (tested). A denied caller gets the same #3178 not-found as an unknown id (tested).
- All their tests in the filters above pass unchanged, including `PlaybookRunToolsAuthTests`.

Asks:
1. Update the two out-of-date reasons in `RouteAuthorizationGuardTests.Mcp.Playbooks.cs`, or say I may.
2. Confirm they accept the signature change before the PR.
3. Send them the PR number when it opens.
