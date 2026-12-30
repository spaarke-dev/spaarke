/**
 * Test stub for `@spaarke/auth` (v1.6.0, UAC-r2 task 147 r1). The control bootstraps MSAL lazily, only when a saved
 * host is re-filed through the BFF; the suites drive the handler with an injected `refileThroughBff`, so nothing here
 * is reached. Mapped in jest.config.js.
 */
export const authenticatedFetch = jest.fn(() =>
  Promise.reject(new Error('authenticatedFetch is not available in tests'))
);
export const ensureAuthFromRuntimeConfig = jest.fn(() => Promise.resolve('https://bff.test'));
