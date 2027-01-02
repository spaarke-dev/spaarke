/**
 * IpRenewalActions.tsx - what the "Right actions" page shows for the three commands on the IP Renewal form (spaarke-ip-module-r1,
 * closing a renewal period by hand, slice S9): "Close period", "Closed by mistake" and "Record true outcome". And for the change of
 * the decision on a period.
 *
 * The period and what stands in the way, the answers, a confirmation that names the period, and the server's answer in plain words.
 * Presentational: the state is `useIpRenewalAction.ts`, the rules, texts and calls are `ipRenewalActionsService.ts`.
 *
 * It fills the code page under the platform's dialog, as the embedded "Right actions" dialog does; there is no in-app host for it.
 *
 * Fluent v9 semantic tokens only (ADR-021); native `Input type="date"`, as the other sections.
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
  Spinner,
  Text,
  Textarea,
  makeStyles,
  mergeClasses,
  tokens,
  typographyStyles,
} from '@fluentui/react-components';

import { thinScrollbarStyle } from '../../theme/scrollbar';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import {
  IP_RENEWAL_CHOICE_LABELS,
  IP_RENEWAL_CODES,
  IP_RENEWAL_EARLIEST_PAID_ON,
  IP_RENEWAL_REASON_MAX,
  IP_RENEWAL_REFERENCE_MAX,
  canBeReported,
  canSendAgain,
  describeRenewal,
  longDate,
  periodName,
  renewalProblemText,
  renewalRefusalText,
  renewalStateLabel,
  type IIpRenewalAnswer,
  type IIpRenewalForm,
  type IIpRenewalPeriodView,
  type IpRenewalAction,
  type IpRenewalChoice,
  type IpRenewalFollowUp,
} from './ipRenewalActionsService';
import { useIpRenewalAction, type IIpRenewalActionState } from './useIpRenewalAction';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1,
  },
  body: {
    flex: '1 1 auto',
    overflowY: 'auto',
    ...thinScrollbarStyle,
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalL,
    paddingBlock: tokens.spacingVerticalL,
    paddingInline: tokens.spacingHorizontalXL,
  },
  footer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalS,
    paddingInline: tokens.spacingHorizontalL,
    borderTop: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground1,
    flexShrink: 0,
  },
  // The body is a scrolling flex column: without this a message bar is pressed together and the form covers its buttons.
  fixed: { flexShrink: 0 },
  lines: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXS },
  loading: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
  },
  form: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, flexShrink: 0 },
  heading: { ...typographyStyles.subtitle2, margin: 0 },
  given: { whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' },
});

const NO_RENEWAL_NAMED =
  'No renewal was named, so there is nothing to change. Close this dialog and open it from the renewal.';

const CONFIRM_LABELS: Record<IpRenewalAction, string> = {
  close: 'Close period',
  mistake: 'Report as closed by mistake',
  outcome: 'Record true outcome',
  decision: 'Change decision',
};

const DONE_TITLES: Record<IpRenewalAction, string> = {
  close: 'The period is closed',
  mistake: 'The period is reported as closed by mistake',
  outcome: 'The true outcome is recorded',
  decision: 'The decision is changed',
};

/** What is left to say after a change that is recorded. */
const FOLLOW_UP_TEXTS: Record<IpRenewalFollowUp, string> = {
  never_planned: 'The rules engine never planned this period, so there was no Task to close.',
  ended_not_paid: "This renewal period ended without payment, so its Task can't be closed as paid.",
  not_taken: 'The Tasks of this period were not updated yet. Send it again to try once more.',
  not_confirmed:
    'Whether the Tasks of this period were updated could not be confirmed. Send it again to try once more.',
  switched_off: 'This was saved, but renewals are switched off, so no Task or next period was planned.',
  task_closed:
    'This was saved, but the Task for it has already been closed. Please check whether something still needs to be done.',
  unassigned: 'The Task was created, but nobody is assigned to it.',
  missing_tasks_daily_check:
    'Missing Tasks are added by the next daily check. A Task that was closed earlier is not opened again.',
  open_tasks_stay_open: 'Open Tasks of this period stay open. Please cancel them.',
};

/**
 * What the server or the page says about the period beyond its facts: a standing instruction, when a decision can be made (`canDecide`), and
 * a payment under way.
 */
function noticesOf(view: IIpRenewalPeriodView, canDecide: boolean): string[] {
  return [canDecide ? view.decision?.instructionNotice : null, view.paymentNotice].filter((n): n is string => !!n);
}

/** The question of the confirmation. */
function question(action: IpRenewalAction, view: IIpRenewalPeriodView, form: IIpRenewalForm): string {
  const label = form.outcome === '' ? '' : IP_RENEWAL_CHOICE_LABELS[form.outcome];
  if (action === 'close') return `Close ${periodName(view)}, as "${label}"?`;
  if (action === 'mistake') return `Report a wrong result: ${periodName(view)}?`;
  if (action === 'decision') return `Change the decision on ${periodName(view)}, to "${label}"?`;
  return `Record "${label}" as the true outcome of ${periodName(view)}?`;
}

/** What follows from it, one sentence each. */
function consequences(action: IpRenewalAction, view: IIpRenewalPeriodView, form: IIpRenewalForm): string[] {
  if (action === 'close') {
    return [
      ...(view.closesOpenTasks ? ['The open Tasks of this period are closed with it.'] : []),
      ...noticesOf(view, true),
    ];
  }
  if (action === 'decision') return noticesOf(view, true);
  return action === 'mistake'
    ? [
        `It is recorded as "${renewalStateLabel(view.outcome)}".`,
        'The period counts as not settled until its true outcome is recorded.',
      ]
    : [
        `This replaces the result "${renewalStateLabel(view.outcome)}".`,
        ...(form.outcome !== '' && !canBeReported(form.outcome) ? ["This can't be reported as a mistake later."] : []),
      ];
}

// ---------------------------------------------------------------------------
// The server's answer to the last request
// ---------------------------------------------------------------------------

const RequestProblem: React.FC<{
  action: IpRenewalAction;
  renewal: IIpRenewalActionState;
  onReload: () => void;
}> = ({ action, renewal: { refused, lost, busy, retry }, onReload }) => {
  const styles = useStyles();
  // The form is longer than a small window, and the person pressed a button at its foot: bring the message to them.
  const bar = React.useRef<HTMLDivElement>(null);
  React.useEffect(() => {
    if (lost ?? refused) bar.current?.scrollIntoView({ block: 'nearest' });
  }, [lost, refused]);

  if (lost) {
    return (
      <MessageBar ref={bar} intent="warning" className={styles.fixed} role="alert">
        <MessageBarBody>
          <MessageBarTitle>It is not known whether this was recorded</MessageBarTitle>
          The server gave no clear answer. Try again to find out: it sends the same request, and the server never
          records it twice.
        </MessageBarBody>
        <MessageBarActions>
          <Button onClick={() => void retry()} disabled={busy}>
            Try again
          </Button>
        </MessageBarActions>
      </MessageBar>
    );
  }
  if (!refused) return null;
  const { title, body } = renewalProblemText(refused.problem, refused.asAdministrator, action);
  return (
    <MessageBar ref={bar} intent="error" className={styles.fixed} role="alert">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {body}
        {refused.repeated && (
          <div>
            This is the answer to the request that was sent again. The state below shows whether the first one was
            recorded.
          </div>
        )}
      </MessageBarBody>
      {action === 'decision' && refused.problem.code === IP_RENEWAL_CODES.conflict && (
        <MessageBarActions>
          <Button onClick={onReload} disabled={busy}>
            Reload
          </Button>
        </MessageBarActions>
      )}
    </MessageBar>
  );
};

// ---------------------------------------------------------------------------
// The period
// ---------------------------------------------------------------------------

const PeriodArea: React.FC<{
  action: IpRenewalAction;
  renewal: IIpRenewalActionState;
  areaRef: React.Ref<HTMLDivElement>;
}> = ({ action, renewal, areaRef }) => {
  const styles = useStyles();
  const { state, view, refusal, offered, administrator, askAgain, busy } = renewal;
  const refusalText = refusal && renewalRefusalText(refusal, action);
  // To an administrator the report that can't be used is no end: the choice below says what they can do.
  const notTrusted = refusal?.code === IP_RENEWAL_CODES.notTrusted;
  const showRefusal = refusalText && !(notTrusted && administrator !== 'no');
  const failed = state.kind === 'failed' ? renewalProblemText(state.problem, false, action) : null;
  // The instruction's sentence is shown only while a decision can be made.
  const canDecide = refusal === null && offered.some(a => a.refusal === null);
  // The live region is always there, so that a screen reader hears each change of its content.
  return (
    <div
      ref={areaRef}
      tabIndex={-1}
      className={mergeClasses(styles.lines, styles.fixed)}
      role="status"
      aria-live="polite"
      aria-label="Renewal period"
    >
      {state.kind === 'asking' && (
        <div className={styles.loading}>
          <Spinner size="tiny" />
          <span>Reading the renewal…</span>
        </div>
      )}
      {view && describeRenewal(view).map(line => <Text key={line}>{line}</Text>)}
      {view &&
        noticesOf(view, canDecide).map(notice => (
          <MessageBar key={notice} intent="warning" className={styles.fixed}>
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        ))}
      {failed && (
        <MessageBar intent="error" className={styles.fixed}>
          <MessageBarBody>
            <MessageBarTitle>{failed.title}</MessageBarTitle>
            {failed.body}
          </MessageBarBody>
          <MessageBarActions>
            <Button onClick={askAgain} disabled={busy}>
              Check again
            </Button>
          </MessageBarActions>
        </MessageBar>
      )}
      {showRefusal && (
        <MessageBar intent="warning" className={styles.fixed}>
          <MessageBarBody>
            <MessageBarTitle>{refusalText.title}</MessageBarTitle>
            {refusalText.body}
          </MessageBarBody>
          {notTrusted && (
            <MessageBarActions>
              <Button onClick={askAgain} disabled={busy}>
                Check again
              </Button>
            </MessageBarActions>
          )}
        </MessageBar>
      )}
    </div>
  );
};

/**
 * The administrator's way: a choice of its own, offered only when the report can't be used, to everybody of whom the server did not say that
 * they are no IP administrator. The server checks it again when the outcome is sent.
 */
const AdministratorChoice: React.FC<{ renewal: IIpRenewalActionState }> = ({ renewal }) => {
  const styles = useStyles();
  const { administrator, asAdministrator, chooseAdministratorWay, busy } = renewal;
  if (administrator === 'asking') {
    return (
      <div className={styles.loading} role="status">
        <Spinner size="tiny" />
        <span>Checking what you can do…</span>
      </div>
    );
  }
  if (administrator !== 'yes' && administrator !== 'failed') return null;
  return (
    <MessageBar intent="warning" className={styles.fixed}>
      <MessageBarBody>
        <MessageBarTitle>The report of this mistake can&apos;t be used</MessageBarTitle>
        {administrator === 'yes'
          ? 'As an IP administrator you can record the true outcome without it.'
          : 'An IP administrator can record the true outcome without it: whether you are one could not be checked, so the server decides when you send it.'}{' '}
        Nothing that the report says is taken over.
      </MessageBarBody>
      {!asAdministrator && (
        <MessageBarActions>
          <Button onClick={chooseAdministratorWay} disabled={busy}>
            Record as IP administrator
          </Button>
        </MessageBarActions>
      )}
    </MessageBar>
  );
};

// ---------------------------------------------------------------------------
// The answers
// ---------------------------------------------------------------------------

/**
 * Whether a reason must be given. A decision says for itself whether it needs one, and while none is chosen, the reason is required when every
 * decision on offer needs one. Every other command needs a reason.
 */
function needsReason(action: IpRenewalAction, offered: readonly IIpRenewalAnswer[], chosen: IIpRenewalForm['outcome']) {
  if (action !== 'decision') return true;
  if (chosen === '') return offered.length > 0 && offered.every(a => a.reasonRequired === true);
  return offered.find(a => a.outcome === chosen)?.reasonRequired === true;
}

const AnswersForm: React.FC<{ action: IpRenewalAction; renewal: IIpRenewalActionState; disabled: boolean }> = ({
  action,
  renewal,
  disabled,
}) => {
  const { form, setForm, offered, today } = renewal;
  const set = (change: Partial<IIpRenewalForm>) => setForm({ ...form, ...change });
  const refusedAnswers = offered.flatMap(({ outcome, refusal }) => {
    if (!refusal) return [];
    const text = renewalRefusalText(refusal, action);
    return [`${IP_RENEWAL_CHOICE_LABELS[outcome]}: ${text.title}. ${text.body}`];
  });
  const reasonRequired = needsReason(action, offered, form.outcome);
  return (
    <>
      {action !== 'mistake' && (
        <Field
          label={
            action === 'close'
              ? 'How is this period closed?'
              : action === 'decision'
                ? 'What is the new decision?'
                : 'What is the true outcome?'
          }
          required
          hint={refusedAnswers.length > 0 ? refusedAnswers.join(' ') : undefined}
        >
          <RadioGroup
            value={form.outcome}
            disabled={disabled}
            onChange={(_, data) => set({ outcome: data.value as IpRenewalChoice })}
          >
            {offered.map(a => (
              <Radio
                key={a.outcome}
                value={a.outcome}
                label={IP_RENEWAL_CHOICE_LABELS[a.outcome]}
                disabled={disabled || a.refusal !== null}
              />
            ))}
          </RadioGroup>
        </Field>
      )}
      {action === 'outcome' && form.outcome === 'PAID' && (
        <>
          <Field label="Paid on" required validationMessage={renewal.paidOnProblem ?? undefined}>
            <Input
              type="date"
              min={IP_RENEWAL_EARLIEST_PAID_ON}
              max={today}
              value={form.paidOn}
              disabled={disabled}
              onChange={(_, data) => set({ paidOn: data.value })}
            />
          </Field>
          <Field label="Reference of the payment" required>
            <Input
              value={form.reference}
              maxLength={IP_RENEWAL_REFERENCE_MAX}
              disabled={disabled}
              onChange={(_, data) => set({ reference: data.value })}
            />
          </Field>
        </>
      )}
      <Field
        label="Reason"
        required={reasonRequired}
        hint={`${reasonRequired ? '' : 'Optional. '}It is kept with the record of this change.`}
      >
        <Textarea
          value={form.reason}
          rows={4}
          resize="vertical"
          maxLength={IP_RENEWAL_REASON_MAX}
          disabled={disabled}
          onChange={(_, data) => set({ reason: data.value })}
        />
      </Field>
    </>
  );
};

const Confirmation: React.FC<{ action: IpRenewalAction; view: IIpRenewalPeriodView; form: IIpRenewalForm }> = ({
  action,
  view,
  form,
}) => {
  const styles = useStyles();
  // The button that was pressed is gone: the focus goes to the question, and a screen reader says it.
  const heading = React.useRef<HTMLHeadingElement>(null);
  React.useEffect(() => heading.current?.focus(), []);
  return (
    <div className={mergeClasses(styles.lines, styles.fixed)}>
      <h2 ref={heading} tabIndex={-1} className={styles.heading}>
        {question(action, view, form)}
      </h2>
      {consequences(action, view, form).map(line => (
        <Text key={line}>{line}</Text>
      ))}
      {action === 'outcome' && form.outcome === 'PAID' && (
        <Text className={styles.given}>
          Paid on {longDate(form.paidOn)}, reference {form.reference.trim()}
        </Text>
      )}
      {form.reason.trim() !== '' && <Text className={styles.given}>Reason: {form.reason.trim()}</Text>}
    </div>
  );
};

// ---------------------------------------------------------------------------
// The page
// ---------------------------------------------------------------------------

export interface IIpRenewalActionsProps {
  /** The renewal: a bare GUID, or `''` when the launch named none. */
  renewalId: string;
  action: IpRenewalAction;
  /** The BFF's authenticated fetch; one that throws and one that returns a failure both work. */
  authenticatedFetch: ResponseFetchFn;
  bffBaseUrl: string;
  onClose: () => void;
}

const RenewalAction: React.FC<IIpRenewalActionsProps> = props => {
  const { action, onClose } = props;
  const styles = useStyles();
  const renewal = useIpRenewalAction(props);
  const { view, refusal, step, busy, lost, done, form, canContinue } = renewal;

  // Nothing is left to say when the rules engine has the change: the form behind this dialog shows the new state.
  const finished = done !== null && done.followUp === null && done.paymentNotice === null;
  const closeRef = React.useRef(onClose);
  closeRef.current = onClose;
  React.useEffect(() => {
    if (finished) closeRef.current();
  }, [finished]);

  const confirming = step === 'confirm';
  // Back on the form after the confirmation: the focus goes to where the person goes on.
  const next = React.useRef<HTMLButtonElement>(null);
  const wasConfirming = React.useRef(false);
  React.useEffect(() => {
    if (wasConfirming.current && !confirming) next.current?.focus();
    wasConfirming.current = confirming;
  }, [confirming]);

  // "Reload" is gone once it is pressed: the focus goes to the period, which is read again.
  const periodArea = React.useRef<HTMLDivElement>(null);
  const reload = () => {
    periodArea.current?.focus();
    renewal.reload();
  };

  // The button of the administrator's way is gone once it is chosen: the focus goes to the first answer.
  const answers = React.useRef<HTMLDivElement>(null);
  const { asAdministrator } = renewal;
  React.useEffect(() => {
    if (asAdministrator) answers.current?.querySelector<HTMLInputElement>('input:not([disabled])')?.focus();
  }, [asAdministrator]);

  if (done) {
    return (
      <div className={styles.root}>
        <div className={styles.body}>
          <MessageBar intent="success" className={styles.fixed} role="alert">
            <MessageBarBody>
              <MessageBarTitle>{DONE_TITLES[action]}</MessageBarTitle>
              {done.followUp && FOLLOW_UP_TEXTS[done.followUp]}
              {done.paymentNotice && <div>{done.paymentNotice}</div>}
              {done.sendingAgainFailed && (
                <div>Sending it again did not work. What is recorded stays recorded. Try again in a few minutes.</div>
              )}
            </MessageBarBody>
            {canSendAgain(done.followUp) && (
              <MessageBarActions>
                <Button onClick={() => void renewal.sendAgain()} disabled={busy}>
                  Send again
                </Button>
              </MessageBarActions>
            )}
          </MessageBar>
        </div>
        <div className={styles.footer}>
          <span />
          <Button appearance="primary" onClick={onClose}>
            Close
          </Button>
        </div>
      </div>
    );
  }

  // What was typed stays on the screen when the period can't be changed any more, so that it can be copied.
  const typed = form.reason !== '';
  const showForm = !confirming && view !== null && (refusal === null || typed);
  return (
    <div className={styles.root}>
      <div className={styles.body}>
        <RequestProblem action={action} renewal={renewal} onReload={reload} />
        {!confirming && <PeriodArea action={action} renewal={renewal} areaRef={periodArea} />}
        {!confirming && view && <AdministratorChoice renewal={renewal} />}
        {showForm && (
          <div ref={answers} className={styles.form}>
            <AnswersForm action={action} renewal={renewal} disabled={busy || lost !== null} />
          </div>
        )}
        {confirming && view && <Confirmation action={action} view={view} form={form} />}
      </div>
      <div className={styles.footer}>
        <Button appearance="secondary" onClick={onClose} disabled={busy}>
          Cancel
        </Button>
        {confirming ? (
          <div className={styles.loading}>
            <Button appearance="secondary" onClick={renewal.back} disabled={busy || lost !== null}>
              Back
            </Button>
            <Button
              appearance="primary"
              onClick={() => void renewal.submit()}
              disabled={busy || !canContinue}
              icon={busy ? <Spinner size="tiny" /> : undefined}
            >
              {CONFIRM_LABELS[action]}
            </Button>
          </div>
        ) : (
          showForm && (
            <Button ref={next} appearance="primary" onClick={renewal.toConfirm} disabled={busy || !canContinue}>
              Continue
            </Button>
          )
        )}
      </div>
    </div>
  );
};

export const IpRenewalActions: React.FC<IIpRenewalActionsProps> = props => {
  const styles = useStyles();
  if (props.renewalId) return <RenewalAction {...props} />;
  return (
    <div className={styles.root}>
      <div className={styles.body}>
        <MessageBar intent="error" className={styles.fixed} role="alert">
          <MessageBarBody>{NO_RENEWAL_NAMED}</MessageBarBody>
        </MessageBar>
      </div>
      <div className={styles.footer}>
        <Button appearance="secondary" onClick={props.onClose}>
          Cancel
        </Button>
      </div>
    </div>
  );
};

export default IpRenewalActions;
