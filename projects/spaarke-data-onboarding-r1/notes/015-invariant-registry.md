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
