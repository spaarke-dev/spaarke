/**
 * The host's light/dark theme as Office reports it (task 148). ONE rule, used by the pane (`hooks/useTheme.ts`) and by
 * the Quick Save dialog's opener (`shared/commands/quickSaveDialog.ts`), which passes it to the dialog page because a
 * dialog page cannot read `Office.context.officeTheme` itself (Microsoft Learn, dialog best practices: a dialog can call
 * only `messageParent` and `isSetSupported`).
 *
 * Pure and React-free so the UI-less command bundle can import it without pulling in the pane.
 */

export type HostThemeKind = 'light' | 'dark' | 'high-contrast';

/** The colour fields of `Office.OfficeTheme` this rule reads (Outlook has no `isDarkTheme`/`themeId`). */
export interface OfficeThemeColours {
  bodyBackgroundColor?: string;
  controlBackgroundColor?: string;
}

/** Classifies an Office theme by its background colours. */
export function hostThemeKindOf(theme: OfficeThemeColours): HostThemeKind {
  if (theme.controlBackgroundColor === '#000000' || theme.bodyBackgroundColor === '#000000') {
    return 'high-contrast';
  }
  const bgColor = theme.bodyBackgroundColor?.toLowerCase() || '';
  if (bgColor.startsWith('#1') || bgColor.startsWith('#2') || bgColor.startsWith('#0')) {
    return 'dark';
  }
  return 'light';
}

/**
 * The current host's theme, or `null` when the host exposes none (`Office.context.officeTheme` needs Mailbox 1.14 in
 * Outlook; absent in some runtimes). Never throws.
 */
export function readHostThemeKind(): HostThemeKind | null {
  try {
    if (typeof Office !== 'undefined' && Office.context?.officeTheme) {
      return hostThemeKindOf(Office.context.officeTheme);
    }
  } catch {
    // An Office object without a readable theme — treat as unknown.
  }
  return null;
}
