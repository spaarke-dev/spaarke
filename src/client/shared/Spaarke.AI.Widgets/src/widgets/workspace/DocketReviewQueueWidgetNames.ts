/**
 * DocketReviewQueueWidgetNames - the names the review queue's ids and codes stand for, read AS THE SIGNED-IN USER through
 * `Xrm.WebApi` (spaarke-rules-engine-r1 task 600). The routes answer with ids and codes only. A name that cannot be read is null and the
 * screen shows the code or plain words instead; a failed read is not kept, so it is asked again the next time.
 */

import * as React from 'react';

/** The two reads this uses; `Xrm.WebApi` satisfies it. */
export interface ReviewNameSource {
  retrieveRecord(entityName: string, id: string, options?: string): Promise<Record<string, unknown>>;
  retrieveMultipleRecords(entityName: string, options?: string): Promise<{ entities: Record<string, unknown>[] }>;
}

export interface ReviewEventName {
  name: string | null;
  date: string | null;
}

export interface ReviewNames {
  /** An IP right: its reference number and name. */
  right(rightId: string): Promise<string | null>;
  /** An event or Task type, by its catalog code. */
  type(code: string): Promise<string | null>;
  user(userId: string): Promise<string | null>;
  /** A recorded event: its name and base date. */
  event(eventId: string): Promise<ReviewEventName | null>;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const value = (row: Record<string, unknown> | undefined, column: string): string | null => {
  const found = row?.[column];
  return typeof found === 'string' && found.length > 0 ? found : null;
};

export function createReviewNames(source: ReviewNameSource | undefined): ReviewNames {
  const known = new Map<string, Promise<unknown>>();

  function read<T>(key: string, load: (from: ReviewNameSource) => Promise<T | null>): Promise<T | null> {
    if (!source) return Promise.resolve(null);
    const cached = known.get(key) as Promise<T | null> | undefined;
    if (cached) return cached;
    const pending = load(source).then(
      found => {
        if (found === null) known.delete(key);
        return found;
      },
      () => {
        console.warn('[reviewQueue.names] a name could not be read', { key });
        known.delete(key);
        return null;
      }
    );
    known.set(key, pending);
    return pending;
  }

  return {
    right: rightId =>
      read(`right:${rightId}`, async from => {
        if (!GUID.test(rightId)) return null;
        const row = await from.retrieveRecord('sprk_ipright', rightId, '?$select=sprk_name,sprk_referencenumber');
        const parts = [value(row, 'sprk_referencenumber'), value(row, 'sprk_name')].filter(Boolean);
        return parts.length > 0 ? parts.join(' ') : null;
      }),
    type: code =>
      read(`type:${code}`, async from => {
        const result = await from.retrieveMultipleRecords(
          'sprk_eventtype_ref',
          `?$select=sprk_name&$filter=sprk_eventtypecode eq '${encodeURIComponent(code.replace(/'/g, "''"))}'&$top=1`
        );
        return value(result.entities[0], 'sprk_name');
      }),
    user: userId =>
      read(`user:${userId}`, async from => {
        if (!GUID.test(userId)) return null;
        return value(await from.retrieveRecord('systemuser', userId, '?$select=fullname'), 'fullname');
      }),
    event: eventId =>
      read(`event:${eventId}`, async from => {
        if (!GUID.test(eventId)) return null;
        const row = await from.retrieveRecord('sprk_event', eventId, '?$select=sprk_eventname,sprk_basedate');
        return { name: value(row, 'sprk_eventname'), date: value(row, 'sprk_basedate')?.slice(0, 10) ?? null };
      }),
  };
}

/** The result of one name read for the current key: null until it arrives, and when it cannot be read. */
export function useName<T>(key: string | null, load: () => Promise<T | null>): T | null {
  const [state, setState] = React.useState<{ key: string | null; value: T | null }>({ key: null, value: null });
  const latest = React.useRef(load);
  latest.current = load;

  React.useEffect(() => {
    if (key === null) return undefined;
    let current = true;
    void latest.current().then(found => {
      if (current) setState({ key, value: found });
    });
    return () => {
      current = false;
    };
  }, [key]);

  return state.key === key ? state.value : null;
}
