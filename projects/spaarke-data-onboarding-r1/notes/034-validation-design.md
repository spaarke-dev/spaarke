# 034: map stage, validation stage and validation report (design)

> 2026-12-28. Design only: nothing is built. Read against the branch at 83fc23e01b. Nothing was built, run or measured for it.
> The constraints of POML 034 are numbered C1 to C40 in the order they stand in the file; section 8 names each one.
> Figures marked "estimate" are arithmetic, not measurements.

## 0. The design in short

- **Map** reads the raw rows of the last finished extract, applies one mapping version, and writes mapped rows under a name that holds its own run id. It decides nothing about Dataverse, except that it asks who the people of the users map are.
- **Validate** reads the rows of the last map run, runs a closed list of checks, writes which rows are accepted, and writes one report. Only a report that blocks nothing moves the batch from Staged to Validated.
- **A required check that is not built blocks.** The report names it under `notBuilt`.
- **The report's name holds its own hash.** A new report never replaces an older one.
- **Load reads the accepted rows through the same class that validate hashed them with.**
- **No real batch can be approved after the first slices, and that is correct.** The registry answers `RulesIncomplete` for all six R1 tables that have entries (`RecordInvariants.ClosedToLoads`), and `sprk_organization` has no entry. A table leaves that set in slice 4f of task 015. Until then the whole path is proven in tests, with test doubles for the missing checks.
- **Facts that do not exist before the approval** (slice 8): ruled by uac-r2, section 9, U1.

## 1. Slices

Each slice is its own pull request. Slices 1 to 3 are the smallest path from raw rows to an approvable report.
Paths: `JOB` = `src/server/services/Sprk.Onboarding.Job`, `SD` = `src/server/shared/Spaarke.Dataverse`, `BFF` = `src/server/api/Sprk.Bff.Api`, `JT` = `tests/unit/Sprk.Onboarding.Job.Tests`.

### Slice 1: runs, names and the check seam
**Delivers:** which run was the last of a stage; staged names that hold a run id; what a check is given.

| File | Change |
|---|---|
| `SD/Onboarding/ImportBatchStageRuns.cs` | `ReadLatestAsync(batchId, stage)` (section 2.5) |
| `JOB/Staging/StagingPaths.cs` | `MappedTable(runId, name)` = `m{runId:N}_{name}`; `MappingSummary` becomes replaceable |
| `JOB/Mapping/CodeLists/CodeListCounts.cs`, `UnmappedCodeValuesCheck.cs` | counts named by the map run |
| `JOB/Mapping/Users/UserMapCounts.cs`, `UnresolvedUsersCheck.cs` | the same |
| `JOB/Registry/IValidationCheck.cs` | `CheckAsync` takes a `ValidationContext` instead of the batch id |
| `JOB/Stages/NoopStage.cs` (`StageNames`) | `map`, `validate` |

**Tests, must fire:** the last run is Failed, Running or Queued; two runs, the older one finished; a run row that fits no attempt number; more rows than the cap; counts of an older map run are not read.
**Must not fire:** one finished run; a signal claim beside it (same job type) is not taken for a run.
**Needs:** nothing.

### Slice 2: the map stage
**Delivers:** mapped rows, counts, and a summary that says when the run is whole.

| File | Change |
|---|---|
| `JOB/Stages/Map/MapStage.cs` | new |
| `JOB/Stages/Map/MappedRowWriter.cs` | new: bounded parts, contiguous from 0, none empty (pattern: `ExtractWriter`) |
| `JOB/Stages/Map/MappingSummary.cs` | new: the summary and its reader |
| `JOB/OnboardingJobModule.cs` | `AddOnboardingValidation()` with `AddOnboardingStage<MapStage>("map")` |

**Tests, must fire:** the last extract is not finished; the row count differs from the summary; a code-list error stops the run before the first row and is in the summary; `ONBOARDING_USERS_UNDECIDED` leaves a summary with its cause; a crash before the summary leaves no summary for this run; no log line holds a planted value.
**Must not fire:** a complete run; a run without unmapped codes still writes its counts.
**Needs:** slice 1.

### Slice 3: validate, the report, and Validated
**Delivers:** the whole path with the checks that are ready: schema, code list, unresolved users, volume, trigger policy.

| File | Change |
|---|---|
| `JOB/Stages/Validate/ValidateStage.cs` | new: the steps of section 4 |
| `JOB/Stages/Validate/RequiredChecks.cs` | new: the closed list of section names (section 3.4) |
| `JOB/Stages/Validate/MappedRowReader.cs`, `AcceptedRows.cs` | new: section 2.4 |
| `JOB/Stages/Validate/ValidationReportWriter.cs`, `CanonicalJson.cs`, `RowsCsv.cs` | new: section 3 |
| `JOB/Stages/Validate/Checks/SchemaCheck.cs`, `VolumeCheck.cs` | new |
| `JOB/Stages/Validate/PolicyStep.cs` | new: section 4, step 7 |
| `JOB/Registry/QualityRules/RequiredRule.cs` | new: the first `IQualityRule`; none exists today |
| `JOB/Mapping/Users/OwnerAnswersClient.cs` | also returns `fallbackTeam` and `conferringColumns` (section 5) |
| `JOB/Staging/IStagingStore.cs` and its stores | a report by content hash; a text file written as a stream |
| `BFF/Services/Onboarding/OnboardingStagedReportReader.cs`, `tests/Spaarke.ArchTests/OnboardingStagedReportPathTests.cs` | the new report path. **In the same pull request as the job's side** |

**Tests, must fire:** every refusal of section 4; each member of section 3.1 missing; each defect class of these checks lands under its own check; a missing required check blocks; change, add or remove one accepted row and the table's hash changes; the cutoff changes the report hash; a batch changed during the run stays Staged; a batch team that the response does not state, or states with an unknown count.
**Must not fire:** warnings only reach Validated; the same inputs twice give the same bytes; a batch without a team states null twice.
**One end-to-end test** joins this slice's writer to `OnboardingApprovalService`'s reader over the same bytes, with doubles for the checks not built.
**Needs:** slices 1 and 2. The BFF part goes through the BFF deploy gate before the job writes the new name in an environment.

### Slice 4: parents and keys
**Delivers:** `ReferentialCheck` and `SourceKeyCheck` (`Checks/`), `KeyIndex.cs` (section 2.8).
- A parent is looked for in the batch by table and key, never by mapping entity (C30), then in Dataverse, one query per table and chunk.
- Two rows of one table with one source id are both rejected, also across entities (C29, `SourceKey.Comparer`).
- Two events with one number are rejected with `RecordNumberCheck.NumberDuplicateInBatchCode`, compared with `RecordNumberKey.Comparer` (C31).
- A rejected parent rejects its children, until nothing changes. The reason names the parent's key.
- An event that fills both deferred lookups is reported (C28).

**Tests, must fire:** orphan; parent only in another table; same id in two entities; a chain of three with the top rejected; numbers that differ in case or width only.
**Must not fire:** the parent exists only in Dataverse; the same id in two tables; an empty lookup.
**Needs:** slice 3.

**As built:** the children of rejected rows are rejected in one step after the last check (`ParentCascade`), so a later check plugs in by rejecting rows. An event with both deferred lookups is a warning. A rejected parent rejects its children also when Dataverse holds an older record of it. Only the reason `ONBOARDING_PARENT_REJECTED` names a parent's source id, and only in `rows.csv`; an orphan's reason names column and table. For slice 5: a `drop` is no rejection, so the step must take the survivor for repointed children. For slice 8: two matters or two projects with one number in a batch are not found here.

**Known limits of slice 4:** a child that names the old value of a row that is itself rejected is rejected as missing; a `matchOn` column that is not text ends the run as `ONBOARDING_PARENTS_UNDECIDED` (the descriptors hold no column types); a `matchOn` value shared by very many records holds them all in memory; more than about 2,000 values per query is untested (default 500); nothing judges a cycle of records (slice 8 says who does).
**For slice 5:** the writer refuses a row whose record another batch landed (`RowOwnedByOtherBatch`). Such rows have to be reported before the approval, or a delta is approved with rows the load refuses; decide it together with 037's update by record id.
**Decided by the owner (2026-12-29, D-ON-30):** an organization whose main contact is refused or missing loads without that contact, and the report lists it as a warning.

**D-ON-30 as built** (on master, PR #4910)**.** A lookup of a descriptor can be `optional`: `sprk_primarycontact1` and `sprk_primarycontact2` of the organization are, and no other.
- *The job refuses to start* when an optional lookup is not of the second pass, files the row, or stands on a table with record rules (uac-r2, 2026-12-29: the rules judge a row before it is known which parents are rejected). A new optional lookup on any table goes to uac-r2 first.
- *Which rows.* The parent is missing, more than one, or rejected by any check, the cascade included. A row that is loaded has a warning with the code that would reject it otherwise; its reason ends with "The row is loaded without it."
- *Decision list:* a line `without` with `column` and `from`. The accepted row has no such member, so the hash covers it, and an update leaves what the record has. Only a loaded row has such a line. A lookup that names a dropped contact moves to the row that stands for it, and is left out when that one is rejected.
- *Section `referential`:* `loadedWithout` has per table and column the number of `rows` and, in `withoutIt`, what follows for such a record. The words stand in the descriptor; every optional lookup has them.
- *Record rules.* They meet no optional lookup, because the job refuses that combination.
- *Known limits:* a main contact whose value does not fit the column, or whose mapping rule failed, still rejects the organization in the schema check. One filled by `user_ref` with a source user who cannot be taken does so too; that never goes unseen, because `unresolvedUsers` holds the whole batch until the users map is put right. A `required` rule on a main contact asks for a value in the source only, so such a row can still load without the contact. The load (037) reads the lines through `AcceptedRows` only and does not look for the parent again.

### Slice 5: dedupe
**Delivers:** `Checks/DedupeCheck.cs`, `Dedupe/DedupeKeyBuilder.cs`, and the actions `drop`, `repoint`, `match` and `skip` in the accepted rows.
- Within the source: flag, keep the first, or keep the last. The mapping has whole-row survivorship only; there is no merge by field.
- Against Dataverse: the same source key is an update and no duplicate. A dedupe-key match without a source key follows the rule: flag or skip.
- **`againstDataverse: update` on a key match blocks for now.** `BulkWriteRow` carries a source id and no record id, so the writer cannot update that record. Task 037 adds it (D-ON-28; section 9, O2).
- A match that ties a contact or an organization to an existing record blocks the rows whose access-giving column names it until a person confirms the match (slice 10); for a contact, `people` blocks besides (C38).

**Tests, must fire:** in-source duplicate contact; duplicate against an existing organization; a child of a dropped row names the survivor; two existing records match one row.
**Must not fire:** the same source key; a blank dedupe key matches nothing.
**Needs:** slice 4.

**As built:**
- The decisions are made once per map run (`Dedupe/DedupeDecisions.cs`); the parent checks, the record-number check, the cascade and the stage use the same ones.
- Key: folded text, punctuation as a space, a full stop kept inside an address and inside a text of one word (but not in initials: J.R. equals JR), and left out of a text with spaces; a blank part matches nothing. Lookups, secured columns and dates of unknown behaviour in a key block the batch.
- Key matches read the key columns, the state and the row version of every record of the table that has a value in them, page by page, and fold them in the job.
- **A dedupe key alone never decides access** (uac-r2, 2026-12-29). A row whose guarded lookup is moved by a key, or names a record tied by a key, holds the batch until a person confirms the pair (`ONBOARDING_MATCH_UNCONFIRMED`). Any key but the source id counts. Guarded: the access-giving columns of the owner-answers response, `RecordFilingLookups` and `OwnershipLookups`. The end of a chain is judged and both steps are listed. A `matchOn` value that a dropped row holds counts as moved, also when a standing row or a record holds it too; every such dropped row is listed. Moves in other columns are a warning.
- A dropped row that differs from the row that finally stands for it in Access Permission, the Secure flag or a guarded lookup holds the batch (`ONBOARDING_MATCH_UNCONFIRMED`, kind `differs`). `differsIn` of the pair in `toConfirm` names the columns; no value is named, and neither value is taken over. A survivor that dedupe refuses is not compared.
  - A guarded lookup is compared by the parent at the end of the chain. The same column and key on both sides is no difference. Two keys that end on one row or record are no difference, unless a dropped row has one of them, or one side reaches the row only through a record that a dedupe key ties to it.
  - A value on one side and blank on the other differs, also when one mapping entity does not fill the column. A parent that is not exactly one row or record differs. A guarded column that names no parent (a contact's id, a plain field) is compared by its value; a contact's id and a person's row are one when the row has that record by its source id.
- A dropped row with a record of its own by source key is listed and holds the batch (`ONBOARDING_DROPPED_ROW_HAS_RECORD`). What its dedupe keys find counts for the survivor: more than one record, or one that only a dropped row is tied to, refuses the survivor.
- A match with an inactive record is refused and listed (`ONBOARDING_RECORD_INACTIVE`). A row that stands for the dropped row it names as its parent is refused (`ONBOARDING_PARENT_IS_ITSELF`), also through a `matchOn` value that both hold.
- A row whose record another batch landed holds the batch until 037.
- Rate policy U4: inside `job-submission` in `RateLimitingModule`.

**Known limits of slice 5:** a matched row that another check rejects still holds the batch; the fold drops non-spacing marks, so some names in other scripts that differ only in such marks share a key; time and memory of the full read are not measured; a table's descriptor holds no Access Permission or Secure column today, so that comparison is tested at check level only.
**For task 037 and the load:** find the parent of a skipped row's children through `recordId` of its `skip` line; read `$parentby.*`; a `match` of kind `key` follows O2. The filing of the second pass is judged again there (`OwnerCheck`), and a row whose owner it would change is refused; the owner preview shows only the number of such rows (`filedInSecondPass`). Rule for that pass (uac-r2, 2026-12-29): the owner and Secure are both judged as they stand at that moment, before the lookup is written; a row whose owner would change, or that would become Secure, is refused with a code; an undecided answer writes nothing.

### Slice 6: quality rules and plausibility
**Delivers:** the `range`, `oneOf` and `dateOrder` rules in `JOB/Registry/QualityRules/`, `Checks/PlausibilityCheck.cs`, and the counts of rows that later passes load (documents that come from an email, documents under a document: staging plan B8 and B9).
**Tests, must fire:** a date order that is broken; a value out of range. **Must not fire:** a blank value under any rule but `required`; equal dates.
**Needs:** slice 3. It can be built beside slices 4 and 5.

**As built:** a broken rule is a warning, never a rejection (design.md 6.3); `required` stays with `schema` and rejects. `laterPasses` states null when no column of the mapping tells, and in `untold` the rows of the entities whose columns do not tell: today the `sprk_document` descriptor has no parent document and marks an email by its document type only. Slice 4f settles these columns with B8 and B9.

### Slice 7: owners and people
**Delivers:** `Checks/OwnerPreviewCheck.cs`, `Checks/PeopleCheck.cs` (section 5).
**Needs:** slices 4 and 5 (which parents are in the batch, which records matched).

**Decided before the build (2026-12-29; wins over section 5 where they differ):**

*Both checks*
- They judge every row that is loaded: a dropped or skipped row is not asked about and not counted. A row that another check rejects is still counted, because the rejection of children comes after every check; the section says so (`countsRejectedRows: true`).
- Two passes over a table: the first collects the distinct questions, the second counts and reports. Rows are never held.
- More distinct questions than `Validation:MaxAnswerCalls` calls hold (200 calls, for each check) stop the run before the first call: `ONBOARDING_TOO_MANY_QUESTIONS`. The collecting stops there, and the log says more than which numbers.
- Every owner-answers response of the run is compared with the first call's: status, team, count of people, columns. A difference ends the run with `ONBOARDING_BATCH_CHANGED`.

*Owners*
- The parents of a row are its lookups in `OwnershipLookups` that its create fills. A lookup that the descriptor marks `Deferred` is left out: the row is asked as the create asks it, also when that parent has a record, and the rows that fill such a lookup are counted besides in `filedInSecondPass`. Of the others, a parent that has a record in Dataverse (found there, or a batch row tied to a record) is asked with that record's id. One without is a batch parent, and the row is not asked about. A lookup of which only the Secure decision is taken makes no batch parent: a row with no other one stands under `decidedAtLoad`, and so does a row under a table that is not asked about.
- A row that itself takes a record found by a dedupe key is not asked about: an update never writes the owner. It has a line of its own (`existingRecord`).
- A parent that is not exactly one: the row is rejected by `referential`; here it stands under `parentUnknown` and is not asked about. An ownership column with a value that no descriptor makes a parent, or a regarding pair the job cannot read as ids, is never read as "names no parent": the row is rejected with `ONBOARDING_OWNER_UNDECIDED`.
- `Owned`: counted by team, or by the reason of the fallback team. `Secure`: a line of its own; slice 8 judges it. `Refused`: the row is rejected with `ONBOARDING_OWNER_REFUSED`, the route's code in the reason. `Undecided`: the section blocks with `ONBOARDING_OWNER_UNDECIDED` and the number of rows.
- Rows under a batch parent are counted by the outcome of the top row they hang from. A row whose parents lead to more than one top, or to a record and a batch row, stands under `severalParents`. No circle can form: the descriptor set refuses a cycle among the lookups that order the load. The section does not say who owns these rows: that is decided at the load.
- Rows without an acting user are counted by the staged creator code, only where the acting user would decide.

*People*
- Judged are the columns of `ConferringColumns` that the table's rows fill. For each: rows that name a user's contact (an id that the users map gave), rows that name another contact (a key, also one that `user_ref` gave), rows that name a record of another table.
- Each contact is asked about by the question that names it: a users-map entry as the map stage asked it, a parent key by source key (that of the row that stands for a dropped one). A users-map answer that names another person than the staged value blocks: `ONBOARDING_PERSON_CHANGED`, map again.
- A contact that is found neither by the route nor in the batch, though `referential` found a record, is undecided.
- A contact row of the batch that a dedupe key ties to a record is not "created by this batch"; it has a line of its own and is undecided (cause `tied-by-key`), also when the match is confirmed.
- `matchOn` on an access-giving column blocks, whatever list the column is on: `ONBOARDING_ACCESS_COLUMN_MATCHED`. So does a value in an access-giving column that no descriptor makes a lookup: `ONBOARDING_ACCESS_COLUMN_UNREADABLE`.
- `contact-linked` and `contact-inactive` reject the row: `ONBOARDING_PERSON_REFUSED`, the route's code in the reason, for the first with the hint to name the user in the users map. Undecided blocks with its causes: `ONBOARDING_PERSON_UNDECIDED`.
- A table whose access-giving columns are not known reads "not known"; `ownerAnswers` blocks for it.

**As built.** `Checks/OwnerPreviewCheck.cs` and `Checks/PeopleCheck.cs`.

*Section `owners`:* `countsRejectedRows`, `codes`, `undecided` (rows), `tables`. A table that is a key of `OwnershipLookups.ByTable` has `rows`, `rejected`, `findings`, then `teams` (team id: rows), `fallback` (reason: rows), `refused` (route code: rows), `secure`, `undecided`, `existingRecord`, `parentUnknown`, `decidedAtLoad`, `unreadable`, `underBatchParent` (the same nine members, for rows under a row of the batch), `severalParents`, `filedInSecondPass` (own rows and rows under a batch row), `noActingUser` (creator code, or `creator-not-mapped`: rows). Another table has `{"state":"not asked"}`.

*Section `people`:* `countsRejectedRows`, `codes`, `causes` (cause: undecided contacts named), `tables`. A table has `rows`, `rejected`, `findings`, `columns`, or reads `"not known"` or `{"state":"not asked"}`. A column is listed when a row fills it or the mapping fills it by `matchOn`: `rows`, `users`, `otherContacts`, `otherTables`, `createdByBatch`, `tiedByKey`, `externalAccessRemoved`, `externalAccessNotKnown`, `parentUnknown`, `refused` (route code: rows), `changed`, `undecided`, `matched`, `unreadable`.

*Settled in the build:*
- Every refusal of a contact rejects its row with `ONBOARDING_PERSON_REFUSED`, not only linked and inactive. `contact-not-found` for a parent key is judged by what the batch and `referential` found.
- A contact that the route does not find and `referential` did has the cause `record-incomplete`.
- An entry of a person who left is also asked about as itself; `contact-linked` there is `ONBOARDING_PERSON_CHANGED`.
- Half a regarding pair is an ownership column that cannot be read.

*Known limits:*
- A response of a call that gave none is compared with nothing; its questions are undecided, which blocks.
- A row whose record is found by its source key is asked about as a create; task 037 decides when it lifts that hold.
- No descriptor of today stages a regarding pair or a thread, loads an ownership parent that is not asked about, or makes a batch parent of a Secure-only lookup: those rules are met only by the tests.

### Slice 8: the record rules
**Delivers:** `Checks/InvariantCheck.cs`, `JOB/Stages/Rows/RowBinder.cs` (staged row to SDK values; the load uses it too), the job's fact loaders, and the field-mapping part of the report (`FilingParentFillSummary`).
- The registry is asked for each row's table. `RulesIncomplete` or `Unregistered` blocks and names the table.
- Loaders that exist: mapping plan, mapping parent, record-type table. **Loaders that do not exist:** `RecordNumberTaken`, `IntermediateRow`, `InheritedPermission`, `OwnerAnswer`, `OwnerTeamScope`. The load needs the same five, so each is written once.
- The report lists the reconcile-only rules of the contract's section 5 as "checked at verify".

**Tests, must fire:** a planted violation per registered check; a fact kind without a loader rejects; a table closed to loads blocks. **Must not fire:** a clean row of each table. One query per fact kind, table and chunk.
**Needs:** slices 4, 5 and 7, and the ruling on U1.

**Cut into three pull requests (2026-12-29):**
- **8a. Row values and double numbers.** `JOB/Stages/Rows/RowBinder.cs` and `BatchParentId.cs`; `SchemaCheck` uses the binder, so there is one conversion. A matter or project number twice in the batch rejects its rows (`invariant.I-11.number_duplicate_in_batch`).
- **8b. Record rules.** The registry with its loaders, `InvariantCheck`, the U1 tests, `checkedAtVerify`. uac-r2's one read.
- **8c. Field-mapping report, rule warnings, circles.**

8a and 8b are on master (PR #4886, merge commit ba511eff6d), and 8c (PR #4896, merge commit a1dd845f91).

**Rules of the field-mapping report and the circles (8c):**
- *Counts.* `FilingParentFill` comes from the judgement the check already makes: a nullable `Fill` on `DerivationResult` and `InvariantRowDecision`, additive. No decision, code or derived value changes. It is left out of `ToString`, never logged or serialized; the report takes it only through `FilingParentFillSummary`. The writer keeps filling from `DerivedValues` alone (test: a `Fill` without `DerivedValues` writes nothing). A rejected row may carry one, for the counts of refused rows.
- *Section `fieldMapping`:* rows by state and reason; targets by outcome; copies from a field-secured column by rule, source and target column; people and firms by column and table; refused rows by source column; `waitsForParent` (rows under a batch parent, in no other count); the engine's warnings per rule. Per table. Columns, rule ids, codes and counts, never a value.
- *Rules that will not do what they say,* by rule id, read once per source and target pair that a load can use: a Concat or Template rule that also reads an access column; two rules on one column with one execution order; a Copy rule without a source column, or with one the table does not have; a rule on a column that a load never fills.
- *Blocks:* more than one active profile for a pair; a rule on Access Permission of a document or communication that does not copy the filing parent's own; rules that could not be read. A profile that is not there is an answer.
- *Rules hash:* over every such pair, in a fixed order: the profile id or "no profile", and of each active rule its id, source and target field, both field types, mapping type, default value, expression and execution order. Secured flags are not in it. The report holds it. One function in `Stages/Rows/`, made from the same read whose rules are used, because 037 and 061 compare it.
- *Circles.* After the last table: rows of the batch that stand on a circle of filing lookups, deferred ones included, people and firms not. Every row on it is rejected with `ONBOARDING_FILING_CIRCLE` and listed; rows below follow through `ParentCascade`. Memory stays linear in the links.

**Rules of the binder (8a):**
- Input: the table, the staged values, the column metadata, the descriptor's lookups, and a function that finds a parent. Output: the bound columns, the batch parents apart, the deferred lookups apart, and refusals (column and code). It reads nothing, logs nothing, and never makes a reference by alternate key.
- Blank values are left out. `$` members and landing columns are not bound.
- A decimal, double or money column takes a decimal or a whole number; a whole-number column takes a whole decimal.
- A date-only column gets the day as written; a user-local column the moment in UTC; a time-zone-independent column the wall-clock value as written. A column whose behaviour the metadata does not state is refused, and so is a multi-select choice.
- A lookup to a row of the batch gives a `BatchParentId`, a type of its own without a conversion to `Guid` and without its number in `ToString`.

**8a as built.** `Stages/Rows/RowBinder.cs` and `BatchParentId.cs`.
- `RowBinder.Bind` gives the SDK values by column name (it makes no `Entity`: the census of record creates counts one), the batch parents, the deferred lookups, the mapped creator and the refusals. The caller hands over what each parent key names, by lookup column: a record, a batch row, or nothing (no parent, several, a dropped one); nothing is refused as `ONBOARDING_PARENT_MISSING`. A row with a refusal has no columns at all. Dedupe compares a date as the binder writes it: the time as written, the moment, or the day, by the column's behaviour. A `$error` member is a refusal with the map's code.
- `SchemaCheck` asks `RowBinder.Refusal`. A date is now judged on the value the column gets, so a column with a stated behaviour takes some values at the range limits that it refused before.
- A column that states no behaviour takes no date, in the binder and in the schema check. Dataverse states one for every date column.
- Record numbers are compared for matter, project and event. The number column is picked from the three shared constants by the table's name, because the shared column map may be read only by reviewed refusals; a test pins the two equal. The source-key check asks for the dedupe decisions itself, although its section stands before `dedupe`: a dropped or skipped row does not count, for events too (a skipped one counted before).

*Known limits of 8a:*
- A blank value is left out by the binder; the schema check still judges it (a blank in a number column is refused).
- How the bulk path takes a date-only or a time-zone-independent value was not tried against Dataverse. POML 037 says "any other column the moment"; a time-zone-independent column gets the time as written.
- A matter or project number takes an entry of the key index for each row that states one, about twice the 16 bytes of the hash.
- A row that another check rejects still counts for a shared number, so the other row with that number is rejected too.

**Rules of the record rules (8b; agreed with uac-r2, 2026-12-29):**
- *One rule list, two loader sets.* `RecordRuleRegistries` is the one registry module of the job, for validate and the load. It builds the registry over `RecordInvariants.Entries` twice: with every loader, and without exactly the loaders of `OwnerAnswer` and `OwnerTeamScope`. The second set is made from the first by type. It judges rows under a parent of the batch, and is used under `Stages/Validate` only.
- *Decided at the load.* Only one outcome of the second registry reads so: `invariant.I-6.owner_undecided` on `ownerid`. Every other refusal rejects the row; an accept ends the run. The closed list is 275, 300 and 310, and 260, 280, 290 and 320 as rules that wait. 260 is shown as "judged without its parent, judged again at the load".
- *At the load* every rule runs again on the whole row with its real parents. Nothing from validate counts there, and no owner answer from validate reaches it.
- *Secure.* A row is rejected with the shared Secure code when it is Secure, when a row of the batch above it is Secure, or when a record that it names is or stands under a Secure one. Lookups of the second pass count as the others do, whichever table is judged first. Each case has a line of its own.
- *Records beside a batch parent, and records in a lookup of the second pass.* The owner is asked for all records that the row names, without a creator. Secure and refused reject; no answer blocks; an owner is used for nothing and not shown.
- *Reserved units.* Four, each by name: Secure Record and Direct Messages from the job's settings without a default (the same values as the BFF's), External Collaborators and Spaarke Ontology Writer from the constants, pinned to the BFF's by a test. Each must resolve to exactly one unit, or the stage ends with a code that names the unit. A unit below a reserved one is reserved, and reserved comes before in scope. The stage also ends when the job's own unit is the root, is reserved, or is below a reserved one. An unknown team, a partial page or a chain of units not read to its end is undetermined.
- *Loaders.* A test holds every fact that the entries ask for to have a loader, with an explicit list of the missing ones: `IntermediateRow` today. That list is empty, and `InheritedPermission` walks the whole chain, before task 037 writes anything. A pair that names a work assignment is read as a top or is undetermined.
- *A number that Spaarke already has:* the finding says that it is already used, and nothing about the record.

**8b as built.** `Checks/InvariantCheck.cs`, `Stages/Rows/RecordRuleRegistries.cs`, `Stages/Rows/Facts/`, `Stages/Validate/OwnerAnswers.cs`.
- *Passes.* One over the tables with rules to collect the owner questions, one to judge, and one more over the tables in which a row follows a Secure row. The Secure state is spread after the last table over links held in memory (12 bytes for each lookup to a batch row), so the order of the tables does not matter. The first pass is the price for full calls: `owners` and `invariants` share the answers and the limit of calls of a run.
- *Section.* `codes` (what blocks), `secure`, and per table: `state` (`judged`, `closed`, `not registered`), `rows`, `judged`, `rejected`, `findings`, `updatesNotJudged`, `ownerUndecided`, `parentNeedsWalk`, `rowsDecidedAtLoad`, `decidedAtLoad` (`order`, `name`, `rows`, `state`).
- *The lines of `secure`:* `own` (the row says so), `record` (its one owner question), `recordBesides` (a record beside a batch parent), `secondPassRecord`, `parentInBatch`, `aboveInDataverse` (a batch row above it stands under a Secure record), `secondPass`. A row counts on one line.
- *Codes that block:* `ONBOARDING_TABLE_CLOSED`, `ONBOARDING_TABLE_NOT_REGISTERED`, `ONBOARDING_UPDATE_NOT_JUDGED`, `ONBOARDING_OWNER_UNDECIDED`, `ONBOARDING_ROW_NOT_BOUND` (rejects too), `invariant.registry.fault` (rejects too). *Codes that end the stage:* `ONBOARDING_RULE_FACTS_UNDECIDED`, `ONBOARDING_RULES_DISAGREE`, `ONBOARDING_OWN_UNIT_NOT_ALLOWED`, and one for each reserved unit.
- *Settings, without a default:* `Onboarding__ReservedUnits__SecureRecord` and `Onboarding__ReservedUnits__DirectMessages`. Without them the validate stage fails, and the log names the setting. The deployment templates do not set them yet.
- *`checkedAtVerify`* is a fixed list; a test holds it to section 5 of `invariant-registry-contract.md`.

*The judged row* carries the owner that the load would give it, and is never sent. The places are named in `OnboardingJobMessageGuardTests` (`InvariantCheck.BindOwnerToJudge`, `InvariantCheck.IsOwnerUndecided`) and in the owner and create census (`JudgedOnly`, `JudgedAndNeverSent`); uac-r2 agreed to them on 2026-12-29. A compiled scan in `OnboardingRecordRulesGuardTests` holds that the row goes to the registry and the owner rule only. The load's owner route (037) needs entries and a review of its own.

*Known limits of 8b:*
- Every table is closed or not registered today, so every batch blocks here until task 015 opens the tables.
- The shared loaders of the field mapping turn a failed read into undetermined: the rows are rejected, and the stage does not end.
- A row under a batch parent that names, beside it, only a record that decides no owner (a document's canonical document) can be refused for want of an owner source, because it is asked without a creator.
- Rows under a work assignment are rejected as undetermined: only matter and project are read as tops.
- The writer also refuses a source value that contradicts a derived one. That is no registered rule and shows at the load.
- The registry gives a row's first refusal only. A Secure row or record is reported, counted and handed down as Secure also when another rule refused the row first; a rule that fails blocks whatever the row is rejected for.
- The Secure Record owner team is the one owner team of the unit beside its default team; with none or several, the field mapping is undetermined.

**8c as built.** `Checks/FieldMappingCheck.cs`, `Checks/FilingCircles.cs`, `Stages/Validate/FieldMappingOfRun.cs`, `Stages/Rows/FieldMappingRules.cs`; in the shared project `Fill` on `DerivationResult` and `InvariantRowDecision`, `SourceTables` and `WhyNeverFilled` on `FieldMappingFromFilingParentDerivation`, and `ProfileId` on `MappingPlan`.
- *`Fill`* is set by the derivation and carried by the registry on an accepted and on a rejected decision. It is in no text and no JSON of either record, and takes no part in their equality. Only `Spaarke.Dataverse` can set it.
- *How the two checks share it.* `InvariantCheck` counts each judged row and hands the counts over at its end; `FieldMappingCheck`, the next section, takes them. They are given once, and only for the same map run and the same first owner answers. Without them the stage ends with `ONBOARDING_RULE_FACTS_UNDECIDED`.
- *Pairs.* Each table of the batch that is mapped from a filing parent, with each table that the shared judgment takes a source of, also when no row uses the pair. They are read once, before the first row is judged, through the plan loader that judges the rows.
- *Section.* `countsRejectedRows` (true: a row counts by what its mapping came to, also when another rule refuses it), `codes` and `blocks` (`code`, `table`, `source`, `rule`), `rulesHash`, `pairs` (`table`, `source`, `state`, `profile`, `activeRules`), `rules` (`table`, `source`, `rule`, `code`, `column`, `sourceColumn`, `reason`), and per table `judged`, `waitsForParent`, `notReached` (an earlier rule refused the row before its mapping), `rows`, `targets`, `securedCopies`, `peopleAndFirms`, `refused`, `warnings`. `judged` is the sum of `waitsForParent`, `notReached` and `rows`.
- *Codes of a rule:* `mapping_rule.reads_access_column`, `.same_order`, `.no_source_column`, `.source_column_missing`, `.never_filled` (with the reason a row would get), and `.inherited` for a rule that copies the filing parent's own Access Permission to a document or a communication: the record gets it by inheritance, so the rule is shown and does not block.
- *Codes that block:* `ONBOARDING_FIELD_MAPPING_PROFILES_NOT_UNIQUE`, `ONBOARDING_FIELD_MAPPING_SETS_ACCESS`, `ONBOARDING_FIELD_MAPPING_UNDECIDED`.
- *Hash.* SHA-256 in lower-case hex over the text form `field-mapping-rules/1`: each part in UTF-8 behind its length, no value apart from an empty one, the pairs in ordinal order, the rules by execution order and id. There is none when a pair is not told or has two profiles. A change of the form needs another number.
- *Circles.* Strongly connected rows over the links that Secure is followed over, without recursion. Each row on one gets `ONBOARDING_FILING_CIRCLE` on the first lookup that leads to a row of the same circle. *A row that is on a circle and Secure* keeps its Secure line and its count there, and is named for the circle too: the source has to put both right, and with one of the two the approver would find the other only at the next run. It counts once as rejected.

*Known limits of 8c:*
- A row that only a lookup of the second pass files counts as `loaded_mapping.no_parent`. What the second pass maps is for 037.
- Rows that are not judged (rejected by the schema check, not bound, updates, dropped, skipped) hold no links, so a circle through one is not listed as one. The rows under a rejected one follow through `ParentCascade`; an update blocks.
- A row on a circle also gets the line of `ParentCascade`, because its parent is rejected.
- A list shows 200 entries and its total, as every list of the report.
- A Copy from an access column shows under `targets` with its reason, not under `rules`. A Concat or Template placeholder that names a column the table does not have shows only as a warning of the engine, and warnings need a judged row.
- The hash is over the rules as the shared loader gives them: column names trimmed and in lower case.
- The profile of a pair whose source nothing in the batch uses blocks as the others do. That holds for an IP right or family as source too, whose rows no load takes before slice 4f of task 015; their rules are also in the hash.
- The search for circles takes some 25 bytes for each row while it lasts.
- The golden report holds the section of a batch without a mapped table.

**Decided by the main session:** a matter or project number that Spaarke already has rejects the row at validate, as the load would (8b). Rows on a circle of filing lookups are rejected and listed (8c). Rows under an event that Spaarke already has are rejected until task 037 brings the walk above an event; the section counts them on a line of their own (8b). A row that updates a record is not judged; it is counted and blocks until task 037.

### Slice 9: checks of the environment
**Delivers:** the role check and the list of automations (sections 1.1 and 3.4).
**Needs:** task 021's one derivation of the needed privileges.

**As built (2026-12-29, agreed with uac-r2).** Both sections give `state`: `passed`, `gaps` or `could not be checked`. A question without a whole answer is never "nothing found". They hold no batch back; 037 asks again directly before the first write and refuses on any other state than `passed`.

`environment.role` (`RoleCheck`)
- The rules are one file, `config/onboarding-migration-role.json`, that the role scripts and the job both read. Both refuse on a missing or unknown field and both give the file's hash (`rulesHash`). A change of the file is uac-r2's decision; the values are pinned in the Pester tests and in `MigrationRolePlanTests`.
- Roles are compared by their root role, their route and their business unit, and what the identity can do must count from its own unit; `-VerifyRoles` compares the unit too. A team other than the default team of the identity's own unit is a gap by itself.
- What the identity can do over all its roles is asked by name: Create, Write, Assign, Delete and Share on every table the job writes, Read of the whole table where the job needs it, and every bypass privilege. Dataverse leaves out what is not held, so the planned rights in the answer prove that it is whole.

`environment.automations` (`AutomationCheck`)
- Listed: active plug-in steps on Create, Update and their bulk messages for the batch's tables or for every table; active classic workflows that start by themselves; business rules that run on the server; process flows; every active cloud flow of a solution by name, with "which table starts it: not read" (other flows are not in the table that is read, and the section says so); an active process of an unknown category, as an item of its own. Items and flows stand by id, all of them.
- A step is Microsoft's only when its assembly's name, public key and managed state all say so. Microsoft's are counted. Every other item needs a disposition in the mapping (`automations.items`, by id) for its present fingerprint: `harmless` with a reason, or `deferred` with a reason, what is done later and by which step. `suppressed` does not exist for an item.
- `automations.cloudFlows: suppressed` covers all cloud flows together. Every writer of the batch's rows must suppress them (`LoadWriters`); a writer that does not is a gap for its tables, whatever the mapping says and also when no flow is listed. A new pass that writes loaded rows is a line of that list first (`LoadWriterCensusTests`).
- Of `workflow` only a fixed list of descriptive columns is read. Per table the audit switch, the number of audited columns, the calculated and rollup columns and the published duplicate rules (or "not read") are facts without a disposition.

### Slice 10: a person confirms a match
**Design agreed with uac-r2 on 2026-12-30.** These rules win over section 6 and U2 where they differ. Two pull requests: 10a (shared contract, routes, Decision Record, person-answers form), 10b (the job). 10a is live before a job with 10b runs anywhere.

**Kinds.** `record`: a source row and an existing record that only a dedupe key ties. `moved`: a dropped row and the row that stands for it. `differs`: the same two rows, when they differ in Access Permission, Secure or a guarded lookup. One pair can be `moved` and `differs`; the kinds are part of what is confirmed, so a pair that gets another kind needs a new confirmation.

**The pairs file.** Validate writes `{batchId}/reports/pairs-{sha256}.json`: batch, map run, mapping version and mapping hash, and per pair the kinds, the table, both ids, the rule, the compared columns with both rows' values, and one display name. It replaces the values in the body of U2.1. The BFF reads it through the class that reads the report, as a second named read with the same checks; no other read of staging exists. Its hash is taken from the validate run's own row (`sprk_result`), and the batch and map run in it are compared with the batch and its last finished map run. The mapping version is not compared there: a batch gets one only when it becomes Validated. The job's question states mapping version and hash, and both must equal the confirmed ones. The file has at most 4 MB (`MatchPairs.MaxFileBytes`); 10b writes no larger one. It stays in staging, goes with the batch's staged rows, and no value of it is logged or put in an error.

**What can be confirmed.**
- The values of a row that is Secure or stands under a Secure record or row are not written, and its pair cannot be confirmed. Not decided counts as Secure.
- A pair whose left-out row is Secure or more restricted than the row or record that would stand for it cannot be confirmed; the mapping or the source is corrected. Not known on either side: not confirmable. The other way round it can be.
- Two records for one row, or two rows on one record: nothing to confirm.
- This is judged when a person confirms, when the job uses the answer, and again at the load.

**Who.** The approval's filter, and the caller's own Read on the batch. Never the creator, the stager or the person of a stage run, whatever the four-eyes setting; an unknown one refuses. A caller flagged external gets nothing from either route. The person sees both sides; the record is read as the person. A column they cannot read is "not readable", never blank, and the pair cannot be confirmed by them; the source row's value beside it and the row's name are not shown either. A record that is missing, inactive or not readable is one answer with one code, without the row's values and the record's id. The record's level for the comparison above is read by the application; blank counts as Standard only when that read is proven. A guarded lookup shows a source key or an id, not a name.

**The confirmation.** At most 50 named pairs a call, only while Staged; there is no "confirm all". Each pair is decided and answered on its own. The caller sends the hash of what was shown; the server makes it anew and refuses a pair that differs. The pair hash covers batch, map run, mapping, kinds, table, both ids and each compared column of both sides, in one text form per column type; a difference in form can only refuse. One Decision Record per pair (`onboarding.match.confirm`), owned and visible as the approval's, without a value.

**It counts** for that map run only, and is void when the mapping or either side changes. Person-answers gets the form `match`. It answers true only for a record that the application wrote, that is not reversed, whose facts equal the question, and whose person is no stager at that moment. Whoever starts a later stage loses their own confirmations; the guide says so. An answer that is left out counts as false. An older BFF refuses a call that has a `match` entry, so the job asks about matches in calls of their own, and judges the bars again when it uses a true answer.

**The report.** Confirmed pairs are listed in `sections.dedupe`. A member `forTheApprover` has, per table and each on its own line, `otherContacts`, `otherTables`, `externalAccessNotKnown`, `decidedAtLoad`, `underBatchParent`, `severalParents`, `filedInSecondPass` and the number of confirmed pairs; no total replaces them.

**As built in 10b.** `DedupeCheck` goes over the rows twice: first to find the pairs, then to report. `MatchSides` reads the facts and values of both sides; every fact is exact or "not known". `MatchConfirmations` makes the pairs, asks the BFF about those that can be confirmed, and gives the file. `ValidateStage` stores the file and notes its hash on the run; a run that cannot note it ends without a report. A lookup is shown by the parent's source id or the record's id only. `forTheApprover` has one more line, `rulesDecidedAtLoad`, from the record rules. The file takes 1,000 pairs and keeps those still to confirm first. At most 10,000 pairs of a run are judged.

**What stands above a side** is every row that has the key it names, also a dropped or skipped one. The level is that of the parent alone; when another row with the key is stricter, or its level is not known, the side's level is not known. The parent is shown by the loaded row with the key, else by the row that was left out for it, else by the record. A pair with a column that states something no value can be shown for cannot be confirmed (`valuesNotKnown`) and is not in the file. Rows that share a source id are in no pair. A side with a record of its own by its source id, or more than 100 steps under the top, is not known.

**Open:** the `match` answer does not say whether a matched contact is linked, inactive or without external access. Until it does, `people` holds back a batch that gives such a contact access; uac-r2 is asked before that changes.

### 1.1 What belongs to another task

| Subject | Task | What the report carries, and why |
|---|---|---|
| The role equals the derived set (C21, C23) | 021 (derivation, scripts), 022 (live proof), 037 (refusal) | Its result and the list of gaps. A role can change after the approval, so a result in a hashed report proves nothing at the load: 037 must ask again. The POML says "before Load", not "before Validated". |
| Automations and their disposition (C22) | 034 lists, 037 refuses, 066 and 080 decide | The inventory and what has no disposition. Same reason. |
| Rules for IP rights (C19, C20) | 070 | Nothing. The IP tables have no descriptor, so no mapping can target them, and the registry answers `RulesIncomplete` for them. |
| Crosswalk sign-off | 054 | Its own section, through the check seam. |
| Opening the tables to loads | 015, slice 4f | The blocking line per table. |
| Moving a Validated batch back to Staged | 042 | Nothing (section 2.6). |

`environment.role` and `environment.automations` do not hold back Validated, whatever they say; 037 must refuse a load without a fresh answer. They are the only two required sections that do not block, and the report says so in words.

## 2. Decisions left open

### 2.1 The report's name on a re-run (C4, C11)
**Decision:** `{batchId}/reports/validation-{sha256}.json`, create-only. The BFF builds the name from the batch id and the batch's own `sprk_reporthash`, after checking that the hash is 64 lower-case hex characters. The size cap and the hash comparison stay.
**Why:** the same inputs give the same name, so a repeat writes nothing new. Different inputs give another name, so nothing is replaced. A report that was approved stays readable.
**Rejected:** a superseding write of `validation.json` (an approved report could be replaced); a name with the run id (the BFF would have to find the run, and the same inputs would give several files).
**A blocked run** has no hash on the batch. It also writes `validation-latest.json`, which may be replaced: validate run id, report hash, blocked or not, names of the blocking checks. It is for people and the operator route. **No decision reads it.**
`StagingReportName.Validation` leaves the enum, so nobody writes the old name.

### 2.2 Row positions and parts (C27, C28)
**Decision:** the map stage writes parts of at most `ExtractRowsPerPart` rows, contiguous from 0, none empty. The mapping summary states the parts and rows of each table. A position is (part, row in the part from 1). A finding holds table, position and source id.
**Why:** the store cannot list parts. A stated count lets every check read part by part and notice a missing part.
Rows of several entities into one table follow each other in the plan's order, so positions are the same on every run over the same raw rows.

### 2.3 Counts named by run (C35)
**Decision:** `code_list_values` and `user_ref_values` become `m{mapRunId:N}_code_list_values` and `m{mapRunId:N}_user_ref_values`. `WriteAsync` and the two checks take the run id.
**Blank codes** are counted as a separate number per list ("blank"), never as an unmapped value: a blank needs no line in the map, and the approver should still see how many there are.
`WriteAsync` is never called after a Prepare error. The names are no tables to check or load: a check asks the context for the load plan's tables, never the store.

### 2.4 What is stored for the load (C15)
**Decision:** mapped rows are never copied or changed. Validate writes one **decision list** per table beside them. One class, `AcceptedRows`, joins the two as a stream. Validate hashes what the class gives; the load reads what the class gives.

A line of the decision list, only for a row that is not simply accepted:

| Member | Meaning |
|---|---|
| `part`, `row` | the position |
| `action` | `reject`, `drop` (lost a dedupe), `skip` (the record exists), `match` |
| `recordId`, `rowVersion` | the matched record, with `skip` and `match` |
| `kind`, `rule` | with `match`: `sourceKey`, `anotherBatch` or `key`; the rule's name only with `key` |
| `column`, `from`, `to` | on a line with action `repoint`: a parent key that now names the survivor |
| `by` | on a `repoint` of a `matchOn` lookup: `sprk_sourceid`, since `to` is then a source id |

- Name: `d{first 32 hex characters of the list's SHA-256}_{table}`. The report states the full hash. The same list written again is the same bytes.
- **Content hash per table:** SHA-256 over the accepted rows in order (part, row). Per row: length-prefixed source id, action, matched record id, then every member of the mapped row by ordinal name with its type and value, after repointing. The reserved members are in it: the load reads them too.
- The hash also covers the table's row count. Change, add, remove or move a row and it differs.

**Rejected:** a full copy of the accepted rows. It doubles the storage and the writing of 2.4 to 2.8 million rows, and a copy can differ from its source.

**The mapped row:** the target columns, plus reserved names that start with `$`, which no Dataverse column can have:

| Name | Holds |
|---|---|
| `$entity`, `$set`, `$row` | mapping entity, source set, source row number |
| `$user.{column}` | the source value that `user_ref` was given |
| `$userkind.{column}` | `contact` (an id) or `parent` (a key) (C1) |
| `$creator`, `$creatorid`, `$creatorcode` | the source value of `users.creators`, the user id it gave, and the code when it gave none |
| `$rule.{column}` | the detail of the rule, only when it depends on the row (a crosswalk entry) |
| `$error.{column}` | code of a field that could not be mapped |
| `$parentby.{column}` | accepted row only: a `matchOn` lookup that now names its parent by source id; the load must read it |

Which rule and source columns made a field follows from the mapping version and `$entity`; task 038 derives it. Only a detail that depends on the row is stored (`$rule.{column}`).

### 2.5 The last extract is finished (C25, C26, C33)
**Decision:** `ReadLatestAsync(batchId, stage)` reads the batch's run rows of the stage, without signal claims, at most 500. For each attempt number from 1 it computes `RunIdFor(batch, stage, attempt)` and finds the row. The highest number is the last run.
It refuses (`ONBOARDING_STAGE_RUNS_UNCLEAR`) when a row fits no attempt number, when a number is missing below the highest, or when there are more rows than the cap.
**Why not the newest `createdon`:** the attempt number is what the server counted; a time is not an order. **Why not the batch's status:** Staged says an extract once finished, not that the last one did.
The rows may be used only when the last extract is Completed **and** `ExtractSummary.RunId` is its id. The same rule holds for map.

### 2.6 What Failed, Staged and "cannot reach Validated" mean (C18)

| What happened | Report | Run | Batch |
|---|---|---|---|
| The rows cannot be trusted (count differs, summary missing, last extract not finished) | none | Failed, own code | Staged |
| The map stopped at a code list or an undecided user | none from map; validate then writes one that blocks | map Failed, own code | Staged |
| A check blocks, or the policy is missing or not valid | written, `blocked: true` | Failed, `ONBOARDING_VALIDATION_BLOCKED` | Staged |
| The batch changed during the run | written, never used | Failed, `ONBOARDING_BATCH_CHANGED`, may be started again | as the other writer left it |
| A fault or a timeout | none | Failed, `ONBOARDING_STAGE_FAILED` or `_CANCELLED` | Staged |
| Nothing blocks | written | Completed | Validated |

- **Map and validate never move a batch to Failed.** Failed leads only to Loading, and the policy request can be changed only in Draft or Staged.
- **Map and validate accept Staged only.** The answer routes serve Staged and Loading batches, so a Validated batch could get no owner answers. A batch that is Validated goes back to Staged through task 042's start, with the person who starts it.
- The run ends Failed for a blocked batch so that nobody reads "Completed" as "may be approved". Alternative: Completed with a flag. It needs a new column or a second read.

### 2.7 How the runs are tied together
The mapping summary holds `mapRunId`, `extractRunId`, mapping version and the definition's hash, and per table and entity: rows in, filtered out, mapped, with a field error, parts. On a stop it holds the code, and the code-list errors by list, target and reason, or the users cause, or each entity's missing set and columns.
The report holds `extractRunId` and `mapRunId`. It holds **no** validate run id and no time: these would make two equal runs differ. Which validate run wrote a report is in `validation-latest.json` and the logs.
**The mapping version** is the one the map run used. The batch pins none before Validated, so the map takes the newest version, as extract does. When the newest version reads a set or column that the extract did not take, the map refuses with `ONBOARDING_EXTRACT_OUTDATED`: extract again. A version saved after the map run changes nothing; the report says which one was used.

### 2.8 Memory and time for Mid (NFR-03: stages 2 to 4 within 1 hour)
The job's container has 2 cores and 4 GiB by default. Rows are never held; the following is.

| Held in memory | Estimate for 2.8 million rows |
|---|---|
| `KeyIndex`: 16 bytes of a hash of table and folded source id, plus the position | about 100 to 200 MB |
| Dedupe keys: the same, for tables with a dedupe rule | up to the same again |
| Decisions: 40 bytes each | 110 MB when every row has one |
| Report lists | bounded (section 3.3) |

Two keys with one 16-byte hash would be seen as a duplicate and reject both rows: wrong, but never a wrong load. Before a rejection the two ids are read again and compared.

**Passes over the mapped rows:** 1. keys, schema, rules, volume; 2. parents and dedupe; 3. record rules and owners; 4. hash and `rows.csv`. One pass has to read and unpack about 2.8 million rows; at 50,000 rows a second that is about 1 minute (estimate).
**The costly part is Dataverse.** With chunks of 500 rows, 2.8 million rows are 5,600 chunks. At 5 queries each and 150 ms, one after another, that is about 70 minutes (estimate). So:
- options `Validation:DataverseChunkSize` (500) and `Validation:DataverseParallelism` (4), read at start like the others;
- facts that repeat (a parent, a rule set) are kept for the run;
- the owner preview has its own limit (section 5).

**Limits that stop the run instead of the machine:** more than `Validation:MaxRowsPerBatch` (10 million) mapped rows stops with `ONBOARDING_BATCH_TOO_LARGE`. Large (about 5 times Mid) needs a measured setting. Time is measured in 039 and 066, not here.

## 3. The report

### 3.1 Top-level members

| Member | Type | Source |
|---|---|---|
| `schemaVersion` | number, 1 | constant |
| `batchId` | text, GUID in "D" form | the run's arguments |
| `extractRunId`, `mapRunId` | text, GUID "D" | the two summaries |
| `mappingVersion` | number | mapping summary |
| `mappingHash` | text, SHA-256 | mapping summary, compared with the version read |
| `blocked` | true or false | section 3.4 |
| `blockingChecks` | list of text, ordinal order | the same |
| `notBuilt` | list of text | required checks that are not registered |
| `notRun` | object: section name to reason | C37 |
| `triggerPolicyHash` | text, or null when `blocked` | `TriggerPolicy.Hash` of the canonical policy. **Read by the approval** |
| `fallbackTeam` | text GUID "D", or null | the owner-answers response, compared with the batch. **Read by the approval** |
| `fallbackTeamPeople` | whole number, or null | the same response. **Read by the approval** |
| `tables` | object by table | per table: `in`, `filtered`, `mapped`, `rejected`, `dropped`, `skipped`, `warned`, `accepted`, `creates`, `updates`, `mappedTable`, `decisionsTable`, `decisionsSha256`, `contentSha256`, `live`, `baselined`, `dontMonitor` |
| `sections` | object by section name | section 3.4 |
| `profile` | object by section name | `profile.json`, copied (C10) |
| `checkedAtVerify` | list of text | the reconcile-only rules |
| `rowsCsv` | object: `name`, `sha256`, `rows` | section 3.5 |

`fallbackTeam` and `fallbackTeamPeople` are **always** members, also for a batch without a team. `null` people beside a team only stands in a blocked report.
The five parts of FR-09 are found here: counts in and out (`tables`), rejected and warned rows (`sections`, `rowsCsv`), unmapped values (`sections.unmappedCodeValues`), dedupe decisions (`sections.dedupe`), control totals (`sections.volume`).

### 3.2 Canonical bytes and hash
UTF-8 without a byte order mark; no white space; members in ordinal order at every level; whole numbers without a decimal point; lists in a stated order (table, part, row, code); GUIDs lower case in "D" form; no time, no machine name, no validate run id.
**`sprk_reporthash` = SHA-256 of exactly the stored bytes, lower-case hex.** The BFF hashes the file as it is and never writes it again from parsed JSON.

### 3.3 Size
The BFF reads at most 4 MiB by default (`MaxReportBytes`, highest setting 32 MiB). The job has the same limit as an option and refuses a larger report with `ONBOARDING_REPORT_TOO_LARGE` before the batch moves.
- A list in a section holds at most 200 entries, with `total`. The full list is in `rows.csv` or in staging. What decides an approval is always counted in full.
- A profile section over 512 KiB is not copied. Its place holds `omitted`, `bytes` and `sha256`. The `generic` section can reach this, because it holds up to 200 values per column. Decided so (section 9, M1).

### 3.4 Sections and the closed list of required checks

| Section | Check | Slice | Blocks when |
|---|---|---|---|
| `schema` | type, length, range, choice, `required` rule | 3 | a rejected row in an all-or-nothing table |
| `unmappedCodeValues` | exists (033) | 3 | `unmapped: reject` |
| `unresolvedUsers` | exists (035), with guests (C40) | 3 | an undecided entry |
| `volume` | rows in = filtered + mapped, per entity; against the profile; the rows the extract could not read, listed by set, row number and code | 3 | a difference; an unreadable row of a set that an all-or-nothing table reads |
| `triggerPolicy` | section 4, step 7 | 3 | missing or not valid |
| `referential` | parents | 4 | as `schema` |
| `sourceKeys` | ids and numbers used twice | 4 | as `schema` |
| `dedupe` | within the source, against Dataverse | 5 | a flagged row in an all-or-nothing table; an `update` match |
| `plausibility` | rules of the mapping except `required`; `laterPasses` counts rows left to a later pass | 6 | never: warnings (design.md 6.3) |
| `owners` | owner preview | 7 | section 5 |
| `people` | people preview, access-giving columns | 7 | section 5 |
| `invariants` | the registry | 8 | a closed table; as `schema` |
| `fieldMapping` | C24 | 8 | an access-giving target that cannot be judged |
| `environment.role`, `environment.automations` | section 1.1 | 9 | never here; 037 refuses |

`RequiredChecks` holds these names. A name without a registered check goes to `notBuilt` and blocks (the two environment lines excepted). A registered check that is not in the list blocks as well, so a new check cannot be added half.
**A rejected row in a table that is not all-or-nothing does not block.** The row is left out and listed. A check that finds rows it could not judge rejects them; it never accepts them.
**After `ONBOARDING_USERS_UNDECIDED`** the map wrote no rows. `unresolvedUsers` shows the causes, every section that needs rows is in `notRun` with that reason, and the report blocks. A section missing for any other reason stops the stage without a report.

### 3.5 rows.csv
One line per rejected or warned row and check: `table,part,row,source_id,check,severity,code,reason`. UTF-8, lines end with LF, every cell quoted, quotes doubled, order: table, part, row, check, code.
- Name `rows-{sha256}.csv`, beside the report. Its hash and row count are in the report, so the approval covers it.
- A cell that starts with `=`, `+`, `-`, `@`, a tab or a carriage return gets a leading apostrophe, so that a spreadsheet does not read it as a formula.
- `reason` names columns and codes. It holds no row value. The source id is there because the constraint asks for it; the file stays in staging.
- It is written as a stream, so the store needs one new member (`PutTextFileAsync`).

## 4. The validate stage, step by step

| # | Reads | Conditioned on | Refuses with |
|---|---|---|---|
| 1 | The run (`StageRunner`) | the run's own row version | the runner's codes |
| 2 | The batch in **one** read: status, `sprk_triggerpolicyrequest`, the fallback-team columns, row version **V** | nothing yet | `ONBOARDING_BATCH_NOT_FOUND`; not Staged: `ONBOARDING_BATCH_WRONG_STATE` |
| 3 | Column permissions of the secured columns that read empty (`ColumnReadProof`) | - | not proven: `ONBOARDING_BATCH_COLUMN_UNREADABLE`. "Not proven" is never taken for "empty" |
| 4 | The last extract run and the last map run | read after V | `ONBOARDING_STAGE_RUNS_UNCLEAR`, `ONBOARDING_EXTRACT_NOT_FINISHED`, `ONBOARDING_MAP_NOT_FINISHED` |
| 5 | Extract summary, mapping summary, profile | each names the run of step 4 | `ONBOARDING_EXTRACT_SUMMARY_MISSING`, `ONBOARDING_MAP_SUMMARY_MISSING`, `ONBOARDING_PROFILE_OUTDATED` |
| 6 | The mapping version of the map run | its hash equals the summary's | `ONBOARDING_MAPPING_MISSING`, `ONBOARDING_MAPPING_INVALID` |
| 7 | The policy request (from step 2): `TriggerPolicyRequest.Parse`, then the presets or the validator over `TriggerPolicyColumnCatalog` | V | goes to the report and blocks: `ONBOARDING_TRIGGER_POLICY_MISSING`, `ONBOARDING_TRIGGER_POLICY_INVALID` |
| 8 | First owner-answers call (section 5) | the response says `staged` | goes to the report and blocks: `ONBOARDING_FALLBACK_TEAM_UNCHECKED`, `ONBOARDING_CONFERRING_COLUMNS_UNKNOWN` |
| 9 | Mapped rows, part by part | parts and rows equal the mapping summary | `ONBOARDING_STAGED_ROWS_DIFFER` |
| 10 | The checks, in the order of section 3.4; Dataverse reads per table and chunk | - | goes to the report |
| 11 | Accepted rows: decision lists written, hashes, live / baselined / Don't Monitor counts (`IsLive`, `DecideDontMonitorStamp`) | - | - |
| 12 | `rows.csv`, then the report, then `validation-latest.json` | the size cap | `ONBOARDING_REPORT_TOO_LARGE` |
| 13 | Blocked: end | - | `ONBOARDING_VALIDATION_BLOCKED` |
| 14 | The last extract and map run again | the same ids as in step 4 | `ONBOARDING_BATCH_CHANGED` |
| 15 | Move Staged to Validated with `sprk_mappingversion`, `sprk_reporthash`, `sprk_triggerpolicy` in **one** write | **V**, through the snapshot overload of `TransitionAsync` (C32) | lost: `ONBOARDING_BATCH_CHANGED`; the batch stays as it is |

- Step 2 comes first: whatever changes on the batch afterwards makes step 15 fail. That covers a new policy request, another team, and a start by task 042, which writes the batch before it starts a run. Step 14 covers a start that does not.
- A blocked batch gets no `sprk_triggerpolicy`.
- Codes in this table that are not in `StageCodes` or `ImportBatchStore` today are new. They are added to `StageCodes` in the slice that first uses them.
- **Logs** hold batch id, run id, table, section name, code and counts. A `CodeListError` is never logged, and no reason text is.

**The map stage** does steps 1, 2 (status and V) and 4 (extract only), then: the newest mapping version, `CodeListTranslator.PrepareAsync`, `UsersMapResolver.PrepareAsync`, the rows, `CodeListCounts.WriteAsync`, `UserMapCounts.WriteAsync`, and the summary last. No row is used before the extract's stream has ended for its set: rows go to parts at once, but the summary, without which nobody reads them, is written only when all counts agree (C34). Error rows of the extract with code `json-rest-unread` or `row-count-differs` block in `volume`.

## 5. Owner preview and people preview

**The job's client.** `AskAsync` returns the answers only. It gets a second result for owner-answers: the team (`ReadFallbackTeam`) and the conferring columns per table (`ReadConferringColumns`), each read with the shared contract. When two responses of one run differ in team, count or columns, the run ends with `ONBOARDING_BATCH_CHANGED`.

**First call, always:** one question per table of the batch that `OwnershipLookups.ByTable` holds, with no parent and no acting user. The response states a table's columns only when the table is asked about, and the team only when something is asked. A batch that holds only organizations asks about the first table of that list, so the team is still stated. These answers are not counted as rows. At most one call.

**Which rows are asked about:**

| Row | Asked | Counted under |
|---|---|---|
| Names no parent | yes, with its mapped creator | team, or refusal code |
| Every parent it names is in Dataverse | yes | the same |
| A parent is in this batch | no: it has no id yet | the batch parent it hangs from, up to the top |
| A message in a thread | no: the shared rule does not ask | "decided at the load" |

Equal questions are asked once: a question holds no row. A row under a batch parent that is itself refused falls with its parent (slice 4).
**The report counts** per table: rows per team, rows the fallback team would own by reason (`no_owner_source`, `acting_user_refused`), refusals by code, Secure rows, rows under a batch parent, rows without an acting user by the creator codes. Communications have their own lines by reason: they take no fallback team.

**People preview** (person-answers): every distinct contact key that a `parent_key` rule puts in an access-giving column.

| Answer | Effect |
|---|---|
| resolved | counted; `externalAccessRemoved` true and "not known" on lines of their own |
| `contact-not-found`, and the contact is in the batch | counted as "created by this batch" |
| `contact-not-found`, and it is not | the referential check rejects the row |
| `contact-linked` | the row is refused, with the hint to name the user in the users map |
| `contact-inactive` | the row is refused |
| undecided | blocks, with its cause |

Per access-giving column the report counts rows that name a user's contact and rows that name another contact, apart (`$userkind`).
**A gap:** the route takes a user name or a contact's source key. A contact that a dedupe rule matched may have no source key, so it cannot be asked about. Such a match blocks (C38) until slice 10.

**What blocks:** no usable response; no list of columns for a table; an undecided answer; a `matchOn` rule on a column that only the environment adds to the list; the batch has a team and the response states none, another one, no count, or a count below 1. The reason reads: "The chosen team is not allowed, has nobody in it, or could not be checked." A refused row is a rejected row: it blocks only in an all-or-nothing table.

**How many calls.** A call holds 200 questions. The policy of both routes (`job-submission`) allows 10 calls a minute for one caller, and both routes share it.

| Distinct questions | Calls | Shortest time |
|---|---|---|
| 2,000 | 10 | 1 minute |
| 20,000 | 100 | 10 minutes |
| 100,000 | 500 | 50 minutes |

A first load asks little: tops name no parent, so their questions differ by creator only, and rows below them are not asked about. A delta under many existing parents asks a lot. So: `Validation:MaxAnswerCalls` (200) stops with `ONBOARDING_TOO_MANY_QUESTIONS`, and the number is in the message. Asking in parallel does not help while the policy stands. A higher limit for this one application is question U4.

## 6. A person confirms a match by name or email (proposal, for uac-r2 to judge)

**The rule** (uac-r2, 2026-12-27): such a match never decides access. A row uses it for an access-giving column only when a person confirmed that exact pair for this batch, with who and when stored, and the route is asked again at the load. A match by the stored source key needs none.

**What is confirmed.** One pair: batch, table (contact or organization), source id of the row, id of the record, and the **match hash**: SHA-256 of the row's dedupe-key values and the record's values of the same columns, as compared.

**Where it is stored.** One Decision Record per pair, written by the BFF: append-only, with the person and the time. Its key is made from the five values above, so a repeat returns the record that exists. No new table and no new column.

**Who may give it.** A person whom the batch's approval filter admits, and not the person who staged the batch. The person may be the one who approves later: both are the check on the stager. The BFF reads the person from their own token, never from the body.

**Route.** `POST /api/onboarding/batches/{batchId}/match-confirmations`, up to 50 pairs, while the batch is Staged. The server reads the record itself, with the person's own access, and computes its side of the hash; a pair whose record is missing, inactive or cannot be read is refused.

**How the job learns of it.** Not by reading Decision Records: that needs a new right for the import identity. The person-answers route gets a third form of entry, `match` (table, source key, record id, match hash). It answers, for the contact, what it answers for a source key today, and adds `matchConfirmed`: true, false, or left out for "not known". For an organization it answers `matchConfirmed` only. "Not known" counts as false.

**The order for people.**
1. Validate finds the match, blocks the rows and lists the pairs (`sections.dedupe.toConfirm`).
2. A person looks at each pair and confirms it, or changes the mapping.
3. Validate runs again. Confirmed pairs count, and the report lists them. So the approver's hash covers them.

**At the load.** The route is asked again, with the values as they are then. A changed name or email on either side changes the hash, so the confirmation no longer fits. False or not known stops the load before the first write, like any other person-answer that differs from the approved one.

**Blocked until it is built:** every row whose access-giving column names a contact or organization that was matched by a dedupe rule. The matched row itself may still be skipped. A way around it that needs nothing new: load the contact with its source key, or name the person in the users map.

**Considered:** the confirmation in the mapping definition (a file does not prove who confirmed); one tick for all pairs (the ruling asks for the exact pair); a column on the batch (it holds one value, not many pairs).

## 7. Component justification

**New packages: none. New Dataverse columns or tables: none.** `sprk_tablecounts` and `sprk_runmetrics` exist, but `ImportBatchStore` has no way to write them, and nothing here needs it: the counts are in the report.

| New | Existing | Why not extended | Without it |
|---|---|---|---|
| `ReadLatestAsync` | `ImportBatchStageRuns` | it is an extension of that class | rows of an unfinished extract could be validated |
| `MapStage`, `ValidateStage` | `ExtractStage`, `ProfileStage` | a stage does one thing and is one process | no mapped rows, no report |
| `MappedRowWriter`, `MappedRowReader` | `ExtractWriter`, `ExtractReader` | these are bound to the raw area and the extract summary; shared code moves to a base when the second is written | parts without a bound, or a missing part unnoticed |
| `MappingSummary` | `ExtractSummary` | it describes source sets, not tables | nobody can tell a finished map run from half of one |
| `AcceptedRows` | none | - | the load could read other rows than were hashed |
| `KeyIndex` | none; a `HashSet` of texts is several times larger | - | parents and duplicates need one query per row |
| `ValidationContext` | the batch id that `CheckAsync` gets | it is the extension | a check cannot know which map run it checks |
| `RequiredChecks` | `ValidationCheckRegistry` | it knows what is registered, not what must be | a missing check passes in silence |
| `ValidationReportWriter`, `CanonicalJson`, `RowsCsv` | `TriggerPolicy.ToCanonicalJson` | it writes one fixed shape | no hash that can be approved |
| `PolicyStep` | `TriggerPolicyPresets`, `TriggerPolicyValidator` | it only calls them in order and puts the result in the report | no batch gets a trigger policy |
| The checks of section 3.4 | the `IValidationCheck` seam | each is one implementation of it | FR-09 is not met |
| `IQualityRule` implementations | the seam, which has none | - | a mapping cannot state "required" |
| `DedupeKeyBuilder` | `IdentityNormalizationService` finds users and normalises no text; `FoldForCollation` folds a number and keeps punctuation | the builder calls `FoldForCollation` first | the same firm in two spellings loads twice |
| `RowBinder` | the writer takes SDK values and does not make them | it would put mapping types into the shared writer | validate and load would convert values in two ways |
| Five fact loaders | `ReferenceFactLoader`, three loaders | one loader fills one kind | the registry refuses every row as undecided |
| Two store members | `PutReportAsync` | it holds the file in memory and fixes the name | an approved report could be replaced; the list of rows is held in memory |
| Confirmation route and answer (slice 10) | the approval route, person-answers | the approval is about the batch, not a pair | such matches stay blocked |

## 8. Traceability

| Constraint | Slice or task |
|---|---|
| C1 source user, kind, creator staged; Prepare first, counts last | 2 |
| C2 counts per access-giving column; owner preview | 7 |
| C3 fallback team in the report | 3 (members, block), 7 (rows per reason) |
| C4 report name | 3 (section 2.1) |
| C5 keyed stage registration | 2, 3 |
| C6 no write to a descriptor table | 2 to 9; the fake entity service of every test class fails on a write |
| C7 the registry, reconcile-only list | 8 |
| C8 one query per check, table and chunk | 4, 5, 8 |
| C9 dedupe | 5 |
| C10 report content, `rows.csv`, hash, blocking | 3 |
| C11 path and `triggerPolicyHash` | 3, job and BFF in one pull request |
| C12 logs (ADR-015) | every slice; one test per stage with planted values |
| C13 only the two routes (ADR-052) | 3, 7, 10; an ArchTest names the callers of the BFF client |
| C14 tests (ADR-038) | every slice |
| C15 content hash per table (DEF-45) | 3; 5 for drop and repoint |
| C16, C17, C18 trigger policy | 3 |
| C19, C20 IP duplicates | 070 (section 1.1) |
| C21 role from one derivation | 021; the result in 9; the refusal in 037 |
| C22 automations | 9; the refusal in 037 |
| C23 exact role set, live proof | 021, 022 |
| C24 field-mapping report | 8 |
| C25, C26 last extract finished; other run states | 1, 3 |
| C27 a finding names position and source id | 1 |
| C28 parts; both deferred lookups | 2; 4 |
| C29, C30, C31 shared ids, parents by table, event numbers | 4 |
| C32 snapshot overload only | 3 |
| C33 row version before rows; summary names the area; profile of another extract | 3 |
| C34 `ExtractReader` only; two error codes block | 2, 3 |
| C35 code lists | 1, 2 |
| C36 people that a relationship names | 7 |
| C37 a stop at undecided users | 2, 3 |
| C38 a match blocks access-giving columns | 5 |
| C39 confirmation of a pair | 10 |
| C40 guests | 3 |

| Acceptance criterion | Slice |
|---|---|
| AC1 one planted defect per check | 3, 4, 5, 6, 8: each for its own checks |
| AC2 rejected rows absent, warned rows present | 3 |
| AC3 same source key is an update | 5 |
| AC4 no writes; reads per table and chunk | 4, 5, 8 |
| AC5 same bytes twice; one value changes the hash | 3 |
| AC6 blocking and warnings | 3 |
| AC7 no value in a log | every slice |
| AC8 trigger policy | 3 |
| AC9 test scope | every slice |

**Escalations of the POML:** a stored-file row from the job: not needed. FR-01 against the batch's own status: read as the POML does; map and validate write only the run and the batch. Registry context the job does not have: **yes, U1.**

**Where POML or notes and code differ**

| POML or note | Code |
|---|---|
| `report/summary.json`, `profile/summary.json` (POML 034 and 037) | `reports/validation.json`, `reports/profile.json` |
| "Pinned mapping version from the batch" | no batch pins one before Validated |
| The job writes `sprk_tablecounts`, `sprk_runmetrics`, `sprk_batchkind` | the store accepts none of them; the kind is set when the batch is created (048) |
| Merge by survivorship | `keepFirst` or `keepLast` of whole rows, or a flag |
| Update an existing record found by a dedupe key | `BulkWriteRow` holds no record id |
| The report asks about dedupe targets (035 notes, 191) | person-answers takes a user name or a source key, no record id |
| Dependencies 015, 019, 033, 036 "pending" | 019, 033, 036, 040 and 048 are done; 015 is in progress |
| All reports are create-only (019 notes) | the extract summary and the profile may be replaced |
| Registry entry in the job | not registered; five fact loaders are missing |
| "Missing required field" as a schema fact | `ColumnMetadata` does not state whether a column is required; only a mapping rule can |
| `StageNames` | has no `map` and no `validate` |
| STOP when `IdentityNumber` is missing | **it is on this branch**: `SD/Ip/IpNumberNormalizer.cs:135`, with the signature the POML names |

## 9. Open questions

### Rulings of uac-r2, 2026-12-28 (U1 to U6 agreed; these conditions bind and win over the sections above)

**U1. Record rules before the approval (slice 8).**
- a. Validate judges as `SystemPrincipal("OnboardingValidation")`. One test per registered R1 rule: it never passes what the migration principal would refuse. The load never uses it.
- b. The provisional id of a parent in the batch is a type of its own, not a `Guid`, so it cannot be given to the BFF client, a Dataverse query or the writer. It never leaves the run: not in the report, `rows.csv` or a decision list.
- c. "Decided at the load" is allowed and the batch need not wait, when all of this holds:
  1. only for rows under a parent of the same batch, only for that one missing fact, and only for a closed list: 275, 300, 310 and the rules that wait for them, each named. Any other undecided rule rejects the row;
  2. what the staged rows tell is judged now: a Secure row, a Secure parent in the batch, and a batch parent that hangs under a Secure record in Dataverse. These rows have a count of their own;
  3. the report shows the number per table and rule where the approver reads it;
  4. at the load the owner is asked after the parents exist and before the first row of the table is written. A refusal stops an all-or-nothing table before its first row; elsewhere the row is left out and listed, and the batch does not end as if everything was loaded.

**U2. Confirmation of a match (slice 10).** The shape of section 6, with:
1. The body carries the row's compared values. The server reads the record's values with the person's own access and makes the hash from both. Values are not stored and not logged, only the hash.
2. The person sees both sides before confirming. There is no "confirm all". At most 50 pairs a call, only while Staged.
3. The Decision Record has the owner and visibility of the approval's.
4. The match form of person-answers is for the import application only. A confirmed contact still gets every answer a source key gets (linked, inactive, access removed).
5. Two records for one row, or two rows on one record: nothing to confirm, blocked.
6. A wrong confirmation is undone by changing the mapping so that the pair is no match, before the approval. The guide says so.
7. Asked again at the load. False or not known stops before the first write.
8. Not a stager; may be the later approver.

**U3. Report name (slice 3).** Job and BFF in one pull request; the BFF is live before the job writes the new name. No fallback to the old name. A guard test: no code that decides anything reads `validation-latest.json`. The stored bytes are hashed at every read, and the hash compared is the batch's own, not only the one in the request.

**U4. Rate policy.** 60 calls a minute for both answer routes together, partitioned by application id, only for the import application's own token; every other caller stays on `job-submission`. 200 questions a call stays. At most 4 calls at once. The job follows `Retry-After` on a 429. (Section 5's table then reads: 100,000 questions, about 9 minutes.)

**U5. Validated back to Staged (task 042).** Only through 042's start. One write on the row version clears report hash, mapping version, policy and any approval. An approval never counts again, also when the new report has the same hash. The person who starts it counts as a stager: neither they nor the first stager may approve or confirm a match.

**U6. Role and automations (slice 9, task 037).** 037 asks both again directly before the first write and refuses on a gap, on a right too many, and on "could not be checked". No load is possible before that refusal exists. The report says "not checked" in words where the approver sees it. Added on 2026-12-29: `environment.role` also proves Read at organization depth for the job's identity on `sprk_recordtype_ref`, `sprk_fieldmappingprofile` and `sprk_fieldmappingrule`; less is a refusal, not a warning. 037 refuses every load without a fresh answer of that section. 037 compares the hash of the mapping rules with the approved report's directly before its first write; none, or another one, refuses.

**uac-r2 reads, each at the full SHA:** slice 3's BFF part (one Opus pass before), slice 7 (one), slice 8 (one, with the U1 tests), slice 10 (two), and the rate policy with whichever comes first.

### For the owner (product)
- **O1. Rows that are refused in a table that is not marked "all or nothing".** (a) The batch can still be approved; the rows are left out and listed. (b) Any refused row holds the whole batch. **Recommended: (a).** A few bad rows in an old system should not stop everything, the approver sees the number and the list, and a table can be marked "all or nothing" where it matters.
- **O2. Records that Spaarke already has and that match an imported one by name or email.** **Answered 2026-12-28 (D-ON-28): the import may update them.** Rules (agreed with uac-r2, 2026-12-28):
  1. No update through a match ever writes the owner, also with a confirmed pair (U2). For the rest, a confirmed pair follows the rules of a record found by its source key; U2 points 4, 5 and 7 stay.
  2. An update through an unconfirmed match does not write: Secure and Access Permission with their record columns; any filing or parent lookup; any column that names a person or organization with access; the state; and on a contact or organization any column by which somebody is recognised or signed in (email addresses, user name, the link to a user, identity ids, the organization's email domains). A differing email stays as it is and is listed in the report. A target column that is on no list is not written; a guard test covers new columns.
  3. Another row of the batch that names the matched record in an access-giving column or as its filing parent is blocked until the pair is confirmed.
  4. An existing record that is Secure, or stands under a Secure one, is not updated through an unconfirmed match: blocked and listed.
  5. Only where the mapping says `againstDataverse: update`. Exactly one record matches one row; anything else is flagged.
  6. The report counts these updates apart from creates and from updates by source key, and lists the pairs. The accepted row holds record id and row version; the content hash covers them.
  7. The load writes by record id on the row version of the approved report. A record that changed since is never written; the row is left out and listed.
  8. The source key is stored only with a confirmed pair, only when the record has none, in the same conditional write. A key that another record holds refuses the row.
  9. A record that was there before the batch is never deleted when the batch is undone, and its updated values are not put back. The report (with the number of such records) and the guide say so before the approval.
  uac-r2 reads slice 5 and the part of 037 that updates by record id: one Opus pass each, full SHA, a test per item of rule 2.

### Answered by ip-module-r1, 2026-12-28
- **I1.** Agreed: the duplicate check for rights is built in task 070, through `IpIdentityRules.Plan`, not `Derive`.
- **I2.** A list is enough for rights without an identity number; its columns and count are in POML 070.

### Decided by the main session, 2026-12-28
- **M1.** Yes: a profile section over 512 KiB is left out of the report, with its size and hash in its place (section 3.3).
- **M2.** Accepted: validate cannot run in an environment before the fallback-team columns are there. On DEV they wait for 042.
- **Columns the source does not show** (slice 2). A set without rows gets no column check. In a set whose columns come from its data (JSON, Excel without a header) an absent column reads as null and stands in the summary's `absentColumns`: **slice 3 shows that list as a warning per entity.** Any other absent column or set stops the map, named in the summary: `ONBOARDING_MAPPING_SOURCE_UNKNOWN` when the extract used the same mapping version, `ONBOARDING_EXTRACT_OUTDATED` when it used an older one or another source section.
- **Counts of values** keep at most 10,000 distinct values per list and outcome; `leftOut` counts the rows of the others, so totals are exact.
- **For slice 8:** a whole decimal reads back from staging as a whole number, so `RowBinder` takes both for a decimal column. **For slices 3 and 7:** what a users-map entry gave is not in staging; ask person-answers again from the pinned definition.
- **Slices 1 and 2 are one pull request:** nothing reads slice 1 before the map stage exists.
- **An older run that is still Queued or Running** does not change which run is the last. Task 042 starts no second run while the first may still work, and closes its row (constraint there). Rows and counts carry the run id, so an older run cannot mix into a newer one.
- **M3, M4.** POML 064 and POML 037 have the new names.
- **O1 is settled by POML 034** (constraint on the report): only a rejected row in a table marked all-or-nothing blocks. Answer (a).
- **O2** is answered (D-ON-28). An `update` match blocks until task 037 can write by record id.

## 10. Not determined
- The time and memory of a Mid batch: only estimates, no run.
- How often a delta names distinct existing parents; it decides whether U4 matters.
- Whether the IP status rules accept a principal without an approver (070 must read that when it opens the tables).
- Whether `Validation:MaxRowsPerBatch` fits a Large batch in 4 GiB.
