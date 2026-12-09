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
  const labelKey = nonBlank(keys?.labelKey, DEFAULT_TIMELINE_LABEL_KEY);
  const valueKey = nonBlank(keys?.valueKey, DEFAULT_TIMELINE_VALUE_KEY);

  let rows: unknown = raw;
  if (typeof raw === 'string') {
    if (raw.trim().length === 0) return [];
    try {
      rows = JSON.parse(raw);
    } catch {
      return [];
    }
  }
  if (!Array.isArray(rows)) return [];

  const points: ITimelinePoint[] = [];
  for (const row of rows) {
    if (row === null || typeof row !== 'object' || Array.isArray(row)) return [];
    const record = row as Record<string, unknown>;
    const label = record[labelKey];
    const value = record[valueKey];
    if (typeof label !== 'string' || label.length === 0) return [];
    if (typeof value !== 'number' || !Number.isFinite(value)) return [];
    points.push({ label, value });
  }
  return points;
}
