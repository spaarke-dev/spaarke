/**
 * useDocumentProfile — which job the Generate Profile wait follows, and which reads it shows
 * (spaarkeai-word-add-in-r1 ISS-041, GitHub #3136).
 *
 * Two defects of the wait task 137 added:
 *
 * 1. A profile job an earlier action (a version save) left running writes the document's status too, so ITS Completed ended the
 *    wait for the click that came after it, and the new job's fields showed only after Refresh. The wait now follows the job
 *    the 202 named (`GET /api/office/jobs/{jobId}`) and ends only on that job's result. The document's status is not what
 *    ends it.
 * 2. A read already in flight (`refetch()`, for example Find after Run Index) could land after the click and put the status from
 *    before it back over Pending. A read is now numbered when it is requested, and one requested before the current wait began
 *    is ignored.
 *
 * Fake timers drive the clock; the network is the mocked apiClient, as in useDocumentProfile.polling.test.tsx.
 */

import { act, renderHook } from '@testing-library/react';
import { apiClient } from '@shared/services';
import { PROFILE_POLL_INTERVAL_MS, useDocumentProfile } from '../useDocumentProfile';

jest.mock('@shared/services', () => {
  const actual = jest.requireActual('@shared/services');
  return {
    ...actual,
    apiClient: {
      get: jest.fn(),
      post: jest.fn(),
      put: jest.fn(),
      delete: jest.fn(),
      uploadFile: jest.fn(),
      configure: jest.fn(),
    },
  };
});

const mockGet = apiClient.get as jest.Mock;
const mockPost = apiClient.post as jest.Mock;

const DOC = '11111111-1111-1111-1111-111111111111';
const EARLIER_JOB = '88888888-8888-8888-8888-888888888888'; // an earlier action's profile job (a version save)
const THIS_JOB = '99999999-9999-9999-9999-999999999999'; // the job this click started
const NEXT_JOB = '77777777-7777-7777-7777-777777777777'; // the job a second click started

const FAILED = 100000004;
const PENDING = 100000001;
const COMPLETED = 100000002;

const jobRoute = (id: string) => `/api/office/jobs/${id}`;
const documentRoute = `/api/v1/documents/${DOC}`;
const doc = (summaryStatus: number, summary = '', searchIndexed: boolean | null = null) => ({
  data: { summaryStatus, summary, tldr: '', keywords: '', documentType: '', searchIndexed },
});

async function advance(ms: number) {
  await act(async () => {
    await jest.advanceTimersByTimeAsync(ms);
  });
}

async function settle() {
  await act(async () => {
    await Promise.resolve();
  });
}

/** What each route answers right now; a test changes it as the world changes. */
interface World {
  jobs: Record<string, string>;
  document: ReturnType<typeof doc>;
}

function serve(world: World) {
  mockGet.mockImplementation(async (url: string) => {
    if (url === documentRoute) return world.document;
    const id = Object.keys(world.jobs).find(key => url === jobRoute(key));
    if (id) return { status: world.jobs[id] };
    throw new Error(`unexpected read ${url}`);
  });
}

describe('useDocumentProfile — the wait ends only on the job this click started (#3136)', () => {
  beforeEach(() => {
    jest.useFakeTimers();
    mockGet.mockReset();
    mockPost.mockReset();
  });

  afterEach(() => {
    jest.useRealTimers();
  });

  async function renderOnAFailedDocument(world: World) {
    serve(world);
    const view = renderHook(() => useDocumentProfile(DOC));
    await settle();
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Failed' });
    return view;
  }

  // must-not-fire
  it('does not end the wait when an EARLIER job completes: the document reads Completed with the earlier job’s fields, this job still runs', async () => {
    const world: World = {
      jobs: { [EARLIER_JOB]: 'Running', [THIS_JOB]: 'Running' },
      document: doc(FAILED),
    };
    const view = await renderOnAFailedDocument(world);
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });

    await act(async () => {
      await view.result.current.generateProfile();
    });
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });

    // The earlier job finishes: the document now says Completed, with the EARLIER job's summary.
    world.jobs[EARLIER_JOB] = 'Completed';
    world.document = doc(COMPLETED, 'The earlier job’s summary.');
    await advance(PROFILE_POLL_INTERVAL_MS * 3);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' }); // the wait did not end
    expect(view.result.current.waitTimedOut).toBe(false);
    // Only this click's job is read, and the earlier job's route never is.
    expect(mockGet.mock.calls.map(call => call[0])).not.toContain(jobRoute(EARLIER_JOB));
    expect(mockGet).toHaveBeenCalledWith(jobRoute(THIS_JOB));
  });

  // must-fire
  it('ends the wait when THIS job completes, and shows its fields rather than the earlier job’s', async () => {
    const world: World = {
      jobs: { [EARLIER_JOB]: 'Completed', [THIS_JOB]: 'Running' },
      document: doc(COMPLETED, 'The earlier job’s summary.'),
    };
    const view = await renderOnAFailedDocument({ ...world, document: doc(FAILED) });
    world.document = doc(PENDING);
    serve(world);
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });

    await act(async () => {
      await view.result.current.generateProfile();
    });
    await advance(PROFILE_POLL_INTERVAL_MS * 2);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });

    world.jobs[THIS_JOB] = 'Completed';
    world.document = doc(COMPLETED, 'This job’s summary.');
    await advance(PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'This job’s summary.' });
  });

  it('a second click follows the NEW job only: the first click’s job completing does not end the second wait', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running', [NEXT_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);
    mockPost
      .mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB })
      .mockResolvedValueOnce({ documentId: DOC, jobId: NEXT_JOB });

    await act(async () => {
      await view.result.current.generateProfile();
    });
    await act(async () => {
      await view.result.current.generateProfile();
    });
    mockGet.mockClear();

    world.jobs[THIS_JOB] = 'Completed'; // the first click's job finishes during the second click's wait
    world.document = doc(COMPLETED, 'The first job’s summary.');
    await advance(PROFILE_POLL_INTERVAL_MS * 3);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(mockGet.mock.calls.map(call => call[0])).not.toContain(jobRoute(THIS_JOB));

    world.jobs[NEXT_JOB] = 'Completed';
    world.document = doc(COMPLETED, 'The second job’s summary.');
    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'The second job’s summary.' });
  });

  // stale reads
  it('ignores a refetch response requested before the click: the status from before it does not replace Pending', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);

    // A refetch (Find after Run Index) is in flight when the user clicks Generate Profile.
    let landStaleRead: (value: unknown) => void = () => {
      throw new Error('the stale read was not requested');
    };
    mockGet.mockImplementationOnce(
      () =>
        new Promise(resolve => {
          landStaleRead = resolve;
        })
    );
    act(() => view.result.current.refetch());
    await settle();

    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });
    await act(async () => {
      await view.result.current.generateProfile();
    });
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });

    // The stale read lands after the 202, carrying the status from before the click.
    await act(async () => {
      landStaleRead(doc(FAILED));
      await Promise.resolve();
    });

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(view.result.current.waitTimedOut).toBe(false);
  });

  it('a stale refetch that lands late does not stop the wait from ending on the job’s result', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);

    let landStaleRead: (value: unknown) => void = () => {
      throw new Error('the stale read was not requested');
    };
    mockGet.mockImplementationOnce(
      () =>
        new Promise(resolve => {
          landStaleRead = resolve;
        })
    );
    act(() => view.result.current.refetch());
    await settle();
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });
    await act(async () => {
      await view.result.current.generateProfile();
    });
    await act(async () => {
      landStaleRead(doc(COMPLETED, 'Stale summary from before the click.'));
      await Promise.resolve();
    });

    world.jobs[THIS_JOB] = 'Completed';
    world.document = doc(COMPLETED, 'The new summary.');
    await advance(PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'The new summary.' });
  });

  // A read requested after the wait began is current, but it is not this job's result: while the wait is on it may refresh the
  // search-index fields, and it never decides the outcome (C4).
  it('a refetch during the wait refreshes searchIndexed and leaves the outcome Pending when it reads Pending', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });
    await act(async () => {
      await view.result.current.generateProfile();
    });

    world.document = doc(PENDING, '', true);
    act(() => view.result.current.refetch());
    await settle();

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(view.result.current.searchIndexed).toBe(true); // the index state was still refreshed
    expect(mockGet).toHaveBeenLastCalledWith(documentRoute);
  });

  // must-not-fire: an earlier job's Completed, read during the wait, does not end it
  it('a refetch during the wait that reads an EARLIER job’s Completed does not end the wait or show its fields', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });
    await act(async () => {
      await view.result.current.generateProfile();
    });

    world.document = doc(COMPLETED, 'The earlier job’s summary.', true);
    act(() => view.result.current.refetch());
    await settle();

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(view.result.current.searchIndexed).toBe(true);

    // And this job's own Completed still ends it, with the document as it reads then.
    world.jobs[THIS_JOB] = 'Completed';
    world.document = doc(COMPLETED, 'This job’s summary.');
    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'This job’s summary.' });
  });

  it('a refetch during the wait that reads an earlier job’s Failed does not end the wait either', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });
    await act(async () => {
      await view.result.current.generateProfile();
    });

    act(() => view.result.current.refetch()); // the document still reads Failed (the status from before the click)
    await settle();

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
  });

  // must-fire: once this job's row ended the wait, a read is shown as the document says
  it('a refetch AFTER the job ended shows the document as it reads', async () => {
    const world: World = { jobs: { [THIS_JOB]: 'Running' }, document: doc(FAILED) };
    const view = await renderOnAFailedDocument(world);
    mockPost.mockResolvedValueOnce({ documentId: DOC, jobId: THIS_JOB });
    await act(async () => {
      await view.result.current.generateProfile();
    });
    world.jobs[THIS_JOB] = 'Completed';
    world.document = doc(COMPLETED, 'This job’s summary.');
    await advance(PROFILE_POLL_INTERVAL_MS);

    world.document = doc(COMPLETED, 'Edited elsewhere.');
    act(() => view.result.current.refetch());
    await settle();

    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'Edited elsewhere.' });
  });
});
