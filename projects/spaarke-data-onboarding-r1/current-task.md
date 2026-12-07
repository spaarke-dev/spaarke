# Current task — spaarke-data-onboarding-r1

> Updated 2026-12-07. This file is state, not history.

## Active work
- `/design-to-spec` done through Step 4: `spec.md` (FR-01 to FR-32, NFR-01 to NFR-11) and `notes/reuse-scan.md` are written and committed.
- **Waiting on the owner at Step 5**: review the spec, then choose `Y` (run `/project-pipeline spaarke-data-onboarding-r1`), `edit` or `done`. Never run `/project-setup` or `/task-create` directly.

## Branch state
- Branch `work/spaarke-data-onboarding-r1`, worktree `C:\code_files\spaarke-wt-spaarke-data-onboarding-r1`. **Not pushed.**
- Commits: 571696c83a (design v0.1 + research), 538372d0fa (design v0.2), 6c78219f76 (remaining decisions), then the spec commit.

## Owner decisions
- D-ON-01 to D-ON-16 are in design.md §18. Only D-ON-04 (first source systems) is open, until Phase 4.
- 2026-12-07: the **old docket import is in onboarding R1**. Translating legacy docket action and task naming is a first-class workstream: spec FR-20 to FR-24 and NFR-11 (crosswalk, profiling, suggestions, a separate sign-off gate with 100% open-task coverage, preserved legacy labels, reuse across customers).
- Three reuse and scope questions went unanswered and follow the recommendations; they are recorded as spec Assumptions:
  - Bulk writer built on an extended `IGenericEntityService`, with rate cards moved later.
  - A new `sprk_importbatch`, with stage runs as `sprk_processingjob` rows.
  - Invariant extraction limited to the tables R1 writes.

## Known gaps to raise at review
- design.md `<hot-path-declaration>` does not name the crosswalk sign-off endpoint. It is within the bff-api line, but should be added at the next design revision. design.md was deliberately left unchanged by design-to-spec.

## Coordination
- Hand-over note: `C:\Users\RalphSchroeder\AppData\Roaming\Claude\side-session-notes\local_d24ab78c-7dc7-438c-94c1-d400b75359c8\data-onboarding-r1-handover-2026-12-07.md`.
- Pending, needs the owner's OK: a superseded notice in the `spaarke-data-cli` repo's `projects/phase-3-onboarding-distribution/spec.md`.
- The rules engine project needs to know: it consumes `ImportBatchLoaded` plus the crosswalk, and it no longer owns the old docket import.
