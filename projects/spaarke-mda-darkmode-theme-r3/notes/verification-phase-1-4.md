# Verification — phases 1–4 on dev (task 046)

Environment: `spaarkedev1`, Spaarke Matter Management app. Browser: the Claude desktop browser pane (one profile), 1440 × 900 unless stated. OS mode is emulated per tab with `prefers-color-scheme` (light / dark). Dark is set the way the app sets it: `localStorage['spaarke-theme']='dark'` + change stamp, and the URL flag `flags=themeOption%3Ddarkmode` for the shell.

Known limits recorded, not failed (spec, project CLAUDE.md §6): the `navigateTo` dialog frame, MDA shell chrome, the SPE preview iframe, Office add-ins.

## Matrix

Cells: PASS / FAIL / KL (known limit) / n/a. Light-OS and Dark-OS are the emulated OS mode.

| Check | Light · OS light | Light · OS dark | Dark · OS light | Dark · OS dark |
|---|---|---|---|---|
| SC-1 switch placement | (theme-independent) | | | |
| SC-2 stored `auto` → light | | | n/a | n/a |
| SC-3 surfaces follow Spaarke, not OS | | | | |
| SC-4 step headers | | | | |
| SC-5 sync | (theme-independent) | | | |
| SC-8 guards | (static) | | | |
| SC-11 logo | | | | |

## SC-1 — switch placement

041's `-Verify -BeforeList` (2026-12-06 03:15–03:17Z, after the ribbon metadata regenerate, log `C:\tmp\ts8-verify3.log`): 108 PASS (107 tables + application), "VERIFY PASSED", exit 0; every table "one switch on the HomepageGrid and Form bars, none on a SubGrid"; application ribbon "no theme node".

Live, 2026-12-10 (count of "Dark Mode" entries on the page's main command bar, visible plus overflow):

| Table | View | Main form |
|---|---|---|
| sprk_matter | 1 | 1 |
| sprk_document | 1 | 1 |
| sprk_budget | 1 | 1 |
| sprk_organization | 1 | 1 |
| contact | 1 | 1 |

No table shows two. (A first pass counted a second bar on the Budget view; on a clean load that view has one command bar — the extra bar was the previous page still in memory during in-app navigation.)

## SC-8 — guards

`npx jest src/__tests__/themeGuards.test.ts` in `Spaarke.UI.Components`, 2026-12-10: 191 / 191 pass (1 suite). The ratchet fails on any new `prefers-color-scheme` outside `src/client/office-addins/**`, any `spaarke_theme`, or any local theme-detection function, and on any baseline entry that no longer violates; so a pass means no violation beyond the baseline. PASS.

Subgrids (negative), 2026-12-10: every visible tab of the Matter main form (7 tabs, 9 subgrids) and the Organization main form (3 subgrids) was opened; each subgrid command bar and every subgrid "More commands" menu (9 opened) was searched for "Dark Mode": 0 found. PASS.

Full-page code pages (toggle = a button labelled "Current theme: … Click to switch to …"):

| Page | Full page (no launch data) | Embedded / dialog (launch data) |
|---|---|---|
| Console `sprk_spaarkeai` (sitemap "Console") | 1 toggle | 0 (`data=entityLogicalName=sprk_matter&entityId=…`) |
| Events `sprk_eventspage.html` (grid page, DataGridPageShell) | 1 toggle | 0 (`data=mode=dialog&parentId=…`) |
| Email `sprk_emailpage` (sitemap "Email & Messages") | 1 toggle | not run |

The Events custom page (`pagetype=custom&name=sprk_eventspage`) is not part of the Matter Management app on dev ("Page not found"); the full-page run used the web resource directly, which is the same page with no launch data. Seen in passing: the Events grid shows logical column names (already filed, #3486).

SC-1: PASS.
