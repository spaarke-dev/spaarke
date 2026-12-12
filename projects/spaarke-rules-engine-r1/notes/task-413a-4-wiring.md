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
- **The evaluator seam:** `RecalculationEvaluator`, which is `NoEvaluator` in production. See section 3(a).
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

## 3. Stopped on: owner or uac-r2 decisions and live steps (not improvised)

a. **No server-side Action→right link, so the job cannot evaluate any Action in production.** Re-evaluation needs the right (`FactRequest.RightId`), and the `sprk_event` Action has no link to it (task 408 F1; IP 050 `sprk_regardingipright`, option 1, with 408b's lock). Following the 408/409a precedent (option B, fail closed), the evaluator seam is `NoEvaluator`: every affected Action is counted `action_unevaluated`.
   - **Recommendation:** for recalculation, 408's **option C** fits. Trust the right of the Action's own intact `rules.evaluate` run (`RunRecorder.IsTrustedRunOf`). Every Action recalculation touches already has one, because its Tasks came from it, so option C's weakness for interactive (a fresh Action has no run yet) does not apply. Then extract one shared evaluator from `EvaluateActionJobHandler` and `InteractiveRulesService` rather than writing a third copy (F2).
   - **Decision needed:** owner and uac-r2 choose option C now, or wait for option 1.
   - **Consequence until then:** once this wiring deploys, every release import stores one change set made only of errors.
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

After the run, `git status` showed only this notes file, and every mutated file was back at b0ce96b226.
