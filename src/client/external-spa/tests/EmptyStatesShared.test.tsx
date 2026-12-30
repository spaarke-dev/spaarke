/**
 * R4 (issue #2975) - the external SPA's remaining hand-rolled empty states render the shared `EmptyState` from
 * `@spaarke/ui-components` (the same conversion R4 task 024 / FR-17 made for the events calendar and the record sections).
 *
 * For each converted screen: render it empty and the shared state fires (a `role="status"` region with the screen's own
 * wording); render it with content and it does not. Real components throughout; only the network seam (`bffApiCall`, and
 * for the dashboard its own data reads and context hook), the way the neighbouring tests do it.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DocumentRegular } from '@fluentui/react-icons';
import { MemoryRouter } from 'react-router-dom';

const h = vi.hoisted(() => ({
  bffApiCall: vi.fn(),
  getEvents: vi.fn(),
  getDocuments: vi.fn(),
  refresh: vi.fn(),
  getProjects: vi.fn(),
  listContactGrants: vi.fn(),
  libraryWidgetsFor: vi.fn(),
  context: null as unknown,
}));

/** The external context a caller with access to the given projects gets (one stable object per call). */
const contextFor = (projectIds: string[]): unknown => ({
  contactId: 'c-1',
  email: 'counsel@firm-a.example',
  projects: projectIds.map(projectId => ({ projectId, accessLevel: 'ViewOnly' })),
});

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  // `listContactGrants` is replaced as well as `bffApiCall`: it calls the module's own `bffApiCall`, which the spread above
  // does not reach.
  return { ...actual, bffApiCall: h.bffApiCall, bffApiBlob: vi.fn(), listContactGrants: h.listContactGrants };
});

// The widget registry is real except `libraryWidgetsFor`, which defaults to the real rule (set in beforeEach): no caller
// plane of the real registry is entitled to zero widgets, so the empty library needs the rule substituted.
vi.mock('../src/registry/widgetRegistry', async () => {
  const actual = await vi.importActual<typeof import('../src/registry/widgetRegistry')>(
    '../src/registry/widgetRegistry'
  );
  return { ...actual, libraryWidgetsFor: h.libraryWidgetsFor };
});

vi.mock('../src/api/web-api-client', async () => {
  const actual = await vi.importActual<typeof import('../src/api/web-api-client')>('../src/api/web-api-client');
  return {
    ...actual,
    getProjects: h.getProjects,
    getEvents: h.getEvents,
    getDocuments: h.getDocuments,
  };
});

// The context object must be the SAME object on every render: the dashboard refetches (and sets state) whenever the
// object changes, so a fresh one per call would re-render without end. Each test sets `h.context` once.
vi.mock('../src/hooks/useExternalContext', () => ({
  useExternalContext: () => ({ context: h.context, isLoading: false, error: null, refresh: h.refresh }),
}));

import { OutsideCounselDashboard } from '../src/pages/OutsideCounselDashboard';
import { ContactsOrganizations } from '../src/components/ContactsOrganizations';
import { IssuedGrantsList } from '../src/components/IssuedGrantsList';
import { NotificationBell } from '../src/components/shell/NotificationBell';
import { QuickStartPane } from '../src/components/shell/QuickStartPane';
import { WidgetLibraryModal } from '../src/components/shell/WidgetLibraryModal';
import { PortalWorkspaceShell } from '../src/components/shell/PortalWorkspaceShell';
import { RecordOpenerProvider } from '../src/components/detail/RecordOpener';
import * as widgetRegistry from '../src/registry/widgetRegistry';
import type { MeEntitlementsResponse } from '../src/api/me-client';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

const inTheme = (ui: React.ReactElement): React.ReactElement => (
  <FluentProvider theme={webLightTheme}>{ui}</FluentProvider>
);

/** The shared EmptyState's own region: `role="status"` holding the given text. */
const statusWith = (text: string): HTMLElement | undefined =>
  screen.queryAllByRole('status').find(el => (el.textContent ?? '').includes(text));

/** Asserts the shared EmptyState fired with every given text in one `role="status"` region (and that it is the shared one). */
async function expectEmptyState(...texts: string[]): Promise<HTMLElement> {
  const region = await waitFor(() => {
    const found = statusWith(texts[0]);
    expect(found, `an empty-state region with "${texts[0]}"`).toBeTruthy();
    return found as HTMLElement;
  });
  for (const t of texts) expect(region.textContent).toContain(t);
  // The shared component's own markup: a polite live region carrying its size.
  expect(region.getAttribute('aria-live')).toBe('polite');
  expect(region.getAttribute('data-size')).toBeTruthy();
  return region;
}

const expectNoEmptyState = (...texts: string[]): void => {
  for (const t of texts) expect(statusWith(t), `no empty state with "${t}"`).toBeUndefined();
};

/** jsdom does no layout; Fluent's focus manager treats everything as hidden unless it is given the geometry a browser has. */
const realOffsetParent = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'offsetParent');
let rectSpy: { mockRestore: () => void } | undefined;
function installLayout(): void {
  Object.defineProperty(HTMLElement.prototype, 'offsetParent', {
    configurable: true,
    get(this: HTMLElement) {
      return this.parentNode;
    },
  });
  rectSpy = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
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

beforeEach(async () => {
  const registry = await vi.importActual<typeof import('../src/registry/widgetRegistry')>(
    '../src/registry/widgetRegistry'
  );
  h.bffApiCall.mockReset();
  h.getEvents.mockReset();
  h.getDocuments.mockReset();
  h.listContactGrants.mockReset();
  h.getProjects.mockReset();
  h.getProjects.mockResolvedValue({
    items: [{ sprk_projectid: 'p-1', sprk_name: 'Alpha Merger', sprk_referencenumber: 'PRJ-1' }],
    truncated: false,
  });
  h.libraryWidgetsFor.mockReset();
  h.libraryWidgetsFor.mockImplementation(registry.libraryWidgetsFor);
  h.context = contextFor(['p-1']);
  installLayout();
});
afterEach(() => {
  rectSpy?.mockRestore();
  if (realOffsetParent) Object.defineProperty(HTMLElement.prototype, 'offsetParent', realOffsetParent);
});

// ---------------------------------------------------------------------------
// OutsideCounselDashboard (its own copy of EmptyState is gone)
// ---------------------------------------------------------------------------

const DASHBOARD_EMPTY = [
  'No recent activity found across your projects.',
  'No upcoming events or tasks in the next 30 days.',
  'No documents found across your projects.',
  'You do not have access to any projects yet.',
];

const renderDashboard = (): void => {
  render(
    inTheme(
      <MemoryRouter>
        <OutsideCounselDashboard />
      </MemoryRouter>
    )
  );
};

/** A local calendar date `days` from today as "yyyy-MM-dd" (the shape Dataverse sends for a Date Only field). */
function dayFromToday(days: number): string {
  const d = new Date();
  d.setDate(d.getDate() + days);
  const pad = (n: number): string => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

describe('OutsideCounselDashboard - shared EmptyState', () => {
  it('fires: no projects, no activity, nothing upcoming, no documents (each a role="status" region)', async () => {
    h.context = contextFor([]);
    renderDashboard();

    const projects = await expectEmptyState('You do not have access to any projects yet.');
    expect(projects.textContent).toContain('Contact your administrator to request access.');
    await expectEmptyState('No recent activity found across your projects.');
    await expectEmptyState('No upcoming events or tasks in the next 30 days.');
    await expectEmptyState('No documents found across your projects.');
  });

  it('fires: a project with nothing in it keeps the activity, upcoming and documents empty states, and no project one', async () => {
    h.getEvents.mockResolvedValue({ items: [], truncated: false });
    h.getDocuments.mockResolvedValue({ items: [], truncated: false });
    renderDashboard();

    await expectEmptyState('No recent activity found across your projects.');
    await expectEmptyState('No upcoming events or tasks in the next 30 days.');
    await expectEmptyState('No documents found across your projects.');
    expectNoEmptyState('You do not have access to any projects yet.');
  });

  it('fires: the notifications popover says there is nothing (the feed is a placeholder, always empty)', async () => {
    h.getEvents.mockResolvedValue({ items: [], truncated: false });
    h.getDocuments.mockResolvedValue({ items: [], truncated: false });
    renderDashboard();

    fireEvent.click(await screen.findByRole('button', { name: 'Notifications' }));
    await expectEmptyState('No notifications at this time.');
  });

  it('does not fire: projects, events and documents all present', async () => {
    h.getEvents.mockResolvedValue({
      items: [
        {
          sprk_eventid: 'e-1',
          sprk_name: 'Signing call',
          sprk_duedate: dayFromToday(3),
          createdon: new Date().toISOString(),
        },
      ],
      truncated: false,
    });
    h.getDocuments.mockResolvedValue({
      items: [{ sprk_documentid: 'd-1', sprk_name: 'Engagement letter' }],
      truncated: false,
    });
    renderDashboard();

    // Both lists the event feeds (recent activity and upcoming) and the document list have rendered their rows.
    await waitFor(() => expect(screen.getAllByText('Signing call').length).toBeGreaterThanOrEqual(2));
    await screen.findByText('Engagement letter');
    expectNoEmptyState(...DASHBOARD_EMPTY);
  });

  it('does not fire: a list the BFF flagged cut short says so instead of "none"', async () => {
    h.getEvents.mockResolvedValue({ items: [], truncated: true });
    h.getDocuments.mockResolvedValue({ items: [], truncated: true });
    renderDashboard();

    await waitFor(() => expect(screen.getAllByText(/could not be loaded just now/)).toHaveLength(3));
    expectNoEmptyState(...DASHBOARD_EMPTY);
  });
});

// ---------------------------------------------------------------------------
// ContactsOrganizations
// ---------------------------------------------------------------------------

describe('ContactsOrganizations - shared EmptyState', () => {
  it('fires: no contacts and no organisations', async () => {
    h.bffApiCall.mockResolvedValue({ value: [] });
    render(inTheme(<ContactsOrganizations projectId="p-1" />));

    await expectEmptyState('No contacts are associated with this project.');
    await expectEmptyState('No organisations are associated with this project.');
  });

  it('does not fire: contacts and organisations present', async () => {
    h.bffApiCall.mockImplementation(async (path: string) => {
      if (path.endsWith('/contacts')) return { value: [{ contactid: 'c-1', fullname: 'Ada Lovelace' }] };
      if (path.endsWith('/organizations')) return { value: [{ accountid: 'a-1', name: 'Acme Holdings' }] };
      throw new Error(`unexpected path ${path}`);
    });
    render(inTheme(<ContactsOrganizations projectId="p-1" />));

    await screen.findByText('Ada Lovelace');
    await screen.findByText('Acme Holdings');
    expectNoEmptyState('No contacts are associated', 'No organisations are associated');
  });

  it('does not fire: an empty list that was cut short says it is incomplete, not "none"', async () => {
    h.bffApiCall.mockResolvedValue({ value: [], truncated: true });
    render(inTheme(<ContactsOrganizations projectId="p-1" />));

    await waitFor(() => expect(screen.getAllByTestId('truncated-list-notice')).toHaveLength(2));
    expectNoEmptyState('No contacts are associated', 'No organisations are associated');
  });
});

// ---------------------------------------------------------------------------
// IssuedGrantsList
// ---------------------------------------------------------------------------

describe('IssuedGrantsList - shared EmptyState', () => {
  it('fires: the caller has granted no one access', async () => {
    h.listContactGrants.mockResolvedValue({ grants: [] });
    render(inTheme(<IssuedGrantsList recordId="p-1" />));

    await expectEmptyState('You have not given anyone access to this project.');
  });

  it('does not fire: there is a grant', async () => {
    h.listContactGrants.mockResolvedValue({
      grants: [
        {
          accessRecordId: 'g-1',
          contactId: 'c-1',
          fullName: 'Ada Lovelace',
          email: null,
          accessLevel: 1,
          expiryDate: null,
        },
      ],
    });
    render(inTheme(<IssuedGrantsList recordId="p-1" />));

    await screen.findByText('Ada Lovelace');
    expectNoEmptyState('You have not given anyone access');
  });

  it('does not fire: a failed read is an error, not "no one"', async () => {
    h.listContactGrants.mockRejectedValue(new Error('boom'));
    render(inTheme(<IssuedGrantsList recordId="p-1" />));

    await screen.findByText('The access you granted could not be loaded.');
    expectNoEmptyState('You have not given anyone access');
  });
});

// ---------------------------------------------------------------------------
// NotificationBell
// ---------------------------------------------------------------------------

describe('NotificationBell - shared EmptyState', () => {
  const FEED = '/api/v1/external/notifications';

  const renderBell = (): void => {
    render(
      inTheme(
        <RecordOpenerProvider>
          <NotificationBell />
        </RecordOpenerProvider>
      )
    );
  };

  it('fires: a feed that was read and is empty (the test id stays on the wrapper)', async () => {
    h.bffApiCall.mockImplementation(async (path: string) => {
      if (path === FEED) return { value: [], unreadCount: 0, lastSeenAt: null };
      throw new Error(`unexpected path ${path}`);
    });
    renderBell();
    await waitFor(() => expect(h.bffApiCall).toHaveBeenCalledWith(FEED, expect.anything(), expect.anything()));
    fireEvent.click(screen.getByTestId('notification-bell'));

    const wrapper = await screen.findByTestId('notifications-empty');
    const region = within(wrapper).getByRole('status');
    expect(region.textContent).toContain("You're all caught up.");
    expect(region.textContent).toContain('Nothing new in the last 30 days.');
  });

  it('does not fire: a feed with an item', async () => {
    h.bffApiCall.mockImplementation(async (path: string) => {
      if (path === FEED)
        return {
          value: [
            {
              kind: 'grant',
              id: '00000000-0000-4000-8000-000000001001',
              recordType: 'matters',
              recordId: '00000000-0000-4000-8000-000000002001',
              recordTitle: 'Alpha Merger',
              occurredOn: new Date().toISOString(),
              senderName: null,
              isUnread: true,
            },
          ],
          unreadCount: 1,
          lastSeenAt: null,
        };
      if (path === `${FEED}/seen`) return { lastSeenAt: new Date().toISOString() };
      throw new Error(`unexpected path ${path}`);
    });
    renderBell();
    await screen.findByTestId('notification-badge');
    fireEvent.click(screen.getByTestId('notification-bell'));

    await screen.findByRole('list', { name: 'Notifications' });
    expect(screen.queryByTestId('notifications-empty')).toBeNull();
    expectNoEmptyState("You're all caught up.");
  });

  it('does not fire: a failed read is an error, not an empty feed', async () => {
    h.bffApiCall.mockRejectedValue(new Error('boom'));
    renderBell();
    fireEvent.click(screen.getByTestId('notification-bell'));

    await screen.findByTestId('notifications-error');
    expect(screen.queryByTestId('notifications-empty')).toBeNull();
  });
});

// ---------------------------------------------------------------------------
// QuickStartPane ("More Services") and WidgetLibraryModal
// ---------------------------------------------------------------------------

const workforce = (over: Partial<MeEntitlementsResponse> = {}): MeEntitlementsResponse => ({
  displayName: '',
  email: '',
  plane: 'workforce',
  entitlements: ['legal-front-door', 'policy-library'],
  ...over,
});

describe('QuickStartPane More Services - shared EmptyState', () => {
  const openMore = async (me: MeEntitlementsResponse): Promise<HTMLElement> => {
    render(inTheme(<QuickStartPane me={me} onOpenWidget={vi.fn()} />));
    fireEvent.click(screen.getByRole('button', { name: 'Browse all legal services' }));
    return screen.findByRole('dialog');
  };

  it('fires: a caller entitled to no service sees the upcoming-release state', async () => {
    const dialog = await openMore(workforce({ entitlements: [] }));
    const region = within(dialog).getByRole('status');
    expect(region.textContent).toContain('More services arrive in an upcoming release.');
    expect(region.getAttribute('data-size')).toBe('compact');
  });

  it('does not fire: an entitled caller sees services and no empty state', async () => {
    const dialog = await openMore(workforce());
    expect(within(dialog).getAllByRole('button', { name: /NDA assessment/i }).length).toBeGreaterThan(0);
    expect(within(dialog).queryByText('More services arrive in an upcoming release.')).toBeNull();
    expect(within(dialog).queryByRole('status')).toBeNull();
  });
});

describe('WidgetLibraryModal - shared EmptyState', () => {
  const renderLibrary = (me: MeEntitlementsResponse): void => {
    render(inTheme(<WidgetLibraryModal open onClose={vi.fn()} me={me} openWidgetIds={[]} onAdd={vi.fn()} />));
  };

  it('fires: a caller entitled to no widget', async () => {
    h.libraryWidgetsFor.mockReturnValue([]);
    renderLibrary(workforce());

    const dialog = await screen.findByRole('dialog');
    const region = within(dialog).getByRole('status');
    expect(region.textContent).toContain('No widgets are available for your account yet.');
  });

  it('does not fire: a caller with widgets sees the library and no empty state', async () => {
    const me = workforce();
    expect(widgetRegistry.libraryWidgetsFor(me).length).toBeGreaterThan(0);
    renderLibrary(me);

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).queryByRole('status')).toBeNull();
    expect(within(dialog).queryByText('No widgets are available for your account yet.')).toBeNull();
  });
});

// ---------------------------------------------------------------------------
// PortalWorkspaceShell
// ---------------------------------------------------------------------------

describe('PortalWorkspaceShell - shared EmptyState', () => {
  const renderShell = (over: Partial<React.ComponentProps<typeof PortalWorkspaceShell>> = {}) => {
    const onAddWidget = vi.fn();
    const utils = render(
      inTheme(
        <PortalWorkspaceShell
          widgetTabs={[]}
          activeTabId="none"
          onSelectTab={() => undefined}
          onCloseTab={() => undefined}
          onAddWidget={onAddWidget}
          renderWidget={id => <p>widget {id}</p>}
          assistantCollapsed={false}
          onToggleAssistant={() => undefined}
          assistantDock="right"
          onMoveAssistant={() => undefined}
          {...over}
        />
      )
    );
    return { ...utils, onAddWidget };
  };

  it('fires: no widget tab and no Quick Start - heading, description and the Add widget action', () => {
    const { onAddWidget } = renderShell();

    const region = screen.getByRole('status');
    expect(region.textContent).toContain('Nothing to show here');
    expect(region.textContent).toContain('Add a widget to get started.');
    // It stays a heading (the old Title3 was an h3), so heading navigation still lands on it (review F1).
    expect(within(region).getByRole('heading', { level: 3, name: 'Nothing to show here' })).toBeTruthy();
    const button = within(region).getByRole('button', { name: 'Add widget' });
    fireEvent.click(button);
    expect(onAddWidget).toHaveBeenCalledTimes(1);
  });

  it('fires: an open tab with no body, with a Quick Start to go back to, says so', () => {
    renderShell({
      widgetTabs: [{ id: 'docs', title: 'My Documents', icon: DocumentRegular }],
      activeTabId: 'docs',
      quickStart: <p>quick start body</p>,
      renderWidget: () => null,
    });

    const region = screen.getByRole('status');
    expect(region.textContent).toContain('Nothing to show here');
    expect(region.textContent).toContain('Add a widget, or head back to Quick Start.');
  });

  it('does not fire: an open widget tab renders its body', () => {
    renderShell({
      widgetTabs: [{ id: 'docs', title: 'My Documents', icon: DocumentRegular }],
      activeTabId: 'docs',
    });

    expect(screen.getByText('widget docs')).toBeTruthy();
    expect(screen.queryByRole('status')).toBeNull();
    expect(screen.queryByText('Nothing to show here')).toBeNull();
  });

  it('does not fire: the Quick Start home renders in place of the empty state', () => {
    renderShell({ quickStart: <p>quick start body</p> });

    expect(screen.getByText('quick start body')).toBeTruthy();
    expect(screen.queryByRole('status')).toBeNull();
  });
});
