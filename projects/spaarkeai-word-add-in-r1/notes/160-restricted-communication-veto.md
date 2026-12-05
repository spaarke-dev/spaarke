# Task 160 — Restricted-communication veto on the external document narrowing

**Branch:** `task/wai-160-restricted-communication-veto` (from origin/master 9fadfa7815). **Rigor:** FULL, opus @ high, directional.
**Source:** uac-r2 review M4 / R2-M2a–f (`notes/144-uac-r2-review-2026-12-04.md`, round 3).

## What changed

`ExternalDocumentNarrowing`'s communication leg now also hides a document when the FIRST communication on its chain (its own
`sprk_relatedcommunication`, else its parent's, up to the existing hop limit) has an own `sprk_accesspermission` that reads
Restricted or unreadable. It applies to contacts and to external-flagged system users (the same narrowing); internal
system users are never narrowed and are unaffected.

- **Unreadable (R2-M2a, fail closed):** an absent column, a value that is not an integer, or an integer that is not a known
  option hides. An explicit null is NOT Restricted: it leaves the document visible on this leg. Standard leaves it visible.
- A Limited communication is NOT a veto (decided with uac-r2 on 2026-12-04: Limited follows the access evaluator).
- **Shared read:** the value is one more column of `CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync`'s
  existing batched communication read, behind an opt-in (`hideRestrictedAccess`). Only the narrowing opts in. The
  3-argument call `ExternalVisibility`'s communication node makes selects exactly what it selected before and ignores the
  value, so the communication-node verdicts are unchanged. A Restricted communication is left out before the thread
  read, so no request is added. Neither escalation trigger fired.
- **One parser:** the document's own value and the communication's own value are read by the same function
  (`ExternalDocumentNarrowing.AccessPermissionOf`, extracted from `FromJson`, behaviour unchanged).
- **Reason code:** a hidden document reports the existing `CommunicationHidden` (no new reason).
- `ParentLineage.cs`: the `InheritedAccessPermission` remark ("display only on ... Communication") now names BOTH decisions
  that read a communication's own value, so the comment no longer contradicts the code: `RestrictedFilingShareBar` (uac-r2
  task 198) withholds a share from a user flagged external on Restricted (how it treats a value it cannot classify is left
  to that class's own remarks, so the comment stays true whichever of uac-r2's fix and this task merges first); this
  narrowing hides on Restricted or unreadable.

Files: `Infrastructure/ExternalAccess/ExternalDocumentNarrowing.cs`, `Services/Communication/CommunicationOpenThreadGate.cs`,
`Services/Dataverse/ParentLineage.cs` (remark only), tests below.

### Behaviour that moves with it (intended, for uac-r2)

- **Invoice (a′) path:** `DecideAsync(..., honourSubmissionMarker: true)` applies the leg too. The submission marker skips
  only the document's OWN leg, never this one (test `TheMarkerAwareInvoiceDecision_AppliesTheLeg_TheMarkerSkipsOnlyTheOwnLeg`:
  a marked submission .eml, own Restricted, read through `FromWebApi(..., readSubmissionMarker: true)`, is visible with a
  Standard communication, which proves the skip ran, and hidden with a Restricted one).
- **ExternalVisibility document verdicts** (and so the External-team share synchronizer that consumes them) now hide a
  document whose first communication is Restricted or unreadable. Communication-node verdicts do not change. Proven through
  the real sync path (`RestrictedCommunicationExternalTeamShareTests`, below): the team share is removed, counted and logged.
- **Archived .eml paths** (`OutboundAttachmentArchive`, `OutgoingFiledEmailArchive`) and the Assistant's describe handler
  for an external caller go through the same narrowing and follow the leg.

## Placement (CLAUDE.md §10, §11)

Extension of existing surface only: no new service, interface, DI registration, endpoint, package or Dataverse column.
(1) Existing: the narrowing's communication leg and the 065 gate already read the communication in one batched request.
(2) Extension: yes, one opt-in parameter and one selected column on that read. (3) Cost of doing nothing: a document filed
from a Restricted communication stays visible to an external caller whenever its own value is weaker than the
communication's. On dev today no such document exists (dry run), so the gap is latent, not live.

Main-session conflict check: /conflict-check was run by the main session; no open PR touches ExternalAccess/**.

### Publish size (fresh master vs branch)

Convention: `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/` (csproj sets RID linux-x64,
SelfContained false), each from a FRESH short-path worktree (`C:\wt160base` at origin/master 9fadfa7815; `C:\wt160pub` at
cd2258f989), then `Compress-Archive -CompressionLevel Optimal`. PDBs included in both. Both worktrees removed with
`Remove-WorktreeSafe.ps1`.

| Build | Files | Raw | Of which PDB | Zip |
|---|---:|---:|---:|---:|
| master 9fadfa7815 | 186 | 145,835,579 B (139.08 MB) | 5,464,432 B | 43,987,953 B (41.95 MB) |
| branch cd2258f989 | 186 | 145,836,147 B (139.08 MB) | 5,464,488 B | 43,987,734 B (41.95 MB) |
| **Delta** | 0 | **+568 B** | +56 B | -219 B (compression noise) |

Well under every threshold (+5 MB per task, 55 MB total review, 60 MB hard stop; the zip is 41.95 MB).

CVE check (`dotnet list package --vulnerable --include-transitive`, BFF): "has no vulnerable packages given the current sources". No package added.

## Tests

### Must-fire / must-not-fire (real `ExternalMultiRootRule` + `ExternalDocumentNarrowing`, through the routes)

`tests/integration/auth/ExternalAccess/RestrictedCommunicationDocumentNarrowingTests.cs` (new; KEEP path). A contact with
an Open grant on the record; the communication not internal-only, its thread Open; only the communication's own value varies.
The contact goes through the real routes (list, download, versions). The system users go through
`ExternalDataService.GetDocumentsAsync` on a real data service whose identity resolver answers the external flag (the route
host's own service has no resolver); the root rule and the narrowing are real either way.

| Case | Contact list | Contact download and versions | External-flagged system user list | Internal system user list |
|---|---|---|---|---|
| Restricted communication | hidden | refused (the not-under-the-parent 403, nothing read from SPE) | hidden | visible |
| Unknown option (123) | hidden | refused | hidden | visible |
| Non-integer value | hidden | refused | hidden | visible |
| Attachment, no own link, under an .eml linked to a Restricted communication | hidden | refused | hidden | visible |
| Standard | visible | served | visible | — |
| Null | visible | served | visible | — |
| Limited | visible | served | visible | — |
| Attachment under an .eml linked to a Standard communication | visible | served | visible | — |

Plus `TheCommunicationRead_SelectsItsAccessPermission_InTheSameRequest`: the narrowing's communication read over two
documents is one request, and it selects `sprk_accesspermission`.

`tests/unit/Sprk.Bff.Api.Tests/Infrastructure/ExternalAccess/RestrictedCommunicationLegTests.cs` (new). Its Web API fake
projects only seeded columns, so an ABSENT column really is absent.

| Test | Cases | Shows |
|---|---:|---|
| `ADocumentLinkedToACommunicationWhoseOwnValueIsRestrictedOrUnreadable_IsHidden` | 6 | restricted, absent, unknown option, string, fraction, boolean: hidden |
| `ADocumentLinkedToACommunicationWhoseOwnValueIsNullStandardOrLimited_IsVisible` | 3 | null, Standard, Limited: visible |
| `AnAttachmentWithNoLink_UnderAnEmlLinkedToARestrictedCommunication_IsHidden` | 1 | the parent walk carries the leg |
| `OnlyTheFirstLinkDecides_AnOwnStandardLinkUnderAnEmlLinkedToARestrictedCommunication_IsVisible` | 1 | first link decides |
| `OnlyTheFirstLinkDecides_AnOwnRestrictedLinkUnderAnEmlLinkedToAStandardCommunication_IsHidden` | 1 | first link decides |
| `TheAppOnlyByIdSeam_AppliesTheLeg` | 1 | the by-id seam |
| `TheMarkerAwareInvoiceDecision_AppliesTheLeg_TheMarkerSkipsOnlyTheOwnLeg` | 2 | invoice (a′) path: a marked .eml, own Restricted, is visible with a Standard communication (the skip ran) and hidden with a Restricted one |
| `NDocuments_CostTheSameRequests_AndEveryCommunicationReadSelectsTheValue` | 1 | ReadCounter: 120 documents cost the same requests (3 communication, 3 thread); every communication read selects the value |
| `TheVetoRead_AndThe065Read_MakeTheSameNumberOfRequests_OverTheSameCommunications` | 1 | 6 requests each |
| `ARestrictedCommunication_IsLeftOutBeforeTheThreadRead_SoNoRequestIsAdded` | 1 | no thread read for a vetoed communication |
| `The065Read_WithoutTheOptIn_SelectsExactlyWhatItSelectedBefore` | 1 | must-not-fire: the 065 select string is pinned byte for byte |
| `The065Read_WithoutTheOptIn_IgnoresTheValue` | 9 | must-not-fire: every value, same answer as before |
| `TheOptIn_NeverShowsACommunicationThe065RuleHides` | 1 | the opt-in only removes |
| `ExternalVisibility_TheCommunicationNodeVerdict_IsUnchanged_TheLinkedDocumentFollowsTheLeg` | 9 | must-not-fire: communication-node verdict unchanged for every value; the linked document follows the leg |
| `ExternalVisibility_AHiddenCommunicationNode_StaysHiddenForTheSameReason_WhateverItsOwnValue` | 3 | must-not-fire |

### The External-team share sync (fix round 1, uac-r2 must-fire)

`tests/integration/data-mutation/ExternalAccess/RestrictedCommunicationExternalTeamShareTests.cs` (new; KEEP path). The REAL
`ExternalTeamShareSynchronizer` over `SecureChildShareWorld` and `FakeRecordShareTable`, its visibility seam bound as
`AddExternalAccess` binds it: the REAL `ExternalVisibility.DecideAsync`, whose document node is decided by the REAL narrowing
(and so the task 160 leg). Nothing about the verdict is substituted.

| Test | Result |
|---|---|
| `ADocumentWhoseCommunicationTurnsRestricted_LosesItsExternalTeamShare_AndTheRemovalIsCountedAndLogged` | must-fire: shared (Read + AppendTo) while the communication is Standard, no write; after it turns Restricted the next sync revokes the team share (one `RevokeAccess`), `TeamRevokes` = 1, the table's `RevokeRows` names the document, and the per-table outcome line logs `teamRevokes=1` with the row id |
| `Mirror_ADocumentWhoseCommunicationStaysStandard_KeepsItsExternalTeamShare` | must-not-fire: the share stays, no write, `TeamRevokes` = 0 |

The removal was not silent before this task: the synchronizer already counts it (`ExternalTeamShareResult.TeamRevokes`, per
table `RevokeRows`) and logs it (`[EXTERNAL-TEAM-SHARE] applied table=... teamRevokes=...`). No synchronizer code changed.

Seeding proof: with the team revoke write in the synchronizer disabled, the must-fire failed ("Did not expect a value because
the document's first communication is Restricted, so the predicate hides it and the team share ends, but found 17"; the
mirror passed: `Total tests: 2, Passed: 1, Failed: 1`); restored, both pass.

New test cases: 80 (route-level 37, gate-level 41, share sync 2), all passing.

### Seeding proof (once, on the must-fire cases)

Broke the leg by passing `hideRestrictedAccess: false` from the narrowing, ran the must-fire tests, restored:

```
Failed RestrictedCommunicationLegTests.ADocumentLinkedToACommunicationWhoseOwnValueIsRestrictedOrUnreadable_IsHidden(value: "restricted")
   Expected ... to be DocumentNarrowingReason.CommunicationHidden {value: 5} because restricted, but found DocumentNarrowingReason.Visible {value: 0}.
  (the same for "unknown-option", "fraction", "string", "absent", "boolean")
Failed RestrictedCommunicationLegTests.AnAttachmentWithNoLink_UnderAnEmlLinkedToARestrictedCommunication_IsHidden
   Expected ... to be DocumentNarrowingReason.CommunicationHidden {value: 5}, but found DocumentNarrowingReason.Visible {value: 0}.
Failed RestrictedCommunicationDocumentNarrowingTests.Contact_List_HidesTheDocument(case: "restricted")
   Expected body.Value.Select(d => d.SprkDocumentid) to be equal to {<the other document>} because restricted, but {...} contains 1 item(s) too many.
  (the same for "unknown-option", "non-integer", "attachment-under-eml-linked-to-restricted")
Total tests: 11
     Failed: 11
```

Restored: `Passed!  - Failed: 0, Passed: 11, Skipped: 0, Total: 11`.

### Existing fakes (Web API fidelity)

Four existing communication fakes seeded no `sprk_accesspermission`, which now reads as ABSENT and so hides (34 existing
tests failed for that reason alone, none for a behaviour reason). The Web API answers a selected, unset choice as an
explicit null, so each fake now seeds `null` (with a comment): `ExternalDocumentNarrowingTests` (World.Communication),
`ExternalVisibilityTests` (World.Communication), `ExternalInvoiceVisibilityTests` (InvoiceWorld.Communication),
`Services/Communication/ArchivedEmlNarrowing.cs` (World.AddCommunication). `DataverseDescribeHandlerTests` pins the
narrowing's communication query string; it now expects the extra column. No uac-r2 test (`tests/integration/auth/UnifiedAccessControl/*`,
`SecureBuRoleDepthAssertion*`) was touched or failed.

### Suites

| Run | Result |
|---|---|
| Targeted classes on the committed tree (ExternalDocumentNarrowing, ExternalVisibility, ExternalInvoiceVisibility, InvoiceSubmissionPersister, OutboundAttachmentArchive, OutgoingFiledEmailArchive, DataverseDescribeHandler, ExternalMultiRoot*, RestrictedCommunication*, CommunicationOpenThreadGate), round 0 | 1485 passed, 0 failed (69 new cases listed by name) |
| The same plus ExternalTeamShare*, fix round 1 | 1579 passed, 0 failed (80 new cases listed by name) |
| `tests/Spaarke.ArchTests`, round 0 / fix round 1 | 2996 passed, 0 failed / 2996 passed, 0 failed |
| Full `Sprk.Bff.Api.Tests` before the fake fixes | 25,727 run: 34 failed on the absent-column fakes (fixed above), 1 timeout flake (`ProvisionProjectIdempotencyTests`, 1m24s, passed on rerun, unrelated) |
| `dotnet build src/server/api/Sprk.Bff.Api/ --warnaserror` | 0 warnings, 0 errors |

## Dev dry run

`notes/160-dry-run.md` (counts only, read-only). Headline: 16 Restricted communications (13 Email, 3 Message); 4
documents whose first link is a Restricted communication, all already hidden by their own Restricted value; **0 documents
newly hidden on dev**. No Limited or unknown option exists on dev. Hop depth: 93 documents have a parent document and
none has a grandparent, so the 2- and 3-hop (`MaxHops`) chains are empty (3-hop count added in fix round 1). To be sent to uac-r2 before merge (main session).

## Non-email communications

The leg applies whatever `sprk_communicationtype` is: neither the communication read nor the 065 leg filters by type. A
Restricted or unreadable in-app chat / ACS Message communication hides the documents filed from it the same way. On dev
no document links to a Message communication today, so this has no dev effect.

## Review (Step 9.5)

**code-review** (standard; changed source files plus tests): no F-class finding.
- Security: fail closed on every unreadable shape (absent, non-integer, unknown option); nothing new is logged; no auth or
  endpoint surface changed. Performance: no request added (asserted by ReadCounter tests). No new interface, DI registration
  or package (ADR-010, §11). Metrics: `ExternalDocumentNarrowing.cs` 887 → 901 lines, `CommunicationOpenThreadGate.cs`
  209 → 234, `ParentLineage.cs` 1773 → 1776 (remark); each stays cohesive on its single decision.
- K4 (Suggestion, design note): `CommunicationOpenThreadGate` (Services/Communication) now calls
  `ExternalDocumentNarrowing.AccessPermissionOf`, and the narrowing already calls the gate, so the two static classes
  reference each other. Kept deliberately: one parser for the same column on documents and communications is the point
  (two parsers could drift on what "unreadable" means). Services → Infrastructure.ExternalAccess references are common in
  the BFF (Services/Access/*), and no ArchTest forbids it.

**adr-check:** ADR-002 WP-6 (security fails closed): compliant. ADR-009: no cache added (the narrowing stays uncached by
design). ADR-010: no new interface or registration. ADR-038: must-fire route tests are under the KEEP path
`tests/integration/auth/**`; the gate-level tests sit beside the existing narrowing unit tests (Warning, K-class: outside a
KEEP path, like the tests they extend; `/test-diet` decides at close). No `Mock<HttpMessageHandler>` or `Mock<IServiceClient>`.
ADR-001/-007/-008/-013/-028/-052: not touched (no endpoint, Graph, AI, credential or background work). Violations: 0.
Adversarial review not run here (the main session owns it).

## Deviations

- No new reason code: a document hidden by the leg reports the existing `CommunicationHidden`.
- Existing (non-uac-r2) test fakes were edited for Web API fidelity (above), beyond "new files where possible": the alternative
  (leaving the column absent) would have encoded a Web API shape that does not occur.
- The must-fire route tests live in a new file under `tests/integration/auth/ExternalAccess/` reusing
  `ExternalMultiRootDocumentRouteTests.Fixture`; the gate-level contract tests live next to the existing narrowing tests.

## Fix round 1 (after both adversarial passes: no F1, F3 or F4)

- F2: `ParentLineage.cs` names both readers of a communication's own value (above).
- F2: the marker test now runs the marker code (above).
- F2: `tests/Spaarke.ArchTests/ExternalLookupAbsentReadGuardTests.cs` cited `CommunicationOpenThreadGate.cs` by line
  (`:91`, `:141-142`); this task moved those lines, so both entries now cite the symbols instead (the `Guid.Empty` filter in
  `ReadOpenThreadIdsAsync`; the communication `$select` built in `ReadVisibleCommunicationIdsAsync`). Counts unchanged.
- F2: the route test's class comment claimed a versions route it did not test, and implied the system users go through the
  routes. The versions route now runs every case (4 hidden, 4 visible), and the comment says the system users go through
  `GetDocumentsAsync`.
- uac-r2 must-fire: the External-team share sync test (above).

## Known limits

- K1 (Pass A), PRE-EXISTING, not introduced by this change; owned by uac-r2: the Restricted communication NODE itself stays visible to a flagged-external participant (this change leaves communication-node verdicts unchanged, R2-M2b), so external thread reads return its body and attachment references (id and file name) while opening those documents is refused; only for an unfiled communication or a stale copied value. uac-r2 (2026-12-04) does not accept it as by design (round 67: Restricted means no access for an external-flagged system user); its share part (ClearDirectParticipantsAsync re-granting on an unfiled Direct message) is fixed on uac-r2's branch fix/uac-restricted-share-bar-unknown-own-value (492da827b8, PR to come), and uac-r2 takes any remaining reader-side part.
- K2 (Pass A): an unreadable communication value maps to `CommunicationHidden` (Hidden), not Undecided, so a list is not marked `Truncated`; consistent with the 065 internal-only rule.
- K3 (Pass A): if `sprk_communication.sprk_accesspermission` were ever field-secured, a masked null would read as not narrowed; today `IsSecured=0` and the document's own leg has the same exposure; a guard pinning `IsSecured=0` would be the fix.
- K4 (Pass A): the two-way reference between `CommunicationOpenThreadGate` and `ExternalDocumentNarrowing`, accepted so there is one parser.
- Pass B item 5: the dry run now counts 1, 2 and 3 hops (`MaxHops` = 3); 2 and 3 hops are empty on dev.

## Out of scope (listed, not filed)

- Reported to uac-r2 and being fixed there (pre-existing, in uac-r2's code; not fixed here): on master,
  `RestrictedFilingShareBar` treats an unknown option on a communication's own value as not Restricted and falls through to
  the inherited value, so it can grant a user flagged external a share on a message whose documents this narrowing hides for
  the same value. uac-r2's fix (its own branch, not yet merged) treats that value as undecided: no flagged user is granted,
  and the case is logged and retried. Dev has no unknown option today.

rework: none task 160
