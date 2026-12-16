# Invariant registry contract (task 010; T1, D-ON-14)

> **Status:** **AGREED 2026-12-10 (owner approved Q-O1–Q-O5 and Q-F3 as recommended; §9). Rev. 4.1 (2026-12-08): merged-row judging on Update, two builders, rowversion check. Rev. 4 (2026-12-08):** §2.1 operation resolution, §2.7 writes onto existing rows, §2.8 census route and send guard (uac-r2 ruling and field-mapping-r1, 2026-12-08, `coordination-log.md`). Rev. 3 (2026-12-07).
> - The projects agree in principle: field-mapping-r1, rules-engine-r1 (conditions applied), and uac-r2 for rows 5, 6 and 12.
> - **Owner approved 2026-12-10** ("all recommended"): Q-O1 amendment approved; Q-O2 reject unfiled; Q-O3 secure rows later via the BFF single path; Q-O4 D-240 until release confirmed; Q-O5 `sprk_externalidentifier` dropped from R1 (8 → 7 tables); Q-F3 keep legacy numbers, with the row 10 check. See §9.
> **Evidence base:** `origin/master` at 84a331bb24, which includes field-mapping's 8489a2081b. Line numbers cite that commit. They drift, so re-check them before task 015 implements this contract.
> **Implements:** spec FR-15 and the ADR Tensions row 1 (Path B). Task 015 implements this contract literally. The parity tests are task 015; the `MigrationGuard` ArchTest is task 016.

## 0. Two things called "registry"

- **The invariant registry (doc).** `DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §5 has one row per invariant (I-1 …). It is documentation, not code.
- **The create rules registry (code).** `RecordTableRules.All` (`RecordTableRules.cs:184`) holds per-table *declarations* (protected columns, autonumber, for-person, server defaults, pre-write rules). It declares; `RecordCreationService` enforces.
- **The code invariant registry** (this contract, new in task 015). It holds per-table *executable* checks and derivations that both the BFF single path and the bulk entry run. Each entry names the doc row (I-n) it implements. It does not replace `RecordTableRules`: entries read their per-table data from it.

## 1. Where the code lives (ADR-052)

`Sprk.Onboarding.Job` must not reference `Sprk.Bff.Api`, so the executable cores move into `src/server/shared`. The registry types and the bulk entry go in `Spaarke.Dataverse`; the pure cores go wherever their owners agree. **The BFF owner calls the moved core itself.** Each invariant keeps one implementation (WP-1). The BFF class stays the owner and becomes the core's first caller; the bulk entry is its second.

A core may be moved or wrapped only with the agreement of the project that owns it:
- **field-mapping-server-write-path-r1:** `CreateTimeFieldMapping`, the mapping-source gate, `RecordTableRules`, Repair.
- **unified-access-control-r2:** `RecordOwnershipResolver`, the `SecureChild*` and `SecureRoot*` family, `CallerWriteAuthorization`, `AssignedAccessMaterializer`, `InheritedAccessPermission`.
- **ebilling-r1:** `InvoiceFamilyCoreRecordGuard`.

## 2. Shapes

### 2.1 Row and context

```
RowValues        — table logical name; column → value (scalars, option sets, booleans, lookups as (table, id) binds);
                   "supplied" per FR-02 (field-mapping constraint 1): scalars absent/null/whitespace = not supplied;
                   lookups with no bind = not supplied; booleans and option sets absent = not supplied.
WriteContext     — Principal: Person(systemUserId, objectId) | SystemPrincipal | Migration(identityObjectId, batchId,
                   batchApproverSystemUserId, mappingVersion)            ← D-ON-08
                              | EngineRun(identityObjectId, runKind {DocketBuild | Recalculation | ReleaseApply}, runId,
                                releaseId, contentHash, approverSystemUserId, onboardingBatchId?, cutoverDate?)
                                ← rules-engine-r1 2026-12-07 (D-DK-22, FR-24/FR-25); onboardingBatchId and cutoverDate are
                                  set for DocketBuild only; the approver is the person who applied the change set. A user's
                                  bulk quick close stays a Person principal.
                   Operation: Create | Update(storedRow)      ← never "Upsert" (rev. 4)
                   CorrelationId
IReferenceSnapshot — read-only facts loaded BEFORE the run, never during a check:
                   business unit → default Owner team; the Secure Record BU's named team; for each parent id the row
                   names: its table, owning BU, secure flag, Access Permission, core-ancestor stamp; column metadata
                   (field-secured, type); the mapping profiles at the batch's mapping version.
```

**Operation is resolved before any derivation or check (rev. 4).** `UpsertMultiple` is a transport only: the server would decide create-or-update itself, and on an existing row a payload `ownerid` would become an owner change and a changed lookup a reparent. So the bulk entry does a **mandatory keyed read per chunk** (the chunk's alternate keys) before derivations run, and classifies every row: key absent → `Create`; key found → `Update(storedRow)`. A row whose stored state cannot be read is rejected `onboarding.operation_undecided` (fail closed). Derivations and checks only ever see the two-case `Operation`. Under `Update`, FR-02 "not supplied" is judged against the stored row: a derivation fills a column only when neither the payload nor the stored row has a value (the Repair pass's fill-only rule); a payload value wins over a derived value. **That never lets a payload do on an existing row what it may not do on a new one:** every create-time check runs on `Update` too, judged on the **merged row** (stored + payload). In particular rows 1 (server-owned columns), 7 (Access Permission floor, core-ancestor stamp) and 9 (search index) apply to `Update` unchanged (uac-r2, 2026-12-08). **Row 1 (rev. 4.2, task 015 slice 4a, 2026-12-16):** row 1 judges the columns the **source supplied**, on `Create` and `Update` alike, not every column of the merged row (a stored row always holds server-owned values such as `ownerid` and `createdon`, so a merged-row reading would refuse every Update). (a) On `Update`, `InvariantRow.Row` is the payload only, and the writer drops nothing, `ownerid` included, before the registry runs: a payload naming `ownerid` or any other server-owned column is refused `record_creation.blocked_column`. (b) On `Create`, the seam declares the source's columns (`InvariantRow.SuppliedColumns`) **before** it binds the owner, and row 1 judges exactly those. The exclusion of the seam's own `ownerid` bind is decided by where the column came from, never by its name: a source that names `ownerid` is refused. A writer that does not declare `SuppliedColumns` has its bind judged too, and the row is refused (fail closed). (c) Values a derivation proposes are not judged by row 1 (§2.3).

### 2.2 Check (accepts or rejects; does not change the row)

```
CheckResult Check(RowValues row, WriteContext ctx, IReferenceSnapshot refs)
CheckResult  = Accept | Reject(code: stable string "invariant.<I-n>.<reason>", column: string?, reason: string)
```
- **Pure:** no I/O except reads of `refs`, no clock, no randomness. The same inputs always give the same result.
- A check that cannot decide from `refs` (a missing parent fact, unknown metadata) returns `Reject(…undecided)`. It never accepts (WP-6, ADR-019 fail closed).

### 2.3 Derivation (fill-only values)

```
DerivationResult Derive(RowValues row, WriteContext ctx, IReferenceSnapshot refs)
DerivationResult = Proposed(column → value)[] | Reject(code, column, reason)
```
- The bulk entry applies a proposed value **only to a column that is not supplied** (FR-02, field-mapping constraint 1). A supplied value always wins, and the derivation is never asked to overwrite it.
- Derivations run **before** checks, **in the same order as `RecordCreationService`'s pipeline** (steps 3 → 7 → 9 → 10 today). That order is pinned by a guard test that reads it from the service, not by a second hand-written list (field-mapping-r1). Checks then run over the derived row, so a check sees exactly what will be sent, **with one named exception: row 1** judges only the columns the source supplied (§2.1 (b)). Derivations are therefore bound to the BFF's mapping-target filters (`MappingProtectedColumns`, `IsCopyInvariantColumn`, `RecordColumnSets.EventWriterOnlyColumns` and the tables' server-owned sets): each slice that registers a derivation proves, with a must-fire test, that it never proposes such a column (uac-r2 and rules-engine-r1, 2026-12-16).
- Purity follows the same rule as checks (§2.2).

### 2.4 Registration

- Entries are keyed by table logical name; each entry is `(docRow "I-n", kind Check|Derivation, order, implementation)`.
- A table with no entry is **refused** by the bulk entry (`onboarding.table_unregistered`). It is never loaded unchecked. `sprk_organization` stays unregistered until its `RecordTableRules` entry exists (Q-F5); the registry admits only tables with one.
- The registry refuses a row whose entity is not the table it is evaluated under (`invariant.registry.table_mismatch`), and a row that carries related entities (deep insert) or key attributes (`invariant.registry.related_entities_refused`, `invariant.registry.key_attributes_refused`): none of those would pass through the checks (uac-r2, 2026-12-16).
- The single path (`RecordCreationService`) and the bulk entry both read the same registration. Task 015 adds a guard test that fails when an entry exists on only one path.

### 2.5 Parity obligation (FR-15)

For each registered table there is a synthetic corpus: valid rows, rows with each rejection, and rows with each derivation's "supplied" and "not supplied" case. Each corpus runs through:
- (a) the BFF single path, with its I/O faked from the same `refs`;
- (b) the bulk entry.

Both paths must produce the same accept/reject decision, the same rejection code and column, and the same derived values. A new entry is not complete until it has a corpus.

### 2.6 What the bulk entry does with the results

The entry validates every row of a batch before it sends any:
- A row with any `Reject` is not sent. It goes to the validation report with its code and column.
- Accepted rows go out through `CreateMultiple`/`UpsertMultiple` with the landing columns, `sprk_importbatch` and `sprk_source` set by the writer.
- The entry has no bypass parameter. It cannot skip a check, skip a derivation, or run a subset.

### 2.7 Writes onto existing rows (`Update(storedRow)`, rev. 4, uac-r2 2026-12-08)

A load is not an edit path. On `Update`:
- **Owner (row 5).** The writer **drops `ownerid`** from the row before sending, **after** the registry has run (rev. 4.2): the registry sees the payload as given, so a payload naming `ownerid` is refused by row 1, and the drop is a second barrier. A load never re-owns an existing record; otherwise a resumed batch could take back a record moved since, including into or out of the Secure Record BU (the migration identity holds Assign, so Dataverse would allow it). Owner moves stay with the Repair pass's forward-only rules.
- **Ownership columns (uac-r2 review round 1, 2026-12-08).** A row whose caller columns, or whose registry-derived values, name `owningbusinessunit`, `owningteam`, `owninguser` or `sprk_securitybu` (compared case-insensitively) is **rejected `onboarding.ownership_column_refused`**, never silently stripped and never sent, on `Update` as on `Create` (§2.8). Dataverse derives the first three from `ownerid`; `sprk_securitybu` is the Repair pass's alone. `ownerid` keeps its own rule (dropped on `Update`, bound by the seam on `Create`).
- **Secure (row 6).** Judged on the **merged row**: if the stored row OR the payload makes the record effectively secure (its own flag or its filing chain; unknown counts as secure), the row is rejected `invariant.I-2.secure_single_path`, as on create. A payload that sets the secure flag on a non-secure row would make it secure without the owner move (uac-r2, 2026-12-08). A changed filing-parent lookup is a **reparent**, rejected in R1 as `invariant.I-2.reparent_single_path`: the single path re-derives owner and AssociationStatusSet on reparent (#3907), and the bulk path must not skip that.
- **Assigned To (row 12).** A change to any Assigned * column is rejected in R1 (`invariant.I-12.assigned_change_single_path`): the create-grant job never revokes a removed subject. An unchanged value needs no job. Created roots still enqueue `AssignedAccessCreateGrant` as in row 12.
- **Race window.** A row another writer creates between the keyed read and the send would be updated without these checks. The **batch lease plus landing-key ownership** (a batch writes only its own source keys) closes it. The lease is what makes read-then-send safe, and a load without a held lease must not send.
- **Other writers (field-mapping-r1, 2026-12-08).** The lease keeps out other bulk loads only. A user editing the row in the app, or the Repair pass (`RecordRepairPassJob`, every 5 minutes, fill-only), can still change it between the keyed read and the send. A mapped value would then overwrite a user's edit. So **every `Update` row is sent with an optimistic-concurrency check on the rowversion read in the keyed read** (`ConcurrencyBehavior.IfRowVersionMatches`). A version conflict is never retried blindly: the row is rejected `onboarding.concurrent_edit`, reported, and picked up by the next run with a fresh read. If the bulk message cannot carry the check per row (task 014 verifies), Update rows go through `ExecuteMultiple` of `UpdateRequest`s that carry it. Create rows need no check (an existing key makes the create fail; it never overwrites).

### 2.8 Census route and send guard (task 014, rev. 4)

- **Owner census (uac-r2 Task 146): existing `Seam` disposition.** `new OwnerSeam("BulkRecordWriter.cs", "BuildCreateTarget", RefusesAndBindsTheOwner)`. **Two separate builders** (uac-r2, 2026-12-08): the **Create** target is built only in the seam method, which refuses every row with no `ownerid` bind (stable code, reported) and binds the owner it was handed, never stripping or replacing it; the **Update** target is built in a different method that **never sets `ownerid`** at all (§2.7). The seam method never binds-then-drops, so `RefusesAndBindsTheOwner` proves something. Methods (task 014): Create = `BulkRecordWriter.BuildCreateTarget` (the seam), Update = `BulkRecordWriter.BuildUpdateTarget` (never sets `ownerid`). Send guard: `tests/Spaarke.ArchTests/BulkRecordWriterSendGuardTests.cs`. Task 015 adds the row-5 check: the row's `ownerid` must equal the batch owner route's answer for that source key, taken from the reference snapshot; a missing answer or a refusal rejects the row. The BFF batch owner route file gets an `UnscannedWriters` entry, so `EveryUnscannedWriterRoutesThroughTheResolver` asserts it calls `ResolveOwnerAsync`. **Until task 015 lands, the seam refuses every row** (no owner exists to pass), so the writer is fail-closed with nothing waived.
- **Ownership columns and the captured owner (uac-r2 review round 1, 2026-12-08).** The `Create` seam refuses the same ownership columns as §2.7 (`onboarding.ownership_column_refused`, caller or registry-derived, case-insensitive). The owner is captured at classification as an immutable (table, id) value; every build of the `Create` target binds a NEW `EntityReference` from it, and the registry gets its own copy, so a registry that mutates the reference it was handed changes nothing that is sent (the send keeps the captured owner). The census pins `BuildCreateTarget` and `RequireOwner` whole (`RefusesAndBindsTheOwner`, `RefusesAnUnboundOwner`), and the send guard now covers every `_entities` write call, members without an access modifier and every `Entity` construction; `RegistryClearedChunk` has a private constructor and one factory that runs the registry first (a compiler rule).
- **Create census (field-mapping-r1 Task 061).** It sees only literal or `const` table names, so it proves nothing about the writer's computed-table creates, and the Seam entry proves only the owner. **Fill-only mapping and the core-ancestor stamp therefore depend on our guard** (task 014 for (1), task 015 for (2)), with must-fire and must-not-fire controls:
  1. every `CreateMultiple`/`UpsertMultiple` in `BulkRecordWriter.cs` is reached only after the registry has run on that chunk;
  2. the registry's mapping and stamp steps call the same code `RecordCreationService` calls (`CreateTimeFieldMapping.ApplyFillOnly` and the stamp), with no copy.
- **Scanner fix (uac-r2's file, edited by us, reviewed by uac-r2).** A member-access argument such as `request.Table` must not resolve to an unrelated `const Table`; only a bare identifier or a `Type.Const` the scanner can find counts. Any other non-literal table name is the "computed table" known limit, and a file that has one must be listed in Seams or UnscannedWriters. Seeds: must-fire (a computed-table create in an unlisted file fails), must-not-fire (`request.Table` next to an unrelated `const Table` is not counted as that table). If this makes the writer visible to the Task 061 scan, tell field-mapping-r1 before merging.
- **Tables.** The writer accepts only tables in `RecordTableRules.All` and refuses every `GenericCreateRefused` table (Signal, Decision Record and the other writer-only tables). No second table list. **Consequence:** `sprk_organization` (row 17, not in `All`) is refused until task 015 adds its `RecordTableRules` entry (Q-F5, field-mapping-r1 YES), which also enrols it in the census and `noClientRegistryCreate.test.ts`.

## 3. Request context for migrated rows (field-mapping constraint 3: "decide what stands in for the caller probes")

The bulk job has no person as caller. **Proposed stand-in: the Repair system principal, narrowed.** The same stand-in applies to the `EngineRun` principal: engine Task rows have one filing parent, so the refusal of non-filing sources costs the engine nothing (rules-engine-r1). The engine identity also goes into the repair pass's product-principal set, for the same reason (build volume). `RecordCreationService.Repair.cs:34-36` already runs as the system principal, with "no caller, no WhoAmI, no impersonation and no caller check". The migration principal behaves the same, with these narrowings:

| Caller probe on the single path | Stand-in on the bulk path |
|---|---|
| C1 caller Read on the mapping source; `MappingSourceCallerMask`; `FieldSecuredSourceRule` | Filing-parent sources only: the source is the row's own filing parent, decided by table and id. A filing-parent copy follows the C1–C7 rule with **no** caller view, as on Repair. |
| | A non-filing-parent mapping source is **refused** on the bulk path (`invariant.I-3.non_filing_source`). This is fail-closed: there is no caller view to mask with. |
| C3 `AccessModelSourceColumns` | Never copied (there is no caller view to stay inside). |
| `IsCopyInvariantColumn` (`RecordCreationService.Mapping.cs:554`) | Never filled. Unchanged. |
| Typed-writer-only columns (#3326), `MappingProtectedColumns`, `EmailDocumentMappingTargets` (field-mapping task 080, `Services/Dataverse/FieldMapping/`: an email document's record links) | Never a mapping target. Unchanged. |
| Step 5 `CallerWriteAuthorization` (Write / Append / AppendTo as the caller) | None. The migration identity's role (task 021) is the authorization, and the batch approver's sign-off (FR-03) is the human decision. **Every row records the approver** through `sprk_importbatch`. uac-r2 conditions (2026-12-07), binding on task 021:<br>1. The role's exact privileges are stated per table, including Assign (needed to create a row owned by a team).<br>2. **No Share** privilege.<br>3. **No Delete**.<br>4. Not a member of the Secure Record BU or its teams (NFR-05).<br>5. Never a BFF caller, and never in `MembershipOptions.AccessConferringRoles`. |
| Step 2: the caller's payload may not name server-owned columns | Kept as a **check**: a mapped source row naming any `CommonServerOwnedColumns` (`RecordTableRules.cs:57`), `TableServerOwnedColumns` (`:82`, `:363`) or `InheritedAccessPermission.AccessColumns` column is rejected. On `Create` the seam binds the owner before the registry runs and declares the source's columns before the bind, so row 1 judges the source's columns, not the bind (§2.1 (b)). |

**Repair exclusion (field-mapping constraint 7).** The migration identity goes into the repair pass's product-principal set, `RecordRepair:Pass:ProductPrincipalIds` (`RecordRepairPassJob.cs:23-27`). This is proposed because:
1. The pass is designed for "low volume (rows created outside the product)" (`:65`); a 1.4M-row batch would swamp it.
2. The check-only reconcile in verify (§6) proves, before release, that Repair would have found nothing on every migrated row.

Conditions (field-mapping-r1, 2026-12-07):
- **(a)** The §6 reconcile is the replacement guarantee, so it stays **FULL** by default. Sampling needs the owner's explicit OK, because an excluded row is never repaired afterwards.
- **(b)** The `ProductPrincipalIds` summary ("Retired product identities … whose rows the pass never writes") and its config doc are updated to say the set also holds **active bulk writers** (migration, engine), so nobody "cleans up" the entry.
- **(c) Accepted consequence:** the pass keys on the creator, so a row the migration or engine identity creates and a person later edits is **never** repaired by the pass.

## 4. Owner classification for the 8 R1 tables

Tables: `sprk_organization`, `contact`, `sprk_matter`, `sprk_project`, `sprk_event`, `sprk_communication`, `sprk_document`, `sprk_externalidentifier`.

**Classes:**
- **B** — BFF-asked: the owner cannot be pure, so a BFF batch route asks the owner unchanged, and the job calls it over HTTP. One implementation; the job holds no copy.
- **E** — extractable: a pure check or derivation over `refs`.
- **R** — reconcile-only: covered by a named job.
- **X** — not on the bulk path: the row is rejected and must go through the BFF.
- **N/A** — the invariant does not apply to this table in R1.

| # | Invariant (doc row) | Owner, evidence | Tables | Class | Bulk-path behaviour |
|---|---|---|---|---|---|
| 1 | Server-owned columns are never caller-named (step 2) | `RecordTableRules.CommonServerOwnedColumns` `RecordTableRules.cs:57`; `RootServerOwnedColumns` `:82` (matter `:215`, project `:244`); document access record `:363`; `RecordCreationService.cs:407` | all 8 | **E** check | Reject a source row naming one |
| 2 | Access columns are server-only: contact identity, invite and standing grant; organization standing grant (doc §5 I-16 row, `InheritedAccessPermission.AccessColumns`) | `InheritedAccessPermission` (uac-r2) | contact, organization, matter, project, document | **E** check | Reject. A migrated row carries no grant, so it fails closed (WP-6). On `contact` this also covers the identity columns task 141 protects: `sprk_externalobjectid`, the identity-plane columns, and the workforce (tid, oid) link field (uac-r2) |
| 3 | I-3 create-time field mapping, fill-only | `CreateTimeFieldMapping` `CreateTimeFieldMapping.cs:36`, `ApplyFillOnly` `:126` (already `internal static`, pure); the copy-invariant check `IsCopyInvariantColumn` `RecordCreationService.Mapping.cs:554` and the source gate at `:601` | matter, project, event, communication, document; **contact excluded** (`ChatPlatformTableIsNotMapped`, `RecordTableRules.cs:488`) | **E** derivation, with §3's stand-in | The engine is pure. The source read becomes a `refs` read of the staged or pre-existing filing parent. Non-filing sources are refused |
| 4 | I-1 core-ancestor stamp | `CoreAncestorResolver` `CoreAncestorResolver.cs:60`; `ApplyStamps` `:889`/`:930`; I/O variant `DeriveForHostAsync` `:1070`; step 6½/10 `RecordCreationService.cs:852`, `:940` | event, communication, document, project (when filed) | **E** derivation, plus an equality check | A direct-core row takes `sprk_regarding{core}` from the pair (field-mapping constraint 5); an intermediate takes it from `refs` (parents load first). Safety net: `CoreAncestorStampReconciliationJob` (L4) |
| 5 | I-6 owner, record-first | `RecordOwnershipResolver.ResolveOwnerAsync` `RecordOwnershipResolver.cs:2491` (reads parents and BU teams); step 7 `RecordCreationService.cs:864` | all 8 (contact: the customer BU default team, doc §5.2 contact row) | **B**: the BFF owner asked unchanged (rev. 1, uac-r2 2026-12-07) | Not extractable: the reads sit inside the decision (secure-if-any over the filing chain; the #2468 unfiled-communication demotion; the contact rule via `ContactIdentityBinder`), and a snapshot would be a second, staler model. **A BFF admin route resolves owners for a batch** by calling the existing `ResolveOwnerAsync` unchanged, with one `RecordOwnerLookupCache` per batch. Input: per-row lineage (child table plus its ownership-parent lookups). Output: an owner or a refusal code per row. A refusal or fault rejects the row. The route also refuses a secure answer (it never returns the Secure Record Owners team). The job calls it over HTTP (ADR-052). Built by onboarding (bff-extensions placement and publish-size); reviewed at uac-r2's gate with two adversarial passes (auth). Parity is proven after load by §6 (Repair step 7 is the owner). **Rev. 4:** census = existing `Seam` (§2.8); on `Update` the writer drops `ownerid` (§2.7) |
| 6 | I-2 / I-13 / I-17 secure-root isolation and inheritance | `SecureRootInheritance` `SecureRootInheritance.cs:441`; step 6 `RecordCreationService.cs:764`; roots `ProvisionProjectEndpoint` + `SecureRecordOwnerTeam` | matter, project (as roots); every child under a secure parent | **X** | A row that is **effectively secure** is rejected (`invariant.I-2.secure_single_path`). Conditions (uac-r2, 2026-12-07):
- **(1)** "Effectively secure" means the row's own flag OR any filing parent that is effectively secure through the filing chain. It is decided by the one shared isolation predicate keyed on the Secure Record BU (round 130), never by a hard-coded team id. A parent that is unknown, unresolved or unreadable counts as secure (fail closed).
- **(2)** The same applies to contacts filed under records.
- **(3)** Row 5's route refuses a secure answer as a backstop.

Secure records load through the BFF single path. WP-4 and WP-6 are not weakened. **Rev. 4:** the same rejection on `Update`, and a changed filing-parent lookup is rejected as a reparent (§2.7) |
| 7 | I-16 / I-17 inherited Access Permission (display) and floor | `CoreAncestorResolver.ApplyInheritedAccessPermissionAsync` `CoreAncestorResolver.cs:1332`; document `AccessInheritance` column `RecordTableRules.cs:359` | event, communication, document; project when filed | **E** derivation over `refs` | `sprk_accesspermission` stays fill-only (`RecordTableRules.cs:358`). The inherited floor is derived; a value below the floor is rejected (the I-17 409 equivalent) |
| 8 | I-4 SPE container | `RecordContainerResolver` (`Infrastructure/Dataverse/RecordContainerResolver.cs`) | document | **R** | R1 document records carry no file (D-ON-10), so no container is set. The resolver assigns one at the first upload (I-4 "done for uploads"). Root `sprk_containerid` is server-owned (row 1) |
| 9 | I-5 search index: no server writer, client values dropped | `RecordTableRules.OwnsSearchIndex` `RecordTableRules.cs:745`; flags matter `:216`, project `:245`, event `:300`, document `:355` | matter, project, event, document | **E** check (drop and log) | Same as the single path: drop and log (`client_search_index_dropped`). It is never written |
| 10 | I-11 record number = primary name; platform autonumber (WP-1 native) | `AutonumberColumn` matter `RecordTableRules.cs:201`, project `:234`, event `:304`; `scripts/Set-RecordNumberingSchema.ps1` | matter, project, event | **E** check | **Decided (Q-F3, owner 2026-12-10): keep legacy numbers**; the check requires a non-empty value unique in the batch and rejects the platform `MAT-`/`PRJ-`/`EVT-` + 6-digit shape (`invariant.I-11.platform_number_shape`). Background: Facts (field-mapping-r1, plus code):
- A value supplied on create is kept, and the autonumber does **not** check uniqueness. A legacy number shaped like `MAT-`/`PRJ-` can therefore collide with a later sequence value.
- Event numbering is `EVT-{SEQNUM:6}`, set on the attribute in SpaarkeMaster `Entities/sprk_Event/Entity.xml` (#2515, `RecordTableRules.cs:301-304`).

If legacy numbers are kept, either the check rejects any value in the `MAT-`/`PRJ-`/`EVT-` + 6-digit shape (and requires a non-empty value, unique in the batch), or the platform seed is moved past the legacy maximum. The matter and project alternate keys enforce uniqueness |
| 11 | For-person and server defaults (step 9; `AssignedToDefaults`) | `ForPerson`/`ServerDefaults`: matter `RecordTableRules.cs:202-209`, project `:235-242`, event `:305-312`, communication `:455-456`; creator person `RecordCreatorPerson` (roots) | matter, project, event, communication | **E** derivation | Chat and Office defaults do not apply (there is no caller). The event default ("the regarding parent's responsible internal contact") is derived from `refs`. `sprk_sentby` and the creator person are left empty (§8 Q-F4) |
| 12 | I-12 Assigned-To access (Collaborate grant or POA share for every named contact) | `AssignedAccessMaterializer`, `MembershipOptions.AccessConferringRoles` (uac-r2) | matter, project | **R**, a post-write effect, not a row rule | A missing grant means less access (fail closed, WP-6). **Shape (uac-r2, 2026-12-07):** no new materializer surface. A BFF admin route (or the post-load step through it) enqueues one `AssignedAccessCreateGrant` job per migrated matter or project that names an Assigned * subject, using `AssignedAccessCreateGrantJobHandler.NewJob` as is (key `assigned-access-create:{rootId:N}`, idempotent, per-record lease), throttled. **Release waits** until those jobs drain with no failure, and the verify report lists any root whose job failed. I-14 holds by construction: the migration identity has no Share privilege. **Rev. 4:** on `Update`, a changed Assigned * column is rejected in R1 (§2.7) |
| 13 | I-7 membership junction | BFF events + `MembershipReconciliationJob` (doc §5 I-7) | matter, project | **R** | Covered by the L4 job (accepted staleness ≤ 24 h). Release waits one cycle, or triggers the job |
| 14 | I-20 invoice-family core record; I-24 its link columns written only by the BFF application user | `InvoiceFamilyRule` `RecordTableRules.cs:99` on `sprk_externalidentifier` `:429-435`; `InvoiceFamilyCoreRecordGuard` (ebilling-r1); I-24 (uac-r2) | **externalidentifier** | **X** until agreed | **Conflict:** I-24 lets only the BFF application user write these lookups, so a migration identity may not. Proposed: R1 loads `sprk_externalidentifier` through the BFF single path, or drops it from R1, unless uac-r2 and ebilling-r1 admit the migration identity (§8 Q-U3, Q-E1). This is not weakened by the amendment |
| 15 | Unfiled communication keeps its creator (`UnfiledCommunicationKeepsCreator`) | `RecordTableRules.cs:457-464`; `DirectMessageOwnerStep` | communication | **E** check | An unfiled migrated communication would be owned by the migration identity, so it is rejected (`invariant.I-6.unfiled_communication`). Owner decision (§8 Q-O2) |
| 16 | Signals / gate / notification side effects (not write invariants) | ontology D-240 (relayed; to confirm) | event, communication | n/a here | `MigrationGuard` (task 016): until-release in the `PredicateCompiler`; permanent skip on the assignment email and the gate Decision Record path. The bulk entry never calls filing or enrichment routes.<br>**Rules-engine request (task 016 design input):** the guard keys on the **principal kind** (Migration or EngineRun) plus the batch or run id, so one guard and one FR-19 ArchTest consumer list cover both writers. Per kind:<br>- DocketBuild is suppressed until release, the same as Migration.<br>- Recalculation and ReleaseApply suppress per-row signals; the change set emits ONE batched notice per affected owner instead of N assignment emails.<br>Engine Tasks under a secure matter or asset are refused (row 6). The rules engine builds them through the single path in a second pass (accepted by rules-engine-r1) |
| 17 | `sprk_organization` | **Not in `RecordTableRules.All`.** Only the standing-grant access column (row 2) and form-asked AppendTo on `sprk_organizationtype_ref` (doc §5.1 line 182) apply | organization | row 2 only, plus an owner rule | Owner: proposed as the I-6 standard owner (the acting BU's default team) through row 5's core. Field-mapping: does `sprk_organization` need a registry entry before the bulk entry accepts it (§2.4 refuses unregistered tables)? (§8 Q-F5) |

IP tables are registered after `spaarke-ip-module-r1` (task 070). ip-module has listed the migrated tables: `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_iptrademarkclass`, `sprk_ipdesignitem`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership`, `sprk_iprenewal`. **Known conflict (IP OQ-7):** IP FR-21 says renewal rows are written only from the rules engine's output, with one open period per right. Imported renewal history and the current period therefore need a sanctioned import path. Also, a rights import must not raise each right's creating Action. This is settled with ip-module and the rules engine (§8.4 bulk build) in task 070, not in R1 core.

**Escalation check (task 010 trigger 2):** every R1 owner is E, R (with a named job) or X (rejected). None is left unenforced. Row 5 is E only if uac-r2 agrees; otherwise the affected tables wait rather than load unchecked.

## 5. Reconcile-only list

| Invariant | Why it cannot be a pure row rule | Covered by |
|---|---|---|
| I-4 container (document) | It is set at the first file upload; R1 records have no file | `RecordContainerResolver` on upload |
| I-12 Assigned-To access | Grants and POA shares are side-effect writes on other tables | `AssignedAccessMaterializer`, as a batch run after load (needs uac-r2, Q-U2) |
| I-7 membership junction | Junction rows are other tables | `MembershipReconciliationJob` |
| I-1 (backstop only) | Derived inline (row 4). The job catches parent changes after load | `CoreAncestorStampReconciliationJob` |

## 6. Check-only reconcile in verify

After load, verify asks Repair's plan for each migrated row: Repair's steps 3, 7, 8 and 10 computed as one patch (`RecordCreationService.Repair.cs:20-29`), **without writing**.
- A non-empty patch on any row **fails the batch** (FR-15). Repair writes nothing, and the row's id and the patch's columns go to the verify report.
- **Shape (field-mapping-r1, 2026-12-07):** a separate `PlanRepairAsync`, **not** a "don't write" flag on `RepairAsync`. A flag would be the bypass-parameter shape §7 forbids. Repair is split into ONE plan computation that both call: `RepairAsync` = plan + the one conditional write, so parity holds by construction. It calls `RecordOwnershipResolver` and never changes it (uac-r2's do-not-edit list).
  - Onboarding builds it. Review by field-mapping-r1 while that session is open, otherwise uac-r2 for the owner step, plus the normal code review.
  - It is reached through a BFF admin route that the job calls over HTTP; ADR-052 forbids a direct reference.
- The default is a **full** pass. Sampling needs the owner's explicit OK, informed by Phase 0's measurement (field-mapping condition (a)): an excluded row is never repaired later.

## 7. What this contract does not allow

- No plugin, low-code plugin, flow, dataflow or ADF as a product loader (design T7).
- No bypass parameter, and no "trusted batch" flag.
- No copy of an owner's logic inside the job.
- No security invariant weakened: secure rows and invoice-family link columns are refused, not loaded differently.

## 8. Open questions

| Id | To | Question |
|---|---|---|
| Q-F1 | field-mapping-r1 | Do you agree to §3's stand-in (the Repair system principal; filing-parent sources only; non-filing sources refused; C3 never copied)? |
| Q-F2 | field-mapping-r1 | Will you accept a plan-only mode on `RepairAsync` (compute the patch, do not write) for §6? Or do you prefer a separate `PlanRepairAsync` beside it? |
| Q-F3 | field-mapping-r1 + owner | Legacy matter, project and event numbers: keep them (the primary name the customer knows), or let the platform assign `MAT-`/`PRJ-`/`EVT-`? |
| Q-F4 | field-mapping-r1 + uac-r2 | Creator person on migrated roots, and `sprk_sentby` on communications: empty (proposed)? |
| Q-F5 | field-mapping-r1 | `sprk_organization` has no `RecordTableRules` entry. Add one (no mapping, the standard owner) before the bulk entry accepts the table? |
| Q-F6 | field-mapping-r1 | Moving the pure cores (`CreateTimeFieldMapping`, the gate's decision, the `RecordTableRules` data) to `src/server/shared`, with the BFF calling them: OK in principle, and who owns the move? |
| Q-F7 | field-mapping-r1 | Repair exclusion via `RecordRepair:Pass:ProductPrincipalIds` for the migration identity: OK? |
| Q-U1 | uac-r2 | ~~Extract a pure `DecideOwner`~~ **Resolved 2026-12-07:** declined; replaced by the BFF batch owner route (row 5, class B). |
| Q-U2 | uac-r2 | A batch entry for `AssignedAccessMaterializer` (I-12) after load: does one exist, or what shape would you accept? |
| Q-U3 | uac-r2 + ebilling-r1 | I-24 lets only the BFF application user write `sprk_externalidentifier`'s core lookups. Admit the migration identity, or should R1 load these through the BFF single path? |
| Q-R1 | rules-engine-r1 | Does the docket build write `sprk_event` rows through the BFF single path, or through this bulk entry (which would need its own context principal)? Does the context shape (§2.1) fit what you need? |
| Q-O1 | owner | Approve the amendment wording (§9) once the projects agree. **Note (rev. 2):** the amendment now sanctions rules-engine runs as well as onboarding batches, at the rules engine's request. |
| Q-O2 | owner | Unfiled legacy communications: reject them (proposed), or file them under a holding record? |
| Q-O3 | owner | Secure legacy records: confirm they load later through the BFF single path, not the bulk path. |
| Q-O4 | owner | Confirm ontology D-240 "until release" (relayed from the ontology session on 2026-12-07). |
| Q-O5 | owner | Drop `sprk_externalidentifier` from R1 (ebilling-r1's preference; legacy identifier matching is out of eBilling R1 scope)? Or load it through the BFF single path (fallback (a))? If dropped, task 012's table list goes from 8 to 7. |

## 9. Agreement

| Date | Party | Answer |
|---|---|---|
| 2026-12-07 | field-mapping-r1 | Preconditions given (constraints 1–8, `notes/coordination-log.md`); `RecordCreationService` unification landed (8489a2081b). |
| 2026-12-07 (later) | field-mapping-r1 | Review (this project's positions, not the owner's):<br>- **Q-F1 AGREE** with §3, adding `EmailDocumentMappingTargets` (applied).<br>- **Q-F2 AGREE** as a separate `PlanRepairAsync` sharing one plan computation with `RepairAsync`; no flag (applied, §6).<br>- **Q-F3:** owner decision; collision facts recorded in row 10.<br>- **Q-F4:** no objection, on condition that no active mapping rule takes the creator person or `sprk_sentby` as its SOURCE (check live `sprk_fieldmappingrule` before fixing "empty"; task 015).<br>- **Q-F5 YES:** add a `RecordTableRules` entry for `sprk_organization`. That enrols it in `RecordOwnerAssignmentCensusTests` and `noClientRegistryCreate.test.ts`, so run both on the PR and route or name any other server create.<br>- **Q-F6 OK in principle** for `CreateTimeFieldMapping` and the `RecordTableRules` data, under ADR-012's three tests, with this project owning the move. Three things must change in the same PR: `noClientRegistryCreate.test.ts`'s hard-coded `REGISTRY_SOURCE`, the ArchTest client-list equality and census file-list pins, and the docs naming current paths (PR #3917: field-mapping framework, write-path §4.1, root CLAUDE.md §13). The gate's decision (`MappingWriteGates`/`MappingSourceCallerMask`) is **not pure**: move only a part shown to have no I/O, and keep the caller-probe half in the BFF. §10 hot-path and publish delta apply.<br>- **Q-F7 OK** with conditions (a)–(c) (applied, §3).<br>- §2.3 derivation order is pinned to `RecordCreationService` by a guard (applied). |
| 2026-12-07 (later) | rules-engine-r1 | **Agrees in principle, conditional on (1) widening the scope wording to "a sanctioned batch: an approved onboarding batch, or an approved engine run (docket build, recalculation or release-apply change set)" and (2) the `EngineRun` principal.** Both were applied in rev. 2: doc §7, both ADR-002 files, technology-checks and §2.1. **Q-R1:** the docket build, recalculation and release-apply change sets all use the bulk entry. They accept the §3 stand-in, the repair exclusion, the row 6 refusal (handled with a second single-path pass on their side), and the §6 check-only reconcile (sampling decided by their M5). They asked for MigrationGuard by principal kind (row 16), and will contribute engine-shaped `sprk_event` rows to the §2.5 corpus. On `sprk_source`: they propose Engine = 5 in their own schema task. **Answer given:** their schema task owns the value; the registry does not own option values. |
| 2026-12-07 | rules-engine-r1 | Agreed in principle that `IBulkRecordWriter` and the invariant registry live in `Spaarke.Dataverse`, built once. The docket build plans to use the same bulk-work identity profile behind the shared writer; not final (their Phase 0 M5/M9, U-04, D-DK-19; a second app user needs ADR-028 security sign-off). The old docket import has moved to onboarding R1 (their design §8.4 step 5, FR-25; commit 1d12d3a6bd, unpushed). The crosswalk targets **Task type codes** (`sprk_eventtype_ref.sprk_eventtypecode`) plus optional ruleKey and memberKey, never GUIDs or labels. These are stable at their first US release bundle (Phase 1). Review of this draft: **pending** (it was sent to them). |
| 2026-12-07 | unified-access-control-r2 | **Q-U1 declined as written**, with a counter-proposal adopted as rev. 1 (row 5 → class B, BFF batch owner route). **Secure refusal accepted** with conditions 1–3 (row 6). **Q-U2:** shape adopted (row 12). **Q-U3:** BFF single path or drop; "Do NOT admit the migration identity as a second writer of those lookups." **Authorization:** role plus approver accepted, with conditions (§3). Repair exclusion is acceptable only because §6 proves a zero patch; that is field-mapping's call (Q-F7). **Rows 5 and 12 agreed; row 6 agreed with conditions 1–3. The PRs go to uac-r2's gate.** |
| 2026-12-07 | ebilling-r1 | `sprk_externalidentifier`: **(c) do not load it in R1**; fallback (a), the BFF single-row path with `InvoiceFamilyCoreRecordGuard` and I-24 unchanged, plus the key's normalizer. **Not (b):** "Letting a migration identity write invoice-family core lookups widens a security-class write guard … [it] belongs to uac-r2 and the owner, not to a data-loading task." Caution on (a): no dedicated BFF external-identifier create route exists. A new one would be new BFF surface (§11) and needs review by ebilling-r1 and uac-r2. Send the design to ebilling-r1 before building (a) or (b). → Owner question Q-O5. |
| 2026-12-08 | unified-access-control-r2 | **Rev. 4 ruling (task 014):** owner census = existing `Seam` disposition, not a new `Registry` route or a waiver; the writer refuses rows without `ownerid` (fail closed until 015); scanner misresolution fixed by us, reviewed by uac-r2; Upsert resolved to Create/Update before checks; on Update: drop `ownerid`, reject secure rows and reparents, reject Assigned * changes; the lease makes read-then-send safe (§2.1, §2.7, §2.8, rows 5, 6, 12). Diff to be sent to uac-r2. |
| 2026-12-08 | field-mapping-r1 | **Agrees with the uac-r2 ruling** and withdraws its `Registry` route request. Adds: the Task 061 scan cannot see computed-table creates, so fill-only mapping and the core-ancestor stamp depend on our guard (§2.8 items 1–2), with must-fire and must-not-fire controls. Tell field-mapping-r1 if the scanner fix makes the writer visible to the Task 061 scan; until then the 061 section needs no edit. |
| 2026-12-08 (later) | unified-access-control-r2 | **Rev. 4 PASS**, with three amendments applied in rev. 4.1: secure judged on the merged row; rows 1, 7 and 9 apply to Update on the merged row; separate Create (seam) and Update builders. Q-F5 marked. |
| 2026-12-08 (later) | field-mapping-r1 | Rev. 4 matches. Race with a user edit or the Repair pass → rowversion check on Update rows (`IfRowVersionMatches`, `onboarding.concurrent_edit`), applied in rev. 4.1 (§2.7). |
| 2026-12-10 | owner | **"all recommended"**:<br>- **Q-O1 APPROVED:** the WP-1/WP-3/WP-7 amendment (both ADR-002 files, dated 2026-12-10).<br>- **Q-O2:** ~~rejected~~ **revised 2026-12-11** (owner, `notes/import-staging-plan.md` B3): an unfiled legacy communication is owned by its **mapped legacy creator** (task 035) through the row 5 owner route, which keeps "unfiled communication keeps its creator" true. There is no holding record. A creator with no mapping falls back to the batch fallback owner (A2) and is flagged in the report.<br>- **Q-O3:** secure legacy records load later through the **BFF single path**; the bulk path refuses them (row 6).<br>- **Q-O4:** D-240 "until release" **confirmed** (row 16).<br>- **Q-O5:** `sprk_externalidentifier` **dropped from R1**; the R1 table list goes from 8 to 7 (tasks 012, 021, 030 remove it).<br>- **Q-F3:** legacy matter, project and event numbers are **kept**. The row 10 check requires a non-empty value unique in the batch and rejects any value in the platform `MAT-`/`PRJ-`/`EVT-` + 6-digit shape. If the legacy data uses that shape, the fallback is moving the platform seed past the legacy maximum, a live change that needs the owner's OK then. |
| 2026-12-16 | unified-access-control-r2 | **#4380 pass 1:** row 1 on Update judges the payload, **agreed in substance** on conditions (a)–(c), written as rev. 4.2 (§2.1, §2.3, §2.4, §2.7, §3); sign-off follows pass 2. **Owner question (open):** a bulk Update may carry a record number (numberAllowed applies on Update too). Does Q-F3 "keep legacy numbers" cover renumbering an existing record? Proposed: no; row 10 (slice 4c) refuses an Update whose number differs from the stored one. |

The amendment is **agreed** (owner 2026-12-10, after field-mapping-r1 and rules-engine-r1). uac-r2 and ebilling-r1 must agree to the rows that touch their code (5, 6, 12, 14).
