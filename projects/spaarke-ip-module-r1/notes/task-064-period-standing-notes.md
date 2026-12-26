# Task 064: the period's standing (`PeriodStanding`) and the writer-only columns

The contract is rules-engine-r1's `notes/renewal-period-standing.md` (commit d7f60d6d57) and IP's `task-064-notes.md` (uac-r2's ruling on
PeriodStanding). Branch `ip-r1/period-standing-final`.

## Names the engine uses

In `Services/Ip/Renewals/IpRenewalPeriodWriter.cs`:

- `internal enum IpRenewalPeriodStanding { Open, StandingAbandoned, Settled }`
- `internal sealed record IpRenewalWriteResult(IpRenewalWriteOutcome Outcome, Guid RenewalId, string Code, IpRenewalPeriodStanding PeriodStanding)`

`PeriodStanding` is required. `IpRenewalPeriodWriter.WriteAsync` carries W5's value on Written, Updated and AlreadyWritten. A W5 standing answer
of Unavailable stays `ip_renewal.standing_pending`. No outcome, code or log changed.

W5 computes it in `RecordStandingDecisionAsync`, under the right's lease, through the pure `IpRenewalDecisionRules.PeriodStandingOf`. The
closure and outcome entries answer Open.

## Classification (judged in this order)

| # | Condition | Value |
|---|---|---|
| 1 | No row; the row is not the application's own row at its W3 id; the right is missing or inactive | Open |
| 2 | Outcome Paid, Paid by another channel, Not payable or Cancelled | Settled |
| 2 | Decision Abandon with actor User | Settled |
| 2 | Row pipeline Lapsed, or right Closed with its closed reason read as `LAPSED` | Settled |
| 3 | Right Closed and the closed reason cannot be read | Open |
| 4 | Derived standing decision DO_NOT_RENEW, row Abandon, actor Standing instruction, outcome Abandoned, W5's record intact | StandingAbandoned |
| 5 | Everything else (a person's Pay or Hold, Monitor only, scope Off, an instruction that no longer says DO_NOT_RENEW, an Abandon with no actor, an unknown outcome) | Open |

- Rule 2 comes before scope and instruction. A standing Abandon is not Settled because it is abandoned.
- "Paid by another channel" is read from the outcome value only.
- Decisions keep failing closed on an unreadable closed reason (`IpRenewalRightStatus.LapsedForDecisions`); the standing uses the positive read
  (`LapseRead`).
- After W5 writes the row, the written state is classified (`IpRenewalDecisionRules.AfterWrite`).

## The record check on a re-send

After a write, the record was already read back and verified. On an AlreadyWritten answer the record's id cannot be recomputed from the row, so
W5 follows the sweep design's pairing rule. The record table has no renewal column, so the query is on columns (regarding right, action code,
decided on, created by the record writer), capped at 20, and the renewal is matched in code by rebuilding each record's id from its own
transition facts. Exactly one record that passes the standing-record validation gives StandingAbandoned. None, several or a full page give Open.
A query fault is Unavailable. The query runs only when the answer would otherwise be StandingAbandoned.

## Columns

**1. Columns whose value can produce Settled** (`IpRenewalDecisionRules.SettledColumns`; each must be in the required field-security list):

| Table | Columns |
|---|---|
| `sprk_iprenewal` | `sprk_outcome`, `sprk_decision`, `sprk_decisionactor`, `sprk_pipeline` |
| `sprk_ipright` | `sprk_lifecycle`, `sprk_closedreasonid` |
| `sprk_ipclosedreason_ref` | `sprk_code` |

`sprk_paidon` is not read. No payer, fee, surcharge, currency, quote or order column is read.

**2. Columns that can only keep a period Open** (`IpRenewalDecisionRules.OpenOnlyColumns`): `sprk_iprenewal.createdby`, `createdonbehalfby`,
`sprk_rightid`, `sprk_designitemid`, `sprk_periodnumber`, `sprk_periodscovered`; `sprk_ipright.statecode`.

- Each has a test: no value of the column makes an unfinished period Settled.
- They are gates in front of the Settled test. A row whose list 1 values already say finished is Open while a gate fails (for example an
  inactive right) and Settled once it passes. The Settled answer comes from list 1 in every case, so none was moved there.
- Period number and periods covered are loaded with the row but not read: the period comes from the row id.
- `sprk_rightid`, `sprk_designitemid`, `sprk_periodnumber` and `sprk_periodscovered` are secured as well (uac-r2) and are in the required list.
- `sprk_rightid`, `sprk_designitemid` and `sprk_periodnumber` are the columns of the alternate key `sprk_iprenewal_rightperiod`. They can be
  secured only after that key is removed (Dataverse does not allow column security on a key column). Removing it is a separate change (schema
  script, solution file, data-model doc).

The guard `IpRenewalSettledColumnsFieldSecurityGuardTests` pins list 1 to what `IsSettled` reads, both lists to what `PeriodStandingOf` reads,
and list 1 and the further ruled columns to `scripts/common/IpRenewalExpectedSecuredColumns.psd1`.

### The closed-reason reference table

The lapse check reads `sprk_ipclosedreason_ref.sprk_code` and compares it with `LAPSED`. In the role files in
`src/dataverse/solutions/SpaarkeMaster/Roles`: `Spaarke IP User` and `Spaarke IP Administrator` hold Read; `Spaarke Ontology Service` holds
AppendTo; no role file grants Create, Write or Delete on the table. The platform's own administrator roles are not in those files. The create
registry also refuses a create of a row of this table and fixes `sprk_code` after create.

## Writer-only and mapping-protected columns (second commit)

| Table | Columns | Writer |
|---|---|---|
| `sprk_iprenewal` | `sprk_duedate`, `sprk_graceperiodend`, `sprk_periodscovered`, `sprk_rightid`, `sprk_designitemid`, `sprk_periodnumber` (`IpRenewalPeriodWriter.WriterOnlyPeriodColumns`) | W3 |
| `sprk_ipright`, `sprk_ipfamily` | `sprk_renewalservicestartdate`, `sprk_renewalinstructionsetby`, `sprk_renewalinstructionseton` (added to `IpRenewalDecisionWriter.InstructionColumns`) | the typed instruction path (064c) |

`InstructionColumns` is a protection list only; W5 reads the instruction, from-period and scope through their own constants. The right and
family forms already show the three new instruction columns as read-only.

`sprk_duedate` on `sprk_event` and `sprk_todo` stays an ordinary column (tested).

The set-by lookup is checked on the create side through `RefuseWriterOnlyColumns` with its bind name; the create seam test world has no
navigation metadata for it, so it is not sent through `CreateAsync`.

### Golden file

`RefuseAppOnlyWriteCharacterization.golden.txt` was regenerated after comparing old and new by meaning (table, identity, columns to answer
text): no table removed; 9 columns added to the generated set; 0 answers more permissive; 0 refusals replaced by another; 36 new refusals, all
for the columns above and the 3 identities (6 renewal columns, and 3 instruction columns on each of the right and the family); multi-column
calls 507 to 507, none changed. The rest of the line diff is reason renumbering.

W3 does not write a design item today: it answers `design_item_unsupported` for a design item period. `sprk_designitemid` is one of W3's own
columns (`EngineColumns`), so nothing approved writes it through the registry. No approved BFF write path is refused by these additions.

## Verification

Run on this worktree, one process at a time. The full unit suite and the full ArchTests are the coordinator's. No live Dataverse calls.

- `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false`: 0 warnings, 0 errors.
- `dotnet format whitespace . --folder --include <changed files>`: run.
- Unit tests, filter Renewal, .Ip., RefuseAppOnlyWrite characterization, RecordTableRules, WriterOnly, field mapping, record creation,
  invariants and the two named create tests: 5,873 passed, 0 failed, 1 skipped.
- ArchTests, filter .Ip, WriterOnly, Creator, ScriptSecured, FieldSecur, Column, record family, core record pair, secure child: 645 passed,
  0 failed.
- Fail before: the column tests against the earlier production code, 17 failed of 42 (before the three key columns, which M10 covers); the
  standing tests with both writers answering Open, 19 failed.

Mutants (filter Renewal, .Ip., characterization, RecordTableRules, WriterOnly and the two named create tests; 3,215 tests):

| # | Mutant | Failed |
|---|---|---|
| M1 | Settled swallows a standing Abandon | 40 |
| M2 | Settled judged after scope | 17 |
| M3 | Record check skipped on AlreadyWritten | 14 |
| M4 | Two records accepted | 1 |
| M5 | Unreadable closed reason answers Settled | 12 |
| M6 | W3 drops the value | 3 (StandingAbandoned, Settled and the updated-period test) |
| M7 | `sprk_duedate` removed from the writer-only list | 4 |
| M8 | `sprk_periodscovered` removed | 4 |
| M9 | `sprk_renewalinstructionsetby` removed | 4 (of 3,209: its theory cases go with it) |
| M10 | `sprk_rightid`, `sprk_designitemid` and `sprk_periodnumber` removed | 10 |

## Required before the renewal switch is turned on

- The columns in the required list are field-secured in the environment (with the rest of DEF-40 and the 064c list). The classification trusts
  their stored values.
- `sprk_ipright.sprk_lifecycle` and `sprk_closedreasonid` need the stage change to check the caller's field access first
  (`IpStageChangeFieldSecurityGuardTests` holds that order).
- The engine tasks that reverse a Settled case (405d, 405e) create the period's open Tasks (the contract's "What later tasks owe").
- The list file is read by the guard; the script that applies field security is a separate task.
