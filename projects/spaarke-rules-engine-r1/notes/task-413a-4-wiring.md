# Task 413a-4: the recalculation job, release handler and wiring

> spaarke-rules-engine-r1 task 413, sub-slice 413a-4 (FULL rigor). Branch `work/spaarke-rules-engine-r1-t413a4`, cut from the rules branch at 7e77716050. Binding design: `notes/task-413-design-escalation.md` (413a decisions 4-6, D6, the uac-r2 known limits K1-K4), `notes/task-413a-3-compute-apply-rollback.md` (sections 12-14), `notes/task-413a-2b-change-set-owner.md`.

## 1. What was built

- **`rules.recalculate`** (`Services/Rules/Recalculation/RecalculationJobHandler.cs`, ADR-004):
  - The payload is ids only: `{ ruleSetId }`. Any other member (for example a `runId` or a `rollbackRunId`) is refused, because `UnmappedMemberHandling.Disallow` poisons the job.
  - The run id is derived on the server from the rule set (`RunIdFor`, a name-based Guid). The idempotency key is `rules-recalc-{runId:N}`, so a re-import, a retry and a duplicate delivery all reach the same `sprk_rulesimulation` row.
  - A run whose change set is already stored does nothing: it reads nothing more and evaluates nothing.
  - A release that is no longer the applied one ends the run with nothing written. No applied release means the job is retried.
  - **Affected Actions:** the distinct `sprk_sourceaction` of `sprk_event` rows that meet all of these: `sprk_source` is Engine (5), `createdby` is this app, `sprk_releaseid` is not the applied release, and the source Action is not null. The query is distinct and ordered. More than 5,000 Actions is refused with `rules.recalc.too_large` before any evaluation (413a decision 4).
  - Each Action goes through the evaluator seam. The resulting change set is computed (nothing on a Task is written) and stored with `requestedBy: null` (413a decision 5).
  - How the store's refusals are treated: `owner_unresolved` and `report_refused` are retried; `too_large`, `invalid` and `conflict` are poisoned.
- **The evaluator:** the shared `ActionPlanEvaluator` (uac-r2 2026-12-12 ruling (b), permanent for recalculation; 408 commit not covered). See section 3(a). `RecalculationEvaluator(actionId, releaseId, ct)` stays as the test seam; production (`Evaluator` null) resolves the evaluator in the job's scope and passes `FactCaller.ForBackgroundRun()`.
- **Compute:** `RecalculationService.ComputeAsync(runId, release, inputs, unevaluated, ct)` is a new overload; the old one delegates to it unchanged. An Action that could not be evaluated is K3-checked:
  - a secure one is counted only in `SecureWaiting`, which is never stored (the F4-1 rule);
  - any other is counted in `ErrorCount` under the new code `rules.recalc.action_unevaluated`.
  - Neither kind is listed.
- **Release handler:** `RecalculationReleaseHandler`, an `IReleaseImportedHandler`, enqueues the job with the rule set id only (413a decision 6). It is idempotent: a re-import enqueues the same run, which finds its change set stored.
- **DI:** `Infrastructure/DI/RulesModule.Recalculation.cs`.
  - `ChangeSetStore` is built by a factory over the registered `IRecordOwnershipResolver`, the app-only singleton from `MetadataServiceExtensions.AddRecordOwnershipResolver` (413a-2b).
  - `RecalculationService`, `RollbackService` (with `IGenericEntityService`), the job (`IJobHandler`) and the release handler are all registered scoped.
  - Everything is unconditional, concrete, and only in this file.
- **`notSelectedCount`** (413a-3 section 12): it is now in the `/2` report and the store round trip. `Problem()` refuses a negative count or one above `ErrorCount`. A `/2` report written before the field reads as 0. The count is never a row column.
- **Fold.** `EngineTaskRow` is the one owner:
  - `CreatingVersionOf(row, action)` and `CreatingVersionOf(intentKey, action, ruleKey, version, memberKey)`;
  - `IsCreateTaskRowOf` = type code + `CreatingVersionOf`.
  - `EngineTaskOrigin` delegates: `IsCreatedBy` → `IsAppCreated`, `MaxRuleVersion` and the creator column constants are aliases, and `IsCreateTaskIntentOf`, `IsCreateTaskRowOf` and `OwnVersionOf` → `CreatingVersionOf`.
  - Two named variants keep each caller's behaviour: `EngineTaskOrigin` still refuses an empty Action id, and still does not require the type code.
  - The closure and recalculation tests pass unchanged.
- **K4 guard:** `tests/Spaarke.ArchTests/RecalculationApplyUnreachableGuardTests.cs`. No BFF method references `RecalculationService.ApplyAsync` or `RollbackService.RollbackAsync`. Its failure message lists the preconditions (K1, K2, K4, the server-minted rollback id, HeldSecureWaiting containment, no item outcome list). Must-fire controls cover a direct call, a lambda, a method group and a rollback call; a name-only control must not fire.
- **No endpoint was added.** The POML names none. The approval and apply route is 413b's, rollback is 413b/413c's, and the read route is task 414's. The ledger is unchanged (168), and there are no 401/403 tests because there is no route.
- **The accept-held-change route stays unreachable.** `AddUpdateFieldOutcomeHandler` is still uncalled, and `AcceptHeldChangeUnreachableGuardTests` is green.

### Touched outside the area (each a one-line need)

- `tests/unit/.../Rules/Catalog/EventTypeCatalogImportTests.cs`: the wiring test asserted that the seam has exactly ONE handler. The seam runs every registered handler, so the test now asserts that the catalog sync is registered once, scoped.
- `tests/Spaarke.ArchTests/ExternalFileStoreRouteCensusTests.cs`: a census entry for `Infrastructure.DI.RulesModule`, because the `ChangeSetStore` factory names `StoredFileService`. The entry is registration only.

## 2. Placement and component justification (CLAUDE.md sections 10 and 11; `.claude/constraints/bff-extensions.md`)

**Placement: the BFF** (design 16.3). The job needs the Dataverse write path, the app identity, the ADR-004 job infrastructure and the Stored File service, and all of them live in the BFF. The pure logic stays in `Spaarke.Rules`. It is a queue consumer on the main queue (ADR-052), with no endpoint, package or scheduled work.

| Component | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `RecalculationJobHandler` | `rules.evaluate` (one Action, creates through the executor); `RecalculationService` (compute with no trigger) | The evaluate job is keyed on one Action and one right and writes Tasks; a release-wide compute that writes nothing is another unit of work | A new release leaves existing Tasks on the old dates with no change set (FR-04, decision 6) |
| `RecalculationReleaseHandler` | `EventTypeCatalogSync` (catalog only) | The seam exists for exactly this | No recalculation is ever computed after a release |
| `ComputeAsync` overload + `ActionUnevaluated` | `ComputeAsync(inputs)` | Extended in place (the old overload delegates) | An unevaluated Action would be silently dropped, or a secure one counted in the stored error count (F4-1) |
| `EngineTaskRow.CreatingVersionOf` | The two duplicate derivations | This is the fold itself (one owner) | Two copies drift |
| DI lines | None | Only `RulesModule.Recalculation.cs` | The services and the job are unreachable |
| `ActionPlanEvaluator` (+ `ActionEvaluationCodes`) | `EvaluateActionJobHandler` (evaluates for a right a job names, records, executes); `InteractiveRulesService` (right from the request; its seam answers Unavailable) | Neither derives the right from the server's own record, and both are tied to their recording and execution; the coordinator asked for ONE shared piece instead of a third copy | Recalculation evaluates no Action: every change set is all errors (FR-04) |
| `RunRecorder.FindRunsOfActionAsync` (+ `FoundRun`, `MaxRunsOfAction`, `PayloadPrefixOf`) | `RunRecorder.ReadAsync` (one run by id) | Extended in place: it shares `ReadAsync`'s row parsing (`StoredOf`) and integrity check | The Action's runs cannot be found without already knowing the right, so a re-pointed link would read as "no run" and two runs naming different rights could not be seen |

## 3. Stopped on: owner or uac-r2 decisions and live steps (not improvised)

a. **The Action→right source: RESOLVED by uac-r2 2026-12-12 ruling (b), permanent for recalculation; 408 commit not covered.** (Was: no server-side link, so `NoEvaluator` in production.) Built as the shared `Services/Rules/Evaluation/ActionPlanEvaluator.cs`:
   - **Trusted right:** only the right on the Action's own intact evaluate run: pass `evaluate`, created and last modified by the app alone, not marked tampered, identity the Action's (`RunRecorder.IsTrustedRunOf`, plus row id = run id). The `sprk_regardingipright` column alone is never trusted.
   - **Mismatch** (`rules.recalc.right_link_mismatch`): the trusted run's right is not the current link (changed or cleared), or the Action's intact evaluate runs name different rights. No write; recalculation never starts an evaluate run, so the Action is evaluated again only through the background path.
   - **Fail closed** (`rules.recalc.right_run_untrusted`): ANY run row of the Action that is not the app's alone (person-created or person-modified, unreadable, naming another Action, marked tampered, or more than 50 rows) makes the Action unevaluated, even beside an intact run, because a run a person changed may have held the real right. No evaluate run: `rules.recalc.right_no_run`. Runs of another pass (the interactive commit's `interactive`, whose right came from a request; a docket build's) are not read for the right.
   - **Final codes, stored as counts** (`ActionEvaluationCodes.Final`): `right_link_mismatch`, `right_no_run`, `right_run_untrusted`, `type_mismatch` (the Action's type code, trimmed and ordinal, is not the one the trusted run recorded; F1-2), `action_not_found`, `action_incomplete`, `facts_unavailable` (no snapshot, or a fact contract version this build cannot read), and `evaluation_fault` (only the evaluator itself throwing on these inputs). Each counts in `action_unevaluated` (a secure Action only as waiting). The job logs the counts per code with no Action id; the evaluator logs no Action id either.
   - **Passing, never stored (uac-r2 pass 1 F1-1):** the job loads the settings version and the release index ONCE, before any Action. Settings that cannot be read (`settings_unavailable`), a release that cannot be loaded (`release_unavailable`) or a loaded release other than the job's (`release_changed`) end the delivery as `Failure`, and nothing is stored. Any read that throws while an Action is evaluated (Dataverse, the run search, the facts, the file store) propagates to `ProcessAsync`, which returns `Failure` `rules.recalc.fault`, and nothing is stored. A non-final code from the seam is also a `Failure`. Deviation from the pass-1 list: `release_changed` is passing here, not stored. With the release loaded once it can only arise at load, where a retry re-runs step 2, and either the later release's own job covers it or a stale cache clears; storing it would make a stale set permanent.
   - **Fact resolver not configured (F1-3):** the job resolves `IFactResolver` itself (as `EvaluateActionJobHandler` does); one that cannot be built in this environment is `Poisoned("rules.facts.not_configured")`. The evaluator no longer takes the resolver in its constructor, so it resolves from the real `AddRulesModule()` container in any environment, and 408/409 adopters of `TrustedRightAsync`/`CheckRightAsync` need no resolver.
   - **Evaluation:** as the evaluate job does it (type code and base date app-only, facts of the trusted right and family, every rule of the release loaded once), as of the trusted run's own recorded as-of, so the diff isolates the release change from the passage of time. The caller passes the fact resolver and the fact caller; only the job builds `ForBackgroundRun()` (`RulesBackgroundFactCallerTests` stays green).
   - **Finding the runs:** the run row has no Action lookup, so `RunRecorder.FindRunsOfActionAsync` searches `sprk_payload` with BeginsWith `{"actionEventId":"<id>"` (the payload's first member; no leading wildcard) and job type RulesEvaluation, at most 51 rows. A Task's `sprk_runid` is NOT used: a close, a held-change accept or a recalculation apply overwrites it with its own run id.
   - **Shared, not wired elsewhere:** `CheckRightAsync(actionId, requestedRightId, ct)` has the `ActionRightSource` shape (Matches / Mismatch / Unavailable) for 408 and 409a/409b. 408's production source stays `NoActionRightSource` and the 409a/409b seams are unchanged. `EvaluateActionJobHandler` and `InteractiveRulesService` keep their own evaluation lines (not touched here); moving them onto the shared evaluator is a follow-up for the coordinator to schedule.
   - **Ruling 2026-12-12 on the three points (uac-r2 pass 1):**
     - **Index column:** NOT required for access; REQUIRED for scale before 413b turns on apply or the job meets a production-sized `sprk_processingjob`. A known limit for now. Before any DEV deploy of the recalc job, run the live DEV query-cost check (owner's go; it confirms that BeginsWith is accepted on the memo column and shows its cost). The indexed Action-key column goes to the owner as a schema decision ahead of 413b.
     - **As-of:** keep the trusted run's as-of. Note for 413b: flag a Changed item whose new date is already past.
     - **Moving the copies** (`EvaluateActionJobHandler`, `InteractiveRulesService`) onto the evaluator: a follow-up with a scoped check.
   - **Known limits:**
     - **K1, a hidden run:** a person who rewrites a genuine run's payload hides that run from the search (the row is no longer intact, but it is not found either). Person write on `sprk_processingjob` is removed by PROCESSINGJOB-4025, carried in 1.3.9.0, and the limit closes per environment when 1.3.9.0 is imported. Every outcome fails closed until then.
     - **K3:** the `MaxRunsOfAction` remark (`RunRecorder.cs:161-165`) assumes one run per pass per right. Many legitimate passes on one Action (docket builds) could pass 50 rows and fail the Action closed as `right_run_untrusted`.
     - **K4:** `CheckRightAsync` reads app-only, so a 408/409 adopter must check the caller's read on the Action first.
     - **K6:** the synthetic-facts marker (the evaluate job's `RunDiagnostics.SyntheticFacts`) is dropped from a recalculation plan. DEV only.
     - **K7:** today recalculation covers only completion Actions. Docket-built and interactive Actions have no `evaluate`-pass run, so they come back `right_no_run`.
     - **Scale (see the index-column ruling):** `sprk_payload` is a large text column, so the search is not indexed. The worst case is one search per affected Action (at most 5,000) per release import.
b. **K2 run state has no storage.** `sprk_rulesimulation.sprk_status` has Queued, Running, Completed, Failed and Cancelled, with no Applied or RolledBack. Refusing a re-apply after rollback needs either a schema change (a live SpaarkeMaster change) or a storage decision, for example derived-id outcome files or rows under the run.
   - **Decision needed:** owner and uac-r2.
   - **Not built:** apply and rollback therefore have NO caller. The K4 guard pins that until 413b.
c. **Apply and rollback wiring belong with 413b.** K4 requires 413b approval and four-eyes for callers, and 413b needs 410 and 418. So these were not built:
   - the server-minted rollback id;
   - the restricted-team outcome file for HeldSecureWaiting ids;
   - the non-secure `OpenHeldChangeIds` in a response.
   They are written into the guard's preconditions instead. Their seeding proofs are replaced by S2 (no run id can come in through the payload) and S3 (the guard catches a caller that passes a request-supplied rollback id).
d. **`sprk_createdbyperson`** on person-started change sets (413a-2 open question 2): there is no person-started path in this slice, so it is not written.
e. **Live preconditions (owner's go, not run here):**
   - before any BFF with this wiring deploys to DEV, run `Set-CustomerOwnerTeams -Apply` then `-Verify`;
   - K5: confirm DEV has no change-set rows or files;
   - SpaarkeMaster 1.3.9.0 is published and imported before master.
f. **data-onboarding 040 / task 415.** Only Actions with engine rows are selected, so imported Actions with no engine Tasks are never recomputed. Nothing is fed to `rules.evaluate`.

## 4. Gates

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Unit filter `Rules\|RecordCreation\|Undo\|ChangeSet\|Closure` (includes `Tests.Auth.Rules`) | 4,696 passed and 1 failed before the catalog wiring-test fix; that test then passed; the new tests pass 23/23 |
| Rules auth tests (`Tests.Auth.Rules`) + catalog | 151/151 |
| Full ArchTests (at b0ce96b226, no edits while running) | 3,442/3,442 |
| `dotnet format whitespace --verify-no-changes` on the changed .cs files | exit 0 |
| `dotnet list package --vulnerable` | no vulnerable packages |
| Publish size (Release, zipped `Compress-Archive -CompressionLevel Optimal`; base 7e77716050 vs head b0ce96b226, both from `git archive` into a scratch folder, not a worktree) | 45,476,659 → 45,484,537 bytes (+7,878 B, about 0.01 MB); under 55 MB; no package change |

**Ruling (b) follow-up (head c0fcc1bbab, base 6e891f5232):**

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Unit filter `Rules\|RecordCreation\|Undo\|ChangeSet\|Closure` | 4,710/4,710 passed (includes the 11 new `ActionPlanEvaluatorTests` and 3 new or changed job tests) |
| Full ArchTests (no edits while running; includes `RulesBackgroundFactCallerTests`, `AcceptHeldChangeUnreachableGuardTests`, `RecalculationApplyUnreachableGuardTests`) | 3,442/3,442 |
| `dotnet format whitespace --verify-no-changes` on the six changed .cs files | exit 0 |
| Publish size (same method; base 6e891f5232 vs head c0fcc1bbab) | 45,478,566 → 45,488,662 bytes (+10,096 B, about 0.01 MB); under 55 MB; no package change; scratch folders deleted |

**uac-r2 pass 1 fixes (b434084a3f, then adbfb183c8; base f1cd401fa7):**

| Gate | Result |
|---|---|
| Builds and format at adbfb183c8 after the 08:52 restart | Void: produced on the unstable machine (EXPO on); superseded by the 2026-12-12 evening re-run below |
| Unit filter `Rules\|RecordCreation\|Undo\|ChangeSet\|Closure` at b434084a3f (before the shutdown) | 4,721/4,721 passed |
| Full ArchTests at b434084a3f (before the shutdown; no edits while running) | 3,441/3,442: one failure, ADR-038 B3 ("no DI-registration assertions"), on the new real-container test's `GetRequiredService<ActionPlanEvaluator>().Should().NotBeNull()`. Fixed in adbfb183c8: the test now runs the container-built evaluator (empty run search, asserts `right_no_run` and one run query) and still asserts the fact resolver throws in Production |
| Recalculation tests at adbfb183c8 (before the shutdown) | 209/209 passed |
| Full ArchTests and unit filter at adbfb183c8 (after the 08:52 unclean shutdown) | **NOT COMPLETED: machine fault.** Every run since the restart dies in the CLR, not in a test: four ArchTests runs aborted with "Test host process crashed: AccessViolationException" or "Internal CLR error (0x80131506)" at a different test each time (`DetachedHttpContextGuardTests`, `SubmissionMarkerWriterGuardTests`, `ADR013_AiBoundaryTests`), after 3,249, 1,100, 2,789 and 752 passes with 0 failures (one run with `DOTNET_TieredCompilation=0`). The unit-filter build then crashed inside Roslyn (`AccessViolationException` in `CSharpSyntaxNode.ComputeSyntaxTree`). Checked: the .NET 10.0.1/10.0.16 runtime DLLs all have valid signatures; the ArchTests bin assemblies are valid or unsigned, and the one "UnknownError" (`Microsoft.Azure.StackExchangeRedis.dll`, untrusted root) matches the NuGet cache hash; no WHEA events; 26 GB RAM free. Cause found later: unstable memory (the EXPO overclock, now off). All results from 08:52 until EXPO was off are void (uac-r2 ruling) |
| **Re-run 2026-12-12 evening, EXPO off, at 846be8144d** | Bff build 0 warnings, 0 errors. Full ArchTests 3,442/3,442. Full unit project 64,442 passed, 22 failed, 47 skipped: 21 were host-boot/contract timeouts (3–5 min) while other sessions' test hosts loaded the machine, and their 14 classes re-ran alone 203/203; the other is `AccessTableAppOnlyWriterTests` (ontology must-not-fire on `sprk_policyversion.sprk_policy`), broken on the rules branch by task 418 and fixed there in 717acd1106, so it passes once 413a-4 merges |
| Publish size (same method; base f1cd401fa7 vs head b434084a3f; adbfb183c8 changes only a test file) | 45,488,668 → 45,489,720 bytes (+1,052 B); under 55 MB; no package change; scratch folder deleted |

The publish baseline is the branch point, not a fresh master build, because the brief keeps work to this worktree. The task's own delta is unaffected, and the total size is measured.

## 5. Seeding proofs (each mutation restored with `git checkout`)

| # | Mutation (BFF source) | Test that must fail | Result |
|---|---|---|---|
| S1 | An unevaluated secure Action counted in errors (secure check bypassed) | `AnUnevaluatedSecureAction_IsNeverInTheStoredCounts` (secure-id containment, compute path) | FAILED 1/1, restored |
| S2 | Job payload `UnmappedMemberHandling.Skip` (a `runId` or `rollbackRunId` could ride in) | `APayloadThatIsNotExactlyARuleSet_IsPoisoned` | FAILED 2/4 (the two run-id cases), restored |
| S3 | A BFF method calling `RollbackAsync` with a request-supplied run id | ArchTest `NothingInTheBff_AppliesOrRollsBack` (server-minted rollback id / K4) | FAILED 1/1, restored |
| S4 | `LoadAsync` drops `NotSelectedCount` | `TheNotSelectedCount_RoundTrips` | FAILED 1/1, restored |
| S5 | `EngineTaskOrigin.OwnVersionOf` loses the empty-Action refusal | `TheKeptVariants_StillDiffer` | FAILED 1/1, restored |
| S6 | Affected-Action query drops `createdby = app` | `TheAffectedActionsQuery_IsEngineRowsOfThisApp_UnderAnotherRelease` | FAILED 1/1, restored |
| S7 | `ChangeSetStore` registered by type instead of by factory over the registered resolver | `TheRegistrations_UseTheRegisteredSingletonResolver` | FAILED 1/1, restored |
| S8 | Ruling (b), the `IsTrustedRunOf` check: `ActionPlanEvaluator` drops the integrity checks (`!stored.IsIntact \|\| stored.IsMarkedTampered` and `!RunRecorder.IsTrustedRunOf(...)`) | `APersonModifiedRun_IsNotTrusted` | FAILED 1/1, restored (at c0fcc1bbab) |
| S9 | Ruling (b), the mismatch check: the link comparison (`link is not { } linked \|\| linked != run.RightId`) removed | `APatchedLinkWithAnIntactRun_IsAMismatch` | FAILED 1/1, restored (at c0fcc1bbab) |
| S10 | uac-r2 pass 1 F1-1: the job loop stores a passing code again (the `ActionEvaluationCodes.Final` check dropped: `if (evaluation.Code is not { } reason)`) | `APassingCodeFromTheEvaluator_IsAFailure` | FAILED 1/1, restored (at b434084a3f) |
| S11 | uac-r2 pass 1 F1-2: the type comparison removed (`!string.Equals(typeCode, trusted.TypeCode?.Trim(), StringComparison.Ordinal)` replaced with `typeCode is null`) | `ATypeCodeChangedAfterTheRun_IsATypeMismatch` | FAILED 1/1, restored (at b434084a3f) |

After each run, `git status` showed only this notes file, and every mutated file was back at its commit (b0ce96b226 for S1-S7, c0fcc1bbab for S8-S9, b434084a3f for S10-S11).
