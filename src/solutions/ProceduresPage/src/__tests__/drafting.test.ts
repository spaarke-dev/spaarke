/**
 * Drafting (ebilling-r1 task 196; design note 7b, ontology-r1 condition 1 and point C, coordinator decision 1): the state from
 * `draftingInProgress` and the marker, the poll of `GET /procedures/{id}` with the marker read once at the end, and its bound.
 */

import {
  DRAFT_POLL_LIMIT_MS,
  isDraftedRead,
  markerAppliesTo,
  markersAfterReload,
  pollDrafting,
  resolveDraftingState,
  resolveDraftingStates,
  versionsToWatch,
} from '../services/drafting';
import type { ApiResult, ProcedureView, RuleSetRead } from '../services/procedureApi';
import { RULESET_ID, V1, V2, failed, offline, ok, ruleSetRead, version, view } from './testKit';

function clock() {
  let t = 0;
  return { now: () => t, sleep: jest.fn(async (ms: number) => { t += ms; }) };
}

function sequence<T>(...results: ApiResult<T>[]) {
  const fn = jest.fn<Promise<ApiResult<T>>, []>();
  for (const r of results) fn.mockResolvedValueOnce(r);
  fn.mockResolvedValue(results[results.length - 1]);
  return fn;
}

const withFlag = (flag: boolean | null | undefined): ApiResult<ProcedureView> => ok(view([version({ id: V1, draftingInProgress: flag })]));

describe('the drafted marker', () => {
  it('null is not drafted; a list (empty included) is', () => {
    expect(isDraftedRead(ruleSetRead(null))).toBe(false);
    expect(isDraftedRead(ruleSetRead([]))).toBe(true);
  });

  it('applies only to the highest-numbered version', () => {
    const v = view([version({ id: V1, versionNumber: 1, status: 'Active' }), version({ id: V2, versionNumber: 2, status: 'Draft' })]);
    expect(markerAppliesTo(v, { id: V2 })).toBe(true);
    expect(markerAppliesTo(v, { id: V1 })).toBe(false);
  });
});

describe('resolveDraftingState', () => {
  it('true: "Drafting…", whatever else is known', () => {
    expect(resolveDraftingState({ draftingInProgress: true }, true, undefined, false)).toBe('pending');
  });

  it('false: the marker means done; no marker on a version started here means it did not finish; otherwise nothing', () => {
    expect(resolveDraftingState({ draftingInProgress: false }, true, 'pending', true)).toBe('drafted');
    expect(resolveDraftingState({ draftingInProgress: false }, false, 'pending', true)).toBe('didNotFinish');
    expect(resolveDraftingState({ draftingInProgress: false }, false, undefined, false)).toBe('none');
  });

  it('null or absent: the marker, then what this page knows (the fallback)', () => {
    for (const flag of [null, undefined]) {
      expect(resolveDraftingState({ draftingInProgress: flag }, true, undefined, false)).toBe('drafted');
      expect(resolveDraftingState({ draftingInProgress: flag }, false, 'pending', true)).toBe('pending');
      expect(resolveDraftingState({ draftingInProgress: flag }, false, undefined, false)).toBe('none');
    }
  });
});

describe('pollDrafting after the 202', () => {
  const deps = (readProcedure: jest.Mock, readMarker: jest.Mock, cancelled = false) => ({
    versionId: V1, readProcedure, readMarker, ...clock(), isCancelled: () => cancelled,
  });

  it('polls the Procedure until draftingInProgress is false, then reads the marker once: done', async () => {
    const readProcedure = sequence(
      withFlag(true), offline<ProcedureView>(),
      failed<ProcedureView>(403, null, { reasonCode: 'sdap.access.error.system_failure' }), // #4351: no answer is not a refusal
      withFlag(false));
    const readMarker = sequence(ok(ruleSetRead([])));
    await expect(pollDrafting(deps(readProcedure, readMarker))).resolves.toEqual({ kind: 'drafted' });
    expect(readProcedure).toHaveBeenCalledTimes(4);
    expect(readMarker).toHaveBeenCalledTimes(1);
  });

  it('false with no marker: the run did not finish (it may have failed)', async () => {
    const readMarker = sequence(ok(ruleSetRead(null)));
    await expect(pollDrafting(deps(sequence(withFlag(false)), readMarker))).resolves.toEqual({ kind: 'didNotFinish' });
    expect(readMarker).toHaveBeenCalledTimes(1);
  });

  it('unknown (null or an older server without the field): falls back to the marker on each read', async () => {
    const readMarker = sequence(ok(ruleSetRead(null)), ok(ruleSetRead(null)), ok(ruleSetRead([])));
    await expect(pollDrafting(deps(sequence(withFlag(null), withFlag(undefined)), readMarker))).resolves.toEqual({ kind: 'drafted' });
    expect(readMarker).toHaveBeenCalledTimes(3);
  });

  it('is bounded: while the run stays pending it stops with "not finished" within the limit', async () => {
    const d = deps(sequence(withFlag(true)), jest.fn());
    await expect(pollDrafting(d)).resolves.toEqual({ kind: 'notFinished' });
    expect(d.now()).toBeLessThanOrEqual(DRAFT_POLL_LIMIT_MS);
    expect(d.readMarker).not.toHaveBeenCalled();
  });

  it('a refused read (403, 404, eBilling off) stops at once with the failure', async () => {
    for (const r of [failed<ProcedureView>(403, null), failed<ProcedureView>(404, 'procedure.not_found'), failed<ProcedureView>(503, 'ebilling.disabled')]) {
      expect((await pollDrafting(deps(sequence(r), jest.fn()))).kind).toBe('readRefused');
    }
  });

  it('stops when the page goes away', async () => {
    const readProcedure = jest.fn();
    await expect(pollDrafting(deps(readProcedure, jest.fn(), true))).resolves.toEqual({ kind: 'cancelled' });
    expect(readProcedure).not.toHaveBeenCalled();
  });
});

describe('the marker after a reload', () => {
  const v = view([version({ id: V1, versionNumber: 1, status: 'Active' }), version({ id: V2, versionNumber: 2, status: 'Draft' })]);

  it('is read for the Draft it applies to', async () => {
    const read = jest.fn().mockResolvedValue(ok(ruleSetRead([])));
    await expect(markersAfterReload(v, read)).resolves.toEqual({ [V2]: true });
    expect(read).toHaveBeenCalledWith(RULESET_ID);
  });

  it('no marker, a failed read, or no Draft: nothing is claimed', async () => {
    await expect(markersAfterReload(v, jest.fn().mockResolvedValue(ok(ruleSetRead(null))))).resolves.toEqual({});
    await expect(markersAfterReload(v, jest.fn().mockResolvedValue(failed<RuleSetRead>(500, null)))).resolves.toEqual({});
    const read = jest.fn();
    await expect(markersAfterReload(view([version({ status: 'Active' })]), read)).resolves.toEqual({});
    expect(read).not.toHaveBeenCalled();
  });
});

describe('a reload watches pending runs no poll is watching (review finding 4)', () => {
  it('a run started elsewhere resolves to pending and is watched; one already polled is not watched twice', () => {
    const v = view([version({ id: V1, versionNumber: 1, status: 'Active', draftingInProgress: false }), version({ id: V2, versionNumber: 2, status: 'Draft', draftingInProgress: true })]);
    const states = resolveDraftingStates(v, {}, {}, new Set());
    expect(states).toEqual({ [V2]: 'pending' });
    expect(versionsToWatch(states, new Set())).toEqual([V2]);
    expect(versionsToWatch(states, new Set([V2]))).toEqual([]);
  });

  it('must-not-fire: drafted, did-not-finish and not-finished versions are not watched', () => {
    expect(versionsToWatch({ [V1]: 'drafted', [V2]: 'didNotFinish' }, new Set())).toEqual([]);
    expect(versionsToWatch({ [V1]: 'notFinished' }, new Set())).toEqual([]);
  });
});
