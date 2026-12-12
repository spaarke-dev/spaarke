/**
 * RecordFormHeader — the model-driven form header look: the record title on
 * the left, value-over-label fields on the right.
 *
 * ebilling-r1 DEF-074 (#3367). `RecordHeaderShell` is a form-section card (a
 * toolbar over a `FieldGrid` of label-above-value fields); this is the page-top
 * header of a record page. They are different layouts, so this is a separate
 * component in the same folder rather than a second mode inside the shell.
 *
 * Layout:
 *   [ title  (status badge)                ]  value | value | value
 *   [ subtitle                             ]  label   label   label
 *   [ children (rows under the title)      ]
 *
 * When the host is narrow the right-hand fields wrap under the title block
 * (flex-wrap); nothing is clipped.
 *
 * Standards:
 *  - ADR-012  Props only. The host passes in-memory values; no data fetching.
 *  - ADR-021  Fluent v9 semantic tokens only; no hex/rgb literals, so light,
 *             dark and high contrast follow the host `FluentProvider`.
 *  - ADR-022  React 16/17 safe: a plain `React.FC`, no `useId`, no
 *             `useSyncExternalStore`, no `createRoot`. Not exported from
 *             `pcf-safe.ts` (not verified for the PCF bundle).
 */

import * as React from 'react';
import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components';

import { StatusBadge } from '../StatusBadge';
import type { StatusBadgeTone } from '../StatusBadge';

// ---------------------------------------------------------------------------
// Public types
// ---------------------------------------------------------------------------

/** One value-over-label field on the right of the header. */
export interface IRecordFormHeaderField {
  /** Stable identifier, unique within the header. Used as the React key. */
  id: string;
  /** Small neutral text shown BELOW the value. */
  label: string;
  /** The value, shown ABOVE the label. Any node (text, a link, a badge). */
  value: React.ReactNode;
  /** Optional `data-testid`, placed on the value element. */
  testId?: string;
}

export interface IRecordFormHeaderProps {
  /** Record title, rendered as the page's `h1`. */
  title: string;
  /** Optional `data-testid` on the title element. */
  titleTestId?: string;
  /** Optional status badge shown next to the title (via `StatusBadge`). */
  status?: { label: string; tone: StatusBadgeTone };
  /** Optional line under the title, for example a tracking number. */
  subtitle?: string;
  /**
   * Value-over-label fields drawn on the right, separated by vertical
   * dividers. Pass an empty array for none.
   */
  fields: IRecordFormHeaderField[];
  /** Rows drawn under the title block (for example a firm picker). */
  children?: React.ReactNode;
  /** Optional class name merged LAST onto the root. */
  className?: string;
}

// ---------------------------------------------------------------------------
// Styles — module scope per fluent-v9-component-authoring.md
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'flex-start',
    justifyContent: 'space-between',
    boxSizing: 'border-box',
    width: '100%',
    minWidth: 0,
    columnGap: tokens.spacingHorizontalXXL,
    rowGap: tokens.spacingVerticalS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  titleBlock: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    // Grows to fill the row; the 280px basis is what makes the fields drop
    // under the title instead of squeezing it.
    flexGrow: 1,
    flexShrink: 1,
    flexBasis: '280px',
    minWidth: 0,
  },
  titleRow: {
    display: 'flex',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    minWidth: 0,
  },
  title: {
    margin: 0,
    minWidth: 0,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    fontFamily: tokens.fontFamilyBase,
    fontSize: tokens.fontSizeBase500,
    lineHeight: tokens.lineHeightBase500,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  subtitle: {
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    color: tokens.colorNeutralForeground3,
  },
  body: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    minWidth: 0,
  },
  fields: {
    display: 'flex',
    flexWrap: 'wrap',
    flexGrow: 0,
    flexShrink: 1,
    margin: 0,
    padding: 0,
    minWidth: 0,
    rowGap: tokens.spacingVerticalS,
  },
  field: {
    // Each field is a dt (label) + dd (value); column-reverse draws the value on top.
    display: 'flex',
    flexDirection: 'column-reverse',
    justifyContent: 'flex-end',
    minWidth: 0,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
  },
  fieldDivided: {
    borderLeft: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  fieldValue: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    overflowWrap: 'anywhere',
  },
  fieldLabel: {
    margin: 0,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    color: tokens.colorNeutralForeground3,
  },
});

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const RecordFormHeader: React.FC<IRecordFormHeaderProps> = ({
  title,
  titleTestId,
  status,
  subtitle,
  fields,
  children,
  className,
}) => {
  const styles = useStyles();
  const hasBody = children !== undefined && children !== null && children !== false;

  return (
    <header className={mergeClasses(styles.root, className)} data-testid="record-form-header">
      <div className={styles.titleBlock}>
        <div className={styles.titleRow}>
          <h1 className={styles.title} title={title} data-testid={titleTestId}>
            {title}
          </h1>
          {status ? <StatusBadge label={status.label} tone={status.tone} /> : null}
        </div>
        {subtitle ? (
          <span className={styles.subtitle} data-testid="record-form-header-subtitle">
            {subtitle}
          </span>
        ) : null}
        {hasBody ? <div className={styles.body}>{children}</div> : null}
      </div>

      {fields.length > 0 ? (
        <dl className={styles.fields} data-testid="record-form-header-fields">
          {fields.map((field, index) => (
            <div
              key={field.id}
              className={mergeClasses(styles.field, index > 0 && styles.fieldDivided)}
              data-testid={`record-form-header-field-${field.id}`}
            >
              <dt className={styles.fieldLabel}>{field.label}</dt>
              <dd className={styles.fieldValue} data-testid={field.testId}>
                {field.value}
              </dd>
            </div>
          ))}
        </dl>
      ) : null}
    </header>
  );
};

RecordFormHeader.displayName = 'RecordFormHeader';
