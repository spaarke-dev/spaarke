# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 (after the two Opus reviews; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Both reviews are in; applying their fixes |
| **Next action** | Server fixes below on branch `work/messaging-r4-send-fixes`, rebuild, rerun the affected tests, scoped re-check of #4319, then ArchTests and the PR |

## Two change sets
- **Server PR**: branch `work/messaging-r4-send-fixes` (starts at 7b4a31ec9f, pushed, no PR yet): #4318, #4319, #4421, #4504 part 1, #4505, #4548. Tests at 7b4a31ec9f: 1302 + 4848 passed. Mutation run: 13 tests fail when the fixes are broken; the `ParentUndetermined` case was masked and still needs its own proof.
- **Client PR**: 7c712ce430 on `work/messaging-communication-app-r4` (local): #3930, #3931, #4422, #4503, #4522, plus the 409 text in ConversationView.

## Server review findings to fix (all confirmed)
1. #4319: filter step 3b is skipped when a Message has a thread AND associations (`NewThreadModal` sends that). Run 3b for a Message whenever `threadId` is set; email keeps today's condition. The pinned test `..._ChecksTheAssociation_NotTheThreadsRecord` moves to type Email; add Message cases (same record, other record). TELL uac-r2: this also asks AppendTo and Read on the thread's record when the message is associated to another record.
2. #4318: the pair route can never throw the typed refusal (its join returns before `ReparentAsync`): drop the flag there and its test. Test the named route realistically: record-anchored thread, first (preparation) thread read faults, `ReparentAsync` refuses.
3. Stale comments: CommunicationService 1008, 1145, 5871, 6297, 6414; filter `Send` summary; `/send` description in CommunicationEndpoints; `docs/guides/communication-user-guide.md:336`.
4. `EmailChannelSender.MapGraphFailure` non-OData branch: say "did not confirm" when the outcome is Unknown (test it).
5. Undo list: a store that succeeded must survive a scope-disposal fault.

## Client review findings to fix
1. `TimelineComposeBox`: "everyone in this conversation" is wrong when Internal Only (or `threadIsPrivate`): say "the people in your organization in this conversation"; test both.
2. `pcf/CommunicationConversationPanel/jest.config.js:53` comment.
3. `describeSendFailure` 5xx says "Email not sent" even when the server says it could not confirm: carry the `sendOutcome` extension on `SendCommunicationError` and use the "may have been sent" wording for Unknown.
4. Versions after merging master: MessageActions and Timeline from 1.0.14; ConversationPanel to at least 1.18.21. Build Spaarke.Auth, then Spaarke.UI.Components, first. Pages: SpaarkeAi, sprk_communicationconversationpage.

## Agreed with uac-r2 (2026-12-24, confirmed again)
We go first with the server PR; #4319 may be in it (then two passes: ours and theirs at the exact head). If theirs is reviewed and green first, it merges first and it tells us. Keep the step order in `SendMessageAsync`; `UndoUnreadableMessageAsync` stays one method taking the complete list; `record_owner_parent_undetermined` stays 503. Send the exact head with test numbers per project. #4504 part 2 (enrichment + notification after the answer) waits until theirs is merged.

## Then
Publish size vs a fresh master build, `/conflict-check`, PRs with Placement Justification, merge when green, deploy request to the release coordinator, dev check, close issues, update `notes/defer-issues.md`. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Review uac-r2's PR against the private notes (never copy them into the repo). To file: thread messages may notify nobody but the sender (verify first).

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
