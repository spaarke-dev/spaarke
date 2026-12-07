# Current task — spaarke-data-onboarding-r1

> Updated 2026-12-07. This file is state, not history.

## Active work
- **Running `/design-to-spec projects/spaarke-data-onboarding-r1`** (owner asked 2026-12-07).
- Step: Step 3 (ADR constraints and reuse scan). A `code-mapper` reuse-scan agent (sonnet) is running in the background over 13 capabilities. Its JSON result goes into `notes/reuse-scan.md` when the spec is written.
- Plan Mode: not confirmed. The owner asked directly for the spec to be run. Steps 1–3 stay read-only, and spec.md is written only after the Step 2.5 interview answers.

## Branch state
- Branch `work/spaarke-data-onboarding-r1`, worktree `C:\code_files\spaarke-wt-spaarke-data-onboarding-r1`. **Not pushed.**
- Commits:
  - 571696c83a: design v0.1, research note, demo-data pointer and researcher memory.
  - 538372d0fa: design v0.2 with owner decisions.
- **Uncommitted:** `design.md` edits, in which D-ON-12, D-ON-13 and D-ON-15 are decided per the recommendations, D-ON-16 is added (the Model 1 SQL repository is billed to the customer and governed through an Entra group), and the change-log line is updated. Also this file.

## Owner decisions (all in design.md §18)
- D-ON-01 to D-ON-16 are decided, except **D-ON-04** (first source systems), which stays open until Phase 4.
- Key decisions:
  - Easy extension is a requirement (§6.6 registries).
  - Both staging stores: Blob, and a per-customer SQL repository the customer can keep using.
  - Keys plus mapping lineage (§7.5).
  - Files and their content go to r2; R1 takes document records, links and references only.
  - Targets confirmed, conditional on Dataverse expectation research and then measurement.
  - Host, identity and the WP-7 amendment approved.

## Next action
1. When the reuse scan returns, judge each capability: 0 candidates means "none found", 1 means extend that target, 2 or more means an owner question.
2. Run the Step 2.5 gap interview. Candidate gaps:
   - the canonical import format's scope;
   - operator CLI vs scripts;
   - whether the old docket import is in R1;
   - user-edit conflict policy defaults;
   - the "content not migrated" state column;
   - the `sprk_importbatch` table owner;
   - the identity for the rules engine docket build (to align);
   - the extent of invariant extraction in R1.
3. Write `spec.md` from `.claude/skills/design-to-spec/references/spec-template.md`, keeping its headings verbatim, plus `notes/reuse-scan.md`. Commit. Portfolio sync is skipped: there is no README Portfolio pointer.

## Coordination
- Hand-over note: `C:\Users\RalphSchroeder\AppData\Roaming\Claude\side-session-notes\local_d24ab78c-7dc7-438c-94c1-d400b75359c8\data-onboarding-r1-handover-2026-12-07.md`.
- Pending, needs the owner's OK: a superseded notice in the `spaarke-data-cli` repo's `projects/phase-3-onboarding-distribution/spec.md`.
