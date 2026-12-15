# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-13 (task 031 complete: dev ACS deleted; 16/18 tasks done; 030 and 090 blocked)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **PR #4314 (#4211 + #4212), uac-r2 review fixes in progress.** Pushed head 7bd9b730d1; local commit 7dec7d2b9c (gate fix: check runs for SenderOnly or JoinedDirect regardless of Join; strict-pair reply kept for owner-step repair via `IsStrictDirectPairAsync`; null emptiness read = keep; owner-step-composed tests in `tests/unit/domain/Communication/DirectMessageRecipientStampTests.Issue4211.cs`; K1/K4 filed #4318/#4319 = D11/D12). UNCOMMITTED on top (uac-r2 pass 2): `CheckSenderCanReadAsync` three-way (CanRead/CannotRead/Unknown) via `GetPrincipalRightsOrUnknownAsync`, re-asks "no access" on `CallerRecordAccessProbe.NotFoundRetryDelay` (test seam `SenderReadReaskDelay`, rigs use `attempt < 3 ? Zero : null`); Unknown logged separately; undo doc comment states the two-fault limit; test doubles switched to OrUnknown; 3 new stamp-rig tests (Unknown, asked 3 times, 404-then-Read). NEXT: rerun communication suites (a stale test run held DLLs), format verify, commit, push, send uac-r2 the fix diff (it will run a full pass). Compose test failures here = un-pulled LFS fixtures (129-byte pointers), not this change. |
| **Previously** | None runnable. Task 031 done 2026-12-13 (spaarke-acs-dev deleted with the owner's go, verified; owner confirmed sends before and after; notes/task-031-notes.md). Remaining: **030** (UAT of attach/open, blocked on #3880, word-add-in-r1) and **090** wrap-up (after 030; run /test-diet). |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`. PR #4219 merged (447c149ce8), #4114 closed; dev runs candidate 81 (e919ae9070, gate PASS). |
| **Portfolio** | Project Issue #3887, Board #2, Epic #431. Board says Tasks Completed = 12 (synced 2026-12-10); actual 16/18. Sync failed 2026-12-13: the gh token lacks `read:project`/`project` scope (`gh auth refresh -s project`). |
| **Next action** | Wait for #3880 (030): #3880 has had no PR or activity since 2026-12-07. The owner chose "Ask word-add-in-r1"; 2026-12-14: word-add-in-r1 is building it now (owner: "We build it now"), same split; it will send the PR number and the dev-live notice. Nothing of r4's is unmerged on the materializer (checked 2026-12-14). Open with the owner: fix #4211/#4212 here while #3880 is built? Open follow-ups: #4211, #4212 (D8/D9), #4236 (D10, SPA threads); #3902 close after an ACME deploy. Dev runs candidate 82 (6f3618bc63); no ACS setting is left on spaarke-bff-dev. |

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
