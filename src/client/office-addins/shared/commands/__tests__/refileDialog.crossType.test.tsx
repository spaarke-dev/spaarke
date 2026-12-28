/**
 * Task 157, rule 5 (owner 2026-12-15 "Server fills the type"): cross-type Change.
 *
 * - **Both types offered.** The dialog's picker offers Matter AND Project for an email filed to either
 *   (`refileTargetTypesFor`); an unfiled email, or one filed to a type the picker cannot offer, still gets none.
 * - **Cross-type body.** A Change to a record of another type sends the new typed bind, the old typed lookup nulled and
 *   `sprk_regardingrecordid` = the new id, with NO type (the server's update planner fills it from the catalog,
 *   `OwnedChildWrite.PlanRegardingPairAsync` rule 5); then the status-only confirm, as today.
 * - **Same-type body unchanged.** Only the new typed bind; the server keeps the pair in step (rule 4).
 */
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { REFILE_DIALOG_PAGE_PATHS, openRefileDialog, refileTargetTypesFor } from '../refileDialog';
import { RefileDialogPage } from '../refile-dialog/RefileDialogPage';
import type { RefileDialogBridge } from '../refile-dialog/refileDialogBridge';
import type { RefileApplyResult } from '../refileDialogProtocol';
import type { EntitySearchResult } from '@shared/taskpane/hooks/useEntitySearch';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';
import { buildMoveBody } from '@shared/taskpane/services/communicationFilingService';

const COMM = 'c0c0c0c0-0000-0000-0000-00000000000c';
const MATTER: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
  displayName: 'Acme v. Beta',
  number: 'MAT-1',
};
const PROJECT: ResolvedRelatedRecord = {
  entityType: 'sprk_project',
  id: 'eeeeeeee-0000-0000-0000-00000000000e',
  name: 'Project Alpha',
  displayName: 'Project Alpha',
};
const A_PROJECT: EntitySearchResult = {
  id: 'dddddddd-0000-0000-0000-00000000000d',
  entityType: 'Project',
  logicalName: 'sprk_project',
  name: 'Project Gamma',
};
const A_MATTER: EntitySearchResult = {
  id: 'bbbbbbbb-0000-0000-0000-00000000000b',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Delta v. Echo',
};
const CONFIRM_BODY = { sprk_associationstatus: 100000000 };

type Handler = (arg: unknown) => void;
const mockFetch = jest.fn();
global.fetch = mockFetch;

let dialog: { close: jest.Mock; messageChild: jest.Mock; addEventHandler: jest.Mock };
let handlers: Record<string, Handler>;

const answer = (status: number) => ({
  ok: status >= 200 && status < 300,
  status,
  json: async () => {
    throw new SyntaxError('no body');
  },
});

async function fromPage(message: Record<string, unknown>): Promise<void> {
  handlers.dialogMessageReceived!({ message: JSON.stringify(message) });
  for (let i = 0; i < 20; i++) await Promise.resolve();
}

function open(currentRecord: ResolvedRelatedRecord) {
  return openRefileDialog({
    communicationId: COMM,
    currentRecord,
    pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
    apiBaseUrl: 'https://bff',
    getAccessToken: jest.fn().mockResolvedValue('tok'),
    search: jest.fn().mockResolvedValue([]),
  });
}

const bodies = () => mockFetch.mock.calls.map(call => JSON.parse(call[1].body as string) as Record<string, unknown>);

beforeEach(() => {
  jest.useFakeTimers();
  mockFetch.mockReset();
  handlers = {};
  dialog = {
    close: jest.fn(),
    messageChild: jest.fn(),
    addEventHandler: jest.fn((type: string, handler: Handler) => {
      handlers[type] = handler;
    }),
  };
  const context = global.Office.context as unknown as Record<string, unknown>;
  (context.ui as Record<string, unknown>).displayDialogAsync = jest.fn(
    (_url: string, _options: unknown, callback: (result: unknown) => void) =>
      callback({ status: 'succeeded', value: dialog })
  );
  context.requirements = { isSetSupported: jest.fn(() => true) };
});

afterEach(() => {
  jest.useRealTimers();
});

describe('both record types are offered', () => {
  it('refileTargetTypesFor: Matter and Project for an email filed to either; none when unfiled or filed to an invoice', () => {
    expect(refileTargetTypesFor(MATTER)).toEqual(['Matter', 'Project']);
    expect(refileTargetTypesFor(PROJECT)).toEqual(['Matter', 'Project']);
    expect(refileTargetTypesFor({ ...MATTER, entityType: 'sprk_invoice' })).toEqual([]);
    expect(refileTargetTypesFor(null)).toEqual([]);
  });

  it('the page offers a Project radio for a matter-filed email, the matter type preselected', () => {
    jest.useRealTimers();
    const bridge = {
      search: jest.fn<Promise<EntitySearchResult[]>, [string, string]>().mockResolvedValue([]),
      change: jest.fn<Promise<RefileApplyResult>, [EntitySearchResult]>(),
      clear: jest.fn<Promise<RefileApplyResult>, []>(),
      close: jest.fn(),
    } satisfies RefileDialogBridge;
    render(
      <FluentProvider theme={webLightTheme}>
        <RefileDialogPage init={{ currentRecord: MATTER }} bridge={bridge} />
      </FluentProvider>
    );
    expect(screen.getByRole('radio', { name: 'Matter' })).toBeChecked();
    expect(screen.getByRole('radio', { name: 'Project' })).toBeInTheDocument();
  });
});

describe('the bodies', () => {
  it('cross-type: the new bind, the old lookup nulled, the new id, no type and no display column', () => {
    expect(buildMoveBody({ entityType: 'sprk_project', id: A_PROJECT.id }, MATTER)).toEqual({
      'sprk_RegardingProject@odata.bind': `/sprk_projects(${A_PROJECT.id})`,
      'sprk_RegardingMatter@odata.bind': null,
      sprk_regardingrecordid: A_PROJECT.id,
    });
    expect(buildMoveBody({ entityType: 'sprk_matter', id: `{${A_MATTER.id.toUpperCase()}}` }, PROJECT)).toEqual({
      'sprk_RegardingMatter@odata.bind': `/sprk_matters(${A_MATTER.id})`,
      'sprk_RegardingProject@odata.bind': null,
      sprk_regardingrecordid: A_MATTER.id,
    });
  });

  it('same type: unchanged, only the new bind', () => {
    expect(buildMoveBody({ entityType: 'sprk_matter', id: A_MATTER.id }, MATTER)).toEqual({
      'sprk_RegardingMatter@odata.bind': `/sprk_matters(${A_MATTER.id})`,
    });
  });

  it('a cross-type Change from the dialog: the cross-type body, then the status-only confirm; settles changed', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(204));
    const outcome = open(MATTER);
    await fromPage({ type: 'change', requestId: 1, record: A_PROJECT });

    expect(bodies()).toEqual([
      {
        'sprk_RegardingProject@odata.bind': `/sprk_projects(${A_PROJECT.id})`,
        'sprk_RegardingMatter@odata.bind': null,
        sprk_regardingrecordid: A_PROJECT.id,
      },
      CONFIRM_BODY,
    ]);
    await expect(outcome).resolves.toMatchObject({ kind: 'changed', documentsLeftBehind: 0 });
  });

  it('a same-type Change from the dialog: the unchanged body, then the confirm', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(204));
    const outcome = open(MATTER);
    await fromPage({ type: 'change', requestId: 1, record: A_MATTER });

    expect(bodies()).toEqual([{ 'sprk_RegardingMatter@odata.bind': `/sprk_matters(${A_MATTER.id})` }, CONFIRM_BODY]);
    await expect(outcome).resolves.toMatchObject({ kind: 'changed' });
  });
});
