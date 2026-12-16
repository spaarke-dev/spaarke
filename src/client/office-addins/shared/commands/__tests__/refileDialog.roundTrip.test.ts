/**
 * Task 157b: the Change / Clear protocol end to end — the PAGE's bridge (`connectRefileDialog`) wired to the PANE's
 * opener (`openRefileDialog`) through a fake Office dialog channel: `messageParent` → the pane's `dialogMessageReceived`,
 * `messageChild` → the page's `dialogParentMessageReceived`. No React; the page component has its own suite.
 */
import { REFILE_DIALOG_PAGE_PATHS, openRefileDialog, type RefileOutcome } from '../refileDialog';
import { connectRefileDialog, type DialogPageUi } from '../refile-dialog/refileDialogBridge';
import type { EntitySearchResult } from '@shared/taskpane/hooks/useEntitySearch';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';

type Handler = (arg: unknown) => void;

const COMM = 'c0c0c0c0-0000-0000-0000-00000000000c';
const CURRENT: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
};
const MATTER_ROW: EntitySearchResult = {
  id: 'bbbbbbbb-0000-0000-0000-00000000000b',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Delta v. Echo',
};

const mockFetch = jest.fn();
global.fetch = mockFetch;
const search = jest.fn<Promise<EntitySearchResult[]>, [string, string]>();

let paneHandlers: Record<string, Handler>;
let pageHandler: Handler | null;
let closed: jest.Mock;

/** The page's `Office.context.ui`: its messages reach the pane's handler, asynchronously as on a real host. */
const pageUi: DialogPageUi = {
  messageParent: (message: string) => {
    setTimeout(() => paneHandlers.dialogMessageReceived?.({ message }), 0);
  },
  addHandlerAsync: (_type, handler, callback) => {
    pageHandler = handler;
    callback?.({ status: 'succeeded' } as unknown as Office.AsyncResult<void>);
  },
};

function respond(status: number, body?: unknown): void {
  mockFetch.mockResolvedValue({
    ok: status >= 200 && status < 300,
    status,
    json: async () => {
      if (body === undefined) throw new SyntaxError('no body');
      return body;
    },
  });
}

function openPane(currentRecord: ResolvedRelatedRecord | null = CURRENT): Promise<RefileOutcome> {
  return openRefileDialog({
    communicationId: COMM,
    currentRecord,
    pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
    apiBaseUrl: 'https://bff',
    getAccessToken: jest.fn().mockResolvedValue('tok'),
    search,
  });
}

beforeEach(() => {
  mockFetch.mockReset();
  search.mockReset();
  paneHandlers = {};
  pageHandler = null;
  closed = jest.fn();
  const dialog = {
    close: closed,
    // The pane's answers reach the page's handler, asynchronously.
    messageChild: (message: string) => setTimeout(() => pageHandler?.({ message }), 0),
    addEventHandler: (type: string, handler: Handler) => {
      paneHandlers[type] = handler;
    },
  };
  const context = global.Office.context as unknown as Record<string, unknown>;
  (context.ui as Record<string, unknown>).displayDialogAsync = jest.fn(
    (_url: string, _options: unknown, callback: (result: unknown) => void) =>
      callback({ status: 'succeeded', value: dialog })
  );
  context.requirements = { isSetSupported: jest.fn().mockReturnValue(true) };
});

describe('Change / Clear protocol, page ↔ pane', () => {
  it('connect: the page says ready and receives where the email is filed', async () => {
    void openPane();
    const { init } = await connectRefileDialog(pageUi);
    expect(init).toEqual({ currentRecord: CURRENT });
  });

  it('search round-trip: the page asks, the pane searches, the page gets the rows', async () => {
    void openPane();
    search.mockResolvedValue([MATTER_ROW]);
    const { bridge } = await connectRefileDialog(pageUi);

    await expect(bridge.search('delta', 'Matter')).resolves.toEqual([MATTER_ROW]);
    expect(search).toHaveBeenCalledWith('delta', 'Matter');
  });

  it("a failed search rejects in the page with the pane's message (the picker shows it)", async () => {
    void openPane();
    search.mockRejectedValue(new Error('Search is unavailable right now.'));
    const { bridge } = await connectRefileDialog(pageUi);

    await expect(bridge.search('delta', 'Matter')).rejects.toThrow('Search is unavailable right now.');
  });

  it('Change: one PATCH with the picked record; the pane settles changed and closes the dialog', async () => {
    respond(204);
    const outcome = openPane();
    const { bridge } = await connectRefileDialog(pageUi);

    void bridge.change(MATTER_ROW);
    await expect(outcome).resolves.toMatchObject({
      kind: 'changed',
      record: { id: MATTER_ROW.id },
      documentsLeftBehind: 0,
    });
    // Task 157c: the move, then the status-only confirm (Change confirms the email).
    expect(mockFetch).toHaveBeenCalledTimes(2);
    expect(JSON.parse(mockFetch.mock.calls[0]![1].body as string)).toEqual({
      'sprk_RegardingMatter@odata.bind': `/sprk_matters(${MATTER_ROW.id})`,
    });
    expect(JSON.parse(mockFetch.mock.calls[1]![1].body as string)).toEqual({ sprk_associationstatus: 100000000 });
    expect(closed).toHaveBeenCalled();
  });

  it('Clear (sent once the page confirmed): the clear body alone, then cleared', async () => {
    respond(200, { documentsLeftBehind: 1 });
    const outcome = openPane();
    const { bridge } = await connectRefileDialog(pageUi);

    await expect(bridge.clear()).resolves.toEqual({ status: 'cleared', documentsLeftBehind: 1 });
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 1 });
    // Fix round 3 (D-R4, updated deliberately; was round 1's D-R2 confirm-then-clear): one PATCH, clearing every filing
    // of C, no status step.
    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(JSON.parse(mockFetch.mock.calls[0]![1].body as string)).not.toHaveProperty('sprk_associationstatus');
    expect(JSON.parse(mockFetch.mock.calls[0]![1].body as string)).toMatchObject({
      sprk_regardingrecordid: null,
      sprk_regardingrecordname: null,
      'sprk_RegardingMatter@odata.bind': null,
    });
  });

  it("refused: the page gets the server's detail; closing then returns refused to the pane", async () => {
    const detail = 'You cannot move this email out of a secure matter.';
    respond(403, { type: 't', title: 'Forbidden', status: 403, detail });
    const outcome = openPane();
    const { bridge } = await connectRefileDialog(pageUi);

    await expect(bridge.change(MATTER_ROW)).resolves.toEqual({ status: 'refused', detail });
    bridge.close();
    await expect(outcome).resolves.toEqual({ kind: 'refused', detail });
  });

  // Fix round 4 (updated deliberately; was "the page is told, closing returns unfinished"): an unfinished outcome ends the
  // dialog, so the pane settles and closes it and the page gets no answer.
  it('unfinished: the pane settles unfinished and closes the dialog at once', async () => {
    respond(409, { title: 'Conflict', status: 409, reasonCode: 'refile_unfinished' });
    const outcome = openPane();
    const { bridge } = await connectRefileDialog(pageUi);

    void bridge.change(MATTER_ROW);
    await expect(outcome).resolves.toEqual({ kind: 'unfinished' });
    expect(closed).toHaveBeenCalled();
  });

  it('cancel: nothing is sent to the server; the pane gets cancelled', async () => {
    const outcome = openPane();
    const { bridge } = await connectRefileDialog(pageUi);

    bridge.close();
    await expect(outcome).resolves.toEqual({ kind: 'cancelled' });
    expect(mockFetch).not.toHaveBeenCalled();
    expect(closed).toHaveBeenCalled();
  });

  it('the page cannot register its handler → connect rejects (the page says so)', async () => {
    const failingUi: DialogPageUi = {
      messageParent: jest.fn(),
      addHandlerAsync: (_t, _h, callback) => callback?.({ status: 'failed' } as unknown as Office.AsyncResult<void>),
    };
    await expect(connectRefileDialog(failingUi)).rejects.toThrow(/could not connect/);
    expect(failingUi.messageParent).not.toHaveBeenCalled();
  });
});
