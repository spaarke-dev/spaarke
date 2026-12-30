/**
 * useCandidateDisplayValues.test.tsx — the panel's candidate display values, resolved through the reader's own access.
 *
 *  - a failed read is not kept for the panel's lifetime: a later render (the targets change) reads it again, at most
 *    once per id per mount; until then, and after the retry also fails, the candidate shows by type only;
 *  - a record the read does not return (the reader cannot read it) is kept as unreadable and not read again;
 *  - with no bridge yet the candidates show by type only (not pending forever), and they resolve once it arrives.
 *
 * Names and ids here are synthetic.
 */
import * as React from 'react';
import { render, renderHook, screen, waitFor } from '@testing-library/react';
import {
  _resetDisplayNameFieldCacheForTests,
  _resetRecordNumberFieldCacheForTests,
  type IPolymorphicWebApi,
} from '@spaarke/ui-components';
import { useCandidateDisplayValues } from '../useCandidateDisplayValues';
import { candidateDisplayKey, type CandidateDisplayTarget } from '../../../logic/connections';

const M1 = 'ffffffff-0000-4000-8000-000000000001';
const M2 = 'ffffffff-0000-4000-8000-000000000002';
const M3 = 'ffffffff-0000-4000-8000-000000000003';
const K1 = candidateDisplayKey('sprk_matter', M1);
const K2 = candidateDisplayKey('sprk_matter', M2);
const K3 = candidateDisplayKey('sprk_matter', M3);

const ROWS: Record<string, Record<string, unknown>> = {
  [M1]: { sprk_mattername: 'Alpha Matter', sprk_matternumber: 'MAT-1' },
  [M2]: { sprk_mattername: 'Beta Matter', sprk_matternumber: 'MAT-2' },
};

/** A bridge whose matter reads fail while `failing()` says so. */
function bridge(failing: () => boolean): IPolymorphicWebApi & { retrieveMultipleRecords: jest.Mock } {
  return {
    retrieveMultipleRecords: jest.fn(async (entity: string, query: string) => {
      if (entity === 'sprk_recordtype_ref') {
        return {
          entities: [
            { sprk_recorddisplaynamefield: 'sprk_mattername', sprk_regardingrecordnumberfield: 'sprk_matternumber' },
          ],
        };
      }
      if (failing()) throw new Error('503 Service Unavailable');
      const ids = Array.from(query.matchAll(/eq ([0-9a-f-]{36})/g)).map(m => m[1]!);
      return { entities: ids.filter(id => ROWS[id]).map(id => ({ sprk_matterid: id, ...ROWS[id] })) };
    }),
  };
}

function matterReads(api: { retrieveMultipleRecords: jest.Mock }, id: string): number {
  return api.retrieveMultipleRecords.mock.calls.filter(([e, q]) => e === 'sprk_matter' && String(q).includes(id))
    .length;
}

const targets = (...ids: string[]): CandidateDisplayTarget[] => ids.map(id => ({ entity: 'sprk_matter', id }));

beforeEach(() => {
  _resetDisplayNameFieldCacheForTests();
  _resetRecordNumberFieldCacheForTests();
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => jest.restoreAllMocks());

describe('useCandidateDisplayValues', () => {
  it('a failed read is not kept: a later render reads it again and shows the value', async () => {
    let failing = true;
    const api = bridge(() => failing);
    const { result, rerender } = renderHook(({ t }) => useCandidateDisplayValues(api, t), {
      initialProps: { t: targets(M1) },
    });

    // The read failed: shown by type only for now (not pending forever).
    await waitFor(() => expect(result.current.get(K1)).toBeNull());

    // The service recovers; a later render (another email's candidates) reads the failed one again.
    failing = false;
    rerender({ t: targets(M1, M2) });

    await waitFor(() => expect(result.current.get(K1)).toEqual({ name: 'Alpha Matter', recordNumber: 'MAT-1' }));
    expect(result.current.get(K2)).toEqual({ name: 'Beta Matter', recordNumber: 'MAT-2' });
  });

  it('retries a failed id at most once per mount', async () => {
    const api = bridge(() => true);
    const { result, rerender } = renderHook(({ t }) => useCandidateDisplayValues(api, t), {
      initialProps: { t: targets(M1) },
    });
    await waitFor(() => expect(matterReads(api, M1)).toBeGreaterThan(0));
    await waitFor(() => expect(result.current.get(K1)).toBeNull());
    const firstAttemptReads = matterReads(api, M1);

    rerender({ t: targets(M1, M2) }); // the one retry
    await waitFor(() => expect(matterReads(api, M2)).toBeGreaterThan(0));
    await waitFor(() => expect(result.current.get(K2)).toBeNull());
    const afterRetry = matterReads(api, M1);
    expect(afterRetry).toBeGreaterThan(firstAttemptReads);

    rerender({ t: targets(M1, M3) }); // no further retry of M1
    await waitFor(() => expect(matterReads(api, M3)).toBeGreaterThan(0));
    await waitFor(() => expect(result.current.get(K3)).toBeNull());
    expect(matterReads(api, M1)).toBe(afterRetry);
    expect(result.current.get(K1)).toBeNull();
  });

  it('a record the read does not return is kept as unreadable and not read again', async () => {
    const api = bridge(() => false);
    const { result, rerender } = renderHook(({ t }) => useCandidateDisplayValues(api, t), {
      initialProps: { t: targets(M3) },
    });
    await waitFor(() => expect(result.current.get(K3)).toBeNull());
    const reads = matterReads(api, M3);

    rerender({ t: targets(M3, M1) });
    await waitFor(() => expect(result.current.get(K1)).toEqual({ name: 'Alpha Matter', recordNumber: 'MAT-1' }));
    expect(matterReads(api, M3)).toBe(reads);
  });

  it('with no bridge the candidates show by type only, and resolve once the bridge arrives', async () => {
    const api = bridge(() => false);
    const { result, rerender } = renderHook(
      ({ w }: { w: IPolymorphicWebApi | undefined }) => useCandidateDisplayValues(w, targets(M1)),
      { initialProps: { w: undefined as IPolymorphicWebApi | undefined } }
    );

    // Not pending (no entry): unreadable, so no spinner is left running.
    expect(result.current.has(K1)).toBe(true);
    expect(result.current.get(K1)).toBeNull();

    rerender({ w: api });

    await waitFor(() => expect(result.current.get(K1)).toEqual({ name: 'Alpha Matter', recordNumber: 'MAT-1' }));
  });

  // StrictMode mounts, unmounts and mounts again: a read started on the first mount must still update the remounted
  // hook, not leave the candidate pending.
  it('resolves values inside React.StrictMode', async () => {
    const api = bridge(() => false);
    function Probe(): React.JSX.Element {
      const values = useCandidateDisplayValues(api, targets(M1));
      const value = values.get(K1);
      return <span data-testid="probe">{value === undefined ? 'pending' : (value?.name ?? 'unreadable')}</span>;
    }
    render(
      <React.StrictMode>
        <Probe />
      </React.StrictMode>
    );

    await waitFor(() => expect(screen.getByTestId('probe').textContent).toBe('Alpha Matter'));
  });
});
