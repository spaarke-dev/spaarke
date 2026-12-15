/**
 * Task 157 fix round 2b (uac-r2 pass 1, item 1), the pane side of the dialog (`openRefileDialog`): Clear puts C's PRIOR
 * association status back when the clear fails after its confirm was saved.
 *
 * - C already Resolved (100000000) → no confirm; the clear alone.
 * - Otherwise confirm, then clear. A clear that fails after the saved confirm → one status-only PATCH with the prior status
 *   (`null` when C had none). The outcome is then the clear's own: refused{detail} on a 403, error otherwise. A restore that
 *   fails → unfinished.
 * - A clear answered 409 `refile_unfinished` has been saved (C is unfiled; some documents did not follow): nothing is restored
 *   and the outcome stays unfinished.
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
const CONFIRM_BODY = { sprk_associationstatus: RESOLVED };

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
  for (let i = 0; i < 30; i++) await Promise.resolve();
};

function sentToPage(): Array<Record<string, unknown>> {
  return dialog.messageChild.mock.calls.map(([raw]) => JSON.parse(raw as string) as Record<string, unknown>);
}

async function clearFromPage(requestId: number): Promise<void> {
  handlers.dialogMessageReceived!({ message: JSON.stringify({ type: 'clear', requestId }) });
  await flush();
}

function open(currentStatus: number | null | undefined): Promise<RefileOutcome> {
  return openRefileDialog({
    communicationId: COMM,
    currentRecord: CURRENT,
    ...(currentStatus !== undefined ? { currentStatus } : {}),
    pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
    apiBaseUrl: 'https://bff',
    getAccessToken: jest.fn().mockResolvedValue('tok'),
    search: jest.fn().mockResolvedValue([]),
  });
}

/** The dialog's outcome once the user closes it (a failure is shown in the dialog until then). */
async function closedOutcome(outcome: Promise<RefileOutcome>): Promise<RefileOutcome> {
  handlers.dialogEventReceived!({ error: 12006 });
  return outcome;
}

const bodies = () => mockFetch.mock.calls.map(call => JSON.parse(call[1].body as string) as Record<string, unknown>);
const isClearBody = (body: Record<string, unknown>) =>
  'sprk_RegardingMatter@odata.bind' in body && body['sprk_RegardingMatter@odata.bind'] === null;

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

describe('C already Resolved: no confirm', () => {
  it('one PATCH, the clear body; settles cleared', async () => {
    mockFetch.mockResolvedValueOnce(answer(204));
    const outcome = open(RESOLVED);
    await clearFromPage(1);

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(isClearBody(bodies()[0]!)).toBe(true);
    expect(bodies()[0]).not.toHaveProperty('sprk_associationstatus');
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
  });

  it('a refused clear is the clear’s refusal; nothing to restore (one PATCH)', async () => {
    mockFetch.mockResolvedValueOnce(answer(403, { status: 403, detail: 'Leaving a secure record needs F3.' }));
    const outcome = open(RESOLVED);
    await clearFromPage(2);

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 2,
      result: { status: 'refused', detail: 'Leaving a secure record needs F3.' },
    });
    await expect(closedOutcome(outcome)).resolves.toEqual({
      kind: 'refused',
      detail: 'Leaving a secure record needs F3.',
    });
  });
});

describe('the clear fails after the saved confirm: C’s prior status is put back', () => {
  it('clear refused (403) → the restore PATCH carries the prior status; outcome refused with the clear’s detail', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(204))
      .mockResolvedValueOnce(answer(403, { status: 403, detail: 'Leaving a secure record needs F3.' }))
      .mockResolvedValueOnce(answer(204));
    const outcome = open(SUGGESTED);
    await clearFromPage(3);

    expect(bodies()).toHaveLength(3);
    expect(bodies()[0]).toEqual(CONFIRM_BODY);
    expect(isClearBody(bodies()[1]!)).toBe(true);
    expect(bodies()[2]).toEqual({ sprk_associationstatus: SUGGESTED });
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 3,
      result: { status: 'refused', detail: 'Leaving a secure record needs F3.' },
    });
    await expect(closedOutcome(outcome)).resolves.toEqual({
      kind: 'refused',
      detail: 'Leaving a secure record needs F3.',
    });
  });

  it('clear faults (500) → restore, then error', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(500)).mockResolvedValueOnce(answer(204));
    const outcome = open(SUGGESTED);
    await clearFromPage(4);

    expect(bodies()).toHaveLength(3);
    expect(bodies()[2]).toEqual({ sprk_associationstatus: SUGGESTED });
    await expect(closedOutcome(outcome)).resolves.toMatchObject({ kind: 'error' });
  });

  it('clear cannot be sent (network) → restore, then error', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(204))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(answer(204));
    const outcome = open(SUGGESTED);
    await clearFromPage(5);

    expect(bodies()).toHaveLength(3);
    expect(bodies()[2]).toEqual({ sprk_associationstatus: SUGGESTED });
    await expect(closedOutcome(outcome)).resolves.toMatchObject({ kind: 'error' });
  });

  it('the restore fails → unfinished', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(204))
      .mockResolvedValueOnce(answer(403, { status: 403, detail: 'No.' }))
      .mockResolvedValueOnce(answer(500));
    const outcome = open(SUGGESTED);
    await clearFromPage(6);

    expect(bodies()).toHaveLength(3);
    expect(sentToPage()).toContainEqual({ type: 'apply-result', requestId: 6, result: { status: 'unfinished' } });
    await expect(closedOutcome(outcome)).resolves.toEqual({ kind: 'unfinished' });
  });

  it.each([
    ['null (no status)', null],
    ['not given', undefined],
  ])('prior status %s → the restore sends null', async (_label, prior) => {
    mockFetch
      .mockResolvedValueOnce(answer(204))
      .mockResolvedValueOnce(answer(403, { status: 403, detail: 'No.' }))
      .mockResolvedValueOnce(answer(204));
    const outcome = open(prior);
    await clearFromPage(7);

    expect(bodies()).toHaveLength(3);
    expect(bodies()[0]).toEqual(CONFIRM_BODY);
    expect(bodies()[2]).toEqual({ sprk_associationstatus: null });
    await expect(closedOutcome(outcome)).resolves.toEqual({ kind: 'refused', detail: 'No.' });
  });
});

describe('must not fire', () => {
  it('a clear that succeeds after the confirm restores nothing (two PATCHes)', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(204));
    const outcome = open(SUGGESTED);
    await clearFromPage(8);

    expect(bodies()).toHaveLength(2);
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
  });

  it('a refused confirm changed nothing: no clear, no restore', async () => {
    mockFetch.mockResolvedValueOnce(answer(403, { status: 403, detail: 'Not yours.' }));
    const outcome = open(SUGGESTED);
    await clearFromPage(9);

    expect(mockFetch).toHaveBeenCalledTimes(1);
    await expect(closedOutcome(outcome)).resolves.toEqual({ kind: 'refused', detail: 'Not yours.' });
  });

  it('a clear answered 409 refile_unfinished was saved (C unfiled): no restore, unfinished', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(204))
      .mockResolvedValueOnce(answer(409, { status: 409, reasonCode: 'refile_unfinished' }));
    const outcome = open(SUGGESTED);
    await clearFromPage(10);

    expect(bodies()).toHaveLength(2);
    await expect(closedOutcome(outcome)).resolves.toEqual({ kind: 'unfinished' });
  });
});
