/**
 * ReinstateSection.tsx - what the "Right actions" dialog shows for a right that is closed as lapsed (task 064 slice R2): the choice
 * between reinstating it and correcting its closed reason, the reinstatement form, and the server's answer to it.
 *
 * Presentational only: the state is `useIpReinstatement.ts`, the rules and calls are `ipReinstatementService.ts`.
 *
 * Fluent v9 semantic tokens only (ADR-021); native `Select` and `Input type="date"`, as the other sections.
 */
import * as React from 'react';
import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Radio,
  RadioGroup,
  Select,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';

import { EARLIEST_DATAVERSE_DATE } from '../CreateIpRightWizard/ipRightService';
import {
  IP_REINSTATEMENT_CODES,
  describePreview,
  type IIpReinstateForm,
  type IpFeeDateKind,
  type IpLapsedFee,
} from './ipReinstatementService';
import type { IIpReinstatement, IpPreviewState } from './useIpReinstatement';

const useStyles = makeStyles({
  // The body is a scrolling flex column: without this a message bar is pressed together and the form covers its buttons.
  messageBar: { flexShrink: 0 },
  section: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  preview: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXS },
  hint: { color: tokens.colorNeutralForeground3 },
  loading: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
  },
});

// ---------------------------------------------------------------------------
// Reinstate, or correct the closed reason
// ---------------------------------------------------------------------------

export type IpLapsedChoice = 'reinstate' | 'correct';

export const LapsedChoice: React.FC<{
  value: IpLapsedChoice;
  onChange: (value: IpLapsedChoice) => void;
  disabled: boolean;
}> = ({ value, onChange, disabled }) => (
  <Field label="What do you want to do?">
    <RadioGroup value={value} disabled={disabled} onChange={(_, data) => onChange(data.value as IpLapsedChoice)}>
      <Radio value="reinstate" label="Reinstate this right" />
      <Radio value="correct" label="Correct the closed reason" />
    </RadioGroup>
  </Field>
);

// ---------------------------------------------------------------------------
// The server's answer to the last request
// ---------------------------------------------------------------------------

/** What the dialog shows is old: the right is not closed as lapsed any more, or it cannot be reinstated here now. */
function needsReload(code: string | undefined): boolean {
  return (
    code === IP_REINSTATEMENT_CODES.alreadyReinstated ||
    code === IP_REINSTATEMENT_CODES.notLapsed ||
    code === IP_REINSTATEMENT_CODES.notAvailable
  );
}

export interface IReinstatementProblemProps {
  reinstatement: IIpReinstatement;
  busy: boolean;
  onRetry: () => void;
  /** Reads the right again. */
  onReload: () => void;
  onSetDates: () => void;
}

export const ReinstatementProblem: React.FC<IReinstatementProblemProps> = ({
  reinstatement: { problem, lost },
  busy,
  onRetry,
  onReload,
  onSetDates,
}) => {
  const styles = useStyles();
  // The form is longer than a small window, and the person pressed a button at its foot: bring the message to them.
  const bar = React.useRef<HTMLDivElement>(null);
  React.useEffect(() => {
    if (lost ?? problem) bar.current?.scrollIntoView({ block: 'nearest' });
  }, [lost, problem]);

  if (lost) {
    return (
      <MessageBar ref={bar} intent="warning" className={styles.messageBar} role="alert">
        <MessageBarBody>
          <MessageBarTitle>It is not known whether the right was reinstated</MessageBarTitle>
          The server gave no clear answer. Try again to find out: it sends the same request, and a right that is already
          reinstated is not reinstated twice.
          {/* Any other answer may say that nothing was changed, and that is about the repeat only: the first request may have landed. */}
          {lost.code === IP_REINSTATEMENT_CODES.notConfirmed && lost.detail && <div>{lost.detail}</div>}
        </MessageBarBody>
        <MessageBarActions>
          <Button onClick={onRetry} disabled={busy}>
            Try again
          </Button>
        </MessageBarActions>
      </MessageBar>
    );
  }
  if (!problem) return null;

  const { code } = problem;
  const askedAgain = code === IP_REINSTATEMENT_CODES.periodChanged || code === IP_REINSTATEMENT_CODES.changeConflict;
  const reload = needsReload(code);
  const setDates = code === 'ip_base_date_required';
  return (
    <MessageBar ref={bar} intent="error" className={styles.messageBar} role="alert">
      <MessageBarBody>
        <MessageBarTitle>{problem.title}</MessageBarTitle>
        {problem.detail}
        {askedAgain && <div>The lapsed period is checked again below. Look at it, then press Reinstate again.</div>}
      </MessageBarBody>
      {(reload || setDates) && (
        <MessageBarActions>
          {reload && <Button onClick={onReload}>Reload</Button>}
          {setDates && <Button onClick={onSetDates}>Set dates</Button>}
        </MessageBarActions>
      )}
    </MessageBar>
  );
};

// ---------------------------------------------------------------------------
// The form
// ---------------------------------------------------------------------------

/** Asking again can help when no answer came, or the server could not tell just now. */
function canAskAgain(status: number): boolean {
  return status === 0 || status === 408 || status === 429 || status >= 500;
}

const PreviewArea: React.FC<{
  state: IpPreviewState;
  onAskAgain: () => void;
  onReload: () => void;
  disabled: boolean;
}> = ({ state, onAskAgain, onReload, disabled }) => {
  const styles = useStyles();
  // The live region is always there, so that a screen reader hears each change of its content.
  return (
    <div className={styles.preview} role="status" aria-live="polite" aria-label="Lapsed renewal period">
      {state.kind === 'asking' && (
        <div className={styles.loading}>
          <Spinner size="tiny" />
          <span>Checking the lapsed period…</span>
        </div>
      )}
      {state.kind === 'shown' && describePreview(state.preview).map(line => <Text key={line}>{line}</Text>)}
      {state.kind === 'failed' && (
        <MessageBar intent="error" className={styles.messageBar}>
          <MessageBarBody>
            <MessageBarTitle>{state.problem.title}</MessageBarTitle>
            {state.problem.detail}
          </MessageBarBody>
          {(canAskAgain(state.problem.status) || needsReload(state.problem.code)) && (
            <MessageBarActions>
              {needsReload(state.problem.code) ? (
                <Button onClick={onReload} disabled={disabled}>
                  Reload
                </Button>
              ) : (
                <Button onClick={onAskAgain} disabled={disabled}>
                  Check again
                </Button>
              )}
            </MessageBarActions>
          )}
        </MessageBar>
      )}
    </div>
  );
};

export interface IReinstateSectionProps {
  reinstatement: IIpReinstatement;
  /** Reads the right again. */
  onReload: () => void;
  /** Why the stages could not be loaded. */
  stagesError: string | null;
  disabled: boolean;
}

export const ReinstateSection: React.FC<IReinstateSectionProps> = ({
  reinstatement,
  onReload,
  stagesError,
  disabled,
}) => {
  const styles = useStyles();
  const { form, setForm, stages, today } = reinstatement;
  const set = (change: Partial<IIpReinstateForm>) => setForm({ ...form, ...change });

  return (
    <div className={styles.section}>
      <Field
        label="Date of the office's decision"
        required
        validationMessage={reinstatement.reinstatedOnProblem ?? undefined}
      >
        <Input
          type="date"
          min={EARLIEST_DATAVERSE_DATE}
          max={today}
          value={form.reinstatedOn}
          disabled={disabled}
          onChange={(_, data) => set({ reinstatedOn: data.value })}
        />
      </Field>
      <PreviewArea
        state={reinstatement.preview}
        onAskAgain={reinstatement.askAgain}
        onReload={onReload}
        disabled={disabled}
      />
      {stagesError && (
        <MessageBar intent="error" className={styles.messageBar}>
          <MessageBarBody>{stagesError}</MessageBarBody>
        </MessageBar>
      )}
      <Field label="New stage" required>
        <Select value={form.stageId} disabled={disabled} onChange={(_, data) => set({ stageId: data.value })}>
          <option value="">Choose a stage</option>
          {stages.map(s => (
            <option key={s.id} value={s.id}>
              {s.name}
            </option>
          ))}
        </Select>
      </Field>
      <Field
        label="Lapsed fee"
        required
        hint="This answer can't be changed afterwards. If it turns out to be wrong, add a task."
      >
        <RadioGroup
          value={form.fee}
          disabled={disabled}
          // A date belongs to the answer it was given for.
          onChange={(_, data) => set({ fee: data.value as IpLapsedFee, feeDate: '', feeDateKind: '' })}
        >
          <Radio value="PAID" label="Paid" />
          <Radio value="NOT_PAID" label="Not paid yet" />
          <Radio value="NOT_APPLICABLE" label="Not applicable" />
        </RadioGroup>
      </Field>
      {form.fee === 'NOT_PAID' && (
        <>
          <Text className={styles.hint}>A task to pay the fee will be created.</Text>
          <Field label="What the date is" required>
            <RadioGroup
              layout="horizontal"
              value={form.feeDateKind}
              disabled={disabled}
              onChange={(_, data) => set({ feeDateKind: data.value as IpFeeDateKind })}
            >
              <Radio value="PAY_BY" label="Pay by" />
              <Radio value="FOLLOW_UP" label="Follow up on" />
            </RadioGroup>
          </Field>
        </>
      )}
      {(form.fee === 'PAID' || form.fee === 'NOT_PAID') && (
        <Field
          label={form.fee === 'PAID' ? 'Paid on' : 'Date'}
          required
          validationMessage={reinstatement.feeDateProblem ?? undefined}
        >
          <Input
            type="date"
            min={EARLIEST_DATAVERSE_DATE}
            max={form.fee === 'PAID' ? today : undefined}
            value={form.feeDate}
            disabled={disabled}
            onChange={(_, data) => set({ feeDate: data.value })}
          />
        </Field>
      )}
    </div>
  );
};
