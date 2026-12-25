/**
 * Drafting a version's rules (ebilling-r1 task 196; design note 7b, ontology-r1 condition 1 and its point C, coordinator decision 1).
 *
 * `POST .../versions/{vid}/draft` answers 202 once the job is queued. Two server facts decide what the page shows:
 *
 * - `ProcedureVersionView.draftingInProgress` (ISS-074, from `GET /procedures/{id}`): true while a run of the version is queued or running,
 *   false when neither, null (or absent) when the server cannot tell.
 * - The drafted marker, from the Procedure's rule set read (the 202's StatusUrl): `notConverted` is null until the drafting run of the
 *   Procedure's highest-numbered version has finished, and a list (`[]` when nothing was left out) after it (`RuleSetService.cs`
 *   `LatestVersionNotConvertedAsync`). A run that FAILS never writes it.
 *
 * {@link resolveDraftingState}: true is "Drafting…" (Publish disabled); false with the marker is done (Publish and "Open rules"); false
 * without it, on a version this page started drafting, is "did not finish (it may have failed)" with Start drafting offered again; null
 * falls back to the marker and to what this page knows. {@link pollDrafting}, after the 202: reads `GET /procedures/{id}` with backoff until
 * the flag is false, then reads the marker once; while the flag is unknown it reads the marker each time instead. The 10-minute bound
 * ({@link DRAFT_POLL_LIMIT_MS}) is the last fallback; the server's publish gate (409 `ruleset.drafting_in_progress`) stays the enforcement.
 */

import { isRightsUnanswered, type ApiFailure, type ApiResult, type ProcedureVersionView, type ProcedureView, type RuleSetRead } from './procedureApi';
import type { DraftingState } from './procedureActions';

/** How long the page polls before it says drafting has not finished (ontology-r1 point C: bounded, about 10 minutes). */
export const DRAFT_POLL_LIMIT_MS = 10 * 60 * 1000;
export const DRAFT_POLL_FIRST_DELAY_MS = 3_000;
export const DRAFT_POLL_MAX_DELAY_MS = 30_000;

/** The marker: a finished drafting run lists what it did not convert (an empty list included); null means not finished. */
export function isDraftedRead(read: RuleSetRead): boolean {
  return read.notConverted !== null && read.notConverted !== undefined;
}

/**
 * The rule set read's marker belongs to the Procedure's HIGHEST-numbered version only, so it says something about `version` only when
 * `version` is that one. (A Procedure has at most one Draft, and a new version takes the next number, so a Draft is the highest.)
 */
export function markerAppliesTo(view: ProcedureView, version: Pick<ProcedureVersionView, 'id'>): boolean {
  const top = view.versions.reduce<ProcedureVersionView | null>((best, v) => (!best || v.versionNumber > best.versionNumber ? v : best), null);
  return top?.id === version.id;
}

/** The delay before poll `attempt` (0-based): 3 s, doubling, at most 30 s. */
export function pollDelay(attempt: number): number {
  return Math.min(DRAFT_POLL_FIRST_DELAY_MS * 2 ** attempt, DRAFT_POLL_MAX_DELAY_MS);
}

/**
 * One version's drafting state from the server's answers and what this page did:
 *
 * @param markerSet the drafted marker read for this version (only ever true for the Procedure's highest-numbered Draft).
 * @param session the state this page holds for the version (`pending` while it polls, `notFinished` after the poll ran out), if any.
 * @param startedHere this page started drafting the version in this session.
 */
export function resolveDraftingState(
  version: Pick<ProcedureVersionView, 'draftingInProgress'>,
  markerSet: boolean,
  session: DraftingState | undefined,
  startedHere: boolean
): DraftingState {
  if (version.draftingInProgress === true) return 'pending';
  if (version.draftingInProgress === false) {
    if (markerSet) return 'drafted';
    return startedHere ? 'didNotFinish' : 'none';
  }
  // Unknown: the marker, then what this page knows.
  if (markerSet) return 'drafted';
  return session === 'pending' || session === 'notFinished' || session === 'didNotFinish' ? session : 'none';
}

/** Every version's state after a load or reload ({@link resolveDraftingState}); versions in state `none` are left out. */
export function resolveDraftingStates(
  view: ProcedureView,
  markers: Readonly<Record<string, boolean>>,
  session: Readonly<Record<string, DraftingState>>,
  watchedHere: ReadonlySet<string>
): Record<string, DraftingState> {
  const next: Record<string, DraftingState> = {};
  for (const v of view.versions) {
    const state = resolveDraftingState(v, markers[v.id] === true, session[v.id], watchedHere.has(v.id));
    if (state !== 'none') next[v.id] = state;
  }
  return next;
}

/**
 * The versions a reload found pending that no poll is watching (a run started in another tab or session, or before this page opened):
 * the page starts {@link pollDrafting} for each, so "Drafting…" ends when the run does (ontology-r1 point C, review finding 4).
 */
export function versionsToWatch(states: Readonly<Record<string, DraftingState>>, polling: ReadonlySet<string>): string[] {
  return Object.entries(states)
    .filter(([id, state]) => state === 'pending' && !polling.has(id))
    .map(([id]) => id);
}

export type DraftPollResult =
  | { kind: 'drafted' }
  /** The server says no run is pending and the marker is not set: the run ended without drafting (it may have failed). */
  | { kind: 'didNotFinish' }
  /** The bound ran out with no answer. */
  | { kind: 'notFinished' }
  | { kind: 'cancelled' }
  /** A read was refused (403, 404, 503 `ebilling.disabled`): polling stops and the failure is shown as returned. */
  | { kind: 'readRefused'; failure: ApiFailure };

export interface DraftPollDeps {
  versionId: string;
  /** `GET /procedures/{id}`. */
  readProcedure: () => Promise<ApiResult<ProcedureView>>;
  /** The StatusUrl (the rule set read). */
  readMarker: () => Promise<ApiResult<RuleSetRead>>;
  sleep: (ms: number) => Promise<void>;
  now: () => number;
  isCancelled: () => boolean;
  limitMs?: number;
}

/** A network or 5xx read (other than eBilling switched off), or one whose rights check got no answer, is tried again; any other refusal stops the poll. */
const transient = (f: ApiFailure): boolean =>
  isRightsUnanswered(f) || (f.status === 0 && !f.signInFailed) || (f.status >= 500 && f.errorCode !== 'ebilling.disabled');

/** Poll until the run is no longer pending (then read the marker once), the limit runs out, or the page goes away. */
export async function pollDrafting(deps: DraftPollDeps): Promise<DraftPollResult> {
  const limit = deps.limitMs ?? DRAFT_POLL_LIMIT_MS;
  const start = deps.now();
  for (let attempt = 0; ; attempt++) {
    const delay = pollDelay(attempt);
    if (deps.now() - start + delay > limit) return { kind: 'notFinished' };
    await deps.sleep(delay);
    if (deps.isCancelled()) return { kind: 'cancelled' };

    const procedure = await deps.readProcedure();
    if (deps.isCancelled()) return { kind: 'cancelled' };
    if (!procedure.ok) {
      if (transient(procedure.failure)) continue;
      return { kind: 'readRefused', failure: procedure.failure };
    }

    const flag = procedure.value.versions.find(v => v.id === deps.versionId)?.draftingInProgress;
    if (flag === true) continue;

    const marker = await deps.readMarker();
    if (deps.isCancelled()) return { kind: 'cancelled' };
    if (!marker.ok) {
      if (transient(marker.failure)) continue;
      return { kind: 'readRefused', failure: marker.failure };
    }
    if (isDraftedRead(marker.value)) return { kind: 'drafted' };
    // Not pending and no marker: the run ended without drafting. With the flag unknown, keep waiting for the marker (the fallback).
    if (flag === false) return { kind: 'didNotFinish' };
  }
}

/**
 * The marker after a load or reload, for the Draft version it applies to: `{ [draftId]: true }` when set. A read that fails says nothing.
 */
export async function markersAfterReload(
  view: ProcedureView,
  read: (ruleSetId: string) => Promise<ApiResult<RuleSetRead>>
): Promise<Record<string, boolean>> {
  const draft = view.versions.find(v => v.status === 'Draft');
  if (!draft || !view.ruleSetId || !markerAppliesTo(view, draft)) return {};
  const result = await read(view.ruleSetId);
  return result.ok && isDraftedRead(result.value) ? { [draft.id]: true } : {};
}

/** The sentences the page shows for the drafting states (ontology-r1 point C). */
export const DRAFTING_PENDING = 'Drafting… Rules are being drafted from the document. Publish is available when drafting has finished.';
export const DRAFTING_DID_NOT_FINISH = 'Drafting did not finish (it may have failed). Start drafting again.';
export const DRAFTING_NOT_FINISHED = 'Drafting has not finished. Reload to check, or start drafting again if it failed.';
