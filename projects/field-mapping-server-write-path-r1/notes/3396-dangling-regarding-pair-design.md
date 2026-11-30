# #3396 — regarding pairs that name a deleted record: design note (report-only)

Owner: field-mapping-r1, taken 2026-11-30 (owner "Take it here"). Access review: UAC-r2 (owner of RecordContainerResolver's rules).
Status: DESIGN, not built. Facts below were read from `origin/master` on 2026-11-30.

## 1. Problem

A polymorphic regarding pair is `sprk_regardingrecordtype` (a lookup to `sprk_recordtype_ref`) plus `sprk_regardingrecordid` (plain text).
The id column has no referential integrity (`RecordContainerResolver.cs:1465`), so deleting the named record leaves the pair in place.
The resolver then cannot decide the container of the row or of anything below it:

- **Pair is the only link:** the walk reads a missing row, giving `container_ancestor_unresolved` (409).
- **A typed link names a different, live record:** the pair disagrees with it, giving `container_ancestor_ambiguous` (409, `:1588-1608`).

Both fail closed: nothing is written and nothing is shared. But the records stay undecidable indefinitely, and nothing names the cause.
Matters and projects are deleted with the platform form's Delete button. The BFF has no delete path for them, so it never sees the delete.

## 2. Decision (agreed with UAC-r2, 2026-11-30)

**Report only.**
- A scheduled BFF job finds pairs whose named record no longer exists and reports them.
- It writes nothing to Dataverse.
- It changes nothing in RecordContainerResolver.
- Clearing or repointing a pair is a later owner decision, because it changes what the resolver decides; UAC-r2 reviews it before any merge.
- No plugin (ADR-002).

## 3. Which rows

The resolver reads the pair on 12 tables (`ChildAncestorLinks.ByEntity`, `HasPolymorphicRegarding`; corrected 2026-11-30 from 11: `sprk_billingevent` joined the walk in ebilling-r1 task 026):
- with a type column: todo, event, memo, invoice, workassignment, project, communication, analysis, reportcard, servicerequest, billingevent;
- pair id only, no type column: document (`pairType: false`, `:1917`).

A dangling pair on these tables strands records. The other 10 pair-carrying tables are not walked, so a stale pair there strands nothing:
communicationthread, decisionrecord, externalidentifier, invoiceapproval, invoicecorrection, invoicesubmission, kpiassessment, navitem, notificationoutbox, signal.

**Proposal (Q2):** scan the 11 walked tables. Take the list from the resolver itself, not from a copy (§5).

## 4. What the job reports, per row

| Field | Meaning |
|---|---|
| table, row id | the row carrying the pair |
| type logical name | from `sprk_recordtype_ref.sprk_recordlogicalname` (cached for the run) |
| pair id | `sprk_regardingrecordid` |
| category | `target_missing` (the named row does not exist); `type_missing` (pair id set, no type); `type_unknown` (type row missing, or its logical name blank); `id_not_guid` |
| typed link disagrees | yes/no: the row also has a typed lookup (the resolver's set for that table) naming a different record, the *ambiguous* case (UAC-r2's request) |
| pair only | yes/no: no typed lookup is set, the *unresolved* case |

The report contains ids and table names only, never record names or field values. It is written as one structured log line per finding, prefix `[REGARDING-PAIR] run={RunId}`. It is capped per run (proposed 500 lines), and a summary line gives the counts by table and category. The same counts go in `JobRunResult` details. An administrator then fixes rows by hand, as on dev today.

**Document rows have no type column.** The job checks a document's pair id against the tables the resolver can walk to (matter, project, and the intermediates in its map). If no row matches, the finding is `target_missing (untyped)`.

## 5. How it works

- **Identity:** app-only `IGenericEntityService`, resolved from the job's own scope, like `DeletedDocumentIndexSweepJob`.
- **Pages:** rows where `sprk_regardingrecordid ne null`, any state, selecting the pair, the table's typed lookups and the id. Paging cookie, 5000 per page.
- **Type map:** each distinct type id is read once per run.
- **Existence check:** pair ids are grouped by target table. Each group is one `in` query of up to 100 ids, selecting only the id. Ids not returned are missing. There is no per-row read.
- **Typed lookups:** taken from the resolver's per-table map. The map is private today (`ChildAncestorLinks.ByEntity`), so the plan adds one read-only internal accessor (table → walked? / typed columns). This changes no behaviour and no pair rule, but it touches the resolver file, so it is listed for UAC-r2's review. **Alternative:** a copy of the list, kept equal by an ArchTest. That is a second list to drift, so it is not preferred.
- **Schedule:** ADR-036 `IScheduledJob`, registered with `AddScheduledJob<T>(cron, enabled)` in an existing module. Weekly, at night. **Off by default** (`Enabled=false` option, the kill switch), turned on per environment. It honours `Scheduling:RunScheduledJobs`.
- **Cost:** one read per page plus one `in` query per 100 distinct targets. On dev this is well under 100 calls.

## 6. Placement and justification (root §10, §11)

- **Existing:** the closest code is `SecureRootInheritance.ExistingPairParentAsync`, which checks a pair's parent exists but only for BFF-managed project pairs, at write time. The pattern to copy is `DeletedDocumentIndexSweepJob` (list, then confirm missing). `SecureChildShareReconciliationJob` belongs to another project and is not edited.
- **Extension:** extending `SecureChildShareReconciliationJob` would mix one project's share reconciliation with schema hygiene that it does not own. Extending `ExistingPairParentAsync` would put a cross-table scan into a write-time helper.
- **Cost of doing nothing:** records filed under a deleted matter stay undecidable and fail every upload with 409, and the secure-child job reports a failed run every time. Nothing names the cause, so each case is found only by hand (as #3390 was).
- **New surface:**
  - one job class with its options and registration;
  - one internal accessor on the resolver;
  - no endpoint, no package, no Dataverse column, no write.
- **Placement:** the BFF, under ADR-052 (scheduled work goes through ADR-036, not a hand-rolled timer).
- **Publish-size delta:** to be measured.

## 7. Tests (ADR-038)

- **Unit, job:**
  - a missing target is reported, and a live one is not;
  - pair-only versus typed-disagrees is flagged correctly;
  - `type_missing`, `type_unknown` and `id_not_guid`;
  - an untyped document pair;
  - the per-run cap with a correct summary;
  - `Enabled=false` runs nothing;
  - no write call is ever made (the mock throws on create, update or delete).
- **Unit, accessor:** it returns exactly the 11 walked tables and the same typed columns the resolver compares.
- **ArchTest:** the job is registered through `AddScheduledJob`, so the existing placement guard is satisfied.

## 8. Owner questions

- **Q1. Turn it on for dev after merge?** Recommend yes, once, by its option, then read the report.
- **Q2. Scan only the 11 walked tables, or all 22?** Recommend the 11. A stale pair on the other 11 strands nothing.
- **Q3. Later clearing:** out of scope here. If wanted, a separate change, reviewed by UAC-r2.

## 9. Related

- #1627 (open): a pair-only regarding still decides the document container without an AppendTo check. Not changed here.
- #3390 (8 dev documents): fixed as dev data by UAC-r2 with the owner's go.

## 10. UAC-r2 review of this note (2026-11-30): approved, with conditions

The design is approved: 11 tables, the categories, the disagree and pair-only flags, ids only, a per-run cap.
It uses the read-only accessor, not a copy (the resolver documents exactly one mapping).

Conditions:
1. The accessor is `internal`, returns immutable data, and is built from the same `ChildAncestorLinks` instance the resolver walks, with no second construction.
2. It is pure data. It has no method that resolves, decides or bypasses anything, and no behaviour in `RecordContainerResolver` changes.
3. A test asserts that the accessor's table set equals what the resolver walks.
4. The PR goes to UAC-r2 for access review before merge. The job stays report-only and off by default; clearing a pair is a later, separate owner decision.
