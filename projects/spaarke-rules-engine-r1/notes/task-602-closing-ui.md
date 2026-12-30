# Task 602: closing UI (quick, bulk, confirm), task notes

Worktree `spaarke-wt-rre-t602`, branch `work/spaarke-rules-engine-r1-t602` (from master 396ea25d18). FULL rigor. Not pushed.

## What was built

`src/client/shared/Spaarke.UI.Components/src/components/DocketClosing/`:
- `docketClosingService.ts`: the injected client for the three task 409 routes (`createDocketClosingService({ fetch, baseUrl })`), the plain sentence for every documented `errorCode` and filter `reasonCode`, `outcomeLabel` (`Missed` is shown as "Date passed"), `closeNotes`. Never throws; returns `{ ok: true, value }` or `{ ok: false, status, errorCode, message }`.
- `DocketOutcomePicker.tsx`: Fluent Dropdown over exactly the outcomes handed in.
- `QuickCloseButton.tsx`, `BulkQuickClose.tsx` (picker lists the intersection of the selected Tasks' outcomes; per-item Badge and reason), `ConfirmClose.tsx` (shows the created Task, Open action through `onOpenTask`).
- Exported from `src/components/index.ts` (one additive block). Main barrel only, not pcf-safe (portal Dropdown).

## Deviations and decisions

1. **Nothing to wrap.** `Grep TaskAction|CloseTask|completeTask` in Spaarke.UI.Components finds no Task action components, so the POML's "wrap where possible" has nothing to wrap. The components are new, built to the Fluent v9 and `Worklist` injected-fetch conventions.
2. **Barrel.** The POML says `src/index.ts`, but that file is `export * from './components'`; the real barrel is `src/components/index.ts`. The export block went there (additive, one block). 601 will touch the same file; whichever lands second rebases.
3. **The valid outcomes are an input, not a read.** No BFF route exposes a Task type's catalog outcomes (checked: timeline entries, provenance, closure responses and the review queue carry none; the catalog is only inside the release bundle). The components therefore take `outcomes` as a prop and never hold a list. With none supplied they say so and offer nothing. **Open question for the owner / 601:** the BFF needs to expose them (for example `allowedOutcomes` on a timeline entry and on a review-queue item, or a catalog read), otherwise the host has no server source to pass. Until then the server still refuses an outcome outside the catalog (400 `rules.close.outcome_not_in_catalog`, worded in the UI).
4. **Confirm-mode members stay quick-closable** (owner 2026-12-12): no client gate; `rules.closure.needs_confirm` and `decision_member` are worded as plain messages.
5. **`completion_not_enqueued` (503) is a failure in the UI** though the close was written; its sentence says so and tells the person to close again with the same outcome (the server retries the completion).
6. **No envelope.** The components are inline content (ADR-050: the host's frame is the modal). Host placement is open (601 timeline row menu, review-queue row, a bulk bar).
7. `current-task.md` was not touched: it holds the rules branch's session state, and rewriting it in this task branch would conflict on merge.
8. Surface build: no surface imports these components yet (601 and the review queue are not built), so the consumer build run was `src/solutions/RecordDecisions` (main-barrel consumer) as a representative.
9. Screenshots: not taken. A jest-rendered static HTML (light and dark, with the three components in their result states) was produced, but the Browser pane cannot drive a local file. Visual check on light, dark, 1280x720 and 1440x900 remains for the 601 host.

## Review (Step 9.5)

Code review run in-session. F2 found and fixed: an instance reused for another Task (or item, or selection) kept the old closed/failed state and left Close locked; each component now resets on `taskId` / `itemId` / the selection's ids (three tests, each seeded to fire). No other F-class finding. K-limits: an in-flight call that resolves after the Task changed can set state for the old Task (K2); the Dropdown options render in a portal and rely on the host's FluentProvider (K1, the library-wide pattern).
ADR check (in-session grep and read): ADR-012 (shared lib, injected fetch), ADR-021 (no raw colors, tokens only), ADR-022 (no React 18-only API; no `useId`/`createRoot`), ADR-028 (no token, no raw Authorization header), ADR-015 (log: ids, status, codes). No violation.

rework: none task 602
