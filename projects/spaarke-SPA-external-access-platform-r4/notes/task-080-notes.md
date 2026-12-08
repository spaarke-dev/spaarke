# Task 080 notes: standards proposals (FR-34)

**Rigor:** MINIMAL (documentation only; no code, no tests). Model: Opus 5.5, main session (the task touches `.claude/`).
**Done:** 2026-11-30.

## Result
- The three proposals and the owner's decisions are in `task-080-standards-proposals.md`. The owner chose "Approve all three" on 2026-11-30.
- The main session applied them:
  - `docs/standards/MODAL-DESIGN-SYSTEM.md` §5 "Dismiss semantics": the "Child dialogs" paragraph (b).
  - `docs/standards/MODAL-DESIGN-SYSTEM.md` §9 "Do / Don't": the icon map row (a).
  - `.claude/patterns/ui/record-modal-selection.md` "Key Rules": the no-Xrm bullet (c), with "Last Reviewed" updated.
- No ADR rule changed, so the escalation trigger did not fire. All three are Path C cases from spec §ADR Tensions.
- No `.claude/CHANGELOG.md` row: no size number, header/footer contract or preset changed (the rule in the MODAL-DESIGN-SYSTEM footer).

## Deviations
- **POML step 3 says "Esc closes child first".** The owner's 2026-11-11 FR-03 amendment narrows that: only a `light` child (Version history) closes on Esc. A `FormModal` or `ConfirmModal` child ignores Esc, so neither dialog closes. The paragraph follows the amendment and the shipped tests.
- **Icon map count.** FR-05 lists 12 icons; the constant now has 20 (R4 015 and 032, ebilling DEF-074). The row points at the constant rather than copying a list, so it cannot go stale.
- **(b) one sentence beyond the draft:** the applied paragraph also names its reference (`useChildDialog` in `createAction.tsx`, guarded by `RecordTemplateChildDialogs.test.tsx`). This is recorded in the decision table.
- **The target for (a) is MODAL-DESIGN-SYSTEM §9, not a new `.claude/patterns/ui/` file.** A separate file for a single rule would be a second place to look.
