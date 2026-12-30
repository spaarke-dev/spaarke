# Task 159: one document re-file core (`DocumentRefileCore`)

Branch `task/wai-159-document-refile-core`, from origin/master 9fadfa7815. Rigor FULL, opus @ high, steps directional.
Review input: `notes/144-uac-r2-review-2026-12-04.md` (P-B / M2, R2-M1a/b/c, N3).

## What changed

- **New** `src/server/api/Sprk.Bff.Api/Services/Documents/DocumentRefileCore.cs`. It holds the sequence that `PUT /api/v1/documents/{id}` ran inline, moved rather than copied:
  1. AppendTo on every new parent, asked as the caller;
  2. the isolation read (a fault there means "unknown");
  3. `ReparentAsync` with `SecureExitCaller`;
  4. the `CoreAncestorRestamper.AfterWriteAsync` restamp, with `CancellationToken.None`;
  5. `SecureChildReconciler.AfterRefileAsync`, with `CancellationToken.None`, only when a parent moved.

  The file also adds `DocumentRefileRequest`, a caller of three kinds (`DocumentRefileCaller.ForRequest`, `ForImpersonatedUser` and `None(communicationId, appOnlyDataverse)`; see "Fix round"), and `DocumentRefileOutcome`.
- **Modified** `src/server/api/Sprk.Bff.Api/Api/DataverseDocumentsEndpoints.cs`. The PUT route builds the core and passes the request caller. It maps a deny to the same 403 and a refusal to the same 409. The handler-local `AuthorizeRefileTargetsAsync` and `RefileTargetOperation` were moved into the core.
- **New guard** `tests/Spaarke.ArchTests/DocumentReparentSingleCoreGuardTests.cs`.
- **Retargeted guards.** These ArchTests are not PUT-route tests, so this is a deviation, not an escalation. Their non-vacuity lists or exemptions named the route's type, and the code they check moved:
  - `RefileWriterAfterRefileGuardTests`: two non-vacuity lists, from `DataverseDocumentsEndpoints` to `DocumentRefileCore`.
  - `RefileWriterUnfileRuleGuardTests`: the `NeverUnfiles` entry, from `DataverseDocumentsEndpoints.MapDataverseDocumentsEndpoints` to `DocumentRefileCore.RefileAsync`, with the same reason (sprk_document only).
  - `ExternalDocumentNarrowingGuardTests`: the non-vacuity site, from `DataverseDocumentsEndpoints::AuthorizeRefileTargetsAsync` to `DocumentRefileCore::AuthorizeAsRequestCallerAsync`.
  - `RecordOwnerAssignmentCensusTests`: the `DataverseDocumentsEndpoints.cs` shape is narrowed to "seam caller (POST)", and `DocumentRefileCore.cs` is added as an unscanned writer.

  Before the retarget, 4 of 229 related ArchTests failed: the three non-vacuity "lost its signal" checks and the unfile-rule check, which reported a STALE entry and the core as an unlisted caller. All of them pass after.
- **New tests:**
  - `tests/integration/data-mutation/RecordOwnership/DocumentRefileCoreTests.cs` (core: step order and the three caller kinds);
  - `tests/integration/data-mutation/RecordOwnership/DocumentPutRefileStepsTests.cs` (route: the M1b steps no test pinned before).

## Placement decision (BFF hygiene, CLAUDE.md §10)

- **Placement:** in the BFF, at `Services/Documents/`, next to `DocumentContainerRelocator`. The core only sequences BFF services the route already injects: the ownership resolver, the restamper, the reconciler and `AuthorizationService`. There is no new background work, no AI dependency (ADR-013 does not apply) and no new endpoint.
- **DI:** none. The core is concrete (ADR-010), and the route builds it with `new` from services it already injects. No registration is needed.
- **Authorization:** the route's Write filter stays at the endpoint (ADR-008). The core is handed its caller and never makes one up.

## Component justification (CLAUDE.md §11)

**DocumentRefileCore**
1. **Existing:** the sequence existed only inline in the PUT route (`DataverseDocumentsEndpoints.cs` ~:186-269 at 9fadfa7815). `OwnedChildWrite.RefileAsync` is the generic child re-file and does not run the document's AppendTo-with-document-narrowing, its restamp, or this route's response mapping. Grep for `class .*Refile.*Core` found no match before this task.
2. **Extension:** the route's code is moved into the core, not copied. Extending `OwnedChildWrite` instead would fold a document-only path into the generic writer, which is the four-caller baseline this guard ratchets (task 156 delegates the other way).
3. **Cost of doing nothing:** the 144 mirror (task 154) and the delegated document re-file (task 156) would call `ReparentAsync` alone. Documents would move without the AppendTo check, the restamp of what is filed under them and the after-refile step, leaving wrong sharees, stamps or file releases (review P-B).

**DocumentReparentSingleCoreGuardTests**
1. **Existing:**
   - `RefileWriterUnfileRuleGuardTests` holds `ReparentAsync` callers to the unfile rule.
   - `RefileWriterAfterRefileGuardTests` holds them to the after-refile step.

   Neither restricts which code may re-file a `sprk_document`.
2. **Extension:** neither can be extended. Both are per-type IL scans with exemption lists by reason, while this rule is "one allowed site per table". Adding it to either would mix two rules in one exemption list.
3. **Cost of doing nothing:** a new `ReparentAsync` of `sprk_document` (the 154 mirror written directly, for example) compiles and passes every other guard while skipping the AppendTo check, the restamp and the after-refile step.

## Publish size (against a FRESH master build at 9fadfa7815)

Each tree was published with `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`. The base tree was `C:\wt159base`, detached at 9fadfa7815; it was removed afterwards with `scripts/worktree/Remove-WorktreeSafe.ps1`. Each publish folder was compressed with `Compress-Archive -CompressionLevel Optimal`, PDBs included.

| | master 9fadfa7815 | this branch | delta |
|---|---|---|---|
| Files | 186 | 186 | 0 |
| Raw bytes | 145,835,579 | 145,848,139 | +12,560 |
| Zip bytes | 43,987,985 (41.95 MB) | 43,994,168 (41.96 MB) | **+6,183 B (+0.006 MB)** |
| `Sprk.Bff.Api.dll` | 31,103,488 | 31,113,728 | +10,240 |

- The total is 41.96 MB: below the 55 MB review threshold and the 60 MB hard stop.
- The delta is far below the +5 MB justification bar.
- No package was added.
- `dotnet list package --vulnerable --include-transitive` reported no vulnerable packages.

**Conflict check:** the main session ran conflict-check. No open PR touches `DataverseDocumentsEndpoints.cs`.

## R2-M1b: each PUT-route step, before and after

"Before" means the original `DataverseDocumentsEndpoints.cs` from 9fadfa7815, swapped into this worktree with the core present but unused, then rebuilt. "After" means this branch.

- **Baseline suite:** the six existing PUT-route classes ran 71/71 before and the same 71/71 after, with identical names and outcomes (a Compare-Object of the two name lists showed no difference).
- **Gap tests:** the route tests below, plus `DocumentRefileTargetNarrowingTests`, ran 14/14 before and 14/14 after.

| M1b step | Test | Before | After |
|---|---|---|---|
| Write filter | `DocumentDestroyAuthorizationTests.PutDataverseDocument_NoCallerRewritesTheStoragePointer(rights: "ReadAccess", expected: Forbidden)` | pass | pass |
| Pointer-field 400 | Task 166 S-36 theory (5 cases) + `PutDataverseDocument_NoCallerRewritesTheStoragePointer(ReadAccess,WriteAccess → BadRequest)` | pass | pass |
| Index drop | `DocumentPutSearchIndexTests` (2) | pass | pass |
| 404 | **new** `DocumentPutReadStepsTests.Put_ADocumentThatDoesNotExist_Is404_AndWritesNothing` | pass | pass |
| Plain update when no parent changes | `Put_RenamingTheDocument_RestampsNothing`; core: **new** `RefileAsync_NoParentChange_IsAPlainWrite_ThenTheRestamp_WithNoReparent` | pass | pass (core: after only) |
| Parent document through `InternalPlaneDocumentNarrowing`, denied on fault | `DocumentRefileTargetNarrowingTests.Refile_ExternalCaller_UnderAHiddenDocument_IsTheNoAppendTo403` (5 cases, incl. `narrowing-fault`, `lookup-fault`) + 3 must-not-fire | pass | pass |
| Isolation fault = unknown | **new** `DocumentPutIsolationReadFaultTests.Put_MovingOutOfASecureMatter_WhenTheIsolationReadFaults_IsWritten_AndTakesNoSharesOff` | pass | pass |
| `SecureExitCaller` (F3) | `SecureChildOwnershipDocumentRefileTests`: `…ByAFullAccessHolderOnIt_IsReownedByTheNewMattersTeam`, `…ByTheDocumentsCreator_IsAllowed…`, `…ByAWriteOnlyHolder_Is403…` | pass | pass |
| `RecordOwnerRefused` 409 | `DocumentPut_FilingUnderAFlaggedButNotIsolatedProject_Is409WithTheStableCode_AndWritesNothing` | pass | pass |
| `ParentsUnchanged` gate | `DocumentPut_ReBindingTheMatterItIsFiledUnder_IsWritten_AndRunsNoStepAfterARefile` | pass | pass |
| Restamp on every update | `Put_RefilingTheDocument_RestampsItsChildren`, `Put_RenamingTheDocument_RestampsNothing` | pass | pass |
| Restamp never throws | **new** `DocumentPutWriteStepsTests.Put_WhenTheRestampOfAChildFails_TheUpdateStands_200` | pass | pass |
| Restamp with `CancellationToken.None` | core: **new** order test asserts every restamp read got a non-cancelable token although the core was given a cancelable one | (see deviation 2) | pass |
| `AfterRefileAsync` arguments (isolation func, Reconcile, caller, reparent answer) | `…TakesTheMirroredSharesOff`, `…ReleasesTheAnalysisFiledUnderIt`, `…SharesTheDocumentWithTheMattersSharees…`, `DocumentPut_ReFilingANeverIsolatedDocument_KeepsItsOwnShares` | pass | pass |
| Re-read 200 body | **new** `DocumentPutReadStepsTests.Put_AnswersTheDocumentAsItIsReReadAfterTheWrite` | pass | pass |
| 400 (ArgumentException) | **new** `DocumentPutWriteStepsTests.Put_WhenTheWriteRejectsAnArgument_Is400_WithTheMessage` | pass | pass |
| 409 RecordOwnerUnsettled | `Put_WhenTheRefiledOwnerCannotBeSettled_Answers409ReloadAndRetry` | pass | pass |
| 500 | **new** `DocumentPutWriteStepsTests.Put_WhenTheWriteFaults_Is500_AndNamesNoFault` | pass | pass |

## R2-M1c: the three caller kinds (core tests, `DocumentRefileCoreTests`, 13 after the fix round)

These are new surface, so they ran after only.

| Test | Kind | What it pins |
|---|---|---|
| `RefileAsync_ImpersonatedUser_RunsAppendToIsolationReadReparentRestampAndAfterRefile_InThatOrder` | impersonated | AppendTo (no reconciler reads yet), then the isolation read (before the reparent), then the reparent and the write, then the restamp (no reconciler reads between the reparent and the end of the restamp), then the after-refile step (reads after the restamp). Also `CallerSystemUserId`, a non-null `SecureExitCaller`, and restamp tokens that cannot be cancelled. |
| `RefileAsync_ClearOnly_AsksNoAppendTo_AndStillWritesRestampsAndRunsTheAfterRefileStep` | impersonated | A clear asks no AppendTo (it names no record) but is still a re-file: the reparent, the restamp and the after-refile step run. |
| `RefileAsync_NoParentChange_IsAPlainWrite_ThenTheRestamp_WithNoReparent` | any | Only an empty `ParentChanges` is a plain write. |
| `RefileAsync_RequestCaller_AsksAppendToAsTheCallerOnTheTarget_AndHandsTheReparentTheCaller` | request | AppendTo as the oid on `sprk_matters` with the caller's token; `CallerObjectId` = oid; `SecureExitCaller` set. |
| `RefileAsync_RequestCallerWithoutAppendTo_IsDenied_AndNothingIsWritten` | request | InsufficientRights; no reparent, write, restamp or reconciler read. |
| `RefileAsync_ImpersonatedUserWithoutAppendTo_IsDenied_AndNothingIsWritten` | impersonated | InsufficientRights; nothing written. |
| `RefileAsync_ImpersonatedUser_UnderAParentDocument_IsDenied_WithoutAsking` | impersonated | A parent document is denied (NoTarget) without asking: an impersonated user can be an external B2B guest, whose filing under a document needs the external document narrowing, which this caller cannot run (fail closed). |
| `RefileAsync_NoCaller_UnderTheCommunicationsStoredFiling_IsWrittenWithoutACheck_AndHandsTheReparentNoCaller` | none | The document is C's own; a target equal to one of C's stored regarding records (read by the core): no check; `SecureExitCaller` null. |
| `RefileAsync_NoCaller_AnAttachmentOfTheCommunicationsEml_IsTheCommunicationsDocument_AndIsWritten` | none | A document whose parent is C's .eml (`sprk_isemailarchive`, `sprk_relatedcommunication` = C) is C's document. |
| `RefileAsync_NoCaller_UnderARecordOutsideTheCommunicationsStoredFiling_IsDenied_AndNothingIsWritten` | none | A target that is not one of C's stored regarding records is denied (NoTarget). |
| `RefileAsync_NoCaller_ADocumentThatIsNotTheCommunications_IsRefused_EvenUnderItsFiling_AndNothingIsWritten` | none | A document of another communication, whose parent is not an .eml, is refused (NoTarget) even for a target in C's filing. |
| `RefileAsync_NoCaller_WhenTheMembershipReadFaults_IsDenied_AndNothingIsWritten` | none | A faulting read denies (SystemFailure). |
| `RefileAsync_NoCaller_MovingASecureDocumentOutOfItsSecureRecord_IsHeld_AndNothingIsWritten` | none | With the REAL resolver over `OwnershipDirectory`, the F3 refusal (`IsForbidden`) means no write, no assignment, no restamp and no after-refile step. |

## Guard: `DocumentReparentSingleCoreGuardTests`

The guard is a source scan of `src/server/**`, comments stripped. It enumerates every `.ReparentAsync(` call and reads the `EntityLogicalName = …` set inside that call's own parentheses.

- **Allowed:** the core; another string literal (a non-document table).
- **Fails:**
  - the literal `"sprk_document"` (in any letter case) outside the core;
  - a variable table, or a request built outside the call, in a file not in the ratchet baseline;
  - a STALE baseline entry.
- **Ratchet baseline (R2-M1a):** `OwnedChildWrite.cs`, `DataverseUpdateHandler.cs`, `UpdateRecordActionCore.cs`, `FieldMappingEndpoints.cs`, one call each. They were re-located by name; their runtime delegation to the core is task 156. These are the existing callers to report to uac-r2.
- **Enumerated on this branch (must-not-fire, passes):**
  - `FieldMappingEndpoints.cs:1900 (targetEntity)`
  - `IncomingAssociationResolver.cs:541 ("sprk_communication")`
  - `ThreadResolver.cs:576 ("sprk_communication")`
  - `DataverseUpdateHandler.cs:235 (entityLogicalName)`
  - `OwnedChildWrite.cs:2473 (table)`
  - `DocumentRefileCore.cs:102 (DocumentTable)`
  - `UpdateRecordActionCore.cs:431 (input.EntityLogicalName)`
- **Controls (seeded source):**
  - must-fire for a direct `"sprk_document"` and for `"Sprk_Document"` outside the core;
  - must-fire for a fifth generic caller (a variable table, and a request built outside the call);
  - must-fire for a STALE baseline entry;
  - must-not-fire for the core, a `"sprk_communication"` literal, a comment and a listed generic caller.
- **Code-review fix (F-class):** the document literal was first compared case-sensitively, so a `"Sprk_Document"` literal would have passed as a non-document table. It is now compared case-insensitively, with a must-fire seed for it. The seed failed before the fix (1 failed / 3 passed) and passes after (4/4).
- **Limits (K-class):** a call through reflection is not seen. Parentheses inside string literals in a call's arguments are not parsed. (Bare calls and method groups are covered since the fix round.)

**Seeding proof, done once on real source.** A temporary `src/server/api/Sprk.Bff.Api/Services/Documents/SeededDirectReparent.cs` held one direct `"sprk_document"` call and one variable-table call. The test run gave 1 failed / 3 passed. The file was then deleted, and the guard passes (4/4). The exact output:

```
A document is re-filed only through DocumentRefileCore (task 159, uac-r2 review R2-M1a): it runs the AppendTo check, the isolation read, ReparentAsync with SecureExitCaller, the ancestor restamp and the after-refile reconcile. Every ReparentAsync caller seen: src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingEndpoints.cs:1900 (targetEntity); src/server/api/Sprk.Bff.Api/Services/Communication/IncomingAssociationResolver.cs:541 ("sprk_communication"); src/server/api/Sprk.Bff.Api/Services/Communication/ThreadResolver.cs:576 ("sprk_communication"); src/server/api/Sprk.Bff.Api/Services/Dataverse/DataverseUpdateHandler.cs:235 (entityLogicalName); src/server/api/Sprk.Bff.Api/Services/Dataverse/OwnedChildWrite.cs:2473 (table); src/server/api/Sprk.Bff.Api/Services/Documents/DocumentRefileCore.cs:102 (DocumentTable); src/server/api/Sprk.Bff.Api/Services/Documents/SeededDirectReparent.cs:9 ("sprk_document"); src/server/api/Sprk.Bff.Api/Services/Documents/SeededDirectReparent.cs:19 (table); src/server/api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs:431 (input.EntityLogicalName)
Problems:
DOCUMENT re-file outside the core: src/server/api/Sprk.Bff.Api/Services/Documents/SeededDirectReparent.cs:9 calls ReparentAsync for sprk_document. Call DocumentRefileCore.RefileAsync instead.
NEW generic ReparentAsync caller: src/server/api/Sprk.Bff.Api/Services/Documents/SeededDirectReparent.cs (line 19, table table). It can reach sprk_document: re-file a document through DocumentRefileCore, or pass a literal non-document table.
```

## Suites

These are the counts before the commit; the counts on the committed tree are in the commit report.

- **ArchTests (full):** 3000/3000 passed.
- **Guard class:** 4/4 passed.
- **Related ArchTests before the retarget:** 4 failed, 225 passed of 229.
- **PUT-route baseline:** 71/71 before and 71/71 after.
- **Gap and narrowing route tests:** 14/14 before and 14/14 after.
- **New core tests:** 10/10.
- **Documents / Dataverse / RecordOwnership / Refile filter** over `Sprk.Bff.Api.Tests`: see the commit report.
- **BFF build:** 0 errors, 0 warnings (TreatWarningsAsErrors).

## Deviations

1. **Four guards retargeted** (listed above). They are ArchTests, not PUT-route tests, and no PUT-route test changed. The census gained an entry for the core's file; the existing entry's shape text was narrowed.
2. **`CancellationToken.None` on the restamp is pinned at the core only.** It is checked by capturing the tokens the restamp reads received; there is no route-level before test. A request abort cannot be timed deterministically between the write and the restamp through TestServer, and the call was moved verbatim (the diff shows the same argument).
3. **Impersonated caller with a parent-document target is denied (NoTarget) without asking.** An impersonated user can be a B2B guest flagged external; filing under a document for such a user needs the external document narrowing (`InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync`), which reads the HTTP request this caller does not have. Denying fails closed. Task 156 may revisit this if a delegated re-file must file under a parent document.
4. **No-caller kind** (as changed by the fix round). The core reads, app-only, whether the document is an email document of communication C and C's stored regarding records. It refuses any other document, and skips the AppendTo check only for a target equal to one of C's regarding records. Every other target is denied. A move out of a secure record is held by the resolver: `SecureExitCaller` is null, so F3 refuses before anything is written.
5. **Route comment.** The PUT route's head comment now names the core.

## Out-of-scope defects

None found that are clearly real.

- **Noted, not filed:** `src/client/office-addins/shared/taskpane/services/documentFilingService.ts:13` mentions `AuthorizeRefileTargetsAsync`. The method name still exists, now in `DocumentRefileCore`, so the comment is not wrong.

## Code review and ADR check (Step 9.5)

- **code-review:** one F-class finding, the case-sensitive literal in the guard, now fixed.
  - K4 (left): `ArgumentNullException.ThrowIfNull` on required members and the constructor's null checks. These are a public seam for tasks 154/156 and are kept.
  - Cohesion: the core file (412 lines) is cohesive. It holds one sequence plus its request, caller and outcome types.
  - Direction: `DataverseDocumentsEndpoints.cs` dropped about 176 lines and two private members (improved).
- **adr-check:** all applicable ADRs are compliant.
  - ADR-001: Minimal API unchanged.
  - ADR-002: one server-side owner for the document re-file invariant (improved).
  - ADR-008: the Write filter stays at the endpoint.
  - ADR-010: concrete class, not registered.
  - ADR-028: no auth change; the caller's own token is reused.
  - ADR-029: +6 KB.
  - ADR-038: module-boundary doubles only; no DI-registration or constructor-null tests.
  - Not applicable: ADR-013, ADR-007, ADR-052.

## Fix round (independent adversarial review, 2026-12-04)

The review found no behaviour change in the PUT route and three F2 items. All three are fixed.

1. **The no-caller "stored filing" was caller-supplied.** `DocumentRefileCaller.None(IEnumerable<EntityReference>)` accepted any list, so an app-context writer could name its own targets as "the filing" and skip AppendTo, for any document. **Option (a) chosen:** `None(Guid communicationId, IGenericEntityService appOnlyDataverse)`. The core now reads, app-only:
   - the document: it is C's only when its own `sprk_relatedcommunication` is C, or its `sprk_parentdocument` is an .eml (`sprk_isemailarchive`) whose `sprk_relatedcommunication` is C (R2-S4). Otherwise NoTarget, nothing written;
   - C's typed regarding lookups (`RegardingFieldMap.AllRegardingFields`, the one regarding vocabulary every communication read uses), as entity references. A target is allowed without AppendTo only when it equals one of them by table and id.

   A read fault denies (SystemFailure). **Why (a), not (b):** C's regarding references are read through an existing single source of truth (`RegardingFieldMap`), compared by table and id, so no column-slot mapping is built here; that mapping (which document column each record goes to) stays task 154's. Which email documents the mirror selects (Q5: hand-linked documents out of scope) is also 154's; this check only stops a document that is not C's. The app-only reader is handed in with the caller (as `ForImpersonatedUser` takes its access seam), so the route and the core's constructor are unchanged. **Before/after:** the old signature allowed the bypass by construction (any list); the new tests for a document of another communication, a target outside C's filing and a faulting read can only be written against the new signature.
2. **The guard missed a bare call** (`await ReparentAsync(new RecordReparent { EntityLogicalName = "sprk_document", … })` inside `RecordOwnershipResolver`, the likely shape of 154's call). The scan now matches bare calls and skips declarations (a type or modifier before the name; `=> ReparentAsync(` is a call). **Method groups:** a companion check, `EveryCompiledReparentAsyncReference_IsACallTheSourceScanSees`, reads the compiled BFF with `IlCallScan` (which sees `ldftn`/`ldvirtftn`): every type whose IL references `ReparentAsync` on an `IRecordOwnershipResolver` must be a type in whose file the source scan saw a call. Must-fire / must-not-fire controls for both.
3. **Doc comments on clears.** A clear is a re-file (reparent, F3, after-refile step); only an empty `ParentChanges` is a plain write, with `CancellationToken.None` as on master. Corrected in the core's class summary, `RefileAsync`, the target-check comment, `DocumentRefileRequest.ParentChanges`, the PUT route comment and two test messages. The impersonated parent-document reason now names the external B2B guest and the narrowing it would need.

**Seed outputs.**

- Bare-call must-fire against the OLD regex (dot required): 1 failed / 6 passed; `Guard_MustFire_ABareDocumentReparentInTheResolver_IsReported` got no problems. With the new regex: 7/7.
- Real source, once: a temporary bare call inside `RecordOwnershipResolver` and a temporary `Services/Documents/Seed159MethodGroup.cs` holding `resolver.ReparentAsync` as a method group. 2 failed / 5 passed; both seeds were removed and the guard passes 7/7. The exact output:

```
DOCUMENT re-file outside the core: src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs:2170 calls ReparentAsync for sprk_document. Call DocumentRefileCore.RefileAsync instead.
UNSEEN compiled reference: Sprk.Bff.Api.Services.Documents.Seed159MethodGroup references IRecordOwnershipResolver.ReparentAsync, but the source scan sees no ReparentAsync call in its file (a method group passed as a delegate, or another shape the text cannot read). Call it directly so the guard can read its table, or re-file a document through DocumentRefileCore.
Compiled callers: Sprk.Bff.Api.Services.Documents.Seed159MethodGroup, Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver, Sprk.Bff.Api.Services.Documents.DocumentRefileCore, Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler, Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite, Sprk.Bff.Api.Services.Communication.IncomingAssociationResolver, Sprk.Bff.Api.Services.Communication.ThreadResolver, Sprk.Bff.Api.Services.Ai.Nodes.UpdateRecordActionCore, Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints
```

**Scoped re-check (2026-12-04).**

- **F4, fixed:** the guard took any `?` before a bare `ReparentAsync(` as a nullable type, so a ternary (`flag ? ReparentAsync(…)`) and `x ?? ReparentAsync(…)` were missed. Now a `?` marks a declaration only when written right after `>`, `]` or a name (`Task<X>?`, `T?`); a `?` after a space and `??` are calls. Must-fire seeds for both forms and a must-not-fire `Task<RecordOwnerResolution>? ReparentAsync(` declaration were added.
- **K1 (known limit):** the IL companion is file-granular: a method-group `ReparentAsync` added to a type whose file already has a seen call (e.g. the four baseline files) evades both scans; there it can only be one more generic caller, since no table is visible.
- **K2 (known limit):** `DocumentRefileCaller.None` cannot check that the `IGenericEntityService` it is given is app-only; task 154's wiring must pass the app-only seam (stated on `None`'s doc comment).
- **Optional tests added:** an attachment whose parent .eml is linked to another communication is refused (NoTarget); a fault on the parent-.eml read denies (SystemFailure).
**Suites after the fix (before commit):** the five affected ArchTest classes 119/119 (guard 7/7); the affected unit tests 97/97 (core 13/13). Counts on the committed tree are in the commit report.

rework: none task 159

## uac-r2 access review of #3708 (2026-12-05): PASS, plus K2 and K3 added here

uac-r2 passed the head 3f94625e77 on all seven conditions with no F-class finding. It raised three known limits that must be closed before any code builds a `None` or `ForImpersonatedUser` caller.

- **K1 (binding on task 154, not this PR):** the core skips every check for a cleared lookup, for every caller kind; only F3 applies, when the move leaves a secure record. Task 154 must:
  - for `None`, refuse any `ParentChanges` key that is not a document column mapped from C's regarding fields;
  - for `None` and `ForImpersonatedUser`, refuse clearing `sprk_parentdocument`.

  Written into `tasks/154-email-filing-mirror-in-reparent.poml` as a constraint and a negative criterion.
- **K2, fixed here:** `DocumentRefileCaller.ForImpersonatedUser(Guid.Empty, …)` now throws `ArgumentException`, as `None` does for an empty communication. New test: `DocumentRefileCoreTests.Callers_ThatNameNobody_AreRefused_WhenBuilt`.
- **K3, fixed here:** the new guard `tests/Spaarke.ArchTests/DocumentRefileCallerSitesGuardTests.cs` has an EMPTY registry of callers. A file must be registered there to build `DocumentRefileCaller.None` or `.ForImpersonatedUser`, so tasks 154 and 156 register each caller in their own PR, where the reviewer checks K1.
  - **What it checks:**
    - Source (`src/server/**`, `//` and `/* */` comments stripped): the qualified name, called or used as a method group, and any `using static` of `DocumentRefileCaller`.
    - Compiled (`IlCallScan`): any BFF type whose IL references either factory (a call or an `ldftn`), whatever the receiver.
    - A registered entry with no caller is STALE.
  - **Controls:**
    - Must-fire: seeded source (5 forms) and seeded compiled types (a call and a method group).
    - Must-not-fire: `ForRequest`, `DocumentRefileCallerKind.None`, comments, and a registered caller.
    - A STALE entry fires.
  - **Seeding proof on real source, once:** a temporary `Services/Documents/Seed159K3.cs` calling `DocumentRefileCaller.None` gave 2 failed / 4 passed. The two failures were `UNREGISTERED caller: …Seed159K3.cs:8 builds DocumentRefileCaller.None` and `UNREGISTERED compiled caller: Sprk.Bff.Api.Services.Documents.Seed159K3 …`. The seed was removed and the guard passes 6/6.
- **Suites before commit:** full ArchTests 3009/3009, the two guard classes 13/13, `DocumentRefileCoreTests` 16/16.