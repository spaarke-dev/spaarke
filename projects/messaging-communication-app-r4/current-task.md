# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 22:10 (#4641 committed, review running, not pushed; #4504 part 2 being written; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Worktree `C:/wtm4`. Branch 1 `work/messaging-r4-conversation-access` = #4641 + the two 503 codes, commit fdf6744295 (4,975 communication tests pass; 7 fail without the Read check; publish +4 KB, 45.2 MB; adversarial review running; NOT pushed). Branch 2 `work/messaging-r4-message-post-send` (cut from branch 1) = #4504 part 2, server code UNCOMMITTED. Client PR #4643 ON HOLD for the owner's decision on #4644 |
| **Next action** | (a) Triage the review of #4641, push branch 1, open its PR (Placement Justification, publish size, neutral wording), ask uac-r2 (local_94feedd9-4df1-43b0-b64b-8f530ca3626a) for its one pass at the head. (b) Branch 2: a Message send with `DeferPostSend` (set by POST /send) queues `CommunicationPostSend` with `Message` = announce flag + the join's thread and readers; the file grant moved before the answer. Tests go in a new partial `CommunicationServiceMessageSendCharacterizationTests.PostSend.cs`: queued send, job run, redelivery, queue failure inline, sender-only not announced, readers carried. Then its own PR; uac-r2 reviews it too. (c) Dev deploy request after both merge. On the owner's answer: #4644, then merge #4643 |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2: see Next action (b).
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641: see Next action (a). The new-conversation screen uses the Dataverse lookup as the user, so it offers only readable records; no follow-up.
5. #4644 (D24): confirmed in the code and filed.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
