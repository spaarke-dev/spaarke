/**
 * Shared fixtures of the docket review queue's tests (spaarke-rules-engine-r1 task 600): answers as the review queue routes send them,
 * a fake BFF that throws its failures as `authenticatedFetch` does, and a fake Xrm.WebApi for the names read as the signed-in user.
 */
import { createReviewNames } from '../DocketReviewQueueWidgetNames';
import { createReviewQueueService } from '../DocketReviewQueueWidgetService';
import type { ReviewHost } from '../DocketReviewCard';

export const BFF = 'https://bff.example';
export const RIGHT = '50000000-0000-4000-8000-000000000001';
export const CANDIDATE = 'ed20fb63-c455-4a9c-ab70-24946fdaef8d';
export const RED_CANDIDATE = '50000000-0000-4000-8000-000000000200';
export const EMAIL = '50000000-0000-4000-8000-0000000000e1';
export const DOCUMENT = '50000000-0000-4000-8000-0000000000d1';
export const ME = '50000000-0000-4000-8000-0000000000a1';
export const COLLEAGUE = '50000000-0000-4000-8000-0000000000a2';
export const EVENT_A = '5c4abb18-466b-46e5-ad56-96d1e072041e';
export const EVENT_B = '80076251-850a-4b2d-9fcc-61f45bd38aba';
export const EVENT_C = '98e3803d-35c6-4825-a414-797b6ab55711';
export const TYPE_CODE = 'US.PAT.OA.NONFINAL.MAILED';

export const item = (overrides: Record<string, unknown> = {}) => ({
  candidateId: CANDIDATE,
  rightId: RIGHT,
  actionTypeCode: TYPE_CODE,
  officeDate: '2026-12-01',
  band: 'yellow',
  bandReasons: [] as string[],
  status: 'open',
  ownerId: null as string | null,
  needsOwner: true,
  receivedOn: '2026-12-02',
  ageDays: 25,
  channels: ['Email'],
  ...overrides,
});

export const redItem = (overrides: Record<string, unknown> = {}) =>
  item({
    candidateId: RED_CANDIDATE,
    band: 'red',
    bandReasons: ['rules.review.check_right_and_type'],
    receivedOn: '2026-12-01',
    ageDays: 26,
    channels: ['OfficeFeed'],
    ...overrides,
  });

export const page = (items: unknown[], overrides: Record<string, unknown> = {}) => ({
  items,
  continuation: null as string | null,
  incomplete: false,
  ...overrides,
});

export const plan = {
  schemaVersion: 1,
  intents: [
    {
      kind: 'CreateTask',
      intentId: 'i-1',
      eventKind: 'Task',
      typeCode: 'PAT.RESP.OA',
      dueDate: '2099-03-01',
      finalDueDate: '2099-06-01',
      memberKey: 'ssp',
      trace: { rule: { ruleKey: 'US-PAT-OA', version: 2 } },
    },
    {
      kind: 'CreateTask',
      intentId: 'i-2',
      eventKind: 'SystemAction',
      typeCode: 'SYS.HIDDEN',
      dueDate: '2099-03-01',
      trace: { rule: { ruleKey: 'US-PAT-OA', version: 2 } },
    },
    { kind: 'SomethingElse' },
  ],
};

export const VERSION = 'v1';

export const card = (overrides: Record<string, unknown> = {}, candidate: Record<string, unknown> = {}) => ({
  version: VERSION as string | null,
  stopReason: null as string | null,
  candidate: item(candidate),
  reviewerState: 'none',
  method: 'Code',
  confidence: null as number | null,
  actionEventId: null,
  sourceDocumentId: DOCUMENT,
  sources: [{ channel: 'Email', signalRef: `email:${EMAIL}`, receivedOn: '2026-12-02' }],
  facts: [
    {
      name: 'assetNumber',
      value: '7654321',
      valueState: 'shown',
      grounding: { sourceRef: `email:${EMAIL}`, start: 0, length: 7 },
    },
  ],
  evidence: [
    { factName: 'assetNumber', sourceRef: `email:${EMAIL}`, start: 0, length: 7, text: null, textState: 'withheld' },
  ],
  plan: { label: 'preview', planHash: 'sha256:abc', releaseId: 'release-1', planState: 'shown', plan },
  ...overrides,
});

export const disposition = (overrides: Record<string, unknown> = {}) => ({
  candidateId: CANDIDATE,
  outcome: 'applied',
  status: 'confirmed',
  ownerId: null,
  actionEventId: EVENT_C,
  ...overrides,
});

export interface Reply {
  status?: number;
  body?: unknown;
  /** No answer at all: the request fails on the way. */
  network?: boolean;
  /** Held until this resolves. */
  wait?: Promise<void>;
}

export const problem = (status: number, errorCode: string, extra: Record<string, unknown> = {}): Reply => ({
  status,
  body: { title: 'Problem', status, detail: `Server detail for ${errorCode}`, errorCode, ...extra },
});

export const NOTICES = 'GET /api/notifications/pending';
export const dismissRoute = (outboxRowId: string) => `POST /api/notifications/${outboxRowId}/dismiss`;

/** One pending row of the notification route. */
export const notice = (outboxRowId: string, outcomeKind: string, overrides: Record<string, unknown> = {}) => ({
  outboxRowId,
  kind: 'rules-notice',
  envelope: {
    kind: 'rules-notice',
    regardingRecordId: RIGHT,
    regardingRecordType: 'sprk_ipright',
    ruleKey: '',
    outcomeKind,
    ...overrides,
  },
});

export interface SentRequest {
  method: string;
  /** The path after `/api/rules/review-queue`, else the whole path, without the query. */
  path: string;
  query: URLSearchParams;
  body: unknown;
  init: RequestInit;
}

/**
 * A fake BFF: `routes` is keyed `"{METHOD} {path}"`, the path being what follows `/api/rules/review-queue` (a notification route keeps
 * its whole path). A list of replies is consumed in order and its last one repeats. A route that is not listed answers 403, as the
 * administrators' route does to others, with two exceptions: there are no notices unless listed, and a preview that is not listed is a
 * route the server does not have.
 */
export function fakeBff(routes: Record<string, Reply | Reply[]>) {
  const sent: SentRequest[] = [];
  const used: Record<string, number> = {};
  const fetch = jest.fn(async (url: string, init: RequestInit = {}) => {
    const address = new URL(url);
    const path = address.pathname.replace('/api/rules/review-queue', '');
    const method = init.method ?? 'GET';
    const key = `${method} ${path}`;
    sent.push({
      method,
      path,
      query: address.searchParams,
      body: typeof init.body === 'string' ? JSON.parse(init.body) : null,
      init,
    });
    const listed =
      routes[key] ??
      (key === NOTICES
        ? { body: { items: [] } }
        : path.endsWith('/preview')
          ? { status: 404, body: null }
          : problem(403, 'rules.admin.not_docketing_admin'));
    const replies = Array.isArray(listed) ? listed : [listed];
    const reply = replies[Math.min(used[key] ?? 0, replies.length - 1)];
    used[key] = (used[key] ?? 0) + 1;
    if (reply.wait) await reply.wait;
    if (reply.network) throw new TypeError('Failed to fetch');
    const status = reply.status ?? 200;
    if (status >= 400) {
      throw Object.assign(new Error(`HTTP ${status}`), { name: 'ApiError', status, problemDetails: reply.body });
    }
    return { ok: true, status, json: async () => reply.body } as unknown as Response;
  });
  const calls = (method: string, path: string) => sent.filter(s => s.method === method && s.path === path);
  return { fetch, sent, calls };
}

export const USER_NAMES: Record<string, string> = { [ME]: 'Robin Reader', [COLLEAGUE]: 'Casey Colleague' };

export const fakeWebApi = () => ({
  retrieveRecord: jest.fn(async (entity: string, id: string) => {
    if (entity === 'sprk_ipright') return { sprk_referencenumber: 'P-100', sprk_name: 'Widget patent' };
    if (entity === 'systemuser') return { fullname: USER_NAMES[id] };
    if (entity === 'sprk_event') {
      return { sprk_eventname: `Office action ${id.slice(0, 4)}`, sprk_basedate: '2026-12-01T00:00:00Z' };
    }
    throw new Error('not readable');
  }),
  retrieveMultipleRecords: jest.fn(async (_entity: string, options?: string) => ({
    entities: options?.includes(TYPE_CODE)
      ? [{ sprk_name: 'Non-final Office Action mailed' }]
      : options?.includes('PAT.RESP.OA')
        ? [{ sprk_name: 'Respond to Office Action' }]
        : [],
  })),
});

export function hostOf(bff: ReturnType<typeof fakeBff>, overrides: Partial<ReviewHost> = {}): ReviewHost {
  return {
    service: createReviewQueueService({ fetch: bff.fetch, baseUrl: BFF }),
    names: createReviewNames(fakeWebApi()),
    currentUserId: ME,
    openRecord: jest.fn(),
    openTimeline: jest.fn(),
    ...overrides,
  };
}

/** jsdom has no ResizeObserver; Fluent's MessageBar uses it. */
export function stubResizeObserver(): void {
  (global as unknown as { ResizeObserver: unknown }).ResizeObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}
