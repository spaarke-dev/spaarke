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
