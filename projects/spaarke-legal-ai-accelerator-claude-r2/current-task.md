# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-22
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 001 — Phase 0 spike: test zip and live tests L1-L3 |
| **Step** | Step 6 of 9: waiting for the owner to run L1 |
| **Status** | in-progress (waiting on the owner) |
| **Next Action** | When the owner reports L1, fill in `notes/live-tests/L1.md` (results, verdict, `{{script_dir}}` decision). If the engines don't run, STOP and escalate (escalation trigger 1). Otherwise give the L2 steps, then the L3 steps |

### Files Modified This Session
- `notes/live-tests/L1.md`, `L2.md`, `L3.md`: plans and owner steps written; results pending (c3dfd44f62).
- `tasks/TASK-INDEX.md` and the 001 POML: status in progress.

### Critical Context
- Test zip: `C:\tmp\spaarke-legal-spike\upload\spaarke-legal-test-v0.0.2-test.zip`.
  - Plugin `spaarke-legal-test`; 65 files; sha256 prefix `8ce4f21da63485b0`. v0.0.1 was rejected at upload (`<counterparty>` in the spaarke-nda-review description); v0.0.2 patches the test copy only. The shared fix goes in the task 010 notice, and task 022 gains a description-tag gate.
  - The sample NDA is copied beside it.
  - The zip is rebuilt by `C:\tmp\spaarke-legal-spike\make_test_zip.py` from `build-out/package/individual-base/Documents/Cowork/Skills`.
- The skills call `python scripts/…` relative to the working directory. That is the `{{script_dir}}` question.
- The branch was 798 commits behind master on 2026-12-22. Merge master before the build tasks (020 onward); L1 does not need it.
- Registration is complete: #4225 is on Board #2 with all fields set, under Epic #421, with its label.

---

## Active Task (Full Details)

| Field | Value |
|-------|-------|
| **Task ID** | 001 |
| **Task File** | tasks/001-phase0-spike-live-tests.poml |
| **Rigor Level** | STANDARD (testing / integration-test tags; Step 9.5 binding) |
| **Status** | in-progress |

### Completed Steps
- [x] Step 1: Built the accelerator package (`C:\tmp\spaarke-legal-spike\build-out`).
- [x] Step 2: Assembled the test zip; the zip-rule asserts pass.
- [x] Steps 3–5: Wrote the owner steps for L1, L2 and L3.
- [ ] Step 6: Owner runs each test; record the results.
- [ ] Step 7: Verdicts (`{{script_dir}}`, seed locations).
- [ ] Steps 8–9: Status and deviations.

---

## Blockers

Waiting on the owner's live runs (by design: the owner does uploads and sign-ins).

## Quick Reference

- **Test venv**: `C:\tmp\spaarke-legal-spike\venv` (pinned CI deps)
- **Applicable ADR**: ADR-038
