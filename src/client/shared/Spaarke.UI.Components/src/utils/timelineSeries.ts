/**
 * timelineSeries — parse a stored JSON timeline memo into chart-ready points.
 *
 * Record-header `timeline` cells (ebilling-r1 task 200) hold a JSON array such as
 * `[{"month":"2026-10","spend":12500.00}]`. This parser turns that value into
 * `{ label, value }` points for a bar chart. It is pure and names no table or
 * field: the row keys come from the caller (defaults `month` / `spend`).
 *
 * Never throws. A value that is empty, not JSON, not an array, or holds any row
 * without a string label and a finite number yields `[]`, and the host shows its
 * empty state ("No timeline") rather than raw JSON. One bad row empties the whole
 * series on purpose: a chart with silently dropped months would misstate spend.
 *
 * React-free, so it is safe for every consumer (PCF React 16, code pages React 19).
 */

/** One chart point: the bar label and its value. */
export interface ITimelinePoint {
  label: string;
  value: number;
}

/** Row keys to read. Both optional; defaults are {@link DEFAULT_TIMELINE_LABEL_KEY} / {@link DEFAULT_TIMELINE_VALUE_KEY}. */
export interface ITimelineSeriesKeys {
  labelKey?: string;
  valueKey?: string;
}

/** Default row key for the bar label (the stored finance timeline shape). */
export const DEFAULT_TIMELINE_LABEL_KEY = 'month';

/** Default row key for the bar value (the stored finance timeline shape). */
export const DEFAULT_TIMELINE_VALUE_KEY = 'spend';

function nonBlank(value: string | undefined, fallback: string): string {
  return typeof value === 'string' && value.trim().length > 0 ? value : fallback;
}

/**
 * Parse a timeline value into points, in stored order.
 *
 * @param raw  The stored value: a JSON string (the memo column) or an already
 *             parsed array. Anything else yields `[]`.
 * @param keys Optional row-key override.
 * @returns The points, or `[]` when the value is empty or malformed.
 */
export function parseTimelineSeries(raw: unknown, keys?: ITimelineSeriesKeys): ITimelinePoint[] {
  const valueKey = nonBlank(keys?.valueKey, DEFAULT_TIMELINE_VALUE_KEY);
  const parsed = parseTimelineStacks(raw, { labelKey: keys?.labelKey, seriesKeys: [valueKey] });
  // A single series is required on every row: a missing value is malformed here.
  if (!parsed.present[0] || parsed.points.some(p => p.missing[0])) return [];
  return parsed.points.map(p => ({ label: p.label, value: p.values[0] }));
}

/** One stacked point: the bar label and one value per requested series key, in key order. */
export interface ITimelineStackPoint {
  label: string;
  /** The value per series key; 0 where the row has no such key. */
  values: number[];
  /** Per series key: true when this row has no value for it (null or absent). */
  missing: boolean[];
}

/** {@link parseTimelineStacks} result. */
export interface ITimelineStacks {
  points: ITimelineStackPoint[];
  /** Per series key: true when at least one row has a value for it. */
  present: boolean[];
}

/** Row keys for {@link parseTimelineStacks}: the label key (default `month`) and the series value keys, in stack order. */
export interface ITimelineStackKeys {
  labelKey?: string;
  seriesKeys: readonly string[];
}

/**
 * Parse a timeline value into stacked points (ebilling-r1 task 207): several
 * value keys per row, for example `spend` and `pending`. A row with no value
 * for a key (absent or null) reads it as 0 and is marked `missing`, so a value
 * stored before a series existed still parses; `present` says whether any row
 * has the key. Same malformed rule as {@link parseTimelineSeries}: a row that is
 * not an object, has no string label, or holds a value that is not a finite
 * number empties the whole result. Never throws.
 */
export function parseTimelineStacks(raw: unknown, keys: ITimelineStackKeys): ITimelineStacks {
  const labelKey = nonBlank(keys.labelKey, DEFAULT_TIMELINE_LABEL_KEY);
  const seriesKeys = keys.seriesKeys;
  const empty: ITimelineStacks = { points: [], present: seriesKeys.map(() => false) };

  let rows: unknown = raw;
  if (typeof raw === 'string') {
    if (raw.trim().length === 0) return empty;
    try {
      rows = JSON.parse(raw);
    } catch {
      return empty;
    }
  }
  if (!Array.isArray(rows)) return empty;

  const points: ITimelineStackPoint[] = [];
  const present = seriesKeys.map(() => false);
  for (const row of rows) {
    if (row === null || typeof row !== 'object' || Array.isArray(row)) return empty;
    const record = row as Record<string, unknown>;
    const label = record[labelKey];
    if (typeof label !== 'string' || label.length === 0) return empty;
    const values: number[] = [];
    const missing: boolean[] = [];
    for (let i = 0; i < seriesKeys.length; i++) {
      const value = record[seriesKeys[i]];
      if (value === undefined || value === null) {
        values.push(0);
        missing.push(true);
        continue;
      }
      if (typeof value !== 'number' || !Number.isFinite(value)) return empty;
      values.push(value);
      missing.push(false);
      present[i] = true;
    }
    points.push({ label, values, missing });
  }
  return { points, present };
}
