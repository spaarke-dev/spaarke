/**
 * Mock API service for local development (VITE_DEV_MOCK=true).
 * Intercepts bffApiCall requests and returns mock data from mock-data.ts.
 */

import {
  MOCK_USER,
  MOCK_PROJECTS,
  MOCK_DOCUMENTS,
  MOCK_EVENTS,
  MOCK_CONTACTS,
  MOCK_ORGANIZATIONS,
  MOCK_CREATABLE_EVENT_TYPES,
} from './mock-data';
import { ApiError } from '../types';

/** The grants the mock user issued this session (task 140's contact-side Grant Access). */
const MOCK_ISSUED_GRANTS: Array<{
  accessRecordId: string;
  contactId: string;
  fullName: string | null;
  email: string | null;
  accessLevel: number;
  expiryDate: string;
}> = [];

/** Simulate realistic API latency */
function delay<T>(value: T, ms = 400): Promise<T> {
  return new Promise(resolve => setTimeout(() => resolve(value), ms));
}

/** Wrap a list in the OData collection envelope */
function collection<T>(items: T[]): { value: T[] } {
  return { value: items };
}

/** Local-dev notification feed (task 055): two items on the first mock project; `/seen` marks them read. */
let mockNotificationsSeenAt: string | null = null;
const MOCK_NOTIFICATION_TIMES = [new Date(Date.now() - 20 * 60_000), new Date(Date.now() - 3 * 3_600_000)];

function mockNotificationFeed() {
  const value = [
    {
      kind: 'message',
      id: '00000000-0000-4000-8000-0000000a0001',
      recordType: 'projects',
      recordId: '00000000-0000-4000-8000-0000000b0001',
      recordTitle: 'Mock project',
      occurredOn: MOCK_NOTIFICATION_TIMES[0].toISOString(),
      senderName: 'Sam Rivera',
    },
    {
      kind: 'grant',
      id: '00000000-0000-4000-8000-0000000a0002',
      recordType: 'matters',
      recordId: '00000000-0000-4000-8000-0000000b0002',
      recordTitle: null,
      occurredOn: MOCK_NOTIFICATION_TIMES[1].toISOString(),
      senderName: null,
    },
  ].map(item => ({
    ...item,
    isUnread: mockNotificationsSeenAt === null || Date.parse(item.occurredOn) > Date.parse(mockNotificationsSeenAt),
  }));
  return { value, unreadCount: value.filter(i => i.isUnread).length, lastSeenAt: mockNotificationsSeenAt };
}

export function getMockResponse<T>(path: string, options: RequestInit = {}): Promise<T> {
  const method = (options.method ?? 'GET').toUpperCase();

  // GET / POST /api/v1/external/notifications[/seen] (task 055)
  if (method === 'GET' && path === '/api/v1/external/notifications') {
    return delay(mockNotificationFeed() as unknown as T);
  }
  if (method === 'POST' && path === '/api/v1/external/notifications/seen') {
    mockNotificationsSeenAt = new Date().toISOString();
    return delay({ lastSeenAt: mockNotificationsSeenAt } as unknown as T);
  }

  // GET /api/v1/external/me
  if (method === 'GET' && path === '/api/v1/external/me') {
    return delay(MOCK_USER as unknown as T);
  }

  // GET /api/v1/external/projects
  if (method === 'GET' && path === '/api/v1/external/projects') {
    return delay(collection(MOCK_PROJECTS) as unknown as T);
  }

  // GET /api/v1/external/projects/:id
  const projectById = path.match(/^\/api\/v1\/external\/projects\/([^/]+)$/);
  if (method === 'GET' && projectById) {
    const project = MOCK_PROJECTS.find(p => p.sprk_projectid === projectById[1]);
    if (!project) throw new ApiError(404, `Mock project not found: ${projectById[1]}`);
    return delay(project as unknown as T);
  }

  // GET /api/v1/external/projects/:id/documents
  const docsByProject = path.match(/^\/api\/v1\/external\/projects\/([^/]+)\/documents/);
  if (method === 'GET' && docsByProject) {
    return delay(collection(MOCK_DOCUMENTS[docsByProject[1]] ?? []) as unknown as T);
  }

  // GET /api/v1/external/{projects|matters|workassignments}/:id/events (matter and work assignment: task 039 / 057;
  // the mock has no matter or work assignment rows, so those answer an empty list)
  const eventsByRoot = path.match(/^\/api\/v1\/external\/(?:projects|matters|workassignments)\/([^/]+)\/events/);
  if (method === 'GET' && eventsByRoot) {
    // `creatableEventTypes` is on the event lists only (R4 task 014: the types the caller may create here).
    return delay({
      ...collection(MOCK_EVENTS[eventsByRoot[1]] ?? []),
      canCreate: true,
      creatableEventTypes: MOCK_CREATABLE_EVENT_TYPES,
    } as unknown as T);
  }

  // GET /api/v1/external/{projects|matters|workassignments}/:id/assignable-people (task 014: Assigned To of the event forms)
  if (
    method === 'GET' &&
    /^\/api\/v1\/external\/(?:projects|matters|workassignments)\/[^/]+\/assignable-people/.test(path)
  ) {
    return delay({
      value: [
        { contactId: 'contact-mock-me', name: 'Jane Smith', isMe: true },
        { contactId: 'contact-mock-other', name: 'Alex Rivera', isMe: false },
      ],
    } as unknown as T);
  }

  // GET /api/v1/external/projects/:id/contacts
  const contactsByProject = path.match(/^\/api\/v1\/external\/projects\/([^/]+)\/contacts/);
  if (method === 'GET' && contactsByProject) {
    return delay(collection(MOCK_CONTACTS[contactsByProject[1]] ?? []) as unknown as T);
  }

  // GET /api/v1/external/projects/:id/organizations
  const orgsByProject = path.match(/^\/api\/v1\/external\/projects\/([^/]+)\/organizations/);
  if (method === 'GET' && orgsByProject) {
    return delay(collection(MOCK_ORGANIZATIONS[orgsByProject[1]] ?? []) as unknown as T);
  }

  // POST /api/v1/external/{projects|matters|workassignments}/:id/events (create event; `eventTypeId` names its type)
  const createEvent = path.match(/^\/api\/v1\/external\/(?:projects|matters|workassignments)\/([^/]+)\/events$/);
  if (method === 'POST' && createEvent) {
    const body = options.body ? JSON.parse(options.body as string) : {};
    const newEvent = {
      sprk_eventid: `evt-mock-${Date.now()}`,
      sprk_name: body.sprk_name ?? 'New Event',
      sprk_duedate: body.sprk_duedate ?? null,
      sprk_status: body.sprk_status ?? 659490001, // Open (statuscode) — the BFF default
      _sprk_regardingproject_value: createEvent[1], // sprk_event's project lookup (it has no sprk_projectid)
      createdon: new Date().toISOString(),
      sprk_priority: body.sprk_priority ?? 100000001,
      sprk_description: body.sprk_description ?? null,
      eventTypeId: body.eventTypeId ?? null,
      eventTypeName: MOCK_CREATABLE_EVENT_TYPES.find(t => t.id === body.eventTypeId)?.name ?? null,
    };
    return delay(newEvent as unknown as T, 600);
  }

  // POST /api/v1/external/servicerequests (Legal Front Door intake, r3 task 052): echo a created id.
  if (method === 'POST' && path === '/api/v1/external/servicerequests') {
    return delay({ sprk_servicerequestid: '00000000-0000-4000-8000-0000000c0001' } as unknown as T, 600);
  }

  // Contact-side Grant Access (task 140) — POST/GET /api/v1/external/contact-grants, POST …/contact-grants/revoke.
  // The mock keeps the issued grants in memory for the session, mirroring the server's response shapes.
  if (method === 'POST' && path === '/api/v1/external/contact-grants') {
    const body = options.body ? JSON.parse(options.body as string) : {};
    const today = new Date();
    const expiry = new Date(Date.UTC(today.getUTCFullYear(), today.getUTCMonth(), today.getUTCDate() + 90));
    const grant = {
      accessRecordId: `grant-mock-${Date.now()}`,
      contactId: body.granteeContactId ?? `contact-mock-${Date.now()}`,
      fullName: null,
      email: body.granteeEmail ?? null,
      accessLevel: body.accessLevel ?? 100000000,
      expiryDate: expiry.toISOString().slice(0, 10),
    };
    MOCK_ISSUED_GRANTS.push(grant);
    return delay(
      {
        accessRecordId: grant.accessRecordId,
        granteeContactId: grant.contactId,
        grantedAccessLevel: grant.accessLevel,
        narrowed: false,
        expiryDate: grant.expiryDate,
        expiryNarrowed: false,
      } as unknown as T,
      600
    );
  }

  if (method === 'GET' && path.startsWith('/api/v1/external/contact-grants?')) {
    return delay({ grants: [...MOCK_ISSUED_GRANTS] } as unknown as T);
  }

  if (method === 'POST' && path === '/api/v1/external/contact-grants/revoke') {
    const body = options.body ? JSON.parse(options.body as string) : {};
    const index = MOCK_ISSUED_GRANTS.findIndex(g => g.accessRecordId === body.accessRecordId);
    if (index < 0) throw new ApiError(404, 'Mock: no access that you granted was found with this id.');
    MOCK_ISSUED_GRANTS.splice(index, 1);
    return delay(
      { accessRecordId: body.accessRecordId, deactivatedCount: 1, accessRemainsFromOthers: false } as unknown as T,
      400
    );
  }

  console.warn(`[MockService] Unhandled mock path: ${method} ${path}`);
  throw new ApiError(404, `Mock: no handler for ${method} ${path}`);
}

/**
 * Local-dev answer for the shared grids' Dataverse reads (`BffDataverseClient` over `gridDataverseClient.ts`, #3331),
 * the raw-`Response` counterpart of {@link getMockResponse}. Mock mode has no BFF and no signed-in account, so a grid read
 * must never acquire a token (that starts the CIAM sign-in redirect) or reach the network: it is answered here.
 *
 * Mock mode carries no grid configuration or rows: the row query answers an empty page, the saved-query list answers
 * none, and a single saved query / metadata / record answers 404 (ProblemDetails), which the grid shows as its own
 * empty or load-error state. `url` is the `BffDataverseClient` request URL; only its path is read (its `/dataverse/...` tail: the source scan in out-of-plane-routes.test.ts allows no other plane prefix literal).
 */
export function getMockDataverseGridResponse(url: string, init: RequestInit = {}): Response {
  const method = (init.method ?? 'GET').toUpperCase();
  let pathname = '';
  try {
    pathname = new URL(url).pathname;
  } catch {
    // an unparseable URL falls through to the 404 below
  }
  const json = (status: number, body: unknown, contentType = 'application/json'): Response =>
    new Response(JSON.stringify(body), { status, headers: { 'Content-Type': contentType } });

  if (method === 'POST' && pathname.endsWith('/dataverse/fetch')) {
    return json(200, { entities: [], moreRecords: false });
  }
  if (method === 'GET' && pathname.includes('/dataverse/savedqueries/')) {
    return json(200, []);
  }
  return json(
    404,
    {
      title: 'Not found',
      status: 404,
      detail: 'Mock mode has no grid data for this read.',
      errorCode: 'DEV_MOCK_NO_DATA',
    },
    'application/problem+json'
  );
}
