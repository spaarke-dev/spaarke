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

Section G creates it when no row, active or not, names the table or uses the code. More than one such row, an inactive one or one with other values stops the run before any write; a row is never repaired. Provisioning seeds the same row (`DataverseWebApiRecordTypeSeeder`). The code is unique among the seed's codes and the invoice line's `INVL`, which only its own script creates.

An existing environment that gets the columns by solution import gets the row from the same script with `-RecordTypeRowOnly -DataverseUrl <url> -Apply`, after the import and before the BFF build.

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
| (none) | 200 | Done, or done before. `changed` says whether this call changed the flag; null when that cannot be told. `baselined` and `pastDue` have a number only when this call cleared the flag itself |
| `MONITORING_RECORD_NOT_FOUND` | 404 | No such record, no Read, a table without the flag: one answer |
| `MONITORING_RECORD_WRITE_REQUIRED`, `MONITORING_ADMIN_REQUIRED` | 403 | Read but no Write; no member |
| `MONITORING_INVALID_REQUEST` | 400 | The body |
| `MONITORING_BASELINE_BUSY` | 409 | The pass could not get or keep the lease |
| `MONITORING_BASELINE_FAILED` | 503 | Any other answer of the pass but Completed, a fault, the 90 seconds |
| `MONITORING_CONFIRMATION_REQUIRED` | 409 | With `confirm` (`willRaise`, `refused`, `passedOver`, `passedOverOthers`) and `pastDue` |
| `MONITORING_REQUEST_ID_USED` | 409 | The `requestId` is recorded with another value, reason or person |
| `MONITORING_RECORD_CHANGED` | 409 | The row version changed twice, or it changed once and the second attempt ended with any other answer than 200, `MONITORING_DECISION_NOT_RECORDED` and `MONITORING_UNAVAILABLE` |
| `MONITORING_DECISION_REFUSED` | 409 | No Decision Record can be filed about the record; asked before the pass and the flag. The detail says "File the record first" only when the record itself is filed under nothing, and "The record this one belongs to is not filed yet." when it is that one |
| `MONITORING_UNAVAILABLE` | 503 | A question or the flag write was not answered |
| `MONITORING_DECISION_NOT_RECORDED` | 503 | The flag was changed, its record was not written; a repeat writes a record of the value the flag has (Limits) |

The last five are not in the task file. They keep ends apart that need different actions of the caller.

### Who can read the reason

The reason is in `sprk_reason` of the Decision Record and nowhere else: not in the facts, not in a log.

- **Budget and budget revision:** the same people as for a Decision Record about its matter or project, because the same team owns it. Tests:
  - when it is written: `DontMonitor_TheOwnerOfABudgetOrRevisionsRecord_IsThatOfItsMatter`, `DontMonitor_AMatterAndAProjectOfWhichOneIsSecure_AreOwnedAsSecure`;
  - when its owner is asked again: `ARecordAboutABudgetRevision_IsAskedAsItsWriterAsked`;
  - after the matter moves to another business unit: `RecordsAboutABudgetAndItsRevision_FollowTheirMatter`;
  - after the budget moves to another matter: `ABudgetMovedToASecureMatter_TakesTheRecordAboutItsRevision_InOnePass`,
    `ABudgetMovedOutOfASecureMatter_LeavesTheRecordAboutItsRevisionSecure`, `ARevisionThatDoesNotMove_LeavesItsRecordAsItIs_AndTheNextPassMovesBoth`;
  - after an un-secure: `AnUnsecure_ReleasesTheRecordsAboutABudgetAndItsRevision`;
  - when an external person owned it: `Reown_ARecordAboutABudgetRevision_IsAnsweredLikeOneAboutItsMatter`.
- **Invoice:** also everyone who may open its review. The external outcome of the invoice does not change:
  `AMonitoringDecisionAboutTheInvoice_ChangesNothingInTheAnswer`.

A screen that offers this shows who can read the reason next to the field, before typing. The guide and the route's description say so.

### What a request id does

- Once its Decision Record is written, a request id writes nothing again: the same value, reason and person is 200, anything else 409. It is
  looked for first, and once more directly before the flag write.
- Every new request id writes a Decision Record, also when the flag has the value already. That record has `flagChanged: false`, the outcome
  Unchanged and the text "the flag already had this value when this request ran". A clear that finds the flag off runs no pass; its record has
  `baselineRan: false` and no numbers.
- A clear whose record changed during the pass is decided once more, with a new pass, before the flag is written.
- When the write of the flag meets another row version, the request is decided once more. The counts of its last completed pass stay, so its
  record never has `baselineRan: false`. When the flag then has the value, nobody can tell who set it: the record has `flagChanged: "unknown"`,
  the outcome Unknown and the text "the flag has this value; whether this request or somebody else set it is not known", and the answer has
  `changed: null`. `baselined` is null in that answer; the Decision Record has the count. Otherwise `flagChanged` and `changed` are booleans.
- A flag write that met another row version can have landed. From then on the request goes on without the caller's cancellation, under limits of its
  own; the Decision Record is written as after a change (two tries, 30 seconds); and every end without a Decision Record is logged once, with
  50388, or with 50389 when the Decision Record could not be written. No answer says then that nothing was changed: a refusal, a pass that did
  not complete and a confirmation that is needed are `MONITORING_RECORD_CHANGED`, and the next call gives their own answer.
- A request id whose record was never written counts as unused: repeating it is decided anew and leaves a record. So a screen keeps a request
  id only for one open form and its retries.
- After the flag write the Decision Record is tried twice under one derived record id, within the 30 seconds of the flag write. Then it is
  `MONITORING_DECISION_NOT_RECORDED`, whatever the fault, with the error event 50389 (table, record id, request id, value, fault).
- A flag write that is not answered is `MONITORING_UNAVAILABLE`, with the error event 50388, the same properties and how the request ended.

### The number of baselined conditions

`baselined` in the answer and `standAsBaselinedWhenCleared` in the facts are `SignalBaselineResult.StandsBaselined`: the hits that are not live
and stand as baselined when the flag was cleared. Those of an earlier clear or a batch count too, so it is never what this clear baselined. A
hit with evidence dated in the future can be in this number and in `willRaise`. `confirm` compares `willRaise`, `refused` and the passed-over
policies only.

### Records filed under nothing

| Table | Filed under nothing |
|---|---|
| Communication | Refused |
| To Do, event, service request | Refused when a person owns it; taken when a team does |
| Budget, budget revision | Refused without a matter or project; for a revision whose budget names neither, the text is the one about the record it belongs to |
| Matter, project, work assignment, invoice | No such rule |

What a record is filed under is the ownership resolver's answer for its row (`RecordOwnershipContext.OrderedParentsOf`), read as the
application. Refused is `MONITORING_DECISION_REFUSED`, a fault `MONITORING_UNAVAILABLE`; both before the pass and the flag, for set and clear. A
flagged record that has lost its filing can be cleared after it is filed again.

A service request that a person owns is filed when at least one of its own links names a record that is no communication, To Do, event or other
service request.

**The record that gave the owner.** An ordinary owner comes from the business unit of one record (`RecordOwnerResolution.OrdinaryParent`). That
record is judged by the same function, `DecisionRecordWriter.RequireFiledAsync`, after the owner question:

| The record that gave the owner | Answer |
|---|---|
| Matter, project, work assignment, invoice, IP family, budget, budget revision | Taken |
| Communication filed under nothing | Refused, whoever owns it |
| IP right that names no family (`sprk_familyid`) | Refused, whoever owns it. Its parent right or its matter does not file it |
| Any other child row, or a service request, filed under nothing | Refused when a person owns it |
| None, or another table | Refused |

A Secure owner is taken after the check of the subject. The record that gave the owner is always judged, also when a team owns the subject. The
subject is that record when it comes first; under a service request the request comes first. So a To Do, event or communication under a
person's unfiled service request can be decided once the request is filed or a team owns it.

The text is "File the record first" only when the subject itself is refused. For another record, and for none, it is "The record this one
belongs to is not filed yet.", without a name or an owner.

### The owner of an existing record about a budget revision

`ExistingRowReads.StampsOfAsync` takes the stamps of the revision's budget and then the matter that the revision names itself. It reads them
with the writer's helper, `BudgetRevisionFiling.ReadAsync`; the refusals stay in the writer.

| The revision | The question |
|---|---|
| Its own matter differs from its budget's | The own matter is one more parent; one that is secure decides |
| Names no budget, or its budget has no matter and no project | Decided over the stored core, the revision, its own matter and the other links of the record |
| Cannot be read, does not exist, or the derivation of its budget failed | Undetermined: the owner stays, and the pass reports it |

### Criterion 5 of the task

`MonitoringFlagWriteRefusalTests` proves that the generic writers refuse the flag; the tests of this route do not repeat it.

### Deviations

1. The reason is not repeated in the facts. The task file lists it among them; the other entries keep it in `sprk_reason` only, and the content hash covers it.
2. `sprk_budgetrevision` is in `OwnershipParents.Tables`, last, so that the new edge needs no baseline entry. `RecordOwnershipResolver.IsReparentableChild` is then true for it; generic writes to that table are refused anyway. The client's `OWNERSHIP_CHILD_TABLES` follows (one line, pinned). `$OwnershipChildren` in `scripts/Deploy-SecureChildNewCommands.ps1` was behind that list before and is unchanged.
3. `MonitoringAdministrators.IsMemberAsync` answers null when a read failed (043: false). Only true admits.
4. The passes of both attempts of one request share the 90 seconds.
5. `RecordProcedureDecisionJob` classifies the new refusal reason (a guard asks it of every reason).

### Limits

- A Decision Record about a budget revision filed under a matter and a project has no core pair. Its owner follows its stored links and the revision; a later move of the budget reaches it through the revision.
  Tests: `ARecordUnderAMatterAndAProject_IsAskedOverItsLinksAndTheRevision`, `ABudgetMovedToASecureMatter_TakesTheRecordAboutItsRevision_InOnePass`,
  `ABudgetMovedOutOfASecureMatter_LeavesTheRecordAboutItsRevisionSecure`, `ARevisionThatDoesNotMove_LeavesItsRecordAsItIs_AndTheNextPassMovesBoth`,
  `ABudgetThatMoved_LeavesItsRevisionsRecordSecure_WhenEitherMatterIs`.
- `monitoring.flag.*` is not shown in the Decided tab.
- A record whose pass needs more than 90 seconds in one go does not complete by itself: the pass has no cursor, and a repeat starts at the first policy and skips only what is written. Measure one record on DEV before the live step.
- A record that gets no owner for a Decision Record is refused before the flag.
- **The repeat records the value, not the change.** After `MONITORING_DECISION_NOT_RECORDED`, and after a flag write that landed without an answer (`MONITORING_UNAVAILABLE`, or `MONITORING_RECORD_CHANGED` after another row version), the same request finds the flag with the value and writes a Decision Record that the flag had it already. The change itself has no Decision Record; the error event 50389 or 50388 has its request id.
- A communication that is connected to a record only through its thread counts as filed under nothing here.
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
| The key is not looked up again before the flag write | `ARecordOfTheSameRequestId_WrittenMeanwhile_IsFoundBeforeTheFlagWrite` |
| The Decision Record is tried once | `ADecisionWhoseFirstTryTimesOut_IsTriedOnceMore_AndIs200_WithOneRecord` |
| A try waits for a Dataverse that does not answer | `ACreateThatNeverAnswers_IsGivenUp_AndBothTriesEndWithinTheWriteLimit` |
| Only the writer's refusal counts as a failed try | the same test |
| A record that was not written is answered as done | `AnyFaultAfterTheFlagWrite_IsNotRecorded_AndNeverUnavailable`, `ARequestWhoseDecisionWasNeverWritten_IsDecidedAnew_AfterAnotherOne` |
| The error line has no code of its own | `ADecisionThatCannotBeWritten_Is503_AndARepeatRecordsTheValueThatTheFlagHas` |
| A failed flag write is not logged when the caller has gone | `AFlagWriteThatIsNotAnswered_IsUnavailable_AndLoggedOnce_AlsoWhenTheCallerHasGone` |
| A flag that has the value writes no record | `AFlagThatHasTheValue_IsNotWritten_AndEachRequestIdHasItsOwnDecision` |
| `flagChanged` is always true; `baselineRan` is true without a pass | `DontMonitor_AFlagThatHadTheValue_IsNotSaidToBeThisPersonsChange` |
| A flag that another person cleared during the pass loses the numbers | `AFlagThatSomebodyElseClearedDuringThePass_IsNotSaidToBeThisPersonsChange` |
| A live subject's older baseline counts as standing | `BaselineRecord_ABudgetRevisionBesideALiveOne_LeavesAnOlderBaselinedSignalUncounted` |
| Standing is what this call wrote | `BaselineRecord_RunTwiceAroundAConfirmation_ReportsTheSameNumberStanding` |
| The answer, or the record, holds what this call wrote | `WhatThePassCouldNotTake_Is409_AndExactlyItsConfirmClears` |
| An unfiled To Do, event or service request of a person is taken; an unfiled communication of a team is taken | `ARecordFiledUnderNothing_Is409_BeforeTheFlagAndThePass` |
| An unfiled record of a team is refused | `ARecordThatIsFiled_OrIsATeamsAndNoCommunication_IsTaken` |
| The record that gave the owner is not judged | `ARecordWhoseChainEndsUnderNothing_Is409_BeforeTheFlagAndThePass_AndUnderAMatterItIsTaken`, `AToDoWhoseFirstLinkIsAnUnfiledEvent_IsRefused_AlsoWhenItNamesABudget` |
| An ordinary owner that names no record is taken; a table on neither side is taken | `DontMonitor_AnOrdinaryOwnerFromNoKnownRecord_IsRefused` |
| The resolver does not report the record | `ARecordThatIsFiled_OrIsATeamsAndNoCommunication_IsTaken`, `ARecordThatATeamOwns_OrThatGetsItsOwnerFromOne_IsTaken` |
| The last parent of the question is reported instead of the one that gave the owner | `AToDoWhoseFirstLinkIsAnUnfiledEvent_IsRefused_AlsoWhenItNamesABudget` |
| A Decision Record does not follow its budget revision in the pass | `ABudgetMovedToASecureMatter_TakesTheRecordAboutItsRevision_InOnePass`, `ARevisionThatDoesNotMove_LeavesItsRecordAsItIs_AndTheNextPassMovesBoth` |
| The stored matter of the record does not count | `ABudgetMovedOutOfASecureMatter_LeavesTheRecordAboutItsRevisionSecure` |
| A Secure owner is judged too | `DontMonitor_ASecureOwner_IsTaken_AndNamesNoRecord` |
| A communication files a service request | `ARecordWhoseChainEndsUnderNothing_Is409_BeforeTheFlagAndThePass_AndUnderAMatterItIsTaken` |
| A filing that cannot be read is no filing | `AFilingThatCannotBeRead_Is503_AndNothingIsWritten` |
| The firm's outcome takes the reason of any record with the line's link | `AMonitoringDecisionAboutTheInvoice_ChangesNothingInTheAnswer` (the two with a line link) |
| The review page has no words for the two codes, and counts them as decisions | `decisionModel.test.ts`, the three tests of Don't Monitor |
| The owner is not asked before the flag | `ARecordWithoutAnOwnerForItsDecision_Is409_BeforeTheFlagAndThePass` |
| The caller's cancellation counts after the flag write | `ACallerWhoGoesAwayAtTheFlagWrite_LeavesNoFlagWithoutItsDecision` (strengthened: it passed at first) |
| A record that changed during the pass is not evaluated again | `ARecordWrittenDuringThePass_IsEvaluatedAgainOnce_BeforeTheFlagIsCleared` |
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
| The second attempt starts without the counts of the first one's pass | `AConflictWithTheOwnWriteThatHadLanded_IsNotSaidToBeAnybodysChange` (clear), `AFlagThatSomebodyElseClearedBeforeAWriteThatConflicts_KeepsTheNumbersOfTheLastPass` |
| The counts of the first pass stay when a second one ran | the same, `inTheSecondPass` |
| The second attempt does not know that the flag write conflicted | the two tests above and `ARecordOfTheSameRequestId_FoundAfterAConflict_IsNotSaidToBeUnchanged` |
| The answer says `changed: false` after a conflict | the same three |
| The error line of an unanswered flag write has no event id; it has no request id | `AFlagWriteThatIsNotAnswered_IsUnavailable_AndLoggedOnce_AlsoWhenTheCallerHasGone` |
| A record filed under nothing gets the neutral text | `ARecordFiledUnderNothing_Is409_BeforeTheFlagAndThePass` |
| Every refusal says to file the record first | `ARecordWithoutAnOwnerForItsDecision_Is409_BeforeTheFlagAndThePass` |
| A budget that names nothing does not count as filed under nothing; a revision with a matter of its own does | `DontMonitor_ABudgetOrRevisionWithoutACoreOfItsOwn_IsRefused` |
| No stamps of a revision's budget in the resolver | `ARecordAboutABudgetRevision_IsAskedAsItsWriterAsked`, `RecordsAboutABudgetAndItsRevision_FollowTheirMatter`, `AnUnsecure_ReleasesTheRecordsAboutABudgetAndItsRevision`, `Reown_ARecordAboutABudgetRevision_IsAnsweredLikeOneAboutItsMatter` |
| A revision's own matter is left out | `ARevisionsOwnMatter_IsOneMoreParent`, `ARevisionWithoutACoreNow_IsDecidedOverWhatIsKnown` |
| A revision without a budget is undetermined | `ARevisionWithoutACoreNow_IsDecidedOverWhatIsKnown` |
| A fault, a revision not found, or a failed derivation of its budget is no budget | `ARevisionThatCannotBeJudged_IsUndetermined` |
| `MONITORING_RECORD_CHANGED` says that nothing was changed | `ARecordWrittenMeanwhile_IsDecidedAgainOnce_AndThenIs409` |
| The IP family is not taken | `ARecordUnderAnIpFamily_IsTaken_AndASecureFamilyGivesTheSecureOwner`, `DontMonitor_AnOwnerFromATableOfTheClosedList_IsTaken_WithoutAReadOfIt` |
| Any ownership lookup files an IP right; an IP right of a team needs no family | `ARecordUnderAnIpRightWithoutAFamily_Is409_BeforeTheFlagAndThePass` |
| The record that gave the owner is not judged when a team owns the subject | `ATeamsRecord_UnderAPersonsServiceRequest_IsTakenOnceTheRequestIsFiled` |
| Every unfiled record gets "File the record first" | `ARecordWhoseChainEndsUnderNothing_Is409_BeforeTheFlagAndThePass_AndUnderAMatterItIsTaken`, `DontMonitor_AnOrdinaryOwnerFromNoKnownRecord_IsRefused`, `ATeamsRecord_UnderAPersonsServiceRequest_IsTakenOnceTheRequestIsFiled` |
| No unfiled record gets it | `ARecordFiledUnderNothing_Is409_BeforeTheFlagAndThePass` |
| A revision whose budget names nothing gets it | `DontMonitor_ABudgetOrRevisionWithoutACoreOfItsOwn_IsRefused` |
| After a conflict the Decision Record is tried once, and its fault is unavailable | `AfterAConflict_TheDecisionIsWritten_AlsoWhenTheCallerHasGone_OrItsFirstTryFails`, `AfterAConflict_ADecisionThatCannotBeWritten_IsLoggedOnce_AndNotSaidToBeUnchanged` |
| The second attempt runs under the caller's cancellation | `AfterAConflict_TheDecisionIsWritten_AlsoWhenTheCallerHasGone_OrItsFirstTryFails` |
| An end after a conflict is not logged; it keeps an answer that says nothing was changed; a cancellation in it is thrown | `AfterAConflict_AnyOtherEnd_IsLoggedOnce_AndNoAnswerSaysThatNothingWasChanged` |
| 50388 is logged beside 50389 | `AfterAConflict_ADecisionThatCannotBeWritten_IsLoggedOnce_AndNotSaidToBeUnchanged` |
| No lineage row for the two lookups | `TheDecisionRecordRow_HoldsTheSubjectLookups_AndTheTypedCores_ButNoServiceRequest` |

### Guard lists

Entries for the new surface, each with its reason; no guard's rule changed and no baseline grew. The guards failed until the entries were there.

| Guard | Entry |
|---|---|
| `RouteAuthorizationGuardTests` | The endpoint file (181), `AddDontMonitorAuthorizationFilter`, `DontMonitorAccess` |
| `SignalGuardTermsGuardTests` (`NamesTheFlag`) | The files that name the column |
| `DecisionRecordContextImmutabilityTests` | `WriteDontMonitorDecisionAsync`, with two must-fire controls |
| `DecisionRecordUpdateGuardTests` | The flag write: its table comes from `FlagTables`, which has no Decision Record (pinned) |
| `ExternalDocumentNarrowingGuardTests` | The flag write: one constant column. It cannot ask `RefuseAppOnlyWrite`, which refuses the flag (043) |
| `EventReaderInventoryGuardTests` | `DecisionRecordWriter.cs`, one line: the table of one record, read by its id |
| `IpStageChangeAppWriteGuardTests` (`ReviewedKeyWriters`), `IpKeyChangePersonGuardTests` (`Reviewed`) | `DecisionRecordWriter` reads `sprk_familyid` of an IP right and does not write it |
| `RecordFamilyEdgesGuardTests` | The two edges, in the content pin and not in the baseline. The pin asks for a "UAC-r2 review:" line in the pull request |

### Test runs (2027-01-01)

- `Sprk.Bff.Api.Tests` by filter (Monitoring, Signals, Decision Records, regarding, lineage, core ancestors, ownership, onboarding, filing):
  22461 passed, 7 skipped (live), 0 failed.
- ArchTests, 113 affected classes: 2471 passed, 4 failed for missing list entries; after the entries, the six classes concerned: 225 passed.
- The client's adapter tests: 115 passed. Neither complete suite was run.
- After the first review: Monitoring, Signals, Decision Records, firm findings and invoice review: 8723 passed, 7 skipped (live), 0 failed.
  The client of the invoice review: 788 passed. ArchTests, 31 affected classes: 629 passed, 1 failed (the number of the new error event was
  taken); with another number, that class and four others: 83 passed.
- After the second review: `DontMonitor` and `DecisionRecordWriter`: 945 passed, 0 failed. No ArchTests were run.
- With the record that gave the owner and the stamps of a revision: Ownership, SecureChild, ExternalTeamShare, DecisionRecord, DontMonitor,
  Signals and CoreAncestor: 13271 passed, 6 skipped, 0 failed. ArchTests, the classes that read the two files and
  `EventReaderInventoryGuardTests`: 1331 passed, 0 failed.
- After the second answer about the record that gave the owner: `DontMonitor`, `DecisionRecordWriter` and
  Ownership: 5487 passed, 0 failed. ArchTests, the 84 classes that name the changed files, the IP tables or the flag: 1326 passed, 2 failed for
  missing list entries; after the entries, the two classes concerned: 21 passed.

### Open

- Live steps, the export comparison, the measurement of one record, the publish size against a fresh master build and the reviews are the main
  session's.

## Live on spaarkedev1

- 2027-01-01: the two lookups and the record type row of `sprk_budgetrevision` are there, confirmed by the owner. `Setup-OnboardingBatchSchema.ps1 -VerifyOnly` with all sections exits 0; a fresh export equals `Entity.xml` and the two relationships, except `IntroducedVersion`, which is the version of the exported solution.
- 2027-01-01 17:01:56Z: the role line (`security-roles.md` of the ontology project, section 21).
- 2027-01-01 21:24Z: the worklist configuration row, `-Verify -RequireRow` in sync.
- PR #5173 merged as 4b8b0e898e. Open: the live check, the measured time of one record's pass, the Monitoring administrators team with its setting; each with the owner's go.
