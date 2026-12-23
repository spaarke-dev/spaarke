# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-23 (PR #4549 merged as 095fe54491)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress. FULL, opus/high, prescriptive steps. |
| **Current step** | Steps 1 to 6 done and merged. Waiting for the dev deploy, then the dev check, then steps 7 and 8. |
| **Next action** | On the release coordinator's message: check #4501 and #4502 on dev and close them. If it asks for it, open a PR that bumps CommunicationMessageActions to 1.0.14 and CommunicationConversationPanel to 1.18.18 (`pcf-deploy` version table). |

## Left
- Deploy request sent 2026-12-23 to the release coordinator (`docs/procedures/release-coordination.md`): BFF (on hold until PR #4397 is on master), the two controls, the Console, the conversation page. No order needed.
- Step 8, ask the owner first: archive #3887 (board fields need `gh auth refresh -s project` by the owner); POML status, rework line, TASK-INDEX `[done]`.
- #3885 closes with the archive (ACS removed); #3902 once ACME has a BFF deploy.
- Checks and known limits: `notes/task-090-notes.md`.

## Open with the owner
- Older open defects: #4421, #4422, #3930, #3931, #4318, #4319, #4236; able to wait: #4503, #4504, #4505, #4522.

## Rules
- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
