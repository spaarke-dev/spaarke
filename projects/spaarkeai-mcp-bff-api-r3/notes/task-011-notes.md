# Task 011 notes — RecordDraftStore (spec FR-15)

## What was built
- `Services/Records/RecordDraftStore.cs`, `RecordDraftModels.cs`; one `AddSingleton` in `WorkspaceModule.cs` beside `ProjectPreFillService`.
- Keys (ITenantCache, version 1, tenant arg = tid): `record-draft-meta:{oid}:{draftId}`, `record-draft-file:{oid}:{draftId}:{fileId}` (one entry per file), `record-draft-idem:{oid}:{sha256(kind|recordType|key)}` (value = draft id), `record-draft-lock:{oid}:{draftId}`.
- API: `CreateAsync / GetAsync / GetFileAsync / UpdateAsync(Func<RecordDraft,RecordDraft>) / DeleteAsync`; outcomes `Ok / NotFound / Unavailable / LimitExceeded`, reason codes `record.draft_not_found`, `record.draft_store_unavailable`, `record.files_too_many`, `record.files_too_large`. `RecordDraftOwner.TryCreate(tid, oid)` canonicalises (lower case, safe chars only).
- For tasks 023/024/026/042/043: the pre-fill stage enum is `RecordPreFillStage` (Queued, Reading, Extracting, Done, NothingFound, NotConfigured, Failed); the wire spelling (`nothing_found` etc.) is the tool's. A draft with files starts `Queued`. Update changes only Hints / PreFill / Proposal. Stage and result writes from the job: `UpdateAsync(owner, draftId, d => d with { PreFill = ... })`.

## Decisions / deviations
1. **Update TTL is the time left, not 4 h.** POML says "exactly 4 h on every write of metadata and file bytes". Create writes exactly 4 h (every entry). An update rewrites only the metadata, with `ExpiresAtUtc - now` (at most 4 h), so the metadata never outlives the file entries and an active draft never lives past 4 h from creation (ADR-015 approval is 4 h). Asserted in `Update_RewritesTheMetadataWithTheTimeLeft_NeverMoreThanFourHours`.
2. **Update/Delete take a short lock** (`TrySetIfAbsentAsync` + `RemoveIfValueAsync`, 10 s, ~1 s wait) so the job's stage write and a tool's write cannot overwrite each other, and a stage write already in flight cannot bring a deleted draft back (verifier pass 1, F1). Last-write-wins only between two updates of the same part; `Revision` counts writes.
3. **Retry key scope = caller + kind + record type** (verifier pass 1, F2): the same words used for create and update, or for matter and project, are different drafts. Tasks 024/042 plan `McpIdempotency.RunOnceAsync` as well (24 h window, fingerprint). The two layers overlap; decide there whether the tool keeps only one (the store's claim answers "the first draft under this key" and does not fingerprint inputs).
4. Rollback on any create failure or caller cancellation removes files, metadata and the claim (compare-and-delete by draft id).

## Redis size and tier check (POML step 1)
- Cache: Azure Managed Redis (`Microsoft.Cache/redisEnterprise`, `infrastructure/bicep/modules/redis.bicep`): customer stamp `Balanced_B0` HA (0.5 GB class), dev B0 non-HA; eviction policy `AllKeysLRU` (bicep :82). Redis values up to 512 MB; the biggest draft entry is one 10 MB file as base64 JSON (~13.4 MB), so the **max value size is not a constraint** (chat upload already stores 50 MB entries the same way, `ChatDocumentEndpoints.cs:1118`).
- **Capacity risk (flagged, not a STOP):** a full 30 MB draft is ~40 MB of base64 JSON. A 0.5 GB cache holds a dozen full drafts at once; with AllKeysLRU an overflow evicts the least recently used keys, which may be other features' cache entries, and a draft whose entries were evicted reads as NotFound/Unavailable. The spec Assumption ("30 MB drafts with 4 h TTL fit at expected volumes") is unmeasured. The owner should confirm the tier / expected concurrency before Phase 1 tools ship (task 019/049 deploy gates).

## Seeding proof
Dropped the oid from `MetaCacheId` (key = draft id only): 4 of the tenant-isolation tests failed (other-caller Get, Update, Delete and the key-boundary test); restored. Dropping the oid from the retry-claim id fails `Create_WithTheSameKeyFromTwoCallers_KeepsEachCallersFirstDraft`; an unconditional lock release fails the two lock-lapse tests.

## Tests (63 in the RecordDraftStore filter: 50 first run + 13 added from verifier findings)
Behaviour: `tests/unit/Sprk.Bff.Api.Tests/Services/Records/RecordDraftStoreTests.cs` (POML location; `tests/CLAUDE.md` wants new files under a KEEP path, so `/test-diet` may flag it; the isolation file is the KEEP one). Tenant isolation: `tests/integration/tenant/Records/RecordDraftStoreTenantIsolationTests.cs` (real reads through the store over `InMemoryTenantCache`).
Tests beyond the criteria (one line each): retry-key overlap and stale/evicted claim and caller-scoping (verifier F1/F2: a stale claim blocks a key for 4 h); cancel mid-stage and committed-but-faulted write (F1: orphaned 40 MB entries); update/delete lock tests (F1: a deleted draft came back); proposal update (FR-10 state); expiry after 4 h (FR-15c); malformed ids touch no cache; owner canonicalisation; model has no authorization member (criterion 9).
`Update_FiveOverlappingUpdates_AllApply` uses the system clock on purpose: the waiters' 50 ms retry delay is real store work and a fake clock compresses it against the holder's real writes.

## Verifier passes
Pass 1: 3 F1 (stale claim blocks key; delete vs in-flight update brings draft back; partial create on cancel and on committed-but-faulted write), 2 F2 (overlap tests never overlapped; retry-key vs McpIdempotency overlap) — all fixed / recorded (decision 3). Pass 2 (independent): no F1/F3, 5 F2 test gaps (retry-claim caller scope, compare-and-delete lock release, unbounded wait loops, weak authorization-field guard, surviving mutants) — all fixed. K-class, not fixed: lock can lapse under a very slow Redis (logged); an orphan lock after a failed release blocks the draft up to 10 s; a retry key `b|c` collision across record types needs the same caller and a record type the tools validate; null file content throws (argument misuse); no per-caller draft quota (same exposure as chat upload); `RecordLookupChoice.Candidates` / `CurrentValue` are caller-readable data cached 4 h: Save (043) must NOT treat "selected id is among the candidates" as authorization.
uac-r2 review: PR link to be sent by the main session after commit (SendMessage local_94feedd9-4df1-43b0-b64b-8f530ca3626a).

rework: fix-round-1 task 011

## BFF hygiene (root section 10, bff-extensions)
- Placement: in BFF, Services/Records beside RecordFieldSets and the pre-fill services; one singleton registration in WorkspaceModule; no new package, endpoint or background service.
- Publish size (Release, linux-x64 framework-dependent, Compress-Archive Optimal, PDBs included, fresh worktrees at C:\tmp\pubsize\011, same pre-task commit with and without the task's 3 source files): 42.868 MB -> 42.894 MB, delta +0.026 MB, 185 files both sides.
- CVE check: dotnet list package --vulnerable --include-transitive on Sprk.Bff.Api: no vulnerable packages.
- Build: 0 warnings, 0 errors. ArchTests full run (before the verifier fixes) 3397 passed; ADR009/Adr038/ADR010 subset re-run after fixes 16 passed.
- adr-check: ADR-009 (all access via ITenantCache, versioned, no authorization cached), ADR-010 (concrete singleton), ADR-015 (owner-approved, path C, D-004), ADR-032 (Unavailable outcome), ADR-038 (no banned patterns; behaviour test file sits in the grandfathered unit folder per the POML), ADR-044 (ids lower-case canonical) compliant; ADR-007/013/028/052 not applicable.
