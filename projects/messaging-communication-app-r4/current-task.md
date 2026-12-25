# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 late (PRs #4649 and the #4504 part 2 PR open; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | PR #4649 (#4641; worktree `C:/wtm5`, branch `work/messaging-r4-conversation-access`, head ace27386de): uac-r2 asked for its one pass, CI running. #4504 part 2 PR (worktree `C:/wtm4`, branch `work/messaging-r4-message-post-send`, head 39fb5e8fd2, contains #4649's commits): reviewed, 3 findings fixed, 4,995 communication tests pass. Client PR #4643 ON HOLD for the owner's decision on #4644. Nothing uncommitted. `C:/wtm5` may sit on a detached commit: check out its branch before a fix |
| **Next action** | (a) uac-r2's verdict on #4649 + all checks green: merge pinned to the reviewed head. (b) Then merge master into the part 2 branch, ask uac-r2 (local_94feedd9-4df1-43b0-b64b-8f530ca3626a) for its pass at that head, merge when green. (c) Dev deploy request to the release coordinator. (d) On the owner's answer: #4644, then merge #4643. (e) Remove `C:/wtm4` and `C:/wtm5` with `scripts/worktree/Remove-WorktreeSafe.ps1` after their PRs merge |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2 and #4641: see Next action. #4652 (D25, the email half of the host-stop defect) is filed; do it after part 2 merges.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641: see Next action (a). The new-conversation screen uses the Dataverse lookup as the user, so it offers only readable records; no follow-up.
5. #4644 (D24): confirmed in the code and filed.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

7. Live check asked by uac-r2, after the dev build with #4646 (8d62006b57) is announced: one unfiled test Message, owner's account to Test User 1; send uac-r2 the message id and time only.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
