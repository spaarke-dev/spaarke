/**
 * useIpRenewalAction.ts - the state of one command of the IP Renewal form (spaarke-ip-module-r1, closing a renewal period by hand,
 * slice S9, and the change of the decision on a period): the period as the server shows it, the answers, the confirmation, the request
 * and what came of it.
 *
 *   - The period is read again after every refusal that can mean that it changed. What the person typed stays, and nothing is sent until
 *     they confirm again.
 *   - The request is built from the shown period at the moment of the confirmation, so the row version sent is the one shown.
 *   - One request at a time: a second press sends nothing.
 *   - After a lost answer the only thing to send is that same request ({@link IIpRenewalActionState.retry}); the form is locked until an
 *     answer settles it.
 *   - A change that is recorded stays "done". While the server says that its Tasks are not updated, the same request can be sent again; what
 *     comes of that never takes the "done" back.
 *   - Whether the person is an IP administrator is asked only when the server says that the report can't be used. When that can't be told,
 *     the administrator's way is open and the server decides.
 *
 * The rules, the texts and the calls are in `ipRenewalActionsService.ts`.
 */
import * as React from 'react';

import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { formatDateOnly } from '../../utils/dateLocal';
import { problemOfThrown, type IIpActionProblem } from './ipRightActionsService';
import {
  EMPTY_RENEWAL_FORM,
  IP_RENEWAL_CODES,
  buildRenewalRequest,
  commandRefusal,
  offeredAnswers,
  paidOnProblem,
  readIsIpAdministrator,
  readRenewalView,
  sendRenewalRequest,
  settlesRenewalRequest,
  type IIpRenewalAnswer,
  type IIpRenewalForm,
  type IIpRenewalPeriodView,
  type IIpRenewalRefusal,
  type IIpRenewalRequest,
  type IpRenewalAction,
  type IpRenewalFollowUp,
} from './ipRenewalActionsService';

export type IpRenewalViewState =
  /** `before`: what was shown until now. It stays on the screen, and nothing can be sent from it. */
  | { kind: 'asking'; before: IIpRenewalPeriodView | null }
  | { kind: 'shown'; view: IIpRenewalPeriodView }
  | { kind: 'failed'; problem: IIpActionProblem };

/**
 * Whether the person may use the administrator's way. `not-asked`: the server does not say that it is needed. `no`: the server refused it.
 * `failed`: it could not be told, which refuses nobody.
 */
export type IpAdministratorState = 'not-asked' | 'asking' | 'yes' | 'no' | 'failed';

export interface IIpRenewalActionState {
  state: IpRenewalViewState;
  /** The period on the screen: the one just read, or the one before while it is read again. */
  view: IIpRenewalPeriodView | null;
  /** Reads the period again, and who the person is. */
  askAgain: () => void;
  /** The same, and the refusal of the last request is taken off the screen. */
  reload: () => void;
  form: IIpRenewalForm;
  setForm: (form: IIpRenewalForm) => void;
  /** The person's own today, `yyyy-MM-dd`. */
  today: string;
  paidOnProblem: string | null;
  offered: readonly IIpRenewalAnswer[];
  /** Why the command can't be used now, for the shown period. */
  refusal: IIpRenewalRefusal | null;
  administrator: IpAdministratorState;
  /** The person chose the administrator's way. */
  asAdministrator: boolean;
  chooseAdministratorWay: () => void;
  step: 'form' | 'confirm';
  /** Every answer is given and allowed. */
  canContinue: boolean;
  toConfirm: () => void;
  back: () => void;
  busy: boolean;
  /** The server's refusal of the last request, whether that request was a repeat, and whether it went the administrator's way. */
  refused: { problem: IIpActionProblem; repeated: boolean; asAdministrator: boolean } | null;
  /** Set while it is not known whether the last request was recorded. */
  lost: IIpActionProblem | null;
  /** The change is recorded. `sendingAgainFailed`: the last {@link sendAgain} had another answer. */
  done: { followUp: IpRenewalFollowUp | null; paymentNotice: string | null; sendingAgainFailed: boolean } | null;
  submit: () => Promise<void>;
  retry: () => Promise<void>;
  /** Sends the recorded request once more. */
  sendAgain: () => Promise<void>;
}

interface IUseIpRenewalActionOptions {
  renewalId: string;
  action: IpRenewalAction;
  authenticatedFetch: ResponseFetchFn;
  bffBaseUrl: string;
}

export function useIpRenewalAction({
  renewalId,
  action,
  authenticatedFetch,
  bffBaseUrl,
}: IUseIpRenewalActionOptions): IIpRenewalActionState {
  const [question, setQuestion] = React.useState(0);
  const [state, setState] = React.useState<IpRenewalViewState>({ kind: 'asking', before: null });
  const [form, setForm] = React.useState<IIpRenewalForm>(EMPTY_RENEWAL_FORM);
  const [step, setStep] = React.useState<'form' | 'confirm'>('form');
  const [administrator, setAdministrator] = React.useState<IpAdministratorState>('not-asked');
  const [adminChosen, setAdminChosen] = React.useState(false);
  const [busy, setBusy] = React.useState(false);
  const [refused, setRefused] = React.useState<IIpRenewalActionState['refused']>(null);
  const [lost, setLost] = React.useState<{ request: IIpRenewalRequest; problem: IIpActionProblem } | null>(null);
  const [done, setDone] = React.useState<
    (NonNullable<IIpRenewalActionState['done']> & { request: IIpRenewalRequest }) | null
  >(null);
  // Two presses can come before the first one is rendered as busy.
  const sending = React.useRef(false);

  const callRef = React.useRef({ authenticatedFetch, bffBaseUrl });
  callRef.current = { authenticatedFetch, bffBaseUrl };

  React.useEffect(() => {
    let live = true;
    const { authenticatedFetch: fetchFn, bffBaseUrl: base } = callRef.current;
    setState(last => ({ kind: 'asking', before: last.kind === 'shown' ? last.view : null }));
    readRenewalView(fetchFn, base, renewalId, action).then(
      view => {
        if (live) setState({ kind: 'shown', view });
      },
      err => {
        if (live) setState({ kind: 'failed', problem: problemOfThrown(err) });
      }
    );
    return () => {
      live = false;
    };
  }, [renewalId, action, question]);

  const current = state.kind === 'shown' ? state.view : null;
  const view = state.kind === 'asking' ? state.before : current;
  const cannotBeUsed =
    view !== null && action === 'outcome' && commandRefusal(action, view, false)?.code === IP_RENEWAL_CODES.notTrusted;

  React.useEffect(() => {
    if (!cannotBeUsed) return undefined;
    let live = true;
    const { authenticatedFetch: fetchFn, bffBaseUrl: base } = callRef.current;
    // What was known stays on the screen while it is asked again, and with it the form of the administrator's way.
    setAdministrator(last => (last === 'not-asked' ? 'asking' : last));
    readIsIpAdministrator(fetchFn, base).then(
      yes => {
        if (live) setAdministrator(yes ? 'yes' : 'no');
      },
      () => {
        if (live) setAdministrator('failed');
      }
    );
    return () => {
      live = false;
    };
  }, [cannotBeUsed, question]);

  const askAgain = React.useCallback(() => setQuestion(n => n + 1), []);

  // A choice made for one answer of the server does not outlive it: a report that is in order takes the ordinary way.
  const asAdministrator = adminChosen && cannotBeUsed && (administrator === 'yes' || administrator === 'failed');
  const today = formatDateOnly(new Date());
  const request = buildRenewalRequest(action, current, form, today, asAdministrator);
  const canContinue = request !== null && lost === null && done === null;

  const send = async (toSend: IIpRenewalRequest, repeated: boolean): Promise<void> => {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setRefused(null);
    const answer = await sendRenewalRequest(authenticatedFetch, bffBaseUrl, renewalId, toSend);
    sending.current = false;
    setBusy(false);
    if (answer.outcome === 'done') {
      setLost(null);
      const { followUp, paymentNotice = null } = answer;
      setDone({ request: toSend, followUp, paymentNotice, sendingAgainFailed: false });
      return;
    }
    if (done !== null) {
      setDone({ ...done, sendingAgainFailed: true });
      return;
    }
    if (answer.outcome === 'unknown' || (repeated && !settlesRenewalRequest(answer.problem))) {
      setLost({ request: toSend, problem: answer.problem });
      return;
    }
    setLost(null);
    setRefused({ problem: answer.problem, repeated, asAdministrator: toSend.asAdministrator });
    setStep('form');
    // A refusal of the answers themselves says nothing about the period; every other one may mean that what is shown is old.
    if (answer.problem.status !== 400 || repeated) askAgain();
  };

  return {
    state,
    view,
    askAgain,
    reload: () => {
      setRefused(null);
      askAgain();
    },
    form,
    setForm,
    today,
    paidOnProblem: paidOnProblem(form, today),
    offered: view ? offeredAnswers(view, asAdministrator) : [],
    refusal: view ? commandRefusal(action, view, asAdministrator) : null,
    administrator: cannotBeUsed ? administrator : 'not-asked',
    asAdministrator,
    chooseAdministratorWay: () => setAdminChosen(true),
    step: step === 'confirm' && (request !== null || lost !== null) ? 'confirm' : 'form',
    canContinue,
    toConfirm: () => {
      if (!canContinue) return;
      setRefused(null);
      setStep('confirm');
    },
    back: () => {
      if (lost === null) setStep('form');
    },
    busy,
    refused,
    lost: lost?.problem ?? null,
    done,
    submit: async () => {
      if (request !== null && lost === null && done === null) await send(request, false);
    },
    retry: async () => {
      if (lost !== null) await send(lost.request, true);
    },
    sendAgain: async () => {
      if (done !== null) await send(done.request, true);
    },
  };
}
