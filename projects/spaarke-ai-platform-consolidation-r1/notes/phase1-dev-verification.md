# Phase 1 dev verification (task 016)

## Merged SHA and deploy list
- Phase 1 (tasks 010-013, #3650 #3651 #3655 #3658) merged to master in PR #3944 as 7ec565ee5d (owner's go 2026-12-09).
- Deploy list: BFF; sprk_spaarkeai (picker via chat, FR-01); sprk_semanticsearch (Send to Index, FR-02).

## Deploys (uac-r2)
| Target | Candidate / SHA | Live | Owner go | Size / delta / SHA-256 |
|---|---|---|---|---|
| BFF | candidate 71, 5665e73d58 (includes 7ec565ee5d) | 2026-12-09 22:37:28Z; gate passed (no 5xx) | given in uac-r2's session | 44.04 MB (+0.01 MB vs candidate 70); SHA-256: all 4 critical files match; /healthz 200; rollback b929f9c416 |
| sprk_spaarkeai | auto-published by deploy-spaarke-ai.yml from master 7547a2a13d (contains 7ec565ee5d) | web resource modified 2026-12-09 22:32:22Z | auto-publish on master | n/a |
| sprk_semanticsearch | master 27936c9f03 (same Semantic Search and shared-hook code as 7ec565ee5d), deployed by consolidation-r1 with the code-page-deploy procedure: shared libs rebuilt, cache cleared, webpack + inline; bundle checked (rag/send-to-index present, no /analyze) | 2026-12-09 22:55:41Z (was 2026-12-08 17:54:58Z); scoped PublishXml of this one web resource | owner "Yes, deploy it" in consolidation-r1, 2026-12-09, for 27936c9f03 | 1,306,566 bytes; SHA-256 of the Dataverse content equals the local build (3DCA3D249A708D9E...) |

## Smoke checks (owner, signed in)
| Check | Result | When |
|---|---|---|
| FR-01 picker posts to /api/ai/chat/sessions/{id}/messages (or "no emitter; covered by tests") | | |
| FR-02 Send to Index: one POST /api/ai/rag/send-to-index, no /analyze; no-file document shows a message | | |
| FR-03 admin record sync for one type; record search returns the row with privilege_group_ids | | |
| FR-04 cancel as starter ends Cancelled; another user gets 404 | | |
