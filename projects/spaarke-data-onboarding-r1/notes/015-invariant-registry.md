# Task 015: invariant registry (notes)

## Step 1: contract types (2026-12-10)

**Why first:** the owner approved it on 2026-12-10 ("Yes, start 015"). ip-module-r1's task 029 builds its IP Check/Derive cores against these types, so they go to master in a small types-only PR ahead of this branch.

**Where:**
- Branch `work/onboarding-invariant-types`, commit 7c7e09d19d, from master dd59a17117.
- The same files are on this branch in 328c1c2bd9, identical file for file, so the later master merge sees identical content.
- I cherry-picked rather than merged: a merge would have pulled all of master in with it (conflicts in `projects/INDEX.md` and `Spaarke.Dataverse.csproj`, and the `ProcessingJobWriters` gotcha). That is the separate next master merge.

**Gate:**
- (a) is met: field-mapping #3922 and #3917 are merged, with no unmerged write-path commits.
- (b) is NOT met: contract Q-O1–Q-O5 and Q-F3 are waiting on the owner. Steps 2+ (moving checks out of the BFF) stay blocked until the owner approves the WP-7 amendment. The types move no checks and change no write path, so they don't depend on the amendment.

| Type | Contract | Decision |
|---|---|---|
| `InvariantPrincipal` (Person, SystemPrincipal, Migration, EngineRun) | §2.1 | A closed union. Empty ids and blank names are refused at construction, so no check treats `Guid.Empty` as unknown. EngineRun's batch and cutover are refused on any kind other than DocketBuild. **Deviation:** Migration and EngineRun carry `IdentityProfile` (string), not the contract's `identityObjectId`, because the writer's request carries the profile (design §9.4). The identity itself is enforced by `MigrationGuard` and the Dataverse role, not by a check. |
| `InvariantWriteContext(Principal, CorrelationId)` | §2.1 | This replaces task 014's flat `(IdentityProfile, BatchId, Approver, MappingVersion, CorrelationId)`. The operation stays per row (`InvariantRow.Operation`). `BulkRecordWriter` builds a Migration principal; an engine run needs its principal on the request, which is rules-engine's to wire. |
| `InvariantRow.GetMergedValue` | §2.1 rev. 4.1, §2.7 | A supplied payload value wins; otherwise the stored row's supplied value on Update; otherwise null. |
| `IRowCheck`, `IRowDerivation`, `CheckResult`, `DerivationResult` | §2.2, §2.3 | Pure. An invariant declares its facts through `FactsNeeded`, defaulting to none. `DerivationResult.Propose` copies its input. |
| `InvariantEntry(table, order, invariant)` | §2.4 | `Kind` comes from the implementation's type, and an entry must be exactly one of check or derivation. The docRow is `Invariant.Name`. |
| `IReferenceSnapshot`, `ReferenceFactKind<TKey,TValue>`, `ReferenceSnapshot.Builder`, `ReferenceFactLoader<TKey,TValue>` | §2.1, §2.2 | Three states: NotLoaded, Absent, Present. Only a key that was asked for and read counts as loaded; an unrequested key a loader returns is ignored. Two loads that disagree throw. Kinds key by reference identity, and keys compare with the kind's comparer. A loader that returns null throws rather than reading as "none found". Each host registers its own loaders (the BFF from Dataverse; the job from Dataverse plus staged rows). |

**ADR-010 (interfaces only for a genuine seam):**
- `IRowCheck`, `IRowDerivation` and `IReferenceFactLoader` have many implementations across projects (BFF, IP cores, loaders per host).
- `IReferenceSnapshot` has one implementation. It is the contract's read-only view, kept apart from the builder so a check cannot add facts. That keeps us within ADR-010 (Path C).
- No DI registration is added.

**Quality:**
- Spaarke.Dataverse, the BFF and the job build with `-warnaserror`.
- Contract and writer tests: 246/246.
- ArchTests: 3148/3149 at first. The ADR-038 B4 guard caught a constructor null-guard test (`InvariantWriteContext_WithNullPrincipal_Throws`), which I deleted; B4 is now green.
- Publish size: fresh master dd59a17117 is 44,289,859 bytes, master plus types is 44,303,658 bytes, a delta of +13,799 bytes. Both have 185 files and were zipped with `Compress-Archive`. No package changes.
- Adversarial review: see below.

**Adversarial review (one full pass, opus, 2026-12-10):** no fail-open on a live path, since nothing calls the types yet. All four F2 findings are fixed, each with a must-fire test:
1. `FactLookup.Value` could be read in any state, so an unloaded `bool` fact read as false and accepted the row. Now `Value` throws unless the fact is Present, and `TryGetValue` was added; `default` is NotLoaded.
2. `EngineRun` accepted an empty `ReleaseId` or `OnboardingBatchId`, also through `with`. Both are now refused, and the members are get-only.
3. The "closed union" claim was false: C# requires the copy constructor to be protected. The doc now says so and requires a rejecting default arm.
4. `FactsNeeded` didn't say which row it gets. It is now documented: the pre-derivation row, and keys never come from derived values.

The two K2 findings:
- K2 (collision under the key comparer): now throws, with a test.
- K2 (a list-valued fact can read as a disagreement): it fails closed; the loader doc now says one loader per kind per host merges its sources and fact types need value equality.

K4 (two read-back tests): a known limit.

Re-check: contract tests 52/52 on the types branch, writer and contract tests 253/253 here, B4 2/2.

rework: fix-round-1 task 015

## Step 2: mapping core (2026-12-15)

Branch `work/onboarding-015-mapping-core` (worktree `spaarke-wt-onboarding-015-mapping`), off master 098dd79cd6. Uncommitted at the time of writing; reviewed by field-mapping-r1.

**What moved:**
- `CreateTimeFieldMapping` moved whole, with no logic change, from `Sprk.Bff.Api/Services/Dataverse/FieldMapping/` to `Spaarke.Dataverse/FieldMapping/CreateTimeFieldMapping.cs` (namespace `Spaarke.Dataverse.FieldMapping`). No copy and no forwarding shim is left in the BFF; 34 BFF, test and ArchTest files got a `using` (or the new fully qualified name).
- The class and its members are now `public` (the BFF's `FieldMappingEndpoints`, `RecordCreationService`, `RootInvoiceLinkRedaction` and `InvoiceFamilyCoreRecordGuard` call them and `Spaarke.Dataverse` has no `InternalsVisibleTo` for the BFF): the constants, `ApplyFillOnly`, `ApplyCopyOverwrite`, `CollectSourceColumns`, `RegardingPairAndResolverColumns`. Everything else stays private.
- `RegardingPairAndResolverColumns` is now a `FrozenSet<string>` (`OrdinalIgnoreCase`) with the same five members. It reads `RecordColumnSets.RegardingPairIdColumn` / `RegardingPairTypeColumn` (added in step 1) instead of `SecureRootInheritance`.

**What stayed:**
- `SecureRootInheritance.cs` (uac-r2) is untouched. `RecordColumnSetsTests.RegardingPairNames_EqualSecureRootInheritance` pins the two names equal, and now says edits go to uac-r2.
- `IsCopyInvariantColumn` and its census entries (`PrivateMessageWriteGuardCensusTests`, `EngineEventRegardingLockCensusTests`) are where they were. `RecordCreationService.Mapping.cs` changed by its `using` only.
- No bulk caller was added.

**Conditions of the field-mapping-r1 agreement:**
- Condition 2 (regarding pair): met. The names live in `RecordColumnSets`, a BFF-side test pins them, and the set is frozen with its exact members pinned (`CreateTimeFieldMappingRefusedColumnsTests`).
- Condition 3c (guard allowlist): met. `MappingSourceCallerMaskGuardTests.Allowlist` names the new path; the guard's type lookup and its control strings use the new namespace. `FieldSecuredSourceRuleGuardTests` scanned the old BFF folder for private `IsSecured` readings and private access-model lists; its two folder scans now also cover `Spaarke.Dataverse/FieldMapping`, so the moved file is still scanned (a seeded private reading in the core fails it).
- Conditions 3a, 3b, 3d and 4: wait for step 4, which adds the bulk caller (RequiredCalls entry, mask scan, one protected-set builder). Condition 4 holds already, since the census entry did not move.

**Open point for field-mapping-r1:** `MappingSourceCallerMaskGuardTests.TheEngine_OffersNoOtherPathThatTakesASourceEntity` asserts `ApplyCopyOverwrite` is not public ("stays internal to the BFF assembly"). The push endpoint in the BFF calls it, so it must be public once the class leaves the BFF assembly. That assertion fails and was NOT loosened. It needs the owner's decision (see the PR text).

**Component justification (CLAUDE.md §11):**
- Existing: `CreateTimeFieldMapping` in the BFF, the one create-time mapping engine.
- Extension: it is already pure, so moving it whole is the extension; a second engine in the job would drift.
- Cost of doing nothing: the onboarding bulk writer lives in the job, which cannot reference the BFF, so it could not apply field-mapping rules at all, or would need a copy.

**Step 2 result (2026-12-15):** PR #4336 (branch work/onboarding-015-mapping-core, 30e18d8078 + 6fc143893f), sent to field-mapping-r1 for review. Publish size 098dd79cd6 45,449,319 B against 30e18d8078 45,448,904 B, -415 B, 185 files each; no vulnerable packages. One opus adversarial pass: no runtime defect. F2 (stale 'internal to the BFF' wording in the guard and the engine doc) is fixed. Hardening taken: a caller pin for ApplyCopyOverwrite (must-fire proven), and RegardingPairTypeImpliesIdGuard matches the RecordColumnSets pair constants (K1, ahead of step 4). Known limits: the Allowlist has no staleness check; a production project outside src/server would escape the scan (none exists); rules-engine-r1's spec and notes still cite the old path.


## Step 3: stamp core (2026-12-15/16)

PR #4371 (branch work/onboarding-015-stamp-core, c1f2d1a09a + 7fe4cd2c97), merged to master at 5470c5c1a0 on 2026-12-16 (owner go; field-mapping-r1 AGREE). The stamp rule (`CoreAncestorStamps.Apply`) and the `CoreAncestorStamp` record moved to `Spaarke.Dataverse/CoreAncestorStamps.cs`. Both `ApplyStamps` overloads and `DeriveForHostAsync` call it; the FR-26 gap warning stays in the resolver (`LogUnstampable`) and now has tests. The taxonomy did not move (condition 5). Publish size +819 B. One opus pass: F2 (third copy in DeriveForHostAsync; untested warning) fixed; K2/K3/K4 known limits in the PR.

## Step 4: plan (owner decisions 2026-12-16)

**Route A (owner):** small PRs to master, like steps 1-3; the BFF calls each extracted check as it lands. The writer-level parity tests (through `BulkRecordWriter`) come when this branch next merges master; until then each slice's parity test compares the BFF single path with the registry entry directly.

**IP wiring last (owner):** uac-r2's condition 5 (IpInvariantRegistration + IpRegistrySetLoaders in the same diff as the Migration-producer ArchTest) is the LAST slice. ip-module-r1 (2026-12-16): 029e has no master date (the IP branch waits for an owner-chosen SpaarkeMaster release with all 10 IP tables); the loaders can move to `Spaarke.Dataverse/Ip` via a proposed IP task 029f (BFF reads become delegates/records declared in Spaarke.Dataverse); they are asking their owner.

**Slices:**
- 4a: `RecordInvariantRegistry` (from this branch) to master; row 1 (server-owned columns), with the bulk path's one stated difference (the autonumber is allowed: legacy numbers kept, Q-F3) as a parameter, not a copy. The per-table data comes from `RecordColumnSets`; any per-table set still only in the BFF (event's engine writer-only columns, the communication access column) moves there first. Reviewer: field-mapping-r1 (RecordTableRules) and uac-r2 where a ParentLineage set is read.
- 4b: row 2 (access columns), NEW-3 (BFF-owned communication columns), U2/U4/U10 on the merged row. Reviewer: uac-r2.
- 4c: row 9 (search-index drop) and row 10 (record number, bulk-only).
- 4d: derivations: rows 3 (fill-only mapping, conditions 3a/3b/3d), 4 (stamp over the parent fact), 7 (Access Permission), NEW-7/NEW-8.
- 4e (design: `015-slice-4e-design.md`): owner and secure: row 5/15 (B), row 6 (X via the effective-secure check), NEW-4/NEW-5, the uac-r2 owner-out-of-scope refusal (`invariant.owner_out_of_scope`).
- 4f (last): Migration-producer ArchTest + IP wiring (waits on IP 029f reaching the job). 2026-12-16: ip-module-r1's owner approved 029f (projects/spaarke-ip-module-r1/tasks/029f-ip-invariant-registration-shared-library.poml, e851dbaa36; not started). It moves IpInvariantRegistration and the three loader files to Spaarke.Dataverse/Ip and reaches master with the IP branch; ip-module-r1 will send the public names when done.

**Slice 4a review conditions (2026-12-16).** rules-engine-r1 agrees in principle to the shared event writer-only set and the narrow `EngineRightStampGuardTests` allowance. Its conditions:
1. The pin test checks members, count and comparer, with a must-fire control.
2. The allowance is located by file AND by the `EventWriterOnlyColumns` initializer. Must-fire controls: a second mention, another shared file, and a mention outside the initializer.
3. The set is refusal-only: never written, never read to supply a value.
4. Nothing in the onboarding path writes the engine stamps, including through mapping.

The guard is an S2 trust guard, so the allowance also needs uac-r2's agreement; send uac-r2 the PR directly.

**Carry to slice 4d (from condition 4 and review finding 1):** row 1 judges only source-supplied columns (`InvariantRow.SuppliedColumns`), so a DERIVED value bypasses it. Every derivation must therefore refuse to propose a server-owned or writer-only column. In particular, the fill-only mapping's protected set must include `RecordColumnSets.EventWriterOnlyColumns` and the R1 policies' table-owned sets. Add a registry-level must-fire test: a derivation proposing `sprk_engineright` is rejected.

**uac-r2 conditions on declared server-owned derivations (2026-12-16, #4380 pass 2).** `IRowDerivation.DerivesServerOwnedColumns` is accepted if all four hold:
- (a) **Hard set.** No declaration can cover the hard set: `ownerid`, the owning columns, `sprk_securitybu`, created and modified on/by, `overriddencreatedon`, `createdonbehalfby`, `statecode`, and `EventWriterOnlyColumns`. Such a derived key is refused `invariant.registry.derived_hard_column`.
- (b) **Snapshot.** A test pins every (derivation, table, declared column). A change to it needs uac-r2 review.
- (c) **Scope.** A declaration counts only for the derivation that declares it, and only on its own table.
- (d) **Slice 4d.** Slice 4d proves its `sprk_accesspermission` derivation on matter and project against the BFF writer before the declaration ships.

Items (a)–(c) are in slice 4a; (d) carries to slice 4d.

**Owner decision (2026-12-16): no renumbering on Update.** Slice 4c, row 10: on Update, a payload record number that differs from the stored value is refused. The same number re-sent is accepted. Needs a stable code, a parity case, and a must-fire test.

**IP 029f public names (ip-module-r1, 2026-12-16), for slice 4f.** IP 029f is merged into `work/spaarke-ip-module-r1` (411d51a46e). It reaches master only with the IP branch. uac-r2 agreed at c82f5f8a33. Namespace `Spaarke.Dataverse.Ip.Registration`:
- `IpInvariantRegistration.Entries`
- `IpInvariantRegistration.HostSuppliedKinds`
- `IpInvariantRegistration.Loaders(IpInvariantReads)`
- `IpInvariantReads(Records, Siblings, Numbers, Now)`
- `IpInvariantReads.FromQuery(query, now)`: app-only and meant for the import job. The BFF is barred from it by `IpBffAppOnlyRegistrationGuardTests`.

Depend on nothing else in that namespace without telling ip-module-r1. Slice 4f also waits for the IP branch to reach master.

**Carry to slice 4d (uac-r2, #4380 final):**
- K2: add a test for the trim in `Declares`, or require canonical declarations and fault the row otherwise, when the first declaration lands.
- K3 (optional): require keys to match `^[a-z][a-z0-9_]*$`.

## Slice 4b: design (2026-12-20, owner "Yes, start 4b"; for uac-r2 agreement)

Worktree `C:\code_files\spaarke-wt-onboarding-015-access`, branch `work/onboarding-015-access-columns`, off master d2db8f778d.

**Scope.** Contract row 2 (access columns), NEW-3 (BFF-owned communication columns) and, on Update, U2/U4/U10, for the six R1 tables. On the R1 tables U2's only columns are NEW-3's (the fixed-after-create pair is Signal/Decision Record only). U4 is row 1 on Update: 4a's check already judges the Update payload, so 4b adds the parity cases only. U10 is rows 1 and 2 on Update.

**Proposal S (shared precedence, as in 4a).** A new pure `AppOnlyColumnRule.FirstRefusal` in `Spaarke.Dataverse/Invariants` holds the column arms of `InheritedAccessPermission.RefuseAppOnlyWrite`, in its order: narrowing value/record (document, communication; the submission marker on document), document links, BFF-owned document columns, secure-root columns, the table's access columns, writer-only columns, BFF-owned communication columns, owner, creator. The per-table inputs the BFF alone knows are parameters: whether the table is a secure root, its access-column set, its writer-only set, and app-only versus caller. The BFF's `RefuseAppOnlyWrite` keeps the table-name check, the access tables and the playbook Assigned-To arm. It calls the shared rule for the middle and maps the hit to its `RecordOwnerResolution` with its own wording, so the invoice reasons stay in the BFF. There is one precedence and no copy.

**Sets moving to `RecordColumnSets`** (the BFF's sets become them, as for `ContactAccessColumns`; `RecordColumnSetsTests` pins them to the BFF constants they came from):
- `AccessPermissionColumn` (`sprk_accesspermission`)
- `SubmissionMarkerColumn` (`sprk_restrictedbysubmission`)
- `DocumentLinkColumns` (2)
- `BffOwnedDocumentColumns` (9)
- `SecureRootColumns`: `sprk_issecure`, `sprk_accesspermission`, `sprk_accessinheritance`, `sprk_securitybu`, `sprk_containerid`

**Bulk check (`AccessColumnsCheck`, row 2).** Registered for the six R1 tables after row 1. It runs as app-only, which is stricter than the single path's system principal (which refuses only the document code; invariant-extraction row 2, "bulk-only stricter"). It judges `InvariantRow.JudgedColumns`, so the Create seam's owner bind keeps the exemption row 1 already has. On Update it judges the payload. Codes are the BFF's `sdap.access.*` codes.

**Parity.** A test runs the BFF `RefuseAppOnlyWrite(AppOnly)` and the bulk check over every set member and a control column of each R1 table, on Create and Update, and requires the same code and column. Must-fire cases cover each arm, the precedence (a column in two sets keeps the earlier code), and the owner bind exemption.

**Alternative P (rejected unless uac-r2 prefers it).** The BFF function stays as it is and the bulk check re-implements the R1 subset, held equal only by the parity test. That is two copies of an S2 precedence.

**uac-r2 agreement (2026-12-20): proposal S, with conditions.**
1. Characterization first. On master d2db8f778d, before any refactor, a test records every answer of `RefuseAppOnlyWrite` as (code, column, reason wording). It covers every table the function knows × every member of every set plus one control column × AppOnly/Caller × Create/Update. The baseline is committed first. After the refactor it must be byte-identical, invoice reasons included, and the existing suites run unchanged.
2. The shared rule is pure and fails closed. A null or missing parameter refuses. An unknown table is refused by the BFF wrapper. A test pins the arm order, using a column in two sets.
3. `RecordColumnSets` is the one source of each set; the BFF points at it. An ArchTest finds no other literal set (must-fire and must-not-fire controls). Membership is pinned against a data list.
4. Columns are judged after `NormalizeColumn`. Must-fire cases cover the bind, `_x_value` and casing forms, on one access column and one communication column.
5. `AccessColumnsCheck` runs app-only, after row 1, on Create and Update. A census test proves every bulk writer of an R1 table runs the registry. The owner-bind exemption applies on Create only.
6. Placement in `Spaarke.Dataverse/Invariants`; §11 answers and the publish-size delta go in the PR.
7. Two Opus review passes. The baseline commit and the refactor commit go to uac-r2 separately.

**uac-r2 on the clarifications (2026-12-20): both agreed.**
- (a) The no-copy guard covers refusal sets only: a set naming two or more members of one shared set, outside `Spaarke.Dataverse/Invariants`. Existing ones go in a ratchet baseline. It must fire whether the members are written as constants or as string literals, with a must-fire case for each form.
- (b) In 4b, a registry-level test stands in for the census.

## Merge checklist: the PR that brings BulkRecordWriter (the onboarding job) to master

uac-r2 holds these as merge conditions. Do not drop them.
1. **Census ArchTest (slice 4b, condition 5):** every bulk writer of an R1 table runs the registered checks. No direct write may skip the registry.
2. **Guard lists (slice 4a):** add the job's assembly to the guard and snapshot lists.
3. **Registry source (slice 4a):** an ArchTest that the host builds the registry only from `RecordInvariants.Entries`.

**uac-r2 (2026-12-20) on the baseline findings.**
- Three commits agreed: (1) baseline, (2) refactor with the record byte-identical, (3) normalising in one place.
- (3) refuses with a generic `sdap.access` code any key that, once normalised, is not a plain column name, a name plus `@odata.bind`, or a `_x_value` form. That includes leading, trailing or inner whitespace, Unicode lookalikes (fullwidth ＠, NBSP) and the empty key. Must-fire cases cover each, on one access column and one communication column.
- The record diff for (3) must show only null → refused lines, with the counts in the commit message.
- This fixes a gap that already exists in the single BFF path, and the fix belongs in this slice.
- Before (3), check that no BFF caller of `RefuseAppOnlyWrite` sends legitimate keys with another `@` annotation (for example `@odata.type`). Such callers would start being refused.
- Known limit: the writer-only arm on `sprk_communication` never fires, because narrowing refuses the column first.
- The arm-order pin uses `sprk_communicationthread.sprk_threadtype`: the access code for AppOnly and Playbook, the communication code for Caller.
- The record file may be compressed or sorted, but it must keep every answer.

**uac-r2 on commit 2 (2026-12-20).** Commit 2 (ae39bed0d5) is confirmed, and the three guard edits are signed off. Still to do in this PR (commit 4):
- (i) The writer-only mismatch path. When `RefuseWriterOnlyColumns` returns null after the shared rule found the arm, refuse as Undecided and log a Warning with a code. Add a test with a seeded mismatch.
- (ii) An equality pin for each of the five real copies (`AccessConferringColumns`, `AccessColumnsNeverMapped`, `IdentityLinkColumns`, `AlwaysRefusedColumns`, `AccessModelSourceColumns.Exact`). Each must equal its shared set, or be a stated superset of it, so a drift in either direction fails the build.

The conversion of those copies, the six array-shaped refusal lists and the guard's known limits are filed as #4408. uac-r2 runs the two Opus passes on the full PR head after commit 3.

**Slice 4b status (2026-12-20).** Branch `work/onboarding-015-access-columns`:
- 0dc30b2355: the baseline;
- ae39bed0d5: the refactor;
- dcc138e435: one normaliser plus malformed keys;
- 00880cf1a8: the diff script;
- b6524a36d1: row 2 registered, the mismatch Warning and the copy pins.

Publish size is 150,597,258 B against master's 150,585,518 B (+11,740 B; 185 files each). No vulnerable packages.

**uac-r2 Opus pass 1 on 00880cf1a8: CHANGES, with two evidence fixes (in progress).**
- F3: two deliberate refused→refused code changes from commit 3, signed off by uac-r2. A space before `@odata.bind` now reaches an earlier arm:
  - `sprk_communicationthread` "sprk_threadtype @odata.bind" (AppOnly, Playbook): communication → access_column;
  - `sprk_communication` "sprk_accessinheritance @odata.bind" (every identity): writer-only → document_access. This matches the known limit that the writer-only arm never fires on a communication.

  Both keys are added to the record.
- F3: the diff script counts every refused→other code as forbidden, except an explicit allow-list it prints.

**Known limits (uac-r2 pass 1):**
- The malformed check reaches every caller of the **app-only** path, not every caller. `UpdateRecordActionCore.cs:211` writes a confirmed proposal as the person, so Dataverse judges it under their privileges. The system-principal create (`RecordCreationService.cs:573`) acts only on the narrowing code, on a payload the server builds.
- `ParentLineage.cs:1615`, the `default: ColumnRuleUndecided()` branch, cannot be reached from the BFF. Failing closed is proven at the rule level.

**IP input for slice 4f (ip-module-r1, 2026-12-20).**
- `IpInvariants.Entries` for `sprk_ipright` (Spaarke.Dataverse/Ip/IpInvariants.cs:16-33, IP branch) registers six entries: reference-number derivation, identity derivation, status derivation, number collision, family required, and classification.
- The dateless rule (`IpBaseDateRule`, NamedRule "IpActiveCreateBaseDate", merged 2026-12-19) lives ONLY in the BFF create pipeline. IP will extract it as a shared `IpBaseDateCheck` entry, parity-tested, before 4f. **4f depends on it.**
- Reference-number counter writes stay with `IpReferenceNumberAllocator`, called by task 070's writer (DEF-18). The registry entry is a derivation only.
- IP's owner decision: IP rights are created only in the app, and native Create and Excel import are removed from the IP tables. Removing native Create live waits until our migration import exists in the environment. Customer self-service import that runs the rules is its own work item.
- **DECIDED 2026-12-21 (D-ON-25): refuse per row at preview, plus a programmatic fix route (mapping rule, keyed correction template, re-run of stages 3–4). The question was:** a migrated active right with no base date. Should it be refused, or imported with a coded warning under a preset? No creating Action is raised on import.
  - Recommendation: refuse per row at validate/preview, with no writes, so the batch is never blocked; the preview lists each row with its code.
  - Then the operator supplies the date, or chooses a documented preset that imports those rows with a coded warning.

**uac-r2 Opus pass 2 (2026-12-20): #4411 is AGREE at 204dd437ee.** All mutants were killed. One addition was asked for without re-review: a K4 ArchTest that keeps the `refuseWriterOnlyColumns` seam test-only. uac-r2 will check after merge that master equals 204dd437ee plus that test. The BFF change joins a dev build only on the owner's go (uac-r2).

Merge conditions carried forward:
- **K1, a merge condition of slice 4e (before any derivation is registered):** derived keys never reach row 2.
  - AccessColumnsCheck judges JudgedColumns, which is computed before derivations, and DerivedKeyRefusal asks only row 1. A probe derivation proposing contact.sprk_standinggrant, sprk_externalobjectid, sprk_matter.sprk_issecure, sprk_document.sprk_parentdocument and sprk_communication.sprk_isinternalonly was accepted.
  - Fix: DerivedKeyRefusal also runs AppOnlyColumnRule.FirstRefusal (app-only, R1 inputs) on every derived key and refuses any hit. Keep the probe as a must-fire test.
- **K3, a merge condition of the BulkRecordWriter PR (next to the census):** a malformed key can reach a decision's Column raw, including CR/LF inside a lowercase key. Escape Column (the ShownKey helper) wherever it is logged or returned. MET 2026-12-25: `ShownColumnName` (shared; the BFF helper moved into it) in `CheckResult`, `InvariantRowDecision` and `BulkWriteRowResult`. The two other conditions of this PR: `BulkMessageSenderCensusTests`, and `RecordInvariantRegistrySourceGuardTests` with the job in the guard lists.
- **K2 (no action):** five per-rule pre-filters pass no logger. They still refuse as Undecided, and the write paths behind them log.
- **Coordination:** SharedSetCopyPinTests `accessNotNamed` vs field-mapping's #4412 (the fix for #4409). Whichever PR merges second updates the pin and the citation.

## Slice 4c: design proposal (2026-12-21, for uac-r2 and field-mapping-r1)

Worktree `C:\code_files\spaarke-wt-onboarding-015-number`, branch `work/onboarding-015-search-number` off master 1932613443.

### Row 10: record number (matter, project, event; bulk only)

A new `RecordNumberCheck : IRowCheck` in `Spaarke.Dataverse/Invariants`, registered for the three tables after rows 1 and 2.
- **Data.** The column is `TableColumnPolicy.AutonumberColumn`, which is already shared. The shape prefixes (`MAT-`, `PRJ-`, `EVT-`) go into `RecordColumnSets` next to the number columns, pinned against the SpaarkeMaster autonumber formats.
- **Create:**
  - The number is required and non-empty after trimming: `invariant.I-11.number_required`.
  - The platform shape `<prefix>` + 6 digits, case-insensitive, is refused: `invariant.I-11.platform_number_shape`.
- **Update** (owner, 2026-12-16):
  - A payload number different from the stored value is refused: `invariant.I-11.renumber_refused`.
  - The same number re-sent is accepted, and so is an absent number.
  - **Comparison:** ordinal after trimming both sides. A case-only difference counts as a renumber. Open for reviewers: ordinal or ordinal-ignore-case? Dataverse alternate keys are case-insensitive.
  - **No stored number:** if the stored row has none, the payload value is judged as on Create (required is moot; shape applies).
- **Uniqueness is NOT a row check.** The registry judges one row at a time.
  - **Within the batch:** the validate stage (task 034, dedupe, FR-09) owns it. It is a batch-level check over the staged rows, refused per row with `invariant.I-11.number_duplicate_in_batch`. 4c only adds the code constant, so 034 uses the same one.
  - **Against Dataverse:**
    - matter and project: the alternate keys enforce it at write time;
    - event: has no alternate key. A reference fact `RecordNumberTaken(table, number)` loaded in one set read per chunk refuses a number already used by another record: `invariant.I-11.number_taken`. NotLoaded counts as undecided, so the check fails closed.
- **BFF parity:** none. The single path refuses the number column outright (row 1 with `numberAllowed: false`). The parity test asserts both paths refuse a platform-shaped number, with different codes, as stated.

### Row 9: search-index columns (matter, project, event, document)

- **The contract (agreed 2026-12-10) says "drop and log, as the single path".** The registry has no drop: checks never change a row, and derivations only fill.
- **Proposal: refuse instead** with `invariant.I-5.search_index_server_only` on Create and Update. The search-index columns are `SearchIndexNameResolver.LookupColumn` and `LegacyTextColumn`; both move to `RecordColumnSets.SearchIndexColumns`, with the BFF reading the shared set.
- **Why refuse rather than drop:**
  - a value can only reach these columns through a mapping rule that targets them, so it is a mapping-definition error;
  - refusing it at validate/preview, where nothing is written, surfaces it once and the mapping is fixed (D-ON-25 route);
  - a silent drop on a migration would hide a wrong mapping;
  - it adds no new "strip" surface to the registry (§11).
- **Batch impact:** no row is blocked once the mapping is fixed. The mapping editor should also refuse these columns as targets.
- **Alternative (not recommended):** a registry `IRowDrop` kind, which is new surface.
- **This changes contract row 9, so it needs both reviewers' AGREE.**

### Tests

- A must-fire test for each code.
- Registry-level tests through `RecordInvariants.Entries`.
- The order pinned after row 2.
- `R1TableColumnPoliciesTests` entry counts updated.
- Fact NotLoaded → undecided.

**Slice 4c built (2026-12-21), branch `work/onboarding-015-search-number` 964238ccab.** Rows 9 (Order 220) and 10 (Order 230) are as agreed; the contract is at rev. 4.5.

**Job obligation (with BulkRecordWriter / task 034):** the `RecordNumberTaken` loader, `ReferenceFactLoader<RecordNumberKey, RecordNumberHolders>`, Kind = `RecordNumberCheck.RecordNumberTaken`.
- One set read per chunk on `sprk_eventnumber` for the trimmed numbers; read every row, any statecode.
- Keep only rows that match `RecordNumberKey.Comparer` (Dataverse may return accent-insensitive extras).
- Return `One(id)` or `Several`, and leave out numbers nobody holds.
- Merge entries that compare equal.
- Throw on a read failure, never return empty.
- Log ids and counts only.
- Known limit: a stored value with leading whitespace isn't found by an equality filter.

**Not done:**
- The two table sets (`R1SearchIndexedTables`, `R1RecordNumberTablesWithoutKey`) are not in the no-copy guard: adding them flags 15 unrelated table lists. They are pinned by unit tests instead, as `R1SecureRootTables` is.
- field-mapping-r1 found a single-path gap: no BFF update path refuses the record-number column (RefuseFixedAfterCreateColumns lacks it). The owner is asked in their session.

**uac-r2 Opus pass on #4415 (2026-12-21): CHANGES, one F1, fix in progress.** The 8 mutants were all killed, and the BFF widening is correct.
- **F1, being fixed in #4415:** the platform-shape rule let lookalikes through: fullwidth digits or letters, a fullwidth hyphen, accents, zero-width or BOM characters. Under the default collation Latin1_General_CI_AI these still collide with the autonumber.
  - Fix, judge only: fold the value (NFKC, strip Cf, strip Mn) before the shape test. The writer keeps the raw value.
  - `RecordNumberKey.Comparer` uses the same fold, so the event Taken fact and task 034's dedupe judge equality the way Dataverse does.
- **K, merge condition of slice 4e (extends 4b's K1):** derived keys never reach row 9 either. The derived-key check in DerivedKeyRefusal must also refuse `RecordColumnSets.SearchIndexColumns`; 4d's fill-only mapping (row 3) is exactly that path. Keep the reviewer's probe as a must-fire test.
- **K, merge condition of the job's `RecordNumberTaken` loader:** SQL `=` ignores trailing spaces and misses leading ones. The loader must build each stored value's key with `RecordNumberCheck.NumberKey` (trimmed and folded) and compare with `RecordNumberKey.Comparer`, never trust the SQL match alone. Otherwise a padded event number reads as absent and a duplicate gets through.
- **K, no action:** the two table sets left out of the no-copy guard are covered by parity pins.
- **F1 fixed in bad7df119d.** `FoldForCollation` = NFKC → remove Cf → NFD → remove Mn → NFC → trim. It judges only and never changes the stored value; `RecordNumberKey.Comparer` uses the same fold plus ignore-case. **Loader addition:** build the found-keys dictionary with `RecordNumberKey.Comparer`, and merge stored rows that fold equal into `RecordNumberHolders.Several`; otherwise `AddLoaded` throws.

## Slice 4d: design (2026-12-22, owner "Yes, start 4d"; for uac-r2 and field-mapping-r1 agreement)

Worktree `C:\code_files\spaarke-wt-onboarding-015-derivations`, branch `work/onboarding-015-derivations`, off master 481aec134f. Facts below were read on that commit.

**Corrections to the contract found while mapping the BFF:**
- **Row 3.** The BFF's system-principal create does NO field mapping (`RecordCreationService.cs:324-329` throws, `:687` skips). The only app-only mapping is Repair. The parity twin for row 3 is therefore `RepairMappingAsync`, not the create. It matters because the §6 reconcile proves "Repair would find nothing" on a migrated row.
- **Row 7.** On matter and project the BFF writes no Access Permission in the create (`RootAccessPermission`), and a supplied one is refused (rows 1 and 2). So 4d registers NO derivation there, and uac-r2's condition (d) has nothing to prove. The `ApplyInheritedAccessPermissionAsync` the contract cites has no production caller; the twin is `InCreateAccessPermissionAsync`.
- **Row 7, tops.** The inherited value comes from the TOPS of the filing chain, not from the immediate parent's stored value.
- **Row 4.** Only event and communication have stamp sources. A document has none, so it gets no derived stamp; matter and project neither.

**Four PRs, in this order:**

**4d-1: registry conditions, NEW-7, NEW-8.** No code moves.
- `DerivedKeyRefusal` also runs `AppOnlyColumnRule.FirstRefusal` and refuses `RecordColumnSets.SearchIndexColumns` (4b K1, 4c K). A declared column (`DerivesServerOwnedColumns`) is exempt from the app-only arm exactly as from row 1; the search-index columns can never be declared. K2: a declaration that is not canonical faults the row.
- NEW-7 becomes a CHECK, not a derivation: a derivation cannot clear a supplied value. A regarding type with no id is refused `invariant.NEW-7.type_only_pair` (event, communication, project). The single path clears the pair and warns; on a load it is a mapping error, so refusing tells the customer: complete the pair from the source record and do not drop it; a person decides when the source has only half. Stated difference, outside the parity corpus.
- NEW-8: a check that a supplied `sprk_regardingrecordurl` is exactly the canonical relative URL of the pair's record. The type's table comes from a `RecordTypeTable` fact (`sprk_recordtype_ref`). Refused `invariant.NEW-8.record_url_mismatch`; unloaded fact `...undecided`. An absent URL stays absent, as on the single path. No canonicalising rewrite: the supplied text must already be canonical.

**4d-2: core-ancestor stamp (row 4)** for event and communication.
- Move the pure taxonomy to `Spaarke.Dataverse`: `CoreAncestorLookups`, `IntermediateRootColumns`, `StampSourceColumns`, `ClassifyStampSource`, and the pure half of `DeriveStampsAsync` (root columns of a read row -> stamps, two roots of one type refused, private message -> none). The BFF calls them. The TypeScript and PowerShell pins (field-mapping condition 5) follow the taxonomy.
- Fact: `IntermediateRow(table, id)` = the root references of the intermediate, or "private message". Fill-only (`MissingOf`): a supplied stamp is kept, and a supplied stamp that disagrees is refused `invariant.I-1.stamp_mismatch` (the contract's equality check). AmbiguousSource and InconsistentPair are refused; None and DirectRootLink derive nothing.

**4d-3: Access Permission (row 7)** for event, communication, document.
- A supplied value is already refused on communication and document (row 2). On event a supplied value that differs from the inherited one is refused `invariant.I-16.below_or_above_inherited`; the single path replaces it.
- Fact: `InheritedPermission(parent table, id)` = Found(value) | NoParent | Undetermined, from the tops of that parent's chain. Derived value = `MostRestrictive` over the row's filing parents. Undetermined or unloaded is refused `...undecided` (stricter than the single path, which writes nothing and waits for the reconcile job). A row with no filing parent derives nothing.
- Facts are asked BEFORE derivations, so the parents come from the row as supplied. That gives the same tops as the row with its stamps, because a derived stamp is the root of an intermediate the row already names. A test pins this.
- Shared by move, not copy: `MostRestrictive` and the three levels, and the filing lookups of the three tables (`ParentLineage.ChildFiling`), pinned to the BFF sets.
- OPEN for uac-r2: `sprk_accessinheritance` on communication and document. Option A (proposed): do not derive it. `DecideDocument` already defines a row with no record and a value equal to its parents' as inherited, and the reconcile job then writes the record once. Cost: one job write per migrated row after the load, and until then a user's narrowing made at the same moment as a parent's reads as inherited. Option B: derive the record too, which moves `AccessInheritance` serialisation to the shared library and gives the migration identity the field-security writer profile.

**4d-4: fill-only mapping (row 3)** for the five mapped tables. Last, because it needs an owner decision.
- The bulk derivation calls `CreateTimeFieldMapping.ApplyFillOnly` with the FILING PARENT as source and Repair's rules: access-model columns never copied, unknown source-column metadata maps nothing, a non-filing source refused `invariant.I-3.non_filing_source`, no rule may target a column that files the row.
- One protected-set builder in the shared library (condition 3d), called by the create, Repair and the bulk path.
- Rules, source row and column metadata arrive as facts; the profile is the one at the batch's mapping version.
- Conditions 3a (a `RequiredCalls` entry) and 3b (an `UnmaskedCallExemptions` entry like `RepairMappingAsync`'s). **3b needs the owner's decision with uac-r2's agreement.**

**Job obligations added:** loaders for `RecordTypeTable`, `IntermediateRow`, `InheritedPermission` (must walk to the tops over Dataverse plus the staged batch), and the mapping facts.

**field-mapping-r1 review of the 4d design (2026-12-22, code read at master, nothing run).** 4d-1, 4d-2 and the row 3 twin: AGREE. 4d-4: AGREE in shape, with the rules below. A design agreement between sessions; 3b still needs the owner and uac-r2.
- **Order change: 4d-4 moves AFTER slice 4e**, because rule (b) needs the row's final owner. New order: 4d-1, 4d-2, 4d-3, 4e, 4d-4, 4f.
- **Rules 4d-4 must carry from Repair:**
  - (a) Restricted source: if the source's Access Permission is Restricted or cannot be read, nothing is mapped unless the row itself is Restricted. Mapping therefore runs after row 7 and judges the final value.
  - (b) Secure source (`MappingSourceCopyGate`): decided from the source's owner and secure flag and the row's owner. If it cannot be told, nothing is mapped.
  - (c) The source is inferred from the row as supplied; derived stamps are copies, not filings.
  - (d) Never-mapped targets: `ColumnsRepairNeverMaps` (access columns, the regarding pair, access-conferring columns, display copies), both search-index columns, the `RefuseAppOnlyWrite` targets, the email-document links. The conferring list includes the BFF's bound `MembershipOptions`, so that part arrives as a fact.
  - (e) After the engine: a blank string is no value, a value the target column cannot take is left out, a Money column gets a Money. Unreadable target metadata maps nothing.
  - (f) The protected-set builder has a base (today's `ProtectedFromMapping`) and a separate Repair/bulk addition. The base must not change, because the create fills some of those columns.
- **3b wording:** the exemption's reason names (a), (b) and the access-model rule; Uses = 1, one named member.
- **Reconcile:** Repair reads the profile active when it runs, the batch maps at its own mapping version. The §6 reconcile compares versions, or reports that difference as its own case.
- **4d-2 also moves or places** `PartyRegardingColumns`, `SingleRootIntermediates`, `CarriableRootTypes` and the private-message test. ArchTests that name `CoreAncestorResolver.cs` by path must still scan the moved code, each with a must-fire: CommunicationBatchLinkNotFiling, DocumentAccessPermissionWriter, PrivateContextColumn, RecordFamilyEdges, SubmissionSourceEmailLinkNotFiling, FeatureRolePrivilege. uac-r2 must agree too (`RecordContainerResolver` and the access code read the taxonomy).
- **4d-1 stated differences:** a type-only pair is filled or cleared on the single path and refused on the load. A non-canonical URL naming the right record is rewritten on the single path and refused on the load. Blank URL = absent; URL with no pair id = refused; id with no type = only the id is compared, with the URL's own table.
- field-mapping-r1 reviews 4d-2 and 4d-4 as PRs, and 4d-1 only if it touches their files.

**uac-r2 review of the 4d design (2026-12-22, checked at master).** Agreed with one change: the access record is **option B** (derive it), not A.
- **4d-1: OK.** Test the exemption through `DerivedKeyRefusal` itself, with a must-fire on an undeclared app-only column and on a search-index column.
- **Condition (d): closed.** Pin that no Access Permission derivation is registered for matter or project.
- **4d-3: OK**, with: `NoParent` follows #3707 (a communication whose only parent is a thread with no regarding is filed under nothing); an unknown level at any top is Undetermined, never Standard; one definition, called by the BFF.
- **`sprk_accessinheritance`: B.** Reasons: the BFF's own create writes it with the value; without it, a parent that loosens before the reconcile job arrives leaves the row at the stricter level for good; and the job writes at most 500 rows per run (about 15,000 an hour), a limit shared with real raises. Conditions:
  - `AccessInheritance`'s stored shape, `Serialize` and `Parse` move by reference. The provisional and until-return factories keep their guards.
  - The load writes only a plain inherited record: the real parents, the live floor, no own value, neither marker. No filing parent, no record.
  - Parity test: `DecideDocument` over the migrated row returns no value write and no record write.
  - Both columns are then declared server-owned derivations, pinned by the snapshot test.
  - The column is field-secured on `sprk_communication` only. The migration identity needs CREATE on that one column. **Live step per environment, on the owner's go (task 021).**
- **Pacing (staging plan, tasks 021/034):** the reconcile job still examines each new row once (largest DEV run seen: about 24,000 rows). Load in batches, let the job catch up between them, and measure it on a DEV trial before any customer load.
- **4d-4 exemption: agreed in principle**, subject to the owner's decision and two passes on the PR: one named member, one use, reason in the entry; filing-parent sources only, checked against the parents the owner is decided over; Repair's source gates unchanged; access-model columns neither read nor passed to the engine; unknown column metadata maps nothing. **Explicit owner question:** may a bulk load copy field-secured source columns from the filing parent, as Repair does (owner decision 2026-11-27)?
- **Review passes:** one each for 4d-1 and 4d-2; two each for 4d-3 and 4d-4.

**IP inputs for slice 4f (ip-module-r1, 2026-12-22; nothing landed).** The BFF makes these writer-only: `sprk_ipright.sprk_closedreasonid`, and on right and family `sprk_renewalservicestartdate`, `sprk_renewalinstructionsetby`, `sprk_renewalinstructionseton` (the renewal instruction, from-period and scope already are). Our `sprk_ipright` policy must equal the BFF rule, so 4f needs one narrow allowance in the shared column check: creates on `sprk_ipright`, Migration principal, the batch's own landed row, named columns only (uac-r2 agreed in principle; two passes with 4f). The migration identity gets its own Create-only field-security profile for the import window only.
- Confirmed column: `sprk_closedreasonid`. Renewal instruction, from-period, scope, service start: yes when the source has them (owner, 2026-12-28, D-ON-29); approved by uac-r2 as design the same day, conditions in POML 070. Recommended no: set-by, set-on. Families: none.
- **Contradiction found:** the IP core accepts a closed right only when the batch is `Released` (`IpStatusInvariants` ~:143), and the #4043 rulings say the same of the two-column updater. Our rows are created in `Loading`; `Released` comes after Verified and Baselining. As written, every closed right would be refused. Proposed: "Loading, with its approval still holding". Needs uac-r2's agreement; sent to ip-module-r1.

**DEF-45 ruled (uac-r2, 2026-12-22).** Everywhere a #4043 ruling said "Released batch" about a job write, it now says: the batch is Loading and its approval still holds. Constraints added to tasks 034, 037 and 070.
- Gap found in our own plan: the approved report hash did not cover the staged rows, so nothing tied the approval to the data. Task 034 now puts a content hash per table in the report, and 037 recomputes it before the first write.
- **Rule for `sprk_importbatch`:** the approval, status, hash and policy columns are field-secured, split between the BFF and the job.
  **Agreed by uac-r2 (2026-12-22); now task 049.** Approval columns: BFF writes, the migration identity reads only, and empty always refuses. Status, report hash, mapping version and policy text: a second profile with both. Status alone never proves approval. Generic BFF paths refuse all of them, deployed first. The Decision Record states the two-person setting and both people.
- uac-r2 owns the External-team pass change: spaarke-dev/spaarke#4449, needed before the first delta import. Add the DEV trial's per-table numbers there.
- Migrated renewal instructions are a separate request to uac-r2 (they can stop renewals from being planned), after the owner's answer.

**4d-1 review (uac-r2 on #4461 at a5035eb636, 2026-12-22): CHANGES.** `DerivedKeyRefusal` held. Rulings for the pair and the URL:
- An Update that names neither half and no URL is not judged. One that names either half must bring both, usable (the id parses and is not all zeros; the type is a `sprk_recordtype_ref` reference). Same on Create. An id with no type is refused too: no planned source is known to need it, and uac-r2 reports the BFF's create refuses it.
- A type bound by alternate key is undecided. A stored column that was not read is undecided, never empty: `InvariantOperation.Update` carries what was read.
- An unchanged pair with no URL sent leaves the stored URL alone (real rows hold absolute URLs). A changed pair over a different stored URL is refused, and the message says to send the canonical one.

**Owed on this branch when 4d-1 merges in (the bulk writer lives here):** pass "all columns read" from `ReadStoredRowsAsync` (it reads every column; undeclared would refuse every pair move as undecided); a writer test that a null or blank is dropped whether the source or a derivation gave it. Also (uac-r2 AGREE at 12942270e8, 2026-12-22): a test or start-up check that fails when a column the checks judge is field-secured and the loading identity has no Read on it, because such a column would look empty.

**Built on this branch (2026-12-23), the owed writer work:**
- A table whose rules are not complete is refused with its own code, `onboarding.table_rules_incomplete`. A test covers every admission answer; a guard test pins the writer as the only caller of `GetTableAdmission`.
- A null or blank is dropped whether the source or a derivation gave it (tested on Create and Update).
- **Secured columns.** Not `StoredColumns.All` in every case: a field-secured column (or one whose metadata does not say) counts as read only when a field security profile of the loading identity, its own or a team's, grants Read. Otherwise a rule that needs its stored value refuses the row, and a derivation never fills it on an Update. If the grants cannot be read, nothing is sent (`onboarding.secured_column_read_unknown`).
- The grant reads (`SdkColumnReadPermissionSource`, its interface and two constants) moved from the BFF to `Spaarke.Dataverse/ColumnReadPermissions.cs`, unchanged. **Tell uac-r2 with the next PR.**
- **Needed before the first load (tasks 021/049, owner's OK):** the migration identity needs Read on `fieldpermission`, `systemuserprofiles`, `teamprofiles` and `teammembership`, and a field security profile granting Read on the secured columns the rules judge: `sprk_project.sprk_regardingrecordid` and `sprk_regardingrecordtype`; on `sprk_communication` the thread, direct recipient and private-context columns. Confirm the exact privileges on DEV.

**4d-4 owner question: answered 2026-12-22, same as Repair (D-ON-26).**

**Added to 4d-3 (uac-r2):** before any derivation is registered and before the first load, record for each column below who may supply it (source, a named derivation, or nobody), and enforce it:
| Column | Tables |
|---|---|
| `sprk_accesspermission` | event: refused from the source AND from any undeclared derivation (the BFF overwrites it with the parent's level) |
| container id columns | every R1 table that has one |
| `sprk_assigned*` | matter, project, event |
| the filing lookups | event, communication, document |
| the regarding pair | event, communication, project (for a project it is the filing link secure inheritance follows) |

**4d-2 addition (2026-12-22; sent to uac-r2 and field-mapping-r1, AGREED by both, with the conditions below).** The design said a row filed under no intermediate derives nothing; contract row 4 says a direct-core row takes its core lookup from the pair, and no BFF code was found that does it. So on the load:
- Pair names a core record, typed lookup empty: filled from the pair; a different lookup is `invariant.I-1.stamp_mismatch`.
- Pair names an intermediate this table can be filed under, typed lookup empty: `.typed_lookup_missing` (facts are asked before derivations, so its roots cannot be loaded).
- An Update moves the filing over a stored stamp it does not replace: `.stored_stamp_differs`. Unread or alternate-key filing column: `.undecided`.
- Fill only when no other core lookup is on the row; otherwise `.stamp_mismatch`.
- Fill BEFORE classifying (else a pair naming a matter beside an invoice reads as inconsistent). "Empty" is judged on the merged row: a pair naming matter B never overwrites a stored matter A.
- Pair names a party with its lookup empty: `.typed_lookup_missing`. Pair names a table this row has no lookup for: `.regarding_table_unsupported`.
- Private messages reuse the BFF code `sdap.communication.private.not_fileable` and its `PrivateFilingColumns` (parties included, thread lookup not), plus the pair's name, number and URL. On Create row 2 already refuses the private-context columns, so the check matters on Update.
- **4e:** an Update must not re-own a private message (the BFF guard refuses `ownerid` there). For an event or communication the typed lookup is an ownership parent and the pair alone is not (`RecordOwnershipResolver.cs:5990-6010`), so owner, Access Permission, Secure and Restricted all read the filled row.
- A private message that carries any filing is refused by its own check (merged row, both update directions; an unread marker is undecided), using the one shared rule.
- **Binding on 4d-3, 4e and 4d-4 (uac-r2):** a filled lookup counts exactly as if the file had supplied it: owner, Secure decision, Access Permission, mapping source. Facts are asked BEFORE derivations, so those slices must take the filing parent from the PAIR too when its typed lookup is empty (the pair gives a record type id, not a table: key the fact on the type id and record id, or resolve the table first). The 4d-3 note "same tops as the row with its stamps" does not hold for this case. Required test in 4e: pair names a Secure matter, typed lookup empty, the row gets the Secure owner; the same row in 4d-3 inherits that matter's Access Permission.
- `.claude/patterns/CAPABILITY-INDEX.md` row 4 must name `CoreAncestorTaxonomy.cs` (main session edits it, in the 4d-2 PR).
- **4d-3 and 4e (uac-r2):** Secure and Access Permission are judged over EVERY core record the row names, as the BFF does; if either is Secure, the row is not ordinary. Add the "project beside the matter" case to both.
- **Owed: the organization's policy and registry entry (Q-F5).** The merge of master (2026-12-22) brought `R1TableColumnPolicies` to this branch, which has the organization's `RecordTableRule`. Until both exist the registry answers `Unregistered`, so no organization loads. Add them with the organization rule's own PR; uac-r2 reviews its access columns.
- **Load order (uac-r2 review of 4d-2, 2026-12-22; binding on 4e and the staging plan):** parents load before children, in separate chunks: a row is judged against its parent as stored before the chunk. Re-filing a parent in a load does not restamp its children; the reconciliation job does.
- **A load never clears a value (FR-02):** the writer drops blanks, so every rule that asks for an old value to go says to send the right value or correct the stored record outside the load.
- **Owed with the writer (before 4d-3's PR):** a test that every consumer treats `RulesIncomplete` as "do not write".
- **No load before 4e, enforced in code (uac-r2; third commit of the 4d-2 PR).** Checked 2026-12-22: nothing constructs the registry or resolves the bulk writer yet, on this branch or master. All five R1 tables still lack the owner rule, so all are closed, not only event and communication: `GetTableAdmission` answers a new `RulesIncomplete` until 4e removes the table from the closed set. On this branch `BulkRecordWriter.AdmissionRefusal` must map that value to a refusal, with a test.

**4d-2 as built (#4486, 2026-12-22).** Corrections: a create naming a private-context column is refused by row 1 first, not row 2. No row needs both facts: a row filled from its pair is a direct link.
- IP lookups (`sprk_regardingipright`, `sprk_regardingipfamily`) are not in the shared lists yet; the IP project's merge adds them. **uac-r2, 2026-12-22:** the IP branch (`work/spaarke-ip-module-r1`) adds both to the lineage (family = core lookup, right = intermediate) and the BFF filing list follows. Whoever merges second puts them into `CoreAncestorTaxonomy`, not the resolver; the pinned sets change with it. Until then a load refuses any row holding either lookup. 4f needs that merge first.
