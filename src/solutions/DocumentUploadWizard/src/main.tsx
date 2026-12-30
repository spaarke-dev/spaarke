/**
 * DocumentUploadWizard -- React 18 Code Page Entry Point
 *
 * Opened via Xrm.Navigation.navigateTo:
 *   Xrm.Navigation.navigateTo(
 *     { pageType: "webresource", webresourceName: "sprk_DocumentUploadWizard",
 *       data: "parentEntityType=sprk_document&parentEntityId=...&parentEntityName=..." },
 *     { target: 2, width: { value: 60, unit: "%" }, height: { value: 70, unit: "%" } }
 *   )
 *
 * Authentication:
 *   Resolves BFF URL, MSAL client ID, and OAuth scope from Dataverse
 *   Environment Variables at runtime via resolveRuntimeConfig(). Then
 *   initializes @spaarke/auth with those values (no build-time config).
 *
 * Theme:
 *   The FluentProvider's theme comes from `useWizardPageBootstrap(...).theme`, which resolves the
 *   stored `spaarke-theme` choice through themeStorage (dark -> dark, anything else -> light), sets
 *   CSS `color-scheme`, and follows a change while the page is open. No launch parameter, Xrm
 *   theme, page attribute or luminance guess is an input (spec FR-14).
 *   The hook's own `initAuth` call coalesces onto the provider the `SignInGate` creates below.
 *
 * @see ADR-006 - Code Pages for standalone dialogs (not PCF)
 * @see ADR-008 - Endpoint filters for auth (Bearer token from Xrm SDK)
 * @see ADR-021 - Fluent UI v9 design system (React 18 createRoot for Code Pages)
 * @see ADR-022 - React 18 with createRoot for Code Pages
 */

import { createRoot } from "react-dom/client";
import { FluentProvider } from "@fluentui/react-components";
import { useWizardPageBootstrap } from "@spaarke/ui-components/utils/useWizardPageBootstrap";
import { resolveRuntimeConfig, initAuth, getAuthProvider } from "@spaarke/auth";
import { SignInGate } from "@spaarke/ui-components/components/SignIn/SignInGate";
import { App } from "./App";
import { resolveUploadLaunchParams } from "./launchParams";

// ---------------------------------------------------------------------------
// Parse URL parameters
// ---------------------------------------------------------------------------

const rawUrlParams = new URLSearchParams(window.location.search);
const { parentEntityType, parentEntityId, parentEntityName } = resolveUploadLaunchParams(
    rawUrlParams.get("data"),
    rawUrlParams,
);
// `containerId` is deliberately NOT read from the URL any more (task 076, 2026-09-03). It was the
// head of the last client-supplied-container chain in this repo: three launch envelopes appended
// it, this line consumed it, and it ended up naming the SPE destination for every upload the wizard
// performed. The server now derives the container from the parent record. A caller that still
// appends `&containerId=…` is simply ignored — the parameter is not read, so it cannot select
// anything. (The envelope contract lives in `launchParams.ts`, shared with the in-app host.)

// ---------------------------------------------------------------------------
// Root component (theme)
// ---------------------------------------------------------------------------

function Root() {
    const { theme } = useWizardPageBootstrap("DocumentUploadWizard");
    return (
        <FluentProvider theme={theme} style={{ height: "100%" }}>
            <App
                parentEntityType={parentEntityType}
                parentEntityId={parentEntityId}
                parentEntityName={parentEntityName}
            />
        </FluentProvider>
    );
}

// ---------------------------------------------------------------------------
// Resolve runtime config, initialize auth, and render
// ---------------------------------------------------------------------------

async function bootstrap(): Promise<void> {
    // 1. Resolve BFF URL, MSAL client ID, and OAuth scope from Dataverse
    //    Environment Variables (pre-auth — uses session cookie, not MSAL).
    const runtimeConfig = await resolveRuntimeConfig();

    // 2. Set window globals so downstream modules (e.g., DocumentUploadWizardDialog)
    //    can read bffBaseUrl synchronously without re-querying Dataverse.
    window.__SPAARKE_BFF_BASE_URL__ = runtimeConfig.bffBaseUrl;
    window.__SPAARKE_MSAL_CLIENT_ID__ = runtimeConfig.msalClientId;

    // 3. Auth with runtime-resolved values; SignInGate runs it before the wizard mounts.
    //    Eagerly warms the MSAL token cache so resolveTenantIdSync() can read the
    //    authority's tenant / the token's tid synchronously when "Find Similar" is clicked.
    //    tenantId is the environment's tenant (sprk_TenantId) so a B2B guest signs in
    //    against it, not their home tenant (#1453); the library ignores an invalid value.
    const initialise = () =>
        initAuth({
            clientId: runtimeConfig.msalClientId,
            bffApiScope: runtimeConfig.bffOAuthScope,
            bffBaseUrl: runtimeConfig.bffBaseUrl,
            tenantId: runtimeConfig.tenantId,
        });

    // Runs after sign-in, before the wizard mounts. Patch window globals if tenantId was empty at
    // resolveRuntimeConfig() time: organizationSettings.tenantId may be empty on first page load
    // (Dataverse initializes it asynchronously). getAuthProvider().getTenantId() reads from the JWT.
    const beforeOpen = async (): Promise<void> => {
        if (runtimeConfig.tenantId) return;
        const tenantId = await getAuthProvider().getTenantId();
        if (tenantId) {
            // Store for any code that reads from window globals directly
            (window as Window & { __SPAARKE_TENANT_ID__?: string }).__SPAARKE_TENANT_ID__ = tenantId;
            console.info('[DocumentUploadWizard] Tenant ID resolved from MSAL account:', tenantId.substring(0, 8) + '...');
        }
    };

    // 4. Render
    const container = document.getElementById("root");
    if (!container) throw new Error("[DocumentUploadWizard] Root container #root not found in DOM.");

    createRoot(container).render(
        <SignInGate label="DocumentUploadWizard" initialise={initialise} beforeOpen={beforeOpen}>
            <Root />
        </SignInGate>,
    );
}

void bootstrap();
