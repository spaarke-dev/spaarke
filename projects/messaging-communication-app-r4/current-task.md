# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-29 (#4824, #4825, #4834 being fixed)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Owner 2026-12-29 "Yes fix it": fixing #4824, #4825, #4834 (D31-D33) on this branch. origin/master merged locally (a52bc4d217), not pushed |
| **Next action** | Finish the three fixes with regression tests (design below), then build, related tests, ArchTests, publish size against fresh master, one adversarial review, push, one PR with "Closes", bind it, offer Auto-fix; after the merge ask the release coordinator for a dev deploy |

## Design of the three fixes
- **#4824 webhook** (`CommunicationEndpoints.cs` HandleIncomingWebhookAsync): when the submit throws, remove the dedup key and rethrow. **Delta** (`MailboxDeltaReconciliationService.cs`): keep the old cursor when any enqueue of the batch failed.
- **#4825**: a resend keeps the job's original `CreatedAt`, an ordinary late duplicate is a new job. Row exists, markers gone and the job is older than `InboundRun.MarkerRetention` (keep that constant: admin-monitoring task 023b uses it) -> the intake door still runs as today, no `finished` marker is written, then the run throws `InboundEmailUnfinishedException` with a new reason; the handler ends it as Poisoned at the first delivery, without `LeftMailboxReason`. Ordinary duplicates stay a success. Tell session "Design an admin monitoring list for system alerts" (local_734d80f5-4971-40eb-881a-328cd02b2d29) the reason's name and that `IncomingCommunicationJobHandler.cs` changed.
- **#4834** (`CommunicationAccountService.IncrementSendCountAsync`): `UpdateIfRowVersionMatchesAsync` with a few retries, as `SystemAlertService`; never a write without a row version.
- No other remote branch changed these files (checked 2026-12-29).

## Open
- Told provisioning-r1 what ACME needs (2026-12-27); it reports back when ACME has the new BFF.
- #4678 (D27), for a customer environment with a staging slot: no slot may keep running the previous BFF build on the same queue; it would enrich these posts. Before a rollback, let the CommunicationPostSend jobs run empty.
- #3902: closes once ACME has a BFF deploy (owner's go; customer environment; Direct message setup complete there first). Ask the owner at the end.
- The leftover folder `C:/wtm7` is for the owner to delete.
- Do not archive the project until the owner says so again (#3887 stays open).

## Live on dev
- BFF build 106 (bd39b306fe), conversation page, Console, the five controls of #4643, CommunicationTimeline 1.0.17 (#4687, #4734), CommunicationMessageActions 1.0.16 (#4767).
- The external test post 3ba88367-e302-f211-b017-00224829aef9 (approved 2026-12-28) stays in place.
- Two approved test messages passed and stay in place: d5c71f45-4701-f211-b017-002248359bb2, d9e04f0d-4a01-f211-b017-002248359bb2. No further sends are approved.
- Not checked live: a send from the timeline's reply box, sending files from the form reply boxes (#3930, #3931), the wording of #4318 and #4505, CommunicationActions 1.3.36 (no form hosts it).

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- PCF package locks: after `npm install`, restore the lock files.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
