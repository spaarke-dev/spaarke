# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 late (PRs #4649 and the #4504 part 2 PR open; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4649, #4653 and #4655 merged (dd914fa083). **PR #4656** (`C:/wtm6`, #4652): head 943cb1cb0a, CI running; no access change, so no uac-r2 review. BFF dev deploy requested from the release coordinator (it sends the SHA). PR #4643 ON HOLD for the owner (#4644) |
| **Next action** | (a) Merge #4656 pinned when every check is green, tell the coordinator, remove `C:/wtm6` with the safe script. (b) After the deploy: the live check for uac-r2 (item 7 below). (c) On the owner's answer: #4644, then #4643 and its own deploy request |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2 (#4653), #4641 (#4649) and #4654 (#4655) merged; #4652 is PR #4656. Owner question open: who is notified of a reply (#4644), everyone in the conversation (recommended) or only the people picked.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641 merged; the new-conversation screen offers only readable records, no follow-up.
5. #4644 (D24): confirmed in the code and filed.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

7. Live check asked by uac-r2, after the dev build with #4646 (8d62006b57) is announced: one new unfiled Message, plain text, no file, marked as a test, owner's account to Test User 1 only (confirm the row is a test user). Send uac-r2 the message id, UTC time and build SHA; if refused, the status and code, no retry. Keep the message until uac-r2 is done, then remove it.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
