# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-07 (checkpoint at 85% context)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 001 - Phase 0 Dataverse spike (FR-01); Phase 0 wrap |
| **Step** | Spike done: report committed `b1959345ca` (pushed). All dev spike artefacts deleted and verified. |
| **Status** | blocked on two owner decisions (below) |
| **Next Action** | Get the owner's answers to (1) FR-01(c) and (2) which of Helios review R-01 to R-04 to adopt. Then: record both in `notes/decisions.md`; set 001 done in its POML + TASK-INDEX; fold the adopted R-items into design/spec/tasks 010–014 and 036/037 (+ fact contract); tell rules-engine-r1 (`local_d24ab78c-7dc7-438c-94c1-d400b75359c8`) which R-01 to R-04 were adopted; then start wave 2 (010, 011, 020) through task-execute agents. |

### Open owner questions
1. **FR-01(c)**, the family stamp in one hop. It was shown only for the data shape, because the real resolver needs task 030 and `sprk_event` needs task 015's column. Options (`notes/phase0-spike.md` Escalation): **1 accept as covered by 015 + 030 (recommended)**, 2 second spike, 3 right as access anchor.
2. **Helios records review** (rules engine worktree: `C:\code_files\spaarke-wt-spaarke-rules-engine-r1\projects\spaarke-rules-engine-r1\notes\review-helios-records-for-ip-module-2026-12.md`, R-01…R-27). The schema-affecting ones need a decision before schema tasks run:
   - **R-01**: the identity key (office + normalised application number + type) is not unique for a UP vs its EP parent, per-class Madrid designations at single-class offices, and repeat designations under one IR. It needs a discriminator (FR-10, task 012).
   - **R-02**: the wizard idempotency key should be the wizard run, not (parent, purpose, office), plus a duplicate check (FR-19, tasks 036/037).
   - **R-03**: add route-completed closed reasons (National Phase Filed, PCT Filed, Non-Provisional Filed, Validations Filed, Not Filed, Stop Prosecution, No Request for Exam) and a "National phase" stage (task 010 / 017 seed).
   - **R-04**: Planned rights need approver, approval date, batch, target date and a "not filed" outcome (task 012).
   - Later (content and party model): R-05 to R-11 (missing filing types, designated states, renewal instructions and outcomes, responsible firm, recordal facts, same-family parent rule, derived family lifecycle).
   - Fact contract asks: OQ-3/4/5/8/9, milestone Actions (legacy R5), missing facts (legacy R17), and "not applicable" vs "unknown" nulls (legacy R10).
3. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9. Still unanswered.

### Critical Context
- Wave 1: 002 ✅, 003 ✅, 001 spike run (a, b, d, e pass; (c) awaits decision 1).
- Wave 2 (010, 011, 020) depends on 001. Schema tasks 010–014 should take in the adopted R-01 to R-04 first.
- Onboarding landing columns + source key are already in tasks 012/013/014/050/060 (`1e4dcf973b`).
- Bash tool was very slow late in the session; PowerShell worked.

---

## Uncommitted files

None (`git status` clean after `b1959345ca`).

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.1 · **Fact contract**: `notes/ip-fact-contract-v1.md`

---

*This file is the primary source of truth for active work state. Keep it updated.*
