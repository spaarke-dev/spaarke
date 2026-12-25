# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 late (PRs #4649 and the #4504 part 2 PR open; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4649 merged. **PR #4653** (`C:/wtm4`, `work/messaging-r4-message-post-send`): uac-r2's one change is committed (34ab43ca04, "the job adds no reader"), master being merged in, suites and mutation runs going; NOT pushed. **PR #4655** (`C:/wtm5`, `work/messaging-r4-conversation-core-record`, head 34e900bcb0): NO approval; rework it to uac-r2's ruling (section below). PR #4643 ON HOLD for the owner (#4644) |
| **Next action** | (a) #4653: check the runs, `git checkout -- src` if a mutation is left, push, drop the "reads the conversation's people again" limit from the PR text and say only "the job adds no reader to a message", send uac-r2 the new head. (b) Rework #4655, own review, push, send uac-r2 the head. (c) Merge each pinned when approved and green. (d) Dev deploy request. (e) On the owner's answer: #4644, then #4643. (f) Remove `C:/wtm4`, `C:/wtm5` with the safe script after their PRs merge |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## PR 4655 rework (uac-r2's ruling, 2026-12-24)
- A reply is not refused for lack of the matter. Before the send, as now: Read and AppendTo on the conversation's own record. If that record derives another core record, ask the sender's Read on it: held = nothing more. Not held or not answered = after the join ask the sender's effective Read on the Message (`CheckSenderCanReadAsync`): held = sent; not held = undo, 403; not answered = undo, 503. Nothing queued, announced or shared for an undone Message; its files go too. Use the existing check and undo.
- A Message naming a conversation AND another record: Read and AppendTo on the named record before the send; its core record follows the same rule. Client that sends both: only `NewThreadModal.tsx` (the same record as the conversation).
- The #4649 path (new Message on an invoice, no conversation): use this rule there too only if its join shares with the invoice's members; the join takes the regarding by priority, matter first (`ThreadResolver.ReadRegardingAnchorAsync`), so check and tell uac-r2 with the line.
- Tests (each fails before): member without the matter replies = sent and readable; reader with no share = undone, 403, nothing left; no answer = 503, nothing left; Read on the matter = no check after the join; conversation plus an unreadable record = 403 before the send. The refusal names no record. Emails and bulk unchanged. Neutral wording: say what is required.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2 and #4641: see Next action. #4652 (D25, the email half of the host-stop defect) is filed; do it after part 2 merges.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641 merged; the new-conversation screen offers only readable records, no follow-up.
5. #4644 (D24): confirmed in the code and filed.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

7. Live check asked by uac-r2, after the dev build with #4646 (8d62006b57) is announced: one new unfiled Message, plain text, no file, marked as a test, owner's account to Test User 1 only (confirm the row is a test user). Send uac-r2 the message id, UTC time and build SHA; if refused, the status and code, no retry. Keep the message until uac-r2 is done, then remove it.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
