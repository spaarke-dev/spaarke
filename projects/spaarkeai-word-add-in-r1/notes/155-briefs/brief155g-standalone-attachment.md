# Brief 155g — a standalone Outlook attachment follows its email's filing

**Owner decision, 2026-12-09:** "Yes, follow email". An attachment saved on its own from Outlook follows its email communication C's filing, exactly as the email's `.eml` does under task 155.

## Where to work

- **Worktree:** `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create`. Run `Set-Location C:\wt155` first and confirm with `git rev-parse --show-toplevel`.
- **Base:** HEAD b20ecc5dcf (PR #3987). Commit on top of it. Do not push; the main session pushes.
- **Git rules:**
  - Never `git stash`, `--no-verify` or `--no-build`. No checkout or branch switch.
  - Commit with `git commit -F <file in your scratchpad>`. Run git in PowerShell.
  - Before committing, prepend `C:\code_files\spaarke\node_modules\.bin` to `$env:PATH`.
  - End the commit message with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Files you must not edit:** `TASK-INDEX.md`, `current-task.md`, any `CLAUDE.md`, `.claude/`, `ci-gated-suites.txt`, and uac-r2's tests (`tests/integration/auth/UnifiedAccessControl/*`, `SecureBuRoleDepthAssertion*`).
- **Tests:**
  - Never run the unfiltered BFF suite.
  - Set the dotnet test environment: `$env:IDENTITY_ENDPOINT='http://127.0.0.1:9/msi/token'; $env:IDENTITY_HEADER='x'`.
  - Before you kill a `testhost` process, check its command line: kill only one under `C:\wt155`.
- **Line numbers in this brief may be stale.** Find symbols by name.

## Today's behaviour (verified)

- **Creation.** A standalone Attachment save (`SaveContentType.Attachment` with `attachmentParentEmail`) captures its parent email as communication C (`OfficeService.SaveAsync`, the `else if (request.ContentType == SaveContentType.Attachment ...)` branch, which calls `parentCapture`). The document is then created linked to C (`sprk_relatedcommunication`).
- **Source type.** The document gets no `sprk_sourcetype`, so `EmailDocumentClassifier.Classify` returns `LinkedOnly` for it. It never follows C.
- **The `.eml` path is Email-only.** The 155b-2 decision (`DecideEmailSaveFilingAsync` → `FiledLikeCommunicationAsync` / `KeepThePickAsync`, the `EmailSaveFiling` record, `AfterCreateAsync`, `EmailFiledToAsync`, and the worker payload's `EmailFilingDecision`) runs only for `request.ContentType == SaveContentType.Email`.
- **Guard.** `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync` throws when `emailFilingAtCreate` is given for anything but an Email save.

## The change (closed set)

1. **Source type.** Every standalone Attachment document gets `sprk_sourcetype` = 659490004 (Email Attachment).
   - Write it in the existing follow-up `UpdateDocumentRequest` (member `SourceType`) in both places:
     - `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync`, next to where the Email branch sets `IsEmailArchive`;
     - `UploadFinalizationWorker`'s fallback create, in its Step 2 update (same place).
   - Reuse the constant `EmailDocumentClassifier.SourceTypeEmailAttachment`. Do not add a new constant.
   - Do NOT add a member to `CreateDocumentRequest`.
   - Write it for every Attachment save, linked to C or not: the classifier also requires the C link, so an unlinked or Restricted attachment is unaffected.
2. **Decision.** Run the 155b-2 decision for a standalone Attachment save under exactly these conditions:
   - `request.ContentType == SaveContentType.Attachment`;
   - `submission is null`, `attachmentAdd is null` and `!namedEmailAdd`;
   - the resolved `relatedCommunicationId` is non-empty.

   Within that decision:
   - **Reconciled.** "Reconciled to existing" for the attachment is `parentCapture?.ReconciledToExisting == true`. Hoist a variable the way `emailReconciledToExisting` is used for the Email branch.
   - **Probe.** Inside `DecideEmailSaveFilingAsync`, an Attachment save's plan probe stages `sprk_relatedcommunication` = C and `sprk_sourcetype` = `new OptionSetValue(659490004)`, and does NOT stage `sprk_isemailarchive`. The Email probe is unchanged.
   - **D3 staged row.** `KeepThePickAsync`'s staged row also carries the source type for an Attachment save. That keeps it a follower for anything that classifies it.
   - **Everything else is identical:**
     - M5 rights probe;
     - the C2 secure-owner / non-`ResolvedSecure` container refusal;
     - the F2 container from the first filed record;
     - the plan's owner;
     - `valueNeedsItsRecord`;
     - `EmailFiledTo`;
     - `AfterCreateAsync`;
     - the refusal mapping (`EmailFilingUndecided`, `InsufficientRightsRefusal`).

     Reuse these. Do not copy them.
3. **Guard.** Widen `CreateDocumentWithSpePointersAsync` to allow `emailFilingAtCreate` for `ContentType` Email OR Attachment. Submission narrowing stays Email-only, and a filing with no communication still throws. Update the exception message and the comments.
4. **Worker.** The payload's `EmailFilingDecision` is carried for the Attachment save the same way (the existing expression at the `emailFilingDecision:` argument already keys on `emailSaveFiling?.AtCreate`, so check that it now flows).
   - `CarriedEmailFiling` already accepts any email-derived payload (`IsEmailDerived`: Email or Attachment).
   - Check that the worker's fallback create for an Attachment payload applies the carried decision exactly as for Email: `ThrowIfFiledWithoutItsTeam`, `ApplyCarriedFilingTargets`, `AfterCarriedFilingCreateAsync`, the pick skipped when filed.
   - Fix any Email-only branch that would drop it.
5. **Text.** Update the comments, log messages and XML docs that say ".eml" where the code now also serves the standalone attachment. Do not rename any existing member.

### Out of scope

- The attachments add / named add (task 155e F3 path).
- Submissions.
- Inbound and outbound creators.
- The pane (client).
- `MessageAttachmentMaterializer`.
- ISS-048's pick-path container.
- Any new refusal code, endpoint or DI registration.

## Tests

Put new tests in NEW files next to the existing 155 ones (`tests/integration/data-mutation/OfficeVersionSave/OfficeEmailSaveFilingGateTests.cs`, `...ReviewFixTests.cs`, `...SecureContainerTests.cs`). Reuse their host, `EmailFilingSaveHost`. Suggested file: `OfficeAttachmentSaveFollowsEmailFilingTests.cs`; add a worker test file if the worker change needs one.

Cover the following, and nothing beyond it without a one-line reason in the notes:

1. **Resolved C, caller holds Read and AppendTo on every record.**
   - The attachment document is created with C's filing (direct plus related) and the plan's owner team.
   - `sprk_sourcetype` = 659490004 is written in the follow-up update.
   - The response carries `EmailFiledTo` when C's record is not the pick.
2. **Resolved C, caller lacks AppendTo on one record.** The 403 refusal, and no job row, upload or document.
3. **Resolved C, secure owner with a container that is not `ResolvedSecure`.** OFFICE_014, not retryable, nothing written (the C2 rule).
4. **C not Resolved (Suggested).** The attachment stays on the pick (D3), with the source type written.
5. **New capture (not reconciled).** Stays on the pick.
6. **No communication (Restricted path).** The source type is written and there is no filing decision. The guard does not throw.
7. **Guard unit check.** `emailFilingAtCreate` with Attachment is allowed. With Document it still throws. With Email plus submission narrowing it still throws.
8. **Worker fallback create for an Attachment payload with a carried Filed decision.** The filing targets are applied, the pick is skipped, and the source type is written.
9. **Classifier.** A document shaped like the new attachment (C link plus 659490004, not an archive, no parent) classifies as `EmailAttachment`. One assertion.

**Fail-before evidence:** test 1 must fail with the OfficeService change reverted. Record that in the notes.
- After restoring a file, run `(Get-Item <file>).LastWriteTime = Get-Date`.

## Gates (run on the COMMITTED tree, after lint-staged)

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- The Office filter: `dotnet test tests/... --filter "FullyQualifiedName~Office"`. Use the same filter the 155 notes used; the earlier result was 1526/0/7.
- The six related filters from `projects/spaarkeai-word-add-in-r1/notes/155-notes.md` §7 (earlier result 4663/0/2).
- ArchTests in full (earlier 3130/0/0). This includes `EmailDocumentFilingApplyCallerGuardTests` and `SubmissionMarkerWriterGuardTests`.
- `dotnet format --verify-no-changes` on the touched projects (a pre-existing import-order finding in `OfficeDocumentPersistence.cs` is known).

## Notes

Append a "155g: standalone attachment follows its email" section to `C:\wt155\projects\spaarkeai-word-add-in-r1\notes\155-notes.md`:
- the owner decision;
- the change;
- the known limit: the source type is in the follow-up update, so if that update fails the attachment stays LinkedOnly. It is filed correctly at create but does not move on a later re-file (the same limit as the `.eml`'s `IsEmailArchive`);
- the test results;
- the fail-before evidence.

Also replace the "Open with the owner" line about the standalone attachment.

## Report back

- Commit SHAs.
- Files changed.
- Gate counts.
- The fail-before result.
- Anything that did not fit this brief: stop and report rather than improvise. That applies especially if the worker or plan needs a change to shared 158 code (`EmailDocumentFilingMirror*`, `EmailDocumentClassifier`).
