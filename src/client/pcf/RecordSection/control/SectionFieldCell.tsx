/**
 * SectionFieldCell — the READ-ONLY display switch of the RecordSection control
 * (ebilling-r1 task 200).
 *
 * Every cell is a shared `@spaarke/ui-components` renderer used in its
 * read-only mode (no `onSave`), plus the two section cells: `percent`
 * (`NumberField` with a `%` suffix) and `timeline` (`TimelineFieldCell`).
 * Nothing is staged or written: a section shows stored values only.
 *
 * Values come straight from the `useRecordFieldValues` payload; the OData
 * formatted-value annotation supplies option labels, lookup names and the
 * per-record currency symbol.
 */

import * as React from 'react';
import {
  BooleanField,
  DateField,
  NumberField,
  OptionSetField,
  RecordHeaderLookupField,
  TextField,
} from '@spaarke/ui-components/dist/components/RecordHeader';
import type { NumberFieldKind } from '@spaarke/ui-components/dist/components/RecordHeader';
import type { EntityAttributeMetadata } from '@spaarke/ui-components/dist/services/IDataverseClient';
import { TimelineFieldCell } from './TimelineFieldCell';
import type { ResolvedSectionField } from './recordSectionConfig';

const FORMATTED = '@OData.Community.Display.V1.FormattedValue';

/** NumberField kind from the renderer and attribute type. */
export function sectionNumberKind(renderer: string, attributeType: string | undefined): NumberFieldKind {
  if (renderer === 'currency') return 'money';
  switch (attributeType) {
    case 'Money':
      return renderer === 'percent' ? 'decimal' : 'money';
    case 'Integer':
    case 'BigInt':
      return 'integer';
    case 'Double':
      return 'double';
    default:
      return 'decimal';
  }
}

/**
 * Currency SYMBOL text from a record formatted money value, whichever side the
 * symbol is on: `"$12,500.00"` → `"$"`, `"12.500,00 €"` → `"€"`,
 * `"-$5.00"` / `"($5.00)"` → `"$"`. Digits, separators, spaces, signs and
 * parentheses are dropped; what is left is the symbol. (The read does not
 * include the transaction currency, and its formatted value is the currency
 * NAME, not the symbol.)
 */
export function currencySymbolFrom(formatted: unknown): string | undefined {
  if (typeof formatted !== 'string') return undefined;
  const symbol = formatted.replace(/[\d\s\u00a0\u202f.,'\u2019+\-\u2212()]/g, '');
  return symbol.length > 0 ? symbol : undefined;
}

export interface ISectionFieldCellProps {
  field: ResolvedSectionField;
  values: Record<string, unknown> | null;
  attribute: EntityAttributeMetadata | undefined;
}

export const SectionFieldCell: React.FC<ISectionFieldCellProps> = ({ field, values, attribute }) => {
  const { name, label, renderer, span } = field;
  const raw = values?.[name];
  const formatted = values?.[`${name}${FORMATTED}`];

  switch (renderer) {
    case 'number':
    case 'currency':
    case 'percent':
      return (
        <NumberField
          label={label}
          span={span}
          kind={sectionNumberKind(renderer, attribute?.attributeType)}
          currencySymbol={renderer === 'percent' ? undefined : currencySymbolFrom(formatted)}
          suffix={renderer === 'percent' ? '%' : undefined}
          value={raw as number | string | null | undefined}
        />
      );

    case 'timeline':
      return <TimelineFieldCell label={label} span={span} value={raw} timeline={field.timeline} values={values} />;

    case 'date':
    case 'datetime':
      return <DateField label={label} span={span} format={renderer} value={raw as string | Date | null | undefined} />;

    case 'boolean':
      return (
        <BooleanField
          label={label}
          span={span}
          trueLabel={attribute?.optionSet?.find(o => o.value === 1)?.label}
          falseLabel={attribute?.optionSet?.find(o => o.value === 0)?.label}
          value={raw as boolean | null | undefined}
        />
      );

    case 'optionset': {
      const fromMetadata =
        typeof raw === 'number' ? attribute?.optionSet?.find(o => o.value === raw)?.label : undefined;
      const text = typeof formatted === 'string' ? formatted : fromMetadata;
      return <OptionSetField label={label} span={span} value={text ?? null} />;
    }

    case 'lookup': {
      const key = `_${name}_value`;
      const id = values?.[key];
      const lookupName = values?.[`${key}${FORMATTED}`];
      const value =
        typeof id === 'string' && id.length > 0
          ? { id, name: typeof lookupName === 'string' ? lookupName : '', entityType: attribute?.targets?.[0] ?? '' }
          : null;
      return <RecordHeaderLookupField label={label} span={span} value={value} targets={attribute?.targets} />;
    }

    case 'text':
    default: {
      const text = typeof formatted === 'string' ? formatted : (raw as string | number | null | undefined);
      return <TextField label={label} span={span} value={text} />;
    }
  }
};
