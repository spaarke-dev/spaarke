# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2027-01-01 (#5148 and #5156 merged)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Two fixes of the RegardingResolver control wait for checks. PR #5190 (#5080, D39, 1.6.15) at e87dc04b189bf7861dea59a3267da71c9fb397b1, agreed by uac-r2 at that head. PR #5195 (#5193, D45, 1.6.16 with pre-save script 1.5.0) at 17c8fe347c3749d95e48f30e0dd1f9eda9fc702a, Opus review and uac-r2's first look done and their findings fixed, agreed by uac-r2 at that head (a clean merge of master keeps it; any other change to the control, the script or bffWrites goes back). Worktree `C:/wt/r4f5080`, now on branch `work/messaging-communication-app-r4-5193` |
| **Next action** | Merge #5190 pinned to its head once every check is green and the Router log says UNIT_TESTS: pass; then merge master into #5195, and merge that one on green checks. Landed SHAs to uac-r2 and the coordinator. One release request for 1.6.16: control and script in one import, else the control first; way back 1.6.15 with script 1.4.0; SpaarkeMaster 1.6.0.1 needs both |

## Checks on dev after the release
- A saved email and a saved event: open, wait, close; Modified On and Modified By unchanged, no filing request.
- A new to do from a matter's list still gets its related-record fields.
- A new to do from a matter, closed without saving, then a blank new to do, saved: no related record. A pick on a blank new to do is saved.
- A new to do or event: pick invoice A, put invoice B in the Invoice field, save: all of A is saved.
- A new report card: pick one matter, then another, save; the number, name and lookup are the second matter's.
- These make and change test records only (root CLAUDE.md §6), never saved emails or events of others.

## Landed, still to follow
- #5148: a mailbox that is not enabled for sending sends nothing. Live on dev since 2027-01-01 12:29Z, not yet used by a real send. Before an environment gets its first BFF build with it, the accounts on No are counted there (the column's default is No). Dev: 2 accounts, ACME: 1, all on Yes.
- #5156: unused playbook step removed (Send Email). Type 21 and the name `sendEmail` stay reserved. Before the first build with it per environment the coordinator counts the steps of type 21 and looks whether a playbook form hosts the old control `PlaybookBuilderHost`. Dev, 2026-12-31: 0 of 92 steps, no form.
- Filed with consolidation-r1, who took them over: #5151, #5153, #5154 (D42 to D44).
- To commit a JSON change from a temporary worktree, put the main worktree's `node_modules/.bin` on PATH for the hook.

Other changes to sending wait for the owner's answer to uac-r2's question; do not ask separately.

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
