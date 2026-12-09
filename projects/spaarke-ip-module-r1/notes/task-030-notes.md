# Task 030 notes: family as secure/core root, right as intermediate (2026-12-08)

> Worktree `C:\wt\ip030`, branch `ip-r1/task-030` from `work/spaarke-ip-module-r1` at cabb367b11. Rigor FULL, opus @ high, directional.
> Owner approval (chat 2026-12-08): "Yes, run wave 5". BFF code on the branch only; dev writes only for deleted test rows plus the field-security metadata.
> Review packet for uac-r2: `notes/task-030-uac-review-packet.md` (every list entry, the derivation, the census, the seeding proof).

## What was built

- **Family = core record and secure root.** `CoreAncestorResolver` (core list, lookup, intermediate roots, stamp sources, new `CoreCopyColumns` and `RootRequiredIntermediates`), the TS mirror and the backfill script; `SecureChildLineage.NonGrantRoots`; `RecordOwnershipResolver` ownership parents (family, right; a family's or right's `sprk_matterid` is a cross-reference, never a parent); `RecordContainerResolver` lockstep; `RecordFamilyEdges` rows with pins and baselines; external paths fail closed (`ExternalGrantRoot`, `ExternalDataService`, `NeverSharedTables`, the external role's never list); secure-owner role json; regarding-filing-columns json; browser adapter.
- **Family stamp.** A right's `sprk_regardingipfamily` is a copy of `sprk_familyid` (CoreCopy), planned before the owner and bound in the create body; rows on a right take its family in one hop.
- **Family move** (task 021 leftover 3). `IpKeyFieldChange` with `FamilyMove`: `ReparentAsync` decides the right's owner over the new family before the caller's version-conditional PATCH runs inside it (both lookups written together); then the after-re-file step (`SecureChildReconciler.AfterRefileAsync`); `AfterWriteAsync` re-stamps every child whenever the write was attempted (also after a 409 unsettled owner or a fault). Missing dependencies fail closed (500 CheckFailed). The endpoint passes the resolver, the restamper and the caller's object id.
- **Repair** (leftover 2). The IP key fields (every fixed-after-create column of the family, the right and the IP rows that carry the family stamp) are in `ColumnsRepairNeverMaps` with `record_repair.mapped_value_fixed_after_create`.
- **Census** (leftover 1). `IpKeyFieldChange.cs` moved to `UnscannedWriters`; the ChildRecordRoutes exemption is replaced by a list naming where the IP tables' secure / ordinary / refusal cases live (they are never under a matter): `RecordCreationServiceIpRightSeamTests` "Task 030 census" and `IpFamilyStampTests`. 042b parity declares the four IP stamped tables outside its invoice theory.

## Seeding proof

Removing `"sprk_ipfamily"` from `RecordOwnershipResolver.OwnershipParentEntities` (temporary, restored in `finally`, `git status` clean) made exactly the two family-ownership tests of `IpFamilyStampTests` fail (the right fell to the caller's unit team). Restored: 18/18 pass.

## Dev writes

- Five refusal probes, 2026-12-08T20:38–20:39Z: create attempts on sprk_ipfamily / ipright / iprightlink / ipinventorlink / ipownership (ids 03000000-0000-4000-8000-0000000030a1 … 30a5) all answered HTTP 403; no row was created, so nothing to delete.
- Read-only metadata GETs (navigation properties; IsSecured of the access columns on matter, family, right).
- **No field-security write** (DEF-6): matter secures `sprk_issecure` and `sprk_accesspermission` only (not `sprk_securitybu`); the Access Permission lock engine refuses tables outside SpaarkeMaster (its p6; IP tables join in task 046); the secure-flag lock is pinned across uac-r2's lock script, profile script, standing assertion and `SecurableEntityRegistry`.

## Deviations from the POML

- **E2 (atomic family + right) not built: escalated, DEF-5.** Every check of the right's create (caller AppendTo on the family, owner decision, pre-write rules, stamp plan) reads the family, which in one transaction does not exist yet. Options (planned-parent overlay in uac-r2's resolver; decide/write split with a derived owner; keep 021's compensation) need an owner decision and, for the first, uac-r2 review. Task 021's compensation stays in force and tested.
- The POML says "do not edit RecordCreationService.cs (task 024)"; task 030 committed only the small stamp change task 021 left there. Whoever builds E2 must own that file (024 waits for 030).
- Field security AC: see DEF-6.
- Document under a right (AC): storage and `DocumentLinkFields` are task 032 (DEF-8).

## Review

- Adversarial pass 1 (opus): F1 sweep on environments without the IP schema -> release gate (DEF-10); F2 x4 fixed (five guards: after-re-file step called, three lists, literal table; restamp after any attempted write; a row naming a family and a right follows the right, disagreement refused; Repair covers every IP stamp table); F3 fixed (seam alias, restamp and unsettled tests, refusal without write, right-only ownership tests, census wording); F4 fixed (Access Permission comment, adapter comment).
- Adversarial pass 2 (opus, scoped to the fix diff): F1 fixed (a family move asks AppendTo on the new family as the caller before the reparent; a denial is the uniform 404; route ledger updated); F4 fixed (after-re-file step observed on success and absent on refusal, reason codes pinned, 412 no restamp, agree case marked as the control); K4 fixed (no restamp after a definite 4xx); K2 recorded as a merge-order rule in DEF-10 (task 026 with or before 030).
- Pass-1/2 test fallout fixed: seam fixture registers IP families in the ownership world and binds sprk_RegardingIPFamily; 042b parity drops the right (a core copy, not a stamp-source child).

## Checkpoint state before the restart (2026-12-08, WIP commit)

**Acceptance criteria**
- Done: family is a core record and secure (non-grant) root; the right is a one-hop intermediate; family stamp on create (core copy) and on a family move (reparent + restamp + after-re-file step); rows on a right stamped and owned through the right; underivable stamps refused; Repair refuses IP key fields; census entries; external paths fail closed; seeding proof.
- Held / escalated: E2 atomic family + right create (DEF-5, needs an owner decision; compensation stays). Field security on the family's and right's `sprk_issecure`, `sprk_accesspermission`, `sprk_securitybu` (DEF-6, not written). Document regarding a right (DEF-8, task 032).

**Reviews and fixes done**
- Adversarial pass 1 (opus): every F-class fixed; F1 schema-absent sweep → release gate DEF-10.
- Adversarial pass 2 (opus, fix diff): F1 fixed (AppendTo on the new family as the caller before the reparent, 404 on denial, route ledger text); F4 test gaps fixed; K4 fixed (no restamp after a definite 4xx); K2 → merge-order rule in DEF-10 (026 with or before 030).
- Last verified run (before the pass-2 fixes): focused suite 3793/3793 pass; ArchTests fail only on the expected three (022b, Core User linking: DEF-7; ISS-039: before this task).
- code-review / adr-check: not yet run as separate passes (findings so far are covered by the two adversarial passes).

**What remains**
1. Build the BFF, then re-run the focused tests. The pass-2 fixes in `IpKeyFieldChange.cs`, `IpKeyFieldChangeTests.cs`, `IpFamilyStampTests.cs` and `RouteAuthorizationGuardTests.Ledger.cs` have NOT been compiled or run yet. Check: `AfterRefileIds()` contains RightId on success. If the reconciler's queries do not carry the id as a condition value, assert on the query shape instead.
2. Run the full ArchTests (expected failures: 022b, Core User linking, ISS-039) and the FULL unit suite (`dotnet test tests/unit/Sprk.Bff.Api.Tests/Sprk.Bff.Api.Tests.csproj`). The first full-suite run was stopped by the restart.
3. Measure the publish-size delta. Master merge base e2be1b02a9 is already measured at **42.090 MB** (186 files), zip in the session scratchpad: worktree `C:\wtm30`, which still exists. Remove it with `scripts/worktree/Remove-WorktreeSafe.ps1`. Then run `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o <out>` in `C:\wt\ip030`, zip it with Compress-Archive Optimal, and compare. Expect about 0 (no csproj or package change).
4. Run a short code-review and adr-check pass on the full branch diff.
5. Finish the uac-r2 packet (`task-030-uac-review-packet.md`): add the final commit range and the AppendTo line, which is already in.
6. Commit the result as "feat(ip-module-r1): task 030 …" (message draft is in the session scratchpad, `t030msg2.txt`; add the pass-2 lines), then write the final report.

**Exact next step:** from `C:\wt\ip030`, run `dotnet build src/server/api/Sprk.Bff.Api/`, then the focused filter `IpFamilyStampTests|IpKeyFieldChangeTests|RecordRepair|Ip.|WriterBuilderOwnershipParity|SecureChildOwnershipAiToolTests|RecordCreationService|CoreAncestor`.