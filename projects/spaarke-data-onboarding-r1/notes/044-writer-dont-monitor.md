# Task 044: the Don't Monitor stamp of the bulk writer

The rules as the code enforces them. Scripts and the field security profile are not part of this change.

## The stamp

1. `BulkWriteRequest.TriggerPolicy` is optional. Without it no row is stamped.
2. A row is stamped when the policy's `dontMonitorWhen` holds for its mapped columns. It is then created with `sprk_dontmonitor = true`.
3. The tables are `sprk_matter`, `sprk_project`, `sprk_communication` and `sprk_event`. The list is `LandingColumns.MonitoringStampTables`; a guard compares it with `$MonitoringStampTables` of `scripts/dataverse/Setup-OnboardingLandingSchema.ps1`.
4. Only `BulkRecordWriter.CreateTargetOf` sets the column. It builds the target of every create, every resend and every split. The send guard checks this, and that only a create sends what it builds.
5. A stamped row goes out by `CreateMultiple` or `CreateRequest`. Both fail when the record exists. The writer sends no upsert.
6. The registry judges the row without the stamp. Its rule for the column is unchanged: it refuses the column on every create and update it judges.
7. Facts: a choice is its number, a text is trimmed, a lookup that the policy's `codeColumns` names is the trimmed text of the row it points to and any other lookup is its id, a date is the day of the value that is written. `RowFacts.FromValues` is the one conversion; validation, the writer and the baseline pass call it.

## The day of a date

Validation (`PolicyStep.MonitoringOf`) takes the day of the value the load writes, for live rules and Don't Monitor rules:

| The column's behaviour | Staged `2026-01-01T00:00:00+14:00` counts as |
|---|---|
| `DateOnly`, `TimeZoneIndependent` | 2026-01-01 |
| `UserLocal` | 2025-12-31 (the day in UTC) |
| another, none, or no date column | not decided |

The schema check rejects a row whose date the load cannot write, so a row that is not decided occurs only when a column changes during the validation. Then the section `triggerPolicy` states `undecided` with the number of rows per table, the table's three counts stay empty, and the report blocks.

## A record that is already there

| The record | Result | Sent |
|---|---|---|
| This batch's, with the stamp and the row's own etag | Created, counted | nothing |
| This batch's, with the stamp, written from other source values | `dont-monitor-stored-state-differs`, counted | nothing |
| This batch's, without the stamp, or the column cannot be read | `dont-monitor-stored-state-differs`, not counted | nothing |
| Another batch's | the existing code for it | nothing |

Only the call that creates the rows gives the policy. A later pass without the policy updates the rows once the ledger key holds the pass (task 037).

## Refusals

| Code | When | What is refused |
|---|---|---|
| `dont-monitor-writer-owned` | the row's columns, or a derived value, name the column: any letter case, any value, any table | the row |
| `dont-monitor-table-refused` | the policy has a Don't Monitor rule for the request's table, which is not one of the four | the whole request, before any I/O |
| `dont-monitor-fact-unreadable` | a policy column holds a value the policy cannot be asked about, or a rule for the stamp tests a lookup that the policy's `codeColumns` does not name, or one whose reference row has no text (`045-baseline-pass.md`) | the whole request, before any write |
| `trigger-policy-unknown-fact` | a policy column is named in another letter case or form | the whole request, before any I/O |
| `dont-monitor-field-security-refused` | field security refuses the create of a stamped row | the row; it is never sent without the stamp |
| `trigger-policy-unknown-flag-table` | a custom policy has a Don't Monitor rule for another table | the batch's validation |

A mapping that names the column is refused at validation, in any letter case: as a copied column, a field, a parent, a code list's target or a rule's argument. A table descriptor cannot list it. The "initial-import" preset gives a Don't Monitor rule to the four tables only.

## The count

- `BulkWriteRowResult.IsDontMonitorStamped` is true only after Dataverse confirmed the create, or after the record was read back with the stamp.
- The ledger entry of a chunk keeps its stamped count (`BulkWriteLedgerEntry.DontMonitorStamped`), because a resumed run does not read the records of a recorded chunk again.
- `BulkWriteResult.DontMonitorStampedCount` is the count for all rows of the request: the ledger's part plus this call's rows. Take the last result of a request; never add up the results of several runs of it.
- The staging adapter of the ledger has to store the new field.
- The policy's hash is part of every chunk's hash. A chunk recorded under another policy is refused with the existing `ledger-input-mismatch`.
- `BulkWriteResult.TriggerPolicyHash` states the policy that was used. The caller checks that it is the approved one (`ImportTriggerPolicy.ParseApproved`, task 037).

## The Decision Record

`DecisionRecordWriter.WriteImportBatchDontMonitorDecisionAsync`, code `onboarding.batch.dontmonitor`. Filed under the batch and owned as its approval is. One record per batch and policy hash: a repeat, by whomever, finds the first one; other counts under the same key are refused. Facts: batch id, policy hash, count per table, total. A total of 0 is refused, and so are table names that differ only in letter case. Release (062) is its caller.

## Component justification (CLAUDE.md section 11)

| New | Existing | Extension | Without it |
|---|---|---|---|
| `DontMonitorStamp` (static helper) | `ImportTriggerPolicy`, `ServerOwnedColumnRule` | both are used; neither knows a row of the writer or a stored record, and the writer names the column in one place only | no row is stamped |
| Decision Record entry and code | the approval and match entries | both have other facts and another key; the shared create, owner, filing and lookup are reused | the set of an import has no record |
| `RowFacts.FromValues` | `RowFacts.Create`, and a conversion each in validation, the writer and the baseline pass | it extends `RowFacts` and replaces the three | the three can decide differently for one row |

## Placement and package

The writer and its rules stand in `Spaarke.Dataverse`, which the import job and the BFF share; the Decision Record entry stands in the BFF. No new package. The BFF package grows from 47.379 to 47.385 MB.

## Proofs

Each change below was made alone, the tests were run, and the code was put back.

| Change | Fails |
|---|---|
| The stamp is set in `BuildUpdateTarget` | the send guard (`the Don't Monitor column in BuildUpdateTarget`), and 23 writer tests, `AnUpdate_NeverCarriesTheStamp` among them |
| `CreateTargetOf` does not stamp (the code before this task) | 16 writer tests |
| An existing record of a stamped row is updated as before | 7 writer tests |
| A lost answer is not checked for the stamp | 3 writer tests |
| The field security refusal keeps the general code | 2 writer tests |
| A caller may supply the column | 9 writer tests |
| A policy for another table is not refused | 3 writer tests |
| The policy is not part of the chunk's hash | 1 writer test |
| The ledger's stamped count is not read | 1 writer test |
| The validator accepts a rule for another table | 1 policy test |
| A total of 0 is accepted | 2 Decision Record tests |
| Validation takes the day the source shows | 3 job tests (the user-local cases) |
| The baseline pass converts values itself | 2 baseline tests (a lookup) |
| Table names that differ only in letter case are not refused | 2 Decision Record tests |
| `DontMonitorStamp` sets the column through a const of its own | the send guard (`the Don't Monitor column in <no member>`) |
