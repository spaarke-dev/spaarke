# One renewal history (slice 2)

Every BFF reader of `sprk_iprenewal` rows gets a right's history from one judge, `IpRenewalHistory`. It answers one of two things: these rows, or it cannot be read, because of these rows. Contract: 1.7.0 (`ip-fact-contract-v1.md` §1.12, §1.14a, §3.3, §3.6). Agreed by rules-engine-r1 and uac-r2, 2026-12-22.

`Ip/` is `src/server/api/Sprk.Bff.Api/Services/Ip/`.

## What was built

| Part | Where | What it does |
|---|---|---|
| The judge | `Ip/Renewals/IpRenewalHistory.cs` | Pure. `Judge(rows, right, us, creator kinds)` gives `Readable` or `Unreadable`. `LastRecordedPeriod`, `LastPaid` and `OpenPeriod` take only `Readable`, so a caller has to say what it does with the other answer |
| Its reads | `Ip/Renewals/IpRenewalHistorySource.cs` (new, static) | The rows of a set of rights in one query, the creators' kinds, the shared column list, the one warning |
| Fact document | `Ip/IpFactSource.cs`, `Ip/IpFactReadModel.cs` | Judges the right and the parent the document shows |
| W3 | `Ip/Renewals/IpRenewalPeriodWriter.cs` (`JudgeAsync`), `IpRenewalPeriodRules.Decide` | The write and `WouldCreateAsync` give one answer |
| W5 and the period standing | `Ip/Renewals/IpRenewalDecisionWriter.cs`, `IpRenewalDecisionRules.cs` | The judge's per-row check on W5's one row |

No registration, package, column, endpoint or setting.

**Reuse (CLAUDE.md §11).** Existing: the two readers' own queries, which `IpRenewalHistorySource` replaces, and `ApplicationUserCheck`, which it calls. Extension: the judge stays pure, so its reads need a second place. Cost of doing nothing: two queries that must agree could differ, and the engine would plan from another history than W3 enforces.

## Which rows count

| Row | `IpRenewalRowKind` | Effect |
|---|---|---|
| This application's, on no one's behalf, at the computed id of its stored right, design item and period, its outcome empty or a known value | `Counts` | Counts, at its stored period |
| A person's, at a computed id or not | `Person` | Ignored |
| A person's, with an application, or a user that is not found or cannot be read, in `createdonbehalfby` | `PersonWithApplication` | Ignored. Its id is carried in the answer, for the warning below and the daily check |
| Any application's, on behalf of someone | `ApplicationOnBehalfOf` | Unreadable |
| Another application's | `OtherApplication` | Unreadable |
| This application's, but its id is not the computed one | `IdMismatch` | Unreadable |
| This application's, at its computed id, but `sprk_outcome` is not one of its seven option values | `UnknownOutcome` | Unreadable |
| Its creator is not found | `CreatorNotFound` | Unreadable |

- **The outcome.** The known values are 100000000 to 100000006 (`scripts/Set-IpRenewalSchema.ps1`: paid, paid by another channel, not payable, abandoned, cancelled, on hold, not paid; `IpFactCodes.IsKnownOutcome`). Not payable and cancelled are known: such a row counts and is neither open nor recorded. `CountedPeriod` gives no period for any other value, so a caller that asks it alone is held to the same rule. A new option value is added to `IpFactCodes` and deployed before any row holds it.
- **The creator.** `systemuser` is read by id. Dataverse's not-found (`0x80040217`) is a completed read: the row is unreadable, and no retry changes that. Every other fault is a failed read, and is retried. The on-behalf-of user of a person's row never fails the read: the row is ignored whoever that user is, so not found and not read are both "not known". A cancellation the caller asked for ends the call. `ApplicationUserCheck.IsApplicationUserAsync` gives one answer for both, and stays as it is for its other callers.
- Judged for a right: the rows that name it, and the rows at one of its 200 computed right-level ids, whatever right they name. A row moved from one right to another makes both unreadable.
- All design items are judged together: one unreadable row makes every series of the right unreadable. Readable rows are then split (`Readable.Series`).
- **Not an answer, but a failed read, which is retried:** this application's identity is unknown; the read of a creator fails; a row has no creator; the rows do not fit in one page; the reinstatement of the right, or of the parent the document shows, cannot be read or checked now (contract 1.9.0; W3 answers `ip_renewal.reinstatement_unavailable`, retryable). Nothing about a creator is kept between calls.

## What each reader does

| Reader | Unreadable history |
|---|---|
| Fact document, the right | `renewal` is absent, not null, and named in `unavailableFacts` |
| Fact document, the parent | `parent.lastPaidPeriod` and `parent.lastPaidOn` are absent and named; the rest of `parent` stays |
| W3 and `WouldCreateAsync` | Refused, final, `ip_renewal.history_unreadable`. Nothing is written, the right's next renewal date included. No row's right, design item or period number is corrected |
| W5, its own row | Refused, final, `ip_renewal.history_unreadable`; standing Open. A person's row, no row and an inactive right stay `ip_renewal.not_found` |
| W5, another row of the right | Nothing changes: a decision on a sound row is recorded. W5 derives nothing else from the right's other renewal rows; the standing facts come from the right, its parent and its family |
| W5, a row that changed right between its two reads | Retryable, `ip_renewal.changed`, when the row is sound and names another right than the one whose lease is held. Nothing is written; the retry takes the other right's lease. The row's own problem is judged first |
| Log | One warning per right and read: right id, code, row ids and kinds. One more from the fact document and from W3 when the right has `PersonWithApplication` rows: right id, `ip_renewal.person_rows_with_application`, row ids and `Application` or `NotKnown`. It changes no answer |

**W3's order.** Shape, identity, right, scope, one read of all rows, the state the caller read, the right's reinstatement (contract 1.9.0), the history, the row at the id (`id_foreign` for a person's), recorded, abandoned and open periods. After a reinstatement a row without a design item that ends at or below the skip limit is closed history (`IpRenewalHistory.IsSkipped`): at the id it is judged as a row that is not open, and abandoned below the period it refuses nothing. The state comes before the history because a row that moved after the caller read it is retryable: the retry judges the row as it stands. The other order would make a final refusal of a row the caller has not seen.

W3 still restores dates and other engine values on an open row whose identity is intact.

## Dataverse reads

| Path | Before | Now |
|---|---|---|
| Fact document | identity, one renewal query | the same |
| W3, no row at the id | the row at the id, then the right's rows | one renewal query |
| W3, a row at the id | the row at the id | one renewal query (it now holds the right's rows too) |
| W5 | its row twice, identity | the same; one more identity read only for a row that names no right |
| All | | one `systemuser` read for each creator that is not this application, each user once; none when every row is this application's |

The design described two reads merged by id. It is one query with an `Or` (the right's rows, or the computed ids in chunks of 200): each row comes once, in one version, from one pass.

## Tests

- One table of cases, `IpRenewalHistoryCases`, is run through the fact source and W3 over the same stored rows, and both must give the verdict the case states (`IpRenewalHistoryReadersTests`). W5 judges each stored row of a case the same way. It also covers the parent, a moved row on both rights and not a third, a changed identity, an unknown creator and its retry, the lookups made, and the shared columns in all three readers.
- The judge alone: `IpRenewalHistoryTests`. The document and the engine's own planner over real 1.7.0 documents: `IpFactReadModelTests` (absent: no renewal is planned and the diagnostics name the missing facts; `null`: the current period is planned). W3: `IpRenewalPeriodWriterTests.History.cs`, its refusal table and its row-state table. W5: `IpRenewalDecisionWriterTests`, `IpRenewalPeriodStandingRulesTests`.
- Guard, in `IpRenewalPeriodWriterCallerGuardTests`: only listed files name the renewal table, and only the judge makes an answer. With must-fire and must-not-fire controls. It cannot see a query whose table name arrives in a variable.

Results (2026-12-22, with the instruction code commit on top):

- Unit, contract, data-mutation, auth and seam tests filtered by `Ip`, `Renewal`, `RulesFact`, `DoNotRenewExecution`, `FactResolver` and `SyntheticPortfolio`: 12,602 passed, 0 failed, 10 skipped.
- ArchTests for IP, rules and renewals and the test-host rule (FR-12): 445 passed, 0 failed. One full ArchTests run before the last two guard edits: 3,947 passed, 2 failed. The two were the new guard's own list (the registry of the row id check names the table) and the Settled column guard (the classification's gates now read the period number). Both are in the 445.

### Mutants

Each change was made to the code, the IP renewal, fact, instruction and `DoNotRenewExecution` tests were run (1,338), and the file was restored. All are caught.

| Mutant | Failed | Tests that fail, first of them |
|---|---|---|
| `renewal: null` instead of leaving it out | 19 | `TheDocumentAndW3_JudgeTheSameRowsAlike`, `History_ThatCannotBeRead_LeavesRenewalOut_...`, `Planner_WhenTheRenewalHistoryCannotBeRead_...` |
| An unknown creator is taken as a person | 4 | `ACreatorThatCannotBeRead_...` in the readers, W3 and W5; `AFaultAtAnyRead_IsUnavailable_...` |
| No query by computed id | 6 | `AMovedRow_MakesBothRightsUnreadable_...`, `ARowMovedToAnotherRight_StopsBothRights_...` |
| The id compared without the design item | 11 | `AnEmptyHistory_AndTheApplicationsIntactRows_AreReadable`, `TheHistoryQuestions_AnswerForOneSeriesOnly` |
| An unreadable row skipped, not reported | 64 | `ARowThatCannotBePlaced_MakesTheHistoryUnreadable_...`, `TheDocumentAndW3_JudgeTheSameRowsAlike` |
| A person with an application's on-behalf-of is unreadable | 5 | `ARowAPersonCreated_IsIgnored_...`, `ARowAtTheIdThatAPersonCreated_IsRefusedAsForeign_...` |
| The parent is not judged | 12 | `AnUnreadableHistoryOfTheParent_LeavesOutItsTwoFactsAlone`, the insider case of `IpRenewalReadAccessTests` |
| `WouldCreateAsync` skips the history | 20 | `ARefusal_IsTheSameCode_FromTheReadAndFromTheWrite`, `TheDocumentAndW3_JudgeTheSameRowsAlike` |
| W3's repair put back | 13 | `ARowWhosePeriodNumberChanged_IsNeverCorrected_...`, `ARowMovedToAnotherRight_StopsBothRights_...` |
| The history judged before the state | 4 | `ARowWhoseVersionMoved_IsChanged_WhateverItHolds`, `ARowThatAppeared_IsChanged_WhateverItHolds` |
| W5 answers `not_found` for an unreadable row (extra) | 6 | `ARowThatDoesNotCount_IsRefused_ByWhatItIs` |

### Follow-up, 2026-12-23

The unknown outcome, the creator that is not found, the changed right in W5 and the warning for a person's rows were added after the table above. The contract version stays 1.7.0: the document's shape is unchanged. A block payment never covers past the last period there is, 200, whatever `sprk_periodscovered` holds (`IpFactCodes.LastPeriodCovered`).

A parent the caller cannot read is not a parent here either: its renewal rows are not read or judged, nothing about it is logged, and the document is the one of a right with no parent (`AWalledParentsUnreadableHistory_LeavesNoTrace`).

Each change was made to the code, the IP renewal, fact, instruction and `DoNotRenewExecution` tests were run, and the file was restored. All are caught.

| Change | Failed | Tests that fail, first of them |
|---|---|---|
| The judge does not test the outcome | 8 | `TheDocumentAndW3_JudgeTheSameRowsAlike`, `ARowThatDoesNotCount_IsRefused_ByWhatItIs` |
| `CountedPeriod` does not test the outcome | 6 | `ARowWithAnyOtherOutcome_IsUnreadable_AndGivesNoPeriod`, `TheGates_HoldAFinishedPeriodOpen_...` |
| Not payable and cancelled are not known values | 21 | `ARowWithAKnownOutcome_Counts` |
| W5 does not test the changed right, or answers `not_found` | 2, 2 | `ARowPutBackBetweenTheTwoReads_IsChanged_...` |
| A creator that is not found is a failed read | 5 | `TheDocumentAndW3_JudgeTheSameRowsAlike`, `AnUnreadableHistoryOfTheParent_...` |
| A creator that is not found is a person | 6 | the same two |
| A failed read of a creator is "not known" | 5 | `ACreatorThatCannotBeRead_...` in the readers, W3 and W5 |
| A failed read of an on-behalf-of user is thrown | 2 | `AnOnBehalfOfUserThatCannotBeRead_NeverFailsTheRead_InAnyReader` |
| A cancellation is "not known" | 1 | `ACancellationTheCallerAskedFor_EndsTheReadOfTheCreators` |
| No warning for a person's rows: the document, W3 | 3, 2 | `PersonRowsWithAnApplication_AreOneWarningForEachJudgedRight_...` |
| The fault is handed to the log | 1 | `ACreatorThatCannotBeRead_IsLoggedByItsIdOnly` |
| A parent the caller cannot read is read and judged | 1 | `AWalledParentsUnreadableHistory_LeavesNoTrace` |
| A block is not held to the last period | 1 | `Renewal_ABlock_NeverCoversPastTheLastPeriod` |
| The highest, or the first, open period | 1, 1 | `WithTwoOpenPeriods_TheLowestIsTheOpenOne_...` |
| Ids up to 199; only the first 200 ids | 2, 4 | `AMovedRowOfTheLastPeriod_IsFoundFromTheRightItCameFrom` |
| Only 50 rows | 1 | `AHistoryOfMoreThanFiftyRows_IsJudgedWhole` |

## An unknown instruction value (its own commit; contract 1.7.0)

A level that holds an option value the BFF does not know gives the code `UNKNOWN` (`IpFactCodes.InstructionUnknownCode`), not `ASK`, on every level of `renewalInstruction`, with that level's source, from-period and service start date. It covers its periods and decides nothing; it never falls through to the next level up for them. A level with no instruction is passed over as before, and no level holding one is still `ASK` (`DEFAULT`).

- **Readers of the code:** W5's `StandingDecisionOf` (only `PAY_AUTO` and `DO_NOT_RENEW` decide) and the engine's `CyclePlanner`, which only tests for `PAY_AUTO`, `DO_NOT_RENEW` and `PAID_OTHER_CHANNEL`, so `UNKNOWN` plans as `ASK` does. No client and no rule content reads it. The IP form shows the stored column, not the code.
- **Log:** one warning for a document (right id, `UNKNOWN`, the sources of the levels that hold one, joined by a comma), from what the caller's document gives, so a parent the caller cannot read is not named. One for W5's standing entry, for the level that covers the period.
- **Shared cases:** two changed (`right-unknown-code`, `right-unknown-code-from-5-over-family`), six added: parent and family, at the top and below a from-period, one with its own from-period and service start date, one on two levels. The document, W5's derivation and W5's write run over them.

| Mutant | Failed |
|---|---|
| `ASK` put back | 25 |
| An unknown value falls through to the next level | 27 |
| The document does not log it | 9 |
| W5 logs every undecided period | 48 |

## The right's reinstatement (contract 1.9.0)

`Ip/IpReinstatementReader.cs` reads it for the fact document and W3. Of the Decision Records about the right that the Ontology writer created on behalf of nobody, it judges those that have the reinstatement code or a snapshot that names `reinstatedOn`; the right's other decisions are ignored. The latest record has the latest `reinstatedOn`, and of two with the same date the one created last. A record that is not trusted is older than the latest trusted one only when its date is earlier or the same AND it was created earlier. When it is not older, the answer is "not trusted", and no older record takes its place.

| Answer | Fact document | W3 |
|---|---|---|
| Not trusted | `renewal.reinstatement` is absent and named in `unavailableFacts`; the rest of `renewal` stays | Refused, final, `ip_renewal.reinstatement_not_trusted` |
| Cannot be read or checked now | No document: the read fails and the job tries again. The parent's reinstatement too | Retryable, `ip_renewal.reinstatement_unavailable` |

## Operating notes

**A reinstatement record that is not trusted.** When a right's latest reinstatement record is not trusted, the right stays blocked until an administrator resolves it: the document gives no reinstatement, so no renewal is planned from it, and W3 refuses every period. A retry does not change that. A change that a person saves on the record does not make it trusted, so settle the way to resolve it with the development team first. It shows in:

- the document: `renewal.reinstatement` in `unavailableFacts`;
- the BFF's log, a warning for each read: `[IP-REINSTATE] record not used | RightId: ... | Code: ...`. The code says why: `ip_reinstate_record.other_action`, `.other_right`, `.other_id`, `.unreadable_facts`, `.not_the_writer`, `.on_behalf` or `.changed`;
- W3's refusal: `ip_renewal.reinstatement_not_trusted`.

`[IP-REINSTATE] older record not used` names a record that blocks nothing.

**A reinstatement that cannot be read now** needs no action on the right; the next delivery reads it again. When it lasts, look for the cause in the BFF's log, one error for each read: `[IP-REINSTATE] records not read | RightIds: ... | Code: ... | ExceptionType: ...`, with `ip_reinstate_read.writer_unknown` (the Ontology writer's identity is not known), `ip_reinstate_read.query_failed` or `ip_reinstate_read.page_full`; or `[IP-REINSTATE] record not checked` with `application_decision_record.no_bff_identity` (the BFF's application ids are not configured, or have no user in the environment). The Ontology writer's identity is needed for every fact document, also of a right that was never reinstated.

**Before the Ontology writer's identity is replaced in an environment**, a step for the existing reinstatement records has to come first: a record is found by the identity that created it, so the records of the former identity are no longer found, and their rights read as never reinstated. Agree and run that step before the change.

## Limits

- **Design items.** A design item's row that was moved off its right is found only from the right it names now, because its id holds the design item. No writer makes such rows. The slice that lets W3 write them adds those ids to the query.
- A deleted row cannot be seen here. The daily check covers it through the engine's Tasks.
- **`ReadManyAsync`** fails the whole batch when the creators of one right's rows, or one right's reinstatement, cannot be read. To be settled before its first production caller.
- **An abandoned period below a paid one**, reachable only by a direct edit of the rows: the document gives the open or next period and the engine plans it, and W3 refuses it (`ip_renewal.after_abandon`).
- **A row restored or imported under this application between W3's read and its create** is not in the history W3 judged. The next delivery judges it.
- **Condition of 064c-2:** the closure route checks the caller's access before it shows any of W5's answers, `history_unreadable` and `changed` included.
- Imported rows are another application's, so a right that holds one is unreadable until slice 4. No renewal row may be loaded before then.
- A person who creates a row through a flow looks like a person, and the row is ignored.
- `sprk_outcome` (a known value), `sprk_paidon` and `sprk_periodscovered` of a row that counts are taken as stored (#4395).
- **A reinstatement record that is moved to another right** is not found from the first one. Only administrators and the service role can change these records.
- Changing this application's Dataverse identity makes every right with renewal rows unreadable. The procedure for that is still to be written, before a customer relies on renewals.
- Not verified against a live Dataverse: the one query with about 200 to 400 ids under an `Or`, and how `createdonbehalfby` is set for each kind of impersonation.

## Draft PR text

> **feat(ip): one renewal history, read the same way by the facts, W3 and W5 (fact contract 1.7.0)**
>
> A right's renewal history now has one judge with two answers: these rows, or it cannot be read, because of these rows. The fact document, W3 and W5 use it.
>
> - Fact contract 1.7.0 (MINOR, agreed with rules-engine-r1): when the history cannot be read, `renewal` is absent and named in `unavailableFacts`; for the parent, its two last-paid facts are. `renewal: null` means only that no row counts.
> - W3 refuses with the final `ip_renewal.history_unreadable` and writes nothing. It corrects no row's right, design item or period number; it still restores dates and other engine values.
> - W5 gives the same code for its own row. A person's row stays `not_found`.
> - Rows a person created are ignored, as before.
>
> - `renewalInstruction.code` is `UNKNOWN` when a level holds an option value the BFF does not know (it was `ASK`). It decides nothing, as before; one warning names the right and the level.
>
> No registration, package, column, endpoint or setting. Rollback: the BFF alone; no stored data changes.
>
> Tests: one shared table of cases through both readers, the engine's planner over real documents, and an ArchTest that keeps the read and the judgement in one place. Notes: `projects/spaarke-ip-module-r1/notes/renewal-history.md`.
>
> 🤖 Generated with [Claude Code](https://claude.com/claude-code)
