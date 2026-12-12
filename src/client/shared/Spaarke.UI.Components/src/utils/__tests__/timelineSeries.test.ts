/**
 * parseTimelineSeries — the stored JSON timeline memo → chart points
 * (ebilling-r1 task 200). Malformed input must yield [] (the host's
 * "No timeline" state), never a throw and never a partial series.
 */

import { parseTimelineSeries } from '../timelineSeries';

describe('parseTimelineSeries', () => {
  it('parses the stored finance shape with the default month / spend keys, in stored order', () => {
    const raw = '[{"month":"2026-09","spend":800.5},{"month":"2026-10","spend":12500}]';
    expect(parseTimelineSeries(raw)).toEqual([
      { label: '2026-09', value: 800.5 },
      { label: '2026-10', value: 12500 },
    ]);
  });

  it('accepts an already-parsed array', () => {
    expect(parseTimelineSeries([{ month: '2026-10', spend: 0 }])).toEqual([{ label: '2026-10', value: 0 }]);
  });

  it('reads custom label and value keys', () => {
    const raw = JSON.stringify([{ period: 'Q1', amount: 3 }]);
    expect(parseTimelineSeries(raw, { labelKey: 'period', valueKey: 'amount' })).toEqual([{ label: 'Q1', value: 3 }]);
    // The defaults do not match those rows.
    expect(parseTimelineSeries(raw)).toEqual([]);
  });

  it.each([
    ['null', null],
    ['undefined', undefined],
    ['empty string', ''],
    ['whitespace', '   '],
    ['empty array', '[]'],
  ])('returns [] for an empty value (%s)', (_name, raw) => {
    expect(parseTimelineSeries(raw)).toEqual([]);
  });

  it.each([
    ['not JSON', '{not json'],
    ['a JSON object', '{"month":"2026-10","spend":1}'],
    ['a JSON number', '42'],
    ['a number', 42],
    ['a plain object', { month: '2026-10', spend: 1 }],
  ])('returns [] for a non-array value (%s)', (_name, raw) => {
    expect(parseTimelineSeries(raw)).toEqual([]);
  });

  it.each([
    ['a null row', '[{"month":"2026-10","spend":1},null]'],
    ['a non-object row', '[{"month":"2026-10","spend":1},"x"]'],
    ['a missing label', '[{"spend":1}]'],
    ['a numeric label', '[{"month":202610,"spend":1}]'],
    ['an empty label', '[{"month":"","spend":1}]'],
    ['a string value', '[{"month":"2026-10","spend":"12500"}]'],
    ['a missing value', '[{"month":"2026-10"}]'],
  ])('returns [] when any row is bad (%s)', (_name, raw) => {
    expect(parseTimelineSeries(raw)).toEqual([]);
  });
});
