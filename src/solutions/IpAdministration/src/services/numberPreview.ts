/**
 * The live example of a numbering pattern (spaarke-ip-module-r1 task 044, FR-27): what the next family number would look like.
 *
 * A mirror of the BFF's `IpNumberPattern.Parse` and `Render` for display only. The BFF is the authority: Save sends the pattern and a
 * pattern it refuses comes back as 400 with its reason, which the page shows. A pattern this module cannot render has NO example (a
 * reason is given instead); a pattern it renders may still be refused by the BFF (for instance one that could exceed 100 characters).
 *
 * Tokens: `{client}`, `{type}`, `{yy}`, `{yyyy}` and exactly one `{seq:n}` (n = 1 to 9), plus literal text. A scope other than firm must
 * show in the number: client needs `{client}`, type needs `{type}`.
 */

import type { NumberScope } from './ipAdminApi';

export const SAMPLE = { client: 'ACME', type: 'P', sequence: 12 } as const;
export const MAX_SEQUENCE_WIDTH = 9;

export type ExampleResult = { ok: true; example: string } | { ok: false; reason: string };

/** `now` is injected so the example's year is testable. */
export function previewNumber(pattern: string, scope: NumberScope, now: Date = new Date()): ExampleResult {
  if (pattern.trim().length === 0) return { ok: false, reason: 'Type a pattern to see an example.' };

  let out = '';
  let sequences = 0;
  let hasClient = false;
  let hasType = false;
  const text = pattern.trim();
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (c === '}') return { ok: false, reason: 'A closing brace has no opening brace.' };
    if (c !== '{') {
      out += c;
      continue;
    }
    const close = text.indexOf('}', i + 1);
    if (close < 0) return { ok: false, reason: 'An opening brace is never closed.' };
    const name = text.slice(i + 1, close).trim().toLowerCase();
    i = close;
    if (name === 'client') {
      hasClient = true;
      out += SAMPLE.client;
    } else if (name === 'type') {
      hasType = true;
      out += SAMPLE.type;
    } else if (name === 'yy') {
      out += String(now.getFullYear() % 100).padStart(2, '0');
    } else if (name === 'yyyy') {
      out += String(now.getFullYear());
    } else if (/^seq:[0-9]+$/.test(name) && Number(name.slice(4)) >= 1 && Number(name.slice(4)) <= MAX_SEQUENCE_WIDTH) {
      sequences++;
      out += String(SAMPLE.sequence).padStart(Number(name.slice(4)), '0');
    } else {
      return { ok: false, reason: `{${name}} is not a token. Use {client}, {type}, {yy}, {yyyy} and one {seq:1} to {seq:${MAX_SEQUENCE_WIDTH}}.` };
    }
  }

  if (sequences !== 1) return { ok: false, reason: sequences === 0 ? 'The pattern needs one {seq:n} token.' : 'The pattern may have only one {seq:n} token.' };
  if (scope === 'client' && !hasClient) return { ok: false, reason: 'A client-scoped sequence needs {client} in the pattern.' };
  if (scope === 'type' && !hasType) return { ok: false, reason: 'A type-scoped sequence needs {type} in the pattern.' };
  return { ok: true, example: out };
}
