# MDA Dark Mode Theme R3 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

R3 makes the Light/Dark choice consistent, findable and portable.
- **In scope:**
  - shared-library visual fixes (step headers #3358, `color-scheme`, thin scrollbars, tokens);
  - a simpler theme module (no Auto, stored choice only, Dataverse sync via `useTheme`, one URL-flag routine);
  - moving the bypassing surfaces onto the module;
  - the switch on every entity view, main form and full-page code page;
  - record-launched wizards in `SprkModal` (phase 6, only if spike A passes);
  - guards and one rule document.
- **Out of scope:**
  - the MDA shell and the `navigateTo` frame;
  - brand themes, high contrast, the SPE preview, Office add-ins;
  - ebilling-r1's #3359 and the Invoice Review wizard, and smart-todo-r3's ribbon cleanup;
  - the switch inside wizards, modals or embedded parts;
  - test or production deploys.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`. Evidence: `notes/theme-review-findings-2026-11-29.md`.

## 2. Binding rules for this project

- MUST resolve the theme only through `@spaarke/ui-components` `themeStorage`. The key is `spaarke-theme`; `spaarke_theme` must never appear (FR-10, FR-14).
- MUST NOT read OS `prefers-color-scheme` anywhere outside `src/client/office-addins/**` (FR-15).
- The preference type is `'light' | 'dark'`. A stored `auto`, missing or unknown value is light. No UI says "Auto" (FR-09).
- MUST NOT use the navbar colour or the URL flag as a resolution input. The URL flag is only the MDA shell switch, applied only when the top window is a model-driven app (FR-10, FR-12).
- Theme sync lives in `useTheme({ webApi, userId })`. Newer wins by `modifiedon` against the local change stamp. No echo write. The persist finishes, or times out at 2 s, before any shell reload (FR-11, NFR-02).
- `sprk_ThemeMenu.js` keeps a hand-synced copy of the URL-flag routine, held to `applyMdaTheme` by a parity test (FR-12).
- The Theme switch goes on HomepageGrid and main Form command bars and on full-page code pages only. It never goes on subgrids, wizards, modals, side panes or embedded pages (D3, FR-18, FR-19).
- Step headers use `WizardStepHeader`. No step file declares its own `stepSubtitle` style (FR-05).
- Scrollers use `thinScrollbarStyle` / `thinScrollbarDescendantStyle`; no hand-rolled `::-webkit-scrollbar` (FR-07, ADR-051).
- Changed UI uses Fluent tokens only: no hex, rgb or named colours (FR-08, NFR-06).
- PCFs: platform React 16/17, no bundled React, under 5 MB, and shared-library imports through `dist/` or `pcf-safe` only (NFR-04, ADR-022).
- MUST NOT inject CSS into, or manipulate, platform dialog chrome (ADR-050).
- Every code page and PCF that bundles a changed shared component is rebuilt. The list comes from the import graph at the time of the change (NFR-07).
- Phase 6 (FR-20, FR-21, ADR-006 revision 2.4) starts only after spike A's note (FR-03) records a pass.
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue, never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5):
- ADR-006, Path B: a form-level host mounts `InAppWizardHost`; ribbon scripts hand launches to it and fall back to `navigateTo`. Spec ADR Tensions row 1.
- ADR-006, Path B: a named allowance for `sprk_ThemeMenu.js` to save the preference, reload the shell and swap the header logo (`src` only, FR-26). Spec ADR Tensions row 2. No other header or chrome DOM change is allowed.
- Two revisions (owner, 2026-11-29, `notes/decisions.md#adr-006`): 2.2, the theme-menu allowance, is task 024 and merges in task 020's PR; 2.3, the form host, is task 062 and merges with task 061 after spike A. No PR that changes `sprk_ThemeMenu.js` behaviour merges before 2.2.
- ADR-006, Path B (owner, 2026-12-07, `notes/decisions.md#adr-006-dialog-resume`): revision 2.3 is now theme-menu item (e), the dialog resume (a `sessionStorage` note, one reopen with `navigateTo`, 30 seconds, same theme), in PR #3867. The form host (task 062) becomes revision 2.4; spec.md and older notes that say "2.3, form host" mean 2.4.

## 3. Owner directives and standing decisions

- 2026-11-29: **No silent regressions; no keeping code for its own sake.** Existing dark-mode behaviour is replaced when r3's approach is better and reused when it fits r3's design. Every capability in `notes/regression-inventory.md` has a verdict (keep, reuse, replace, or remove with owner approval); a task that changes one cites its row, and task 046 checks every row on dev. See `notes/decisions.md#regression`.
- 2026-11-29: D1, the platform frame is a known limit; record launches move to `SprkModal` if spike A passes. See `notes/decisions.md#d1`.
- 2026-11-29: D2, Auto is removed. See `notes/decisions.md#d2`.
- 2026-11-29: D3, the switch goes on views, main forms and full-page custom pages only. See `notes/decisions.md#d3`.
- 2026-11-29: D4, stock Fluent. See `notes/decisions.md#d4`.
- 2026-11-29: Phase 6 covers both spike and rollout in r3. Home-grid "New" is decided after spike A. See `notes/decisions.md#phase-6`.
- 2026-11-29: Theme sync extends `useTheme`; there is no new hook. See `notes/decisions.md#sync`.
- 2026-11-29: Six defaults accepted. See `notes/decisions.md#defaults`.

## 4. Coordination

- **uac-r2:** owns the entity-ribbon merge tooling and dev ribbon sequencing. FR-18's import goes through that gate. DEV BFF deploys also go through the uac-r2 gate session, but r3 has no BFF change.
- **ebilling-r1:** owns #3359 and the Invoice Review correction wizard. PR #3369 (merged 2026-11-29) fixed the invoice double header. Don't edit `InvoiceSubmissionWizard` behaviour beyond what the guards require.
- **smart-todo-r3:** owns the `sprk_eventtodo` table and ribbon cleanup on dev.
- **field-mapping-server-write-path-r1:** requested the review, and its #3358/#3360 issues are folded in here.
- **Command bars, split with field-mapping-r1 (owner 2026-12-06: "work it out with field-mapping-r1 … ensure that the hand off is clean and everything remains consistent"; detail `notes/decisions.md#command-bar-ownership`):** r3 owns bar LAYOUT decisions and live walk-throughs for every table and is the single voice to the owner on bar order. field-mapping-r1's `NativeCreateRibbons/Merge-NativeCreateRibbon.ps1` + `native-create-surfaces.json` stay the ONLY writer of `sprk.NativeCreate.*` and `sprk.<t>.fieldmapping.*` (Enforced by: `Assert-CommandBarRow` refuses such rows, Pester must-fire). For a New position, send field-mapping-r1 the exact location + Sequence. A dev import carrying its NativeCreate change needs the owner's go given IN field-mapping-r1's session (a relay doesn't count), so a bundled ask tells the owner to answer there too. One import at a time; after each, both verifiers run; one Regenerate per batch, requested by r3.
- **SpaarkeAi projects:** `src/solutions/SpaarkeAi/src/App.tsx` is a hot path. Keep r3's edit narrow (toggle plus sync) and run `/conflict-check` before each PR.
- **PR #1293 (draft):** edits UIC Jest tests and `jest.setup.js`. Coordinate if a guard test needs `jest.setup.js`.
- **r2 (`spaarke-mda-darkmode-theme-r2`):** r3 corrects its status files (FR-25) and owns its open gaps from now on.

## 5. Environment and live actions

- Dev only (`spaarkedev1`). Test and production follow through the normal release.
- **Owner go required, each time:**
  - a ribbon import, including spike B;
  - a web resource upload;
  - a form change or host-PCF placement, including spike A;
  - a PCF import;
  - a code-page deploy.

  Read-only exports and GETs need no go.
- Deploy paths:
  - `/code-page-deploy`;
  - `/pcf-deploy` (with `npm run build:prod`, never `npm run build`);
  - `/ribbon-edit`, or the FR-18 script with dry-run, then `-Apply`, then `-Verify`.
- Never delete live ribbon actions by hand. Removal goes through the merge-from-live script, so other actions on the entity ribbon survive.
- Keep `src/solutions/CalendarSidePane/` working (root CLAUDE.md §17).

## 6. Gotchas — do not re-learn

- **2026-11-29, light frame:** the `navigateTo` dialog frame stays light and cannot be themed, hidden or injected into. Don't try. The only fix is in-app `SprkModal` (phase 6).
- **2026-11-29, URL flag:** `flags=themeOption%3Ddarkmode` is undocumented and unsupported, and MDA dark mode is unsupported. Treat the shell switch as best effort.
- **2026-11-29, PCFs and `SprkModal`:** `SprkModal` is already PCF-safe (`pcf-safe.ts:20-40`) and used in PCFs (`ConversationModal.tsx`). "A PCF can't host the wizards" was wrong; size and React version are the real questions for spike A.
- **2026-11-29, #3358 count:** 5 step files are broken, not 23. `SummarizeFilesDialog` already sets `display:'block'`.
- **2026-11-29, ribbon key:** `sprk_wizard_commands.js:138` reads `spaarke_theme` (underscore), the wrong key. FR-14 removes it.
- **2026-11-29, Console toggle:** the Console does not render `ThemeToggle`; `SpaarkeAi/src/App.tsx:81` mentions it only in a comment.
- **2026-11-29, unconditional flag write:** `useTheme.ts:42-46` calls `applyMdaTheme` unconditionally, so it rewrites the URL even outside model-driven apps. FR-12 limits it to model-driven hosts.
- **2026-11-29, design.md wording:** design.md says the D1 host "complies with ADR-050 (path C)". The spec's ADR Tensions supersede that (ADR-006, Path B). design.md stays unchanged.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/defer-issues.md` · `notes/reuse-scan.md` · `notes/theme-review-findings-2026-11-29.md` · `notes/evidence/`
- Applicable ADRs: ADR-006 (amended here), ADR-012, ADR-021, ADR-022, ADR-028, ADR-038, ADR-050, ADR-051
- Constraints: `.claude/constraints/theme-consistency.md`, `.claude/constraints/pcf.md`
- Related projects: `mda-darkmode-theme` (r1), `spaarke-mda-darkmode-theme-r2`, ebilling-r1, smart-todo-r3, uac-r2
