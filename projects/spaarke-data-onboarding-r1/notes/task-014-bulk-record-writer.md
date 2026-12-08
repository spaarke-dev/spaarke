# Task 014 — `IBulkRecordWriter` with ledger and resume: notes

Status: **done** (rev. 4 rework, 2026-12-08). The owner-routing block is resolved by the owning projects (uac-r2 ruled, field-
mapping-r1 agreed): the existing `Seam` disposition, the keyed read before the registry, and registry contract rev. 4.1 (§2.1,
§2.7, §2.8). `tasks/014-BLOCKED.md` is deleted. Committed with Wave 2. Publish-size delta measured (below).

**Contract §2.8 method names** (the two writer builders): `BulkRecordWriter.BuildCreateTarget` (the owner seam: refuses a row
with no `ownerid` bind, `onboarding.owner_unbound`, and binds the owner as given) and `BulkRecordWriter.BuildUpdateTarget`
(never sets `ownerid`; carries the keyed read's row version).

## Files

| File | Role |
|---|---|
| `src/server/shared/Spaarke.Dataverse/Bulk/IBulkRecordWriter.cs`, `BulkRecordWriter.cs` (+ internal `DegreeOfParallelismGate`) | the writer |
| `Bulk/BulkWriteRequest.cs`, `BulkWriteResult.cs`, `BulkWriterOptions.cs`, `IBulkWriteLedger.cs` (+ `InMemoryBulkWriteLedger`), `SourceKey.cs` (+ `LandingColumns`) | request, result, options, ledger seam, landing key |
| `Bulk/BulkRecordWriterModule.cs` | **extra file, not in the POML list**: `AddBulkRecordWriter` (ADR-010 constraint names the extension; it needed a home) |
| `src/server/shared/Spaarke.Dataverse/Invariants/IRecordInvariantRegistry.cs` | registry seam (+ `InvariantWriteContext`, `InvariantRowDecision`, `RowSupply`) |
| `src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs` | `Dataverse:EnableAffinityCookie` and `Dataverse:MaxRetryCount`, per instance |
| `src/server/shared/Spaarke.Dataverse/Spaarke.Dataverse.csproj` | `Microsoft.Extensions.Options` 8.0.2 (see deviations) |
| `tests/unit/domain/Dataverse/Bulk/BulkRecordWriterTests.cs` | 54 test methods (96 cases) |
| `tests/unit/domain/Dataverse/BulkMessagePrimitivesTests.cs` | duplicate-key mapping test (3 cases); the rolled-back test now uses a non-duplicate code |
| `tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs` | `OwnerSeam` entries (`BuildCreateTarget`, `RequireOwner`), `OwnerWriteEntry` (Seam), scanner fix, computed-table rule + controls |
| `tests/Spaarke.ArchTests/BulkRecordWriterSendGuardTests.cs` | send guard (new) + controls |
| `docs/data-model/onboarding-landing-contract.md` | 11 reserved characters (with `#`), `[a-z0-9-]` source system, nulls omitted, keyed read / row-version update |
| `tests/Spaarke.ArchTests/Adr032/AsymmetricRegistrationTests.cs` | reasoned `UnreachableRegistrars` row for `AddBulkRecordWriter` (the BFF does not call it, per the ADR-010 constraint) |

## Design decisions

- **Order of work (rev. 4).** Validate options and request shape (a default `SourceAsOf` is refused) → table admission from
  the registry seam (`GetTableAdmission`: `Unregistered`, `NotARecordTable`, `GenericCreateRefused` each refuse with a stable
  code; only `Admitted` proceeds) → source system (`[a-z0-9-]`) → plan chunks (source-id validation, last-wins dedupe,
  writer-owned columns dropped, **non-supplied values dropped**, etag, ordinal key sort, cut) → ledger read → if anything is
  pending: `sprk_source` metadata, the `sprk_importbatch` row must exist (`onboarding.import_batch_missing`, before any send) →
  per pending chunk: **keyed read** (`sprk_sourcesystem` = system AND `sprk_sourceid` IN ids, all columns), classify each
  row, registry → start marker → send.
- **RecordTableRules through the seam, not a copy.** `RecordTableRules` lives in the BFF (`Sprk.Bff.Api`), which
  `Spaarke.Dataverse` cannot reference. The registry (task 015, BFF side) answers `GetTableAdmission` from
  `RecordTableRules.All` and its `GenericCreateRefused` flag; the writer holds no second list.
- **Classification (contract §2.1/§2.7).** No stored row → `Create`. One stored row of THIS batch (same `sprk_importbatch`,
  source system and source id) → `Update(storedRow)` with its id and row version. A stored row of another batch, or with
  no batch → `onboarding.row_owned_by_other_batch`. Two stored rows, a failed or truncated keyed read, or no row version →
  `onboarding.operation_undecided` (not recorded; re-read next run). `BulkWriteMode` no longer changes what is sent.
- **Two builders (§2.8).** Create rows go through `CreateMultiple` with `BuildCreateTarget` (the census seam). Update rows go
  through `ExecuteMultiple` (continue on error) of `UpdateRequest { Target = BuildUpdateTarget(...), ConcurrencyBehavior =
  IfRowVersionMatches }`. Learn check: `UpdateMultiple`/`UpsertMultiple` carry no per-row concurrency behaviour, so
  optimistic concurrency needs the per-request `UpdateRequest.ConcurrencyBehavior` with `Entity.RowVersion`
  ("Optimistic concurrency", Dataverse developer guide). A `ConcurrencyVersionMismatch` (0x80060882 / -2147088254) is
  rejected `onboarding.concurrent_edit`: never retried blindly, not recorded, re-read next run.
- **Owner.** `RequireOwner` accepts only an `EntityReference` to `team` or `systemuser` with a non-empty id; otherwise the row
  is rejected `onboarding.owner_unbound` before the registry and is never sent. Until task 015 binds owners, every Create
  row is refused this way (Update rows still go).
- **Send guard.** Every bulk send method takes a `RegistryClearedChunk`, which only `EvaluateChunkAsync` creates, after its
  `_registry.EvaluateAsync` call (ArchTest `BulkRecordWriterSendGuardTests`).
- **Chunk identity.** `c` + six-digit index over the deduplicated, ordinally key-sorted rows; hash = SHA-256 over source
  system and each row's (source id, etag), length-prefixed. Including the etag means a changed row under the same key
  changes the hash, so a re-run with edited input refuses (`ledger-input-mismatch`) instead of silently skipping it.
  Sort is ordinal so chunk identity never depends on culture data (ICU version).
- **Duplicates** use a case-, accent-, width- and kana-insensitive comparer approximating the server collation
  (`Latin1_General_CI_AI`); a source id with leading/trailing whitespace is `sourceid-invalid` (SQL ignores trailing
  spaces). `#` added to the POML's reserved set (the maker page lists it; Learn's developer page lists 10).
- **DOP.** Every REQUEST (first send, split halves, ExecuteMultiple, throttle retries) takes a slot. The hint is read
  BEFORE the slot is freed, so a lowered hint governs the next request; follow-up requests queue ahead of new chunks
  so a started chunk finishes first. Cap is 1 until the first hint; first hint adopted at once; later ones after
  `DopRefreshInterval`. Retry-After is waited without a slot.
- **Ledger.** A chunk is recorded (create-only) only when every row is confirmed (Created, Updated, Rejected other than
  `operation_undecided`/`concurrent_edit`, or a `RowFaulted` row whose error code is not transient). Transient row codes are
  never recorded: SQL timeout (0x80044151), generic SQL error incl. deadlock (0x80044150; Learn lists no dedicated deadlock
  code), `ObjectDoesNotExist` (0x80040217, e.g. a missing import batch or lookup target), service-protection codes, and the
  duplicate-key codes. So a missing `sprk_importbatch` row cannot poison the ledger. It is recorded with `CancellationToken.None`: Dataverse already confirmed it, so a sibling failure or
  caller cancel must not lose the record (else NFR-05 breaks on the re-run). The entry carries the chunk's unwritten
  rows (source id, status, code, column, error code — no values, no fault text) and a re-run reports them again by name.
- **K4 / F2-1 (a re-send of a create; duplicate key = outcome unknown).** A transactional bulk fault carrying a duplicate-key
  code (0x80040237, 0x80060892, 0x80073002) is mapped `OutcomeUnknown`, never "rolled back"
  (`DataverseServiceClientImpl.MapBulkMessageFailure`): an earlier attempt may have written the row before its reply was
  lost. The writer resolves every unknown create by a keyed read: a stored row carrying this batch's `sprk_importbatch` and
  source key is reported **Created** (with its id); another batch's row is `row_owned_by_other_batch`; absent rows are
  resent once; a failed read leaves them Failed `OutcomeUnknown` (unrecorded). The same applies to row-level duplicate
  faults in the row-by-row fallback. A rerun after a kill needs no special mode: the mandatory keyed read turns a
  landed-but-unrecorded row into an `Update` of this batch's row. The job's client still sets `Dataverse:MaxRetryCount=0`.
- **Throttle exhaustion** (`MaxThrottleRetries`, default 10): rows Failed(`Throttled`), chunk left unrecorded, resent next run.

## Deviations

- **New package reference** (`Microsoft.Extensions.Options` 8.0.2 in `Spaarke.Dataverse`): the POML says "No new
  package", but `ValidateOnStart()` (ADR-010 constraint) lives only in Options ≥ 8. 8.0.2 matches the pin in
  `Spaarke.Core.Tests` (a 10.x reference caused NU1605 there). The shared framework supplies the assembly for every
  host, so there is no publish delta. CVE scan clean.
- `BulkRecordWriterModule.cs` and the ArchTest row (above).
- `MaxRetryCount` switch on `DataverseServiceClientImpl` (review finding; same shape as the affinity cookie, BFF unchanged
  when the key is absent).

## Registry seam for task 015 (contract rev. 4.1)

1. **`Operation`** is per row: `InvariantRow(Entity Row, InvariantOperation Operation)`, `Create` or `Update(storedRow)`;
   the stored row is the keyed read's (all columns). The Update row is the update target (no owner); 015 checks the merged
   row (§2.7). The seam changed shape: `bool IsRegistered` became `RecordTableAdmission GetTableAdmission(table)`;
   `InvariantWriteContext.Operation` is removed.
2. **Chunk-level async.** `EvaluateAsync(table, rows, context)` takes a whole chunk so 015 can load its
   `IReferenceSnapshot` facts in sets, once per chunk; the checks stay pure.
3. **Derivations** come back on the decision (`DerivedValues`) and the writer applies them fill-only; a derived value for a
   supplied (`RowSupply.IsSupplied`) or writer-owned column rejects the row (`invariant-derivation-conflict`) rather than
   overwrite. A derived value for `ownerid` is a conflict too: 015 binds the owner on the row before the writer's seam; it
   is never derived after it.
4. `InvariantWriteContext` carries identity profile, batch, approver, mapping version, correlation id; 015 may widen it to
   the §2.1 principal union.

## Known limits

- **K1** — a row-level throttle inside ExecuteMultiple comes back as a per-row fault that is not `RowFaulted`; the row is
  Failed with that code, the chunk is NOT recorded and is resent next run.
- Several `WriteAsync` calls in parallel (different tables) each respect the hint but together can exceed it. Task 037
  should run tables serially or share one gate.
- The duplicate comparer approximates the server collation; an environment with a non-default collation may treat
  two keys differently (the alternate key then rejects the second write as a row fault, which is reported).
- Rejected rows replayed from the ledger carry code and column but not the registry's reason text (not stored: may
  quote values).
- **K6 for task 037 (load stage) and task 063 (rollback).** (a) Rollback must delete the rows the writer reported
  **Created** for the batch (by id, from the result/ledger), never "every row whose `sprk_importbatch` is this batch".
  (b) Two executions of one stage (same batch, same table) must be serialised: the ledger is create-only per chunk, but two
  runs in flight can both keyed-read "absent" and both send the create; the second then hits the alternate key and is
  resolved as Created by the reconcile read, which is correct only because the key exists. Serialise; do not rely on it.
- **Census visibility (for field-mapping-r1).** With the scanner fix, `new Entity(run.Request.Table)` is a COMPUTED table:
  the writer is now invisible to the Task 061 registry scan and the Task 146 child census (it was visible only through an
  unrelated `const Table`). It is pinned instead by `OwnerSeam("BulkRecordWriter.cs", "BuildCreateTarget",
  RefusesAndBindsTheOwner)`, the computed-table rule (`EveryComputedTableCreateIsInANamedFile`: a computed-table create
  must be in a Seam or UnscannedWriter file) and `BulkRecordWriterSendGuardTests`. No STOP condition: the fix makes the
  writer invisible, not visible.
- **Computed-table ratchet.** The new rule found one pre-existing blind spot outside this task:
  `InvoiceLifecycleService.BuildInvoiceCreateRequest` (`new Entity(invoice.LogicalName, invoice.Id)`, an sprk_invoice
  create the scanner used to read as the column const `LogicalName`). Its one caller is `InvoiceSubmissionPersister`
  (an UnscannedWriter). It is the only `ComputedTableBaseline` entry (ratchet: a stale entry fails). Follow-up for the
  ebilling owner. Web API POSTs to a computed URL stay out of scope (probes, `$ref` associations); a partial-class part
  (`RecordCreationService.Mapping.cs`) is named through its main file.

## Tests

- Rev. 4: `BulkRecordWriterTests` 96 cases pass; Domain.Dataverse 2,454 pass, 0 fail. ArchTests 3,100 pass, 0 fail (were 2 failed: Task 146 and Task 061, fixed by the Seam entry and the scanner fix, no waiver). `dotnet build src/server/api/Sprk.Bff.Api`: 0 warnings, 0 errors.
- Rev. 4 seeding proofs (each mutation built and run, then restored): source-system alphabet check off: 5 fail;
  `IfRowVersionMatches` to `Default`: 9 fail (incl. the uac-r2 concurrent-edit seed); null filter off in BOTH the planner
  and `CopyPayload`: the nulls test fails (either filter alone still holds); default `SourceAsOf` allowed: 1 fail;
  transient row codes recorded: 4 fail; duplicate-key mapping off: 3 fail; reconcile never accepts this batch's row: 3 fail
  (incl. the F2 "applied, reply lost, duplicate key, reported Created" test); import-batch check off: 1 fail; other-batch
  check off: 1 fail; owner check accepts any reference: 1 fail.
- Earlier seeding proof (step 3): with the reserved-character check removed, 12 tests failed; restored.
- Mutations, each caught by at least one test, then restored: gate cap ignored; unconfirmed chunks recorded; DOP refresh
  skipped; recording with the run token; resume from ledger entries only (no start marker); no unwritten-row replay;
  follow-up requests not gated.
- Test scope (ADR-038): KEEP path `tests/unit/domain/**` — pure writer logic over a hand-written fake
  `IGenericEntityService`; no `ServiceClient` mock; time via `FakeTimeProvider`/`PacedClock`, no sleeps.

## Follow-ups (not done here)

- Task 037: build the job's own `DataverseServiceClientImpl` with `Dataverse:EnableAffinityCookie=false` and
  `Dataverse:MaxRetryCount=0`; implement `IBulkWriteLedger` over `IStagingStore` (entries AND the start marker,
  both create-only); call `AddBulkRecordWriter` in the job host; serialise tables or share one DOP gate; serialise stage
  executions (K6b).
- Task 015: implement `GetTableAdmission` from `RecordTableRules`, bind `ownerid` on Create rows (until then every Create is
  `owner_unbound`), and run the Update checks on the merged row (§2.7).
- Task 063: roll back by the rows reported Created (K6a).
- ebilling-r1 removes the `InvoiceLifecycleService.cs` baseline entry in one PR after ours merges: const table name, ownerid refusal, `OwnerSeam` entry (agreed 2026-12-08, coordination-log).
- Rules engine (docket build): its `sprk_source` value (Engine = 5?) is not in task 012's choice; the writer stamps
  Migration only.
- `RateCardImportService` onto this writer (POML `<extension>`).

## Placement Justification

`Spaarke.Dataverse`: shared by the onboarding job (ADR-052: the job cannot call the BFF write-path owners), the BFF (via
the registry, task 015) and the rules engine's docket build (D-DK-22). Nothing is registered in the BFF.

## Publish-size delta

MEASURED 2026-12-08 (main session, command in `task-013-bulk-message-primitives.md` §Publish-size delta): fresh `origin/master`
(8ac3a23122) 44,157,701 bytes, 186 files; branch working tree 44,215,041 bytes, 186 files: **+57,340 bytes (+0.06 MB)**, no new
assembly (Options comes from the shared framework). Far below the +5 MB per-task line and the 55 MB review line.

Full BFF unit run on the Wave 2 tree: 60,786 pass, 10 fail. Two are `DataverseEntitySchemaTests` (no `ModifiedByPersonId` entry),
which fail on master too and are claimed by the quality-alert task (#2060). The other eight pass alone (233/0): load flakes.

## uac-r2 review round 1 (2026-12-08)

Reviewed at dbca49b552. Every finding fixed in scope; line numbers below are the working tree after the fix.

| # | Finding | Fix (file:line) |
|---|---|---|
| 1 | `owningbusinessunit` / `owningteam` / `owninguser` / `sprk_securitybu` passed through (only `ownerid` filtered) | `BulkRecordWriter.cs:80` `OwnershipColumns` (case-insensitive); `:287` caller columns rejected at planning, even with a null value; `:799` registry-derived values rejected; `:329` `OwnershipColumnOf`. New code `BulkWriteResult.cs:164` `onboarding.ownership_column_refused`. Contract §2.7 and §2.8, `docs/data-model/onboarding-landing-contract.md` ("Ownership columns are never written"). `ownerid` unchanged (bound on Create, never sent on Update). |
| 2 | The registry could re-own a row by mutating the shared `EntityReference` | `BulkRecordWriter.cs:613` owner captured at classification; `:1248` `CapturedOwner` (immutable `(Table, Id)`); `:1241` `PreparedRow.Owner`; `:672` `RequireOwner` returns a NEW reference; `:653` the seam binds it on every build, so the registry gets its own copy. **Chosen behaviour: the send keeps the captured owner** (the registry has no owner channel; a derived `ownerid` is refused, so an in-place mutation is not a decision and is not read; rejecting would need the writer to diff every object it hands out). Test `BulkRecordWriterTests.cs:158`. |
| 3a | Send pattern covered only the bulk names | `BulkRecordWriterSendGuardTests.cs:211` every `_entities.*` call but `Retrieve*` / `Get*`, plus every write message name on any receiver (alias); seeds `:99`-`:114` |
| 3b | Member regex needed an access modifier | `BulkRecordWriterSendGuardTests.cs:199` modifiers optional, constructors included; seeds `:116`-`:127` |
| 3c | Only a one-argument `new Entity(` was checked, only in `BuildCreateTarget` | `BulkRecordWriterSendGuardTests.cs:231`, `:235`, `:239`, `:242`: any `new Entity(…)` / `new Entity { … }`, a target-typed variable, a target-typed return from a member returning `Entity`; allowed only in `BuildCreateTarget` / `BuildUpdateTarget`; seeds `:129`-`:151` |
| 3d | Real file could hold no sends unnoticed | `BulkRecordWriterSendGuardTests.cs:50` asserts at least 3 sends |
| 3+ | Compiler rule (preferred) | `BulkRecordWriter.cs:1276` private constructor, `:1285` `AfterRegistryAsync` (runs the registry, applies decisions, then constructs); `:762` the one caller. Scan kept; `RegistryCall` accepts the factory's `registry` parameter (`SendGuardTests.cs:228`). |
| 4 | Removing the team/systemuser check left everything green | `BulkRecordWriterTests.cs:135` contact- and account-owned rows with real ids, each `onboarding.owner_unbound` |
| 5 | Census patterns checked only that text was present | `RecordOwnerAssignmentCensusTests.cs:2931` `RefusesAndBindsTheOwner` SDK shape pinned whole (refusal block, construction, straight-line code, the bind as the target's last owner assignment, nothing touching target/owner after it, `return target;`); `:2944` `StraightLineBreaker`; `:2950` `RefusesAnUnboundOwner` pinned whole. Seeds `:2974`, `:3001`. The `ExternalDataService.cs` alternative is unchanged; all four of its seams stay green. |
| 6 | Census header KNOWN LIMITS | `RecordOwnerAssignmentCensusTests.cs:129` (i) bare-identifier fallback to another file's const; (ii) a qualified table that stops resolving in an already-named file drops out silently, from the task 061 scan too |
| — | Coordinator request | `RecordOwnerAssignmentCensusTests.cs:4134` `InvoiceLifecycleService.cs` baseline reason: "Tracked by #3934 …" (nothing else in the entry changed) |

### Seed proofs (mutate, see it fail, restore)

- **Writer, before the fix:** the HEAD `BulkRecordWriter.cs` swapped back in: 34 of the new writer tests fail (16 caller ownership-column cases, 1 null-valued, 16 registry-derived, 1 registry mutation); restored: 190/190 pass.
- **Item 4:** `captured is { Table: "team" or "systemuser" } bound` → `captured is { } bound`: the 2 non-principal tests fail (contact, account); restored: pass.
- **Compiler rule:** `var stray = new RegistryClearedChunk(chunk);` in `EvaluateChunkAsync`: build error CS0122; restored.
- **Send guard**, each mutation of the guard itself makes `SendGuardControls` fail, then restored: (a) the old Send pattern; (b) the old access-modifier-only Member regex; (c) the old one-argument `new Entity(` pattern, `TargetTypedEntityVariable` disabled, `ReturnsEntity` disabled, `BuildUpdateTarget` removed from the allowed builders (this one also fails the real-file test: the must-not-fire control); (d) a Send pattern that no longer finds the client (`_client`): the real-file test fails on the count.
- **Census** (see the next list).

Census proofs, each restored after:

- `RefusesAndBindsTheOwner` given back its old presence-only alternative (alongside the pinned one): the new seeds (owner reassigned between check and bind, bind on another entity, dead branch, bind not last) fail `OwnerSeamGuards_MatchTheSdkShapeOnly`.
- `if` dropped from `StraightLineBreaker`: the unbraced dead-branch seed fails the same test. (Dropping only the brace exclusion is still caught by the `if` keyword: the braced dead-branch seed is guarded twice.)
- `RefusesAnUnboundOwner` accepting `||` as well as `&&`: the `||` seed fails.
- Real file: `owner = new EntityReference("team", Guid.NewGuid());` inserted before the bind in `BuildCreateTarget`: `EverySeamRefusesAnOwnerlessCreate` fails ("no owner refusal").

### Verification (2026-12-08, working tree)

- Writer tests (`~Dataverse.Bulk`): 190 pass, 0 fail (156 before this round + 34 new rows of tests).
- Domain.Dataverse (`~Tests.Domain.Dataverse`): 2,746 pass, 0 fail.
- `tests/Spaarke.ArchTests` full: 3,101 pass, 1 fail. The failure is `EveryChildCreateSiteIsCensused`: "UNLISTED create of sprk_processingjob in ImportBatchStageRuns.cs", a file in the untracked `src/server/shared/Spaarke.Dataverse/Onboarding/` folder that task 036 is writing at the same time. Not this change; reported to the main session.
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.

Noticed, not fixed (out of scope): other caller lookups (`EntityReference` values other than the owner) are still the same objects in the registry's target and in the sent target, so a registry that mutates one in place changes what is sent. Ownership columns are now refused, so this cannot move a row's owner or business unit; it could change a parent lookup. Candidate for task 015 (copy every `EntityReference` per build).

## uac-r2 round 2 (2026-12-08)

uac-r2's scoped re-check of 0af416cda0 confirmed every round 1 fix. Two should-fixes remained; both are fixed.

| # | Finding | Fix (file:line) |
|---|---|---|
| A | `CopyPayload` copied mutable SDK values by reference, so a registry that changed a parent lookup or a choice in place changed what was sent | `BulkRecordWriter.cs:708` every payload value goes through `CopyValue` on EVERY build (Create and Update); `:730` `CopyValue` deep-copies `EntityReference` (with its alternate-key values, `:742`), `OptionSetValue`, `OptionSetValueCollection`, `Money` and `byte[]`, and passes the immutable types through. Any other type is refused before a build: caller values already by `Canonical` at planning; registry-derived values now too, `:842` (`row-value-unsupported`), so the throwing last arm of `CopyValue` cannot be reached. (`EntityCollection` is one such type, so it never reaches a target.) Tests `BulkRecordWriterTests.cs:192` (lookup Id and LogicalName, OptionSetValue, Money and OptionSetValueCollection changed in place, Create and Update; the send keeps the originals and shares no object with the registry or the caller), `:237` (unsupported derived type). |
| B | Upsert was not forbidden outright, and a `CreateRequest` could carry any Target | `BulkRecordWriterSendGuardTests.cs:260` no `Upsert*Async(` call and no `UpsertRequest` anywhere in the writer; `:263`, `:267` every `new CreateRequest` initializer starts `Target = CreateTargetOf(`; `:271` no `.Target =` after construction and no target-typed `CreateRequest`. Seeds `:153`-`:168`: an `UpsertAsync` call, an `UpsertMultipleAsync` call, a `new UpsertRequest` in an ExecuteMultiple, a CreateRequest whose Target is `r`, a CreateRequest with no initializer, and a `request.Target =` assignment. All of these sit in a member that holds a token, so only the new rules can fire. |

### Seed proofs (mutate, see it fail, restore)

- A: `CopyValue(value)` → `value` (a shallow copy): both cases of the in-place test fail (Create, Update). Restored: 193/193 pass.
- A: the derived-type check disabled: the unsupported-type test fails.
- B: `Upsert` narrowed to `UpsertAsync(`: the UpsertMultipleAsync seed fails. Without `UpsertRequest`: that seed fails. Disabled: the UpsertAsync seed fails.
- B: `CreateRequestFromTheSeam` accepting anything: the CreateRequest seeds fail. `TargetSetLater` disabled: the `.Target =` seed fails.

### Verification (round 2)

- Writer tests (`~Dataverse.Bulk`): 193 pass, 0 fail.
- Domain.Dataverse: 2,747 pass, 0 fail (run after other agents' in-progress BFF edits compiled again).
- Send guard plus census classes: 85 pass, 3 fail. None of the failures is in 014 files: `EveryChildCreateSiteIsCensused` (task 036b's uncommitted `ImportBatchStageRuns.cs`) and the two Secure Record Owner role-set tests (another session's in-progress role and ownership edits). The send guard and the owner-seam tests pass (4/4).
