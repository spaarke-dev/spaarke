# Task 015 slice 4d-4: field mappings on a bulk load (design)

Status: draft for review by uac-r2 and field-mapping-r1. Read at 2022f5509b. No build or test was run, and no live environment was read. **(I)** marks an inference without proof.

Paths:
- `RC` = `src/server/api/Sprk.Bff.Api/Services/RecordCreation`
- `FM` = `src/server/api/Sprk.Bff.Api/Services/Dataverse/FieldMapping`
- `SD` = `src/server/shared/Spaarke.Dataverse`
- `INV` = `SD/Invariants`
- `Repair.cs` = `RC/RecordCreationService.Repair.cs`
- `Mapping.cs` = `RC/RecordCreationService.Mapping.cs`

## 0. Decided 2026-12-24 (D-ON-27): a finished import has its mapped fields filled

The owner: "When an import is completed it must have whatever field mapping fields completed. Whether this happens in one step (the import completes it) or two steps that is a matter of what is most efficient technically."

This replaces the small version, and it widens D-ON-26: the assigned people and firms are filled too. **Where this section and a later one differ, this section wins.** Nothing is built before uac-r2 and field-mapping-r1 agree.

**How it is done: values in the load, checks and access work after it.**

| Step | What | Why there |
|---|---|---|
| 1. Load | The row is sent once, with its mapped values in it | The parent rows are already read once per chunk for stamp and level. A separate fill step would write every filled row a second time: about 2,000 more calls of 500 for one million rows, and each row would be listed as changed again for the external-access pass (staging plan, "Post-load reconcile capacity"). Arithmetic, not a measurement |
| 2. Access work after the load | As planned already (staging plan B6): assigned-access jobs for matters and projects, and the membership reconcile | This is the slow part, and it stays out of the load's calls |
| 3. Verify (061) | Asks the same shared mapping member, check-only, whether any row of the batch still lacks a mapped value. The batch is not released while one does | Makes "completed" a checked fact |

If the pacing trial shows the load cannot carry it, the same shared member can run as a separate fill step over the batch. The rules would not change.

**Rules**

- The source file wins. Only an empty column is filled.
- Assigned columns are filled on Create only. On Update an Assigned change stays refused (contract, row 12), as a normal save maps at create only.
- The source is the row's own filing parent, and every gate of sections 1 and 5 stands: Secure source, Restricted source, unknown metadata, access-model columns.
- Repair does not change: it still never fills assigned columns. The shared member takes the set of columns its caller may not fill, and only the load's set leaves the assigned columns out.
- Display copies, the secure flag, the Access Permission, the inheritance record, the security unit and the container are never filled.
- Rows a later stage loads (staging plan B1, B2, B4, B8, B9) get their mapped values in that stage, and Verify asks about them too. A project filed under a record is one of these: its mapping runs when it is re-filed, not in the load.

**What changes in the later sections**

- Section 3: the `MappingPlan` fact no longer needs the conferring list in order to leave those columns out.
- Section 4: "never overwritten" and "may be filled" stand, with the Create-only rule above for assigned columns.
- Section 6: "Conferring columns are never mapped" no longer holds for the load. `RecordColumnSupply` names this derivation as a second supplier of the assigned columns of event, communication and document.
- Section 9, PR 3: the owner-answers contract stays as it is, if uac-r2 agrees (U3). "Later (061)": a plan-only Repair cannot see assigned columns, so 061 asks the shared member with the load's set.
- Parity corpus: assigned columns are compared with a normal create, all others with Repair.

## 0a. uac-r2's ruling (2026-12-24, on c2cfcdb14f): U1 to U4 AGREED, with these rules

It wins over every other section, section 0 included. uac-r2 read the code and ran nothing.

**Access on event, communication and document:** none follows from the columns themselves. The materializer grants, and the access composition (`CallerPrincipalResolver`) asks, only for project, matter and work assignment. People reach these rows through the parent. So these three tables need no post-load access step.

1. **(U1)** The "never fill" set is a required argument with no default. The guard pins which set each of the two callers passes: Repair today's, the load the smaller one.
2. **(U1)** The shared member refuses to run for any table but event, communication and document when the set leaves assigned columns out.
3. **(U2)** This derivation is a supplier of exactly the assigned columns `RecordColumnSupply` already lists on the three tables. Filing lookups, the pair, access columns, and document links (contact and organization too) keep their suppliers. An active rule that targets one of those is named in the validation report as a field that will NOT be filled, before the approval; Verify counts it as reported, not missing.
4. **(U3)** The conferring list is dropped from the owner-answers response. An ArchTest pins that the access composition and the materializer cover exactly project, matter and work assignment; its message says that adding a table reopens this ruling. Must-fire and must-not-fire controls.
5. **(U4)** The validation report states, per table and column, how many rows will get a person or firm from their parent. The approval's hash covers that and the active rules (F3 (a)).
6. A value is copied only from the parent as read in this chunk, and only when the owner answer and the gate both allow it. Secure, Restricted, unknown: nothing. One test per case with an assigned column.
7. A file value always wins, also when it names somebody else than the parent does.
8. Row 11's `sprk_assignedto` default runs after the mapping and never replaces a mapped value.
9. **Re-run.** An empty assigned column may be filled on Update only when ALL hold: this same batch created the row, the batch is not released, the row is unchanged since the load (check 207), the column is read as empty, and the send carries the row version. Every other Assigned change on Update stays refused. Test the whole sequence, and one test per condition failing.
10. **Verify** blocks on "the member would fill this now" and on "could not be told". The definite "nothing" answers (no source, several parents, Restricted source, empty source value, misfit, email marks) are counted by reason and do not block. A row a person changed after the load is listed for a person to settle and does not block for ever.

**Not covered: projects and matters,** where assigned columns do give access. Mapping a project when it is re-filed (B2) needs its own design to uac-r2: the BFF path, the materializer's No Access and Secure rules, and one `AssignedAccessCreateGrant` job per root after the mapping. The B6 jobs run after the last stage that can change a root's people; release waits for them.

**Conditions on PR 2 (the open (I) points):** a mapped party must not change the stamp answer, else it is left out; no email mark on an ordinary document.

**Owner question 2:** uac-r2 agrees with (a), exactly the mapped columns, removed after the window with a check that it is gone. Owner's go per environment.

**Passes:** PR 1 one, plus field-mapping-r1's review; PR 2 two on the final head; PR 3 one. `ClosedToLoads` stays until uac-r2 agrees to open a table.

## 0b. field-mapping-r1's review (2026-12-24, on c2cfcdb14f): F0 to F3 AGREED, with these conditions

Read on master 437893234b; no tests run. It wins over the later sections.

**The shared member (PR 1)**

1. **(F0) A fixed floor inside the member that no caller can shrink:** `ProtectedFromMapping`, `AccessColumnsNeverMapped`, the pair and resolver columns, display copies, search-index columns and the app-only refusals. The parameter is "also never fill", with a reason per column. Repair adds the conferring columns (canonical and bound); the load adds none on Create.
2. **The operation is an argument.** `MappedTargetFit.Check` asks `IsValidForUpdate` only. `ColumnMetadata` gains `IsValidForCreate`, and the caller says Create or Update.
3. **(F2) `MappingSourceResolver` tells a record-type read fault (undecided) apart from several parents, a bad pair id or no type (definite).** Repair may treat both the same.
4. **(F2) `ApplyFillOnly` exposes the faulted rules** as an optional parameter, as `ApplyAll` has. Undecided for the load; Repair does not pass it.

**The load (PR 2 and 3)**

5. **On Update the load leaves the conferring columns out**, except as uac-r2's rule 9 allows. An environment can add conferring columns without the `sprk_assigned` prefix, so the job needs the bound list for Update rows; a missing list is undecided there. **Settled in §0c: the list stays.**
6. The copy gate's Unknown is undecided and Secure is the check's refusal: call the gate, not Repair's wrapper, which merges them. An empty Access Permission on the source is Standard (definite); only an unknown value is unreadable.
7. **(F1) A pair naming a contact or organization maps nothing and is reported.** `non_filing_source` stays for any other non-filing table. A normal create does map from one when an environment has such a profile (none is seeded), so the validation report shows how many rows that leaves unfilled. Stated exception to D-ON-27, for the owner to hear. Contract row 3 and the C1 row in section 3 are corrected.
8. Row 11's event default runs after order 290 and sees the mapped value.

**(F3) The rules hash** covers every source and target pair the load can use: the profile id or "no profile"; every active rule's id, source and target field, both field types, mapping type, default value, expression and execution order, in a fixed order. Validation is refused when a pair has more than one active profile. The hash is compared with the same read whose rules are then used, at the start of every run, on a resume and in each later stage. Secured flags are not in it; they are read fresh per load.

**Verify (061)** asks with the operation the load used. Only "would fill now" fails a row. When a parent changed after the load, the shared member fills the row under uac-r2's rule 9 and Verify runs again.

**Parity corpus** names one more difference: a create may fill an Access Permission on a document or communication from a rule; Repair and the load never do (confirmed with a condition, §0c).

**PR 1 review:** field-mapping-r1 gets the exact head. It looks for no behaviour change in Repair, create or push, existing tests unedited apart from the guard, the exemption moved with `Uses = 1`, the caller pin with must-fire, and the size delta.

## 0c. uac-r2's second ruling (2026-12-24, on e26dc6cb1d)

It wins over 0a and 0b where they differ.

**The conferring list stays on the owner-answers response, for Update rows** (replaces the first sentence of rule 4; its ArchTest stays).

- Per table, the union of the canonical and the bound registry, as Repair reads it; column names only.
- An empty list for a table is an answer (document and communication have none today). A missing list, or a table missing from it, is undecided. Test both.
- On Update a listed column is left out unless all of rule 9 holds. The `sprk_assigned` prefix columns are left out in the same way, also when the list does not name them.
- Rule 5's counts do not depend on the prefix: count every mapped lookup to a contact, organization, account or user.

**Access Permission on a document or communication:** a create may fill it from a rule; Repair and the load never do, it is inherited only. Condition:

- A rule that copies the filing parent's own Access Permission is covered by the inheritance, and is reported as that.
- Any other active rule that targets it on these tables stops the validation for that source and target pair, with its own code. A real case goes to uac-r2.
- Tests for both, and for a table without such a rule.

**The fixed floor is agreed** (replaces "the whole set" in rule 1).

- The guard pins three uses: Repair adds the conferring columns; the load adds none on Create; the load adds the conferring list on Update.
- Rule 2 stays: with no conferring columns added, the member runs only for event, communication and document, and only for Create or under rule 9. Built with the load's caller (PR 2); Repair is the only caller in PR 1.
- One test that a caller cannot take a floor column out; one that the floor equals what Repair leaves out today, per table, minus its conferring columns.

**ip-module-r1 (2026-12-24, design agreed there, not built):** Repair gets one more rule, for `sprk_ipright` only. A column its family once filled and a person emptied is not filled again (`sprk_familyvalues`). It reaches the shared member through Repair's "also never fill" map, per row, with its own reason. Verify (061) counts such a column as reported, not missing. Whether an import writes the `sprk_familyvalues` entries is open: settle it with 4f or 070. Tell ip-module-r1 when PR 1 is merged.

## 0f. uac-r2's answer on PR #4630 at 8eeadec4b8 (2026-12-24, both passes)

The rule is confirmed; seven small fixes come before the merge. Rulings: an account is a party like a contact (0b named two by mistake), so the party tables come from `CoreAncestorTaxonomy.PartyRegardingColumns`; target metadata, a choice's label or a lookup's name that was not stated is "could not be told"; `ConferringColumns.Added` is checked against the set. After the fixes uac-r2 reads the difference itself; field-mapping-r1 confirms the party and `Added` points.

**Conditions for PR 3**, beside 0e:

1. The report says when a field-secured column was copied (`SecuredCopies`), before any load.
2. A rule that cannot work (a Default that does not convert, an unknown mapping type, a rule on an access-model column) is refused by validation, or the result carries the engine's warnings.
3. The parent read asks only for source columns whose rule can fill something, so one unreadable column does not refuse every row.
4. The profile read is PR 3's own: several active profiles, missing rules and a further page each count as "not told". `DataverseWebApiService`'s reader does none of the three.
5. `PlanFor` as Verify's question: state the operation to ask with, and how a row the Secure pass handled is answered.
6. Two rules on one column with the same execution order: the contract fixes the order.
7. The conditional write that `SameBatchRefill` relies on is the writer's duty, with a test.

**The access-conferring list (uac-r2, same day):** its data moves to `RecordColumnSets`; the BFF member is built from it, unchanged. The check in `PlanFill` covers the canonical list only: columns an environment adds in its `Membership` options are the caller's duty. Before a load ever maps a matter, project or work assignment, the B2 design must answer for those.

**With its AGREE at 9adeaaf5cc (condition 1 is done there):** a linked record whose name really is blank refuses the row where a rule writes the name as text; PR 3's report groups such rows by source column. A missing `MaxLength` does not refuse (Dataverse refuses a text that is too long); PR 3 names it in `MappingPlan`'s contract as the one part that may be missing.

## 0g. PR 3 part a as built, and what task 037 must add (2026-12-24)

The writer states the supplied columns, the loading identity, the mapped creator, "not released" (only after it read the batch as Loading in the same call) and the version the update is conditional on. A row whose parent is in the same call is refused with `onboarding.parent_in_same_call`. The owner answers carry the access-conferring list per table.

**The owner is its own input of a row, never a column.** A source column that names `ownerid` in any form is refused.

**Not possible yet, bound on task 037 with its durable ledger** (`IBulkWriteLedger` has only an in-memory form today). Before the first load:

1. The ledger records each confirmed create (source id and record id), also of a chunk that did not finish and of a create settled after an unknown outcome. Then the writer states `CreatedByBatchId`, and a row the record says was created but that is gone is reported and never created again. Until then `CreatedByBatchId` stays null, so rule 9's refill does not happen and a gone row of an unrecorded chunk reads as a new one.
2. The same batch can load a row again on purpose (the refill after a parent changed, 061). Today a recorded chunk is skipped and changed content is refused.
3. The ledger key gets a part for the call or level: today a second call for one batch and table is refused `ledger-input-mismatch`, so parents and children of one table cannot load one level after the other.

4. `LoadingIdentityId` is not in the chunk hash, so a refusal recorded because it was missing or wrong is replayed after it is corrected. The ledger settles this (such a refusal is not recorded, or the identity is part of the entry).

**Known limits:** two rules on one column with the same execution order: a load takes them by rule id, Repair in the order the server returns them; the validation (034) reports such a pair of rules. A Concat or Template rule that also reads an access-model column still fills from its other columns, with that part blank, and is reported as filled; 034 reports such a rule before the approval.

## 0h. PR 3 part b as built (2026-12-24)

`MappingPlanSource` (one per load) with `MappingPlanLoader`, `RecordTypeTableLoader` and `MappingParentLoader`; `ColumnReadProof` is the one rule for a proven field-secured column, used by the writer and the loader; `FilingParentFillSummary` adds up `PlanFor` results for 034, 037 and 061 without a value or a record id; rule warnings and the source column without a label are carried on `FilingParentFill`.

- **Cost, tested:** 1,000 rows under 10 parents in two chunks: one plan read in all, one parent read per chunk.
- **Only an answer is kept for the load;** what could not be told is asked again by the next chunk.
- **Verify (061) asks `PlanFor` with the operation the load used.** Rows of a Secure family are refused by the load and written by the BFF's create path, which maps them itself. uac-r2 agreed: 061 does not ask `PlanFor` about them and checks them with Repair's plan-only answer.
- **Privileges the reads need (task 021; owner's go):** Read at GLOBAL on `sprk_recordtype_ref`, `sprk_fieldmappingprofile` and `sprk_fieldmappingrule`. At a narrower depth Dataverse leaves rows out and says nothing, so a missing profile would read as "no profile": the role's check has to prove the depth. Also Read on every source table, on `systemuser`, `fieldpermission`, the field security profiles and their user and team links, `role` only when the profiles do not suffice, and entity metadata.
- **Lasting or not (uac-r2's fix 1):** a refusal states itself whether the source row alone causes it (`IsLasting` on the check, derivation, decision and row result; default no). A chunk is recorded only when every refusal in it is lasting, so what could not be told, a refused owner answer or a fault is judged again on the next run. Rows already written are found by landing key and updated.
- **Nothing where something is always held is no answer (fix 2):** an empty record-type catalog, a loaded table without a record type, and a profile without any rule row are "could not be told". Provisioning seeds all six types; `sprk_communication` was added later, so the check before the first load (037) also proves that the catalog holds the type of every loaded table.
- **For 034:** a Copy rule without a source column, or with one the table does not have, gives no engine warning, only "no value" on its target; 034 finds it from the metadata.

## 0i. What the IP merge asks of this code (2026-12-25; ip-module-r1's rehearsal d56c1dc3a5, read only)

Do these in the merge that brings the IP project to this branch, before anything else is built on it:

1. **Purpose key.** IP adds `sprk_purposekey` to `sprk_fieldmappingprofile`; a pair may then have several active profiles, and every general read takes the BLANK one only. `MappingPlanSource` must do the same: filter the profile query on `sprk_purposekey` null, exactly as the pair reads do, so a load and Spaarke's own writers choose the same profile (ip-module-r1, 2026-12-25; null is the stored form of a blank as far as they know, not tested on this column); only profiles with a purpose = "no profile". As it is, a pair with one purpose profile and no blank one would be mapped by it, and one with both would be `SeveralProfiles`. The column must exist in the environment first. Tests for the four cases.
2. **`Reject` on `CheckResult` and `InvariantRowDecision`.** Both sides added a parameter (ours `isLasting`, theirs `details`): keep one form that carries both, and pass both on in `RecordInvariantRegistry` (two places). An IP rule says "not lasting" until it states otherwise.
3. **IP links stay refused** (event, communication, document) until uac-r2 and we decide what a loaded row under a family or a right gets, and the column policy of the IP tables (4f, task 070). Those refusals are lasting, so opening them needs the ledger's check version (task 037).

## 0e. Conditions for PR 3 (field-mapping-r1, 2026-12-24, with its AGREE on PR #4630 at 8eeadec4b8)

Both before any load runs. `FieldMappingFromFilingParentJudgment.Apply` drops two things `PlanFill` returns:

1. **`SecuredCopies`**: carry it in `FilingParentFill`, and have the load report each value copied from a field-secured column by rule, source column and target column, never the value (Repair logs the same).
2. **`AccessModelColumns`**: a rule that reads an access-model column gets its own reason in `Targets`, or the list is carried, so a report can name the rule (Repair warns).

Lookups by alternate key: a create cannot carry one today. If a caller ever does, the fix belongs in the shared `SnapshotSuppliedColumns` and `HoldsValue`; tell field-mapping-r1 when PR 3 needs it.

## 0d. field-mapping-r1's points for PR 2 (2026-12-24, with its AGREE on PR 4614 at 489c536e1e)

The shared member is named `FilingParentMapping.PlanFill` in the code; this design's `Map` means it.

1. A lookup that `OwnershipLookups.IsSecureOnly` names is not a filing parent for mapping: leave it out of the `parents` passed to `MappingSourcePrecedence.Decide` and out of the source check. Needs its own test.
2. The new caller of `PlanFill` needs field-mapping-r1's review and uac-r2's (the caller pin changes with it).
3. A never-fill column with the caller's own reason still gets the engine's warning that the server manages the field. The code is right, the text is not. Give it its own text, or no engine warning, in PR 2 or later (the IP module's emptied columns will show it more often).

## Summary

- Move the pure middle of Repair's mapping step into one shared member. Repair and the bulk load both call it, so they cannot drift.
- The registry gets one derivation (order 290) that proposes values and one check (order 320) that refuses a row when the answer could not be told.
- Only event, communication and document do real work. An accepted matter or project has no filing parent on this path.
- **The seeded rules fill nothing under "same as Repair".** Every seeded rule onto event, project and matter copies an `sprk_assigned*` lookup (`DataverseWebApiFieldMappingSeeder.cs:179-290`). Repair never maps access-conferring columns (`Repair.cs:1575-1607`). Only profiles added in an environment have an effect. See owner question 1.

## 1. What Repair does today

In order (`Repair.cs`):

1. Reads the whole committed row (:1118-1128).
2. Plans missing core stamps (:161-180), then decides the owner (:182-184).
3. Skips mapping if the owner step blocks it (:203-211): owner undecided or faulted, stamp plan faulted, or Secure team not yet the owner.
4. Maps (:1143-1409), as below.
5. Adds missing stamps (:214, :1720-1744). An empty patch writes nothing (:227).
6. Applies the app-only, private-message and engine-event refusals (:242-280).
7. Makes one conditional write (:286). On a version conflict nothing is written or retried (:288-298).

The mapping step:

| Point | Rule | Evidence |
|---|---|---|
| Which tables | Only where `MappingApplies` | :1148; `RC/RecordTableRules.cs:1515` |
| Source | The pair first, else the single typed parent. Several distinct parents, or an unreadable type: undetermined. Stamps count as copies, not as sources | :1157-1177; `FM/MappingSourceResolver.cs:76-144` |
| Must be a filing parent | The source must be among the parents the owner was decided over | :1179-1188 |
| Profile | The active one for (source table, target table), active rules only. A read fault maps nothing and warns | :1193-1211 |
| Metadata | Source or target unknown: nothing | :1219-1230 |
| Source read | One read: copyable, gate and access columns | :1235-1250 |
| Secure source | Nothing | :1252; `RC/MappingWriteGates.cs:41-137` |
| Restricted or unreadable source level | Nothing, unless the row itself is Restricted | :1258-1270 |
| Secured source column | Copied | :1435-1469 |
| Access-model column | Never copied, secured or not | :1450-1455 |
| Unknown `IsSecured` | Nothing is mapped | :1435-1469 |
| Fill only | Yes: Copy, Default, Concat and Template | :1294; `SD/FieldMapping/CreateTimeFieldMapping.cs:130`, :342-396 |
| Lookups and text | A lookup is copied as a reference. A text target gets the formatted label | `CreateTimeFieldMapping.cs:342-375` |
| Protected targets | Server-owned, autonumber, owner, creator, access, pair, conferring and search-index columns | `Mapping.cs:253-276`; :1277-1286, :1555-1607 |
| After the engine, per column | Left out: app-only, email-document link, never-mapped, a value that would file the row, blank, misfit | :1308-1350 |
| Any fault | Nothing mapped, warning | :1400-1408 |

Create's own defaults (`Mapping.cs:1759-1957`) are not part of Repair, so not part of this slice.

Per table:

| Table | Source | Table-specific protected columns (`RecordTableRules.cs`) |
|---|---|---|
| Matter | None: no ownership lookup (`INV/OwnershipLookups.cs`) and no pair | :203 |
| Project | Its pair only | :236 |
| Event | Pair or typed parent | :309, including number and origin |
| Communication | Pair or typed parent; thread parents count for the owner | :507 |
| Document | Typed parent; no pair | :378 |

**One effect to know.** Repair on a row whose pair is filled but whose typed lookup is empty maps nothing, because its owner parents come from the lookups (`RepairOwnerAsync`, `RC/RecordCreationService.cs` ~:1819-1960). After a load, 4d-2 has filled that lookup, so Repair on the stored row would map. The load must match the second case.

## 2. What is shared, what moves, what stays

**Already shared:** the engine (`CreateTimeFieldMapping`), `FieldMappingColumns`, `ColumnMetadata`, the profile read interface (`SD/IFieldMappingDataverseService.cs:131`), the stamp, level and owner judgments.

**Moves (not copied)** to `SD/FieldMapping/FilingParentMapping.cs` and small neighbours:

- The body of `RepairMappingAsync` from "rules, metadata and source are in hand" to "values to fill, with a reason per column left out". It holds the one `ApplyFillOnly` call.
- The pure core of `MappingSourceCopyGate`, with the Secure-team answer passed in; `MappedTargetFit` with `Fits` (`Mapping.cs:2220`).
- `CopyableSourceColumns`, `AccessModelSourceColumns`, `NormalizedRule`, `MappingSourceAccessOf`, `WouldFileTheRow`, and the pure half of `EmailDocumentMappingTargets` (:48-116).
- The precedence rule of `MappingSourceResolver`.
- One protected-set builder. The base set does not change; Repair and bulk share a separate addition. The R1 per-table lists move to `RecordColumnSets`, and `RecordTableRules` reads them there.

`AccessModelSourceColumns` depends on the BFF's `InheritedAccessPermission.AccessColumns` for systemuser, so that list moves or is passed in.

**Stays in the BFF:** all reads, the caller mask, push, create's strip and defaults, logging, the conditional write, and the bound `MembershipOptions`.

A smaller move (gates only) would leave two orchestrations of the same rules, which the goal forbids.

## 3. The registry entry

**Kind.** Follow the existing pattern: a judgment shared by a derivation and a check.

- **Derivation `FieldMappingFromFilingParent`, order 290:** after stamp (260) and level (280), because the Restricted rule needs the row's final level. It proposes values and never rejects.
- **Check, same name, order 320:** after Secure (275), project pair (276), owner (300) and scope (310), so their codes win. It refuses only what could not be told.
- Registered for event, communication and document. For matter and project nothing is registered; a test pins that an accepted row has no source (matter: no lookup; project with a pair: refused at 276, `INV/ProjectPairCheck.cs`).

**Facts.** The registry asks facts once, on the row as supplied, in one round (`INV/RecordInvariantRegistry.cs:240-298`). A fact cannot depend on another, so the loader resolves dependencies.

| Fact | Key | Holds |
|---|---|---|
| `MappingPlan` | Target table + source table or record-type id | Active rules, source and target metadata, access-conferring columns of the target |
| `MappingSource` | Target table + parent by (table, id) or by pair | State, table, owner scope, secure flag, own level, values and labels of copyable columns only, row version |
| `OwnerAnswer` (exists) | As today | Owner result and its parents |

**Who reads.** The migration identity. A secured column it may not read looks empty, so the loader proves each mapped secured source column through `SdkColumnReadPermissionSource`, as the writer does for targets (`SD/Bulk/BulkRecordWriter.cs:489-530`). Not proven = undecided. The profile read must use the Web API implementation (`SD/DataverseWebApiService.cs:2236-2300`): the SDK client the job registers throws (`SD/DataverseServiceClientImpl.cs:3207-3230`).

**One version.** Stamp, level and mapping facts about one parent must carry the same row version, else undecided. One read should serve all three.

**Finding the parent**

| Row | Result |
|---|---|
| Pair filled, typed lookup empty | The pair decides, by record-type id |
| Pair and typed lookup | The pair decides; row 2 already judges agreement |
| One typed parent, no pair | That parent |
| Several distinct parents, no pair | Nothing mapped; accepted and reported, as Repair |
| Pair names a contact or organization | Nothing mapped; accepted and reported, as Repair (question F1) |
| No parent | Nothing mapped |

**Undecided against a definite "nothing"**

- **Definite, row accepted, reported:** no source, several sources, no profile or rules, Restricted source into a row that is not Restricted, empty source value, misfit.
- **Could not be told, row refused with `invariant.I-3.undecided`:** fact not loaded, source, profile or metadata unreadable, `IsSecured` unknown, versions differ, conferring columns missing.

This is stricter than Repair, which writes nothing and can be asked again. Loaded rows are excluded from the Repair pass, so a silent gap would stay until Verify.

## 4. Create and Update

- **May be filled:** only a column absent from the source row and, on Update, `KnownEmpty` in the stored row (`INV/IRecordInvariantRegistry.cs:136-190`).
- **Never overwritten:** the writer rejects the whole row if a derivation touches a supplied, stored, unread, owner or landing column (`BulkRecordWriter.cs:900-965`). The derivation therefore leaves such columns out itself: a bad rule costs one column, not the row.
- **Unread stored target:** left out and reported.
- **A blank in the file:** the writer drops blanks (:777), so the column counts as not supplied and may be filled. Repair does the same to a stored empty column. The judgment fills no column in `InvariantRow.SuppliedColumns`, a blank one included, so the writer (PR 3) declares only columns that hold a value.
- **A person's later edit:** check 207 refuses the whole Update (`invariant.update.changed_since_load`), and the row version guards the send.
- **Re-load:** same input, same result. A still-empty column may be filled if the parent has gained a value. A column filled earlier is not refreshed.
- **A value a later check would refuse:** misfits, server-owned, app-only, search-index and supply-governed columns are filtered first. If a check still refuses, the row is refused with that check's code; the value is not dropped to make the row pass.
- **Email marks on a document:** a mapped email column would make `EmailDocumentLinkCheck` (order 190) treat an ordinary document as an email and refuse it **(I)**. Leave those columns out and report them. This is a stated difference from Repair.

## 5. The Secure-source barrier and the exemption

1. **First barrier (4e):** `SecureSinglePathCheck`, order 275, refuses the row.
2. **Second barrier (here):** the derivation gives nothing unless
   - the owner answer is `Owned`, its parents equal the derived row's parents, and the source is one of them; and
   - the moved gate allows the source on its own read: owner known and not the Secure team, secure flag an explicit "no" on a root. Unknown means no.
3. If the answer says `Owned` and the gate says Secure, the check refuses the row.

The migration identity being able to read a record is never evidence that its values may be copied.

**The exemption.** `MappingSourceCallerMaskGuardTests.UnmaskedCallExemptions` (`tests/Spaarke.ArchTests`, :75-101) today names `RepairMappingAsync`, one use. The entry **moves** to `FilingParentMapping.Map`, `Uses = 1`; `KnownCallSites` stays 3 (:117). Its reason states:

- filing-parent sources only, checked against the owner's parents;
- access-model columns are neither read nor passed to the engine;
- unknown metadata maps nothing;
- Repair's gates are unchanged.

New in the same guard: a caller pin (only `RepairMappingAsync` and the bulk judgment may call it, modelled on `ApplyCopyOverwrite_IsCalledOnlyByThePush`), with a must-fire test. uac-r2 agreed to one named member with one use. That it is the shared member, not a bulk-only one, needs their confirmation (U1).

## 6. How later checks see mapped values

The registry updates the working row after each derivation, then runs `DerivedKeyRefusal`, then the checks on the derived row (`RecordInvariantRegistry.cs:300-480`).

| Could a mapped column change... | Stopped by |
|---|---|
| Filing | `WouldFileTheRow`; the engine refuses the pair (`CreateTimeFieldMapping.cs:64`); `RecordColumnSupply` makes filing lookups, pair and document links source-only (`INV/RecordColumnSupply.cs:46-79`) |
| Core stamps | Source-or-stamp only (same file) |
| Level | Access columns are inherited only (same file) and never mapped (`Repair.cs:1555`) |
| Owner | Protected set and `DerivedKeyRefusal`; `OwnerJudgment.Use` also requires the answer's parents to equal the derived row's (`INV/OwnerJudgment.cs:168`) |
| Record number, server-owned | Protected set and `DerivedKeyRefusal` |
| Who gains access | Conferring columns are never mapped; the list arrives as a fact |

- **Party rules:** a mapped contact or organization is seen by the checks, but the stamp derivation (260) has already run. Whether a mapped party could change its answer is not proven **(I)**. PR 2 must test it; if it can, party columns are left out.
- **NEW-7 and NEW-8** are checks, so they see mapped values. PR 2 adds one test each.

**Known difference.** `RecordColumnSupply` bars every derivation from document and communication `sprk_assignedtoexternal` / `sprk_assignedtointernal` and from document contact and organization links. Repair would fill them: the registry has no entry for either table (`MembershipOptions.cs:300-367`). Question U2.

## 7. Tables and `ClosedToLoads`

All six stay closed in this slice (`INV/RecordInvariants.cs:40`). `R1TableColumnPoliciesTests.RowsStillNeeded` (~:294-316) lists contract rows per table:

| Table | Needed now | After 4d-4 |
|---|---|---|
| Contact | none | none |
| Document | 3 | none |
| Matter, project, event, communication | 3, 11 | 11 |

So by that test contact and document have no row left. Still blocking:

- **Every table:** fact loaders and a load stage (none exist in `Sprk.Onboarding.Job`); the writer passing loading identity, supplied columns and mapped creator (not set in `BulkRecordWriter.cs:839-890`); task 049's columns and app role; the migration role and field-security profiles (021); the pacing trial before a customer load.
- **Document:** email and child documents remain row refusals.
- **Matter, project, event, communication:** row 11.
- **Organization:** not registered (Q-F5).

## 8. Cost

| Read | How often | Cache |
|---|---|---|
| Record types, profile, rules | Once per (source, target) pair per load | The load |
| Source and target metadata | Once per table per load | The load |
| Parent rows | One set read per source table per chunk, over distinct parents, shared with stamp and level | The chunk |
| Owner answers | As 4e | As 4e: at most a minute, same call |
| Per row | None | |

One million rows at the default chunk of 500 (`BulkWriterOptions.cs:15-22`) is 2,000 chunks, so 2,000 to 6,000 parent reads for one to three source tables. That is arithmetic, not a measurement. Most of these reads already exist for stamp and level; this slice widens the column list. With no profile, nothing extra is read. Source values, level, owner and secure state are never kept beyond the chunk.

## 9. Slices

**PR 1, off master: the move.** Shared library plus BFF; no behaviour change.
- Files: `FilingParentMapping.cs` and neighbours, `Repair.cs`, `MappingWriteGates.cs`, `Mapping.cs`, `FM/*`, `RecordTableRules.cs`, the guard.
- Tests: existing Repair, create and push tests pass unedited; exemption moved; caller pin with must-fire; a `RequiredCalls` entry in `FieldSecuredSourceRuleGuardTests`.
- Review: field-mapping-r1 and uac-r2. If too large, split it: gates and predicates first, then the member.

**PR 2, off master: registry entry.** Shared library only.
- Files: facts, judgment, derivation 290, check 320, entries in `RecordInvariants.cs`, any `RecordColumnSupply` change from U2, `DerivationServerOwnedColumnsSnapshotTests`, `RowsStillNeeded`.
- `ClosedToLoads` unchanged, so nothing can load. uac-r2, two passes.

**PR 3, project branch: loaders and writer tests.** The writer and job exist only there.
- Files: the two loaders, the permission proof, the conferring list on the owner-answers response (`INV/OwnerAnswersContract.cs`), tests through `BulkRecordWriter`. The route is already on the project branch only and travels to master with it.

**Later (061):** Verify compares each loaded row with a plan-only Repair; a non-empty plan fails the batch.

**Tests by behaviour (PR 2 and 3)**

- **Parity corpus:** the same row and parent through Repair and through the registry, same filled columns and values. Cases: Copy, Default, Concat and Template; option label into text; money; lookup; secured source column; access-model column; conferring column; blank; misfit; Restricted source into Standard and into Restricted rows; pair only; several parents; stamps supplied; party pair. The corpus names each accepted difference (section 6, email marks), so a new one fails.
- **Barriers:** Secure source by flag and by owner; gate and answer disagreeing; unknown metadata; column read not proven; versions differing; fact missing.
- **Update:** supplied, stored, unread and empty targets; a person's edit; the same load twice.
- **Cost:** 1,000 rows under 10 parents make one source read per chunk.

**Nothing new is needed** in packages, tables, columns, settings or services. The one contract addition is the conferring list. Without it the job, which cannot read the BFF's bound options, could fill an access-conferring column that an environment added.

## 10. Open questions

### Owner

**Question 1 is answered (D-ON-27): (b), subject to uac-r2.** Question 2 is still open; it is part of the import account's access, approved before the first load.

1. **Assigned people on loaded events.** Saving an event in Spaarke copies the matter's assigned people to it; Repair does not, so neither will a load.
   - (a) Keep "same as Repair": the source file must hold them.
   - (b) Have the load copy them, which grants access and needs a new uac-r2 ruling.
   - **Recommend (a)**, and say so in the customer's mapping guide.
2. **Read on mapped secured columns for the migration identity,** during the import window only.
   - (a) Grant it for exactly the mapped columns.
   - (b) Do not; rows whose rules need such a column are refused.
   - **Recommend (a)**; the goal cannot be met otherwise.

### uac-r2

- **U1. Exemption on the shared member,** moved from Repair, one use, two pinned callers. Alternative: a second, bulk-only entry, which means a second engine call. **Recommend the move.**
- **U2. Columns Repair fills and `RecordColumnSupply` bars** (section 6).
  - (a) Name this derivation as their supplier, still subject to the bound conferring list.
  - (b) Leave them out as a stated difference.
  - **Recommend (a).** Since D-ON-27, (b) does not meet the goal.
- **U3. Conferring columns on the owner-answers response;** missing means undecided. Since D-ON-27 the load fills these columns, so the list has no use left. **Recommend dropping it.**
- **U4. The load fills assigned people and firms from the filing parent** (D-ON-27), under the rules of section 0. What access follows for the people named on a loaded event, communication or document, and does any of it need a post-load step beyond B6? Contract row 12 lists only matter and project.

### field-mapping-r1

- **F0. One shared member with a caller-given "never fill" set** (section 0): Repair passes today's set unchanged, the load passes the smaller one. **Recommend yes.**
- **F1. A pair naming a contact or organization.** Contract row 3 refuses it (`invariant.I-3.non_filing_source`); Repair maps nothing.
  - (a) Map nothing and report. (b) Refuse the row.
  - **Recommend (a)**, per D-ON-26, and correct the contract.
- **F2. Undecided refuses the row,** where Repair only warns. **Recommend yes** (section 3).
- **F3. Rules changing between validation and load.** Profiles have no version column (`SD/FieldMappingColumns.cs`).
  - (a) Put a hash of the active rules in the validation report, which the approval already covers through its report hash; refuse the load if it differs. (b) Add a version column.
  - **Recommend (a).**

### Where notes and code disagree

- The contract speaks of the profile "at the batch's mapping version". The batch's `sprk_mappingversion` is the version of the source-to-Spaarke mapping definition (task 032), a different thing from field-mapping profiles.
- Contract §2.3 places mapping first; the code derives stamp (260) and level (280), and mapping must follow them.
- "Five mapped tables": on this path matter and project never have a source.
- `RecordInvariants.cs:36` says the owner answers have no route yet; 4e-2 added it on the project branch.
- The Repair exemption's reason and the `AccessModelSourceColumns` header describe the rule as being about field-secured columns. The code excludes access-model columns secured or not, and copies other secured ones (`Repair.cs:1450-1455`).
- That same reason says Repair has no production caller; `RC/RecordRepairPassJob.cs` calls it.
- `DataverseServiceClientImpl` ~:4893 says its mapping stubs return null; the profile read throws (:3207-3230).

### Not verified

Live profiles; the labels Dataverse returns to the migration identity (they follow its language) **(I)**; AppendTo rights on every lookup table a rule can give (extends staging item A1) **(I)**; whether a mapped party changes the stamp answer **(I)**.
