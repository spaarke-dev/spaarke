# Task 412: the IP action entry point (`IpActionEntry`)

Branch `work/spaarke-rules-engine-r1-t412` (worktree `spaarke-wt-rre-t412`), from master 57a6971456. Nothing pushed, nothing live, no Api/Mcp change. The IP side (its raise path, the `sprk_ipfilingtype_ref.sprk_creatingactioncode` column, the creating Action writer) is not on master; this task builds against the contract below and mocks IP in tests.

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
   - **Dedupe.** The run id is `RunRecorder.RunIdFor(Action, right, "evaluate")` and the job's idempotency key is derived from it, so the job evaluates the Action once however often it is delivered. The entry point reads that run row (app-only): a trusted run (`RunRecorder.IsTrustedRunOf`) that is **complete** → `AlreadyEnqueued`, nothing submitted; a trusted run that is Failed or still InProgress → submitted again (review F1: the job takes such a run up, so a raise is never lost to a run whose deliveries ran out or whose message dead-lettered); a row there that is not the Action's trusted run (a person's row or edit, a row marked tampered, another job type) → `run_untrusted`, nothing submitted; no row → submitted. No new Dataverse column.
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

No BFF method outside `AllowedCallers` references `IpActionEntry.RaiseAsync` (IL scan: a call, a method group or a call inside a lambda). The list is **empty** in 412. It will hold exactly one pinned caller, added by IP 062 with uac-r2's review: IP chose shape B, so the expected entry is `Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway` (it does not exist on master, so it is named in the doc comment only). A future re-raise-only sweep needs its own entry, reviewed by uac-r2. Must-fire controls: a direct call, a method group, a lambda. Must-not-fire: the entry point itself, a `nameof`, and test callers (the scan reads the BFF assembly only).

`EvaluateActionProducerGuardTests`: `IpActionEntry` is the second producer in `Producers`, armed (found creating the job and the payload); the doc comment says how it meets the "a producer for a person's Action checks the right as the user" rule (by IP's pre-write check plus this caller pin).

`EngineRightStampGuardTests` (S2 source pin): the new file is on its reviewed list because it selects `EngineEventColumns.EngineRightReadColumns` so `ClaimsEngine` can see `sprk_engineright` and refuse an engine row; it never writes it. **uac-r2 review item.** The S2 engine-stamp, engine-right and type-bind pins pass; nothing new writes an engine column (the entry point writes nothing at all).

## IP obligations (IP 062)

1. Check AppendTo on the right AS the acting user BEFORE writing the Action, and test the order (no Action is written when the check fails; the raise is never called when the write fails).
2. Write the Action app-only: `createdby` the application, `createdonbehalfby` empty, no origin 5, no engine stamps, no `sprk_engineright`, no `sprk_eventtype_ref`; with the dotted type code from the filing type's `sprk_creatingactioncode`, a date-only base date and `sprk_regardingipright`. Filed so the ownership resolver finds an owner (else the job's run fails `rules.run.owner_refused`, retried).
3. Pass `actingUserId` (the user checked); null only from the re-raise sweep.
4. Add the `sprk_creatingactioncode` column to `sprk_ipfilingtype_ref` (SpaarkeMaster) and seed it. Until it exists every raise answers `Unavailable` (K6).
5. Add `RulesEngineIpGateway` to `IpActionEntryCallerGuardTests.AllowedCallers` in the 062 PR, with uac-r2's review.
6. Treat `Unavailable` as retryable and `Refused` as final (log the code; it is ids-only).

**Carrier (coordinator relay, 2026-12-16).** There is no outbox. IP uses the ADR-004 job queue (shape A) or a direct in-request call (shape B); uac-r2 prefers B and IP chose B (`RulesEngineIpGateway`). Recorded:
- Under B, a raise failure after the Action write does not deny the right's write; it is logged with a code.
- The safety-net sweep may only RE-RAISE existing app-created (`createdonbehalfby` null) Actions that have no trusted run. It never creates Actions (G5); rights with no Action are only reported. It must not choose candidates by `createdby = app` alone (review K2: an app-created Action a person made through a BFF seam looks the same), and it gets its own caller-pin entry.
- K: a crash between the commit and the raise loses the raise until the re-raise sweep exists.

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
| Q | every trusted run answered AlreadyEnqueued (review F1 undone) | 2: Failed run, InProgress run |
| R | `EngineTaskRow.IsAppCreated` (also requires `sprk_createdbyperson` empty) | 1: the creator-person must-not-fire |
| S | the recorder's refusal answered Unavailable | 1: foreign row of another job type |
| T (ArchTest) | a stray BFF file taking `RaiseAsync` as a method group | 1: the caller pin |
| U (ArchTest, test-side) | `IpActionEntry` removed from `Producers` | 1: the producer pin (it sees the new producer) |

Every must-not-fire stayed green in every seed (trimmed codes, the creator-person stamp outside R, the existing ruling (b) tests outside P).

## Adversarial pass (adversarial-reviewer, Opus, one full pass over 57a6971456..13f1d318b6)

- **F1, fixed (29117bc727):** a trusted run in Failed (or left InProgress) answered `AlreadyEnqueued`, so a raise could never recover a run whose deliveries ran out. Now only a complete run is `AlreadyEnqueued`; the others are submitted again. Tests: Failed (then completed by the job, then `AlreadyEnqueued`) and InProgress.
- **F2, fixed (29117bc727):** untested branches: the recorder's refusal of a foreign row of another job type, a run marked tampered, and the `sprk_createdbyperson` must-not-fire. Tests added.
- **F2, fixed (this notes file):** the class remarks cited this file before it existed.
- Re-check scope: the fix diff and its callee (`RunRecorder.IsComplete`, `StartAsync`'s take-up of a Failed run); the affected suites re-run.

## Known limits

- **K1** Two raises before the run completes submit two messages (Service Bus duplicate detection is off). The job takes both deliveries as one run; effects happen once (the executor's claims are keyed on intent ids), as for `CompletionActionEnqueuer`. The family id is not part of the run id, so the first delivery's family wins.
- **K2** The checks run only at raise time. Between the raise and the delivery a person with Write on the Action can change `sprk_eventtypecode` or `sprk_basedate` (the job re-reads the Action and cross-checks only its right link); `modifiedby` is not checked. Not required by the contract; **flagged to uac-r2**.
- **K3** The run id is computable from the Action and right ids: a person allowed to create `sprk_processingjob` rows can pre-create that row, and every raise then answers `run_untrusted` (visible: Warning plus the code to IP; deleting the row recovers). The job has the same property (uac-r2 access review F1).
- **K4** The user can lose access between IP's AppendTo check and the dispatch (or the job's delivery). The raise and the evaluation do not re-check (ruling 1b); the window is the length of the request (shape B) plus the queue latency.
- **K5** The unit test fake ignores column sets, so dropping a column from `IpActionEntry.ActionColumns` would not fail a test; the column list was checked by reading.
- **K6** `sprk_creatingactioncode` is not in SpaarkeMaster yet; until IP 062 adds it every raise answers `Unavailable`. No caller exists yet.
- **K7** A `Confirmed` raise after a completed run answers `AlreadyEnqueued` even if IP corrected the date; a correction is recalculation's (task 413), and IP must send it there.
- **K8** The ruling-2 test pins behaviour that already existed (it passes before this change by design); its seed (P) shows it fails when the link check is removed.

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
