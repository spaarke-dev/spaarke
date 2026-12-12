# Task 051 notes — one theme rule statement

Started 2026-12-08. Code read: `utils/themeStorage.ts`, `hooks/useTheme.ts`, `hooks/usePcfTheme.ts`, `utils/pcfThemeHost.ts`, `components/ThemeToggle/`, `src/client/webresources/js/sprk_ThemeMenu.js` (via its parity and resume tests), `infrastructure/dataverse/ribbon/ThemeSwitch/README.md`, `__tests__/themeGuards.test.ts`. The code matches FR-10, FR-11, FR-12 and FR-18 as the spec states them, so escalation trigger 1 does not fire.

## Step 1: conflicts found in the six documents

| # | Document | Statement | Conflicts with | Resolution |
|---|---|---|---|---|
| 1 | theme-consistency.md | PCF priority chain: storage, then `fluentDesignLanguage.isDarkTheme`, then navbar colour | FR-10 and `getEffectiveDarkMode` (stored value only) | Replaced by the one resolution rule |
| 2 | theme-consistency.md | Code-page chain: storage, URL `flags`, navbar colour | FR-10 and `resolveCodePageTheme` | Replaced by the one resolution rule; the URL flag is the MDA shell switch only |
| 3 | theme-consistency.md | Exports table lists `detectDarkModeFromUrl`, `detectDarkModeFromNavbar` | Neither is exported any more (FR-13) | Table rebuilt from the module's exports |
| 4 | theme-consistency.md | Sync sample calls `syncThemeFromDataverse` / `persistThemeToDataverse` by hand | FR-11: `useTheme({ webApi, userId })` owns sync; newer wins by `modifiedon` | Sync rule names `useTheme`; module functions listed for the ribbon script and the hook only |
| 5 | theme-consistency.md | No placement rule, no URL-flag rule, no "Enforced by" lines | FR-23, root CLAUDE.md §16 | Added the D3 placement rule, the MDA-only URL-flag rule and an "Enforced by:" line per rule |
| 6 | pcf/theme-management.md | "MUST use `context.fluentDesignLanguage?.tokenTheme`"; "MDA dark mode toggle changes tokens at runtime" | FR-10 (stored choice only; the platform flag is not an input) | Removed; points at the constraint and at `usePcfTheme` / `PcfThemeHost` |
| 7 | ui/fluent-v9-theming.md | "MUST consume `tokenTheme`"; "never use `webLightTheme` directly in PCFs"; dark detection by `isDarkTheme` or media query; sample `tokenTheme ?? webLightTheme` | FR-10, FR-15 (no OS theme), D4 (stock Fluent themes) | Removed; points at the constraint; the sample uses `usePcfTheme` |
| 8 | ui/fluent-v9-theming.md | "NEVER use `teamsHighContrastTheme`" | Spec scope: existing `teamsHighContrastTheme` use stays (RecordHeader, `PcfThemeHost`, Office add-ins); ADR-021 row | Removed from the pattern; the constraint states the high-contrast rule once (existing use stays, the switch offers Light/Dark only). Not a new policy: the spec already decides it, so escalation trigger 2 does not fire |
| 9 | ui/fluent-v9-theming.md | Points at `fluent-v9-host-visual-fit.md` as the single source of truth for which theme a surface uses | That file still teaches `tokenTheme` and `prefers-color-scheme` (see "Outside the six") | Theme source now points at the constraint |
| 10 | ADR-021 (both copies) | Theme table: `webLightTheme` / `spaarkeLight`, `webDarkTheme` / `spaarkeDark`, `teamsHighContrastTheme` | D4: stock Fluent only | Table rows set to stock Fluent; high-contrast row says existing use only, not offered by the switch. Nothing else in ADR-021 changed |
| 11 | ui-dialog-shell-architecture.md | URL flag presented as the control for MDA dark mode, enforced by an EnableRule redirect, with no caveat | FR-12, FR-23: undocumented and unsupported, best effort | Marked undocumented and unsupported |
| 12 | ui-dialog-shell-architecture.md | Code-page cascade (storage, URL, navbar) in two places (Layer 2 wrapper step 1 and the cascade section) | FR-10 | Replaced by the one resolution rule |
| 13 | ui-dialog-shell-architecture.md | Troubleshooting: "Add theme menu ribbon" | FR-18 procedure | Points at the table list and `Set-ThemeSwitchRibbon.ps1` |
| 14 | MODAL-DESIGN-SYSTEM.md | No Light/Dark-only statement; light `navigateTo` frame mentioned only as "cannot be themed" | FR-23, D1 | §6 states Light/Dark only and the light frame as a platform limit, with the phase 6 outcome pending (FR-20) |

## Outside the six (same class, not changed by this task)

The same stale rules (URL/navbar/OS cascade, `tokenTheme` as the theme source, `prefers-color-scheme` samples) were found by one `git grep` over `.claude/` and `docs/`. Listed for the owner; fixing them widens the task (task-execute Step 9.5 rule 6):

- `.claude/patterns/ui/fluent-v9-host-visual-fit.md` lines 24–28, 56, 76–80 (theme-source column, `prefers-color-scheme` sample, decision tree)
- `.claude/skills/fluent-v9-component/SKILL.md` line 79 (`tokenTheme` checklist item)
- `.claude/adr/ADR-026-full-page-custom-page-standard.md` line 52 ("4-level detection" with `prefers-color-scheme`)
- `docs/architecture/code-pages-architecture.md` lines 71–72
- `docs/architecture/event-to-do-architecture.md` line 153
- `docs/guides/DATAGRID-CODE-PAGE-HOST-CONTRACT.md` line 335 ("reads Dataverse's current theme")
- `docs/guides/DOCUMENT-RELATIONSHIP-VIEWER-GUIDE.md` line 133 (`prefers-color-scheme` sample)
- `docs/guides/EXTERNAL-ACCESS-SPA-GUIDE.md` line 285 ("4-level cascade")

Guard that catches the code form: `themeGuards` rule `prefers-color-scheme` (code only; docs are not scanned). A docs scan is not proposed: prose would need too many exemptions for a reliable guard.

`docs/data-model/spaarke-components-inventory.json` lists `ThemeMenuRibbons` as a solution in a dev inventory snapshot: a record of dev, not a rule; left as is.

## Steps 2–6 (2026-12-08)

- `theme-consistency.md` rewritten as rules T1–T10, each with one "Enforced by:" line (10 rules, 10 lines). Every cited test file exists.
- Both pattern files now open with a pointer to the constraint and keep how-to code only (`usePcfTheme`, `PcfThemeHost`, `useTheme`).
- ADR-021 theme tables: 3 rows changed in each copy (stock Fluent; high contrast "existing use only, not offered by the theme switch"). Nothing else in either ADR-021 file changed.
- `ui-dialog-shell-architecture.md`: the URL flag is marked undocumented and unsupported; the code-page cascade (2 places) replaced by the one rule; the FR-18 procedure, including the Regenerate ribbon metadata step learned in task 041; 2 troubleshooting rows.
- `MODAL-DESIGN-SYSTEM.md` §6: Light/Dark only; the light `navigateTo` frame as a platform limit, with FR-20 pending.
- Step 6 grep: every remaining hit in the rewritten files is a prohibition. ADR-006 files and `record-modal-selection.md` unchanged.

## Escalation (trigger 3): the full ADR-021 outside its table

`docs/adr/ADR-021-fluent-ui-design-system.md` still has two samples that contradict T2, T8 and D4, outside the theme table:

- "React Code Page Packaging", the `index.tsx` sample: `const isDark = window.matchMedia("(prefers-color-scheme: dark)").matches;`
- "Spaarke Theme Definitions" ("Custom Theme Objects" + "Theme Usage"): builds `spaarkeLight` / `spaarkeDark` from a brand ramp and picks one with `prefers-color-scheme`.

The task allows only the table to change in ADR-021, so acceptance criterion 6 (no document names the OS as a resolution input) cannot be met for this file without an ADR amendment (root CLAUDE.md §6.5 Path B). Proposed amendment: the packaging sample resolves with `resolveCodePageTheme()`; "Spaarke Theme Definitions" says the app themes are stock `webLightTheme` / `webDarkTheme` (D4), the brand ramp `spaarkeBrand` exists in `UIC/theme/brand.ts` but is not an app theme, and "Theme Usage" uses `useTheme()`. Owner to choose the path. The concise `.claude/adr/ADR-021-fluent-design-system.md` has no such sample.

Found in passing: `UIC/theme/brand.ts` exports `spaarkeLight` and `spaarkeDark` (barrel `theme/index.ts`); no source file imports them (one built Console bundle carries them). Unused under D4. Not removed here (code change; owner's call).

Quality gates: documentation only, so no code-review run (task-execute Step 9.5 skip rule). The ADR-021 edits are table-only, as the task allows; the out-of-table conflict is the escalation above.

## Resolution (owner, 2026-12-08: "Yes, amend ADR-021")

Path B taken. `docs/adr/ADR-021-fluent-ui-design-system.md` revision 1.4: the Code Page packaging sample resolves with `resolveCodePageTheme()`; "Spaarke Theme Definitions" now says the app themes are stock Fluent, the brand ramp in `UIC/theme/brand.ts` is not an app theme, and "Theme Usage" uses `useTheme()`; header and revision history updated (the header-only 1.3 entry kept as a history row). Concise ADR-021 "Last Updated" set. Criterion 6 now met: no OS, navbar or URL resolution input left in the six documents. Task 051 closed.

Still open for the owner (outside the task): the 8 documents listed under "Outside the six", and the unused `spaarkeLight` / `spaarkeDark` exports.

rework: none task 051
