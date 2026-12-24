# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 (#4501 and #4502 checked on dev and closed)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress. FULL, opus/high, prescriptive steps. |
| **Current step** | Steps 1 to 6 done, merged and checked on dev. Steps 7 and 8 left. |
| **Next action** | Owner decides where the access observation from the 2026-12-24 check goes (private note, outside the repo). Then ask for the archive go (step 8). All approved test messages are used; any other send needs a new go. |

## Left
- Release coordinator (`docs/procedures/release-coordination.md`): everything of ours is live on dev; no hold in place.
- Step 8, ask the owner first: archive #3887 (board fields need `gh auth refresh -s project` by the owner); POML status, rework line, TASK-INDEX `[done]`.
- #3885 closes with the archive (ACS removed); #3902 once ACME has a BFF deploy.
- Checks and known limits: `notes/task-090-notes.md`.

## Open with the owner
- Older open defects: #4421, #4422, #3930, #3931, #4318, #4319, #4236; able to wait: #4503, #4504, #4505, #4522.

## Rules
- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
