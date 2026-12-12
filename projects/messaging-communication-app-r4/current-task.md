# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-12 (tasks 023 + 024 committed b4f9ee4767 / db96d4c33d, master merged, PR open; waiting on reviews)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Task 022 complete in PR #4100** (head 07ed5bfbcc = df499acdb8 + master 55069363ab), CI running; sent to uac-r2 for access review. Native sender (ADR-046 A1), 503 on a failed create, new Direct thread for unfiled unrouted sends (owner 2026-12-10), review F1 internal-only floor for record-filed no-ThreadId sends. Size −0.002 MB; communication unit 14,271/0; ArchTests 3,314/0. Notes: notes/task-022-notes.md. **Next tasks:** 023 (BFF ACS removal) needs 022 LIVE on dev and verified (deploy via uac-r2); 024 (provisioning removal, provisioning-r1 reviews) and 025 (cross-ref) can start now on this branch after #4100 merges, or before if kept off 023 files. |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; PR #4100 open. Temp worktrees C:\wt022m / C:\wt022b removed (Remove-WorktreeSafe). `package-lock.json` (PCF panel, line endings only) stays uncommitted. |
| **Portfolio** | Project Issue #3887, Board #2, Tasks Completed = 12 (synced 2026-12-10), Epic #431 |
| **Next action** | **Tasks 023 + 024 DONE** (POML + TASK-INDEX completed, drift clean): commits db96d4c33d (024) and b4f9ee4767 (023), master merged (--no-verify), one PR for both (link in the PR list for this branch). Verified: ArchTests 3390/0 and communication tests 5483/0 on the merged tree; full unit 60435 passed (9 load/LFS failures re-run green); publish 43.119 -> 42.846 MB (-0.274, merge-base, Compress-Archive, 188 vs 185 files = 3 ACS dlls); no vulnerable packages; adversarial review: F2 comments + F3 detached test fixed, K items in task-023-notes. 022 verified on dev by an owner 1:1 send 2026-12-11. **Waiting on:** uac-r2 review (BFF/access) and customer-provisioning-orchestration-r1 review (024) — both messaged with the PR. Then merge when green and accepted (read Tier 2 shard annotations); uac-r2 deploys. **Next tasks:** 031 (delete dev ACS resource + Event Grid subscription; owner go in THIS session; run with the 023 deploy — the subscription targets the retired route), 030 (blocked on #3880 live on dev), 090 wrap-up (/test-diet). Follow-ups to file: client display of recipientsNotReached; stale ACS prose (ADR-046:65, ParticipantReference.cs:6, .claude/**, communication-intelligence-architecture §9). Peer: rules-engine-r1 answered (spine + uac-r2 own its 3 rulings). |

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
