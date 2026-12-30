# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-30 (#4986 built on `work/messaging-communication-app-r4-email-text`, review fixes in progress)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Owner 2026-12-30 "Yes, both": (1) one test Message on dev for #4898; (2) #4986 (D37), an email whose HTML is too complex to show is shown as text. (2) is on branch `work/messaging-communication-app-r4-email-text`: first commit 705c7d4fab, master merged, two reviews done, every F finding fixed. 8,230 related tests passed before the last fixes. Publish size 46.54 MB on master and branch, 185 files each (Release, linux-x64, Compress-Archive, PDBs in); no vulnerable package |
| **Next action** | (2): run the related tests again after the second-review fixes, then ArchTests (one run at a time on this PC; wait for the running one), push, open the PR (neutral wording, "Closes #4986"), send uac-r2 the exact head, merge when green and agreed, ask the release coordinator for the dev build. (1): waits for the owner to sign in to dev in the Browser pane ("Signed in"); then one Message by `POST /api/communications/send` from the signed-in page: to testuser1@spaarke.com, subject and body "TEST r4 related record 2026-12-30 - please ignore", communicationType Message, association sprk_project b95739fb-65b4-4cbb-bde0-5783c9db4934 "TEST 065 normal child project"; read back record type, name, number, address; tell the release coordinator the result. One send only |

## Open
- Owner question asked 2026-12-30, unanswered: fix five related places in a separate small PR (two HTML-to-text helpers, three .eml loaders)? Details only in the session notes folder, note `messaging-r4-eml-render-load-2026-12-30.md`; nothing of it in GitHub. Do not start without a yes.
- #4986 wording: say what is required, never why (issue, PR, commits, comments, test names).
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
- Two approved test messages passed and stay in place: d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2. Approved 2026-12-30: one more (see Next action), nothing else.
- Not checked live: a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Handed off 2026-12-29: #4236 (external SPA threads) to spa-r4.

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
