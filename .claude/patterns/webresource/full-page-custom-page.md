# Full-Page Custom Page

> **Last Reviewed**: 2026-04-05
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: Verified

## When
Building a full navigation page or side pane hosted in a Dataverse Model-Driven App, deployed as a single self-contained HTML web resource. Use PCF instead if the UI is embedded in a form (field, subgrid, tab).

## Read These Files
1. `src/solutions/vite.wizard.shared.ts` — the shared code-page Vite factory (`createCodePageViteConfig`): `viteSingleFile`, `assetsInlineLimit`, `manualChunks: undefined`; `src/solutions/EventsPage/vite.config.ts` shows a page calling it (#3052)
2. `src/solutions/EventsPage/src/main.tsx` — React 18 `createRoot` entry point
3. `src/solutions/EventsPage/src/App.tsx` — `FluentProvider` + theme wiring skeleton
4. `src/solutions/EventsPage/src/providers/ThemeProvider.ts` — `resolveTheme()` + `setupThemeListener()` (copy for new pages)
5. `src/solutions/EventsPage/index.html` — CSS reset: `html, body, #root { margin:0; height:100%; overflow:hidden }`
6. `.claude/patterns/auth/spaarke-sso-binding.md` — Spaarke Auth v2 bootstrap (INV-1..INV-8 + `initAuth()` + `useAuth()` + `authenticatedFetch` per [ADR-028](../../adr/ADR-028-spaarke-auth-architecture.md))

## Constraints
- **ADR-006**: Full-page surfaces MUST be Code Pages; PCF platform injects React 16 — `createRoot` and `useId()` fail at runtime
- **ADR-021**: All UI must use Fluent UI v9; use theme tokens, not hard-coded colors
- **ADR-022**: Code Pages bundle React 18 themselves; never rely on platform-provided React
- **ADR-026**: Single self-contained HTML output required; no code splitting, no separate asset files

## Key Rules
- `viteSingleFile()` + `assetsInlineLimit: 100000000` + `manualChunks: undefined` are all mandatory for single-file output; build through `createCodePageViteConfig` (which sets them) rather than copying a standalone config
- Never use React Router — client-side routing has no meaning inside Dataverse
- Always guard Xrm access: `const xrm = getXrm(); if (!xrm) return;` — code also runs in dev server
- BFF-calling pages MUST call `await initAuth({...})` from `@spaarke/auth` before `createRoot`; consume tokens via `useAuth()` (React) or `authenticatedFetch` (non-React). NEVER use module-level `getMsalClientId()` calls or add `accessToken: string` props (v2 contract per ADR-028)
