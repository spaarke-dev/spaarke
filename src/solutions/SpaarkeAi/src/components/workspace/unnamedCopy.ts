/**
 * unnamedCopy — copies of open tabs are kept per person (`personalStorage`). Of a copy under a key without a person only the
 * unsaved drafts stay, and it is not opened.
 */

/** Leave the unsaved drafts in the copy under `key`. `draftsOf` gives the copy with nothing else in it, or null when it has none. */
export function keepOnlyDrafts(key: string, draftsOf: (raw: string) => object | null): void {
  try {
    const raw = localStorage.getItem(key);
    if (raw === null) return;
    const drafts = draftsOf(raw);
    if (drafts === null) localStorage.removeItem(key);
    else if (JSON.stringify(drafts) !== raw) localStorage.setItem(key, JSON.stringify(drafts));
  } catch {
    /* localStorage may throw in private mode / sandboxed contexts. */
  }
}
