/**
 * LegalWorkspace entry point — bootstraps runtime config from Dataverse
 * Environment Variables before rendering the React app.
 *
 * Bootstrap sequence:
 *   1. Call resolveRuntimeConfig() from @spaarke/auth (queries Dataverse
 *      environment variables for BFF URL, OAuth scope, MSAL client ID)
 *   2. Store resolved values in runtimeConfig singleton + window globals
 *   3. Render <SignInGate>, which signs the user in, then resolves the tenant ID so it is
 *      available synchronously before the first user interaction
 *   4. <App /> mounts inside the gate
 *
 * @see ADR-006 - Code Pages for standalone dialogs (not PCF)
 * @see ADR-022 - Code pages bundle their own React 18 (not platform-provided)
 */

import * as React from "react";
import { createRoot } from "react-dom/client";
import { resolveRuntimeConfig, getAuthProvider } from "@spaarke/auth";
import { setRuntimeConfig } from "./config/runtimeConfig";
// customer-provisioning-orchestration-r1 task 087 (FR-36 close-pattern): fetch the
// per-env public config bundle (bffUrl / msalClientId / tenantId / featureFlags) from
// the BFF at bootstrap. It is started before MSAL init but not awaited (#3894), so it
// never delays load or sign-in; the endpoint is anonymous and short-cached (60s + ETag).
// Its purpose is to make feature flags flow at runtime instead of being baked at build
// time (one build, N envs).
import { fetchPublicConfig } from "./config/publicConfig";
import { ensureAuthInitialized } from "./services/authInit";
import { initTelemetry, trackEvent, trackMetric } from "./services/telemetry";
import { SignInGate } from "@spaarke/ui-components/components/SignIn/SignInGate";
import { App } from "./App";

async function bootstrap(): Promise<void> {
  const t0 = performance.now();

  // 0. Initialize Application Insights telemetry (non-blocking — continues on failure)
  await initTelemetry();

  // 1. Resolve runtime config from Dataverse Environment Variables
  const config = await resolveRuntimeConfig();
  setRuntimeConfig(config);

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
  //     Short-cached (60s + ETag).
  void fetchPublicConfig(config.bffBaseUrl).catch(() => {});

  // 2. After sign-in (SignInGate below) and before the App mounts: resolve the tenant ID.
  //
  //    Why: resolveRuntimeConfig() reads organizationSettings.tenantId from Xrm,
  //    but this property is empty on first page load (Dataverse initializes it
  //    asynchronously after the web resource starts). Without signing in
  //    first, resolveTenantIdSync() has no reliable source — the MSAL authority is
  //    'organizations' (not tenant-specific) and the Xrm walk also returns empty.
  //    This causes "missing tenant ID" errors in Find Similar and other components
  //    that need a tenant ID synchronously from click handlers.
  //
  //    After sign-in, MSAL has authenticated and getAllAccounts()[0]
  //    contains the real tenant ID extracted from the JWT — always correct.
  const beforeOpen = async (): Promise<void> => {
    try {
      getAuthProvider(); // throws when auth could not be initialized and the user continued without signing in

      // Patch the stored config if tenant ID was empty at resolveRuntimeConfig() time.
      // MSAL account.tenantId (from the authenticated JWT) is the authoritative source.
      const xrmTenantId = config.tenantId;
      if (!config.tenantId) {
        const tenantId = await getAuthProvider().getTenantId();
        if (tenantId) {
          setRuntimeConfig({ ...config, tenantId });
          console.info('[LegalWorkspace] Tenant ID resolved from MSAL account:', tenantId.substring(0, 8) + '...');
        }
        // Telemetry: track tenant ID resolution path
        trackEvent("TenantIdResolution", {
          source: tenantId ? "msal-fallback" : "missing",
          xrmAvailable: String(!!xrmTenantId),
          msalAvailable: String(!!tenantId),
          bootstrapPhase: "eager-auth",
        });
      } else {
        trackEvent("TenantIdResolution", {
          source: "xrm-direct",
          xrmAvailable: "true",
          msalAvailable: "unknown",
          bootstrapPhase: "config-resolve",
        });
      }
    } catch (err) {
      // Auth init failure is non-fatal for rendering — authenticated API calls will
      // fail individually and surface errors in the relevant components.
      console.warn('[LegalWorkspace] Auth is not initialized, will retry on first use:', err);
      trackEvent("TenantIdResolution", {
        source: "auth-init-failed",
        xrmAvailable: String(!!config.tenantId),
        msalAvailable: "false",
        error: err instanceof Error ? err.message : String(err),
        bootstrapPhase: "eager-auth-error",
      });
    }

    // Bootstrap duration, to Application Insights
    const bootstrapMs = Math.round(performance.now() - t0);
    trackMetric("WorkspaceBootstrapMs", bootstrapMs);
    console.info(`[LegalWorkspace] Bootstrap complete in ${bootstrapMs}ms`);
  };

  // 3. Render the app
  const rootElement = document.getElementById("root");
  if (!rootElement) {
    console.error("[LegalWorkspace] Root element not found");
    return;
  }

  const root = createRoot(rootElement);
  root.render(
    <React.StrictMode>
      <SignInGate
        label="LegalWorkspace"
        pageName="the workspace"
        initialise={ensureAuthInitialized}
        beforeOpen={beforeOpen}
      >
        <App />
      </SignInGate>
    </React.StrictMode>
  );
}

bootstrap().catch((err) => {
  console.error("[LegalWorkspace] Bootstrap failed:", err);

  // Show a user-friendly error in the DOM
  const rootElement = document.getElementById("root");
  if (rootElement) {
    rootElement.innerHTML = `
      <div style="padding: 40px; text-align: center; font-family: 'Segoe UI', sans-serif;">
        <h2>Configuration Error</h2>
        <p>Unable to load workspace configuration from Dataverse environment variables.</p>
        <p style="color: var(--colorNeutralForeground3); font-size: 12px;">${err instanceof Error ? err.message : String(err)}</p>
      </div>
    `;
  }
});
