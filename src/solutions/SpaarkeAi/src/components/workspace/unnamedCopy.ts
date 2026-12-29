/**
 * unnamedCopy — copies of open tabs are kept per person (`personalStorage`). Of a copy under a key without a person only the
 * unsaved drafts stay, and it is not opened. They are removed when they are older than {@link UNNAMED_DRAFT_TTL_MS}.
 */

import { UNNAMED_DRAFT_TTL_MS } from '@spaarke/compose-components/widgets/composeDraftStore';

/** The date to count the age of a draft from: its own, or `now` when it has none, which is then stored with it. */
export const firstSeenAt = (date: unknown, now: number): number =>
  typeof date === 'number' && Number.isFinite(date) ? date : now;

export const isUnnamedDraftExpired = (date: number, now: number): boolean => now - date > UNNAMED_DRAFT_TTL_MS;

/**
 * Leave the unsaved drafts in the copy under `key`. `draftsOf` gives the copy with nothing else in it, or null when it has none
 * to keep.
 */
export function keepOnlyDrafts(key: string, draftsOf: (raw: string, now: number) => object | null): void {
  try {
    const raw = localStorage.getItem(key);
    if (raw === null) return;
    const drafts = draftsOf(raw, Date.now());
    if (drafts === null) localStorage.removeItem(key);
    else if (JSON.stringify(drafts) !== raw) localStorage.setItem(key, JSON.stringify(drafts));
    // eslint-disable-next-line no-restricted-syntax -- without a storage there is no copy to reduce
  } catch {
    /* localStorage may throw in private mode / sandboxed contexts. */
  }
}
