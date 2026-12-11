/**
 * CommunicationTimeline.regardingUserAction.test.tsx (bff-performance-r1 task 034, FR-04)
 *
 * Render-level check that regarding mode wires a user action in the timeline to the poll: once the poll has backed
 * off to 30 s, a pointer-down on the timeline region polls at once. The hook's own cadence rules are covered in
 * `CommunicationTimeline.characterize.poll.test.ts`; this file only pins the component wiring.
 */
import * as React from 'react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { CommunicationTimeline } from '../CommunicationTimeline';
import type { CommunicationTimelineRegardingModeProps } from '../CommunicationTimeline.types';

function jsonResponse(body: unknown): Response {
  return { ok: true, json: async () => body } as unknown as Response;
}

async function advance(ms: number) {
  await act(async () => {
    await jest.advanceTimersByTimeAsync(ms);
  });
}

describe('CommunicationTimeline (regarding mode) user action', () => {
  beforeEach(() => {
    jest.useFakeTimers();
  });

  afterEach(() => {
    jest.useRealTimers();
  });

  it('a pointer-down on the timeline while the poll is backed off fetches at once', async () => {
    const authenticatedFetch = jest
      .fn()
      .mockResolvedValue(
        jsonResponse({ entityType: 'sprk_matter', recordId: 'r1', threads: [], threadCount: 0, messageCount: 0 })
      );

    render(
      <FluentProvider theme={webLightTheme}>
        <CommunicationTimeline
          mode="regarding"
          entityType="sprk_matter"
          id="r1"
          authenticatedFetch={
            authenticatedFetch as unknown as CommunicationTimelineRegardingModeProps['authenticatedFetch']
          }
        />
      </FluentProvider>
    );

    await advance(0); // first load
    await advance(15000); // 3 unchanged polls: the cadence backs off to 30 s
    expect(authenticatedFetch).toHaveBeenCalledTimes(4);
    authenticatedFetch.mockClear();

    await advance(5000);
    expect(authenticatedFetch).not.toHaveBeenCalled(); // backed off: no 5 s poll

    fireEvent.pointerDown(screen.getByRole('region', { name: 'Communications for sprk_matter r1' }));
    await advance(0);
    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
  });
});
