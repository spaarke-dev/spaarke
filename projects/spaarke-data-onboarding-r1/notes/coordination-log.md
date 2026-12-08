# Coordination log — spaarke-data-onboarding-r1

> Messages exchanged with other sessions (verbatim summaries, dated). Feeds task 010's contract "Agreement" section and later tasks.

## 2026-12-07 — messages sent by the onboarding session

| To | Subject | Asked |
|---|---|---|
| rules-engine-r1 | The old docket moves to onboarding R1; crosswalk handover via `ImportBatchLoaded` (D-DK-22) | When the vocabulary is stable; whether the docket build shares the migration identity; mark the old docket import as moved in their design |
| field-mapping-r1 | T1 extraction sequencing | When the `RecordCreationService` unification lands; constraints the registry must respect |
| ebilling-r1 | `sprk_storedfile` change (task 011); `onboarding-reports` container in `ebilling-file-store.bicep` (task 036) | Agreement, or an alternative pattern |
| IP module design review (spaarke-ip-module-r1) | Landing columns and alternate key on IP tables at creation | Can their schema include them; which IP tables a migration loads |
| ontology-r1 | The landing contract ISS-007 names and types; Signals ignoring migrated rows | Do the names match; any Signals reader we might miss |

## 2026-12-07 — reply from field-mapping-r1 (field-mapping-server-write-path-r1)

**Status.** The `RecordCreationService` unification is DONE and on master. The last change was PR #3912, merged as **8489a2081b**: a per-create caller access window that closes before the write, plus a maker-grant skip. Remaining work there is close-out only (061 census, 062 docs, 090 wrap-up), with no behaviour change. **Task 015 is not blocked by field-mapping.** Rebase onto master at or after 8489a2081b. Our branch did NOT contain it at the time of the reply.

**What the registry must respect.** Binding sources: their `CLAUDE.md` §2 and `spec.md`, plus the write-path and field-mapping architecture docs. Code wins.
1. **Fill-only, caller wins** (FR-02). "Not supplied" means:
   - scalars: absent, null, or empty or whitespace;
   - lookups: no bind;
   - booleans and option sets: absent only.
2. **Source resolution** (FR-03): explicit `mappingSource`, then the regarding pair, then the single typed parent lookup. Ambiguous → no source plus a warning, never a guess.
3. **Mapping-source rules are NOT pure row checks:**
   - `MappingSourceCopyGate.DecideAsync` (the secure-source copy gate);
   - `AccessModelSourceColumns`;
   - typed-writer-only columns are never a mapping target (#3326);
   - `IsCopyInvariantColumn` (owner, secure and access columns, Assigned-To, `sprk_regarding*`, `sprk_related*`, creator, file binding, external flag, contact identity) is never filled by a mapping.

   **In an app-only bulk job there is no caller. Decide explicitly what stands in for the caller probes (FR-04, FR-08); do not carry them over silently.**
4. **Owner is record-first** through `ResolveOwnerAsync` (FR-09): never user- or app-owned except a named registry exception. It reads the parent, so it is not pure.
5. **Stamp:** `CoreAncestorResolver.StampSourceColumns` covers intermediates only. A row filed directly under a core record gets `sprk_regarding{core}` from the pair, not from the resolver.
6. Search-index default (I-5); the platform autonumber for the matter number.
7. **Repair pass:** `RecordRepairPassJob`, forward-only from its go-live, scans rows created outside the product and fills mapped values and owners. Rows our job writes after go-live WILL be scanned. Either they already satisfy every invariant (so Repair is a no-op), or the two designs agree on an exclusion. Repair never fills access-conferring columns (`ColumnsRepairNeverMaps`).
8. **Access code is owned by unified-access-control-r2:** OwnedChildWrite, RecordOwnershipResolver, the SecureChild*/SecureRoot* family, `CallerWriteAuthorization`, `AssignedAccessMaterializer`. Moving or wrapping any of it needs uac-r2's review, decided by message.

**Next:** send them the registry contract draft for review. Merges and live actions need the owner's go in our own session.

## 2026-12-07 — reply from ebilling-r1 (tasks 011 and 036)

**Verdict:** both changes are acceptable under the constraints below. Extending `sprk_storedfile` is the right pattern; there must be no second file table. Live apply on dev still needs our owner's go.

**Task 011 — `sprk_storedfile` gets the new parent `sprk_importbatch`.** Source of truth: `Services/Finance/StoredFileSchema|StoredFileContracts|StoredFileService` and `docs/architecture/EBILLING-FILE-STORE.md`.
- **Exactly one parent lookup per row.**
  - The column is named after the parent table: `sprk_importbatch`.
  - Model it on `sprk_procedureversion`, `sprk_invoice` and `sprk_billingexport`: same RemoveLink cascade, same shape.
- **Same change, in code:**
  - `StoredFileParentKind` plus `TableOf`;
  - `ParentLookups`;
  - a new `StoredFilePurpose` (for example "Import report") on the `sprk_purpose` option set;
  - `ContainerOf` → `onboarding-reports`;
  - `sprk_firmvisible` = No.
- **CRITICAL — the reconciler.** A row with no registered parent lookup, or whose parent is not found, counts as an orphan, so its blob and then the row are deleted (doc rule A).
  - The parent must be registered in `ParentLookups` and in the reconciler's parent read, with a test.
  - The reconciler is off on dev (`Ebilling:StoredFileReconcileEnabled` = false), but it will be turned on.
- **Blob name and access:**
  - Blob names follow `{orgId}/{parentTable}/{parentId}/{fileId}` (`StoredFileBlobName`).
  - Writes go only through `StoredFileService.CreateForAppAsync`; never write the table or the blob directly. The Not yet servable → Servable flip and the SHA-256 check stay as they are.
  - The internal download route applies the caller's Read on the parent (gate variant), so `sprk_importbatch` needs that path.
- **Schema script:**
  - Every Web API call sends `Consistency: Strong` (ArchTest `ScriptMetadataStrongConsistencyGuardTests`).
  - It must be idempotent and additive.
  - Either extend `scripts/ebilling/Deploy-EbillingStoredFileSchema.ps1` (Pester tests in `tests/scripts/Deploy-EbillingStoredFileSchema.Tests.ps1`, run on their declared Pester version), or write our own switched section on the same rules.
  - Check the secured-column guard (#2277) if a new table gets the `sprk_createdbyperson` stamp.
- **No plugin.**

**Task 036 — `infrastructure/bicep/modules/ebilling-file-store.bicep`.**
- Add `onboarding-reports` to the `containerNames` default. Role assignments are per container, never on the account.
- **Lifecycle:** dev already has ONE `managementPolicies` document (intake-pipeline-r1's 7-day delete on `intake-staging/`, owner-approved). Merge any report-retention rule into it; never write a second policy. The module writes none today.
- Malware scanning and soft delete are account-level and inherited.

**Process:**
- Send ebilling-r1 the PR or diff for review before it merges.
- Run `/conflict-check` against their open PRs. Today none touch these files (#3906 finance rollup, #3915 RecordSection PCF).

## 2026-12-07 — reply from ontology-r1 (landing contract ISS-007 / #1381; Signals readers)

**Q1 — names and types.**
- All four pointer columns match. Our `sprk_` names and types are the contract.
- **`sprk_sourceasof` must set `DateTimeBehavior` explicitly** (task 011). Omitting it broke filtered-view generation and every later relationship on the entity.
- **Alternate key `sourcesystem + sourceid`:** native rows leave both columns empty. Before relying on the key, prove on dev that many empty-pair rows do not collide (task 011/012 check).
- Migration = 4 on `sprk_event.sprk_source` is fine.
- ISS-007 parts that are not needed for a one-time migration:
  - (a) attribute ownership per source;
  - (b) per-source freshness. `sprk_importbatch` with source system and completed-at covers most of (b).
- #1381 stays open for ongoing sync. ontology-r1 will annotate it once task 012 merges.

**Q2 — Signals readers (feeds task 016 MigrationGuard consumer list).**
1. **Nightly `SignalReevaluationJob` → `SignalEvaluator` → `PredicateCompiler`.** Put the MigrationGuard predicate once, in the compiled query, so every policy inherits it; no per-reader filters. Add a must-fire and a must-not-fire test.
2. **Targeted triggers enqueue one evaluation per row:**
   - `SignalEvaluationTrigger` callers: `CommunicationRuleGate`, `IntakeRunJobHandler`, `InvoiceSubmissionEndpoints`, `SubmissionOutcomeNotifier`;
   - `FiledCommunicationSignalTrigger`, from PATCH `/api/communications/{id}/filing`, `ReconciledEmailFiling` and `DataverseUpdateRecordHandler`.

   Migration writes must go direct, never through the filing or enrichment routes.
3. **Highest risk — `CommunicationRuleGate` → `GateDecisionRecordEnqueuer` → `GateDecisionRecordJob`** writes one Decision Record per decision (D-139). Decision Records are **append-only; no role can delete them**. Migrated communications must never pass through enrichment or the gate, or the gate skips Migration and unreleased rows. The ontology query guard does NOT cover this.
4. **`AssignTaskNotifier` / `AssignTaskEmailJob`** email assignees. Skip `source = Migration` **permanently**, not only until release.
5. `Billing/BillingFactLoader` reads matters, projects, events and work assignments. It is ebilling-r1's code, so coordinate with them.
6. **Outside Signals:** Console Do lane widgets, Daily Briefing and Events "open work" (`EventStatusCode.IsOpenWork`) read `sprk_event` directly; SmartTodo reads to-dos. No bell path (D-100).

**Owner product question (for our owner):** should migrated events be ignored permanently, or only until their batch is released? ontology-r1 recommends:
- unreleased-batch rows are excluded everywhere;
- after release, migrated events are evaluated normally;
- historical and past events are imported with a closed status, so release doesn't flood;
- notification and email side effects skip Migration permanently.

**Process:**
- The MigrationGuard PR touching `Services/Signals/**` goes to ontology-r1 for review.
- Owner-setting migration writes go through `RecordOwnershipResolver` (uac-r2). Records are team-owned (D-129).

## 2026-12-07 — owner decision relayed by ontology-r1 (ontology D-240) — CONFIRM with the owner in this session

Owner, typed in the ontology-r1 session: **"Until release."** Migrated events are ignored by Signals only until their batch is released.
- Rows in an unreleased batch are excluded everywhere: the PredicateCompiler guard and its consumer list.
- After release, migrated events are evaluated like any other event.
- Historical and past events are imported with a closed status, so release raises no flood of Signals.
- **Permanent:** the AssignTask email and the communications gate / Decision Record path skip `source = Migration`.

Status here: relayed, not yet confirmed in this session. Tasks 016 and 031 follow it, pending the owner's confirmation in the wrap-up.

## 2026-12-07 — reply from spaarke-ip-module-r1 (Project #3910)

1. **Landing columns: yes, pending the ip-module owner's confirmation (they can veto before their task 012, wave 3).**
   - Their schema tasks 012/013/014/050/060 add `sprk_sourcesystem` (50), `sprk_sourceid` (100), `sprk_sourceetag` (100) and `sprk_sourceasof` (datetime), all optional.
   - Each IP record table gets an alternate key on sourcesystem + sourceid, created while the table is empty.
   - The `sprk_importbatch` lookup is added only if our table already exists in dev when their task runs; otherwise it is deferred (column-only). **ACTION: tell ip-module when `sprk_importbatch` lands in dev (after task 011's live apply).**
2. **Tables a migration loads:** `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_iptrademarkclass`, `sprk_ipdesignitem`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership`, `sprk_iprenewal` (history + current period).
   - **Not migrated:** reference tables (`sprk_ipfilingtype_ref`, `sprk_iplinktype_ref`, stages, office rows on `sprk_CountryRegion_Ref`). They are Spaarke content, and the crosswalk maps legacy codes onto them.
3. **Open conflict (IP fact contract v1, OQ-7):**
   - IP FR-21 says renewal rows are written only from the rules engine's output, with one open period per right. Imported renewal history and the current period need an import path that this invariant allows.
   - A rights import must not raise each right's creating Action; the docket build does that.
   - This lands in the rules engine's §8.4 bulk build plus our invariant registry. **Feeds task 070 and contract §4 (IP rows).**
   - Fact contract: `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md` on `work/spaarke-ip-module-r1`.

## 2026-12-07 — ebilling-r1 review of the task 011 stored-file diff

- **OK:** the reconciler parent registration (ParentLookups → rule A batch + `ParentConfirmedGoneAsync` reads `sprk_importbatchid`; the `ContainerOfTable` arm). The read gate reaches the parent generically via EntitySet. Confirm `sprk_importbatches` after the DEV apply; if it's wrong, the probe faults and the download is refused (fail closed).
- **F1 (blocking):** the `onboarding-reports` container is not provisioned. Today the bicep `containerNames` default lists 3 containers, and `ebilling-file-store.json` / `customer.json` are not rebuilt.
  - `StoredFileBlobs.ListAllAsync` iterates `StoredFileSchema.Containers`, so it throws ContainerNotFound. The reconcile (B) pass then throws every run, on every stamp (dev's flag is off and must stay off). Uploads also fail.
  - **Fix:**
    - add the container to the bicep and rebuild both JSON files;
    - apply it to DEV before any BFF with this code deploys. That is a live Azure change, so it needs the owner's OK.
    - make `ListAllAsync` treat ContainerNotFound as empty with a warning, plus a test.
- **Also needed:**
  - the filtered ArchTests (StoredFile, SecureChildLineage, AccessTableReader, ExternalDocumentNarrowing);
  - comments at `SecureChildLineage.cs` ~365 and `ParentLineage.cs` ~1059 noting that importbatch is deliberately not a secure child;
  - the `CreateForAppAsync` acting user (task 036);
  - a dedicated download route (task 036).
- **Nit:** `StoredFileBlobs.cs` ~604 and ~625 still say "three containers".
- **Not reviewed by ebilling:** the Spaarke.Dataverse changes (task 013), which need a BFF hygiene §10 review. Send ebilling the commit SHA once F1 is fixed.

## 2026-12-08 — rules-engine-r1: future annuity terms (Helios docketing review)

- Legacy dockets can hold a whole future annuity schedule per right, but the engine keeps only the next period as a row.
- **Agreed handling (recorded as a task 050 constraint):** a per-ROW disposition `Projected (not loaded)` set by a descriptor-driven series rule:
  - past terms → History only;
  - the earliest open term → the open period;
  - later open terms → Projected. Their per-term instructions go to review against the standing renewal instruction (IP R-07).
  - Projected rows count as covered under FR-22.
- **Task 071 constraint:**
  - the four new diff classes (no roll in legacy, duplicate legacy task, legacy task unaccepted, legacy status Historical);
  - a large engine-only follow-on class;
  - settle ip-module OQ-7 there too.
- Migrated Tasks show origin = legacy with no rule stamp, consistent with `sprk_source` = Migration.
- Open question back to the rules engine: is the series key (asset, target), or does it need a term or track discriminator?

## 2026-12-08 — intake-pipeline-r1: workflow input hardening

Both image-build workflows are fixed in PR #3926. The input now passes through env: and is validated against an allow-list pattern, failing closed. The public PR text names only the validation. The merge waits for the owner. This closes our side of the private report; nothing further is owed by this project.
