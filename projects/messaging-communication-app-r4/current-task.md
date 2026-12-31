# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-31 (incoming email checked on dev)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | All open code items are merged and live on dev: #5056 and #5060 in build 120, #5066 in build 121 |
| **Next action** | Ask the owner about the open choices below. The look on dev is complete: on 2026-12-31 a new incoming email (row 2d6ecca4-2d05-f211-b017-002248359bb2) arrived within three minutes and is right (own thread, filing suggested with name and number, archived file indexed, no failed step of ours), as were a saved one (row 40273fce-d504-f211-b015-6045bdd5f95c, word-add-in-r1's, read only) and three archived ones |

## In flight
- Nothing. PR #5104 (#5096, D40) landed as 9e434892ae; it needs no look on dev.

## Open
- #4898: rows sent before the fix keep an empty box. Filling them is a data change and needs its own go from the owner.
- Told provisioning-r1 what ACME needs (2026-12-27); it reports back when ACME has the new BFF.
- #4678 (D27), for a customer environment with a staging slot: no slot may keep running the previous BFF build on the same queue; it would enrich these posts. Before a rollback, let the CommunicationPostSend jobs run empty.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folder `C:/wtm7` is for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 121. Since build 106: conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.17 (#4687, #4734), CommunicationMessageActions 1.0.16 (#4767). #4898 and #4986 were checked live and passed.
- Test messages that stay in place: 3ba88367-e302-f211-b017-00224829aef9, d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2, 189cdc81-6504-f211-b015-3833c5eff13d. No further sends are approved.
- Not checked live: #4934, #4953 (the time limit), #4824, #4825, #4834, #5037, a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Handed off 2026-12-29: #4236 (external SPA threads) to spa-r4.

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- One local ArchTests run at a time on this PC. After a source line changes, look for ArchTests controls that quote it.
