# Spike A — Q2 desk review: React 16.14 API gaps on the Create Event path (step 1)

Date: 2026-12-03. Read-only scan of `src/client/shared/Spaarke.UI.Components/src` (paths below relative to it). Partial walk: Create Event branch of `InAppWizardHost`, `CreateRecordWizard`, `WizardShell`, `SprkModal`, `AssociateToStep`, `DataverseLookupField`; `WizardFollowOns` and the `EmailComposer` UI were not read.

## Result

No React 17+/18/19-only API on the Create Event path: 0 uses of `useSyncExternalStore`, `useTransition`, `startTransition`, `useDeferredValue`, `useInsertionEffect`, `flushSync`, `React.use`, `useOptimistic`, `useActionState`, `useFormStatus`, `React.useId`, React 19 `<Context value>` providers, plain `ref` props or data Suspense. `WizardShell` uses `React.forwardRef` (valid on 16). `SprkModal` deliberately uses a module counter instead of `React.useId` (`SprkModal.tsx:44`).

Outside the path, not blocking: `createRoot` only in `utils/mountWizardPage.tsx:9,32` (code-page mount helper); `React.useId` only in `components/Worklist/WorklistLanePanel.tsx:100-101`. Fluent's own `useId` (React 16 fallback) in `EmailComposer/subcomponents/InternalOnlySwitch.tsx:16,110`, `SprkChat.tsx`, `SearchFilters/*`.

## Open for the live run (step 8)

- **Fluent version gap.** The shared lib builds against `@fluentui/react-components` 9.68.0 (`package.json:56`); the platform library is 9.46.2. `SprkModal` imports `useActivateModal` from `@fluentui/react-tabster` (`SprkModal.tsx:12`). Whether the path runs on 9.46.2 is the Q2 runtime question; other PCFs already pin 9.68.0 with `react ^16.14.0` (e.g. `CommunicationActions/package.json`).
- **Import route.** `pcf-safe.ts` exports `SprkModal` (`:33-39`) but not `InAppWizardHost`, `CreateEventWizard` or `WizardShell`; the spike imports them by `dist/` deep path (allowed, `src/client/pcf/CLAUDE.md`). No PCF renders a wizard today.
- **Bundle size (Q3).** `InAppWizardHost.tsx:47-76` imports every in-app wizard (matter, project, event, to do, work assignment, summarize files, invoice) and the Xrm email compose handlers; `mammoth` and `pdfjs-dist` may come in through summarize/upload. A host that imports `CreateEventWizard` alone is the size baseline to compare.

Q2 desk verdict: no blocker found; runtime confirmation needed (versions + console under platform React 16.14 / Fluent 9.46.2).
