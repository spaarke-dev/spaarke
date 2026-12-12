/**
 * Test-only inert stub for `@spaarke/ui-components/dist/utils/openInDesktopApp` (task 012). See
 * `richFilePreviewDialogShim.ts` for why it exists; the attachments test overrides it with its own `jest.mock`.
 */
export const openInDesktopApp = (): Promise<void> => Promise.resolve();
export const OPEN_IN_DESKTOP_FAILED_MESSAGE = 'Could not open in desktop.';
