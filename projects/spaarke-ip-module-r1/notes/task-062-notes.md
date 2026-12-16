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
- **Update:** no IP route writes the base dates (`IpStageChange` patches stage columns only; `IpKeyFieldChange` handles identity columns). The dates arrive through the generic `PATCH /child-records/{table}/{id}` (`ChildRecordEndpoints.cs:296`, `UpdateAsync` :885). CONFIRMED is raised there, for sprk_ipright, when a base date goes from null to set.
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
