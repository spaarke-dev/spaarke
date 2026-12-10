# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-10 (PR #4010 MERGED 186b3207c3; task 022 next)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Task 022 next** (native Message sender behind `ICommunicationChannelSender`, FR-15; opus/xhigh, FULL; POML `tasks/022-native-message-sender.poml`). **PR #4010 MERGED** 2026-12-10 16:40Z as `186b3207c3` on the owner's go (tasks 001–005, 010–013, 020, 021 + #3924; closed #3881, #3924). CI before merge all green (Router, Tier 1 ArchTests, audit, client lint, six Tier 2 shards "passed on first run"). uac-r2 cleared both master merges (`7b396deca1`, `46fd6b0382`); it rides uac-r2's candidate 77 (dev deploy is uac-r2's, with the owner's go there). Closed today: #4028 (Identity.Web 4.16.1, merged) and #4067 (duplicate of #4050, closed unmerged). **Conversation Panel**: master has 1.18.15 (not deployed); theme-r3 (session "dark mode and command bar", local_26cca126) merges master, adds its `colorSchemeClassName` fix, ships one combined **1.18.16** to the owner for a deploy go, and reports back; task 030 uses that build rather than packing its own. |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`, fast-forwarded to master `186b3207c3`. 022 goes in a new PR from this branch. No temporary worktrees. |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | Run task 022 through task-execute: read `notes/acs-transport-assessment.md` (sender section, thread targeting), then the 001 characterization tests; native send replaces `MessagingChannelSender` one-for-one (or drop the sender call, per the POML constraint). uac-r2 reviews the PR. Task 030 waits on theme-r3's 1.18.16 result. |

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
