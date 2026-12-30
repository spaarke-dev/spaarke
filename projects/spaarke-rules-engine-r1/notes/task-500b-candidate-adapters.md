# Task 500b: candidate adapters

The adapters of 2026-12-26 are described first: slice 2a (the recorded Action), then slice 1 (the store). The record of 2026-12-11, when the first part was built and the rest waited for the IP lineage, follows at the end; where the two differ, the first one is current.

## Slice 2a: the recorded Action

A confirmed candidate records one Action and enqueues its evaluation. It is behind `Rules:DocketCandidates:Enabled`, off by default (see "Slice 2b: the setting").

| File | Does |
|---|---|
| `Services/Rules/Execution/Intake/CandidateActionRecorder.cs` | `ICandidateActionRecorder`: the one create of the Action, and its evaluation job |
| `.../Intake/CandidateResumer.cs` | Finishes a stored confirmation whose recording was interrupted |
| `.../Intake/CandidateResumeJob.cs` | Its schedule: `rules-candidate-resume`, every 15 minutes, registered disabled |
| `Infrastructure/DI/RulesModule.CandidateStore.cs` | The setting, and the registration of store, recorder, resumer and register check |
| `Services/RecordCreation/RecordCreationService.cs` | `CreateOnlyRecordId.ForCandidateAction` |
| `Services/Rules/Intake/Gate/CandidateDispositions.cs` | Who may record; an Action that is already there; `FinishAsync` for the resumer |
| `.../Intake/CandidateActionCheck.cs` | Whether an Action is a candidate's, and whether it is still what was confirmed |
| `.../Gate/FactResolverCandidateAccess.cs` | The three questions to Dataverse behind that, and the read check of many rights |

### The Action

- One `sprk_event` through `RecordCreationService`, by the system principal for the person who confirmed: they are its creator person.
- Origin System; the Action's type code (and its event type, when the catalog holds the code as an Action), the base date, the right. The right is its only parent and gives it its owner. No rule stamp, no seal, no fact and no source reference.
- Its id is derived from the candidate's id and is sent create-only. Its claim key is `cand-action:{candidate id}`.
- A row already at that id or claim is the candidate's Action only when this application created it on nobody's behalf, its origin is System and it is about the same right. Any other: `rules.candidate.action_id_held`, an error in the log with both ids, and the candidate is waiting again.

### The order of a confirm

1. The checks below.
2. The confirmation is stored in the payload (person, time), on the version that was checked.
3. Under the candidate lease of the right: look for the Action, read the candidate again, create. The recorder takes this lease and no other. The engine's lease of a right is taken later, by the evaluation job, so the order of slice 1 holds.
4. The evaluation is enqueued, also when the Action was already there. The job runs once per Action and release.
5. The Action's id is stored in the payload, and the candidate is finished.

While the Action could not be recorded the answer is 503 `rules.candidate.finishing`: the decision is stored and nobody enters it again. A disposition that faults is 503 `rules.candidate.unavailable`, which says that it is not known whether it was applied.

An interruption after any step leaves the candidate "finishing". The next confirm or the resumer goes on from there with the same Action.

### Checks before the confirmation is stored

- **The person.** The ordinary create's check of an event under the right, as the caller: Create on `sprk_event`, Read and AppendTo on the right. One method, `CandidateAuthorization.DecideRecordAsync`, asked by the route and by the dispositions, for a confirm, a correct and a repeat that has something left to finish. Otherwise 403 `rules.candidate.not_permitted`, and nothing is written.
- **Actions that are already there.** The Actions of the same type and base date on the right, not cancelled, looked for as the caller (a correction: by its corrected type and date). When there are any, 409 `rules.candidate.action_exists` with all their ids in `actionEventIds`, oldest first, and nothing is written; the person dismisses the candidate, corrects it, or records a further Action (next section). One the caller cannot read is not found and not mentioned. A look without a whole answer, or more than 50 Actions: unavailable, nothing is written.

### A further Action of the same type and date

- The person repeats the confirm or the correct with `knownActionEventIds`: exactly the ids of the 409, in any order, repeats allowed.
- Each call looks again. When the Actions found are not exactly the ones named, it is 409 again with the ones found now, and nothing is written.
- Ids named while none is found is also another set: 409 with an empty `actionEventIds`. A call without ids then records the candidate. An id that is of another right, that the caller cannot read, or that does not exist gives the same answer.
- The payload keeps the ids with the confirmation (`knownActionEventIds`, beside the person and the time). Only a confirmed or corrected candidate has them; a candidate handed back to waiting loses them. Payloads without the member are read as before.
- A stored confirmation is finished without asking again: by the resumer, and by a person who repeats it.
- No client reads the 409 body yet, so `actionEventId` was replaced.

### Two Actions of one type and date

The engine takes them as two Actions. A Task's key holds the id of its source Action, so each Action's evaluation creates its own Tasks, and closing the Tasks of one leaves the other's open. The Tasks of a renewal period are the exception: `RenewalPeriodTaskGuard` keeps one Task per member and period of a right, whichever Action asks for it. A field that both evaluations set gets the same value. To undo one, a person cancels that Action and its Tasks.

### The evaluation of the Action

- The evaluate job takes an Action for a candidate's only when its id is the one derived from the candidate in its claim, its origin is System and this application created it on nobody's behalf, all from columns it read. Any other Action is checked as before, at no extra read.
- It then reads the candidate as the application (the column metadata and one query) and compares: confirmed or corrected by a person in the payload, this Action's id or none yet, and the same type, date and right.
- Different: `rules.evaluate.candidate_mismatch`, final, with a review item that says `moved` or `not_as_confirmed`; `EvaluateActionJobHandler.CandidateMismatchText` has the words of each. The candidate cannot be read: `rules.evaluate.candidate_unavailable`, retried. Nothing is planned, and the Tasks that are there stay. An Action that is put back is evaluated by its next job.
- A recalculation compares a candidate's Action with its candidate too, and reads the candidates of all its Actions once. Not as confirmed: `rules.recalc.candidate_mismatch`, counted as an error. Not readable: `rules.recalc.candidate_unavailable`, the job is tried again and stores nothing.

### Dates that are entered on the right

A type whose date is one of the right's own (`ASSET.FILING.RECORDED`, `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`) is not confirmed and no candidate is corrected to it: 422 `rules.candidate.date_on_right`, which names the field, before any write. The candidate can be dismissed or corrected to another type.

### The resumer

- The run counts, as `overdue`, the confirmations that are still without an Action 80 minutes after the confirmation (the first five minutes and five runs), those an earlier run stopped too.
- It lists the candidates that are confirmed or corrected without an Action id (`CandidateQueryScope.Finishing`), from the payload. A waiting, dismissed or finished candidate is left alone, whatever its copied columns say, and so is a confirmation younger than five minutes.
- It finishes a confirmation that names its person, and records it for that person. One without a person is stopped (`no_person`). No caller's visibility is asked: the values were approved with the confirmation, typed ones too.
- While there is no Action yet, it reads the right again: gone (`right_gone`), closed or inactive (`right_closed`), or changed after the confirmation (`right_changed`) stops the candidate. An Action that is there already is only kept on its candidate.
- Five tries. Each is counted in the payload (`finishTries`) before it is made, on the version that was read, so two runs do not make the same one. After the fifth: `tries_spent`.
- A stop is logged once, as an error, with the candidate's id, the right's id and the reason. The candidate stays "finishing" in the review queue; a person who confirms it again finishes it.
- The marker `sprk_candidatefinished` is compared with the payload for every row listed. The rows marked finished that were changed in the last seven days are read for that too. A row where they differ is refused, logged by its id, and makes the run's `leftOut` true.
- A run that cannot list throws. A run with candidates to try again reports `Success = false`.

### The review queue's read check

The list asks for up to 100 rights at a time, for the rows it is about to look at, in one query as the caller, and once more for their families: a right counts when the caller can read it and, where it names one, its family. This is what the resolver asks for one right. A right without an answer is not readable, and the page is incomplete.

| 500 candidates | Before | After |
|---|---|---|
| of 500 rights | 500 fact resolutions, one after the other | 5 queries for the rights, and up to 5 for their families |
| of 1 right | 1 fact resolution | 1 query, and 1 for its family |

The card and the dispositions ask the resolver for their one right, as before.

### Decisions of slice 2a

| Point | Decision |
|---|---|
| A create the server refuses (no owner, a setting) | Unavailable, so it is tried again: an administrator can put it right. Final is only a row that holds the id or the claim |
| An Action without rule stamps or seal | It is a person's Action; the engine reads its right from `sprk_regardingipright` |
| Creator person | Who confirmed, not who finished it later |
| A right without a readable change date | Counts as changed |

### Tests of slice 2a

- Recorder and resumer: `RecordCreationServicePipelineSeamTests.CandidateAction.cs`, over the real `RecordCreationService` and the real store, with Dataverse as the only stand-in.
- The person, the Action that is already there and the list's read check: `CandidateAccessAuthTests`, `CandidateDispositionsTests`, `ReviewQueueAuthTests`, `ReviewQueueTests`. The registration: `CandidateRegistrationTests`.
- 39 checks were taken out one at a time: each time a test failed.
- `Rules`, `ReviewQueue` and `RecordCreation`: 11,815 passed, none failed. The ArchTests classes that concern the change: 413 passed, none failed.

### For slice 2b

- Done: the registration, behind a setting.
- Done: the reports to people of a stopped confirmation, a deleted candidate and an event that joins a decided one ("Slice 2b: notices"). A refused row is a case on the attention list only.
- Done: the reviewer at the create ("The reviewer of a new candidate").

### Component justification of slice 2a (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `CandidateActionRecorder` | `UnavailableCandidateActionRecorder`; `CompletionActionEnqueuer` | It implements the existing seam. The enqueuer records Actions of a rule with stamps and a source Action; this one has neither | A confirmed candidate has no Action and no Tasks |
| `CreateOnlyRecordId.ForCandidateAction` | `ForEngineDraft`, `FreshRecordId` | A second factory of the same type; the first takes a recipient, and a fresh id is random | Two confirms could make two rows with two ids |
| `CandidateResumer` | `CandidateDispositions` | It calls the same confirm steps; the dispositions act for a caller and one candidate | A confirmation that was interrupted waits until somebody notices it |
| `CandidateResumeJob`, one registration, disabled | The other `IScheduledJob`s | None of them reads candidates (ADR-036) | The resumer has no schedule |
| `CandidateQueryScope.Finishing` | `Open`, `Corrected` | A third value: "open" also holds every waiting candidate, and does not compare the marker of finished rows | The resumer reads the whole queue, and a wrong marker is never met |
| `DocketCandidate.FinishTries` | None counts tries | A payload value, no column; left out when it is 0 | The number of tries is not kept across runs |
| `ICandidateAccess.CanCallerReadManyAsync` | `CanCallerReadAsync` | Same interface; the existing one answers one right | The list asks right by right |
| `ICandidateAccess.CanCallerRecordAsync` | `CandidateAuthorization` | It calls the route's own check | The dispositions rely on the route alone |
| `ICandidateAccess.FindReadableActionsAsync` | `ActualEventReader` (a right's timeline) | That one reads a page of all events; this asks for one type and date | A second Action is recorded without a word to the person |
| `knownActionEventIds` in the confirm and correct bodies and in the payload | `actionEventId` of the 409 | The two routes take one more optional member; no route, column or code | Two events of one type and date cannot both be recorded |
| Codes `not_permitted`, `action_exists`, `action_id_held` | `GateCodes` | Three values | The caller cannot tell these refusals apart |

BFF placement: as slice 1. One scheduled job, disabled; no new package, interface or endpoint.

## Slice 2b: the card and the reviewer

### Reasons on the card and in the list

- `rules.gate.right_match_weak` and `rules.gate.signal_trust_red` are shown as one code, `rules.review.check_right_and_type`: check the right and the Action type. The stored values stay. Each shown code is there once, sorted by code.
- The card has no `rightMatch` field.
- Whether a payload fits is measured the same way for both.
- A candidate with a source from an office feed (`DocketCandidate.IsFromOfficeFeed`: the channel `OfficeFeed`, which ODP and TSDR share) is shown one way: red, always with `rules.review.check_right_and_type`, without method or confidence. Of its stored reasons only `post_check_failed`, `facts_conflict` and the dual-path `date_differs`, `plan_differs` and `facts_differ` are shown. The stored values stay.
- A band filter means the shown band (`DocketCandidate.ShownBand`), in the store and in the reader. The store filters by the payload, so this costs no further read. The intake's log line names the shown band too.

### Who may be the reviewer

`FactResolverCandidateAccess.CanUserReadAsync` answers for the user it names, as the application, whoever calls:

1. The user is there, enabled, a person and not external (`InternalShareEndpoints.ClassifyEligibility`).
2. `NotificationRecipientAccess.CheckAsync` allows them the right and its family.
3. `CheckNoAccessAsync` refuses them on no stamped family, parent right or family of a parent right. The walk is `IpRightParents`, moved out of `WatchedRightReader` and used by both: at most 20 parent rights.

One refusal is no. Without one, a read that faults, an answer that cannot be told, a missing parent, a loop or a longer chain is `CandidateUnavailableException`.

Reassign: no is 422 `rules.candidate.assignee_invalid` with one fixed text, also for the current reviewer; "cannot be told" is 503.

| The card's `reviewerState` | `ownerId` | `needsOwner` |
|---|---|---|
| `assigned`: the stored reviewer may review it now | shown | no |
| `none`: nobody is stored, or the stored one may not | empty | yes, while it waits |
| `unknown`: the check did not answer | empty | no |

The list shows the reviewer as stored and checks none: one check is nine Dataverse reads for a right with a family, a parent right and one above it, plus two questions for the user's rights and those of the lists. Reading changes nothing in the store. `needsOwner` is for yellow and red.

### The reviewer of a new candidate

Owner decision 2026-12-27: the responsible person on the right's matter reviews it, or the one on its family's matter if the right has none. If there is no such person, or they may not see the right, the candidate needs a reviewer.

`CandidateDefaultReviewer`, asked by the store before it creates a row that names no reviewer, so no channel can leave it out:

1. The right's matter, and on it the contact a Task would be assigned to (`AssignedToDefaults.ResponsibleContactOf`: in-house person, then attorney).
2. "The right has none" is read as: the right names no matter, or its matter names nobody. Then the family's matter is asked in the same way.
3. The one enabled user that contact is (`NotifyRecipients.SingleEnabledUserAsync`), who may read the right (`CanUserReadAsync`).

- A matter that names a person has answered. When that person is no single user, or may not read the right, the candidate needs a reviewer; nobody else is looked for.
- A row that is not found or a read that faults: the candidate needs a reviewer. It is stored all the same. The log names the right and a reason, no person.
- It is looked up once, at the create. A later change of the matter's person, or an event that joins, changes no reviewer. The card asks again whether the stored one may review it, as before.
- Being the reviewer gives no access: the row keeps the owner of a record of its right, and nothing is shared.
- The reviewer gets the notices of slice 2b; no other rule for their recipients is needed.
- No answer shape changes. A second correction that ends in a refusal or a conflict of an earlier stored one now says in its text that the values just sent were not applied.

### Component justification of this part (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `CandidateDefaultReviewer` | `AssignedToDefaults`, `NotifyRecipients`, `CanUserReadAsync` | It calls the three; `AssignedToDefaults.ApplyAsync` writes a contact on an event and does not check that they may read it | Every candidate waits for an administrator, and its notices reach nobody |
| `IpRightParents` | `WatchedRightReader`'s own read and walk | It is that code, moved; that class decides what goes to an office | A second copy of the walk with its own bound |
| `reviewerState` on the card | `ownerId`, `needsOwner` | Two values cannot say "not known" | A card claims that a reviewer is missing, or is right, when neither was checked |

## A confirmed Action that is moved or changed

The evaluation refuses such an Action, so no Tasks are made from it. Before, only the review item of the run said so, which no screen reads. Now it is a case on the attention list, and the confirmer and the reviewer get a notice.

- **First news.** The evaluation that refuses it writes the reason on the candidate's register entry. If that write faults, the evaluation is tried again (`rules.evaluate.candidate_unavailable`), so a refusal for good is on the list. The next run of the check tells the people.
- **Safety net.** `CandidateRegisterCheck.Actions.cs`: each run takes the entries with a difference, and the finished entries that were not written for a day, the longest waiting first, at most 50 of each. So a change after the Tasks were made is found too. What happens to those Tasks is not decided here.
- **What it compares.** What the evaluation compares, with the same code (`CandidateActionCheck`), on the type, date and right the Action has now. An Action with no right counts as moved.
- **Which right.** The case and the notice name the right the candidate was confirmed for, never the one the Action is on now.
- **Told once** per reason. After the Action was as confirmed in between, a new difference is told anew (`ActionRestored` counts that).
- **A deleted Action** is neither a case nor a notice here, and ends the case it had.
- **Not known** (a read faults, a row is not read whole, a query does not find what a read by id does not call missing): nothing is added and nothing ends.
- **The run's log line** gives how many were compared and how long ago the oldest was compared before. Finished candidates only become more. When that age grows from run to run, 50 is too small.
- **Limits.** A finished candidate without a register entry that can be used is not compared; an evaluation that refuses its Action logs an error. Finished candidates that were dismissed take their turn too, at the cost of one query for all of a run.

### Component justification of this part (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| Case kind `actionNotAsConfirmed`, notice kind `candidate-action-changed` | The other kinds of the same list and envelope | They are more values of both; no route, setting, job, table or column | Nobody learns that a confirmed Action has no Tasks |
| `ActionMismatch`, `ActionRestored`, `ActionCheckedAt` on the register entry | `CheckedAt`, `EventNotTold` | More members of the same record; `CheckedAt` is about the candidate's row | The list has no source, a second change is not told, and the age is not known |
| `CompareRowAsync`, `ActionsToCheckAsync`, the second pass of the check | `CompareAsync`, `CandidatesToCheckAsync` | They use the same comparison and the same rows; the existing query leaves finished entries out | A change after the evaluation is never found |

## The version of the card, and a stopped confirmation

Before, a decision applied to what was stored when it arrived, also when a source or a colleague had changed the candidate after the card was opened. Now the card gives `version`, and confirm, correct, reassign and dismiss need it.

| Case | Answer |
|---|---|
| No version, or something that is not one | 400 `rules.review.invalid_request` |
| The candidate waits, and the version is another one | 409 `rules.candidate.conflict`; nothing is written |
| The decision is already stored (its answer was lost, or somebody else made it) | `alreadyDone`, whatever version |
| A confirmation is being finished | Resumed, whatever version; the confirmer stays |
| The finishing was stopped, and the version is another one | 409 `rules.candidate.conflict`: confirming again makes the caller the confirmer |
| Reassign to the reviewer it already has | `alreadyDone`, whatever version |

The version must also be the one the route's filter read, so a version that was guessed ahead of a change does not pass.

**What the system alone does to the version.** Only a write to the candidate changes it.

| Who | Changes the version of a waiting candidate? |
|---|---|
| A source that joins and changes the stored candidate | Yes: the card shows something else now |
| The same event delivered again | No write |
| The default reviewer | No: it is part of the create, before anybody has a card |
| The resumer: counting a try, stopping | It writes only confirmations that are being finished. A stop is the reason the card has to be read again |
| The register check, the attention list and the notices | No: they do not write the candidate |
| A recorder that refuses for good | Yes, twice: confirmed, then waiting again. The person has the 422 and reads the card again |

`stopReason` on the card is null while a `finishing` candidate is being finished. Otherwise it is the resumer's reason, or `stopped` for one the card has no word for.

### Component justification of this part (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `version` on the card and in the four bodies | The version the route's filter read | It is compared as before; only what the person saw is added | A decision applies to facts the person never saw, and a reassign overwrites a newer one |
| `stopReason` on the card | The attention list | That list is for administrators only | A person confirms again while it runs, or waits for one that was stopped |

## Slice 2b: the setting

- `Rules:DocketCandidates:Enabled`, default off; on only for `true`. It decides the store and the Action recorder together. Off: the stand-ins answer "unavailable" (503 on the routes) and nothing is written.
- Everything is registered in both states. The job `rules-candidate-resume` reads the setting as well, and its schedule is registered disabled: switching on takes both.
- The setting replaces no check. The store still asks for the metadata of `sprk_candidatepayload` and `sprk_candidatefinished` first. A column that does not exist is logged as a warning, one that exists and is not field-secured as an error; in both cases the store is unavailable.

Component justification: the adapters replace the existing stand-ins and need no new abstraction. An existing setting cannot carry it (each belongs to another feature). Without it a build of master would begin to store candidates as soon as the columns exist.

## Slice 2b: the register and the attention list

- **Entry.** Each candidate has one `sprk_processingjob` row of the rules evaluation job type, named `Rules candidate {id}`, written by `RunRecorder.Candidate.cs` only. It holds ids, codes and states: the candidate, the right, whether the row was stored, when it was last checked, and the cases below. It has no lookup to the event and no text, number or date of the right. Its id comes from the candidate's id.
- **Trust.** An entry is used only when the application alone created and last changed it.
- **Order.** Owner decided, entry opened, candidate created, entry marked stored; the write that finishes the candidate closes the entry in the same transaction. When the owner cannot be decided there is no entry and no candidate. When the entry cannot be opened there is no candidate, and the caller tries again later. When the entry cannot take part in the finished write, the candidate is written alone.
- **After an interruption.** Opened but not created: counted in the log, and closed after an hour. Created but not marked: marked by the check. Finished but not closed: closed by the check. A check that is interrupted writes nothing by halves; the next run finds the same.
- **Check.** `CandidateRegisterCheck` runs after the resumer in the same job. A run takes the 50 entries that were written longest ago and writes each, so every entry has its turn. Refused rows are looked for among all rows first, at most 200 written per run.
- **An open candidate without an entry that can be used** (the entry is gone, renamed, of another type, changed by somebody else, or closed) would not be missed if its row were deleted. The check counts them in its log line, and `CasesAsync` sets its one flag, `LeftOut`, without a case or a number. The scan that already looks for refused rows gives the ids; the entries are read after the rows. A candidate created in between has its entry, because the entry is opened first. For one without an open entry the row is read once more, and a finished or deleted one is not counted.
- **An entry whose write faults** is logged with its id, makes the run not successful, and does not stop the others. It stays among the oldest entries, so a run reads 100 and writes 50: up to 50 entries that always fail take nobody's place. Limit: with more the others are reached more slowly, and with 100 not at all. For the reasons of refused rows the limit is 200.
- **Deleted.** An open, stored candidate whose row a query and a read by id do not find, and whose Action is not there, was deleted before it was decided. It is logged once. A read that faults says nothing.
- **Cases.** `ICandidateStore.CasesAsync` gives a candidate id, a kind, a reason code and a right id.

| Kind | Reason | Comes from | Goes when |
|---|---|---|---|
| `deleted` | none | the entry | the row is back |
| `confirmationStopped` | why the resumer stopped it | `StopReason` in the payload | a person confirms again |
| `rowRefused` | the reason of `CandidateRow.Check` | the entry, for its right | the row passes the check |
| `reviewerCannotRead` | none | the entry | the reviewer can read the right, or is another person |
| `eventNotTold` | none | the entry (`RunCandidate.EventNotTold`) | it stays |
| `actionNotAsConfirmed` | `moved`, `not_as_confirmed` | the entry (`RunCandidate.ActionMismatch`) | the Action is as confirmed again, or is deleted |
| `officeAnswerWaiting` | none; it has no candidate id | the office connectors' lists of answers that could not be written, after more than 7 days (task 502) | an answer is written, the right is no longer watched, or its number changed |

- **Route.** `GET /api/rules/review-queue/attention`, gated like the labelled examples and paged by candidate, or by right where a case has none. A case is listed when the caller can read its right. `notAllShown` is one flag for the whole list and is the same on every page.
- **Confirming a stopped candidate again** stores the person and time of that confirmation, clears the reason and begins the tries again.
- **Other readers of the table.** The job status, the intake's runs, the onboarding's stage runs and the readers of rules runs do not take an entry; the secure child reconciler, the repair pass and the core stamps do not read the table. `CandidateRegisterTests.Readers.cs` holds one test for each.

### Component justification of this part (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `RunCandidate`, `CandidateEntry` and the entry's reads and writes in `RunRecorder` | The closure record: the same table, trust check and one-transaction completion | One more optional member of `RulesRunState`; the closure record is found by a source Action, which a candidate does not have | A candidate whose row is deleted leaves no trace |
| `CandidateRegisterCheck` | `CandidateResumer` runs in the same job | The resumer works on unfinished confirmations, one at a time under a lease; this compares entries with rows | Nobody learns of a deleted candidate, or of a reviewer who cannot open the right |
| `CandidateCase`, `CandidateCases`, `CasesAsync` | `CandidateQuery` answers with candidates | A deleted or refused one is no candidate, so it cannot be in that answer | The attention list has no source |
| `GET .../review-queue/attention` | The review queue lists open candidates | A case is not a card: it has no content, and other people open it | A docketing administrator is not told what needs one |

It is in the BFF for the reasons under "BFF placement justification". The check runs in the job of the resumer; there is no new job, package, setting, table or column.

## Slice 2b: notices

`CandidateNotifier` tells people through `RulesNoticeDelivery` (ADR-047). It is registered whatever the setting says; while the setting is off nothing calls it with a candidate. A notice names the right, no rule, and one of four kinds. The kinds and their texts are constants of `RulesNoticeEnvelope`. No notice says a reason, a date, a number, a code, a band or a method, and none says which of the right's candidates it is about.

| Kind | To | Sent by |
|---|---|---|
| `candidate-stopped` | the confirmer and the reviewer | `CandidateResumer`, at the end of each run, from what is stored |
| `candidate-deleted` | the reviewer the register entry names | `CandidateRegisterCheck`, after the write that records it and at each later turn of the entry |
| `candidate-event-joined` | the decider and the reviewer | `ConnectorPoller`, before the event is marked seen |
| `candidate-action-changed` | the confirmer and the reviewer | `CandidateRegisterCheck`, after the write that records it and in each later run while it lasts |

- **Each person.** Already told (the outbox row exists): one read and nothing else. Otherwise `CanUserReadAsync` now, then the delivery with its own checks. A person in both roles gets one notice. A fault about one person does not stop the other and is tried again; the one who was told gets no second notice.
- **Answer.** Told: at least one person was. Nobody can be told: everybody is a definite no, or there is nobody. Not known: nobody was told and there was a fault.
- **Once.** The outbox row's id is a hash of the candidate, the occasion, the kind and the person. The occasion of a stop is the time of the confirmation, so a second confirmation that stops is a new notice. The occasion of an event is its reference; it is in the hash and nowhere else.
- **Stopped.** A run tells about at most 50 stopped confirmations. With more, it begins at a place drawn anew in each run, so those nobody can be told of do not keep the others from their turn. Each is read again before it is told. A fault makes the job's run not successful (`noticeFaults` in its result). When nobody can be told, nothing more happens: the case is on the attention list.
- **Deleted.** The entry has a member `Reviewer`, an id. It is written when the candidate is created, in the write that marks the entry stored, and at every turn of the check that meets the open row. So a candidate deleted before its first check is told too. A finished entry does not hold it. Limit: after a reassignment, until the entry's next turn, the entry still names the reviewer of before, or nobody. The access check is asked for that person, and the case is on the list in any event.
- **An event joins a decided candidate.** The event is marked seen when somebody was told, or, when nobody can be, once the entry says `EventNotTold`. Otherwise it stays unseen, and the next poll offers it again; the right's other events and its cursor go on. The intake then answers "unchanged", because the event has joined already, so the poller looks at unchanged events too. An event that joined before the day of the decision is not told: the person had it before them. A source keeps the day only, so an event that joined on the day of the decision counts as later. That can be one notice too many, never one too few. A candidate that was corrected and waits for a person again is not decided: nobody is told, and the run counts it as before.
- **Setting off.** The store answers unavailable, so no case arises and nothing is sent.
- **Tests.** `CandidateNoticeTests` (with `.Joined.cs`) over the real store, register, resumer, check, poller, intake and delivery. 42 conditions of the notices and of the two register changes were broken one at a time; for each a test failed.
- **Not covered.** A confirmation whose row the check refuses is not told to anybody; it is a `rowRefused` case. An event nobody can be told of, on a decided candidate without a register entry that can be used, stays unseen. Each poll is not successful until the entry is there, and `nobodyTold` in its stored result counts it.

## For an administrator

| What you see | What it means | What to do |
|---|---|---|
| `notAllShown` on the attention list | Something is not in the list: a case of a right you cannot open, an open candidate whose register entry is gone, renamed, closed or changed by somebody else, more rows than one read takes, or more office answers that wait than their list holds | Ask a docketing administrator who can open more rights. For the other causes, look for the warnings of the check's last run in the log; they give the count or the ids. Do not edit entries or candidates by hand: a changed one is not trusted again |
| A log line that names an event that holds the key of a candidate, or a refused candidate row | A row looks like a candidate or holds its key, and is not one the application wrote unchanged. While it is there, candidates of that key, or for a refused row of that right, are not stored | Open the row by the id in the line. An event that a person made with the candidate type gets its right type. A candidate that somebody changed cannot be used again: enter its event as an Action first, then delete the row |
| `actionNotAsConfirmed` on the attention list | The Action of a confirmed candidate was moved to another right, or its type or date was changed. No Tasks are made from it; Tasks made before are still there | `moved`: move the Action back, and record a new one on the right it belongs to. `not_as_confirmed`: delete the Action (its Tasks are deleted with it) and record it by hand |
| `nobodyTold` above 0 in a poll's result | An event joined a decided candidate, and neither the decider nor the reviewer can open the right | Give the right a reviewer who can open it; the next poll tells them |
| `rules.candidate.earlier_correction` | Another correction was stored first and stands | Open the recorded Action. If it is wrong, delete it and record it by hand; no Tasks are made from a changed one |

### Component justification of this part (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `CandidateNotifier`, one registration | `NotifyHandler`, `MissNotifier` | The first takes a rule's intent, the second an engine Task and its slots; a candidate has neither. It uses the same delivery | Who confirmed a candidate does not learn that nothing was docketed |
| Three kinds and three texts on `RulesNoticeEnvelope` | `task-missed`, `task-unverified` | The same envelope with its five properties; those two kinds are about a Task | A notice has no words for its reader |
| `RunCandidate.Reviewer` | `RefusedReviewer` | That one is set only for a reviewer who cannot read the right | When the row is deleted nobody knows whom to tell |
| `CandidateResumeRun.NoticeFaults` | `Failed` | `Failed` counts confirmations that are tried again | A notice that keeps failing is not seen in the job's result |

It is in the BFF for the reasons under "BFF placement justification". There is no new job, route, setting, table, column or package.

## Slice 1: the Dataverse store

The store is built and tested. The stand-in store and the stand-in Action recorder answer while the setting is off.

| File | Does |
|---|---|
| `Services/Rules/Execution/Intake/DataverseCandidateStore.cs` | `ICandidateStore`: find, create, replace, list |
| `.../Intake/CandidateEventCreator.cs` | The one create of a candidate row, through `RecordCreationService` |
| `.../Intake/CandidateRowReplacer.cs` | The one update of a candidate row: payload, state, band, and the finished column with a finished payload; If-Match |
| `.../Intake/CandidateRow.cs` | The check a row passes before it is a candidate |
| `.../Intake/CandidateRightLease.cs` | The lease per right |
| `Infrastructure/DI/RulesModule.CandidateStore.cs` | The registration (see "Slice 2b: the setting") |
| `Services/Rules/Intake/Gate/CandidatePayload.cs` | The stored form: the candidate and its version |
| `scripts/rules/Deploy-RulesEventSchema.ps1` | `sprk_candidatepayload` and `sprk_candidatefinished` are field-secured |

`SYS.DOCKET_CANDIDATE` is in the catalog since release 2027.Q1-draft2, with its content tests. Nothing was added.

### The row

One `sprk_event` of type `SYS.DOCKET_CANDIDATE`, created by the system principal.

- It is filed under the matched right, which decides its owner and its security. The right's family is stamped on it, no matter or project.
- Origin is Engine, `sprk_engineright` is the same right, `sprk_intentkey` is the candidate's key (`cand:`), and `sprk_engineseal` seals the row. It has no rule stamps, member, block, source Action, person or due date.
- The name is always "Docket candidate". Fact values and source references are in `sprk_candidatepayload` only. The source document is not linked on the row.
- State, band, channel and candidate id are also written to their columns, the band as it is shown. No reader follows them; the evaluation logs a state column that differs from the payload.
- `sprk_candidatefinished` (Yes/No) is No at the create. It becomes Yes in the update that writes a finished payload, and never goes back. Finished: dismissed, or confirmed or corrected with its Action recorded. "Confirmed, no Action yet" is not finished. An empty column says "not finished".
- The store chooses the row id, and that is the candidate's id. `CandidateStoreResult.Candidate` carries it.
- A right that is gone, cannot be read or is no right: nothing is written, and the store is unavailable.

The engine's own row check refuses a candidate as "not an engine row", in every state. It names the kind (`docket_candidate`) only for a row whose stamps, seal and claim key are a candidate's, unchanged. The columns it reads are the same as before.

### The contract

- **Payload.** State, person, time, owner, band and facts come from the payload. Its version is raised by one with each replace.
- **Read.** A row is a candidate when its type, origin, creator, seal, right and first key are as the creator wrote them, the payload is of that row, that right and that key, and the finished column says what the payload says. A read by id does not find any other row. A null where the payload's contract has a value makes the payload unusable.
- **Which rows.** Rows this application created for nobody that have a candidate's type, claim key or payload. The creator is a condition of the query; the creator person column is not, so a row that has one is read and refused.
- **Refused rows.** Each is logged by its id and a reason code, no text. Where keys are compared, one refused row of a right makes the lookup, the create and a change of key unavailable, for that right only. The queue goes on without it.
- **Key.** A candidate is found by the key it has now and by the key it was created with. All candidates of the right are compared, finished ones too, in pages to the end. Keys compare without case, as the Dataverse key does. A key held by a row that is not a candidate: unavailable, before a register entry is opened, and an error in the log with that row's id.
- **Create.** Under the right's lease: read the right's candidates, compare, renew the lease, create. A held key answers `KeyHeld` with the holder.
- **Replace.** Payload, confirmation state and band, and the finished column with a finished payload, on the row version that was read. A finished candidate never becomes an unfinished one. Another payload version or a changed row is `Conflict`. A replace that changes the key also runs under the right's lease and compares again. The id, the right and the first key never change.
- **Lease.** `rules-candidate-right:{right}`, two minutes. It is taken before the engine's lease of a right, and neither waits: a held lease is "unavailable, try again".
- **List.** `QueryAsync` keeps the contract of task 501: order by earliest received date, then id; `After` is a position; state, owner, band and age come from the payload; the office comes from the right. It returns rights as they are on the rows, so a page's rights can be asked in one query. The query leaves out the rows whose finished column is Yes when the open ones are asked for (false or null is written out).
- **Left out.** `CandidatePage.LeftOut` says that the answer lacks candidates: a refused row, or more than 5,000 open ones. The review queue turns it into `Incomplete`. It is the same for every caller and says neither which nor how many.
- **One read per page.** The review queue asks the store once for its whole scan budget (500), not in parts.
- **Unavailable.** The store throws `CandidateUnavailableException` when one of the two columns is not secured or its metadata cannot be read, a row of the right is refused where keys are compared, a row read by id has no payload, no row of a queue has its payload, a list of corrected candidates has more than 5,000 rows, or the lease is not held.

### Column security

`sprk_candidatepayload` and `sprk_candidatefinished` are secured in the solution source and by the script, readable and writable by the engine writer profile only, and checked by `-Verify`. For an environment where one of them exists unsecured and unused, run `Deploy-RulesEventSchema.ps1 -SecureCandidatePayload` (first with `-PlanOnly`), then the ordinary `-Apply`. The switch covers both columns in one list; a missing `sprk_candidatefinished` is reported and created by the `-Apply` that follows. `-Apply` stops with exit code 2 until that is done. The script was not run against an environment.

### Readers of `sprk_event`

`EventReaderInventoryGuardTests` lists every server file that names the table with what it does with a candidate. A new file fails until it is listed, and so does one more line that names the table in a listed file. Six readers leave the type out by its code and keep an event without a type code: the event list of the API, the timeline of a right, the external access reads, the matter summary, the To Do scan and the rules of the predicate compiler. The other lists ask for something a candidate does not have.

`RenewalPeriodTaskGuard.FindAsync` reads all engine rows of a right. A row with a candidate's own stamps, unchanged (`CandidateRow.HasCandidateStamps`), that does not concern the period is no longer logged and counted as refused. The look-up reads the seal check's columns and the row's state only (task 405ah), so it does not need `sprk_candidatepayload` or `sprk_candidatefinished` to exist. A row that may concern the period is handled first, as before.

### Engine route

`EngineRunKind.Intake` (11) is set by `CandidateEventCreator` only. Every method of `EngineEventWriter` that takes a route refuses it.

## Decisions

| Point | Decision |
|---|---|
| POML: payload not secured, ids and spans only | Secured; it also holds the fact values |
| Registration | In its own file; behind the setting since slice 2b |
| Office filter | Resolved in the query through the right's office |
| A payload that cannot be used | Left out of a list, unavailable where keys are compared |
| Column metadata | Read once per store instance |

## Left by slice 1

- Done with the register: rows that the check refuses are cases on the attention list, by id and reason.
- Done with the merge of the IP module's work branch: `EngineRunKind` 10 is `NoticeEnd`, and `EngineEventWriter.UpdateAsync` refuses it and `Intake`.

## Component justification (root CLAUDE.md section 11)

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `DataverseCandidateStore` | The stand-in store | It implements the existing `ICandidateStore` | No candidate is stored, so nothing reaches the review queue |
| `CandidateEventCreator` | `EngineEventCreator` creates rows of a rule and requires its stamps | It uses that class's lookups and seal and the same `RecordCreationService`; a candidate has no rule to stamp | A candidate has no row |
| `CandidateRowReplacer` | `EngineEventWriter` writes verified engine rows with a rule's stamp | A candidate is not an engine row, and its update is limited to three columns | A person's decision cannot be recorded |
| `CandidateRow` | `EngineRowSeal.Verify` | It uses the same seal and creator checks, and adds the payload's | The store has no rule for which row is a candidate |
| Column `sprk_candidatefinished` | `sprk_confirmationstate` repeats the state, `sprk_candidatepayload` holds the whole candidate | Neither can be asked for "nothing left to do" in a query: the state does not say whether the Action is recorded, and the payload is text | The list of open candidates reads every finished one too, so it reaches its limit of 5,000 rows by age alone |
| `CandidateRightLease` | `IScheduledJobLease`; the engine's lease per right | The same lease with its own name | Two channels could store one event twice |
| `EngineRunKind.Intake` | The other run kinds | One value, refused by every write method | The create would carry another kind's meaning |
| `-SecureCandidatePayload` | `-Apply` creates the column secured | It secures the two columns where they exist, after checking that they are empty | An environment that has one unsecured cannot run `-Apply` |

## BFF placement justification

The code is in the BFF (`.claude/constraints/bff-extensions.md`): it uses the record creation pipeline, the engine row seal and the application's Dataverse identity, and its callers are the review queue routes and the intake channels in the BFF. No new package, no new interface, no endpoint, no background work, no AI call.

## Checks

- Publish size (BFF hygiene, NFR-01): the figures of the final head against master are in the pull request. `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`.
- No package, `.csproj` or props change, so no new CVE scan.
- `Deploy-RulesEventSchema.Tests.ps1`: 206 of 206. The script was not run against an environment.
- Unit tests: Services.Rules, ReviewQueue, record creation, the event API, the To Do scan, the signals, external access, the matter summary and the column sets: 25193 passed, 6 skipped (they need a live environment), 0 failed.
- 36 checks and conditions of the last change were taken out, most of them in groups; for 34 a test failed, and passed again after. Two change no answer when they are out, because another check decides the same rows first: `concerns` before the candidate check in `RenewalPeriodTaskGuard` (the check refuses every row with a member key or a rule version), and "not finished" in the store's own comparison of an open candidate (the query and the check of the finished column).
- Test scope: the tests beyond the task's contract cover the register, the attention list, the notices and the check of a confirmed Action, which later reviews added to the task; each states one rule of theirs.
- ArchTests classes changed or touched: 166 of 166 (ten classes). The complete ArchTests are the coordinator's run.

## Record of 2026-12-11

> spaarke-rules-engine-r1 task 500b (FR-28, FR-29; binding spec `notes/task-500-candidate-contract-gate.md` sections 3, 4, 6 and "Main-session decisions (2026-12-11)"). Worktree `spaarke-wt-rre-t500b`, branch `work/spaarke-rules-engine-r1-t500b`. No live change of any kind: the schema script was not run.

### Slice 500b-1 (2026-12-11): partial, stopped at the create kind

Items 1 and 2 of the slice are done, with the writer-only half of item 3. The candidate create kind (rest of item 3) and the store adapter (item 4) are **not built**: each needs a decision this brief does not answer (section 2). The Null-Object store and recorder stay registered, so every submit and confirm still fails closed.

#### 1. What was built

| Item | Change |
|---|---|
| Payload column (item 1) | `scripts/rules/Deploy-RulesEventSchema.ps1`: one entry in the closed column list, `sprk_candidatepayload` (`Memo`, `Max = 100000`, schema `sprk_CandidatePayload`, intake group), in the script's own idempotent check-then-create style; header updated. Not field-secured (the script secures nothing). Pester: `tests/scripts/Deploy-RulesEventSchema.Tests.ps1` expects the column in every mode and its width; the re-run count is 23 (21 columns, the key, the option). `docs/data-model/sprk_event-related-tables.md` lists it as planned. |
| Catalog (item 2) | `content/docketing/catalog/GENERIC.json`: `SYS.DOCKET_CANDIDATE`, label "Docket candidate", category `review`, outcomes Completed and NotApplicable, exactly as task 404 added `SYS.HELD_FIELD_CHANGE` (commit a7c9c71d51). No release bundle, golden case or hash file changes: the released bundles are frozen snapshots and the CI bundle step rebuilds deterministically. |
| Writer-only (item 3, part) | Verified: the five task 300 intake columns (`sprk_intakechannel`, `sprk_confidenceband`, `sprk_candidateid`, `sprk_sourcedocument`, `sprk_confirmationstate`) are already in `EngineEventColumns.WriterOnly`, which `RecordTableRules` registers as `sprk_event`'s `WriterOnlyColumns`. Added `EngineEventColumns.CandidatePayload` to that list, so the new column is writer-only on every generic writer the day it exists on DEV. `RecordTableRules.cs` is not edited (it reads the list). |
| Tests | `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Intake/Gate/CandidateStorageContractTests.cs`: each intake column (named explicitly, not read from the list under test) refused by `RefuseWriterOnlyColumns` (also upper-case with spaces) and by `InheritedAccessPermission.RefuseAppOnlyWrite` for the app-only, caller and playbook identities (must-fire); `sprk_description`, two neighbouring names and the payload name on `sprk_todo` not refused (must-not-fire); the script's payload column is `Memo` and exactly `CandidatePayload.MaxLength` wide; the catalog declares `DocketCandidate.TypeCode` once as a `review` Task type. |

#### 2. Stopped: two undecided design points

**B1. "Filed under the right; ownership resolved over the right" cannot be done on this branch.** The engine's create goes through the one server create (`RecordCreationService`, the only place `EngineRoute` may be set: ArchTest `OnlyTheEngineCreatorSetsTheEngineRoute`). That create decides the owner from the row's lookups, keeping only lookups to an ownership parent (`RecordOwnershipContext.ForRow` → `PrimaryOrdered` → `RecordOwnershipResolver.IsOwnershipParent`). On this branch (and master at 106063c624):
- `sprk_event` has no lookup to `sprk_ipright` in `SecureChildLineage` (its regarding lookups are agreement, analysis, budget, communication, event, invoice, matter, project, report card, work assignment);
- `sprk_ipright` is not in `RecordOwnershipResolver.OwnershipParentEntities`.

Both arrive with the IP branch (`work/spaarke-ip-module-r1`: `SecureChildLineage.IpLookups = [sprk_regardingipfamily, sprk_regardingipright]`), which reaches master after IP 037b at the earliest (`notes/ip-contract-alignment.md` section 17). Built now, a candidate row (client facts in the payload) bound to `sprk_regardingipright` would have its right lookup dropped when the owner is decided, so it would not be owned or walled as its right: a fail-open. Options:
- **(a) Wait for the IP merge, then build the create kind and the store (recommended).** Same stance as 408b part B ("`EngineEventCreator` sets `sprk_regardingipright` ... once the column is on master").
- (b) Bring the IP lineage into the rules branch early: cross-project, uac-r2's lineage, conflicts with the IP branch.
- (c) Build the create kind now behind a fail-closed precondition (refuse unless the lineage knows `sprk_event.sprk_regardingipright → sprk_ipright` and `sprk_ipright` is an ownership parent), so it starts working when the IP lineage merges. Only the refusal can be proven now; the "owned over the right" proof waits. Needs uac-r2 to accept the shape.

**B2. The store's replace has no route.** `ICandidateStore.ReplaceAsync` (every disposition, every dedupe merge) is a version-conditional UPDATE of writer-only columns (payload, confirmation state, band; on a correction also the claim key). The only engine update route, `EngineEventWriter.UpdateAsync`, writes only the date fields of `EngineEventUpdate` and requires rule stamps; `sprk_intentkey` is an identity stamp "never changed afterwards, not even by the engine" (`EngineEventColumns.IdentityStamps`); and a direct `IGenericEntityService` update of those columns from a new file trips `EventStateWriteOwnerGuardTests` ("sprk_event engine stamps": owner `EngineEventWriter.cs` only). The brief names only a create kind. Decisions needed (uac-r2 for the route, main session for the key):
1. A candidate update kind on `EngineEventWriter` (conditional on the row version, only rows of type `SYS.DOCKET_CANDIDATE` with origin Engine, only the payload, state and band columns), or another reviewed shape.
2. A correction that changes the key: rewrite `sprk_intentkey` (atomic through the alternate key, but against the identity-stamp rule), or keep the first key as the claim for life. Either way `FindByKeyAsync` must find a candidate by its original key, which needs a filterable column; the payload memo is not one and no other new column is allowed (POML constraint "one payload column").
3. `DocketCandidate.OwnerId` says the reviewer is "the row's owner once the store writes it": a reassign would re-own a walled row (another uac-r2 point; reassign is refused today, so it can wait).

#### 3. Results

| Gate | Result |
|---|---|
| Rules content check (`scripts/ci/rules-content-check.ps1`, all steps) | ajv, validate, analyze, purposes, golden (46 rules evaluated), tests (Spaarke.Rules.Tests 2580, Spaarke.Rules.Cli.Tests 176, 0 failed), bundle (two builds byte-identical): all PASS |
| Schema script Pester (5.7.1) | 31 passed, 0 failed |
| Seeding proof, schema | the task 300 script against the new tests: 26 passed, 5 failed; restored |
| BFF build | 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` | 2556 passed, 0 failed (9 new in `CandidateStorageContractTests`) |
| Seeding proof, C# | payload dropped from `WriterOnly` and the task 404 catalog restored: 2 of 9 failed (the payload must-fire row, the catalog test); restored |
| ArchTests (full) | 3416 passed, 0 failed (no ADR-010 ceiling change: nothing registered) |
| `dotnet format whitespace --folder --verify-no-changes` on changed `*.cs` | clean |
| CVE scan | not needed: no package, `.csproj` or props change |

Not run: code-review, adr-check and the adversarial pass (task-execute Step 9.5). They belong with the create kind and store, the security-sensitive half, when it is built.

Placement and justification: no new component. One schema column (decided by the main session), one catalog entry, one constant added to an existing list; nothing registered, no package, no endpoint.

### Main session decision (2026-12-11)

- **(a) adopted.** The candidate create kind and the store adapter wait for the IP branch's lineage on master: `sprk_regardingipright` on sprk_event in `SecureChildLineage`, with `sprk_ipright` as an ownership parent. This is the same wait as 408b part B. The Null-Object store and recorder stay registered, so submit and confirm still fail closed.
- **For the 500b re-run, to decide with uac-r2 then:**
  - the update kind for `ReplaceAsync`;
  - the key-changing correction. The main session leans to keeping the first `sprk_intentkey` for life and recording the corrected key in the payload. That needs `FindByKeyAsync` to search both, and is to be designed then.
  - re-owning on reassign, which is refused today.
- **Next DEV step:** `sprk_candidatepayload` is applied on DEV through the task 700 path, then copied into the SpaarkeMaster source.
