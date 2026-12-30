# Code Page Wizard Wrapper Pattern

> **Last Reviewed**: 2026-04-05
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: Verified

## When
Use when a shared wizard/dialog component from `@spaarke/ui-components` must be opened as a standalone Dataverse modal via `Xrm.Navigation.navigateTo`. Do NOT use when the component only renders inline within a PCF control.

## Read These Files
1. `src/solutions/CreateMatterWizard/src/main.tsx` — canonical wrapper: theme, params, service adapters, `open={true}` + `embedded={true}`
2. `src/solutions/CreateMatterWizard/vite.config.ts` — one call to the shared factory `createWizardViteConfig` (`src/solutions/vite.wizard.shared.ts`), which sets the resolve aliases for `@spaarke/ui-components`, `@spaarke/auth` and Fluent UI
3. `src/solutions/CreateMatterWizard/index.html` — CSS reset for Dataverse iframe context
4. `.claude/patterns/auth/spaarke-sso-binding.md` — Spaarke Auth v2 bootstrap (INV-1..INV-8 + `initAuth()` + `useAuth()` + `authenticatedFetch` per [ADR-028](../../adr/ADR-028-spaarke-auth-architecture.md)) + `.claude/patterns/auth/bff-url-normalization.md`

## Constraints
- **ADR-006**: Standalone dialog surfaces MUST be Code Pages, not PCF controls
- **ADR-012**: Deep-import from `@spaarke/ui-components` (not barrel) to avoid Lexical/RichTextEditor bloat
- **ADR-022**: Code Pages use React 18 `createRoot`; never share PCF's platform-provided React 16

## Key Rules
- Always pass `open={true}` and `embedded={true}` — Code Page is the dialog chrome
- Use `resolveCodePageTheme()` + `setupCodePageThemeListener()`, not PCF theme detection
- Call `navigationService.closeDialog()` for `onClose` — closes the Dataverse navigateTo modal
- Auth: wizard Code Pages MUST call `await initAuth({...})` from `@spaarke/auth` before rendering; consume tokens inside the tree via `useAuth()` (React hook) or `authenticatedFetch` from `@spaarke/auth`. NEVER `fetch.bind(window)` for BFF calls; NEVER snapshot the token into component state or pass `accessToken: string` as a prop (v2 contract per ADR-028)
- Build through the shared factory: its resolve aliases are mandatory — the build fails without them. Do not copy a standalone config
