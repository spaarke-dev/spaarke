/**
 * RecordSectionConfiguration — the v1.0 schema of the RecordSection control's
 * `layoutJson` property, its validator, and the resolver that turns it plus
 * entity metadata into the cells the control draws (ebilling-r1 task 200).
 *
 * This is the control's OWN contract. It does not extend RecordHeader's
 * `RecordHeaderConfiguration` (owner decision 2026-12-07: RecordHeader stays
 * untouched). It is read-only by design: there is no `readOnly` or `required`
 * key, because nothing in a section is editable.
 *
 * No table or field name appears here: every name comes from the layout.
 *
 * @see projects/ebilling-r1/notes/200-record-section-pcf.md section 3
 */

import type { EntityAttributeMetadata, EntityMetadata } from '@spaarke/ui-components/dist/services/IDataverseClient';

// ─────────────────────────────────────────────────────────────────────────────
// Schema
// ─────────────────────────────────────────────────────────────────────────────

/** Cell renderers. A field without one gets a renderer from its attribute type. */
export type RecordSectionRenderer =
  | 'text'
  | 'number'
  | 'currency'
  | 'percent'
  | 'date'
  | 'datetime'
  | 'boolean'
  | 'optionset'
  | 'lookup'
  | 'timeline';

export const RECORD_SECTION_RENDERERS: readonly RecordSectionRenderer[] = [
  'text',
  'number',
  'currency',
  'percent',
  'date',
  'datetime',
  'boolean',
  'optionset',
  'lookup',
  'timeline',
];

/**
 * Row keys of a `timeline` cell. Defaults: `month` / `spend`. There is no value
 * format: `@spaarke/visuals` `BarChart` shows raw numbers (it ignores
 * per-point formats), so a format key would promise what the chart cannot do.
 */
export interface RecordSectionTimelineConfig {
  readonly labelKey?: string;
  readonly valueKey?: string;
  /**
   * Stacked series read from each stored row (ebilling-r1 task 207), bottom of
   * the stack first. With one or more, the cell draws a stacked chart with a
   * legend and `valueKey` is not used. A row without a series key reads 0.
   */
  readonly series?: readonly RecordSectionTimelineSeries[];
  /**
   * Stacked series taken from the record itself, not the stored rows (task
   * 207): one value placed in the month of a date column, for a figure that is
   * entered by hand. Drawn on top of `series`; needs `series`.
   */
  readonly fieldSeries?: readonly RecordSectionTimelineFieldSeries[];
  /** Text shown when there is nothing to plot. Default {@link NO_TIMELINE_TEXT_DEFAULT}. */
  readonly emptyText?: string;
}

/** A stacked series from the stored rows: the row key and its legend text. */
export interface RecordSectionTimelineSeries {
  readonly key: string;
  readonly label: string;
}

/**
 * A stacked series from the record: `valueField` (a number column) placed in
 * the bar whose label is the "yyyy-MM" month of `dateField` (a date column).
 * No value, a value of 0, no date, or a month with no bar: not drawn.
 */
export interface RecordSectionTimelineFieldSeries {
  readonly label: string;
  readonly valueField: string;
  readonly dateField: string;
}

/** Default text of a timeline cell with nothing to plot. */
export const NO_TIMELINE_TEXT_DEFAULT = 'No timeline';

export interface RecordSectionFieldConfig {
  /** Attribute logical name. For a lookup, the lookup attribute (not `_x_value`). */
  readonly name: string;
  /** Label override. Default: the attribute display name from metadata. */
  readonly label?: string;
  /** Renderer override. Default: derived from the attribute type. */
  readonly renderer?: RecordSectionRenderer;
  /** Grid span 1–3, clamped to `columns`. Default 1. */
  readonly span?: number;
  /** Row-shape override for a `timeline` cell. */
  readonly timeline?: RecordSectionTimelineConfig;
}

export interface RecordSectionConfiguration {
  readonly _version: '1.0';
  readonly title?: string;
  /** 2 or 3. Default 3. */
  readonly columns?: 2 | 3;
  readonly fields: readonly RecordSectionFieldConfig[];
}

/** Plain text shown in place of the fields when the layout is unusable. */
export const SECTION_NOT_CONFIGURED_TEXT = 'This section is not configured correctly.';

export type RecordSectionParseResult =
  | { readonly ok: true; readonly config: RecordSectionConfiguration }
  | { readonly ok: false; readonly errors: readonly string[] };

// ─────────────────────────────────────────────────────────────────────────────
// Validation
// ─────────────────────────────────────────────────────────────────────────────

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

/**
 * Parse and validate a raw `layoutJson`. Never throws.
 *
 * Invalid (the section shows {@link SECTION_NOT_CONFIGURED_TEXT}): blank, not
 * JSON, not an object, `_version` other than `'1.0'`, `fields` missing or
 * empty, a field without a non-blank string `name`, a non-string `label`.
 *
 * Tolerated (the rest of the layout still applies): an unknown `renderer`
 * (falls back to the attribute type), `columns` other than 2 / 3 (becomes 3),
 * a bad `span` (becomes 1), a non-object `timeline` (ignored). Each is reported
 * in `warnings` so the caller can log it.
 */
export function parseRecordSectionConfiguration(raw: string | null | undefined): RecordSectionParseResult {
  if (typeof raw !== 'string' || raw.trim().length === 0) {
    return { ok: false, errors: ['layoutJson is empty'] };
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch (err) {
    return { ok: false, errors: [`layoutJson is not valid JSON: ${err instanceof Error ? err.message : String(err)}`] };
  }
  if (!isPlainObject(parsed)) return { ok: false, errors: ['layoutJson must be a JSON object'] };

  const errors: string[] = [];
  if (parsed._version !== '1.0') errors.push(`_version must be "1.0" (got ${JSON.stringify(parsed._version)})`);
  if (parsed.title !== undefined && typeof parsed.title !== 'string') errors.push('title must be a string');
  if (!Array.isArray(parsed.fields) || parsed.fields.length === 0) {
    errors.push('fields must be a non-empty array');
  } else {
    parsed.fields.forEach((field: unknown, index: number) => {
      if (!isPlainObject(field)) {
        errors.push(`fields[${index}] must be an object`);
        return;
      }
      if (typeof field.name !== 'string' || field.name.trim().length === 0) {
        errors.push(`fields[${index}].name must be a non-empty string`);
      }
      if (field.label !== undefined && typeof field.label !== 'string') {
        errors.push(`fields[${index}].label must be a string`);
      }
    });
  }
  if (errors.length > 0) return { ok: false, errors };
  return { ok: true, config: parsed as unknown as RecordSectionConfiguration };
}

// ─────────────────────────────────────────────────────────────────────────────
// Resolution
// ─────────────────────────────────────────────────────────────────────────────

/** One cell, fully resolved. */
export interface ResolvedSectionField {
  readonly name: string;
  readonly label: string;
  readonly renderer: RecordSectionRenderer;
  readonly span: 1 | 2 | 3;
  readonly timeline?: RecordSectionTimelineConfig;
}

export interface ResolvedSection {
  readonly title: string | undefined;
  readonly columns: 2 | 3;
  readonly fields: readonly ResolvedSectionField[];
  /** Tolerated layout problems, for one console.warn. Empty when clean. */
  readonly warnings: readonly string[];
}

/** The renderer an attribute type implies when the layout names none. */
export function rendererForAttribute(attribute: EntityAttributeMetadata | undefined): RecordSectionRenderer {
  switch (attribute?.attributeType) {
    case 'Money':
      return 'currency';
    case 'Integer':
    case 'BigInt':
    case 'Decimal':
    case 'Double':
      return 'number';
    case 'DateTime':
      return attribute.dateTimeBehavior === 'DateOnly' || attribute.format === 'DateOnly' ? 'date' : 'datetime';
    case 'Boolean':
      return 'boolean';
    case 'Picklist':
    case 'State':
    case 'Status':
      return 'optionset';
    case 'Lookup':
    case 'Customer':
    case 'Owner':
      return 'lookup';
    default:
      return 'text';
  }
}

function isRenderer(value: unknown): value is RecordSectionRenderer {
  return typeof value === 'string' && (RECORD_SECTION_RENDERERS as readonly string[]).indexOf(value) !== -1;
}

function nonBlank(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim().length > 0 ? value.trim() : undefined;
}

/**
 * The usable part of a `timeline` override (task 207). A `series` or
 * `fieldSeries` entry without non-blank string keys is dropped with a warning;
 * `fieldSeries` without `series` is dropped (there is no stack to add it to);
 * a non-string `emptyText` is ignored. The rest of the layout still applies.
 */
function sanitizeTimeline(
  fieldName: string,
  raw: Record<string, unknown>,
  warnings: string[]
): RecordSectionTimelineConfig {
  const out: {
    labelKey?: string;
    valueKey?: string;
    series?: RecordSectionTimelineSeries[];
    fieldSeries?: RecordSectionTimelineFieldSeries[];
    emptyText?: string;
  } = {};
  if (typeof raw.labelKey === 'string') out.labelKey = raw.labelKey;
  if (typeof raw.valueKey === 'string') out.valueKey = raw.valueKey;
  if (nonBlank(raw.emptyText)) out.emptyText = nonBlank(raw.emptyText);

  const listOf = (key: 'series' | 'fieldSeries', required: readonly string[]): Record<string, string>[] => {
    const value = raw[key];
    if (value === undefined) return [];
    if (!Array.isArray(value)) {
      warnings.push(`fields "${fieldName}": timeline.${key} is not an array; ignored`);
      return [];
    }
    const kept: Record<string, string>[] = [];
    value.forEach((entry: unknown, index: number) => {
      const ok =
        isPlainObject(entry) && required.every(name => nonBlank((entry as Record<string, unknown>)[name]) !== undefined);
      if (!ok) {
        warnings.push(`fields "${fieldName}": timeline.${key}[${index}] needs ${required.join(', ')}; ignored`);
        return;
      }
      const record: Record<string, string> = {};
      required.forEach(name => (record[name] = nonBlank((entry as Record<string, unknown>)[name]) as string));
      kept.push(record);
    });
    return kept;
  };

  const series = listOf('series', ['key', 'label']);
  const fieldSeries = listOf('fieldSeries', ['label', 'valueField', 'dateField']);
  if (series.length > 0) {
    out.series = series.map(s => ({ key: s.key, label: s.label }));
    if (fieldSeries.length > 0) {
      out.fieldSeries = fieldSeries.map(s => ({ label: s.label, valueField: s.valueField, dateField: s.dateField }));
    }
  } else if (fieldSeries.length > 0) {
    warnings.push(`fields "${fieldName}": timeline.fieldSeries needs timeline.series; ignored`);
  }
  return out;
}

/**
 * Resolve a valid configuration against entity metadata. `metadata` may be
 * `null` (metadata failed to load): labels then fall back to the logical name
 * and renderers to `text` unless the layout names one.
 */
export function resolveRecordSection(
  config: RecordSectionConfiguration,
  metadata: EntityMetadata | null
): ResolvedSection {
  const warnings: string[] = [];
  let columns: 2 | 3 = 3;
  if (config.columns === 2 || config.columns === 3) {
    columns = config.columns;
  } else if (config.columns !== undefined) {
    warnings.push(`columns ${JSON.stringify(config.columns)} is not 2 or 3; using 3`);
  }

  const fields = config.fields.map((field): ResolvedSectionField => {
    const attribute = metadata?.attributes?.[field.name];
    let renderer: RecordSectionRenderer;
    if (field.renderer === undefined) {
      renderer = rendererForAttribute(attribute);
    } else if (isRenderer(field.renderer)) {
      renderer = field.renderer;
    } else {
      renderer = rendererForAttribute(attribute);
      warnings.push(`fields "${field.name}": unknown renderer ${JSON.stringify(field.renderer)}; using "${renderer}"`);
    }

    let span: 1 | 2 | 3 = 1;
    if (field.span !== undefined) {
      if (typeof field.span === 'number' && Number.isFinite(field.span) && field.span >= 1) {
        span = Math.min(Math.floor(field.span), columns) as 1 | 2 | 3;
      } else {
        warnings.push(`fields "${field.name}": span ${JSON.stringify(field.span)} is not 1-3; using 1`);
      }
    }

    const timeline =
      renderer === 'timeline' && isPlainObject(field.timeline)
        ? sanitizeTimeline(field.name, field.timeline as Record<string, unknown>, warnings)
        : undefined;
    return {
      name: field.name,
      label: nonBlank(field.label) ?? nonBlank(attribute?.displayName) ?? field.name,
      renderer,
      span,
      ...(timeline ? { timeline } : {}),
    };
  });

  return { title: nonBlank(config.title), columns, fields, warnings };
}

/**
 * The `$select` list: a lookup is read through `_<name>_value` (the key
 * Dataverse returns), everything else by name; de-duplicated. `extra` (the
 * AI summary column) is appended only when the caller confirmed it exists —
 * a `$select` naming a missing column fails the whole read.
 */
export function buildSectionSelect(fields: readonly ResolvedSectionField[], extra?: string | null): string[] {
  const seen = new Set<string>();
  const out: string[] = [];
  const push = (key: string): void => {
    if (!seen.has(key)) {
      seen.add(key);
      out.push(key);
    }
  };
  fields.forEach(f => push(f.renderer === 'lookup' ? `_${f.name}_value` : f.name));
  // A timeline's record-based series (task 207) read their value and date columns too.
  fields.forEach(f =>
    f.timeline?.fieldSeries?.forEach(s => {
      push(s.valueField);
      push(s.dateField);
    })
  );
  if (extra) push(extra);
  return out;
}
