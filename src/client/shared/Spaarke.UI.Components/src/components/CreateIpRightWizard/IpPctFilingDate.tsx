/**
 * IpPctFilingDate.tsx — the filing date of a right on a PCT phase route, as recorded on its PCT application: text, not a field
 * (spaarke-ip-module-r1). The create wizard and the "Right actions" dialog show it where they would otherwise ask for the date.
 */
import * as React from 'react';
import { Field, Text, useId } from '@fluentui/react-components';

import { parseDueDate } from '../../utils/dateLocal';

export interface IIpPctFilingDateProps {
  label: string;
  /** `yyyy-MM-dd`. */
  date: string;
  /** What the right holds now, when that is another date. */
  currently?: string;
}

export const IpPctFilingDate: React.FC<IIpPctFilingDateProps> = ({ label, date, currently }) => {
  // The Field names an input by its label; text needs the reference itself.
  const labelId = useId('pct-filing-date-label');
  return (
    <Field
      label={{ children: label, id: labelId }}
      hint={currently === undefined ? 'From the PCT application' : `From the PCT application. Currently: ${currently}`}
    >
      <Text role="group" aria-labelledby={labelId}>
        {parseDueDate(date)?.toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' }) ?? date}
      </Text>
    </Field>
  );
};
