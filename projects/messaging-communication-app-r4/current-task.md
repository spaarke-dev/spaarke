# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-26 (#4734 built on the work branch; everything else merged and live on dev)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4734 (D29), owner 2026-12-26: "Yes link them". An email reply from the timeline's box names its conversation; the next reply goes to the person who wrote, not our own mailbox. Client only, control 1.0.17, branch `work/messaging-communication-app-r4-4687` |
| **Next action** | Merge the #4734 PR when every check is green, then ask the release coordinator to import CommunicationTimeline 1.0.17 and look at an email-only form (no send without a new yes) |

## Open
- #4678 (D27): before customers post from the external site.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folder `C:/wtm7` is for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 102 (e25dd1a715), conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.16 (#4687).
- Two approved test messages passed and stay in place: d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2. No further sends are approved.
- Not checked live: a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
