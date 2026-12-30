/**
 * LegalWorkspace public-config singleton — feature-flag consumer of BFF GET /api/config.
 *
 * Introduced by customer-provisioning-orchestration-r1 task 087 per spec.md FR-36 + §7.9 close-pattern. Thin consumer of the canonical
 * `createPublicConfigStore` factory from `@spaarke/auth` (#3052): fetched once at bootstrap after `setRuntimeConfig(config)` so the BFF
 * URL is known, in the background and not awaited (#3894), so a flag read before the response arrives returns the caller's default; never throws on failure (`getFeatureFlag(...)` then returns the caller's default). Keeping this file as a single
 * factory-call + re-export preserves singleton-per-solution semantics, like `runtimeConfig.ts`.
 *
 * @see @spaarke/auth#createPublicConfigStore — the canonical factory, with the full contract.
 */

import { createPublicConfigStore } from "@spaarke/auth";

export type { IPublicConfig } from "@spaarke/auth";

const store = createPublicConfigStore({ logLabel: "LegalWorkspace" });

export const fetchPublicConfig = store.fetchPublicConfig;
export const getFeatureFlag = store.getFeatureFlag;
export const getPublicConfig = store.getPublicConfig;
