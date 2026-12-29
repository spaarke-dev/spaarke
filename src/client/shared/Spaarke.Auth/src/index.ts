// Types
export type {
  IAuthConfig,
  IProblemDetails,
  TokenResult,
  AuthenticatedFetchFn,
  ResponseFetchFn,
  OkResponse,
  OkStatus,
} from './types';

// Errors
export { AuthError, ApiError } from './errors';
// Guards for what authenticatedFetch THROWS (it never returns a non-2xx Response)
export { isApiError, problemOf, isAuthFailure } from './errorGuards';

// Config
export { resolveConfig, TOKEN_EXPIRY_BUFFER_MS, PROACTIVE_REFRESH_INTERVAL_MS } from './config';

// Library version (logged on init; surfaces INV-8 bundling-reality regressions)
export { VERSION } from './version';

// Runtime config (Dataverse environment variable resolution)
export { resolveRuntimeConfig, clearRuntimeConfigCache } from './resolveRuntimeConfig';
export type { IRuntimeConfig } from './resolveRuntimeConfig';

// Browser telemetry connection string for this environment (#1537) — from the BFF's
// cached /api/config/client; '' when unavailable. Feed it to AppInsightsService.initializeFromRuntime().
export { getTelemetryConnectionString } from './bffClientConfig';

// Pluggable auth strategy (v2 — task 010)
export type {
  AuthStrategy,
  AutomaticPopupHoldOptions,
  InteractiveSignInFailure,
  InteractiveTokenResult,
  PopupInProgress,
  SignInResult,
} from './strategies/AuthStrategy';
export { BrowserMsalStrategy } from './strategies/BrowserMsalStrategy';

// Office Add-in strategy (v2 — task 080). Consumed by Outlook + Word Add-ins
// once tasks 081/082 swap their bootstrap to `initAuth({ strategy: new OfficeNaaStrategy(config) })`.
export { OfficeNaaStrategy } from './strategies/OfficeNaaStrategy';
export type { IOfficeNaaConfig } from './strategies/OfficeNaaStrategy';

// Core provider
export { SpaarkeAuthProvider } from './SpaarkeAuthProvider';

// Authenticated fetch
export { authenticatedFetch } from './authenticatedFetch';

// BFF URL builder (use this for ALL BFF API URLs — never hand-concat template literals)
export { buildBffApiUrl } from './buildBffApiUrl';

// Public init API
export { initAuth, getAuthProvider } from './initAuth';

// Lazy bootstrap for hosts that call the BFF only on a write (#3097) — runtime config, initAuth once, BFF base URL.
export { ensureAuthFromRuntimeConfig } from './ensureAuthFromRuntimeConfig';
export type { EnsureAuthOptions } from './ensureAuthFromRuntimeConfig';

// Function-based React hook (v2 — task 013). Primary public API for Phase B consumers.
export { useAuth } from './useAuth';
export type { UseAuthResult } from './useAuth';

// Synchronous tenant ID resolution (for click handlers — cannot await async getTenantId)
export { resolveTenantIdSync } from './resolveTenantIdSync';

// Tenant validation (#1453) — the same check the library applies before building an authority
export { isValidTenant } from './tenant';

// Code Page auth initializer factory (FR-20a / ADR-028) — canonical consumption
// pattern that replaces the 3 byte-similar solution-local `authInit.ts` copies.
// See projects/spaarke-daily-update-service-r2/notes/auth-init-divergence.md
// for the divergence analysis informing the config shape.
export { createCodePageAuthInitializer } from './createCodePageAuthInitializer';
export type { CodePageAuthInitConfig, CodePageAuthInitializer } from './createCodePageAuthInitializer';

// Code Page runtime-config store factory (FR-21 / ADR-028) — canonical
// consumption pattern that consolidates the 3 byte-similar solution-local
// `config/runtimeConfig.ts` copies (DailyBriefing, LegalWorkspace, SpaarkeAi).
// See projects/spaarke-daily-update-service-r2/notes/runtime-config-divergence.md
// for the divergence analysis informing the config shape.
export { createRuntimeConfigStore } from './createRuntimeConfigStore';
export type {
  RuntimeConfigStore,
  RuntimeConfigStoreOptions,
  RuntimeConfigLazyTenantResolvePayload,
} from './createRuntimeConfigStore';

// The page's one reader of the BFF's public runtime config (`GET /api/config`: feature flags): one request and one cache per
// BFF base URL (#4503). A consumer that must not load this barrel imports `@spaarke/auth/publicConfigReader`.
export { readPublicConfig, PUBLIC_CONFIG_RETRY_MS } from './publicConfigReader';
export type { PublicConfigReadResult } from './publicConfigReader';

// Fail-soft store over that reader, one per page (#3052) — consolidates the LegalWorkspace and SpaarkeAi `config/publicConfig.ts` copies.
export { createPublicConfigStore } from './createPublicConfigStore';
export type { IPublicConfig, PublicConfigStore, PublicConfigStoreOptions } from './createPublicConfigStore';
