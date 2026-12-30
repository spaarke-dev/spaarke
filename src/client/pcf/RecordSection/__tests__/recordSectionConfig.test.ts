/**
 * RecordSectionConfiguration v1.0 — validator and resolver (ebilling-r1 task 200).
 */

import {
  SECTION_NOT_CONFIGURED_TEXT,
  buildSectionSelect,
  parseRecordSectionConfiguration,
  rendererForAttribute,
  resolveRecordSection,
} from '../control/recordSectionConfig';
import type { RecordSectionConfiguration } from '../control/recordSectionConfig';
import type { EntityMetadata } from '@spaarke/ui-components/dist/services/IDataverseClient';

const METADATA = {
  primaryIdAttribute: 'sprk_projectid',
  primaryNameAttribute: 'sprk_projectnumber',
  attributes: {
    sprk_projectnumber: { attributeType: 'String', displayName: 'Project Number' },
    sprk_budget: { attributeType: 'Money', displayName: 'Budget' },
    sprk_hours: { attributeType: 'Integer', displayName: 'Hours' },
    sprk_start: { attributeType: 'DateTime', displayName: 'Start', dateTimeBehavior: 'DateOnly' },
    sprk_closed: { attributeType: 'DateTime', displayName: 'Closed', dateTimeBehavior: 'UserLocal' },
    sprk_active: { attributeType: 'Boolean', displayName: 'Active' },
    sprk_stage: { attributeType: 'Picklist', displayName: 'Stage' },
    sprk_owner: { attributeType: 'Lookup', displayName: 'Lead', targets: ['contact'] },
  },
} as unknown as EntityMetadata;

function parse(value: unknown): ReturnType<typeof parseRecordSectionConfiguration> {
  return parseRecordSectionConfiguration(typeof value === 'string' ? value : JSON.stringify(value));
}

function valid(value: unknown): RecordSectionConfiguration {
  const result = parse(value);
  if (!result.ok) throw new Error(`expected valid: ${result.errors.join('; ')}`);
  return result.config;
}

describe('parseRecordSectionConfiguration', () => {
  it('accepts a valid layout', () => {
    const config = valid({
      _version: '1.0',
      title: 'Finance',
      columns: 2,
      fields: [{ name: 'sprk_budget', label: 'Budget', renderer: 'currency', span: 2 }],
    });
    expect(config.title).toBe('Finance');
    expect(config.fields).toHaveLength(1);
  });

  it.each([
    ['null', null],
    ['blank', '   '],
    ['not JSON', '{oops'],
    ['an array', '[]'],
    ['a wrong version', { _version: '2.0', fields: [{ name: 'a' }] }],
    ['no version', { fields: [{ name: 'a' }] }],
    ['no fields', { _version: '1.0' }],
    ['empty fields', { _version: '1.0', fields: [] }],
    ['a field that is not an object', { _version: '1.0', fields: ['a'] }],
    ['a field without a name', { _version: '1.0', fields: [{ label: 'x' }] }],
    ['a blank name', { _version: '1.0', fields: [{ name: '  ' }] }],
    ['a non-string label', { _version: '1.0', fields: [{ name: 'a', label: 3 }] }],
    ['a non-string title', { _version: '1.0', title: 7, fields: [{ name: 'a' }] }],
  ])('rejects %s with errors (never throws)', (_name, value) => {
    const result = value === null ? parseRecordSectionConfiguration(null) : parse(value);
    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.errors.length).toBeGreaterThan(0);
  });

  it('the not-configured text is plain, with no internal detail', () => {
    expect(SECTION_NOT_CONFIGURED_TEXT).toBe('This section is not configured correctly.');
  });
});

describe('rendererForAttribute', () => {
  it.each([
    ['sprk_projectnumber', 'text'],
    ['sprk_budget', 'currency'],
    ['sprk_hours', 'number'],
    ['sprk_start', 'date'],
    ['sprk_closed', 'datetime'],
    ['sprk_active', 'boolean'],
    ['sprk_stage', 'optionset'],
    ['sprk_owner', 'lookup'],
  ])('%s → %s', (name, renderer) => {
    expect(rendererForAttribute(METADATA.attributes[name])).toBe(renderer);
  });

  it('no metadata → text', () => {
    expect(rendererForAttribute(undefined)).toBe('text');
  });
});

describe('resolveRecordSection', () => {
  it('label: layout label, else metadata display name, else the logical name', () => {
    const resolved = resolveRecordSection(
      valid({
        _version: '1.0',
        fields: [{ name: 'sprk_budget', label: 'Approved budget' }, { name: 'sprk_hours' }, { name: 'sprk_unknown' }],
      }),
      METADATA
    );
    expect(resolved.fields.map(f => f.label)).toEqual(['Approved budget', 'Hours', 'sprk_unknown']);
  });

  it('labels fall back to the logical name when metadata failed to load', () => {
    const resolved = resolveRecordSection(valid({ _version: '1.0', fields: [{ name: 'sprk_budget' }] }), null);
    expect(resolved.fields[0]).toMatchObject({ label: 'sprk_budget', renderer: 'text' });
  });

  it('renderer: the layout one when known, else derived from the attribute type', () => {
    const resolved = resolveRecordSection(
      valid({
        _version: '1.0',
        fields: [{ name: 'sprk_hours', renderer: 'percent' }, { name: 'sprk_budget' }],
      }),
      METADATA
    );
    expect(resolved.fields.map(f => f.renderer)).toEqual(['percent', 'currency']);
    expect(resolved.warnings).toEqual([]);
  });

  it('an unknown renderer falls back to the attribute type with a warning, the rest still applies', () => {
    const resolved = resolveRecordSection(
      valid({
        _version: '1.0',
        title: 'T',
        fields: [{ name: 'sprk_budget', renderer: 'sparkline' }, { name: 'sprk_hours' }],
      }),
      METADATA
    );
    expect(resolved.fields.map(f => f.renderer)).toEqual(['currency', 'number']);
    expect(resolved.title).toBe('T');
    expect(resolved.warnings).toHaveLength(1);
    expect(resolved.warnings[0]).toMatch(/sparkline/);
  });

  it('columns default to 3; a bad value becomes 3 with a warning; span clamps to columns', () => {
    expect(resolveRecordSection(valid({ _version: '1.0', fields: [{ name: 'a' }] }), METADATA).columns).toBe(3);

    const bad = resolveRecordSection(valid({ _version: '1.0', columns: 5, fields: [{ name: 'a' }] }), METADATA);
    expect(bad.columns).toBe(3);
    expect(bad.warnings).toHaveLength(1);

    const two = resolveRecordSection(
      valid({
        _version: '1.0',
        columns: 2,
        fields: [
          { name: 'a', span: 3 },
          { name: 'b', span: 0 },
        ],
      }),
      METADATA
    );
    expect(two.fields.map(f => f.span)).toEqual([2, 1]);
    expect(two.warnings).toHaveLength(1);
  });

  it('keeps the timeline row shape only on a timeline cell', () => {
    const timeline = { labelKey: 'week', valueKey: 'hours' };
    const resolved = resolveRecordSection(
      valid({
        _version: '1.0',
        fields: [
          { name: 'a', renderer: 'timeline', timeline },
          { name: 'b', renderer: 'text', timeline },
        ],
      }),
      METADATA
    );
    expect(resolved.fields[0].timeline).toEqual(timeline);
    expect(resolved.fields[1].timeline).toBeUndefined();
  });
});

describe('buildSectionSelect', () => {
  it('reads a lookup through _name_value, de-duplicates, appends the extra column', () => {
    const resolved = resolveRecordSection(
      valid({ _version: '1.0', fields: [{ name: 'sprk_owner' }, { name: 'sprk_hours' }, { name: 'sprk_hours' }] }),
      METADATA
    );
    expect(buildSectionSelect(resolved.fields, 'sprk_recordsummary')).toEqual([
      '_sprk_owner_value',
      'sprk_hours',
      'sprk_recordsummary',
    ]);
    expect(buildSectionSelect(resolved.fields, null)).toEqual(['_sprk_owner_value', 'sprk_hours']);
  });
});

describe('timeline series (task 207)', () => {
  const resolveTimeline = (timeline: unknown) =>
    resolveRecordSection(
      valid({ _version: '1.0', fields: [{ name: 'sprk_history', renderer: 'timeline', timeline } as never] }),
      METADATA
    );

  it('keeps well-formed series, record-based series and the empty text', () => {
    const timeline = {
      series: [
        { key: 'spend', label: 'Approved' },
        { key: 'pending', label: 'Pending' },
      ],
      fieldSeries: [{ label: 'Accrued', valueField: 'sprk_accruedspend', dateField: 'sprk_accruedreportingdate' }],
      emptyText: 'No spend in the last 12 months',
    };
    const resolved = resolveTimeline(timeline);
    expect(resolved.fields[0].timeline).toEqual(timeline);
    expect(resolved.warnings).toEqual([]);
    expect(buildSectionSelect(resolved.fields, null)).toEqual([
      'sprk_history',
      'sprk_accruedspend',
      'sprk_accruedreportingdate',
    ]);
  });

  it('drops a series entry without a key or label, with a warning, and keeps the rest', () => {
    const resolved = resolveTimeline({
      series: [{ key: 'spend', label: 'Approved' }, { key: 'pending' }, 'x'],
    });
    expect(resolved.fields[0].timeline).toEqual({ series: [{ key: 'spend', label: 'Approved' }] });
    expect(resolved.warnings).toHaveLength(2);
  });

  it('drops record-based series when there are no stored series, so no column is read for them', () => {
    const resolved = resolveTimeline({
      fieldSeries: [{ label: 'Accrued', valueField: 'sprk_accruedspend', dateField: 'sprk_accruedreportingdate' }],
    });
    expect(resolved.fields[0].timeline).toEqual({});
    expect(resolved.warnings).toEqual([expect.stringMatching(/fieldSeries needs timeline\.series/)]);
    expect(buildSectionSelect(resolved.fields, null)).toEqual(['sprk_history']);
  });

  it('ignores a series value that is not an array and a blank empty text', () => {
    const resolved = resolveTimeline({ series: 'spend', emptyText: '  ' });
    expect(resolved.fields[0].timeline).toEqual({});
    expect(resolved.warnings).toEqual([expect.stringMatching(/timeline\.series is not an array/)]);
  });
});
