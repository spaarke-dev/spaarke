# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-13 (task 162 closed). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none active |
| **Step** | — |
| **Status** | idle; waiting for the owner to pick the next task |
| **Next Action** | Ask the owner which item below to take next; run it through task-execute |

### Critical context
- Task 162 ✅: PR #4186 merged as 5479c230d3, its follow-up 162b (hide an unreadable filed-to record's name in the daily briefing and the relationship viewer) PR #4232 merged as a1ed10ca6e, both 2026-12-13 on the owner's go. Live on dev from build 82 (6f3618bc63); dev build 83 (d05d1c3e10, contracts-r2 work + master 432693bf2f, not on master) live since 2026-12-13 21:14Z, uac-r2 GATE PASS; our signed-in probe 23:25Z: /healthz 200, /api/office/search/matter-types 200.
- In this worktree, leave the two `.claude/agent-memory/researcher/*` files alone (another agent's notes).
- Worktrees `C:\wt162` and `C:\wt162b` can now be removed with `scripts/worktree/Remove-WorktreeSafe.ps1` (branches stay).

## Waiting on the owner (manual, when convenient)
- Live check in Word on dev: save an editable copy of a secure document (as a member of its secure record) and confirm it lands in the secure container and opens; as a View Only member, confirm the save is refused.
- Live check of the hide-name change: as a secure-record member who cannot read the other matter, the daily briefing shows no matter name, and the relationship viewer shows a plain "Matter" hub with no link.
- Live DEV `permanentDelete` check of task 162's fallback (owner go needed).

## Open items (owner's pick)
- #3880 (Message Attachment source type): needs the owner's go; rebases onto messaging-r4's CreateFiling PR.
- #3879 follow-up (DI-062): ReconciledEmailFiling through CreateFiling, a new task.
- Known limits filed from 162: #4202 (I-16 at create), #4205 (same-type two roots). 162b test gaps: no project/invoice hub test, no short-answer probe test.
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages EmailPage, CommunicationReconciliation, SpaarkeAi; dev backfill; ACME import of 1.3.8.0.
- #3136 waits for the owner's live Generate Profile check; #3907 Codex thread unresolved; flaky #3872 and `CallerChecksConcurrencyTests`.
- WritesEnabled (`EmailDocumentFilingAlignment__WritesEnabled`) stays OFF on dev without a separate owner go.
- Not started: tasks 156, 157, 144, 125, 126, 128, 135, 090 (wrap-up with `/test-diet`).

## Dev BFF procedure (per uac-r2 notice)
- BEFORE: check the range for Office/Communication/Dataverse changes and reply.
- LIVE + GATE: signed-in probe on the owner's go (token `az account get-access-token --resource api://1e40baad-e065-4aea-a8d4-4b7ab273458c`, base `https://spaarke-bff-dev.azurewebsites.net`).
