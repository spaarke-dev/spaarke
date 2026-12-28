# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-27 (#4734 merged and live on dev; #4767 filed)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #4734 (D29) is done: PR #4745 merged (272ac637c0), CommunicationTimeline 1.0.17 live on dev 2026-12-27 |
| **Next action** | Merge the #4767 PR when every check is green, then send the merge commit to the release coordinator for the next control round; then #4678 (D27) |

## Open
- #4767 (D30): built, CommunicationMessageActions 1.0.16. The box's cell keeps its "Name" label on email records, because the label belongs to the form.
- #4678 (D27): before customers post from the external site.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folder `C:/wtm7` is for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 102 (e25dd1a715), conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.17 (#4687, #4734).
- Two approved test messages passed and stay in place: d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2. No further sends are approved.
- Not checked live: a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
