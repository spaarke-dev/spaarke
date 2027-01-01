# 046: the Don't Monitor route

## Slice 1 (2026-12-31): the schema and the baseline answer

No route, filter, service, Decision Record entry, regarding map or lineage row yet; those are slice 2. Nothing was run against an environment.

### The two lookups on `sprk_decisionrecord`

| | Budget | Budget revision |
|---|---|---|
| Column | `sprk_regardingbudget` | `sprk_regardingbudgetrevision` |
| Schema name | `sprk_RegardingBudget` | `sprk_RegardingBudgetRevision` |
| Target | `sprk_budget` | `sprk_budgetrevision` |
| Relationship | `sprk_decisionrecord_regbudget` | `sprk_decisionrecord_regbudgetrevision` |
| Delete, Archive | RemoveLink | RemoveLink |
| Assign, Merge, Reparent, Share, Unshare, RollupView | NoCascade | NoCascade |
| Column auditing | on | on |
| Field security | none | none |

- **Script:** `Setup-OnboardingBatchSchema.ps1 -IncludeDecisionRecordBudgetLookups`, section G. A run writes only with `-Apply`; the dry run (the default), a second run and `-VerifyOnly` work as in section D.
- **Solution source:** `Entities/sprk_DecisionRecord/Entity.xml`, `Other/Relationships.xml`, `Other/Relationships/sprk_Budget.xml`, `Other/Relationships/sprk_BudgetRevision.xml` (new). Written by hand, as the task says; `IntroducedVersion` is 1.6.0.0, the version of the source. After the live run, compare a fresh export with them.
- `DecisionRecordBudgetLookupsGuardTests` compares script and source, casing included.

### The record type row of `sprk_budgetrevision`

| Column of `sprk_recordtype_ref` | Value |
|---|---|
| `sprk_recordlogicalname` | `sprk_budgetrevision` |
| `sprk_recordtypename`, `sprk_recorddisplayname` | Budget Revision |
| `sprk_recordtypecode` | `BDRV` |
| `sprk_recorddisplaynamefield` | `sprk_name` |
| `sprk_regardingfield` | `sprk_regardingbudgetrevision` |
| `sprk_regardingrecordnumberfield` | empty |

Section G creates it when no row names the table. Two rows, or one with other values, stop the run before any write. Provisioning seeds the same row (`DataverseWebApiRecordTypeSeeder`). The code is unique among the seed's codes and the invoice line's `INVL`, which only its own script creates.

### `SignalBaseline.BaselineRecordAsync`

| The record | Answer | Test |
|---|---|---|
| Not returned by the read | Failed, `record_not_returned`; nothing evaluated or written | `BaselineRecord_ThatTheReadDoesNotReturn_IsFailed_AndWritesNothing` |
| Returned, not flagged | Completed, as before | `BaselineRecord_ThatIsNotFlagged_IsLeftToRaise` |
| Returned, flagged | The pass, as before | `BaselineRecord_ASubject_IsBaselined_KeepsItsFlag_AndASecondRunChangesNothing` |

`SignalEvaluator.JudgeAsync` is the read of `LeftOutAsync` before its filter: it also returns the records that count.

### Proofs

Each rule was broken once, the named test failed, and the file was restored. The script's rules were broken on a copy, against the fake.

| Broken | Failed |
|---|---|
| The not-returned case is passed over | `BaselineRecord_ThatTheReadDoesNotReturn_IsFailed_AndWritesNothing` |
| The seed's code is `BDRX` | `Onboarding046_TheSchemaScriptsBudgetRevisionRow_HasTheValuesOfTheSeed` |
| `Entity.xml`: casing of a schema name | `DecisionRecordBudgetLookupsGuardTests.TheSolutionSourceEqualsTheScript` |
| Script: casing of a schema name | section G, "sends the names, targets and cascade of the list" |
| Script: no cascade passed to the create | section G, the dry run, the first and second live run, the cascade sent |
| Script: a third lookup, on `sprk_signal` | section G, the dry run and the live run |
| Script: the two lookups are not audited | section G, the dry run, the live run, "fails when one of them is not audited" |
| Script: the row is always created | section G, the second run, two rows, other values, an inactive row |
| Script: the cascade check passes over the two | section G, "-VerifyOnly fails on another cascade" |
| Script: writes with no mode switch | mode switches, "with no mode switch is a dry run" and "does not say an existing table was completed" |
| Script: `-Apply` is not refused with `-DryRun` or `-VerifyOnly` | mode switches, "refuses -Apply with -DryRun" and "with -VerifyOnly" |

`DecisionRecordBudgetLookupsGuardTests.GuardFires` changes one value at a time in the real files (in memory): casing, target, relationship name, cascade.

### Open

- **Role grant.** The role source holds `prvAppendTosprk_BudgetRevision`. The live grant is not applied (`projects/spaarke-ontology-platform-r1/notes/security-roles.md` section 21).

## Slice 2: the route

`POST /api/monitoring/records/{table}/{id}/dont-monitor` sets and clears `sprk_dontmonitor` and records the decision. Nothing was run against an environment.

### Placement and the three answers per new surface

In the BFF (`bff-extensions.md`): the record's rights are asked with the caller's own token. No package, no background work, no new column.

| New | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| The route and `DontMonitorAuthorizationFilter` | The generic record writers refuse the flag (043) | None of them takes a reason or runs a pass | A flag that an import set can never be cleared |
| `DontMonitorAccess` | `RecordRouteAccessAuthorizationFilter`, `OnboardingCapabilityAuthority` | The first answers a fault as a missing right and knows no team; the second has no record | The rights cannot be asked again before the write |
| `DontMonitorService` | `SignalBaseline`, `DecisionRecordWriter` | Each does one step; the order, the confirmation and the row version belong to neither | A clear raises everything that holds already |
| `RecordBaseline` (delegate) | `PolicyRetiredClosure`, the same pattern | `SignalBaseline` is sealed | The order of a clear is not testable |
| `MonitoringModule` | `OnboardingAdminModule` held 043's registration | Don't Monitor is no onboarding feature (ADR-010: one module per feature) | `SignalBaseline` is not registered |
| The writer's entry, `DontMonitorDecisionKey`, `DontMonitorFiling`, `decision_dont_monitor_lookup_failed` | The entries of an import batch and of a match | Each has its own key, catalog and facts; only this one hands a preflight's owner and filing to the write | A flag changes without a decision, or a refusal is found after the change |
| The monitoring set of the action catalog | The onboarding set | No other entry may accept these codes | The record class cannot be derived |

### Answers of the route

| Code | Status | When |
|---|---|---|
| (none) | 200 | Done, or done before. `changed` says whether this call changed the flag |
| `MONITORING_RECORD_NOT_FOUND` | 404 | No such record, no Read, a table without the flag: one answer |
| `MONITORING_RECORD_WRITE_REQUIRED`, `MONITORING_ADMIN_REQUIRED` | 403 | Read but no Write; no member |
| `MONITORING_INVALID_REQUEST` | 400 | The body |
| `MONITORING_BASELINE_BUSY` | 409 | The pass could not get or keep the lease |
| `MONITORING_BASELINE_FAILED` | 503 | Any other answer of the pass but Completed, a fault, the 90 seconds |
| `MONITORING_CONFIRMATION_REQUIRED` | 409 | With `confirm` (`willRaise`, `refused`, `passedOver`, `passedOverOthers`) and `pastDue` |
| `MONITORING_REQUEST_ID_USED` | 409 | The `requestId` is recorded with another value, reason or person |
| `MONITORING_RECORD_CHANGED` | 409 | The row version changed twice |
| `MONITORING_DECISION_REFUSED` | 409 | No Decision Record can be filed about the record; asked before the pass and the flag |
| `MONITORING_UNAVAILABLE` | 503 | A question or the flag write was not answered |
| `MONITORING_DECISION_NOT_RECORDED` | 503 | The flag was changed, its record was not written; the same request writes it |

The last five are not in the task file. They keep ends apart that need different actions of the caller.

### Who can read the reason

The reason is in `sprk_reason` of the Decision Record and nowhere else: not in the facts, not in a log.

- **Owner.** `DecisionRecordWriter.OwnershipContextOf` asks for the owner with the core record first, then the subject, then every stamp. A record about a budget or a revision names the same matter or project as one about that matter or project, so it has the same owner. Tests: `DontMonitor_TheOwnerOfABudgetOrRevisionsRecord_IsThatOfItsMatter` (secure and ordinary, both tables) and `DontMonitor_AMatterAndAProjectOfWhichOneIsSecure_AreOwnedAsSecure`.
- **Lineage.** `SecureChildLineage` has both lookups on `sprk_decisionrecord`, beside `sprk_matter` and `sprk_project`; `ExternalMarker` stays None.
- **Routes of the BFF.** The worklist reads a Decision Record as the caller (`WorklistDecisionRecord`). The review of an invoice is the exception: `InvoiceReviewReadService.ReadHistoryAsync` reads the records about the invoice as the application, with the reason. So the reason of a decision about an **invoice** is also shown to everyone who may open its review. The external outcome of an invoice takes the reason from the record of a line decision only (`FirmFindingsProjection`), so never from this one. No route shows the records of a budget or a revision.

Answer: for a budget or a revision, the same people as for the same record about its matter. The guide and the route's help text say so, and name the invoice.

### Deviations

1. The reason is not repeated in the facts. The task file lists it among them; the other entries keep it in `sprk_reason` only, and the content hash covers it.
2. `sprk_budgetrevision` is in `OwnershipParents.Tables`, last, so that the new edge needs no baseline entry. `RecordOwnershipResolver.IsReparentableChild` is then true for it; generic writes to that table are refused anyway. The client's `OWNERSHIP_CHILD_TABLES` follows (one line, pinned). `$OwnershipChildren` in `scripts/Deploy-SecureChildNewCommands.ps1` was behind that list before and is unchanged.
3. `MonitoringAdministrators.IsMemberAsync` answers null when a read failed (043: false). Only true admits.
4. The passes of both attempts of one request share the 90 seconds.
5. `RecordProcedureDecisionJob` classifies the new refusal reason (a guard asks it of every reason).

### Limits

- The stamps of a record about a budget revision do not follow a later move of the budget. A record about a budget is repaired by the stamp job, when its writes to Decision Records are released.
- `monitoring.flag.*` is not shown in the Decided tab.
- A record whose pass needs more than 90 seconds in one go does not complete by itself: the pass has no cursor, and a repeat starts at the first policy and skips only what is written. Measure one record on DEV before the live step.
- A record that gets no owner for a Decision Record, such as an unfiled one without an owning unit, is refused before the flag.
- Two calls at the same time with one `requestId` and opposite values: both can pass the lookup. The second then finds the other's record and answers `MONITORING_DECISION_NOT_RECORDED`; its repeat is `MONITORING_REQUEST_ID_USED`.
- A flag write whose answer is lost is `MONITORING_UNAVAILABLE`. The repeat finds the value and writes the record with the sentence that the flag had it already.
- No build with these lines runs in an environment before the two columns exist there; the way back takes the build first. Deleting a budget or a revision removes the link of its records only.
- The two lookups and the `BDRV` row are on DEV since 2027-01-01. The owner decides whether they stay; nothing here relies on them.

### Proofs

Each rule was broken once, the named test failed, and the file was restored.

| Broken | Failed |
|---|---|
| A clear without the pass | `APassThatDidNotComplete_ClearsNothing` and 20 more |
| Only Busy refuses, not every answer but Completed | `APassThatDidNotComplete_ClearsNothing` |
| Any `confirm` is accepted | `AConfirmThatSaysAnythingElse_ClearsNothing` |
| `Refused` above 0 needs no confirmation | `EachOfTheThree_NeedsAConfirmation` |
| The rights are not asked again after the pass | `ARightLostDuringThePass_ClearsNothing_AlsoWithAConfirm` |
| The key is not looked up first | `ARepeat_WritesNothing_AlsoWhenTheFlagWasChangedSince` |
| The newest decision counts with either value | `AFlagThatWasChangedWithoutADecision_IsRecorded_AlsoWhenTheNewestDecisionSaysTheOther` |
| The oldest decision counts as the newest | `DontMonitor_TheNewestDecision_IsTheWritersLastOneAboutTheRecord` |
| The owner is not asked before the flag | `ARecordWithoutAnOwnerForItsDecision_Is409_BeforeTheFlagAndThePass` |
| The caller's cancellation counts after the flag write | `ACallerWhoGoesAwayAtTheFlagWrite_LeavesNoFlagWithoutItsDecision` (strengthened: it passed at first) |
| A changed row version is not read again | `ARecordWrittenMeanwhile_IsDecidedAgainOnce_AndThenIs409` |
| Read is enough | `AMemberWithoutTheRights_IsRefused_AndTheTeamIsNotAsked` |
| A membership that is not told is a missing one (access; reader) | `AQuestionThatIsNotAnswered_IsUnavailable_AndNeverAMissingRight` |
| The filter lets a refusal through | `ACallerWhoMayNot_IsRefused_BeforeTheBodyIsRead` |
| An unreadable policy is named | `OnlyPoliciesTheCallerMayRead_AreNamed` |
| A reason of 501 characters | `AMalformedBody_Is400_AndNothingIsWritten` |
| The hash leaves the reason out | `DontMonitor_TheSameRequestIdWithOtherContent_IsToldApart` |
| The record does not say that the flag had the value | `DontMonitor_AFlagThatHadTheValue_IsNotSaidToBeThisPersonsChange` |
| A budget without a matter or project is filed | `DontMonitor_ABudgetOrRevisionWithoutACoreOfItsOwn_IsRefused(sprk_budget)` |
| A revision's own matter may differ from its budget's | the same test, `sprk_budgetrevision` |
| The stamps of a revision are computed for its budget | `DontMonitor_ABudgetWithAMatterAndAProject_IsFiledUnderBoth_WithoutOneCore` |
| No stamp source for the budget | the two 046 theories of `CoreAncestorStampReconciliationJobTests`, `OntologyStampedChildRestampTests` |
| No lineage row for the two lookups | `TheDecisionRecordRow_HoldsTheSubjectLookups_AndTheTypedCores_ButNoServiceRequest` |

### Guard lists

Entries for the new surface, each with its reason; no rule was widened and no baseline grew. The guards failed until the entries were there.

| Guard | Entry |
|---|---|
| `RouteAuthorizationGuardTests` | The endpoint file (181), `AddDontMonitorAuthorizationFilter`, `DontMonitorAccess` |
| `SignalGuardTermsGuardTests` (`NamesTheFlag`) | The files that name the column |
| `DecisionRecordContextImmutabilityTests` | `WriteDontMonitorDecisionAsync`, with two must-fire controls |
| `DecisionRecordUpdateGuardTests` | The flag write: its table comes from `FlagTables`, which has no Decision Record (pinned) |
| `ExternalDocumentNarrowingGuardTests` | The flag write: one constant column. It cannot ask `RefuseAppOnlyWrite`, which refuses the flag (043) |
| `RecordFamilyEdgesGuardTests` | The two edges, in the content pin and not in the baseline. The pin asks for a "UAC-r2 review:" line in the pull request |

### Test runs (2027-01-01)

- `Sprk.Bff.Api.Tests` by filter (Monitoring, Signals, Decision Records, regarding, lineage, core ancestors, ownership, onboarding, filing):
  22461 passed, 7 skipped (live), 0 failed.
- ArchTests, 113 affected classes: 2471 passed, 4 failed for missing list entries; after the entries, the six classes concerned: 225 passed.
- The client's adapter tests: 115 passed. Neither complete suite was run.

### Open

- Live steps, the export comparison, the measurement of one record, the publish size against a fresh master build and the reviews are the main
  session's.
