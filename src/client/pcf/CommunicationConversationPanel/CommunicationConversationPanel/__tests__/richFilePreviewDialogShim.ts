/**
 * Test-only inert stub for `@spaarke/ui-components/dist/components/FilePreview/RichFilePreviewDialog`
 * (messaging-communication-app-r4 task 012).
 *
 * `ConversationModal` deep-imports the compiled ESM `dist/` file, which Jest's CommonJS runtime cannot `require()`
 * (same reason as `uiComponentsShim.ts`). Wired via `jest.config.js` `moduleNameMapper` so suites that only mount the
 * modal envelope load cleanly; `ConversationModal.attachments.test.tsx` overrides it with its own `jest.mock`. Each
 * dist specifier has its OWN shim file because jest keys mocks by the resolved path.
 */
export const RichFilePreviewDialog = (): null => null;
