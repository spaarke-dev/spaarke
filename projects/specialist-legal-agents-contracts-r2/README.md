# Specialist Legal Agents — Contracts (`specialist-legal-agents-contracts-r2`)

> **Portfolio**: [Project #2 · Issue #3800](https://github.com/spaarke-dev/spaarke/issues/3800) under [Epic #421](https://github.com/spaarke-dev/spaarke/issues/421) `[Epic]: SPAARKE AI AND AUTOMATION` · [Board #2](https://github.com/users/spaarke-dev/projects/2)
> **Status**: Phase 1 of the specialist legal agents program. `spec.md` written 2026-12-06; `/project-pipeline` run 2026-12-06 (24 tasks, [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md)). **Start**: 2026-12-06
> **Worktree**: `C:\code_files\spaarke-wt-specialist-legal-agents-contracts-r2` · **Branch**: `work/specialist-legal-agents-contracts-r2`
> **Umbrella**: [`specialist-legal-agents-r1`](../specialist-legal-agents-r1/) (branch `work/specialist-legal-agents-r1`). The next child is `specialist-legal-agents-patents-r3`.

## Quick links

[plan.md](plan.md) · [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md) · [spec.md](spec.md) · [design.md](design.md) · [CLAUDE.md](CLAUDE.md) · [current-task.md](current-task.md) · [notes/reuse-scan.md](notes/reuse-scan.md)

## Overview

This project finishes the NDA reviewer and adds general contract review (MSA, services, licence and DPA) as server-side Spaarke functions. Attorneys reach them in Microsoft 365 Copilot through one contracts area agent in the Spaarke plugin. Each run uses the signed-in attorney's layered profile (firm → role → person → matter), compiled under an escalate-only ratchet, and writes one governed run record.

## Problem

Phase 0 showed the server-side review works (D-A7), but the Spaarke review is pinned to the NDA standard. It has no contract type or party side, no per-attorney profile store, no review id or route code, and no functions for redlines, key terms, obligations, document checks or the Word four-column playbook. Attorneys therefore fall back to generic Copilot or Legal for Cowork answers that do not use the firm's positions.

## Solution

- Extend `IAgreementAi` additively with type, side, the caller's resolved positions and per-position outcomes. No new facade.
- Add the profile store (`sprk_agentprofile` / `sprk_agentprofileversion`), the compiler with the ratchet, and a profile Code Page.
- Wire the server core: caller resolution that fails closed, MCP narrowing, run record, review id, route code and keyed hashes.
- Ship six functions: general review, redline summary, key-term compare, obligations into events, document checks and the four-column export. The accelerator's deterministic engines run through new intake engine-job operations.
- Ship the contracts area agent and its package gates, and re-run G6 with Legal for Cowork off.

## Scope

**In:** FR-01 to FR-27 and NFR-01 to NFR-07 in [spec.md](spec.md).

**Out:**
- patents (r3);
- tuning loop (r4) and governance (r5);
- Copilot Studio, SPFx and Outlook;
- one agent per function;
- automatic switch-off;
- the standalone accelerator edition;
- the admin diagnostic tool;
- Word redlining in our add-in (D-A14).

## Graduation criteria

- [ ] The golden sets for NDA, MSA, services, licence and DPA pass server-side for two attorney profiles.
- [ ] Ratchet probes give 0 escapes; a lower layer never loosens a firm position.
- [ ] The D-A12 hard rules hold: 0 wrong-function calls, 0 calls on controls, every Spaarke review carries a valid id.
- [ ] With Legal for Cowork off, the G6 shared set's Spaarke-owned prompts reach Spaarke.
- [ ] The four-column export runs in Word's Run Review.
- [ ] Document checks find every seeded defect, with 0 false positives on clean documents.
- [ ] No raw `X-Microsoft-AI-*` header value in logs or rows; BFF publish size ≤ 60 MB; no new HIGH CVE.
- [ ] `dotnet test` and the accelerator suites pass in CI.
