/**
 * navigatorCaptureService.deriveCapturedPage.test.ts (#3101)
 *
 * `deriveCapturedPage` is the explicit "Pin this page" derivation shared with
 * NavigatorPane's `bookmarkService` (moved here from that module, together with
 * its tests): `entityrecord` -> target, `entitylist` by `viewId` -> target,
 * anything else -> a web-link of the top-window URL with a meaningful name.
 *
 * The passive history loop must NOT pick up the wider cases — see the last
 * describe block.
 */

import type { XrmContext } from '../../../utils/xrmContext';
import {
  deriveCapturedPage,
  startNavigatorCapture,
  DEFAULT_CAPTURE_POLL_INTERVAL_MS,
} from '../navigatorCaptureService';
import { NavItemPageType } from '../navItemRepository';

const MATTER_ID = '11111111-1111-1111-1111-111111111111';
const VIEW_ID = '22222222-2222-2222-2222-222222222222';

interface FakePageContextInput {
  entityName?: string;
  entityId?: string;
  entityRecordName?: string;
  pageType?: 'entityrecord' | 'entitylist' | 'dashboard' | 'webresource' | 'custom';
  viewId?: string;
  name?: string;
}

function xrmWith(input: FakePageContextInput | undefined): XrmContext {
  return {
    Utility: { getPageContext: jest.fn(() => (input ? { input } : {})) },
  } as unknown as XrmContext;
}

describe('deriveCapturedPage — logical targets', () => {
  it('entityrecord with an entity name and id -> a record target with a normalized id', () => {
    const captured = deriveCapturedPage(
      xrmWith({ pageType: 'entityrecord', entityName: 'sprk_matter', entityId: `{${MATTER_ID.toUpperCase()}}` })
    );

    expect(captured).toEqual({
      kind: 'target',
      targetLogicalName: 'sprk_matter',
      targetId: MATTER_ID,
      pageType: NavItemPageType.EntityRecord,
      displayName: 'Matter',
    });
  });

  it('entityrecord uses the host-preloaded entityRecordName as the display name', () => {
    const captured = deriveCapturedPage(
      xrmWith({
        pageType: 'entityrecord',
        entityName: 'sprk_matter',
        entityId: MATTER_ID,
        entityRecordName: '  Acme v. Widget Co ',
      })
    );

    expect(captured).toMatchObject({ kind: 'target', displayName: 'Acme v. Widget Co' });
  });

  it('entitylist with an entity name and viewId -> a view target keyed on the view', () => {
    const captured = deriveCapturedPage(
      xrmWith({ pageType: 'entitylist', entityName: 'sprk_matter', viewId: VIEW_ID })
    );

    expect(captured).toEqual({
      kind: 'target',
      targetLogicalName: 'sprk_matter',
      targetId: VIEW_ID,
      pageType: NavItemPageType.EntityList,
      displayName: 'Matter view',
    });
  });
});

describe('deriveCapturedPage — web-link fallback', () => {
  const originalTitle = document.title;

  afterEach(() => {
    document.title = originalTitle;
  });

  // `window.top === window` in jsdom, so the URL is the test env's own
  // `http://localhost/` — the VALUE isn't the point, the name order and shape are.

  it('custom page: the page-context name wins over document.title', () => {
    document.title = 'Some Generic Title - Microsoft Dynamics 365';

    const captured = deriveCapturedPage(xrmWith({ pageType: 'custom', name: ' sprk_emailprocessing ' }));

    expect(captured).toMatchObject({ kind: 'weblink', displayName: 'sprk_emailprocessing' });
    expect(typeof (captured as { url: string }).url).toBe('string');
  });

  it('custom page with no name: falls back to document.title with the MDA suffix stripped', () => {
    document.title = 'SpaarkeAi - Microsoft Dynamics 365';

    expect(deriveCapturedPage(xrmWith({ pageType: 'custom' }))).toMatchObject({
      kind: 'weblink',
      displayName: 'SpaarkeAi',
    });
  });

  it('a "name" on a non-custom page is ignored', () => {
    document.title = 'Sales Dashboard - Power Apps';

    expect(deriveCapturedPage(xrmWith({ pageType: 'dashboard', name: 'ignored' }))).toMatchObject({
      displayName: 'Sales Dashboard',
    });
  });

  it('dashboard with a blank title: falls back to the URL hostname', () => {
    document.title = '';

    expect(deriveCapturedPage(xrmWith({ pageType: 'dashboard' }))).toMatchObject({
      kind: 'weblink',
      displayName: 'localhost',
    });
  });

  it('a title that is only the MDA suffix is treated as blank -> hostname', () => {
    document.title = ' - Dynamics 365';

    expect(deriveCapturedPage(xrmWith({ pageType: 'webresource' }))).toMatchObject({ displayName: 'localhost' });
  });

  it('entitylist without a viewId falls back to a web-link rather than null', () => {
    expect(deriveCapturedPage(xrmWith({ pageType: 'entitylist', entityName: 'sprk_matter' }))).toMatchObject({
      kind: 'weblink',
    });
  });

  it('entityrecord without an id (unsaved form) falls back to a web-link rather than null', () => {
    expect(deriveCapturedPage(xrmWith({ pageType: 'entityrecord', entityName: 'sprk_matter' }))).toMatchObject({
      kind: 'weblink',
    });
  });

  it('no getPageContext, or no Xrm at all: still a web-link of the current URL', () => {
    document.title = 'Plain Page';

    expect(deriveCapturedPage({ Utility: {} } as unknown as XrmContext)).toMatchObject({
      kind: 'weblink',
      displayName: 'Plain Page',
    });
    expect(deriveCapturedPage(undefined)).toMatchObject({ kind: 'weblink', displayName: 'Plain Page' });
  });

  it('reads getPageContext exactly once', () => {
    const xrm = xrmWith({ pageType: 'custom', name: 'p' });

    deriveCapturedPage(xrm);

    expect((xrm.Utility as unknown as { getPageContext: jest.Mock }).getPageContext).toHaveBeenCalledTimes(1);
  });
});

describe('startNavigatorCapture — history scope is unchanged by the wider derivation', () => {
  let stop: (() => void) | undefined;

  beforeEach(() => {
    jest.useFakeTimers();
  });

  afterEach(() => {
    stop?.();
    stop = undefined;
    jest.useRealTimers();
    delete (window as unknown as { Xrm?: unknown }).Xrm;
  });

  function installXrm(input: FakePageContextInput) {
    const createRecord = jest.fn(async () => ({ id: 'row-1' }));
    (window as unknown as { Xrm: unknown }).Xrm = {
      WebApi: {
        retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
        retrieveRecord: jest.fn(async () => ({})),
        createRecord,
        updateRecord: jest.fn(async () => ({})),
        deleteRecord: jest.fn(async () => ({})),
      },
      Utility: {
        getGlobalContext: jest.fn(() => ({ userSettings: { userId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa' } })),
        getPageContext: jest.fn(() => ({ input })),
        getEntityMetadata: jest.fn(async () => ({})),
      },
    };
    return createRecord;
  }

  it.each([
    [
      'an entitylist page with a viewId',
      { pageType: 'entitylist' as const, entityName: 'sprk_matter', viewId: VIEW_ID },
    ],
    ['a custom page with a name', { pageType: 'custom' as const, name: 'sprk_emailprocessing' }],
  ])('%s is not written as history and reports no current page', async (_label, input) => {
    const createRecord = installXrm(input);
    const onCurrentPageChange = jest.fn();

    stop = startNavigatorCapture({ onCurrentPageChange });
    await jest.advanceTimersByTimeAsync(DEFAULT_CAPTURE_POLL_INTERVAL_MS);

    // Derived page stays null (the loop's initial state), so no change fires and nothing is written.
    expect(createRecord).not.toHaveBeenCalled();
    expect(onCurrentPageChange).not.toHaveBeenCalled();
  });

  it('an entityrecord page is still captured as a record', async () => {
    installXrm({ pageType: 'entityrecord', entityName: 'sprk_matter', entityId: MATTER_ID });
    const onCurrentPageChange = jest.fn();

    stop = startNavigatorCapture({ onCurrentPageChange });
    await jest.advanceTimersByTimeAsync(DEFAULT_CAPTURE_POLL_INTERVAL_MS);

    expect(onCurrentPageChange).toHaveBeenCalledWith({
      entityLogicalName: 'sprk_matter',
      entityId: MATTER_ID,
      pageType: NavItemPageType.EntityRecord,
    });
  });
});
