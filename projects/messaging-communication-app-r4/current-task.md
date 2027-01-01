# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2027-01-01 (#5148 and #5156 merged)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | #5080 (D39), owner's yes 2027-01-01 ("Yes fix"): worktree `C:/wt/r4f5080`, branch `work/messaging-communication-app-r4-5080`, cut from 765b4db091; code read, nothing written yet |
| **Next action** | In `src/client/pcf/RegardingResolver/RegardingResolver/RegardingResolverApp.tsx` (auto-detect effect, ~950): a saved row (host record id present) writes nothing on open. Failing test first (`__tests__/RegardingResolverApp.test.tsx`, describe SRFR-045), then the fix, docs, version 1.6.14 → 1.6.15 in every place the `pcf-deploy` skill lists, one Opus review, PR, uac-r2's look if it touches filing (access), merge when green, release request to the coordinator |

## #5080, what is known
- The control is on the forms of Analysis, Event (3), Message, To Do and Report Card. Live on dev: 1.6.14.
- For a saved row the effect calls `applyRegardingSelection`, so opening the form files the row under the first filled lookup of the catalog. Creating (formType 1) works through `setValue` and the pre-save bridge and stays as it is.
- Decision: no write on open for any saved row, also not when its related-record fields are empty ("Opening a record's form changes nothing on the record"). Dev rows with a matter or project but an empty record id: 14 communications, 1 to do, 8 events; they stay as they are until someone picks.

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
