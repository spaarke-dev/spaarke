/**
 * parseTimelineSeries — the stored JSON timeline memo → chart points
 * (ebilling-r1 task 200). Malformed input must yield [] (the host's
 * "No timeline" state), never a throw and never a partial series.
 */

import { parseTimelineSeries, parseTimelineStacks } from '../timelineSeries';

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

  it('still reads one series from a row that also carries other keys (task 207 rows)', () => {
    expect(parseTimelineSeries('[{"month":"2026-10","spend":100,"pending":50}]')).toEqual([
      { label: '2026-10', value: 100 },
    ]);
  });
});

describe('parseTimelineStacks (task 207)', () => {
  const keys = { seriesKeys: ['spend', 'pending'] };

  it('reads every series key per row, in key order', () => {
    expect(
      parseTimelineStacks(
        '[{"month":"2026-11","spend":100,"pending":50},{"month":"2026-12","spend":0,"pending":7.5}]',
        keys
      )
    ).toEqual({
      points: [
        { label: '2026-11', values: [100, 50], missing: [false, false] },
        { label: '2026-12', values: [0, 7.5], missing: [false, false] },
      ],
      present: [true, true],
    });
  });

  it('reads an old-shape row (no pending) as 0 and reports the series as absent', () => {
    expect(parseTimelineStacks('[{"month":"2026-11","spend":100}]', keys)).toEqual({
      points: [{ label: '2026-11', values: [100, 0], missing: [false, true] }],
      present: [true, false],
    });
  });

  it.each([
    ['not JSON', '{not json'],
    ['a string value', '[{"month":"2026-10","spend":1,"pending":"5"}]'],
    ['a non-finite value', [{ month: '2026-10', spend: 1, pending: Number.NaN }]],
    ['a missing label', '[{"spend":1,"pending":1}]'],
  ])('returns no points when the value is malformed (%s)', (_name, raw) => {
    expect(parseTimelineStacks(raw, keys)).toEqual({ points: [], present: [false, false] });
  });
});
