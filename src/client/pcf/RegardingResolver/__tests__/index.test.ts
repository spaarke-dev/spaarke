/**
 * The control class: what it reports back to the form (v1.6.17, #5200).
 *
 * The fake form does what Dataverse does with `getOutputs()`: every key that is present replaces the bound column, also
 * with `undefined`; an absent key leaves it alone. `updateView` reaches the control later than a `setValue` on the form.
 */

/* eslint-disable @typescript-eslint/no-explicit-any */

import * as React from 'react';
import { RegardingResolver } from '../RegardingResolver/index';

jest.mock('../RegardingResolver/RegardingResolverHost', () => ({ RegardingResolverHost: () => null }));

const MATTER_TYPE = { id: 'e8547bb4-0000-0000-0000-000000000001', name: 'Matter', entityType: 'sprk_recordtype_ref' };

function openForm(columns: Record<string, unknown>) {
  const form: Record<string, unknown> = { ...columns };
  const control = new RegardingResolver();
  control.init(
    {} as any,
    () => {
      Object.assign(form, control.getOutputs());
    },
    {} as any
  );
  const render = () =>
    control.updateView({
      parameters: {
        regardingRecordNumberField: { raw: form.regardingRecordNumberField ?? null },
        regardingRecordNameField: { raw: form.regardingRecordNameField ?? null },
      },
    } as any) as React.ReactElement<{ onRecordTypeChanged: (v: ComponentFramework.LookupValue | null) => void }>;
  return { form, pickType: render().props.onRecordTypeChanged };
}

describe('RegardingResolver — reporting the record type leaves name and number as the control put them (#5200)', () => {
  test.each([
    ['a blank new form', {}],
    ['a form with an earlier pick', { regardingRecordNameField: 'Old matter', regardingRecordNumberField: 'MAT-1' }],
  ])('on %s', (_what, before) => {
    const { form, pickType } = openForm(before);
    form.regardingRecordNameField = 'Smith v. Jones';
    form.regardingRecordNumberField = 'MAT-2';

    pickType(MATTER_TYPE);

    expect(form).toEqual({
      regardingRecordType: [MATTER_TYPE],
      regardingRecordNameField: 'Smith v. Jones',
      regardingRecordNumberField: 'MAT-2',
    });
  });

  test('a number the new record does not have stays empty', () => {
    const { form, pickType } = openForm({ regardingRecordNumberField: 'MAT-1' });
    form.regardingRecordNumberField = null;

    pickType(MATTER_TYPE);

    expect(form.regardingRecordNumberField).toBeNull();
  });

  test('clearing the choice clears the record type', () => {
    const { form, pickType } = openForm({});
    pickType(MATTER_TYPE);
    pickType(null);
    expect(form.regardingRecordType).toBeUndefined();
  });
});
