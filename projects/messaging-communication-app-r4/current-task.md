# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-26 (build 102 and the client parts are live on dev; load check passed, sends not tested)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | **All code is merged and live on dev**: BFF build 102 (e25dd1a715, with #4675), conversation page, Console and the five PCFs of #4643. Load check 2026-12-26 passed and reported to the coordinator; not checked: sends, #4318/#4505 wording, CommunicationActions (no form hosts it) |
| **Next action** | (a) Live sends (owner yes 2026-12-26): the reply is DONE and passed on the conversation page (message d5c71f45-4701-f211-b017-002248359bb2, "TEST r4 reply 2026-12-26", nobody named, file test-4501.txt whose name was used before). Test User 1 got one notice (#4675), the file was accepted and kept its name (#4422), message and file readable by Test User 1 and not by the UAC child user. The second message (two people) is DONE and passed: d9e04f0d-4a01-f211-b017-002248359bb2, "TEST r4 two people 2026-12-26", on test project b95739fb-65b4-4cbb-bde0-5783c9db4934 (not ours; owner approved), new thread dbe04f0d-4a01-f211-b017-002248359bb2, sent by a direct service call because no screen starts one; Test User 1 and the UAC child user got one notice each, nobody else, both can read it. No further sends approved. Not checked live: #3930 and #3931 (reply boxes on the forms). (b) #4687 (D28), owner 2026-12-26: "Yes, send a Message into the conversation". Built on branch work/messaging-communication-app-r4-4687 (from current master, holds these notes): `CommunicationTimeline` sends a Message unless the conversation holds only email (decided once at first load; empty = Message; no box until loaded); attach on a Message needs the `messageAttachments` flag; control 1.0.16, bundle built and committed; library suite and typecheck run. Review and Codex findings fixed (reads the whole conversation before choosing; a new message no longer changes To on a started email); D29 (#4734) filed, owner choice open. PR #4732 merged 2026-12-26 (447f147c7a); CommunicationTimeline 1.0.16 live on dev 2026-12-26 20:15Z; look at three live forms passed (Messages only and mixed: Message box without To; email only: To/Cc/Bcc), nothing sent. Not checked: a real send from the box (needs a new yes). NEXT: owner choice on D29 (#4734). (c) #2625: PR #4715 merged (bfa5427373), not deployed yet. Follow-up PR #4721 (#4717) agreed 2026-12-26 with one change to the "message gone" notice; field-mapping-r1 merges it. (d) Ask about ACME (#3902) and #4678. (e) The leftover folder `C:/wtm7` is for the owner to delete |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deployed to dev 2026-12-26; load check passed.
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
