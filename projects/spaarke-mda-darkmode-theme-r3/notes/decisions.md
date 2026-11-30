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
There are two tensions, and one amendment covers both:
1. a form-level host that mounts the shared `InAppWizardHost`, which ribbon scripts call, with a `navigateTo` fallback;
2. a named allowance for `sprk_ThemeMenu.js` to save the preference and reload the shell.

The amendment text is drafted after spike A and merges with FR-20's code.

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
