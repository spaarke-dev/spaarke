# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2027-01-01 20:45Z (#5200: second version of the script, in review)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | PR 5201 (branch work/messaging-communication-app-r4-d47, in the main worktree) for #5200 / D47: RegardingResolver 1.6.17 and pre-save script 1.5.1. Live on dev: 1.6.16 with 1.5.0, which stays (coordinator and uac-r2). Dev write slot handed back |
| **Next action** | uac-r2 reads PR 5201 at the exact head (asked), then merge when green, dev request to the release coordinator with a slot for form checks (control first, then script). Then D39, D45, D47 to done |

## #5200 in short
- Control 1.6.17: getOutputs reports only the record type. Script 1.5.1: finds the payload in its own window or one above, takes it only for its own table and record id, writes only what differs, forces no column, removes the payload after a successful save (PostSave).
- Order of release: control first or both together. The new script with the old control can keep the name and number of an earlier record, as today.
- The release condition for packages and imports outside dev is 1.6.17 with 1.5.1 (coordinator, provisioning-r1).

## Checks on dev after the release of 1.6.17 with 1.5.1
Passed with 1.6.16 already: a saved To Do opened changes nothing; a new To Do from a matter; a blank Event after an earlier pick; a second pick on a Report Card (not saved).
1. Pick a matter on a blank new To Do, Event and Message, save: record id, lookup, stamp, name and number read from the server all name it. As an ordinary user (Test User 1); the Message main form needs a user who gets it.
2. Pick A, then set another lookup by script, save: the row is all of A. And the other way round.
3. Pick, save, keep the form open, pick another record: the row names the second one, also after the refresh.
4. A save that is refused, then saved again: the choice is complete.
5. Two new forms with different picks; a quick create over an open form.
6. A pick on a blank new Report Card, saved.
7. A saved To Do, Event and email opened and closed: version unchanged.
Seen once, cause unknown: a new To Do from a matter right after saving another had only its matter lookup; six later tries were fine.

Own test rows on dev: To Do d342a0b9-1b06-f211-b017-7c1e528151de and 308dab56-1c06-f211-b015-6045bdd5f95c, Event 12df322b-1d06-f211-b015-6045bdd5f95c (keep until the new pair is checked) and 2fbb723a-1d06-f211-b015-6045bdd5f95c ("TEST 5193-…"). Scratchpad scripts: rows.sh, full.sh, ver.sh, mix.js, forms.js.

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
