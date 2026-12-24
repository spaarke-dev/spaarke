/**
 * Shared test data for the record-create widget tests (task 029). Not a test file (no `.test.` in the name).
 *
 * The only double is the host's `callTool` (the postMessage bridge) — a scripted fake per tool name — and, for the jsdom suites,
 * a `Response` stand-in, because jsdom has none (same stand-in as the Decisions widget's `laneFixtures.ts`).
 */
export const DRAFT_ID = '3f2a9c10-7d4e-4b8a-9c21-5e6f7a8b9c0d';
export const FILE_1 = '0a1b2c3d-1111-4aaa-8bbb-000000000001';
export const FILE_2 = '0a1b2c3d-2222-4aaa-8bbb-000000000002';
export const MATTER_TYPE_ID = 'aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa';
export const PRACTICE_AREA_ID = 'bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb';
export const PROJECT_TYPE_ID = 'cccccccc-3333-4333-8333-cccccccccccc';
export const RECORD_ID = 'dddddddd-4444-4444-8444-dddddddddddd';
export const CONSOLE_LINK = `https://org.example.crm/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=${RECORD_ID}`;

export const TWO_FILES = [
  { fileId: FILE_1, name: 'Engagement letter.pdf', contentType: 'application/pdf', sizeBytes: 2048 },
  {
    fileId: FILE_2,
    name: 'Scope of work.docx',
    contentType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    sizeBytes: 1536,
  },
];

export function draftBody(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    draftId: DRAFT_ID,
    recordType: 'matter',
    hints: {},
    files: [],
    preFill: null,
    expiresAt: '2026-12-13T18:00:00Z',
    ...overrides,
  };
}

export type ToolAnswer = {
  structuredContent?: unknown;
  isError?: boolean;
  content?: Array<{ type: string; text?: string }>;
};

export const ok = (structuredContent: unknown): ToolAnswer => ({ structuredContent });

export const toolError = (reasonCode: string, message: string, status = 404): ToolAnswer => ({
  isError: true,
  structuredContent: { reasonCode, message, status },
  content: [{ type: 'text', text: message }],
});

/** A lookup answer as `spaarke_search_record_lookup` gives it (task 025, LookupBody). */
export function lookupBody(field: string, candidates: Array<{ id: string; name: string }>): Record<string, unknown> {
  return {
    recordType: 'matter',
    field,
    label: field,
    entity: 'sprk_x',
    idColumn: 'tool_idcol',
    nameColumn: 'tool_namecol',
    tooShort: false,
    minQueryLength: 0,
    truncated: false,
    candidates,
  };
}

/** jsdom has no `Response`; the shims build real-shaped ones (status, ok, headers, json, text). */
export function installResponseStandIn(): void {
  if (typeof globalThis.Response !== 'undefined') return;
  class ResponseStandIn {
    readonly status: number;
    readonly ok: boolean;
    readonly headers: Map<string, string>;
    private readonly body: string;
    constructor(body?: string | null, init?: { status?: number; headers?: Record<string, string> }) {
      this.body = body ?? '';
      this.status = init?.status ?? 200;
      this.ok = this.status >= 200 && this.status <= 299;
      this.headers = new Map(Object.entries(init?.headers ?? {}));
    }
    json(): Promise<unknown> {
      return Promise.resolve(JSON.parse(this.body));
    }
    text(): Promise<string> {
      return Promise.resolve(this.body);
    }
  }
  (globalThis as unknown as { Response: unknown }).Response = ResponseStandIn;
}
