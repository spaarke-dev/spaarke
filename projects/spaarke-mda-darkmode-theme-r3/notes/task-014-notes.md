# Task 014 notes — email bodies stay readable in dark mode

Status: implemented, NOT committed (main session reviews and commits). Nothing deployed.

## How dark is detected, and why

`useEmailDarkColours()` (new, `Spaarke.UI.Components/src/hooks/useEmailDarkColours.ts`) returns `EmailDarkColours` in dark mode
and `null` in light mode. It reads the stored Spaarke choice (`spaarke-theme`) through `getEffectiveDarkMode()` and follows
changes through `setupThemeListener()` (same-tab `spaarke-theme-change` event and cross-tab `storage`). That is the shared theme
resolver that `useTheme()` and `usePcfTheme()` already sit on, so code pages, PCF and widgets agree. The colour VALUES are
`webDarkTheme.colorNeutralBackground1`, `colorNeutralForeground1` and `colorBrandForegroundLink` (no literals). No
`prefers-color-scheme`.

Why not the nearest FluentProvider (the ADR-021 preference in the POML): Fluent keeps the provider theme in
`ThemeContext_unstable` in `@fluentui/react-shared-contexts` (9.26.3). `@fluentui/react-components` does NOT re-export it and neither
library declares that package. The code pages alias `@spaarke/ui-components` to source and dedupe only `@fluentui/react-components`, so a direct
import would resolve a second copy of the context in the bundle, read `undefined` and silently never turn dark; jest could not catch
that. The POML's fallback (shared theme resolver with `webDarkTheme` values) applies.

Why not `useTheme()` itself: it calls `resolveCodePageTheme()`, which sets the document colour scheme as a side effect, and it would
run once per message row. `usePcfTheme` is not exported from the hooks barrel (task 032's file), so the lower-level
`getEffectiveDarkMode` / `setupThemeListener` from `themeStorage` are used directly.

Consequence: dark is the stored choice, not "whatever FluentProvider a host mounts". A host that renders a dark FluentProvider without
the stored choice being `dark` would show unadapted bodies. All hosts in this project take their theme from that stored value
(tasks 011/013/032), so they agree.

No new prop on any consumer (the escalation trigger did not fire). `sanitizeEmailHtml.ts` allow-lists and the iframe sandbox are untouched.

## What was built

- `utils/adaptEmailColoursForDark.ts` (new, exported from the utils barrel):
  - `adaptEmailColoursForDark(html, theme)` — pure; `theme` null/undefined returns the input string untouched (light mode byte-for-byte unchanged).
    Fragments parse in an inert `template`; whole documents parse with `DOMParser`. Touches only `style` `color` / `background-color` / plain-colour
    `background`, the `color` attribute and the `bgcolor` attribute. Non-colour declarations in the same `style` are kept verbatim (the attribute is
    split on `;` only to locate colour declarations). `!important` is carried over. Unparseable or fully transparent colours are left alone.
  - `adaptEmlDocumentForDark(html, theme)` — the `.eml` branch: the same adaptation, then injects into the head one `<meta name="color-scheme" content="dark">` and one
    `<style>` holding only `html, body { color: <fg>; background-color: transparent; } a { color: <link>; }`. An anchor's own inline colour wins by the cascade.
  - `parseCssColour` (exported for tests): `#rgb/#rgba/#rrggbb/#rrggbbaa`, `rgb()/rgba()`/`hsl()/hsla()` in comma and space syntax, the 16 basic names, `orange`, gray/grey
    variants (`darkgray`, `lightgray`, `dimgray`, plus grey spellings) and `windowtext` (black).
- Rules as owner-specified. Text: keep if contrast with theme background >= 4.5, else grey (HSL saturation < 0.10) removed, else lightness raised in 0.01 steps (cap 0.92) to
  4.5, else removed. Background: keep if contrast with theme foreground >= 4.5, else grey/white removed, else lightness lowered to 4.5. Replaced values are written as `#rrggbb`.
- Wiring (all behind the dark check; `sanitizeEmailHtml(adaptEmailColoursForDark(raw, darkColours))`, sanitizer last):
  - `EmailBodyView.tsx`: fallback branch and `.eml` iframe `srcDoc` (via `adaptEmlDocumentForDark`; `sandbox=""` unchanged), both `useMemo` on (html, darkColours).
  - `MessageRow.tsx`, `MessageBubble.tsx`: the `sanitizedHtml` memo, deps now include `darkColours`.
  - A theme switch re-renders through the hook state; no reload. A test covers it.

## Tests (commands run from each package folder)

| Command | Result |
|---|---|
| `Spaarke.UI.Components`: `npx jest src/utils/__tests__/adaptEmailColoursForDark.test.ts` | 1 suite, 38 passed |
| `Spaarke.UI.Components`: `npx jest src/components/CommunicationTimeline/__tests__/MessageRow src/components/ConversationView/__tests__/MessageBubble src/utils/__tests__/sanitizeEmailHtml` | 3 suites, 165 passed (includes the 2 new dark/light tests) |
| `Spaarke.Communication.Components`: `npx jest src/components/EmailBody` | 1 suite, 19 passed (5 new) |

Fail-before-pass-after: with the original `EmailBodyView.tsx`, `MessageRow.tsx` and `MessageBubble.tsx` restored from `HEAD` and the new tests in place,
Communication: 4 failed / 15 passed (the four dark cases: fallback colour removed, hostile style re-sanitised, iframe srcDoc injection, live theme switch; the light cases pass
because light is unchanged by design); UIC: 2 failed / 9 passed (the dark case of MessageRow and of MessageBubble). My versions were restored and re-run green.
The unit file for the new function cannot run without the module (nothing to restore).

Builds: `npm run build` in `Spaarke.UI.Components` exit 0; `npm run build` in `Spaarke.Communication.Components` (its prebuild builds Spaarke.Auth then UIC) exit 0, i.e. the
type-check of every changed file passes. No new hex/rgb literal outside the named-colour table and tests (grep of the hook and EmailBodyView clean).

Test-scope justification (acceptance: nothing beyond the contract without a line): the extra cases are `!important` carry-over, `rgb()` space syntax / `hsl()` / 8-digit hex parsing (the
parser must cover the syntaxes the POML lists), whole-document + doctype handling (the `.eml` path is a whole document), and the live theme-switch test (the POML's memoise/no-reload constraint).

## Deviations

1. Dark detection: stored choice via `getEffectiveDarkMode`, not the nearest FluentProvider (reason above; POML allows the fallback). Recorded here as required.
2. New hook `useEmailDarkColours` and its barrel export in `hooks/index.ts` (the POML named only the function and the three renderers). Cost of doing without: three call
   sites would each repeat the detection and the token lookups. Overlap: `useTheme` / `usePcfTheme` (not usable, see above); it extends the same storage resolver.
3. `adaptEmlDocumentForDark` is a second exported function (the `.eml` branch needs a whole-document parse plus head injection; keeping it separate keeps the fragment function pure).
4. Semi-transparent colours are judged and rewritten after blending over the theme colour; a replaced value is written opaque (`#rrggbb`).
5. The `.eml` document is re-serialised through `DOMParser` in dark mode only. The mXSS risk of a re-serialise is covered by the unchanged `sandbox=""` (no scripts, no same-origin) and the server's own sanitising.

## Not covered (known limits)

- Colours in `<style>` blocks, `<body text=/link=>` attributes, SVG, `border-color`, `fill` and gradients are not adapted (POML lists only the properties above).
- A kept coloured background does not trigger a re-check of the text inside it: text is judged against the theme background, backgrounds against the theme foreground (the owner's rule as written).

## Task 045 rebuild list (bundles that import the changed renderers)

Changed source: `Spaarke.UI.Components` (new util, hook, `MessageRow`, `MessageBubble`) and `Spaarke.Communication.Components` (`EmailBodyView`).

Code pages (Vite bundles):
- `src/solutions/EmailPage` (Email page; EmailWorkspace → EmailBodyView)
- `src/solutions/CommunicationReconciliation` (Email Review pane; EmailBodyView)
- `src/solutions/SpaarkeAi` (Console email / communications widgets via `Spaarke.AI.Widgets` `EmailWorkspaceWidget` / `ReconciliationWorkspaceWidget`)
- `src/solutions/LegalWorkspace` (email, communications and reconciliation sections via `@spaarke/communication-components`)
- `src/solutions/sprk_communicationconversationpage` (ConversationView / ConversationWorkspace → MessageBubble)

PCF controls (bundle `MessageRow` / `MessageBubble` from `@spaarke/ui-components`):
- `src/client/pcf/CommunicationTimeline` (MessageRow)
- `src/client/pcf/CommunicationTimelineRegarding` (MessageRow)
- `src/client/pcf/CommunicationConversationPanel` (ConversationWorkspace / ConversationView → MessageBubble)

Not on the list: `src/client/external-spa` (out of scope, own theme), `CommunicationMessageActions` / `TrackingFieldTrio` (mention the names in comments only).
Verify against the imports at task 045 time: any other bundle that imports `@spaarke/ui-components` only pulls in the new util/hook, which has no effect unless a renderer above is used.

## Main-session review (2026-11-30)

- Order checked: the fallback path, `MessageRow` and `MessageBubble` all run `sanitizeEmailHtml(adaptEmailColoursForDark(...))`, so the sanitizer has the last word. The `.eml` branch keeps `sandbox=""` and `referrerPolicy`; the injected style holds only module-constant `webDarkTheme` values.
- Parsing is inert: `template` content and `DOMParser` documents run no script and load no resource.
- Light mode: both functions return the input unchanged when the theme is null (tests assert identity).
- Dark detection from the stored choice (POML fallback path) is accepted: FR-10 makes the stored choice the single theme source, so it matches what every host's FluentProvider shows.
- Known limit (K2): each rendered message row and bubble adds its own theme listener. Fine at timeline sizes; revisit if a list renders hundreds of rows at once.
- Known limit (K1): colours in an email's own `<style>` block, `border-color`, SVG and gradients are not adapted (outside the POML's property list).
- Re-run in main session: util + MessageRow + MessageBubble 49/49; EmailBody 19/19; eslint clean on the four source files.
