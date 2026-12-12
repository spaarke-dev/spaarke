/**
 * Communication Reconciliation Code Page entry point
 * (email-communication-intelligence-r2 task 062, Pillar E).
 *
 * Mirrors `src/solutions/EmailPage/src/main.tsx`: `createRoot` + host
 * `FluentProvider` + `AppErrorBoundary` + the shared `useCodePageBootstrap`
 * from `@spaarke/ui-components` (theme listener, Navigator side pane and the
 * async auth bootstrap: `resolveRuntimeConfig` → `setRuntimeConfig` →
 * `ensureAuthInitialized`, #3052). This is mount #1 of the dual-mount Pillar E
 * reconciliation surface — mount #2 is the SpaarkeAi `communications-reconciliation`
 * workspace widget (`ReconciliationWorkspaceWidget.tsx`). BOTH mounts render the
 * SAME shared `ReconciliationWorkspace` from `@spaarke/communication-components`
 * unchanged (dual-mount parity); this file's only job is to bootstrap auth/theme
 * and supply the host-specific (Xrm-backed) adapters `ReconciliationWorkspace`
 * expects as props (ADR-012 — the shared component stays Xrm-agnostic).
 *
 * Host adapters: the Xrm-backed client, `resolveReview(row)` (the reused ADR-024 single write path, with the BFF re-file),
 * `resolveRegarding(row)` (the NFR-10 gate) and the "New record" chooser hand-off come from
 * `useXrmReconciliationHostProps` (`@spaarke/communication-components`), the same wiring the SpaarkeAi widget uses (#3099).
 * This file supplies what differs per host:
 *   - `webApi` — the lazy `Xrm.WebApi` bridge, `createXrmWebApi` (`EmailWorkspaceWebApi = IResolverWriteContext['webApi'] &
 *     IPolymorphicPickerWebApi`).
 *   - `authenticatedFetch` — from `services/authInit` (ADR-028); threaded into
 *     the browse reader's `.eml` render + the Fields/Tasks tabs' queue-feed and
 *     apply/dismiss BFF calls. No raw Bearer.
 *   - `bffBaseUrl` — the runtime-config getter, read lazily.
 *
 * `configId` is intentionally NOT passed — `ReconciliationGrid` defaults to its
 * `NEEDS_REVIEW_CONFIG_ID` placeholder, which task 059 seeds + sets. Fail-closed
 * (NFR-07): the workspace mounts only after the auth bootstrap resolves; on
 * failure it shows a retry state.
 *
 * Web resource: sprk_communicationreconciliation (see package.json build rename).
 */

import * as React from 'react';
import { createRoot } from 'react-dom/client';
import { FluentProvider, Spinner, Text, Button, makeStyles, tokens } from '@fluentui/react-components';
import {
  AppErrorBoundary,
  CodePageThemeBarFrame,
  CreateRecordChooserModal,
  useCodePageBootstrap,
} from '@spaarke/ui-components';
import {
  ReconciliationWorkspace,
  RECONCILIATION_VIEWS,
  useXrmReconciliationHostProps,
  createXrmWebApi,
} from '@spaarke/communication-components';
import { setRuntimeConfig, getBffBaseUrl } from './config/runtimeConfig';
import { ensureAuthInitialized, authenticatedFetch } from './services/authInit';

const useStyles = makeStyles({
  centered: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    height: '100%',
    width: '100%',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalXXL,
    boxSizing: 'border-box',
  },
});

// Row → review props and row → confirmed regarding live in `@spaarke/communication-components` (UAT Fix #6) and reach this
// page through `useXrmReconciliationHostProps`; the lazy `Xrm.WebApi` bridge is `createXrmWebApi` from the same package (#3052).

/** Loading state shown while the auth bootstrap resolves config + MSAL init. */
const ReconciliationLoading: React.FC = () => {
  const s = useStyles();
  return (
    <div className={s.centered} data-testid="reconciliation-page-loading">
      <Spinner size="large" label="Loading Reconciliation…" />
    </div>
  );
};
ReconciliationLoading.displayName = 'ReconciliationLoading';

/**
 * Fail-closed error state (NFR-07). Rendered instead of `ReconciliationWorkspace`
 * when the auth bootstrap rejects — e.g. no resolvable auth context.
 */
const ReconciliationAuthError: React.FC<{ onRetry: () => void }> = ({ onRetry }) => {
  const s = useStyles();
  return (
    <div className={s.centered} data-testid="reconciliation-page-auth-error">
      <Text weight="semibold" size={500}>
        Unable to load Reconciliation
      </Text>
      <Text>Sign-in could not be verified for this session. Retry, or reopen this page from Spaarke navigation.</Text>
      <Button appearance="primary" onClick={onRetry}>
        Retry
      </Button>
    </div>
  );
};
ReconciliationAuthError.displayName = 'ReconciliationAuthError';

function Root() {
  // Theme listener, global Navigator side pane (spaarke-side-pane-navigation-history-r1: modern UCI has no global app-load
  // hook, so every code-page host registers it) and the fail-closed auth bootstrap with its retry (NFR-07), shared with
  // every other code page (#3052). The page's own runtime-config store and auth initializer are passed in.
  const {
    theme,
    ready,
    bootstrapError,
    retry: handleRetry,
  } = useCodePageBootstrap({
    label: 'CommunicationReconciliation',
    registerNavigator: true,
    setRuntimeConfig,
    ensureAuthInitialized,
  });

  // Host-specific adapter: the lazy Xrm.WebApi bridge. The Xrm-backed client, review / regarding wiring and the
  // "New record" chooser hand-off come from the shared hook (#3099; ADR-012 — the shared component stays Xrm-agnostic).
  const webApi = React.useMemo(() => createXrmWebApi('Reconciliation'), []);
  // UAT Fix #3: association-confirm no longer remounts the workspace (which closed the
  // browse shell). ReconciliationWorkspace now refreshes the confirmed row in-place
  // (targeted re-fetch via `dataverseClient`), so the host callback is a no-op — kept only
  // to satisfy the review/workspace `onAssociationsChanged` contract.
  const handleAssociationsChanged = React.useCallback(() => {}, []);
  // The BFF base URL is passed as the getter, not called: the hook's `resolveReview` memo runs on the first render,
  // before the auth bootstrap sets the runtime config, and calling it then throws and blanks the page (owner UAT 2026-10-11).
  // No `chatSession`: the code page has no AiSessionProvider, so the hook keeps an ephemeral chat session for the E1c hand-off.
  const { workspaceProps, chooserProps } = useXrmReconciliationHostProps({
    authenticatedFetch,
    bffBaseUrl: getBffBaseUrl,
    onAssociationsChanged: handleAssociationsChanged,
    webApi,
  });

  let body: React.ReactNode;
  if (bootstrapError) {
    body = <ReconciliationAuthError onRetry={handleRetry} />;
  } else if (!ready) {
    body = <ReconciliationLoading />;
  } else {
    body = (
      // configId omitted → ReconciliationGrid uses its NEEDS_REVIEW_CONFIG_ID
      // placeholder (task 059 seeds the real gridconfiguration record + sets it).
      <>
        <ReconciliationWorkspace
          views={RECONCILIATION_VIEWS}
          {...workspaceProps}
        />
        <CreateRecordChooserModal {...chooserProps} bffBaseUrl={getBffBaseUrl() ?? ''} />
      </>
    );
  }

  // FR-19: this page runs full page only. Its sitemap entry (sprk_communicationreconciliation) is the sole launch
  // path: the Console widget mounts the shared workspace itself, and no navigateTo caller opens this web resource.
  return (
    <FluentProvider theme={theme} style={{ height: '100%' }}>
      <AppErrorBoundary surfaceName="Reconciliation">
        <CodePageThemeBarFrame>{body}</CodePageThemeBarFrame>
      </AppErrorBoundary>
    </FluentProvider>
  );
}

const rootElement = document.getElementById('root');
if (rootElement) {
  createRoot(rootElement).render(
    <React.StrictMode>
      <Root />
    </React.StrictMode>
  );
} else {
  // eslint-disable-next-line no-console
  console.error('[CommunicationReconciliation] Root element not found');
}
