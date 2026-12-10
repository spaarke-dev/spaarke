# Task 032c — IP storage, option 1a (DEF-14)

Branch `ip-r1/task-032c` (from 4daeab5de8). Owner decision 2026-12-09: option 1a now, 2b (a secure family's own container) later with task 031. Reviewed by uac-r2.

## What changed

An ordinary IP family is an ordinary root in `RecordContainerResolver`. It resolves exactly like an ordinary matter:

| Asked for | Container |
|---|---|
| the family itself | the family's own business unit's container |
| a right | its own business unit's container (the ownership rule keeps it equal to the family's), after the family is read |
| a to-do or event under a family or right | its own business unit's container, after the walk finds no secure root (same as under a matter) |
| a communication under a family or right | `Communication:ArchiveContainerId` (same as a matter's communication) |
| a document linked to a family or right | the linked record's container, through the existing document derivation |

`container_ip_storage_not_decided` is removed, along with its permanent-skip entry. In its place, these cases fail closed:

| Case | Code | Inbound mail |
|---|---|---|
| a secure family or right (option 2b is not built) | `container_ip_secure_family_not_supported`, 409 | permanent skip |
| a family with no `owningbusinessunit` (asked directly or reached by the walk) | `container_ancestor_unresolved`, 409 | permanent skip (409 already counted as permanent) |
| a right naming no family, or two different families (`sprk_familyid` and `sprk_regardingipfamily` disagree) | `container_ancestor_unresolved`, 409 | permanent skip |

Deviation for the owner and uac-r2: the brief's parenthetical said an email's `.eml` under a family goes to the family's business-unit container. A matter's email goes to the archive container, so I followed matter parity. A one-line change to `ResolveForRecordWithFixedFallbackAsync` callers can switch it if the owner prefers the business-unit container.

## Multi-root rule

The rule is the resolver's existing two-root rule, unchanged, applied to the family like any root:

- **To-do, event or communication under matter M and family F:**
  - M secure, F ordinary: M's own container (secure-if-any). No business-unit container is read.
  - Both ordinary: the record's own business unit (to-do or event), or the archive (communication).
  - F secure: refused with the IP code, whatever M is.
- **Document linked to M and F** (`DeriveDocumentContainersAsync`):
  - M secure: only M's own container. The family's business-unit container is never allowed beside it.
  - Both ordinary: either business-unit container is allowed; the primary is M's, because IP links are last in `DocumentLinkFields`.
  - F secure, F with no business unit, or a right with no single family: `Undecided`, with `RefusalCode` naming the refusal. The refusal wins over every other link.

No path picks a container less restrictive than either root's: a secure root always dominates, and a secure family always refuses.

## Evidence per uac-r2 condition

### (a) Fail closed, permanent skip

- `src/server/api/Sprk.Bff.Api/Infrastructure/Dataverse/RecordContainerResolver.cs`:
  - :450-457: a family or right asked directly is refused when secure (IP code), and a family with no business unit is refused.
  - :916-931: the walk always reads the family hop (its flag and `owningbusinessunit`). A family hop with no business unit is refused.
  - :1088-1090: `NoteSecureFlag` refuses a secure family or right met on the walk before it can become a secure root.
  - :1140-1155: a right whose followed family links do not name exactly one family is refused.
  - :709-750: the new code and its helpers.
- `src/server/api/Sprk.Bff.Api/Services/Communication/IncomingCommunicationProcessor.cs:1529-1530`: the IP code is in `IsPermanentContainerRefusal`. AncestorUnresolved at 409 was already there.
- Tests in `tests/integration/auth/UnifiedAccessControl/ChildRecordContainerResolutionTests.IpStorage.cs`:
  - `ASecureIpFamilyOrRight_IsRefused_IpSecureFamilyNotSupported`: 4 shapes.
  - `ACommunicationUnderASecureIpFamily_IsRefused_AndThatIsPermanentForTheInboundProcessor`.
  - `AnIpFamilyWithNoReadableBusinessUnit_IsRefused`: 5 shapes, permanent.
  - `ACommunicationUnderAnIpFamilyWithNoBusinessUnit_IsAPermanentRefusal`.
  - `AnIpRightWithoutExactlyOneFamily_IsRefused`: 4 cases, permanent.
- Also `ChildRecordContainerResolutionTests.StampFreshness.cs`:
  - `IpFamilyRooted_UnderASecureFamily_FailsClosed`.
  - The secure-family right tests.

### (b) Moves go through the existing ordinary-moves reconciliation

This needed no contract change in uac-r2's code:

- `SecureChildReconciliationJob.OrdinaryRootTables` (`src/server/api/Sprk.Bff.Api/Services/Access/SecureChildReconciliationJob.cs:1502`) is `SecureChildLineage.Roots` plus service request, so it already lists `sprk_ipfamily`.
- `RecordOwnershipResolver.OwnershipParentEntities` already includes the family and the right.
- What was missing: an IP-filed document derived `Undecided`, so the re-file pass never moved its file. With 1a it derives the family's business-unit container, and the file follows.
- Tests in `tests/integration/data-mutation/ExternalAccess/SecureChildOrdinaryParentMoveTests.cs`:
  - `TheOrdinaryMovePass_ListsTheIpFamily` (pin).
  - `ChildrenOfAMovedIpFamily_AreReownedToTheNewBusinessUnitsDefaultTeam`: the right, a to-do on the right and a document under the family are re-owned to B's team, and the document is handed to re-file.
  - `TheJob_ReownsAnIpFamilysDocument_AndItsFileFollows`: the job re-owns the document, and the re-file pass moves its file to the family's new business-unit container. This fails before the change.
- The pointer-world double (`tests/integration/Shared/Dataverse/TestRecordContainerResolver.cs`, `DocumentWorldEntities`) now knows the two IP tables.
- Writes stay behind `SecureChild:Reconciliation:OrdinaryMovesWritesEnabled`, which is unchanged.

### (c) Documentation

- `tasks/031-ethical-walls-external-grants.poml`: new entry-condition criterion. Family walls count as file-level confidentiality only once 2b exists, or once the owner accepts in writing "a wall holds in Dataverse and the BFF but not in SPE".
- `notes/defer-issues.md` DEF-14: a 032c update and the release-notes line. The index row now reads "1a BUILT; 2b open".

### (d) Search and external unchanged

- No search or external code changed:
  - The index-parent decision does not use the container derivation.
  - `SecureChildLineage.Roots` / `NonGrantRoots` are untouched.
- The test filter `IpFiledDocumentSearch*` / `External*` passes unchanged (counts in the report).

## Fix range

- `RecordContainerResolver.cs` and `RecordContainerResolver.DocumentPointer.cs`: the derivation catch list and docs.
- `IncomingCommunicationProcessor.cs`: the permanent set.
- Comments only: `Models.cs:761` and `ComposeService.cs:102`.
- Tests: `ChildRecordContainerResolutionTests` (World helper, StampFreshness, IpDocumentLinks, new IpStorage partial), `RecordContainerResolverTests` (the two #3980 forward tests use `sprk_ipright` as the table without a container column), `RegardingPairResolverParityTests` (its rights now name a family), `SecureChildOrdinaryParentMoveTests`, and `TestRecordContainerResolver`.

## Not changed / for follow-up

- The historical text in `notes/task-030-fix-notes.md`, `notes/task-032-storage-proposal.md` and `tasks/032-regarding-wiring-bff.poml` still names `container_ip_storage_not_decided`. It is left as written because it is history.
- Option 2b, with task 031 and DEF-12.
