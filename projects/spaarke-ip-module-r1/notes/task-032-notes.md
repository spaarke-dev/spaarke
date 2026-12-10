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
  - **Corrected after the uac-r2 review:** no production caller passes an IP regarding to this association path today. The only live new path for a communication is the AI email draft (`EmailDraftToolHandler` -> `RecordCreationService`), and it checks AppendTo on the regarding record **as the caller** before anything else (`CallerWriteAuthorization.CheckCallerMayAppendToRecordAsync`). `PostToRecordThreadAsync` (the external plane) now refuses an IP record itself (review fix F4).
  - Not reachable yet: the HTTP send route, because `CommunicationRecordAuthorizationFilter` refuses an association whose type has no `EntitySetName` (D1).
- **To Do**: lookup, all five pair fields (type from `sprk_recordtype_ref` IPRT, id, name, url, and the number when the writer holds it) and the family stamp. **Corrected after the uac-r2 review:** no production caller passes an IP regarding to the To Do builder today; the wiring is ready for the IP UI tasks.
- **Task (`sprk_event`)**: lookup, pair (type, id, name, url), family stamp. The owner question names the family and the right. The playbook node path is live; since review fix K the node executor (`CreateTaskNodeExecutor`, not `TaskActionCore`) asks the acting user's AppendTo and Read on the regarding record first. A person's run whose user is unresolved is refused (review fix F1), and a system run with no acting person cannot file under an IP record. Other `TaskActionCore` callers do not run this check (see the known limits under "uac-r2 review fixes").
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

## uac-r2 review fixes (range e2dfc55875..eece5e03eb reviewed)

Fix range: `eece5e03eb..` the notes commit on `ip-r1/task-032`: c9e33c1aa7 (F4), fc76681be9 (K), 8a6718541a (F3), 7e2ecaee92 (route negatives), then these notes. Every new test below failed before its fix (production code restored from the pre-fix copy, tests kept): **8 failed** (F4: 2, K: 6), then all pass. The two route tests pin a refusal that already held, so they passed before and after by design.

| Item | Fix | Where | Tests |
|---|---|---|---|
| **F4** `PostToRecordThreadAsync` (app-only, external plane) accepted the IP family and right once task 032 put them in `RegardingLookupMap` | Refused inside the method, in its existing 400 `VALIDATION_ERROR` shape, for a non-grant root (`SecureChildLineage.IsNonGrantRoot`: the family) or a Never table (`NeverExternalTables`: the right and its child tables). Nothing is read or written | `CommunicationService.cs:2323` (`IsNeverAnExternalThreadPostTarget`), `:2371` (the check) | `IpRegardingTargetTests.cs:237` must fire (family, right, right link: 400, no create); `:252` must not fire (of every map key only the two IP keys are refused; a matter is not); `:263` a matter post passes the type check and is written |
| **F3** the 191b ratchet exempted whole types, so a new visibility map inside an exempt type passed | Exemptions are now per static member, each with the EXACT set of Never names it may hold. A NEW member, a CHANGED set (added or removed) and a STALE entry all fail. A string in a static constructor is attributed to the first static field stored after it. The maintenance procedure is in the test file's remarks. The 24 members found are all in the 15 types already exempt, with their reviewed reasons | `ExternalDocumentNarrowingGuardTests.cs:1824` (maintenance procedure), `:1842` (per-member exemptions), `:1984` (the comparison), `:2029` (the detector), `:2069` (`MemberKey`), `:2103` (control fixture) | The existing must-fire control kept (`:1930`, now keyed per member); new `NeverTableRatchet_IsPerMember_MustFireAndMustNotFire` (`:1946`): a second map in an exempt type fires, a changed set fires both ways, a stale entry fires, the exact list passes. Under per-type keying (the old behaviour) it fails |
| **K** playbook-created tasks are app-only with no caller check; a config naming `sprk_ipright` reached IP | `CreateTaskNodeExecutor`: for a regarding the task is FILED under (`TaskActionCore.FilesRegarding`), with an acting user, Dataverse's rights for that user (`CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync`, Principal = the user) must include AppendTo **and** Read, else `task_regarding_access_denied`. Unreadable rights give `task_regarding_access_unverified` (fail closed). With no acting user, today's behaviour, but an IP target (`TaskActionCore.IsIpRegardingTarget`) is refused with `task_regarding_ip_needs_a_person`. Same refusal shape as the existing regarding refusal (`NodeOutput.Error`, `ValidationFailed`, nothing written). **Deviation from the brief:** `CheckCallerMayAppendToRecordAsync` needs the caller's own client (an OBO `IDataverseUserClient`), and a playbook run has none (`NodeExecutionContext` carries only `UserId`; scheduled runs are background). The app-only principal-rights probe is the existing equivalent (`NotificationRecipientAccess` asks the same way) | `CreateTaskNodeExecutor.cs:57` (scope factory, optional), `:141` (the check), `:310` (`RegardingAccessRefusalAsync`); `TaskActionCore.cs:144`, `:152` | `CreateTaskNodeExecutorRegardingAccessTests`: refused without AppendTo, without Read, with none (3); unreadable rights refused (1); with AppendTo + Read on a right, created with lookup and family stamp; a matter with rights is created as before; no acting user and a matter is created with no rights asked; no acting user and an IP target is refused (2) |
| **Route negatives** | No code change: pins that the HTTP send and ad-hoc task routes refuse an IP regarding even when the caller holds every right on it (`EntitySetName` lists no IP table until 032b) | `CommunicationRecordAuthorizationContractTests.cs:425` (create-task: 403 `CreateTaskDenyReasonCode`, nothing created), `:445` (send: 403, the same body as an unaddressable target, nothing sent) | 4 cases (family, right on each route) |
| **Notes** | Reachability corrected: no production caller passes an IP regarding to the To Do builder or the `CommunicationService` association path today. The live new path is the AI email draft, which checks AppendTo as the caller first. The playbook task path is checked in the node executor since fix K | this file, "Effect per writer" | — |
| **Storage** | Unchanged; it goes to the owner | — | — |

**Results after the fixes:** BFF and test builds 0 warnings, 0 errors. New tests 27/27. Targeted unit filter (Communication, ExternalMessage, CreateTaskNode, TaskActionCore, EmailDraft, Todo, Ip): 12,866 passed, 0 failed, 11 skipped. Full ArchTests: 3132/3135, only the 3 known failures (022b access-permission tables, Core User linking ratchet, ISS-039 seed).

**Proof count correction:** the F4 must-fire case for `sprk_iprightlink` passes on the old code too (that table was never in `RegardingLookupMap`), so it is a pin, not a proof. It is not among the 8 counted above.

### Second review round (uac-r2 accepted F4 and F3)

| Item | Fix | Where | Tests |
|---|---|---|---|
| **F1** fix K treated `UserId == null` as a background run and never read `StartedBy`. An HTTP run is a person's run, and its `UserId` stays null when `ResolveCallerSystemUserIdAsync` gets no answer (`PlaybookOrchestrationService.cs:138-159`), so such a run created the task app-only and asked no rights, against `NodeExecutionContext.StartedBy`'s contract | `RegardingAccessRefusalAsync` now gates first on `PlaybookRunWriteIdentity.TryResolve(context.StartedBy, context.UserId, out _)`, the gate `UpdateRecordNodeExecutor` uses. A person's run with no usable user is refused `task_regarding_access_unverified`; nothing is read about the record and nothing is written. A system run keeps fix K's behaviour. The helper takes the node context (the `PlaybookRunIdentityTests` guard forbids holding a `PlaybookRunStartedBy` in a variable) | `CreateTaskNodeExecutor.cs:143` (the helper), `:146` (the gate), `:317` (the call) | New `APersonsRunWhoseUserIsUnresolved_IsRefusedUnverified_AndNothingIsWritten` (matter, right): **both fail on the old executor** (the matter was created; the right got the IP-needs-a-person code), pass after. The two no-acting-person tests are now explicit system runs. Two older mapping tests (`CreateTaskNodeExecutorTests.ExecuteAsync_WithRegardingObject_SetsODataBind`, seam `ExecuteAsync_WithFullConfig_BuildsExactSprkEventTaskFieldSet`) filed a matter on a default Person context with no user; they are now marked as system runs, which is what they exercise |
| **F1, round 2** the `TryResolve` gate ran only for a regarding the task is filed under, so a person's run with no resolved user still created an UNFILED task (no regarding, or a non-parent type) app-only, owner from config `ownerId` | The gate moved to right after `Validate` in `ExecuteAsync`, so it covers every create; the copy inside `RegardingAccessRefusalAsync` is removed. Code: **`playbook.run_user_unresolved`** (`PlaybookRunWriteIdentity.RunUserUnresolvedCode`, as the error code and message prefix, `UpdateRecordNodeExecutor`'s exact shape), chosen over `task_regarding_access_unverified` because an unfiled task has no regarding to be unverified. System runs unchanged | `CreateTaskNodeExecutor.cs:234` (the gate) | `APersonsRunWhoseUserIsUnresolved_WritesNothing_FiledOrUnfiled` (matter, right, no regarding with `ownerId`, non-parent `sprk_recordtype_ref` with `ownerId`): the two unfiled cases **fail on `0c3105499e`** (the task was created), pass after; the matter and right cases fail there only on the code (they were already refused by F1). Must-not-fire `ASystemRunWithNoActingPerson_AnUnfiledTask_IsCreatedAsBefore` (no regarding, non-parent): passes before and after. The shared contexts of the older mapping tests (`CreateTaskNodeExecutorTests`, the seam suite) and `PlaybookExecutionTests.CreateTaskNodeExecutor_WithValidConfig_CreatesTask` are system runs. Not fixed here, filed as #4039: the Debug log of the rendered subject, and an unparseable regarding id creating an unfiled task. Results: builds 0/0; CreateTaskNode/TaskActionCore/Playbook 1,834 passed, 0 failed, 1 skipped; `PlaybookRunIdentity` 51/51; ArchTests filter (Task 146, PlaybookRunIdentity) 34/34 |

**Known limits (K), accepted or recorded:**

- **K-a: `IActionSeam.CreateTaskAsync` does not run the new check.** `ActionSeam.cs:116` goes straight to `TaskActionCore`; its callers are communication enrichment (`CommunicationEnrichmentService.cs:1445`, `:1905`) and the RI action (`CommunicationRiActionService.cs:215`). Their regarding is the record the communication is already filed under, not a value from playbook config, so no new record is reached through it. The rights check lives in the node executor only.
- **K-b: scheduled per-user runs check the fan-out target user's rights.** `PlaybookSchedulerJob` (`:509`) starts a System run with `Parameters["userId"]` = the user it targets, and the app-only path puts that into the node context's `UserId` (`PlaybookOrchestrationService.cs:218`); the check asks that user's AppendTo and Read. uac-r2 accepted this.
- **K-c: a system run with no user still files a non-IP regarding app-only with no check.** That predates task 032 (fix K only added the IP refusal on that path). Filed as a cross-project issue by the main session.

**Results after F1:** BFF and unit-test builds 0 warnings, 0 errors. Targeted filter (CreateTaskNode, TaskActionCore, Playbook): 1,830 passed, 0 failed, 1 skipped. Full ArchTests: 3132/3135, only the 3 known failures (022b access-permission tables, Core User linking ratchet, ISS-039 seed). Fix commit: 0c3105499e.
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
