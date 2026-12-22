# Deploy to DEV — mcp-r3 (tasks 019, 039, 049)

## Owner go

- 2026-12-14 — the owner, asked "Should I ask the access-control team to deploy build 412bcb7c7b to DEV for these three deploys, or hold off for now?", answered: "You can proceed when ready".
- SHA: `412bcb7c7b` on `work/spaarkeai-mcp-bff-api-r3` (all build tasks 001–044 done; not yet merged to master).
- Route: uac-r2's session runs the deploy with the bff-deploy skill (scripts/Deploy-BffApi.ps1); dev only; no App Service setting change. DEV was held on candidate 79 since 2026-12-12.
- Open before 019: Redis capacity for the draft store (4 h TTL, up to ~42 MB of staged files per draft).

## Request sent to uac-r2

2026-12-14: sent, delivery unconfirmed. 2026-12-22: checked; it never reached uac-r2 (absent from its transcript and notes). Nothing was deployed.

## Superseded 2026-12-22

DEV is on build 95 (e78fd50b83) and master is 802 commits ahead of 412bcb7c7b, so deploying that SHA would regress DEV. The go above covers only that SHA. After the branch is merged with master and the gates pass, a new go is needed for the new SHA.
