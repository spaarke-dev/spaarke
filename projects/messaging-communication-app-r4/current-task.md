# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-25 20:30Z (unfiled Message test passed; dev deploy waits for the owner's NDA test)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | **All code is merged**: #4675 (3cb72be653, #4644) and #4643 (0a6d9c3009: #3930, #3931, #4422, #4503, #4522). Dev deploy of BFF, Console and `sprk_communicationconversationpage` requested from the release coordinator. Dev runs BFF build 101 (421a7378f5), without #4675 |
| **Next action** | (a) The coordinator deploys after the owner's NDA test: BFF build 102, then Console and conversation page, then it imports the five PCFs itself (MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearch 1.1.103; the owner imports nothing). Check each part on dev when it reports it live. (b) Test Message 17fcefc9-a000-f211-b017-00224829aef9: keep until uac-r2 is done, then remove it as our own test record. (c) Ask the owner about #4687 (D28), ACME (#3902) and #4678. (d) The leftover folder `C:/wtm7` is for the owner to delete |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request sent 2026-12-25; check on dev once it is live.
2. #4504 part 2 (#4653), #4641 (#4649) and #4654 (#4655) merged; #4652 (#4656) merged.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641 merged; the new-conversation screen offers only readable records, no follow-up.
5. #4644 (D24): owner chose everyone in the conversation except the sender, only those who can read the message. Addressees are stored as contacts or bare addresses, so they are mapped to users by email.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

7. Live check asked by uac-r2: done 2026-12-25T20:21:57Z on build 101 (421a7378f5), without #4675. Status 200, owner Direct message owner team, Read for sender and Test User 1 only. Reported to uac-r2 and the coordinator.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
