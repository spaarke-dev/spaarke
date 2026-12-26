# IP Wizard Run (`sprk_ipwizardrun`)

> **Last Updated**: 2026-12-13
> **Solution**: SpaarkeMaster (to be created in dev by `scripts/Set-IpWizardRunSchema.ps1 -Apply` at the owner's go; the unpacked solution source is synchronised in spaarke-ip-module-r1 task 067)
> **Project**: spaarke-ip-module-r1, task 037b (slice b1; coordinator decision 1, 2026-12-11). Conditions: uac-r2 037b condition 1 (audit anchor, re-derivation, re-drive) and uac-r2 2026-12-11 run-binding (the 037 POML)
> **Source of truth**: live Dataverse metadata once applied; `scripts/Set-IpWizardRunSchema.ps1 -Verify` checks every column, relationship and the key below. The writer is `src/server/api/Sprk.Bff.Api/Services/Ip/IpWizardRunWriter.cs`.

## Purpose

One row is **one family wizard commit run**: the server's record of what a user asked the family wizard to create, written before the first member right. It is the commit's audit anchor. The background completion (links, creating Actions, the Decision Record) re-derives its work from this row, never from a request, and an administrator re-drives a failed run from it. Per member it holds whether the member's links are complete (`linksPending`, read by the rules engine's IP facts).

### Binding: (family, run id), never the person

- The run id is unique in the environment (alternate key `sprk_ipwizardrun_runid`). Only a run id the server knows binds: one the server minted (at preview or commit), or an engine run the server recorded whose Confirm item regards a right or family in this family. That check is the commit's, before the first write.
- The same run id with the same family, basis right, action and validated inputs finds the existing row, whoever asks. Another family, basis, action or changed inputs is one generic refusal with nothing written; the caller learns nothing about the row.
- A completer (a second user finishing a run another user started) is checked fresh, as themselves, by the commit; the row records them in `sprk_completedbyid`, and the starter stays in `sprk_createdbyperson`. Before the run is Completed, `sprk_completedbyid` holds the pending completer (the first such user whose progress was recorded; never one named by a Failed progress); it names the completer only once the status is Completed (with `sprk_completedon`), and a later user never replaces it (uac-r2 b2c pass 1, ruling c). **Read it as the completer only when `sprk_status` is Completed** (uac-r2 b2c pass 1 rulings, round 2): every reader shows no completer otherwise. In the BFF the run row's `CompletedBy` is that view (`IpWizardRunRow.CompletedBy`: the column only at Completed, else none) and only `IpWizardRunWriter` reads the raw column (`StoredCompleter`); the commit's answer and the IP fact read carry no completer at all; the b3 Decision Record names a completer only from a Completed run. Completion replays the row's inputs: a completer cannot change members, offices, basis or approvers.

### Who writes it

Only the BFF, as the application, through `IpWizardRunWriter`. The create-rules registry refuses every generic create, update and delete of the table (`CreatedOnlyByItsWriter`), Repair never sweeps it, and no field mapping is applied to it. The IP roles hold **no privilege** on it (`scripts/Set-IpPartySchema.ps1`, `$ServerWrittenTables`; uac-r2 pass 2 K7): the stored inputs and member lists are read only by the BFF, and a family reader sees a run's status through a BFF read rebuilt from rows they can read (tracked on #4128). The Secure Record Owners team keeps Read (`config/secure-record-owner-role.json`): an owner team needs it to own secure rows. Plugins are not used (ADR-002).

### What it never holds

No title, name, claim, abstract or other free text (ADR-015): ids, codes, dates, counts and statuses only. No landing columns (a run is never imported). No owner, access or secure column of its own: access follows the family.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipwizardrun` / `sprk_ipwizardruns` |
| Ownership | User-owned; audit enabled |
| Primary name | `sprk_name` (text 100, application-required): "Wizard run &lt;run id&gt;" |
| Owner | The resolver's answer for a child of the family (`RecordOwnershipResolver`, secure-if-any): the family's business unit team, or the Secure Record Owners team under a walled family |

## Alternate key

| Key | Columns | Purpose |
|---|---|---|
| `sprk_ipwizardrun_runid` | `sprk_runid` | One row per run id in the environment |

## Columns

| Column | Type | Description |
|---|---|---|
| `sprk_runid` | Text 100 | The run id (a GUID in "D" form) |
| `sprk_regardingipfamily` | Lookup `sprk_ipfamily`, required, Restrict | The family the run is bound to and every member joins; the family stamp (ADR-034) and the row's one parent |
| `sprk_basisrightid` | Lookup `sprk_ipright`, RemoveLink | The right the members are created from. A citation (`RecordOwnershipResolver.CitationLookups`), never filing |
| `sprk_action` | Text 40 | The wizard action code (`paris-filing`, `pct-national-phase`, `ep-validation`, `unitary-effect`, `divisional`, `continuation`) |
| `sprk_createdbyperson` | Lookup `systemuser`, RemoveLink | The user who started the run: the decider of its Decision Record. The standard creator-person column (task 146 c1-r1): created here with the table, stamped by the owner answer, field-secured and verified by `scripts/Set-ChildRecordCreatorPersonSchema.ps1` (run its `-Apply`, then `-Verify`, after this script and before a BFF that writes run rows deploys) |
| `sprk_completedbyid` | Lookup `systemuser`, RemoveLink | The user who completed a run another user started; set once, by the server. Before Completed: the pending completer, which no reader shows as the completer; from Completed: the completer |
| `sprk_inputs` | Memo 100000 | The validated inputs as canonical JSON (members with office, facts, confirmations, approver ids and dates; the matter id). Ids, codes and dates only |
| `sprk_inputshash` | Text 64 | SHA-256 of `sprk_inputs` (lower-case hex), computed by the writer |
| `sprk_members` | Memo 100000 | The members as created (JSON array: index, member key, right id, status, refusal code, links pending; task 037b b3b: `linkDrops`, the count of coded drops the completion job recorded for the member, present only when above 0; the run's Decision Record carries their sum, a count only; b3b pass 1: `dropped` = `true` on a member whose listed right the job dropped as a member (`listed_right_missing`, `run_key_right_mismatch`): it keeps its right id, but the Decision Record does not list it as created) |
| `sprk_membercount` | Whole number 0-200 | How many members the run asked for |
| `sprk_createdcount` | Whole number 0-200 | How many member rights exist for the run |
| `sprk_status` | Choice (local) | Started (100000000), Completing (100000001), Completed (100000002), Failed (100000003). Default Started. Completed is final |
| `sprk_statusreason` | Text 100 | A reason code when the run failed; never free text |
| `sprk_linkspending` | Yes/No | Some member's links are not complete yet |
| `sprk_attempts` | Whole number 0-1000 | How many times the background job has tried the run |
| `sprk_redrivecount` | Whole number 0-1000 | How many times an administrator re-drove a failed run |
| `sprk_completedon` | Date and time | When the run reached Completed |

## Access

- Child of the family in `SecureChildLineage` (`sprk_regardingipfamily`), never externally visible (`ExternalMarker.Never`; `config/external-collaborator-role.json`).
- Secure Record Owners role: Read on the table (`config/secure-record-owner-role.json`, kind `child`); the refusal probe and the role sync are pending until the table exists in dev.
- Record family edges: `Filing | sprk_ipwizardrun.sprk_regardingipfamily -> sprk_ipfamily | Stamp | secure`.

## Negative checks (`-Verify`)

No free-text-named column, no custom column outside the specification, no hierarchical relationship, no plugin step.
