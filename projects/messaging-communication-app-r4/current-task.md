# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2027-01-02 (#5206 in work)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #5206 (D48), branch `work/messaging-communication-app-r4-5206` (owner: "Fix it", 2027-01-02). `findHostRegardingLookup` in PolymorphicResolverService replaces the loose match for pick, clear and stamps; `regardingCatalogForHost` names a Message contact `sprk_regardingperson`; the email connections writer uses it too. Shared list `tests/fixtures/regarding-lookups/host-lookups.json`, tests `regardingHostLookups.test.ts`, `RegardingLookupListAgreementTests.cs`, new cases in `ResolverWriteHandler.test.ts` |
| **Next action** | PR 5231: a clean online run, the word of uac-r2 at the head, merge; then the landed SHA to uac-r2 and the release request to the coordinator (RegardingResolver 1.6.18 and CommunicationConnections 1.8.3 together). On dev after the release, own marked records, read from the server: a saved Message from matter to contact, a saved Event with `sprk_sourcedocument` filled (it stays), one clear; results to uac-r2. With the owner signed in: the refusal seen once on an own test Message before the release, and the Message main form. Then #5232 (D49), shape first |

## #5200 in short
- Control 1.6.17: getOutputs reports only the record type. Script 1.5.1: finds the payload in its own window or one above, takes it only for its own table and record id, writes only what differs, forces no column, removes the payload after a successful save (PostSave).
- Order of release: control first or both together. The new script with the old control can keep the name and number of an earlier record, as today.
- The release condition for packages and imports outside dev is 1.6.17 with 1.5.1 (coordinator, provisioning-r1).

## Checks on dev with 1.6.17 and 1.5.1 (2027-01-01)
Passed, read from the server: a pick on a blank To Do and a new Event; a stopped save, then saved; on an Event, pick A, then another lookup by script; a saved To Do picked again, then saved again; a waiting pick of another new form and a leftover pick (both simulated by script); a saved To Do and Event opened, versions unchanged; a pick on a new Report Card.
Failed: another pick on a saved Event (#5206).
Not done: the Message main form (the pair does not count as checked for outside dev before that); another lookup first, then a pick; a quick create over an open form; a save by a user who may not write one of the columns.
Report Card: the record url stays empty, noted on #5194.
Seen once with 1.6.16, cause unknown: a new To Do from a matter right after saving another had only its matter lookup; six later tries were fine.

Own test rows on dev, names start with "TEST 5193-" or "TEST 5200-": To Do d342a0b9-1b06-f211-b017-7c1e528151de, 308dab56-1c06-f211-b015-6045bdd5f95c, 74fc3ece-2b06-f211-b015-6045bdd5f95c, 79910689-2c06-f211-b015-6045bdd5f95c, 20f8a3c4-2c06-f211-b015-6045bdd5f95c; Event 12df322b-1d06-f211-b015-6045bdd5f95c, 2fbb723a-1d06-f211-b015-6045bdd5f95c, 8186d6ca-2206-f211-b015-6045bdd5f95c, ee67bdf8-2b06-f211-b015-6045bdd5f95c; Report Card 97dc7ff1-2c06-f211-b015-6045bdd5f95c.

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
