# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-10 ~17:00Z (task 022 STARTED; Step 0.5 done; PR #4010 merged 186b3207c3)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Task 022 in progress** (native Message sender behind `ICommunicationChannelSender`, FR-15; POML `tasks/022-native-message-sender.poml`). Rigor FULL, opus @ xhigh, steps directional. **Done:** Step 0.5 (rigor declared; conflict-check vs 39 open PRs: no overlap on CommunicationService.cs, CommunicationChannelDispatcher.cs, CommunicationModule.cs, MessagingChannelSender.cs). **Not yet:** Steps 4–7 knowledge load (POML <knowledge> list: api constraints, endpoint/filter/service-registration patterns, BFF CLAUDE.md, bff-extensions, ADR-045/046/010/024/028, testing constraints + mocking patterns, ADR-038, communication-service-architecture.md, notes/acs-transport-assessment.md). Background: PR #4010 MERGED 186b3207c3 (2026-12-10 16:40Z, closed #3881/#3924); uac-r2 and theme-r3 told. Conversation Panel: theme-r3 (local_26cca126) ships combined 1.18.16 to the owner for a deploy go; task 030 uses it. |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`, fast-forwarded to master `186b3207c3`. 022 goes in a new PR from this branch. No temporary worktrees. |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | Step 4: read `notes/acs-transport-assessment.md` (sender section + thread targeting) and the knowledge files; then read `Channels/ICommunicationChannelSender.cs`, `MessagingChannelSender.cs`, `CommunicationChannelDispatcher.cs`, `Threads/MessagingThreadKeyStrategy.cs`, `SendMessageAsync` and `PostToRecordThreadAsync` in CommunicationService.cs, and `CommunicationServiceMessageSendCharacterizationTests.cs`. Decide (POML constraint): new `NativeMessageChannelSender` vs dropping the sender call for Messages; record in `notes/task-022-notes.md`. Work on branch `work/messaging-communication-app-r4` (= master 186b3207c3 + 2 docs commits); new PR when done; uac-r2 reviews. Escalate if any non-Acs 001 characterization test must change. |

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
