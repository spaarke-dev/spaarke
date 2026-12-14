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
