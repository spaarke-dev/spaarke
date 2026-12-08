# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-08 (after tasks 011–013 closed)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **005 BLOCKED on uac-r2** (escalation 2026-12-08; asked uac-r2 on 2026-12-08, delivery unconfirmed): Q1 rule (a): the destination-container decision (`RecordContainerResolver`) needs a saved message row, but the pre-flight runs before the row exists. Options A (uac-r2 entry point over the unsaved record, recommended), B (check after create, report in attachmentsNotAttached; spec change), C (materializer stores in the source container; word-add-in-r1), D (refuse every secure source). Q2 rule (b): which participant set counts before the send. Q3: sign-off of the wording (422 `ATTACHMENT_SOURCE_PROTECTED`). Detail: notes/task-005-notes.md. The NFR-01 access tests are done (4c867834a2). **010, 011, 012, 013 done** 2026-12-08. Gate: `messageAttachments` featureFlag in `GET /api/config`, default off (notes/decisions.md); shared flag reader `Spaarke.UI.Components/src/services/publicFeatureFlags.ts`, shared open adapter `AttachmentPreview/useConversationAttachmentOpen.ts`; one adversarial review over 011–013 + fix round 1 (notes/task-011-notes.md §7). PCF `CommunicationConversationPanel` 1.18.14 zip packed in `Solution/bin` (not imported; owner imports it at 030; re-bump if DEV is already ≥ 1.18.14). Open owner question: retry a failed `/api/config` read after ~60 s (today a failure hides Attach until reload, K1). Filed #3930 and #3931 (other compose surfaces). Done: **001, 002, 003, 004, 010, 011, 012, 013, 020, 021** (10/18). 004 is code complete and reviewed (one adversarial pass over 002–004, fix round 1 done). **Merge gates for the 002–004 PR: #3880 on master, AND task 005 (FR-09 secure-source rule) in the same PR** (review finding F1: 004 copies documents into the message container, and FR-09 must hold before that ships). No PR opened yet. |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; pushed; no PR yet |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | **005** (opus/xhigh, FULL, two verifier passes, uac-r2 sign-off): fill the "SECURE-SOURCE HOOK" in the Message pre-flight (`CommunicationService.cs`, helper range 5160+). Then 010 (wave 4). Transport side: 022 waits on 004 merged; 024 (provisioning removal) may run after 021 if the owner prefers (assessment §6.1). |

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
- word-add-in-r1 NOT yet told about #3924: a session on this machine now claims that name (`[126a86]`) while the earlier one was remote; the app requires the owner to confirm it first (asked 2026-12-08).
- Known limits from the 004 review (no action yet): the `CommunicationMessageActions` PCF and `TimelineComposeBox` ignore `attachmentsNotAttached` (they send no ids today); tasks 010–013 do not name `CommunicationMessageActions` — decide in 010 whether it needs the attach UI.

## Agreements (do not re-derive)

- **Owner decisions (2026-12-07)**: Q1 new r4 project; Q2 files AND existing documents; Q3 widen types (done in 003); Q4/Q5 Spaarke-native channel, drop ACS. Assessment confirmed ("Yes, confirm 020").
- **word-add-in-r1 split**: it owns filing inside `MaterializeAsync` (#3880). r4 owns the caller, byte read, UI and `AllowedContentTypes`.
- **provisioning-r1** reviews 024; **uac-r2** runs deploys and reviews access PRs (004, 005, 010–013, 022).
- **Rules**: no deploys; no live Dataverse/Azure change without the owner's go here. Never run `python -` heredocs in Bash. Use absolute paths with `[IO.File]`.
- **Environment**: the 4 `ComposeReadFidelityHarnessSeamTests.NumberingCharacterization_*` failures here are un-smudged Git LFS fixtures (`git lfs pull`); the shared UI package's tsc build lacks a built `@spaarke/auth` in this worktree.
