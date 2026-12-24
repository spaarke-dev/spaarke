# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 ~13:00 (owner: do not archive; complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Client lanes built by two agents; server lane 2 is the main session's, starts from the code-mapper report. Archive is on hold until all is done and the owner says so. |
| **Next action** | Write the server fixes of lane 2. When an agent reports, review its diff, run its tests, commit. |

## Lanes
1. Client, agents running in THIS worktree (uncommitted edits in `src/client` are theirs; do not relaunch while running):
   - #3931, #3930, #4422, #4522 (Opus). Decisions: `TimelineComposeBox` moves onto `useComposerAttachments`, no handler = no attach control; both PCFs wire the handlers (Message gated by the messageAttachments flag); To/Cc/Bcc hidden when posting into a thread; local upload uses `conflictBehavior: rename` and the document keeps the user's file name (needs #4421 so the sent copy shows that name).
   - #4503 (Sonnet): one shared config reader in `@spaarke/auth`, used by `publicFeatureFlags`.
2. Server, outside the send path (main session): #4421 (prefer `sprk_filename`/`sprk_documentname` over the drive-item name), #4505 (fixed detail + `graphErrorCode` + `correlationId` in `EmailChannelSender.MapGraphFailure`, change the email tool's tests with it), #4548 (test controls the budget/clock).
3. Server send path: #4318 (own code and text for a deterministic refusal), #4319 (access: design to uac-r2 before building), #4504. uac-r2 has its own PR coming in `SendMessageAsync`; asked 2026-12-24 for its branch and the merge order. Do not touch the owner step, the undo or the sender checks.
4. Then: version bumps + rebuilds of the changed PCFs and pages, one review (Opus) per change set, PRs, uac-r2 review at head for access paths, merge when green, deploy request to the release coordinator, dev check.
5. #3902 closes once ACME has a BFF deploy (needs the owner; a customer environment).
6. Review uac-r2's PR against the answers in the private notes folder (never copy its content into the repo).

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
