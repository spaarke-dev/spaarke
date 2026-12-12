import React from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { HostAdapterFactory, isHostAdapterError } from '../adapters';
import type { HostType, IHostAdapter } from '../adapters';
import { authService, apiClient } from '../services';

/**
 * The taskpane mount both host entries (`outlook/taskpane/index.tsx`, `word/taskpane/index.tsx`) share: wait for
 * Office.js, initialize auth, configure the API client, create the host adapter through the factory, mount React,
 * and inject the build's version. Each entry passes its own adapter and extras (#3102; the two entries had grown
 * 86 lines of identical skeleton).
 *
 * What a host adds is a small seam, not a fork: {@link StartTaskpaneOptions.afterOfficeReady} (Word: ask for a wider
 * pane), {@link StartTaskpaneOptions.stubAuth} (Outlook: the browser test harness), {@link
 * StartTaskpaneOptions.renderApp} (what to mount, so a host can pass its own props) and {@link
 * StartTaskpaneOptions.afterMount} (Outlook: follow the selected email). Anything a host does that the other does not
 * stays in that host's entry.
 */

// Version information. Task 089 (round-3 note §5): the unified package's version, injected at build time by
// webpack.config.js (`UNIFIED_PACKAGE.VERSION` → `process.env.ADDIN_PACKAGE_VERSION`) — not a hand-maintained literal,
// which had drifted from the app package the admin uploads. 'unknown' only outside a webpack build (e.g. a unit test).
// Task 040 / FR-B0: BUILD_DATE's fallback is never user-visible in a build; webpack's DefinePlugin injects the real date.
const APP_VERSION = process.env.ADDIN_PACKAGE_VERSION || 'unknown';
const BUILD_DATE = process.env.BUILD_DATE || 'unknown';

// Configuration from environment or build-time injection
const CONFIG = {
  clientId: process.env.ADDIN_CLIENT_ID || '',
  tenantId: process.env.TENANT_ID || 'a221a95e-6abc-4434-aecc-e48338a1b2f2',
  bffApiClientId: process.env.BFF_API_CLIENT_ID || '1e40baad-e065-4aea-a8d4-4b7ab273458c',
  bffApiBaseUrl: process.env.BFF_API_BASE_URL || 'https://spaarke-bff-dev.azurewebsites.net',
  // OfficeNaaStrategy legacy-client fallback popup redirect (task 072 / FR-25).
  // Empty string lets AuthService fall back to `${origin}/auth-callback.html`.
  fallbackRedirectUri: process.env.FALLBACK_REDIRECT_URI || '',
};

/** What a host entry can do with the mounted pane. */
export interface TaskpaneMount {
  /** The unified app package's version (build-time injected). */
  readonly version: string;
  /** The build date (build-time injected). */
  readonly buildDate: string;
  /** Render into the pane's root, under `React.StrictMode`. Does nothing before the root exists. */
  render(node: React.ReactNode): void;
  /**
   * Create and initialize a NEW host adapter the same way the first one was (same host captured at Office-ready), e.g.
   * for a newly selected Outlook email. Rejects exactly as the first creation does.
   */
  createAdapter(): Promise<IHostAdapter>;
}

export interface StartTaskpaneOptions {
  /** The adapter registry key. */
  hostType: HostType;
  /** The shared adapter class for this host (`shared/adapters/OutlookAdapter`, `WordAdapter`). */
  adapter: new () => IHostAdapter;
  /**
   * The Office host `Office.onReady` reports for this pane; the factory is handed `hostType` only when they match.
   * A function, read only after Office.js is ready: if office.js failed to load, `Office` is undefined, and reading it
   * when the entry module loads would throw before the error pane could render.
   */
  officeHost(): Office.HostType;
  /** The element to mount for the first render. */
  renderApp(hostAdapter: IHostAdapter, mount: TaskpaneMount): React.ReactNode;
  /** Runs once Office.js is ready, before auth. Best effort is the host's business; a throw fails the start. */
  afterOfficeReady?(): void;
  /**
   * Browser test harness only. Return true when auth was replaced by a stub, which skips the real auth initialization.
   * Absent or false: auth initializes for real.
   */
  stubAuth?(): boolean;
  /** Runs once, after the first render. */
  afterMount?(mount: TaskpaneMount): void;
}

/**
 * Render an error message in the taskpane when initialization fails.
 */
function renderError(error: Error | string, stage: string) {
  const container = document.getElementById('root');
  if (!container) return;

  // Task 010 / FR-04: Stage 4 can reject with a typed `HostAdapterError` — a PLAIN OBJECT `{ code, message }`, not an
  // Error. Without this branch every factory failure (INVALID_HOST, API_NOT_AVAILABLE, unregistered host) rendered as
  // the literal string "[object Object]". (code-review W-1, 2026-09-09.)
  const errorMessage = isHostAdapterError(error)
    ? `${error.code}: ${error.message}`
    : error instanceof Error
      ? error.message
      : String(error);

  container.innerHTML = `
    <div style="padding: 20px; font-family: 'Segoe UI', sans-serif; height: 100%; box-sizing: border-box;">
      <h2 style="color: var(--colorPaletteRedForeground1); margin: 0 0 16px 0; font-size: 18px;">Initialization Error</h2>
      <p style="color: var(--colorNeutralForeground1); margin: 0 0 12px 0; font-size: 14px;">
        The add-in failed to initialize at stage: <strong>${stage}</strong>
      </p>
      <div style="background: var(--colorPaletteRedBackground1); border: 1px solid var(--colorPaletteRedForeground1); border-radius: 4px; padding: 12px; margin-bottom: 16px;">
        <code style="color: var(--colorPaletteRedForeground1); font-size: 12px; word-break: break-word;">${errorMessage}</code>
      </div>
      <details style="margin-top: 16px;">
        <summary style="cursor: pointer; color: var(--colorBrandForeground1); font-size: 14px;">Debug Info</summary>
        <pre style="background: var(--colorNeutralBackground3); padding: 12px; border-radius: 4px; font-size: 11px; overflow: auto; margin-top: 8px;">
Version: ${APP_VERSION}
Build: ${BUILD_DATE}
Client ID: ${CONFIG.clientId ? CONFIG.clientId.substring(0, 8) + '...' : 'NOT SET'}
Tenant ID: ${CONFIG.tenantId ? CONFIG.tenantId.substring(0, 8) + '...' : 'NOT SET'}
BFF API: ${CONFIG.bffApiBaseUrl}
Stage: ${stage}
        </pre>
      </details>
      <button onclick="location.reload()" style="margin-top: 16px; padding: 8px 16px; background: var(--colorBrandBackground); color: var(--colorNeutralForegroundOnBrand); border: none; border-radius: 4px; cursor: pointer; font-size: 14px;">
        Retry
      </button>
    </div>
  `;
}

async function init(options: StartTaskpaneOptions) {
  console.log('[Spaarke] Starting initialization...');
  console.log('[Spaarke] Config:', {
    clientId: CONFIG.clientId ? CONFIG.clientId.substring(0, 8) + '...' : 'NOT SET',
    tenantId: CONFIG.tenantId ? CONFIG.tenantId.substring(0, 8) + '...' : 'NOT SET',
    bffApiBaseUrl: CONFIG.bffApiBaseUrl,
  });

  // Stage 1: Wait for Office.js to be ready.
  // Task 010 option B (operator decision 2026-09-09): capture the host Office hands us HERE and pass it to the factory
  // at Stage 4. `Office.onReady`'s info.host is populated by the host itself at ready time; `Office.context.host` —
  // which the factory's detectHostType() reads when given no argument — is unpopulated in some Outlook desktop builds,
  // and this is a bootstrap with no fallback: an empty global would throw INVALID_HOST and leave a working surface
  // dark. This does not dodge detection: detectHostType() still runs whenever no host is supplied.
  let readyHost: Office.HostType | undefined;
  console.log('[Spaarke] Stage 1: Waiting for Office.js...');
  try {
    await new Promise<void>((resolve, reject) => {
      const timeout = setTimeout(() => {
        reject(new Error('Office.js initialization timeout (10s)'));
      }, 10000);

      Office.onReady(info => {
        clearTimeout(timeout);
        readyHost = info?.host ?? undefined;
        console.log('[Spaarke] Office.js ready:', info);
        resolve();
      });
    });
  } catch (error) {
    renderError(error as Error, 'Office.js initialization');
    throw error;
  }

  options.afterOfficeReady?.();

  // Stage 2: Initialize auth service (a host's browser test harness may stub it).
  if (!options.stubAuth?.()) {
    console.log('[Spaarke] Stage 2: Initializing auth service...');
    try {
      await authService.initialize({
        clientId: CONFIG.clientId,
        tenantId: CONFIG.tenantId,
        bffApiClientId: CONFIG.bffApiClientId,
        ...(CONFIG.fallbackRedirectUri ? { fallbackRedirectUri: CONFIG.fallbackRedirectUri } : {}),
      });
      console.log('[Spaarke] Auth service initialized');
    } catch (error) {
      renderError(error as Error, 'Auth service initialization');
      throw error;
    }
  }

  // Stage 3: Configure API client
  console.log('[Spaarke] Stage 3: Configuring API client...');
  try {
    apiClient.configure({
      baseUrl: CONFIG.bffApiBaseUrl,
      bffApiClientId: CONFIG.bffApiClientId,
    });
    console.log('[Spaarke] API client configured');
  } catch (error) {
    renderError(error as Error, 'API client configuration');
    throw error;
  }

  // Stage 4: Create the host adapter via the factory (task 010 / FR-04).
  //
  // `createAndInitialize()` constructs the registered class and awaits `initialize()`. It is NOT behaviourally
  // identical end to end to `new Adapter()` + `initialize()`: the factory runs `detectHostType()` and a registry lookup
  // BEFORE construction, adding two pre-initialize failure modes (INVALID_HOST from an unrecognized/absent host, and
  // INVALID_HOST from an unregistered host). Both are typed and rendered by `renderError`. See
  // `projects/spaarkeai-word-add-in-r1/notes/010-adapter-consolidation.md` §6. (code-review C-2.)
  //
  // Registration MUST happen before any `create()`/`createAndInitialize()` call. Option B (operator decision
  // 2026-09-09): hand the factory the Stage-1 host. `readyHost` is undefined only if Office.onReady reported no host,
  // in which case detectHostType() still runs and a genuine detection failure still surfaces as a typed INVALID_HOST /
  // API_NOT_AVAILABLE rendered by the catch below.
  console.log('[Spaarke] Stage 4: Creating host adapter...');
  const adapterHostType: HostType | undefined = readyHost === options.officeHost() ? options.hostType : undefined;
  let hostAdapter: IHostAdapter;
  try {
    HostAdapterFactory.registerAdapter(options.hostType, options.adapter);
    hostAdapter = await HostAdapterFactory.createAndInitialize(adapterHostType);
    console.log('[Spaarke] Host adapter created and initialized');
  } catch (error) {
    renderError(error as Error, 'Host adapter creation');
    throw error;
  }

  // Stage 5: Render React app
  console.log('[Spaarke] Stage 5: Rendering React app...');
  const container = document.getElementById('root');
  if (!container) {
    const error = new Error('Root container not found');
    renderError(error, 'React rendering');
    throw error;
  }

  let reactRoot: Root | null = null;
  const mount: TaskpaneMount = {
    version: APP_VERSION,
    buildDate: BUILD_DATE,
    render: node => {
      reactRoot?.render(<React.StrictMode>{node}</React.StrictMode>);
    },
    createAdapter: () => HostAdapterFactory.createAndInitialize(adapterHostType),
  };

  try {
    reactRoot = createRoot(container);
    mount.render(options.renderApp(hostAdapter, mount));
    console.log('[Spaarke] React app rendered successfully');
  } catch (error) {
    renderError(error as Error, 'React rendering');
    throw error;
  }

  options.afterMount?.(mount);
}

/**
 * Start a taskpane: the one boot sequence for every host entry. Fire-and-forget: a failed stage renders its own error
 * into the pane (and is logged here).
 */
export function startTaskpane(options: StartTaskpaneOptions): void {
  init(options).catch(error => {
    console.error('[Spaarke] Initialization failed:', error);
    // Error already rendered by renderError() in init stages
  });
}
