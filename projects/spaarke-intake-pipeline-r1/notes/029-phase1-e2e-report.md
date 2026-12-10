# Task 029 — Phase 1 dev end-to-end report


## A1 (E2E-6) Console submit — 2026-12-10

Dev BFF candidate 75 (#4008 header, #4038 id formats), then 76 (live 15:23:42Z, no intake code). Engine job on CI image 2026.12.10-68 (B1). Synthetic NDA nda-01 only.

| Try | Choice | Request / run | Result |
|---|---|---|---|
| 1 (13:54Z) | Let Spaarke classify | 55bb5d74 / 83ee6858 | 201; run triaged `triage.no_harness` in 7 s. **Defect 3**: an untyped request is never classified (fix branch fix/intake-untyped-request-classify, under review). |
| 2 (14:31Z) | NDA review | f3537161 / d7b372d3 | Routed `nda`; segment OK; agreement-edit-plan HTTP 429 on all 5 deliveries; **held `intake.retries_exhausted` 14:55Z** (clean hold, no duplicates). Cause: dev `gpt-5-reasoning` capacity 10 (10K TPM). Owner go: raised to 100 at 15:11:39Z. |
| 3 (15:32:15Z) | NDA review | b83863b2 / d230f4ff | **PASS: Awaiting approval at ~15:37:29Z (≈5 min).** Stages Receive→Persist complete; dispatches segment 1, redline 1, redline.repair 2; refused edits 0 after repair; outputs redline + external + clean documents, analysis + clause-table results; output document 0ca81691; stamped `Spaarke NDA – Mutual v1.3`; return roles external, clean; approval required. |

Warnings in the window: `[SECURE-CONTAINER] REFUSED` on the draft document (expected per uac-r2: service-request holder, request decision stands); `Failed to parse JPS schema; falling back to flat text rendering` (once per edit-plan call; pre-existing, not intake-owned — to check).
