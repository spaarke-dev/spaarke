/**
 * composeDraftStore.test.ts — FR-03 (spaarkeai-compose-r7 task 040)
 *
 * Pure unit tests for the CLIENT-ONLY local draft store: save/get/clear semantics, the
 * PER-DOCUMENT slot model (r8 task 016, FR-S09 item 8), logical-id match-gating on
 * read/clear, one store per person, bounded retention, and best-effort resilience to
 * unavailable/corrupt storage. No React, no network — runs standalone.
 */
import { personalStorage } from '@spaarke/ui-components';
import { signInAs } from '../__tests__/helpers/signedInPerson';
import {
  composeDraftKey,
  saveComposeDraft,
  getComposeDraft,
  hasComposeDraft,
  clearComposeDraft,
  endSavedComposeDraft,
  MAX_RETAINED_DRAFTS,
  savedComposeDraft,
  type ComposeDraftEntry,
} from './composeDraftStore';

const stored = (key: string): string | null => personalStorage()!.getItem(key);
const store = (key: string, value: string): void => personalStorage()!.setItem(key, value);

describe('composeDraftStore', () => {
  beforeEach(() => {
    window.localStorage.clear();
    signInAs('{PERSON-1}');
  });

  it('saves and reads back a draft for the matching logical id', () => {
    saveComposeDraft('lid-1', '<p>hello</p>', 'Contract.docx');
    const draft = getComposeDraft('lid-1');
    expect(draft).not.toBeNull();
    expect(draft?.logicalId).toBe('lid-1');
    expect(draft?.html).toBe('<p>hello</p>');
    expect(draft?.fileName).toBe('Contract.docx');
    expect(typeof draft?.savedAt).toBe('string');
    expect(draft?.savedAt.length).toBeGreaterThan(0);
  });

  it('returns null when the persisted slot belongs to a different logical id', () => {
    saveComposeDraft('lid-1', '<p>a</p>');
    expect(getComposeDraft('lid-2')).toBeNull();
  });

  it('marks a draft that was saved as a document, until a text is written under its id again', () => {
    saveComposeDraft('lid-1', '<p>a</p>');
    expect(savedComposeDraft('lid-1')).toBeNull();
    endSavedComposeDraft('lid-1', { documentId: 'doc-1', fileName: 'Memo.docx' });
    expect(hasComposeDraft('lid-1')).toBe(false);
    expect(savedComposeDraft('lid-1')).toEqual({ documentId: 'doc-1', fileName: 'Memo.docx' });
    expect(savedComposeDraft('lid-2')).toBeNull();
    signInAs('{PERSON-2}');
    expect(savedComposeDraft('lid-1')).toBeNull();
    signInAs('{PERSON-1}');
    saveComposeDraft('lid-1', '<p>b</p>');
    expect(savedComposeDraft('lid-1')).toBeNull();
  });

  it('has no mark for a draft that was only cleared', () => {
    saveComposeDraft('lid-1', '<p>a</p>');
    clearComposeDraft('lid-1');
    expect(savedComposeDraft('lid-1')).toBeNull();
  });

  it('keeps the newest marks only', () => {
    let time = 1;
    const now = jest.spyOn(Date, 'now').mockImplementation(() => time++);
    for (let i = 0; i <= MAX_RETAINED_DRAFTS; i += 1) endSavedComposeDraft(`lid-${i}`, {});
    now.mockRestore();
    expect(savedComposeDraft('lid-0')).toBeNull();
    expect(savedComposeDraft('lid-1')).toEqual({});
    expect(savedComposeDraft(`lid-${MAX_RETAINED_DRAFTS}`)).toEqual({});
  });

  it('returns null when no draft has been saved', () => {
    expect(getComposeDraft('lid-x')).toBeNull();
  });

  // FR-S09 item 8 (r8 task 016) — THIS TEST WAS INVERTED, deliberately.
  //
  // It previously asserted `expect(getComposeDraft('lid-1')).toBeNull()` after a second
  // document drafted: the single-slot overwrite was written down as intended behaviour.
  // It is the bug. Two Compose documents open, and the second one's autosave tick silently
  // destroyed the first one's unsaved work — then recovery reported "no draft", because the
  // slot's logicalId no longer matched. The assertion is now the opposite, and it is the
  // regression guard: if a future change reintroduces a shared slot, this fails.
  it('keeps a draft PER DOCUMENT — a second document does not destroy the first', () => {
    saveComposeDraft('lid-1', '<p>first</p>');
    saveComposeDraft('lid-2', '<p>second</p>');
    expect(getComposeDraft('lid-1')?.html).toBe('<p>first</p>');
    expect(getComposeDraft('lid-2')?.html).toBe('<p>second</p>');
    // Distinct keys, not one slot re-labelled.
    expect(stored(composeDraftKey('lid-1'))).not.toBeNull();
    expect(stored(composeDraftKey('lid-2'))).not.toBeNull();
  });

  it('gives a draft only to the person who wrote it', () => {
    saveComposeDraft('lid-1', '<p>first person</p>');
    signInAs('person-2');
    expect(getComposeDraft('lid-1')).toBeNull();
    saveComposeDraft('lid-1', '<p>second person</p>');
    clearComposeDraft();

    signInAs('person-1');
    expect(getComposeDraft('lid-1')?.html).toBe('<p>first person</p>');
  });

  it('keeps no draft while the person is not known', () => {
    signInAs(null);
    saveComposeDraft('lid-1', '<p>a</p>');
    expect(window.localStorage).toHaveLength(0);
    expect(getComposeDraft('lid-1')).toBeNull();
  });

  it('does not open a draft that names no person', () => {
    const entry = JSON.stringify({ logicalId: 'lid-1', html: '<p>a</p>', savedAt: '2026-08-01T00:00:00.000Z' });
    window.localStorage.setItem(composeDraftKey('lid-1'), entry);
    window.localStorage.setItem('spaarke.compose.draftContent', entry);
    expect(getComposeDraft('lid-1')).toBeNull();
    signInAs(null);
    expect(getComposeDraft('lid-1')).toBeNull();
  });

  // The single-slot model's ONE real merit was bounded growth. Per-document keys keep that
  // property explicitly rather than by collision.
  it('retains a bounded number of drafts per person, evicting the oldest that no editor of this window has', () => {
    signInAs('person-2');
    store(composeDraftKey('old-0'), JSON.stringify({ logicalId: 'old-0', html: '<p>second person</p>', savedAt: '' }));
    signInAs('person-1');
    for (let i = 0; i < 54; i += 1) {
      store(
        composeDraftKey(`old-${i}`),
        JSON.stringify({
          logicalId: `old-${i}`,
          html: `<p>${i}</p>`,
          // Ascending timestamps: lid-0 is the oldest.
          savedAt: new Date(Date.UTC(2026, 7, 1, 0, i)).toISOString(),
        })
      );
    }
    // An editor of this window has read one of the oldest. One more write triggers the prune.
    expect(getComposeDraft('old-1')).not.toBeNull();
    saveComposeDraft('newest', '<p>newest</p>');

    expect(personalStorage()!.keys()).toHaveLength(51);
    expect(getComposeDraft('newest')?.html).toBe('<p>newest</p>');
    expect([0, 1, 2, 3, 4, 5].filter(i => hasComposeDraft(`old-${i}`))).toEqual([1, 5]);
    signInAs('person-2');
    expect(getComposeDraft('old-0')?.html).toBe('<p>second person</p>');
  });

  it('removes a draft that names no person after 30 days, counted from when it was first seen when it has no date', () => {
    const DAY = 24 * 60 * 60 * 1000;
    const start = Date.now();
    const put = (key: string, value: object): void => window.localStorage.setItem(key, JSON.stringify(value));
    const at = (time: number): string => new Date(time).toISOString();
    const left = (): string[] =>
      ['old', 'recent', 'undated', 'broken']
        .filter(id => window.localStorage.getItem(composeDraftKey(id)) !== null)
        .concat(window.localStorage.getItem('spaarke.compose.draftContent') !== null ? ['one-slot'] : []);
    put(composeDraftKey('old'), { logicalId: 'old', html: 'x', savedAt: at(start - 31 * DAY) });
    put('spaarke.compose.draftContent', { logicalId: 'one-slot', html: 'x', savedAt: at(start - 31 * DAY) });
    put(composeDraftKey('recent'), { logicalId: 'recent', html: 'x', savedAt: at(start - 29 * DAY) });
    put(composeDraftKey('undated'), { logicalId: 'undated', html: 'x' });
    window.localStorage.setItem(composeDraftKey('broken'), '{ not valid json');
    store(composeDraftKey('mine'), JSON.stringify({ logicalId: 'mine', html: 'x', savedAt: at(start - 300 * DAY) }));

    saveComposeDraft('lid-1', '<p>a</p>');
    expect(left()).toEqual(['recent', 'undated', 'broken']);
    expect(getComposeDraft('undated')).toBeNull();

    const now = jest.spyOn(Date, 'now').mockReturnValue(start + 29 * DAY);
    try {
      saveComposeDraft('lid-1', '<p>b</p>');
      expect(left()).toEqual(['undated', 'broken']);
      now.mockReturnValue(start + 31 * DAY);
      saveComposeDraft('lid-1', '<p>c</p>');
      expect(left()).toEqual([]);
    } finally {
      now.mockRestore();
    }
    expect(getComposeDraft('mine')?.html).toBe('x');
  });

  it('leaves every stored draft when the storage is full, also the earlier text of the same document', () => {
    for (let i = 0; i < 55; i += 1)
      store(composeDraftKey(`full-${i}`), JSON.stringify({ logicalId: `full-${i}`, html: 'x' }));
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    try {
      saveComposeDraft('full-54', '<p>new</p>');
    } finally {
      full.mockRestore();
    }
    expect(personalStorage()!.keys()).toHaveLength(55);
    expect(getComposeDraft('full-54')?.html).toBe('x');
  });

  it('clear(logicalId) removes the draft only when the slot matches that id', () => {
    saveComposeDraft('lid-1', '<p>a</p>');
    // A clear scoped to a DIFFERENT id must leave the slot intact.
    clearComposeDraft('lid-2');
    expect(getComposeDraft('lid-1')?.html).toBe('<p>a</p>');
    // A clear scoped to the OWNING id removes it.
    clearComposeDraft('lid-1');
    expect(getComposeDraft('lid-1')).toBeNull();
  });

  it('clear() with no id removes every draft slot', () => {
    saveComposeDraft('lid-1', '<p>a</p>');
    saveComposeDraft('lid-2', '<p>b</p>');
    clearComposeDraft();
    expect(getComposeDraft('lid-1')).toBeNull();
    expect(getComposeDraft('lid-2')).toBeNull();
  });

  it('never persists an empty logical id', () => {
    saveComposeDraft('', '<p>a</p>');
    expect(window.localStorage.length).toBe(0);
  });

  it('preserves an omitted fileName as undefined (not the string "undefined")', () => {
    saveComposeDraft('lid-1', '<p>a</p>');
    const draft = getComposeDraft('lid-1') as ComposeDraftEntry;
    expect(draft.fileName).toBeUndefined();
  });

  it('returns null for a corrupt (unparseable) slot rather than throwing', () => {
    store(composeDraftKey('lid-1'), '{ not valid json');
    expect(() => getComposeDraft('lid-1')).not.toThrow();
    expect(getComposeDraft('lid-1')).toBeNull();
  });

  it('returns null for a slot missing the html field', () => {
    store(composeDraftKey('lid-1'), JSON.stringify({ logicalId: 'lid-1' }));
    expect(getComposeDraft('lid-1')).toBeNull();
  });
});
