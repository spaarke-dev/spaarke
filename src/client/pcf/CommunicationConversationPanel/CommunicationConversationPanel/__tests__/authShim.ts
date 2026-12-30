/**
 * Test-only inert stub for `@spaarke/auth` (task 012): the shared attachment hooks (`AttachmentApiService`,
 * `useAttachmentPreview`) import it, and its ESM `dist/` cannot be `require()`d by Jest. See
 * `richFilePreviewDialogShim.ts`; the attachments test overrides it with its own `jest.mock`.
 */
export const authenticatedFetch = (): Promise<never> => Promise.reject(new Error('authenticatedFetch is stubbed'));
