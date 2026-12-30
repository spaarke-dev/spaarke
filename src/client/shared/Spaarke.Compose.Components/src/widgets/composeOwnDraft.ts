/**
 * composeOwnDraft — writes the unsaved text of one editor to the draft store (`composeDraftStore.ts`), and only text that was
 * changed in this editor.
 *
 * Two browser windows can show the same draft. An editor in which nobody typed holds the text as it was when it was loaded, and the
 * other window can have written a newer one since. So a text is written when it differs from what this editor loaded or wrote last,
 * or when the store has no draft under that id. An editor whose text is unchanged can show the newer one (`showNewer`). When both
 * windows change the text, the one that finds the other's text (`hasOther`) writes its own under another id.
 *
 * What the editor loaded is compared as the editor returns it (`getLoadedHtml`): it can write the same content in another way than
 * the HTML it was given. So what the store has is compared only with HTML that came from there or went there: the HTML the editor was
 * given, and the text it wrote last.
 */

import {
  getComposeDraft,
  hasComposeDraft,
  saveComposeDraft,
  savedComposeDraft,
  type SavedComposeDraft,
} from './composeDraftStore';

/** What this module asks of an editor. An editor that does not say what it loaded has every text written. */
export interface DraftEditor {
  getDraftHtml?(): string | null;
  getLoadedHtml?(): string | null;
  replaceDraftHtml?(html: string): boolean;
}

export class ComposeOwnDraft {
  /**
   * `html` is the text of the editor that is no edit, `stored` what the store has when no other window has written there. `loaded` is
   * what the editor had loaded then: after another load neither counts any more.
   */
  private _last: { id: string; html: string; stored: string | null; loaded: string | null | undefined } | null = null;

  /** `_given`: the HTML the editor was opened with, null when it was opened with something else. */
  constructor(
    private readonly _editor: () => DraftEditor | null,
    private readonly _given: () => string | null = () => null
  ) {}

  /** The editor shows its text of draft `id` as it loaded it or wrote it last. */
  isUnchanged(id: string | undefined): boolean {
    const html = this._editor()?.getDraftHtml?.();
    return !!id && typeof html === 'string' && this._isOwn(id, html);
  }

  /** The text of draft `id` is unchanged here, and the store has another one: a newer text from another window. */
  isReplaced(id: string | undefined): boolean {
    if (!id || !this.isUnchanged(id)) return false;
    const stored = getComposeDraft(id)?.html;
    const known = this._storedOf(id);
    return stored !== undefined && known !== null && stored !== known;
  }

  /** The document that another window saved draft `id` as, when nothing was typed here since. */
  savedAs(id: string | undefined): SavedComposeDraft | null {
    return id && this.isUnchanged(id) && !hasComposeDraft(id) ? savedComposeDraft(id) : null;
  }

  /** Show the newer text of draft `id` from another window, unless the text was changed here. */
  showNewer(id: string | undefined): void {
    const stored = id && this.isReplaced(id) ? getComposeDraft(id)?.html : undefined;
    if (!id || stored === undefined || !this._editor()?.replaceDraftHtml?.(stored)) return;
    const html = this._editor()?.getDraftHtml?.();
    if (typeof html === 'string') this._setOwn(id, html, stored);
  }

  /** The store has a text of draft `id` that this editor neither wrote nor was given, and does not show. */
  hasOther(id: string): boolean {
    const stored = getComposeDraft(id)?.html;
    // What the store had here last counts after another load, too: a save can end then.
    const known = this._last?.id === id ? this._last.stored : this._given();
    return stored !== undefined && stored !== known && stored !== this._editor()?.getDraftHtml?.();
  }

  /** What the editor shows of draft `id` is not an edit. It says nothing about the store. */
  setUnchanged(id: string | undefined): void {
    const html = this._editor()?.getDraftHtml?.();
    if (id && typeof html === 'string') this._setOwn(id, html, this._storedOf(id));
  }

  /**
   * Write `html`, which the editor shows now, as draft `id`, unless the store has a draft there and the text is unchanged. False
   * when the store did not take it.
   */
  write(id: string, html: string, fileName?: string): boolean {
    if (this._isOwn(id, html) && hasComposeDraft(id)) return true;
    saveComposeDraft(id, html, fileName);
    if (getComposeDraft(id)?.html !== html) return false;
    this._setOwn(id, html, html);
    return true;
  }

  private _lastOf(id: string): { html: string; stored: string | null } | null {
    return this._last?.id === id && this._last.loaded === this._editor()?.getLoadedHtml?.() ? this._last : null;
  }

  private _isOwn(id: string, html: string): boolean {
    const last = this._lastOf(id);
    return html === (last ? last.html : this._editor()?.getLoadedHtml?.());
  }

  private _storedOf(id: string): string | null {
    const last = this._lastOf(id);
    return last ? last.stored : this._given();
  }

  private _setOwn(id: string, html: string, stored: string | null): void {
    this._last = { id, html, stored, loaded: this._editor()?.getLoadedHtml?.() };
  }
}
