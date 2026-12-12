/**
 * DI-045 (#2098) — a push that outruns the server's time budget is continued by the client.
 *
 * The server writes one child at a time and stops starting children once its budget is spent, returning the ones it never
 * started as `notAttemptedChildIds`. The client sends those again as `childIds`, until none remain, and shows one combined result.
 * Covered: the parse of `notAttemptedChildIds` (strings only); the continuation sums the rounds and sends exactly the ids it was
 * given; the no-progress guard; the round cap; a failed continuation keeps what was written and is flagged apart from a time stop;
 * a request without `childIds` is never continued (no silent switch to family mode); a preview is never continued; the panel
 * shows progress and says how many were not pushed, or could not be confirmed after a failed continuation.
 */

import * as React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { RecordFamilyActionPanel } from '../RecordFamilyActionPanel';
import {
  buildPushRequest,
  MAX_PUSH_ROUNDS,
  parsePushResponse,
  pushFieldMappingsInRounds,
  PUSH_PATH,
} from '../recordFamilyPushService';
import type { IPushRequest } from '../recordFamilyPushService';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const MATTER = 'aaaaaaaa-0000-0000-0000-000000000001';
const SOURCE = { table: 'sprk_matter', id: MATTER };
const id = (n: number) => `eeeeeeee-0000-0000-0000-${String(n).padStart(12, '0')}`;
const ids = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, i) => id(from + i));

const json = (status: number, body: unknown): Response =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body }) as unknown as Response;

/** One apply round's body. */
const round = (over: Record<string, unknown> = {}) => ({
  success: true,
  updatedCount: 0,
  failedCount: 0,
  errors: [],
  ...over,
});

const REQUEST: IPushRequest = buildPushRequest(SOURCE, 'sprk_event', {
  preview: false,
  includeAssignedTo: false,
  childIds: ids(1, 5),
});

/** A server that answers each apply request with the next scripted body; records what it was sent. */
function scripted(bodies: Array<unknown | Error>) {
  const sent: IPushRequest[] = [];
  let next = 0;
  const fetchFn = throwingAuthenticatedFetch((url, init) => {
    expect(url).toBe(PUSH_PATH);
    sent.push(JSON.parse(String(init?.body)) as IPushRequest);
    const body = bodies[Math.min(next++, bodies.length - 1)];
    if (body instanceof Error) throw body;
    return json(200, body);
  });
  return { fetchFn, sent };
}

describe('parsePushResponse — notAttemptedChildIds', () => {
  it('reads the ids the server did not start, keeping strings only', () => {
    const parsed = parsePushResponse(round({ notAttemptedChildIds: [id(2), 7, null, { a: 1 }, id(3)] }));
    expect(parsed.notAttemptedChildIds).toEqual([id(2), id(3)]);
  });

  it('is empty when absent or not a list', () => {
    expect(parsePushResponse(round()).notAttemptedChildIds).toEqual([]);
    expect(parsePushResponse(round({ notAttemptedChildIds: 'x' })).notAttemptedChildIds).toEqual([]);
    expect(parsePushResponse(round({ notAttemptedChildIds: null })).notAttemptedChildIds).toEqual([]);
  });
});

describe('pushFieldMappingsInRounds', () => {
  let warn: jest.SpyInstance;
  beforeEach(() => {
    warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => warn.mockRestore());

  it('makes one request when the server attempted every child', async () => {
    const { fetchFn, sent } = scripted([round({ updatedCount: 5 })]);

    const result = await pushFieldMappingsInRounds(fetchFn, REQUEST);

    expect(sent).toHaveLength(1);
    expect(result.updatedCount).toBe(5);
    expect(result.notPushedCount).toBe(0);
  });

  it('sends the not-attempted ids again, exactly, and sums the rounds', async () => {
    const { fetchFn, sent } = scripted([
      round({
        updatedCount: 2,
        failedCount: 1,
        errors: [{ recordId: id(1), error: 'first round error' }],
        notAttemptedChildIds: [id(4), id(5)],
        skippedRuleCount: 1,
        oneTimeRuleColumns: ['sprk_a'],
      }),
      round({
        updatedCount: 1,
        failedCount: 1,
        errors: [{ recordId: id(4), error: 'second round error' }],
        notAttemptedChildIds: [id(5)],
        skippedRuleCount: 1,
        oneTimeRuleColumns: ['SPRK_A', 'sprk_b'],
        refusedChildIds: [id(9)],
      }),
      round({ updatedCount: 1, errors: [], skippedRuleCount: 1 }),
    ]);
    const progress: Array<[number, number]> = [];

    const result = await pushFieldMappingsInRounds(fetchFn, REQUEST, (done, total) => progress.push([done, total]));

    expect(sent.map(s => s.childIds)).toEqual([ids(1, 5), [id(4), id(5)], [id(5)]]);
    expect(sent.every(s => s.preview === false && s.sourceRecordId === MATTER && s.targetEntity === 'sprk_event')).toBe(
      true
    );
    expect(result.updatedCount).toBe(4);
    expect(result.failedCount).toBe(2);
    expect(result.errors.map(e => e.error)).toEqual(['first round error', 'second round error']);
    expect(result.refusedChildIds).toEqual([id(9)]);
    expect(result.oneTimeRuleColumns).toEqual(['sprk_a', 'sprk_b']);
    expect(result.skippedRuleCount).toBe(1); // a per-push count, not summed over rounds
    expect(result.notAttemptedChildIds).toEqual([]);
    expect(result.notPushedCount).toBe(0);
    expect(result.success).toBe(true);
    expect(progress).toEqual([
      [3, 5],
      [4, 5],
    ]);
  });

  it('stops when a round leaves as many children as it was sent, and reports them as not pushed', async () => {
    const { fetchFn, sent } = scripted([
      round({ updatedCount: 1, notAttemptedChildIds: ids(2, 5) }),
      round({ updatedCount: 0, notAttemptedChildIds: ids(2, 5) }), // no progress
      round({ updatedCount: 4 }),
    ]);

    const result = await pushFieldMappingsInRounds(fetchFn, REQUEST);

    expect(sent).toHaveLength(2);
    expect(result.notPushedCount).toBe(4);
    expect(result.continuationFailed).toBe(false);
    expect(result.notAttemptedChildIds).toEqual(ids(2, 5));
    expect(result.updatedCount).toBe(1);
  });

  it('stops when a round leaves MORE children than it was sent', async () => {
    const { fetchFn, sent } = scripted([
      round({ updatedCount: 1, notAttemptedChildIds: [id(2), id(3)] }),
      round({ notAttemptedChildIds: [id(2), id(3), id(4)] }),
    ]);

    const result = await pushFieldMappingsInRounds(fetchFn, REQUEST);

    expect(sent).toHaveLength(2);
    expect(result.notPushedCount).toBe(3);
  });

  it(`stops after ${MAX_PUSH_ROUNDS} rounds even while each round makes progress`, async () => {
    // Round n leaves (20 - n) children: always fewer than it was sent, never done.
    const bodies = Array.from({ length: 30 }, (_, n) =>
      round({ updatedCount: 1, notAttemptedChildIds: ids(1, 20 - (n + 1)) })
    );
    const { fetchFn, sent } = scripted(bodies);

    const result = await pushFieldMappingsInRounds(fetchFn, { ...REQUEST, childIds: ids(1, 20) });

    expect(MAX_PUSH_ROUNDS).toBe(10);
    expect(sent).toHaveLength(10);
    expect(result.updatedCount).toBe(10);
    expect(result.notPushedCount).toBe(10);
    expect(result.continuationFailed).toBe(false);
  });

  it('keeps what the earlier rounds wrote when a later request fails, and reports the rest as not pushed', async () => {
    const { fetchFn, sent } = scripted([
      round({ updatedCount: 2, notAttemptedChildIds: [id(3), id(4), id(5)] }),
      new Error('network down'),
    ]);

    const result = await pushFieldMappingsInRounds(fetchFn, REQUEST);

    expect(sent).toHaveLength(2);
    expect(result.updatedCount).toBe(2);
    expect(result.notPushedCount).toBe(3);
    expect(result.continuationFailed).toBe(true);
  });

  it('does not flag a continuation failure when every request succeeds', async () => {
    const { fetchFn } = scripted([round({ updatedCount: 5 })]);

    expect((await pushFieldMappingsInRounds(fetchFn, REQUEST)).continuationFailed).toBe(false);
  });

  it('sends a request without childIds once, and reports the children the server did not start as not pushed', async () => {
    const { fetchFn, sent } = scripted([
      round({ updatedCount: 2, notAttemptedChildIds: [id(3), id(4)] }),
      round({ updatedCount: 2 }),
    ]);
    const ordinary: IPushRequest = { ...REQUEST, childIds: undefined };

    const result = await pushFieldMappingsInRounds(fetchFn, ordinary);

    expect(sent).toHaveLength(1);
    expect(sent[0].childIds).toBeUndefined();
    expect(result.updatedCount).toBe(2);
    expect(result.notPushedCount).toBe(2);
    expect(result.continuationFailed).toBe(false);
  });

  it('rejects when the FIRST request fails', async () => {
    const { fetchFn } = scripted([new Error('network down')]);

    await expect(pushFieldMappingsInRounds(fetchFn, REQUEST)).rejects.toThrow('network down');
  });

  it('never continues a preview', async () => {
    const { fetchFn, sent } = scripted([round({ preview: true, notAttemptedChildIds: [id(2)] })]);

    const result = await pushFieldMappingsInRounds(fetchFn, { ...REQUEST, preview: true });

    expect(sent).toHaveLength(1);
    expect(result.preview).toBe(true);
  });
});

describe('RecordFamilyActionPanel — a push that continues', () => {
  let warn: jest.SpyInstance;
  beforeEach(() => {
    warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => warn.mockRestore());

  const CHANGES = ids(1, 3).map(recordId => ({
    recordId,
    name: `Hearing ${recordId.slice(-1)}`,
    column: 'sprk_clientreference',
    from: 'OLD',
    to: 'NEW',
    flags: [],
  }));

  const previewBody = {
    success: true,
    preview: true,
    updatedCount: 0,
    failedCount: 0,
    skippedNoWriteCount: 0,
    truncated: false,
    skippedRuleCount: 0,
    changes: CHANGES,
    errors: [],
  };

  function renderPanel(applyBodies: unknown[]) {
    const sent: IPushRequest[] = [];
    let next = 0;
    const fetchFn = throwingAuthenticatedFetch((_url, init) => {
      const body = JSON.parse(String(init?.body)) as IPushRequest;
      sent.push(body);
      return json(200, body.preview ? previewBody : applyBodies[Math.min(next++, applyBodies.length - 1)]);
    });
    const onApplied = jest.fn();
    render(
      <FluentProvider theme={webLightTheme}>
        <RecordFamilyActionPanel
          open
          onClose={jest.fn()}
          action="push"
          source={SOURCE}
          rows={ids(1, 3).map(rowId => ({ table: 'sprk_event', id: rowId }))}
          authenticatedFetch={fetchFn}
          onApplied={onApplied}
        />
      </FluentProvider>
    );
    return { sent, onApplied };
  }

  it('sends the rest again and shows one combined result', async () => {
    const { sent, onApplied } = renderPanel([
      round({ updatedCount: 1, notAttemptedChildIds: [id(2), id(3)] }),
      round({ updatedCount: 2 }),
    ]);

    fireEvent.click(await screen.findByRole('button', { name: 'Update 3 records' }));

    expect(await screen.findByText('3 records were updated.')).toBeTruthy();
    const applies = sent.filter(b => !b.preview);
    expect(applies.map(a => a.childIds)).toEqual([ids(1, 3), [id(2), id(3)]]);
    expect(onApplied).toHaveBeenCalledWith({ updatedCount: 3, failedCount: 0, failedTables: [] });
  });

  it('says how many records were not pushed, and that pushing again continues, when the continuation cannot finish', async () => {
    renderPanel([
      round({ updatedCount: 1, notAttemptedChildIds: [id(2), id(3)] }),
      round({ updatedCount: 0, notAttemptedChildIds: [id(2), id(3)] }), // no progress
    ]);

    fireEvent.click(await screen.findByRole('button', { name: 'Update 3 records' }));

    expect(
      await screen.findByText(
        /1 record was updated\. 2 records were not pushed because the update took too long\. Push again to continue with them\./
      )
    ).toBeTruthy();
    expect(screen.queryByText(/could not be confirmed/)).toBeNull();
  });

  it('says the records could not be confirmed, not that the update took too long, when a follow-up request fails', async () => {
    const sent: IPushRequest[] = [];
    let applies = 0;
    const fetchFn = throwingAuthenticatedFetch((_url, init) => {
      const body = JSON.parse(String(init?.body)) as IPushRequest;
      sent.push(body);
      if (body.preview) return json(200, previewBody);
      if (applies++ === 0) return json(200, round({ updatedCount: 1, notAttemptedChildIds: [id(2), id(3)] }));
      throw new Error('network down');
    });
    render(
      <FluentProvider theme={webLightTheme}>
        <RecordFamilyActionPanel
          open
          onClose={jest.fn()}
          action="push"
          source={SOURCE}
          rows={ids(1, 3).map(rowId => ({ table: 'sprk_event', id: rowId }))}
          authenticatedFetch={fetchFn}
        />
      </FluentProvider>
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Update 3 records' }));

    expect(
      await screen.findByText(/1 record was updated\. 2 records could not be confirmed\. Push again to continue\./)
    ).toBeTruthy();
    expect(screen.queryByText(/took too long/)).toBeNull();
  });
});
