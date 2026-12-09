# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-09 (005 done and gated PASS by uac-r2; opening the PR)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Opening the PR** for everything done on the branch (001–005, 010–013, 020, 021; plus #3924). Branch HEAD `f99191840a` (master `9ad51dddfe` merged; 12491 tests pass). uac-r2 scoped re-check **PASS** at `db1c3459ae`; PR line: `UAC-r2 review: uac-r2, 2026-12-09 (task 005 gate; scoped re-check of fixes)`. Owner decisions 2026-12-09: the PR no longer waits for #3880 (the Attach button stays off through the `messageAttachments` flag in `GET /api/config` until #3880 is live), and r4 owns #3924 (fixed, 6f115e2d96). word-add-in-r1 has agreed to rebase #3880 onto the `OwnAccessPermission` line. **In flight:** publish-size measurement, run in the background from worktrees `C:\r4m6` (master 9ad51dddfe) and `C:\r4b6` (branch f99191840a), plus the CVE check. Overlap: #3999 `services/index.ts`, #3973 `DocumentAccessPermissionWriterGuardTests.cs` (small). |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; pushed; PR being opened |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | Read the publish result (task output, or re-run: publish both worktrees `-c Release -r linux-x64 --self-contained false`, `Compress-Archive`). Open the PR (Placement Justification, publish size, uac-r2 line, closes #3881 and #3924, see #3880 / #3885; it also closes the email-attachment name gap). Read the Tier 1 ArchTests and the Tier 2 shard annotations. Remove `C:\r4m6` / `C:\r4b6` with `scripts/worktree/Remove-WorktreeSafe.ps1`. Ask the owner for the merge go. Then 022. |

## Inputs for task 004 (do not re-derive)

- Use `CheckAttachmentSourcesAsync` with no `onChecked` callback for the pre-flight (it reads nothing), and `ReadAttachmentSourceAsync` after the record exists.
- Refusal codes: reuse 413 `ATTACHMENT_TOO_LARGE` and 415 `ATTACHMENT_TYPE_NOT_ALLOWED` (main-session decision, 2026-12-07).
- Fix K3 (a file with no reported size counts as 0 bytes) and K4 (`InferContentType` has no `.md` mapping) in 004.
- Caps: the email limits (150 files, 35 MB total) apply to messages; 5 files is only SprkChat's cap (told to the owner 2026-12-07).
- #3903 (raw `ex.Message` in ProblemDetails, `CommunicationService.cs:1134`): fix in 004 or 022.
- Run one adversarial review over the 002–004 change set before its PR.

## Open with the owner / others

- ADR-046 A1 kept `ICommunicationChannelIngestor` as a dormant seam (assessment recommendation); the owner may ask to delete it instead (then 023 deletes it).
- word-add-in-r1: notice of the widened email types sent 2026-12-07, queued (that session was offline). Hold 003's merge if it reports a 4-type assumption.
- Found issues: #3902 (ACME Message sends 500, fixed by 022), #3903 (r4 sites fixed in 004; email-send sites ~421/~3051/~3442 wait for PR #3907; sender sites go in 023), #3904, #3924 (materializer partial state, word-add-in-r1's create block) — `notes/defer-issues.md`.
- word-add-in-r1 = `[126a86]` (owner confirmed 2026-12-08). Notice expired undelivered; relay from notes/handoffs/.
- Known limits from the 004 review (no action yet): the `CommunicationMessageActions` PCF and `TimelineComposeBox` ignore `attachmentsNotAttached` (they send no ids today); tasks 010–013 do not name `CommunicationMessageActions` — decide in 010 whether it needs the attach UI.

## Agreements (do not re-derive)

- **Owner decisions (2026-12-07)**: Q1 new r4 project; Q2 files AND existing documents; Q3 widen types (done in 003); Q4/Q5 Spaarke-native channel, drop ACS. Assessment confirmed ("Yes, confirm 020").
- **word-add-in-r1 split**: it owns filing inside `MaterializeAsync` (#3880). r4 owns the caller, byte read, UI and `AllowedContentTypes`.
- **provisioning-r1** reviews 024; **uac-r2** runs deploys and reviews access PRs (004, 005, 010–013, 022).
- **Rules**: no deploys; no live Dataverse/Azure change without the owner's go here. Never run `python -` heredocs in Bash. Use absolute paths with `[IO.File]`.
- **Environment**: the 4 `ComposeReadFidelityHarnessSeamTests.NumberingCharacterization_*` failures here are un-smudged Git LFS fixtures (`git lfs pull`); the shared UI package's tsc build lacks a built `@spaarke/auth` in this worktree.
