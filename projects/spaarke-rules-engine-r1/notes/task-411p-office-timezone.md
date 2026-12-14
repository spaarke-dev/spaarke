# Task 411-pre: the office time zone column (`sprk_officetimezone`)

> 2026-12-14. The owner approved this on 2026-12-14 as its own task before 411. Item 3's shape was approved by the main session the same day (uac-r2 reviews it). Spec: `task-411-design-decisions.md` decision 1, plus uac-r2's condition of 2026-12-11. POML: `tasks/411p-office-timezone-column.poml`. Branch `work/spaarke-rules-engine-r1-ttz`, cut from master 1350643e32. Nothing was pushed. Nothing touched a live environment.

## Status

| Item | State |
|---|---|
| 1. Schema: `sprk_officetimezone` in `Deploy-RulesEventSchema.ps1`, Pester, data-model doc | done; not applied |
| 2. Writer-only: `EngineEventColumns.WriterOnly`, must-fire / must-not-fire on every BFF write path | done |
| 3. Engine stamp at create | done, as the main session approved on 2026-12-14 (below) |
| 4. Reader for 411: `EngineEventColumns.ReadOfficeTimeZone` | done; its shape and TZDB check are now `EngineEventColumns.ZoneIdProblem`, shared with the writer |
| 411 POML corrections | applied to `tasks/411-miss-sweep.poml` |

## 1. Schema

- **Type and width.** Text, 64 (`Kind = 'String'`, group `provenance`), the same idempotent spec list as the other columns, in dry-run by default.
- **Why 64.**
  - It is the calendar loader's own limit on a calendar's `timeZone` (`CalendarLoader.ReadTimeZone`: 1 to 64), so every zone a release can carry fits.
  - The longest IANA id is 32 characters.
  - The width is `EngineEventColumns.OfficeTimeZoneMaxLength`.
- **Field security.** Not field-secured, like the other stamps: the BFF write path decides who writes it (task 305). This is the known limit **K3** (uac-r2): a person can write the stamps natively, past every BFF guard. The reader therefore trusts the zone only on a row this application created for nobody (§4). A native edit of the zone on such a row is still trusted until field security ships (uac-r2 K3-a, bounded by K3: the same user can edit `sprk_finalduedate` natively). `sprk_officetimezone` and `sprk_candidatepayload` are now on the K3 field-security list in `task-700-dev-apply-plan.md` §8.
- **Pester.** The expected-columns map gains the column, the max is asserted as 64, the idempotent re-run skips 24 items (22 columns, the key and the option), and there is one must-fire test for a same-name column of another type (exit 2).
- **Data model.** One row in `docs/data-model/sprk_event-related-tables.md`, marked "planned; not yet applied", as the other task 300 and 500b-1 rows are.

### DEV apply (on the owner's go; not run by this task)

```powershell
# from the repo root, signed in with az CLI as the operator
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -PlanOnly                                                  # no connection
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # read-only: expect WOULD CREATE sprk_officetimezone (String); see below
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply  -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # creates the missing columns only, publishes sprk_event
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # exit 0
```

- **What already exists on DEV.** The task 300 items are on DEV (`task-700-dev-apply-plan.md`: 22 created, then 22 skipped, Verify PASS). I could not confirm from the repo whether `sprk_candidatepayload` (500b-1) has been applied yet. If it has not, `-WhatIf` also lists it, and `-Apply` creates both columns.
- **Reading the result.** `-Apply` skips every existing item. Exit 2 means a conflicting same-name column: stop and escalate.
- **Afterwards:** copy the column into the SpaarkeMaster solution source, as for 500b-1.

## 2. Writer-only

- `EngineEventColumns.WriterOnly` gains `OfficeTimeZone`.
- `RecordTableRules` reads that list, so `sprk_event`'s `WriterOnlyColumns` and `MappingProtectedColumns` both carry the column.
- `EngineEventCreator.OwnedByTheCreator` refuses an outcome's ordinary column naming it ("an engine stamp"). Only the engine stamp path can write it.

The tests sit in the existing guard suite, `tests/integration/data-mutation/Rules/EngineInvariantTests.cs`, in the "Task 411-pre" section:

- **must-fire**
  - `RefuseWriterOnlyColumns` and `RefuseAppOnlyWrite` (as AppOnly, Caller and Playbook), in three key forms.
  - A person's create (`CallerBlockedColumnRefusal`).
  - The Update Record node, a confirmed proposal written as the person, and a playbook's output mapping: refused, nothing written.
  - A field-mapping push rule aimed at the column is skipped, and the rest of the push is written.
  - An engine outcome's `Columns` naming the column is refused by `EngineEventCreator.BodyOf`.
- **must-not-fire:** `sprk_officetimezones`, `xsprk_officetimezone`, `sprk_timezone`, `utcconversiontimezonecode`, `timezoneruleversionnumber`; the same name on `sprk_todo`; a create naming only ordinary columns.
- The registry test's explicit list gains `sprk_officetimezone`.
- The new assertions avoid `?.RefusalCode.Should()`. That chain skips the assertion when the refusal is null, so a must-fire written that way cannot fail (see "Noticed").

## 4. Reader: `EngineEventColumns.ReadOfficeTimeZone(Entity row, Guid app)`

It returns an `OfficeZoneRead(DateTimeZone? Zone, string? ReasonCode)`; exactly one of the two is set.

| Case | Result |
|---|---|
| Not `IsEngineStamped` (a person's row; any required stamp missing; origin not Engine), **or not `EngineTaskRow.IsAppCreated(row, app)`** (created by a person, on a person's behalf, or by the BFF FOR a person: `sprk_createdbyperson` set; uac-r2 pass 1 F). The caller selects `EngineTaskRow.CreatorColumns` | `office_zone.not_engine_task` |
| Engine Task, no value or empty | `office_zone.missing` (Tasks created before the column, or a zone unknown at create) |
| Longer than 64 characters, padded, or a character outside `A-Za-z0-9/_+-` | `office_zone.invalid` (no trim, no case fold) |
| Well formed but not an id of the pinned TZDB (`CanonicalIdMap`): wrong case, `UTC+01`, a Windows zone name, `Local`, an invented zone | `office_zone.unknown` |
| A pinned-TZDB id, canonical or alias (`America/New_York`, `US/Eastern`) | the zone |

- **No fallback anywhere.** There is no UTC or server-zone fallback on any path (uac-r2 must-fire). The caller (411) skips the row and counts the code.
- **Why `CanonicalIdMap` as well as `GetZoneOrNull`:** `DateTimeZoneCache.GetZoneOrNull` also accepts fixed-offset ids such as `UTC+01`. Those are not IANA zones, and no calendar can carry one.
- **Tests:** `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/OfficeTimeZoneReaderTests.cs`.

## 3. The engine stamp at create (main-session decision 2026-12-14; uac-r2 reviews it)

Approved as the recommended shape. The code does not have a Task's zone at create by itself: `OutcomePlan` carries only `CalendarVersions` (`USPTO 2027.1`), `CreateTaskIntent` carries no calendar, and the release's `CalendarSet` lived only in the job's fresh evaluation and the interactive service. The shape below supplies it without changing the plan model (no plan hash change).

| Part | Where | What |
|---|---|---|
| The calendar | `PlanExecutor.OfficeZoneOf(request, intent)` | The intent's own roll calendars (`intent.Trace.Steps[*].Roll.CalendarId`). **The evaluator traces a roll only when it moved the date** (or left coverage; `FormulaEvaluator.Roll`), so a Task whose date no roll moved takes the plan's calendars (`CalendarVersions`, the text before the first space), and in a plan of two zones gets `office_zone.ambiguous` (uac-r2 K1-a: fails closed, counted; pinned by `ATaskWhoseRollDidNotMove_IsAmbiguousInAMixedPlan`). Deriving the roll calendar from the release rule instead would carry the rule content to the executor as well; not done. Exactly one zone id among them is the Task's (two calendars of one zone are one zone). **An alias and its canonical id (`US/Eastern`, `America/New_York`) count as two zones**, so ambiguous (uac-r2 K-c, accepted). |
| The transport | `PlanExecutionRequest.OfficeZones` (`IReadOnlyDictionary<string,string>?`, calendar id → IANA id), built by `PlanExecutionRequest.OfficeZonesOf(CalendarSet?)` | Filled by the job's fresh evaluation (`content.Calendars`), by `InteractiveRulesService` (the `Evaluated` record carries it to the commit), and by the job's resume (`OfficeZonesOfReleaseAsync`). Null means the release's calendars could not be read. |
| Resume | `EvaluateActionJobHandler.OfficeZonesOfReleaseAsync` | Reads the run's release BY ITS ID, as the provenance read does: `ReleaseManifestRow.RuleSetIdFor` → `RuleStore.ReadReleaseRowAsync` (same release id; same content hash as the run recorded; a run that recorded none is refused too, uac-r2 pass 1 K-b) → `ReadVerifiedBundleAsync` (Ok) → its calendars. Any miss (no row, another hash, no recorded hash, not verifiable, an unusable id, a fault, no store) gives null and one warning `OfficeZonesUnavailable` (50512: run id, release id, reason). **Never `LoadCurrentAsync` in its place.** The plan still executes. |
| The stamp | `EngineEventStamp.OfficeTimeZone`; `EngineEventWriter.CreateStampColumns` | Written beside `CalendarVersion`, at create only, and only when `EngineEventColumns.ZoneIdProblem` accepts it: the same pinned-TZDB check the reader uses (one helper, extracted from the reader). It is not one of the four required stamps (`Problem()` ignores it), so it never refuses a create. |
| Which rows | `PlanExecutor.ClaimOf` | Every `CreateTaskIntent` with `EventKind` Task, whatever the gate: Auto, Draft-held, Confirm-held and Manual-held claim rows all carry it. A system Action, a Notify or a Close row carries none. |
| Held items | `EngineEventWriter.ConfirmAsync` (unchanged) | The 409b confirm is an update that never names the column, so the zone the claim row was created with stays (test `Confirm_KeepsTheOfficeZone`). |
| Missing or invalid | `PlanExecutor.RunIntentAsync` | Left empty; a Task (or held Task item) created with no zone logs one warning `OfficeZoneNotStamped` (50511) with run id, event id, intent id and the code. Ids only. Only the delivery that created the row counts it (a held claim is not counted again). |

**Codes (stable).** `office_zone.calendars_unavailable` (no map: resume could not read the release), `office_zone.no_calendar` (no roll and no plan calendar), `office_zone.calendar_unknown` (a calendar that is not the release's), `office_zone.ambiguous` (more than one zone), and from the shared check `office_zone.invalid` / `office_zone.unknown`. Event ids 50511 and 50512 are in the rules evaluation range (50500-50519) in `RulesEvaluationEvents`.

**Rejected:** refusing the create for a missing zone (a deadline Task would not exist at all; the brief's literal "as for a missing required stamp" was overruled by the main session); option (c), the zone in the plan model (plan JSON, hash, golden suites, in-flight resume hash checks).

**Tests.**

- `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/Core/PlanExecutorOfficeZoneTests.cs`: the decision (roll decides; the plan's one zone; two zones; no map; unknown calendar; no calendar; five invalid zones), the claim stamp (Auto, Confirm-held, Manual-held carry it; system Action and no-map carry none), `CreateStampColumns` (writes a valid id, leaves out four bad ones and still writes the stamps), and the count (one warning, code and ids only, not repeated on a redelivery).
- `tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.EngineOfficeZone.cs`: the real `PlanExecutor`, `CreateTaskHandler`, `EngineEventCreator` and `RecordCreationService`; an Auto Task and a Confirm-held item both reach the create with the zone (the engine route lifts the writer-only refusal); with no map, `Mars/Olympus` or `UTC+01`, both rows are created without it.
- `EvaluateActionJobHandlerResumeTests`: the fresh evaluation hands over its release's zones; a resumed plan gets its own release's zones after a later release is applied (must-not-fire); a resumed plan whose release row is gone or carries another content hash gets null, not the current release's (must-fire), and still executes.
- `InteractiveRulesServiceTests.Commit_WithTheMatchingHash_ExecutesThePlan`: the commit's request carries the zones.
- `ClosureConfirmServiceTests.Confirm_KeepsTheOfficeZone`: a confirmed held Task keeps the zone; the confirm's write does not name it; `ReadOfficeTimeZone` reads it after.

## Component justification (CLAUDE.md section 11)

**The column**

1. **Existing:**
   - `sprk_calendarversion` names the calendar release, not its zone.
   - The calendars' `timeZone` lives in content, not on the Task row.
   - `sprk_event` has no zone column, only the platform's `utcconversiontimezonecode` and `timezoneruleversionnumber`, which are for user-local date-times.
2. **Extension:** the column joins task 300's stamp set, in the same script, list and writer. Reading the IP right's office instead (option B) was rejected in decision 1.
3. **Cost of doing nothing:** 411 cannot tell a Task's office-local date (FR-21, NFR-05) without a person-writable or guessed zone.

**The reader**

1. **Existing:** `IsEngineStamped`; `CalendarLoader.ReadTimeZone`, which is private and reads content JSON, not a row.
2. **Extension:** the reader sits beside `IsEngineStamped` and asks it first.
3. **Cost of doing nothing:** each reader of the column would choose its own fallback for a bad value, and the uac-r2 "no UTC fallback" condition would depend on each of them.

## Corrections to the 411 POML (applied)

- **Recipients:** notify only the Task's assignees. That means 421's closed map, with each recipient checked by `NotificationRecipientAccess.CheckAsync` at delivery; only Allowed delivers. There is no docketing owner or supervising attorney in R1, because there is no stored source for either (decision 4).
- **Test folder:** one folder, `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Sweeps/Miss/`. It mirrors the source folder `Services/Rules/Sweeps/Miss/`, as `Services/Rules/Execution/` does. The ADR-038 constraint line said `.../Rules/MissSweep/`; it now matches the outputs.
- **Added constraint:** read the zone only with `EngineEventColumns.ReadOfficeTimeZone`. A row it gives no zone for is skipped with a counted diagnostic: no miss and no UTC fallback (must-fire).

## Seeding proofs

Each guard was broken in turn in `EngineEventColumns.cs`, rebuilt, and the 411-pre tests run (the filter was `OfficeTimeZoneReaderTests|EngineInvariantTests`). The good file was restored after each seed (byte-compared).

| Seed | Tests that failed |
|---|---|
| A. `OfficeTimeZone` removed from `WriterOnly` | 11: every 411-pre writer-only must-fire (identities x 3 forms, person create, the three generic updates x 3 forms, field-mapping push, outcome columns), the column test, and the 305 registry list |
| B. The `IsEngineStamped` check removed from the reader | 1: "a row that is not engine-stamped gives no zone" |
| C. UTC returned for an unknown id | 5: `Europe/Atlantis`, `europe/berlin`, `EUROPE/BERLIN`, `UTC+01`, `Local` |
| D. The stored value trimmed | 4: the padded and whitespace cases |
| E. The `CanonicalIdMap` check removed (fixed-offset ids accepted) | 1: `UTC+01` |
| F. UTC returned for a missing zone | 2: null and empty |
| Schema: the script from before this task | Pester: 6 of 32 fail (plan, WhatIf, Apply, idempotent re-run, the new conflict case, the task 300 brief check) |

**Item 3 (the stamp).** Each seed was applied to the source, rebuilt, the item-3 tests run, and the good file restored (byte-compared). Filters: executor = `PlanExecutorOfficeZoneTests` plus the seam file (18 tests); job = `EvaluateActionJobHandlerResumeTests` (11).

| Seed | Tests that failed |
|---|---|
| S1. `ClaimOf` never stamps the zone | 3: the claim-row test, the count test, the seam test |
| S2. Held items not stamped (only when a mode applies) | 2: the claim-row test, the seam test (its held row) |
| S3. `CreateStampColumns` writes the zone unchecked | 1: the create-stamp test |
| S4. UTC when no calendars were given | 3: the decision, the claim-row test, the seam no-map case |
| S5. UTC when two zones apply | 2: the ambiguous decision, the count test |
| S6. The roll calendar ignored (plan calendars only) | 4: roll decides, ambiguous (rolled on two zones), unknown calendar, the count test |
| S7. The resolver skips the TZDB check | 5: every invalid-zone case |
| S8. The miss logged at Debug, not counted | 1: the count test |
| S9. The fresh job passes no zones | 2: the evaluation test, the resume must-not-fire (its first request) |
| S10. The resume passes no zones | 1: the resume must-not-fire |
| S11. The resume falls back to the current release | 2: both resume must-fire cases (gone, content differs) |
| S12. The resume skips the content-hash comparison | 1: the content-differs case. The first form of this test changed the release row's own hash; that also broke the bundle's verification, so the seed survived. The test now changes the run's recorded hash, leaving a verifiable row, and the seed fails it. |
| S13. The interactive commit passes no zones | 1: `Commit_WithTheMatchingHash_ExecutesThePlan` |
| S14. The 409b confirm clears the zone | 1: `Confirm_KeepsTheOfficeZone` |

**uac-r2 pass 1 (the fix commit).** Each seed applied, rebuilt, run, restored (byte-compared).

| Seed | Tests that failed |
|---|---|
| P1. `ReadOfficeTimeZone` drops the `IsAppCreated` check | 2: the person-created row (by a person, on a person's behalf, no creator; and no app id), the row created FOR a person |
| P2. The resume's pre-fix hash check (`contentHash is not null && …`) | 1: the run-recorded-no-hash case. A first seed that only disabled the new branch survived, because the next comparison also refused a null; the exact pre-fix code fails it. |

## Gates

The machine was shared, so suites ran one at a time.

**uac-r2 pass 1 fix**

| Gate | Result |
|---|---|
| Format, the 7 changed .cs files | exit 0 |
| Build BFF; build test project | 0 errors, 0 warnings each |
| Filtered (`OfficeZone\|OfficeTimeZone\|EngineEvent\|EngineInvariant\|EvaluateActionJobHandler\|PlanExecutor`, plus the confirm test) | 423 / 423 |
| Seam filter | 3750 passed, 20 skipped, 6 failed: the master `NoticeGroupSeamTests` defect |
| ArchTests, full | 3472 / 3472 |

**Item 3 (commit 345aa56a73)**

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --verify-no-changes`, the 11 changed .cs files) | exit 0 |
| Build `src/server/api/Sprk.Bff.Api/`; build of the unit test project | 0 errors, 0 warnings each |
| Filtered unit (`Rules\|EngineEvent\|CreateTask\|WriterOnly\|OfficeZone`) | 4369 passed, 6 failed: the master `NoticeGroupSeamTests` defect (below) |
| Seam filter (`FullyQualifiedName~Seam`) | 3750 passed, 20 skipped, the same 6 failed |
| ArchTests, full | 3472 / 3472 |
| Pester | 32 / 32 (script unchanged by item 3) |
| Full unit | 65,548 passed, 47 skipped, 7 failed: the 6 `NoticeGroupSeamTests`, plus the `ProvisionProjectIdempotencyTests` timeout flake under load |
| Publish size (`dotnet publish -c Release`, zipped, 185 files each; `git archive` into `C:\tmp\ttz-pub`, removed after) | base 1350643e32: 44,263,305 B. Branch 345aa56a73: 44,265,205 B (**+1,900 B** for all of 411-pre). origin/master has moved to b6bd13d110 (6 commits, 44,282,335 B), so a delta against it measures other work. |
| Packages | none added |

**Items 1, 2 and 4 (commits 51c8eb0b65, 4b674ae6f9)**

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --verify-no-changes`, the 3 changed .cs files) | exit 0 |
| Build `src/server/api/Sprk.Bff.Api/` | 0 errors, 0 warnings |
| Build of the unit test project | 0 errors, 0 warnings |
| Filtered unit (`Rules\|EngineEvent\|CreateTask\|WriterOnly`) | 4349 passed, **6 failed: `NoticeGroupSeamTests`, which also fail on clean master** (below) |
| Seam filter (`FullyQualifiedName~Seam`) | 3746 passed, 20 skipped, the same 6 failed |
| ArchTests, full | 3472 / 3472 |
| Pester (`tests/scripts/Deploy-RulesEventSchema.Tests.ps1`) | 32 / 32 |
| Full unit | 65,525 passed, 47 skipped, 7 failed: the 6 `NoticeGroupSeamTests` above, plus `ProvisionProjectIdempotencyTests` (a known load flake: a timeout under the full run; passes 55 / 55 alone) |
| Publish size (`dotnet publish -c Release`, zipped; `git archive` of each commit into `C:\tmp\ttz-pub`) | origin/master 1350643e32: 44,263,634 B. Branch 4b674ae6f9: 44,264,409 B (**+775 B**). 162 files each. |
| Packages | none added, so no new CVE surface |

**A defect on master, not caused by this task.** `tests/integration/seam/Rules/NoticeGroupSeamTests.cs` fails 6 of 6 on clean master 1350643e32: `Unable to resolve service for type RecordCreationService while attempting to activate EmailDraftHandler`, at `NoticeGroupSeamTests.World.Executor()`.

- **Cause:** 407b (#4282) gave `EmailDraftHandler` a `RecordCreationService` dependency. 407c (#4283) merged afterwards with a seam world that does not register that service.
- **Proof that it predates this task:** a `git archive` of origin/master was built and run with the same filter: 6 failed, 0 passed.
- **Not fixed here:** it is outside this task's scope. It needs filing and a fix on the rules branch.

## Noticed (not changed)

- **Assertions that could not fail (fixed in 01665d36c0, as the main session asked).** Several existing writer-only assertions used `X?.RefusalCode.Should().Be(...)`. When `X` is null, the chain skips the assertion, so it could not fail. Each now asserts the refusal is non-null first; all still pass (111 / 111), so no writer-only gap was hiding behind them. `RefuseFixedAfterCreateColumns(...)?.RefusalCode.Should().NotBe(...)` in `EngineInvariantTests` was left as it is: it is a must-not-fire, and null is a valid answer there.
  - `EngineInvariantTests.EveryStamp_IsRefused_ForEveryIdentity`: its `RefuseAppOnlyWrite` lines. Its `RefuseWriterOnlyColumns(...)!.Reason` line does hold.
  - `EngineInvariantTests.TheRuleKey_IsRefused_InEveryForm`.
  - `CandidateStorageContractTests.EveryIntakeColumn_IsWriterOnly`.
- **Index drift.** `check-task-status-drift.ps1 -Project spaarke-rules-engine-r1` reports 6 POML/INDEX mismatches that were there before this task (418, 420, 421, 500 among them); none is 411 or 411p.
