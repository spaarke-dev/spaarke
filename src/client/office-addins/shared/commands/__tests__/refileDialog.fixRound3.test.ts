/**
 * Task 157 fix round 3 (D-R4, supersedes round 1's D-R2 and round 2b's restore): **Clear never confirms.**
 *
 * Clear is the clear PATCH alone (`buildClearBody`, the nine-key null body), whatever C's association status:
 * - a Resolved C's following documents are unfiled with it by task 158's mirror, as before;
 * - a C that is not Resolved never had documents follow it (task 158), so there is nothing to unfile.
 * The outcome is the clear's own: 204/200 → cleared (with documentsLeftBehind), 403 → refused{detail},
 * 409 refile_unfinished → unfinished (the pane re-reads), anything else → error. No second PATCH, ever.
 *
 * The dialog no longer takes C's status (`communicationStatus` left the contract); the status cases below pass one anyway
 * (the round 2b request shape) to show the dialog sends the same single PATCH whatever the pane might know.
 */
import { REFILE_DIALOG_PAGE_PATHS, openRefileDialog, type RefileOutcome } from '../refileDialog';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';

const COMM = 'c0c0c0c0-0000-0000-0000-00000000000c';
const CURRENT: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
  displayName: 'Acme v. Beta',
  number: 'MAT-1',
};
const RESOLVED = 100000000;
const SUGGESTED = 100000003;

/** The nine-key null clear body for a matter-filed C (communicationFilingService.buildClearBody). */
const CLEAR_BODY = {
  'sprk_RegardingMatter@odata.bind': null,
  'sprk_RegardingProject@odata.bind': null,
  'sprk_RegardingInvoice@odata.bind': null,
  'sprk_RegardingWorkAssignment@odata.bind': null,
  sprk_regardingrecordid: null,
  sprk_regardingrecordname: null,
  sprk_regardingrecordnumber: null,
  sprk_regardingrecordurl: null,
  'sprk_RegardingRecordType@odata.bind': null,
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

const flush = async () => {
  for (let i = 0; i < 20; i++) await Promise.resolve();
};

function sentToPage(): Array<Record<string, unknown>> {
  return dialog.messageChild.mock.calls.map(([raw]) => JSON.parse(raw as string) as Record<string, unknown>);
}

async function fromPage(message: Record<string, unknown>): Promise<void> {
  handlers.dialogMessageReceived!({ message: JSON.stringify(message) });
  await flush();
}

/**
 * Opens the dialog for a matter-filed C. `status` (when given) is passed the way round 2b's pane passed it; the dialog's
 * request type no longer has the field.
 */
function open(status?: number | null): Promise<RefileOutcome> {
  const request = {
    communicationId: COMM,
    currentRecord: CURRENT,
    pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
    apiBaseUrl: 'https://bff',
    getAccessToken: jest.fn().mockResolvedValue('tok'),
    search: jest.fn().mockResolvedValue([]),
    ...(status !== undefined ? { currentStatus: status } : {}),
  };
  return openRefileDialog(request as Parameters<typeof openRefileDialog>[0]);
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

describe('D-R4: Clear never confirms — exactly one PATCH, the clear body', () => {
  it.each([
    ['a Suggested C', SUGGESTED],
    ['a Resolved C', RESOLVED],
    ['a C with no status', null],
    ['no status given (the request shape since round 3)', undefined],
  ])('%s: one PATCH, the nine-key null clear body with no status key; settles cleared', async (_label, status) => {
    mockFetch.mockResolvedValue(answer(204));
    const outcome = open(status);
    await fromPage({ type: 'clear', requestId: 1 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(bodies()[0]).toEqual(CLEAR_BODY);
    expect(bodies()[0]).not.toHaveProperty('sprk_associationstatus');
    expect(mockFetch.mock.calls[0]![0]).toContain(`/communications/${COMM}`);
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
  });

  it('200 with documentsLeftBehind → cleared with that count (the clear’s own)', async () => {
    mockFetch.mockResolvedValueOnce(answer(200, { documentsLeftBehind: 2 }));
    const outcome = track(open(SUGGESTED));
    await fromPage({ type: 'clear', requestId: 2 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 2,
      result: { status: 'cleared', documentsLeftBehind: 2 },
    });
    await expect(outcome.value).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 2 });
  });

  it.each([
    ['a Suggested C', SUGGESTED],
    ['a Resolved C', RESOLVED],
  ])('%s, clear refused (403) → refused{detail}, no second PATCH', async (_label, status) => {
    mockFetch.mockResolvedValue(answer(403, { status: 403, detail: 'Not yours.' }));
    const outcome = track(open(status));
    await fromPage({ type: 'clear', requestId: 3 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(bodies()[0]).toEqual(CLEAR_BODY);
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 3,
      result: { status: 'refused', detail: 'Not yours.' },
    });
    expect(outcome.settled()).toBe(false);
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome.value).resolves.toEqual({ kind: 'refused', detail: 'Not yours.' });
  });

  it('clear answered 409 refile_unfinished → unfinished, no second PATCH', async () => {
    mockFetch.mockResolvedValue(answer(409, { status: 409, reasonCode: 'refile_unfinished' }));
    const outcome = track(open(SUGGESTED));
    await fromPage({ type: 'clear', requestId: 4 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(bodies()[0]).toEqual(CLEAR_BODY);
    // Fix round 4 (updated deliberately; was "shown in the dialog, outcome on close"): an unfinished outcome ends the
    // dialog - it settles at once and closes, nothing is sent to the page.
    expect(outcome.settled()).toBe(true);
    expect(dialog.close).toHaveBeenCalled();
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });
  });

  it('clear faults (500) → error, no second PATCH', async () => {
    mockFetch.mockResolvedValue(answer(500));
    const outcome = track(open(SUGGESTED));
    await fromPage({ type: 'clear', requestId: 5 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(bodies()[0]).toEqual(CLEAR_BODY);
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 5,
      result: expect.objectContaining({ status: 'error' }),
    });
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome.value).resolves.toMatchObject({ kind: 'error' });
  });
});
