# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-10
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | None active. 022 ⛔ blocked (owner, 2026-12-10). Next candidates: 023 (obligations), 025 (Word playbook export), 030 (profile endpoints) |
| **Step** | Branch `work/specialist-legal-agents-contracts-r2` at the master merge 1c671b4d13 (master ede929d09a, consolidation's #4019 guards). BFF build: 0 warnings. ArchTests 3395/3396; the one failure is `NoThirdDurableHostGuardTests` on email post-send code, failing on clean master too; consolidation's #4050 fixes it |
| **Status** | 001, 002, 003, 010–014, 020, 021 ✅; 022 ⛔ (part A built: 865236b573); 023–025, 030–033 🔲; 040 🔄 |
| **Next Action** | (1) PR #4042 (quote-check fixture only, cut from master): waiting on the owner's merge decision; its only red check is the master-wide dependency audit (quality alert #3950). When merged, send acclerator-r1 the master SHA; they then open `fix/accelerator-check-quote-parity`. (2) After #4050 merges, re-run ArchTests. (3) Pick the next task with the owner (023, 025 or 030). |

### Task 022: blocked, owner decision 2026-12-10
- Owner, relayed by consolidation-r1: "If we are eventually consolidating to one shared runner and still agree that having one runner is the right technical approach then let's wait because we don't need this feature urgently."
- So: NO third kind "key-terms" on `ContractReviewJobHandler`; its 2026-12-09 exception stays at two kinds (review-segment plan, markup redline summary).
- 022 runs later as a workflow on the shared runner core (consolidation task 063), keeping the design: a run row through `PlaybookRunRecordStore`, the OBO text read at start, facade extraction, the quote check. 063 waits on intake-r1's Phase 1 closing (their task 029) and consolidation's tasks 061 and 062. Consolidation will tell us when 063 is done.
- Already built and committed (865236b573): `IAgreementAi.ExtractKeyTermsAsync`, `AgreementKeyTermsContracts.cs`, `AgreementAi.KeyTerms.cs`, the `agreement-key-terms` Action and schemas, `AgreementQuoteCheck` plus the `tests/fixtures/check-quote-parity` fixture. Intake reviewed the diff; the facade is NOT approved for PR or merge until the owner answers intake's method-shape question.
- Still to build when unblocked: the 063 workflow (batching with `AgreementKeyTermsLimits.MaxColumnsPerRunFor(text)`), the MCP tool `CompareKeyTermsTool`, where the practice columns come from (key-terms.yaml), and the FR-19 wording in spec.md.

### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done; nothing under `Services/Intake/**` before intake's Phase 1 closes.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Full-suite noise.** Failures in unrelated web-host classes during full unit runs pass in isolation (machine load).
- **#1576 guard.** Keep `"isdisabled"` a string literal in `PlaybookRunRecordStore.ReviewRunQuery`.
- **Task 025 known limit.** The BFF producer must validate the playbook and catalogue shape and normalise line breaks before staging; a renderer exception exits 1 (contract_error, a DLQ page).

---

## Waiting on

| From | What | Since |
|---|---|---|
| Owner | #4042 merge decision (audit red is master-wide, #3950) | 2026-12-10 |
| Owner via intake-r1 (`local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1`) | Approval of the `ExtractKeyTermsAsync` method shape (intake checked 865236b573: additive, matches) | 2026-12-10 |
| consolidation-r1 (`local_eb6b8a72-956c-4807-9ba2-543f707c39e9`) | #4050 (false NEW RUNNER fix); notice when task 063 is done | 2026-12-10 |
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | Opens their check_quote parity PR once #4042's master SHA is sent | 2026-12-10 |
| Owner | Task 040 remainder: position-plan consumer row after 041's deploy; Action rows for 021 and 023 (a new go) | 2026-12-08 |

## Open owner questions

- Merge #4042 now, or wait for the #3950 fix?
- `ExtractKeyTermsAsync` method shape (asked in intake's session).

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Decisions**: `notes/decisions.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
