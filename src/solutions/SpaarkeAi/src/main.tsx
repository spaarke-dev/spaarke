/**
 * SpaarkeAi Code Page — entry point.
 *
 * Bootstrap sequence:
 *
 *   A. XRM PATH (in-MDA navigateTo or MDA top-frame with Xrm available):
 *      1. resolveRuntimeConfig() — reads Dataverse env vars via Xrm (or localStorage cache)
 *      2. setRuntimeConfig() — stores config in singleton + window globals
 *      3. ensureAuthInitialized() — MSAL silent+popup chain (never redirect in iframe)
 *      4. Render <App />
 *
 *   B. DIRECT URL PATH (top-frame, no Xrm, no localStorage cache — first visit):
 *      1. resolveRuntimeConfig() throws → catch
 *      2. Detect top-frame (window.self === window.top)
 *      3. Fetch config from BFF GET /api/config/client (anonymous)
 *      4. setRuntimeConfig() — stores fetched config
 *      5. handleRedirectPromise() — process MSAL redirect response (post-login return)
 *         - If result has account → MSAL is authenticated; proceed to render
 *         - If no result + no cached account → call loginRedirect() → browser navigates to Azure AD
 *      6. ensureAuthInitialized() — warm the MSAL token cache
 *      7. Render <App />
 *
 * Key rules (from auth.md constraints):
 *   - MUST NOT use redirect flow inside an iframe (breaks the parent frame)
 *   - MUST use redirect in top-frame (popup is unreliable for direct URL bookmarks)
 *   - MUST handle MSAL redirect promise on every page load (post-login return)
 *   - MUST store MSAL cache in localStorage (survives tab/browser close)
 *   - BFF /api/config/client is anonymous — no auth token required
 *
 * Web resource: sprk_spaarkeai
 *
 * @see ADR-006 - Code Pages for standalone dialogs (not PCF)
 * @see ADR-021 - Fluent v9, dark mode required
 * @see ADR-022 - Code Pages bundle their own React 19 (not platform-provided)
 * @see ADR-026 - Vite + vite-plugin-singlefile for Code Pages
 * @see src/solutions/LegalWorkspace/src/main.tsx — canonical bootstrap pattern
 */

import * as React from "react";
import { createRoot } from "react-dom/client";
import {
  resolveRuntimeConfig,
  getAuthProvider,
  buildBffApiUrl,
} from "@spaarke/auth";
import { getBffBaseUrl, setRuntimeConfig } from "./config/runtimeConfig";
// customer-provisioning-orchestration-r1 task 087 (FR-36 close-pattern): fetch the
// per-env public config bundle (bffUrl / msalClientId / tenantId / featureFlags) from
// the BFF at bootstrap. It is started before MSAL init but not awaited (#3894), so it
// never delays load or sign-in; the endpoint is anonymous and short-cached (60s + ETag).
// Its purpose is to make feature flags flow at runtime instead of being baked at build
// time (one build, N envs).
import { fetchPublicConfig } from "./config/publicConfig";
import { authenticatedFetch, ensureAuthInitialized } from "./services/authInit";
// spaarke-ontology-platform-r1 task 104 (D-22): the Ontology admin tab is registered only when the BFF
// capability probe (asked as the caller) says yes; see step 2b below.
import { startOntologyAdminGate } from "@spaarke/ai-widgets";
import { initNotificationsClient } from "./services/notificationsBootstrap";
import { App } from "./App";
import { AUTH_INIT_RENDER_LIMIT_MS } from "./hooks/useAuthProbe";
import { settleWithin } from "./utils/settleWithin";
import type { IRuntimeConfig } from "@spaarke/auth";
// Round 4 Fix 4.1 (2026-05-21): SpaarkeAi embeds `LegalWorkspaceApp` as a
// workspace tab widget. LegalWorkspace has its OWN runtime-config singleton
// (separate from SpaarkeAi's) — when embedded, code paths in the LegalWorkspace
// tree call `getBffBaseUrl()` which reads from LegalWorkspace's singleton.
// Without this dual-init call, document preview and other actions inside the
// embedded tree throw "[LegalWorkspace] Runtime config not initialized."
//
// Both singletons receive the SAME `IRuntimeConfig` so they agree on bffBaseUrl
// / scope / clientId / tenantId. The two are distinct in-process instances by
// design — embedding does not collapse them; it just keeps both warm.
//
// R2 Option D (2026-06-18): replaces the R2 task 002 module-mutation slot.
// SpaarkeAi builds a section registry, then registers a wrapper renderer
// that passes the registry to `LegalWorkspaceApp` via the new `sections`
// prop. See `notes/option-d-registry-as-composition.md`.
import {
  LegalWorkspaceApp,
  createLegalWorkspaceSectionRegistry,
  setLegalWorkspaceRuntimeConfig,
} from "legal-workspace";
// R4 task 052 (C-4) + R2 Option D (2026-06-18): register a workspace renderer
// that wraps `LegalWorkspaceApp` with a SpaarkeAi-specific section registry.
// `WorkspaceLayoutWidget` in `@spaarke/ai-widgets` consults `setDefaultWorkspaceRenderer`
// at render time instead of importing the LegalWorkspace solution directly.
// `WorkspaceRenderer` is the function signature contract the slot accepts.
import {
  setDefaultWorkspaceRenderer,
  AppErrorBoundary,
  AppInsightsService,
  cleanGuid,
} from "@spaarke/ui-components";
import type { WorkspaceRenderer } from "@spaarke/ui-components";
// G-P3 UAT round-4 R4-2 (2026-07-07): the renderer wrapper translates a chat-opened
// tab's `launchData.compose` seed into ComposeLaunchContext so the embedded Compose
// section opens LOADED with the referenced document instead of the empty state.
// (This wiring lives HERE because @spaarke/ai-widgets cannot depend on
// @spaarke/compose-components — the dependency runs the other way.)
import { ComposeLaunchContext } from "@spaarke/compose-components";
import type { ComposeLaunchContextValue } from "@spaarke/compose-components";
// spaarkeai-compose-r2 Wave 5: register Compose as a first-class DIRECT
// workspace widget (widgetType 'compose') alongside the existing layout path.
// ADDITIVE — the "Compose" layout row, dropdown entry, DEF-08 single-tab reuse,
// and standalone LegalWorkspace mount are all unchanged. Lives here (not in
// @spaarke/ai-widgets) because the Direct factory resolves ComposeWorkspace
// from @spaarke/compose-components, which ai-widgets must NOT depend on (cycle).
import { registerComposeWidget } from "./components/workspace/registerComposeWidget";

// ---------------------------------------------------------------------------
// BFF base URL baked in at build time via Vite env var (AIPU-091).
// Used ONLY when resolveRuntimeConfig() throws (no Xrm, no localStorage cache).
// This is not a secret — it is the public HTTPS endpoint of the BFF API.
// Override for non-dev environments: VITE_BFF_BASE_URL=<url> npm run build
// ---------------------------------------------------------------------------
const FALLBACK_BFF_BASE_URL: string =
  import.meta.env.VITE_BFF_BASE_URL ?? "https://spaarke-bff-dev.azurewebsites.net";

// ---------------------------------------------------------------------------
// Client config response shape from GET /api/config/client
// ---------------------------------------------------------------------------
interface IClientConfigResponse {
  bffBaseUrl: string;
  msalClientId: string;
  msalAuthority: string;
  msalScopes: string[];
  tenantId: string;
}

/**
 * Fetch client configuration from the BFF anonymous config endpoint.
 * Used when Xrm is unavailable and localStorage cache is empty (first direct URL visit).
 */
async function fetchClientConfig(): Promise<IRuntimeConfig> {
  const configUrl = buildBffApiUrl(FALLBACK_BFF_BASE_URL, "/config/client");
  console.info("[SpaarkeAi] Fetching client config from BFF:", configUrl);

  const response = await fetch(configUrl, {
    method: "GET",
    headers: { Accept: "application/json" },
    // No credentials — this is an anonymous endpoint, no cookies needed
  });

  if (!response.ok) {
    throw new Error(
      `[SpaarkeAi] Failed to fetch client config: ${response.status} ${response.statusText}`
    );
  }

  const data: IClientConfigResponse = await response.json();

  // Map BFF response to IRuntimeConfig shape
  const config: IRuntimeConfig = {
    bffBaseUrl: data.bffBaseUrl || FALLBACK_BFF_BASE_URL,
    msalClientId: data.msalClientId,
    // bffOAuthScope: first scope from the response
    bffOAuthScope: data.msalScopes?.[0] ?? `api://${data.msalClientId}/user_impersonation`,
    tenantId: data.tenantId ?? "",
  };

  return config;
}


// ---------------------------------------------------------------------------
// Task 105 (2026-05-22) — Suppress LegalWorkspace's `useDailyDigestAutoPopup`
// when LegalWorkspaceApp is embedded inside SpaarkeAi.
//
// Background:
//   LegalWorkspace's `WorkspaceGrid.tsx` unconditionally calls
//   `useDailyDigestAutoPopup({ webApi, userId })` on mount. That hook (see
//   `src/solutions/LegalWorkspace/src/hooks/useDailyDigestAutoPopup.ts`) opens
//   `sprk_dailyupdate` as a modal Code Page on first run per browser session,
//   guarded by `sessionStorage.getItem("spaarke_dailyDigestShown")`.
//
//   Inside SpaarkeAi, LegalWorkspaceApp is embedded as a workspace tab widget
//   (`@spaarke/ai-widgets/.../WorkspaceLayoutWidget.tsx`) whenever the user has
//   pinned a workspace — task 101's auto-open dispatches `widget_load` for
//   each pinned layout on cold load (`WorkspacePane.tsx` lines 401-457). The
//   first such embed runs the hook, the hook fires the modal, and the operator
//   sees a "Daily Briefing" popup automatically appearing inside SpaarkeAi.
//
//   Operator feedback (Round 8, 2026-05-22):
//     "Remove the Daily Briefing popup when the app loads."
//
// Fix:
//   Set the hook's sessionStorage sentinel BEFORE any React tree mounts. The
//   hook then short-circuits at its `if (sessionStorage.getItem(SESSION_KEY))
//   return;` guard (file referenced above, lines ~65-70).
//
// Scope:
//   - SpaarkeAi-only: standalone LegalWorkspace runs in a SEPARATE browser tab
//     with its OWN sessionStorage, so this write does not affect that app.
//   - LegalWorkspace source files untouched (FR-25 / NFR-10 preserved).
//   - The inline Daily Briefing section in the Workspace pane's Home tab
//     (`WorkspaceHomeTab.tsx`, task 086) is UNAFFECTED — it renders via
//     `createDailyBriefingRegistration` + `WorkspaceShell` and does NOT use
//     `Xrm.Navigation.navigateTo`. Operator still sees Daily Briefing content
//     inline; only the auto-launched MODAL is suppressed.
//
//   The flag value `"suppressed-by-spaarkeai"` is informational only — the
//   hook checks ANY truthy value at the key. Existing "shown" / "opted-out"
//   values from prior SpaarkeAi loads remain valid; we only set when no value
//   is already present so we don't clobber an operator-side opt-out.
// ---------------------------------------------------------------------------

const DAILY_DIGEST_SESSION_KEY = "spaarke_dailyDigestShown";

function suppressLegalWorkspaceDailyDigestAutoPopup(): void {
  try {
    if (!sessionStorage.getItem(DAILY_DIGEST_SESSION_KEY)) {
      sessionStorage.setItem(DAILY_DIGEST_SESSION_KEY, "suppressed-by-spaarkeai");
    }
  } catch {
    // sessionStorage may be unavailable (private browsing, sandboxed iframe).
    // Failure is non-fatal — the hook's own try/catch around sessionStorage
    // means it will skip the auto-popup in those same constrained contexts.
  }
}


async function bootstrap(): Promise<void> {
  const t0 = performance.now();

  // ai-spaarke-ai-workspace-UI-r1 brittleness Phase D (2026-06-09):
  // Initialize Application Insights so AppErrorBoundary, WidgetErrorBoundary,
  // and safeRegister can ship caught errors to the "Failures" pane via
  // reportClientError(). The instrumentation key is sourced from a build-time
  // Vite env var to avoid extending IRuntimeConfig (which would force a BFF
  // /config/client schema change). When unset (default in dev), the
  // AppInsightsService.initialize() call no-ops with a warn and the
  // boundaries continue to log to console only.
  // Override for non-dev environments: VITE_APP_INSIGHTS_KEY=<key> npm run build
  const appInsightsKey: string = import.meta.env.VITE_APP_INSIGHTS_KEY ?? "";
  if (appInsightsKey) {
    AppInsightsService.initialize(appInsightsKey);
  }

  // Task 105: suppress LegalWorkspace's Daily Digest auto-popup BEFORE any
  // React tree (including any embedded LegalWorkspaceApp instances) mounts.
  // See the docblock above this bootstrap() definition for full rationale.
  suppressLegalWorkspaceDailyDigestAutoPopup();

  // R4 task 052 (C-4) + R2 Option D (2026-06-18): register a SpaarkeAi-specific
  // workspace renderer that wraps `LegalWorkspaceApp` with a custom section
  // registry. `WorkspaceLayoutWidget` (registered into WorkspaceWidgetRegistry
  // by @spaarke/ai-widgets) consults `getDefaultWorkspaceRenderer()` at render
  // time. Without this call, the widget would render a "no renderer registered"
  // empty state.
  //
  // The wrapper renderer preserves the `setDefaultWorkspaceRenderer` slot
  // mechanism: WorkspaceLayoutWidget still sees a `WorkspaceRenderer`
  // function, it just renders an instance with custom `sections`. See
  // `projects/spaarke-daily-update-service-r2/notes/option-d-registry-as-composition.md`.
  //
  // Track-B batch 2 (spaarke-ai-architecture-redesign-r1 task 071): the
  // R2 task 002 notification-context loader injection was removed here.
  // `DailyBriefingApp` (post-R2.1 Fix A) self-resolves Xrm and fetches via
  // `useBriefingRender`, which calls `fetchBriefingLive` (behind
  // `USE_LIVE_RENDER` in `briefingService.ts`) — not via appnotification
  // read-state (ontology-platform-r1 task 010 / C-1, 2026-10-03: corrected
  // from a stale reference to the now-deleted `useBriefingNotifications`).
  // The `dailyBriefing.loadNotificationContext` option is @deprecated and
  // ignored by the factory (see dailyBriefing.registration.ts), so the
  // loader was dead.
  const sectionsForSpaarkeAi = createLegalWorkspaceSectionRegistry({});
  // R4-2 (2026-07-07): `launchData.compose` (from a chat-opened workspace tab's
  // widgetData — server-resolved sprk_document → SPE pointer) becomes a
  // tab-scoped ComposeLaunchContext provider. The provider NESTS INSIDE the
  // ThreePaneShell-level provider (URL-param path), so the tab's own seed wins
  // for the embedded tree only; tabs without a seed change nothing.
  const SpaarkeAiWorkspaceRenderer: WorkspaceRenderer = ({ launchData, ...props }) => {
    const app = <LegalWorkspaceApp {...props} sections={sectionsForSpaarkeAi} />;

    const seed = launchData?.compose as
      | {
          sprkDocumentId?: string;
          speDriveItemId?: string;
          speDriveId?: string | null;
          fileName?: string | null;
          upload?: {
            sessionId?: string;
            sessionFileId?: string;
            fileName?: string | null;
          };
          // DEF-08: AI-drafted full-document seed (Part A ledgerRef / Part B inline html).
          draft?: {
            ledgerRef?: string;
            sessionId?: string;
            html?: string;
            fileName?: string | null;
          };
          // task 041 (FR-13): active work type — scopes the Compose AI toolbar via
          // getToolsForSurface. Cross-cutting; applies regardless of door shape.
          activeWorkType?: string;
          // agreements-r1 contract A3: level-2 agreement sub-domain (sprk_agreementtype.sprk_key)
          // carried alongside activeWorkType so the review machine opens oriented.
          subDomain?: string;
        }
      | undefined;
    if (!seed) {
      return app;
    }

    // DEF-08: an AI-drafted full document (a `compose-draft-document` output, or an "Open in
    // Compose" per-message affordance) rides as `compose.draft` and mounts as a transient working
    // draft (create-on-save). Checked before the upload/stored-document paths — mutually exclusive.
    if (
      seed.draft &&
      ((typeof seed.draft.ledgerRef === "string" && seed.draft.ledgerRef.length > 0 &&
        typeof seed.draft.sessionId === "string" && seed.draft.sessionId.length > 0) ||
        (typeof seed.draft.html === "string" && seed.draft.html.length > 0))
    ) {
      const composeDraftLaunch: ComposeLaunchContextValue = {
        composeMode: "editor",
        document: null,
        driveId: "",
        draft: {
          ledgerRef: seed.draft.ledgerRef,
          sessionId: seed.draft.sessionId,
          html: seed.draft.html,
          fileName: seed.draft.fileName ?? undefined,
        },
        activeWorkType: seed.activeWorkType,
        subDomain: seed.subDomain,
      };
      return <ComposeLaunchContext.Provider value={composeDraftLaunch}>{app}</ComposeLaunchContext.Provider>;
    }

    // FR-03 (task 012): an Assistant-UPLOADED file has no SPE pointer — it rides as
    // `compose.upload` and mounts transiently (create-on-save). Checked first because it is
    // mutually exclusive with the stored-document (speDriveItemId) path.
    if (
      seed.upload &&
      typeof seed.upload.sessionId === "string" &&
      seed.upload.sessionId.length > 0 &&
      typeof seed.upload.sessionFileId === "string" &&
      seed.upload.sessionFileId.length > 0
    ) {
      const composeUploadLaunch: ComposeLaunchContextValue = {
        composeMode: "editor",
        document: null,
        driveId: "",
        upload: {
          sessionId: seed.upload.sessionId,
          sessionFileId: seed.upload.sessionFileId,
          fileName: seed.upload.fileName ?? undefined,
        },
        activeWorkType: seed.activeWorkType,
        subDomain: seed.subDomain,
      };
      return <ComposeLaunchContext.Provider value={composeUploadLaunch}>{app}</ComposeLaunchContext.Provider>;
    }

    if (typeof seed.speDriveItemId !== "string" || seed.speDriveItemId.length === 0) {
      return app;
    }

    const composeLaunch: ComposeLaunchContextValue = {
      composeMode: "editor",
      document: {
        speDriveItemId: seed.speDriveItemId,
        sprkDocumentId: seed.sprkDocumentId,
        fileName: seed.fileName ?? undefined,
      },
      driveId: seed.speDriveId ?? "",
      activeWorkType: seed.activeWorkType,
      subDomain: seed.subDomain,
    };
    return <ComposeLaunchContext.Provider value={composeLaunch}>{app}</ComposeLaunchContext.Provider>;
  };
  setDefaultWorkspaceRenderer(SpaarkeAiWorkspaceRenderer);

  // spaarkeai-compose-r2 Wave 5: register the 'compose' Direct widget
  // into the WorkspaceWidgetRegistry (additive; the module also
  // registers as a top-level side effect, this explicit call documents intent
  // and guards against tree-shaking).
  registerComposeWidget();

  // -------------------------------------------------------------------------
  // 1. Resolve runtime config
  //    Primary: resolveRuntimeConfig() — reads from Xrm env vars or localStorage
  //    Fallback: fetch from BFF /api/config/client (direct URL, no Xrm, no cache)
  // -------------------------------------------------------------------------
  let config: IRuntimeConfig;

  try {
    // Xrm path (in-MDA launch) OR localStorage cache (repeat direct URL visit)
    config = await resolveRuntimeConfig();
  } catch (xrmErr) {
    console.warn(
      "[SpaarkeAi] resolveRuntimeConfig() failed:",
      xrmErr instanceof Error ? xrmErr.message : String(xrmErr)
    );

    // Try localStorage cache first (set by a previous successful visit)
    try {
      const cached = localStorage.getItem("spaarke-ai-runtime-config");
      if (cached) {
        config = JSON.parse(cached) as IRuntimeConfig;
        console.info("[SpaarkeAi] Using cached runtime config from localStorage");
      }
    } catch {
      // Parse failed or localStorage unavailable — continue to BFF fetch
    }

    // @ts-expect-error — config may still be undefined if cache miss
    if (!config) {
      // Fetch from BFF anonymous endpoint (works from any origin)
      console.info("[SpaarkeAi] No cached config — fetching from BFF /api/config/client");
      config = await fetchClientConfig();
    }
  }

  setRuntimeConfig(config);

  // Round 4 Fix 4.1 (2026-05-21): also initialize LegalWorkspace's runtime
  // config singleton with the SAME resolved config so the embedded
  // LegalWorkspaceApp's code paths (e.g. `getBffBaseUrl()` from navigateTo
  // handlers + `useWorkspaceLayouts` BFF fetch + document preview) find an
  // initialized singleton instead of throwing. Both singletons hold equivalent
  // values; they remain distinct in-process instances.
  try {
    setLegalWorkspaceRuntimeConfig(config);
  } catch (err) {
    // Non-fatal — if the embedded LegalWorkspace init fails, embedded paths
    // will surface their own "runtime config not initialized" error and the
    // standalone code paths in SpaarkeAi continue to work.
    console.warn(
      "[SpaarkeAi] setLegalWorkspaceRuntimeConfig failed; embedded LegalWorkspace paths may error:",
      err,
    );
  }

  // Cache config to localStorage so subsequent visits resolve instantly
  // without needing Xrm or a BFF fetch.
  try {
    localStorage.setItem("spaarke-ai-runtime-config", JSON.stringify(config));
  } catch {
    // localStorage may be unavailable (private browsing) — non-fatal
  }

  // -------------------------------------------------------------------------
  // 1a. Public runtime config bundle (FR-36 close-pattern —
  //     customer-provisioning-orchestration-r1 task 087). Fetches /api/config
  //     for the per-env feature-flag map IN THE BACKGROUND: started here so it
  //     begins early, but NOT awaited, so page load and sign-in never wait on
  //     this anonymous round trip (#3894). A `getFeatureFlag(name, default)`
  //     read before the response arrives (or after a failure) returns the
  //     caller's default. A future feature that needs the real flag value at
  //     startup must await the promise `fetchPublicConfig` returns; the store
  //     keeps no promise of its own. The helper never rejects on a network or
  //     HTTP failure; the `.catch` below only guards against a bad argument.
  //     The endpoint is anonymous + short-cached (60s + ETag).
  // -------------------------------------------------------------------------
  void fetchPublicConfig(config.bffBaseUrl).catch(() => {});

  // -------------------------------------------------------------------------
  // 2. Auth initialization — single MSAL instance via @spaarke/auth
  //
  //    Uses the existing SpaarkeAuthProvider which manages a single MSAL
  //    ConfidentialClientApplication with silent + popup fallback.
  //    This works in ALL contexts (MDA, navigateTo, direct URL, top-frame).
  //
  //    IMPORTANT: Do NOT create a separate PublicClientApplication here.
  //    Multiple MSAL instances with the same clientId and localStorage cache
  //    cause "interaction_in_progress" errors.
  //
  //    The wait is bounded (#4627): initialisation runs one full silent sign-in, about 10 s when
  //    Entra never answers, and may end in a popup that stays open. Past the limit the page renders
  //    and the auth probe takes it from there: <App> shows its loading state, not the shell, until
  //    initialisation has created the auth provider (tenant discovery can outlast the limit).
  // -------------------------------------------------------------------------
  const initialiseAuth = async (): Promise<void> => {
    try {
      await ensureAuthInitialized();

      // Patch the stored config if tenant ID was empty at resolveRuntimeConfig() time.
      // MSAL account.tenantId (from the authenticated JWT) is the authoritative source.
      if (!config.tenantId) {
        const tenantId = await getAuthProvider().getTenantId();
        if (tenantId) {
          setRuntimeConfig({ ...config, tenantId });
          console.info(
            "[SpaarkeAi] Tenant ID resolved from MSAL account:",
            tenantId.substring(0, 8) + "..."
          );
        }
      }
    } catch (err) {
      // Auth init failure is non-fatal for rendering — authenticated API calls will
      // fail individually and surface errors in the relevant components.
      console.warn("[SpaarkeAi] Eager auth init failed, will retry on first use:", err);
    }
  };
  const authSettled = initialiseAuth(); // never rejects

  // -------------------------------------------------------------------------
  // 2a. Notification-spine FIRST consumer wiring (spaarke-notification-spine-r1
  //     task 021, spec FR-05). Thin proof-of-wiring only (negotiate → connect →
  //     kind-routed callback fires) — the real suggestion/communication UI is
  //     task 051's job. Fire-and-forget + non-fatal, same pattern as auth init
  //     above: a notifications-spine failure must never block SpaarkeAi's own
  //     bootstrap. The handlers are registered now; the connection starts when
  //     auth init has SETTLED (not when the wait below gives up), so negotiate
  //     does not fail with the first sign-in attempt. If there is still no
  //     token then, <App> connects it once a later attempt succeeds.
  //     See src/services/notificationsBootstrap.ts.
  // -------------------------------------------------------------------------
  void initNotificationsClient(authSettled);

  await settleWithin(authSettled, AUTH_INIT_RENDER_LIMIT_MS);

  // -------------------------------------------------------------------------
  // 2b. Ontology admin gate (spaarke-ontology-platform-r1 task 104, D-22). One
  //     probe per page load, AS THE CALLER: GET /api/v1/ontology/admin/capabilities.
  //     Only a `canAuthorPolicies: true` answer registers the 'ontology-admin'
  //     workspace tab; anything else (a Console User, a fault) leaves it
  //     unregistered. Fire-and-forget and non-fatal like the line above; the
  //     workspace pane waits for it (bounded) before restoring persisted tabs.
  //     Display only: every admin write route authorizes itself as the caller.
  // -------------------------------------------------------------------------
  void startOntologyAdminGate({ fetch: authenticatedFetch, baseUrl: getBffBaseUrl() });

  // -------------------------------------------------------------------------
  // 3. Parse URL parameters for entity context.
  //
  //    Dataverse passes data to web resources via two mechanisms:
  //      a) Direct query params: ?entityType=sprk_matter&entityId=<guid>&matterId=<guid>
  //      b) Encoded data param: ?data=entityType%3Dsprk_matter%26entityId%3D<guid>
  //
  //    The deleted R1 standalone provider's resolver hook also resolved entity context
  //    via Xrm frame-walk as a fallback, so URL params are supplementary hints.
  // -------------------------------------------------------------------------
  const searchParams = new URLSearchParams(window.location.search);

  // Also decode the Dataverse `data` parameter (URL-encoded key=value pairs)
  const dataParam = searchParams.get("data");
  const dataParams = new URLSearchParams(
    dataParam ? decodeURIComponent(dataParam) : ""
  );

  // UAT round 4 (2026-07-30): when SpaarkeAi is embedded as a web resource on an OOB
  // Dataverse FORM (e.g. the sprk_analysis Analysis form, opened via row-click / ribbon
  // "View" → openRecordModal), Dataverse does NOT pass the record id via URL/`data`
  // params — so the page cold-loaded the DEFAULT workspace (Daily Briefing + Get Started
  // cards) instead of THAT record. Resolve the host form's record via the SUPPORTED
  // `Xrm.Utility.getPageContext()` API (works in modal/navigateTo forms where the
  // deprecated `Xrm.Page` may be absent); fall back to `Xrm.Page` for older embed
  // contexts. Returns the parent form's { entityName, entityId } or undefined.
  const readParentFormRecordRef = (): { entityName: string; entityId: string } | undefined => {
    const clean = (raw?: string): string | undefined => (raw ? cleanGuid(raw) : undefined);
    for (const w of [window.parent, window.top]) {
      try {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const xrm: any = (w as any)?.Xrm;
        if (!xrm) continue;
        const input = xrm.Utility?.getPageContext?.()?.input;
        if (input?.entityName && input?.entityId) {
          const id = clean(input.entityId);
          if (id) return { entityName: input.entityName as string, entityId: id };
        }
        const entity = xrm.Page?.data?.entity;
        const name: string | undefined = entity?.getEntityName?.();
        const id = clean(entity?.getId?.());
        if (name && id) return { entityName: name, entityId: id };
      } catch {
        /* cross-origin / no Xrm — standalone or non-form host */
      }
    }
    return undefined;
  };
  const parentFormRef = readParentFormRecordRef();

  // Accept BOTH param keys: the R2 app + UAT URL contract use `entityType`, but
  // the shared ribbon launcher (launch-resolver.ts buildLaunchUrl) emits
  // `entityLogicalName`. Reading only `entityType` silently dropped the host
  // record on every ribbon launch (Document "Open in Compose" → Assistant had no
  // document context; DEF-UAT-1, 2026-07-12). Read either key.
  const entityLogicalName =
    searchParams.get("entityType") ??
    dataParams.get("entityType") ??
    searchParams.get("entityLogicalName") ??
    dataParams.get("entityLogicalName") ??
    parentFormRef?.entityName ??
    undefined;

  const entityId =
    searchParams.get("entityId") ??
    dataParams.get("entityId") ??
    (parentFormRef && parentFormRef.entityName === entityLogicalName ? parentFormRef.entityId : undefined) ??
    undefined;

  const matterId =
    searchParams.get("matterId") ??
    dataParams.get("matterId") ??
    undefined;

  // Session restore: ?sessionId=<guid> triggers the restore flow (AIPU2-106).
  const sessionId =
    searchParams.get("sessionId") ??
    dataParams.get("sessionId") ??
    undefined;

  // -------------------------------------------------------------------------
  // Compose launch params (spaarkeai-compose-r1 task 046 — Path A entry).
  //
  // When `composeMode=editor` is present, App.tsx mounts ComposeWorkspace
  // directly inside the SpaarkeAi modal shell instead of rendering the
  // standard three-pane shell. The document pointer (sprkDocumentId +
  // speDriveItemId) is forwarded to ComposeWorkspace so ComposeEditor can
  // load the DOCX via GET /api/compose/documents/{speDriveItemId}.
  //
  // Falls through to undefined for non-Compose launches; the standard
  // three-pane shell renders unchanged in that case.
  // -------------------------------------------------------------------------
  const composeMode =
    searchParams.get("composeMode") ??
    dataParams.get("composeMode") ??
    undefined;

  const sprkDocumentId =
    searchParams.get("sprkDocumentId") ??
    dataParams.get("sprkDocumentId") ??
    undefined;

  const speDriveItemId =
    searchParams.get("speDriveItemId") ??
    dataParams.get("speDriveItemId") ??
    undefined;

  const speDriveId =
    searchParams.get("speDriveId") ??
    dataParams.get("speDriveId") ??
    undefined;

  const speFileName =
    searchParams.get("speFileName") ??
    dataParams.get("speFileName") ??
    undefined;

  // task 041 (FR-13): active work type (e.g. "agreement-analysis") — scopes the Compose AI
  // toolbar via getToolsForSurface. Compose-only; falls through to undefined (ComposeEditor's
  // own '*' default) for every non-work-type-scoped launch.
  const activeWorkTypeParam =
    searchParams.get("activeWorkType") ??
    dataParams.get("activeWorkType") ??
    undefined;

  // -------------------------------------------------------------------------
  // Analysis entry-matrix params (task 050 — spec §12 / FR-14; consumes the
  // params task 052's ribbon launcher emits per §13.3 / FR-16).
  //
  // The FOUR entry cases route to ONE Analysis experience (this three-pane) in
  // two hosting contexts — the SpaarkeAi workspace and a code-page modal —
  // discriminated purely by which params are present (no new URL-param
  // convention; mirrors the `composeMode` read above):
  //   - `analysisId` present  → EXISTING analysis (2d in-record modal / 2c URL
  //                             open): resolve its bound session + open it, NO
  //                             "Create new" cards.
  //   - `worktype`  present   → NEW analysis (2a in-workspace / 2b in-record):
  //                             open the Analysis hub (Create-new cards). When a
  //                             record context is ALSO present (entityLogicalName
  //                             + entityId, threaded by the 052 ribbon), the hub
  //                             pre-sets regarding=parent (2b); with no record
  //                             context the hub opens unforced (2a).
  //
  // These are READ here and threaded through App → ThreePaneShell → an
  // AnalysisLaunchContext consumed by WorkspacePane. ADR-039 / §13.3: this is
  // the deterministic CODE path (openSpaarkeAi deep-link + main.tsx mode
  // routing), NOT the reactive in-chat surface-launch registry.
  // -------------------------------------------------------------------------
  // When embedded on the OOB `sprk_analysis` form (see readParentFormRecordRef above),
  // adopt that record as the analysis to open (existing-mode). An explicit URL/`data`
  // `analysisId` still wins.
  const analysisId =
    searchParams.get("analysisId") ??
    dataParams.get("analysisId") ??
    (parentFormRef?.entityName === "sprk_analysis" ? parentFormRef.entityId : undefined) ??
    undefined;

  const worktype =
    searchParams.get("worktype") ??
    dataParams.get("worktype") ??
    undefined;

  // `regarding` is the parent-record shorthand the 052 ribbon may pass for
  // symmetry with `openSpaarkeAiCompose`. The regarding PRE-SET the hub applies
  // is driven by entityLogicalName/entityId (already parsed above, the canonical
  // entity-context channel AiSessionProvider consumes); `regarding` is parsed
  // for completeness but the entity-context path is authoritative.
  const regarding =
    searchParams.get("regarding") ??
    dataParams.get("regarding") ??
    undefined;
  void regarding;

  // ai-advanced-capabilities-agreements-r1 task 022 (spec FR-09; hub A3 deferred deep-threading
  // leg — cold-load/deep-link door): the level-2 agreement sub-domain (`sprk_agreementtype.sprk_key`,
  // e.g. "nda") for a cold-load open of the Analysis entry matrix. Forwarded to App → ThreePaneShell
  // → AnalysisLaunchContext (mirrors the analysisId/worktype/regarding read above byte-for-byte).
  // Explicit (this param) is authoritative over the open-existing DB derivation (WorkspacePane task
  // 022) and the classifier (task 021) — both of which fill it only when this is absent. Omitted for
  // every non-agreement launch; existing launches are unaffected.
  const subDomainParam =
    searchParams.get("subDomain") ??
    dataParams.get("subDomain") ??
    undefined;

  // task 041 (FR-13) live dispatch site (task 050 thread 3): map the Agreement
  // Review work-type Choice value (100000000 — SprkAnalysisWorkType.AgreementAnalysis,
  // src/types/sprkAnalysis.ts) to the `agreement-analysis` activeWorkType string so
  // an Agreement analysis launch scopes the Compose AI toolbar via getToolsForSurface
  // IF a Compose surface is opened during that analysis. An explicit `activeWorkType`
  // param always wins; every non-Agreement / non-analysis launch is unaffected.
  const WORK_TYPE_AGREEMENT_REVIEW = "100000000";
  const activeWorkType =
    activeWorkTypeParam ??
    (worktype === WORK_TYPE_AGREEMENT_REVIEW ? "agreement-analysis" : undefined);

  // Derive the analysis entry mode from the params above (existing wins).
  const analysisMode: "new" | "existing" | undefined = analysisId
    ? "existing"
    : worktype
      ? "new"
      : undefined;

  // -------------------------------------------------------------------------
  // 4. Render the app
  // -------------------------------------------------------------------------
  const rootElement = document.getElementById("root");
  if (!rootElement) {
    console.error("[SpaarkeAi] Root element not found");
    return;
  }

  const root = createRoot(rootElement);
  root.render(
    <React.StrictMode>
      <AppErrorBoundary surfaceName="SpaarkeAi">
        <App
          entityLogicalName={entityLogicalName}
          entityId={entityId}
          matterId={matterId}
          sessionId={sessionId}
          composeMode={composeMode === "editor" ? "editor" : undefined}
          sprkDocumentId={sprkDocumentId}
          speDriveItemId={speDriveItemId}
          speDriveId={speDriveId}
          speFileName={speFileName}
          activeWorkType={activeWorkType}
          analysisMode={analysisMode}
          analysisId={analysisId}
          worktype={worktype}
          subDomain={subDomainParam}
        />
      </AppErrorBoundary>
    </React.StrictMode>
  );

  const bootstrapMs = Math.round(performance.now() - t0);
  console.info(`[SpaarkeAi] Bootstrap complete in ${bootstrapMs}ms`);
}


bootstrap().catch((err) => {
  console.error("[SpaarkeAi] Bootstrap failed:", err);

  // Show a user-friendly error in the DOM
  const rootElement = document.getElementById("root");
  if (rootElement) {
    rootElement.innerHTML = `
      <div style="padding: 40px; text-align: center; font-family: 'Segoe UI', sans-serif;">
        <h2>Configuration Error</h2>
        <p>Unable to load SpaarkeAi configuration from Dataverse environment variables.</p>
        <p style="color: var(--colorNeutralForeground3); font-size: 12px;">${err instanceof Error ? err.message : String(err)}</p>
      </div>
    `;
  }
});
