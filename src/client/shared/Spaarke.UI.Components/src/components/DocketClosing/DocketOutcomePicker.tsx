/**
 * DocketOutcomePicker - the outcome Dropdown of the closing components (spaarke-rules-engine-r1 task 602, FR-19).
 *
 * It lists exactly the outcomes it is handed and nothing else: the list comes from the server for the Task's type (the release's catalog),
 * never from this file. When the host has none to give (`outcomes` empty or absent) it says so and offers nothing, rather than falling
 * back to a built-in list. Labels come from `outcomeLabel` ("Missed" is shown as "Date passed").
 *
 * Keyboard: Fluent's Dropdown is a combobox (Tab to focus; Enter, Space or Down opens; arrows move; Enter picks; Escape closes).
 * Fluent v9 tokens only (ADR-021). No React 18-only API (shared with React 16/17 hosts); not exported from the PCF-safe barrel.
 */

import * as React from 'react';
import { Dropdown, Option, makeStyles, mergeClasses } from '@fluentui/react-components';
import { outcomeLabel } from './docketClosingService';

const useStyles = makeStyles({
  root: {
    minWidth: '160px',
    // Never wider than the bar it sits in (1280 px floor; no horizontal scroll).
    maxWidth: '100%',
  },
});

export const NO_OUTCOMES_MESSAGE = "This Task's outcomes aren't available, so it can't be closed from here.";
export const OUTCOME_PLACEHOLDER = 'Choose an outcome';

export interface DocketOutcomePickerProps {
  /** The outcomes valid for the Task type, as the server named them. */
  outcomes: readonly string[];
  /** The chosen outcome (a member of `outcomes`), or null. */
  value: string | null;
  onChange: (outcome: string) => void;
  disabled?: boolean;
  /** Accessible name of the control. */
  'aria-label'?: string;
  className?: string;
}

export const DocketOutcomePicker: React.FC<DocketOutcomePickerProps> = ({
  outcomes,
  value,
  onChange,
  disabled,
  className,
  'aria-label': ariaLabel = 'Outcome',
}) => {
  const styles = useStyles();
  const chosen = value !== null && outcomes.indexOf(value) >= 0 ? value : null;
  return (
    <Dropdown
      className={mergeClasses(styles.root, className)}
      aria-label={ariaLabel}
      placeholder={OUTCOME_PLACEHOLDER}
      disabled={disabled || outcomes.length === 0}
      value={chosen === null ? '' : outcomeLabel(chosen)}
      selectedOptions={chosen === null ? [] : [chosen]}
      onOptionSelect={(_, data) => {
        if (data.optionValue !== undefined) onChange(data.optionValue);
      }}
    >
      {outcomes.map(outcome => (
        <Option key={outcome} value={outcome} text={outcomeLabel(outcome)}>
          {outcomeLabel(outcome)}
        </Option>
      ))}
    </Dropdown>
  );
};
