/**
 * Task 157b: the PANE side of the Outlook Change / Clear filing dialog (`openRefileDialog`).
 *
 * The dialog opens with Quick Save's options (compact, displayInIframe) and the host theme, tells the page where the
 * email is filed (`init`, after the page's `ready`), runs the page's searches and the filing PATCH, and settles once:
 * changed / cleared at once on success; refused / unfinished / error shown in the dialog and returned on close;
 * cancelled when the user closes without a change; unavailable without DialogApi 1.2 (no Change offered at all).
 */
import { DIALOG_OPTIONS, DIALOG_SIZE } from '../quickSaveDialog';
import {
  REFILE_DIALOG_PAGE_PATHS,
  REFILE_READY_WAIT_MS,
  canChangeFilingInDialog,
  openRefileDialog,
  type RefileOutcome,
} from '../refileDialog';
import type { EntitySearchResult } from '@shared/taskpane/hooks/useEntitySearch';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';

const COMM = 'c0c0c0c0-0000-0000-0000-00000000000c';
const CURRENT: ResolvedRelatedRecord = {
  // Fix round 1 (K3): filed to a project, so the Change tests' Project row is a same-type move the pane allows.
  entityType: 'sprk_project',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
  displayName: 'Acme v. Beta',
  number: 'MAT-1',
};
const PROJECT_ROW: EntitySearchResult = {
  id: 'dddddddd-0000-0000-0000-00000000000d',
  entityType: 'Project',
  logicalName: 'sprk_project',
  name: 'Project Gamma',
  displayInfo: 'PRJ-7',
};

type Handler = (arg: unknown) => void;

const mockFetch = jest.fn();
global.fetch = mockFetch;

let displayDialogAsync: jest.Mock;
let dialogApi12: boolean;
let dialog: { close: jest.Mock; messageChild: jest.Mock; addEventHandler: jest.Mock };
let handlers: Record<string, Handler>;
let themeColours: { bodyBackgroundColor?: string } | undefined;

function sentToPage(): Array<Record<string, unknown>> {
  return dialog.messageChild.mock.calls.map(([raw]) => JSON.parse(raw as string) as Record<string, unknown>);
}

async function fromPage(message: Record<string, unknown>): Promise<void> {
  handlers.dialogMessageReceived!({ message: JSON.stringify(message) });
  // Let the pane's async handling (search / fetch) run.
  for (let i = 0; i < 10; i++) await Promise.resolve();
}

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

const search = jest.fn<Promise<EntitySearchResult[]>, [string, string]>();

function open(currentRecord: ResolvedRelatedRecord | null = CURRENT): Promise<RefileOutcome> {
  return openRefileDialog({
    communicationId: COMM,
    currentRecord,
    pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
    apiBaseUrl: 'https://bff',
    getAccessToken: jest.fn().mockResolvedValue('tok'),
    search,
  });
}

/** Records whether a promise has settled, without awaiting it. */
function track<T>(promise: Promise<T>): { settled: () => boolean; value: Promise<T> } {
  let done = false;
  void promise.then(() => (done = true));
  return { settled: () => done, value: promise };
}

beforeEach(() => {
  jest.useFakeTimers();
  mockFetch.mockReset();
  search.mockReset();
  dialogApi12 = true;
  themeColours = undefined;
  handlers = {};
  dialog = {
    close: jest.fn(),
    messageChild: jest.fn(),
    addEventHandler: jest.fn((type: string, handler: Handler) => {
      handlers[type] = handler;
    }),
  };
  displayDialogAsync = jest.fn((_url: string, _options: unknown, callback: (result: unknown) => void) =>
    callback({ status: 'succeeded', value: dialog })
  );
  const context = global.Office.context as unknown as Record<string, unknown>;
  (context.ui as Record<string, unknown>).displayDialogAsync = displayDialogAsync;
  context.requirements = {
    isSetSupported: jest.fn((name: string, version: string) =>
      name === 'DialogApi' && version === '1.2' ? dialogApi12 : true
    ),
  };
  Object.defineProperty(context, 'officeTheme', { configurable: true, get: () => themeColours });
});

afterEach(() => {
  delete (global.Office.context as unknown as Record<string, unknown>).officeTheme;
  jest.useRealTimers();
});

describe('canChangeFilingInDialog (the DialogApi 1.2 gate 157c uses to hide Change)', () => {
  it('true when DialogApi 1.2 is supported', () => {
    expect(canChangeFilingInDialog()).toBe(true);
  });

  it('false without DialogApi 1.2', () => {
    dialogApi12 = false;
    expect(canChangeFilingInDialog()).toBe(false);
  });

  it('false when the requirement check throws', () => {
    (global.Office.context as unknown as Record<string, unknown>).requirements = {
      isSetSupported: () => {
        throw new Error('no requirements API');
      },
    };
    expect(canChangeFilingInDialog()).toBe(false);
  });

  it('without DialogApi 1.2 the opener opens nothing and says unavailable', async () => {
    dialogApi12 = false;
    await expect(open()).resolves.toEqual({ kind: 'unavailable' });
    expect(displayDialogAsync).not.toHaveBeenCalled();
  });
});

describe('opening the dialog', () => {
  it("uses Quick Save's options: compact, displayInIframe (imported, not copied)", () => {
    void open();
    expect(displayDialogAsync.mock.calls[0]![1]).toEqual({ ...DIALOG_OPTIONS });
    expect(displayDialogAsync.mock.calls[0]![1]).toMatchObject({ ...DIALOG_SIZE, displayInIframe: true });
  });

  it('opens the host page on the pane origin and passes a dark host theme', () => {
    themeColours = { bodyBackgroundColor: '#292929' };
    void open();
    const url = new URL(displayDialogAsync.mock.calls[0]![0] as string);
    expect(url.origin).toBe('https://localhost:3000');
    expect(url.pathname).toBe('/outlook/refile-dialog.html');
    expect(url.searchParams.get('theme')).toBe('dark');
  });

  it('passes a light host theme; puts nothing about the email in the URL', () => {
    themeColours = { bodyBackgroundColor: '#ffffff' };
    void open();
    const url = new URL(displayDialogAsync.mock.calls[0]![0] as string);
    expect(url.searchParams.get('theme')).toBe('light');
    expect([...url.searchParams.keys()]).toEqual(['theme']);
  });

  it('a dialog that cannot open → unavailable', async () => {
    displayDialogAsync.mockImplementation((_u: string, _o: unknown, cb: (r: unknown) => void) =>
      cb({ status: 'failed', error: { code: 12007 } })
    );
    await expect(open()).resolves.toEqual({ kind: 'unavailable' });
  });

  it('a page that never reports ready → closed and unavailable', async () => {
    const outcome = open();
    jest.advanceTimersByTime(REFILE_READY_WAIT_MS);
    await expect(outcome).resolves.toEqual({ kind: 'unavailable' });
    expect(dialog.close).toHaveBeenCalled();
  });

  it("on the page's ready, tells it where the email is filed (init)", async () => {
    void open();
    await fromPage({ type: 'ready' });
    expect(sentToPage()).toEqual([{ type: 'init', currentRecord: CURRENT }]);
  });
});

describe('search round-trip', () => {
  it("runs the page's search with the pane's search and answers with the rows", async () => {
    void open();
    search.mockResolvedValue([PROJECT_ROW]);
    await fromPage({ type: 'search', requestId: 7, query: 'gam', entityType: 'Project' });
    expect(search).toHaveBeenCalledWith('gam', 'Project');
    expect(sentToPage()).toContainEqual({ type: 'search-result', requestId: 7, results: [PROJECT_ROW] });
  });

  it('a failed search is answered with its message', async () => {
    void open();
    search.mockRejectedValue(new Error('Search is unavailable right now.'));
    await fromPage({ type: 'search', requestId: 8, query: 'x', entityType: 'Matter' });
    expect(sentToPage()).toContainEqual({
      type: 'search-error',
      requestId: 8,
      message: 'Search is unavailable right now.',
    });
  });

  it('a search for a type the dialog does not offer is ignored', async () => {
    void open();
    await fromPage({ type: 'search', requestId: 9, query: 'x', entityType: 'Contact' });
    expect(search).not.toHaveBeenCalled();
  });
});

describe('Change', () => {
  it('PATCHes the move body; on 204 settles changed with the picked record and closes the dialog', async () => {
    respond(204);
    const outcome = open();
    await fromPage({ type: 'change', requestId: 1, record: PROJECT_ROW });

    // Task 157c: the move, then the status-only confirm (refileDialog.confirm.test.tsx pins the second body).
    expect(mockFetch).toHaveBeenCalledTimes(2);
    const [url, init] = mockFetch.mock.calls[0]!;
    expect(url).toBe(`https://bff/api/communications/${COMM}/filing`);
    expect(JSON.parse(init.body as string)).toEqual({
      'sprk_RegardingProject@odata.bind': `/sprk_projects(${PROJECT_ROW.id})`,
    });
    await expect(outcome).resolves.toEqual({
      kind: 'changed',
      record: {
        entityType: 'sprk_project',
        id: PROJECT_ROW.id,
        name: 'Project Gamma',
        displayName: 'Project Gamma',
        number: 'PRJ-7',
      },
      documentsLeftBehind: 0,
    });
    expect(dialog.close).toHaveBeenCalled();
  });

  it('200 documentsLeftBehind → settles changed with N, and the dialog stays open to say so', async () => {
    respond(200, { documentsLeftBehind: 2 });
    const outcome = open();
    await fromPage({ type: 'change', requestId: 2, record: PROJECT_ROW });

    await expect(outcome).resolves.toMatchObject({ kind: 'changed', documentsLeftBehind: 2 });
    expect(dialog.close).not.toHaveBeenCalled();
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 2,
      result: expect.objectContaining({ status: 'changed', documentsLeftBehind: 2 }),
    });
  });

  it("403 → the server's detail goes to the dialog; nothing settles until the dialog closes, then refused", async () => {
    const detail = 'You need Append To on Project Gamma. Nothing was changed.';
    respond(403, { type: 't', title: 'Forbidden', status: 403, detail });
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 3, record: PROJECT_ROW });

    expect(sentToPage()).toContainEqual({ type: 'apply-result', requestId: 3, result: { status: 'refused', detail } });
    expect(outcome.settled()).toBe(false);
    expect(dialog.close).not.toHaveBeenCalled();

    await fromPage({ type: 'close' });
    await expect(outcome.value).resolves.toEqual({ kind: 'refused', detail });
  });

  // Fix round 4 (updated deliberately; was "shown in the dialog, outcome on close"): an unfinished outcome ends the dialog.
  it('409 refile_unfinished → settles unfinished at once and closes the dialog (the pane re-reads the filing)', async () => {
    respond(409, { title: 'Conflict', status: 409, detail: 'x', reasonCode: 'refile_unfinished' });
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 4, record: PROJECT_ROW });

    expect(outcome.settled()).toBe(true);
    expect(dialog.close).toHaveBeenCalled();
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });
  });
});

describe('Clear', () => {
  it('PATCHes the clear body; on 204 settles cleared and closes the dialog', async () => {
    respond(204);
    const outcome = open();
    await fromPage({ type: 'clear', requestId: 5 });

    // Fix round 3 (D-R4, updated deliberately; was round 1's D-R2 confirm-then-clear): the clear body alone (every filing
    // of C), no status step.
    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(JSON.parse(mockFetch.mock.calls[0]![1].body as string)).toHaveProperty(['sprk_RegardingMatter@odata.bind'], null);
    expect(JSON.parse(mockFetch.mock.calls[0]![1].body as string)).not.toHaveProperty('sprk_associationstatus');
    await expect(outcome).resolves.toEqual({ kind: 'cleared', documentsLeftBehind: 0 });
    expect(dialog.close).toHaveBeenCalled();
  });

  it('an email that is not filed cannot be cleared: nothing is sent', async () => {
    void open(null);
    await fromPage({ type: 'clear', requestId: 6 });
    expect(mockFetch).not.toHaveBeenCalled();
    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 6,
      result: expect.objectContaining({ status: 'error' }),
    });
  });
});

describe('Cancel and close', () => {
  it("the page's Cancel → closed, cancelled, nothing sent", async () => {
    const outcome = open();
    await fromPage({ type: 'ready' });
    await fromPage({ type: 'close' });
    await expect(outcome).resolves.toEqual({ kind: 'cancelled' });
    expect(dialog.close).toHaveBeenCalled();
    expect(mockFetch).not.toHaveBeenCalled();
  });

  it("the host's close button (12006) → cancelled, nothing sent", async () => {
    const outcome = open();
    await fromPage({ type: 'ready' });
    handlers.dialogEventReceived!({ error: 12006 });
    await expect(outcome).resolves.toEqual({ kind: 'cancelled' });
    expect(mockFetch).not.toHaveBeenCalled();
  });

  it('a page that failed to load before it listened (12002) → unavailable', async () => {
    const outcome = open();
    handlers.dialogEventReceived!({ error: 12002 });
    await expect(outcome).resolves.toEqual({ kind: 'unavailable' });
  });

  it('a second change after a success is refused by the pane without a request', async () => {
    respond(200, { documentsLeftBehind: 1 });
    void open();
    await fromPage({ type: 'change', requestId: 1, record: PROJECT_ROW });
    await fromPage({ type: 'clear', requestId: 2 });
    // The change's move + its status confirm (task 157c); the clear sends nothing.
    expect(mockFetch).toHaveBeenCalledTimes(2);
  });
});
