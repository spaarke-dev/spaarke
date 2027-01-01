# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2027-01-01 (#5190 and #5195 merged, dev release requested)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Both RegardingResolver fixes are on master: #5190 (#5080, D39) as 2a247966f0d8178ba6d276ea5acaeb3781c338fb, #5195 (#5193, D45) as e4ef30bfa82e4c63cf480047b4cb4765a7547e0d. The coordinator is asked to put control 1.6.16 and script 1.5.0 on dev in one import (dev has 1.6.14 and 1.4.0); way back 1.6.15 with script 1.4.0 |
| **Next action** | When the coordinator writes that it is live: run the checks below, result to uac-r2, the coordinator and provisioning-r1 (local_c07833dc), then set D39 and D45 to done. SpaarkeMaster 1.6.0.1: provisioning-r1's release PR refreshes the control copy; the version check is on both release lists. Before any test send from dev: the owner's go and a time from the coordinator |

## Checks on dev after the release
- A saved email and a saved event: open, wait, close; Modified On and Modified By unchanged, no filing request.
- A new to do from a matter's list still gets its related-record fields.
- A new to do from a matter, closed without saving, then a blank new to do, saved: no related record. A pick on a blank new to do is saved.
- A new to do or event: pick invoice A, put invoice B in the Invoice field, save: all of A is saved.
- A new report card: pick one matter, then another, save; the number, name and lookup are the second matter's.
- These make and change test records only (root CLAUDE.md §6), never saved emails or events of others.

## Landed, still to follow
- #5148: a mailbox that is not enabled for sending sends nothing. Live on dev since 2027-01-01 12:29Z, not yet used by a real send. Before an environment gets its first BFF build with it, the accounts on No are counted there (the column's default is No). Dev: 2 accounts, ACME: 1, all on Yes.
- #5156: unused playbook step removed (Send Email). Live on dev with BFF build 129 since 2027-01-01 18:49Z. Type 21 and the name `sendEmail` stay reserved. Before the first build with it in another environment the coordinator counts the steps of type 21 and looks whether a playbook form hosts the old control `PlaybookBuilderHost`.
- Filed with consolidation-r1, who took them over: #5151, #5153, #5154 (D42 to D44).
- To commit a JSON change from a temporary worktree, put the main worktree's `node_modules/.bin` on PATH for the hook.

Other changes to sending wait for the owner's answer to uac-r2's question; do not ask separately.

## Open
- #4898: rows sent before the fix keep an empty box. Filling them is a data change and needs its own go from the owner.
- Told provisioning-r1 what ACME needs (2026-12-27); it reports back when ACME has the new BFF.
- #4678 (D27), for a customer environment with a staging slot: no slot may keep running the previous BFF build on the same queue; it would enrich these posts. Before a rollback, let the CommunicationPostSend jobs run empty.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folders `C:/wtm7` and `C:/wt/r4f5080` (half removed, all merged, no links left in it) are for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 129. Since build 106: conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.17 (#4687, #4734), CommunicationMessageActions 1.0.16 (#4767). #4898 and #4986 were checked live and passed.
- Test messages that stay in place: 3ba88367-e302-f211-b017-00224829aef9, d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2, 189cdc81-6504-f211-b015-3833c5eff13d. No further sends are approved.
- Not checked live: #4934, #4953 (the time limit), #4824, #4825, #4834, #5037, a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Handed off 2026-12-29: #4236 (external SPA threads) to spa-r4.

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- One local ArchTests run at a time on this PC. After a source line changes, look for ArchTests controls that quote it.
