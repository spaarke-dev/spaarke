# DEF-39 (#4398): walled IP family aborted the secure-child sweep

Branch `ip-r1/def-31-walled-family` (from the IP module branch at `f072eb8a03`). Fixes the two merge blockers; the full fix (the family as a described secure root, with its child tables) stays with task 031.

## The defect

`sprk_ipfamily.sprk_issecure` had no field security, and IP User holds Write on the family at Deep, so a user could set the flag natively. `SecureChildReconciliationJob.ListSecureRootsAsync` then listed the family (it is in `SecureChildLineage.Roots`). Its pass threw in `AssignCascadeChildOwners.TablesFor` ("Not a secure root"). Nothing caught the exception per root, so the run aborted and no cursor moved. `sprk_ipfamily` sorts before `sprk_matter` and `sprk_project`, so every secure matter and project stopped reconciling.

## What changed

**(a) The flag is locked** (commit `d472b383ad`).
- Two IP tables carry `sprk_issecure`: `sprk_ipfamily` (a secure root, `SecureChildLineage.NonGrantRoots`) and `sprk_ipright` (it carries the family's access columns; not a root). No other IP table carries it. Both are now locked.
- `IsSecured` 1 in both `Entity.xml` files.
- `Other/FieldSecurityProfiles.xml`: both tables get a row in "Spaarke BFF-Managed Field Readers" (read 4) and in "Spaarke BFF-Managed Field Writers" (read, create, update 4), the same as the matter, project, work assignment and invoice. The writer profile's only members are the BFF application users, so only the BFF (and System Administrator, owner decision F4) can write the flag.
- `scripts/Set-SecureFlagFieldSecurity.ps1` and `scripts/Repair-SecureFlagNulls.ps1`: both tables added to `$Tables`.
- `SecureFlagFieldSecurityAssertion.Tables` (the standing live assertion) and its agreement tests (`SecureFlagFieldSecurityScriptAgreementTests`): updated, with two new parser drifts (one per IP table).
- `ScriptSecuredColumnsSourceGuardTests` (ArchTest) now also reads `$Column` and `$Tables` from the lock script, so every secure-flag table must ship locked in the SpaarkeMaster source. It has a new must-fire control for the family.

**Writers of the flag on the IP tables: none.**
- `RecordTableRules.Ip.cs` lists the flag in `TableServerOwnedColumns` on both tables: it is refused in every caller create. It is also refused on every generic update: for the family through the root kind (`ParentLineage.SecureRootColumns`), for the right through `FixedAfterCreateColumns`.
- `RecordCreationService.IsolatedCreateFields` writes the flag only for tables where `SecureRootInheritance.Inherits` is true (project, work assignment).
- `/provision-project` and `/unsecure-project` take only the external-grant roots (project, matter, work assignment).
- The IP wizard client does not send the flag. The IP forms keep it read-only (`FAMILY_READ_ONLY` and the right's list in `sprk_ipright_form.js`).
- The BFF reads the flag on IP tables (`IpOfficeNumberRung`, the container resolver, the lineage) as the app user, which is a writer-profile member. Users keep reading it through the reader profile on every business unit's default team. Nothing that works today breaks.

**(b) A failing root is contained per root** (commit `08bdd6a4ca`).
1. `ListSecureRootsAsync` still queries every root table, but leaves out the flagged records of a table that `AssignCascadeChildOwners.Describes` does not describe. It counts them, and the run logs one Warning per run per table: `secure_child.root_not_described table=<t> count=<n>`. This is not an error: the run's success is unchanged. The table's `modifiedon` entries are dropped too, so the recent-changes "record itself changed" route does not pick the family up from the listing. `AssignCascadeChildOwners.DescribedRoots` is the list `ReownedByCascadeTables` already used; it is now named, and `Describes` reads it.
2. `SecureChildReconciler.ReconcileAsync` wraps `pass.RunAsync()`. An unexpected exception (not `OperationCanceledException` with the token cancelled) is logged as an Error, `secure_child.root_pass_faulted`, with the table, the root id and the exception type only (no message and no exception object, ADR-015). The call then returns that root `Failed`, with the detail "the pass faulted (<type>); rows it reached before the fault may already be written". Cancellation still propagates.

Healthy roots take exactly the same path as before: the filter matches only tables that are not described (today only `sprk_ipfamily`), and the catch only fires when a pass throws.

## Cursor behaviour for a Failed root

The job already handles a root that comes back incomplete; a `Failed` report is one such root, so nothing new was needed in the cursor code.
- The run report lists the root in `incompleteRoots` as `<table>:<id>: Failed — <detail>`, and the run is unsuccessful (`Success = false`, the ErrorMessage counts it).
- **Sweep window:** the sweep cursor still moves to the last root of the window (the existing rule: an incomplete sweep root is the sweep's to revisit). The failed root is not lost: the sweep wraps around at the end of the list and reaches it again on the next pass. The same is true of any root whose pass came back Failed before this change.
- **Recent changes and catch-up:** the root goes into `_pendingRoots` and is retried first in the next run, as long as the listing still lists it. The catch-up cursor moves on, as it does for any carried root.
- The watermark is unaffected: it depends on the recent-changes listing, not on per-root outcomes.
- A family is never in the listing while it is not described, so the retry set drops it. That is logged as "no longer flagged secure, so it is no longer carried", which is misleading for a family (see "Known limits"). It is reached again only if a row filed under it changes.

## Counts

- New regression tests: `tests/integration/regression/Issue4398_SecureChildWalledIpFamilyTests.cs`, 4 tests (skip plus Warning; must-not-fire with an unflagged family; a throwing root reported Failed while the matter and project after it reconcile; cancellation still stops the run). New ArchTest: 1 (`TheIpFamilySecureFlag_UnsecuredOrUngranted_Fails`). New agreement drifts: 2.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `tests/unit/Sprk.Bff.Api.Tests`, filter `SecureChild|Ip|SecureFlag|Issue4398`: 11,461 passed, 0 failed, 10 skipped (pre-existing skips).
- `tests/Spaarke.ArchTests` (full): 3,811 passed, 0 failed.
- `dotnet format whitespace` on the 7 changed .cs files: clean.
- Pester: there is no Pester test for `Set-SecureFlagFieldSecurity.ps1`.

## Mutation evidence

Each mutation was run against the suite, then restored; the diff was checked to be clean afterwards.

| Mutation | Failing test(s) |
|---|---|
| M1: skip removed (`Describes` check disabled in the listing) | `#4398: a flagged IP family is left out of the listing with one coded Warning, ...` |
| M2: catch disabled (filter matches only `ObjectDisposedException`) | `#4398: a root whose pass throws is reported Failed, ...` (the run threw `ArgumentOutOfRangeException`) |
| M3: catch without the cancellation filter | `#4398: cancellation during a root's pass still stops the run ...` (the run went on to the project) |
| M4: `IsSecured` 0 on `sprk_ipfamily.sprk_issecure` | ArchTests: `ISS-069: the script-applied BFF column locks ... ship in SpaarkeMaster`, `ISS-069 control ...`, `#4398 control ...` |
| M5: `sprk_ipfamily` dropped from the lock script's `$Tables` | ArchTests: `ISS-069: ... ship in SpaarkeMaster`, `#4398 control ...`; unit: `SecureFlagFieldSecurityScriptAgreementTests.TheLockScript_SecuresTheColumnTheBffReads_...` |

The pre-change files cannot be compiled against the new tests, because the tests name the new codes. M1 plus M2 together reproduce the pre-change behaviour of the two halves.

## Live apply (a later deploy; the owner's go first)

The source change reaches a new stamp through the SpaarkeMaster import. Existing environments (dev `spaarkedev1`, and each customer stamp that has the IP module) need:
0. Read-only, before the lock: list the records with `sprk_issecure = true` on `sprk_ipfamily` and `sprk_ipright` (ids and counts only), e.g. `GET <url>/api/data/v9.2/sprk_ipfamilies?$select=sprk_ipfamilyid&$filter=sprk_issecure eq true` and the same on `sprk_iprights`. Nothing writes the flag on these tables, so any found was set by a direct write. A flag set earlier stays true through the lock, and after the lock only a System Administrator can clear it. The owner decides whether to clear any found (before step 2 a user with Write can; after it only a System Administrator). A flagged family is skipped by the reconciler with the `secure_child.root_not_described` Warning, and creates under it are refused.
1. `pwsh scripts/Repair-SecureFlagNulls.ps1 -EnvironmentUrl <url> -Apply`, then `-Verify`. Precondition (p4) refuses the lock while any row holds NULL; the IP tables default to No, but rows written before that default may hold NULL.
2. `pwsh scripts/Set-SecureFlagFieldSecurity.ps1 -EnvironmentUrl <url> -BffApplicationIds <ids> -ClientNoLongerWritesFlag -Apply`, then `-Verify`. The four existing tables report OK; the script secures and grants on `sprk_ipfamily` and `sprk_ipright`, and prints the masked window for each. (p5) needs no new client: no IP client writes the flag.
3. The standing assertion `SecureFlagFieldSecurityAssertionTests` (live run) then passes with the six tables. Until step 2 runs in an environment, that live assertion reports NOT LOCKED for the two IP tables there; this is expected and is the signal to apply.
4. Deploy the BFF with commit `08bdd6a4ca` before or with the IP module, so that a family flagged before the lock (or by System Administrator) cannot stop the sweep.

DEF-12 is narrowed (2026-12-18): #4391 already locks `sprk_accesspermission` on `sprk_ipright` and `sprk_ipfamily` (`AccessMarkerColumns`). What stays open under DEF-12 is `sprk_securitybu` on both tables (not secured on the matter either) and the live applies of the #4391 and #4398 locks.

## Known limits and notes

- ~~The recent-changes pass can still reach a flagged family through a changed row filed under it.~~ Fixed in uac-r2 pass 1 (below): that route is filtered too, so a family is never reconciled, never Failed and never carried. Rows filed under a flagged family are not reconciled until task 031.
- ID: renumbered DEF-39 (it was first filed as DEF-31, which collided with #4072). DEF-29 and DEF-30 of tasks 062/063 are now DEF-37 (#4390) and DEF-38 (#4395).
- The #4380 snapshot (`CreatorPersonProvenanceOnlyGuardTests`) is about creator-person columns and is not affected.

## uac-r2 pass 1 fixes (2026-12-18, commit `a71558f6c3`)

uac-r2 approved the lock half (a). The fixes to the containment half (b):

1. **F1, the recent-changes route.** `SecureRootsAboveAsync` also answers a flagged family reached through a changed row filed under it. `ExecuteAsync` now filters `recent.Roots` through `AssignCascadeChildOwners.Describes` before `alreadyFirst` and `firstRoots`. The removed roots join the listing's in the one `secure_child.root_not_described` Warning per run per table; the count is of distinct records, so a family found by both routes counts once. The family is no longer reconciled, reported Failed or carried. (`SecureRootListing.NotDescribed` now holds the ids, not a count, so the two routes can be merged.)
2. **F2, the catch logs the exception.** `SecureChildReconciler.ReconcileAsync`'s pass-fault catch calls `LogError(ex, ...)` like its neighbours, with the same code and message.
3. **F3, the modifiedon removal (M5).** Test 1 now stamps the family's own `modifiedon` in the window and still asserts the skip. **M5 still survives, and cannot be killed:** `SecureRootListing.ChangedSince` reads `ModifiedOn` only for records in `Roots`, which never holds a family, so the removal is dead code (an equivalent mutant). It is harmless and left in place; removing it would change no behaviour. The claim in (b)1 above that the removal is what keeps the family off the "record itself changed" route is wrong: leaving the family out of `Roots` is what does it.
4. **F2, the ratchet.** `#4398 ratchet: ...` asserts that `SecureChildLineage.Roots` minus `AssignCascadeChildOwners.Describes` is exactly `["sprk_ipfamily"]`, with an in-test must-fire control (a new root breaks it). Task 031 empties the list.
5. **F1 (low), no exception type to users.** A faulted root's detail is now `SecureChildReconciler.PassFaultedDetail`, neutral text; the type is in the log only. `/provision-project` and `/unsecure-project` put the report's detail in the Problem detail, so neither shows a type now. Test: `Transition_WhenTheChildPassThrows_TheProblemDetailNamesNoExceptionType` (both endpoints). The fixture gained `ReconcilerLogger`, read when the scope builds the reconciler and reset per test.
6. **Pre-existing, same class: the ordinary-parent-move pass.** `ReconcileOrdinaryParentMoveAsync` now catches a throwing pass per root (non-cancellation only), logs `secure_child.ordinary_root_faulted` with the exception, the table and the root id, and returns the root Failed with the neutral detail and the owner writes the pass had attempted (so the job's write cap still counts them). Before, one throwing ordinary root aborted the run, and the run ran that pass before saving the secure sweep cursor, catch-up cursor, watermark and carried roots, so all of them were lost. The job's existing handling of an incomplete ordinary root applies (carried when writing; it fails the run only when writing).

**Test 3** no longer uses the family (its route is filtered now). It makes the matter's pass throw instead: the reconciler's capturing logger throws at the matter's first move into isolation, before the write (the `CapturingLogger.Intercept` seam, which nothing in the pass wraps). It asserts the matter Failed with the neutral detail, the exception logged (`NotBeNull`, `InvalidOperationException`), and the project after it reconciled.

**Counts**
- New tests: 4 in `Issue4398_SecureChildWalledIpFamilyTests` (family through a changed row; throwing ordinary root with the sweep cursor saved; the ratchet; test 3 rewritten), 2 in `SecureChildTransitionTests` (one theory, provision and unsecure). The file now has 7 tests.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `tests/unit/Sprk.Bff.Api.Tests`, filter `SecureChild|Ip|SecureFlag|Issue4398|ProvisionProject|UnsecureProject`: 11,521 passed, 0 failed, 10 skipped (pre-existing skips).
- `tests/Spaarke.ArchTests` (full): 3,617 passed, 0 failed.
- `dotnet format whitespace` on the 5 changed .cs files: clean.

**Mutations** (each applied, built, run against `Issue4398|SecureChildTransitionTests` (63 tests), restored; source clean after each)

| Mutation | Failing test(s) |
|---|---|
| M6: recent-route filter removed | `#4398: a flagged IP family reached through a changed related row is left out with the Warning, and the run succeeds` |
| M7: `LogError` without `ex` | `#4398: a root whose pass throws is reported Failed, ...`; `Transition_WhenTheChildPassThrows_...` (both cases) |
| M5: modifiedon removal undone | **none: survives (equivalent mutant, item 3)** |
| M9: a new undescribed root (`NonGrantRoots = [IpFamily, "sprk_newsecureroot"]`) | `#4398 ratchet: ...` |
| M10: the detail carries the exception type again | `#4398: a root whose pass throws ...`; `Transition_WhenTheChildPassThrows_...` (both cases) |
| M11: ordinary-root catch disabled (filter matches only `ObjectDisposedException`) | `#4398: an ordinary root whose move pass throws is reported Failed; ...` (the run threw) |

**Docs.** DEF-12 narrowed (here, the `defer-issues.md` index row and its section) to `sprk_securitybu` plus the live applies. `docs/guides/SECURE-PROJECT-ENVIRONMENT-SETUP.md` §7d has an IP paragraph beside the invoice one. The live-apply plan has a read-only step 0.

## Dead removal deleted (uac-r2 AGREE at 733c050289, M5 equivalent)

The modifiedon removal for roots with no described cascade in ListSecureRootsAsync is deleted. It had no effect: ChangedSince reads ModifiedOn only for records in Roots. After the change, the SecureChild and Issue4398 tests pass 1,725/0 and the build is 0/0.
