/**
 * The Project ↔ Matter subgrid commands — unified-access-control-r2 task 195 (#2352; owner decision 2026-10-31: a matter
 * is added to a project's matter list, and a project to a matter's, through the Create wizards only).
 *
 * `src/client/webresources/js/sprk_wizard_commands.js` (deployed as `sprk_wizard_commands`) runs in a sandbox with a fake
 * `Xrm` (ADR-038: the real script, only the platform seams faked), as `secureChildRibbonScript.test.ts` does. The two
 * entity ribbons that use it are read as files. Pinned:
 *   - only a subgrid of the N:N `sprk_Project_Matter_nn` counts as the link grid; any other subgrid, or one whose
 *     relationship cannot be read, keeps the platform commands;
 *   - "New" on that subgrid opens the matching wizard (project form → Create Matter, matter form → Create Project) with
 *     the form's record, and refreshes the subgrid when the dialog closes;
 *   - the form-level "Create Matter" / "Create Project" launchers send the record's name too (the wizard pre-selects a
 *     partner launch record and shows its name);
 *   - the solution copy of the script is the source copy;
 *   - in both ribbons, the platform "New" and both "Add Existing" commands carry the not-the-link-grid rule, and the
 *     wizard command carries the link-grid rule.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as vm from 'vm';

const REPO = path.join(__dirname, '..', '..', '..', '..', '..', '..', '..', '..');
const SOURCE = path.join(REPO, 'src', 'client', 'webresources', 'js', 'sprk_wizard_commands.js');
const SOLUTION = path.join(REPO, 'src', 'dataverse', 'solutions', 'SpaarkeMaster');
const SCRIPT = fs.readFileSync(SOURCE, 'utf8');

const HOST_ID = 'a1950000-0000-4000-8000-0000000000aa';

interface IWizards {
  isProjectMatterLinkGrid(selectedControl: unknown): boolean;
  isNotProjectMatterLinkGrid(selectedControl: unknown): boolean;
  openLinkedWizardFromSubGrid(primaryControl: unknown, selectedControl: unknown): void;
  openCreateMatterWizard(primaryControl: unknown): void;
  openCreateProjectWizard(primaryControl: unknown): void;
  openCreateReportCardFromForm(primaryControl: unknown): void;
}

interface IHarness {
  wizards: IWizards;
  pages: Array<{ name: string; data: string; title: string }>;
  /** Every navigateTo call's two arguments, as passed. */
  navigations: Array<{ pageInput: unknown; options: unknown }>;
  alerts: Array<{ title: string; text: string }>;
}

function harness(options: { top?: unknown } = {}): IHarness {
  const h: IHarness = { wizards: undefined as unknown as IWizards, pages: [], navigations: [], alerts: [] };
  const win: Record<string, unknown> = {
    localStorage: { getItem: () => null },
    getComputedStyle: () => ({ backgroundColor: '' }),
  };
  if ('top' in options) win.top = options.top;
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
        retrieveRecord: () => Promise.resolve({ sprk_mattername: 'Acme & Co' }),
      },
      Navigation: {
        openAlertDialog: (a: { title: string; text: string }) => {
          h.alerts.push(a);
          return Promise.resolve();
        },
        navigateTo: (page: { webresourceName: string; data: string }, options: { title: string }) => {
          h.pages.push({ name: page.webresourceName, data: page.data, title: options.title });
          h.navigations.push({ pageInput: page, options });
          return Promise.resolve();
        },
      },
    },
  };
  vm.createContext(context);
  vm.runInContext(SCRIPT, context);
  h.wizards = (context.Spaarke as { Commands: { Wizards: IWizards } }).Commands.Wizards;
  return h;
}

function gridOf(relationshipName: string | null | 'throw') {
  return {
    refresh: jest.fn(),
    getRelationship: () => {
      if (relationshipName === 'throw') throw new Error('not a relationship grid');
      return relationshipName === null ? null : { name: relationshipName, relationshipType: 1 };
    },
  };
}

function formOf(entity: string, name = 'Host record', id = HOST_ID) {
  return {
    data: {
      refresh: jest.fn(),
      entity: {
        getId: () => (id ? `{${id.toUpperCase()}}` : ''),
        getEntityName: () => entity,
        getPrimaryAttributeValue: () => name,
      },
    },
  };
}

const flush = () => new Promise(resolve => setTimeout(resolve, 0));

function dataOf(data: string): Record<string, string> {
  const out: Record<string, string> = {};
  for (const part of data.split('&')) {
    const [k, v] = part.split('=');
    out[k] = decodeURIComponent(v ?? '');
  }
  return out;
}

describe('sprk_wizard_commands.js — which subgrid is the Project ↔ Matter link grid (task 195)', () => {
  it.each(['sprk_Project_Matter_nn', 'sprk_project_matter_nn'])('%s is the link grid', name => {
    const { wizards } = harness();
    expect(wizards.isProjectMatterLinkGrid(gridOf(name))).toBe(true);
    expect(wizards.isNotProjectMatterLinkGrid(gridOf(name))).toBe(false);
  });

  it.each([
    ['another relationship', 'sprk_matter_account'],
    ['no relationship (a view grid)', null],
    ['an unreadable relationship', 'throw'],
  ])('%s keeps the platform commands', (_label, name) => {
    const { wizards } = harness();
    expect(wizards.isProjectMatterLinkGrid(gridOf(name as string | null | 'throw'))).toBe(false);
    expect(wizards.isNotProjectMatterLinkGrid(gridOf(name as string | null | 'throw'))).toBe(true);
  });

  it('a control with no getRelationship keeps the platform commands', () => {
    const { wizards } = harness();
    expect(wizards.isProjectMatterLinkGrid({})).toBe(false);
    expect(wizards.isNotProjectMatterLinkGrid(undefined)).toBe(true);
  });
});

describe('sprk_wizard_commands.js — "New" on the link grid opens the matching wizard (task 195)', () => {
  it.each([
    ['sprk_project', 'sprk_creatematterwizard', 'Create New Matter'],
    ['sprk_matter', 'sprk_createprojectwizard', 'Create New Project'],
  ])('on a %s form it opens %s with the form record as the association', async (host, page, title) => {
    const h = harness();
    const grid = gridOf('sprk_Project_Matter_nn');
    const form = formOf(host, 'Acme & Co');

    h.wizards.openLinkedWizardFromSubGrid(form, grid);
    await flush();
    await flush();

    expect(h.pages).toHaveLength(1);
    expect(h.pages[0].name).toBe(page);
    expect(h.pages[0].title).toBe(title);
    expect(dataOf(h.pages[0].data)).toEqual({
      entityType: host,
      entityId: HOST_ID.toUpperCase(),
      recordName: 'Acme & Co',
      bffBaseUrl: 'https://bff.example',
    });
    expect(grid.refresh).toHaveBeenCalledTimes(1);
    expect(form.data.refresh).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['another table', formOf('account')],
    ['an unsaved record', formOf('sprk_project', 'New', '')],
  ])('opens nothing on %s', async (_label, form) => {
    const h = harness();
    h.wizards.openLinkedWizardFromSubGrid(form, gridOf('sprk_Project_Matter_nn'));
    await flush();
    expect(h.pages).toEqual([]);
  });
});

describe('the Project ↔ Matter ribbons (task 195)', () => {
  it('the solution copy of the script is the source copy', () => {
    const solutionCopy = fs.readFileSync(path.join(SOLUTION, 'WebResources', 'sprk_wizard_commands'), 'utf8');
    expect(solutionCopy.replace(/\r\n/g, '\n')).toBe(SCRIPT.replace(/\r\n/g, '\n'));
  });

  it.each([
    ['sprk_Matter', 'sprk_matter'],
    ['sprk_Project', 'sprk_project'],
  ])(
    '%s: the platform New / Add Existing are off on the link grid; the wizard command is on it only',
    (folder, entity) => {
      const xml = fs.readFileSync(path.join(SOLUTION, 'Entities', folder, 'RibbonDiff.xml'), 'utf8');
      const doc = new DOMParser().parseFromString(xml, 'application/xml');
      const command = (id: string) =>
        Array.from(doc.getElementsByTagName('CommandDefinition')).find(c => c.getAttribute('Id') === id);
      const enableRules = (id: string) =>
        Array.from(command(id)?.getElementsByTagName('EnableRule') ?? []).map(r => r.getAttribute('Id'));
      const prefix = `sprk.ProjectMatterLink.${entity}`;

      for (const platform of [
        'Mscrm.AddNewRecordFromSubGridStandard',
        'Mscrm.AddExistingRecordFromSubGridAssociated',
        'Mscrm.AddExistingRecordFromSubGridStandard',
      ]) {
        expect(enableRules(platform)).toContain(`${prefix}.NotLinkGrid.EnableRule`);
      }
      expect(enableRules(`${prefix}.New.Command`)).toEqual([`${prefix}.IsLinkGrid.EnableRule`]);

      const ruleFunction = (id: string) =>
        Array.from(doc.getElementsByTagName('EnableRule'))
          .find(r => r.getAttribute('Id') === id && r.getElementsByTagName('CustomRule').length > 0)
          ?.getElementsByTagName('CustomRule')[0];
      expect(ruleFunction(`${prefix}.IsLinkGrid.EnableRule`)?.getAttribute('FunctionName')).toBe(
        'Spaarke.Commands.Wizards.isProjectMatterLinkGrid'
      );
      expect(ruleFunction(`${prefix}.IsLinkGrid.EnableRule`)?.getAttribute('Default')).toBe('false');
      expect(ruleFunction(`${prefix}.NotLinkGrid.EnableRule`)?.getAttribute('FunctionName')).toBe(
        'Spaarke.Commands.Wizards.isNotProjectMatterLinkGrid'
      );
      expect(ruleFunction(`${prefix}.NotLinkGrid.EnableRule`)?.getAttribute('Default')).toBe('true');

      const button = Array.from(doc.getElementsByTagName('CustomAction')).find(
        a => a.getAttribute('Id') === `${prefix}.SubGrid.New.CustomAction`
      );
      expect(button?.getAttribute('Location')).toBe(`Mscrm.SubGrid.${entity}.MainTab.Management.Controls._children`);
    }
  );
});

describe('sprk_wizard_commands.js — the form-level Create launchers send the record name (task 195)', () => {
  it.each([
    ['openCreateProjectWizard', 'sprk_matter', 'sprk_createprojectwizard', 'Create New Project'],
    ['openCreateMatterWizard', 'sprk_project', 'sprk_creatematterwizard', 'Create New Matter'],
  ] as const)('%s on a %s form sends entityType, entityId and recordName', async (command, host, page, title) => {
    const h = harness();

    h.wizards[command](formOf(host, 'Acme & Co'));
    await flush();
    await flush();

    expect(h.pages).toHaveLength(1);
    expect(h.pages[0].name).toBe(page);
    expect(h.pages[0].title).toBe(title);
    const sent = dataOf(h.pages[0].data);
    expect(sent.entityType).toBe(host);
    expect(sent.entityId.toLowerCase()).toBe(HOST_ID); // the host cleans case (launchAssociationFromParams)
    expect(sent.recordName).toBe('Acme & Co');
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// field-mapping-server-write-path-r1 task 051 r1 (owner OQ-1, 2026-11-26): the Report Card form's "+New Report Card".
// ---------------------------------------------------------------------------------------------------------------------

function reportCardForm(lookups: Record<string, { id: string; name: string; entityType: string } | null>) {
  return {
    data: {
      refresh: jest.fn(),
      entity: { getId: () => '{RC}', getEntityName: () => 'sprk_reportcard', getPrimaryAttributeValue: () => 'RC' },
    },
    getAttribute: (name: string) =>
      name in lookups ? { getValue: () => (lookups[name] ? [lookups[name]] : null) } : null,
  };
}

describe('sprk_wizard_commands.js - the Report Card form opens the Report Card wizard under its parent (owner OQ-1)', () => {
  it('opens sprk_createreportcardwizard filed under the matter the form names', async () => {
    const h = harness();
    h.wizards.openCreateReportCardFromForm(
      reportCardForm({
        sprk_regardingmatter: {
          id: '{AB12CD34-0000-4000-8000-000000000001}',
          name: 'Acme v. Beta',
          entityType: 'sprk_matter',
        },
        sprk_regardingproject: null,
      })
    );
    await flush();
    expect(h.alerts).toEqual([]);
    expect(h.pages).toHaveLength(1);
    expect(h.pages[0].name).toBe('sprk_createreportcardwizard');
    expect(h.pages[0].title).toBe('Create New Report Card');
    expect(dataOf(h.pages[0].data)).toMatchObject({
      entityType: 'sprk_matter',
      entityId: 'ab12cd34-0000-4000-8000-000000000001',
      recordName: 'Acme v. Beta',
      bffBaseUrl: 'https://bff.example',
    });
  });

  it('falls back to the project the form names when it names no matter', async () => {
    const h = harness();
    h.wizards.openCreateReportCardFromForm(
      reportCardForm({
        sprk_regardingmatter: null,
        sprk_regardingproject: { id: 'P1', name: 'Proj', entityType: 'sprk_project' },
      })
    );
    await flush();
    expect(dataOf(h.pages[0].data)).toMatchObject({ entityType: 'sprk_project', entityId: 'p1', recordName: 'Proj' });
  });

  it('opens nothing and says so when the form names no parent (there is no unfiled report card)', async () => {
    const h = harness();
    h.wizards.openCreateReportCardFromForm(reportCardForm({ sprk_regardingmatter: null, sprk_regardingproject: null }));
    await flush();
    expect(h.pages).toEqual([]);
    expect(h.alerts).toHaveLength(1);
    expect(h.alerts[0].text).toMatch(/created from its matter/);
  });

  it('is on the Create-privilege launcher list for sprk_reportcard', () => {
    const launchers = JSON.parse(
      fs.readFileSync(
        path.join(REPO, 'infrastructure', 'dataverse', 'ribbon', 'CreatePrivilegeRibbons', 'create-launchers.json'),
        'utf8'
      )
    );
    expect(launchers.launchers['Spaarke.Commands.Wizards.openCreateReportCardFromForm']).toBe('sprk_reportcard');
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// spaarke-mda-darkmode-theme-r3 task 061 (FR-20; ADR-006 revision 2.4): an in-scope wizard is offered to the form-level
// wizard host's published opener (window.top.__sprkInAppWizardOpener, task 060) first; navigateTo is the fallback.
// ---------------------------------------------------------------------------------------------------------------------

type OpenStatus = 'closed' | 'busy' | 'not-handled';

/** A published opener (version 1) that answers `status`; `open` records its calls. */
function openerOf(status: OpenStatus | (() => unknown)) {
  return {
    version: 1,
    isAlive: () => true,
    open: jest.fn((..._args: unknown[]) => (typeof status === 'function' ? status() : Promise.resolve(status))),
  };
}

/** The top window carrying `opener` under the published name. */
const topWith = (opener: unknown) => ({ __sprkInAppWizardOpener: opener });

const settle = async () => {
  for (let i = 0; i < 6; i++) await flush();
};

function call(h: IHarness, command: string, args: unknown[]): void {
  (h.wizards as unknown as Record<string, (...a: unknown[]) => unknown>)[command](...args);
}

const RC_FORM = () =>
  reportCardForm({
    sprk_regardingmatter: {
      id: '{AB12CD34-0000-4000-8000-000000000001}',
      name: 'Acme & Co',
      entityType: 'sprk_matter',
    },
    sprk_regardingproject: null,
  });

/** Every launcher of this script whose wizard is in scope: [command, args factory, web resource]. */
const IN_SCOPE_LAUNCHERS: Array<[string, () => unknown[], string]> = [
  ['openCreateMatterWizard', () => [formOf('sprk_project', 'Acme & Co')], 'sprk_creatematterwizard'],
  ['openCreateProjectWizard', () => [formOf('sprk_matter', 'Acme & Co')], 'sprk_createprojectwizard'],
  ['openCreateEventWizard', () => [formOf('sprk_matter')], 'sprk_createeventwizard'],
  ['openCreateTodoWizard', () => [formOf('sprk_matter')], 'sprk_createtodowizard'],
  ['openDocumentUploadWizard', () => [formOf('sprk_matter')], 'sprk_documentuploadwizard'],
  ['openSummarizeFilesWizard', () => [formOf('sprk_matter')], 'sprk_summarizefileswizard'],
  ['openCreateReportCardFromForm', () => [RC_FORM()], 'sprk_createreportcardwizard'],
  [
    'openLinkedWizardFromSubGrid',
    () => [formOf('sprk_project', 'Acme & Co'), gridOf('sprk_Project_Matter_nn')],
    'sprk_creatematterwizard',
  ],
  ['openCreateMatterStandalone', () => [], 'sprk_creatematterwizard'],
  ['openCreateProjectStandalone', () => [], 'sprk_createprojectwizard'],
  ['openCreateEventStandalone', () => [], 'sprk_createeventwizard'],
  ['openCreateTodoStandalone', () => [], 'sprk_createtodowizard'],
  ['openCreateWorkAssignmentStandalone', () => [], 'sprk_createworkassignmentwizard'],
];

/** The launchers that stay on navigateTo whatever the host says: Find Similar, Playbook Library, the email page. */
const NAVIGATE_TO_ONLY_LAUNCHERS: Array<[string, () => unknown[], string]> = [
  ['openFindSimilarDialog', () => [formOf('sprk_matter')], 'sprk_findsimilar'],
  ['openPlaybookLibrary', () => [formOf('sprk_matter')], 'sprk_playbooklibrary'],
  ['openPlaybookWithIntent', () => [formOf('sprk_matter'), 'summarize'], 'sprk_playbooklibrary'],
  ['openNewEmailStandalone', () => [], 'sprk_emailpage'],
];

/** What the launcher passes navigateTo with no host on the form (today's call). */
async function navigateToCallOf(command: string, args: () => unknown[]) {
  const h = harness();
  call(h, command, args());
  await settle();
  expect(h.navigations).toHaveLength(1);
  return h.navigations[0] as { pageInput: { webresourceName: string; data: string }; options: Record<string, unknown> };
}

describe('sprk_wizard_commands.js - in-app hand-off to the form-level host (task 061)', () => {
  it.each(IN_SCOPE_LAUNCHERS)(
    '%s: the opener gets the same web resource and data navigateTo would get, and navigateTo is not called',
    async (command, args, page) => {
      const today = await navigateToCallOf(command, args);
      const opener = openerOf('closed');
      const h = harness({ top: topWith(opener) });

      call(h, command, args());
      await settle();

      expect(opener.open).toHaveBeenCalledTimes(1);
      expect(opener.open).toHaveBeenCalledWith(page, today.pageInput.data);
      expect(today.pageInput.webresourceName).toBe(page);
      expect(h.navigations).toEqual([]);
    }
  );

  it('the launch data reaches the opener as navigateTo gets it: values encoded once, the string not re-encoded, no token', async () => {
    const opener = openerOf('closed');
    const h = harness({ top: topWith(opener) });
    h.wizards.openCreateMatterWizard(formOf('sprk_project', 'Acme & Co'));
    await settle();

    const data = opener.open.mock.calls[0][1] as string;
    expect(data).toBe(
      `entityType=sprk_project&entityId=${HOST_ID.toUpperCase()}&recordName=Acme%20%26%20Co` +
        `&bffBaseUrl=${encodeURIComponent('https://bff.example')}`
    );
    expect(opener.open.mock.calls[0]).toHaveLength(2); // name and data only
    expect(data).not.toMatch(/token|bearer|authorization/i);
  });

  it('after an in-app wizard closes, the form and the launching subgrid refresh as after the dialog', async () => {
    const form = formOf('sprk_project', 'Acme & Co');
    const grid = gridOf('sprk_Project_Matter_nn');
    const h = harness({ top: topWith(openerOf('closed')) });

    h.wizards.openLinkedWizardFromSubGrid(form, grid);
    await settle();

    expect(form.data.refresh).toHaveBeenCalledTimes(1);
    expect(grid.refresh).toHaveBeenCalledTimes(1);
    expect(h.navigations).toEqual([]); // the refresh came from the in-app close, not a dialog
  });

  it('busy: opens nothing more (no navigateTo) and refreshes nothing', async () => {
    const form = formOf('sprk_matter');
    const opener = openerOf('busy');
    const h = harness({ top: topWith(opener) });

    h.wizards.openCreateEventWizard(form);
    await settle();

    expect(opener.open).toHaveBeenCalledTimes(1);
    expect(h.navigations).toEqual([]);
    expect(form.data.refresh).not.toHaveBeenCalled();
  });

  const FALLBACKS: Array<[string, () => unknown]> = [
    ['no window.top', () => undefined],
    ['no opener on the top window', () => ({})],
    ['an opener of another version', () => topWith({ ...openerOf('closed'), version: 2 })],
    ['an opener with no open function', () => topWith({ version: 1, open: 'x' })],
    [
      'a cross-origin top window (reading it throws)',
      () =>
        Object.defineProperty({}, '__sprkInAppWizardOpener', {
          get: () => {
            throw new Error('SecurityError: cross-origin');
          },
        }),
    ],
    ['an opener that reports not-handled', () => topWith(openerOf('not-handled'))],
    [
      'an opener whose open throws',
      () =>
        topWith(
          openerOf(() => {
            throw new Error('boom');
          })
        ),
    ],
    ['an opener whose open rejects', () => topWith(openerOf(() => Promise.reject(new Error('boom'))))],
    ['an opener that answers something else', () => topWith(openerOf(() => Promise.resolve(undefined)))],
  ];

  it.each(FALLBACKS)(
    '%s: navigateTo runs with the same arguments as today and the form refreshes after',
    async (_label, top) => {
      for (const [command, args] of IN_SCOPE_LAUNCHERS) {
        const today = await navigateToCallOf(command, args);
        const h = harness({ top: top() });
        const launchArgs = args();

        expect(() => call(h, command, launchArgs)).not.toThrow();
        await settle();

        expect(h.navigations).toEqual([today]);
        const form = launchArgs[0] as { data?: { refresh: jest.Mock } } | undefined;
        if (form?.data) expect(form.data.refresh).toHaveBeenCalledTimes(1);
      }
    }
  );

  it("with no host, every launch keeps today's navigateTo call: page input and dialog options", async () => {
    const h = harness();
    h.wizards.openCreateMatterWizard(formOf('sprk_project', 'Acme & Co'));
    await settle();
    expect(h.navigations).toEqual([
      {
        pageInput: {
          pageType: 'webresource',
          webresourceName: 'sprk_creatematterwizard',
          data:
            `entityType=sprk_project&entityId=${HOST_ID.toUpperCase()}&recordName=Acme%20%26%20Co` +
            `&bffBaseUrl=${encodeURIComponent('https://bff.example')}`,
        },
        options: {
          target: 2,
          width: { value: 60, unit: '%' },
          height: { value: 70, unit: '%' },
          title: 'Create New Matter',
        },
      },
    ]);
  });

  it.each(NAVIGATE_TO_ONLY_LAUNCHERS)(
    "%s is never offered to the host and keeps today's navigateTo call",
    async (command, args, page) => {
      const today = await navigateToCallOf(command, args);
      const opener = openerOf('closed');
      const h = harness({ top: topWith(opener) });

      call(h, command, args());
      await settle();

      expect(opener.open).not.toHaveBeenCalled();
      expect(h.navigations).toEqual([today]);
      expect(today.pageInput.webresourceName).toBe(page);
    }
  );

  it('offers the same eleven wizards as sprk_secure_child_ribbon.js', () => {
    const listOf = (text: string, name: string) => {
      const block = new RegExp(`${name} = \\{([^}]*)\\}`).exec(text);
      if (!block) throw new Error(`${name} not found`);
      return Array.from(block[1].matchAll(/(sprk_\w+): true/g), m => m[1]).sort();
    };
    const secureChild = fs.readFileSync(path.join(path.dirname(SOURCE), 'sprk_secure_child_ribbon.js'), 'utf8');
    const eleven = [
      'sprk_createeventwizard',
      'sprk_createinvoicewizard',
      // spaarke-ip-module-r1 task 042
      'sprk_createiprightwizard',
      'sprk_creatematterwizard',
      'sprk_createprojectwizard',
      'sprk_createreportcardwizard',
      'sprk_createtodowizard',
      'sprk_createworkassignmentwizard',
      'sprk_documentuploadwizard',
      // spaarke-ip-module-r1, right-actions slice
      'sprk_iprightactions',
      'sprk_summarizefileswizard',
    ];
    expect(listOf(SCRIPT, 'var IN_APP_WIZARDS')).toEqual(eleven);
    expect(listOf(secureChild, 'ns.IN_APP_WIZARDS')).toEqual(eleven);
  });
});
