# Task 161: pick path, a secure owner is never placed in a container that is not secure (ISS-048, #3988)

Worktree `C:\wt161`, branch `task/wai-161-pick-path-secure-container`, from origin/master 3055440839 (the #3987 merge).
First built as a refusal (e6c75f41c6); reworked to **option P, place it securely** (uac-r2's ruling, 2026-12-11).

## 1. As built (option P)

`OfficeService.SaveCoreAsync`, the save's container block, final `else` branch (the regular path: the container comes from
`ResolveContainerAsync(request, …)`, i.e. the pick or the caller's business unit):

```csharp
if (createdDocumentOwner is { IsSecureOwner: true } && !containerIsSecure)
    → ResolveSecureOwnerContainerAsync(request, createdDocumentOwner, emailCommunicationId)
```

- `createdDocumentOwner` is the owner the created document gets on this branch (`filedOwner ?? documentOwner`). It is asked over the
  document's record AND its communication C (`OfficeDocumentPersistence.DocumentOwnershipOf(target, relatedCommunicationId, …)`).
  `RecordOwnerResolution.IsSecureOwner` exists on that answer (escalation trigger 1 does not fire).
- `ResolveSecureOwnerContainerAsync` (new private helper) resolves the container ONLY from C, server-side:
  `_containerResolver.ResolveForRecordAsync("sprk_communication", C)` (`relatedCommunicationId`, the id the owner was asked with).
  Never the pick, the request or the client. A `ResolvedSecure` answer is used; the save proceeds (202).
- **The document stays filed to the pick (D3) and is stored in C's secure container.** Its filing lookup, owner (the Secure Record
  owner team), Access Permission and communication link are written as before; only the storage location moves. Matter readers
  without secure access gain no new reach: the row is owned by the Secure team (they could not read it before 161 either), and the
  file sits in C's secure container, whose members are the secure record's, not the matter's. Before 161 the file sat in the
  matter's (or the caller's business unit's) shared container, readable by that container's members.
- The job payload carries the same container, so an email save's attachment children (worker) go to the same secure container.
- Refusals (all before the job row, upload, document row, document update, communication write and finalization message):

| Case | Answer (uac-r2 accepted these codes) |
|---|---|
| No C (`relatedCommunicationId` null/empty) | OFFICE_014, not retryable, names no record (helper) |
| C resolves to no container, or a non-secure one (`ResolvedFallback`, `Unresolved`, a returned `FailClosed`) | OFFICE_014, not retryable (helper) |
| C's secure root has no container | the resolver's `secure_record_container_missing`, not retryable (detail names the table only, no id) |
| A read of C or its root faults / times out | the resolver's `container_ancestor_unresolved` (503 from the resolver, retryable); any other exception: `OFFICE_INTERNAL` (500, retryable) |

  The coordinator's text expected `OFFICE_INTERNAL` for a fault on C's resolution; the actual existing answer for an unreadable
  root is the resolver's own transient refusal `container_ancestor_unresolved` (retryable), which the save's existing
  `SdapProblemException` catch returns. Both are retryable refusals, never a pass. Pinned by test.

- Not shared with C2: the POML forbids changing `ResolveFiledContainerAsync`, and the two placements differ (C2 refuses; P moves the
  storage). No new service, interface, DI registration, package or error code.

Escalation trigger 2 does not fire: a pick that is itself secure (or a child of a secure root) resolves `ResolvedSecure`, so a secure
owner there takes the pick's container as before (test `ASecureOwner_WithTheSecurePicksOwnContainer_IsSavedInThatContainer`).

### Can a secure owner have no C? (the no-C refusal)

On the regular path the owner question names the pick, C and the caller. `IsSecureOwner` is set only for the NAMED Secure Record
owner team (never a business unit's default team). With no C, it can be secure only through the pick: the pick is secure or a child
of a secure root. `RecordContainerResolver` then answers `ResolvedSecure` (its own or the root's container) or refuses, so the P
branch is not reached. A no-record save has no pick and no C, so its owner is the caller's business unit's default team, never the
named Secure team. So with consistent data a secure owner with no C does not reach the P branch. The refusal is the fail-closed
guard for a divergence between the ownership resolver's ancestry walk and the container resolver's (a link one follows and the other
does not, or a record that became secure between the two reads). **For Word saves and no-record saves, P therefore means: no change
in practice (no C to store with); if the owner is ever secure while the container is not, the save is refused (OFFICE_014).**

### B: the caller's Read on C before P uses C's container (uac-r2 2026-12-11, via the coordinator)

On the P branch only (the created document's owner is secure and the pick's container is not), before
`ResolveSecureOwnerContainerAsync` and before any write, `CallerReadOfCommunicationRefusalAsync` asks the CALLER's rights on C with
M5's primitive, `_callerAccess.GetCallerRightsForRecordsOrUnknownAsync(TokenHelper.ExtractBearerTokenOrNull(httpContext), …)`, over
one question with the fixed entity set `sprk_communications`. M5's entity-set map (`TryResolveFilingEntitySet`) is not used and not
changed: `RegardingNameFields.EntitySetName` deliberately lists no communication (pinned by `RegardingNameFieldsTests`). Read only;
Append To is not asked (C is not filed to). `httpContext` is a parameter of every `SaveCoreAsync` path, as on the Filed path.

| Answer | Result |
|---|---|
| Read held | P proceeds into C's secure container |
| No Read | OFFICE_014, not retryable, "This item belongs with a secure record you do not have access to…" (names no record) |
| No answer (null: an OBO or transport fault) | M5's undecided refusal, `EmailFilingUndecided(CommunicationUnreadable)`: OFFICE_014, retryable |
| The probe throws | the save's existing catch: `OFFICE_INTERNAL`, retryable (the "OrUnknown" probe normally answers null instead) |

A save that does not use C's container (a non-secure D3 save, a secure pick's own container, the Filed path, an attachments add) asks
nothing new. Consequence: someone who is not a member of the secure team cannot save an email of a secure communication on the pick
path; they could not read it after saving anyway (it is owned by the Secure team and stored in C's secure container).

### A: secure-owned children never go into a shared .eml drive (uac-r2 2026-12-11, narrowed by the coordinator)

At both add compares (the key-matched add when not Filed; `PlanNamedEmailAttachmentAddAsync`), before the capture and any write: when
the .eml's drive IS the pick's (or the caller's) container and that container is not secure, `AddsChildrenMayBeSecureOwnedAsync`
decides whether the children's team (`AddOwnerAsync`: the .eml's copied team when 155e F3 copies it, else the add's resolved owner,
asked over the pick, the .eml row's own C and the caller) is secure; if so the add gets today's mismatch answer (key-matched:
duplicate; named: OFFICE_009). The .eml's drive is then not C's secure container (that case is F-A's, which passes the compare).

- Rule 1: the children's team IS the resolved owner's: the resolver's `IsSecureOwner` answers. No extra read, so an ordinary add reads
  nothing new. A pre-161 .eml whose C is still secure is refused here.
- Rule 2: the copied team DIFFERS from the resolved owner's: `SecureChildShareSynchronizer.ResolveSecureOwnerTeamForCopyGateAsync`
  (`_genericEntityService`, an injected `IConfiguration`). Equal to the returned team: refused (a pre-161 .eml whose C stopped being
  secure). A refusal (cannot be told) or an exception: refused, fail closed. No Secure unit (null, null) or another team: unchanged.

§11. Existing: the static `ResolveSecureOwnerTeamForCopyGateAsync` and its two callers (`FieldMappingPushSourceGate.For`,
`SendTimeFieldMapping`). Extension: reused as is; `IConfiguration` is framework-registered (no new registration, service or package).
Cost of doing nothing: secure-owned children keep landing in a shared drive (an .eml saved before option P).

A pre-161 .eml in that state takes no new attachments until #4103's repair.

Test world (ours, `OfficeVersionSaveWorld` in `tests/integration/contract/Api/Office/OfficeEndpointsContractTests.cs`): a
`businessunit` read by `name` (the Secure unit lookup) now answers none by default, "no Secure Record business unit"; it used to
answer the root unit, which the lookup read as a unit with no Secure team (a refusal). Opt-ins: `HasSecureRecordBusinessUnit` and
`SecureRecordOwnerTeamId` (a `team` read in that unit). The hierarchy read and the container `like` read are unchanged.

## 2. Sites in `OfficeService.cs`

| Site | Creates a document with a resolved owner? | 161 |
|---|---|---|
| Save, container block, `else` (D3 email on the pick, standalone attachment on the pick, Word document save, no-record save, submission .eml) | Yes | **Covered (P)** |
| Save, container block, Filed branch (`ResolveFiledContainerAsync`) | Yes | Already covered by 155f C2; unchanged |
| Save, container block, version save (`versionTarget`) | No: a new SPE version of an existing document; no document created, owner not resolved, no new placement | **Out of scope** |
| Save, container block, attachments add (`attachmentAdd`, tasks 138/141/155h): `derivedContainerId = attachmentAdd.DriveId` | Children, placed in the existing .eml's own drive, with the .eml's own owner team when it has a filing | **Out of scope**: no new placement decision (the .eml's own drive and owner); see finding F-A |
| Key-matched add and named add, `ResolveContainerAsync` compares | Compare only (a mismatch drops or refuses the add) | **Fixed (F-A)**: an .eml P stored in C's secure container is expected there (`IsEmlInItsSecureOwnersContainerAsync`) |
| Editable copy of a canonical (`copyOwner`, UAC 194b V-fix 3) | Yes, owner re-asked AFTER the upload | Out of scope; see finding F-B |

## 3. Findings outside 161 (reported to the coordinator; not filed here)

- **F-A, attachments add (tasks 138/141, key-matched and named): FIXED in this task (9dd27e7127).** Caused by P: a new .eml
  with a secure owner is stored in C's secure container, but both add paths required the .eml's drive to equal
  `ResolveContainerAsync(request)` (the pick's). So a later add was dropped (key-matched: the duplicate answer, the new attachments
  silently not saved, the class of the Codex P2 fixed in 155h) or refused (named add: 403 OFFICE_009).
  **Fix.** On both compares (key-matched when `resaveFiling` is null; `PlanNamedEmailAttachmentAddAsync`), when the pick's container
  is NOT secure and differs from the .eml's drive, the new private helper `IsEmlInItsSecureOwnersContainerAsync` decides the
  expected container by P's own rule, and the add proceeds only when it returns true:
  1. C is the .eml row's own communication: the key-matched add's `resaveCommunicationId` (155h `CommunicationOfEmlAsync`), the
     named add's `plan.CommunicationId` (the row's link); never the request's Message-ID. No C: false.
  2. The owner is asked the add's own owner question (pick, C, caller; the same `DocumentOwnershipOf` call the owner step makes
     later). It must be owned and `IsSecureOwner`.
  3. **Which owner.** The children get the .eml row's own team when its filing is copied (155e F3: C set, `CopyOfEmlFiling` non-null,
     `Filing.OwningTeamId` set), else the add's resolved owner. Both count: the add's resolved owner is the only source of
     `IsSecureOwner` (a bare team id says nothing, and asking "is this the Secure team" needs configuration `OfficeService` does not
     have; no new dependency), and the .eml's team is what the children actually get. So the copied team must EQUAL the resolved
     Secure team; any difference (the .eml's team is not the one the secure answer names) is false.
  4. The container is P's: `ResolveSecureOwnerContainerAsync(request, owner, C)` (reused; no new service), which must be
     `ResolvedSecure` and equal the .eml's drive.
  Every other outcome keeps today's mismatch answer: no C, an owner that is not secure, a different team, C with no or a non-secure
  container, a container that is not the .eml's drive, and any exception (logged; fail closed). A secure pick container, the Filed
  path (155h `ResolveFiledContainerAsync`) and the editable copy (F-B) are unchanged. On a match the children land in the .eml's
  own drive (`derivedContainerId = attachmentAdd.DriveId`, unchanged). The remaining window (an .eml saved BEFORE 161 with a
  secure owner in a shared container) is unchanged: its drive equals the pick's, so the compare passes as before.
- **F-B, editable copy of a secure canonical.** The copy does NOT land in the canonical's drive. The upload goes to
  `derivedContainerId` (`OfficeService.cs:1490`, upload at `:1534`), decided before the upload from `createdDocumentOwner`, which is
  asked without the canonical (the canonical is only known from the uploaded item, `:1622`). The owner is then re-asked with the
  canonical as a Secure-only parent (`:1625`) and the row is created with that team (`:1664`, create `:1670`). So a copy of a secure
  canonical saved to an ordinary pick, with no secure C, is uploaded to the pick's container and created owned by the Secure team:
  its drive differs from the canonical's secure container. P does not reach it (the pre-upload owner is not secure). uac-r2's
  `OfficeCopyOfCanonicalOwnershipTests.ACopyOfASecureCanonical_IsCreatedOwnedByTheSecureTeam_AndLinked` pins that it saves today
  (it asserts the owner, not the container). The bytes are the caller's own copy of content they already hold, but the secure-owned
  row's file sits in a shared container. Any fix is post-upload (move or delete-and-refuse): uac-r2's decision.
- **Ordering, unchanged by 161.** The email capture (a new communication's create, race-proof on the Message-ID) and task 121's
  filing of an unfiled existing communication run before the owner question (194b R4-2, by design). A refusal here writes no job
  row, upload, document or finalization message, but a NEW capture's communication exists, as mailbox intake would create it.
- **Test helper fix.** `EmailFilingSaveHost.KnownTablesRegistry` (task 155f, our file) did not answer
  `GetSecurableContainerOwnersAsync`, so any secure-root walk under `KnownNonSecurableTables` threw a NullReferenceException (500).
  It now answers as the world's own registry does.

## 4. Tests

`tests/integration/data-mutation/OfficeVersionSave/OfficeSavePickPathSecureOwnerContainerTests.cs` (34), on the shared host
(`SharedHostTest<OfficeVersionSaveEmailFilingHost>` + `EmailFilingSaveHost`; no `WithWebHostBuilder`, no ratchet or budget entry):

- P (202): an email on the pick, and a standalone attachment on the pick, with C Suggested to a secure project X and a secure owner:
  stored in X's container (not the pick's default), owned by the Secure team, filed to the pick, linked to C, the job payload carries
  X's container, C not written.
- Must fire, with the zero-write assert (no job row, upload, document create or update, finalization message or communication write):
  (a) C Suggested to an ordinary matter (no container) → OFFICE_014; a new capture (C under nothing) → OFFICE_014; (c) the read of C's
  secure root faults → `container_ancestor_unresolved`, retryable; C's secure root has no container → `secure_record_container_missing`;
  no C: a Word save and a no-record save with a secure owner → OFFICE_014.
  (b) "C resolves to a non-secure container" (`ResolvedFallback`) is not expressible: this world stamps no business-unit container on a
  communication. It takes the same `!ResolvedSecure` branch as (a).
- Fail closed on the pick's own container (unchanged): the pick's read faults (`OFFICE_INTERNAL`, retryable); the pick is secure with
  no container (`secure_record_container_missing`).
- Must not fire: a secure owner with the secure pick's own container; a non-secure owner on the pick even with C under a secure record
  (stays in the pick's container); non-secure Word and no-record saves.

uac-r2's two 194b R4-2 tests in `OfficeEmailDocumentCommunicationLinkTests` (permitted edit, comment
`// uac-r2 2026-12-11, ISS-048 P: stored in C's secure container`): their owner and worker checks are kept, plus an assert that the
created document's container is C's secure container and not the matter's. Their host's registry knows no `sprk_communication`, so C's
secure container is stated through the world's secure-record stand-in (`World.SecureRecords[("sprk_communication", C)]`); the real
walk from C to its secure root is covered in the new class.

F-A (8, 9dd27e7127): a key-matched re-save and a named add to an .eml P stored in C's secure container add B there (202, the
payload and the worker's child in X's container, owned by the Secure team); fail closed with zero writes (only the first save's job,
message, document and upload): C's secure root read faults (duplicate), C's secure root has no container (duplicate), C now resolves
to no secure container (named: 403 OFFICE_009), C's secure container is not the .eml's drive (named: 403); must not fire: the add's
owner is no longer secure (key-matched duplicate, named 403), and a non-secure .eml on the pick adds as today (both paths, the
pick's container).

F-A review gaps (3): (1) the .eml row's own C decides, never the C the request's Message-ID reconciles to (C′): with the row's C
under X (the .eml's drive) and C′ under another secure project W, both adds are accepted into X's container and every owner
question the adds ask names the row's C, none C′; the mirror (the .eml's drive is C′'s container, not the row's C's) is the
duplicate on the key-matched add and 403 on the named add, nothing written. (2) The team-mismatch branch: the .eml's copied team
is not the secure owner's team → the duplicate and 403, nothing written.

A (5): rule 1, a pre-161 .eml (stored in the pick's shared container, the Secure team's, the add's owner secure): key-matched →
duplicate, named → 403, nothing written; rule 2: the copied team is the Secure team, the add's owner is not → duplicate and 403; the
copied team is another team → added as today; the Secure team cannot be told → duplicate and 403. Must not fire: a secure team in
C's secure container (the F-A tests) and a non-secure team (the F-A ordinary test and the 155e suites).

B (4): no Read on C → OFFICE_014 not retryable, nothing written; Read on C → stored in C's secure container; the caller's rights
on C cannot be read → OFFICE_014 retryable, nothing written; a non-secure owner without Read on C → saved on the pick as today.

The Filed path, version saves and the other attachments-add cases are pinned by their existing suites (§6).

## 5. Fail-before evidence

With the P branch disabled (`if (false && …)`), over the new class and `OfficeEmailDocumentCommunicationLinkTests`: 10 failed / 46
passed. The 10 are the 8 P and must-fire tests of the new class (each saved into the pick's container) and the two 194b tests. Restored
(file `LastWriteTime` touched): 56 / 56 passed.

F-A: with HEAD 18b3e5eca4's `OfficeService.cs`, the class ran 2 failed / 20 passed: the key-matched add answered the
duplicate (200, `duplicate: true`) and the named add 403 OFFICE_009 ("This record's documents are now kept somewhere else").
Restored (file touched): 22 / 22 passed.

Review gaps, seeding proof for (1): with the helper switched to the capture's C (the request's Message-ID, C′), the class ran
2 failed / 23 passed: exactly the two C tests (the row-C test got the duplicate, the mirror was accepted). Restored (file touched):
25 / 25 passed.

B seeding proof: with the B call disabled (`if (false && …)`), the class ran 2 failed / 27 passed: exactly the two must-fire B
tests (no Read on C; the rights cannot be read). Restored (file touched): 29 / 29 passed.

A seeding proof: with both A calls disabled (`&& false &&`), the class ran 4 failed / 30 passed: exactly the four must-fire A
tests. Restored (file touched): 34 / 34 passed.

## 6. Gates

Recorded in the task report (run on the committed tree).
