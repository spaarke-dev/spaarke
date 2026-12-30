# Task 062 — engine seam: working notes

## Decisions settled at 062 start (2026-12-16)

**Transport (OQ-1, settled 2026-12-13).** In-process seam. The raise goes through the outbox (ADR-047) after commit, at least once, with an idempotency key.

**When IP raises a creating Action.**
- `CREATED`: a right is created through the single-right path with `sprk_filingdate` or `sprk_nationalphaseentrydate` set.
- `CONFIRMED`: one of those dates is set on a right for the first time.
- Never for a Planned right that has only `sprk_targetfilingdate` (Helios R-22).
- Never on a migration import.
- Wizard members are Planned at completion, so they raise nothing until their date is set (037 b4).

**The entry point (rules-engine-r1, its task 412, proposed).**
- `Sprk.Bff.Api.Services.Rules.Evaluation.IpActionEntry`, scoped.
- Signature: `RaiseAsync(Guid actionEventId, Guid rightId, Guid? familyId, IpActionTrigger trigger, Guid actingUserId, CancellationToken ct)`.
- Result: Enqueued / AlreadyEnqueued / Refused(code).
- The engine picks the pass (the default "evaluate") and creates the job; IP passes no PassKey or AsOfDate. "ipmember" gets no new uses.
- The entry point re-reads the Action app-only and refuses unless:
  - its type code matches the right's filing type code;
  - its right is `rightId`;
  - it is not engine-stamped;
  - it was created by the app identity with `createdonbehalfby` null.
- The entry point reaches this branch through master: 412, then master is merged here. Until then, 062 builds everything behind `IIpRulesEngineGateway` without the call.

**uac-r2 ruling 1, the as-user check (via rules-engine, 2026-12-16).**
- (a) Check AppendTo on the right as the acting user, in the request, before the Action or the outbox row is written. A denied or unknown right fails closed, writes nothing, and both look the same to the caller (NFR-01). A test shows the order.
- (b) The outbox row carries `ActingUserId`. The engine logs and records it (ids only) and never impersonates.
- (c) Only IP's after-commit outbox dispatcher may call `RaiseAsync`. The 062 PR adds the dispatcher to 412's caller pin, and uac-r2 reviews that change.
- (d) `IpCreatingActionWriter` creates the Action app-only, with `createdonbehalfby` null.
- K: access lost between the check and the dispatch still runs; the Action was authorized when written.

**uac-r2 ruling 2, the pass.** Every IP raise uses the default evaluate pass. Recalculation re-evaluates on the run's recorded right and refuses `right_changed`.

**The Action's fixed body** (rules-engine, 2026-12-16; the evaluate job reads `sprk_eventtypecode`, EvaluateActionJobHandler.cs:183/:1063, ActionPlanEvaluator.cs:165/:257):
- `sprk_eventtypecode`: the filing type's `sprk_creatingactioncode`, the dotted catalog code (see Q4 below).
- `sprk_basedate`, date only: `sprk_filingdate` for FILING, `sprk_nationalphaseentrydate` for NATIONAL_PHASE_ENTRY.
- `sprk_regardingipright`: the right.
- Never written: origin 5, the four engine stamps, `sprk_engineright`, `sprk_eventtype_ref`, and any assignee, owner, access or landing column. The owner comes through `RecordOwnershipResolver`.

**The code column.**
- `sprk_ipfilingtype_ref.sprk_creatingactioncode`: string, max 50, Spaarke reference data that firms can't edit.
- Read from the right as `sprk_ipright.sprk_filingtypeid` → `sprk_creatingactioncode`.
- Empty means no Action; log a reason code.
- The list waits on rules-engine's Q4 answer. Seed and DEV apply need the owner's OK.

## Q4 answer (rules-engine-r1, 2026-12-16; docketing policy, its owner informed)

- **Codes are dotted catalog codes** (rule.schema.json:257; GENERIC.json:14, :21; FactTaxonomy.cs:40-48). Both `sprk_creatingactioncode` and the Action's `sprk_eventtypecode` hold them:
  - `ASSET.FILING.RECORDED`
  - `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`
- **Raise for every filing type with its own base date; rules filter on `asset.filingType.code`.**
  - `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` (6): US-PAT-NS, XX-PAT-NP, XX-UM-NP, EP-PAT-EPCT, XX-PAT-REGPCT, XX-UM-REGPCT.
  - Empty, no Action: EP-PAT-UP only.
  - `ASSET.FILING.RECORDED`: every other type (43), including XX-DES-HD, XX-TM-MD, XX-PAT-VAL, XX-SPC, GB-TM-COMP and GB-DES-REREG.
- **Base date:** the right's own `sprk_filingdate` (FILING) or `sprk_nationalphaseentrydate` (NPE). For derived types (VAL, MD, HD, COMP, REREG), `sprk_filingdate` must be the date their deadlines run from. IP's data model decides this; check what the forms and the wizard put there, and tell rules-engine if it isn't the inherited filing date.
- Seed on this basis. The DEV apply needs the owner's OK at the time.

## Open

- Check the derived-type base-date semantics (VAL, MD, HD, COMP, REREG) against the IP data model.

## Code map findings (2026-12-16)

- **The ADR-047 outbox can't carry the raise.** It is `sprk_notificationoutbox`, per-user notification rows (`Services/Notifications/OutboxService.cs:114`), with no change-set hook, idempotency key or handler registry. OQ-1's wording was wrong. The after-commit, at-least-once mechanism is ADR-004 (`JobSubmissionService.SubmitJobAsync` plus `IJobHandler`; pair to copy: `IpFamilyWizardService.cs:956` → `IpWizardRunCompletionJobHandler`). Told rules-engine-r1 and uac-r2. The owner chooses the shape (A: a new IP job calls RaiseAsync; B: the request calls RaiseAsync directly).
- **Create:** `POST /api/v1/child-records/{table}` → `RecordCreationService.CreateAsync` (:148). Its internal after-create steps (`RunPostCreateRulesAsync` :2520, `AfterCreateAsync` :2691) can roll back the row. The only point after the commit is `ChildRecordEndpoints.cs:414-422` (it returns Created).
- **Update:** ~~The dates arrive through the generic `PATCH /child-records/{table}/{id}`; CONFIRMED is raised there.~~ **Corrected at build:** that route refuses `sprk_ipright` (not in `RefileTables`), and no BFF route writes a right's base dates. Contract §2.1 defines CONFIRMED as a move Planned → Pending, which goes only through `PATCH /api/ip/rights/{id}/stage` (`IpStageChange`), so CONFIRMED is raised there (see Build).
- **EngineEventCreator** needs a source Action (`BodyOf` throws on an empty SourceActionId) and is pinned to Rules/Execution. IP writes its own Action through the record create path, without EngineRoute.
- There is no "K3" function on the engine side. The entry point's refusals (not engine-stamped, app identity, createdonbehalfby null, type code and right match) are what the IP Action must satisfy.
- EvaluateActionProducerGuardTests is not on this branch; CompletionActionEnqueuer is.

## uac-r2 on the corrected carrier (relayed by rules-engine-r1, 2026-12-16)

- A and B both acceptable; uac-r2 and rules-engine prefer B. The owner's choice is pending.
- 1(b): ActingUserId travels in the raise. 412's signature now takes `Guid? actingUserId`; null means the sweep is the caller.
- 1(c): exactly one pinned caller.
  - Under B: the IP raise service, called in the request strictly after the as-user check and the Action write.
  - Under A: the job handler.
  - 412 lands with an empty allow-list. The 062 PR adds the one entry, with must-fire controls; uac-r2 reviews it.
- 1(e): no second check inside RaiseAsync.
- Under B, a raise failure after the Action write never changes the right write's result. It is logged with ids and a code.
- Sweep condition (G5), applies to any later sweep:
  - It may only re-raise existing app-created Actions (createdonbehalfby null) with no trusted run, through RaiseAsync with a null user, logged with "sweep" as the actor.
  - It must never create an Action. Rights with a base date and no Action are reported (ids and count) for a person to act on.
  - A sweep that creates Actions needs its own ruling first.
- K, accepted: a crash between the commit and the raise loses the raise until the re-raise sweep exists.

## Owner decision (2026-12-16)

- **B**: IP calls the engine in the request, after the as-user check and the Action write. No new IP job. A failed raise is logged (ids and code) and never changes the right write's result.
- Pinned caller of IpActionEntry.RaiseAsync: `Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway` (the engine-backed implementation of IIpRulesEngineGateway). It arrives once 412 is on this branch.
- The re-raise sweep is a follow-up, under uac-r2's G5 condition.

## Build (2026-12-16, branch ip-r1/task-062)

### What was built

- Seam: `IIpRulesEngineGateway.RaiseCreatingActionAsync` (`src/server/api/Sprk.Bff.Api/Services/Ip/Engine/IIpRulesEngineGateway.cs:58`); `NoEngineGateway` default (`Engine/NoEngineGateway.cs:10`), returns `ip_engine.none`, one "rules engine seam: none" line when built; registered with TryAdd (`Infrastructure/DI/IpModule.cs:65`).
- Writer: `IpCreatingActionWriter.WriteAsync` (`Engine/IpCreatingActionWriter.cs:100`): app-only sprk_event, body exactly sprk_eventtypecode / sprk_basedate / sprk_regardingipright / sprk_eventname + resolver owner (ForChild). Id from (right, trigger, Action type code) (`:162`). Pattern: IpWizardLinkWriter, not RecordCreationService (its `PreChosenId` takes only fresh ids, and a new `ForSystem` caller is barred while #4107 is open).
- Raiser: `IpCreatingActionRaiser` (`Engine/IpCreatingActionRaiser.cs:50`), decision `Decide` (`:105`: the trigger, only when the code's base date is set), `AfterCreateAsync` / `AfterConfirmAsync` (`:134`, `:139`), `RaiseAsync` (`:142`): right reloaded app-only → AppendTo as acting user → writer → gateway with the acting user's id.
- CREATED hook: `Api/ChildRecordEndpoints.cs:423` (after a child-record create of sprk_ipright, before `Results.Created`).
- CONFIRMED hook: `Services/Ip/IpStageChange.cs:270` (after the committed routine move, before 204) when `LeavesPlanned` (`:302`): stored lifecycle Planned, new lifecycle neither Planned nor Closed. `AfterStageMoveHookAsync` (`IpCreatingActionRaiser.cs:260`) takes the route's acting user (WhoAmI on the caller's client when the route did not ask) and the caller's token (`ConfirmedRaise`, `IpStageChange.cs:295`, wired in `Api/Ip/IpEndpoints.cs:149`). The non-routine close (`CommitIpCloseAsync`) returns before this point and raises nothing. Both hooks catch every fault and log a code with ids.
- Column: `sprk_ipfilingtype_ref.sprk_creatingactioncode` in `scripts/Set-IpReferenceSchema.ps1:110`, SpaarkeMaster `Entity.xml:488`, seed (43 FILING, 6 NPE, EP-PAT-UP null), `docs/data-model/sprk_ipfilingtype_ref.md`. Not applied to any environment.
- Stub engine (tests only): `tests/integration/data-mutation/Ip/StubRulesEngine.cs`.
- Guard: `tests/Spaarke.ArchTests/IpCreatingActionWriterGuardTests.cs` (the writer's one caller; the writer's and the raiser's Dataverse members; the raiser's entry points: `AfterCreateHookAsync` only from `ChildRecordEndpoints.CreateAsync`, `AfterStageMoveHookAsync` only from `IpStageChange.ApplyAsync`, each instance entry only from its hook); census entry in `RecordOwnerAssignmentCensusTests.cs` (Routed).

### Verification

- Publish size (CLAUDE.md §10 / NFR-01): `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent linux-x64, Release, Compress-Archive Optimal, PDBs included, each from a clean `git archive` export of the commit: base 3874e00e5e 43.56 MB (45,680,179 B), head 43.58 MB (45,693,671 B), delta +13,492 B (+0.01 MB). No package added or upgraded, so no new CVE surface.
- Tests: `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip` 9785 passed / 0 failed / 10 skipped (before the landing-column fix c87de10837; after it the 49 task-062 tests pass). Full `Spaarke.ArchTests` 3628 / 3628. Fail-before shown: the route tests (2 of 4 fail with the hooks reverted), the census (061 + 146 fire without the entry), the 029d guard (fired on the first raiser, fixed). `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors; `dotnet format whitespace` clean on the changed files. No Pester suite exists for Set-IpReferenceSchema.ps1 (AST parse: 0 errors). **After the CONFIRMED move to the stage route:** `~Ip` 9791 passed / 0 failed / 10 skipped; full `Spaarke.ArchTests` 3631 / 3631; the stage-route raise tests fail before the hook (3 of 10) and pass after. Publish size not re-measured for this change (no package; a few KB of IL).

### Known limits

- A right created outside Planned without a base date, whose date is later typed on the MDA form (a direct Dataverse save), raises no Action: no BFF route sees that save, and the re-raise-only sweep (uac-r2 G5) cannot create one. ~~A create outside Planned is admitted with no filing date~~ (superseded by the owner decision 2026-12-17: a BFF create straight into an active stage now needs its matching base date, `dateless-active-create-notes.md`). (The earlier limit that a Planned right could leave Planned through the stage route with no date is gone: owner decision 2026-12-17, section "Gateway and base-date rule" below.)
- A close of a Planned right (routine, e.g. NOT_FILED) is not a confirmation and raises nothing; a move Planned → In force raises CONFIRMED (it leaves Planned for an active stage).
- The Action carries no `sprk_regardingipfamily` (the body is fixed as briefed); the family is reached through the right.
- No creator person is stamped on the Action (no requester passed to the resolver); a uac-r2 question if the Action should name the acting user.
- No secure share sync is run after the create (the owner is the Secure owners' team, as for other app-only child writers).
- The "seam: none" line is logged when the singleton is first resolved, not at host start.
- "No raise for a migration import" holds by path, not by a check: onboarding's import job writes rights in its own host, never through the child-record hooks. The raiser does not read `sprk_sourcesystem` (029d guard: no landing column on the user path), so a migrated right moved out of Planned by a user does raise CONFIRMED.
- A raise lost after the Action write (crash between write and gateway) waits for the G5 re-raise sweep.
- Access lost between the as-user check and the gateway call is accepted (K).
- The column's `IntroducedVersion` in Entity.xml is 1.4.1.0 (corrected from 1.4.0.0 in uac-r2 pass 1; see "Deploy note"); `Solution.xml` is not bumped here, the release owner cuts the release.

### Waits on

- Rules-engine task 412: `RulesEngineIpGateway` (the engine-backed gateway, the single pinned caller of `IpActionEntry.RaiseAsync`) and its caller pin.
- Task 063: the stub's write-back (tasks and the CycleSchedule period) through the BFF write path.

## uac-r2 amendment (2026-12-16) for the follow-up re-raise sweep

Before any sweep entry is added to the RaiseAsync caller pin, the sweep must also require:
- (a) a positive IP marker: the Action id equals IP's deterministic id recomputed from (right, trigger, Action type code), or a field-secured IP marker;
- (b) modifiedby = the app and modifiedonbehalfby null;
- (c) an active right and an active filing type.

It still re-raises only and never creates. Obligation 6: the rules.ip_entry.* refusal codes stay in server logs and never reach the user. The gateway (shape B) is unaffected.

## Rules engine entry point: PR #4387 (rules-engine-r1, 2026-12-16)

uac-r2 AGREE at 013be08344; awaiting the rules-engine owner's merge go. Changes from what this branch assumes:
- Type: `Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpActionEntry` (the `.Ip` namespace is new). It is concrete: it implements no interface and nothing derives from it, so the gateway injects the concrete type. Pass a non-null actingUserId.
- Results: Enqueued, AlreadyEnqueued (a Complete run, or a live InProgress one), Refused(`rules.ip_entry.*`, kept in server logs only), and a new one, **Unavailable**: a retryable read or submit fault. Under B it is logged and never fails the right write. `IpRaiseOutcomeKind` needs an Unavailable member when the gateway is built.
- It reads `sprk_ipright.sprk_filingtypeid` -> `sprk_ipfilingtype_ref.sprk_creatingactioncode`. Every raise returns Unavailable until that column is on the environment.
- **This 062 PR** (not rules task 412) adds `Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway` and its entry in `IpActionEntryCallerGuardTests.AllowedCallers`. uac-r2 reviews it. Fix the doc comments in IIpRulesEngineGateway.cs and IpModule.cs that say "rules-engine task 412's RulesEngineIpGateway".
- Sequencing: build the gateway once #4387 is on master and merged here, so uac-r2's two passes cover it with the rest of 062.
- The sweep allow-list entry needs uac-r2's amended criterion (above).

## Owner decision 2026-12-17: leaving Planned requires a base date

Owner: "yes required to move out of planned". The stage route refuses a move out of Planned unless sprk_filingdate or sprk_nationalphaseentrydate is set. Exceptions: filing types with an empty creating-action code (EP-PAT-UP), and a close (e.g. NOT_FILED), which needs no date. This replaces the known limit "a right can leave Planned without a date, and no Action is ever raised". To build after the master sync, with the gateway.

## Gateway and base-date rule (2026-12-17, branch ip-r1/task-062, after the master sync with #4387)

### Built

- `Services/Ip/Engine/RulesEngineIpGateway.cs`: the engine-backed `IIpRulesEngineGateway`. It injects the concrete `IpActionEntry` (no interface added, nothing derives from it) and calls `RaiseAsync(actionEventId, rightId, familyId, trigger, actingUserId, ct)`. Created/Confirmed map to the engine's `IpActionTrigger` (an undefined value throws; the raiser logs a fault code). The acting user id is passed through, always non-null. Results: Enqueued, AlreadyEnqueued, Refused (the engine's `rules.ip_entry.*` code kept), Unavailable (new `IpRaiseOutcomeKind.Unavailable`, the engine's code kept). None changes a right write's result; the raiser logs the code with ids and returns, and no HTTP response carries a code (uac-r2 obligation 6). The entry point never throws except for cancellation, which passes through.
- `IpActionEntryCallerGuardTests.AllowedCallers = [typeof(RulesEngineIpGateway)]`, the one caller. The guard also asserts the unfiltered scan finds exactly that one caller, so a stale entry fails.
- Stale comments fixed: `IIpRulesEngineGateway.cs`, `IpModule.cs`, `IpCreatingActionWriterGuardTests.cs` ("task 412 owns RulesEngineIpGateway"; `Evaluation.IpActionEntry` is now `Evaluation.Ip.IpActionEntry`).
- Base-date rule: `IpStageChange.ApplyAsync` -> `BaseDateRefusalAsync`, after the classification and status checks, before the non-routine-close branch and any write. `ReadStoredAsync` takes an optional `extraColumns` (only the stage change passes the two dates; they stay on `StoredRow.Row`, never in `Values`, so the key-field change and every rule check are unchanged). New code `ip_base_date_required` (`IpRefusalCodes.BaseDateRequired`, forwarded by `IpErrorCodes`), HTTP 400, detail "Set the filing date or the national-phase entry date before moving the right out of Planned. Nothing was changed."

### The rule (replaces the known limit "a right can leave Planned without a date")

A routine move for which `LeavesPlanned` is true is refused (400 `ip_base_date_required`, nothing written) unless the stored right has `sprk_filingdate` or `sprk_nationalphaseentrydate`. Exceptions: a close (LeavesPlanned excludes it) and a right whose filing type has an empty `sprk_creatingactioncode` (EP-PAT-UP; null, empty or whitespace). With a date, no filing-type read is made. Without one, the filing type's code is read AS THE CALLER (`sprk_ipfilingtype_refs({id})?$select=sprk_creatingactioncode`); a failed read, a right with no filing type, or an answer without the code property is 500 `ip_check_failed` (fail closed; a missing property is never read as "empty"). Known limit: if a deployment field-secures `sprk_creatingactioncode` against a caller, its value would read null, not missing; the column is Spaarke reference data and is not secured.

### Config choice (how the gateway is picked)

The rules engine has no on/off switch: `RulesModule.IpIntegration` registers `IpActionEntry` unconditionally (its remarks: a kill switch is a null object). So "the engine is wired" is "`IpActionEntry` is registered". `IpModule` registers `TryAddScoped<IIpRulesEngineGateway>` with a factory: `GetService<IpActionEntry>()` non-null gives `RulesEngineIpGateway`, else the `NoEngineGateway` singleton (registered concretely with TryAdd, so its one "seam: none" line is logged only when it is used). Resolved per scope, so AddIpModule/AddRulesModule order does not matter; scoped because `IpActionEntry` is scoped. A host that registers its own gateway first keeps it (TryAdd). In `Program.cs` the engine is always wired, so a deployed BFF now uses the engine gateway; until `sprk_creatingactioncode` is on the environment every raise returns Unavailable (logged, changes nothing) AND every move out of Planned is a 500 `ip_check_failed` (the stage rule always reads the code, dated or not; see the Deploy note). FR-23 "records work with no engine" is the no-engine branch, tested. Deploy note: the first environment that gets the column starts writing creating Actions and enqueuing evaluations.

### Tests and counts

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip`: 10357 passed, 0 failed, 10 skipped (the filter matches by substring, so it covers far more than IP).
- `dotnet test tests/Spaarke.ArchTests`: 3779 passed, 3 failed: exactly the three known (IpFactCallerScopeGuardTests, DerivationServerOwnedColumnsSnapshotTests, EngineRightStampGuardTests), awaiting the uac-r2 ruling; not touched.
- New tests: `RulesEngineIpGatewayTests` (trigger mapping both ways, ids and acting user passed through, null family, undefined trigger throws, the four results, fallback codes, cancellation, three DI cases: engine wired -> gateway, no engine -> NoEngineGateway and `NoEngine` outcome, a host's own gateway kept); `IpStageChangeTests.BaseDate` (13 cases: refused Planned -> Pending and Planned -> In force with no PATCH sent; filing date allowed without a filing-type read; national-phase date only allowed; empty code null/""/whitespace allowed; routine close of a Planned right allowed; Planned -> Planned and a non-Planned right allowed; failing filing-type read, missing code property and no filing type all refused as check failed); Unavailable leaves the create hook response and the stage-move 204 unchanged (`IpCreatingActionRaiseTests`, `IpStageChangeTests.CreatingAction`). Existing stage tests got a default filing date and filing-type code; `Raise_PlannedToPending_WithNoBaseDate_IsAllowed_AndRaisesNothing` became `Raise_WhenTheServerReadFindsNoBaseDate_TheMoveStands_AndRaisesNothing` (the date cleared between the caller's read and the raiser's).

### Mutation evidence

With the check disabled (`if (false && LeavesPlanned(...)`), `IpStageChangeTests` fails 8 of 53: `BaseDate_PlannedToPending_WithNoDate_Is400BaseDateRequired_AndSendsNoPatch`, `BaseDate_PlannedToInForce_WithNoDate_IsRefusedToo`, the three `...EpPatUp_IsAllowedWithNoDate` cases (they assert the code was read), `BaseDate_AFilingTypeReadThatFails...`, `...WithoutTheCodeColumn...`, `...NoFilingType...`. Restored; all pass. The guard's allow-list entry is checked by `OnlyTheAllowList_CallsTheIpEntryPoint` (it asserts the one caller equals the gateway, both ways).

## Deploy note (uac-r2 pass 1, item 11)

`sprk_ipfilingtype_ref.sprk_creatingactioncode` must ship BEFORE or WITH this BFF. Until the column exists on an environment:
- EVERY move out of Planned (`PATCH /api/ip/rights/{id}/stage`), dated or not, returns 500 `ip_check_failed` (the stage rule always reads the code as the caller, and a missing property fails closed; a close needs no read and still works), and
- every raise is `Unavailable` (the engine entry point reads the same column), so no creating Action reaches the engine.
Deploy order (HARD GATE: the solution with the column ships before the BFF; and, from uac-r2 pass 2, the reference seed `scripts/seed-data/reference/sprk_ipfilingtype_ref.json` with `NONE` for EP-PAT-UP and a code for every other filing type must be applied too, since a null or empty code now fails closed on both sides): the SpaarkeMaster release that carries the column, the seed, then the BFF. The column's `IntroducedVersion` in `Entities/sprk_ipfilingtype_ref/Entity.xml` was 1.4.0.0, which is wrong (1.4.0.x does not have the column; master is at 1.4.0.1). It is now 1.4.1.0: the release process (`docs/procedures/SPAARKE-SOLUTION-RELEASE-PROCESS.md` step 4) bumps Major for a breaking schema change, Minor for a new table or feature, Build (third number) for additive content, Revision for a fix; a new column on an existing table is additive content, and the 1.3.8.0 precedent is the same (three columns introduced at a Build bump). `Other/Solution.xml` is not bumped here: the release owner cuts the release (if that release also bundles a new table or feature it becomes 1.5.0.0 and this one value follows it).

## uac-r2 pass 1 fixes (2026-12-17, branch ip-r1/task-062)

Commits: `27e4cba35a` (code and its tests), `d108a9c8fe` (ArchTests and ledger text), then this notes and the Entity.xml version.

**Coordinator change to item 2 (rules engine: a re-raise of the same Action id is a no-op, the run is keyed per Action).** A CREATED Action raised while the right is Planned would be evaluated against Planned facts and never again. So: (a) a right created in Planned raises NOTHING (`Decide` answers `ip_creating_action.planned`; CREATED fires at create only for a right created outside Planned with its matching base date); (b) CONFIRMED is written and raised, with its own deterministic id, when the right leaves Planned; (c) the duplicate guard is generalised: before writing EITHER trigger's Action, if this writer already holds the right's other Action (own row, same judgment), nothing is written (`AlreadyRaised`, the existing Action's id AND trigger) and the gateway is called with that id. The lifecycle comes from the app-only right read (`sprk_lifecycle`); an absent lifecycle is treated as not Planned. Gateway doc: CREATED = created outside Planned with the base date; CONFIRMED = moved out of Planned.

1. **Matched base date.** `IpCreatingActionRaiser.BaseDateColumnOf(code)` is the ONE code-to-column mapping (trims; ASSET.FILING.RECORDED to `sprk_filingdate`, ASSET.NATIONAL_PHASE_ENTRY.RECORDED to `sprk_nationalphaseentrydate`, else null). `Decide` and `IpStageChange.BaseDateRefusalAsync` both use it. The stage rule now ALWAYS reads the code as the caller when leaving Planned; empty code exempt; the matching date missing is 400 `ip_base_date_required` naming it ("Set the filing date ..." / "Set the national-phase entry date ..."); fail-closed cases unchanged (read fails, no filing type, missing property: 500 `ip_check_failed`). A non-empty code that maps to no date (neither known code) is refused as `ip_check_failed` (see the follow-ups below). Tests: replaced `BaseDate_WithOnlyANationalPhaseEntryDate_IsAllowed` with NPE-code + only NPE date allowed; FILING-code + only NPE date refused naming the filing date; NPE-code + only filing date refused naming the NPE date; plus padded code, unknown code, and "the code is always read" (the old "no filing-type read when a date is set" test now asserts the opposite).
2. **No double raise.** See the coordinator change above. Writer: after judging the right's own trigger id, it reads the other trigger's id quietly; an own row there returns AlreadyRaised for that id. Tests: create in Planned with a date writes nothing and calls no engine, then the move out writes one CONFIRMED and calls once; create active then back to Planned and out again writes no second Action and calls the engine with the CREATED id and trigger; the CONFIRMED-then-CREATED direction; a foreign row at the CREATED id does not stop CONFIRMED.
3. **Gateway caller pinned.** `IpCreatingActionWriterGuardTests.TheGatewayIsCalledOnlyByTheRaiser`: `IIpRulesEngineGateway.RaiseCreatingActionAsync` and each implementation's own method (`RulesEngineIpGateway`, `NoEngineGateway`) are referenced only by `IpCreatingActionRaiser.RaiseAsync` (the interface's reference there is also required, so a rename fails). Controls: must fire on a call through the interface and through a concrete type (`ForeignGatewayCall`, `ForeignConcreteGatewayCall`); must not fire for the allowed caller and for a `nameof` only.
4. **Foreign row at the deterministic id: person roles hold Create.** `src/dataverse/solutions/SpaarkeMaster/Roles/*.xml` (case: the privilege is `prvCreatesprk_Event`): **Spaarke Core User: Create at Deep** (line 265) and **Spaarke Office Add In User: Create at Deep** (line 210). No other role has it (Basic User: Read Deep only; Ontology Service: AppendTo and Read at Global, no Create; IP User, IP Administrator, AI and reporting roles: no sprk_event privilege at all). Both are person roles, so a user could create a row at the id. Built: the writer now answers `IdForeign` (code `ip_creating_action.id_foreign`, Warning, ids only) for a row the application did not write (another `createdby`, or `createdonbehalfby` set), kept apart from `IdTaken` (`ip_creating_action.id_taken`: the application wrote it, but for another right or code). Countable, so the future re-raise sweep can find it. Row left untouched, nothing raised. Tests: the existing foreign-row theory now asserts the right code per shape and the Warning; plus a foreign row at the CONFIRMED id. Not built: a repair (the sweep's job; it may only re-raise, never create).
5. **Warning level.** Every non-success is `LogWarning` with neutral wording "creating action not raised": not_authorized (including an unknown right), unknown_code, the writer's id_foreign and id_taken, Refused, Unavailable, a raise fault, and no_base_date on CONFIRMED. Information: Enqueued, AlreadyEnqueued, NoEngine, no_code (EP-PAT-UP), planned, and no_base_date on CREATED (a right with only a target date is the expected case). Test: a theory over the five Warning shapes (one Warning line each, with its code and the right id, no token) and a theory over the Information shapes.
6. **Retry reaches the engine.** `AlreadyRaised` (own Action found) still calls the gateway with that Action's id and trigger. Test: `ATransientUnavailable_IsRetriedByTheNextDelivery_ThroughTheExistingAction` (first Unavailable, retry Enqueued, one Action, two calls with the same id); the duplicate-delivery, second-confirm and concurrent-raise tests now assert the engine is asked again with the same id.
7. **Lazy resolution.** `ConfirmedRaise` now holds `Func<IpCreatingActionRaiser?>`; `IpEndpoints.ChangeStageAsync` no longer takes the raiser by `[FromServices]` and passes `() => httpContext.RequestServices.GetService<IpCreatingActionRaiser>()`, which `AfterStageMoveHookAsync` calls inside its try (as `AfterCreateHookAsync` does). Tests: resolution throws and the move still answers 204 with one PATCH; the hook logs `ip_creating_action.fault` with the id only. The ArchTest signature for the hook changed with it.
8. **Code column unsecured.** New `IpCreatingActionCodeColumnGuardTests`: `sprk_creatingactioncode` is defined in `Entities/sprk_ipfilingtype_ref/Entity.xml` and `IsSecured` = 0 (reuses `IpStageChangeFieldSecurityGuardTests.SecuredColumns` and `MissingColumns`). Must fire: a secured copy, a source without the column, the real file with only this column's flag flipped; must not fire: unsecured, and another column secured.
9. **Trim.** `Decide_MapsACodeThatArrivesPaddedWithWhitespace` (both codes, padded), and a mapping theory including tab and newline padding and case sensitivity. Stage-side: `BaseDate_ACodePaddedWithWhitespace_StillNamesItsDate`.
10. **Stale text.** `IIpRulesEngineGateway` enum docs corrected; `RouteAuthorizationGuardTests.Ledger.cs`: the stage entry and the child-record create entry each say the creating Action is written app-only as an sprk_event (fixed body; AppendTo checked as the caller first) after the commit; the stage entry's "with no base date reads the code" is now "every move out of Planned reads the code".
11. **Release gate.** `IntroducedVersion` of `sprk_creatingactioncode` is 1.4.1.0 (reasoning in the Deploy note above). Solution.xml not touched.

### Tests

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip`: 10391 passed, 0 failed, 10 skipped.
- Full `dotnet test tests/Spaarke.ArchTests`: 3788 passed, 0 failed (the three failures noted earlier are gone after the master merge).
- `dotnet format whitespace . --folder --include <changed .cs>`: clean.

### Mutation evidence (each fix reverted alone; the named tests then fail; restored, all pass)

- Item 1 (stage rule accepts either date again): `BaseDate_AFilingCodeRightWithOnlyTheNationalPhaseEntryDate_IsRefused_NamingTheFilingDate`, `BaseDate_AnNpeCodeRightWithOnlyAFilingDate_IsRefused_NamingTheNationalPhaseEntryDate` (2 of 59 in `IpStageChangeTests` fail).
- Item 2(a) (CREATED allowed for a Planned right): `ACreateInPlanned_WithADate_RaisesNothing_ThenLeavingPlannedRaisesExactlyOneConfirmed`.
- Item 2(c) (no look at the other trigger's Action): `ACreateActive_ThenBackToPlannedAndOutAgain_WritesNoSecondAction_AndHandsTheCreatedIdToTheEngine`, `AConfirmedActionAlreadyThere_IsNotFollowedByACreated`.
- Item 3 (a second gateway caller added to the raiser): `IP creating Action: the rules engine gateway is called only by the raiser's RaiseAsync`.
- Item 6 (AlreadyRaised skips the engine): `ATransientUnavailable_IsRetriedByTheNextDelivery_ThroughTheExistingAction`, `ADuplicateDelivery_...`, `ASecondConfirm_...`, `AConcurrentRaise_...`, `ACreateActive_...`, and the stage route's `Raise_ASecondMoveOutOfPlanned_OrARedelivery_RaisesNoSecondAction` (6 fail).
- Item 9 / M13 (Trim removed): `Decide_MapsACodeThatArrivesPaddedWithWhitespace` (both cases) and the padded cases of `TheCodeToBaseDateColumnMapping_IsOneFunction_TrimsAndIsCaseSensitive`.

### Open

None left from pass 1 (the four follow-ups are closed below).

## uac-r2 pass 1 follow-ups (2026-12-17)

1. **Unknown non-empty code is refused.** In `IpStageChange.BaseDateRefusalAsync`, a non-empty code that `BaseDateColumnOf` maps to no date is 500 `ip_check_failed` (nothing written), logged at Warning with `ip_creating_action.unknown_code` and the right's id only, and it is refused even when the right has a date (it replaces the earlier "allowed with a warning" choice: such a right would never be docketed). Tests: `BaseDate_ANonEmptyCodeThatNamesNoKnownDate_IsRefusedAsCheckFailed_AndLogged_EvenWithADate` (`SOMETHING.ELSE` and the wrong-case `asset.filing.recorded`: 500, no PATCH, one Warning line with the code and id, no code text). Mutation (the unknown branch returns "allowed"): both cases of that test fail.
2. **A right with no lifecycle CAN be created.** Evidence: `Spaarke.Dataverse/Ip/IpStatus.cs:88-104` (`Evaluate`: "A right with no stage has no status: it derives nothing"; with no stage and no named lifecycle or closed reason it returns `(null, null)`), `IpStatusRules.cs` (`ResolveAsync` builds the input from `row.Lookup(sprk_stageid)`, a null stage is admitted; `CheckAsync` then adds no derived columns, so `sprk_lifecycle` stays unset), `IpClassification.cs:210,296` (`StageId is { }`) (the stage is read only `if row.StageId is { }`), `RecordTableRules.Ip.cs` (no required-stage rule on `sprk_ipright`) and `Entities/sprk_ipright/Entity.xml` (`sprk_stageid` RequiredLevel none). So a null lifecycle is possible at create. Decision: CREATED decides nothing for a right whose app-only read has no `sprk_lifecycle` (`ip_creating_action.no_lifecycle`, Information, no access question, no write, no engine call); the move out of Planned (or its first stage) covers it, since CONFIRMED is not gated on the lifecycle read. Test: `ACreateWithNoStage_HasNoLifecycle_DecidesNothing_AndAConfirmStillRaises`. Mutation (the no-lifecycle check disabled): that test fails. **Gap closed afterwards (coordinator):** `IpStageChange.LeavesPlanned` required the STORED lifecycle to be Planned, so such a right's first stage move straight into an active stage got neither the base-date rule nor a CONFIRMED raise, and it was never docketed. `LeavesPlanned` now treats a right with no stored lifecycle AND no stored stage like Planned (a stored stage with no readable lifecycle is NOT treated as having no stage): the first move from no stage into an active stage gets the matched-date rule and the CONFIRMED raise; a move from no stage into Planned or a close does not. Tests: `Raise_NoStageToPending_WithoutTheMatchingDate_IsRefused_And400BaseDateRequired`, `Raise_NoStageToPending_WithTheDate_Is204_AndRaisesExactlyOneConfirmed`, `Raise_NoStageToPlanned_OrToAClose_RaisesNothing_AndNeedsNoDate`, the `LeavesPlanned` theory cases (null stored: Pending and In force true; Planned and Closed false) and `LeavesPlanned_ARightWithAStageButNoReadableLifecycle_IsNotTreatedAsHavingNoStage`. Mutation (back to "stored lifecycle must be Planned"): the two null-stored `LeavesPlanned` theory cases and both no-stage-to-Pending route tests fail (4 of 121). The shared test default for `AddRight` is now an active lifecycle (Pending), so the existing create tests state the stage they model.
3. **Stale bullet.** The Known limits bullet on `IntroducedVersion` now says 1.4.1.0.
4. **Ledger lines recounted.** The stage-route entry cited `IpStageChange.cs` lines that moved when the base-date rule landed. Checked against the current file: `:161` ParseChange, `:173` ReadStoredAsync, `:187` CallerDisplayRecords, `:235` CloseNonRoutineAsync call, `:247` WhoAmI (stamp), `:277` PatchAsync were still right. Corrected (numbers as of the follow-up commit; the LeavesPlanned change below moved them by 12 lines, so the ledger now cites `:572`, `:478`, `:500`, `:522`, `:634`): the probe `:433` to `:560` (`GetCallerRightsForRecordsOrUnknownAsync`), approval columns refused `:345` to `:466`, the close's WhoAmI `:367` to `:488`, `CommitIpCloseAsync` `:389` to `:510`, `BuildCloseUpdate` `:471` to `:622` (its definition; the call is at `:510`). There is no guard that checks these citations, so they drift whenever the file changes.

Counts after the follow-ups: build 0 errors, 0 warnings; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip` 10394 passed, 0 failed, 10 skipped; full `Spaarke.ArchTests` 3788 passed, 0 failed (the ArchTests were not affected by the last, unit-test-only, change to `tests/unit/domain/Ip/IpCreatingActionTests.cs`, which the first rerun of the Ip filter caught: two `Decide` tests built facts with no lifecycle). `dotnet format whitespace` clean.

Counts after the `LeavesPlanned` no-stage change: build 0 errors, 0 warnings; Ip-filtered unit tests 10401 passed, 0 failed, 10 skipped; full `Spaarke.ArchTests` 3788 passed, 0 failed; `dotnet format whitespace` clean.

## uac-r2 pass 2 fixes (2026-12-17, branch ip-r1/task-062)

1. **A right created already Closed.** `IpCreatingActionRaiser.Decide`, CREATED only: lifecycle Closed answers `ip_creating_action.closed` (`ClosedCode`, Information; no access question, no write, no engine call), after the Planned / no-lifecycle checks. CONFIRMED is unchanged (a close is not a move out of Planned, so it never reaches the hook). Tests: `ACreateAlreadyClosed_WithAFilingDate_DecidesNothing_AndWritesAndRaisesNothing`, `ACreate_OfAClosedRight_DecidesNothing_ButAConfirmStillDecidesByItsDate`, and a `closed_at_create` case in the Information theory.
2. **No filing type.** New code `ip_filing_type_required` (`IpRefusalCodes.FilingTypeRequired`, forwarded by `IpErrorCodes.FilingTypeRequired`, the same two places as `ip_base_date_required`; endpoint description updated). `BaseDateRefusalAsync` answers 400 with "Set the filing type before moving the right out of Planned. Nothing was changed." when the stored right has no filing type; this one place covers both the Planned move and the no-stage first move (`StoredIsPlannedOrHasNoStage`), because both reach the rule through `LeavesPlanned`. A filing-type READ failure, a failed status, or a missing property stays 500 `ip_check_failed`. A close and a move within Planned still need no filing type. Tests: `BaseDate_APlannedRightWithADateButNoFilingType_Is400FilingTypeRequired_AndSendsNoPatch`, `BaseDate_ARightWithNoStageAndNoFilingType_Is400FilingTypeRequired_OnItsFirstMoveIntoAnActiveStage`, `BaseDate_ARightWithNoFilingType_MayStillBeClosed`; the existing read-failure and missing-property tests still pass as 500.
3. **Null code fails closed; `NONE` is the explicit exemption.** Sentinel `IpCreatingActionRaiser.NoActionSentinel = "NONE"` (trimmed, case sensitive). Seed: `EP-PAT-UP` is `"NONE"` in `scripts/seed-data/reference/sprk_ipfilingtype_ref.json` (the seed test now requires NONE on that one row and no null on any row); `Set-IpReferenceSchema.ps1`, `Entity.xml` (description only; IntroducedVersion unchanged) and `docs/data-model/sprk_ipfilingtype_ref.md` describe NONE, not "empty", as the exemption. Stage rule: `NONE` exempt (no date needed); null, empty or whitespace is 500 `ip_check_failed` with a Warning `ip_creating_action.no_code` (id only), with or without a date. Raiser: `NONE` is `ip_creating_action.no_action` (`NoActionCode`, Information); null or empty (or a right with no filing type) is `ip_creating_action.no_code`, Warning, nothing raised. `BaseDateColumnOf("NONE")` is null (test). Not touched: the rules engine's `IpActionEntry` still treats an empty code as its own refusal; it is never called for `NONE`.
4. **no_base_date at Warning for both triggers.** The raiser's quiet set is now `no_action`, `planned`, `no_lifecycle`, `closed`; `no_base_date` and `no_code` are Warnings. `EveryNonSuccess_IsLoggedAtWarning_...` gained `no_base_date_on_created` and `no_code`; the Information theory dropped them (and gained `no_action`, `planned_at_create`, `closed_at_create`).
5. **IsOurs on-behalf-of half.** `AForeignRowAtTheCreatedId_DoesNotStopAConfirmed` is a theory: `another_creator` and `on_behalf_of_a_user` (createdby is the app, `createdonbehalfby` set).
6. **Release gate note corrected.** Above (gateway section and Deploy note): with the column absent EVERY move out of Planned is a 500 `ip_check_failed`, dated or not; raises are Unavailable. Hard gate kept: the solution with the column ships before the BFF; and the seed with `NONE` for EP-PAT-UP and a code for every other filing type must be applied too. The comment at `IpStageChange.BaseDateRefusalAsync` says the same.
7. **Known limits (accepted).**
   - A filing-type code changed between triggers writes a second Action (a different type code at the other trigger's id) or answers IdTaken; a date corrected while the right is back in Planned is not re-evaluated. Both go to the re-raise sweep, #4390.
   - A stage stored without a lifecycle (legacy data) leaves with no rule and no raise (`LeavesPlanned` treats a stored stage with no readable lifecycle as not Planned).
   - An Unavailable answer on CONFIRMED is repaired only by the sweep (nothing retries a stage move).

### Mutation evidence (each fix reverted alone; focused run of `IpCreatingAction*` and `IpStageChangeTests`, 154 tests, baseline all pass; the file is restored after each)

- Item 1 (Closed check made never true): `IpCreatingActionTests.ACreate_OfAClosedRight_DecidesNothing_ButAConfirmStillDecidesByItsDate`, `IpCreatingActionRaiseTests.ACreateAlreadyClosed_WithAFilingDate_DecidesNothing_AndWritesAndRaisesNothing` (2 fail).
- Item 2 (no-filing-type answers 500 `ip_check_failed` again): `BaseDate_APlannedRightWithADateButNoFilingType_Is400FilingTypeRequired_AndSendsNoPatch`, `BaseDate_ARightWithNoStageAndNoFilingType_Is400FilingTypeRequired_OnItsFirstMoveIntoAnActiveStage` (2 fail).
- Item 3, stage side (empty or null code returns "allowed" again): `BaseDate_AFilingTypeWithANullOrEmptyCreatingCode_IsCheckFailed_NeverTheExemption_AndLogged` (null, "", "   ") and `BaseDate_ANullCreatingCode_IsCheckFailed_EvenWhenTheRightHasADate` (4 fail).
- Item 3, raiser side (null or empty code decides `no_action` again): `AnEmptyCode_RaisesNothing` (null, "", "   "), `ANullOrEmptyCode_IsNotTheNoneExemption`, `AFilingTypeWithANullCode_FailsClosed_RaisesNothing_AndLogsAWarning` (create, confirm), `ARightWithNoFilingType_FailsClosed_LikeANullCode`, `EveryNonSuccess_IsLoggedAtWarning_...(no_code)` (8 fail).
- Item 5 / M13 (the `createdonbehalfby is null` half of `WrittenByApplication` removed): `AForeignRowAtTheCreatedId_DoesNotStopAConfirmed(on_behalf_of_a_user)` and the existing `AForeignRowAtTheActionsId_IsLeftUntouched_...(on_behalf_of_a_user)` (2 fail). Before this pass the first test had only the another-creator case, so the mutant survived.

### Tests (pass 2)

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip`: 10420 passed, 0 failed, 10 skipped (the first run found one failure, the seed test that still expected a null code for EP-PAT-UP; it now expects NONE).
- Full `dotnet test tests/Spaarke.ArchTests`: 3788 passed, 0 failed.
- `dotnet format whitespace . --folder --include <changed .cs>`: clean.

- K (rules-engine PR #4392, 2026-12-17): IpActionEntry refuses `rules.ip_entry.base_date_mismatch` when the Action's sprk_basedate differs from the right's date for the code (filing date or national-phase entry date; compared Y/M/D), and refuses `base_date_unmapped` for any other code, NONE included. The evaluate job and recalculation repeat the check. IP writes sprk_basedate from the column BaseDateColumnOf names. A right's date corrected after its raise makes that run fail final with base_date_mismatch; picking up the correction waits on the engine's H-3 recalculation (and the #4390 sweep).

Completed 2026-12-17: merged into work/spaarke-ip-module-r1 at d79ca68be3 (owner go). The merged src and tests match the reviewed tree; build 0 errors, 0 warnings. Conditions on the module merge to master: rules #4392 first; column + seed ship before this BFF; the owner question on dateless active creates.

rework: fix-round-3 task 062
