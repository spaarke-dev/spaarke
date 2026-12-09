Task 155, part 155f: uac-r2's two gate conditions and field-mapping-r1's nits on PR #3987.

Read first:
- the "Setup and rules" section of `notes/155-briefs/brief155-impl.md` in the main worktree C:\code_files\spaarke-wt-spaarkeai-word-add-in-r1\projects\spaarkeai-word-add-in-r1\ (all of it applies);
- `notes/155-notes.md` §5–§7 in C:\wt155.

HEAD is 2249ffa0fd in C:\wt155 (branch task/wai-155-email-docs-filing-at-create, pushed; PR #3987); the worktree is clean. Check `Get-Process testhost` first. Write the tests first (failing), then the fix. Small items may share a commit. Commit locally; do NOT push. The main session pushes. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Line numbers come from the reviewers, so confirm each in the code.

## C1. A decided value with no inheritance record must never create a wider document
`RankOf(null)` is Standard (`SecureRootInheritance.Cascade.cs` ~723). So when the Office setter drops a Restricted value whose `sprk_accessinheritance` record is null (`OfficeDocumentPersistence.cs` ~174-185), the document lands WIDER. Relaxing the typed stager (`DataverseServiceClientImpl.cs` ~390, the task-189 rule) is refused.

Fix: in `CreateFiling.DecideAccessOnlyAsync` (`EmailDocumentFilingMirror.CreateFiling.cs` ~479-481), when the decision's Write is set and its Record is null, return an undecided decision (`AccessUndecided` / the existing undecided reason code). Then:
- the Resolved/Filed path refuses before any write (the existing undecided refusal);
- D3 takes the existing provisional-Restricted fallback through `ApplyEmailCommunicationOutcome`, instead of silently landing Standard.

Confirm both outcomes in the code. If D3's fallback would also need the record, report what happens.

Tests:
- A decision whose Write is Restricted and Record is null, on a Resolved C: the save is refused, and nothing is written.
- The same on D3: the document is provisional Restricted, never Standard.
- A unit test on the Office setter path: a decided value with no record is never created wider than decided. uac-r2 noted `OfficeDocumentPersistence.cs` ~174-185 has no coverage of this.
- Run a seeded fail-before for the first test.

## C2. The F2 container must follow C's own ancestry, secure-aware
`OfficeService.cs` ~2120-2128 and ~1015-1032: the F2 path (Filed, no governing record) takes the container from the first owned record without walking C's ancestry.

Scenario: C is Resolved to a service request plus a budget under a SECURE matter. The owner is secure (through C), but the container comes from the non-secure service request. A secure-owned .eml would then land in a non-secure container, which SPE cannot undo.

Fix:
- Resolve the F2 container with `RecordContainerResolver.ResolveForRecordAsync("sprk_communication", C)` (secure-aware, ~2139).
- If that cannot give a container, keep the existing refusal classes:
  - FailClosed or 4xx: OFFICE_014, not retryable;
  - 5xx or a read fault: OFFICE_014, retryable.
- In every case, refuse when the owner is secure and the container is not. Never write.
- `EmailFiledTo` still names the first filed record (M5 checked Read on it).

Tests:
- uac-r2's exact scenario: the .eml lands in the secure container (or is refused); it never lands in a non-secure one.
- The existing service-request-only and organization-only tests still pass, with the container now coming from C's resolution.
- Run a seeded fail-before for the scenario test.

Do NOT change the older pick path's container (the same gap, pre-existing). The main session files it as an issue.

## N1. The worker refuses a carried Filed decision with no team (field-mapping-r1 nit 1)
In `UploadFinalizationWorker`, `ResolveDocumentOwnerTeamAsync` prefers the carried team. With a carried decision `{ IsFiled: true }` and no team, it would resolve the owner over the pick's association, so the owner would come from a different record than the filing.

Fix: treat that payload as incomplete. Throw the same way an incomplete carried decision does today, so the document is not created; a child counts as a failed attachment. Test it.

## N3. The G1 comment (field-mapping-r1 nit 3)
In `OfficeDocumentSaveGuardTests`, update the comment on `ExpectedAssociationApplySites`: say that the filed path applies the filing through `EmailDocumentFilingMap.TryApply(CreateDocumentRequest, …)`, which the compiler limits to a create and `EmailDocumentFilingApplyCallerGuardTests` (F7) limits to approved callers. Change the comment only.

## Notes fix
In `projects/spaarkeai-word-add-in-r1/notes/155-notes.md` §7, the "Open with the owner" line says the standalone attachment save has "M6 access only". Correct it: the save gets the C link (`sprk_relatedcommunication`) but no access decision at create, so null, which reads as Standard; that is unchanged from before. Also record C1, C2 and N1 in §7, and uac-r2's accepted known limit: a legacy user-owned .eml, or one holding a value with no record, gives its added children the pick's team or Standard until the reconcile pass; the ancestor leg still hides them externally.

## Gates (final tree)
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- `FullyQualifiedName~Office`: compare with 1513/0/7 plus your new tests.
- The filters `UploadFinalization`, `EmailDocumentFiling`, `AccessInheritance`, `CrossPathLink`, `EmailArchiveCommunicationLinkSweep` and `Communication`.
- The full `tests/Spaarke.ArchTests/`.
- `dotnet format` on the changed files.
- Long runs go in the background; wait for each, and run nothing alongside.

## Report
- The commit SHAs.
- Per item: what changed, with before → after.
- Whether D3's fallback took C1's undecided case as expected.
- The tests and the fail-before evidence.
- The gate numbers.
- Anything else found wrong.
