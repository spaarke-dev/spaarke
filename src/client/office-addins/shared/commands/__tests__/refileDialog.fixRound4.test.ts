/**
 * Task 157 fix round 4 (PR #4356 review, F1): an `unfinished` outcome ENDS the dialog.
 *
 * After a saved move whose confirm failed (or a 409 `refile_unfinished`), C has moved, so the dialog's
 * `request.currentRecord` is stale. A further pick would build a same-type move relative to the old filing (Matter A ->
 * Project B moved; a retry with Matter C never nulls Project B, so C ends on both). So the dialog settles `unfinished` and
 * closes - the pane re-reads the filing and the next Change starts from the real one. A refused or failed Change wrote
 * nothing, so it keeps the old behaviour: shown in the dialog, the user may pick again.
 */
import { REFILE_DIALOG_PAGE_PATHS, openRefileDialog, type RefileOutcome } from '../refileDialog';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';
import type { EntitySearchResult } from '@shared/taskpane/hooks/useEntitySearch';

const COMM = 'c0c0c0c0-0000-0000-0000-00000000000c';
const CURRENT: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
  displayName: 'Acme v. Beta',
  number: 'MAT-1',
};
const MATTER_C: EntitySearchResult = {
  id: 'bbbbbbbb-0000-0000-0000-00000000000b',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Delta v. Echo',
  displayInfo: 'MAT-2',
};
const MATTER_D: EntitySearchResult = {
  id: 'dddddddd-0000-0000-0000-00000000000d',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Foxtrot v. Gulf',
  displayInfo: 'MAT-3',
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

function open(): Promise<RefileOutcome> {
  return openRefileDialog({
    communicationId: COMM,
    currentRecord: CURRENT,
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

describe('fix round 4: an unfinished outcome ends the dialog', () => {
  it('a Change whose move succeeds and whose confirm fails settles unfinished and closes; no second pick is possible', async () => {
    mockFetch.mockResolvedValueOnce(answer(204)).mockResolvedValueOnce(answer(500));
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: MATTER_C });

    expect(mockFetch).toHaveBeenCalledTimes(2);
    expect(outcome.settled()).toBe(true);
    expect(dialog.close).toHaveBeenCalled();
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });

    // The page (still alive in a host that is slow to tear it down) picks again: nothing is sent.
    await fromPage({ type: 'change', requestId: 2, record: MATTER_D });
    expect(mockFetch).toHaveBeenCalledTimes(2);
  });

  it('a Change answered 409 refile_unfinished settles unfinished and closes; no second pick is possible', async () => {
    mockFetch.mockResolvedValue(answer(409, { status: 409, reasonCode: 'refile_unfinished' }));
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: MATTER_C });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(outcome.settled()).toBe(true);
    expect(dialog.close).toHaveBeenCalled();
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });

    await fromPage({ type: 'change', requestId: 2, record: MATTER_D });
    expect(mockFetch).toHaveBeenCalledTimes(1);
  });

  it('a Clear answered 409 refile_unfinished settles unfinished and closes; no second pick is possible', async () => {
    mockFetch.mockResolvedValue(answer(409, { status: 409, reasonCode: 'refile_unfinished' }));
    const outcome = track(open());
    await fromPage({ type: 'clear', requestId: 1 });

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(outcome.settled()).toBe(true);
    expect(dialog.close).toHaveBeenCalled();
    await expect(outcome.value).resolves.toEqual({ kind: 'unfinished' });

    await fromPage({ type: 'change', requestId: 2, record: MATTER_D });
    await fromPage({ type: 'clear', requestId: 3 });
    expect(mockFetch).toHaveBeenCalledTimes(1);
  });

  it('a refused Change keeps the dialog open: the user may pick again and the second pick sends a PATCH', async () => {
    mockFetch
      .mockResolvedValueOnce(answer(403, { status: 403, detail: 'Not yours.' }))
      .mockResolvedValueOnce(answer(204))
      .mockResolvedValueOnce(answer(204));
    const outcome = track(open());
    await fromPage({ type: 'change', requestId: 1, record: MATTER_C });

    expect(sentToPage()).toContainEqual({
      type: 'apply-result',
      requestId: 1,
      result: { status: 'refused', detail: 'Not yours.' },
    });
    expect(outcome.settled()).toBe(false);
    expect(dialog.close).not.toHaveBeenCalled();
    expect(mockFetch).toHaveBeenCalledTimes(1);

    await fromPage({ type: 'change', requestId: 2, record: MATTER_D });
    expect(mockFetch).toHaveBeenCalledTimes(3);
    await expect(outcome.value).resolves.toMatchObject({ kind: 'changed' });
  });
});