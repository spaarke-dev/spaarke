# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-08 ~23:10 (checkpoint before a machine restart; task 005 in progress)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **005 IN PROGRESS** (unblocked 2026-12-08 by uac-r2's answers; owner approved rule (c) and the spec amendment, decisions.md). **Done, uncommitted until this WIP commit:** rule (a) (resolver split: `RecordContainerResolver.ResolvePreparedRowWithFixedFallbackAsync` + `CommunicationContainerResolver.ResolvePreparedContainerAsync`; `DecideSourceSecurityAsync` shared with the email archive) and rule (b) (`RefuseProtectedAttachmentSourcesAsync` in `CommunicationService`), 18 rule tests + 32 parity tests, 4320 pass / 0 fail, ArchTests pass, seeding proofs done (task-005-notes §10). **Rule (c) PARTIAL / UNVERIFIED:** the implementer agent was stopped mid-work for the restart; it had edited `MessageAttachmentMaterializer.cs` and `tests/Spaarke.ArchTests/DocumentAccessPermissionWriterGuardTests.cs`. Its state is unknown, so review those two diffs before trusting them. Gate items for uac-r2: the K7 allow-list entry (`CommunicationService` in `ExternalDocumentNarrowingGuardTests`) and the AccessPermission writer guard edit. word-add-in-r1 notice (create-block change + #3924) EXPIRED undelivered (permission modes differ); text in `notes/handoffs/word-add-in-r1-notice-2026-12-08.md` for the owner to relay. Done: **001, 002, 003, 004, 010, 011, 012, 013, 020, 021** (10/18). **Merge gates for the 002–005 PR: #3880 on master; word-add-in-r1's answer on the create block; two adversarial passes; uac-r2 gate.** |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; pushed; no PR yet |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | After the restart: (1) `git diff` the materializer + writer-guard test, finish rule (c) per the brief in task-005-notes §9/§11 (own Access Permission = Restricted on the copy when the source is Restricted; tests: Restricted copied Restricted, under-Restricted-parent likewise, flagged-external share holder cannot read, Standard stays Standard; seeding proof); (2) build + Communication/RecordContainerResolver/UnifiedAccessControl tests + ArchTests; (3) publish size vs a fresh origin/master build; /conflict-check; (4) two adversarial-reviewer passes (opus); (5) commit, send uac-r2 the diff (resolver split first). |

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
