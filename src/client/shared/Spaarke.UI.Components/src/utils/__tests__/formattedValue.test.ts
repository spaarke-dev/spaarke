/**
 * formattedValue.test - the OData display-label reader shared by the DataGrid and ColumnRendererService (D-36, #3050).
 */
import { ODATA_FORMATTED_VALUE_SUFFIX, odataFormattedValueOf } from '../formattedValue';

const S = ODATA_FORMATTED_VALUE_SUFFIX;

describe('odataFormattedValueOf', () => {
  it('reads {column}@...FormattedValue (option set, money, two options)', () => {
    expect(odataFormattedValueOf({ statuscode: 1, [`statuscode${S}`]: 'Draft' }, 'statuscode')).toBe('Draft');
  });

  it('reads _{column}_value@...FormattedValue (lookup)', () => {
    const row = { _sprk_owner_value: 'g-1', [`_sprk_owner_value${S}`]: 'Jo Smith' };
    expect(odataFormattedValueOf(row, 'sprk_owner')).toBe('Jo Smith');
  });

  it('prefers the plain-column annotation when both are present', () => {
    expect(odataFormattedValueOf({ [`x${S}`]: 'plain', [`_x_value${S}`]: 'lookup' }, 'x')).toBe('plain');
  });

  it.each([
    ['no annotation', {}],
    ["another column's annotation", { [`y${S}`]: 'Other' }],
    ['a blank annotation', { [`x${S}`]: '   ' }],
    ['a non-string annotation', { [`x${S}`]: 7 }],
    ['a null annotation', { [`x${S}`]: null }],
    ['a blank plain annotation and a blank lookup one', { [`x${S}`]: '', [`_x_value${S}`]: ' ' }],
  ])('is undefined for %s', (_name, row) => {
    expect(odataFormattedValueOf(row as Record<string, unknown>, 'x')).toBeUndefined();
  });
});
