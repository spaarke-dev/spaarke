# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-09 (task 005 code complete, both reviews done; waiting on uac-r2)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **005 CODE COMPLETE, waiting on uac-r2** (HEAD `3c690f6fd2`, pushed). Built: rules (a)+(b)+(c), resolver split (`ResolvePreparedRowWithFixedFallbackAsync` / `ResolvePreparedContainerAsync`), 422 `ATTACHMENT_SOURCE_PROTECTED`. Master merged (`93e13a9d9c`; the code page moved onto the shared vite factory, one `@spaarke/auth` verified). Two opus review passes done; fixed: pass-1 F3 ×2 (Bcc, stale guard), pass-2 F1 (attachment-only body named a Restricted file). Tests: 4992 pass (Communication / resolver / uac-r2 / archive / narrowing), ArchTests 3131; publish +0.02 MB; no HIGH CVE (task-005-notes §12–§14). **Open with uac-r2** (written to the shared notes folder `messaging-r4-task005-question-2026-12-09.md`; cross-session messages are held because the permission modes differ): (1) `CommunicationHidden` counts as Restricted-for-copy? (A recommended, flips one must-not-fire test); (2) Limited copies kept Limited?; (3) K7 allow-list per type OK?; plus its gate of the diff. **word-add-in-r1** notice (create-block one value + #3924) undelivered; text in `notes/handoffs/word-add-in-r1-notice-2026-12-08.md`. Done: 001–004, 010–013, 020, 021 (10/18; 005 not marked done until uac-r2 signs off). **Merge gates for the 002–005 PR: #3880 on master; word-add-in-r1's answer; uac-r2 gate + its two decisions.** |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; pushed; no PR yet |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | On uac-r2's answer: apply decision 1 (and 2 if yes) in `IsRestrictedForCopy` / rule (c) with tests + a scoped re-check, then mark 005 done (TASK-INDEX `✅ [done]`, POML status). When #3880 merges: merge master, re-run the 4 rule-(c) tests (review K2), open the 002–005 PR (Placement Justification, publish size, see-not-fixes refs). Then 022. |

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
