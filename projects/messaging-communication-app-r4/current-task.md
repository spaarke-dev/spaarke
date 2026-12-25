# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 late (PRs #4649 and the #4504 part 2 PR open; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4649 and **#4653 merged** (f7beae0f68; #4504 closed). **PR #4655** (`C:/wtm5`): own review done, findings fixed (16521778ee), master merged and pushed (e5e7a9ecaf); full suites running. PR #4643 ON HOLD for the owner (#4644) |
| **Next action** | (a) #4655: read the suites, publish size, PR body numbers, send uac-r2 the head with the answers below; merge pinned when it agrees and every check is green. (b) #4652 (unblocked). (c) Dev deploy request to the release coordinator. (d) On the owner's answer: #4644, then #4643. (e) Remove `C:/wtm5` with the safe script after its PR merges |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## PR 4655: what to tell uac-r2
- Client that sends a conversation and a record together: only `NewThreadModal.tsx` (the same record as the conversation).
- New Message on an invoice, no conversation: the join takes the regarding by priority (`ThreadResolver.MessageRegardingAnchorOf`): matter, project, invoice, ..., work assignment. Invoice of a matter or project joins that record's thread, so #4649 stays. Invoice under a work assignment only joins the invoice's own thread, shared with its members: the new rule is used there (`RegardingFieldMap.ComesBefore`).
- Inherited records with a named conversation keep AppendTo before the send; Read on them is asked by the service, like the core record.
- A bulk request of type Message on an invoice under a work assignment only gets the check too; all other bulk and all email is unchanged.
- Conversation on another record than the Message names: the Message is always checked when the join files it there (not for a contact, account or organization).
- Our choice to confirm: when the core record's Read was not answered and the Message says "no", the answer is 503, not the ruling's 403. The Message is taken back either way.
- Known limits: a share that fails inside the join is logged only, so its sender gets the 403 (needs more than the existing check; not built); a new empty default conversation can stay after an undo and is reused by the next send.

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
