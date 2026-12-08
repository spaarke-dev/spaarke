/**
 * The "+" create-wizard hand-off to the form-level wizard host (spaarke-mda-darkmode-theme-r3 task 061; FR-20; ADR-006
 * revision 2.4).
 *
 * A main form that carries the FormWizardHost PCF (task 060) publishes an opener on the top window
 * (`window.top[IN_APP_WIZARD_OPENER_GLOBAL]`). The "+" offers its wizard to it first, with the same page name and launch
 * data string `navigateTo` gets, so the wizard opens in SprkModal instead of the platform dialog frame. VisualHost bundles
 * no wizard: the host renders it. The ribbon scripts (`sprk_wizard_commands.js`, `sprk_secure_child_ribbon.js`) do the
 * same in plain JS (`launchInAppOr`).
 *
 * Only the constant and the types come from `wizardLaunchers` (React-free); the opener object is the host's.
 */
import {
  IN_APP_WIZARD_OPENER_GLOBAL,
  type IPublishedInAppWizardOpener,
} from '../../../../shared/Spaarke.UI.Components/src/components/WorkspaceShell/wizardLaunchers';

/** How a "+" launch was opened: by the form-level host, not at all (the host is busy), or by `navigateTo`. */
export type CreateWizardLaunch = 'in-app' | 'busy' | 'navigateTo';

/** The top window, or `null`. Reading a cross-origin `window.top` member throws; `readOpener` catches it. */
const defaultTop = (): Window | null => window.top;

/** The host's opener (version 1), or `null`: none published, another version, or the top window cannot be read. */
function readOpener(getTop: () => Window | null): IPublishedInAppWizardOpener | null {
  try {
    const top = getTop() as unknown as Record<string, Partial<IPublishedInAppWizardOpener> | undefined> | null;
    const opener = top ? top[IN_APP_WIZARD_OPENER_GLOBAL] : undefined;
    return opener && opener.version === 1 && typeof opener.open === 'function'
      ? (opener as IPublishedInAppWizardOpener)
      : null;
  } catch {
    return null;
  }
}

/**
 * Opens a "+" create wizard: the form-level host first, then `navigate` (the caller's unchanged `navigateTo` call) when
 * no opener is published, it is another version, the top window cannot be read, the opener throws or rejects, or it
 * reports `not-handled`. `busy` (another in-app wizard is open) opens nothing. Rejects only when `navigate` rejects, as
 * `navigateTo` did before.
 */
export async function openCreateWizard(
  page: string,
  data: string,
  navigate: () => Promise<unknown>,
  getTop: () => Window | null = defaultTop
): Promise<CreateWizardLaunch> {
  const opener = readOpener(getTop);
  if (opener) {
    let status: unknown;
    try {
      status = await opener.open(page, data);
    } catch {
      status = 'not-handled';
    }
    if (status === 'closed') return 'in-app';
    if (status === 'busy') return 'busy';
  }
  await navigate();
  return 'navigateTo';
}
