---
name: navigateto-dialog-chrome-dark-mode-2026-10-05
description: navigateTo target:2 dialog title bar is host chrome; no hide option; MDA has no supported dark mode (re-verified 2026-11-29); PCF isDarkTheme is the only supported theme signal
metadata:
  type: reference
---

## 2026-11-29: Re-verification — MDA dark mode + navigateTo dialog frame
**Question**: Is MDA dark mode supported now, is `themeOption=darkmode` formalised, and can the navigateTo dialog frame (webresource / custom) render dark?
**Findings**: Unchanged. modern-fluent-design (ms.date 2026-10-21) still says "Switching themes or enabling dark mode isn't supported at this time"; `themeOption`/`darkmode` appears on no Learn page (gh code search of MicrosoftDocs: zero relevant hits). navigateTo `navigationOptions` is still the same 5 fields (ms.date 2026-10-09); only addition is `pageType:"generative"`. New context: wave 2 header/nav refresh is GA from build 2609.1 (opt-in); Personal settings > Appearance tab exists (preview, 2026-10-30) but holds display density ONLY. Supported theme detection = PCF `context.fluentDesignLanguage.isDarkTheme`/`tokenTheme` only (re-read each updateView); web resources get no theme API and no `flags` param; custom pages are fixed to the light default theme. Modern theme XML = brand ramp + font + logo + app-header colours, no neutral/surface tokens.
**Sources**:
- https://learn.microsoft.com/en-us/power-apps/user/modern-fluent-design
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/xrm-navigation/navigateto
- https://learn.microsoft.com/en-us/power-apps/user/appearance-settings
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/reference/theming
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/webpage-html-web-resources
- https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/design-page-for-model-app
- https://github.com/junterpfe/Dataverse-Dark-Mode (community: flag is per-URL/session; custom pages stay light)
**Open questions**: still no live probe of whether the flag darkens the dialog header on the current build, or what renders when `title` is omitted. releaseplans.microsoft.com is client-rendered and unreadable by curl; no 2026wave2 release-plan page exists on Learn (404) — a dark-mode roadmap item can't be ruled out. Lookup tip: page dates come from `<meta name="ms.date">` via curl, the Learn MCP fetch omits them.

## 2026-10-05: navigateTo dialog "white header" vs dark mode
**Question**: Can the title bar/close button of `Xrm.Navigation.navigateTo` target:2 dialogs (web resource / custom page) be themed dark or hidden?
**Findings**: navigationOptions is exactly 5 fields: target, width, height, position, title — no hideHeader/showHeader. The title bar is host (UCI) chrome rendered from `title`; the doc does not literally say "outside the iframe" (inferred). Modern theme XML (CustomTheme/AppHeaderColors) has no dark mode and themes the app header + accent slots only. Spaarke's MDA dark mode is the UNDOCUMENTED `flags=themeOption%3Ddarkmode` URL flag (ThemeEnforcer PCF, docs/architecture/ui-dialog-shell-architecture.md) — so dialog chrome staying white is a gap in an unsupported flag, not something fixable via API. `Xrm.App.sidePanes.createPane({hideHeader:true})` is the only documented header-off switch (non-modal). Host DOM access is unsupported (supported-customizations, 2026-08-10), yet Spaarke already reads `[data-id="navbar-container"]` via parent DOM (themeStorage.ts). Outcome: ADR-050 amended 2026-10-07 (D-26) — in-app `SprkModal` from React surfaces, navigateTo only from hostless ribbon scripts.
**Sources**:
- https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/modern-theme-overrides
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/xrm-app/xrm-app-sidepanes/createpane
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/supported-customizations
