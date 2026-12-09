# Task 032 notes: regarding wiring in the BFF (FR-17)

Branch `ip-r1/task-032` (worktree `C:\wt\ip032`), cut from `e2dfc55875`. Rigor FULL, opus @ high, directional.

## Scope as executed

The task was split at two boundaries the POML could not settle alone:

1. **Storage** (DEF-14). Where IP content is stored is uac-r2's decision. It is proposed in `notes/task-032-storage-proposal.md`; nothing here changes `RecordContainerResolver` or the 409.
2. **The association-engine vocabulary** (`Engine/RegardingFieldMap.All`). This is what the POML calls "IncomingAssociationResolver's regarding targets": the resolver has no list of its own and picks its primary from `RegardingFieldMap.All`. It is also the vocabulary of about 45 other communication readers: threads, reply inheritance, the email-document filing mirror, owner pair matching, private-message classification and the inbound rungs. It is held back as task 032b (Deferred, D1) for three reasons:
   - **A schema test fails.** `CommunicationThreadRegardingColumnsSchemaAgreementTests` requires every `RegardingFieldMap` column to be in the SpaarkeMaster `sprk_Communication/Entity.xml`. Task 015's IP lookups are live in dev but not yet in the solution source; that is task 046.
   - **The thread lacks the columns.** `sprk_communicationthread` has no IP lookups, so the thread paths (`ThreadResolver`, the record-thread route and `ThreadRegardingFields`) need explicit exclusions.
   - **The communication routes are gated.** They use `RegardingNameFields.EntitySetName` as their regarding allow-list. Admitting IP there must land together with `RegardingFieldMap`, or a thread or template "regarding" an IP record is written with no typed lookup (the `RegardingNameFields` class contract).

What was built is the regarding wiring that depends on neither decision.

## Changes (file:line on the branch)

| File | Change |
|---|---|
| `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs:3702-3707` | `RegardingLookupMap` gains `sprk_ipfamily` -> (`sprk_regardingipfamily`, `sprk_ipfamilies`) and `sprk_ipright` -> (`sprk_regardingipright`, `sprk_iprights`) |
| `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/EmailDraftToolHandler.cs:151-153` | The mirrored `RegardingLookupColumns` gains the same two keys (not consolidated, per the POML) |
| `src/server/api/Sprk.Bff.Api/Services/Workspace/TodoRegardingBuilder.cs:88-93` | The To Do host map gains both IP lookups (13 lookups). The ADR-024 one-lookup guard now covers them. The debug log no longer carries the regarding display name (ADR-015, NFR-04: for a right that name is an invention title) |
| `src/server/api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/TaskActionCore.cs:112-115` | `sprk_event`'s map gains both. A task regarding a right was refused before (`task_regarding_not_filable`, an ownership parent with no column); now it is filed |
| `src/server/shared/Spaarke.Dataverse/Models.cs:2013-2019` | `RegardingRecordType.GetPrimaryNameField` gains `sprk_ipfamily` / `sprk_ipright` -> `sprk_name` as NAME-ONLY entries (the `sprk_communication` precedent). Readers: `TaskActionCore`'s pair name, and `OwnedChildWrite.DeriveDisplayAsync` (the generic create/update pair name for a To Do, memo or analysis filed under a right). Before, both left the name empty or cleared it |
| `src/server/api/Sprk.Bff.Api/Services/Communication/RegardingNameFields.cs:65-69` | Comment: the name-only exceptions are now three |
| `src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyReader.cs:220-223` | Two entries removed (family, right) that the regarding map now answers, so its "beyond the regarding map" comment stays true. Same values |

### Effect per writer

- **Communication** (`MapAssociationFieldsAsync`): an association to a right writes `sprk_regardingipright`, then id, name and url, then the family stamp. The owner follows the lineage task 030 already gave the communication (`SecureChildLineage` `IpRegarding`). Archive placement for such a row is Skip (task 030 C1).
  - Reachable today: server-side sends that carry associations, the AI email draft (`EmailDraftToolHandler` -> `RecordCreationService`), and `PostToRecordThreadAsync`. The latter is external-route-only, and IP is never external (task 030 F1).
  - Not reachable yet: the HTTP send route, because `CommunicationRecordAuthorizationFilter` refuses an association whose type has no `EntitySetName` (D1).
- **To Do**: lookup, all five pair fields (type from `sprk_recordtype_ref` IPRT, id, name, url, and the number when the writer holds it) and the family stamp.
- **Task (`sprk_event`)**: lookup, pair (type, id, name, url), family stamp. The owner question names the family and the right.
- **Memo, analysis (and To Do / event / communication through the generic create)**: these go through `RecordCreationService`, which is metadata-driven. Task 030 already stamps them (`IpFamilyStampTests.RowsOnARight`: the row carries `sprk_regardingipright` and so appears in the right's list). This task adds the pair's name derivation (the `GetPrimaryNameField` entry).
- **Document**: `DocumentLinkFields` already carries `sprk_relatedipfamily` / `sprk_relatedipright` (task 030 C1). `DocumentLinkFieldMap.ProjectForCopy`, `RecordContainerResolver` and the document derivation read them; the intake store (`IntakeRunStore`, `StageDocumentIntakeFields`) is service-request-only and does not file under any other link. No BFF path stores a document under a right until the storage decision. That is the storage boundary (needs-decision).

## Decisions

1. **No consolidation of the two maps** (POML). Parity is pinned for the IP keys only. The two copies already differed before this task: EmailDraft lists 8+2 keys, CommunicationService 12+2.
2. **IP names are name-only.** They are kept out of `EntitySetName` until D1, so the communication routes keep refusing an IP regarding instead of writing a thread or association without its typed lookup. `RegardingNameFieldsTests` pins the three exceptions.
3. **The negative "right and family both named".**
   - On the builders (To Do; a task takes a single regarding by construction) a second IP lookup is refused: `InvalidOperationException`, the ADR-024 guard.
   - On the generic create, `sprk_regardingipfamily` is also the stamp column. A caller naming a right plus that right's own family is accepted as the stamp (task 030 `ARowNamingItsFamilyAndARightOfThatFamily_TakesTheRightsFamily`). Naming a different family is refused (task 030 `ARowNamingOneFamilyButARightOfAnother_IsRefused`).
   - This is the same shape as a matter stamp beside an event lookup, so it is not changed here.
4. **Scope of `sprk_analysis` and `sprk_memo`.** No BFF host map lists regarding targets for them. Analysis "Set related record" (`GetRegardingLookupFieldByEntity`) is restricted to matter and project by design, which is a UI decision. Both take IP regardings through the generic create.

## Tests

New: `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/IpRegardingTargetTests.cs` (9 cases):
- both copies list the two targets with lookup and entity set (2);
- the two copies agree on every IP key either holds;
- To Do regarding a right: lookup, five pair fields, family stamp;
- To Do regarding a family: family lookup, no right lookup;
- negative: a To Do already naming one IP lookup refuses the other (2);
- task regarding a right: created, lookup, pair, family stamp, owner asked about family and right;
- communication associated with a right: lookup, id/name/canonical url, family stamp.

Updated: `tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs`, where the 191b ratchet lists the four regarding maps that now name the IP right; that guard failed before the listing and passes after. Updated: `RegardingNameFieldsTests`. The key-parity pin allows the two IP name-only entries, plus a new theory (2) that they are named but have no entity set.

**Fail before / pass after.** The production files were restored from HEAD with the new tests kept: **12 failed**, 18 passed (the 18 are the untouched `RegardingNameFieldsTests`). With the change: 30 of 30.

## Results

| Check | Result |
|---|---|
| Build (`Sprk.Bff.Api.Tests`, which builds the BFF) | 0 warnings, 0 errors |
| New and updated tests (`IpRegardingTarget`, `RegardingNameFields`) | 30/30. On the old code: 12 failed, 18 passed |
| Targeted classes (`IpRegardingTarget`, `RegardingNameFields`, `TodoRegardingBuilder`, `TaskActionCore`, `AssociationMapping`, `EmailDraftToolHandler`) | 160/160 |
| Broad affected filter (Todo, TaskAction, Regarding, RecordFamily, EmailDraft, Association, CommunicationService, OwnedChildWrite, Ip, CoreAncestor, Signal, DecisionRecord, CreateTask, SecureChild) | 17,406 passed, 0 failed, 14 skipped (17,420) |
| ArchTests | Full run: 3130/3134. The 3 known failures (022b access-permission tables, Core User linking ratchet, ISS-039 seed) plus `uac-r2 191b`, a ratchet over static lists naming Never tables: the four regarding maps now name `sprk_ipright`. Fixed by listing them with their reason (regarding write maps, not external-visibility maps) in `ExternalDocumentNarrowingGuardTests.OtherTableListsNamingNeverTables`; that class is 30/30 after. Expected full result: 3131/3134, only the 3 known |
| Publish size (Release, zipped; `origin/master` 27936c9f03 vs branch, 186 files each) | 44,280,373 to 44,331,646 bytes: **+51,273 bytes (+0.05 MB)**. The delta includes the whole branch against master, not only this task |

**Consumer check (inline; the adversarial-reviewer launch was refused by the subagent cap).** Every reader of the name map that takes a caller-supplied table and makes an addressed read also gates on `EntitySetName`, so it still refuses IP: record-thread create (`CommunicationEndpoints.cs:735`) and suggestion candidates (`SuggestionCandidateAccess.cs:175`). The `ThreadResolver` filing reconcile and the thread read service take their tables from `RegardingFieldMap` or `PrivateContextColumns`, which have no IP entries. `DataverseServiceClientImpl` pair derivation and `OwnedChildWrite.DeriveDisplayAsync` now fill the name for an IP pair, which is the intended effect. `PersonalToDoAssignee.FilingColumns` already selected the IP columns through `SecureChildLineage` (task 030), so this task adds no new deploy-order dependency for `sprk_todo`. **No F-class finding.**

### Per criterion

| # | Criterion | Result |
|---|---|---|
| 1 | Both `RegardingLookupMap` copies carry the IP keys; a test fails if they differ | **Pass**: `BothRegardingLookupMapCopies_*` and `TheTwoCopies_AgreeOnEveryIpKey_*` |
| 2 | A task, a document and a communication regarding a right get the lookup, the resolver fields and the family stamp | **Task and communication: pass**, and a To Do too. A number is written where the writer holds one (the To Do builder); the task core passes none (unchanged behaviour). **Document: needs-decision.** No BFF path stores a document under a right while storage is refused (409); `sprk_relatedipright` and its stamp came from task 030 |
| 3 | Negative: right and family both named is refused | **Pass on the builders** (`AToDoNamingOneIpLookup_RefusesASecond_*`). On the generic create, the family column is also the stamp: the same family is accepted, a different family is refused (task 030 tests) |
| 4 | Existing regarding tests for matter, project and service request pass | **Pass**: `AssociationMapping`, `TodoRegardingBuilder` and `TaskActionCore` suites unchanged and green |
| 5 | Test scope | The stated contract and negatives only. The name-only theory pins the deliberate `EntitySetName` gap |
| 6 | BFF builds, tests pass, publish delta recorded | **Pass** |
| 7 | DEF-2: document links, To Do, memo and analysis | Document links: task 030 C1. To Do: this task. Memo and analysis: generic create, stamped and listed by the right's lookup (`IpFamilyStampTests.RowsOnARight`, task 030); the pair name now comes from this task. **Document "appears in the right's list": blocked by storage (needs-decision)** |
| 8 | Storage: no `sprk_containerid` on IP tables without uac-r2; Redis eviction; #3995 on the branch | **Pass, nothing changed.** The proposal is written (`task-032-storage-proposal.md`) and awaits uac-r2 and the owner |

## Deferred

- **D1, task 032b: the association-engine vocabulary for IP targets.**
  - Add the two IP entries to `RegardingFieldMap.All` (appended last, so no primary order changes).
  - Exclude them from `ThreadRegardingFields` and from every thread write path.
  - Add `EntitySetName` entries.
  - Prerequisite: task 046 puts the task-015 lookups into SpaarkeMaster `sprk_Communication/Entity.xml`, or the schema agreement test fails.
  - Needs a consumer audit of about 45 `RegardingFieldMap` readers and a review by the communication owners and uac-r2 (ownership pair matching, private-message classification, the filing mirror).
  - Until then:
    - inbound mail is never associated to an IP record (task 033's rung depends on this);
    - a reply to an IP-filed email does not inherit the IP regarding;
    - the HTTP send and ad-hoc task routes refuse an IP regarding (403/400);
    - an email filed only under an IP record counts as "not filed to a record" (`IsFiledToRecord`).
  - Task 033 depends on D1.
- **D2: storage.** See `task-032-storage-proposal.md`. It needs uac-r2 and the owner.
- **D3: Events API.** `EventsCapability` takes an integer `RegardingRecordType` (0-7: no service request, no IP). Adding IP codes is a client contract change for the events UI, not done here.
- **D4: Assigned To default for IP.** `AssignedToDefaults` has no responsible-contact column for a family or right, so a task under a right gets `todo_unassigned` unless the caller names someone. This is for the IP UI tasks.
- **D5: ADR-015 log.** `IncomingAssociationResolver.PopulateResolverFieldsAsync` logs `Name={Name}` at debug. It is reached only for `RegardingFieldMap` targets, so not IP until D1. Fix it with D1.

rework: none task 032
