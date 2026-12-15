# Task 037b slice b3b: the family wizard run's Decision Record (2026-12-15)

Rigor FULL. Branch `ip-r1/task-037b3b` (worktree `C:\wt\ip037`), cut from `work/spaarke-ip-module-r1` at `737ca2a7c8` (b3a merged). Slice b3b only. Not in this slice:
- the creating Actions and the `rules.evaluate` trigger (b4);
- the stalled-run sweep (DEF-26 #4278 item 2).

Nothing was deployed and nothing was written to Dataverse. No Dataverse column was added.

## Design

| Step | Where | What |
|---|---|---|
| Key | `IpFamilyWizardDecisionKey` (037a change) | `Of(runId, finalStatus)` = `ip-family-wizard-dr-{runId}-{completed\|failed}`; `IdOf(runId, finalStatus)` its SHA-256 GUID; the record id is `DecisionRecordIdOf` of it, as before. Any status but Completed or Failed throws. Records are append-only: a run written Failed and later re-driven to Completed holds two records. |
| Request | `IpFamilyWizardDecisionRecordRequest` (037a change) | Gains `FinalStatus` (`IpWizardRunStatus`, required, Completed or Failed only), `CompletedByUserId?` and `LinkDropCount`. `ConfirmedByUserId` stays the decider: the run's requester A. The request and the key class are now `internal` (they carry the run's internal status type; the writer entry was already internal; no other assembly used them). |
| Validation | `ValidateIpFamilyWizard` | Adds: a final status other than Completed/Failed (Unknown, Started, Completing, an undefined value) is refused; a Failed run with a completer is refused; an empty completer, or a completer equal to the decider, is refused; a negative drop count is refused. All ReviewInvalid, before any read. K7 ruling (pass 1): a Completed request with no created and no refused member is accepted when its drop count is above 0; with no drops, or Failed, it is refused. Kept: the empty-decider refusal (the "no person decider" pin), the allow-list refusal of any other code, the taken-id rules. |
| Hash | `IpFamilyWizardDecisionHash` | Adds the final status and the completer. The lists and the drop count stay outside it (the first record stands). |
| Where the completer is recorded | `IpFamilyWizardReview` facts (`sprk_factsnapshot.facts`) | `completedTheRunBy` (`DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact`): the systemuserid of the person who completed the run, or `null` (the starter completed it, or Failed). Also `finalStatus` (`completed`/`failed`) and `linkDrops` (a count). No column: `sprk_confirmedby` and `sprk_createdbyperson` stay the decider A; the completer is in no column. No new schema. |
| Job, Completed path | `IpWizardRunCompletionJobHandler.CompleteAsync` | After the Completed progress write, re-reads the run (`FindAsync`, app-only) and calls `RecordDecisionAsync` with that row. A record fault fails the delivery retryably; the redelivery finds the run Completed and makes the record-only pass. |
| Job, record-only pass (Q1 ruling (a)) | `CompleteAsync`, Completed branch | A delivery that reads a Completed run calls `RecordDecisionAsync` with the row it read and returns. No link write and no run-row write. The run-key, hash and requester refusals are applied by `RecordDecisionAsync` (moved ahead of the job's own hash check, so the record-only pass has one set of checks; the outcome for a mismatched Completed row is the same code as before, `run_not_bindable`). A second pass finds AlreadyRecorded and writes nothing. |
| Job, Failed path (Q2; pass 2 F4) | `FailAsync` -> `RecordFailedAsync` | In the existing best-effort final-delivery block, after Failed is written: `RecordDecisionAsync` with the row `UpdateProgressAsync` answers as written (pass 2 F4: no second read, so a re-drive to Completing in between cannot cost the Failed record). Written under `CancellationToken.None` (pass 1 F2). Any refusal or fault logs `ip_wizard_decision.failed_record_not_written` (`FailedRecordNotWrittenCode`) with the run reference only. Not retried. |
| Job, final outcome (pass-1 ruling 3; pass 1 F5; pass 2 K8) | `ProcessAsync`, `FailAsync`, `CompletedRecordExistsAsync` -> `DecisionRecordWriter.IpFamilyWizardRecordExistsAsync` | `FailAsync` answers whether it found the run Completed. If so, the job asks the writer whether the Completed record exists: the row at its derived id (`IdOf(run, Completed)`), created by the writer identity (`WriterCreatedRecord` filter), with a wizard action code (the writer's existing `WizardRecordHoldsIdAsync`). It exists (a duplicate delivery of a recorded run faulted): the outcome is `ip_wizard_job.fault`, nothing is missing. It does not (a person's row, or a writer row with another code, at that id included), or the read faults: only the record failed, the outcome is `ip_wizard_decision.record_not_written` (`RecordNotWrittenCode`), logged with the run reference and job id. A run not Completed stays `ip_wizard_job.links_failed`. |
| Commit, Failed path (pass-1 ruling 2) | `IpFamilyWizardService.CommitAsync` -> `RecordFailedAsync` | When this commit's `UpdateProgressAsync` wrote the run Failed (a member create faulted; a completion never writes Failed), the commit writes the Failed record, best effort, through the same recorder. The row is the one `IpWizardRunWriter.UpdateProgressAsync` answers (pass 1 F3): the writer's own read of the row with exactly the columns it wrote, version `null`; the commit builds and edits nothing (its requester, A, is the stored one and is the decider). No `FindAsync`, so the binding pin is unchanged. The record is written under `CancellationToken.None` (pass 1 F2). A Failed progress names no completer, and `CompletedBy` is null on a Failed row. `SyncChildAsync` follows Written and AlreadyRecorded. Any refusal or fault logs `ip_wizard_decision.failed_record_not_written` with the run reference only and never reaches the answer. A Failed progress not written by this call (a lost race, a progress fault, an unchanged Failed row) writes no record. A later Failed commit of the same run finds AlreadyRecorded, because the lists are outside the hash. |
| The one writer caller | `IpWizardDecisionRecorder.RecordAsync(Guid runId, IpWizardRunRow? run, DecisionRecordWriter, SecureChildShareSynchronizer, ILogger, CancellationToken)` (pass-1 ruling 2: the job's former `RecordDecisionAsync` body, moved unchanged to a static helper; the job's `RecordDecisionAsync` now resolves the writer and synchronizer and calls it) | Refusals, before any write: no row (`run_not_found`); run key or inputs hash mismatch (`run_not_bindable`); not Completed/Failed (`ip_wizard_decision.run_not_final`); no systemuser requester (`ip_wizard_link.no_requester`); unreadable member list (`inputs_unreadable`). Builds the request from the row: created = member entries with a right id and no `dropped` mark (pass 1 F4); refused = the entries with no right id (index, member key, code; a code off `IpFamilyWizardStorableRefusalCodes`, or none, is stored as `ip_check_failed`); `LinkDropCount` = the sum of the entries' `linkDrops`; decider = `IpWizardLinkWriter.RequesterOf(run)`; completer = `run.CompletedBy` (the computed Completed-only view; never `StoredCompleter`). A writer ReviewInvalid refusal is permanent (`ip_wizard_decision.record_refused`, Poisoned); any other writer refusal or fault throws (retried). Then `ShareAsync`. |
| Share | `IpWizardDecisionRecorder.ShareAsync` | `SecureChildShareSynchronizer.SyncChildAsync("sprk_decisionrecord", recordId, CancellationToken.None)` after Written and after AlreadyRecorded. Never throws: Failed/Incomplete or a fault is logged (`ip_wizard_decision.share_incomplete`, run reference, status or exception type) and left to the reconcile. |
| Coded drops as counts | `CompleteAsync` | Each coded drop (member level: `listed_right_missing`, `run_key_right_mismatch`, `unlisted_not_adoptable`; link level: every `IpWizardLinkDrop`, by its member right) is counted on its member's entry in `sprk_members` as `linkDrops` (only when above 0), written by the Completed progress the job already makes. A member dropped with its listed right (`listed_right_missing`, `run_key_right_mismatch`, and since pass 2 a listed right the link writer drops as `ip_wizard_link.not_a_run_member`) is also marked `dropped: true` (`MemberDroppedProperty`, pass 1 F4): it keeps its right id on the row, the record leaves it out of the created rights, and it is in the drop count only. The record re-derives the total from the row, so the record-only pass gives the same count. No id. `docs/data-model/sprk_ipwizardrun.md` lists the property. |
| Logs | job, recorder, commit | Run reference, job id, record id, codes and counts only (ADR-015). Every `failed_record_not_written` line carries only the run reference and the code. The recorder's lines are prefixed `[IP-WIZARD-DECISION]`. |

DI: no new registration.
- The job resolves `DecisionRecordWriter` (singleton, SignalsModule) and `SecureChildShareSynchronizer` (scoped, ExternalAccessModule, unconditional) from its scope when a job runs, as it does its other writers.
- The commit service (scoped) takes both through its constructor: two new constructor parameters, both already registered unconditionally.

## uac-r2 rulings

- **037a accepted (1)** written only when final, lists re-derived from the row: `RecordDecisionAsync` refuses a non-final row and builds every list from the row's members.
- **(2)** only server-recorded runs bound to family and caller reach the writer; the job method is the one allowed caller (pin below).
- **(3)** `SyncChildAsync` after Written and AlreadyRecorded.
- **(4)** no person decider refused: job (`no_requester`, before the writer) and writer (empty decider, the 037a pin).
- **(5)** stored codes from the allow-list only, `ip_check_failed` otherwise; no walled or hidden code; no other row's id (the refused member has no id field; pinned by the 037a writer test).
- **Run-binding item 5** decider stays A; the completer separately, "completed the run", from the Completed row only.
- **Q1 ruling (a), 2026-12-15.** Completed means only the record may be written. Conditions, each tested: no link write, no run-row write, `SyncChildAsync` allowed; the run re-read app-only with the run-key, hash and requester refusals; the completer only from a Completed row's `CompletedBy`; a second pass is AlreadyRecorded and writes nothing.
- **Pass-1 pre-review ruling 1, 2026-12-15.** The code mapping stays in the job (now the shared recorder). The writer keeps its strict 037a refusal. No change.
- **Pass-1 pre-review ruling 2, 2026-12-15.** K3 was not accepted. A run the commit writes Failed gets its Failed record from the commit, best effort, through one shared recorder (see Design). The recorder has exactly two callers, pinned.
- **Pass-1 pre-review ruling 3, 2026-12-15.** The new code `ip_wizard_decision.record_not_written` is the final outcome of a Completed run whose record write failed on every delivery. `links_failed` is kept for link failures only.
- **Q2, a known limit.** The Failed record is best effort after the Failed status. A fault logs `ip_wizard_decision.failed_record_not_written` with the run reference only; nothing retries it; the stalled-run sweep (DEF-26 #4278 item 2) covers it later through the same writer and refusals.

## Pins

- **`IpFamilyWizardDecisionCallSiteGuardTests` (changed, uac-r2 sign-off; pass-1 pre-review ruling 2).**
  - `AllowedCallers` (of the writer entry) = { `IpWizardDecisionRecorder::RecordAsync(Guid, IpWizardRunRow, DecisionRecordWriter, SecureChildShareSynchronizer, ILogger, CancellationToken)` }.
  - New `AllowedRecorderCallers` = exactly { `IpWizardRunCompletionJobHandler::RecordDecisionAsync(Guid, IpWizardRunRow, CancellationToken)`, `IpFamilyWizardService::RecordFailedAsync(Guid, IpWizardRunRow)` } (pass 1 F2 dropped the token parameter: same caller), citing "uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15".
  - New fact `OnlyTheTwoAllowedCallersReferenceTheRecorder` checks: the recorder is declared once; only the two callers reference it; each of them does; the set has two entries.
  - New must-fire control `AThirdRecorderCaller_FailsTheRealPin`. It takes the real assembly plus the fixture `ThirdRecorderCaller` under the real two-caller set. The fixture fires; the job and commit callers do not; and no "never references it" appears.
  - `ASecondCallerBesideTheJob_FailsTheRealPin` is renamed `ASecondCallerBesideTheRecorder_FailsTheRealPin` (same control, against the recorder). The existing controls are kept.
- **`IpWizardRunBindingGuardTests` (unchanged, rechecked for ruling 2 and pass 2).** The commit path reads no run: it reuses the row `StartAsync` returned, with its written progress, so `FindAsync`'s callers are unchanged. Since pass 1 F3 there is no `with` copy in the commit: the row comes from `UpdateProgressAsync`, whose `with` over its own read lives in the writer (the pin's own type), and the `StoredCompleter` pin passes. Since pass 2 F4 the job's `FailAsync` no longer re-reads the run after its Failed write (it still reads it once, before, so it stays a referencing caller of `FindAsync`). `StoredCompleter` is read nowhere new.
- **`IpWizardRunJobWriterGuardTests` (unchanged).** The link writer's one caller is still `CompleteAsync`; the job still references only `RetrieveMultipleAsync` of `IGenericEntityService` (the record goes through `DecisionRecordWriter`, the share through the synchronizer).

## Tests

Placement: beside the existing tests, in `tests/integration/data-mutation/Ip/IpWizardRunCompletionJobTests.cs` (the job over the real run writer, the real `DecisionRecordWriter` over its harness via `DecisionRecordWriterIpFamilyWizardTests.World()`, now `internal`, and the real `SecureChildShareSynchronizer` over a read-counting double) and `tests/integration/data-mutation/Signals/DecisionRecordWriterIpFamilyWizardTests.cs`.

Must fire:

| Requirement | Test |
|---|---|
| Fault after the Completed write, then a redelivery: one record, no links | `AFaultAfterTheCompletedWrite_ThenARedelivery_WritesExactlyOneRecord_AndNoLinkOrRunRowWrite` (also: the row snapshot unchanged by the record-only pass) |
| A redelivery whose hash or run key disagrees: refused, no record | `ARedeliveryWhoseHashOrRunKeyDisagrees_IsRefused_AndNoRecordIsWritten` (hash; run key) |
| A Completed record names the completer from `CompletedBy`; a stored completer never appears | `ACompletedRecord_NamesTheCompleterFromCompletedBy_ApartFromTheDecider`; `AFailedRecord_NamesNoCompleter_AndAPendingCompletersIdNeverAppears` (the row stores B as pending; the record names nobody and B's id is in no attribute); writer `ACompletedRecord_NamesTheCompleterApartFromTheDecider_AsThePersonWhoCompletedTheRun` |
| A Failed record names no completer | job test above; writer `AFailedRecord_IsKeyedOnFailed_AndNamesNoCompleter`; `AnInvalidRun_IsRefused_BeforeAnyRead(failed-completer)` |
| A Failed-record write fault logs the code with the run reference only | `AFailedRecordWriteFault_LogsTheStableCode_WithTheRunReferenceOnly` (exactly one line with the code; it holds the run reference, no GUID in any form, none of the run's ids) |
| A second caller of the writer fails the pin | ArchTest `ASecondCallerBesideTheRecorder_FailsTheRealPin` |
| A third caller of the recorder fails the pin (ruling 2) | ArchTest `AThirdRecorderCaller_FailsTheRealPin` |
| A member create faults: run Failed, exactly one Failed record, A decides, no completer (ruling 2) | commit `DecisionRecord_AMemberCreateFault_FailsTheRun_AndWritesExactlyOneFailedRecord_ADecides_NoCompleter` (also: one share) |
| The commit's record write faults: the code is logged with the run reference only; outcome and answer unchanged (ruling 2) | commit `DecisionRecord_ARecordWriteFault_IsLoggedWithTheRunReferenceOnly_AndTheCommitsOutcomeAndAnswerAreUnchanged` (no failure, job Failed, member statuses and codes as without the fault, row Failed with `member_create_failed`; one line, no GUID, no exception text) |
| A Completed run's record fault on the final delivery ends `record_not_written` (ruling 3) | job `ACompletedRunsRecordFaultOnTheFinalDelivery_EndsRecordNotWritten` (the delivery that writes Completed; the record-only pass of a Completed run) |
| A run with no person decider is refused | `ACompletedRunWithNoPersonDecider_IsRefused_OnTheRecordOnlyPass_NoRecord`; b3a `ARunRowWithNoSystemUserRequester_…`; writer `AnInvalidRun_IsRefused_BeforeAnyRead(no-caller)` (the 037a pin) |
| A non-allow-listed code is stored as `ip_check_failed` | `ARefusalCodeOnTheRow_IsStoredOnlyFromTheAllowList` (walled code, free text, none -> `ip_check_failed`; an allow-listed code kept; the stored member has index, member key and code only) |
| A record cannot be created under another status's id | writer `ARecordCannotBeCreatedUnderAnotherStatussId` (ids differ; no other status has an id; a writer row at the Completed id holding the Failed decision is refused as other content, nothing created); `AnInvalidRun_IsRefused_BeforeAnyRead` (status unknown, started, completing, undefined) |

Must not fire:

| Requirement | Test |
|---|---|
| A second redelivery after the record exists writes nothing | `ASecondRedeliveryAfterTheRecordExists_WritesNothing_AndTheShareRunsOnWrittenAndAlreadyRecorded` |
| Failed then re-driven to Completed holds two records | job `AFailedRunReDrivenToCompleted_HoldsTwoRecords_TheFailedOneAndTheCompletedOne`; writer test of the same name |
| The starter completing their own run: no separate completer | job `TheStarterCompletingTheirOwnRun_GivesARecordWithNoSeparateCompleter`; writer `AStartersOwnCompletion_GivesARecordWithNoSeparateCompleter` |
| A re-drive after the commit's Failed record that reaches Completed adds the Completed record: two records (ruling 2) | commit `DecisionRecord_ALaterReDriveThatReachesCompleted_AddsTheCompletedRecord_TwoRecords`: the re-drive writes no second Failed record. The job's links step is stood in for by setting the row Completed; the real job's delivery, a record-only pass, then writes the Completed record. Both records have A as decider. |
| A links fault on the final delivery keeps `links_failed` (ruling 3) | job `ALinksFaultOnTheFinalDelivery_KeepsLinksFailed_NotRecordNotWritten` |
| `SyncChildAsync` on Written and AlreadyRecorded | `ASecondRedeliveryAfterTheRecordExists_…` (1 after Written, 3 after two AlreadyRecorded passes); `ACompletedRun_IsRecorded_FromTheReReadRow_…` |

Also: `ACompletedRun_IsRecorded_FromTheReReadRow_TheDeciderTheRequester_AndTheShareRuns`, `TheRecordCarriesTheCodedDropsAsACount_ReDerivedFromTheRow_NoIds`, writer `TheHash_CoversTheFinalStatusAndTheCompleter`, `TheSameRunWithAnotherBasisActionOrPerson_IsRefused_AndWritesNothing(completer)`, and 8 new `AnInvalidRun_IsRefused_BeforeAnyRead` cases. Every b3a job test passes unchanged (they now also write a record).

Counts after the pass-1 pre-review rulings (2026-12-15):
- Wizard, job and writer tests (`IpWizardRunCompletionJobTests`, `DecisionRecordWriterIpFamilyWizardTests`, `IpWizardRun*`, `IpFamilyWizard*`): 373 passed, 0 failed.
- `Sprk.Bff.Api.Tests` filtered `Ip|Wizard|Jobs|DecisionRecord|RecordCreation`: 11980 passed, 0 failed, 10 skipped (live Redis).
- IP guard ArchTests (`IpFamilyWizard*|IpWizardRun*|IpClose*`): 100 passed, 0 failed.
- Full ArchTests: 3620 passed, 0 failed.
- BFF build (`--no-incremental`): 0 warnings, 0 errors. The whitespace format check on the ten changed C# files: clean. CRLF: no bare LF.

Counts at the first b3b commit:
- `IpWizardRunCompletionJobTests` + `DecisionRecordWriterIpFamilyWizardTests`: 103 passed, 0 failed.
- `Sprk.Bff.Api.Tests` filtered `Ip|Wizard|Jobs|DecisionRecord|RecordCreation`: 11974 passed, 0 failed, 10 skipped (live Redis).
- IP guard ArchTests (`IpFamilyWizardDecisionCallSiteGuardTests`, `IpWizardRunJobWriterGuardTests`, `IpWizardRunBindingGuardTests`, `IpCloseWriterCallSiteGuardTests`): 70 passed, 0 failed.
- Full ArchTests: 3618 passed, 0 failed.
- BFF build (`--no-incremental`): 0 warnings, 0 errors. `dotnet format whitespace --verify-no-changes` on the five changed C# files: clean.

"Fails before": every new test references the new request fields, key signature, facts or job behaviour, so it fails on the base (b3a): the base job writes no record. The mutations below prove each guard individually.

## Mutations

Each mutation was applied alone, the test project rebuilt, and `IpWizardRunCompletionJobTests|DecisionRecordWriterIpFamilyWizardTests|IpFamilyWizardCommitTests|IpWizardRun*` run (329 tests); the source was then restored exactly and touched (scratchpad `mutate_b3b.py`). The diff was unchanged afterwards.

| Mutation | Failed (of 329) |
|---|---|
| M1 no hash check on the record-only pass | 1: `ARedeliveryWhoseHashOrRunKeyDisagrees_…` (hash) |
| M2 the record reads `StoredCompleter` | 1: `AFailedRecord_NamesNoCompleter_AndAPendingCompletersIdNeverAppears` |
| M3 keyed on the run only | 4: job and writer `AFailedRunReDrivenToCompleted_…`, `AFailedRecord_NamesNoCompleter_…`, writer `AFailedRecord_IsKeyedOnFailed_…` |
| M4 the Failed-record log skipped | 1: `AFailedRecordWriteFault_LogsTheStableCode_…` |
| M5a the record-only pass writes links | 3: `AFaultAfterTheCompletedWrite_…`, `ARedeliveryWhoseHashOrRunKeyDisagrees_…` (hash), `ACompletedRunWithNoPersonDecider_…` |
| M5b the record-only pass writes the run row | 6: `AFaultAfterTheCompletedWrite_…`, `ASecondRedeliveryAfterTheRecordExists_…`, `ACompletedRunWithNoPersonDecider_…`, `ARedeliveryWhoseHashOrRunKeyDisagrees_…` (hash), b3a `ARedeliveredJob_…`, `TwoDeliveriesInterleaved_…` |
| M6 no share after AlreadyRecorded | 1: `ASecondRedeliveryAfterTheRecordExists_…` |
| M7 row codes not mapped to the allow-list | 2: `ARefusalCodeOnTheRow_…` (walled code, free text) |
| M8 no Failed record | 3: `AFailedRecordWriteFault_…`, `AFailedRecord_NamesNoCompleter_…`, `AFailedRunReDrivenToCompleted_…` |
| M9 the hash omits the final status | 2: `ARecordCannotBeCreatedUnderAnotherStatussId`, `TheHash_CoversTheFinalStatusAndTheCompleter` |
| M10 a Failed record may name a completer | 1: `AnInvalidRun_IsRefused_BeforeAnyRead(failed-completer)` |
| M11 no requester check on the record pass | 1: `ACompletedRunWithNoPersonDecider_…` |
| M12 (ArchTests) a second BFF caller of the writer (added in `ShareRecordAsync`) | 1 of 12: `OnlyAnAllowedCallerReferencesTheEntry` |

For the pass-1 pre-review rulings, each mutation was applied alone, then `IpWizardRunCompletionJobTests|IpFamilyWizardCommitTests|DecisionRecordWriterIpFamilyWizardTests` were run (197 tests). The source was restored byte for byte (scratchpad `mutate_r2.py`).

| Mutation | Failed |
|---|---|
| M13 skip the commit's Failed record (`if (false && failedWritten)`) | 3 of 197: `DecisionRecord_AMemberCreateFault_…`, `DecisionRecord_ARecordWriteFault_…` (no log line), `DecisionRecord_ALaterReDrive…` |
| M14 let the record fault change the commit's outcome (`throw;` in the commit's catch) | 1 of 197: `DecisionRecord_ARecordWriteFault_…` |
| M15 a Completed run's final record fault ends `links_failed` again | 2 of 197: `ACompletedRunsRecordFaultOnTheFinalDelivery_…` (both cases) |
| M16 (ArchTests) a third BFF caller of the recorder (the job's `RecordFailedAsync` calls it directly) | 1 of 14: `OnlyTheTwoAllowedCallersReferenceTheRecorder` |

## Pass 1 fixes (uac-r2 b3b pass 1, 2026-12-15)

Base `dd01bc8f9a`. Each mutation was applied alone, the test project rebuilt, the named tests run, and the source restored byte for byte (scratchpad `mut.py`).

| Finding | Commit | Fix | Tests | Proof |
|---|---|---|---|---|
| F2: the commit's Failed record under the request's token (`IpFamilyWizardService.cs:703`, filter `:944`); the job's `FailAsync` under the host token | `012a7c78e6` | Commit `RecordFailedAsync(Guid, IpWizardRunRow)` takes no token and writes under `CancellationToken.None`, catching every fault into the one coded line. The job's `FailAsync` re-reads and records under `CancellationToken.None` too (its Failed write still uses the host token). The recorder-caller pin names the new signature. | commit `DecisionRecord_TheRequestCancelledAfterTheFailedWrite_StillWritesTheFailedRecord_AndTheAnswerIsUnchanged`; job `TheHostStoppingAfterTheFailedWrite_StillWritesTheFailedRecord_AndTheOutcomeIsLinksFailed`. Harness: `DecisionRecordWriterIpFamilyWizardTests.HonourCancellation` (the record create's owner question throws once its token is cancelled, as the real client does) and an after-progress hook in both test classes. | Run against the old code: both failed with `OperationCanceledException` (the commit threw; the job threw). |
| F3 row provenance (`IpFamilyWizardService.cs:693-702`) | `f8d6a10fe4` | Preferred fix: `IpWizardRunWriter.UpdateProgressAsync` returns `Task<IpWizardRunRow>`, the row as written (its own read plus exactly the columns it wrote; version `null`, so it cannot be written through again). The commit's `with` is gone; it passes the returned row. No pin needed: nothing in the commit builds the row. | writer `Progress_AnswersTheRowAsWritten_EqualToTheRowReadBack_BuiltFromTheStoredRow` (4 cases; the handed row carries another requester, family, inputs and stored completer; the answer equals the row read back) | Before: does not compile (the method returned `Task`). M-F2a answer the caller's row: 4 of 138 fail; M-F2b never update the completer: 1 fails; M-F2c drop the stored member list: 2 fail. |
| F3 recorder refusals untested (`IpWizardDecisionRecorder.cs:46`, `:48`; ReviewInvalid) | `70b523536e` | Tests only. | `TheRecorder_RefusesARowWhoseRunKeyIsNotTheRunAskedFor_RunNotBindable` (direct; control: same row, own run, recorded); `TheRecorder_RefusesARunThatIsNotFinal_RunNotFinal_BeforeTheWriter` (direct); `FailAsyncsReReadFindsTheRunCompleting_WritesNoRecord_AndLogsTheFailedRecordCode` (job: a re-drive moves the run to Completing between the Failed write and the re-read; one `failed_record_not_written` line, no record, no writer read); `TheWritersReviewInvalidRefusal_IsRecordRefused_AndTheJobIsPoisoned` (record-only pass; a refused member key off the wizard shape) | M-F3a no run-key check, M-F3b no not-final check, M-F3c no ReviewInvalid catch: each fails exactly its test (1 of 149). M-F3b does not fail the `FailAsync` job test (the writer's own validation then refuses the Completing status, which logs the same line); the direct recorder test is the guard. |
| F4 dropped members counted as created (handler `:238-254`, recorder `:66-67`) | `17d1c3e0f2` | The job marks an entry dropped with its listed right (`listed_right_missing`, `run_key_right_mismatch`) `dropped: true` in the Completed progress; the recorder leaves a marked entry out of `created`. It is in the drop count only (not refused either). `docs/data-model/sprk_ipwizardrun.md` lists the property. | `AMemberDroppedWithItsListedRight_IsNeverListedAsCreated_OnlyCountedAsADrop` (both codes; delivery plus record-only pass; written = [M0], no refused member, drop count 1, the dropped right's id in no record attribute) | M-F4a recorder ignores the mark: 2 of 59 fail; M-F4b job never sets it: 2 fail. "Share set": the share synchronizer shares only the record row, so there is no per-right share set to check; the record's written list is what the reconcile reads. |
| F4 duplicate final delivery reports `record_not_written` (handler `:188`) | `1a6955d87c` | `CompletedRecordExistsAsync`: a read of the Completed record at its deterministic id with the wizard code. Exists: `ip_wizard_job.fault` (the existing code of a faulted delivery, nothing missing). Absent or the read faults: `record_not_written`. | `ADuplicateFinalDeliveryOfARunAlreadyRecorded_EndsWithTheFaultCode_NotRecordNotWritten` (exists); `ACompletedRunsRecordFaultOnTheFinalDelivery_EndsRecordNotWritten` (absent, both cases). The job test harness routes the job's `sprk_decisionrecord` reads to the writer harness's records. | M-F5a no existence check (the old code): the first fails; M-F5b "always exists": both cases of the second fail. |
| Ruling pin: completer after a re-drive | `bc9e42c85d` | None (the code behaves as ruled). | `BCompletes_TheFinalDeliveryFails_ARedrives_TheCompletedRecordNamesBAsCompleter_AndAAsDecider` (B's completion progress, the final delivery fails, A's starter progress, the job completes: Completed record completer B, decider and creator A; the Failed record names nobody) | M-F6 a Failed progress clears the pending completer: it fails (and `AFailedRecord_NamesNoCompleter_…`). |
| K7, every member dropped (raised with the F4 fix; uac-r2 did not accept it as a known limit: every final run gets a record) | `ca1e6d44c3` | Resolved by ruling. `ValidateIpFamilyWizard` accepts a Completed record with no created and no refused member when its drop count is above 0 (the record says nothing was created and gives the drops); an empty record with no drops is still refused (ReviewInvalid), and so is an empty Failed record. Dropped members are never put in the refused list ("refused" means the check said no). | writer `ACompletedRunWithNoMemberButDrops_IsRecorded_NothingCreated_TheDropsCounted`; writer `ARunWithNoMember_IsRefused_UnlessCompletedWithDrops` (completed, no drops; failed, with drops); job `ARunWhoseEveryMemberWasDropped_GetsOneCompletedRecord_NothingCreated_TheDropsCounted` (one Completed record, written empty, refused empty, drops 2, outcome Completed) | M-K7a the old refusal (`members == 0`): the writer and job acceptance tests fail (2 of 119). M-K7b no zero-drop refusal (any empty Completed record): the refused case and `AnInvalidRun_IsRefused_BeforeAnyRead(no-members)` fail (2 of 119). |

## Pass 2 fixes (uac-r2 b3b pass 2, 2026-12-15)

Reviewed `a62c557f37`; fixed on top of `126e8eb799`. No security defect was found. Each mutation was applied alone, the test project rebuilt, the named tests run, and the source restored byte for byte (scratchpad `mut.py`, `mut2.py`).

| Item | Commit | Fix | Tests | Proof |
|---|---|---|---|---|
| 1 (F4) the job can lose a Failed record (handler `:379-388`) | `05ce062bc3` | `FailAsync` records from the row `UpdateProgressAsync` answers as written; the second read is gone. | `AReDriveToCompletingAfterTheJobsFailedWrite_StillWritesExactlyOneFailedRecord_FromTheRowAsWritten` (renamed from `FailAsyncsReReadFindsTheRunCompleting_…`; now expects exactly one Failed record and no `failed_record_not_written` line) | Recording from a second read again: it fails (1 of 154). The recorder's not-final refusal stays guarded by the direct `TheRecorder_RefusesARunThatIsNotFinal_…`. |
| 2 (F3) mutant MB survives (commit `:658`, `:693`) | `6cf14bc073` | Tests only. | commit `DecisionRecord_AFailedProgressThisCommitDidNotWrite_WritesNoRecord_AndLogsNoFailedRecordLine` (a member fault plus a progress-write fault; a member fault plus a version conflict, another submit moving the row to Completing): no record, no share, no `failed_record_not_written` line | MB (`if (status == Failed) RecordFailedAsync(…, failedWritten ?? run)`): both cases fail (2 of 94). |
| 3 (F3) mutant MA survives (handler `:420`, the existence read without its code check) | `dedb4445ca` (with item 6) | The check now lives in the writer (item 6). | job `ARowAtTheCompletedRecordsIdThatIsNotTheWritersWizardRecord_EndsRecordNotWritten(created by the writer, another action code)`: the final delivery ends `record_not_written` | MA (no action-code check: the query's `sprk_actioncode In` condition and the in-memory `TryGetIpFamilyWizard` both removed, the identity filter kept): it fails (1 of 122). Either code check removed alone survives, because the other still holds; both are the writer's existing taken-id check, kept as they are. |
| 4 K7 on the sweep path | `3a3a99583e` | No stalled-run sweep exists in this branch: no type implements it, and `IpWizardDecisionRecorder.RecordAsync` has exactly two callers (the job's `RecordDecisionAsync` and the commit's `RecordFailedAsync`, pinned). The sweep is DEF-26 #4278 item 2, future work. The path that re-derives a record from a Completed row today is the record-only pass of a redelivery (Q1 ruling (a)); the recorder passes `LinkDropCount` from the row's member entries on every path. | `TheRecordOnlyPassOfAnAllDroppedCompletedRun_WritesOneRecord_NothingCreated_TheDropsCountedFromTheRow` (the first delivery writes Completed and its record faults; the redelivery writes one Completed record: written empty, refused empty, 2 drops) | The recorder passing no drop count (`LinkDropCount: 0`): it fails, with 5 other drop tests (6 of 66). |
| 5 (F4) a `not_a_run_member` link drop is listed as created (handler `:295`) | `23e58e19b5` | The index of a linked member whose right the link writer drops as `ip_wizard_link.not_a_run_member` joins `droppedListed` when the row's entry lists that right. | `AListedRightTheLinkWriterDropsAsNotARunMember_IsNeverListedAsCreated` (M1 leaves the run key between the job's read and the link writer's: written = [M0], refused empty, drops > 0, M1 nowhere in the steps) | Not marking it: it fails (1 of 63). |
| 6 K8 (optional, requested) | `dedb4445ca` | `DecisionRecordWriter.IpFamilyWizardRecordExistsAsync(runId, finalStatus)` over the writer's existing `WizardRecordHoldsIdAsync`: the row at the derived id counts only when the writer identity created it (`WriterCreatedRecord`: `createdby` = the writer's WhoAmI user, `createdonbehalfby` null) with a wizard code. The handler's own id/code read and constants are gone. The billing test harness now honours `Harness.QueryFault`, so the F5 test faults only the writer's keyed lookup. | job `ARowAtTheCompletedRecordsIdThatIsNotTheWritersWizardRecord_EndsRecordNotWritten(the wizard code, created by a person)`; the F5 test `ADuplicateFinalDeliveryOfARunAlreadyRecorded_…` (record exists: `ip_wizard_job.fault`) | No identity filter (code condition kept): the person case fails, as does the writer's existing `TheRunsIdHeldByARowAPersonCreated_IsALookupFailure_NotAPermanentRefusal` (2 of 122). "Always exists": both `record_not_written` cases and both new cases fail (4 of 122). No existence check: the F5 test fails (1 of 65). K8 is resolved. |

## Section 11 answers

- **`RecordDecisionAsync`, `RecordFailedAsync`, `ShareRecordAsync`, `LogFailedRecordNotWritten`** (private methods in the existing job). (1) Existing: the job (b3a) and the writer entry (037a). (2) Extension: they are the extension of the job; no new type. (3) Cost of doing nothing: no wizard run has a Decision Record (uac-r2 037a condition 1 unmet).
- **Request fields `FinalStatus`, `CompletedByUserId`, `LinkDropCount`; facts `finalStatus`, `completedTheRunBy`, `linkDrops`** (fields of an existing record and keys inside an existing memo column). (1) Existing: the 037a request and its fact snapshot. (2) Extension: this is that extension; no column. (3) Cost of doing nothing: a Failed and a Completed record of one run would collide on one id, and the completer (run-binding item 5) could not be recorded apart from the decider.
- **`linkDrops` on a `sprk_members` entry** (a property inside an existing column). (1) Existing: the member list the job already writes at Completed. (2) Extension: the same progress write; no column. (3) Cost of doing nothing: the record-only pass could not re-derive the drop count from the row, so the record's count would depend on which delivery wrote it.
- **Codes** `ip_wizard_decision.run_not_final`, `.record_refused`, `.failed_record_not_written`, `.share_incomplete` (constants). Cost of doing nothing: the refusals and the Q2 log would have no stable code.

- **`IpWizardDecisionRecorder`** (a new internal static class; no DI registration).
  - (1) Existing: the job's `RecordDecisionAsync` and `ShareRecordAsync`, whose bodies it is, moved unchanged.
  - (2) Extension: the commit has no service provider and is not the job, so the job's private method cannot serve it. Moving the code, rather than copying it, keeps one place that builds the record and one set of refusals (ruling 2: "reuse one shared helper").
  - (3) Cost of doing nothing: a run the commit writes Failed gets no Decision Record (K3, not accepted by ruling 2), or the builder is duplicated and drifts.
- **`IpFamilyWizardService.RecordFailedAsync`** and two new constructor parameters (`DecisionRecordWriter`, `SecureChildShareSynchronizer`, both already registered unconditionally).
  - (1) Existing: the job's `RecordFailedAsync`.
  - (2) Extension: it is the commit-side twin, best effort, around the shared recorder.
  - (3) Cost of doing nothing: as above.
- **`DecisionRecordWriter.IpFamilyWizardRecordExistsAsync`** (pass 2 K8; a new internal method of the existing writer, one line over its private `WizardRecordHoldsIdAsync`) and **`IpWizardRunCompletionJobHandler.CompletedRecordExistsAsync`** (pass 1 F5; a private method of the job that calls it). (1) Existing: `WizardRecordHoldsIdAsync`, private, the writer-identity and wizard-code check of the taken-id path. (2) Extension: it is exposed through one entry rather than re-implemented in the job (the job cannot apply the writer's identity filter, which needs the writer's own WhoAmI). (3) Cost of doing nothing: a duplicate delivery of a recorded run reports a record as missing that exists, or (job-side read) a row a person created at the id reads as the record.
- **`dropped` on a `sprk_members` entry, `MemberDroppedProperty`** (pass 1 F4; a property inside an existing column). (1) Existing: `linkDrops` on the same entry. (2) Extension: the same Completed progress write; no column. (3) Cost of doing nothing: the record lists a dropped right as created (the record-only pass re-derives from the row, so the mark must be on the row).
- **`UpdateProgressAsync` returns the row** (pass 1 F3; pure modification of existing surface).
- **Code `ip_wizard_decision.record_not_written`** (a constant). Cost of doing nothing: a Completed run whose record never got written would end with `links_failed`, which says its links failed when they did not (ruling 3).

## Publish size (BFF hygiene section 10)

Measured 2026-12-15 against the b3a merge (`737ca2a7c8`, a detached worktree, since removed with `Remove-WorktreeSafe.ps1`): `dotnet publish src/server/api/Sprk.Bff.Api -c Release -o <scratch> -p:NuGetAudit=false`, uncompressed.

- Base 150,635,186 bytes (165 files); branch 150,648,862 bytes (165 files, the same set). Delta **+13.7 KB** (`Sprk.Bff.Api.dll` +11.8 KB). Far below the +5 MB trigger.
- No package, no file, no new CVE surface: IL only.
- The pass-1 pre-review changes were not re-measured. They are IL only: one static class holding code moved from the job, one commit method, one constant and two constructor parameters. There is no package and no file outside `Sprk.Bff.Api.dll`, so the delta stays in the kilobytes.

## Known limits

K3 was removed by uac-r2 b3b pass-1 pre-review ruling 2 (2026-12-15): the commit-path Failed record replaces it. The other numbers are unchanged. K7 was resolved by the uac-r2 ruling (pass 1 fixes) and K8 by pass 2 item 6 (pass 2 fixes).


- **K1 (Q2)** A Failed run's record that faults is not retried; logged `ip_wizard_decision.failed_record_not_written`; the stalled-run sweep (DEF-26 #4278 item 2) writes it.
- **K2** A Completed run whose record write faults on all five deliveries has no record until the sweep.
  - Each earlier delivery logs `ip_wizard_job.fault`.
  - The final delivery's outcome code is `ip_wizard_decision.record_not_written` (`RecordNotWrittenCode`, pass-1 ruling 3), logged with the run reference. The run stays Completed (`FailAsync` writes nothing to a Completed run).
  - `ip_wizard_job.links_failed` is now only for a run whose links failed.
- **K4** A Completed row written before this build (DEV, b3a) has no `linkDrops` entries: its record-only pass records 0 drops.
- **K5** The record names no deciding contact (`sprk_assignedtointernal`): the wizard kind has no contact lookup and the job has no caller. Unchanged from 037a, which left it to the caller.
- **K6** A refused entry whose member key is not of the wizard key's shape is refused by the writer (`record_refused`, Poisoned). The commit writes only well-shaped keys. Tested since pass 1 (`TheWritersReviewInvalidRefusal_IsRecordRefused_AndTheJobIsPoisoned`).

## Follow-ups

- When `DecisionRecordWriter.cs` is next touched, switch the raw run id in the wizard entry's log lines to the run reference (`IpWizardRunTokenProtector.RunReference`). uac-r2 says this is not needed for this slice.

## Noticed, not changed

- `DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync` (037a) logs the raw run id in its Written, AlreadyRecorded and refusal lines, while the job, the recorder and the commit log the run reference. This is now a follow-up (above). This slice changed only that file's doc comments, which now name the shared recorder as the one caller.
