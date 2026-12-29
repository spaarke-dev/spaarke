/**
 * DocketReviewCardCorrection - the correction form of a review card (spaarke-rules-engine-r1 task 600, FR-36).
 *
 * The person changes the event type code, the office date or a fact's value, and the corrected suggestion is recorded. Every field needs
 * a value, and a field that cannot be saved says why. What was typed stays on screen until the person closes the form, also when it was
 * not saved: it then reads only, when the card no longer shows what the person started from or can no longer be decided. While a decision
 * is being saved the fields take no changes, because the answer may close the form.
 *
 * A correction that can no longer be edited shows only what the person changed.
 *
 * ADR-021: Fluent v9 and tokens only.
 */
import * as React from 'react';
import { Button, Field, Input, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  correctionOf,
  draftProblems,
  factLabels,
  hasProblems,
  isTyped,
  type CorrectionDraft,
} from './DocketReviewQueueWidgetModel';

export interface DocketReviewCardCorrectionProps {
  draft: CorrectionDraft;
  /** False when the form only shows what was typed. */
  editable: boolean;
  /** True while a decision is being sent or the card is being read again. */
  busy: boolean;
  /** True from the moment a decision is sent until it is done: the fields are then read-only and the form cannot be closed. */
  saving: boolean;
  /** Another value moves keyboard focus to the first field; none is moved before there is one. */
  focusKey?: number;
  onChange: (draft: CorrectionDraft) => void;
  onSubmit: () => void;
  onClose: () => void;
}

export const CHANGE_A_VALUE_TEXT = 'Change a value to save a correction.';
export const TYPED_VALUES_TEXT = 'What you typed. It can no longer be saved from here.';
export const NOTHING_TYPED_TEXT = 'You had changed nothing. The suggestion can no longer be corrected from here.';

const useStyles = makeStyles({
  form: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke1}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  buttons: { display: 'flex', flexWrap: 'wrap', columnGap: tokens.spacingHorizontalS },
  hint: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
});

export const DocketReviewCardCorrection: React.FC<DocketReviewCardCorrectionProps> = ({
  draft,
  editable,
  busy,
  saving,
  focusKey,
  onChange,
  onSubmit,
  onClose,
}) => {
  const styles = useStyles();
  const changed = correctionOf(draft) !== null;
  const problems = draftProblems(draft);
  const invalid = hasProblems(problems);
  const message = (problem: string | null) => (editable && problem ? problem : undefined);
  // Read-only, not disabled: the field keeps keyboard focus.
  const readOnly = !editable || saving;
  const shows = (value: string, original: string) => editable || value !== original;
  const labels = factLabels(draft.facts);
  const first = React.useRef<HTMLInputElement>(null);
  React.useEffect(() => {
    if (focusKey) first.current?.focus();
  }, [focusKey]);

  return (
    <form
      className={styles.form}
      aria-label="Correction"
      onSubmit={event => {
        event.preventDefault();
        if (editable && changed && !busy) onSubmit();
      }}
    >
      {editable ? (
        <Text weight="semibold">Correct the suggestion</Text>
      ) : (
        <Text>{isTyped(draft) ? TYPED_VALUES_TEXT : NOTHING_TYPED_TEXT}</Text>
      )}
      {shows(draft.actionTypeCode, draft.originalActionTypeCode) ? (
        <Field label="Event type code" validationMessage={message(problems.actionTypeCode)}>
          <Input
            ref={first}
            value={draft.actionTypeCode}
            readOnly={readOnly}
            onChange={(_, data) => onChange({ ...draft, actionTypeCode: data.value })}
          />
        </Field>
      ) : null}
      {shows(draft.officeDate, draft.originalOfficeDate) ? (
        <Field label="Office date" validationMessage={message(problems.officeDate)}>
          <Input
            type="date"
            value={draft.officeDate}
            readOnly={readOnly}
            onChange={(_, data) => onChange({ ...draft, officeDate: data.value })}
          />
        </Field>
      ) : null}
      {draft.facts.map((fact, index) =>
        shows(fact.value, fact.original) ? (
          <Field key={`${fact.name}-${index}`} label={labels[index]} validationMessage={message(problems.facts[index])}>
            <Input
              value={fact.value}
              readOnly={readOnly}
              onChange={(_, data) =>
                onChange({
                  ...draft,
                  facts: draft.facts.map((f, i) => (i === index ? { ...f, value: data.value } : f)),
                })
              }
            />
          </Field>
        ) : null
      )}
      <div className={styles.buttons}>
        {editable ? (
          <Button appearance="primary" type="submit" disabledFocusable={!changed || busy}>
            Save correction and record
          </Button>
        ) : null}
        <Button disabledFocusable={saving} onClick={onClose}>
          Close correction
        </Button>
      </div>
      {editable && !changed && !invalid ? <Text className={styles.hint}>{CHANGE_A_VALUE_TEXT}</Text> : null}
    </form>
  );
};
