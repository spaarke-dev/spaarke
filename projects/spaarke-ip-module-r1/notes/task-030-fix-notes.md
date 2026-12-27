# Task 030 fix: uac-r2 review findings (2026-12-09)

Branch `ip-r1/task-030-fix` (worktree `C:\wt\ip030f`), cut from `9e3955e9f4` (`work/spaarke-ip-module-r1`, task 030 merged).
The first commit, `59969ed87a`, merges `origin/master` (with #3995). It is not part of the fix.

**Fix-diff range (for uac-r2):** `git diff 59969ed87a ip-r1/task-030-fix` (or `git log 59969ed87a..ip-r1/task-030-fix`). The range includes this notes commit.

| Commit | Finding |
|---|---|
| `611d1d4d28` | F1: external visibility through the family lookup |
| `8c84368b88` | F2: stamp-column reads without a probe, plus the ArchTest guard |
| `2428a6a6d2` | F3: storage walk reaching a family returns an explicit 409 |
| `e616e2782a` | K1: the right's access columns |
| `3b70af38bf` | Task 031 entry conditions (POML) |
| `e096580e7b` | F3 follow-up: the pair-parity test expects the IP refusal for a family link |

## F1: rows filed under an IP family never reach external callers

**Before.** A to-do filed under a matter and an IP family dropped the family lookup in `LiveParentLookupsOf`, because the family is a root. The row was then judged by the matter alone. It was listed in the SPA and shared to the External team.

**After.**
- `SecureChildLineage.IsNonGrantRoot` (`Services/Access/SecureChildLineage.cs:436`) is the one predicate for the IP family.
- `ExternalMultiRootRule.LiveParentLookupsOf` (`Infrastructure/ExternalAccess/ExternalMultiRootRule.cs:252`) keeps lookups to a non-grant root. The family is a terminal start, so `ExternalDataService.GetLiveParentRootsAsync` holds it as undetermined, and the row is withheld.
- `ExternalVisibility.OwnVerdictsAsync` (`Infrastructure/ExternalAccess/ExternalVisibility.cs:475-482`) handles the family row itself and any family it reaches. It answers Hidden/NeverExternal, adds the family to `EffectivelySecureRoots`, and never reads the family's flags (K3).

**Tests.**
- `ExternalVisibilityTests`:
  - `ATodoFiledUnderAMatterAndAnOrdinaryIpFamily_IsHidden_AndReachesAnEffectivelySecureRoot`
  - `AnIpFamilyRowAsked_IsHidden_WhateverItsFlags`
  - `ATodoFiledUnderAMatterOnly_StaysVisible_BesideOneUnderAFamily`
- `ExternalLiveParentReadTests.ATodoAlsoFiledDirectlyUnderAnIpFamily_IsWithheld_AndOneUnderTheMatterAlone_IsListed`. The past-the-bound test's lookup count was updated.
- `ExternalTeamShareTests`: a Hidden/NeverExternal row is never shared.
- $select pins gained `_sprk_regardingipfamily_value` in `ExternalMessageEndpointsTests`, `ExternalNotificationFeedTests` and `ExternalRootEventReadTests`.

**Fail before the fix:** 6.

## F2: stamp-column reads select only the columns the table has

**Before.** Two reads named every column in `CoreAncestorLookups`, including `sprk_regardingipfamily`, which the table does not carry:
- `GateDecisionRecordSharing.FindGateRecordsAsync`, on `sprk_decisionrecord`. The query faulted in every environment. The fault was logged and swallowed, so gate records silently stopped being shared and re-owned.
- `OwnedChildWrite.PairAgreementColumns`, read by `AppOnlyReaders`. It answered 500 for a Decision Record or Signal pair update.

**After.**
- `GateDecisionRecordSharing` (`Services/Signals/GateDecisionRecordSharing.cs:1076-1079`) takes an optional `CoreAncestorResolver`, which is an already-registered, unconditional singleton. The read probes `sprk_decisionrecord` and selects only the stamp columns that are present. With no probe it throws, so nothing is read or re-owned (fail closed). DI is unchanged.
- `RecordFamilyEdges.StampColumnsDeclaredOn(table)` (`Services/Dataverse/RecordFamilyEdges.cs:197`) gives the stamp columns declared on a table. These are Stamp edges, pinned to Entity.xml. `OwnedChildWrite.PairAgreementColumns` (`Services/Dataverse/OwnedChildWrite.cs:2116`) uses it.
  - **Judgment call:** this is a declared list, not a live probe. `AppOnlyReaders` is static, and its three callers (FieldMappingEndpoints, UpdateRecordActionCore, DataverseUpdateHandler) have no `CoreAncestorResolver`.
- **Audit of every other `CoreAncestorLookups` use:**
  - In-memory, membership or host-filtered (no change): IncomingAssociationResolver, CoreAncestorRestamper, StampReconciliationJob, NotificationRecipientAccess (probed), TodoAssigneeOwnerReconciliationJob, Repair, RecordCreationService, SignalSuppressionService.
  - Full-list selects on tables that carry all five stamps (now allowlisted in the guard): `CoreAncestorResolver.StandardRootColumns`, `AssignTaskNotifier.FilingColumns` (sprk_event), `PersonalToDoAssignee.FilingColumns` (sprk_todo) and `CoreAncestorRestamper.ChildColumns` (host-filtered on return).
- **Guard:** `tests/Spaarke.ArchTests/CoreAncestorLookupsSelectGuardTests.cs`.
  - The rule: no statement takes the whole list into a query or a column list without a `Where(... .Contains)` probe filter.
  - It has must-fire and must-not-fire controls and an allowlist where each entry carries a reason and an ADR-034 citation.
  - A stale allowlist entry fails the guard. The maintenance procedure is in the file's remarks.
  - Shown firing on the old code: 1 failure naming both sites.

**Tests.**
- `GateDecisionRecordSharingTests`:
  - The test world now faults on a column that `sprk_decisionrecord` lacks.
  - `Filing_ADecisionRecordWithoutTheIpFamilyStamp_IsReowned_AndTheGateReadNamesOnlyItsOwnStampColumns`
  - `WithNoColumnProbe_TheGateReadFailsClosed_NothingIsReowned_AndItIsLogged`
- `RegardingPairUpdatePlannerTests`:
  - `TheAgreementColumns_OfADecisionRecordOrSignal_HoldNoIpFamilyStamp_ButTheirFourCoreStamps`
  - `TheAgreementColumns_OfAnActivityTable_HoldEveryStamp`
  - `TheAppOnlyRowRead_OfADecisionRecordOrSignal_NamesNoIpFamilyColumn`
- Three compositions of the gate sharing now pass the probe: DirectMessageParticipantShares, SecureChildShareReconciliationJobDirectPass and SecureChildOwnershipAiTool.ChildRecordRoutes.

**Fail before the fix:** 29.

## F3: a storage walk that reaches an IP family is refused explicitly

**Before.** A family that is not secure let a to-do, event, right or link row resolve to its business-unit container. An inbound email resolved to the archive container. Where IP content is stored is task 032's decision.

**After.**
- `RecordContainerResolver` has a new code, `IpStorageNotDecidedCode = "container_ip_storage_not_decided"` (`Infrastructure/Dataverse/RecordContainerResolver.cs:696`). It follows the resolver's underscore code style and returns 409 through `SdapProblemException`.
- The resolver refuses in two places:
  - A family asked about directly, before any read (`:304`).
  - Any walk hop onto a family (`:829`), before the family is read. This covers a direct link, the family stamp and a right.
- The class doc lists the new code.
- `IncomingCommunicationProcessor.IsPermanentContainerRefusal` (`Services/Communication/IncomingCommunicationProcessor.cs:1527`) counts the code as permanent. An inbound email filed under a family is skipped (the record is kept, the content withheld) instead of being retried forever.
  - This is one line outside the resolver. It is needed so the new code does not turn into a retry loop.
- The change is minimal and sits on #3995's version. It does not touch the #3980 container-column logic.

**Tests** (`ChildRecordContainerResolutionTests`).
- The test world now knows the IP tables. The family and the right are securable, and neither has `sprk_containerid`, as on live.
- `IpFamilyRooted_FailsClosed` asserts the new code and 409 over every IP-rooted stamp source (8 rows). The right is not secure, and the family is never read.
- `ARecordUnderANonSecureIpFamily_IsRefused_IpStorageNotDecided` (to-do, event). The business unit is never read.
- `AnIpFamilyOrRight_AskedDirectly_IsRefused_IpStorageNotDecided`
- `ACommunicationUnderAnIpFamily_IsRefused_AndThatIsPermanentForTheInboundProcessor`
- `ATodoUnderAMatterOnly_StillResolvesTheMattersContainer` (unchanged behaviour)

**Fail before the fix:** 11 with the old resolver, and 1 more with the old permanent set.

## K1: a right's access columns are Spaarke's

**Before.** On `sprk_ipright`, `sprk_issecure`, `sprk_accesspermission` and `sprk_securitybu` could be written by a caller's create and by every generic update.

**After.**
- `RecordTableRules.Ip.cs:80-95`: the three columns the right carries are now in `TableServerOwnedColumns` (refused on create, never mapped) and in `FixedAfterCreateColumns` (refused on every generic update). The fourth access column, `sprk_accessinheritance`, does not exist on the right.
- The right is a child, so the root kind's update refusal does not cover it.

**Tests** (`IpWritePathFoundationTests`).
- `ARightsAccessColumn_IsRefusedInACallersCreate` (4 cases)
- `ARightsAccessColumn_IsRefusedOnAGenericUpdate` (4 forms)
- `ARightsAccessColumns_AreNeverMapped_AndItsTitleStaysOpen` (must-not-fire on the title)

**Fail before the fix:** 9.

## Task 031

`tasks/031-ethical-walls-external-grants.poml` gains five acceptance criteria titled "Entry conditions from uac-r2 review of 030, 2026-12-09": K1 (verify), K2 (document the move's after-re-file window), DEF-12, DEF-15, and the census move to GuardedPrivileges after task 046.

## Results

**Build.** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.

**Targeted tests** (Sprk.Bff.Api.Tests). The filter covered Ip, RecordCreation, RecordTableRules, External*, GateDecisionRecord, OwnedChildWrite, CoreAncestor, RecordContainerResolver, ChildRecordContainerResolution, IncomingAssociation, IncomingCommunication, RegardingPair, SecureChild and DirectMessage. It ran in 6 m 55 s. The Ip filter is a substring match, so the run covered most of the suite.
- 18711 passed, 10 skipped, 5 failed.
- All 5 failures were `RegardingPairResolverParityTests.ATypedLinkAndAPairNamingAnother_*` on the `sprk_regardingipfamily` link. That test expected a family link to be held (`container_ancestor_unverifiable`); after F3 it refuses with the IP code. The test was updated in commit `e096580e7b`, and the re-run (RegardingPairResolverParity + DanglingRegardingPair) passed 245 of 245.

**ArchTests.** 3131 passed and 3 failed. The 3 failures are only the known DEF-4 / DEF-13 ones:
- ISS-039 seed columns
- the Core User linking ratchet
- the 022b `sprk_accesspermission` tables guard

The new `CoreAncestorLookupsSelectGuardTests` passes 3 of 3.

**Publish size.** Measured against a fresh master (`origin/master` 65b3ded007) in a short-path worktree. Both builds were `dotnet publish -c Release` and `Compress-Archive`, with 186 files each.
- master: 44,267,529 bytes
- this branch: 44,331,367 bytes
- delta: **+63,838 bytes (+0.06 MB)**

This delta covers the whole branch, including task 030 and the earlier IP waves, not only the fix. The baseline worktree was removed with `Remove-WorktreeSafe.ps1`.

**Adversarial self-check of the fix diff.**
- GateDecisionRecordSharing's probe comes from the `CoreAncestorResolver` singleton. `AddDataverseMetadataServices` registers it unconditionally (Program.cs:89) and AnalysisServicesModule registers it again, so production never takes the fail-closed path.
- Every caller of the container resolver passes the new 409 through as a ProblemDetails. The only callers that branch on a code are IncomingCommunicationProcessor (updated) and the NDA intake (service-request codes only).
- A to-do under a secure matter and a family refuses with the IP code, whatever order the hops come in. That is the intended fail-closed answer.
- No typed IP writer goes through the generic update that K1 now refuses.

## C1 and C2: documents read their IP links (uac-r2 approval conditions, 2026-12-09)

Range `a9e19e7341..HEAD` on `ip-r1/task-030-c1`. C2 (the refusal code named in the document derivation) landed in `a9e19e7341`; this section covers C1 and the C2 test.

**The defect.** `Spaarke.Dataverse.DocumentLinkFields` had no `sprk_relatedipfamily` / `sprk_relatedipright`, so every consumer derived from it ignored them. A document with `sprk_relatedmatter` = M (M externally granted) and `sprk_relatedipfamily` = F stayed visible to M's external members and was stored in M's container.

**The fix.** Both links joined the vocabulary (`src/server/shared/Spaarke.Dataverse/Models.cs:755-764`), appended LAST so no existing order changes (the document's primary order, the derivation's primary container). SchemaNames `sprk_RelatedIPFamily` / `sprk_RelatedIPRight` are the ones `scripts/Set-IpRegardingSchema.ps1` created (task 015, `-Verify` PASS on dev). They were not re-read live in this round: the Dataverse MCP describe was refused.

### Consumers, one by one

Changed behaviour (through the vocabulary, no code change unless named):
- **External visibility and reads** (`SecureChildLineage.cs:281` derives the document's lineage from the vocabulary). The family is a non-grant root, the right an intermediate under it: `ExternalVisibility` marks the document Hidden/NeverExternal (an External team share is revoked), and `ExternalDataService` selects `_sprk_relatedipfamily_value` / `_sprk_relatedipright_value` as live parents and withholds the row (list and single check). `ExternalAccessModule.cs:46-49`: comment only (the IP links are no grant roots, so `DocumentRelatedRootTwins` maps them to nothing on purpose).
- **Document storage derivation** (`RecordContainerResolver.DocumentPointer.cs:673-677`, doc only). Each IP link resolves through the resolver, which refuses a family (and a right, through its family) with `container_ip_storage_not_decided`. The refusal wins over any other link: `Undecided`, `RefusalCode` set (C2). The interim pointer rule (`:1377-1378`) is unchanged: an IP link never matches a pointer, so it can only leave one unhonoured. `RefusalCode` doc (`:1460-1461`) names the IP code. `CommunicationService.cs:4657` (archive placement) takes the Undecided answer as Skip.
- **Stamp derivation through a document** (`CoreAncestorResolver.cs:222-229`, CODE CHANGE). `IntermediateRootColumns["sprk_document"]` now includes `sprk_relatedipfamily` -> `sprk_ipfamily`, as the communication's family stamp already did. Reason: the storage resolver FOLLOWS a document's family link, so a child's family copy must be derived from it, or a to-do under such a document refuses `container_ancestor_stale` forever (`CoreAncestorStampTopologyLockstepTests` caught it). The right stays out (an intermediate). TypeScript mirror `PolymorphicResolverService.ts:1004-1006, 1064` changed in lockstep (C# parity test passes; the TS selection is metadata-probed, so environments without the column keep working).
- **Form library** `src/client/webresources/js/sprk_accesspermission_inherited.js:126-127`: the document's `PARENT_LOOKUPS` gained both IP links (`ParentLineageTests.FormLibraryParentLookups_MatchTheServerMap`). Not deployed.
- **Field-mapping migration script** `scripts/Set-FieldMappingRuleSyncMode.ps1:142`: the document's filing columns gained both IP links (`SyncModeMigrationClassDataTests`, `RecordFamilyEdges.All` grew the two edges).
- **Direct message ownership** (`DirectMessageOwnerStep.cs:1001`): the family and the right are ownership parents, so a content document also filed under one keeps its owner.
- **Email attachment add** (`EmailAttachmentAddPlanner.cs:1014`): a document filed only under an IP record is now "filed", not "unfiled" (fail closed).
- **NDA intake** (`NdaIntakeHarness.cs:422`): an IP link on a draft holds it. **Email-document mapping targets** (`EmailDocumentMappingTargets.cs:55`): IP links are refused as mapping targets.
- **Compose copy-forward** (`ComposeService.cs:101-103` comment; `DocumentLinkFieldMap.cs:80`): a copy of IP-filed content stays filed under the family (never external, container undecided). Dropping the link would leave the copy decided by its matter alone.

Unchanged on purpose (explicit exclusion, comment added):
- **Email-document filing mirror** (`EmailDocumentFilingMirror.cs:175-177`): IP links are READ as filing (such a document is filed on its own and never follows C), never WRITTEN (`EmailDocumentFilingMap.OwnedColumns` names no IP column).
- **Attachment association rung** (`AttachmentDocumentAssociationRung.cs:224-227`): `RegardingFieldMap` has no IP entry, so an IP record is never suggested from a document. Whether it should be is task 032.
- **Search parent authorization** (`DocumentIndexParentResolver.cs:89-91`): excluded by its type filter; search authorizes no IP parent yet (task 031/032).
- **Invoice links** (`InvoiceSubmissionService.cs:470`), `DocumentAssociationMap` / `EmailDocumentFilingMap` (explicit lists in `Models.cs`): unaffected.

### Tests (each fails on the old `Models.cs`)

- `ChildRecordContainerResolutionTests.IpDocumentLinks.cs` (new): the derivation is Undecided with the IP code for each IP column beside a secure matter, an ordinary matter, or alone (C2 test); a matter-only document still gets the matter's container (must-not-fire); a to-do under a family-filed document is stale and re-stamped without its family copy and refused with the IP code with it; a to-do under a right-filed document is refused; a pin on the resolver, stamp and search-parent projections.
- `ExternalVisibilityTests`: matter + family and matter + right are Hidden/NeverExternal; matter only stays visible.
- `ExternalLiveParentReadTests`: the list withholds matter + family / right and lists matter only; the single check withholds.
- `AttachmentDocumentAssociationRungTests`, `EmailDocumentFilingMirrorFollowsTests`, `DirectMessageOwnerStepTests`, `EmailAttachmentAddPlannerUnfiledRuleTests`: the consumer pins above.
- Pins updated: `DocumentLinkFieldsTests` (19 entries), `DocumentLinkVocabularyGuardTests` (ArchTest), `ComposeServiceDocumentLinkVocabularyTests`, the `sprk_document` lookup sweep in `ChildRecordContainerResolutionTests`, `ExternalRecordDocumentRoutesTests` (`$select`), `ExternalMultiRootListReadTests` (root-rule attributes).

### Results (C1/C2)

**Build.** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.

**Fail before, pass after.** The new and updated tests (107 cases), run on the OLD `Models.cs` (every other change kept): 33 failed, 74 passed. The 74 are the must-not-fire controls (matter-only documents), the unchanged-consumer pins (attachment rung, stamped to-do) and the pins that hold before and after. With the fix: 107 of 107 pass.

**Targeted tests** (Sprk.Bff.Api.Tests; DocumentLinkField, External, ChildRecordContainerResolution, RecordContainerResolver, DocumentContainer, EmailDocumentFilingMirror, AttachmentDocumentAssociation, Ip, RegardingPair, RecordFamilyEdges, Compose vocabulary, EmailDocumentMappingTargets, DocumentIndexParent, CoreAncestor, SecureChild, DirectMessage, EmailAttachmentAdd, NdaIntake, InvoiceLinks, ParentLineage, OfficeDocumentCreate, DocumentAssociation, EmailDocument, RecordOwnership, Restamp, PolymorphicResolver): 15,373 of 15,374 passed. The one failure, `ProvisionProjectIdempotencyTests...TimesOut...`, is a timing test; it passes 55 of 55 alone. `SyncModeMigrationClassDataTests`: 6 of 6.

**Full suite (best effort).** The machine was shared and heavily loaded (other sessions' test hosts and a 10 GB compiler server). The full run produced 216 failures, all `TaskCanceledException` or timing (`MaxPrivilegeQuestionsInFlight`), except one. Its test host then spun after the last test and was stopped. Re-running the 119 affected classes alone: 1,992 passed, 1 failed. That failure is `OfficeQuickCreateRefusalMapTests.EveryCodeTheServiceDeclares_HasARow`: `record_creation.mapping_purpose_unknown` (task 034, `f275ab92fd`) has no Office mapping row. It predates this change and is NOT fixed here.

**TypeScript.** The C# parity test (`IntermediateRootColumns_MatchTheTypeScriptSide`) passes. Jest was not run: this worktree has no `node_modules`. By reading: the TS selection is probed against metadata, so the document test's stub (no IP column) still selects the six columns.

**ArchTests.** 3131 of 3134. The 3 failures are the known ones: ISS-039 seed, the Core User linking ratchet, and the 022b `sprk_accesspermission` tables guard. Two guards fired during this work and were fixed:
- the `RecordFamilyEdges` access pin (two document edges; see below);
- the #1651 web-resource mirror (the SpaarkeMaster copy of the form library was re-copied from source).

**UAC-r2 review line needed.** `RecordFamilyEdgesGuardTests.PinnedAccessRows` gained `sprk_document.sprk_relatedipfamily -> sprk_ipfamily` and `sprk_document.sprk_relatedipright -> sprk_ipright` (LineageHop, secure). The guard requires the line "UAC-r2 review: <reviewer, date, what was reviewed>" in the PR description before merge.

**Deploy order.** Every document read now selects the two IP columns. An environment without them (no `Set-IpRegardingSchema.ps1 -Apply`) fails those reads, so the schema must be applied before this BFF is deployed there. The form library, the PCF mirror and the migration script are source changes only; none was deployed.

**Publish size.** Against a fresh master (`origin/master` 9ad51dddfe) in a short-path worktree, `dotnet publish -c Release` and `Compress-Archive`, 186 files each: master 44,277,203 bytes, this branch 44,331,360 bytes, delta **+54,157 bytes (+0.05 MB)**, the whole branch (all IP waves); the C1 change itself is data and comments. The baseline worktree was removed with `Remove-WorktreeSafe.ps1`.

**Adversarial self-check.**
- A to-do under a family-filed document: before the stamp fix it refused `container_ancestor_stale` forever (the restamper could not derive the family). Now the re-stamp lands and the next resolution refuses with the IP code. Either way it is refused, never placed.
- A Compose copy and `DocumentLinkFieldMap.ProjectForCopy` copy the IP links: the copy stays IP-filed (fail closed).
- No BFF path writes an IP link except that copy: the filing mirror's owned columns and `DocumentAssociationMap` are explicit lists.
- External list FetchXML and `$select` now name the two columns: they are live parents, and their family withholds the row.

**Not done, and why.**
- Interim pointer rule: unchanged. An IP link cannot honour a pointer.
- Search parent authorization by an IP record, and attachment-rung suggestions of IP records: task 031/032.
- The two SchemaNames were not re-read live: the MCP describe was refused. Task 015's `-Verify` is the evidence.
- The Office refusal-map gap: pre-existing; for the task 034 owner.

## Search (uac-r2 question)

Branch `ip-r1/task-030-search` (worktree `C:\wt\ip030f`), cut from `01e0cafcf3`. Range: `git log 01e0cafcf3..ip-r1/task-030-search`.

**The question.** `DocumentIndexParentResolver` drops the IP links, so a document filed under matter M and IP family F is indexed with M as its only parent. Does a caller who can read M but not F get it in search?

**Answer: (b).** (a) does not hold; the code now holds such documents back.

Why (a) does not hold, as the code behaves:
- Search authorizes by the indexed parent. `scope=entity` checks the caller's Read on the parent only (`SemanticSearchAuthorizationFilter.cs:747`, decision at `:828`) and keeps a row whose parent equals it (`:1652`). `scope=all` checks each row's own parent and drops a row with none (`:710`, `:1767`).
- The one document-level check is the caller-scoped trim (`:1329` → `RetrievalAccessTrim.cs:417`, an OBO `sprk_documents` read). It is Dataverse Read on the document itself. The external narrowing after it (`RetrievalAccessTrim.cs:252`) applies only to callers who are not internal systemusers.
- An internal caller with Read on M passes that trim. The document's owner comes from the ownership rule. Secure-if-any does read the family link (`SecureChildLineage.cs:280`, `RecordOwnershipResolver.cs:2440`), but an IP family is always ordinary in R1. `RecordTableRules.Ip.cs:16` says "A family is always created ordinary". `:63` makes the access columns server-owned, and Make Secure provisioning resolves only the three external-grant roots. So the family never makes the document secure. The primary parent (typed matter first, `SecureChildLineage.cs:186`) decides the business unit, and a reader of M's business unit can read the document.
- No BFF path writes an IP link onto a document (C1 notes), except the Compose copy. So the ownership question is not even re-asked when a user sets the link in the form.
- Nothing else in the search path reads `sprk_accesspermission` or an IP link for an internal caller.

**The fix** (`DocumentIndexParentResolver.cs`):
- The IP links are read (`IpLinks`, `:115`, naming the tables through `IpFamilyInvariant`; in `RowColumns`, `:123`) but are still never candidates.
- A document that carries one gets no parent, with the rule's existing fail-closed answer (`:395`): `Decided` false and `RowUnreadable` false. An index write stores "no parent", replacing the old parent (`ReplaceParentEntity`), and no caller substitutes its own. `/index-file` no longer falls back to the body's parent for a document filed only under an IP record (`RagEndpoints.cs:719`).
- A document related only to an event or communication whose stamps include an IP family is held the same way (`:454`).
- With no parent, `scope=entity` and `scope=all` never return such a document, for any caller. A caller with Read on F cannot use it either: `ipfamily` is not an authorizable search parent.
- `scope=documentIds` still returns it to a caller whom Dataverse lets read the document itself. That is the same Read the record form gives.
- No schema, index-schema or cross-project contract change.

**Tests.**
- New file `tests/integration/auth/Ai/IpFiledDocumentSearchAuthorizationTests.cs` (KEEP, auth). It runs the real resolver, the real search routes and filters (`SearchAuthHost`) and the real `/index-file` handler. The caller has Read on M only. The trim keeps every document, as Dataverse would in R1.
  - scope=entity and scope=all, each over the by-id and Send-to-Index decision paths: the M + family, M + right and event-under-family documents are not returned. The M-only document is returned (must-not-fire).
  - The decision is no parent, not substitutable, and stored.
  - `/index-file` of a family-only document whose body names a matter writes no parent.
- Pin updated: `ChildRecordContainerResolutionTests.IpDocumentLinks` now expects `RowColumns` to contain the IP links.
- Fail before: with the old resolver, all 8 new and updated cases fail. scope=entity returned all four documents.

**Results.**
- **Build:** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- **Targeted tests** (Search, Index, Ip, External, Rag, MatterType filters, which include DocumentIndex*): 18,670 passed, 14 skipped, 1 failed. The failure was `ProvisionProjectIdempotencyTests...TimesOut...`, the known timing test, which passes 55 of 55 alone. After the ArchTest fix below, the focused re-run (new file, ChildRecordContainerResolution, DocumentIndexParentResolver, Issue3223, RagGroundingParentEntity) passed 413 of 413.
- **ArchTests:** 3131 of 3134. The 3 failures are the known ones: ISS-039 seed, Core User linking ratchet, 022b access-permission tables.
  - `AccessTableReaderScanTests` (#2253 K3) fired on the first version, which had its own `...Table` constants for the two IP tables.
  - It is fixed by naming them through the IP module's one declaration, `IpFamilyInvariant.FamilyTable` / `RightTable`. No allowlist entry was added.
- **Publish size:** fresh `origin/master` `24414d98aa`, short-path worktree, `dotnet publish -c Release`, `Compress-Archive`, 186 files each.
  - Master: 44,277,226 bytes. This branch: 44,331,673 bytes.
  - Delta +54,447 bytes for the whole branch (all IP waves). The C1 measurement was +54,157, so this change adds about 0.3 KB.
  - The baseline worktree was removed with `Remove-WorktreeSafe.ps1`.

**Re-index needed (dev; nothing run).**
- The hold acts only when a document is indexed. Chunks already in the index keep their parent until the document is re-indexed. Re-index through Send-to-Index or the bulk RAG indexing job; both now write "no parent".
- Which documents: every `sprk_document` on dev with `sprk_relatedipfamily` or `sprk_relatedipright` set, and every document related only to an event or communication with `sprk_regardingipfamily` set.
- Deploy order is unchanged: the schema before the BFF (DEF-16). The resolver's row read now selects the two IP columns.

**Left open (not fixed here; each needs a decision or another owner).**
1. **A link set after indexing.** No BFF path writes an IP link; users set it in the form. Nothing then re-indexes the document, so its chunks keep the matter parent until a manual or bulk re-index. Closing this needs one of:
   - a parent re-sync (a scheduled job, like `MatterTypeIndexSyncJob`, but for parents); or
   - a query-time hold in `IRetrievalAccessTrim` / `RetrievalAccessTrim`. That is uac-r2's PublicContracts facade, so it is their call.

   Until then, the protection for such documents depends on a re-index.
2. **A document with a searchable link AND a related event or communication under an IP family** (for example, matter M plus a docketing event on a right). The direct-candidate path does not read intermediates, so it is still indexed under M. Holding it costs one more Dataverse read per such document at index time, and makes a failed read hold the document. This is a design call for the 031/032 owner.
3. **Communication documents** (.eml, attachments). `RegardingParentEntityMapper` passes an explicit parent from the communication's core regardings. `RegardingFieldMap` has no IP entry, so a communication regarding M and an IP family or right is indexed under M.
4. **scope=documentIds** still returns a held document to a caller whom Dataverse lets read the document itself. That is by design: it is the same Read the record form gives. Task 031's walls (secure-if-any through the family) are what make Dataverse itself refuse.
