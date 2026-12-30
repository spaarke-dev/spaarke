/**
 * The per-field (per-rule) errors of a failed call (a 400's `errors`), as the Rule Review and Procedures notice banners list them (#2866):
 * the rule in bold, the field, the message and the stable reason code. Fluent v9 semantic tokens only (ADR-021): nothing here names a
 * colour, so light, dark and high-contrast follow the host theme.
 */

import * as React from 'react';
import { makeStyles, tokens } from '@fluentui/react-components';
import type { FieldError } from './problemFailure';

const useStyles = makeStyles({
  list: { margin: 0, marginTop: tokens.spacingVerticalXS, paddingLeft: tokens.spacingHorizontalL },
  code: { color: tokens.colorNeutralForeground3, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
});

/** The list of `errors`; nothing when there are none. */
export const FieldErrorList: React.FC<{ errors: readonly FieldError[] }> = ({ errors }) => {
  const s = useStyles();
  if (errors.length === 0) return null;
  return (
    <ul className={s.list} data-testid="notice-errors">
      {errors.map((e, i) => (
        <li key={`${e.policyId ?? 'x'}-${e.field}-${i}`}>
          {e.rule ? <strong>{e.rule}</strong> : null}
          {e.rule ? ' - ' : ''}
          {e.field ? `${e.field}: ` : ''}
          {e.message}
          {e.reason ? <span className={s.code}> ({e.reason})</span> : null}
        </li>
      ))}
    </ul>
  );
};
