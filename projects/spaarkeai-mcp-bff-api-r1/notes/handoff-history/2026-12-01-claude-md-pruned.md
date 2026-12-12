# Project CLAUDE.md entries moved out at close (2026-12-01, task 090 step 6)

Moved verbatim, not deleted: each was a build-time gate or trap that is now done or fixed in code.

## From §1 Scope and status

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.
Tasks (2026-11-06, 28 POMLs): Phase 0 spike 001–003 · Phase A BFF rework 011–017 (run order 011 ✅ → 017 → 013 → 014 → 015; 016 alongside; 012 cancelled 2026-11-07, option C) · Phase B MCP host and tools 020–025, plus 010 (MCP caller-path verification, after 024 and before 025) · Phase C widget 030–032 · Phase D registration, deploy and live E2E 040–043 (041 deploy-gated; 043 conditional on T1) · Phase E docs 050–052 (050/051 main session only) · wrap-up 090. **Next action:** Wave 1 — 001 and 017 in parallel; 011 is done (`tasks/TASK-INDEX.md` "Parallel Execution Plan", re-planned 2026-11-07).

## From §3 Owner directives (deploy and merge gates, met)

- 2026-11-06 — **Ontology condition 1:** no dev BFF deploy from this branch until ontology's #2580/#2579 pair has deployed (it waits for ebilling task 112). Phase 0 live tests run from a separate spike branch cut from master (`spike/spaarkeai-mcp-phase0`, never merged), deployed only with the owner's per-SHA go in uac-r2's session. If this branch must deploy sooner, back the merge out first. — `notes/decisions.md` "Merge of #2580 / #2579"
- 2026-11-06 — **Ontology condition 3:** their pair merges to master first; our master PR merges after. If their branches get new commits, re-merge — merge, never rebase.
- 2026-11-06 — #2580/#2579 are merged into this branch; plan and build against that code (`notes/pre-pipeline-context.md`).

## From §6 Gotchas (fixed by tasks 015, 018, 022, 030, 031, 050/051)

- 2026-11-06 — The worklist list projection does not select `sprk_privilegeflagged` (only `DecisionCommitService.cs:313` reads it). Fix: 015 adds it to the list projection only. **Superseded 2026-11-08:** nothing writes that column (DI-64); task 018 derives the flag from communications and the Lanes query no longer selects it.
- 2026-11-06 — `WorklistItemSummary` does not exist; the row type is `WorklistItemRow` (with #2580's `InvoiceReview` member). B-5 creates the summary and must keep `invoiceReview`.
- 2026-11-06 — `WorklistLanePanel` is not exported from the Worklist barrel. Fix: deep import plus the exported `buildLaneView` (`worklistView.ts`); fallback a single-lane prop on `WorklistWidget`.
- 2026-11-06 — #2580's tests assert exactly one batched `BillingEventRead` per worklist response; B-1/B-5 must keep that count.
- 2026-11-06 — No bundle-size check exists in CI yet. Fix: task 030 adds it; the widget build must run before `publish-bff-artifact.yml` embeds it.
- 2026-11-06 — Agent-tool sub-agents cannot write `.claude/` (root CLAUDE.md §3). Fix: tasks 050 and 051 run in the main session.
