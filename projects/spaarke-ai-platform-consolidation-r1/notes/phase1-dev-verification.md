# Phase 1 dev verification (task 016)

## Merged SHA and deploy list
- Phase 1 (tasks 010-013, #3650 #3651 #3655 #3658) merged to master in PR #3944 as 7ec565ee5d (owner's go 2026-12-09).
- Deploy list: BFF; sprk_spaarkeai (picker via chat, FR-01); sprk_semanticsearch (Send to Index, FR-02).

## Deploys (uac-r2)
| Target | Candidate / SHA | Live | Owner go | Size / delta / SHA-256 |
|---|---|---|---|---|
| BFF | candidate 71, 5665e73d58 (includes 7ec565ee5d) | 2026-12-09 22:37:28Z; gate passed (no 5xx) | given in uac-r2's session | asked of uac-r2 |
| sprk_spaarkeai | asked of uac-r2 | | | |
| sprk_semanticsearch | asked of uac-r2 | | | |

## Smoke checks (owner, signed in)
| Check | Result | When |
|---|---|---|
| FR-01 picker posts to /api/ai/chat/sessions/{id}/messages (or "no emitter; covered by tests") | | |
| FR-02 Send to Index: one POST /api/ai/rag/send-to-index, no /analyze; no-file document shows a message | | |
| FR-03 admin record sync for one type; record search returns the row with privilege_group_ids | | |
| FR-04 cancel as starter ends Cancelled; another user gets 404 | | |