# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 21:00 (#4641 being built in C:/wtm4; client PR on hold; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Building #4641 + the two 503 codes in worktree `C:/wtm4`, branch `work/messaging-r4-conversation-access` (from master with uac-r2 #4646, 8d62006b57). Client PR #4643 (all checks green at 61297fbdf2) ON HOLD for the owner's decision on #4644 |
| **Next action** | #4641: in `CommunicationRecordAuthorizationFilter` ask Read + AppendTo through `CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateOrUnknownAsync` (404 = no access, null = 503 "try again") for thread create and for a Message naming no thread; tests in `CommunicationRecordAuthorizationContractTests` (+ `RecordingProbe`, `CountingProbe` overrides). PR, then uac-r2 does one pass at the head. Then a SECOND PR for #4504 part 2 (enrichment + arrived notification in a post-send job, as email does). On the owner's answer: #4644, then merge #4643 |

## Done
- Server PR #4640 merged (dd5559c5e9): #4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 has the merge SHA.
- Client PR: #3930, #3931, #4422, #4503, #4522, wording for #4318 and #4505. #4422's rename came from master (#4632/#4623). Controls: MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, CommunicationActions 1.3.36, SemanticSearchControl 1.1.103. CommunicationTimelineRegarding 1.0.12 not rebuilt: no form uses it.
- PCF package locks are out of step with package.json (filed by others): after `npm install`, restore the lock files.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; five PCF zips (the owner imports). Check on dev.
2. #4504 part 2 after uac-r2's PR merges: work after the answer, and `RestrictedContentOwnerTeamUnresolved` / `CommunicationFilingUnresolved` join the 503 group.
3. uac-r2 #4646 reviewed (no objection) and merged: 8d62006b57.
4. #4641 (D23): Read and AppendTo when creating a conversation on a record or messaging a record without one. Send uac-r2 the design line first.
5. #4644 (D24): confirmed in the code and filed.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
