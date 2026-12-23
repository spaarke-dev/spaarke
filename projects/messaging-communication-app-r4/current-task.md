# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-23 (PR #4549 merged as 095fe54491, PR #4556 as b6e96807ac)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress. FULL, opus/high, prescriptive steps. |
| **Current step** | Steps 1 to 6 done and merged. Waiting for the dev deploy, then the dev check, then steps 7 and 8. |
| **Next action** | On the release coordinator's message that CommunicationMessageActions 1.0.14 and CommunicationConversationPanel 1.18.18 are on dev: check #4502 and close it. #4501 after the BFF deploy. Owner's go 2026-12-23: send one test message on dev for #4502 once the controls are live (test recipients only); any other send needs a new go. |

## Left
- Release coordinator (`docs/procedures/release-coordination.md`): Console and conversation page live on dev 2026-12-23 from 095fe54491; the two controls requested with b6e96807ac; BFF on hold until PR #4397 is on master.
- Step 8, ask the owner first: archive #3887 (board fields need `gh auth refresh -s project` by the owner); POML status, rework line, TASK-INDEX `[done]`.
- #3885 closes with the archive (ACS removed); #3902 once ACME has a BFF deploy.
- Checks and known limits: `notes/task-090-notes.md`.

## Open with the owner
- Older open defects: #4421, #4422, #3930, #3931, #4318, #4319, #4236; able to wait: #4503, #4504, #4505, #4522.

## Rules
- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
