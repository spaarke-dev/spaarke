# Task 037b slice b4 — prerequisite map (2026-12-15)

b4 = the creating Action (sprk_event) + `rules.evaluate` trigger (PassKey "ipmember") per member of a Completed wizard run; none on Failed. POML 037 constraints 54-58, 63(b). Not started: blockers below are out with rules-engine-r1 and uac-r2.

## Facts (from the code at 0354a54c82)

- No creating-event-type-code column on `sprk_ipfilingtype_ref` (`scripts/Set-IpReferenceSchema.ps1:92-105`; seed `scripts/seed-data/reference/sprk_ipfilingtype_ref.json`). `sprk_route` already distinguishes PCT national / regional phase.
- Base dates: `sprk_ipright.sprk_filingdate` and `sprk_nationalphaseentrydate` exist (`Set-IpRecordSchema.ps1:183,193`) and are read by `IpFactSource.cs:501,505`. The wizard writes only `sprk_targetfilingdate` (`IpFamilyWizardService.cs:760,1160`); members are Planned, so they normally have no base date at completion, and constraint 57 says no base date means no Action.
- `EngineEventCreator` is engine-only (`EngineEventWriterCallerGuardTests`); its allow-list pattern (`OutcomeColumns`, `OwnedByTheCreator`) can be copied, not reused. No ArchTest pins `RecordCreationPrincipal.ForSystem()` callers (#4107 OPEN).
- `rules.evaluate`: `EvaluateActionPayload(ActionEventId, RightId, FamilyId?, PassKey?, AsOfDate?)`; idempotency key = (Action id, right id, pass key) via `RunRecorder`. An Action id that is not stable across redeliveries would give a second evaluation.
- `sprk_event` has no IP run-key column.
- Task 062 expects to replace a "no-op creating-Action call point" in `IpFamilyWizardService`; that call point does not exist. 062 also raises creating Actions (gateway, single creates, wizard members); the raise mechanism is an open question there (062 trigger :83).
- ArchTests b4 would change: `IpWizardRunJobWriterGuardTests` (job's allowed Dataverse members, new writer caller set), `RecordOwnerAssignmentCensusTests` (new Routed entry). Must not touch `EngineEventWriterCallerGuardTests`.

## Open questions

- rules-engine-r1: Q1 Action for a Planned member at completion (base date = target filing date?) or wait until filed; Q2 does the completion trigger apply only to members with an Action; Q3 PassKey "ipmember"; Q4 filing type to code-group list.
- uac-r2: Q1 a fixed-body IP writer (`IpCreatingActionWriter`) while #4107 is open; Q2 idempotency: (a) new run-key column + alternate key, or (b) deterministic Action id from (run, member index) with an existence check under the writer identity filter (preferred, no schema).
- Owner: whether wizard-member creating Actions live in b4 (job) or in 062's gateway, once the rules-engine answer is in.
- Live DEV: the filing-type column + seed need owner OK at the time.

## uac-r2 rulings (2026-12-15)

- Q1 YES while #4107 is open, with conditions:
  - `IpCreatingActionWriter` writes the fixed server-built body only. Never origin 5, the four engine stamps, `sprk_engineright`, `sprk_eventtype_ref`, or any assignee, owner, access or landing column. Test: a b4 Action fails the engine K3 check.
  - The right is the run row's linked member right as read by the job, never a payload. At write time, re-check that the member is still linked to that run.
  - The `rules.evaluate` trigger: rules-engine's S2 ArchTest pins `EvaluateActionJobHandler.CreateJob`, the `EvaluateActionPayload` ctor and the "rules.evaluate" literal to `CompletionActionEnqueuer`. Ruling A ("as the user") is met by the wizard-time AppendTo check on each linked right. So enqueue only for members linked under that check, add the b4 job to the S2 allow-list in the same PR (must-fire controls kept), and tell rules-engine (their pin).
  - Ownership goes through `RecordOwnershipResolver`, with a must-fire test for a secure family. Add a census entry and a caller pin (the job only).
- Q2 (b) accepted: a deterministic Action id from (run, member index), with an existence check under the writer's identity filter. If a row sits at that id but the writer did not create it, the member ends with its own stable failure code (ids only), is never counted as created and is never enqueued. Tests: that case, and a duplicate delivery (no second Action, no second enqueue).
- uac-r2 reviews b4 in two passes.

## rules-engine-r1 answers (2026-12-15)

- Q1 wait: a Planned member gets no creating Action at completion. No rule triggers on a planned or target date (Helios R-22, OQ-4). Never set `sprk_basedate` from `sprk_targetfilingdate`. The Action is raised when the right gets its filing or entry date, through the single-right path (062).
- Q2: a4ed923b40 applies only to members that get an Action at completion (created already filed or entered, with the base date set). Planned members get their trigger later, from 062.
- Q3: PassKey "ipmember". Since R3 (#4358), `CreateJob`, the `EvaluateActionPayload` ctor and the "rules.evaluate" literal are IL-pinned to `CompletionActionEnqueuer` (`EvaluateActionProducerGuardTests`). A new producer needs an engine-owned entry point (rules-engine proposes it; uac-r2 reviews). That differs from uac-r2's "add the job to the S2 allow-list"; settle it in 062. ipmember runs stay untrusted for recalculation until the 037b run row is on master (#4340).
- Q4: propose codes from `sprk_route` (PCT national phase or regional phase gives NATIONAL_PHASE_ENTRY, else FILING), leaving non-filing types empty, and send the full list for confirmation.

## Consequence

In R1 the wizard creates every member Planned (`IpFamilyWizardService.cs:511`, `ReadPlannedStageAsync`; only `sprk_targetfilingdate` is written), so no member qualifies at completion. b4 has no members to act on. Recommendation (awaiting owner): close b4 as "no completion Action or trigger in R1", record the contract wording, add a test that a Completed run writes no `sprk_event` and enqueues no `rules.evaluate`, and move the creating-Action writer, the filing-type code column and the trigger to 062 (uac-r2's writer and idempotency rulings carry over to 062).
