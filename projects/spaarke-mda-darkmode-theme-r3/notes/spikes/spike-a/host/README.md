# Spike A host PCF (throwaway, not shipped)

Task 003 step 3. Control `Spaarke.Spike.SpikeAWizardHost` v0.0.1, solution `SpaarkeSpikeAWizardHost` (publisher prefix `sprk`). Skeleton copied from `src/client/pcf/MatterHeader` (manifest, host component, package.json, pcfconfig, featureconfig, tsconfig, webpack config, Solution XML and `pack.ps1`); `eslint.config.mjs` copied from `src/client/pcf/` (MatterHeader inherits it from there).

## What it does

- `control/SpikeAWizardHost.tsx` (V1, the shipped spike build): mounts the shared `InAppWizardHost` inside a `FluentProvider` whose theme comes from `resolveThemeWithUserPreference` / `setupThemeListener` (`dist/utils/themeStorage`), as MatterHeaderHost does. Mounting `InAppWizardHost` registers it through `registerInAppWizardHost`, exactly as the Console's `ThreePaneShell` does. `uiScale` comes from `dist/hooks/useUiScale`. The host mounts only after `@spaarke/auth` is initialised (`authInit.ts`, copied from SemanticSearchControl; env vars first through `getApiBaseUrl` / `resolveSignInIdentity` from `src/client/pcf/shared/utils/environmentVariables.ts`, imported read-only; BFF base URL host only).
- Hand-off (research-q1-q6.md section 2.2, path e3): the manifest declares `<event name="sprkOpenerReady">`. `index.ts` raises `context.events.sprkOpenerReady({ open })` in `init` and again on every `updateView` (idempotent; the brief asked for init and re-init, and updateView is added because whether the form OnLoad handler is attached before `init` runs is undocumented). `open(name, data)` returns `false` when the host cannot open `name` now (`canOpenInApp`), else the promise from `navigateToWebResourceSurfaceAsync`, which settles when the in-app wizard closes.
- Probe only, not the design: `init` sets `window.__sprkSpikeAMarker = Date.now()` and logs `window === window.top`.
- `control/SpikeAWizardHostV2.tsx` (V2): size baseline only. Imports `CreateEventWizard` alone (SprkModal comes in through it: non-embedded `CreateEventWizard` renders `WizardShell` inside `SprkModal`) plus the Xrm adapters InAppWizardHost builds for the event branch, with its own one-wizard opener. To build it, change the import in `control/index.ts` from `./SpikeAWizardHost` to `./SpikeAWizardHostV2`.

## Build

```
npm install --legacy-peer-deps --no-audit --no-fund
npm run build:prod
pwsh Solution/pack.ps1            # build:prod + copy + zip into Solution/bin/
```

`node_modules/`, `out/`, `Solution/Controls/` and `Solution/bin/` are gitignored here. The `prebuild:prod` hook runs `ensure-dist-fresh.js`, which rebuilt the gitignored `src/client/shared/Spaarke.UI.Components/dist/` once (stale against `src/`); no tracked file changed.

Fix needed against the MatterHeader copy: `ajv ^8.20.0` must stay in devDependencies (without it webpack fails with `Cannot find module 'ajv/dist/compile/codegen'`), and `pack.ps1` builds the zip path from `$PSScriptRoot` (the original's relative `bin\...` path resolves against the process cwd in `[System.IO.Compression.ZipFile]::Open`, so it only works when started from the Solution folder).

## Q3 sizes (`npm run build:prod`, 2026-12-03)

| Build | bundle.js bytes | MiB | vs 5 MB |
|---|---|---|---|
| V1: host importing `InAppWizardHost` (kept) | 1,321,621 | 1.26 | under (26%) |
| V2: host importing `CreateEventWizard` only | 1,009,285 | 0.96 | under (20%) |
| MatterHeader 1.0.24, current (`out/` present, built 2026-12-01; same size as the committed `Solution/Controls` bundle, so not rebuilt) | 69,190 | 0.07 | under |
| MatterHeader variant estimate (MatterHeader + V1 host; upper bound, shared modules counted twice) | ≤ 1,390,811 | ≤ 1.33 | under (≤ 28%) |

V1 is under 5 MB, so V1 stays the shipped spike. InAppWizardHost costs about 312 KB over CreateEventWizard alone (all the other in-app wizards).

Bundle checks (V1): React, ReactDOM and Fluent are externals (`Reactv16`, `ReactDOMv16`, `FluentUIReactv940`). The only React code in the bundle is React 16.14's own `jsx-runtime` shim, pulled in by the `react/jsx-runtime` alias (same alias as SemanticSearchControl and CommunicationActions). No React 19 marker (`react.transitional.element`: 0). The two `createRoot` hits are tabster's own method, not `react-dom/client`. `pdfjs` / `mammoth`: 0, so no stub is needed with `dist/` deep paths.

Build warnings: only webpack's three size recommendations (244 KiB). No React or Fluent version warning from webpack or ESLint. The shared library compiles against `@fluentui/react-components` 9.68.0 while the platform library is 9.46.2; the build does not check that, so it stays a runtime question for step 8.

## Solution zip

`Solution/bin/SpaarkeSpikeAWizardHost_v0.0.1.0.zip` (solution.xml, customizations.xml, [Content_Types].xml, Controls/sprk_Spaarke.Spike.SpikeAWizardHost/{bundle.js, ControlManifest.xml, styles.css}). Its bundle.js is the V1 build (SHA-256 `8222194d02fd3d5ec0d1df055de50d66646ba44cec990692204c8c5279a4b68e`). Not imported: importing it is owner go 1 (step 5).
