/**
 * Task 157 fix round 1, the pane side of the dialog (`openRefileDialog`):
 *
 * - **D-R2 Clear confirms first, then clears.** The status-only PATCH `{ sprk_associationstatus: 100000000 }`, then the
 *   clear PATCH (the review panel Undo's order). A confirm that succeeds followed by a clear that fails → `unfinished`
 *   ("The move did not finish; try again") when C's prior status cannot be put back (fix round 2b: otherwise the clear's
 *   own outcome, refileDialog.restoreStatus.test.ts). A confirm that fails sends no clear.
 * - **Finding 4: X-close during apply.** A dialog closed (the host's X, or the page's close) while a Change / Clear is in
 *   flight settles with that operation's real outcome, never `cancelled`.
 * - **K3.** A Change to a record type the dialog does not offer (`refileTargetTypesFor`) is refused without a request; a
 *   message whose shape does not validate is ignored.
 */
import { REFILE_DIALOG_PAGE_PATHS, openRefileDialog, type RefileOutcome } from '../refileDialog';
import { REFILE_TARGET_NOT_ALLOWED_TEXT } from '../refileDialogProtocol';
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
const AN_INVOICE: EntitySearchResult = {
  id: 'dddddddd-0000-0000-0000-00000000000d',
  entityType: 'Invoice',
  logicalName: 'sprk_invoice',
  name: 'INV-9',
};
const CONFIRM_BODY = { sprk_associationstatus: 100000000 };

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

async function fromPage(message: Record<string, unknown> | string): Promise<void> {
  handlers.dialogMessageReceived!({ message: typeof message === 'string' ? message : JSON.stringify(message) });
  await flush();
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

/** A fetch that answers only when released. */
function heldFetch(): (value: unknown) => void {
  let release: (value: unknown) => void = () => undefined;
  mockFetch.mockImplementationOnce(() => new Promise(resolve => (release = resolve)));
  return (value: unknown) => release(value);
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

describe('D-R2: Clear confirms first, then clears', () => {
  it('two PATCHes in order: the status-only confirm, then the clear body; settles cleared', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(204));
    const outcome = open();
    await fromPage({ type: 'clear', requestId: 1 });

    expect(bodies()).toHaveLength(2);
    expect(bodies()[0]).toEqual(CONFIRM_BODY);
    expect(bodies()[1]).toHaveProperty(['sprk_RegardingMatter@odata.bind'], null);
    expect(bodies()[1]).not.toHaveProperty('sprk_associationstatus');
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
  });

  it('the clear is sent only after the confirm answered', async () => {
    const releaseConfirm = heldFetch();
    mockFetch.mockResolvedValueOnce(answer(204));
    const outcome = track(open());
    await fromPage({ type: 'clear', requestId: 1 });
    expect(mockFetch).toHaveBeenCalledTimes(1);

    releaseConfirm(answer(204));
    await flush();
    expect(mockFetch).toHaveBeenCalledTimes(2);
    await expect(outcome.value).resolves.toMatchObject({ kind: 'cleared' });
  });

  // Fix round 2b (updated deliberately): a 403 / 500 clear after the saved confirm now puts C's prior status back, and is
  // unfinished only when that restore fails too (refileDialog.restoreStatus.test.ts covers the restore that succeeds).
  // A 409 refile_unfinished clear was saved: nothing is restored.
  it.each([
    ['409 refile_unfinished', answer(409, { status: 409, reasonCode: 'refile_unfinished' }), 2],
    ['403, restore fails', answer(403, { status: 403, detail: 'No.' }), 3],
    ['500, restore fails', answer(500), 3],
  ])('confirm saved, then the clear fails (%s) → unfinished, never cleared', async (_label, failure, patches) => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(failure).mockResolvedValueOnce(answer(500));
    const outcome = track(open());
    await fromPage({ type: 'clear', requestId: 3 });

    expect(mockFetch).toHaveBeenCalledTimes(patches);
    expect(sentToPage()).toContainEqual({ type: 'apply-result', requestId: 3, result: { status: 'unfinished' } });
    expect(outcome.settled()).toBe(false);
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });
  });

  it('a refused confirm sends no clear and is reported as refused', async () => {
    mockFetch.mockResolvedValueOnce(answer(403, { status: 403, detail: 'Not yours.' }));
    const outcome = track(open());
    await fromPage({ type: 'clear', requestId: 4 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 4,
      result: { status: 'refused', detail: 'Not yours.' },
    });
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome.value).resolves.toEqual({ kind: 'refused', detail: 'Not yours.' });
  });

  it('documents left behind: the larger of the two answers', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(200, { documentsLeftBehind: 3 }))
      .mockResolvedValueOnce(answer(200, { documentsLeftBehind: 1 }));
    const outcome = open();
    await fromPage({ type: 'clear', requestId: 5 });
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 3 });
  });
});

describe('finding 4: a dialog closed while a Change / Clear is in flight settles with its real outcome', () => {
  it("Change in flight, the host's X → after the move and confirm succeed, settles changed (not cancelled)", async () => {
    const releaseMove = heldFetch();
    mockFetch.mockResolvedValueOnce(answer(204));
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });

    handlers.dialogEventReceived!({ error: 12006 });
    await flush();
    expect(outcome.settled()).toBe(false);

    releaseMove(answer(204));
    await flush();
    await expect(outcome.value).resolves.toMatchObject({ kind: 'changed', documentsLeftBehind: 0 });
    expect(mockFetch).toHaveBeenCalledTimes(2);
  });

  it("Clear in flight, the host's X → settles cleared", async () => {
    const releaseConfirm = heldFetch();
    mockFetch.mockResolvedValueOnce(answer(204));
    const outcome = track(open());
    await fromPage({ type: 'clear', requestId: 2 });

    handlers.dialogEventReceived!({ error: 12006 });
    releaseConfirm(answer(204));
    await flush();
    await expect(outcome.value).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
  });

  it("Change in flight, the host's X, then the move is refused → settles refused (not cancelled)", async () => {
    const releaseMove = heldFetch();
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });

    handlers.dialogEventReceived!({ error: 12006 });
    releaseMove(answer(403, { status: 403, detail: 'No.' }));
    await flush();
    await expect(outcome.value).resolves.toEqual({ kind: 'refused', detail: 'No.' });
  });

  it("the page's close while a Change runs → settles changed when it ends", async () => {
    const releaseMove = heldFetch();
    mockFetch.mockResolvedValueOnce(answer(204));
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: OTHER_MATTER });
    await fromPage({ type: 'close' });
    expect(outcome.settled()).toBe(false);

    releaseMove(answer(204));
    await flush();
    await expect(outcome.value).resolves.toMatchObject({ kind: 'changed' });
  });

  it("must not fire: the host's X with nothing in flight still settles cancelled", async () => {
    const outcome = open();
    await fromPage({ type: 'ready' });
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome).resolves.toEqual({ kind: 'cancelled' });
  });
});

describe('K3: the pane checks what the page asks for', () => {
  // Task 157 rule 5: a project is offered now for a matter-filed email (refileDialog.crossType.test.tsx), so the type the
  // dialog does not offer is an invoice (updated deliberately).
  it('a Change to a type the dialog does not offer (an invoice, for a matter-filed email) → refused without a request', async () => {
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 9, record: AN_INVOICE });

    expect(mockFetch).not.toHaveBeenCalled();
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 9,
      result: { status: 'error', message: REFILE_TARGET_NOT_ALLOWED_TEXT },
    });
    expect(outcome.settled()).toBe(false);
  });

  it('a Change for an unfiled email (no type offered) → refused without a request', async () => {
    void open(null);
    await fromPage({ type: 'change', requestId: 10, record: OTHER_MATTER });
    expect(mockFetch).not.toHaveBeenCalled();
  });

  it('must not fire: a same-type Change is sent', async () => {
    mockFetch.mockResolvedValue(answer(204));
    void open();
    await fromPage({ type: 'change', requestId: 11, record: OTHER_MATTER });
    expect(mockFetch).toHaveBeenCalled();
  });

  it.each([
    ['no record', { type: 'change', requestId: 12 }],
    ['a record without a logical name', { type: 'change', requestId: 13, record: { id: 'x', name: 'n', entityType: 'Matter' } }],
    ['no request id', { type: 'clear' }],
    ['not JSON', '{not json'],
  ])('a message that does not validate (%s) is ignored: no request, no answer', async (_label, message) => {
    void open();
    await fromPage(message as Record<string, unknown> | string);
    expect(mockFetch).not.toHaveBeenCalled();
    expect(sentToPage()).toEqual([]);
  });
});
