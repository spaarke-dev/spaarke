# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-29 (#4898 merged; #4934 filed)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4898 (D34) merged as 8405fe0615 (PR #4927), not on dev yet; build requested from the coordinator. #4934 (D35) filed, not started |
| **Next action** | #4934: in `ThreadResolver.MessageRegardingAnchorOf`, a new thread's name follows the sender's own rights on the record. Reuse `SenderMayReadAsync` and `CommunicationRecordAuthorizationFilter.RightsAnsweredFor`; test cases in the issue; own PR; uac-r2 reviews at the exact head |

## Open
- #4898: rows sent before the fix keep an empty box. Filling them is a data change and needs its own go from the owner.
- Told provisioning-r1 what ACME needs (2026-12-27); it reports back when ACME has the new BFF.
- #4678 (D27), for a customer environment with a staging slot: no slot may keep running the previous BFF build on the same queue; it would enrich these posts. Before a rollback, let the CommunicationPostSend jobs run empty.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folder `C:/wtm7` is for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 111 (a8c6a2a492, 2026-12-29 22:54Z; #4824, #4825, #4834, not tried live). Since build 106, conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.17 (#4687, #4734), CommunicationMessageActions 1.0.16 (#4767).
- The external test post 3ba88367-e302-f211-b017-00224829aef9 (approved 2026-12-28) stays in place.
- Two approved test messages passed and stay in place: d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2. No further sends are approved.
- Not checked live: a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Handed off 2026-12-29: #4236 (external SPA threads) to spa-r4.

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
