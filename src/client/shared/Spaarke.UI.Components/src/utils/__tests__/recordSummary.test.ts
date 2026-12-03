/**
 * parseRecordSummary: the `sprk_recordsummary` column holds a WorkProductEnvelope JSON string
 * (once a summary has been generated) or legacy plain text. Record headers must show text, never JSON.
 */
import { parseRecordSummary } from '../recordSummary';

const GENERATED_AT = '2026-11-30T14:05:09.123+00:00';

function envelope(payload: unknown, extra: Record<string, unknown> = {}): string {
  return JSON.stringify({
    schemaVersion: '1.0',
    ledgerKey: '05618e5d-ab79-f111-ab0e-7ced8ddc4cc6@t3',
    bindingId: '05618e5d-ab79-f111-ab0e-7ced8ddc4cc6',
    ucId: 'matter-summary',
    turn: 3,
    disposition: 'work_product',
    generatedAt: GENERATED_AT,
    payload,
    ...extra,
  });
}

describe('parseRecordSummary', () => {
  describe('envelope', () => {
    it('returns payload.summary, the tldr bullets joined one per line, and generatedAt', () => {
      const result = parseRecordSummary(
        envelope({
          tldr: ['Trial set for March', 'Settlement talks stalled'],
          summary: 'The matter is in discovery.\n\nA hearing is set.',
          keywords: 'discovery, hearing',
          entities: { organizations: [], persons: [] },
        })
      );

      expect(result).toEqual({
        summary: 'The matter is in discovery.\n\nA hearing is set.',
        tldr: 'Trial set for March\nSettlement talks stalled',
        generatedAt: GENERATED_AT,
      });
    });

    it('never returns the raw JSON as the summary', () => {
      const result = parseRecordSummary(envelope({ tldr: ['One'], summary: 'Body' }));
      expect(result.summary).toBe('Body');
      expect(result.summary).not.toContain('schemaVersion');
    });

    it('tolerates leading and trailing whitespace around the JSON', () => {
      const result = parseRecordSummary(`\n  ${envelope({ tldr: ['One'], summary: 'Body' })}  \n`);
      expect(result).toMatchObject({ summary: 'Body', tldr: 'One', generatedAt: GENERATED_AT });
    });

    it('reads a bare-string tldr', () => {
      expect(parseRecordSummary(envelope({ tldr: 'Just one line', summary: 'Body' })).tldr).toBe('Just one line');
    });

    it('drops blank and non-string tldr entries', () => {
      expect(parseRecordSummary(envelope({ tldr: ['Keep', '', '  ', 7, null, 'Also keep'], summary: 'S' })).tldr).toBe(
        'Keep\nAlso keep'
      );
    });
  });

  describe('envelope missing fields', () => {
    it('payload without tldr: tldr is null, summary is kept', () => {
      expect(parseRecordSummary(envelope({ summary: 'Body only' }))).toEqual({
        summary: 'Body only',
        tldr: null,
        generatedAt: GENERATED_AT,
      });
    });

    it('payload without summary: summary is null, tldr is kept', () => {
      expect(parseRecordSummary(envelope({ tldr: ['Only a headline'] }))).toEqual({
        summary: null,
        tldr: 'Only a headline',
        generatedAt: GENERATED_AT,
      });
    });

    it('empty tldr array and blank summary are null', () => {
      expect(parseRecordSummary(envelope({ tldr: [], summary: '   ' }))).toEqual({
        summary: null,
        tldr: null,
        generatedAt: GENERATED_AT,
      });
    });

    it('envelope with no payload: nulls for text, generatedAt kept, and no raw JSON', () => {
      const raw = JSON.stringify({ schemaVersion: '1.0', generatedAt: GENERATED_AT });
      expect(parseRecordSummary(raw)).toEqual({ summary: null, tldr: null, generatedAt: GENERATED_AT });
    });

    it('envelope with a non-object payload: nulls for text', () => {
      expect(parseRecordSummary(envelope('not an object'))).toEqual({
        summary: null,
        tldr: null,
        generatedAt: GENERATED_AT,
      });
    });

    it('envelope with no generatedAt: generatedAt is null', () => {
      const raw = JSON.stringify({ schemaVersion: '1.0', payload: { summary: 'Body' } });
      expect(parseRecordSummary(raw)).toEqual({ summary: 'Body', tldr: null, generatedAt: null });
    });

    it('envelope with an unparseable generatedAt: generatedAt is null, the text still shows', () => {
      const result = parseRecordSummary(envelope({ summary: 'Body' }, { generatedAt: 'last tuesday-ish' }));
      expect(result).toEqual({ summary: 'Body', tldr: null, generatedAt: null });
    });

    it('envelope with a non-string generatedAt: generatedAt is null', () => {
      expect(parseRecordSummary(envelope({ summary: 'Body' }, { generatedAt: 1764511509 })).generatedAt).toBeNull();
    });
  });

  describe('plain text', () => {
    it('returns the text as the summary, with no tldr and no date', () => {
      expect(parseRecordSummary('A hand-written summary.\nSecond line.')).toEqual({
        summary: 'A hand-written summary.\nSecond line.',
        tldr: null,
        generatedAt: null,
      });
    });

    it('keeps JSON-looking text that is not an envelope as text', () => {
      expect(parseRecordSummary('{"note":"just some json"}')).toEqual({
        summary: '{"note":"just some json"}',
        tldr: null,
        generatedAt: null,
      });
    });

    it('keeps a JSON array or scalar as text', () => {
      expect(parseRecordSummary('["a","b"]').summary).toBe('["a","b"]');
      expect(parseRecordSummary('42').summary).toBe('42');
    });
  });

  describe('malformed JSON', () => {
    it('is returned as plain text and does not throw', () => {
      const raw = '{"schemaVersion":"1.0","payload":{"summary":"cut off';
      expect(() => parseRecordSummary(raw)).not.toThrow();
      expect(parseRecordSummary(raw)).toEqual({ summary: raw, tldr: null, generatedAt: null });
    });

    it('a brace-led sentence is plain text', () => {
      expect(parseRecordSummary('{not json at all').summary).toBe('{not json at all');
    });
  });

  describe('null and empty', () => {
    it.each([null, undefined, '', '   ', '\n\t'])('%j gives all nulls', value => {
      expect(parseRecordSummary(value as string | null | undefined)).toEqual({
        summary: null,
        tldr: null,
        generatedAt: null,
      });
    });

    it('a non-string value (a column read gone wrong) gives all nulls and does not throw', () => {
      expect(parseRecordSummary(123 as unknown as string)).toEqual({ summary: null, tldr: null, generatedAt: null });
      expect(parseRecordSummary({} as unknown as string)).toEqual({ summary: null, tldr: null, generatedAt: null });
    });

    it('returns a fresh object each call (callers cannot corrupt a shared empty)', () => {
      const a = parseRecordSummary(null);
      a.summary = 'mutated';
      expect(parseRecordSummary(null).summary).toBeNull();
    });
  });
});
