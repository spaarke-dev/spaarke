# Task 030 — review packet for unified-access-control-r2

> Branch `ip-r1/task-030`, from `cabb367b11`. **Diff to review: `git diff cabb367b11..ip-r1/task-030`**. The final commit id is in the task report.
> Binding inputs: `notes/engine-identity-uac-r2-conditions-2026-12.md` §3a (with its clarification), §3b, §3c, §3d; `notes/decisions.md` 2026-12-08 (E2, the IP key-field lock).
> A PR that carries this needs the line `UAC-r2 review: <reviewer, date>` (RecordFamilyEdges `PinnedAccessRows` contract).

## 1. What changed in one sentence

The IP family is a core record and a secure ROOT that grants no external access (`SecureChildLineage.NonGrantRoots`), the right is a one-hop intermediate stamped with its family (`sprk_regardingipfamily`), and every row on a family or right is owned as that family's child (secure-if-any).

## 2. Secure lists and configuration (every entry)

| Where | Entry | Why |
|---|---|---|
| `CoreAncestorResolver.CoreRecordEntities` | `sprk_ipfamily` | The IP module's core record (D-IP-05, FR-16). |
| `CoreAncestorResolver.ChildRecordEntities` | `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventorlink`, `sprk_ipownership` | Stamped with their family. `sprk_ipinventor` is a party row, not a child (no family lookup). |
| `CoreAncestorResolver.CoreAncestorLookups` | `("sprk_ipfamily", "sprk_regardingipfamily")` | The stamp column; live on the four IP tables and on event, communication, to-do, memo, analysis (task 015). |
| `IntermediateRootColumns` | right: `sprk_familyid`, `sprk_regardingipfamily`; link: `sprk_regardingipfamily`; inventor link and ownership: `sprk_familyid`, `sprk_regardingipfamily` | Two different families on one row = derivation error, nothing stamped (fail closed). |
| `StampSourceColumns` | activities: `sprk_regardingipright → sprk_ipright`; link: `sprk_fromrightid`; inventor link, ownership: `sprk_rightid` | One hop: the right carries its family, so no second read. A link's to-right (another family) is NOT a stamp source: the link follows its from-right. |
| `CoreCopyColumns` (new) | right, inventor link, ownership: `sprk_familyid → sprk_ipfamily` | The stamp of a row that names the core directly is a copy, no read. Planned by `PlanStampOfRowAsync` (create steps 6½ and 10). Component justification in the code comment. |
| `RootRequiredIntermediates` (new) | `sprk_ipright` | A row under a right whose family cannot be read is refused (`CoreAncestorStampUnderivableException`, permanent), never created without the family's access. |
| `CoreAncestorRestamper` | writes only stamp columns the host table has; CoreCopy branch | Same restamper; no new writer. |
| `PolymorphicResolverService.ts` + backfill script | mirror of the lists above | Lockstep (pinned by `PolymorphicResolverService.coreAncestor.test.ts`). |
| `RecordContainerResolver.ChildAncestorLinks` | IP rows → family | Lockstep with the stamp lists. The family has no container yet: storage refuses (DEF-8, task 032). |
| `RecordOwnershipResolver.OwnershipParentEntities` | `sprk_ipfamily` (and the right as parent of its rows) | Seeding proof below. |
| `SecureChildLineage.NonGrantRoots` (new) / `Roots` | `sprk_ipfamily` | A secure root that grants nothing externally until task 031. |
| `SecureDesignationRemoval` | family entity set | The re-file's secure-exit check names the family. |
| `ExternalGrantRoot.TryTypeOf` | IP tables fail closed | No external path reaches IP data. |
| `ExternalDataService` | IP tables refused | Same. |
| `ExternalTeamShareSynchronizer.NeverSharedTables` | `+ SecureChildLineage.NonGrantRoots` | A family is never shared to an external team. |
| `config/external-collaborator-role.json` "never" | the five IP data tables | "IP data is internal until task 031". |
| `config/secure-record-owner-role.json` | IP tables' privileges | Owner action pending: `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` / `-Verify` (DEF-10). |
| `config/regarding-filing-columns.json` rootColumns | `sprk_regardingipfamily` | Form lock re-run and grid customizer redeploy pending (DEF-10). |
| `bffChildWriteAdapter.ts` `OWNERSHIP_CHILD_TABLES` | `sprk_ipright` | The browser routes a right's re-file through the BFF. |
| `RecordFamilyEdges` | 20 `Secure(...)` rows (right, link, inventor link, ownership, five activities × family/right) | Parity with the registries. |
| `RecordFamilyEdgesGuardTests` | `PinnedAccessRows` +20 IP rows (ordinal order); `KnownDisagreements` +2 SecureChildLineage `Only` (right's `sprk_parentrightid`, link's `sprk_torightid`), +14 `Only` "CoreAncestorResolver children" = `IpModelOnly` | The parent-right and to-right lookups are lineage-only (never a stamp source, see above); the 14 are IP rows' matter/project/work-assignment/service-request regarding columns that exist in the model but are not stamp sources on IP rows. **UAC-r2 review pending.** |
| ArchTests never-table lists | `ExternalCollaboratorRoleGuardTests.NeverTables`, `ExternalDocumentNarrowingGuardTests` (+5 task-030 files) | Lockstep with the config. |

## 2b. Lockstep copies and pins updated after the full unit suite

The full unit suite found copies of the lists above that the focused runs did not reach. Each was brought into line; none changes a rule.

| Where | Change | Why |
|---|---|---|
| `SecureBuRoleDepthAssertionTests` (two pins) | `sprk_ipfamily` stays `kind: root` in `config/secure-record-owner-role.json` but is NOT added to `SecureBuRoleDepthAssertion.GuardedPrivileges`; the pins now say: every guarded root is in the set, the ONE extra root is the family, and clause 1 grades it through `GuardedChildTables` | A guarded name that does not resolve STOPS the census, so an environment without the IP schema would lose clauses 1-4. Graded with the codified tables, the family's Read is a finding at the same severity, and a missing privilege is one clause-5 finding. `kind: child` was tried and refused by the task-182 guard (a child needs a lineage row). **Known limit:** the finding names the family among "codified child tables". Reviewer: confirm, or ask for the family in `GuardedPrivileges` (then every environment needs the IP schema before this BFF). No production code changed. |
| `sprk_accesspermission_inherited.js` `PARENT_LOOKUPS` (+ SpaarkeMaster mirror) | communication, event, to-do + `sprk_regardingipfamily`, `sprk_regardingipright` | Same map as `ParentLineage.ChildFiling` (the form locks Access Permission while an IP parent is set). Web resource redeploy: DEF-10. |
| `scripts/Set-FieldMappingRuleSyncMode.ps1` filing block | the IP edges of `RecordFamilyEdges.All` | Pinned by `SyncModeMigrationClassDataTests`. |
| `RecordFamilyReader.NameColumnsBeyondTheRegardingMap` | the five IP tables -> `sprk_name` | Family view shows a name for each IP row. |
| `docs/data-model/sprk_event-related-tables.md` | `sprk_regardingipfamily`, `sprk_regardingipright` rows | The external events query selects the right's lookup (live-parent check); the doc pins every selected column. |
| External query pins (feed, messages, events, live-parent bound) | `_sprk_regardingipright_value` selected | The live-parent check withholds a row under a right (its root is the family, no grant root). |
| `ExternalVisibilityTests` refused tables | + right, right link, inventor link, ownership | `SecureChildLineage.NeverExternalTables` now holds them, so the assistant refuses them for an external caller. |
| `ChildRecordContainerResolutionTests` | IP-rooted stamp sources fail closed (DEF-8) instead of resolving a BU | No container for the family until task 032. |
| Writer-only pins (165d, DEF-061) | + `sprk_ipfamily`, `sprk_ipright` | Failed at the branch base already (task 021's writer-only reference number and lifecycle). |
| `RecordFamilyEdgesTests` Entity.xml check | IP tables exempt until in SpaarkeMaster (DEF-7, task 046), with a ratchet that fails once a folder appears | The tables exist in dev only. |
| Dangling-pair walkable tables, decision core types, app-only writer roots | + the IP tables / family | Derived lists. |

## 3. Family-stamp derivation (§3a, §3b)

- **One hop only.** A right's stamp is a copy of its own `sprk_familyid` (CoreCopy). Every row on a right takes the right's stamp (StampSource → intermediate root). No path reads a right's right or a family's family. The escalation trigger "a second hop" did not fire: a link's to-right in another family is not a stamp source.
- **Create.** The create binds the stamp in the body (step 10) after planning it before the owner is asked (step 6½), so the owner decision sees the family.
- **Move.** `PATCH /api/ip/{table}/{id}/key-fields` (task 021's typed change) naming another family: `ReparentAsync` decides the right's owner over the new family BEFORE the caller's version-conditional PATCH (which writes `sprk_familyid` and `sprk_regardingipfamily` together) runs inside it; a refusal writes nothing (403/404 in the BFF's ProblemDetails). Before the reparent, the caller must hold AppendTo on the new family (asked as the caller; a denial is the uniform 404, so a hidden family answers as a missing one). Then the ONE after-re-file step runs (`SecureChildReconciler.AfterRefileAsync`, #2091: the right's mirror and the descendants' pass). `CoreAncestorRestamper.AfterWriteAsync` re-stamps every child of the right in one hop WHENEVER the write was attempted (also after an unsettled owner, 409, or a fault after the write), deriving from the right as it is now. Without the reparent dependencies the change fails closed (500 `CheckFailed`, nothing written).
- **A row naming both a family and a right** (inventor link, ownership): the stamp follows the RIGHT (as the restamper, the stamp job and the owner do); a family it names that differs from the right's family is a derivation error, refused permanently before anything is written.
- **Known limits.** A `sprk_familyid` written outside the BFF is not re-copied (DEF-9). The release gate in DEF-10: the IP schema must be in an environment before this BFF build (the family is a lineage root; its absence stops the secure-child sweep).

## 4. Batch-read filter

One, fail closed, in the external batch read: `ExternalDataService` resolves each parent's secure roots; a parent under a root no external grant can name (`ExternalGrantRoot.TryTypeOf` is false: the IP family) is counted as undetermined, so every row filed under it is withheld from the external caller. No internal read gained a filter: IP rows are reached through the same owner and stamp model as other children.

Also in the ownership model: a family's or right's optional `sprk_matterid` (FR-28, a hand-set cross-reference) is NOT an ownership parent (`RecordOwnershipResolver` exclusion list, and `SecureChildLineage` leaves it out), so a secure matter never pulls an ordinary family's right into its isolation.

## 5. Census entries

- `RecordOwnerAssignmentCensusTests`: `IpKeyFieldChange.cs` moved from `RunAsUserWritesThatFileNothing` to `UnscannedWriters` (it now calls `ReparentAsync`).
- `SecureChildOwnershipAiToolTests.ChildRecordRoutes.cs`: the "awaiting task 030" exemption is replaced by `IpTablesCensusedOverTheirFamily`, which names where the IP tables' cases live (they are filed under a family, never a matter): `RecordCreationServiceIpRightSeamTests` "Task 030 census" (a right under a secure family → Secure team; under an ordinary family → the family's unit team; no AppendTo on the family → uniform 404, nothing created) and `IpFamilyStampTests` (owner of a right and of an inventor link on a right).
- `WriterBuilderOwnershipParityTests` (042b): the four IP stamped tables are declared outside the invoice-based theory (system principal refused; never under an invoice).
- `RecordRepair`: every fixed-after-create column of the family, the right and every IP table carrying the family stamp (link, inventor link, ownership) is in `ColumnsRepairNeverMaps` with `record_repair.mapped_value_fixed_after_create`.
- Guard lists, `IpKeyFieldChange.MoveFamilyAsync` added with reasons: `RefileWriterUnfileRuleGuardTests.NeverUnfiles` (a family move never unfiles), `CoreRecordPairUpdateCheckGuardTests` (the typed writer), `InvoiceFamilyFieldLockGuardTests` (#2799, no invoice-family table). The reparent names the literal `sprk_ipright` (`DocumentReparentSingleCoreGuardTests`).

## 6. Seeding proof

With `"sprk_ipfamily"` removed from `RecordOwnershipResolver.OwnershipParentEntities` (temporary, restored by `finally`, `git status` clean afterwards), `IpFamilyStampTests` failed exactly the two family-ownership tests (`ARightUnderASecureFamily_…`, `ARightUnderAnOrdinaryFamily_…`: the right fell to the caller's unit team). Restored: all pass.

## 7. Not done here (see `notes/defer-issues.md`)

DEF-5 atomic family + right create (escalated: needs a resolver "planned parent" decision); DEF-6 field security on the family's and right's access columns (needs task 046 + a uac-r2-agreed lock-script change); DEF-7 two ArchTests until SpaarkeMaster carries the IP tables; DEF-8 storage and documents (task 032); DEF-9 CoreCopy re-derivation outside the BFF; DEF-10 deploy steps.
