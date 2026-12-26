# 031 part 2: the extract and profile stages (agreed with uac-r2, 2026-12-26)

Contract: `tasks/031-source-adapters-canonical-format.poml`. uac-r2 agreed to this design and reads the code before the merge, beside one
Opus pass. Nothing here runs in an environment before task 042 (the route that creates the run) is live there, with the owner's go.

## 1. Order of an extract

1. Adopt the run named by `--correlation-id` with `ImportBatchStageRuns.AdoptAsync` (right batch, right stage, Queued). No run, no extract.
   Every refusal from here on completes the run as Failed with its code.
2. Prove the read of the four approval columns: `ColumnReadProof.ProvenAsync` (`ColumnReadPermissions.cs`, as the bulk writer uses it), with
   `orAdministrator: false`. Not proven, or a failed question, is a refusal. `sprk_stagedby` and the run's `sprk_createdbyperson` need no
   proof: a value that came back is its own proof, and an empty one refuses.
3. Read the batch once: status, row version, approval columns, `sprk_stagedby`. Refuse with `ONBOARDING_BATCH_WRONG_STATE` unless the status
   is Draft, Staged or Validated, the approval columns are empty, and the run's person is there and equals `sprk_stagedby`.
   `sprk_initiatedby` is not read.
4. List the raw rows other runs of this batch left (step 7 removes only these).
5. Move the batch to Staged with `StageForRunAsync` (section 2). A changed row version stops the extract; nothing is in staging then.
6. Stream the rows into this run's own area. Then read the batch again: still Staged, `sprk_statuschangedon` equal to that of this run's own
   move, approval columns empty. Only then write the summary, which names the run. Otherwise no summary, and the run is Failed.
7. Remove the areas listed in step 4.
8. Complete the run, with a token of its own, so that a host stop still records it. If that fails, the job exits 1.

Profile: adoption, then Staged or Validated, else `ONBOARDING_BATCH_WRONG_STATE`. It reads the area the extract summary names, moves nothing,
replaces its own report (which names the extract run it describes) and completes its run.

## 2. `ImportBatchStore.StageForRunAsync` (shared code)

One new method, the only new way into Staged. Parameters: the snapshot, the adopted run (id, batch and person, read from the run's row by
`ImportBatchStageRuns`, so no caller can hand `sprk_stagedby` back to itself), and the set of columns whose read is proven.

It refuses when:
- the run's batch is not the snapshot's;
- either person is empty, or they differ;
- one of the four approval columns is not in the proven set, or holds a value;
- the status is not Draft, Staged or Validated (an Approved batch stays the BFF's);
- no row version was read.

It always writes, Staged to Staged included: `sprk_batchstatus` and `sprk_statuschangedon`, nothing else, conditional on the row version. A
guard test: only the extract stage calls it, with a must-fire and a must-not-fire control. The other overloads keep refusing a move to
Staged without a person.

## 3. Rows of two extracts never mix

A run that was given up may still be executing while a newer one runs.
- A raw table's staging name carries the run's id: `x{runId:N}_set_001`. It fits the naming rule of `StagingPaths`, so the store's paths and
  task 020's SQL store need no new part.
- The list of step 4 is made BEFORE this run's move. A newer run moves the batch after that and writes after its own move, so its rows are
  never in the list: an old execution cannot remove them. Removal takes raw areas of extract runs only, never `source/`, the ledger, mapped
  rows or a report.
- An old execution that writes its summary late cannot mislead: 034 takes a summary only when its run is Completed and is the batch's latest
  extract run.

For 034 (also in its task file): read only the area the summary names, only under that condition; read the batch's row version BEFORE the
rows, and make the move to Validated conditional on it; compare the row counts read with those of the summary.

## 4. Staging

- The source files lie under `{batchId}/source/` in the staging container. The job reads them and never writes there.
- `IStagingStore` gets the removal of one table of the Raw area, and an `overwrite` flag for a report. The store itself refuses the flag for
  every report but the extract summary and the profile.
- A source set's name is the customer's text and cannot be a staging name, so each set has a key; the summary maps it to name, columns, row
  count and error count, and names the mapping version whose format and options were used.
- Unreadable rows go to a table of their own in the run's area (set, row number, code, reason, no value), for 034's report.
- Logs: ids, keys, counts and codes only. File and sheet names stand in the summary, not in the log.

## 5. Privileges

The proof reads the job's own `systemuser` row, `fieldpermission`, `systemuserprofiles`, `teamprofiles` and `teammembership`; the last four are
already listed in the 015 note as needed before the first load. This task adds no privilege. The exact privileges and profile rows go to
uac-r2 with the dry run, and uac-r2 asks the owner. Until then the extract refuses.

## 6. Tests

Per refusal: exit 1, the code, nothing in staging, no write to the batch, the run Failed with that code. Approved; Staged with each approval
column filled; Staged with a column that is not proven; no run, another batch's run, another stage's run; person missing or different; each
refusal of section 2 on the method itself; an approval between steps 3 and 5 (nothing extracted, the approval stands); a failure and a host
stop during the rows (no summary, run Failed); completion failing after the summary (exit 1); an older execution that goes on after a newer
run has started (no summary, the newer rows untouched), also when it reaches its removal step; a second extract with fewer sets leaves none
of the old ones; the store refuses `overwrite` for the other reports. No test double ever sees a write of a person column.
