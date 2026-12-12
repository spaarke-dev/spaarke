/**
 * The Worklist's "Check for new items" (on-demand Signal re-evaluation). The stated contract:
 *  - the control shows only when the service has the refresh route (a host or double without it shows none)
 *  - it shows when items were last checked, from the route, on mount
 *  - a click asks the route; while the run is in progress it says so and the button is disabled; when the run ends the lists are read
 *    again and the time updates
 *  - a click the server's cooldown answers starts no polling, says when a check can run again and reads the lists again
 *  - a failed run, a refusal (409) and a start that fails each say so; a run already in progress at mount is followed too
 *  - the service: POST / GET on /api/v1/signals/worklist/refresh, an unreadable or non-2xx answer throws (never a made-up state)
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { WorklistWidget, createWorklistService } from '..';
import type { WorklistRefreshStatus, WorklistService } from '..';
import { WorklistRefreshError, parseRefreshStatus } from '../worklistService';
import {
  REFRESH_FAILED,
  REFRESH_POLL_MS,
  REFRESH_START_FAILED,
  REFRESH_UNAVAILABLE,
  formatCheckedAt,
} from '../useWorklistRefresh';
import { fakeService } from '../__fixtures__/worklistRouteFixtures';

const TODAY = new Date(2026, 9, 9, 10, 30);
const LAST_NIGHT = new Date(2026, 9, 9, 2, 30).toISOString();
const JUST_NOW = new Date(2026, 9, 9, 10, 31).toISOString();

const state = (over: Partial<WorklistRefreshStatus> = {}): WorklistRefreshStatus => ({
  state: 'idle',
  started: false,
  lastEvaluatedOn: LAST_NIGHT,
  nextRefreshAvailableOn: null,
  ...over,
});

type RefreshDouble = WorklistService & {
  read: jest.Mock;
  startRefresh: jest.Mock<Promise<WorklistRefreshStatus>, []>;
  refreshStatus: jest.Mock<Promise<WorklistRefreshStatus>, []>;
};

function refreshService(
  start: () => Promise<WorklistRefreshStatus>,
  statuses: WorklistRefreshStatus[] = [state()]
): RefreshDouble {
  const queue = [...statuses];
  return {
    ...fakeService(),
    startRefresh: jest.fn(start),
    // Each poll takes the next answer; the last one repeats.
    refreshStatus: jest.fn(async () => (queue.length > 1 ? queue.shift()! : queue[0])),
  } as RefreshDouble;
}

async function renderWidget(service: WorklistService) {
  render(
    <FluentProvider theme={webLightTheme}>
      <WorklistWidget service={service} today={TODAY} launchWizard={jest.fn(async () => ({ opened: true }))} />
    </FluentProvider>
  );
  await screen.findByTestId('worklist-widget');
  // Let the mount's status read settle.
  await act(async () => {
    await Promise.resolve();
  });
}

const button = () => screen.getByTestId('worklist-refresh-button');
const statusText = () => screen.getByTestId('worklist-refresh-status').textContent;
const lanesReads = (service: RefreshDouble) => service.read.mock.calls.filter(([set]) => set === 'lanes').length;

async function poll() {
  await act(async () => {
    jest.advanceTimersByTime(REFRESH_POLL_MS);
    await Promise.resolve();
  });
  await act(async () => {
    await Promise.resolve();
  });
}

beforeEach(() => {
  window.localStorage.clear();
  jest.useFakeTimers();
});
afterEach(() => {
  jest.useRealTimers();
});

describe('Check for new items', () => {
  it('is not shown when the service has no refresh route', async () => {
    await renderWidget(fakeService());
    expect(screen.queryByTestId('worklist-refresh')).not.toBeInTheDocument();
  });

  it('shows when items were last checked, read from the route on mount', async () => {
    const service = refreshService(async () => state());
    await renderWidget(service);
    expect(statusText()).toBe(`Last checked ${formatCheckedAt(LAST_NIGHT, TODAY)}`);
    expect(statusText()).toMatch(/^Last checked today at /);
    expect(service.startRefresh).not.toHaveBeenCalled();
  });

  it('starts a check, shows it running, then reads the lists again and shows the new time when it completes', async () => {
    const service = refreshService(
      async () => state({ state: 'running', started: true }),
      [
        state(), // mount
        state({ state: 'running' }), // first poll
        state({ state: 'completed', lastEvaluatedOn: JUST_NOW }), // second poll
      ]
    );
    await renderWidget(service);
    const readsBefore = lanesReads(service);

    await act(async () => {
      fireEvent.click(button());
    });
    expect(service.startRefresh).toHaveBeenCalledTimes(1);
    expect(statusText()).toBe('Checking for new items…');
    expect(button()).toBeDisabled();

    await poll();
    expect(statusText()).toBe('Checking for new items…');
    expect(lanesReads(service)).toBe(readsBefore);

    await poll();
    expect(lanesReads(service)).toBe(readsBefore + 1);
    expect(button()).toBeEnabled();
    expect(statusText()).toBe(`Last checked ${formatCheckedAt(JUST_NOW, TODAY)}`);
    expect(screen.queryByTestId('worklist-refresh-notice')).not.toBeInTheDocument();
  });

  it('a click the cooldown answers polls nothing, says when a check can run again and reads the lists again', async () => {
    const next = new Date(2026, 9, 9, 10, 34).toISOString();
    const service = refreshService(async () => state({ state: 'completed', nextRefreshAvailableOn: next }));
    await renderWidget(service);
    const readsBefore = lanesReads(service);

    await act(async () => {
      fireEvent.click(button());
    });
    await poll();

    expect(service.refreshStatus).toHaveBeenCalledTimes(1); // the mount read only
    expect(screen.getByTestId('worklist-refresh-notice')).toHaveTextContent(/You can check again after/);
    expect(lanesReads(service)).toBe(readsBefore + 1);
    expect(button()).toBeEnabled();
  });

  it('says so when the run fails, and still reads the lists again', async () => {
    const service = refreshService(
      async () => state({ state: 'running', started: true }),
      [state(), state({ state: 'failed' })]
    );
    await renderWidget(service);
    const readsBefore = lanesReads(service);

    await act(async () => {
      fireEvent.click(button());
    });
    await poll();

    expect(screen.getByTestId('worklist-refresh-notice')).toHaveTextContent(REFRESH_FAILED);
    expect(lanesReads(service)).toBe(readsBefore + 1);
  });

  it('says a check on demand is not available when the route refuses (409)', async () => {
    const service = refreshService(async () => {
      throw new WorklistRefreshError('no', 409, 'ontology.signal.refresh_unavailable');
    });
    await renderWidget(service);

    await act(async () => {
      fireEvent.click(button());
    });

    expect(screen.getByTestId('worklist-refresh-notice')).toHaveTextContent(REFRESH_UNAVAILABLE);
    expect(button()).toBeEnabled();
  });

  it('says the check could not be started when the call fails', async () => {
    const service = refreshService(async () => {
      throw new WorklistRefreshError('down', 503, null);
    });
    await renderWidget(service);

    await act(async () => {
      fireEvent.click(button());
    });

    expect(screen.getByTestId('worklist-refresh-notice')).toHaveTextContent(REFRESH_START_FAILED);
  });

  it('follows a run already in progress at mount (a check another user asked for) and reads the lists again when it ends', async () => {
    const service = refreshService(
      async () => state(),
      [state({ state: 'running' }), state({ state: 'completed', lastEvaluatedOn: JUST_NOW })]
    );
    await renderWidget(service);
    expect(statusText()).toBe('Checking for new items…');
    const readsBefore = lanesReads(service);

    await poll();

    expect(lanesReads(service)).toBe(readsBefore + 1);
    expect(service.startRefresh).not.toHaveBeenCalled();
  });
});

describe('createWorklistService refresh calls', () => {
  const ok = (status: number, body: unknown) =>
    ({ ok: status < 300, status, json: async () => body }) as unknown as Response;

  it('POSTs and GETs /api/v1/signals/worklist/refresh and reads the state', async () => {
    const fetch = jest.fn(async () =>
      ok(202, { state: 'running', started: true, lastEvaluatedOn: LAST_NIGHT, runId: 'x' })
    );
    const service = createWorklistService({ fetch, baseUrl: 'https://bff.example/' });

    const started = await service.startRefresh!();
    await service.refreshStatus!();

    expect(fetch).toHaveBeenNthCalledWith(
      1,
      'https://bff.example/api/v1/signals/worklist/refresh',
      expect.objectContaining({ method: 'POST' })
    );
    expect(fetch).toHaveBeenNthCalledWith(
      2,
      'https://bff.example/api/v1/signals/worklist/refresh',
      expect.objectContaining({ method: 'GET' })
    );
    expect(started).toEqual({
      state: 'running',
      started: true,
      lastEvaluatedOn: LAST_NIGHT,
      nextRefreshAvailableOn: null,
    });
  });

  it('throws with the status and reason code on a non-2xx answer', async () => {
    const fetch = jest.fn(async () =>
      ok(409, { detail: 'Not here', reasonCode: 'ontology.signal.refresh_unavailable' })
    );
    const service = createWorklistService({ fetch, baseUrl: 'https://bff.example' });

    await expect(service.startRefresh!()).rejects.toMatchObject({
      name: 'WorklistRefreshError',
      httpStatus: 409,
      reasonCode: 'ontology.signal.refresh_unavailable',
    });
  });

  it('never makes up a state: an answer without a known state throws', () => {
    expect(() => parseRefreshStatus({ state: 'done' })).toThrow(WorklistRefreshError);
    expect(() => parseRefreshStatus(null)).toThrow(WorklistRefreshError);
  });
});
