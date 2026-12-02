# Spike: Event wizard dark palette in two hosts (task 001, #3360)

**Captured:** 2026-11-30, dev, read-only. Browser inspection and Web API GETs only; no record saved, nothing deployed.
**Theme in effect:** stored `spaarke-theme` = `dark` (set for the capture; the browser had no stored value before, and the key was removed afterwards), MDA URL flag `themeOption=darkmode`.

## Values

Read with `getComputedStyle(provider).getPropertyValue(...)` on the `.fui-FluentProvider` that wraps the wizard.

| Host | Bundle (Fluent) | `--colorNeutralBackground1` | `--colorBrandBackground` | Rendered wizard surface | Primary button |
|---|---|---|---|---|---|
| Console in-app host (`InAppWizardHost` in `SprkModal`, `sprk_spaarkeai`) | `@fluentui/react-components` 9.73.8, `@fluentui/tokens` 1.0.0-alpha.23 | `#292929` | `#115ea3` | `rgb(41, 41, 41)` | Next disabled `rgb(20, 20, 20)`; enabled primary ("Select Record") `rgb(17, 94, 163)` |
| Matter command bar, Create Event (`navigateTo` → `sprk_createeventwizard`) | `@fluentui/react-components` 9.73.4, `@fluentui/tokens` 1.0.0-alpha.23 | `#292929` | `#115ea3` | `rgb(41, 41, 41)` | Next enabled `rgb(17, 94, 163)` |

Both are stock `webDarkTheme` values. `--colorNeutralForeground1` (`#ffffff`) and `--colorNeutralBackground2` (`#1f1f1f`) also match.

**Deviation: Console host.** The dev Console Quick Start has no Create Event entry (Create tab: Create Matter, Create Project, Assign Work, Create Invoice, Summarize Files, Find Similar, Send Email, Schedule Meeting). The Console's only Event wizard launchers are the embedded workspace's Latest Updates "new" action and the Assistant hand-off, and neither is on the default layout. So the Console values come from the Create New Matter wizard in the same in-app host. This is equivalent: `InAppWizardHost` has no FluentProvider of its own (`InAppWizardHost.tsx:41`), and `CreateEventWizard` has none either. Every in-app wizard therefore renders under the Console's provider, and the Event wizard would read the same two values.

## Deployed bundles against source

| Web resource | `modifiedon` (dev) | Latest master change to its source | Current? |
|---|---|---|---|
| `sprk_createeventwizard` | 2026-11-27T21:20:09Z | 2026-11-25T23:20Z (`ae97419a1c`) | Yes |
| `sprk_spaarkeai` | 2026-11-29T18:58:55Z | 2026-11-28T16:16Z (`9ecff29483`) | Yes |

This branch's own changes (tasks 010–013) are not deployed. As expected, neither deployed page sets CSS `color-scheme` yet (computed `normal`); task 011 adds it.

## Verdict

**EQUAL.** Both hosts compute the same token values.

**Cause of the reported difference: perception and component state, not the palette.** The candidates from findings F10:
1. **Stale bundle:** ruled out. Both deployed bundles are newer than their latest source change.
2. **Fluent version drift:** present (9.73.4 vs 9.73.8), but both bundles carry the same `@fluentui/tokens` 1.0.0-alpha.23, and the computed values match, so the drift does not change the palette.
3. **"Auto" resolving differently:** not reproduced. With the stored value set, both hosts resolve dark. The stored value at the time of the original report is unknown. Task 020 removes "auto" in any case.
4. **Perception:** the likely cause, from two observed differences:
   - The record host shows the platform dialog frame, whose title bar stays light, around the dark body. The Console's `SprkModal` is dark edge to edge over a dimmed backdrop. The same `#292929` body reads differently next to a light frame. This is the D1 known limit. Task 061 (in-app record launch, FR-20) removes it for wizards if spike A passes.
   - The Next button's blue depends on its state: brand `#115ea3` when enabled, `#141414` when disabled. The Event wizard's first step (Add files) is optional, so Next starts enabled. A step that needs input first, such as Create Matter's Associate To, starts with Next disabled. Comparing the two hosts at different steps shows different button colours.

**Dark Mode Compliance (ADR-021):** in both hosts the wizard body is dark and its text is light. The only light area is the platform frame's title bar in the record host (D1).

**Console errors:** none from the wizard in either host. The errors present come from the platform shell: recently-viewed records that no longer exist (404), a platform CSS `registerProperty` duplicate, and a platform prediction call.

**Also seen:** the deployed Event wizard shows the step title "Add file(s)" with its subtitle on the same line (#3358). Task 010 fixes it in source; it is not yet deployed.

FR-22 in scope: no
