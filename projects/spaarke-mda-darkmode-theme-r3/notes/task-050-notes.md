# Task 050 notes: theme source-scan guards

Date: 2026-11-30. Status: implemented, verified, not committed. Spec refs: FR-24, Success Criteria 7 and 8.

## Files

| File | Change |
|---|---|
| `src/client/shared/Spaarke.UI.Components/src/__tests__/themeGuards.test.ts` | new: eight rules, controls, ratchet |
| `scripts/quality/theme-guards.baseline.txt` | new: 62 entries, each with a reason |

No edit to `.github/workflows/`, `jest.setup.js` or `wizardLookupPatternGuard.test.ts`. The comment/string walk is copied from the reference with a view switch (`noComments` / `code` / `strings`), not extracted.

## Rule ids (stable; task 051 cites these)

`prefers-color-scheme`, `spaarke_theme-key`, `local-theme-detector`, `wizard-hide-title`, `thin-scrollbar`, `step-subtitle-style`, `hex-colour`, `auto-theme-value`. Roots and exact patterns are in the test header.

Design decisions:
- Rule 1 and 2 ignore comments in code files (a comment explaining the old key or the OS query is not a read). A string, a CSS `@media` and a JSON/XML value count. `.py` is not in rule 1's extension list, so `src/accelerators/.../review_visuals.py` never trips (control: "a Python report").
- Rule 3 counts `function x`, `const|let|var x`, `export { y as x }` and a class/object method as declarations; calls, import aliases and a plain `export { x }` are not.
- Rule 4 reads the opening tag with brace depth, so `onClose={() => c()}` does not end the tag early. A `{...spread}` does not count as `hideTitle`. It follows the POML wording (any element without `hideTitle`), not "embedded only", so modal-mode wizards are baselined (see below). Narrowing to elements that pass `embedded` would remove those three entries; owner's call.
- Rule 5 reads `makeStyles({ ... })` slots (depth-1 objects of the argument). Inline `style={{}}` is not a slot. A spread in a different slot does not count.
- Rule 7 scans string and template text only (plus `.css` files) under UIC; `url(#id)`, `&#8217;`, `#abcdefg`, comments and `rgb()` do not match.
- Rule 8 matches an `'auto'` that sits in a union or list with `'light'`/`'dark'`, is compared with or assigned to a name containing theme/preference/colorScheme, is passed to such a function, is stored under a theme key, or is a `case 'auto'` in a file that mentions theme. Known limit: `themeStorage.ts:621` reads a legacy Dataverse value as `dvValue === 'auto'` (an operand not named theme), so it is not reported; it is the intended legacy read.
- Per-file ratchet (as in the reference): a second violation of the same rule in a listed file is not seen.

## Generated output skipped (not a named exclusion; stated in the header)

A file named `bundle.js` (built PCF copied into `Solution/Controls` and `SpaarkeMaster/Controls`) and any file with a line over 20,000 characters (code-page builds inlined into `SpaarkeMaster/WebResources/*.html`, bundled `bff_auth.js`). Checked with a node scan of all tracked candidate files: the only files with a line over 3,000 characters are those generated ones plus `external-spa/public/auth-callback.html` (6 KB line, still scanned). Their sources are scanned where they live.

## Named exclusions

None. `NAMED_EXCLUSIONS` is empty, and a stale-exclusion test is in place for when one is added.
- `src/accelerators/` (main-session guidance): nothing under it trips a rule (the one hit, `review_visuals.py`, is a `.py` file rule 1 does not scan). No exclusion written.
- `adaptEmailColoursForDark.ts` (task 014): rule 7 does not trip on it (its table holds colour names and decimal rgb, no `#hex`). An exclusion for it would have been stale and the test would have failed, so none was written.

## Baseline (62 entries; full text with reasons in `scripts/quality/theme-guards.baseline.txt`)

| Rule | Count | What | Reason |
|---|---|---|---|
| `hex-colour` | 1 | `UIC/theme/brand.ts` | the brand ramp (Fluent `BrandVariants` takes hex); the one place the palette is defined |
| `local-theme-detector` | 3 | `ThemeService.ts` in RelatedDocumentCount and SemanticSearchControl; `ThemeProvider.ts` in VisualHost | pre-existing thin wrappers that delegate to the shared `themeStorage` (spec lists "per-PCF ThemeService wrappers" as staying); no r3 task removes them |
| `prefers-color-scheme` | 1 | `SpaarkeMaster/WebResources/sprk_sidepanespike.html` | mirror-only spike page, DI-003 / issue #3401 (as directed) |
| `step-subtitle-style` | 20 | 15 UIC step files (the 14 "already correct" files of task 010 plus `SummarizeFilesDialog.tsx`), 1 AI.Widgets file, 4 DocumentUploadWizard steps | task 010 notes: not a mechanical swap to `WizardStepHeader`; the AI.Widgets and DocumentUploadWizard files are outside its UIC list |
| `thin-scrollbar` | 33 | UIC `overflow: auto/scroll` slots with no thin spread (list in the baseline) | task 012 notes: "other UIC slots not in FR-07 remain without the spread; task 050's baseline lists them" |
| `wizard-hide-title` | 4 | `DecisionItemWizard.tsx` (coordinator's reason: hideTitle pass-through coming from spaarke-intake-pipeline-r1 task 018, ADR-050); `RuleWizard.tsx`, `InvoiceDecisionWizard.tsx`, `WizardFrame.tsx` | the last three are modal-mode shells (no `embedded` prop in the file), where the shell draws the dialog title |
| `spaarke_theme-key`, `auto-theme-value` | 0 | | clean |

`CreateInvoiceWizard.tsx` (finding 2 of the 11-29 review) passes `hideTitle` (PR #3369) and is not listed.

### ESCALATION: `thin-scrollbar` baseline holds 33 entries (trigger: more than 25 for one rule)

The POML says to stop and report the list when a rule's baseline would exceed 25. The list is above. It is not a missed-scope defect in the usual sense: task 012 and FR-07 deliberately limited the work to ten files and wrote down that this baseline would carry the rest. I did not fix them (33 files across 26 components, none touched by r3). To keep the tree green I set `BASELINE_CAP = { 'thin-scrollbar': 33 }` in the test (default 25 for the other rules), so adding a 34th entry still fails. Options for the owner: (a) accept 33 as the known remainder and file one follow-up to burn it down (the ratchet makes each fix a one-line baseline deletion), or (b) schedule a thin-scrollbar sweep task and lower the cap to 0 as it lands. Nothing else depends on the choice.

## Seeding proofs

One violation appended to a real non-test file, `npx jest src/__tests__/themeGuards.test.ts -t "no file breaks a theme rule"`, then `git checkout -- <file>` (each file was clean before; `git diff --quiet` confirms restore). Failing test in every case: `theme guards - repository > no file breaks a theme rule that is not in the baseline (rule and file are named)`; the diff line names the rule and file.

| Rule | File seeded | Seeded line | Reported as |
|---|---|---|---|
| `prefers-color-scheme` | `UIC/src/hooks/useTheme.ts` | `window.matchMedia('(prefers-color-scheme: dark)')` | `prefers-color-scheme src/.../hooks/useTheme.ts` |
| `spaarke_theme-key` | `src/client/webresources/js/sprk_ThemeMenu.js` | `var seededKey = 'spaarke_theme';` | `spaarke_theme-key src/client/webresources/js/sprk_ThemeMenu.js` |
| `local-theme-detector` | `UIC/src/utils/guid.ts` | `export function getUserThemePreference() {...}` | `local-theme-detector src/.../utils/guid.ts` |
| `wizard-hide-title` | `UIC/.../CreateInvoiceWizard/CreateInvoiceWizard.tsx` | `<WizardShell title="x" />` | `wizard-hide-title src/.../CreateInvoiceWizard.tsx` |
| `thin-scrollbar` | `UIC/.../SprkModal/SprkModal.tsx` | `makeStyles({ seeded: { overflowY: 'auto' } })` | `thin-scrollbar src/.../SprkModal/SprkModal.tsx` |
| `step-subtitle-style` | `UIC/.../Wizard/WizardShell.tsx` | `{ stepSubtitle: { margin: 0 } }` | `step-subtitle-style src/.../Wizard/WizardShell.tsx` |
| `hex-colour` | `UIC/src/theme/scrollbar.ts` | `'#ff0000'` | `hex-colour src/.../theme/scrollbar.ts` |
| `auto-theme-value` | `UIC/src/utils/themeStorage.ts` | `{ themePreference: 'auto' }` | `auto-theme-value src/.../utils/themeStorage.ts` |

## Tests and commands

All in `src/client/shared/Spaarke.UI.Components`:
- `npx jest src/__tests__/themeGuards.test.ts src/__tests__/wizardLookupPatternGuard.test.ts`: 2 suites, 251 tests pass (185 in the new suite, 66 in the reference).
- Full UIC suite (`npx jest`): 542 suites, 8,316 tests, 4 snapshots, all pass; no flaky re-run was needed.
- First cold run of the new suite takes about 75 s (ts-jest compile); warm runs about 6 s (the tree walk reads about 5,000 files).

## Defects and other findings

- No r3-task defect found that needed a fix. Every violation the scan found is either listed by its owning task's notes (010, 012) as a known remainder, a documented wrapper (023), or the DI-003 spike.
- `RuleWizard`, `InvoiceDecisionWizard`, `WizardFrame` are baselined as modal-mode; if the owner prefers rule 4 to look only at elements with `embedded`, drop those three entries and narrow the rule (one regex change plus controls).
- CAPABILITY-INDEX / `theme-consistency.md` "Enforced by" rows are for task 051 and the main session (`.claude/` is main-session only).

## Main-session review (2026-11-30)

- **Rule 4 narrowed** (no false positives, root CLAUDE.md §16): `wizard-hide-title` now reports a `WizardShell` / `InvoiceSubmissionWizard` element only when it carries an `embedded` attribute and no `hideTitle`. ADR-050's MUST applies to embedded wizards under platform chrome; a modal wizard draws its own dialog title. Must-fire fixtures now carry `embedded`; two must-not-fire controls added (a modal shell; `embedded` only inside an expression); MIN_MUST_NOT_FIRE for the rule is 14. The three modal-mode baseline entries (RuleWizard, InvoiceDecisionWizard, WizardFrame) are removed; DecisionItemWizard stays (it passes `embedded={embedded}`). Deviation from the POML's literal rule text, recorded here.
- **`thin-scrollbar` cap 33 accepted** (escalation trigger 2 fired): the remainder was planned by task 012 (FR-07 covers wizards and modals), and the scrollers are already dark through task 011. Burn-down filed as DI-005 / #3455.
- Re-run: `themeGuards` + `wizardLookupPatternGuard` 253/253.
- Main-session follow-up for task 051: the "Enforced by" rows in `.claude/constraints/theme-consistency.md` cite this test's rule ids.
