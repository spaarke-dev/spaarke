/**
 * The "Right actions" launcher in `sprk_wizard_commands.js` - spaarke-ip-module-r1, right-actions slice.
 *
 * The real script runs in a sandbox with a fake `Xrm` (ADR-038: only the platform seams faked), as `ipCreateLaunchers.test.ts`
 * does. Pinned:
 *   - from the right's main form it opens `sprk_iprightactions` with the right's id (bare lowercase, ADR-044) and the BFF base URL;
 *   - the form is refreshed when the dialog closes (the dialog's success path closes it), through navigateTo and in-app alike;
 *   - it is offered to the form-level host first (in-app, SprkModal);
 *   - negative: an unsaved form (no id) or a form that cannot be read opens nothing, says so, and does not throw.
 *
 * ADR-038 class: MAINTAIN.
 */
import * as fs from 'fs';
import * as path from 'path';
import * as vm from 'vm';

const REPO = path.join(__dirname, '..', '..', '..', '..', '..', '..', '..', '..');
const SCRIPT = fs.readFileSync(path.join(REPO, 'src', 'client', 'webresources', 'js', 'sprk_wizard_commands.js'), 'utf8');

const RIGHT = 'a1950000-0000-4000-8000-0000000000bb';

interface IWizards {
  openIpRightActionsFromForm(primaryControl: unknown): void;
}

function harness(top?: unknown) {
  const pages: Array<{ name: string; data: string; title: string }> = [];
  const alerts: Array<{ title: string; text: string }> = [];
  const win: Record<string, unknown> = { localStorage: { getItem: () => null }, getComputedStyle: () => ({ backgroundColor: '' }) };
  if (top !== undefined) win.top = top;
  const context: Record<string, unknown> = {
    console: { warn: () => undefined, error: () => undefined, log: () => undefined },
    Promise,
    Object,
    encodeURIComponent,
    window: win,
    document: { body: {} },
    Xrm: {
      WebApi: {
        retrieveMultipleRecords: (entity: string) =>
          Promise.resolve(
            entity === 'environmentvariabledefinition'
              ? { entities: [{ environmentvariabledefinitionid: 'def', defaultvalue: 'https://bff.example' }] }
              : { entities: [] }
          ),
      },
      Navigation: {
        openAlertDialog: (alert: { title: string; text: string }) => {
          alerts.push(alert);
          return Promise.resolve();
        },
        navigateTo: (page: { webresourceName: string; data: string }, options: { title: string }) => {
          pages.push({ name: page.webresourceName, data: page.data, title: options.title });
          return Promise.resolve();
        },
      },
    },
  };
  vm.createContext(context);
  vm.runInContext(SCRIPT, context);
  return { pages, alerts, wizards: (context.Spaarke as { Commands: { Wizards: IWizards } }).Commands.Wizards };
}

const flush = () => new Promise(resolve => setTimeout(resolve, 0));
const dataOf = (data: string): Record<string, string> =>
  Object.fromEntries(data.split('&').map(part => part.split('=') as [string, string]).map(([k, v]) => [k, decodeURIComponent(v ?? '')]));

function rightForm(id: string) {
  return {
    data: {
      refresh: jest.fn(),
      entity: { getId: () => (id ? `{${id.toUpperCase()}}` : ''), getEntityName: () => 'sprk_ipright' },
    },
  };
}

describe('the Right actions launcher', () => {
  it('opens sprk_iprightactions for the right (bare lowercase id) and refreshes the form when it closes', async () => {
    const h = harness();
    const primary = rightForm(RIGHT);
    h.wizards.openIpRightActionsFromForm(primary);
    await flush();
    expect(h.pages).toHaveLength(1);
    expect(h.pages[0].name).toBe('sprk_iprightactions');
    expect(h.pages[0].title).toBe('Right actions');
    expect(dataOf(h.pages[0].data)).toEqual({ rightId: RIGHT, bffBaseUrl: 'https://bff.example' });
    expect(primary.data.refresh).toHaveBeenCalledTimes(1);
  });

  it('is offered to the form-level host first (in-app), and the form is refreshed when it closes', async () => {
    const open = jest.fn(() => Promise.resolve('closed'));
    const h = harness({ __sprkInAppWizardOpener: { version: 1, open } });
    const primary = rightForm(RIGHT);
    h.wizards.openIpRightActionsFromForm(primary);
    await flush();
    expect(open).toHaveBeenCalledTimes(1);
    const [name, data] = open.mock.calls[0] as unknown as [string, string];
    expect(name).toBe('sprk_iprightactions');
    expect(dataOf(data)).toEqual({ rightId: RIGHT, bffBaseUrl: 'https://bff.example' });
    expect(h.pages).toHaveLength(0);
    expect(primary.data.refresh).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['an unsaved form (no id)', rightForm('')],
    [
      'a form that throws',
      {
        data: {
          refresh: () => undefined,
          entity: {
            getId: () => {
              throw new Error('boom');
            },
          },
        },
      },
    ],
  ])('negative: %s opens nothing and says so', async (_label, primary) => {
    const h = harness();
    expect(() => h.wizards.openIpRightActionsFromForm(primary)).not.toThrow();
    await flush();
    expect(h.pages).toHaveLength(0);
    expect(h.alerts).toEqual([{ title: 'Right actions', text: 'Save the IP right first, then use Right actions.' }]);
  });
});
