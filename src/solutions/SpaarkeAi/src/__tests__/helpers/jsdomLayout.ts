/**
 * Browser geometry for jsdom, so tabster (Fluent v9's focus and modal manager) sees what a browser shows it.
 *
 * jsdom does no layout: every element reports `offsetParent === null` and the body a 0x0 rect. Tabster reads that as
 * display:none, so a Fluent `Dialog` finds no focusable child and focuses its own surface instead. Tabster only activates a
 * modalizer when focus lands INSIDE it (not on the modalizer element itself), so the dialog's modalizer never activates, and
 * the hidden-update tabster runs 250 ms after every DOM change then marks that inactive surface `aria-hidden="true"`. From
 * then on `getByRole` cannot see anything in the dialog (its text is still in the DOM), and waiting does not help: the surface
 * stays hidden until something focuses an element inside it. A test that queries by role inside a dialog passes only while
 * it runs within 250 ms of the open, so it fails on a loaded machine. A browser reports real geometry, so focus lands on the
 * first control, the modalizer activates and the surface stays visible; this is jsdom's missing layout, not a product defect.
 *
 * These two stubs give jsdom that geometry and change nothing else. Same fix as `src/client/external-spa/tests/jsdomLayout.ts`
 * (Vitest); this is the Jest twin. Call `installLayout()` in `beforeEach` and `uninstallLayout()` in `afterEach`.
 *
 * With it the dialog behaves as in a browser, including the modal part: while the dialog is open tabster hides the page
 * behind it (`aria-hidden`) for screen readers, and lifts that one hidden-update (up to 250 ms) after the dialog closes. Query
 * the page behind a just-closed dialog with `findByRole`, not `getByRole`.
 */
const realOffsetParent = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'offsetParent');
let bodyRectSpy: jest.SpyInstance | undefined;

export function installLayout(): void {
  Object.defineProperty(HTMLElement.prototype, 'offsetParent', {
    configurable: true,
    get(this: HTMLElement) {
      return this.parentNode;
    },
  });
  bodyRectSpy = jest.spyOn(document.body, 'getBoundingClientRect').mockReturnValue({
    x: 0,
    y: 0,
    top: 0,
    left: 0,
    right: 1024,
    bottom: 768,
    width: 1024,
    height: 768,
    toJSON: () => ({}),
  });
}

export function uninstallLayout(): void {
  if (realOffsetParent) Object.defineProperty(HTMLElement.prototype, 'offsetParent', realOffsetParent);
  bodyRectSpy?.mockRestore();
  bodyRectSpy = undefined;
}
