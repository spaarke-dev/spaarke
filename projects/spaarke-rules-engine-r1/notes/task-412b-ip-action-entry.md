# Task 412b: the IP action entry point (`IpActionEntry`)

Branch `work/spaarke-rules-engine-r1-t412` (worktree `spaarke-wt-rre-t412`), from master 57a6971456. Nothing pushed, nothing live, no Api/Mcp change. The IP side (its raise path, the `sprk_ipfilingtype_ref.sprk_creatingactioncode` column, the creating Action writer) is not on master; this task builds against the contract below and mocks IP in tests.

**Numbering (resolved 2026-12-22).** This work is now task **412b** (POML `tasks/412b-ip-action-entry.poml`, done, PR #4387). Task 412 is the reminder dispatch sweep only. The paragraph below is the original note, kept as written.

**Numbering.** The project's `tasks/412-reminder-dispatch-sweep.poml` is a different task (reminder sweep, not started). This work was briefed as "task 412" by the main session; the reminder POML is untouched. The main session should renumber one of them (for example 412 → 412r for the reminders, or this one → 412i) when it next edits the task index.

## The contract (agreed with ip-module-r1 and uac-r2)

- Scoped service `IpActionEntry` (`Services/Rules/Evaluation/Ip/IpActionEntry.cs`), registered in the rules module's IpIntegration area (`RulesModule.IpIntegration.cs`):
  `Task<IpActionEntryResult> RaiseAsync(Guid actionEventId, Guid rightId, Guid? familyId, IpActionTrigger trigger, Guid? actingUserId, CancellationToken ct)`.
  - `IpActionTrigger`: `Created` or `Confirmed` (logged only; both are evaluated the same way).
  - Result: `Enqueued(runId)`, `AlreadyEnqueued(runId)` (idempotent: IP delivers at least once), `Refused(code)`, or `Unavailable(code)` (retryable). Codes are `rules.ip_entry.*` (`IpActionEntryCodes`), ids only in logs.
  - `actingUserId` is `Guid?` (uac-r2 update 2026-12-16): non-null is the user IP checked, logged for audit only; null means the future re-raise sweep is the caller, logged as actor `sweep`. `Guid.Empty` (and an empty Action, right or family id, or an undefined trigger) is `rules.ip_entry.invalid_request`.
- IP writes the creating Action app-only (`createdonbehalfby` null) with `sprk_eventtypecode` (a dotted code: `ASSET.FILING.RECORDED` or `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`), `sprk_basedate` (date-only) and `sprk_regardingipright`. It writes no origin 5, no engine stamps, no `sprk_engineright` and no `sprk_eventtype_ref`, so the Action fails K3 by design and the evaluate job reads it as a person's Action (its right from `sprk_regardingipright`, `EvaluateActionJobHandler.ActionRightOfAsync`).
- IP checks AppendTo on the right as the acting user before it writes anything. That is the only gate; the entry point does not impersonate and does not check again.

### What the entry point does

1. Re-reads the Action app-only and refuses, each with its own code, unless: it exists (`action_not_found`) and is active (`action_inactive`; a state not read is inactive); `createdby` is the application and `createdonbehalfby` is empty (`action_not_app_created`); it does not claim to be an engine row (`EvaluateActionJobHandler.ClaimsEngine`: origin Engine, any engine stamp, or an engine right; `action_engine_row`); its `sprk_regardingipright` is `rightId` (`right_mismatch`); it has a base date (`no_base_date`) and a non-blank type code (`no_type_code`).
2. Re-reads the right app-only, `sprk_ipright.sprk_filingtypeid` → `sprk_ipfilingtype_ref.sprk_creatingactioncode`, and refuses unless the right exists (`right_not_found`), names a filing type (`no_filing_type`) that exists (`filing_type_not_found`), whose creating code is not blank (`creating_code_empty`) and equals the Action's type code, ordinal, both trimmed (`code_mismatch`). The IP logical names are in one class, `IpCreatingActionColumns`, whose comment says IP owns them (IP 062). Only "record does not exist" (0x80040217) is "not found"; any other fault, including a missing column or table, is `rules.ip_entry.unavailable` (retryable).
3. Enqueues the evaluate job (`EvaluateActionJobHandler.CreateJob`, payload `(Action, right, family)`): no pass key (the default `evaluate`) and no as-of from IP. The engine creates the run as the application.
   - **Dedupe.** The run id is `RunRecorder.RunIdFor(Action, right, "evaluate")` and the job's idempotency key is derived from it, so every delivery works on the same run row and the run completes at most once (two deliveries can still both execute: K1). The entry point reads that run row (app-only): a trusted run (`RunRecorder.IsTrustedRunOf`) that is **complete** → `AlreadyEnqueued`, nothing submitted; a trusted run that is Failed → submitted again (review F1: the job takes it up, so a raise is never lost to a run whose deliveries ran out); a trusted run that is InProgress → `AlreadyEnqueued` unless it is stale, that is, last written `IpActionEntry.InProgressStaleAfter` (90 minutes, uac-r2 pass 2) or more ago (its message dead-lettered), when it is submitted again; one whose last write cannot be read is never submitted again (uac-r2 pass 1 F2-1; K1, K11; #4382); a row there that is not the Action's trusted run (a person's row or edit, a row marked tampered, another job type) → `run_untrusted`, nothing submitted; no row → submitted. No new Dataverse column.
   - **The acting user.** Logged with every outcome (ids only). The run row records no initiator (`RunRecorder`: the actor is the engine; no `sprk_initiatedby`, no person stamp) and the run is created by the job, not the entry point, so there is no suitable place on the run: **actingUserId is logged only**. It is never passed to a read, a write or the job (tested: no Dataverse call and no payload names it, and the answer does not depend on it).

## uac-r2 rulings and how each is met

The ruling letters below are mapped from the brief and the coordinator's relays (the rulings' own text is not in this repository); the main session should correct a letter if uac-r2's numbering differs.

| Ruling | Meaning | How it is met |
|---|---|---|
| 1(a) | IP checks AppendTo on the right as the acting user before it writes; that check is the only gate | IP obligation (below). The entry point's callers are pinned so the check stays in front of every raise |
| 1(b) | The entry point does not impersonate or check the user again | It takes only app-only dependencies (`IGenericEntityService`, `RunRecorder`, `JobSubmissionService`); no access probe, no user-scoped read. Test `TheActingUser_IsLoggedAndNeverUsed` |
| 1(c) | `ActingUserId` for audit only, never for access; null = the re-raise sweep | Logged on every outcome, `sweep` for null (test `ANullActingUser_IsLoggedAsTheSweep`); not stored (no place on the run, above) |
| 1(d) | A person pre-creating a row with the deterministic id, type and right is refused | `createdby` = the application and `createdonbehalfby` empty (`action_not_app_created`; tests for a person creator, an on-behalf create, a missing creator). `sprk_createdbyperson` is NOT required to be empty: IP may stamp the acting person there through the BFF create seam (field-secured, written by the BFF only), and a person cannot choose a record id through that seam. Must-not-fire test `ACreatorPersonStamp_IsNotARefusal` |
| 1(e) | Only reviewed callers may raise | ArchTest `IpActionEntryCallerGuardTests`: allow-list EMPTY in 412 |
| 2(a) | The default pass key `evaluate`, so the run is the one recalculation trusts | Payload carries no pass key (happy-path test asserts it) |
| 2(b) | No pass key and no as-of from IP | The signature has neither; the payload carries neither |
| 2(c) | Recalculation re-evaluates the Action on the right recorded on its trusted run, not its current right | Already true: `ActionPlanEvaluator.TrustedRightOfAsync` takes the right from the Action's intact `evaluate` run; the link only has to agree. New test `AnIpShapedAction_IsReEvaluatedOnItsRunsRight_AndAChangedRightIsRefused` (an app-created, unstamped Action whose run the real job made) |
| 2(d) | A current right that differs is refused (right_changed) | Already true: `rules.recalc.right_link_mismatch` (the existing code for "right changed"); same test. `IpMemberPassKey` untouched ("keep while anything produces it; no new uses") |

## The caller pin (ArchTest `IpActionEntryCallerGuardTests`)

No BFF method outside `AllowedCallers` references `IpActionEntry.RaiseAsync` (IL scan: a call, a method group or a call inside a lambda). The list is **empty** in 412. It will hold exactly one pinned caller, added by IP 062 with uac-r2's review: IP chose shape B, so the expected entry is `Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway` (it does not exist on master, so it is named in the doc comment only). A future re-raise-only sweep needs its own entry, reviewed by uac-r2. Must-fire controls: a direct call, a method group, a lambda, an awaited call in an async method (the gateway's shape), a call through a subclass-typed receiver, and a subclass bridging an interface to the entry point (uac-r2 pass 1 F3-1). Must-not-fire: the entry point itself, a `nameof`, the pass-through subclass and the interface-typed caller on their own, and test callers (the scan reads the BFF assembly only). A call through an interface references the interface's method, not `RaiseAsync`, so the pin also asserts that `IpActionEntry` implements no interface and no BFF type derives from it: an interface could then only be reached through a bridge whose own body calls `RaiseAsync`, which the scan sees.

`EvaluateActionProducerGuardTests`: `IpActionEntry` is the second producer in `Producers`, armed (found creating the job and the payload); the doc comment says how it meets the "a producer for a person's Action checks the right as the user" rule (by IP's pre-write check plus this caller pin).

`EngineRightStampGuardTests` (S2 source pin): `IpActionEntry.cs` is **not** on its reviewed list (uac-r2 pass 1 item 4). It selects the columns `ClaimsEngine` and K3 read through `EvaluateActionJobHandler.ClaimsEngineReadColumns` (a copy of `EngineEventColumns.EngineRightReadColumns`, declared in a file already on the list), so it never names the engine right itself; seed W7 shows naming it again fails the pin. Because that property carries `sprk_engineright` under a name the source pin does not match, an IL pin (uac-r2 pass 2) allows only `IpActionEntry` and `EvaluateActionJobHandler` (with nested types) to reference `get_ClaimsEngineReadColumns`; must-fire controls: a method, a static initializer, a lambda; must-not-fire: the two reviewed types and a `nameof`. The S2 engine-stamp, engine-right and type-bind pins pass; nothing new writes an engine column (the entry point writes nothing at all).

## IP obligations (IP 062)

1. Check AppendTo on the right AS the acting user BEFORE writing the Action, and test the order (no Action is written when the check fails; the raise is never called when the write fails).
2. Write the Action app-only: `createdby` the application, `createdonbehalfby` empty, no origin 5, no engine stamps, no `sprk_engineright`, no `sprk_eventtype_ref`; with the dotted type code from the filing type's `sprk_creatingactioncode`, a date-only base date and `sprk_regardingipright`. Filed so the ownership resolver finds an owner (else the job's run fails `rules.run.owner_refused`, retried).
3. Pass `actingUserId` (the user checked); null only from the re-raise sweep.
4. Add the `sprk_creatingactioncode` column to `sprk_ipfilingtype_ref` (SpaarkeMaster) and seed it. Until it exists every raise answers `Unavailable` (K6).
5. Add `RulesEngineIpGateway` to `IpActionEntryCallerGuardTests.AllowedCallers` in the 062 PR, with uac-r2's review.
6. Treat `Unavailable` as retryable and `Refused` as final (log the code; it is ids-only). The codes stay in server logs and never reach the user: in particular `action_not_found` and `action_not_app_created` are distinct codes (uac-r2 pass 1), so showing them would tell a user whether an Action id exists.

**Carrier (coordinator relay, 2026-12-16).** There is no outbox. IP uses the ADR-004 job queue (shape A) or a direct in-request call (shape B); uac-r2 prefers B and IP chose B (`RulesEngineIpGateway`). Recorded:
- Under B, a raise failure after the Action write does not deny the right's write; it is logged with a code.
- The safety-net sweep may only RE-RAISE existing app-created (`createdonbehalfby` null) Actions that have no trusted run. It never creates Actions (G5); rights with no Action are only reported. It must not choose candidates by `createdby = app` alone (review K2: an app-created Action a person made through a BFF seam looks the same), and it gets its own caller-pin entry.
- K: a crash between the commit and the raise loses the raise until the re-raise sweep exists.

**uac-r2's amended sweep criterion (pass 1, 2026-12-16).** Before any sweep gets an `AllowedCallers` entry, the sweep path must also require, in addition to the above:
- (a) a positive IP marker: recompute IP's deterministic creating-Action id from (right, trigger, Action type code) and require a match, or a field-secured IP marker;
- (b) `modifiedby` the application and `modifiedonbehalfby` empty;
- (c) an active right and an active filing type (the entry point does not check their state: K10).

## The code list decision

Dotted codes, owned by the engine (U-15): every filing type with its own base date raises `ASSET.FILING.RECORDED` (Paris, direct national, continuation, divisional, design, trademark application; base date = the filing date) or `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` (national or regional phase entry, for example `XX-PAT-NP`, `EP-PAT-EPCT`; base date = the entry date). `ASSET.REGISTRATION.RECORDED` is a later milestone, never a creating Action. Only `EP-PAT-UP` (a later subtype of an EP grant with no base date of its own) has an empty code, which the entry point refuses (`creating_code_empty`). The owner was told and confirmed the list (coordinator relay, 2026-12-16).

## Section 10 placement and section 11

- Placement: BFF, `Services/Rules/Evaluation/Ip/` (the engine's evaluation area; the IP module calls in-process). One scoped DI registration in the rules module's existing IpIntegration partial (the skeleton task 210 left for it). No endpoint, no package, no background work of its own (the evaluation is the existing `rules.evaluate` job, ADR-004/ADR-052).
- Section 11 (also in the class remarks): (1) Existing: `CompletionActionEnqueuer` (the engine's one evaluate producer, for Actions the engine records), `EvaluateActionJobHandler.CreateJob`, `RunRecorder`. (2) Extension: the enqueuer creates and claims its own engine Action from a completed engine Task and checks engine stamps; IP's Action is written by IP, unstamped, so none of its checks or its claim applies. This reuses the job builder and the run's determinism. (3) Cost of doing nothing: IP's creating Action is never evaluated, so a new right is never docketed.

## Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked)

Filter: `IpActionEntryTests|ActionPlanEvaluatorTests` (61 tests) for A-S; the two ArchTest pins for T-U. Script: one replacement per seed, `dotnet test`, then the file copied back and its md5 compared (all byte-equal).

| Seed | Break (in `IpActionEntry.cs` unless named) | Red (and only these) |
|---|---|---|
| A | no active check | 2: inactive, no state read |
| B | no `createdby`/`createdonbehalfby` check | 3: person creator, on-behalf, no creator read |
| C | `ClaimsEngine` refusal disabled | 2: engine-stamped, engine right alone |
| D | right link check inverted | 2: other right, no right |
| E | base date check disabled | 1: no base date |
| F | blank type code accepted | 1: blank type code |
| G | blank creating code accepted | 2: `""`, `"   "` (null still refused by the null pattern) |
| H | codes compared ignoring case | 1: `asset.filing.recorded` |
| I | a fault answers Refused, not Unavailable | 5: the four read faults (Action, right, filing type, run) and the submit fault |
| J | a complete run not answered AlreadyEnqueued | 2: repeat after the job ran; Failed run then completed |
| K | an untrusted run row not refused | 2: person's run row, run marked tampered |
| L | the payload carries pass key `ip` | 4: Created FILING, Confirmed NPE, repeat, Failed run |
| M | the acting user read from Dataverse (`systemuser`) | 30, including the acting-user test (the read also faults the fake, so most raises turn Unavailable) |
| N | the null actor not logged as `sweep` | 1: the sweep test |
| O | a missing filing type coded `creating_code_empty` | 1: filing type not found |
| P (`ActionPlanEvaluator.cs`) | the link-agreement check removed from `TrustedRightOfAsync` | 3: the new ruling-2 test and the two existing link tests |
| Q | every trusted run answered AlreadyEnqueued (review F1 undone) | 2: Failed run, InProgress run (at 29117bc727; the InProgress test was replaced in uac-r2 pass 1, see V1 to V7) |
| R | `EngineTaskRow.IsAppCreated` (also requires `sprk_createdbyperson` empty) | 1: the creator-person must-not-fire |
| S | the recorder's refusal answered Unavailable | 1: foreign row of another job type |
| T (ArchTest) | a stray BFF file taking `RaiseAsync` as a method group | 1: the caller pin |
| U (ArchTest, test-side) | `IpActionEntry` removed from `Producers` | 1: the producer pin (it sees the new producer) |

Every must-not-fire stayed green in every seed (trimmed codes, the creator-person stamp outside R, the existing ruling (b) tests outside P).

## Adversarial pass (adversarial-reviewer, Opus, one full pass over 57a6971456..13f1d318b6)

- **F1, fixed (29117bc727):** a trusted run in Failed (or left InProgress) answered `AlreadyEnqueued`, so a raise could never recover a run whose deliveries ran out. Now only a complete run is `AlreadyEnqueued`; the others are submitted again. Tests: Failed (then completed by the job, then `AlreadyEnqueued`) and InProgress. (For InProgress, superseded by uac-r2 pass 1 F2-1: only a stale InProgress run is submitted again.)
- **F2, fixed (29117bc727):** untested branches: the recorder's refusal of a foreign row of another job type, a run marked tampered, and the `sprk_createdbyperson` must-not-fire. Tests added.
- **F2, fixed (this notes file):** the class remarks cited this file before it existed.
- Re-check scope: the fix diff and its callee (`RunRecorder.IsComplete`, `StartAsync`'s take-up of a Failed run); the affected suites re-run.

## Known limits

- **K1** (reworded after uac-r2 pass 1 F2-1/F4-1) What is guaranteed: a raise never adds a delivery to a run it can see working. A raise that finds the run complete, or InProgress and last written less than `InProgressStaleAfter` (90 minutes) ago, or InProgress with no readable last write, submits nothing (`AlreadyEnqueued`); the run completes at most once (`RunRecorder.FinishAsync` never overwrites a complete run). What is not: two raises that both come before the first delivery creates the run row (or before it takes up a Failed run) submit two messages (Service Bus duplicate detection is off), and a run silent for the whole window is submitted again. Two deliveries of one run are then possible, and nothing leases a run (#4382: `RunRecorder.NoteExecutionStartedAsync` checks only that the row is InProgress), so the second can overwrite the first one's plan and both execute; the `sprk_event_intentkey` claim stops the same plan creating its Tasks twice, but two different plans (a rules release landing between the deliveries) can. The fix belongs to #4382, not here. **Accepted by uac-r2 (pass 2):** there is no submit dedupe; Service Bus duplicate detection is off and pinned off; the intent-key claim stops duplicate Tasks from one plan; #4382 owns the lease. The family id is not part of the run id, so the first delivery's family wins.
- **K2** The checks run only at raise time. Between the raise and the delivery a person with Write on the Action can change `sprk_eventtypecode` or `sprk_basedate` (the job re-reads the Action and cross-checks only its right link); `modifiedby` is not checked. **Accepted by uac-r2 (pass 1)**, tied to the open stamp field-security item (700 §8).
- **K3** The run id is computable from the Action and right ids: a person allowed to create `sprk_processingjob` rows can pre-create that row, and every raise then answers `run_untrusted` (visible: Warning plus the code to IP; deleting the row recovers). The job has the same property (uac-r2 access review F1).
- **K4** The user can lose access between IP's AppendTo check and the dispatch (or the job's delivery). The raise and the evaluation do not re-check (ruling 1b); the window is the length of the request (shape B) plus the queue latency.
- **K5** The unit test fake ignores column sets, so dropping a column from `IpActionEntry.ActionColumns` would not fail a test; the column list was checked by reading.
- **K6** `sprk_creatingactioncode` is not in SpaarkeMaster yet; until IP 062 adds it every raise answers `Unavailable`. No caller exists yet.
- **K7** A `Confirmed` raise after a completed run answers `AlreadyEnqueued` even if IP corrected the date; a correction is recalculation's (task 413), and IP must send it there.
- **K8** The ruling-2 test pins behaviour that already existed (it passes before this change by design); its seed (P) shows it fails when the link check is removed.
- K3 to K8 are accepted by uac-r2 (pass 1).
- **K9** (uac-r2 pass 1) `action_not_found` and `action_not_app_created` are distinct codes, so a code that reached a user would say whether an Action id exists. They stay in server logs (IP obligation 6).
- **K10** (uac-r2 pass 1) A deactivated right or filing type is accepted: the entry point reads neither row's `statecode`. Fine for the in-request gateway (IP has just written the Action for a right it checked); a sweep must check both (the amended sweep criterion (c)).
- **K11** (uac-r2 pass 1 F2-1, window corrected in pass 2) The staleness of an InProgress run is read from its `modifiedon` (every write moves it), or the first delivery's `EvaluatedAt` when that is later. `EvaluatedAt` alone was not enough: it is fixed by the first delivery, and a resumed Failed run keeps it, so a raise just after a Failed run was taken up would have judged a live run stale. `StoredRun` gained `ModifiedOn` and `RunRecorder` now reads `modifiedon`; nothing else reads it. The window is **90 minutes**: 15 minutes of back-off (`JobContract.RetryWindow`) plus 5 deliveries (`MaxDeliveryCount`) that can each hold the message for 15 minutes, the processor's 10-minute lock renewal (`ServiceBusJobProcessor`, `MaxAutoLockRenewalDuration`; `IpActionEntry.ProcessorLockRenewal`) plus the queue's 5-minute lock duration that a lock keeps after its last renewal (`infrastructure/bicep/modules/service-bus.bicep` line 41, `PT5M`; `IpActionEntry.QueueLockDuration`). Pass 1 used 10 minutes a delivery (65 in all), which missed the lock duration. The window bounds how long a message can still be held, not how long a handler runs: the SDK does not cancel a handler when its lock is lost, but by then the broker has redelivered the message, so a handler still running past it is the #4382 double execution, not something a longer window prevents. A longer window only delays the re-raise of a dead-lettered run; a shorter one could put a second delivery on a run whose message is still held.
- **K12** (accepted, uac-r2 pass 2) `modifiedon` is trusted: only `RunRecorder` writes the run row, and a person's edit makes the run `ForeignModified`, so the raise answers `run_untrusted` before staleness is read.
- **K13** (accepted, uac-r2 pass 2) A Failed resubmit does not loop: the raise submits once per call, and the job takes the Failed run up (it goes back to InProgress), so a later raise sees InProgress (not stale) or the run's new end state.
- **K14** (accepted, uac-r2 pass 2) `familyId` is not cross-checked against the right. A wrong family gives the run `FactsUnavailable` (the right is not found in it), like K7; IP is the trusted caller.
- **K15** (accepted, uac-r2 pass 2) Mutants U08 and U26 survived; uac-r2 judged them equivalent or fail-closed.

## uac-r2 pass 1 (at 1996ea26e5): CHANGES, no F1; all guards and pins held

- **F2-1, fixed:** an InProgress run was submitted again unconditionally, which put a second live delivery on it. It is now submitted again only when stale (K1, K11); otherwise `AlreadyEnqueued`. Failed is still submitted again. The staleness check's comment cites #4382.
- **F3-1, fixed:** must-fire controls for an async method and for a subclass-typed receiver and an interface bridge; the pin also asserts no interface and no BFF subclass (above).
- **F4-1, fixed:** K1 says what is guaranteed and cites #4382.
- **Item 4, done:** `IpActionEntry.cs` is off `NamingFiles` (above).
- **Notes:** K2 accepted (700 §8); K3 to K8 accepted; K9 and K10 new; the amended sweep criterion recorded.

**Pass 1 seeding** (same method: one break, the run red, the file restored byte-equal, md5 checked). V1 to V7: `IpActionEntryTests|ActionPlanEvaluatorTests` (67 tests). W1 to W7: `IpActionEntryCallerGuardTests|EngineRightStampGuardTests|EvaluateActionProducerGuardTests` (14 tests).

| Seed | Break | Red (and only these) |
|---|---|---|
| V1 | the live-InProgress branch removed (F2-1 undone) | 3: live run, no readable last write, recent first delivery |
| V2 | an unreadable last write treated as stale | 1: no readable last write |
| V3 | the window boundary `<` made `<=` | 1: stale at exactly the window |
| V4 | staleness from `EvaluatedAt` only (no `modifiedon`) | 2: live run (an old first delivery), no readable last write |
| V5 | `EvaluatedAt` ignored when later than `modifiedon` | 1: recent first delivery |
| V6 (`RunRecorder.cs`) | `modifiedon` dropped from the run read | 1: live run (its column check; the fake answers every column, K5) |
| V7 | the window hard-coded to 30 minutes | 1: the derivation pin |
| W1 | the scan reads the control only, not its nested types | 1: the controls test (async and lambda) |
| W2 | the async control's call removed | 1: the controls test |
| W3 | the subclass-receiver control's call removed | 1: the controls test |
| W4 | the interface bridge's call removed | 1: the controls test |
| W5 (src) | `IpActionEntry` implements an interface | 1: the allow-list pin |
| W6 (src) | a BFF subclass of `IpActionEntry` | 1: the allow-list pin |
| W7 (src) | `IpActionEntry` names `EngineEventColumns.EngineRightReadColumns` again | 1: the 411c condition 4 source pin |

## uac-r2 pass 2 (at 92371bea01): CHANGES, no F1; all access rulings hold

- **F2, fixed:** the delivery bound now adds the queue's 5-minute lock duration to the processor's 10-minute renewal (15 minutes), so the window is 90 minutes (K11). Named constants `ProcessorLockRenewal` and `QueueLockDuration` cite their sources (the processor's value is inline, and the queue's is in bicep, so neither is reachable as a constant).
- **F3, fixed:** the Action read's column list is tested: the `sprk_event` retrieve must ask for `createdby`, `createdonbehalfby`, `statecode`, `sprk_basedate`, `sprk_regardingipright`, `sprk_eventtypecode` and every entry of `EngineRightReadColumns` (seed U25 now red).
- **F3, fixed:** the IL pin on `ClaimsEngineReadColumns` (above; seed A03 now red).
- **F4, fixed:** the class remarks and the repeat-raise test's display name say both deliveries can execute and the intent-key claim stops the same plan creating Tasks twice (#4382).
- **F4, fixed:** the amended sweep criterion (a), (b), (c) is in the class remarks and at `AllowedCallers` in `IpActionEntryCallerGuardTests`.
- **Notes:** K1 accepted as written; K12 to K15 new and accepted.

**Pass 2 seeding** (same method). X1, U25, U26b: `IpActionEntryTests|ActionPlanEvaluatorTests` (68 tests). A03, Y1 to Y3: the three ArchTest classes (16 tests).

| Seed | Break | Red (and only these) |
|---|---|---|
| X1 | the delivery bound without the queue lock duration (pass 1's 65 minutes) | 1: the derivation pin |
| U25 | `createdonbehalfby` dropped from the Action read (uac-r2's surviving mutant) | 1: the Action column test |
| U26b | `statecode` dropped from the Action read | 1: the Action column test |
| A03 (src, `EngineEventWriter.cs`) | a type building a write dictionary from `ClaimsEngineReadColumns` (uac-r2's surviving mutant) | 1: the read-set IL pin |
| Y1 | the method control's read removed | 1: the read-set controls test |
| Y2 | the static-initializer control's read removed | 1: the read-set controls test |
| Y3 | the lambda control's read removed | 1: the read-set controls test |

## Gates

All run in the t412 worktree at 29117bc727 (code) on 2026-12-16.

| Gate | Result |
|---|---|
| `dotnet format whitespace --folder --verify-no-changes` on every changed .cs file | exit 0 |
| BFF build `-warnaserror --no-incremental` | 0 warnings, 0 errors |
| Unit test project build | 0 warnings, 0 errors |
| Filtered unit run `Evaluate\|ActionPlan\|IpAction\|Producer\|Recalc` | 980 / 980 |
| `IpActionEntryTests` + `ActionPlanEvaluatorTests` | 61 / 61 |
| Seam `Sprk.Bff.Api.Tests.Seam.Rules` | 62 / 62 |
| Full ArchTests | 3543 / 3543 (also at 13f1d318b6) |
| Full unit suite (background, once) | 66,927 passed, 1 failed, 47 skipped (66,975; 34 m 25 s). The failure is `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId`, the known load flake; the class re-run alone passes 55 / 55 |
| Publish size (linux-x64, framework-dependent, `Compress-Archive` Optimal) | base 57a6971456: 45,551,705 B; head 29117bc727: 45,555,574 B; delta +3,869 B (about +3.8 KB). Total about 45.6 MB, under the 55 MB review line |
| Packages | none added or changed, so no new CVE |

**uac-r2 pass 1 gates** (at ec8ca7960b, 2026-12-16):

| Gate | Result |
|---|---|
| `dotnet format whitespace --folder --verify-no-changes` on the changed .cs files | exit 0 |
| BFF build `-warnaserror --no-incremental` | 0 warnings, 0 errors |
| Unit test project build | 0 warnings, 0 errors |
| Filtered unit run `Evaluate\|ActionPlan\|IpAction\|Producer\|Recalc` | 986 / 986 |
| `IpActionEntryTests` + `ActionPlanEvaluatorTests` | 67 / 67 |
| Seam `Sprk.Bff.Api.Tests.Seam.Rules` | 62 / 62 |
| Full ArchTests | 3543 / 3543 (the new checks are inside the existing facts) |

**uac-r2 pass 2 gates** (at ec97426cf2, 2026-12-16):

| Gate | Result |
|---|---|
| `dotnet format whitespace --folder --verify-no-changes` on the changed .cs files | exit 0 |
| BFF build `-warnaserror --no-incremental` | 0 warnings, 0 errors |
| Unit test project build | 0 warnings, 0 errors |
| Filtered unit run `Evaluate\|ActionPlan\|IpAction\|Producer\|Recalc` | 987 / 987 |
| `IpActionEntryTests` + `ActionPlanEvaluatorTests` | 68 / 68 |
| Seam `Sprk.Bff.Api.Tests.Seam.Rules` | 62 / 62 |
| Full ArchTests | 3545 / 3545 (two new facts: the read-set pin and its controls) |

## Update 2026-12-17 (#4386): the stale-window constants are now pinned

The known limit in K11 (the 10-minute renewal and the 5-minute lock duration were restated as literals, so a change at either source failed no test) is closed. `tests/Spaarke.ArchTests/IpActionEntryStaleWindowSourcePinTests.cs` reads `MaxAutoLockRenewalDuration` from `ServiceBusJobProcessor.cs` and the `lockDuration` of the `queues` loop in `service-bus.bicep` and asserts they equal `IpActionEntry.ProcessorLockRenewal` and `QueueLockDuration`. Details and seeding table: `fixes-2026-12-17.md`.

## #4382 run lease (2026-12-17)

Branch `work/spaarke-rules-engine-r1-runlease`. K1 and K11 above cite #4382 as the open lease; this section records the fix. The text above is left as written at the time.

**Fix.** `RunRecorder.NoteExecutionStartedAsync(state, resumesStoredPlan, ct)` now refuses (`RunWriteOutcome.Superseded`, nothing written) when the STORED run already shows execution began, as well as when it is not InProgress. "Began" is one shared predicate, `RunRecorder.ExecutionBegan(RulesRunState)` (an Execution whose state is not `NothingToExecute`), moved from the handler's private `ExecutionBegan`; the handler and `InteractiveRulesService` both call it. The stored state is the one `ReadAsync` parses from `sprk_result` inside `WriteGuardedAsync`, so the decision and the write stay under the same row-version conditional update: a start that lands between this delivery's read and its write changes the version, the re-read sees it, and this delivery is refused. A stored result that does not parse as a run is refused too (fail closed: Superseded, nothing written, no execution; the next delivery's `StartAsync` then refuses the row as tampered, `Verify` "unreadable").

**The resume exception (a design point the brief did not foresee).** The brief assumed `ResumeStoredPlanAsync` never calls `NoteExecutionStartedAsync`; it does (through `ExecuteAsync`), and so does the interactive commit that takes up a run whose earlier commit failed mid-execution. A plain "began → refuse" guard would have stopped every redelivery after a crash or a partial failure (7 existing resume tests and 1 interactive test go red, seeds S3/S4). So the caller says whether it resumes the stored plan: `resumesStoredPlan: true` from `ResumeStoredPlanAsync` and from a commit that took up a began run (`RunRecorder.ExecutionBegan(state)` before the commit overwrites the marker), `false` from a fresh evaluation. A resume is written over a began run only while the stored plan hash is still the one it resumes. A fresh evaluation is never written over a began run, even when its plan hash is the same.

**Callers checked.**
- `EvaluateActionJobHandler.ExecuteAsync` (first execution and resume): on Superseded it logs (`RunSuperseded`, ids only; wording now "is no longer open, or another delivery began executing it") and returns Success without executing. The run's plan belongs to the delivery that wrote the start, or to its redelivery, which resumes the stored plan.
- `InteractiveRulesService.CommitAsync`: on Superseded it returns `RunConflict()` (409, "cannot take this commit. Preview again."), which stays true. The interactive pass key (`interactive`) is not the job's (`evaluate`), so a job delivery never shares a run with a commit; the case that now gets 409 is two concurrent commits of one run where the other wrote its start first. Before, both executed and the claims made the second a no-op.
- `IpActionEntry`: the InProgress-not-stale check stays as it is (a second delivery would now evaluate for nothing); the comment and the class remarks say the recorder refuses a second execution start.
- `RunRecorder.WriteGuardedAsync` shared Superseded log: now "({Status}) does not take this delivery's write (completed, failed, or executing under another delivery)", since an InProgress run can now refuse.

**Tests.** New `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Evaluation/RunExecutionLeaseTests.cs` (recorder: a began run refuses a fresh start for Started/Executed/Failed/NotExecuted, the same plan without resuming, a resume of another plan, an unreadable stored result, and a start that races another start through the row version; must-not-fire: no execution and NothingToExecute are written, and a resume of the stored plan is written; job: two live deliveries that both evaluated, with a release applied between them, execute once and the other returns success; the stored plan stays the executing delivery's). `InteractiveRulesServiceTests`: a commit whose run another commit began executing after this one took it up → 409 run_conflict, executor called once (by the other commit). `IpActionEntryTests`: one display name reworded (behaviour unchanged).

**Seeding** (each break in real code, the run red, the file restored byte-equal; md5 checked after every seed):

| Seed | Break | Red |
|---|---|---|
| S1 | guard back to `Status == InProgress` only (no `MayStartExecution`) | 11: every new must-fire (9 recorder cases, the job test, the interactive test) |
| S2 | resume exception ignores the stored plan hash | 1: `Resuming_another_plan_than_the_stored_one_is_superseded` |
| S3 | `ResumeStoredPlanAsync` passes `resumesStoredPlan: false` | 7 existing resume tests (crash resume, partial resume, final-delivery flag, the 411-pre zone tests) |
| S4 | the interactive commit passes `resumesStoredPlan: false` | 1: `Commit_WhenTheExecutorFails_LeavesTheRunOpen_AndTheNextCommitFinishesIt` |
| S5 | `ExecutionBegan` counts `NothingToExecute` as begun | 1: the must-not-fire `NothingToExecute` case |

**Known limits.**
- **L1** Two deliveries that both RESUME the same stored plan (two redeliveries of a crashed run, or a commit re-tried while another commit of the same plan is still running) can both execute it. Both run the same plan, so the intent-key claims stop duplicate Tasks; the lease forbids only a second, different plan.
- **L2** A delivery refused by the new guard returns Success, so its message is completed. The delivery that wrote the start owns the run; if it then dies with its own message already settled, the run stays InProgress with the marker until it is re-raised (for IP's Actions: `IpActionEntry` after `InProgressStaleAfter`); a re-raise resumes the stored plan. This is the brief's choice (return Success on Superseded); a retryable outcome instead would trade this for L1-style concurrent resumes.
- **L3** A second commit that loses the race gets 409 run_conflict where it used to get the committed result. The user previews again and the next commit resumes or finds the run complete.
- §11: no new surface. `ExecutionBegan` moved from a private handler method to an internal static on `RunRecorder`; `NoteExecutionStartedAsync` gained a parameter (2 callers, both updated; no test double overrides it).

**Gates** (2026-12-17):

| Gate | Result |
|---|---|
| `dotnet format whitespace --folder --verify-no-changes` on the 7 changed .cs files | exit 0 |
| BFF build `-warnaserror --no-incremental` | 0 warnings, 0 errors |
| Unit `FullyQualifiedName~Services.Rules` | 2299 / 2299 |
| Full ArchTests | 3552 / 3552 |

## uac-r2 pass 1 fixes (2026-12-17)

uac-r2 reviewed the #4382 branch at 80d09d1d18: CHANGES. The start-write guard was sound; the other run writes could still bypass the lease. The sections above are left as written.

**F1, fixed.** `FinishAsync` (guard `!IsComplete`) and `NoteAttemptFailureAsync` (guard `InProgress`) now also require `RunRecorder.MayOverwriteBegunRun(stored, state)`: when execution began on the STORED run, the write passes only if `state` began too and carries the stored plan hash (`ExecutionBegan(state) && state.PlanHash == stored.PlanHash`). A delivery B that read the run before delivery A wrote its marker (and then ran `ResetForAttempt`) can no longer (a) erase A's plan, hash and execution with a retryable pre-execution failure, (b) write Completed/NothingToExecute over A's run so that A's partial-failure write is then refused and its remaining intents never run, or (c) drop the plan with a terminal failure. A's own writes, a resume's (its state is the stored one) and a plan-lost failure (stored state, stored hash) still pass. `FailAsync` and `FailOpenRunAsync` Superseded logs now read "another delivery completed the run or began executing it".

**Every RunRecorder write that takes a state (decision for each).**

| Write | Decision |
|---|---|
| `NoteExecutionStartedAsync` | Already guarded (first pass): began → refused unless `resumesStoredPlan` and the stored hash. Unchanged. |
| `FinishAsync` | F1 rule added. Covers the handler's `CompleteAsync`, `FinishFailedAsync` (from `FailAsync` and `FailOpenRunAsync`), the facts-unavailable finish, the interactive commit's finish and plan-too-large finish, and `CompleteConfirmationAsync` (a confirmation row never has an execution, so the rule never fires there). |
| `NoteAttemptFailureAsync` | F1 rule added (job `FailAsync`, interactive commit). |
| `MarkTamperedAsync` | Unchanged, as uac-r2 ruled (the row is not trusted; the payload's seed is written). |
| `StartAsync` create | No change: it writes only when no row exists. |
| `StartAsync` → `ResumeAsync` (a Failed run back to InProgress) | No change: it writes the STORED state back (status and error code only change), never the caller's, so a begun run keeps its plan. |
| `BeginConfirmationAsync` | No change: it is `StartAsync` on a confirmation row. |

**F3, fixed (test).** `A_fresh_delivery_with_the_same_plan_hash_does_not_execute`: B evaluates, A evaluates the same inputs (same release, as-of and instant, so the same plan hash), writes its start and executes between B's read and B's write; the executor is called once. Mutant M3 (`resumesStoredPlan: true` on the fresh path) is red on it (N4 below). The same hash is shown by M3 itself: B's write passes only when the hashes are equal.

**K-1, fixed.** `WriteGuardedAsync(readsState: true)` for the three writes that read the stored state: an intact row whose result does not parse as a run is Superseded and logged at Warning, event `RulesEvaluationEvents.RunStateUnreadable` (50516), code `RunRecorder.StateUnreadableCode` = `rules.run.state_unreadable`, ids only. Before, the start write returned Superseded at Information with the generic text, and Finish/NoteAttemptFailure wrote over it.

**Tests** (`RunExecutionLeaseTests`, 42 cases): F1 must-fire, 12 cases (B's state reset, another plan not started, the same plan not started, nothing to execute; each written by attempt failure, terminal failure and Completed). Nothing is written, and A's plan hash, execution and status stay. F1 must-not-fire: A's own attempt-failure, failure and completion writes, a resume's attempt failure and completion, a plan-lost resume's failure, and a reset delivery's writes on a run that has not begun. K-1: all three writes log Warning with the code, and no generic Information log. Job (a): B's facts read faults after A executed partially; B returns success, and A's plan, hash, execution (Failed) and error code are kept. Job (b): B evaluates zero intents while A executes (gated). B's Completed write is refused (the run stays InProgress with A's marker), A's partial failure is written and retried, and A's redelivery resumes A's plan (the remaining intents run) and completes the run with Execution Executed and A's hash. Before the fix the run ended Completed/NothingToExecute, A returned Success and the remaining intents never ran (N1 red on this test). Job F3: see above.

**Seeding** (each break in real code, the run filtered to the lease, handler and interactive tests (173), the file restored byte-equal; md5 checked after every seed):

| Seed | Break | Red |
|---|---|---|
| N1 | `FinishAsync` guard back to `!IsComplete` | 9: the 8 finish must-fire cases and job (b) |
| N2 | `NoteAttemptFailureAsync` guard back to `InProgress` | 5: the 4 attempt-failure must-fire cases and job (a) |
| N3 | rule drops `ExecutionBegan(state)` (hash only) | 3: the same-plan-not-started cases |
| N4 (M3) | fresh path passes `resumesStoredPlan: true` | 1: the F3 job test |
| N5 | unreadable state logged at Information | 3: the K-1 cases |
| N6 (must-not-fire control) | rule refuses every write over a begun run | 26: the 6 own/resume must-not-fire cases, the job tests, the existing resume, plan-lost, null-executor and interactive tests |

**K-3, L2 restated.** L2 above overstated the window. A refused delivery returns Success, but the executing delivery's own message is still live: it settles on that delivery's own outcome, and a failure it writes is retried (resume). The run is left InProgress with its marker and no live message only when that delivery's FINAL failure write itself faults (`FailAsync` returns a retryable Failure on the final delivery, so the message dead-letters). That predates #4382. IP's Actions are re-raised by `IpActionEntry` after `InProgressStaleAfter`. Runs from other producers have no stale-run sweep: their run stays InProgress until a re-drive from the dead-letter queue, which resumes the stored plan.

**K-4.** uac-r2 is filing an issue: `TryReadPayload` accepts a job pass key of `interactive`. Not fixed here.

**Gates** (uac-r2 pass 1 fixes, 2026-12-18):

| Gate | Result |
|---|---|
| `dotnet format whitespace --folder --verify-no-changes` on the 3 changed .cs files | exit 0 |
| BFF build `-warnaserror --no-incremental` | 0 warnings, 0 errors |
| Unit `FullyQualifiedName~Services.Rules` | 2327 / 2327 |
| Full ArchTests | 3552 / 3552 |
