# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-23 (task 090; owner: "Yes, fix both before closing the project")
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress. FULL, opus/high, prescriptive steps. |
| **Current step** | Pull request open; uac-r2 agreed at fd232c9c19 and compares the master merge. Steps 7 and 8 follow the merge. |
| **Branch** | `work/messaging-communication-app-r4`, pushed for uac-r2's review. |
| **Next action** | Merge when CI is green, the Router verdict is pass and uac-r2 agrees at the head (owner's standing rule 2026-12-23), pinned to that head. Then a deploy request to the release coordinator. |

## State
- #4501 and #4502 fixed; checks and sizes in `notes/task-090-notes.md`. D21 (#4522) filed.
- uac-r2 must agree at the exact head before a merge; a push after that needs a new look. No auto-merge before it.
- Not checked on dev: build 97 does not contain these fixes (build 98 at the earliest).

## Left
- After the merge: BFF deploy by the release coordinator (`docs/procedures/release-coordination.md`); Console and code page deploys; Conversation Panel PCF (1.18.18) and CommunicationMessageActions (1.0.14: bump, pack) imported by the owner; dev check of #4501 and #4502, then close them.
- Step 8, ask first: archive #3887 (board fields need `gh auth refresh -s project` by the owner); POML status, rework line, TASK-INDEX `[done]`.
- #3885 closes with the archive (ACS removed); #3902 once ACME has a BFF deploy.

## Open with the owner
- Older open defects: #4421, #4422, #3930, #3931, #4318, #4319, #4236; able to wait: #4503, #4504, #4505, #4522.

## Rules
- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
