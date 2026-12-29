/**
 * IpPctFilingDate.tsx — the filing date a right takes from its parent, as recorded on its PCT application or European patent: text,
 * not a field (spaarke-ip-module-r1). The create wizard and the "Right actions" dialog show it where they would otherwise ask for the
 * date.
 */
import * as React from 'react';
import { Field, Text, useId } from '@fluentui/react-components';

import { parseDueDate } from '../../utils/dateLocal';
import { IP_DATE_SOURCE_NAMES, type IpFilingDateSource } from './ipRightService';

export interface IIpPctFilingDateProps {
  label: string;
  /** What the date comes from. */
  source: IpFilingDateSource;
  /** `yyyy-MM-dd`. */
  date: string;
  /** What the right holds now, when that is another date. */
  currently?: string;
}

export const IpPctFilingDate: React.FC<IIpPctFilingDateProps> = ({ label, source, date, currently }) => {
  // The Field names an input by its label; text needs the reference itself.
  const labelId = useId('pct-filing-date-label');
  const from = `From ${IP_DATE_SOURCE_NAMES[source]}`;
  return (
    <Field
      label={{ children: label, id: labelId }}
      hint={currently === undefined ? from : `${from}. Currently: ${currently}`}
    >
      <Text role="group" aria-labelledby={labelId}>
        {parseDueDate(date)?.toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' }) ?? date}
      </Text>
    </Field>
  );
};
