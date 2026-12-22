# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-15 (#4314 merged fdddc903f8, #4211/#4212 closed; task 030 UAT in progress, gate ON; 16/18 tasks done)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Task 030 — attachments UAT on dev (in progress).** Dev BFF build 89 (884d3aa147) carries 004 + #3880; PCF 1.18.16 and the Console (`sprk_spaarkeai`, 2026-12-15 11:00) carry the attach code (f9b4a81f42). Gate ON since 17:48:31Z (uac-r2, owner go in its session; health PASS). Conversation code page deployed from here 2026-12-15 20:23:39Z as a one-time exception (owner go in this session; master 02cf5ef66a; live copy verified byte-identical). All three hosts now carry the attach code. Evidence: notes/task-030-uat.md. |
| **Previously** | None runnable. Task 031 done 2026-12-13 (spaarke-acs-dev deleted with the owner's go, verified; owner confirmed sends before and after; notes/task-031-notes.md). Remaining: **030** (UAT of attach/open, blocked on #3880, word-add-in-r1) and **090** wrap-up (after 030; run /test-diet). |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`. PR #4219 merged (447c149ce8), #4114 closed; dev runs candidate 81 (e919ae9070, gate PASS). |
| **Portfolio** | Project Issue #3887, Board #2, Epic #431. Board says Tasks Completed = 12 (synced 2026-12-10); actual 16/18. Sync failed 2026-12-13: the gh token lacks `read:project`/`project` scope (`gh auth refresh -s project`). |
| **Next action** | **D15 fix built and pushed (d50202c91b), waiting on the owner's import (2026-12-22). Dev BFF is now build 95 (e78fd50b83, live 15:40:53Z, uac-r2 GATE pending at checkpoint). Paused for an owner restart; resume only on the owner's word.** UAT run complete: all hosts pass except existing-document attach in the PCF host (D15 #4423). Owner said "Yes fix here": PCF 1.18.17 (ConversationModal yields to the lookup pane) built and packed at `src/client/pcf/CommunicationConversationPanel/Solution/bin/CommunicationConversationPanelSolution_v1.18.17.zip`. Next: owner imports it → re-test Attach → Spaarke document on MAT-000032 in the browser pane → close #4423 → close 030 (POML status, TASK-INDEX ✅, drift check) → 090. D13 #4421 and D14 #4422 stay open. Board Type for #4421–#4423 not set (gh token lacks project scope). Open owner question: stop leftover bash pid 41476 under C:\wtdep94? |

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
