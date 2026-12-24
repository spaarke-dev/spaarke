/**
 * AgentProfile runtime-config singleton: a thin consumer of the canonical `createRuntimeConfigStore` factory from `@spaarke/auth`
 * (ADR-028), the same shape as `src/solutions/RuleReview/src/config/runtimeConfig.ts`. The BFF base URL it returns is HOST ONLY (no `/api`
 * suffix); `services/profileApi.ts` adds the route per call.
 */

import { createRuntimeConfigStore } from "@spaarke/auth";

const store = createRuntimeConfigStore({
  errorLabel: "AgentProfile",
  enableWaitForConfig: true,
});

export const setRuntimeConfig = store.setRuntimeConfig;
export const waitForConfig = store.waitForConfig;
export const getBffBaseUrl = store.getBffBaseUrl;
export const getBffOAuthScope = store.getBffOAuthScope;
export const getMsalClientId = store.getMsalClientId;
export const getTenantId = store.getTenantId;
