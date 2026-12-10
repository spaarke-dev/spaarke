# Brief 155h: an email re-save adds attachments under an .eml filed like its communication

Task 155 (#3879), PR #3987. Worktree `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create`. HEAD is `5a528e27bb`, which merges origin/master into the branch, so you build against current master.

## The defect

This is a Codex review finding on #3987 (P2), confirmed against the code at 8eaeff585f.

1. An email's communication C is a Resolved email, filed to record X.
2. The user saves the email from Outlook with record Y picked. Task 155 files the new .eml like C, to X (`OfficeService.DecideEmailSaveFilingAsync` → `FiledLikeCommunicationAsync`). Its container is the governing record's (F2), not Y's.
3. The user saves the same email again with the same pick Y, now selecting more attachments. The idempotency key matches the first job, so this is the task 138 key-matched add path in `OfficeService` (about line 606, "else if (existingJob is not null)").
4. `PlanEmailAttachmentAddAsync` passes the pick Y to `EmailAttachmentAddPlanner.PlanAsync`. Its `IsPlacedHereAsync` finds the .eml filed to X, not Y, and answers `NotFiledToTheRecord`, so the plan is null.
5. The save returns the existing job as a successful duplicate. The new attachments are silently not saved.
6. Even if placement passed, the container check next to it (`ResolveContainerAsync(request, …)`) resolves the pick Y's container, not the governing record's, so `attachmentAdd` would be dropped anyway.

## Goal

On the key-matched add path, when the existing .eml's communication C is a Resolved email, the add runs the same 155 decision the first save ran. Placement and the container then follow C's filing instead of the pick. Every authorization check that exists today stays.

## Required behaviour (closed set)

1. **Order of checks.** `AuthorizeEmailAttachmentAddAsync` (write on the .eml) still runs first, before anything about the .eml is read. Keep it.
2. **Find C.** C is the .eml row's own `sprk_relatedcommunication`, read app-only after step 1. Never use the request's Message-ID lookup for this.
   - With no C, or when the read faults, the add behaves exactly as today: pick placement and pick container. A fault keeps the duplicate answer, as `PlanEmailAttachmentAddAsync` already does.
3. **Decide.** With C present, run the existing `DecideEmailSaveFilingAsync(request, C, reconciledToExisting: true, userId, httpContext, ct)`. There must be one decision, not a copy.
   - **A refusal** (M5: no Read or no Append To on any record of C's filing; undecided; unreadable) is returned as the save's answer, the same refusal a first save gets. Nothing is queued.
   - **Filed** (`Governing` is set): placement means the .eml row is filed exactly as the decision's targets (`AtCreate.Columns`).
     - Every `DocumentLinkFields.All` column except the email-identity columns (`sprk_relatedcommunication`, `sprk_email`) must equal the target value, or be empty where the target names none.
     - This is a new placement mode in `EmailAttachmentAddPlanner`, used only on this path. Do not change `IsFiledTo` or `IsPlacedHereAsync` for the other callers.
     - The .eml's filing may differ from C's current filing, for example when C was re-filed and the mirror has not caught up. Then nothing is added and the answer stays the duplicate one, as for a re-filed .eml today.
   - **Kept on the pick** (C not Resolved, owner D3; or 155e F1 with no record column): today's behaviour, pick placement and pick container.
4. **Container.** On the Filed path, compare the .eml's drive with the container the 155 Filed path derives: the governing record via `ResolveContainerAsync`, including the F2 `GoverningIsFirstFiled` refusal handling and the C2 secure-owner check.
   - Extract the block at about lines 1005–1081 into one helper that both the create path and this add path call. Do not copy it.
   - A container that differs from the .eml's drive keeps the duplicate answer, as today.
   - A C2 or F2 refusal is returned as the save's answer.
5. **Children.** The add's children keep task 155e F3: they copy the .eml row's filing, owner team and Access Permission (`EmailFilingAtCreate.CopyOfEmlFiling`). Do not change that.
6. **Response.** When the add happens on the Filed path, the response carries `EmailFiledTo` for the governing record, as the first save does (`EmailFiledToAsync`), so the pane names X. Check how the add path builds its response, and set it there.
7. **Named add path** (task 141, `PlanNamedEmailAttachmentAddAsync`, container check at about line 2598). Check whether it has the same gap: does the pane send the pick or the .eml's filed record?
   - If it can hit the same silent skip, fix it through the same helper and placement mode.
   - If it cannot, state why in one sentence in the notes. Do not change it.

## Out of scope

- The first-save decision itself.
- `IsFiledTo` / `IsPlacedHereAsync` semantics for other callers.
- The worker.
- uac-r2's tests (`tests/integration/auth/UnifiedAccessControl/*`, `SecureBuRoleDepthAssertion*`). Never edit them. If one fails, stop and report.

## Tests

Put them in a NEW file, `tests/unit/Sprk.Bff.Api.Tests/Api/Office/OfficeEmailResaveFollowsCommunicationFilingTests.cs`. Copy the host and fixture setup from `OfficeAttachmentSaveFollowsEmailFilingTests.cs`; master now has a SharedHost test infrastructure, so follow whatever that file does after the merge. Cover these cases, plus the edge cases named above; anything beyond needs a one-line reason in the notes:

1. **The bug, which must fail before the fix.** C Resolved on X; first save with pick Y; key-matched re-save with pick Y and one new attachment. Expect: an add is queued under the .eml, the children carry X's filing, the response is not the plain duplicate, and `EmailFiledTo` names X.
2. **No rights.** Same, but the caller lacks Append To on X. Expect the M5 refusal (the filter's 403 shape) and nothing queued.
3. **C re-filed.** The .eml's filing no longer equals C's current filing. Expect the duplicate answer, nothing queued.
4. **Container moved.** The governing container differs from the .eml's drive. Expect the duplicate answer, nothing queued.
5. **C2.** A secure plan owner with a non-secure governing container. Expect a refusal, nothing queued.
6. **D3 regression.** C not Resolved; .eml on the pick Y; re-save with pick Y. Expect the add as today.
7. **No C.** An .eml with no communication link. Expect today's behaviour.

**Fail-before.** Revert only `OfficeService.cs` and `EmailAttachmentAddPlanner.cs` to HEAD `5a528e27bb` and show that case 1 fails. Restore the files and touch their LastWriteTime, then show it passes. Report the counts.

## Gates

Run them on the COMMITTED tree, because lint-staged reformats on commit.

- Environment: `IDENTITY_ENDPOINT=http://127.0.0.1:9/msi/token`, `IDENTITY_HEADER=x`.
- `dotnet build src/server/api/Sprk.Bff.Api/` must give 0 errors and 0 new warnings.
- Office filter: `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Office"`. Never run the unfiltered suite.
- The six related filters from 155: `~EmailDocumentFiling|~Communication|~EmailAttachmentAdd|~DocumentCreateOwnership|~OfficeDocumentSaveGuard|~DocumentEmailClassification` (read `notes/155-notes.md` in `C:\wt155` for the exact set used before, and use that).
- `dotnet test tests/Spaarke.ArchTests/`.
- The machine is shared. Check `Get-Process testhost` by command line, and never kill another worktree's process. Never pass `--no-build`.

## Rules

- Commit in `C:\wt155` with `git commit -F <file>`. Never use `--no-verify`, never `git stash`, never push.
- Prepend `C:\code_files\spaarke\node_modules\.bin` to PATH for lint-staged.
- Do not edit `TASK-INDEX.md`, `current-task.md`, any `CLAUDE.md` or `.claude/`.
- Append a "155h" section to `C:\wt155\projects\spaarkeai-word-add-in-r1\notes\155-notes.md` covering: the finding, the fix, the CLAUDE.md §11 answers for any new member or helper, the test results and the fail-before evidence.
- The repo is public: describe it at rule level and name no users.
- Commits end with: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`

## Report back

- Commit SHAs.
- Files changed.
- Gate counts.
- The fail-before evidence.
- The named-add-path finding.
- Anything you could not do.
