/**
 * The IP create launchers in `sprk_wizard_commands.js` - spaarke-ip-module-r1 task 042 (FR-25, DEF-19 #4021).
 *
 * The real script runs in a sandbox with a fake `Xrm` (ADR-038: only the platform seams faked), as
 * `projectMatterSubgridCommands.test.ts` does. Pinned:
 *   - the standalone launcher (home grid) opens `sprk_createiprightwizard` with no seed;
 *   - from a family form the wizard starts on that family; from a right form, on its family with the right as the parent;
 *     from a matter form, on that matter; any other host, or an unsaved form, opens it with no seed;
 *   - the launch id is bare lowercase (ADR-044) and the names are URL-encoded (an `&` cannot add a launch parameter);
 *   - the wizard is offered to the form-level host first (in-app) and the subgrid is refreshed when it closes;
 *   - negative: a form that cannot be read opens the wizard with no seed and does not throw.
 *
 * ADR-038 class: MAINTAIN.
 */
import * as fs from 'fs';
import * as path from 'path';
import * as vm from 'vm';

const REPO = path.join(__dirname, '..', '..', '..', '..', '..', '..', '..', '..');
const SCRIPT = fs.readFileSync(path.join(REPO, 'src', 'client', 'webresources', 'js', 'sprk_wizard_commands.js'), 'utf8');

const FAMILY = 'f1950000-0000-4000-8000-0000000000aa';
const RIGHT = 'a1950000-0000-4000-8000-0000000000bb';
const MATTER = 'c1950000-0000-4000-8000-0000000000cc';

interface IWizards {
  openCreateIpRightStandalone(): void;
  openCreateIpRightFromForm(primaryControl: unknown, gridControl?: unknown): void;
}

function harness(top?: unknown) {
  const pages: Array<{ name: string; data: string; title: string }> = [];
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
        openAlertDialog: () => Promise.resolve(),
        navigateTo: (page: { webresourceName: string; data: string }, options: { title: string }) => {
          pages.push({ name: page.webresourceName, data: page.data, title: options.title });
          return Promise.resolve();
        },
      },
    },
  };
  vm.createContext(context);
  vm.runInContext(SCRIPT, context);
  return { pages, wizards: (context.Spaarke as { Commands: { Wizards: IWizards } }).Commands.Wizards };
}

const flush = () => new Promise(resolve => setTimeout(resolve, 0));
const dataOf = (data: string): Record<string, string> =>
  Object.fromEntries(data.split('&').map(part => part.split('=') as [string, string]).map(([k, v]) => [k, decodeURIComponent(v ?? '')]));

function form(entity: string, id: string, name: string, attributes: Record<string, unknown> = {}) {
  return {
    data: {
      refresh: jest.fn(),
      entity: {
        getId: () => (id ? `{${id.toUpperCase()}}` : ''),
        getEntityName: () => entity,
        getPrimaryAttributeValue: () => name,
      },
    },
    getAttribute: (n: string) => (n in attributes ? { getValue: () => attributes[n] } : null),
  };
}

describe('the IP create launchers', () => {
  it('standalone: opens the wizard with only the BFF base URL', async () => {
    const h = harness();
    h.wizards.openCreateIpRightStandalone();
    await flush();
    expect(h.pages).toHaveLength(1);
    expect(h.pages[0].name).toBe('sprk_createiprightwizard');
    expect(h.pages[0].title).toBe('Create IP Right');
    expect(dataOf(h.pages[0].data)).toEqual({ bffBaseUrl: 'https://bff.example' });
  });

  it('from a family form: the wizard starts on that family (id bare lowercase, name encoded)', async () => {
    const h = harness();
    h.wizards.openCreateIpRightFromForm(form('sprk_ipfamily', FAMILY, 'Acme & Sons=1'));
    await flush();
    expect(dataOf(h.pages[0].data)).toEqual({ familyId: FAMILY, familyName: 'Acme & Sons=1', bffBaseUrl: 'https://bff.example' });
  });

  it('from a right form: its family, the right as the parent, and the type', async () => {
    const h = harness();
    h.wizards.openCreateIpRightFromForm(
      form('sprk_ipright', RIGHT, 'A right', {
        sprk_familyid: [{ id: `{${FAMILY.toUpperCase()}}`, name: 'Family F' }],
        sprk_iptype: 659490000,
      })
    );
    await flush();
    expect(dataOf(h.pages[0].data)).toEqual({
      familyId: FAMILY,
      familyName: 'Family F',
      parentId: RIGHT,
      ipType: '659490000',
      bffBaseUrl: 'https://bff.example',
    });
  });

  it('from a matter form: that matter', async () => {
    const h = harness();
    h.wizards.openCreateIpRightFromForm(form('sprk_matter', MATTER, 'Matter M'));
    await flush();
    expect(dataOf(h.pages[0].data)).toEqual({ matterId: MATTER, matterName: 'Matter M', bffBaseUrl: 'https://bff.example' });
  });

  it.each([
    ['an unsaved form (no id)', form('sprk_ipfamily', '', '')],
    ['a right form whose family cannot be read', form('sprk_ipright', RIGHT, 'A right')],
    ['another host', form('sprk_project', MATTER, 'P')],
  ])('must not fire: %s opens the wizard with no seed', async (_label, primary) => {
    const h = harness();
    h.wizards.openCreateIpRightFromForm(primary);
    await flush();
    expect(dataOf(h.pages[0].data)).toEqual({ bffBaseUrl: 'https://bff.example' });
  });

  it('negative: a form that throws opens the wizard with no seed, and does not throw', async () => {
    const h = harness();
    const broken = {
      data: {
        refresh: () => undefined,
        entity: {
          getEntityName: () => {
            throw new Error('boom');
          },
        },
      },
    };
    expect(() => h.wizards.openCreateIpRightFromForm(broken)).not.toThrow();
    await flush();
    expect(dataOf(h.pages[0].data)).toEqual({ bffBaseUrl: 'https://bff.example' });
  });

  it('is offered to the form-level host first, and the subgrid is refreshed when it closes', async () => {
    const open = jest.fn(() => Promise.resolve('closed'));
    const h = harness({ __sprkInAppWizardOpener: { version: 1, open } });
    const grid = { refresh: jest.fn() };
    const primary = form('sprk_ipfamily', FAMILY, 'F');
    h.wizards.openCreateIpRightFromForm(primary, grid);
    await flush();
    expect(open).toHaveBeenCalledTimes(1);
    expect((open.mock.calls[0] as unknown as string[])[0]).toBe('sprk_createiprightwizard');
    expect(h.pages).toHaveLength(0);
    expect(grid.refresh).toHaveBeenCalledTimes(1);
    expect(primary.data.refresh).toHaveBeenCalledTimes(1);
  });
});
