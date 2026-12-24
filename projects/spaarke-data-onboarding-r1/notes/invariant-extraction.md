# Invariant extraction inventory (task 015 step 2)

> **Status:** APPROVED by the owner 2026-12-11 ("Approve as proposed"): the classification below, including NEW-4 (a filing lookup only from the staged parent; raw values rejected) and NEW-5 (a project filed under a record is refused; check the legacy data before R1). Inventory taken 2026-12-10. This is the facts layer: a read-only code-mapper pass (sonnet) over the write path after the master merge (origin/master 2026-12-10). The classification (extracted / reconcile-only / BFF-asked / rejected, each with a reason and a reconcile job) comes in the next section, once the borderline items below are settled.
> **Scope:** the 7 R1 tables after owner Q-O5 (sprk_externalidentifier dropped).
> **Line numbers** cite the merged working tree of 2026-12-10. They drift.

## Where the code differs from the contract (§4), to settle before code moves

- **Row 1:** the system principal isn't checked against the common server-owned columns, and it may name the autonumber column.
- **Row 2:** for a system principal, the create path enforces only the document access code (`RecordCreationService.cs:446`). Contact and organization access columns are refused only by the generic app-only writers and the mapping targets.
- **Row 3:** mapping runs only for a caller. A system principal with a mapping throws (`RecordCreationService.cs:162`).
- **Row 4:** `sprk_project` has no `StampSourceColumns` entry, and documents are stamped only after the create.
- **Row 7:** the create never rejects a value below the floor. Event, communication and document values are replaced; project and matter keep the payload value. The 409 `access_follows_parent` is on the cascade and unsecure path only.
- **Row 10 (Q-F3):** today no check requires a non-empty value, uniqueness in the batch, or rejects the `MAT-`/`PRJ-`/`EVT-` shape. It is a NEW bulk-only check with no single-path twin to parity-test against.
- **Row 11:** the service doesn't fill for-person or server defaults for the 7 tables; adapters do.
- **Row 17:** `sprk_organization` is not in `RecordTableRules.All`, so the service refuses it as `table_unsupported`. Q-F5 (field-mapping-r1 YES): add an entry first.
- **Not found:** `PlanRepairAsync` (contract §6), and the derivation of `sprk_regarding{core}` from the pair for a direct-core row (row 4, field-mapping constraint 5).

## Classification of the contract rows (proposed, 2026-12-10)

Classes are those in contract §4: E extracted, B BFF-asked, R reconcile-only, X rejected on the bulk path. "Twin" is the single-path code the parity test compares against.

| Row | Bulk-path class | Twin for parity | Note |
|---|---|---|---|
| 1 server-owned columns | E check | caller path `CallerBlockedColumnRefusal` | The autonumber column is allowed for matter, project and event, because legacy numbers are kept (Q-F3). The system path checks less (see the differences above). |
| 2 access columns | E check | caller path | **Bulk-only stricter:** the system path refuses only the document access code. |
| 3 fill-only mapping | E derivation | the moved `CreateTimeFieldMapping` core (one copy) | Filing-parent sources only (§3). |
| 4 core-ancestor stamp | E derivation over the parent fact | `CoreAncestorResolver.ApplyStamps` core | N/A for project, which has no `StampSourceColumns`. A document is stamped at create on the bulk path but after create on the single path; the end state must match. |
| 5 owner | B | the BFF owner route | |
| 6 secure | X, via an E check on the effective-secure fact | `SecureRootInheritance` predicate | Refused on the bulk path, then loaded by the automated secure pass through the BFF single path (Q-O3; staging plan B1). |
| 7 Access Permission | E derivation | mirrors the create | Replaced for event, communication and document; payload kept for matter and project. |
| 8 SPE container | R / N/A | — | No files in R1 (D-ON-10); the first upload assigns a container. |
| 9 search index | E check, drop and log | `OwnsSearchIndex` drop | |
| 10 record number | E check, **bulk-only** | none (new; Q-F3) | Non-empty, unique in the batch, and not the platform shape. |
| 11 defaults | N/A in the service | — | Adapters fill them; on the bulk path the mapping supplies values. |
| 12 Assigned-To access | R | `AssignedAccessMaterializer` batch entry | |
| 13 membership | R | `MembershipReconciliationJob` | |
| 14 invoice family | dropped (Q-O5) | — | |
| 15 unfiled communication | B, via the owner route: the mapped legacy creator (Q-O2 revised 2026-12-11, staging plan B3) | `UnfiledCommunicationKeepsCreator` | The check still rejects a row whose owner is not that creator; the fallback owner is flagged. |
| 16 side effects | task 016 `MigrationGuard` | — | |
| 17 organization | needs a `RecordTableRules` entry first (Q-F5) | — | |

### New checks (NEW-1 to NEW-18) and update-side checks (U1 to U12), proposed

| Id | Check | Bulk-path class | Reason |
|---|---|---|---|
| NEW-1 | table admission | E check | Only registered tables are admitted (`RecordTableAdmission`); `sprk_organization` needs its entry first (row 17). |
| NEW-2 | request-shape guards | N/A | This is the shape of the service's API; the writer validates its own request (task 014). |
| NEW-3 | BFF-owned communication columns | E check | Pure, over column names; twin `RefuseBffOwnedCommunicationColumn`. |
| NEW-4 | server-set filing lookup guard | **borderline** | On the bulk path the mapping supplies the filing parent from the staged parent key, so the writer acts as "the server". Proposal: allow the filing lookup only when the mapping derives it from the staged parent; reject a raw value. |
| NEW-5 | system create of a project filed under a record (403) | **borderline** | Migration is not the system principal. Approved: refused on the bulk path, loaded unfiled, then filed by the automated re-file pass (staging plan B2). |
| NEW-6 | reference-lookup drop | N/A | References are caller-only; the bulk path has none. |
| NEW-7 | type-only regarding pair | E derivation | Mirrors the system path, which clears the pair. On a load, half a pair is refused instead: complete the pair from the source record and do not drop it; a person decides when the source has only half. |
| NEW-8 | regarding record URL | E derivation over the parent fact | Twin: `KeepRegardingRecordUrlAsync`. Confirm in step 3 that its inputs are ids plus catalog facts only. |
| NEW-9 | step-5 caller checks | N/A, replaced | Replaced by the migration role plus the batch approver (§3; uac-r2 conditions). |
| NEW-10 | pre-write rules | N/A | None of the 7 tables registers one; the registry refuses a table that does (fail closed). |
| NEW-11 | secure-from-creation gate | X | Row 6. |
| NEW-12 | `OwnerDecided` secure-owner post-checks | B | The owner route's backstop (row 5, condition 3). |
| NEW-13 | creator-person stamp | E derivation: left empty | Q-F4, on field-mapping's condition that no active mapping rule takes it as a source (checked in step 3). |
| NEW-14 | owner bind into the payload | done | The writer adds the owner after derivations (task 014). |
| NEW-15 | fail closed on a check fault | E (contract semantics) | A fault or a NotLoaded fact rejects as `…undecided`; the parity tests cover it. |
| NEW-16 | principal resolution | N/A | The Migration principal is on the context. |
| NEW-17 | post-create steps (restamp, I-16 refresh) | R | Rows 4 and 7 derive at create; §6 check-only reconcile in verify. |
| NEW-18 | contact identity binding | X / N/A | R1 contacts carry no identity; access columns are refused (row 2). |
| U1 | filing-only body shape | N/A | Route shape. |
| U2 | fixed-after-create and BFF-owned communication columns | E check on the merged row | |
| U3 | writer-only tables/columns | N/A | None of the 7. |
| U4 | server-owned / creator columns on update | E check | Row 1 on Update. |
| U5 | search-index drop on update | E | Row 9. |
| U6 | regarding pair kept whole | E check on the merged row | A changed filing lookup is rejected as a reparent (§2.7). |
| U7 | private-message write guard | E check over the stored row | An update of a private message is rejected. |
| U8 | re-file / reparent | X | Rejected (§2.7). |
| U9 | secure re-file | X | Row 6 on Update. |
| U10 | generic app-only writer refusals | E | Rows 1 and 2 on Update. |
| U11 | restamp after write | R | Derived on the merged row; §6 reconcile. |
| U12 | invoice-family locked writes | N/A | None of the 7. |

**Decided:** NEW-4 and NEW-5 approved by the owner 2026-12-11; the rows 1 and 2 single-path gaps went to uac-r2 (#4107).

**Report-out:** the single-path gaps under rows 1 and 2 (system principal) were sent to uac-r2 on 2026-12-10, with file:line, at uac-r2's request; uac-r2 ruled the same day: both gaps are real but not on a live path (the only `ForSystem()` caller is the rules engine's `EngineEventCreator`: `sprk_event` only, with an `OutcomeColumns` allow-list). Filed as #4107 (uac-r2): close the gaps before any second `ForSystem()` caller. The import is unaffected.

Scope: `sprk_organization`, `contact`, `sprk_matter`, `sprk_project`, `sprk_event`, `sprk_communication`, `sprk_document`.
Contract rows 1-17 (`projects/spaarke-data-onboarding-r1/notes/invariant-registry-contract.md` §4) re-located at current lines.

## Abbreviations (paths under `src/server/api/Sprk.Bff.Api/` unless noted)

| Short | Path |
|---|---|
| RCS | `Services/RecordCreation/RecordCreationService.cs` |
| RCS.Map | `Services/RecordCreation/RecordCreationService.Mapping.cs` |
| RCR | `Services/RecordCreation/RecordCreationRefusal.cs` (code consts :58-124); HTTP map `RecordCreationProblemMap.cs:31-43` |
| RTR | `Services/RecordCreation/RecordTableRules.cs` (BFF, not shared) |
| PL | `Services/Dataverse/ParentLineage.cs` (class `InheritedAccessPermission` :497) |
| CAR / CARS | `Services/Dataverse/CoreAncestorResolver.cs` / `CoreAncestorRestamper.cs` |
| ROR | `Services/Dataverse/RecordOwnershipResolver.cs` |
| SRI | `Services/Access/SecureRootInheritance.cs` (SRI.Cascade = `SecureRootInheritance.Cascade.cs`) |
| OCW | `Services/Dataverse/OwnedChildWrite.cs` |
| CRE | `Api/ChildRecordEndpoints.cs` |
| CTFM | `Services/Dataverse/FieldMapping/CreateTimeFieldMapping.cs` |
| SEAM / DM / UD / ARCH | `tests/integration/seam/RecordCreation/` / `tests/integration/data-mutation/` / `tests/unit/domain/Dataverse/` / `tests/Spaarke.ArchTests/` |

HTTP per refusal kind (`RecordCreationProblemMap.cs:33-42`): PrincipalUnresolved, BlockedColumn, Forbidden 403; NotFoundOrDenied 404; Invalid 400; OwnerUnresolved, Conflict 409; Undecided 500; Unavailable 503; Upstream by client status.

Verdict key: **PURE** = decidable from the row, stored row, constants; **PURE+facts** = no caller, no write, but BFF code reads Dataverse today (facts listed); **NOT-PURE** = caller identity/privileges, a write, or I/O interleaved with the decision; **N/A** = not applicable to the 7 tables.

## Order of steps in `RecordCreationService.CreateAsync` (RCS:147-300; `DecideAsync` RCS:332-967; enum RCS:3114)

| # | Line | What |
|---|---|---|
| pre | RCS:155-176 | ArgumentException guards: system principal needs a Mapped payload, no Mapping, no references/post-mapping defaults |
| pre | RCS:190 | table admission (`rule is null or GenericCreateRefused`) |
| pre | RCS:196-199 | `ValidateReferenceLookupColumns`, `ValidateRouteAuthorizedLookups`, `ValidateSecureFromCreation`, `PostMappingDefaultValues` |
| 1 | RCS:336 | principal (WhoAmI as caller; system: requester) |
| 2 | RCS:412 | table rules: search-index drop (:417-428); system: table-owned cols (:435), writer-only (:443), document app-only (:446), BFF-owned comm (:455); caller: `CallerBlockedColumnRefusal` (:496), reference pass (:503) |
| 2b | RCS:525 | server-set filing lookup guard (caller only) |
| 3 | RCS:531 | field mapping (caller only; a system principal with a Mapping throws RCS:162) |
| 3½ | RCS:596 | adapter defaults + `WithCopiedDefaults` + `FillDefaultsAsync` (caller only); late search-index drop :640 |
| 4 | RCS:664 | merged payload (trace) |
| 4½ | RCS:678 system / :691 caller | type-only regarding pair cleared (system) / completed (caller) |
| 5 | RCS:670 | caller checks: route-authorized lookups :710, `CheckCallerMayCreateAsync` :718 or `CheckMergedPayloadAsync` :728; skipped for system |
| 5u | RCS:746 | `KeepRegardingRecordUrlAsync` (045f) |
| 5½ | RCS:753 | pre-write rules (none registered for the 7 tables) |
| 6 | RCS:769 | secure-root plan: `SRI.PlanCreateAsync` (SRI:1248) project/work assignment; `SecureRootServerColumnRefusal` :815/:851 |
| 6½ | RCS:857 | I-1 stamp plan `PlanStampBeforeOwnerAsync` (:984), `MissingOf` (:867) |
| 7 | RCS:869 | owner `DecideOwnerAsync` (:1369) -> `ResolveOwnerAsync` (ROR:2769), `OwnerDecided` (:1495); then mapping-source owner gate :906 |
| 8 | RCS:889 | search index: recorded no-op |
| 8b | RCS:917 | mapping-source Restricted gate :924 |
| 9 | RCS:936 | creator person + owner bind (`OwnedCreateFields` :1781 / `IsolatedCreateFields` :1799) |
| 10 | RCS:945 | I-1 stamp bind + I-16 (`StampBeforeCreateAsync` :1063, `InCreateAccessPermissionAsync` :1160) |
| 11 | RCS:230 | one app-only create; alternate-key retry for platform numbers (:237-262) |
| 12 | RCS:275 | post-create `AfterCreateAsync` (:2376-2500): number warning, isolated completion, `GrantAssignedAccessAsync` (:2504), restamp, I-16 refresh, sharee mirror |

An exception in steps 1-10 -> Unavailable 503 `record_creation.check_failed` (RCS:210-218, RCR:75).

## Group A - contract rows 1-17

Columns: id | what it decides | tables | owner file:line (method) | op | inputs | verdict | refusal today | tests

**Row 1 - server-owned columns never caller-named**
- Decides: caller: table-owned columns plus autonumber column; then common set plus creator person; then BFF-owned communication columns; then writer-only columns. A system principal is asked only table-owned (RCS:435), writer-only (:443), document access (:446), BFF-owned communication (:455); the common set is NOT asked of a system principal.
- Tables: matter, project, document (table-owned); matter, project, event (autonumber); communication (BFF-owned); contact and organization: none declared.
- Owner: RCS:2305 `CallerBlockedColumnRefusal` (called RCS:496); sets RTR:57 `CommonServerOwnedColumns`, RTR:82 `RootServerOwnedColumns` (matter RTR:215, project RTR:244), RTR:363 document access record, autonumber RTR:201/234/304; RCS:2345 `IsNumberColumn`. Op: create (update has its own set, U4).
- Inputs: payload column names + table rule. Verdict: PURE.
- Refusal: BlockedColumn 403 `record_creation.blocked_column` (RCR:61), "Column 'x' of a {noun} is set by Spaarke - omit it." (RCS:2312) / "...set by the server on a record the application creates for you" (RCS:2320); system RCS:437.
- Tests: SEAM `RecordCreationServicePipelineSeamTests.cs:320,:334`; UD `RecordCreation/RecordTableRulesTests.cs:22,:33,:149,:269,:274`.

**Row 2 - access columns server-only**
- Decides: contact identity/invite/standing grant columns, organization standing grant, document access record + link columns, secure-root flag/access/container, communication internal-only, owner and creator columns.
- Create-time fact: for a system principal only the document code is enforced (RCS:446 matches `AppOnlyDocumentWriteReasonCode` only). Contact and organization `AccessColumns` are enforced by `RefuseAppOnlyWrite` for generic app-only writers and for mapping targets, not by a create step in the service.
- Tables: contact (PL:1290), organization (PL:1310), matter/project (secure-root set), document (PL:1525), communication (PL:1349).
- Owner: PL:1498 `InheritedAccessPermission.RefuseAppOnlyWrite`; sets PL:1287 `AccessColumns`, PL:840 `OwnerColumns`, PL:859 `CreatorColumns`; mapping: RCS.Map:289 `DropAppOnlyRefusedRules`, :554 `IsCopyInvariantColumn`; create: RCS:446. Op: both (update: U10).
- Inputs: table + column names. Verdict: PURE.
- Refusal: codes `sdap.access.access_column_server_only`, `...document_access_server_only`, `...secure_root_server_only`, `...owner_server_only`, `...creator_server_only` (PL:666-892); on create RCS:449 BlockedColumn 403.
- Tests: DM `ChildAccessPermission/AccessTableAppOnlyWriterTests.cs:283,:301,:385`; `AccessColumnPushTargetTests.cs:74`; SEAM `RecordCreationServiceMappingSeamTests.AppOnlyAccessSets.cs:31`, `.SecureRootAccessColumns.cs:64`.

**Row 3a - I-3 fill-only mapping application**
- Tables: matter, project, event, communication, document. Contact excluded (RTR:512 `MappingExclusion`); organization not in `All`.
- Owner: CTFM:126 `ApplyFillOnly` (internal static; `ApplyCopyOverwrite` CTFM:161). Op: create.
- Inputs: rules list, target Entity, source Entity, protected set, money attrs. Verdict: PURE (given rules + source row).
- Refusal: none; per-rule warnings; a throwing rule becomes a warning (CTFM:208-212).
- Tests: UD `FieldMapping/CreateTimeFieldMappingFillOnlyTests.cs:44,:55,:74,:84,:97`; `CreateTimeFieldMappingTests.cs`.

**Row 3b - mapping step as the service runs it**
- Decides: profile selection, source read as the caller, field-secured source split, protected set, copy-invariant test, owner and Restricted-source gates. Caller-only: `request.Mapping is not {} || user is null` -> no-op (RCS:555).
- Owner: RCS.Map:318 `MapFieldsAsync`; :247 `ProtectedFromMapping` (pure); :554 `IsCopyInvariantColumn` (pure); :598 `MayCopyWithoutCallerChecks` (pure); :635 `SourceMapsBeforeOwner` (pure); :608 `DecideMappingSourceAsync`; `Services/RecordCreation/MappingWriteGates.cs` `MappingSourceCopyGate`; RCS.Map:720 `EnforceMappingSourceOwnerAsync`; :1004 `EnforceMappingSourceRestrictedAsync`; `Services/Dataverse/FieldMapping/MappingSourceCallerMask.cs`, `FieldSecuredSourceRule.cs`.
- Inputs: mapping profile rows (Dataverse), source record read as caller, target metadata, caller field security, source secure flag/owner/Access Permission. Verdict: NOT-PURE (helpers named "pure" above are pure).
- Refusal: `record_creation.mapping_source_secure_filing` (RCR:86; RCS.Map:1070, :1046); a faulted step maps nothing (RCS:574-581).
- Tests: SEAM `RecordCreationServiceMappingSeamTests.cs:267,:340,:368`; `.MappingSourceRule.cs:32,:84,:131`; `.RestrictedSource.cs:58,:127`.

**Row 4a - I-1 stamp classification**
- Tables: event, communication (`StampSourceColumns` CAR:247-259). Project has no entry. Document: no pre-create stamp (RCS:987 `RecordsOwnNarrowing`; #2169).
- Owner: CAR:442 `ClassifyStampSource`; CARS:604 `MissingOf`; RCS:1031 `AsTheRowEnds`; CAR:398 `IsStampedChildEntity`. Op: create.
- Inputs: the row's lookups + pair id string. Verdict: PURE. Refusal: none.
- Tests: `tests/unit/Sprk.Bff.Api.Tests/Services/Dataverse/CoreAncestorResolverTests.cs:800-815`; DM `CoreAncestorStamping/CoreAncestorRestamperTests.cs`.

**Row 4b - I-1 stamp derivation**
- Tables: event, communication. Owner: CARS:562 `PlanStampOfRowAsync` -> CAR:616 `ResolveStampsAsync`; RCS:984 `PlanStampBeforeOwnerAsync`; RCS:1063 `StampBeforeCreateAsync`. Op: create.
- Inputs: source intermediate id; its root lookups up its chain; table column probe; private-message flag of the row (CAR:510). Verdict: PURE+facts: per source id its table, stamp/filing lookups to roots, single-root flag (`SingleRootIntermediates`), row's private flag. The bind into the payload uses the caller's table metadata; a system principal's bind is deferred to step 12 (RCS:1087-1090).
- Refusal: Invalid 400 `record_creation.stamp_underivable` (RCR:118; RCS:1342); Unavailable 503 `record_creation.stamp_unavailable` (RCR:124; RCS:1347); Undecided 500 (RCS:1339).
- Tests: SEAM `RecordCreationServicePipelineSeamTests.PreCreateStamp.cs:46,:86,:107,:128,:193`; DM `RecordOwnership/RouteCreatePreCreateStampTests.cs:53,:119,:161`.

**Row 5 - I-6 owner**
- Decides: parents' BU default Owner team; secure-if-any -> named Secure Record Owners team; contact -> customer BU default team after the secure decision; unfiled communication keeps creator (row 15); no parent -> acting user's BU team.
- Tables: contact, matter, project, event, communication, document (organization is not routed).
- Owner: RCS:1369 `DecideOwnerAsync`; RCS:1432 `ResolveOwnerOverAsync`; ROR:2769 `ResolveOwnerAsync`; ROR:2949 `ResolveOwnerOnlyAsync`; ROR:2867 `ContactOwnerAsync`; ROR:2825 `CustomerContactOwnerAsync`; ROR:5184 `ResolveFromParentsAsync`; ROR:3057 acting-user fallback; RCS:1495 `OwnerDecided`. Op: create (update: `ReparentAsync` ROR:3090, U8).
- Inputs: parent rows' owning BU/team/secure flag/own filing (reads); BU -> default Owner team; Secure Record BU named team; `ExternalAccess:CustomerBusinessUnitId`; Direct-team config; `CallerSystemUserId`/`CallerObjectId` only when no parent is named (ROR:3057-3065); `RequestedBy`.
- Verdict: NOT-PURE (reads inside the decision; caller identity in the unfiled branch).
- Refusal: OwnerUnresolved 409 with `record_owner_*` codes (ROR:2023-2120); fault -> Unavailable 503 `record_creation.owner_unavailable` (RCS:1412; RCR:89).
- Tests: DM `RecordOwnership/CrossSurfaceOwnerTests.cs:53,:78,:89,:99,:113,:127`; `CustomerContactOwnerTests.cs`; `SecureChildOwnershipAiToolTests.ChatPlatformTables.cs:130,:163,:221`; UD `RecordOwnershipResolverTests.cs:63,:84,:118,:139`.

**Row 6a - secure flag / access record named in a create payload**
- Tables: matter (flag), project (flag + `sprk_accessinheritance`). Owner: RCS:2151 `SecureRootServerColumnRefusal` (called RCS:815, :851); SRI:1262-1266 inside `PlanCreateAsync`. Op: create.
- Inputs: column names in payload, all spellings. Verdict: PURE.
- Refusal: `sdap.access.secure_flag_transition_only` (SRI.Cascade:243) / `sdap.access.access_record_server_only` (SRI.Cascade:374) -> Forbidden 403 via `PlanRefused` (RCS:2191).
- Tests: SEAM `RecordCreationServiceMappingSeamTests.SecureRootAccessColumns.cs:64`.

**Row 6b - effective-secure over the filing chain and create "into isolation"**
- Tables: project (isolated create); children of secure parents (event, communication, document, contact filed under records) through the owner step 7.
- Owner: SRI:1248 `PlanCreateAsync` (`DecideParentsAsync`, `FindSecureParentsAsync` SRI:3074); RCS:1495-1531 `OwnerDecided` secure checks; RCS:1799 `IsolatedCreateFields`. Op: create.
- Inputs: each filing parent's table, `sprk_issecure`, its own parents (chain), unreadable flag; Secure Record BU named team.
- Verdict: the predicate "effectively secure (unknown = secure)" is PURE+facts: per parent id, flag + filing lookups. The plan itself is NOT-PURE (6c).
- Refusal: `sdap.inherit.parent_undetermined` etc. (SRI:458-479); `OwnerDecided` -> OwnerUnresolved 409 `record_owner_no_source` with detail (RCS:1515-1527; `SecureFilingRefused` RCS:1740).
- Tests: DM `ExternalAccess/SecureRootCreateRouteTests.cs:84-198`, `SecureRootInheritanceWriterTests.cs`; SEAM `RecordCreationServiceSecureRootSeamTests.cs:81,:112,:267`.

**Row 6c - secure plan, caller-dependent parts**
- Tables: project. Owner: SRI:1301-1347 (`callerMayFileUnder`, `_noAccessGuard.CheckRecordAndSecureParentsAsync`, `SecureRecordOwnerTeam.ResolveAsync`); RCS:798-811 server-set filing AppendTo; RCS:2376+ `CompleteIsolatedCreateAsync`.
- Inputs: caller system user id, caller privileges, No Access entries, Secure team topology. Verdict: NOT-PURE.
- Refusal: 404 uniform not-found `record_creation.not_found` (RCR:58); 403 `sdap.provision.creator_no_access`; 500 `...creator_no_access_unverifiable`; 500 `record_owner_secure_team_unresolved` (`PlanRefused` RCS:2184-2201).
- Tests: SEAM `RecordCreationServiceSecureRootSeamTests.cs:112,:136,:171,:198,:228,:247`; DM `ExternalAccess/SecureRootInheritanceRound31Tests.cs`, `Round39Tests.cs`.

**Row 6d - I-17 floor on edit (update/cascade, not a create check)**
- Tables: project (and work assignment). Owner: SRI.Cascade:896 `FollowParentsAsync`; `Api/ExternalAccess/UnsecureProjectEndpoint.cs:171,:220`.
- Verdict: NOT-PURE as written (cascade writes); the decision is PURE+facts. Refusal: 409 `sdap.access.access_follows_parent`.
- Tests: DM `ExternalAccess/EffectiveAccessFollowsParentTests.cs:155+`.

**Row 7 - I-16/I-17 Access Permission value written in the create**
- Decides: event/communication = parents' most restrictive level (parentless keeps own); document = max(own, inherited) with own-narrowing record; project = Restricted if own is or the plan floor is; matter = own value. A value below the floor is NOT rejected on create: event/communication/document are replaced; project/matter keep the payload value.
- Owner: RCS:1160 `InCreateAccessPermissionAsync`; RCS:1196 `ChildAccessPermission`; RCS:1212 `RootAccessPermission`; PL:1710 `DecideDocument`; PL:1790 `DecideDocumentRaiseOnly`; CAR:1215 `DecideNewDocumentAccessPermissionAsync`; CAR:1183 `ResolveNewRowInheritedAccessPermissionAsync`; CAR:1332 `ApplyInheritedAccessPermissionAsync`; RTR:359 document access column. Op: create.
- Inputs: row's own `sprk_accesspermission`, its filing lookups, each parent's value + chain, the document's own-record column.
- Verdict: PURE for `DecideDocument`, `ChildAccessPermission`, `RootAccessPermission`; parent resolution (PL:624 `ResolveAsync`) is PURE+facts (per parent id: table, `sprk_accesspermission`, its parents).
- Refusal: none; cannot-decide -> nothing written, never Restricted (RCS:1148-1151).
- Tests: DM `ChildAccessPermission/InheritedAccessPermissionStampTests.cs:38,:56,:72,:84,:102`; SEAM `RecordCreationServiceMappingSeamTests.RestrictedSource.cs:58-208`.

**Row 8 - I-4 SPE container** (document): `Infrastructure/Dataverse/RecordContainerResolver.cs`. No `sprk_containerid` step located in the service create path for a document; root `sprk_containerid` is table-owned (RTR:82, row 1). Not searched further.

**Row 9 - I-5 search index**
- Tables: matter (RTR:216), project (RTR:245), event (RTR:300), document (RTR:355).
- Owner: RTR:783 `OwnsSearchIndex`; RTR:812/:840 `WithoutSearchIndex`; RTR:904 `DropSearchIndexFromUpdate`; RCS:889 step 8 no-op; RCS:1761 `LogDroppedSearchIndex`. Op: both.
- Inputs: payload keys. Verdict: PURE (it is a drop and a log, never a Reject). Refusal: none.
- Tests: DM `RecordOwnership/SearchIndexDefaultTests.cs:117,:148,:163,:176,:187,:196`; ARCH `SearchIndexDropGuardTests.cs`; UD `RecordTableRulesTests.cs:371`.

**Row 10 - record number**
- Present in code: autonumber column refused in a caller's payload (RCS:2309); a system principal MAY name it (no retry then, RCS:237); platform number retried on alternate-key duplicate (RCS:238-262, `MaxNumberAttempts`); `WarnIfNumberMissingAsync` RCS:2705. Tables: matter (RTR:201), project (RTR:234), event (RTR:304).
- NOT located: a "non-empty" check, a "unique in batch" check, or a `MAT-/PRJ-/EVT-` shape check.
- Verdict: existing duplicate handling NOT-PURE (DB alternate key). Refusal: caller BlockedColumn 403; exhausted retry Conflict 409 `record_number_unavailable` (RCS:253; RCR:104).
- Tests: UD `RecordTableRulesTests.cs:149,:163`; SEAM `RecordCreationServicePipelineSeamTests.cs:182,:213`.

**Row 11 - for-person and server defaults**
- Declared (RTR:202-209 matter, :235-242 project, :305-312 event, :479-480 communication; work assignment copy default :269-276 is the only one `CopiedDefaultsFor` RTR:713 applies). The service does NOT fill them for the 7 tables: step 9 says "for person and table defaults stay with the adapters" (RCS:940-943).
- Owner (filling): RCS.Map:1775 `WithCopiedDefaults`; :1723 `PostMappingDefaultValues`; `Services/Dataverse/AssignedToDefaults.cs:79` `ApplyAsync` (reads parent), :125 `ResponsibleContactOf` (pure over a parent row).
- Verdict: declarations PURE; filling NOT-PURE (caller identity for the chat default; parent read). Refusal: invalid default -> ArgumentException (RCS.Map:1731-1755).
- Tests: SEAM `RecordCreationServiceMappingSeamTests.PostMappingDefaults.cs:35,:50,:66`.

**Row 12 - I-12 Assigned-To grants** (matter, project): RCS:2504 `GrantAssignedAccessAsync` from `AfterCreateAsync`; roots only, deferred while isolation is incomplete. Post-create, writes grants. NOT-PURE. Never thrown. Tests: DM `ExternalAccess/AssignedAccessCreateGrantJobTests.cs`, `AssignedAccessWriterTriggerTests.cs`, `AssignedAccessGrantorTests.cs`.

**Row 13 - I-7 membership** (matter, project): `Services/Ai/Membership/MembershipReconciliationJob.cs`. A job, not a row check. Not searched further.

**Row 14 - I-20/I-24 invoice family**: none of the 7 tables. `InvoiceFamilyRule` RTR:99, registered at RTR:344, :381, :444-465 on invoice-family tables only. N/A. Tests: UD `RecordCreation/RecordTableRulesInvoiceFamilyRuleTests.cs`.

**Row 15 - unfiled communication keeps creator**
- Decides: `OwnershipException` `UnfiledCommunicationKeepsCreator` (RTR:481-488, field RTR:1349). The service REFUSES a communication with no ownership parent (it never creates one). Update/ingest side: `DirectMessageOwnerStep` (`Services/Communication/Access/DirectMessageOwnerStep.cs:194` `UnfiledOwnershipFor`); resolver `UnfiledOwnership.KeepCreator` ROR:3022.
- Owner: RCS:1375-1381 `DecideOwnerAsync`. Op: create (refusal); update/re-file (Direct routing).
- Inputs: `OwnedChildWrite.ParentsOf(table,item)` (row lookups). Verdict: refusal PURE; Direct-team routing NOT-PURE.
- Refusal: OwnerUnresolved 409 `record_creation.ownership_exception` (RCS:1377; RCR:95).
- Tests: SEAM `RecordCreationServicePipelineSeamTests.cs:413`; DM `RecordOwnership/CrossSurfaceOwnerTests.cs:228`; UD `Communication/DirectMessageOwnerStepTests.cs`; ARCH `DirectMessageOwnerStepGuardTests.cs`.

**Row 16 - signals / gate / notification effects**: not write invariants; not searched.

**Row 17 - `sprk_organization`**: not in `RecordTableRules.All` (no entry in RTR:188-560; `Find` RTR:566 returns null). A create through the service is refused at RCS:190: Invalid 400 `record_creation.table_unsupported` (RCR:72). Only the standing-grant `AccessColumns` entry exists (PL:1310). No row check exists. Tests: ARCH `RecordTableRulesRegistryGuardTests.cs:58,:102`.

## Group B - NEW (not in the contract table)

Format: id - what it decides | tables | owner file:line | op | inputs | verdict | refusal | tests

- **NEW-1** Table admission (table has a rule and generic create is not refused) | all 7 (organization fails) | RCS:190; RTR:566 `Find`; RTR:1383 `GenericCreateRefused` | create | table name | PURE | Invalid 400 `record_creation.table_unsupported` (RCS:192) | SEAM `RecordCreationServicePipelineSeamTests.WriterOnlyTables.cs:34,:68`; ARCH `RecordTableRulesRegistryGuardTests.cs`.
- **NEW-2** Request-shape guards (adapter defects): system principal needs mapped payload / no Mapping / no references; reference columns only the table's `OptionalReferenceLookups` (matter `sprk_mattertype`,`sprk_practicearea` RTR:219; project `sprk_projecttype_ref` RTR:248); post-mapping defaults may not target protected/pair columns; secure-from-creation only project/work assignment and caller only | matter, project, all | RCS:155-176; RCS.Map:1697, :1723; `RecordCreationService.RouteAuthorized.cs:74`; `RecordCreationService.SecureFromCreation.cs:39` | create | request object | PURE (request shape, not row) | ArgumentException, not a ProblemDetails | SEAM `RecordCreationServiceReferenceLookupSeamTests.cs`; `...MappingSeamTests.PostMappingDefaults.cs:183`.
- **NEW-3** BFF-owned communication columns (participants, thread lookup, internal-only flag) refused for every identity and path | communication | PL:749 code, PL:799 `BffOwnedCommunicationColumnIn`, PL:815 `RefuseBffOwnedCommunicationColumn`; called RCS:455, RCS:2323; update RTR:599 `RefuseFixedAfterCreateColumns` | both | column names | PURE | BlockedColumn 403; `sdap.access.communication_bff_column_server_only` | DM `ChildAccessPermission/CommunicationBffOwnedColumnRefusalTests.cs:107,:125,:182`; SEAM `RecordCreationServiceMappingSeamTests.PrivateContextColumns.cs:34`.
- **NEW-4** Server-set filing lookup is never mapped/filled and is refused as caller's own at step 5 (K-2) | project, event, communication, document | RCS.Map:196 `ServerSetFilingColumn`, :220 `ServerSetRootFilingLookups`, :232 `ServerSetFilingRefused`; RCS:525 | create (caller) | `ServerSetLookupColumns` on the request + row lookups | PURE over request flags | `record_creation.server_set_filing_lookup` (RCR:111) | SEAM `RecordCreationServiceMappingSeamTests.cs:401`.
- **NEW-5** System-principal limits: a system create of a project filed under any record is refused; a table with pre-write rules is refused for a system principal (none of the 7 has any) | project | RCS:784-791; RCS:2219-2223 | create | table + whether the item files under a record | PURE | Forbidden 403 `record_creation.system_principal_unsupported` (RCR:92) | SEAM `RecordCreationServiceSecureRootSeamTests.cs:228,:247`.
- **NEW-6** Optional reference lookups the caller may not use are dropped with a warning | matter, project | RCS.Map:1966 `DropUnusableReferencesAsync` (RCS:505) | create (caller) | caller AppendTo/Read per reference | NOT-PURE (caller privileges) | warning only | SEAM `RecordCreationServiceReferenceLookupSeamTests.cs`.
- **NEW-7** Type-only regarding pair: caller path fills from the one agreeing lookup or clears; system path clears | event, communication, document, project (`PairNamesAParentOnItsOwn` SRI:580) | RCS:1903 `CompleteTypeOnlyRegardingPairAsync` (caller); RCS:678 `IsTypeOnlyRegardingPair`/`WithoutRegardingPair` (system) | create | row lookups + pair; caller path reads catalog/metadata as caller | system variant PURE; caller variant NOT-PURE | warning `RegardingTypeCleared` (RCS:682) | SEAM `RecordCreationServiceMappingSeamTests.RegardingTypeOnly.cs:83-240`.
- **NEW-8** Sent regarding record URL must name the record the pair names, stored canonical | event, communication, document | RCS:747 -> OCW:1761 `KeepRegardingRecordUrlAsync` | create, update | pair columns, caller reads of the row/catalog | NOT-PURE | Invalid (`RegardingPairWrite.RecordUrlMismatchCode`) | SEAM `RecordCreationServiceMappingSeamTests.RegardingRecordUrl.cs`; UD `RegardingRecordUrlDecisionTests.cs`.
- **NEW-9** Step 5 caller checks on the merged payload: Create/Append privilege, AppendTo on every record named, no field-secured column; route-authorized lookups Read-as-caller | all service-created tables, caller only | `Services/Dataverse/CallerWriteAuthorization.cs:48` `CheckCallerMayCreateAsync`, :405 `CheckCallerMayAppendToAsync`; RCS.Map:1471 `CheckMergedPayloadAsync`; RouteAuthorized.cs:131 | create | caller system user id, `RetrievePrincipalAccess`, field security | NOT-PURE | `CallerCheckRefused`: uniform 404 / 403 / upstream | SEAM `RecordCreationServiceMappingSeamTests.cs:323,:340,:368`.
- **NEW-10** Pre-write rules: none registered for the 7 tables (invoice family only) | none | RCS:2214 `RunPreWriteRulesAsync`; RTR:99 | create | - | N/A | - | SEAM `RecordCreationServicePreWriteRuleSeamTests.cs`.
- **NEW-11** Secure-from-creation delegation gate (Write + Share on a record the Secure team owns) | project | `RecordCreationService.SecureFromCreation.cs` `SecureFromCreationGateAsync` | create (caller) | caller privileges | NOT-PURE | Forbidden 403 | DM `ExternalAccess/SecureRootInheritanceWriterTests.SecureFromCreation.cs`.
- **NEW-12** `OwnerDecided` secure-owner post-checks: a Secure owner on a table that inherits (project) or on a non-reparentable table (matter; `IsReparentableChild` ROR:2677 excludes secure roots; event/communication/document are reparentable) is refused | project, matter | RCS:1495-1531; ROR:2677, :2663 | create | resolver answer + table | PURE given the resolver's answer | OwnerUnresolved 409 `record_owner_no_source` (RCS:1740-1741) | DM `RecordOwnership/SecureChildOwnershipAiToolTests.ChatPlatformTables.cs:221,:269`.
- **NEW-13** Creator person stamp (`sprk_createdbyperson`): roots matter, project, work assignment (`Services/Dataverse/RecordCreatorPerson.cs:72`); child tables incl. document, event, communication (`StampedChildTables`, same file); payload naming it is refused (row 1) | matter, project, event, communication, document | RCS:1781 `OwnedCreateFields` -> `owner.StampCreatorOn`; RCS:1799 `IsolatedCreateFields`; RecordCreatorPerson.cs:144 `IsStamped`, :186 `NamesColumn` | create | requester person (`RecordRequester`; ROR:2788 `ResolveRequesterAsync` reads systemuser by oid) | NOT-PURE (caller identity + one read) | none; omitted when unresolved (ROR:2810) | DM `CreatorPerson/RecordCreatorPersonStampTests.cs:56,:79`.
- **NEW-14** Owner bind into payload: `ownerid@odata.bind=/teams(id)` replaces any spelling in the payload | all service-created | RCS:1781, :1823 `PutServerValue` | create | resolver answer | PURE over the answer | - | SEAM `RecordCreationServicePipelineSeamTests.cs:147,:182`.
- **NEW-15** Check fault = fail closed | all | RCS:210-218 | create | - | - | Unavailable 503 `record_creation.check_failed` (RCR:75) | SEAM `RecordCreationServicePipelineSeamTests.PrincipalFailure.cs`.
- **NEW-16** Step 1 principal resolution (WhoAmI under the caller token) | all, caller | RCS:343-375 (`CallerWriteAuthorization.WhoAmIAsync`) | create | caller token | NOT-PURE | PrincipalUnresolved 403 (RCS:356) or Upstream | SEAM `RecordCreationServicePipelineSeamTests.PrincipalFailure.cs`, `.cs:239`.
- **NEW-17** Post-create steps (never thrown): isolated-create completion and row removal if the creator cannot be shared; I-1 restamp; I-16 refresh; sharee mirror | per table | RCS:2376-2500 `AfterCreateAsync`; `CoreAncestorRestamper.AfterWriteAsync` | create | writes | NOT-PURE | removal -> Undecided 500 with `sdap.inherit.*` code | SEAM `RecordCreationServiceSecureRootSeamTests.cs:112`; DM `CoreAncestorStamping/*`.
- **NEW-18** Contact identity binding rules (one contact per Entra oid, doc I-10) live in the identity create/bind path, not in `RecordCreationService` | contact | `Infrastructure/ExternalAccess/ContactIdentityBinder.cs`, `ContactBindingDecision` (not read in detail); `AccessColumns` PL:1290 | identity bind | - | not assessed | - | `tests/integration/auth/UnifiedAccessControl/IdentityBinding/ContactBindingDecisionTests.cs`.

## Group C - update-side checks on the 7 tables

Update entry points found: `CRE:818` `UpdateAsync` (browser PATCH, event and communication filing routes) -> `OCW:2344` `RefileAsync`, `OCW:2602` `PlainUpdateAsync`; generic app-only writers (`Services/Dataverse/DataverseUpdateHandler.cs:118,:130`; `Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs:213,:225`; `Services/Ai/Handlers/DataverseUpdateRecordHandler.cs:206,:332`; `Api/FieldMappings/FieldMappingEndpoints.cs:1654,:1674,:2440`; `Services/Ai/WorkProductRecordPersister.cs:179`). `RecordCreationService` has no update method (Repair: `RecordCreationService.Repair.cs`).

- **U1** Filing-only body shape (event and communication filing routes) | event, communication | CRE `FilingShapeProblem`/`CommunicationFilingShapeProblem` (CRE:~826) | body keys | PURE | route 400.
- **U2** Fixed-after-create columns (Signal/Decision Record core pair only, RTR:528,:537) plus BFF-owned communication columns | communication (other six: none) | RTR:599 `RefuseFixedAfterCreateColumns` (CRE:847; OCW:2362; DataverseUpdateHandler:130; UpdateRecordActionCore:225) | column names | PURE | CRE: 403 `child_record.denied` (CRE:849-851); `record_update.fixed_after_create` (RTR:575) | DM `ChildAccessPermission/CommunicationBffOwnedColumnRefusalTests.cs:125`.
- **U3** Writer-only table/columns on update | none of the 7 | RTR `RefuseWriterOnlyTableUpdate`, `RefuseWriterOnlyColumns` (RTR:658; CRE:857,:863; OCW:2368,:2374) | N/A | `record_update.changed_only_by_its_writer`.
- **U4** Server-owned / creator-person columns on update | all 7 where routed | CRE:916 (`OwnedChildWrite.ServerOwnedColumns` OCW:75; `RecordCreatorPerson.NamesColumn`) | mapped column names | PURE | 403 `child_record.denied` "Column 'x' is set by the server" (CRE:919-921) | `tests/integration/contract/Api/Records/ChildRecordCreateRefusalContractTests.cs:57`.
- **U5** Search-index columns dropped on update | matter, project, event, document | RTR:904,:918 `DropSearchIndexFromUpdate`; CRE:904 | body | PURE | none; emptied body -> 204 (CRE:908-911) | ARCH `SearchIndexDropGuardTests.cs`.
- **U6** Regarding pair kept whole and in step (045b) | event, communication, document, project | OCW:1048 `KeepRegardingPairWholeAsync` (CRE:927) | stored row read as caller, catalog | NOT-PURE | 400 / 404 / 403 / caller failure (CRE:929-946) | UD `RegardingPairUpdatePlannerTests.cs`.
- **U7** Private-message write guard | communication | `Services/Communication/Access/PrivateMessageWriteGuard.cs:104` `RefuseUpdateAsync`; OCW:2395 | stored row (app-only read) | NOT-PURE (read); decision PURE+facts (private flag, thread type) | 409 `sdap.communication.private.not_fileable` (ROR:2107); 503 check_unavailable | DM `Communication/PrivateMessageGenericUpdateGuardTests.cs`; ARCH `PrivateMessageWriteGuardCensusTests.cs`; DM `RecordOwnership/RefileWriterBindShapeTests.cs:153,:170`.
- **U8** Re-file: caller AppendTo on new parents and on a moved pair; reparentable child -> `ReparentAsync` (owner re-derived and written separately, secure-exit F3, thread, mirror); root (matter, project) -> `IsOwnershipParent` branch, secure-owner refusal | event, communication, document; matter, project | OCW:2344 `RefileAsync` (:2444 AppendTo, :2457 root owner, :2486 `ReparentAsync`); ROR:3090 | caller privileges, stored parents, parent facts | NOT-PURE | Denied/404, Forbidden 403, OwnerRefusal 409, SecureFilingRefused (CRE:978-990) | DM `RecordOwnership/DocumentRefileCoreTests.cs:196,:229,:247,:284`; `RefileWriterBindShapeTests.cs:94,:109,:123`.
- **U9** Secure re-file check (access record and flag never written; parents' flags read; unreadable and none secure -> refuse) | project | SRI:851 `CheckRefileAsync` via `Services/Access/SecureRootFilingGate.cs:84` | writes, parent reads | named-column part PURE; parent read NOT-PURE | `sdap.access.secure_flag_transition_only`; `record_owner_parent_undetermined` | DM `ExternalAccess/SecureRootInheritanceWriterTests.ProjectFiling.cs`.
- **U10** Generic app-only writers: `RefuseAppOnlyWrite` (all access columns, secure-root columns, owner/creator columns, Assigned-To for playbook) | all 7 (organization/contact via `AccessColumns`) | PL:1498; DataverseUpdateHandler:118; UpdateRecordActionCore:213; FieldMappingEndpoints:1654,:2440; DocumentProfileOutputMapper:133; EmailDocumentFilingMirror:1435 | table, column names, `WriteIdentity` | PURE | `sdap.access.*_server_only` codes (PL:666-937) | DM `ChildAccessPermission/AccessTableAppOnlyWriterTests.cs:283,:301`; `AccessColumnPushTargetTests.cs:74`.
- **U11** Restamp after write (I-1) and I-16 refresh | event, communication, document | CRE:1010 `AfterWriteAsync` | writes | NOT-PURE | none | DM `CoreAncestorStamping/RefilePathRestampTests.cs`, `EventRefileRestampRouteTests.cs`, `DocumentRefileRestampRouteTests.cs`.
- **U12** Invoice-family locked-write checks | none of the 7 | OCW:2381; `InvoiceFamilyLockedWrite.cs` | N/A.

## Not located / not covered

- `PlanRepairAsync` (contract §6): no such method in `src/` (grep). Repair is `RecordCreationService.Repair.cs` (`RepairAsync`).
- Any `MAT-/PRJ-/EVT-` shape check, non-empty number check, batch-uniqueness check (contract row 10): none in current code.
- A create-time "Access Permission below floor -> reject" (contract row 7): none on create; the 409 `sdap.access.access_follows_parent` sits in the cascade/unsecure path.
- Derivation of `sprk_regarding{core}` from the ADR-024 pair for a direct-core row (contract row 4, field-mapping constraint 5): not located (`ClassifyStampSource` returns DirectRootLink/None -> no plan, CAR:489).
- Registry implementations: `src/server/shared/Spaarke.Dataverse/Invariants/` holds only the types (`IRecordInvariantRegistry.cs`, `RowInvariants.cs`, `ReferenceSnapshot.cs`, `InvariantPrincipal.cs`); no `IRowCheck`/`IRowDerivation` implementation exists in `src/`.
- Not read in detail: `ContactIdentityBinder`/`ContactBindingDecision`, `RecordContainerResolver`, `MembershipReconciliationJob`, `RecordCreationService.Repair.cs` internals, `SecureChildReconciler`, `RecordReparent`. Test lines cited are representative first matches, not exhaustive.
