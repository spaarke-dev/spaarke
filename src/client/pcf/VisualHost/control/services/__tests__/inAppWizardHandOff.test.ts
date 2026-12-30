/**
 * The VisualHost "+" hand-off to the form-level wizard host (spaarke-mda-darkmode-theme-r3 task 061; FR-20; ADR-006
 * revision 2.4).
 *
 * `openCreateWizard` is tested directly with a fake top window and a fake `navigateTo`. `VisualHostRoot.tsx` itself is
 * read as text (as `wizardDialogTitles.test.ts` does: importing it needs the PCF-build-generated `ManifestTypes`), to pin
 * that `handleCreateClick` routes through `openCreateWizard` with its unchanged `navigateTo(pageInput, navOptions)` call.
 */
import * as fs from 'fs';
import * as path from 'path';
import { openCreateWizard } from '../inAppWizardHandOff';
import { IN_APP_WIZARD_OPENER_GLOBAL } from '../../../../../shared/Spaarke.UI.Components/src/components/WorkspaceShell/wizardLaunchers';

type OpenStatus = 'closed' | 'busy' | 'not-handled';

function openerOf(status: OpenStatus | (() => unknown)) {
  return {
    version: 1,
    isAlive: () => true,
    open: jest.fn((..._args: unknown[]) => (typeof status === 'function' ? status() : Promise.resolve(status))),
  };
}

const topWith = (opener: unknown) => () => ({ [IN_APP_WIZARD_OPENER_GLOBAL]: opener }) as unknown as Window;

const PAGES = ['sprk_createeventwizard', 'sprk_createinvoicewizard', 'sprk_createreportcardwizard'];
// The "+" launch data as handleCreateClick builds it: each value encoded once.
const DATA =
  'entityType=sprk_matter&entityId=ab12cd34-0000-4000-8000-000000000001&recordName=Acme%20%26%20Co&themeOption=dark';

describe('VisualHost "+" - in-app hand-off to the form-level host (task 061)', () => {
  it('reads the opener under the name the host publishes it', () => {
    expect(IN_APP_WIZARD_OPENER_GLOBAL).toBe('__sprkInAppWizardOpener');
  });

  it.each(PAGES)('%s: the opener gets the page and the same data; navigateTo is not called', async page => {
    const opener = openerOf('closed');
    const navigate = jest.fn(() => Promise.resolve());

    await expect(openCreateWizard(page, DATA, navigate, topWith(opener))).resolves.toBe('in-app');

    expect(opener.open).toHaveBeenCalledTimes(1);
    expect(opener.open).toHaveBeenCalledWith(page, DATA);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('busy: opens nothing more and does not fall back to navigateTo', async () => {
    const navigate = jest.fn(() => Promise.resolve());
    await expect(openCreateWizard(PAGES[0], DATA, navigate, topWith(openerOf('busy')))).resolves.toBe('busy');
    expect(navigate).not.toHaveBeenCalled();
  });

  const FALLBACKS: Array<[string, () => Window | null]> = [
    ['no top window', () => null],
    ['no opener on the top window', () => ({}) as unknown as Window],
    ['an opener of another version', topWith({ ...openerOf('closed'), version: 2 })],
    ['an opener with no open function', topWith({ version: 1, open: 'x' })],
    [
      'a cross-origin top window (reading it throws)',
      () =>
        Object.defineProperty({}, IN_APP_WIZARD_OPENER_GLOBAL, {
          get: () => {
            throw new Error('SecurityError: cross-origin');
          },
        }) as unknown as Window,
    ],
    [
      'reading window.top itself throws',
      () => {
        throw new Error('SecurityError');
      },
    ],
    ['an opener that reports not-handled', topWith(openerOf('not-handled'))],
    [
      'an opener whose open throws',
      topWith(
        openerOf(() => {
          throw new Error('boom');
        })
      ),
    ],
    ['an opener whose open rejects', topWith(openerOf(() => Promise.reject(new Error('boom'))))],
    ['an opener that answers something else', topWith(openerOf(() => Promise.resolve(undefined)))],
  ];

  it.each(FALLBACKS)('%s: calls navigateTo once, as before', async (_label, getTop) => {
    const navigate = jest.fn(() => Promise.resolve());
    await expect(openCreateWizard(PAGES[0], DATA, navigate, getTop)).resolves.toBe('navigateTo');
    expect(navigate).toHaveBeenCalledTimes(1);
  });

  it('with no host, navigateTo runs synchronously in the click, as before', () => {
    const navigate = jest.fn(() => Promise.resolve());
    void openCreateWizard(PAGES[0], DATA, navigate, () => ({}) as unknown as Window);
    expect(navigate).toHaveBeenCalledTimes(1);
  });

  it('a navigateTo rejection (user cancel) still reaches the caller, as before', async () => {
    const cancelled = new Error('cancelled');
    await expect(
      openCreateWizard(
        PAGES[0],
        DATA,
        () => Promise.reject(cancelled),
        () => null
      )
    ).rejects.toBe(cancelled);
  });

  it('reads window.top by default (jsdom: the window itself)', async () => {
    const opener = openerOf('closed');
    (window as unknown as Record<string, unknown>)[IN_APP_WIZARD_OPENER_GLOBAL] = opener;
    try {
      const navigate = jest.fn(() => Promise.resolve());
      await expect(openCreateWizard(PAGES[1], DATA, navigate)).resolves.toBe('in-app');
      expect(opener.open).toHaveBeenCalledWith(PAGES[1], DATA);
      expect(navigate).not.toHaveBeenCalled();
    } finally {
      delete (window as unknown as Record<string, unknown>)[IN_APP_WIZARD_OPENER_GLOBAL];
    }
  });
});

describe('VisualHostRoot handleCreateClick routes through openCreateWizard (task 061)', () => {
  const source = fs.readFileSync(path.resolve(__dirname, '../../components/VisualHostRoot.tsx'), 'utf8');
  const handler =
    /const handleCreateClick = useCallback\(async \(\) => \{([\s\S]*?)\n {2}\}, \[/.exec(source)?.[1] ?? '';

  it('offers the page and data to the host, with the unchanged navigateTo call as the fallback', () => {
    expect(handler).not.toBe('');
    expect(handler).toMatch(
      /await openCreateWizard\(page, data, \(\) => xrm\.Navigation\.navigateTo\(pageInput, navOptions\)\);/
    );
    expect(handler).toMatch(/const pageInput: any = \{ pageType: 'webresource', webresourceName: page, data \};/);
  });

  it('calls navigateTo nowhere else in the handler', () => {
    expect(handler.match(/navigateTo\(/g)).toHaveLength(1);
  });

  it('keeps the unregistered-key toast and the no-navigation toast', () => {
    expect(handler).toMatch(/No create wizard registered for/);
    expect(handler).toMatch(/Cannot open the create form — navigation is unavailable\./);
  });
});
