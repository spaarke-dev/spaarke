Task 155, part 155e: fix the review findings.

Read first:
- the "Setup and rules" section of `notes/155-briefs/brief155-impl.md` in the main worktree C:\code_files\spaarke-wt-spaarkeai-word-add-in-r1\projects\spaarkeai-word-add-in-r1\ (all of it applies);
- `notes/155-notes.md` §3–§7 in C:\wt155.

HEAD is the notes commit after f60da4e98d in C:\wt155; the worktree is clean. Check `Get-Process testhost` first. For each fix, commit the tests (failing) and then the fix; small fixes may share one pair. Do not push. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

All line numbers come from the reviews; confirm each in the code before you change it. If a finding turns out NOT to be real on reading the code, say so with evidence and skip it. Never weaken a test to make it pass.

## F1. A Filed plan with no record columns gives the plan's owner and access on the pick (security)
In `OfficeService.cs`, `FiledOwner` (~1853) keys on `Plan.Outcome == Filed`, while the create's "filed" is `AtCreate.IsFiled` (any non-null target). Scenario: C is Resolved to an account only (no document column), and the pick is a secure matter Y. The .eml lands on Y, in Y's container, but takes C's team as owner and C's Access Permission. The worker carries the same decision to the children.

Fix:
- In `FiledLikeCommunicationAsync`, when the plan names no record column (`records.Count == 0`), fall through to the D3 path: keep the pick and decide access with `DecideAccessOnlyAsync` over the pick and C, exactly as an unconfirmed C does.
- `FiledOwner` requires `AtCreate.IsFiled`.

Test: C Resolved to a record with no document column; the pick is a Restricted secure matter. The .eml (and one child through the worker) stays on the pick with the pick's owner and a Restricted value, never C's team or a Standard value. Run a seeded fail-before.

## F2. A C filed only to a service request or organization uses the pick's container and never tells the pane
`GoverningOf` returns null for those tables (`OfficeService.cs` ~972, ~2010, ~2098). The .eml is filed to S through the related lookup, but its bytes go to the pick's container and `EmailFiledTo` is null.

Fix:
- When `IsFiled` and `Governing` is null, resolve the container for the first record in the plan's targets the same way the save resolves one for a record. Find that code; do not write a new resolver.
- Set `EmailFiledTo` to that record when it differs from the pick. M5 has already checked Read on it.
- If no target yields a container, refuse before any write with OFFICE_014, not retryable, naming no record.
- STOP and report, rather than guess, if the container model cannot resolve a container from a service request or organization (for example, if containers come from the owner's business unit). Say what would be right.

Tests:
- C filed only to a service request S: the .eml's container is S's (or the refusal), and `EmailFiledTo` names S.
- The same for an organization.

## F3. An attachment add after a Filed save files the new children to the pick
`emailSaveFiling` is computed only when `attachmentAdd is null && !namedEmailAdd` (`OfficeService.cs` ~1107–1143), so an add (tasks 138/141) carries no decision. The worker (~1718) files the children to the pick with the pick's owner, while their .eml is on X.

Fix (preferred):
- For an add, run the same decision as a first save, `DecideEmailSaveFilingAsync`, for the C the existing .eml is linked to (`sprk_relatedcommunication`). Carry it in `EmailFilingDecision`. M5 applies the same way.
- An add whose .eml has no C keeps today's behaviour.

If reading the code shows the add cannot reach C, or running the decision there would refuse adds that work today in a way the owner did not decide, STOP and report the alternative: copy the existing .eml's filing (lookups, owner, access value), or skip the add when the .eml is not on the pick.

Tests:
- A Filed first save, then an add: the new child carries X's filing, owner and access, under the .eml.
- An add to an .eml with no C is unchanged.

## F4. No answer from the rights check is treated as "no"
`OfficeService.cs` ~1979: `GetCallerRightsForRecordsOrUnknownAsync` returns null on a transient fault (an OBO or transport failure, a non-403 status). The save turns that into the permanent 403 "you lack Append To". uac-r2's rule: read faults give a retryable OFFICE_014.

Fix: a null answer gives OFFICE_014, retryable, naming no record. A real "no" keeps the filter's 403.

Tests:
- Change `ASecureXTheCallerCannotRead…` so it seeds a real "no" (rights without Read / AppendTo), not `SetCallerRights(X, null)`.
- Add the null case: the save is refused with a retryable OFFICE_014 and nothing is written.
- Run a seeded fail-before.

## F5. A decided Access Permission without its inheritance record is dropped
The setter `OfficeDocumentPersistence.cs` ~173 writes the value only when `Record` is non-null. `DecideDocumentRaiseOnly` can return Write=Restricted with Record=null, which happens where the `sprk_accessinheritance` column is absent. `CreateFiling.CreateAsync` writes the value in that case.

Fix:
- Write `Permission` whenever it is non-null, and `Record` only when it is non-null, matching `CreateFiling.CreateAsync`.
- First list every caller of this setter. Confirm the change only adds a value that was decided but dropped. If any caller relies on the old behaviour, STOP and report.

Test: a decision with a Restricted value and no record gives a Restricted .eml.

## F6. Cancellation in the archive linkers (`CrossPathLink.cs`)
In `HandOverToCommunicationFilingAsync`, the `catch (Exception)` around `AddCreateEntryAsync` (~269) has no cancellation filter, unlike the other catches. On shutdown it logs up to 201 Warnings and keeps looping.

Fix:
- Add the same `OperationCanceledException` filter as the other catches. Cancellation ends the loop and propagates, as the doc comment says ("never throws (cancellation aside)").
- Make the hand-over call inside `FindAndLinkArchiveDocumentsAsync` follow the same rule: non-cancellation faults are a Warning; cancellation propagates.

Test: a cancelled token stops the loop after the first document, with no per-document Warnings.

## F7. Guard: the document filing is set only through the decision (enforcement ladder)
`EmailDocumentFilingMap.TryApply(CreateDocumentRequest, …)` is public, and nothing restricts its callers.

Add an ArchTest / source-scan guard in `tests/Spaarke.ArchTests/`, in the style of the existing G1–G7 Office guards. It lists the approved callers:
- `OfficeDocumentPersistence`;
- `UploadFinalizationWorker`;
- `OfficeService`, if it calls it;
- `CreateFiling`, if it calls it.

Any other caller fails the guard. Include a must-fire control (a synthetic caller is flagged) and a must-not-fire control (the approved callers pass).

## Small items
- `DecideEmailSaveFilingAsync`: add a one-line comment that `NotConfirmed` falls through to D3 on purpose.

## Gates (final tree)
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- `FullyQualifiedName~Office`: against 1501/0/7 plus your new tests.
- Filters `UploadFinalization`, `EmailDocumentFiling`, `AccessInheritance`, `CrossPathLink`, `EmailArchiveCommunicationLinkSweep` and `Communication`: all pass.
- The full `tests/Spaarke.ArchTests/`.
- `dotnet format` on the changed files.
- Long runs go in the background; wait for each, and run nothing alongside.

## Report
- The commit SHAs.
- Per finding: fixed, or not real (with evidence), or STOPPED (with the question).
- The tests and the fail-before evidence.
- The gate numbers.
- §11 lines for any new member.
- Anything else found wrong.
