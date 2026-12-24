/**
 * A fetch double for Finish-sequence tests (bff-performance-r1 FR-03, task 033): every request is answered by the
 * test's `answer` function, except a request the test chose to HOLD, which stays in flight until the test releases it.
 * The double records when each request started and ended, so a test can say "the send started while the document
 * attaches were still in flight" or "the send did not start before the last attach ended".
 *
 * No fake timers: `settle()` lets queued promise callbacks and zero-delay timers run.
 */

export interface IHeldRequest {
  url: string;
  init?: RequestInit;
  /** Let the request go on to `answer`. */
  release: () => void;
}

export type Answer = (url: string, init?: RequestInit) => Response | Promise<Response>;

/** A URL fragment (substring) or a URL predicate. */
export type UrlMatch = string | ((url: string) => boolean);

function lineMatches(line: string, what: 'start' | 'end', match: UrlMatch): boolean {
  if (!line.startsWith(`${what} `)) return false;
  const url = line.split(' ')[2] ?? '';
  return typeof match === 'string' ? url.includes(match) : match(url);
}

/** A JSON response stand-in; `headers` present so the real content-type rules apply. */
export function jsonResponse(status: number, body: unknown = {}): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: (name: string) => (name.toLowerCase() === 'content-type' ? 'application/json' : null) },
    json: async () => body,
    text: async () => JSON.stringify(body),
  } as unknown as Response;
}

export function heldFetch(answer: Answer) {
  /** `start <method> <url>` and `end <method> <url>` lines, in the order they happened. */
  const log: string[] = [];
  const held: IHeldRequest[] = [];
  let holdIf: (url: string, init?: RequestInit) => boolean = () => false;
  let inFlight = 0;
  let maxInFlight = 0;

  const line = (what: 'start' | 'end', url: string, init?: RequestInit) =>
    `${what} ${(init?.method ?? 'GET').toUpperCase()} ${url}`;

  const fetch = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
    log.push(line('start', url, init));
    inFlight++;
    maxInFlight = Math.max(maxInFlight, inFlight);
    try {
      if (holdIf(url, init)) {
        await new Promise<void>(release => held.push({ url, init, release }));
      }
      return await answer(url, init);
    } finally {
      inFlight--;
      log.push(line('end', url, init));
    }
  });

  return {
    fetch,
    log,
    held,
    get maxInFlight() {
      return maxInFlight;
    },
    /** Hold every LATER request that matches until it is released. */
    hold(predicate: (url: string, init?: RequestInit) => boolean): void {
      holdIf = predicate;
    },
    /** Release the held requests that match (all when no predicate), in the order they were held. */
    release(predicate: (url: string) => boolean = () => true): number {
      const chosen = held.filter(h => predicate(h.url));
      chosen.forEach(h => held.splice(held.indexOf(h), 1));
      chosen.forEach(h => h.release());
      return chosen.length;
    },
    /** Index in `log` of the first `what` line whose URL matches, or -1. */
    indexOf(what: 'start' | 'end', match: UrlMatch): number {
      return log.findIndex(l => lineMatches(l, what, match));
    },
    /** Index in `log` of the LAST `what` line whose URL matches, or -1. */
    lastIndexOf(what: 'start' | 'end', match: UrlMatch): number {
      for (let i = log.length - 1; i >= 0; i--) {
        if (lineMatches(log[i], what, match)) return i;
      }
      return -1;
    },
    /** How many `what` lines have a matching URL. */
    count(what: 'start' | 'end', match: UrlMatch): number {
      return log.filter(l => lineMatches(l, what, match)).length;
    },
  };
}

/** The file name an upload URL names (the last path segment, without the query). */
export const uploadName = (url: string): string => decodeURIComponent(url.split('?')[0].split('/').pop()!);

/** URL predicates for the requests a Create wizard's Finish sends to the BFF. */
export const finishRoutes = {
  upload: (url: string) => url.includes('/files/'),
  documentCreate: (url: string) => url.endsWith('/api/v1/child-records/sprk_document'),
  attach: (url: string) => /\/api\/v1\/documents\/[^/]+\/file$/.test(url),
  analyze: (url: string) => url.endsWith('/analyze'),
  send: (url: string) => url.endsWith('/api/communications/send'),
};

/**
 * The BFF a Create wizard's Finish talks to: the record create (`POST /api/v1/child-records/{recordTable}` →
 * `recordId`), uploads (drive item `item-<name>`), document creates (`doc-<name without extension>`, or a 500 for a name
 * in `failCreateFor`), attaches, `/analyze` and sends (each recorded in `sends`). Anything else answers 200 `{}`.
 */
export function finishBff(options: { recordTable: string; recordId: string; failCreateFor?: string[] }) {
  const sends: Array<Record<string, unknown>> = [];
  const answer: Answer = (url, init) => {
    if (url.includes(`/api/v1/child-records/${options.recordTable}`)) {
      return jsonResponse(201, { id: options.recordId });
    }
    if (finishRoutes.upload(url)) {
      const name = uploadName(url);
      return jsonResponse(200, { id: `item-${name}`, name, size: 1, driveId: 'b!drive', isFolder: false });
    }
    if (finishRoutes.documentCreate(url)) {
      const name = JSON.parse(String(init?.body)).sprk_documentname as string;
      if (options.failCreateFor?.includes(name)) {
        return jsonResponse(500, { title: 'Refused', status: 500, detail: 'create refused' });
      }
      return jsonResponse(201, { id: `doc-${name.replace(/\.[^.]+$/, '')}` });
    }
    if (finishRoutes.send(url)) {
      sends.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
      return jsonResponse(200, { communicationId: `comm-${sends.length}` });
    }
    return jsonResponse(200, {});
  };
  return { answer, sends };
}

/** A wizard file whose bytes the fetch double never reads. */
export function finishFile(name: string): {
  id: string;
  name: string;
  sizeBytes: number;
  fileType: string;
  file: File;
} {
  return { id: `u-${name}`, name, sizeBytes: 1, fileType: 'pdf', file: new File(['x'], name) };
}

/** Let queued promise callbacks and zero-delay timers run until the work in flight is waiting on something held. */
export async function settle(rounds = 20): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise(resolve => setTimeout(resolve, 0));
  }
}
