/**
 * openTabClaims — says which tabs with unsaved text this window has open, so that another window does not open the same text.
 *
 * Unsaved text is stored once per tab in the browser, for every window. Two windows that write the same text would overwrite each
 * other, so a window opens such a tab from the browser's own copy only when no other window has it open. A claim is a Web Lock: the
 * browser ends it with the page, also after a crash, and a page that is loaded again gets its own tabs back. Without the Web Locks
 * API, and in a browser that refuses locks, every claim succeeds.
 *
 * A tab is claimed before it is opened. Until it is open, the claim belongs to the caller of {@link OpenTabClaims.claim}, who gives
 * it back with {@link OpenTabClaims.release}; from then on it belongs to the tab, and ends when {@link OpenTabClaims.hold} no longer
 * names the tab.
 *
 * The browser's own copies of the open tabs (`composeRunPersistence.ts`, `localTabCopy.ts`) have one entry per tab for every window.
 * Each write of a copy asks {@link IsTextElsewhere} about the entries that are there, and keeps those that name such a text.
 */

/** What a copy has for a tab. */
export interface CopiedTab {
  id: string;
  /** The session the tab is kept for. */
  sessionId?: string;
  /** The unsaved text in the copy, or null when it is only named. */
  html: string | null;
  /** The copy has the tab because of its unsaved text. */
  isKept: boolean;
}

/**
 * The tab has unsaved text, is not given to this window, and the server has not confirmed the text for the session of the tab: this
 * window may neither remove it from a copy, nor take it out of its session there.
 */
export type IsTextElsewhere = (tab: CopiedTab) => boolean;

export const noTextElsewhere: IsTextElsewhere = () => false;

const LOCK_PREFIX = 'spaarke-open-tab:';

/** A page that is being replaced can still hold its locks for a moment. */
const CLAIM_WAIT_MS = 500;

interface Claim {
  /** True once this window has the tab, false when the claim ended before that. */
  isGiven: Promise<boolean>;
  /** The answer to everyone who asks for the tab now. */
  answer: Promise<boolean> | null;
  /** Who asked for the tab, to open it. */
  openers: Set<object>;
  /** This window has the tab now. */
  isHeld: boolean;
  isOpen: boolean;
  end: () => void;
}

export class OpenTabClaims {
  private readonly _claims = new Map<string, Claim>();

  /**
   * Claim the tab for this window, to open it. False when another window has it open, or when the claim ends while it waits.
   * `opener` stands for the caller: a claim whose tab is not open stays until every one of them has given it back.
   */
  claim(tabId: string, opener: object): Promise<boolean> {
    const claim = this._request(tabId);
    if (!claim) return Promise.resolve(true);
    claim.openers.add(opener);
    claim.answer ??= this._answer(tabId, claim);
    return claim.answer;
  }

  /** The caller is done with the tabs it claimed as `opener`: the claim of one that is not open ends, unless someone else opens it. */
  release(opener: object): void {
    for (const [tabId, claim] of [...this._claims]) {
      if (claim.openers.delete(opener)) this._endIfUnused(tabId, claim);
    }
  }

  /**
   * The tabs this window has open now: they are claimed as soon as no other window has them, and the claim of a tab that was open
   * ends. A tab that is still being opened keeps its claim.
   */
  hold(tabIds: readonly string[]): void {
    for (const [tabId, claim] of [...this._claims]) {
      if (!claim.isOpen || tabIds.includes(tabId)) continue;
      claim.isOpen = false;
      this._endIfUnused(tabId, claim);
    }
    for (const tabId of tabIds) {
      const claim = this._request(tabId);
      if (!claim) return;
      claim.isOpen = true;
      claim.openers.clear();
    }
  }

  /** The tab is given to this window now. Without the Web Locks API every tab is. */
  has(tabId: string): boolean {
    return !(navigator as { locks?: LockManager }).locks || this._claims.get(tabId)?.isHeld === true;
  }

  /** Another window has the tab open, or waits for it. False when the browser does not say. */
  async isOpenElsewhere(tabId: string): Promise<boolean> {
    try {
      const { held = [], pending = [] } = await navigator.locks.query();
      const requests = [...held, ...pending].filter(({ name }) => name === LOCK_PREFIX + tabId).length;
      return requests > (this._claims.has(tabId) ? 1 : 0);
    } catch {
      return false;
    }
  }

  /** The window goes away: every claim ends, also one that waits. */
  releaseAll(): void {
    for (const [tabId, claim] of [...this._claims]) this._end(tabId, claim);
  }

  private async _answer(tabId: string, claim: Claim): Promise<boolean> {
    let timer: ReturnType<typeof setTimeout> | undefined;
    const isTooLate = new Promise<boolean>(resolve => {
      timer = setTimeout(() => resolve(false), CLAIM_WAIT_MS);
    });
    const isGiven = await Promise.race([claim.isGiven, isTooLate]);
    clearTimeout(timer);
    claim.answer = null;
    if (!isGiven) {
      claim.openers.clear();
      this._endIfUnused(tabId, claim);
    }
    return isGiven;
  }

  /** The claim of the tab, a new one when there is none. Null without the Web Locks API. */
  private _request(tabId: string): Claim | null {
    const existing = this._claims.get(tabId);
    if (existing) return existing;
    const locks = (navigator as { locks?: LockManager }).locks;
    if (!locks) return null;
    const waiting = new AbortController();
    let giveBack = (): void => undefined;
    const isGivenBack = new Promise<void>(resolve => {
      giveBack = resolve;
    });
    const isGiven = new Promise<boolean>(resolve => {
      locks
        .request(LOCK_PREFIX + tabId, { signal: waiting.signal }, () => {
          resolve(!waiting.signal.aborted);
          return isGivenBack;
        })
        .catch(() => resolve(!waiting.signal.aborted)); // the claim has ended, or this browser refuses locks
    });
    const claim: Claim = {
      isGiven,
      answer: null,
      openers: new Set(),
      isHeld: false,
      isOpen: false,
      end: () => {
        giveBack();
        waiting.abort();
      },
    };
    void isGiven.then(given => {
      claim.isHeld = given;
    });
    this._claims.set(tabId, claim);
    return claim;
  }

  private _endIfUnused(tabId: string, claim: Claim): void {
    if (!claim.isOpen && claim.openers.size === 0) this._end(tabId, claim);
  }

  private _end(tabId: string, claim: Claim): void {
    claim.end();
    if (this._claims.get(tabId) === claim) this._claims.delete(tabId);
  }
}
