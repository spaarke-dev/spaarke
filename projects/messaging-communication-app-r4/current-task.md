# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-15 (#4314 option 1 pushed, in uac-r2 review; 16/18 tasks done; 030 and 090 blocked)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **PR #4314 (#4211 + #4212), uac-r2 review of the owner's option 1 (2026-12-15).** Head 47905edf61 pushed (commit 4e15772572 + a master merge). The Direct pair send is rechecked after the owner step and BEFORE enrichment (new order: index → owner step → recheck → enrich → grant again → arrived); the undo deletes participant rows, then the message, and keeps the pair thread. Full tests 63283 pass (1 load-flaky ExternalAccess test, passes alone); ArchTests 3481; publish −29.7 KB; no CVE. #4319 narrowed. PR body updated. Review request sent to uac-r2 2026-12-15; fix its findings, then merge when green. |
| **Previously** | None runnable. Task 031 done 2026-12-13 (spaarke-acs-dev deleted with the owner's go, verified; owner confirmed sends before and after; notes/task-031-notes.md). Remaining: **030** (UAT of attach/open, blocked on #3880, word-add-in-r1) and **090** wrap-up (after 030; run /test-diet). |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`. PR #4219 merged (447c149ce8), #4114 closed; dev runs candidate 81 (e919ae9070, gate PASS). |
| **Portfolio** | Project Issue #3887, Board #2, Epic #431. Board says Tasks Completed = 12 (synced 2026-12-10); actual 16/18. Sync failed 2026-12-13: the gh token lacks `read:project`/`project` scope (`gh auth refresh -s project`). |
| **Next action** | Wait for uac-r2's review of #4314; fix any F-class findings. **#3880 merged 2026-12-15 (PR #4320, 396ea25d18)**; it reaches the DEV BFF with uac-r2's next DEV deploy, after which task 030 UAT can run. Open follow-ups: #4236 (D10, SPA threads); #4318/#4319; close #3902 after an ACME deploy. |

## Open with the owner / others

- 022 review F2 told to the owner: the new Direct thread for an unfiled unrouted send grants nobody beyond the owner (same as ACS); decision 2 gives each send its own thread, not wider visibility.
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

> **Task 030 note (2026-12-10):** Conversation Panel **1.18.16 is LIVE on dev** (theme-r3 commit 284ee8c530, PR #4084 not merged yet; owner go; import 100%; dark/light checked; attach/open NOT exercised). Task 030 builds/deploys no panel: it UAT-checks attach/open on that build.
