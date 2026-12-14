/**
 * searchHitOpener — a Search Results hit opens the sprk_document record in the Layout 1 modal (#4237).
 *
 * ADR-038 unit tier. Uses the real `createXrmNavigationService` against a stubbed `window.Xrm`, so the assertion is on
 * the exact `Xrm.Navigation.navigateTo` call (the owner's decision 2026-12-13), not on a mock of our own helper.
 */

import { createSearchHitOpener, withSearchHitOpener } from '../searchHitOpener';

type XrmWindow = { Xrm?: unknown };
const win = window as unknown as XrmWindow;

afterEach(() => {
  delete win.Xrm;
  jest.restoreAllMocks();
});

function stubXrm(navigateTo: jest.Mock): void {
  win.Xrm = { WebApi: {}, Navigation: { navigateTo, openForm: jest.fn(), openUrl: jest.fn() } };
}

describe('createSearchHitOpener', () => {
  it('calls navigateTo with the Layout 1 shape for the hit’s documentId', () => {
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    stubXrm(navigateTo);

    const open = createSearchHitOpener();
    expect(open).toBeDefined();
    open?.('11111111-1111-1111-1111-111111111111');

    expect(navigateTo).toHaveBeenCalledTimes(1);
    expect(navigateTo).toHaveBeenCalledWith(
      { pageType: 'entityrecord', entityName: 'sprk_document', entityId: '11111111-1111-1111-1111-111111111111' },
      { target: 2, position: 1, width: { value: 85, unit: '%' }, height: { value: 85, unit: '%' } }
    );
  });

  it('is undefined when no frame has Xrm.Navigation.navigateTo (no dead link)', () => {
    expect(createSearchHitOpener()).toBeUndefined();
    win.Xrm = { WebApi: {} };
    expect(createSearchHitOpener()).toBeUndefined();
  });

  it('a failed open is swallowed and logs a fixed message with no ids', async () => {
    const navigateTo = jest.fn().mockRejectedValue(new Error('boom doc-secret-name'));
    stubXrm(navigateTo);
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

    createSearchHitOpener()?.('doc-1');
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(warn).toHaveBeenCalledTimes(1);
    expect(JSON.stringify(warn.mock.calls)).not.toMatch(/doc-1|secret/);
  });
});

describe('withSearchHitOpener', () => {
  it('adds openDocument to the widget data when Xrm can navigate, keeping the data', () => {
    stubXrm(jest.fn());
    const out = withSearchHitOpener({ query: 'q', results: [] }) as { query: string; openDocument: unknown };
    expect(out.query).toBe('q');
    expect(typeof out.openDocument).toBe('function');
  });

  it('returns the data unchanged when Xrm is absent', () => {
    const data = { query: 'q', results: [] };
    expect(withSearchHitOpener(data)).toBe(data);
  });

  it('returns non-object data unchanged', () => {
    stubXrm(jest.fn());
    expect(withSearchHitOpener(null)).toBeNull();
  });
});
