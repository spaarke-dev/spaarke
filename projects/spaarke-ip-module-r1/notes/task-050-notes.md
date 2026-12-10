# Task 050 notes: sprk_iptrademarkclass and sprk_ipdesignitem schema (2026-12-10)

> Script: `scripts/Set-IpClassDesignSchema.ps1` (dry run by default; `-Apply`, `-Verify`, `-Probe`). Docs: `docs/data-model/sprk_iptrademarkclass.md`, `docs/data-model/sprk_ipdesignitem.md`.
> Owner approval: `notes/decisions.md` 2026-12-10 "DEV schema for tasks 040 and 050" (DEV only; no ACME or customer environment). Dev (`spaarkedev1`) only.
> Rigor: the POML says STANDARD; raised to FULL because criterion 6 edits C# (`SecureChildLineage`, `RecordFamilyEdges`, `RecordFamilyReader`) and tests. Step mode prescriptive, model sonnet @ high. Branch `ip-r1/task-050` (worktree `C:\wt\ip050`).
> Not edited, by the wave rules: `tasks/TASK-INDEX.md` (step 4 of the POML is left to the main session: set task 050 to `✅ [done]`) and `current-task.md`.

## Live changes to DEV and how to roll each back

All schema changes are under the SpaarkeMaster solution header (unmanaged). No solution ZIP was created or committed. No form, view, app, plugin or flow was touched.

| # | Live change | Rollback |
|---|---|---|
| 1 | Tables `sprk_iptrademarkclass` (13 columns + `sprk_importbatchid` besides the primary name) and `sprk_ipdesignitem` (13 + `sprk_importbatchid`), both user-owned, audit enabled, 2 alternate keys each (all Active), 3 plain lookups each to `sprk_ipright` / `sprk_ipfamily` (plus `sprk_document` on the design item); the relationships `sprk_ipright_iptrademarkclass_right`, `sprk_ipfamily_iptrademarkclass_regardingipfamily`, `sprk_importbatch_sprk_iptrademarkclass_importbatchid`, `sprk_ipright_ipdesignitem_right`, `sprk_document_ipdesignitem_representation`, `sprk_ipfamily_ipdesignitem_regardingipfamily`, `sprk_importbatch_sprk_ipdesignitem_importbatchid` | Both tables are empty (the probe deleted its 12 rows and counted them gone). Delete each table (`DELETE EntityDefinitions(<MetadataId>)`, Dataverse removes its columns, keys and relationships). Delete the design item table or the class table independently; nothing else references them |
| 2 | Published both tables | None needed |
| 3 | `-Apply` of `scripts/Set-IpPartySchema.ps1 -ApplyRoles` (criterion 7): 20 privileges added at Deep (Create, Read, Write, Append, AppendTo on the two new tables, to each of `Spaarke IP User` and `Spaarke IP Administrator`; the seven business-unit copies of each role hold the set) | Remove those 20 privileges from the two roles (and their business-unit copies), e.g. the role's "remove privilege" in the maker UI, or `RemovePrivilegeRole`. Roles, team and profile are otherwise unchanged |
| 4 | `-Apply` of `scripts/Set-IpRecordSchema.ps1` (criterion 8): `sprk_ipright.sprk_allowancedate` and `sprk_ipright.sprk_nationalphaseentrydate` (date only, optional) | Delete the two columns (both empty: no write path populates them yet) |
| 5 | **Side effect of 4**: the same run added `sprk_importbatchid` (lookup to onboarding's `sprk_importbatch`) to `sprk_ipfamily` and `sprk_ipright`, because `sprk_importbatch` now exists in dev. This is the DEF-1 column-only change (`defer-issues.md` DEF-1 names task 050 as a possible owner); it was not separately requested | Delete the relationships `sprk_importbatch_sprk_ipfamily_importbatchid` and `sprk_importbatch_sprk_ipright_importbatchid` (both columns empty) |
| 6 | One refusal probe (no row created): `POST sprk_iptrademarkclasses` and `sprk_ipdesignitems` with `ownerid` = the Secure Record Owners team, refused HTTP 403 `0x80040299` at 2026-12-10T12:43:28Z and 12:43:30Z; GET of both probe ids returned 404. Recorded as the evidence in `config/secure-record-owner-role.json` | Nothing to roll back |

What was **not** done live: `scripts/Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` (the Secure Record Owners team's Read privilege on the two new tables; a security-role change that stays with the owner), no field security, no forms or views (task 054), no seed rows.

## Verification (dev)

- `Set-IpClassDesignSchema.ps1 -Apply`: ended `PASS: every column, relationship and alternate key ... present and Active`. created 34, changed 6 (two audit switches, four SystemRequired levels), skipped 4.
- Second `-Apply`: `created : 0, changed : 0, skipped : 44`, no publish (criterion "re-running changes nothing").
- `-Verify`: PASS, exit 0 (45 OK lines: both tables and audit, every column with type, target, range, required level and choice labels, right keeps exactly one hierarchical relationship, no hierarchy on the new tables, delete behaviours, 4 keys Active, no renewal, fee or rule column, no non-platform plugin step, the import batch lookup, solution membership).
- `-Probe`: PASS (16 lines). Two classes on one right carry 1(a) and 44(e) with use dates read back; a second right + class refused (412); class 9 on another right accepted; no right, no class number and class 46 refused; retrieve by right + class works (`_sprk_rightid_value=<id>,sprk_niceclass=<n>`); two design items with own number, Locarno class and family stamp; duplicate right + item refused; no-right item refused; retrieve by right + item works; duplicate source system + id refused and retrieve by source key works on both tables; every one of the 12 test rows deleted and reads as gone. The representation document lookup was verified by metadata only (no `sprk_document` row was created: a document create can trigger other automation).
- `Set-IpRecordSchema.ps1 -Apply`: `created : 4` (two date columns, two import batch lookups), `changed : 0`, `skipped : 111`, PASS.
- `Set-IpPartySchema.ps1 -ApplyRoles` then `-Verify`: the trademark class and design item privilege lines moved from MISSING to OK ("holds all 44 wanted privileges" for IP User, 45 for IP Administrator; business-unit copies hold the set). `sprk_iprenewal` stays NOT YET (task 060). **That `-Verify` still exits 1** for a reason outside this task: `sprk_importbatch` now exists in dev, so it requires `sprk_importbatchid` on `sprk_ipinventor`, `sprk_ipinventorlink` and `sprk_ipownership` (DEF-1, deferred item D1 below). `Set-IpLinkSchema.ps1 -Verify` is in the same state for `sprk_iprightlink`.

## Acceptance criteria

| Criterion | Result |
|---|---|
| `-Verify` reports every column of both tables present; both alternate keys exist | MET (45 OK, exit 0; keys `sprk_iptrademarkclass_rightclass` and `sprk_ipdesignitem_rightitem` Active) |
| Two class rows on one right carry different bases (1(a) and 44(e)) | MET (probe) |
| Re-running changes nothing | MET (second `-Apply`: created 0, changed 0, skipped 44) |
| Negative: duplicate right + class refused; no renewal or rule columns; no plugin; no solution ZIP | MET (probe 412; `-Verify` negative checks; `git status` shows no ZIP) |
| Landing contract (4 columns, key on source system + id, created while empty; import batch lookup only if `sprk_importbatch` exists) | MET. `sprk_importbatch` exists in dev, so the lookup was added to both tables (not deferred). Columns optional |
| Secure-root plumbing: the two tables join `SecureChildLineage.Children`, `config/secure-record-owner-role.json` and the census `ChildTables`; `SecureFamilyConsistencyTests` pass; diff to uac-r2 | MET in code and tests (below). **The live Read privilege for the Secure Record Owners team is pending the owner** (D2). The diff goes to uac-r2 with this report |
| IP roles: re-run `-ApplyRoles` and `-Verify`; the lines for these tables move from NOT YET to OK | MET (see verification). Overall party `-Verify` fails on D1 only |
| Contract 1.4.0: `sprk_allowancedate`, `sprk_nationalphaseentrydate` on `sprk_ipright` through `Set-IpRecordSchema.ps1` | MET (columns in the script's one list, so `-Verify` covers them; created in dev; documented in `sprk_ipright.md`) |

## Decisions and deviations

1. **Column names** beyond the fact contract's proposed ones (`sprk_niceclass`, `sprk_niceedition`, `sprk_filingbasis`, `sprk_status`, `sprk_itemnumber`, `sprk_locarnoclass`): `sprk_rightid`, `sprk_goodsservices`, `sprk_firstusedate`, `sprk_firstuseincommercedate`, `sprk_designnumber`, `sprk_designnumbernorm`, `sprk_productindication`, `sprk_representationdocumentid`. The use-date names follow the contract's `firstUseDate` and `firstUseInCommerceDate`.
2. **Choices are local to each column** (filing basis 5 options, class status 7, design item status 7; values from 100000000, the module's `Add-LocalChoice` default), like the right's mark form. The status labels are mine (the POML says "status" only); the owner can change them while the tables are empty. The five filing-basis labels map to the engine codes `US-1A`, `US-1B`, `US-44D`, `US-44E`, `US-66A` in the BFF (task 051); the mapping is in the class doc.
3. **Key members are SystemRequired** (right, Nice class number, item number): a key with a null column is switched off, so without this a row with no class number would escape the one-per-class rule. Probe proves a missing right or class number is refused. The class number also carries 1 to 45 on the column; item number 1 to 1000.
4. **No key on the design number** (printed or normalised): not asked, and a printed number can hold a slash.
5. **Delete behaviour Restrict** on the right and family lookups (rights are closed, not deleted; a wizard rollback deletes children first, see D4), RemoveLink on the representation document.
6. **The representation document lookup** adds one relationship to `sprk_document` (no column on the document) and is not a lineage parent (a citation), like `sprk_matterid` on the right.
7. **Plumbing added for criterion 6** (files): `SecureChildLineage.Children` (two `T(...)` rows, `ExternalMarker.Never`, lookups `sprk_rightid` and `sprk_regardingipfamily`), `config/secure-record-owner-role.json` (two `child` entries with the refusal evidence above), `RecordOwnerAssignmentCensusTests.ChildTables`. The guards that read the lineage forced four more lockstep entries, each of the same shape as the IP tables of task 030: `config/external-collaborator-role.json` and `ExternalCollaboratorRoleGuardTests.NeverTables`; `RecordFamilyEdges.cs` (two `Secure(...)` rows) with the pinned rows in `RecordFamilyEdgesGuardTests` (four) and `RecordFamilyEdgesTests.AwaitingSpaarkeMaster`; `RecordFamilyReader` name column (two); `scripts/Set-FieldMappingRuleSyncMode.ps1` filing table (two keys, pinned equal to `RecordFamilyEdges` by `SyncModeMigrationClassDataTests`). Test pins: `SecureChildLineageTests` (marker table, never-external set) and `ExternalVisibilityTests.TheGuardsRefusedContentTables_AreUnchanged`. The **Field Mapping** script edit is two data lines in a list a test pins to the registry; tell its owner.
8. **Guards fired before the fix** (the "fail before" proof for the pinned lists): after the `SecureChildLineage` edit alone, a 6-test run failed (`SecureFamilyConsistency` x2, `RecordFamilyEdges` x3, `ExternalCollaboratorRoleGuard` x1); after the entries above the same run passed; `RecordFamilyReaderTests`, `SyncModeMigrationClassDataTests` and `RecordFamilyEdgesTests.RecordNumberColumnOf_...` failed in the wider unit run and pass now.
9. **Script notes.** The dry run lists the plan from the spec when a table does not exist (seconds, not an hour); `-Apply` against dev took about 45 minutes, nearly all of it waiting for key indexes and metadata propagation (as tasks 012 to 014 saw). `Set-TableAudit` is run for both tables (a failure to enable audit is reported, not fatal; both enabled).
10. **No solution ZIP, no unpacked source** (task 046), **no forms or views** (task 040 is changing Matter Management forms; task 054 does the trademark forms).

## Deferred items (not filed as GitHub issues, by the wave rules; the main session files them)

| ID | Title | Failure scenario | Owner |
|---|---|---|---|
| D1 | `sprk_importbatchid` is now required by `-Verify` on `sprk_iprightlink`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership` | `sprk_importbatch` exists in dev, so `Set-IpLinkSchema.ps1 -Verify` and `Set-IpPartySchema.ps1 -Verify` now exit 1 (MISSING) and the onboarding import cannot tie those rows to a batch. Cheap column-only fix: `-Apply` of those two scripts (DEF-1, #3938). Task 050's run already added it to the family, the right and the two new tables | Main session with owner OK (tasks 013 and 014 scripts; DEF-1 owner) |
| D2 | Secure Record Owners team lacks Read on `sprk_iptrademarkclass` and `sprk_ipdesignitem` | Until `scripts/Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` runs for the two new entries in `config/secure-record-owner-role.json`, a class or design item row filed under a walled (secure) family cannot be owned by the Secure team: Dataverse refuses the create with `0x80040299` (probe above), so task 051's write path fails closed for walled families | Owner (security-role change), before task 051 deploys; uac-r2 reviews the diff |
| D3 | Stamp and write-path plumbing for the two tables not wired | `CoreAncestorResolver` (`StampSourceColumns`, `CoreCopyColumns`, `IntermediateRootColumns` and the family-stamp child map), its TypeScript mirror, `RecordContainerResolver` (kind and lookup maps), `ChildRecordEndpoints` and `RecordTableRules.Ip.cs` do not know the tables. The registry rows say `Stamp` for `sprk_regardingipfamily`, but nothing writes it yet, so a class or item created before this lands carries no family stamp and a family move would not restamp it. No write path exists until task 051, so no row can be wrong today | Task 051 (with uac-r2 review of the same diff, per the merge-order rule: no write path before its plumbing) |
| D4 | Wizard and compensation deletes must remove class and item rows first | Both new right lookups are Restrict: a right that has class or item rows cannot be deleted, so the family-first compensation delete (DEF-11) and a wizard rollback would fail with a dependency error for a trademark or design right once task 051 writes class rows | Tasks 051, 036 and 021's compensation path |
| D5 | Filing-basis option to engine code mapping and the status label set are unconfirmed | The BFF maps option labels to `US-1A` ... `US-66A` (task 051); the class and item status labels are this task's proposal. A different set after rows exist needs a data migration (a local choice is never edited by script) | Task 051; the owner may change the labels while the tables are empty |

Fix-the-class check (Step 9.5 rule 6): the repeated defect shape was "a lineage table added without the lockstep lists". One Grep for `sprk_ipownership` across `src`, `config` and `scripts` (excluding tests) lists every place a new right child must appear; the places not wired here are exactly D3. The guard that catches the missing three lists is `SecureFamilyConsistencyTests`; the one for the edge registry is `RecordFamilyEdgesGuardTests`. Both fired in this task.

## Adversarial self-check

Read as an attacker of the change, with the evidence for each:
- **Can two class rows for one right and class exist?** No: key `sprk_iptrademarkclass_rightclass` Active, probe refused (412); both members SystemRequired, so a null cannot switch the key off. Same for items.
- **Can a class or item exist without a right?** No: SystemRequired lookup, probe refused.
- **Is the single-class office rule enforced?** Not here by design (BFF, task 051). A hand-made second class row on a single-class office is possible until then; no write path exists and forms are not built.
- **Do the new roles over-grant?** Same Deep Create/Read/Write/Append/AppendTo as the other IP tables, never Delete, Assign or Share (task 014 rule); only the 20 privileges named above changed; the profile, team and members were not touched.
- **Did the run touch anything it should not?** Existing tables changed only by the POML's two date columns, plus the DEF-1 import batch lookup on the family and right (item 5 above, reported). No other table, form, view, app, secret or environment.
- **Does the secure-list diff weaken access?** It adds the tables as internal-only (`Never`, not in any external role) children of the right; it grants nothing to external users and nothing live (D2 is not applied).
- **Is a green guard hiding a gap?** The `RecordFamilyEdges` rows say `Stamp` before the resolver stamps (D3); the guard does not compare against the resolver's stamp maps for these tables, so green does not mean wired. Said plainly in D3.

## Test results

- `tests/Spaarke.ArchTests` full run: 3137 tests, 3134 passed, **3 failed, all the known failures** (ISS-039 seed, Core User linking ratchet, 022b; #3954). None names a task 050 table.
- `tests/unit/Sprk.Bff.Api.Tests` filtered to `Domain`, `ExternalVisibility`, `CoreAncestor`: 7995 passed, 0 failed.
- Final re-run after the last edit: ArchTests full 3137 (3134 passed, the same 3 known failures); unit filtered run 7995 passed, 0 failed.

## Open items for the main session

- TASK-INDEX: task 050 status cell should read `✅ [done]` (not edited here).
- `docs/data-model/INDEX.md` has no rows for the two new docs (shared file; not edited, as in tasks 012 to 014).
- Task 054 (trademark and design forms) can now bind the two tables; task 046 syncs the unpacked source.
- File the GitHub issues for D1 to D5 (or fold D1 into #3938).

rework: none task 050

## uac-r2 K3 (2026-12-10)

The design-item evidence in `config/secure-record-owner-role.json` misspelled the entity set as `sprk_ipdesignitemes`. The request actually sent was `POST sprk_ipdesignitems` (row 6 above): the response was HTTP 403 `0x80040299` 'Read Privilege Check For Owner failed', a Dataverse privilege refusal that a misspelled path cannot produce (that is a 404). The evidence text is corrected. The probe cannot be re-run to show 403 now, because the Secure Record Owner Read grant was applied in DEV at the owner's go the same day (it would create a row). The post-grant assignment probe is task 051's (uac-r2).
