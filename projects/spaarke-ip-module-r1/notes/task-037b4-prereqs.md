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
