# Decisions — spaarke-mda-darkmode-theme-r3

One entry per binding decision. The project `CLAUDE.md` §3 keeps the one-line outcome and links here.

## 2026-11-29 — D1: platform dialog frame {#d1}
The light `navigateTo` frame is a platform limit (it cannot be themed, hidden or injected into; ADR-050 D-26, Microsoft Learn re-verified 2026-11-29). The owner asked why record launches use it rather than Spaarke's themable `SprkModal`. Answer: no host on model-driven forms mounts `InAppWizardHost`, and ADR-006 restricts ribbon scripts to `navigateTo`. Outcome: spike A tests a form-level host; if it passes, record launches open in `SprkModal` and `navigateTo` stays as the fallback.

## 2026-11-29 — D2: remove Auto {#d2}
Light/Dark only. A stored `auto`, missing or unknown value reads as light; no migration.

## 2026-11-29 — D3: switch placement {#d3}
The switch appears on entity views, entity main forms and full-page custom pages. It never appears in wizards, modals, subgrids, side panes or embedded components.

## 2026-11-29 — D4: stock Fluent {#d4}
No brand palette. ADR-021's theme table is updated to match.

## 2026-11-29 — D5: separate project {#d5}
This is a separate project in its own worktree from master, aligned with r1 and r2 (alignment table in `design.md`).

## 2026-11-29 — ADR-006 amendment, Path B {#adr-006}
There are two tensions, each resolved by amending ADR-006:
1. a form-level host that mounts the shared `InAppWizardHost`, which ribbon scripts call, with a `navigateTo` fallback;
2. a named allowance for `sprk_ThemeMenu.js` to save the preference and reload the shell.

**Timing (owner, 2026-11-29): split.** They land as two revisions, because tasks 020–022 change `sprk_ThemeMenu.js` long before spike A's verdict:
- revision 2.2 (allowance 2) is task 024. It merges in the same PR as task 020, the first change to that script's behaviour.
- revision 2.3 (allowance 1) is task 062. It is drafted after spike A passes and merges with task 061. If spike A fails, 2.3 is never written and 2.2 stands alone.

## 2026-11-29 — Phase 6 scope {#phase-6}
Spike and rollout both happen in r3. Home-grid "New" behaviour is decided after spike A.

## 2026-11-29 — Theme sync reuse {#sync}
`useTheme` gains optional `{ webApi, userId }`. There is no new `useThemeDataverseSync` hook.

## 2026-11-29 — Defaults accepted {#defaults}
The owner accepted these six defaults:
- a stored `auto` reads as light;
- a custom-page switch reloads the shell;
- `ThemeToggle` goes on every full-page sitemap code page;
- ThemeEnforcer is retired if FR-18 covers it;
- the EventCommands fix is minimal;
- deployment is to dev only.

## 2026-11-29 — Header logo follows the theme {#logo}
Owner: the header logo must be black in Light and white in Dark; use whichever option supports that.

Chosen: keep `sprk_ThemeMenu.js`'s logo swap as a named part of ADR-006 revision 2.2 (spec FR-26, task 025).
- The app theme's `logoWebResource` takes one logo and has no Light/Dark variant, so it cannot do this.
- Removing the swap would leave one logo for both modes.
- Limits: it changes only the `src` of the Spaarke logo image, between the two Spaarke logo web resources. This is header DOM access, which Microsoft lists as unsupported, so it fails quietly if the header changes.
- Light reuses the existing black logo `sprk_SpaarkeBlackFullLogoSVG`, found by the regression inventory, instead of recolouring the grey one.

## 2026-11-29 — Regression rule {#regression}
Owner: removing or replacing existing functionality is fine when we are building a better approach. We do not keep code just because it is built. We do leverage what we have when it is consistent with the improved theming.

Applied as: a regression inventory of today's capabilities (`notes/regression-inventory.md`), built from the live code and the r1/r2 records rather than from the r3 review. Each row gets a verdict: keep, reuse (r3 builds on it), replace (named better mechanism and task), or remove (owner-approved). A capability lost with no verdict is a defect.

