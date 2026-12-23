# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-23 (task 090, steps 1–2 done except the owner's decision on D16/D17; 17/18 tasks done)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress (owner: "Start 090"). FULL, opus/high, prescriptive steps. |
| **Current step** | Steps 1–2 applied. Waiting on the owner: fix D16 (#4501) and D17 (#4502) in r4, or hand them over. The POML escalation applies: the project is not marked Complete while a graduation criterion is in doubt. |
| **Branch** | `work/messaging-communication-app-r4`; nothing pushed since 3a8ae3f6a4. Review fixes in dcfb6872ae; test-diet and notes in the commit after it. |
| **Next action** | On the owner's answer: fix D16/D17 (D16 needs uac-r2 review and a dev check), or go on to step 3. |

## Done
- Step 1: both reviews triaged; see `notes/task-090-notes.md`. Issues D16–D20 (#4501–#4505).
- Step 2: `notes/test-diet-report.md`; 1 file deleted, 3 moved to `tests/integration/data-mutation/Communication/`.
- spec.md attachment caps corrected (150 files / 35 MB).

## Left
- Full BFF suite on the final code. Messaging + ArchTests on the test-diet state: logs in scratchpad `t090/{bff2,arch2}.log`.
- Step 3: `notes/{debug,drafts,spikes}` are empty; archive `notes/handoffs/` to `.archive/handoffs/`.
- Step 4: README + plan.md Complete with every graduation criterion checked against evidence (task-030-uat.md, task-031-notes.md). Step 5: `notes/lessons-learned.md`.
- Steps 6–7: `pwsh scripts/check-task-status-drift.ps1`, TASK-INDEX `✅ [done]`, POML status + rework line. Step 8: archive #3887 (ask first; board fields need `gh auth refresh -s project` by the owner).
- Issues: #3885 close (ACS removed); #3902 closes once ACME has a BFF deploy.

## Open with the owner
- D16 #4501 and D17 #4502: fix here or hand over.
- Older open defects: #4421, #4422, #3930, #3931, #4318, #4319, #4236; new: #4503, #4504, #4505.
- A PR for this branch (needs the owner's request). Then: client fixes need a Console deploy, a code page deploy and a PCF build + import; server fixes a BFF deploy by uac-r2.

## Rules
- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: run heavy suites in the background, at most two at a time.
