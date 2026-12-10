# Project status report — field-mapping-server-write-path-r1

> **Date**: 2026-12-06 (Track B and the 081 follow-up updated 2026-12-07) · **Portfolio**: [#1164](https://github.com/spaarke-dev/spaarke/issues/1164) · **Branch**: `work/field-mapping-server-write-path-r1`
> The reference for finishing R1 and for setting up the next project(s). Task state: [TASK-INDEX.md](../tasks/TASK-INDEX.md); defects: [defer-issues.md](defer-issues.md); decisions: [decisions.md](decisions.md).

## 1. Summary

R1 is nearly complete. Every workstream's code is on master, and most of it is live on dev. What remains:

- live checks on dev that need the owner's go;
- the client census and guards;
- a few small defects of this project's own;
- the docs rewrite and the wrap-up;
- one ribbon follow-up (where the New button sits on each table).

## 2. What R1 set out to build

The goal: make the BFF the single owner of what a new record inherits and who owns it. Before R1, field mapping ran in three engines:

- the browser, in 8 wizards, overwriting typed values;
- Office quick-create;
- `/push`.

Two server create cores and eight bespoke paths applied ownership differently.

| Workstream | Scope |
|---|---|
| W1 | One canonical mapping engine, fill-only, with a mapping-source resolver and a clean configuration model |
| W2 | One `RecordCreationService`: caller authorization, record-first owner, search-index default, I-1 stamp, Create and Repair modes, typed refusals |
| W3 | Every product creator onto the service (wizards, Office, typed routes, invoice extraction, system creators); the client engine deleted |
| W4 | `/push` on the canonical engine, selected by `sprk_syncmode` |
| W5 | Native UI redirected (ribbon New, quick create off, Assign hidden); a forward-only scheduled repair pass |
| W6 | Per-table ownership standard, guards, docs, dead-code removal |
| W7 | Record family registry, reader, endpoint, modal and Family tool (spec amendment 2026-10-27) |

## 3. What was built

| Area | State |
|---|---|
| **W1** (001–006) | Done |
| **W2** (010–019, 039, 041, 042a–c, 043–049c) | Done. Includes owner additions: Document as a mapping source; writer-only Signal / Decision Record / Budget Revision; invoice-family rules (045d–g); the role and permission matrix (046–046c, applied by UAC-r2); create-path latency work |
| **W3** (020–035, 037, 038) | Code done. All wizards, Office To Do and document save, typed routes and inbound ingestion are on the service, and the client engine is deleted and guarded. 025 cancelled (ebilling moved the Invoice wizard to internal submission); 033 dropped (owner, 2026-11-07). The live checks are still open (§4) |
| **W4** (040, 079) | Done. Push runs on the canonical engine and names every rule it skips |
| **W5** (050–052g, 054–056) | Code done: ribbon redirect, quick create off, Assign hidden, the repair pass (scheduled and on-demand) with its report and family-cascade rules, and Direct and private messages. Live check 053 still open |
| **W6** (060, 063–069, 077–081) | Ownership matrix, dead code, the copy-regardless-of-caller-rights rulings, the dangling-regarding report job, the external create fixes, email-document lookups refused as mapping targets (080: live on dev BFF 4890f7f3fb, gate PASS), New-button label and icon (081, #3643: imported on dev) |
| **W7** (070–075) | Done |
| **Follow-up** | #3778 (merged 2026-12-06): every BFF-owned communication column must ship secured in SpaarkeMaster |

## 4. What remains open

### 4.1 Project tasks

| Task | What is left | Needs |
|---|---|---|
| 021 | Rest of the Matter wizard live list (`notes/task-021-notes.md`): typed value kept over a mapped one, owner team, attorney / paralegal / law firm saved, a create with files. NFR-02 verdict moved to UAT | Owner in the browser + go |
| 036 | Live check of the W3 server paths (Office, typed routes, ingestion) | Owner go (dev writes) |
| 053 | W5 live check: 5-row import outside the product, then the repair pass | Owner go (dev writes) |
| 076(c) | Re-run the Family check; its fix (076c) is on dev | Owner go |
| 061 | Guards merged (#3802, 2026-12-06). Left: re-run the census after 036, then close | After 036 |
| 062 | Docs rewrite, root CLAUDE.md, CHANGELOG (main session; `.claude/` writes) | After 053 and 061 |
| 090 | Wrap-up: test diet, defer-issues tidy, lessons, portfolio sync, archive, worktree cleanup | Last |
| 081 follow-up | Done 2026-12-06: form New after Refresh on the 8 tables (owner), #3820 merged, imported on dev; Regenerate 2026-12-07 02:58Z, bars to re-read. Command-bar layout now belongs to theme r3 (`decisions.md`) | Re-read after the Regenerate |

Also open, not this project's to finish:

- **032b-2 / 032b-3**: invoice extraction's mapping step and live check, tracked in ebilling-r1.
- **7 One-time rules on dev**: unchanged.
- **Quality alert #1821**: open; not this project's.

### 4.2 Defects still open for this project

| ID | Defect | Plan |
|---|---|---|
| DI-038 | A private-message refusal carries the title "Record owner unresolved" | **Fixed**: #3795 (2026-12-06) |
| DI-058 | External to-do and event creates do not write `sprk_regardingrecordnumber` | **Fixed**: #3804 (2026-12-06) |
| DI-060 | The Family push panel does not show per-child email-document link skips | **Fixed**: #3799 (2026-12-06) |
| DI-024 | A default displaced by a mapped value is not re-applied when the mapping-source rule removes that value | **Fixed**: #3803 (2026-12-06) |
| DI-023, DI-031 | A stale line in the write-path doc; comments and the framework doc still describe client mapping | Fix in 062 |
| DI-028 | `ExternalAccess:CustomerBusinessUnitId` is required and undocumented | Document in 062 |
| DI-025 | Merge the Direct recipient stamp's participant read into the shared Direct-thread reader | Not done in Track B; next release unless picked up in 090 |
| DI-026 | The Direct-pair thread check passed on dev; it is still to run in each other environment | Provisioning checklist |
| DI-020 | Inbound mail dedupe can create a duplicate communication | Next release (filed) |
| DI-021 | Rate card and rule set imports write the SPE pointer in a follow-up update | Next release (filed) |

Out-of-date entries to tidy in 090: DI-004 (status from 2026-10-21), DI-051 (fixed by 064) and DI-053 (fixed by 068, #3329). DI-001 to DI-017 are to be re-checked one by one in 090.

### 4.3 Filed to other owners (tracked, not this project's)

DI-034 thread fan-out fault · DI-035 thread list first page only · DI-039 Event wizard Assigned To binding · DI-040 over-long typed email subject · DI-041 email attachment bytes · DI-042 Summarize Files with no file · DI-043 Document Upload drops TXT/PPTX/MSG/EML · DI-044 Create Matter BU read · DI-045 push cost at scale (#2098) · DI-046 Assign privilege audit (UAC-r2) · DI-047 demo data status column · DI-048 / DI-049 CommunicationConnections and DataGrid New · DI-050 Event ribbon commands · DI-055 / DI-057 wizard look and feel.

## 5. Plan to complete R1

**Track A — one live session on dev, one owner go** covering a written list of the test records to create:

1. **076(c)** (API): re-run the Family check.
2. **036** (API): one create per W3 server path; check owner, mapping and stamp.
3. **053**: import 5 rows outside the product, run the repair pass, read its report.
4. **021** (owner clicks, session checks): the remaining Matter wizard cases, taken during the same browser walk-through as the 081 follow-up.

**Track B — repo only, no go needed, runs alongside Track A:**

- 061 census and client guards (re-run the census after Track A);
- DI-038, DI-058, DI-060 and DI-024 (and DI-025 if small) in one or two PRs.

**Track C — last:**

- **062**: docs against the final state, absorbing DI-023, DI-028 and DI-031.
- **090**: wrap-up, including the defer-issues tidy above.

**Order:**

1. Track B now.
2. After the Regenerate: the browser walk-through (081 placement and the 021 cases).
3. The API checks under one go.
4. 062, then 090.

## 6. Next release — candidate scope for the next project(s)

R1 left these out on purpose:

- **External portal creates** adopt the mapping step themselves (external-access-r3).
- **Historic backfill**: the repair pass is forward-only.
- **`/push` performance on large families** (#2098, DI-045).
- **Removing `prvAssign` from roles**, after UAC-r2's audit (DI-046).
- **Invite-only private conversations about a record** (DI-036): needs a design reviewed with UAC-r2. R1 ships strictly 1:1 Direct messages.
- **Field mapping on inbound system rows** (DI-022): ruled out for R1 by the owner.
- **Inbound mail dedupe** (DI-020) and the **two-step SPE pointer on imports** (DI-021).
- Also out of scope in R1: a Dataverse change-signal channel; field-mapping table schema changes; a wizard redesign; a runtime kill switch.
