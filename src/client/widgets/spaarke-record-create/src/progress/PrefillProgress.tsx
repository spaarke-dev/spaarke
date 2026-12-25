/**
 * The pre-fill progress line above the wizard (spaarkeai-mcp-bff-api-r3 task 029, FR-04 a–c, NFR-09, ADR-021).
 *
 * Four steps, "Reading your file → Finding details → Filling the form → Done", the current one marked; announced to screen readers
 * through a polite live region. An outcome without values is ONE line and leaves the form as it is. Fluent v9 semantic tokens only.
 * Nothing here is interactive, so there is nothing to reach by keyboard; the wizard below stays usable throughout.
 */
import * as React from 'react';
import { MessageBar, MessageBarBody, Spinner, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { CheckmarkCircleFilled } from '@fluentui/react-icons';
import type { PrefillEnd, PrefillView } from './usePrefillProgress';

export const STEP_LABELS = ['Reading your file', 'Finding details', 'Filling the form', 'Done'] as const;

/** One line per outcome that did not fill the form (the form stays usable). */
export const END_MESSAGES: Readonly<Record<PrefillEnd, string>> = {
  nothing_found: 'No details were found in the files. Fill in the form yourself.',
  not_configured: 'Filling the form from files is not set up for your organization. Fill in the form yourself.',
  failed: 'The files could not be read, so the form was not filled in. Fill in the form yourself.',
  timed_out: 'Reading the files is taking too long, so the form was not filled in. Fill in the form yourself.',
};

const useStyles = makeStyles({
  steps: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    margin: 0,
    listStyleType: 'none',
  },
  step: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXS,
    color: tokens.colorNeutralForeground3,
  },
  current: {
    color: tokens.colorNeutralForeground1,
    fontWeight: tokens.fontWeightSemibold,
  },
  complete: {
    color: tokens.colorNeutralForeground2,
  },
  arrow: {
    color: tokens.colorNeutralForeground3,
  },
  doneIcon: {
    color: tokens.colorPaletteGreenForeground1,
  },
});

/** The index of the current step for a view that shows the steps; -1 when it shows none. */
export function currentStep(view: PrefillView): number {
  if (view.kind === 'running') return view.stage === 'extracting' ? 1 : 0;
  if (view.kind === 'done') return view.handed ? 3 : 2;
  return -1;
}

export function PrefillProgress({ view }: { view: PrefillView }): React.JSX.Element | null {
  const styles = useStyles();
  if (view.kind === 'none') return null;

  if (view.kind === 'ended') {
    return (
      <MessageBar intent={view.end === 'nothing_found' ? 'info' : 'warning'} aria-live="polite" role="status">
        <MessageBarBody>{END_MESSAGES[view.end]}</MessageBarBody>
      </MessageBar>
    );
  }

  const current = currentStep(view);
  return (
    <div role="status" aria-live="polite" aria-label="Filling the form from your files">
      <ol className={styles.steps}>
        {STEP_LABELS.map((label, i) => {
          const isCurrent = i === current;
          const isComplete = i < current || (i === 3 && isCurrent);
          return (
            <li
              key={label}
              className={mergeClasses(styles.step, isCurrent && styles.current, i < current && styles.complete)}
              aria-current={isCurrent ? 'step' : undefined}
            >
              {i > 0 && (
                <Text className={styles.arrow} aria-hidden="true">
                  →
                </Text>
              )}
              {isCurrent && !isComplete && <Spinner size="extra-tiny" aria-hidden="true" />}
              {isComplete && <CheckmarkCircleFilled className={styles.doneIcon} aria-hidden="true" />}
              <Text weight={isCurrent ? 'semibold' : 'regular'}>{label}</Text>
            </li>
          );
        })}
      </ol>
    </div>
  );
}
