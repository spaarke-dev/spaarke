# Task 404 part 2: UpdateField allow-list, trust order, held changes

> spaarke-rules-engine-r1 task 404 (FR-17, FR-18; design 14.1; owner U-05 / D-DK-12 answered 2026-12-10). Part 1 (80d53944a0) did the task-403 hand-offs (`sprk_duedate` at create, NotFound on a deleted row). CloseTask and the undo cancel are deferred (Q-404-1, Q-404-2). Uncommitted; the main session commits.

## 1. What was built

| Piece | Where | What |
|---|---|---|
| Allow-list | `Services/Rules/Execution/Outcomes/Fields/FieldAllowList.cs` | `sprk_finalduedate` (EngineEvent; ladder Human > Engine > Default, no feed), `sprk_basedate` (EngineEvent; Human > Feed > Engine > Default), `asset.dates.expiry` (IpRight; Q-213-2), `asset.status.stageCode` (IpRight; legal status). Ordinal lookup. Anything else: `rules.field.not_allow_listed`. |
| Allow-list inside the writer | `EngineEventWriter.cs` | `EngineEventUpdate` gains `BaseDate` and `AcceptedBy`; `Fields()` lists the field members, which ARE the `sprk_event` part of the allow-list (305 hand-off: "new members on `EngineEventUpdate`"). A test keeps `FieldAllowList` and `Fields()` in step. |
| Provenance | `FieldProvenance.cs` | `sprk_fieldprovenance` JSON `{"v":1,"fields":{column:{source,hash,run,at,override,heldChange,acceptedBy}}}`. Hash = `sha256:` of the canonical value text (`yyyy-MM-dd`), never the value. Written ONLY by `EngineEventWriter` (in the same conditional update as the value, only when the value changes) and, at create, by `EngineEventWriter.CreateProvenanceColumns` called from `EngineEventCreator.BodyOf`. |
| Trust order + modes | `FieldTrustOrder.cs` (`FieldTrustOrder`, `FieldWriteOptions`, `TrustOrderManualValueGuard`) | Implements `IEngineManualValueGuard`; replaces `FailClosedManualValueGuard` in DI. Order: person (acceptance) writes; Never holds (even over empty); empty writes; unknown holds; Human or stale holds (no mode lifts it); source off the ladder holds; own value / Auto / higher rank writes; else holds. |
| Held change | `HeldFieldChange.cs` | `sprk_event` Task, type code `SYS.HELD_FIELD_CHANGE`, Pending / Yellow, filed under the run's source Action through `IEngineEventCreator`. Name `Held change: {column}`; description = reason, field, record id, current and proposed value, rule/version/release, derivation. Machine proposal = its intent key `hfc:{target:N}:{column}:{raised-over value or -}:{proposed value}` (also the idempotency key; at most 81 characters for the date fields that can reach it, column 200, nothing hashed). The key is writer-only by a BFF rule only: `sprk_intentkey` / `sprk_rulekey` are NOT field-secured (`scripts/rules/Deploy-RulesEventSchema.ps1:14`), so the acceptance checks the authorized target and the raised-over value (fix round, below). |
| Handler | `UpdateFieldHandler.cs` | `IOutcomeHandler` for `UpdateField` (implemented, not registered in R1: D-404-1), plus `WriteFieldAsync`, THE field-write path (allow-list → target → writer → held change). |
| Accept | `AcceptHeldChange.cs` (`AcceptHeldChangeService.AcceptAsync(heldChangeId, targetId, acceptedBy)`) | Reads the held Task (open, engine-stamped, held type), parses its key, refuses `rules.field.held_change_target_mismatch` when the key names another row than the caller-authorized `targetId`, writes through `UpdateFieldHandler.WriteFieldAsync` on the new route `EngineRunKind.HeldChangeAccept` (run id = held change id; it stamps only `sprk_runid`, never the rule version / release / content hash). The writer refuses `rules.field.held_change_stale` unless the field still holds the raised-over value (or already the proposal: a repeat), in the same read its conditional update is bound to. Provenance becomes `Human`, `override: true`, `heldChange`, `acceptedBy`. |
| DI | `Infrastructure/DI/RulesModule.FieldOutcomes.cs` | Options binding, `Replace` of the guard, the handler CONCRETE only (not an `IOutcomeHandler` in the registry: D-404-1), `HeldFieldChange`, `AcceptHeldChangeService`. |
| Catalog | `content/docketing/catalog/GENERIC.json` | New Task type `SYS.HELD_FIELD_CHANGE` ("Held field change", category review, outcomes Completed / NotApplicable). It did not exist; `HeldFieldChange` is not a valid code (schema `dottedCode`). |

## 2. Settings

- Section **`Rules:FieldWrites`**, key `Modes` (dictionary allow-list key → `TrustOrder` | `Never` | `Auto`). Example: `Rules:FieldWrites:Modes:sprk_basedate = Auto`.
- **Default: empty** → every field at the trust order (owner option A). No `ValidateOnStart` (no IOptionsDrift census entry needed).
- Later home: the Dataverse-held docketing settings (DocketingSettings rule type, DK-SETTINGS, task 418; `fieldWriteControl` in `content/docketing/settings/default-settings.json`). Note: that seed file says `legalStatusFields: "Confirm"`, `otherFields: "Auto"`; its "Auto" for other fields is NOT this task's default (owner chose trust order as default). Task 418 must reconcile.

## 3. Decisions and deviations

- **D-404-1 Every UpdateField intent is refused in R1.** The only fields rules name are `asset.dates.expiry` and `asset.status.stageCode`, both IP-right fields: refused `rules.field.target_not_writable` (task 405 / IP OQ-3 names the writer; no IP write path invented). An intent naming an event column is refused `rules.field.no_target` (an intent carries no event row id). Fix round (review F1): the handler is therefore NOT registered as an `IOutcomeHandler`; registered, a Confirm-gated intent left a confirmation item whose confirmation could only be refused. The executor now holds every UpdateField intent `HeldNoHandler` and creates no row. Task 405 / 413 registers it once a writable target exists (its `IOutcomeHandler` members and refusal codes are kept for that). The writable path (event fields) is used by the acceptance and by task 413's recalculation.
- **D-404-2 Create-time provenance.** `EngineEventCreator.BodyOf` now also writes `sprk_fieldprovenance` for the `sprk_finalduedate` / `sprk_basedate` a create sets (built by the writer). Without it every engine Task's bar would read as unknown and every recalculation would be held. Owner guard row unchanged: the creator loop uses a variable key (as for the stamps).
- **D-404-3 Unchanged values keep their provenance.** The writer re-stamps provenance only when the value changes, so writing a person's value back unchanged never turns it into the engine's.
- **D-404-4 Stale stamp = manual.** An entry whose hash no longer matches means someone wrote the value outside the engine route: treated as Human (inventory section 5 option 1). No entry / malformed JSON = unknown → hold.
- **D-404-5 Never holds over empty.** "Never" means the engine never writes the field, empty or not.
- **D-404-6 Accept entry point = service, no endpoint.** No existing endpoint family is the natural home. The later held-change UI task adds the endpoint, authorizes the person (ADR-008 filter: can write the target row), passes that target row id and the system user id, then closes the held Task via the person's complete route.
- **D-404-7 Held changes are deduplicated by (row, field, raised-over value, proposed value).** A declined proposal of the same value over the same stored value is not raised again; a different value, or the same value over a different stored value (a person edited it since), is a new held change.
- **D-404-8 Assignment (deviation; needs a decision).** The POML says "assigned to the responsible user". The held Task is owned as its source Action (ownership resolver of the one server create) but `sprk_assignedto` is NOT set: the engine creator's `OutcomeColumns` allowlist (uac-r2 F4) refuses lookups, and `RecordCreationService` does not apply `AssignedToDefaults`. Same gap as every 403 engine Task. Options: (a) the creator applies `AssignedToDefaults` with the source Action as parent; (b) allow a reviewed `sprk_assignedto` bind in `OutcomeColumns`. Both touch the uac-r2-reviewed create route: owner/uac-r2 call.
- **D-404-9 Feed route not built.** There is no feed writer yet (pollers off, tasks 704/706); a stored Feed entry is honoured and the policy accepts a Feed writer, but `EngineRunKind` has no Feed kind. The feed task adds one and maps it in `TrustOrderManualValueGuard`.
- **D-404-10 `sprk_duedate` stays off the allow-list** (its owner is `EventStateColumns`, #3933); task 413 recalculates it through that owner.

## 4. Placement justification (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

The BFF (design section 16.3): execution needs the Dataverse write path, the app identity, the ADR-004 job infrastructure (`rules.evaluate`) and the U-01 seams, all in the BFF. Pure logic of the rules stays in `Spaarke.Rules`; the trust order is BFF-side because it reads Dataverse provenance. New files only under `Services/Rules/Execution/Outcomes/Fields/`; registration only in `RulesModule.FieldOutcomes.cs`. No package, no endpoint, no background work. Publish size and CVE scan: measured by the main session.

## 5. Component justification (section 11), per new class

| Class | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `FieldAllowList` | the generic update guard (no allow-list, inventory D3); the CLI `--updatable-field` list (authoring only) | the writer's `EngineEventUpdate` members ARE the event part; this maps rule field paths onto targets | every field a rule names would be either guessed at or written without a list (FR-17) |
| `FieldProvenance` | none (no per-field stamp; audit is slow and retention-bound) | the task 300 column exists for this; this is its format | "manual" cannot be decided; every stored value held forever or overwritten |
| `FieldTrustOrder` / `TrustOrderManualValueGuard` | `FailClosedManualValueGuard` (the placeholder) | implements the seam 305 made for it | owner's trust order and modes not applied; engine can never change its own value |
| `HeldFieldChange` | `IEngineEventCreator`; executor confirmation items (whole intents) | the creator is the write; this shapes a held field's row | a hold is only a code: nobody sees or accepts the proposal |
| `UpdateFieldHandler` | field-mapping writers (create-time copy, no trust order); `EngineEventWriter` | the writer is extended and is the write; this is the per-kind handler plus the one routing point | UpdateField intents held with no handler; no field written under the trust order |
| `AcceptHeldChangeService` | `EventDueAssigneeWrite` (never the bar); 408/409 confirmation apply (whole intents) | the write is the handler's path | held changes can never be accepted; override not recorded |
| `FieldWriteOptions` | `Rules:Facts` options (other area) | none fits; DK-SETTINGS is the later home | administrator Never / Auto cannot be set (owner decision) |

## 6. Known limits (K-class)

- K1 A person who re-enters the identical value the engine wrote is not seen as manual (the hash matches); the engine may later change it. Harmless at the time (same value).
- K2 The held Task is not closed by the acceptance (status triple has one owner, `EventStateColumns`, Web API only; same gap as Q-404-2). The UI caller closes it through the person's complete route.
- K3 Accepting re-stamps the target's `sprk_runid` with the held change id (the last engine-route write is the acceptance). It stamps nothing else (fix round K4).
- K4 Rows created before this task (none on DEV with dates beyond the 403 slice) carry no provenance: their stored bar reads unknown and a recalculation holds it (fail closed).
- K5 Writer-only is a BFF rule, not Dataverse field security: none of the engine columns is field-secured (`scripts/rules/Deploy-RulesEventSchema.ps1:14`). Model-driven forms / `Xrm.WebApi` can change the value (reads stale → manual → held, the intended result) AND can edit `sprk_fieldprovenance`, `sprk_intentkey` and `sprk_rulekey` on a row the person can write. Bounded: an edited provenance only makes the person's own value read as another source's; an edited held-change key cannot write another row (target check against the caller-authorized row) or over a value the person was not shown (raised-over check). Field security on these columns is a schema decision (task 700 / owner), not made here.

## 7. Outside scope (found, not fixed)

- `Infrastructure/DI/RulesModule.Executor.cs:15` comment ("fail closed until task 412 builds the real one"): FIXED by the main session (comment-only edit in the Executor area's file, noted here as outside this task's area): it now names task 404's `RulesModule.FieldOutcomes.cs` replacement.
- `tests/Spaarke.ArchTests/ADR010_DITests.cs`: FIXED by the main session (ceiling 178 → 176). Re-measured in the fix round with the ceiling at 0: **176**, so 176 stays. The test counts implementing TYPES, not registrations: `UpdateFieldHandler` still implements `IOutcomeHandler` (kept for task 405 / 413) though it is no longer registered, so `IOutcomeHandler` is still not 1:1. The ceiling comment now says so.
- `content/docketing/settings/default-settings.json` `fieldWriteControl.otherFields = "Auto"` disagrees with the owner's default (trust order) — task 418 must align before the settings are read.
- `SYS.HELD_FIELD_CHANGE` will raise one SA114 warning (Task type no rule creates) in content analysis: the analyzer exempts system Action types but not Task types. Suggest a system-type exemption for SA114 in `Spaarke.Rules/Analysis/StructuralChecks.Catalog.cs` (content task).

## 8. Seeding proof

Mutation: in `TrustOrderManualValueGuard.DecideAsync` the trust-order decision was replaced by `EngineFieldDecision.Write` (trust check removed); file copied back byte-exact afterwards (`grep SEEDING` = 0).

| State | `~Outcomes.Fields` result |
|---|---|
| Trust check removed | **16 failed / 25 passed / 41** — including both manual-value cases (`AManualValue_IsNotUpdated_AndAHeldFieldChangeTask_CarriesTheProposedValue`, "a person's entry" and "stale stamp"), feed vs engine, unknown provenance (3), admin Never (2), Auto vs Human, accept (6: no held change is raised to accept), repeat delivery |
| Restored | 41 / 41 pass |

Fail-before for the registration and creator changes: `TheRulesModule_RegistersTheUpdateFieldHandler_AndTheTrustOrderGuard` (replaced in the fix round, section 10) and `AnEngineCreate_RecordsItsAllowListedDates_AsTheEngines` cannot pass without `RulesModule.FieldOutcomes.cs` and the creator hook (no handler for UpdateField; no provenance key in the body).

## 9. Verification

- `dotnet build src/server/api/Sprk.Bff.Api/`: exit 0, 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`: exit 0, **2045 / 2045** (41 new in `Outcomes/Fields/UpdateFieldHandlerTests`).
- ArchTests `~EventStateWriteOwner|~EngineEvent|~RecordTableRules|~HardDeny|~RulesModule|~Options|~ADR010`: exit 0, **59 / 59**.
- Content (catalog change): `Spaarke.Rules.Cli.Tests` 176 / 176; `Spaarke.Rules.Tests` `~Catalog|~Fixture|~Content` 230 / 230.
- `dotnet format whitespace --folder --include` on every changed .cs: exit 0.
- Not run here (main session): full ArchTests, publish-size delta, `dotnet list package --vulnerable` (no package change), `/conflict-check`, TASK-INDEX update.
- Existing test changed beyond a rename: `CreateTaskHandlerTests.TheRulesModule_RegistersTheCreateTaskHandler_AndNoCloseTaskHandlerUntilQ404_1`: only its reason text (Q-404-1) and name. The stand-ins part 2 first added were removed in the fix round (UpdateField is no longer in the registry).

## 10. Review fix round (2026-12-10)

New codes (each ≤ 50, in the length test): `rules.field.held_change_stale`, `rules.field.held_change_target_mismatch` (`AcceptHeldChangeService`). `AcceptAsync` is now `AcceptAsync(heldChangeId, targetId, acceptedBy, ct)`.

| Finding | Fix | Test(s) | Fail before |
|---|---|---|---|
| F1 a stale acceptance overwrote a newer person's value | Key `hfc:{target:N}:{column}:{raised-over or -}:{proposed}` (`HeldFieldChange.KeyFor/TryParseKey`; ≤ 81 chars for the date fields that can reach it, nothing hashed; a longer key is refused `proposal_unkeyable`). `EngineEventUpdate.RaisedOver` / `FieldWriteRequest.RaisedOver`: on the accept route the WRITER refuses `held_change_stale` unless the field still holds the raised-over value (or already the proposal: a repeat), in the same read its conditional update is bound to (no gap between check and write). | `Accepting_AfterThePersonEditedTheValue_IsRefusedAsStale_AndWritesNothing`; `AcceptingAnOlderProposal_AfterANewerOneWasAccepted_IsRefusedAsStale`; `TheSameProposal_OverADifferentCurrentValue_IsANewHeldChange` | all 3 failed on the pre-fix code |
| F1 a registered always-refusing handler left dead confirmation items | `UpdateFieldHandler` no longer registered as `IOutcomeHandler` (concrete only); executor holds UpdateField `HeldNoHandler`, no row. D-404-1, handler remarks and DI comment updated. `CreateTaskHandlerTests` registry test back to its pre-404 setup (no stand-ins needed). | `TheRulesModule_HoldsUpdateFieldIntentsWithNoHandler_UntilAWritableTargetExists_AndWiresTheTrustOrderAndTheAcceptance` | failed on the pre-fix code |
| F2 the key is not unforgeable (columns not field-secured) | `AcceptAsync` takes the caller-authorized `targetId`; refuses `held_change_target_mismatch` when the key names another row. "Cannot be forged" wording corrected in `HeldFieldChange`, `AcceptHeldChange`, `FieldProvenance` and K5. | `Accepting_ForAnotherRowThanTheKeyNames_IsRefused_AndWritesNothing` | by mutation (check disabled; the old signature does not compile with the test): 1 failed / 45 passed |
| F2 #3933 guard did not see `CreateTaskHandler`'s create-time due date | `EventStateWriteOwnerGuardTests.EventWriterFolders` = `Services/Rules/Execution/`: files there are scanned without the `sprk_event` marker. Baseline `CreateTaskHandler.cs` = (1, Create). Controls: folder must-fire ×2 / must-not-fire ×3 (Theory), and the real `CreateTaskHandler` site is seen. No other file in the folder gained a site. | `EventWriterFolder_ScansAFileThatNeverNamesTheTable`, `CreateTaskHandler_DueDateAtCreate_IsSeen`, the guard itself | by mutation (folder ignored): 4 failed (2 folder controls, the CreateTaskHandler control, the guard: stale baseline) |
| F2 contradictions / duplication | §7 now says both items were fixed by the main session. `CreateTaskHandler.BaseDateColumn` removed → `EngineEventColumns.BaseDate` (handler, `CompletionActionEnqueuer`, two tests). `AcceptHeldChange.TypeCodeColumn` removed → `CreateTaskHandler.TypeCodeColumn`; `HeldFieldChange.Columns` literals → `CreateTaskHandler.NameColumn`, `CreateTaskHandler.TypeCodeColumn`, `PlanExecutor.DescriptionColumn`. | existing suites (no behaviour change) | n/a (refactor of constants) |
| K4 the acceptance rolled the rule stamps | On `HeldChangeAccept` the writer stamps only `sprk_runid` (not rule version / release / content hash / engine or calendar version). | `Accepting_StampsOnlyTheRunId_AndKeepsTheTargetsRuleStamps` | failed on the pre-fix code |
| ADR-038 B3 `GetRequiredService<AcceptHeldChangeService>().Should().NotBeNull()` | Replaced by a behavioural call (the resolved acceptance refuses a non-held-change with `not_a_held_change`, strict stand-ins: nothing read). `CreateTaskHandlerTests` uses `BeOfType` (not B3). | `ADR-038 B3: no DI-registration assertions` | by mutation (line re-added): B3 failed |

Fail-before total for the unit tests written first against the pre-fix code: **5 failed / 40 passed / 45** (`~Outcomes.Fields`): the 3 stale tests, the stamps test, the registry test.

Interpretation recorded: "older V1 accepted after V2" is tested as V2 accepted first, then V1 refused (the value changed since V1 was raised). Two OPEN held changes over the same unchanged value can each still be accepted by a person (both were raised over the value the person sees); the first accepted makes the other stale.

Fix-round verification: `dotnet build src/server/api/Sprk.Bff.Api/` exit 0, 0 warnings / 0 errors. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` exit 0, **2050 / 2050**. ArchTests `~ADR038|~Adr038|~ADR010|~EventStateWriteOwner|~EngineEvent|~RecordTableRules|~RulesModule` exit 0, **59 / 59** (ADR-010 1:1 re-measured at 176 with the ceiling at 0). `dotnet format whitespace --folder --include` on the 14 changed .cs files: exit 0.

## Engine Task assignee (sprk_assignedto): proposal and uac-r2 conditions (2026-12-10)

**Gap (F4 against the 404 criterion "assigned to the responsible user"; also every 403 engine Task).** Engine Tasks land with `sprk_assignedto` empty. `EngineEventCreator.OutcomeColumns` refuses lookups (uac-r2 F4), and `RecordCreationService` never applies `AssignedToDefaults`.

**Proposal.** The CREATOR decides `sprk_assignedto` once, from the source Action, reusing `AssignedToDefaults` directly. There is no triggering person, because the run is app-only.

**uac-r2 review (2026-12-10): no security or tenant-isolation objection; bring the diff before merge.** Conditions:
1. **Never a personal To Do.** An engine Task is always filed (regarding / FR-26 core set). If the creator cannot file it, it does not set the assignee, or it refuses the create. Reason: `TodoAssigneeOwnerReconciliationJob` re-owns an unfiled To Do's Signals and Decision Records to the assignee's BU team.
2. **Internal columns only:** `sprk_assignedtointernal`, then `sprk_assignedattorney1`, then the core parent's same pair. Never `sprk_assignedtoexternal`, law-firm or billing contacts, a team, or an email or name match.
3. **No notification from this path.** If one is added later, it goes through `AssignTaskRecipientGate` (Read check, D-199).
4. **Same parent read as C4.** No extra query keyed by outcome data. A test keeps an outcome-named assignee refused (F4 must-fire).
5. **Blank is valid.** `todo_unassigned` is a warning, not a retry or a failure.

**Owner decision (2026-12-10, binding):** "Tasks should follow the 'Assigned To' that we use for other Event tasks."

**Implementation (2026-12-10).** `EngineEventCreator.CreateAsync` builds the body first (`BodyOf` throws for a bare, unfiled or outcome-assigned row, before anything is read), then `DecideAssigneeAsync` calls `AssignedToDefaults.ApplyAsync` directly, as `TaskActionCore` does: an in-memory `sprk_event` row, `triggeringContactId: null`, parent = (`sprk_event`, the source Action id). A contact found becomes `sprk_AssignedTo@odata.bind` = `/contacts({id})` plus a `MappedLookup(sprk_assignedto → contact)` in the one server create's mapped item. Blank leaves both out. No new dependency (the creator's existing app-only `IGenericEntityService`), so no DI change in `RulesModule.Executor.cs`. `OwnedByTheCreator` now names `sprk_assignedto` (any form: plain, `@odata.bind`, `_..._value`) as the creator's, so an outcome naming it is refused with that reason; `OutcomeColumns` is unchanged and lookup-free.

**What `ApplyAsync` reads.** Exactly one read: `IGenericEntityService.RetrieveAsync("sprk_event", <source Action id>, ["sprk_assignedtointernal", "sprk_assignedattorney1"])`, app-only. The source Action is the row the creator files the engine row under (`sprk_regardingevent`) and stamps as `sprk_sourceaction`: the C4 parent. Nothing an outcome names is read. A failed read is caught inside `AssignedToDefaults` (blank, `todo_unassigned` with `reason=parent_read_failed`); cancellation still propagates.

**Core-record fallback: NOT reached (open point for uac-r2 / the owner).** Condition 2 and the brief expected "then the core parent's pair". `AssignedToDefaults` consults the core record (FR-26 stamps on the new row) only when the direct parent is NOT one of matter / project / work assignment / event. The source Action is always an `sprk_event`, which carries both columns, so the Action is the only candidate: an Action that names no one gives a blank assignee even when its matter names someone. This is the same result `TaskActionCore` gives a Task regarding an event (the owner's "same as other Event tasks"). Getting the matter's person would need a change to the shared `AssignedToDefaults` (it would also change TaskActionCore and To Do generation) or composition outside it (a second call; not a reuse of the one rule). Not done; pinned by `AssignedTo_IsBlank_WhenTheSourceActionNamesNoOne_AndTheCoreMatterIsNotRead_AsAssignedToDefaultsDefines`, which flips if that is decided otherwise.

**Triggering person: none (app-only case).** `EvaluateActionPayload` is `(ActionEventId, RightId, FamilyId?, PassKey?, AsOfDate?)`, ids only; the handler records no person ("No person is recorded"); its one producer is `CompletionActionEnqueuer` (engine, app-only, PersonLessWriters). `EngineRunRoute` is `(Kind, RunId)`. So `null` is passed and the parent precedence applies; never `createdby`, never an email or name match. When task 417's person-started bulk run exists, it can pass that person's linked contact (TaskActionCore's `IIdentityNormalizationService.ResolveAsync(userId).ContactId` path, the task-141 link) into the same call.

**Conditions.** (1) Every engine row is filed: `BodyOf` throws on an empty source Action before any read, and when the one server create refuses (no source Action row, filing refused) nothing is written, assignee included. (2) Internal columns only, by `AssignedToDefaults`. (3) No notifier: the creator's constructor is `(RecordCreationService, IGenericEntityService, ILogger)`; nothing on the create path notifies. (4) Above. (5) Blank creates the row; `todo_unassigned` is a warning.

**Tasks only; Actions unassigned (main session, 2026-12-10).** The owner's decision covers Tasks. `EngineEventCreate.IsTask` (default `false`, fail closed) is set only by the creator's callers, never by outcome columns: `PlanExecutor.ClaimOf` sets it for a `CreateTaskIntent { EventKind: PlanEventKind.Task }` that the handler applies (`mode` not null); `HeldFieldChange.RaiseAsync` sets it `true`. Everything else stays unassigned with no read: SystemAction rows, completion Action rows (`CompletionActionEnqueuer`), other kinds' claim rows (UpdateField, Notify) and held confirmation/review items (no Task exists until a person confirms it, ADR-041). The matter-fallback behaviour is unchanged (as `AssignedToDefaults` defines it) and still pinned.

**ArchTest.** The in-memory row is a `new Entity(EngineEventColumns.Table)`, which the create census counts as a create site; listed in `RecordOwnerAssignmentCensusTests` as `Waived / Permanent` ("in-memory row … never written"), the same as the `InvoiceSubmissionService` probe precedent.

**Tests.** `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/EngineEventCreatorAssignedToTests.cs` (11: internal contact; attorney1; matter not read; blank + `todo_unassigned`; read failure blank; no source Action → nothing read and refused; outcome naming the assignee refused ×4 forms; no notifier) and 3 in `tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.EngineCreate.cs` through the real one server create (bind written; blank creates; unfiled → nothing written). Fail-before (behaviour neutralised, same seams): 9 failed / 154 passed of the 163 in the two classes; the 5 that passed before are the must-not-fire controls. After: 163 / 163.

Tasks-only round: `PlanExecutorTests.AssignedTo_IsDecidedForARuleTask_AndNeverForAnActionAClaimOrAHeldItem` (rule Task true; SystemAction, held Confirm/Manual item, Notify claim false); `UpdateFieldHandlerTests` asserts the HeldFieldChange create has `IsTask`; seam `EngineCreate_AssignedTo_IsNeverDecided_ForAnActionRow_AndNothingIsRead` (must fire: no bind, no read) and `EngineCreate_AssignedTo_OfAHeldFieldChangeTask_IsTheSourceActionsInternalContact` (through the real creator); the earlier seam Task tests now set `IsTask = true`. Fail-before (gating removed, callers' flags false): 4 failed of 2589 (`~Rules|~AssignedTo`). After: 2589 / 2589.

## Verification after the fix round (main session, 2026-12-10)

- Full ArchTests: PASS. The first full run failed one check (ADR-038 B3, a DI non-null assertion in UpdateFieldHandlerTests); the fix round fixed it.
- Publish size, compressed, against a fresh origin/master build (temporary worktree, removed afterwards): master 42.25 MB, this branch 42.97 MB, **+0.72 MB for the whole project branch**. Task 404 adds no package. Under +5 MB and under 55 MB total. Uncompressed: 140.00 vs 141.88 MB.
- `dotnet list package --vulnerable` (Sprk.Bff.Api): no vulnerable packages.
- /conflict-check equivalent: none of the 38 open PRs touches Services/Rules, RulesModule.* or EventStateColumns.
- **Open before 404 is complete:** the criterion "HeldFieldChange Task assigned to the responsible user" (F4). The engine-creator assignee proposal is reviewed by uac-r2 with no objection (see above) and is waiting for the owner's OK.

## 11. uac-r2 access review (gated after the merge, 2026-12-11)

Parts 1 and 2 (80d53944a0, a7c9c71d51) merged in #3971 (bbe36750c1) WITHOUT a uac-r2 access review; they were gated AFTER the merge, on 2026-12-11, before candidate 78. uac-r2's independent review found no F-class and ACCEPTED them (with bbba24be7d, 9bccfd30a5, d64478f717) for the next dev build: the allow-list is closed and server-side (four entries, IP ones refused; exact intent match; typed members only; enforced three times; handler unregistered); modes are config-only and an unknown mode means Never; no new routes (only the 409 mapping on the SystemAdmin-only POST /releases); redelivery fails closed.

Binding preconditions (each diff goes to uac-r2):

- **K1** the accept endpoint: Write on the TARGET row as the caller (ADR-008 filter, fail closed on fault or timeout); refuse contact and external callers; Read on the held-change Task too; one answer for no-such-held-change and another-row (AcceptHeldChange.cs:64 vs :81); an ArchTest pinning AcceptHeldChangeService's callers. Task **422**.
- **K3** held-change values: raise one only when the target is a child of the same source Action the Task is filed under (else refuse, or file under the target's parent); on a secure or Restricted target no current or proposed value in the Task text. Tasks **405**, **413**.
- **K2** provenance not field-secured: a known limit while the trust order guards only engine overwrites; field security if it must hold against users. Tasks 405, 413.
- **K4** any HeldFieldChange assignee goes through AssignedToDefaults and is re-reviewed. Tasks 405, 413, 421.
