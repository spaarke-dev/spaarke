# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-30 (paused for a PC restart; nothing running, nothing unsaved)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4934 (D35) merged as 2e60f20634 (PR #4952), live on dev in build 113 since 2026-12-30 08:33Z, not tried live. #4898 merged as 8405fe0615 (PR #4927), live on dev in build 112, not tried live |
| **Next action** | Paused until the system monitor session says the restart is done. Then wait for the owner's answers to two questions: (1) one test Message on dev for #4898, filed under the TEST 065 project; (2) the email display change (session notes folder, note of 2026-12-30). Start neither without a yes. #4953 (D36) is open, not started |

## Open
- #4948 (spaarke-ip-module-r1) changes `CommunicationService.cs` on IP's branch, agreed 2026-12-30. Our conditions: a failing step never fails or repeats a send and the id is kept; at most about 2 s wait; tests for both, and for production DI. IP sends us the diff at its final head before the merge; uac-r2 reviews the same head. #4953 follows it.
- #4898: rows sent before the fix keep an empty box. Filling them is a data change and needs its own go from the owner.
- Told provisioning-r1 what ACME needs (2026-12-27); it reports back when ACME has the new BFF.
- #4678 (D27), for a customer environment with a staging slot: no slot may keep running the previous BFF build on the same queue; it would enrich these posts. Before a rollback, let the CommunicationPostSend jobs run empty.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folder `C:/wtm7` is for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 113 (2e60f20634, 2026-12-30 08:33Z; #4934, not tried live), after build 112 (#4898, not tried live), after build 111 (#4824, #4825, #4834, not tried live). Since build 106, conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.17 (#4687, #4734), CommunicationMessageActions 1.0.16 (#4767).
- The external test post 3ba88367-e302-f211-b017-00224829aef9 (approved 2026-12-28) stays in place.
- Two approved test messages passed and stay in place: d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2. No further sends are approved.
- Not checked live: a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Handed off 2026-12-29: #4236 (external SPA threads) to spa-r4.

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
