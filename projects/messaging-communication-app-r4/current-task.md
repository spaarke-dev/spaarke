# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 late (PRs #4649 and the #4504 part 2 PR open; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | All server PRs merged: #4640, #4649, #4653, #4655, #4656 (104fee2e03). BFF dev deploy requested from the release coordinator (waits for the owner's NDA test; it sends the SHA). PR #4643 ON HOLD for the owner (#4644) |
| **Next action** | (a) On the owner's answer: build #4644 (uac-r2 reviews), then merge #4643 and send its own deploy request. (b) After the BFF deploy: the live check for uac-r2 (item 7 below) and a browser check. (c) At the end ask about ACME (#3902) |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2 (#4653), #4641 (#4649) and #4654 (#4655) merged; #4652 (#4656) merged. Owner question open: who is notified of a reply (#4644), everyone in the conversation (recommended) or only the people picked.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641 merged; the new-conversation screen offers only readable records, no follow-up.
5. #4644 (D24): confirmed in the code and filed.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

7. Live check asked by uac-r2, after the dev build with #4646 (8d62006b57) is announced: one new unfiled Message, plain text, no file, marked as a test, owner's account to Test User 1 only (confirm the row is a test user). Send uac-r2 the message id, UTC time and build SHA; if refused, the status and code, no retry. Keep the message until uac-r2 is done, then remove it.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
