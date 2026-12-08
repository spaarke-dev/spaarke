# Rules engine identity (OQ-2): unified-access-control-r2 conditions (2026-12-08)

> The owner decided OQ-2 on 2026-12-08. uac-r2 agreed the same day, on the conditions below. These conditions are binding for tasks 030, 031, 036, 037 and 061–064, and are written into those POMLs. Before 062/063 merge, uac-r2 reviews: the census entries, the family-plumbing diff (§3a) and the per-right access filter on batch reads.

## 1. Request path (preview, commit, decision closure)

- **What "authorized as the signed-in user" means:**
  - The BFF checks the user's record access on every right and family the operation reads or writes.
  - It then writes app-only, as the BFF managed identity, and records the user as RequestedBy.
  - There is no OBO to Dataverse (ADR-028).
- Each such write path has a `PersonBearingWriters` census entry naming the user it records.
- **Batch reads** (docket build, impact preview) check access **per right**. A right the user cannot read is left out entirely; it is not returned with its facts nulled, and nothing reveals that it exists.

## 2. Background path (ADR-004 queue, ADR-036 schedule)

The pattern to copy is `SignalReevaluationJob` and `TodoGenerationService`.

- **(a) Identity:** app-only, as the BFF managed identity. Each creating path gets a `PersonLessWriters` census entry (`RecordOwnerAssignmentCensusTests`) with its reason, e.g. "scheduled renewal periods: nobody asked". RequestedBy and `sprk_createdbyperson` stay null.
- **(b) Owners** come from `RecordOwnershipResolver`, as a Routed census entry: tasks and renewal rows get the right's or family's team. The engine never picks or carries an owner.
- **(c) "Rules engine" is a marker, not an identity.** Record it as an actor code plus the engine's stamps (rule key, release, run id), never as a systemuser, app user, contact, team or person row. The creator column grants access, so a person-shaped row there would let people inherit access through it. Never share to it, and never add it to a team.
- **(d) No confused deputy:**
  - Queue messages carry ids only. On dequeue, the job reloads the right and decides from the data.
  - A user can never name the target of a background write.
  - When a user action starts a chain (decision closure → completion Action → next period), the user's part is authorized in the request. The follow-up writes are derived from that record only.
- **(e) No new privileges:** no new Dataverse privilege or app user for the engine. If task 063 needs a privilege the BFF app user lacks, that needs an owner go; it is never self-granted.

## 3. The IP family as an ethical-wall (secure) root

- **(a) Family plumbing,** in one change set, before any engine write lands:
  - `sprk_ipfamily` joins the core roots.
  - Every IP child goes into `SecureChildLineage.Children`, `config/secure-record-owner-role.json` and the census `ChildTables`:
    - `sprk_ipright`, under the family;
    - `sprk_iprenewal`, `sprk_ipdesignitem`, `sprk_iptrademarkclass` and `sprk_iprightlink`, under the right;
    - `sprk_event`, through `sprk_regardingipfamily`.
  - `CoreAncestorResolver` derives the family stamp.
  - `SecureFamilyConsistencyTests` must pass. The diff goes to uac-r2 for review (a gate).
- **Clarification (uac-r2, 2026-12-08):** each IP table enters the secure lists in the same change that adds its write path, and no engine write path to a table merges before that table's plumbing. The core root and the family stamp go in the first change that gives the family children: IP task 030 (it precedes 031 in this project).
- **(b)** Background writes on a walled family go through the same resolver, so they are owned by the Secure team.
- **(c)** Nothing emitted outside the family may carry walled content to people outside the wall. That covers docket views, impact previews, release reports, notifications, provider instructions and Decision Records (secure-if-any applies through their subject). **Owner, 2026-12-08: walled records are treated like any other record.** The engine runs on all records, walled or not, unless a user switches it off. Each output shows a person only the records they can access, so walled items are left out with no aggregate count.
- **(d)** If a family enters or leaves a wall during a run, the resolver decides at write time and the reconciler corrects. Ownership is never cached across a run.

### §3c carried into code (uac-r2, 2026-12-08; reviewed with the task 030 plumbing)

1. **Absent everywhere.** No total, page count, rank gap, "N more" or summary text counts a walled item. Notifications and digests are built per recipient after trimming. Test: an outsider's result equals an insider's result minus the walled items, with nothing that counts them.
2. **Stored outputs inherit the source's access.** Anything stored about a walled record (deadline, alert, fact row) is a child of that record, owned through `RecordOwnershipResolver` (the Secure Record team when the source is secure), with `sprk_createdbyperson` only when a person started it. An output combining several records is trimmed per reader at read time and never stored as a combined row.

## 4. Background fact reads

The engine's fact reads in a background run see walled rights, by design. Their results may flow only into writes on the same family, or into outputs that obey §3c.

## Tests uac-r2 requires (must-fire and must-not-fire)

- A user without access to right X sees nothing of X in a preview or a batch read.
- A walled family's renewal task is owned by the Secure team.
