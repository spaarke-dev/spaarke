# Task 037b slice b2c: completing a family wizard run by someone other than its starter (2026-12-13)

Rigor FULL. Branch `ip-r1/task-037b2c` (worktree `C:\wt\ip037`), cut from `work/spaarke-ip-module-r1` at `7abc9c8caa`. Slice b2c only: b3 (the run's completion job: links, Decision Record, rules trigger) and b4 (the creating Action) come later; `RunCompletionJobSeam` stays. Nothing deployed, no Dataverse writes, no schema change, no new route, contract field, DI registration or package.

## What b2c adds

Person B replays person A's run token on the existing commit route (`POST /api/ip/family-wizard/commit`, `IpFamilyWizardService.CommitAsync`). Completion is not a second path: it is the commit, with the b2b "another person's run" refusal replaced by a completion-only branch.

| Step | Where | What |
|---|---|---|
| Gate first | `IpWizardRunBinding.BindAsync` (unchanged, b2a) | B passes the full caller gate fresh, as B, BEFORE the token is unprotected: Write on the family, Read + AppendTo on the basis right, Create privileges, AppendTo on the matter, B an enabled internal person, B not walled, every approver re-checked now. A gate failure is the gate's answer even with a valid token. |
| Binding | `BindAsync` -> `IpWizardRunWriter.StartAsync` (unchanged) | The token binds to A's existing row only when family, basis right, action and the inputs hash re-derived from B's own re-composition equal the token's and the row's. Drift, tamper, expiry: the one generic refusal, nothing written. |
| Completion only | `CommitAsync` (`completion` = existing row whose requester is not the gate's caller) | Started or Completing (a stalled run): the members still missing are created, idempotent per run key (the alternate key on `sprk_filingbatchid` + `sprk_wizardmemberkey`; no check-then-create). Completed: nothing written, every member `already-created`, filtered for B. Failed, Unknown: the one generic refusal (`run_not_completable` in the server log only); a Failed run is re-driven by its starter (unchanged) or, later, an admin (b3). |
| Members B cannot read | `CommitAsync.SettleUnreadableAsync` + `RunRightsAsApplicationAsync` (private) | B's re-composition is read as B, so a member A created that B cannot read looks still to be created. On a completion only, one application read of THIS run's rights in this family (`sprk_filingbatchid` = run id) settles such a member when the right IS the member (parent, office, filing type: the F4 match); it is not created again. Any other right under the run key refuses the member (`ip_check_failed`, run Failed), as F4. The same settle runs after the creates for a member the run key refused that B's (successful) re-read does not show (a concurrent request created it). |
| B's answer | `CommitAsync.MemberOf(m, forTheRow: false)` | Rebuilt from B's reads only. A member B cannot read is `already-created` with `rightId` null and no `errorCode` (the contract already said "an already-created right only when the caller can read it"). No run-row content, no person ids. |
| The row's member list | `MemberOf(m, forTheRow: true)` | The run row's `sprk_members` and `sprk_createdcount` keep every right of the run (the unreadable ones included), so the b3 job links them. Never returned. |
| Who is recorded | `IpWizardRunWriter` (unchanged) | The requester (`sprk_createdbyperson`, the decider the b3 Decision Record names) stays A: progress writes never touch it. The completer (`sprk_completedbyid`) is the writer's to stamp, only at Completed and only when not the starter (b2a F4-a); the synchronous commit never reaches Completed, so b2c stamps nothing (see Open question 1). |

The starter's own commit and retries are unchanged: the unreadable-member settle runs only on a completion, so A's paths (new run, retry, re-drive of a Failed run, Completed) are byte for byte b2b.

## Access changes (for uac-r2)

1. **Another person's run is now completable** (was the generic refusal). Only Started, Completing and Completed rows; Failed and Unknown stay the generic refusal, identical to the gate refusal for an unreachable family (`IpWizardCallerGate.Refusal`, same status, title, detail and reasonCode).
2. **One new application read**, on a completion only: `sprk_ipright` filtered by family and `sprk_filingbatchid` = this run (`ReadReferenceAsync`: one page or fail closed). Columns: id, parent, office, filing type, member key. Used to settle members and to build the row's member list; never returned. A failed read settles nothing (B's create of such a member then meets the run key: a fault, run Failed, B refused afterwards, A re-drives).
3. **What B learns about rows B cannot read**: per requested member, `already-created` with no id (uac-r2 run-binding item 4: "the rest counted under generic codes, no ids or numbers"). Nothing else: no right id, no number, no requester, no row content. B already knows the members (B sent the same inputs; the hash binds them).
4. **Logs**: the new lines carry the run reference (`RunReference`), counts and the family id; never a right id B cannot read, a person id, the inputs or the token. Guard test below.
5. **No pin changes.** `IpWizardRunBindingGuardTests`: completion is `CommitAsync`, already the only `BindAsync`, `StartAsync`, `UpdateProgressAsync`, `SettleAfterConflictAsync` and member-create caller; no new caller of any pinned member. (The guard's doc anticipated "b2c's completion" as a second `BindAsync` caller; it is not one, so `AllowedBindCallers` stays { `CommitAsync` }.) `IpFamilyWizardDecisionCallSiteGuardTests`: unchanged (b2c writes no Decision Record).
6. Engine path unchanged (no line of the engine branch touched).

## Conditions 1-7 -> change -> tests

| # | Condition | Change | Tests (`IpFamilyWizardCommitTests`) |
|---|---|---|---|
| 1 | B passes the gate fresh BEFORE the token; binds for completion only; nothing in the token widens a check; gate failure = gate answer | No change to the gate or binding (b2a/b2b); `CommitAsync` completion branch (Started/Completing only creates the missing members) | `Completion_BFailingTheGate_WithAValidToken_GetsTheGateAnswer_NothingWritten` (no Write on family, no AppendTo on basis, no Read on basis, walled); `Completion_BCompletesAStalledRunOfA_CreatesOnlyTheMissingMember_AndAnswersOnlyWhatBReads` |
| 2 | B's output from B's reads; nothing about A; no app-read row returned | `MemberOf` (caller answer vs row list), `SettleUnreadableAsync`, `RunRightsAsApplicationAsync` | `Completion_BCompletesAStalledRunOfA_…`, `Completion_ATokenForACompletedRun_…_FilteredForB`, `Completion_NoRunRowContentOrStarterIdentity_ReachesBsAnswerOrTheLogs` |
| 3 | Decider stays A; completer stamped only at Completed, only when B differs, by the writer from its own re-read; stalled Completing retried by another person | Nothing in progress writes touches the requester; completer stamp stays the writer's (unchanged, b2a F4-a) | `Completion_BCompletesAStalledRunOfA_…` (requester A, no `sprk_completedbyid` at Completing), `Completion_BRetriesAStalledCompletingRun_WritesOnlyTheProgress_AndNeverTheRequester`; writer (unchanged, b2a F4-a): `IpWizardRunWriterTests.Progress_IsWrittenOnTheRowAsRead_AndACompletionStampsTheCompleterAndTheTime` (Completed + B stamps B), `AStalledCompletingRun_CanBeRetriedByAThirdPerson_AndNoCompleterIsStampedBeforeCompleted`, `TheStarterCompletingTheirOwnRun_StampsNoCompleter`, `AForgedRowSayingNotCompleted_CannotReopenACompletedRun` |
| 4 | Completed token: already-created (B-filtered), writes nothing; Failed and non-bindable: one generic refusal, no oracle | `run_not_completable` refusal; Completed path answers through `MemberOf` | `Completion_ATokenForACompletedRun_WritesNothing_AndAnswersAlreadyCreated_FilteredForB`, `Completion_BOnAFailedRun_IsTheGenericRefusal_NothingWritten_WhileItsStarterStillRedrivesIt`, `Commit_OfAnotherPersonsRun_IsTheGenericRefusal_AndNeverReturnsRunRowContent` (reason text updated: a Failed run), `Completion_BWithATamperedOrExpiredToken_IsTheGenericRefusal_NothingWritten` |
| 5 | Inputs hash re-derived from server state; drift refused, nothing written; members never from the client | Unchanged (b2a/b2b); B's request goes through the same re-composition | `Completion_BsInputsDrift_IsTheGenericRefusal_NothingWritten` (another office, an extra member, a fact, a target filing date) |
| 6 | Engine path unchanged | No change | existing `IpFamilyWizardCommitTests.EnginePath.cs`, `IpWizardRunBindingTests` engine cases (all pass) |
| 7 | No b3/b4; keep the seam | `RunCompletionJobSeam` untouched | - |

Must-not-fire: `Completion_TheStartersOwnRetryOfAStalledRun_CreatesTheMissingMember_AndStampsNoCompleter`; the existing `Commit_RetriedWithTheSameToken_AnswersAlreadyCreated_AndCreatesNoSecondMember`, `Commit_APartialFailure_LeavesTheRunFailedAndRedrivable_AndTheRetryCreatesOnlyTheMissingMember`, `Commit_OfACompletedRun_WritesNothing_AndAnswersAlreadyCreated` (all unchanged, all pass).

Also: `Completion_AMemberAConcurrentRequestCreated_ThatBCannotRead_IsAlreadyCreated_NotAFault` (the post-create settle).

### Harness changes (`IpFamilyWizardCommitTests.cs`)

The person the caller's token resolves to is a field (`_who`, default A); a wall set per person; a progress write that times out (`_failProgress`, a stalled run); a fake clock for the token (expiry); the application's right read filters on the text run-key columns and returns the member key; the service, binding, gate and run writer log to a capturing logger (the guard test reads it).

## Fail-without-the-fix proofs

Each mutation applied alone to the source, the test project rebuilt, `IpFamilyWizardCommitTests` + `IpWizardRunBinding*` run (123 tests), the source restored (script in the session scratchpad).

| Mutation | Failed (of 123) |
|---|---|
| M1 the b2b refusal restored for another person's run | 5: `Completion_BCompletesAStalledRunOfA_…`, `Completion_BRetriesAStalledCompletingRun_…`, `Completion_ATokenForACompletedRun_…`, `Completion_AMemberAConcurrentRequestCreated_…`, `Completion_NoRunRowContentOrStarterIdentity_…` |
| M2 the completer's status check dropped (B re-drives a Failed run) | 2: `Completion_BOnAFailedRun_…`, `Commit_OfAnotherPersonsRun_…` |
| M3 no settle before the creates | 3: `Completion_BCompletesAStalledRunOfA_…` (XB created again), `Completion_BRetriesAStalledCompletingRun_…`, `Completion_ATokenForACompletedRun_…` |
| M4 no settle after the creates | 1: `Completion_AMemberAConcurrentRequestCreated_…` |
| M5 B's answer built from the row list (ids of rows B cannot read) | 4: `Completion_BCompletesAStalledRunOfA_…`, `Completion_BRetriesAStalledCompletingRun_…`, `Completion_AMemberAConcurrentRequestCreated_…`, `Completion_NoRunRowContentOrStarterIdentity_…` |
| M6 the row's member list built from B's answer (unreadable rights lost for b3) | 4: the same four as M5 |
| M7 the completion logs the starter's id | 1: `Completion_NoRunRowContentOrStarterIdentity_…` |
| M9 the Completed answer not filtered (b2b `Report` only) | 1: `Completion_ATokenForACompletedRun_…` |
| M10 the gate's Write-on-family check dropped | 5, incl. `Completion_BFailingTheGate_…("no Write on the family")` |
| M11 the gate's Read + AppendTo on the basis right dropped | 7, incl. `Completion_BFailingTheGate_…` (no AppendTo, no Read) |
| M12 the gate's wall check dropped | 3, incl. `Completion_BFailingTheGate_…("walled from the family")` |
| M13 the token's expiry check (against `TimeProvider`) dropped | 2, incl. `Completion_BWithATamperedOrExpiredToken_…("expired")` |

M3 and M4 were re-run after the settle was restricted to completions (same results). Not observable alone (layered, accepted as in b2b): M8, the binding's `gate.Passed` check dropped (the gate also returns no caller id on a refusal, so `caller_unresolved` refuses; only three approver-code assertions in `IpWizardRunBindingTests` fail); a single inputs-drift layer (binding `inputs_drift`, row `Matches`, writer `Bind` each refuse; the binding layer alone is proven by the `IpWizardRunBindingTests` drift cases).

## Test counts

- New: 17 cases in `IpFamilyWizardCommitTests.Completion.cs` (7 facts, 10 theory cases). On the base code (`7abc9c8caa`), 5 fail: the four completions and the guard all meet the b2b refusal (the same 5 fail under M1). The other 12 pass there, because they pin refusals and starter paths that already held. After: 17 / 17 pass.
- `IpFamilyWizardCommitTests` + `IpWizardRun*`: 178 / 178 pass.
- BFF test groups on the final build: `FullyQualifiedName~Ip` 9581 passed, 0 failed, 10 skipped (the base would be 9564: +17 new); `FullyQualifiedName~Wizard` 305 passed, 0 failed.
- ArchTests, full run: 3593 passed, 0 failed. No pin changed.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors. The whitespace format check (`--folder --verify-no-changes`) is clean on the three changed `.cs` files (CRLF kept).
- Noticed, not touched: `tests/integration/Sprk.Bff.Api.IntegrationTests` does not build on this branch (`tests/integration/Shared/Ip/IpFactHarness.cs` and `IpFactsScenario.cs` from task 061 use `Sprk.Bff.Api.Tests.TestInfrastructure.CallerRecordAccessProbeDouble`, which that project does not compile). This predates b2c; the IP suites run in `tests/unit/Sprk.Bff.Api.Tests`.

## Publish size (BFF Hygiene §10)

Measured 2026-12-13: this branch's working tree (the b2c change on `7abc9c8caa`) against a fresh detached worktree of `origin/master` at `7e24aca8b4`. Same convention as b2b: `dotnet publish src/server/api/Sprk.Bff.Api -c Release -o <scratch>` from each worktree (framework-dependent linux-x64), `Compress-Archive -CompressionLevel Optimal` over the output, PDBs included.

- Compressed: master **43.23 MB**, branch **43.54 MB**, delta **+0.31 MB** (below the +5 MB trigger; far below 55 MB review / 60 MB stop).
- Uncompressed: master 142.85 MB (185 files), branch 143.60 MB (188 files), +0.75 MB.
- The delta is the whole work branch against master, not this slice: the three extra files are `Azure.Communication.{Chat,Common,Identity}.dll`, which master has since dropped and the work branch has not merged; `Spaarke.Dataverse.dll` +198 KB; `Sprk.Bff.Api.dll` is 19 KB SMALLER than master's (master moved on). b2c adds no package and no file; its own contribution is a few KB of IL in `Sprk.Bff.Api.dll`. No new CVE surface.

## §11 answers

No new service, interface, endpoint, DI registration, package, column or file surface. One new private method inside the existing service:

- **`IpFamilyWizardService.RunRightsAsApplicationAsync`** (private). Existing: `RunRightsAsCallerAsync` (the same read as the caller) and `WalledDuplicateAsync` (the family's rights as the application). Extension: the caller read cannot see the rows in question by definition, and the walled read is the whole family without member keys, taken before the run row exists; a second private read reusing `ReadReferenceAsync` is the smallest change. Cost of doing nothing: a completer who cannot read a member A created would create it again (stopped only by the run key, burning reference numbers) and then fault the run to Failed, so uac-r2's "B completes A's timed-out run, list filtered for B" (run-binding item 6, must-not-fire) fails.

Test placement: the completion tests are a partial of the commit's write-path harness, `tests/integration/data-mutation/Ip/IpFamilyWizardCommitTests.Completion.cs` (ADR-038 KEEP path for write paths and retries). The gate-only cases sit with them rather than under `tests/integration/auth/` because they need that harness (the run row, the member pipeline and the stalled run); moving them would mean extracting the 300-line harness to `tests/integration/Shared/`, a refactor outside this slice.

## Self-review (Step 9.5)

| # | Finding | Class |
|---|---|---|
| 1 | The completer reaches the row only at Completed, which only the b3 job writes; the job's message carries the run key only and the row holds no pending completer, so as built nothing can tell b3 who B was. b2c stamps nothing (correct under the rule); how B reaches Completed is a b3 design point for uac-r2 (Open question 1). | K (b3 dependency) |
| 2 | A completer learns that a member it cannot read is already created (no id). Sanctioned by run-binding item 4; B is a family writer who sent the same inputs. | K |
| 3 | The application read fails: nothing settled; B's create of an unreadable member meets the run key and faults; the run is Failed; B is refused from then on; A re-drives. Fails closed. A failed create attempt may consume a reference number (gap), as for any run-key collision. | K |
| 4 | A run B completed holds a right A cannot read: A's retry treats it as a fault (b2b F2, unchanged for the starter) and the run goes Failed; only an admin re-drive (b3) completes it. Edge case (A can normally read B's rights of A's family). | K |
| 5 | A right created concurrently between B's re-composition and the settle read is answered without its id even if B could read it (less detail, never more). | K |
| 6 | Inputs drift is refused in three layers; single-layer mutations at commit level survive (proven at binding level). | K |
| 7 | B completing a Started run while A's commit is still live: each member once (run key); the progress race is the b2b row-version logic (K-b2b-1). Not separately tested with two persons. | K |
| 8 | Test placement in data-mutation rather than auth (above). | K |

No F-class finding open.

## Open questions

1. **(uac-r2, for b3) How the completer reaches Completed.** Rule: stamp `sprk_completedbyid` only at Completed, only when not the starter, by the writer. The synchronous commit (A's or B's) ends at Completing; the b3 job moves the run to Completed and has no person. Options: (a) a writer-only "pending completer" column the commit sets (B, last caller who passed the gate) and the job copies at Completed; (b) the job stamps no completer and the Decision Record alone names A; (c) the commit's progress names the completer and the writer keeps it on the row without treating it as the completer until Completed. b2c does not pick one.
2. Live checks for the deploy step (owner): B with Write on the family replays A's token for a stalled run -> 201, only the missing members created, B's answer has no id for rights B cannot read; B without Write -> the one 403; B on a Failed run -> the one 403.

## uac-r2 pass 1 fixes (2026-12-13)

uac-r2's access review of b2c (pass 1) gave FIX. Branch `ip-r1/task-037b2c`, on `402875c38b` (the feature commits `490524d3ab`, `0da19695d5`). The reviewer's probes (`ReviewProbe_ConfirmReadFaults_OnACompletion`, `ReviewProbe_UnreadableMember_WithAReadableLaterDuplicate_RowListKeepsIt`) reproduced on the base: PROBE1 `job=failed`, XB `refused ip_check_failed` and re-created, XC created, run `Failed`; PROBE2 `rowHadXb=True rowHasXb=False count=1`. They are now real tests (below); the probe file is not committed.

| # | Ruling | Change | Tests |
|---|---|---|---|
| F1-1 | A completion whose confirm read faults or mismatches refuses the whole call (generic refusal, `completion_confirm_failed` in the server log), before the Completed branch and before any create; nothing written, status unchanged. Post-create (run key refused, then not settled): the same refusal, status left as it is. A's path unchanged. | `IpFamilyWizardService.CommitAsync`: `SettleUnreadableAsync` returns `bool` (false on a failed read or any member whose run-key right is not the member; settles nothing then). Pre-create: false -> `Refuse(basis, CompletionConfirmFailedReason)`. Post-create (completion only): the AlreadyExists members neither the caller's re-read nor the application's read settles -> the same refusal, no progress written (so never Failed on B's account; the rights this call created stand, idempotent per run key, and the next commit settles them). New `internal const CompletionConfirmFailedReason`. | `Completion_WhenTheConfirmReadFaultsOrMismatches_IsTheGenericRefusal_NothingWritten_TheStatusUnchanged` (faults / mismatches x Started / Completing / Completed: 6), `Completion_ARunKeyRefusalTheConfirmReadCannotSettle_IsTheGenericRefusal_AndNeverFailsTheRun` (does not find it / faults) |
| F2-1 | A completion never shrinks the run's member list. | The pre-create settle takes every member with a member key except `AlreadyCreated` and the composition's run-key mismatch (was Ready and CannotEvaluateYet only), so a member hidden from B that composes for B as a refused or warned duplicate (or anything else) is settled, not dropped. | `Completion_NeverShrinksTheRunRowsMemberList_OrItsCreatedCount` (a hidden member; a hidden member behind a readable open duplicate = PROBE2) |
| F4-1 | Ruling (c): B recorded as the completer, no new column. | Service: a completion's progress carries `CompletedBy = callerId` (the starter's none). `IpWizardRunWriter.UpdateProgressAsync`: before Completed, `sprk_completedbyid` holds the PENDING completer, the first non-starter a progress named; it is never replaced; at Completed the writer stamps it (with `sprk_completedon`), or, with none pending, the non-starter the Completed progress names, or none (never a guess). `IpWizardRunRow.CompletedBy` and `IpWizardRunProgress` docs say so; `docs/data-model/sprk_ipwizardrun.md` updated. | writer: `ACompletersProgress_KeepsThePendingCompleter_AndTheRunIsStampedOnlyAtCompleted_ByAProgressThatNamesNone`, `AStalledCompletingRun_CanBeRetriedByAThirdPerson_AndASecondCompleterNeverReplacesTheFirst` (was `..._AndNoCompleterIsStampedBeforeCompleted`), `TheStartersOwnProgress_KeepsNoPendingCompleter`, `ARunWhoseProgressNeverNamedACompleter_IsCompletedWithNone`, `TheStarterCompletingTheirOwnRun_StampsNoCompleter` (unchanged); service: `Completion_BCompletesAStalledRunOfA_…` and `Completion_BRetriesAStalledCompletingRun_…` now assert B pending and no `sprk_completedon` (were "no `sprk_completedbyid`"); `Completion_TheStartersOwnRetryOfAStalledRun_…` (unchanged: none) |
| Leak guard | Extend to the fault path's logs. | - | the F1-1 theory checks B's answer and every log line (service, binding, gate, writer, member writer) for A's id, XB's id, the row's inputs and the token, and that the refusal's own log ran |
| K2 | Unreadable member: one fixed shape. | - | `Completion_AMemberBCannotRead_IsOneFixedShape_AlreadyCreated_WithNoIdCodeOrOtherDetail` (Started / Completing / Completed: equal to `(index, runKey, already-created, null, null)` and to its JSON) |

**Decision Record (b3).** `IpFamilyWizardDecisionRecordRequest` has no completer field today (`ConfirmedByUserId` is the decider). b2c does not build b3. **b3 must** read the run row's `CompletedBy` (the pending completer; the completer once Completed) and name it in the Decision Record apart from the decider (`RequestedBy`, A): this needs a completer field on the wizard decision request, a 037a change for uac-r2.

**Pins.** No guard pin changed: `IpWizardRunBindingGuardTests` pins callers by signature and `CommitAsync` stays the only progress caller; `IpFamilyWizardDecisionCallSiteGuardTests` unchanged. The one writer test that pinned "no `sprk_completedbyid` before Completed" was rewritten, because ruling (c) keeps the pending completer in that column before Completed (it is read as the completer only once Completed).

### Known limits (uac-r2 accepted)

- **K1** An engine-path bind cannot reach completion (accepted; the completion branch and the pending completer are wizard-path only).
- **K2** A member B cannot read is answered in the fixed already-created shape (no id, code or other detail).
- **K3** A planted right under the run key with the member's own tuple is settled as the member: the bounded b2b limit.
- **K4** Failed versus open is visible only to a gated family writer (B passes the full gate before any answer).

### Fail-without-the-fix proofs (pass 1 fixes)

Each mutation applied alone, the test project rebuilt, `IpFamilyWizardCommitTests` + `IpWizardRun*` run (194 tests), the source restored (backups and script in the session scratchpad).

| Mutation | Failed (of 194) |
|---|---|
| F1-1 pre-create: a failed or mismatched confirm read no longer refuses | 6: every `Completion_WhenTheConfirmReadFaultsOrMismatches_…` case |
| F1-1 post-create: the unsettled run-key refusal no longer refuses | 2: both `Completion_ARunKeyRefusalTheConfirmReadCannotSettle_…` cases |
| F2-1: the pre-create settle back to Ready / CannotEvaluateYet only | 1: `Completion_NeverShrinksTheRunRowsMemberList_…("…behind a readable open duplicate")` |
| F4-1 service: the completion's progress names no completer | 2: `Completion_BCompletesAStalledRunOfA_…`, `Completion_BRetriesAStalledCompletingRun_…` |
| F4-1 writer: the b2a rule (stamp only the Completed progress's own non-starter) | 4: the two above + `ACompletersProgress_KeepsThePendingCompleter_…`, `AStalledCompletingRun_…_ASecondCompleterNeverReplacesTheFirst` |
| The whole base service (`402875c38b`, with only the reason constant added so the tests compile) | 11: the 6 + 2 + 1 + 2 above |
| The whole base writer | 4: as the F4-1 writer mutation |

Pass on the base by design (they pin behaviour that already held, and stay as guards): the K2 fixed-shape theory (3), the invariant's plain hidden-member case, `TheStartersOwnProgress_KeepsNoPendingCompleter`, `ARunWhoseProgressNeverNamedACompleter_IsCompletedWithNone`.

### Test counts (pass 1 fixes)

- New or rewritten: 16 service cases in `IpFamilyWizardCommitTests.Completion.cs` (6 + 2 + 2 + 3 new theory cases; 2 facts' completer assertions changed) and 4 writer facts in `IpWizardRunWriterTests` (3 new, 1 rewritten). `IpFamilyWizardCommitTests` + `IpWizardRun*`: 194 / 194 (was 178).
- `FullyQualifiedName~Ip|FullyQualifiedName~Wizard`: 9625 passed, 0 failed, 10 skipped.
- ArchTests, full run: 3593 passed, 0 failed. No pin changed.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors. `dotnet format whitespace . --folder --include <the 4 changed .cs files> --verify-no-changes`: clean (CRLF kept).

### Self-review of the fix diff (Step 9.5)

Scope: the fix diff and its direct callers and callees (`CommitAsync`, `SettleUnreadableAsync`, `RunRightsAsApplicationAsync`, `Report`/`MemberOf`, `IpWizardRunWriter.UpdateProgressAsync`, `SettleAfterConflictAsync`).

| # | Finding | Class |
|---|---|---|
| 1 | Post-create refusal: rights B created in the same call stand but are not on the row (no progress written). They are idempotent per run key and the next commit (A's or B's) settles them; a Started run is not picked up by b3, and a Completing run can only have a member to create when B's reads differ from A's (a refused duplicate for A that B cannot see is the walled-duplicate refusal, before any write). | K |
| 2 | The pending completer is recorded by any completion progress, a Failed one included (B's own create faulted). If A then re-drives and the run completes, B is stamped the completer. B did complete part of the run; the decider stays A. | K |
| 3 | A completion where B's own reads show a run-key right that is not the member (the composition's `RunKeyMismatchDetail`, or B's post-create re-read) still takes the b2b F4 path: member refused, run Failed. Not in pass 1's rulings (they cover the application's confirm read). Listed for uac-r2, not changed. | open (for uac-r2) |
| 4 | Pre-create, a member B composes as refused (a rule, a duplicate) and the application's read finds under its run key is now answered `already-created` with no id; the read finds nothing for a member never created, so no refused member is turned into a created one. | K (intended, F2-1) |
| 5 | On a Completed run, a down confirm read now answers the generic refusal rather than the already-created list (the ruling: refusal before the Completed branch). | K (intended) |
| 6 | `sprk_completedbyid` holds a non-completer value before Completed; the only readers are the writer, `IpWizardRunBinding` (status/hash only) and `IpFactSource` (status only). The data-model doc and record docs say how to read it. | K |

No F-class finding open.

## uac-r2 pass 1 rulings (round 2) (2026-12-13)

uac-r2 ruled on the three points pass 1 left open. Branch `ip-r1/task-037b2c`, on `a87853d4c5`.

### Point 1: the pending completer is the completer only at Completed

The pending completer stays in `sprk_completedbyid` while the run is Completing. Every reader now treats that column as the completer only when the run's status is Completed.

**Change.** `IpWizardRunRow`'s positional field is now `StoredCompleter` (the column as stored). Only `IpWizardRunWriter.UpdateProgressAsync` reads it, to keep the pending completer and stamp it at Completed. `IpWizardRunRow.CompletedBy` is now a computed view: the stored value when `Status == Completed`, otherwise `null`. Any reader that takes `CompletedBy` therefore gets the Completed-only answer by type. The data-model doc (`docs/data-model/sprk_ipwizardrun.md`) and the column's metadata description in `scripts/Set-IpWizardRunSchema.ps1` now say how to read the column. The table is not yet applied in dev, so the description change goes in with the first `-Apply`.

**Every reader found** (grep of `src/`, `scripts/`, `config/` for `sprk_completedbyid`, `CompletedBy`, `sprk_ipwizardrun`, `IpWizardRunRow`):

| # | Reader | What it reads | Pinned by |
|---|---|---|---|
| R1 | `IpWizardRunWriter.FindAsync` / `RowOf` → `IpWizardRunRow` (the one BFF read model of the row) | the column, into `StoredCompleter`; `CompletedBy` = Completed only | `IpWizardRunWriterTests.TheRunRowShowsItsCompleter_OnlyOnceTheRunIsCompleted_NeverThePendingOne` (Completing: none; Failed: none; Completed: B); `AStalledCompletingRun_…_ASecondCompleterNeverReplacesTheFirst` (Completing: `CompletedBy` null, `StoredCompleter` B) |
| R2 | The commit's answer (`IpFamilyWizardCommitResult`: runId, familyId, jobState, members), the wizard's only run-status surface | no completer field | `IpFamilyWizardCommitTests.Completion_NoAnswerOfTheCommitShowsACompleter_PendingOrCompleted` (B's Completing answer, then B's and A's answers on the Completed run: no B or A id, no `completedBy`, the four properties only). This passes on the base by design: the contract never had a completer. |
| R3 | `IpFactSource.LinksPendingAsync` (the IP fact read, `GET /api/ip/rights/{id}/facts`, rules engine) | the row's status and family only | `IpFactSourceLinksPendingTests.TheFactsOfARightWhoseRunRecordsACompleter_NeverShowTheCompleter_PendingOrCompleted` (Completing and Completed with a completer in the column: the document carries neither). Passes on the base by design. |
| R4 | `IpWizardRunBinding.BindRunAsync` | `Matches` (family, basis, action, hash) and the row's existence only | not a completer reader. Its signature and pin are unchanged (`IpWizardRunBindingGuardTests`). |
| R5 | `RecordFamilyReader` (record family graph) | `sprk_name` only ("Wizard run &lt;id&gt;"), as the caller; the IP roles hold no privilege on the table | not a completer reader |
| R6 | Native Dataverse | Read only for the owner-team roles (Secure Record Owners, `config/ip-owner-role.json`; "nobody reads it natively", K7). No form, view, model-driven app or export of the table in solution source. | the metadata description (above) |
| R7 | TS/React UI outside the BFF | **none**: no file under `src/client` or `src/solutions` names the table or its completer | nothing to note for the UI task |
| R8 | Exports | none | - |

**Note for b3.** The run-completion job's Decision Record names a completer **only from a Completed run**. It reads `IpWizardRunRow.CompletedBy` after the writer has moved the run to Completed (the writer stamps the pending completer then), never `StoredCompleter` and never a Completing row. This supersedes the pass 1 note ("b3 must read the run row's `CompletedBy` (the pending completer; …)"): the pending completer is the writer's alone. The Decision Record still needs a completer field on the wizard decision request (037a, for uac-r2).

### Point 2: B never fails A's run

**Change (`IpFamilyWizardService.CommitAsync`, completion only).**
- **Pre-create.** When B's own composition shows a right under a member's run key that is not the member (b2b F4(a), `RunKeyMismatchDetail`), B gets the one generic refusal (`completion_confirm_failed` in the server log; the same refusal as a failed confirm read). This happens before the Completed answer and before any create: nothing is written, no progress, and the status is unchanged.
- **Post-create.** If anything would still fault the run after the creates, B gets the same generic refusal and no progress is written. That covers a run-key mismatch in B's own re-read (logged `completion_confirm_failed`) and a member create that faulted (logged `member_create_failed`). The status is unchanged.
- **A's path is unchanged.** The starter's commit keeps b2b: member refused, run Failed, re-driven by A (`Commit_ARightUnderTheRunKeyThatIsNotTheMember_IsRefused_NeverAdopted`, `Commit_ATransientAnswer_IsAFault_TheRunIsFailed` both pass unchanged).
- **B's answer does not depend on what B cannot see.** A mismatch on a right B reads and one on a right B cannot read are the same `IpWizardCallerGate.Refusal` (status, title, detail, reasonCode).

**Tests (`IpFamilyWizardCommitTests.Completion.cs`).**
- `Completion_ARunKeyRightThatIsNotTheMember_IsTheGenericRefusal_WhateverBCanSee_TheStatusUnchanged_NothingWritten` (Started / Completing / Completed × a right B reads / a right B cannot read: 6 cases). Each asserts the refusal, nothing written, no new event, the status unchanged and no completer recorded. The leak guard checks B's answer and every log line for A's id, XB's id, the row's inputs and the token, and asserts that the refusal's own log line ran.
- `Completion_ARunKeyRightThatIsNotTheMember_InBsReReadAfterTheCreate_IsTheGenericRefusal_AndNeverFailsTheRun`: the post-create mismatch. Asserts the refusal, Started, the same row version, no progress, no completer, and the leak guard.
- `Completion_AMemberCreateThatFaults_IsTheGenericRefusal_NeverFailsTheRun_AndTheNextCommitSettlesWhatBCreated` (next commit by A / by B): the create fault, the leak guard and K1, below.

**Other paths where B's progress could still be Failed (sweep after the fix).**

| Path | Before | Same kind? | Now |
|---|---|---|---|
| Composition run-key mismatch (B's reads) | Failed | the ruling's own path | refusal, nothing written |
| Run-key mismatch in B's post-create re-read | Failed | yes: B's own read shows a run-key right that is not the member | refusal, no progress |
| A member create that faulted (a transient answer: unavailable number, service or upstream) | Failed, and B was locked out afterwards (`run_not_completable`); only A could re-drive | yes: a failure on B's account, like F1-1's failed confirm read. The rule's aim is "never Failed on the completer's account". | refusal, no progress; B may retry |
| Run key refused and not settled by B's re-read or the confirm read | already the refusal (pass 1, F1-1) | - | unchanged |
| The progress write itself fails | nothing written (answer `jobState: failed`) | no Failed written | unchanged |
| Lost the row-version race (`SettleAfterConflictAsync`) | writes only Completing, over Started or Failed | never writes Failed | unchanged |

After the fix, a completion's progress is always Completing. The writer also refuses to record a completer from a Failed progress (K2 below), so the rule holds at both layers.

### Point 3: known limits

**K1: rights B created stand, unlisted, until the next commit.**
- **They are ordinary rights.** B created them through `IpWizardMemberWriter.CreateAsync` → `RecordCreationService`, as B, after B passed the full caller gate. They get the normal owner resolution, family stamp, create privileges and run-key channel. Access to a right follows its family and owner (`SecureChildLineage`), never the run row's member list, so being unlisted grants nothing. The fact read marks them `linksPending: true` from their own filing batch id while the run is not Completed. That is the conservative answer: no links or priority dates are claimed.
- **The next commit settles them.** A's or B's next commit reads them as already created and lists them on the row, and they are not created twice. Pinned by `Completion_AMemberCreateThatFaults_…(next: "A")` and `(next: "B")`: XB is unlisted after B's refusal, then listed with the created count 3 and the run Completing after the next commit. No test covered this before.
- **If nobody commits again, nothing settles them.** No stalled-run sweep exists. The b3 job is not built, and as designed it is submitted only by a commit that reached Completing (`RunCompletionJobSeam`), which a refused completion never does. Issue draft below; the main session files it.

**K2: a Failed progress never records a completer.**
- `IpWizardRunWriter.UpdateProgressAsync` now ignores the completer a Failed progress names.
- Test: `IpWizardRunWriterTests.AFailedProgress_NeverRecordsACompleter`. A Failed progress names B: no `sprk_completedbyid` is written, `StoredCompleter` is null, and the later Completed run stamps nobody.

### Issue draft (K1, for the main session to file)

> **IP wizard: a run left Started, or rights a refused completion created, are settled only by a later commit of the same run**
>
> Context: task 037b b2c (uac-r2 b2c pass 1 rulings, round 2, K1). A completion (person B finishing person A's run) that is refused after its creates (a faulted member create, or a run-key mismatch in B's re-read) writes no progress. The rights it created stand, as ordinary rights of the family, but are not on the run row's `sprk_members` / `sprk_createdcount` until the next commit of that run (by A or B) settles them. The same applies to any run whose progress write failed (it stays Started).
>
> Gap: nothing settles them if nobody commits again. No stalled-run sweep exists, and the b3 run-completion job is submitted only by a commit that reaches Completing. Such rights stay `linksPending: true` in the IP fact read (conservative), and their links and creating Actions are never written.
>
> Proposal (b3 design): (1) the b3 job takes a run's members from its rights by run key (`sprk_filingbatchid` = run id, as the application), not only from the row's list, so a Completing run's unlisted rights are linked; (2) an ADR-036 `IScheduledJob` sweep re-drives runs left Started or Completing past a threshold (re-derive from the row's inputs and the run-key rights, then submit the b3 job). Owner: IP module b3. Labels: ip-module, backlog.

### Fail-without-the-fix proofs (round 2)

Each mutation was applied alone, the test project rebuilt, `IpFamilyWizardCommitTests` + `IpWizardRun*` + `IpFactSourceLinksPending*` run (217 tests), and the source restored (script and backups in the session scratchpad).

| Mutation | Failed (of 217) |
|---|---|
| M1 `IpWizardRunRow.CompletedBy` returns the stored column whatever the status | 2: `TheRunRowShowsItsCompleter_OnlyOnceTheRunIsCompleted_NeverThePendingOne`, `AStalledCompletingRun_…_ASecondCompleterNeverReplacesTheFirst` |
| M2 no pre-create refusal on B's composition mismatch | 2: `Completion_ARunKeyRightThatIsNotTheMember_…(Started, a right B reads)`, `(Completed, a right B reads)`. The Completing case is not observable alone: nothing is created there, so the post-create check refuses it too (layered). |
| M3 no post-create refusal (a completion's faulted progress written as Failed again) | 3: `Completion_ARunKeyRightThatIsNotTheMember_InBsReReadAfterTheCreate_…`, both `Completion_AMemberCreateThatFaults_…` cases |
| M4 the writer records a completer from a Failed progress | 1: `AFailedProgress_NeverRecordsACompleter` |

Pass on the base by design (pins of behaviour that already held, kept as guards): the "a right B cannot read" cases (pass 1's F1-1 path), `Completion_NoAnswerOfTheCommitShowsACompleter_PendingOrCompleted`, `TheFactsOfARightWhoseRunRecordsACompleter_NeverShowTheCompleter_PendingOrCompleted`.

### Self-review of the round-2 diff (Step 9.5)

Scope: the diff and its direct callers and callees (`CommitAsync`, `SettleUnreadableAsync`, `Refuse`, `IpWizardRunWriter.UpdateProgressAsync`, `SettleAfterConflictAsync`, `FindAsync`/`RowOf`, `IpFactSource.LinksPendingAsync`, `IpWizardRunBinding.BindRunAsync`).

| # | Finding | Class |
|---|---|---|
| 1 | A transient member-create fault on a completion is now the generic 403 refusal, not a 201 with `jobState: failed`. B learns only "refused" and may retry, the same as F1-1's failed confirm read. | K (intended; uac-r2 may prefer a 503 here) |
| 2 | On a Completed run, a run-key mismatch in B's reads is now the refusal rather than the already-created list with one refused member (consistent with F1-1's ordering). | K (intended) |
| 3 | The pre-create and post-create checks overlap for a Completing run with nothing to create (M2 is not observable alone there). | K (layered) |
| 4 | K1: rights a refused completion created are unlisted until the next commit; nothing settles them otherwise (issue draft). | K (filed as a draft) |
| 5 | The "only the writer reads `StoredCompleter`" rule is enforced by naming and docs, not by an IL pin. A pin needs `IpWizardRunBindingGuardTests.ChainProblems` to accept the record's own synthesized members (`PrintMembers`, `Deconstruct`) as a second own type. That is a guard change, outside this round. | K (follow-up candidate) |
| 6 | The record's synthesized `ToString` prints `StoredCompleter` and `CompletedBy` (and the inputs). No log line formats a run row; the commit, writer and binding log `RunReference` and ids only (the leak-guard tests read every log line). | K |
| 7 | The column's metadata description changed in `Set-IpWizardRunSchema.ps1`. The table is not applied in dev, and no Pester test pins the description. | K |

No F-class finding open.

### Test counts (round 2)

- New: 10 service cases in `IpFamilyWizardCommitTests.Completion.cs` (6 + 1 + 2 + 1), 2 writer facts in `IpWizardRunWriterTests` (plus 1 rewritten: `AStalledCompletingRun_…` reads `StoredCompleter` for the pending value and asserts `CompletedBy` null), and 2 fact-source cases in `IpFactSourceLinksPendingTests`. `IpFamilyWizardCommitTests` + `IpWizardRun*` + `IpFactSourceLinksPending*`: 217 / 217.
- `FullyQualifiedName~Ip|FullyQualifiedName~Wizard`: 9639 passed, 0 failed, 10 skipped (was 9625: +14).
- ArchTests, full run: 3593 passed, 0 failed. No pin changed.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors. `dotnet format whitespace . --folder --include <the 5 changed .cs files> --verify-no-changes`: clean (CRLF kept).

## uac-r2 pass 2 (2026-12-13): FIX with one F4, fixed

- **F4-1:** only the writer and the row's own members may read the raw completer. `IpWizardRunBindingGuardTests.StoredCompleterPin` pins `IpWizardRunRow.get_StoredCompleter` to `IpWizardRunWriter` itself plus the row's `get_CompletedBy`, `PrintMembers` and `Deconstruct`.
  - Must fire: the `ForeignStoredCompleterRead` control. A probe class in the BFF reading `StoredCompleter` failed the real-assembly test; the probe was then removed.
  - Must not fire: the `CompletedByRead` control and the real assembly.
  - Pin health: `TheStoredCompleterPinListsTheRowsOwnReaders`.
- **K accepted, no change:**
  - K1: a no-op re-commit by B on a fully created Completing run makes B the completer. b3 must word "completer" as "completed the run", not "created a member".
  - K2: a non-transient refused member create on B's account still writes progress (data-driven, as on A's path).
  - K3: a transient create fault answers 403.
  - K4: B's pending completer survives A's later Failed progress.
  - K5: the Secure Record Owners readers see the raw column natively while a run is Completing (the existing K7).
