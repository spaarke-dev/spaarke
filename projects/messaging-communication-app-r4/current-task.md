# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-10 ~18:00Z (task 022 IMPLEMENTED, uncommitted; unit tests running)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Task 022 in progress** (native Message sender, FR-15; FULL, opus/xhigh). Owner decided 2026-12-10 (notes/decisions.md): (1) record-create failure fails the send, 503 `sdap.communication.message_not_saved`; (2) unfiled, unrouted send → NEW Direct thread via `ThreadResolutionRequest.CreateWhenNoChannelKey`. **Done (uncommitted):** `MessagingChannelSender` rewritten in place (logger only, transmits nothing, returns FromAddress, no ids; ADR-046 A1 rule 1, so no new file, net-zero DI); `SendMessageAsync` drops sprk_acs* writes + echo mark (`MarkOutboundEchoProcessedAsync` deleted), create now fatal, dead no-record branches removed; strategy answers CreateNew when flag set; doc drift fixed (IThreadKeyStrategy, IThreadResolver); `MessageNotRecorded` kept, marked not emitted (023 removes with client wording). Tests: 001 file (2 Acs tests removed, create-failure rewritten, new unfiled-send Direct-thread test), 004 attachment create-failure test rewritten, MessageSendTests (echo tests + scaffolding removed, native no-ACS test added), routing test ctor, `MessagingChannelSenderTests.cs` deleted (git rm). BFF build clean. |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`, fast-forwarded to master `186b3207c3`. 022 goes in a new PR from this branch. No temporary worktrees. |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | Read test run output (task bybdfm0cn: filter Communication/Thread/Messag/Direct). Then check `tests/integration/seam/Communication/MessagingSpineSeamTests.cs:193-241` and `PrivateMessageSendTests.cs:246` (assert sprk_acs* on outbound) and `ThreadResolverSeamTests.cs:361`, `DirectMessageRecipientStampTests.cs:675` (fake senders returning ACS ids). Then: full BFF unit + ArchTests, publish size vs fresh master (C:\wt022m / C:\wt022b), conflict-check, code-review + adr-check, notes/task-022-notes.md, TASK-INDEX 022 ✅, PR (cite ADR-046 A1, owner decisions), message uac-r2 for review. |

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

> **Task 030 note (2026-12-10):** Conversation Panel **1.18.16 is LIVE on dev** (theme-r3 commit 284ee8c530, PR #4084 not merged yet; owner go; import 100%; dark/light checked; attach/open NOT exercised). Task 030 builds/deploys no panel: it UAT-checks attach/open on that build.
