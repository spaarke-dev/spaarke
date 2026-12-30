/** Which tabs with unsaved text a window has open. Each `OpenTabClaims` stands for one window. */

import { installWebLocks } from '../../../__tests__/helpers/webLocks';
import { OpenTabClaims } from '../openTabClaims';

/** A lock that is given back is free after this. */
const settle = (): Promise<void> => new Promise(resolve => setTimeout(resolve, 0));

describe('with the Web Locks API', () => {
  let locks: ReturnType<typeof installWebLocks>;
  beforeEach(() => {
    locks = installWebLocks();
  });
  afterEach(() => locks.restore());

  it('gives a tab to one window at a time, and to the next one when the tab is closed or the window is left', async () => {
    const first = new OpenTabClaims();
    const second = new OpenTabClaims();
    first.hold(['a', 'b']);
    expect(await second.claim('a', {})).toBe(false);
    expect(await second.claim('c', {})).toBe(true);

    first.hold(['b']);
    expect(await second.claim('a', {})).toBe(true);
    expect(await second.claim('b', {})).toBe(false);
    first.hold([]);
    expect(await second.claim('b', {})).toBe(true);
  });

  it('says which tabs the window has now, and not which ones it waits for', async () => {
    const first = new OpenTabClaims();
    const second = new OpenTabClaims();
    first.hold(['a']);
    second.hold(['a']);
    await settle();
    expect([first.has('a'), second.has('a')]).toEqual([true, false]);
    first.hold([]);
    await settle();
    expect([first.has('a'), second.has('a')]).toEqual([false, true]);
  });

  it('says that another window has the tab open too, whichever of them has the claim', async () => {
    const first = new OpenTabClaims();
    const second = new OpenTabClaims();
    first.hold(['a', 'b']);
    second.hold(['a']);
    await settle();
    expect(await Promise.all([first, second].map(claims => claims.isOpenElsewhere('a')))).toEqual([true, true]);
    expect(await Promise.all([first, second].map(claims => claims.isOpenElsewhere('b')))).toEqual([false, true]);
    first.hold([]);
    await settle();
    expect(await second.isOpenElsewhere('a')).toBe(false);
  });

  it('gives a tab to a window that asks while the page before it is still going away', async () => {
    const before = new OpenTabClaims();
    before.hold(['a']);
    const claim = new OpenTabClaims().claim('a', {});
    setTimeout(() => before.hold([]), 50);
    expect(await claim).toBe(true);
  });

  it('ends a claim that was not given', async () => {
    const first = new OpenTabClaims();
    first.hold(['a']);
    await new OpenTabClaims().claim('a', {});
    first.hold([]);
    await settle();
    expect(locks.heldNames()).toEqual([]);
  });

  it('gives a tab to nobody else while its window is opening it, whatever other tabs change there', async () => {
    const first = new OpenTabClaims();
    expect(await first.claim('a', {})).toBe(true);
    first.hold(['b']);
    first.hold([]);
    expect(await new OpenTabClaims().claim('a', {})).toBe(false);

    first.hold(['a']);
    first.hold([]);
    expect(await new OpenTabClaims().claim('a', {})).toBe(true);
  });

  it('keeps asking for a tab while other tabs change', async () => {
    const other = new OpenTabClaims();
    other.hold(['a', 'b']);
    const first = new OpenTabClaims();
    const refused = first.claim('a', {});
    const given = first.claim('b', {});
    first.hold(['c']);
    other.hold(['a']);
    expect(await Promise.all([refused, given])).toEqual([false, true]);
  });

  it('gives back a tab that was not opened, unless another part of the window still opens it', async () => {
    const first = new OpenTabClaims();
    const [opening, other] = [{}, {}];
    await first.claim('a', opening);
    await first.claim('a', other);
    await first.claim('b', opening);
    await first.claim('c', opening);
    first.hold(['c']);
    first.release(opening);
    await settle();
    expect(locks.heldNames()).toEqual(['spaarke-open-tab:a', 'spaarke-open-tab:c']);
    first.release(other);
    await settle();
    expect(locks.heldNames()).toEqual(['spaarke-open-tab:c']);
  });

  it('gives one answer to everyone in a window who asks for a tab at the same time', async () => {
    const other = new OpenTabClaims();
    other.hold(['a']);
    const first = new OpenTabClaims();
    const early = first.claim('a', {});
    await new Promise(resolve => setTimeout(resolve, 300));
    const late = first.claim('a', {});
    expect(await Promise.all([early, late])).toEqual([false, false]);
    other.hold([]);
    expect(await Promise.all([first.claim('a', {}), first.claim('a', {})])).toEqual([true, true]);
    first.releaseAll();
    await settle();
    expect(locks.heldNames()).toEqual([]);
  });

  it('answers no to a claim that ends with its window, and starts again after that', async () => {
    const other = new OpenTabClaims();
    other.hold(['a']);
    const first = new OpenTabClaims();
    const opening = {};
    const waiting = first.claim('a', opening);
    first.releaseAll();
    other.releaseAll();
    const again = first.claim('a', {});
    first.release(opening);
    expect(await Promise.all([waiting, again])).toEqual([false, true]);
    expect(locks.heldNames()).toEqual(['spaarke-open-tab:a']);
  });
});

it('gives every tab to every window when the browser refuses locks', async () => {
  const request = jest.fn(() => Promise.reject(new DOMException('refused', 'SecurityError')));
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request } });
  try {
    new OpenTabClaims().hold(['a']);
    expect(await new OpenTabClaims().claim('a', {})).toBe(true);
  } finally {
    delete (navigator as { locks?: unknown }).locks;
  }
});

it('gives every tab to every window without the Web Locks API', async () => {
  new OpenTabClaims().hold(['a']);
  expect(await new OpenTabClaims().claim('a', {})).toBe(true);
  expect(new OpenTabClaims().has('a')).toBe(true);
  expect(await new OpenTabClaims().isOpenElsewhere('a')).toBe(false);
});
