/**
 * Communication Reconciliation Code Page entry point
 * (email-communication-intelligence-r2 task 062, Pillar E).
 *
 * Mirrors `src/solutions/EmailPage/src/main.tsx`: `createRoot` + host
 * `FluentProvider` (theme via `resolveCodePageTheme` /
 * `setupCodePageThemeListener`) + `AppErrorBoundary` + an async
 * `bootstrapAuth()` (`resolveRuntimeConfig` → `setRuntimeConfig` →
 * `ensureAuthInitialized`). This is mount #1 of the dual-mount Pillar E
 * reconciliation surface — mount #2 is the SpaarkeAi `communications-reconciliation`
 * workspace widget (`ReconciliationWorkspaceWidget.tsx`). BOTH mounts render the
 * SAME shared `ReconciliationWorkspace` from `@spaarke/communication-components`
 * unchanged (dual-mount parity); this file's only job is to bootstrap auth/theme
 * and supply the host-specific (Xrm-backed) adapters `ReconciliationWorkspace`
 * expects as props (ADR-012 — the shared component stays Xrm-agnostic).
 *
 * Host adapters resolved here:
 *   - `dataverseClient` — `XrmDataverseClient` (ADR-012), the real client the
 *     embedded reconciliation grid uses within the authenticated MDA session.
 *   - `authenticatedFetch` — from `services/authInit` (ADR-028); threaded into
 *     the browse reader's `.eml` render + the Fields/Tasks tabs' queue-feed and
 *     apply/dismiss BFF calls. No raw Bearer.
 *   - `resolveReview(row)` — the row's `EmailConnectionsReview` props (the reused
 *     ADR-024 single write path), built exactly like `EmailWorkspace`'s inline
 *     `EmailConnectionsReview` wiring: an Xrm.WebApi-backed `writeContext` +
 *     `pickerWebApi` (`EmailWorkspaceWebApi = IResolverWriteContext['webApi'] &
 *     IPolymorphicPickerWebApi`).
 *   - `resolveRegarding(row)` — the row's CONFIRMED regarding (NFR-10 gate),
 *     derived by the SHIPPED pure `derivePrimaryReview` over the row's
 *     `sprk_associationprovenance` + `sprk_associationstatus` + denorm regarding
 *     fields (no bespoke fetch — the same reducer the resolver uses).
 *
 * `configId` is intentionally NOT passed — `ReconciliationGrid` defaults to its
 * `NEEDS_REVIEW_CONFIG_ID` placeholder, which task 059 seeds + sets. Fail-closed
 * (NFR-07): the workspace mounts only after `bootstrapAuth()` resolves; on
 * failure it shows a retry state.
 *
 * Web resource: sprk_communicationreconciliation (see package.json build rename).
 */

import * as React from 'react';
import { createRoot } from 'react-dom/client';
import { FluentProvider, Spinner, Text, Button, makeStyles, tokens } from '@fluentui/react-components';
import {
  resolveCodePageTheme,
  setupCodePageThemeListener,
  AppErrorBoundary,
  AppInsightsService,
  XrmDataverseClient,
  getXrm,
  ensureNavigatorSidePane,
  ThemeToggle,
  CreateRecordChooserModal,
  type ChooserFileArgs,
} from '@spaarke/ui-components';
import { resolveRuntimeConfig, getAuthProvider, getTelemetryConnectionString } from '@spaarke/auth';
import {
  ReconciliationWorkspace,
  RECONCILIATION_VIEWS,
  buildResolveReview,
  bffRefile,
  bffAssociationStatus,
  resolveRegarding,
  type EmailWorkspaceWebApi,
  type CreatedRecordRef,
  type EmlSource,
} from '@spaarke/communication-components';
import { setRuntimeConfig, getBffBaseUrl } from './config/runtimeConfig';
import { ensureAuthInitialized, authenticatedFetch } from './services/authInit';

const PRIMARY_ID_FIELD = 'sprk_communicationid';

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
  // FR-19 (spaarke-mda-darkmode-theme-r3): a slim right-aligned strip holds the Light/Dark toggle.
  page: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
  },
  themeBar: {
    display: 'flex',
    justifyContent: 'flex-end',
    alignItems: 'center',
    flexShrink: 0,
    paddingInline: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalXXS,
  },
  pageContent: {
    flexGrow: 1,
    minHeight: 0,
    overflow: 'hidden',
  },
});

/** Read a string field off an untyped grid row. */
function str(record: Record<string, unknown>, field: string): string | null {
  const v = record[field];
  return typeof v === 'string' ? v : v == null ? null : String(v);
}

/**
 * Builds the `EmailWorkspaceWebApi` bridge from `Xrm.WebApi` — lazily resolved
 * at call time (mirrors EmailPage's `buildXrmWebApi`) so construction never
 * throws even before Xrm is available; only individual calls do, if Xrm truly
 * never becomes available. This single object satisfies BOTH
 * `IResolverWriteContext['webApi']` (the additive regarding write) AND
 * `IPolymorphicPickerWebApi` (the embedded "Change / Link another" picker).
 */
function buildXrmWebApi(): EmailWorkspaceWebApi {
  function requireXrmWebApi() {
    const xrm = getXrm();
    if (!xrm?.WebApi) {
      throw new Error(
        'Xrm.WebApi is not available. The Reconciliation code page requires a Dataverse-hosted context.'
      );
    }
    return xrm.WebApi;
  }

  return {
    retrieveMultipleRecords: (entityLogicalName: string, query?: string, maxPageSize?: number) =>
      requireXrmWebApi().retrieveMultipleRecords(entityLogicalName, query, maxPageSize),
    retrieveRecord: (entityLogicalName: string, id: string, options?: string) =>
      requireXrmWebApi().retrieveRecord(entityLogicalName, id, options),
    updateRecord: (entityLogicalName: string, id: string, data: Record<string, unknown>) =>
      requireXrmWebApi().updateRecord(entityLogicalName, id, data),
  };
}

// `buildResolveReview` (row → EmailConnectionsReview props, ADR-024 write path) and
// `resolveRegarding` (row → confirmed ReconcileRegarding | null, NFR-10 gate) were
// extracted to `@spaarke/communication-components` (UAT Fix #6) so this code page, the
// SpaarkeAi widget, AND the LegalWorkspace `reconciliation` section share ONE copy.
// Imported above; only the host-specific `buildXrmWebApi` bridge stays here.

/**
 * Bootstrap auth (config + MSAL + tenant ID). `ReconciliationWorkspace` waits on
 * this promise before mounting (see `Root`) so no reconcile content renders
 * without a resolved auth context (NFR-07).
 */
async function bootstrapAuth(): Promise<void> {
  const config = await resolveRuntimeConfig();
  // Application Insights, so AppErrorBoundary.componentDidCatch routes errors to the
  // "Failures" pane via reportClientError(). #1537: the connection string is THIS
  // environment's, from the BFF at runtime (cached) — never a build-time key. Not
  // awaited and never rejects: a failed lookup means telemetry off, not a broken page.
  void AppInsightsService.initializeFromRuntime(() => getTelemetryConnectionString(config.bffBaseUrl));
  setRuntimeConfig(config);
  await ensureAuthInitialized();

  if (!config.tenantId) {
    const tenantId = await getAuthProvider().getTenantId();
    if (tenantId) {
      setRuntimeConfig({ ...config, tenantId });
    }
  }
}

/** Loading state shown while `bootstrapAuth()` resolves config + MSAL init. */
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
 * when `bootstrapAuth()` rejects — e.g. no resolvable auth context.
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
  const s = useStyles();
  const [theme, setTheme] = React.useState(resolveCodePageTheme);
  const [ready, setReady] = React.useState(false);
  const [bootstrapError, setBootstrapError] = React.useState<unknown>(null);
  const [attempt, setAttempt] = React.useState(0);

  React.useEffect(() => {
    return setupCodePageThemeListener(() => setTheme(resolveCodePageTheme()));
  }, []);

  // Global Navigator side pane (spaarke-side-pane-navigation-history-r1):
  // register the app-level Navigator pane on mount so it docks whenever a user
  // lands on this code page (modern UCI has no global app-load hook, so every
  // code-page host registers it). Idempotent + never throws — the shared
  // ensureNavigatorSidePane() no-ops if the pane already exists.
  React.useEffect(() => {
    ensureNavigatorSidePane();
  }, []);

  React.useEffect(() => {
    let cancelled = false;
    setBootstrapError(null);
    setReady(false);
    bootstrapAuth()
      .then(() => {
        if (!cancelled) setReady(true);
      })
      .catch(err => {
        console.warn('[CommunicationReconciliation] Auth bootstrap failed — workspace unavailable:', err);
        if (!cancelled) setBootstrapError(err);
      });
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt]);

  // Host-specific (Xrm-backed) adapters `ReconciliationWorkspace` expects as
  // props (ADR-012 — the shared component stays Xrm-agnostic; this mount
  // resolves the concrete implementations).
  const dataverseClient = React.useMemo(() => new XrmDataverseClient(), []);
  const webApi = React.useMemo(() => buildXrmWebApi(), []);
  // UAT Fix #3: association-confirm no longer remounts the workspace (which closed the
  // browse shell). ReconciliationWorkspace now refreshes the confirmed row in-place
  // (targeted re-fetch via `dataverseClient`), so the host callback is a no-op — kept only
  // to satisfy the review/workspace `onAssociationsChanged` contract.
  const handleAssociationsChanged = React.useCallback(() => {}, []);
  const resolveReview = React.useMemo(
    // UAC-r2 task 147 r1 (owner round 28 item 1): regarding writes re-file through the BFF.
    // The getter is passed, not called: this memo runs on the first render, before bootstrapAuth() sets the runtime
    // config, and calling it then throws and blanks the page (owner UAT 2026-10-11).
    // Task 158 part 3c: the Confirm and Undo status changes go through the same route, from the same fetch and getter.
    () =>
      buildResolveReview(
        webApi,
        handleAssociationsChanged,
        bffRefile(authenticatedFetch, getBffBaseUrl),
        bffAssociationStatus(authenticatedFetch, getBffBaseUrl)
      ),
    [webApi, handleAssociationsChanged]
  );

  // ── Task 064 (E1b/E1c): "New record" → full Quick Start menu → confirmable candidate ──
  // Mounts the SHARED CreateRecordChooserModal (relocated to @spaarke/ui-components in task
  // 064 Option C, so this standalone code page gets the full menu with no ai-widgets dep).
  const [chooserOpen, setChooserOpen] = React.useState(false);
  const [chooserFileArgs, setChooserFileArgs] = React.useState<ChooserFileArgs | undefined>(undefined);
  const chooserResolveRef = React.useRef<((ref: CreatedRecordRef | null) => void) | null>(null);
  // Ephemeral chat session for the E1c .eml hand-off (the code page has no AiSessionProvider).
  const sessionIdRef = React.useRef<string | null>(null);

  // E1c: materialize the reconciled email's archived .eml into a chat session so the launched
  // wizard opens pre-seeded. Best-effort (NFR-04): any failure → undefined (wizard opens un-seeded).
  const buildEmlFileArgs = React.useCallback(
    async (emlSource?: EmlSource): Promise<ChooserFileArgs | undefined> => {
      const idBody = emlSource?.communicationId
        ? { communicationId: emlSource.communicationId }
        : emlSource?.documentId
          ? { documentId: emlSource.documentId }
          : null;
      const bffBaseUrl = getBffBaseUrl();
      if (!idBody || !bffBaseUrl) return undefined;
      try {
        if (!sessionIdRef.current) {
          const created = await authenticatedFetch(`${bffBaseUrl}/api/ai/chat/sessions`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({}),
          });
          if (!created.ok) return undefined;
          sessionIdRef.current = ((await created.json()) as { sessionId?: string }).sessionId ?? null;
        }
        const sid = sessionIdRef.current;
        if (!sid) return undefined;
        const res = await authenticatedFetch(
          `${bffBaseUrl}/api/ai/chat/sessions/${encodeURIComponent(sid)}/documents/from-document`,
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(idBody),
          }
        );
        if (!res.ok) return undefined;
        const { fileId, fileName } = (await res.json()) as { fileId: string; fileName: string };
        return {
          fileIds: [fileId],
          source: { sessionId: sid },
          provenance: { sourceFiles: fileName ? [fileName] : [] },
        };
      } catch {
        return undefined;
      }
    },
    []
  );

  const onLaunchCreateRecord = React.useCallback(
    async (ctx: { emlSource?: EmlSource }): Promise<CreatedRecordRef | null> => {
      const fileArgs = await buildEmlFileArgs(ctx.emlSource);
      return new Promise<CreatedRecordRef | null>(resolve => {
        chooserResolveRef.current = resolve;
        setChooserFileArgs(fileArgs);
        setChooserOpen(true);
      });
    },
    [buildEmlFileArgs]
  );

  // Pass the row's sprk_communicationid — the BFF resolves its archived .eml server-side (E1c).
  const resolveEmlSource = React.useCallback((record: Record<string, unknown>): EmlSource | undefined => {
    const communicationId = str(record, PRIMARY_ID_FIELD);
    return communicationId ? { communicationId } : undefined;
  }, []);

  const handleChooserResult = React.useCallback((ref: CreatedRecordRef | null): void => {
    chooserResolveRef.current?.(ref);
    chooserResolveRef.current = null;
    setChooserOpen(false);
  }, []);
  const handleChooserClose = React.useCallback((): void => setChooserOpen(false), []);

  const handleRetry = React.useCallback(() => setAttempt(n => n + 1), []);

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
          dataverseClient={dataverseClient}
          authenticatedFetch={authenticatedFetch}
          resolveReview={resolveReview}
          resolveRegarding={resolveRegarding}
          onAssociationsChanged={handleAssociationsChanged}
          onLaunchCreateRecord={onLaunchCreateRecord}
          resolveEmlSource={resolveEmlSource}
        />
        <CreateRecordChooserModal
          open={chooserOpen}
          bffBaseUrl={getBffBaseUrl() ?? ''}
          fileArgs={chooserFileArgs}
          onResult={handleChooserResult}
          onClose={handleChooserClose}
        />
      </>
    );
  }

  // FR-19: this page runs full page only. Its sitemap entry (sprk_communicationreconciliation) is the sole launch
  // path: the Console widget mounts the shared workspace itself, and no navigateTo caller opens this web resource.
  return (
    <FluentProvider theme={theme} style={{ height: '100%' }}>
      <AppErrorBoundary surfaceName="Reconciliation">
        <div className={s.page}>
          <div className={s.themeBar}>
            <ThemeToggle />
          </div>
          <div className={s.pageContent}>{body}</div>
        </div>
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
