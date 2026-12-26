/**
 * ipSectionRegistration.test.tsx - spaarke-ip-module-r1 task 041 (FR-25).
 *
 * Pins the contract of LegalWorkspace's `ip.registration.ts` section shim (the Console IP section) and of the grid
 * configuration row it points at:
 *   1. The registration is `ip`, a grid-backed `data` section whose factory yields a content section rendering the shared
 *      `DataverseEntityViewWidget` with the IP grid configuration id (and honours per-instance overrides, as matters).
 *   2. "New" calls `navigateToWebResourceSurfaceAsync` for the `sprk_createiprightwizard` code page, with the BFF base URL,
 *      and the grid is refreshed (`refreshSignal` bumps) once the wizard closes (task 042; the task 041 hand-over).
 *   3. Negative: the shim never writes (no Xrm / WebApi, static and at runtime) and carries no hard-coded colour (ADR-021).
 *   4. The seed row `scripts/seed-data/reference/sprk_gridconfiguration.json` carries the id the shim names, reads
 *      `sprk_ipright` read-only (no aggregate, no count) with a type filter chip, and `Export-ReferenceData.ps1` exports it.
 *
 * This test lives in this package for the reason `decisionRecordsSectionRegistration.test.tsx` does: LegalWorkspace has no
 * Jest setup. The behaviour of the grid itself (type filter, uac-r2 section 3c counts) is tested in
 * `Spaarke.UI.Components/.../DataGrid/__tests__/DataGrid.ipSection.test.tsx`.
 *
 * ADR-038 class: MAINTAIN - the section id, the configuration id and the wizard name are what a deployed layout row and the
 * seeded configuration depend on.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, render, screen } from '@testing-library/react';

const widgetMock = jest.fn((_props: unknown) => null);
jest.mock(
  '@spaarke/ai-widgets/widgets/workspace/DataverseEntityViewWidget',
  () => ({
    DataverseEntityViewWidget: (props: unknown) => widgetMock(props),
  }),
  { virtual: true }
);
jest.mock('@spaarke/ui-components', () => {
  const actual = jest.requireActual('@spaarke/ui-components');
  return { ...actual, navigateToWebResourceSurfaceAsync: jest.fn(async () => ({ launched: true })) };
});
jest.mock('../../../../solutions/LegalWorkspace/src/config/runtimeConfig', () => ({
  getBffBaseUrl: jest.fn(() => 'https://bff.example.test'),
}));

import { navigateToWebResourceSurfaceAsync } from '@spaarke/ui-components';
import type { SectionFactoryContext } from '@spaarke/ui-components';
import { getBffBaseUrl } from '../../../../solutions/LegalWorkspace/src/config/runtimeConfig';
import {
  ipRegistration,
  openIpCreateWizard,
  IP_CONFIG_ID,
  IP_CREATE_WIZARD_NAME,
} from '../../../../solutions/LegalWorkspace/src/sections/ip.registration';

const REPO_ROOT = path.resolve(__dirname, '../../../../..');
const SHIM_PATH = path.join(REPO_ROOT, 'src/solutions/LegalWorkspace/src/sections/ip.registration.ts');
const SEED_PATH = path.join(REPO_ROOT, 'scripts/seed-data/reference/sprk_gridconfiguration.json');
const EXPORT_PATH = path.join(REPO_ROOT, 'scripts/seed-data/reference/Export-ReferenceData.ps1');

const navigateMock = navigateToWebResourceSurfaceAsync as unknown as jest.Mock;
const bffMock = getBffBaseUrl as unknown as jest.Mock;

/** The shim's code with block and line comments removed, so prose in the docblock cannot satisfy or fail a code check. */
const shimCode = (): string =>
  fs
    .readFileSync(SHIM_PATH, 'utf8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/^\s*\/\/.*$/gm, '');

interface WidgetProps {
  data: {
    configId: string;
    pageSize?: number;
    availableViews?: string[];
    onCreateNew?: () => void;
    refreshSignal?: number;
  };
  widgetType: string;
}

const mountSection = (context: Partial<SectionFactoryContext> = {}) => {
  const config = ipRegistration.factory(context as SectionFactoryContext);
  if (config.type !== 'content') throw new Error('the ip section must be a content section');
  const result = render(React.createElement(React.Fragment, null, config.renderContent()));
  return { config, result, props: widgetMock.mock.calls.at(-1)?.[0] as WidgetProps };
};

describe('IP section registration (task 041)', () => {
  beforeEach(() => {
    widgetMock.mockClear();
    navigateMock.mockClear();
    bffMock.mockReset();
    bffMock.mockReturnValue('https://bff.example.test');
  });

  test('registers the `ip` data section, sized and described like the other entity-view sections', () => {
    expect(ipRegistration.id).toBe('ip');
    expect(ipRegistration.label).toBe('IP');
    expect(ipRegistration.category).toBe('data');
    expect(ipRegistration.contentSizing).toBe('clamped');
    const config = ipRegistration.factory({} as SectionFactoryContext);
    expect(config.id).toBe('ip');
    expect(config.type).toBe('content');
    expect(config.hideTitle).toBe(true);
  });

  test('renders the shared entity-view widget over the IP grid configuration', () => {
    const { props } = mountSection();
    expect(widgetMock).toHaveBeenCalledTimes(1);
    expect(props.data.configId).toBe(IP_CONFIG_ID);
    expect(props.widgetType).toBe('ip-list');
    expect(typeof props.data.onCreateNew).toBe('function');
  });

  test('honours the per-instance configuration id and overrides of a layout row', () => {
    const { props } = mountSection({
      sectionInstance: {
        id: 'ip',
        configIdOverride: 'cfg-override',
        overrides: { pageSize: 50, availableViews: ['view-1'] },
      },
    } as unknown as Partial<SectionFactoryContext>);
    expect(props.data.configId).toBe('cfg-override');
    expect(props.data.pageSize).toBe(50);
    expect(props.data.availableViews).toEqual(['view-1']);
  });

  test('New opens the IP create wizard code page with the BFF base URL', async () => {
    const { props } = mountSection();
    props.data.onCreateNew?.();
    await Promise.resolve();
    expect(navigateMock).toHaveBeenCalledTimes(1);
    expect(navigateMock).toHaveBeenCalledWith({
      webresourceName: 'sprk_createiprightwizard',
      data: `bffBaseUrl=${encodeURIComponent('https://bff.example.test')}`,
      title: 'Create New IP Right',
    });
    expect(IP_CREATE_WIZARD_NAME).toBe('sprk_createiprightwizard');
  });

  test('the grid is refreshed when the wizard closes: refreshSignal starts at 0 and bumps once per closed wizard', async () => {
    let closeWizard: () => void = () => undefined;
    navigateMock.mockImplementationOnce(
      () =>
        new Promise<{ launched: boolean }>(resolve => {
          closeWizard = () => resolve({ launched: true });
        })
    );
    const { props } = mountSection();
    expect(props.data.refreshSignal).toBe(0);
    const handler = props.data.onCreateNew;

    act(() => {
      handler?.();
    });
    // The wizard is still open: nothing refreshed yet.
    expect((widgetMock.mock.calls.at(-1)?.[0] as WidgetProps).data.refreshSignal).toBe(0);
    await act(async () => {
      closeWizard();
      await Promise.resolve();
      await Promise.resolve();
    });
    expect((widgetMock.mock.calls.at(-1)?.[0] as WidgetProps).data.refreshSignal).toBe(1);
    // The handler keeps its identity across the refresh (the grid rebuilds its command list when it changes).
    expect((widgetMock.mock.calls.at(-1)?.[0] as WidgetProps).data.onCreateNew).toBe(handler);
  });

  test('New opens nothing, and does not throw, before the runtime config is initialised', async () => {
    bffMock.mockImplementation(() => {
      throw new Error('runtime config not initialised');
    });
    jest.spyOn(console, 'error').mockImplementationOnce(() => undefined);
    await expect(openIpCreateWizard()).resolves.toBe(false);
    expect(navigateMock).not.toHaveBeenCalled();
  });

  /** Presses "New" and lets the launch settle. */
  const pressNew = async () => {
    await act(async () => {
      (widgetMock.mock.calls.at(-1)?.[0] as WidgetProps).data.onCreateNew?.();
      await new Promise(resolve => setTimeout(resolve, 0));
    });
  };
  const NOT_OPENED = /New IP Right form could not be opened/;

  test.each([
    [
      'the runtime config is not initialised',
      () =>
        bffMock.mockImplementationOnce(() => {
          throw new Error('not initialised');
        }),
    ],
    ['there is no host to open it in', () => navigateMock.mockResolvedValueOnce({ launched: false })],
    ['the dialog fails', () => navigateMock.mockResolvedValueOnce({ launched: true, cancelled: true, failed: true })],
    ['the launcher rejects', () => navigateMock.mockRejectedValueOnce(new Error('host opener failed'))],
  ])('New says so when %s', async (_why, arrange) => {
    const logged = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      mountSection();
      expect(screen.queryByText(NOT_OPENED)).toBeNull();
      arrange();
      await pressNew();
      expect(screen.queryByText(NOT_OPENED)).not.toBeNull();
      // The next press that works takes the message away.
      await pressNew();
      expect(screen.queryByText(NOT_OPENED)).toBeNull();
    } finally {
      logged.mockRestore();
    }
  });

  test.each([
    ['closed or cancelled by the user', { launched: true, cancelled: true }],
    ['not opened because a wizard is already open', { launched: false, busy: true }],
  ])('New reports nothing when the wizard was %s', async (_why, outcome) => {
    navigateMock.mockResolvedValueOnce(outcome);
    mountSection();
    await pressNew();
    expect(screen.queryByText(NOT_OPENED)).toBeNull();
  });

  test('negative: no hard-coded colour and no Xrm / WebApi / record write in the shim (static)', () => {
    const code = shimCode();
    expect(code).not.toMatch(/#[0-9a-f]{3,8}\b|rgba?\(|hsla?\(/i);
    expect(code).not.toMatch(/Xrm|WebApi|createRecord|updateRecord|deleteRecord|fetch\(/);
  });

  test('negative: mounting the section and pressing New writes and reads nothing through Xrm.WebApi', async () => {
    const calls = jest.fn();
    const w = window as unknown as { Xrm?: unknown };
    w.Xrm = {
      WebApi: {
        createRecord: calls,
        updateRecord: calls,
        deleteRecord: calls,
        retrieveMultipleRecords: calls,
        retrieveRecord: calls,
      },
    };
    try {
      const { props } = mountSection();
      props.data.onCreateNew?.();
      await Promise.resolve();
      expect(calls).not.toHaveBeenCalled();
    } finally {
      delete w.Xrm;
    }
  });
});

describe('IP grid configuration seed row (task 041)', () => {
  interface SeedRow {
    sprk_gridconfigurationid: string;
    sprk_configjson: string;
    sprk_entitylogicalname: string;
    sprk_name: string;
  }
  const seedRows = (): SeedRow[] => JSON.parse(fs.readFileSync(SEED_PATH, 'utf8')).rows as SeedRow[];
  const ipRow = (): SeedRow => {
    const row = seedRows().find(r => r.sprk_gridconfigurationid === IP_CONFIG_ID);
    if (!row) throw new Error(`no seed row ${IP_CONFIG_ID}`);
    return row;
  };
  const ipConfig = () => JSON.parse(ipRow().sprk_configjson);

  test('the seed file carries exactly one row with the id the shim names, on sprk_ipright', () => {
    expect(seedRows().filter(r => r.sprk_gridconfigurationid === IP_CONFIG_ID)).toHaveLength(1);
    expect(ipRow().sprk_entitylogicalname).toBe('sprk_ipright');
  });

  test('the configuration reads sprk_ipright with an inline FetchXML that carries the type column', () => {
    const cfg = ipConfig();
    expect(cfg._version).toBe('1.0');
    expect(cfg.source.type).toBe('inline');
    const doc = new DOMParser().parseFromString(cfg.source.fetchXml, 'text/xml');
    expect(doc.querySelector('parsererror')).toBeNull();
    expect(doc.querySelector('entity')?.getAttribute('name')).toBe('sprk_ipright');
    const attributes = Array.from(doc.querySelectorAll('entity > attribute')).map(a => a.getAttribute('name'));
    expect(attributes).toEqual(expect.arrayContaining(['sprk_iprightid', 'sprk_name', 'sprk_iptype']));
    expect(cfg.source.layoutXml).toContain('name="sprk_iptype"');
  });

  test('the configuration offers a type filter chip and a read-only command bar', () => {
    const cfg = ipConfig();
    expect(cfg.filterChips).toEqual({ mode: 'allowlist', allowlist: ['sprk_iptype'] });
    expect(cfg.commandBar.showDefaultCommands.newRecord).toBe(true);
    expect(cfg.commandBar.showDefaultCommands.delete).toBe(false);
    expect(cfg.behavior.selectionMode).toBe('none');
  });

  test('negative (uac-r2 3c): the query carries no aggregate, count, group or top clause that could total unreadable rows', () => {
    const fetchXml: string = ipConfig().source.fetchXml;
    expect(fetchXml).not.toMatch(/aggregate|groupby|alias=|<fetch[^>]*(count|top|page)=/i);
  });

  test('Export-ReferenceData.ps1 exports the row, so a re-export keeps it', () => {
    expect(fs.readFileSync(EXPORT_PATH, 'utf8')).toContain(`'${IP_CONFIG_ID}'`);
  });
});
