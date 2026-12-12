# Review D — Platform dark mode in model-driven apps and the `navigateTo` dialog frame

Researched 2026-11-29. Desk research only (Microsoft Learn via the Learn MCP server, page dates read from each page's `ms.date` / `updated_at` meta tags on 2026-11-29; community sources where Learn is silent). No live tenant probe was run.

Prior work: this repeats and re-verifies a 2026-10-05 investigation (researcher memory `navigateto-dialog-chrome-dark-mode-2026-10-05`) and the conclusion already recorded in ADR-050 (amended 2026-10-07, D-26). Nothing material has changed in the platform since then. What is new is listed in "Changes since 2026-10-05" at the end.

Legend: **[DOC]** stated on a Microsoft Learn page. **[INFERRED]** follows from documented facts but is not stated. **[COMMUNITY]** non-Microsoft source. **[UNCONFIRMED]** no source found either way; needs a live probe.

---

## Headline

1. Microsoft does not support dark mode in model-driven apps as of 2026-11-29. The modern-look page still says "Switching themes or enabling dark mode isn't supported at this time."
2. `flags=themeOption%3Ddarkmode` is an undocumented URL flag. It appears on no Microsoft Learn page. It has not been formalised as a user, app or environment setting.
3. The `navigateTo` dialog frame (title bar, close button) is host chrome. `navigationOptions` has five fields and none hides or themes the header. No supported way exists to make it dark or remove it.
4. The only supported runtime theme signal is PCF `context.fluentDesignLanguage` (`isDarkTheme`, `tokenTheme`). HTML web resources and custom pages have no supported theme API.
5. The ADR-050 launch rule (open modals in-app from React surfaces; `navigateTo` only from hostless ribbon scripts) remains the correct response.

---

## Q1. `themeOption=darkmode` — status, coverage, any setting that replaced it

| Claim | Status | Source and date |
|---|---|---|
| "Switching themes or enabling dark mode isn't supported at this time." | [DOC] | https://learn.microsoft.com/en-us/power-apps/user/modern-fluent-design — ms.date 2026-10-21, updated 2026-11-12 |
| Dark mode is described only as a future capability: the Fluent design system "provides a solid foundation for extensibility and future capabilities like dark mode." | [DOC] | same page |
| Mobile modern look: "Dark mode and switching themes aren't supported." | [DOC] | https://learn.microsoft.com/en-us/power-apps/mobile/mobile-new-look — ms.date 2026-11-12 |
| `themeOption` / `darkmode` appears nowhere in Microsoft's docs. A code search of the `MicrosoftDocs` GitHub org for `themeOption` returned only unrelated Azure Communication Services hits; a search of `MicrosoftDocs/powerapps-docs` for `darkmode` returned only a Teams canvas sample. | Verified 2026-11-29 | `gh search code` against MicrosoftDocs |
| The flag is "not officially supported yet"; "Microsoft haven't revealed any details on how support for dark mode will be implemented." | [COMMUNITY] | https://pnp.github.io/blog/post/preparing-for-dark-mode-model-driven-app-choices (2024-03-11); https://pnp.github.io/blog/post/preparing-for-dark-mode-model-driven-app-icons (2024-02-16) |
| The flag lasts for the current URL and session only; it is not stored as a preference. | [COMMUNITY] | https://github.com/junterpfe/Dataverse-Dark-Mode (README; repo date not shown) |
| The flag does not darken "canvas apps or custom pages that do not honor the model-driven app shell theme." | [COMMUNITY] | same README |
| Whether the flag darkens the `navigateTo` dialog title bar. No external source addresses it. The project's own observation (ADR-050, D-26, 2026-10-07) is that the title bar stays white. | [UNCONFIRMED] externally; observed in-project | `.claude/adr/ADR-050-canonical-modal-shell.md` |
| Exactly which shell regions the flag darkens (command bar, form, legacy grids). No Microsoft source. Community posts show the sitemap and main content dark but give no complete list. | [UNCONFIRMED] | — |

Settings that might have formalised it — none has:

- **Personal settings > Appearance tab** exists, but it is a preview and contains display density only (Comfortable / Cozy / Compact / Auto). No theme or dark option. It requires the header and navigation refresh. [DOC] https://learn.microsoft.com/en-us/power-apps/user/appearance-settings — ms.date 2026-10-30.
- **App designer > Settings > Features**: lists "New look for model-driven apps" and "Header and navigation refresh"; no dark mode toggle. [DOC] https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/app-properties — ms.date 2026-04-02, updated 2026-11-14.
- **Environment or app settings**: the theming settings are "Custom theme definition", "Override app header color" and "Display density". No dark mode setting is documented. [DOC] modern-theme-overrides and appearance-settings pages.
- **Release plan**: the 2026 wave 1 Power Apps overview has no dark mode mention (checked 2026-11-29, page updated 2026-08-27). No 2026 wave 2 release-plan page exists on Learn (404). The release planner site (releaseplans.microsoft.com) loads its data client-side and could not be read. [UNCONFIRMED] whether a dark mode item exists in the planner.

Verdict: undocumented and unsupported. Not preview, not GA. A community forum post claiming it is "now supported in the upcoming release wave" cites only a third-party blog and is contradicted by the current Learn page.

---

## Q2. Detecting the app theme at runtime

| Surface | Mechanism | Status | Source and date |
|---|---|---|---|
| PCF | `context.fluentDesignLanguage.isDarkTheme` (boolean), `.tokenTheme`, `.brand`, `.typographyTokens` | [DOC] supported API, model-driven and canvas | https://learn.microsoft.com/en-us/power-apps/developer/component-framework/reference/theming — ms.date 2026-09-28 |
| PCF | Re-read the theme on every `updateView`: "Don't retain the initial theme or spacing values for the lifetime of the component." | [DOC] | https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming — ms.date 2026-09-28 |
| PCF | `context.appSettings.getIsFluentThemingEnabled()` — tells you whether modern theming is on, not whether it is dark. Mentioned in one FAQ answer; it has no reference page. | [DOC] (FAQ mention only) | same page |
| PCF | Portal-rendered Fluent v9 components (Dialog, Popover) must be re-wrapped in a `FluentProvider` or they lose the theme. | [DOC] | same page, FAQ |
| HTML web resource | No theme API. The documented query parameters are `typename`, `type`, `id`, `orgname`, `userlcid`, `orglcid`, `data`, `formid`, `entrypoint`. The app's `flags` parameter is not passed to the web resource. | [DOC] for the parameter list; [INFERRED] for "no theme API" | https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/webpage-html-web-resources — ms.date 2026-08-10 |
| HTML web resource | `parent.Xrm.Page` / `parent.Xrm.Utility` are the documented parent references. None of their methods returns the theme. | [DOC] | same page |
| Any | `Xrm.Utility.getGlobalContext().getCurrentAppSetting(name)` reads a setting value. No dark mode setting exists to read, so it cannot answer the question. | [DOC] for the API; [INFERRED] for the conclusion | https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/get-update-setting-value-using-code |
| Any | `getCurrentAppProperties()` returns `appId`, `displayName`, `uniqueName`, `url`, `webResourceId`, `webResourceName`, `welcomePageId`, `welcomePageName`. No theme. | [DOC] | getcurrentappproperties reference page |
| Any | Reading the parent window URL for `flags=themeOption...`, or reading parent DOM (navbar colour, attributes). | Unsupported: "Directly accessing the Document Object Model (DOM) of any model-driven apps page isn't supported." | https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/supported-customizations — ms.date 2026-08-10 |
| Custom page | "Currently, custom pages don't use the modern theme." Theme is fixed to "the default blue theme of the Unified Interface"; "Explicit theme selecting is removed from custom page authoring experience." | [DOC] | modern-fluent-design FAQ 2; https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/design-page-for-model-app — ms.date 2026-08-10 |

Implications for the project:

- `isDarkTheme` reflects a state the platform does not officially offer. It returns true under the undocumented flag (community evidence: Diana Birkelbach, 2025-02-25, tests with the flag), but Microsoft documents no way for a user to reach that state. [COMMUNITY] https://dianabirkelbach.wordpress.com/2025/02/25/style-your-fluent-ui-9-pcfs-for-power-apps/
- The project's code-page theme cascade (`resolveCodePageTheme()`: localStorage, then URL flags, then navbar DOM luminance) relies on two unsupported inputs: the parent URL flag and the parent navbar DOM. The localStorage step is the only one that does not depend on host internals. This is a known, accepted position (memory entry of 2026-10-05), not a new finding.

---

## Q3. Modern theme overrides — confirmed brand-only

Source: https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/modern-theme-overrides — ms.date 2026-09-11, updated 2026-11-12. All [DOC].

- `CustomTheme` attributes: `basePaletteColor`, `lockPrimary`, `vibrancy`, `hueTorsion`, `font`, `logoWebResource`, `logoTooltip`, plus the 16 brand-ramp slot overrides (`darker70` … `primary` … `lighter80`).
- `AppHeaderColors` attributes: `background`, `foreground`, and hover / pressed / selected pairs. These apply to the app header only.
- What the custom theme changes: "the app header, hyperlinks, lookups, primary buttons, active tab indicators, row selection, and hover effects", and the font.
- Scope statement: "Modern themes currently support providing a custom theme for the entire app, overriding the app header colors, and setting a custom app logo. Other customizations like customizing the business process flow control aren't available."
- Not covered: "legacy grids, row summaries, focus view, and the sales pipeline."

The 16 slots are the Fluent brand ramp (accent colours). Page background, surface and text colours come from Fluent neutral tokens, which the XML cannot set. There is no light/dark switch and no dialog or surface attribute. [INFERRED] from the attribute list: a custom theme cannot produce a dark dialog frame. An app header can be made black (the doc shows one); nothing else can.

---

## Q4. `navigateTo` dialog options — title bar

Source: https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/xrm-navigation/navigateto — ms.date 2026-10-09, updated 2026-10-31. All [DOC] unless marked.

`navigationOptions` is exactly five fields:

| Field | Meaning |
|---|---|
| `target` | 1 inline, 2 dialog |
| `width` | number (px) or `{ value, unit: "%" | "px" }` |
| `height` | same |
| `position` | 1 centre, 2 far side |
| `title` | "The dialog title on top of the center or side dialog." |

- No `hideHeader`, `showHeader`, `chromeless`, theme or colour option exists.
- The `webresource` pageInput has `pageType`, `webresourceName`, `data` only. The `custom` pageInput has `pageType`, `name`, `entityName`, `recordId` only. Neither carries a presentation option.
- Custom page dialogs use the same five options (https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/navigate-to-custom-page-examples — ms.date 2026-10-29). The centred and side examples both pass `title`. A custom page is worse for dark mode than a web resource, because its content is also fixed to the light theme.
- New since October: `pageType: "generative"` (generative pages) is now a documented dialog target with a `returnValue`. It uses the same `navigationOptions`, so the same chrome.
- What happens when `title` is omitted (whether the header bar and close button still render, and what text shows) is not documented. [UNCONFIRMED] by docs. The project's observation is that the bar still renders.
- A web resource can draw its own header inside the iframe, but it cannot remove the platform one. The result is two headers. ADR-050 already handles this with `WizardShell` embedded plus `hideTitle` under platform chrome.
- Injecting CSS into the parent document to hide or recolour the header is unsupported (supported-customizations, ms.date 2026-08-10) and ADR-050 forbids it.
- The only documented header-off switch in the client API is `Xrm.App.sidePanes.createPane({ hideHeader: true })`: "Hides the header pane, including the title and close button." This is a non-modal side pane, not a dialog. https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/xrm-app/xrm-app-sidepanes/createpane — ms.date 2022-04-04.

---

## Q5. Known limitations and Microsoft's recommended pattern

Documented limitations:

- Dark mode and theme switching unsupported (web and mobile). [DOC] modern-fluent-design; mobile-new-look.
- Custom pages do not use the modern theme. [DOC] modern-fluent-design FAQ 2 (2026-10-21); mobile-new-look limitation 7 (2026-11-12).
- The custom-page known-issues page does not mention theming or dark mode at all. [DOC by absence] https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/model-app-page-issues — ms.date 2026-08-06.
- Some first-party areas ignore modern theming even in light mode (legacy grids, row summaries, focus view, sales pipeline). [DOC] modern-theme-overrides.
- Classic themes are not honoured by the modern look, and the modern look is mandatory since the April 2026 release. [DOC] modern-fluent-design.

Not documented anywhere (all [UNCONFIRMED] from Microsoft; community or in-project evidence only):

- Any statement about web resources or dialogs under dark mode. This follows from dark mode being unsupported: Microsoft documents no behaviour for it.
- Custom SVG icons with a fixed black fill disappear against the dark sitemap; choice-column colours that pass contrast in light mode fail in dark. [COMMUNITY] PnP blog posts, 2024.

Microsoft's guidance on in-app modals:

- Microsoft publishes no "in-app modal for dark mode" pattern. [UNCONFIRMED — none found]
- For custom UI in general, Microsoft says: "In general, use Power Apps component framework and custom pages to build configurable, reusable, and tighter external integrations." [DOC] https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/web-resources
- For a themed dialog inside a PCF, the documented route is a Fluent v9 `Dialog` re-wrapped in a `FluentProvider` carrying `context.fluentDesignLanguage.tokenTheme` (portal FAQ in fluent-modern-theming). This is the documented basis for the project's `SprkModal` in-app approach.
- The documented dialog APIs are `navigateTo` (target 2), `openAlertDialog`, `openConfirmDialog`, `openErrorDialog`. All render host chrome.

---

## Changes since the 2026-10-05 investigation

- No change to dark mode support. The "isn't supported at this time" sentence is still present on a page revised 2026-10-21.
- The header and navigation refresh (wave 2) is now generally available from build 2609.1, opt-in per app. It was preview in October.
- The Appearance tab in Personal settings is documented (preview, 2026-10-30). It holds display density only. Its existence makes a future theme setting plausible, but nothing is announced.
- PCF theming docs were revised 2026-09-28 to add display density through `tokenTheme` spacing tokens, with the instruction to re-read the theme on every `updateView`.
- `navigateTo` gained the `generative` page type; `navigationOptions` is unchanged.

## What a live probe would settle

1. Under `flags=themeOption%3Ddarkmode` on the current build, with the header and navigation refresh on and off: does the `navigateTo` dialog header render dark, for `webresource` and for `custom`?
2. With `title` omitted, does the header bar still render?
3. Does `position: 2` (side dialog) differ from `position: 1` in either respect?

## Things the main session may want to act on

- `docs/architecture/ui-dialog-shell-architecture.md` line 132 states "Power Platform MDA dark mode is controlled via URL flag" without saying the flag is undocumented and unsupported by Microsoft. ADR-050 says it correctly. Consider adding the qualifier there.
- `knowledge/fluent-ui-v9/docs/host-mda-modern-look.md` is a snapshot of modern-fluent-design that predates the wave 2 GA and the Appearance tab. It is still right on dark mode; it is stale on the rest.
- If Microsoft ships a real dark mode, `isDarkTheme` is the signal that will carry it. The project's localStorage-first cascade could then disagree with the host. Worth a note wherever the cascade is specified.

## Sources

Microsoft Learn (authoritative), dates as read 2026-11-29:

- https://learn.microsoft.com/en-us/power-apps/user/modern-fluent-design — 2026-10-21 (most authoritative for Q1 and Q5)
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/xrm-navigation/navigateto — 2026-10-09 (most authoritative for Q4)
- https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/modern-theme-overrides — 2026-09-11 (Q3)
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/reference/theming — 2026-09-28 (Q2)
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming — 2026-09-28
- https://learn.microsoft.com/en-us/power-apps/user/appearance-settings — 2026-10-30 (preview)
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/navigate-to-custom-page-examples — 2026-10-29
- https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/design-page-for-model-app — 2026-08-10
- https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/model-app-page-issues — 2026-08-06
- https://learn.microsoft.com/en-us/power-apps/mobile/mobile-new-look — 2026-11-12 (preview)
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/webpage-html-web-resources — 2026-08-10
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/supported-customizations — 2026-08-10
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/xrm-app/xrm-app-sidepanes/createpane — 2022-04-04
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/get-update-setting-value-using-code
- https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/app-properties — 2026-04-02 (updated 2026-11-14)
- https://learn.microsoft.com/en-us/power-platform/release-plan/2026wave1/power-apps/ — updated 2026-08-27

Community (used only where Learn is silent):

- https://pnp.github.io/blog/post/preparing-for-dark-mode-model-driven-app-choices — 2024-03-11
- https://pnp.github.io/blog/post/preparing-for-dark-mode-model-driven-app-icons — 2024-02-16
- https://github.com/junterpfe/Dataverse-Dark-Mode
- https://dianabirkelbach.wordpress.com/2025/02/25/style-your-fluent-ui-9-pcfs-for-power-apps/ — 2025-02-25
- https://arunpotti.com/2024/04/03/dark-mode-in-microsoft-power-apps/ — 2024-04-03
- https://community.powerplatform.com/forums/thread/details/?threadid=2e811c93-4a3d-4021-8733-0fb5427f5cc3 (undated; contains the unsupported "now supported" claim)

Project files consulted:

- `C:\code_files\spaarke-worktrees\confident-yonath-8d87df\.claude\adr\ADR-050-canonical-modal-shell.md`
- `C:\code_files\spaarke-worktrees\confident-yonath-8d87df\docs\architecture\ui-dialog-shell-architecture.md`
- `C:\code_files\spaarke-worktrees\confident-yonath-8d87df\docs\standards\MODAL-DECISION-CRITERIA.md`
- `C:\code_files\spaarke-worktrees\confident-yonath-8d87df\knowledge\fluent-ui-v9\docs\host-mda-modern-look.md`
- `C:\code_files\spaarke-worktrees\confident-yonath-8d87df\.claude\agent-memory\researcher\navigateto-dialog-chrome-dark-mode-2026-10-05.md`

Could not be read: releaseplans.microsoft.com (client-rendered); serversys.com unofficial guide (HTTP 403).
