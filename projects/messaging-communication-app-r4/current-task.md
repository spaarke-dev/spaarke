# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-25 (owner decided #4644: notify everyone in the conversation; it is being built)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | **#4644**: owner, 2026-12-25: "Yes everyone". Worktree `C:/wtm7`, branch `work/messaging-r4-reply-notifies-conversation`, **uncommitted**: `CommunicationFanOutTargetingService.GetConversationRecipientsAsync` (a Message only), `CommunicationArrivedProducer` (also asks Read on the message), `ConversationReplyRecipientsTests.cs`, spine doc. Emails and the assessed notice unchanged. All other server PRs merged; the dev BFF deploy (104fee2e03 or later) is queued behind the owner's NDA test |
| **Next action** | (a) #4644: suites green, tests fail with the old producer, publish size vs a fresh master build, `/conflict-check`, one adversarial review (Opus), commit, PR, uac-r2 AGREE, merge pinned, tell the coordinator, remove `C:/wtm7`. (b) Bring master into this branch, re-check and merge #4643, send its deploy request. (c) After the BFF deploy: item 7. (d) At the end ask about ACME (#3902) |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2 (#4653), #4641 (#4649) and #4654 (#4655) merged; #4652 (#4656) merged.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641 merged; the new-conversation screen offers only readable records, no follow-up.
5. #4644 (D24): owner chose everyone in the conversation except the sender, only those who can read the message. Addressees are stored as contacts or bare addresses, so they are mapped to users by email.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

7. Live check asked by uac-r2, after the dev build with #4646 (8d62006b57) is announced: one new unfiled Message, plain text, no file, marked as a test, owner's account to Test User 1 only (confirm the row is a test user). Send uac-r2 the message id, UTC time and build SHA; if refused, the status and code, no retry. Keep the message until uac-r2 is done, then remove it.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
