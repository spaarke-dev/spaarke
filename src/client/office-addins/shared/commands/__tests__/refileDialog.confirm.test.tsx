/**
 * Task 157c: the 157b follow-ups on the dialog side.
 *
 * - **Change confirms the email** (157-brief, decision after 157b): after the move PATCH succeeds, the pane sends the
 *   status-only body `{ sprk_associationstatus: 100000000 }` (Resolved) to the same route, and only then settles
 *   `changed`. A status step that fails after the saved move is `unfinished` ("The move did not finish; try again"), never
 *   success. Clear sends no status step.
 * - **Picker types**: since task 157 rule 5 the dialog's picker offers Matter and Project for a filed email
 *   (`refileTargetTypesFor`; it was same-type only while cross-type Change was an open owner question); Clear is always
 *   offered when filed.
 */
import { fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { REFILE_DIALOG_PAGE_PATHS, openRefileDialog, refileTargetTypesFor, type RefileOutcome } from '../refileDialog';
import { RefileDialogPage } from '../refile-dialog/RefileDialogPage';
import type { RefileDialogBridge } from '../refile-dialog/refileDialogBridge';
import type { RefileApplyResult } from '../refileDialogProtocol';
import type { EntitySearchResult } from '@shared/taskpane/hooks/useEntitySearch';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';

const COMM = 'c0c0c0c0-0000-0000-0000-00000000000c';
const CURRENT: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
  displayName: 'Acme v. Beta',
  number: 'MAT-1',
};
const OTHER_MATTER: EntitySearchResult = {
  id: 'bbbbbbbb-0000-0000-0000-00000000000b',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Delta v. Echo',
  displayInfo: 'MAT-2',
};

type Handler = (arg: unknown) => void;
const mockFetch = jest.fn();
global.fetch = mockFetch;

let dialog: { close: jest.Mock; messageChild: jest.Mock; addEventHandler: jest.Mock };
let handlers: Record<string, Handler>;

const answer = (status: number, body?: unknown) => ({
  ok: status >= 200 && status < 300,
  status,
  json: async () => {
    if (body === undefined) throw new SyntaxError('no body');
    return body;
  },
});

function sentToPage(): Array<Record<string, unknown>> {
  return dialog.messageChild.mock.calls.map(([raw]) => JSON.parse(raw as string) as Record<string, unknown>);
}

async function fromPage(message: Record<string, unknown>): Promise<void> {
  handlers.dialogMessageReceived!({ message: JSON.stringify(message) });
  for (let i = 0; i < 20; i++) await Promise.resolve();
}

function open(currentRecord: ResolvedRelatedRecord | null = CURRENT): Promise<RefileOutcome> {
  return openRefileDialog({
    communicationId: COMM,
    currentRecord,
    pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
    apiBaseUrl: 'https://bff',
    getAccessToken: jest.fn().mockResolvedValue('tok'),
    search: jest.fn().mockResolvedValue([]),
  });
}

function track<T>(promise: Promise<T>): { settled: () => boolean; value: Promise<T> } {
  let done = false;
  void promise.then(() => (done = true));
  return { settled: () => done, value: promise };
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

describe('Change confirms the email (status-only PATCH after the move)', () => {
  it('move 204, then status 204 → two PATCHes to the same route, the second status-only; settles changed', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(204));
    const outcome = open();
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });

    expect(mockFetch).toHaveBeenCalledTimes(2);
    expect(mockFetch.mock.calls.map(call => call[0])).toEqual([
      `https://bff/api/communications/${COMM}/filing`,
      `https://bff/api/communications/${COMM}/filing`,
    ]);
    expect(bodies()).toEqual([
      { 'sprk_RegardingMatter@odata.bind': `/sprk_matters(${OTHER_MATTER.id})` },
      { sprk_associationstatus: 100000000 },
    ]);
    await expect(outcome).resolves.toMatchObject({ kind: 'changed', documentsLeftBehind: 0 });
    expect(dialog.close).toHaveBeenCalled();
  });

  it('the status step is sent only after the move answered (never in parallel)', async () => {
    let releaseMove: (value: unknown) => void = () => undefined;
    mockFetch.mockImplementationOnce(() => new Promise(resolve => (releaseMove = resolve)));
    mockFetch.mockResolvedValueOnce(answer(204));
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });
    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(outcome.settled()).toBe(false);

    releaseMove(answer(204));
    for (let i = 0; i < 20; i++) await Promise.resolve();
    expect(mockFetch).toHaveBeenCalledTimes(2);
    await expect(outcome.value).resolves.toMatchObject({ kind: 'changed' });
  });

  it('documents left behind: the larger of the two answers is reported', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(200, { documentsLeftBehind: 1 }))
      .mockResolvedValueOnce(answer(200, { documentsLeftBehind: 2 }));
    const outcome = open();
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });
    await expect(outcome).resolves.toMatchObject({ kind: 'changed', documentsLeftBehind: 2 });
  });

  it.each([
    ['409 refile_unfinished', answer(409, { status: 409, reasonCode: 'refile_unfinished' })],
    ['403', answer(403, { status: 403, detail: 'No.' })],
    ['500', answer(500)],
  ])('a status step that fails (%s) after the saved move → unfinished, never changed', async (_label, failure) => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(failure);
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 7, record: OTHER_MATTER });

    expect(sentToPage()).toContainEqual({ type: 'apply-result', requestId: 7, result: { status: 'unfinished' } });
    expect(outcome.settled()).toBe(false);
    expect(dialog.close).not.toHaveBeenCalled();
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });
  });

  it('a refused move sends no status step', async () => {
    mockFetch.mockResolvedValueOnce(answer(403, { status: 403, detail: 'No.' }));
    void open();
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });
    expect(mockFetch).toHaveBeenCalledTimes(1);
  });

  // Fix round 3 (D-R4, updated deliberately; was round 1's D-R2 confirm-then-clear): Clear never confirms.
  it('Clear (fix round 3, D-R4): the clear body alone, no status step (refileDialog.fixRound3.test.ts)', async () => {
    mockFetch.mockResolvedValue(answer(204));
    const outcome = open();
    await fromPage({ type: 'clear', requestId: 2 });
    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(bodies()[0]).not.toHaveProperty('sprk_associationstatus');
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
  });
});

// Task 157 rule 5 (owner 2026-12-15 "Server fills the type"): the picker was same-type only while cross-type Change was an
// open owner question; it now offers both types (refileDialog.crossType.test.tsx pins the bodies). Updated deliberately.
describe('picker types (both since rule 5)', () => {
  it('refileTargetTypesFor: Matter and Project for an email filed to either; nothing for an unfiled email or another type', () => {
    expect(refileTargetTypesFor(CURRENT)).toEqual(['Matter', 'Project']);
    expect(refileTargetTypesFor({ ...CURRENT, entityType: 'sprk_project' })).toEqual(['Matter', 'Project']);
    expect(refileTargetTypesFor({ ...CURRENT, entityType: 'sprk_invoice' })).toEqual([]);
    expect(refileTargetTypesFor(null)).toEqual([]);
  });

  function renderPage(currentRecord: ResolvedRelatedRecord) {
    const bridge = {
      search: jest.fn<Promise<EntitySearchResult[]>, [string, string]>().mockResolvedValue([]),
      change: jest.fn<Promise<RefileApplyResult>, [EntitySearchResult]>(),
      clear: jest.fn<Promise<RefileApplyResult>, []>(),
      close: jest.fn(),
    } satisfies RefileDialogBridge;
    render(
      <FluentProvider theme={webLightTheme}>
        <RefileDialogPage init={{ currentRecord }} bridge={bridge} />
      </FluentProvider>
    );
    return bridge;
  }

  it('filed to a matter: Matter and Project are offered; Clear is offered', () => {
    jest.useRealTimers();
    renderPage(CURRENT);
    expect(screen.getByRole('radio', { name: 'Matter' })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Project' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Clear' })).toBeInTheDocument();
  });

  it('filed to a project: Project is preselected and the search runs for Project', async () => {
    jest.useRealTimers();
    const bridge = renderPage({ ...CURRENT, entityType: 'sprk_project' });
    expect(screen.getByRole('radio', { name: 'Project' })).toBeChecked();
    fireEvent.change(screen.getByPlaceholderText('Look up related Project...'), { target: { value: 'g' } });
    fireEvent.click(screen.getByRole('button', { name: 'Search' }));
    await screen.findByRole('button', { name: 'Search' });
    expect(bridge.search).toHaveBeenCalledWith('g', 'Project');
  });

  it('filed to a type the picker cannot offer (an invoice): no picker and no Change, but Clear', () => {
    jest.useRealTimers();
    renderPage({ ...CURRENT, entityType: 'sprk_invoice', displayName: 'INV-9' });
    expect(screen.queryByRole('radio')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Change' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Clear' })).toBeInTheDocument();
  });
});
