/**
 * useIpReinstatement.ts - the state of "Reinstate this right" in the "Right actions" dialog (task 064 slice R2).
 *
 * Holds the answers, the preview for exactly the date in the form, the server's refusal, and a request whose answer was lost.
 *   - A new date clears the shown preview and asks again; an answer to an earlier question is dropped.
 *   - After "the lapsed period changed" or "the right changed" the preview is asked again, and nothing is sent until the person
 *     presses again.
 *   - After a lost answer the only thing to send is that same request ({@link IIpReinstatement.retry}): the form is locked and the
 *     preview is not asked again until an answer settles it.
 *
 * The rules and the calls are in `ipReinstatementService.ts`; the dialog owns `busy` and closes itself when a send answers `true`.
 */
import * as React from 'react';

import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { formatDateOnly } from '../../utils/dateLocal';
import { problemOfThrown, type IIpActionProblem, type IIpStageChoice } from './ipRightActionsService';
import {
  EMPTY_REINSTATE_FORM,
  IP_REINSTATEMENT_CODES,
  buildReinstatement,
  feeDateProblem,
  previewReinstatement,
  reinstateRight,
  reinstatedOnProblem,
  reinstatementStages,
  type IIpReinstateForm,
  type IIpReinstateRequest,
  type IIpReinstatementPreview,
} from './ipReinstatementService';

/** The preview as the section shows it. */
export type IpPreviewState =
  | { kind: 'none' }
  | { kind: 'asking' }
  | { kind: 'shown'; preview: IIpReinstatementPreview }
  | { kind: 'failed'; problem: IIpActionProblem };

export interface IIpReinstatement {
  form: IIpReinstateForm;
  setForm: (form: IIpReinstateForm) => void;
  /** The stages offered. */
  stages: readonly IIpStageChoice[];
  /** The person's own today, `yyyy-MM-dd`. */
  today: string;
  reinstatedOnProblem: string | null;
  feeDateProblem: string | null;
  preview: IpPreviewState;
  askAgain: () => void;
  /** Everything is answered, the preview for this date is shown, and no earlier request is unsettled. */
  canSubmit: boolean;
  /** The server's refusal of the last request. */
  problem: IIpActionProblem | null;
  /** Set while it is not known whether the last request reinstated the right. */
  lost: IIpActionProblem | null;
  /** Sends the form's request. `true`: the right is reinstated. */
  submit: () => Promise<boolean>;
  /** Sends the request whose answer was lost again, unchanged. `true`: the right is reinstated. */
  retry: () => Promise<boolean>;
  /** Back to an empty form, for the right as it was just read. */
  reset: () => void;
}

interface IUseIpReinstatementOptions {
  rightId: string;
  /** Every stage of the right's IP type. */
  stages: readonly IIpStageChoice[];
  authenticatedFetch: ResponseFetchFn;
  bffBaseUrl: string;
}

/** The refusals after which the shown preview is no longer right. */
const PREVIEW_IS_OLD: readonly string[] = [IP_REINSTATEMENT_CODES.periodChanged, IP_REINSTATEMENT_CODES.changeConflict];

/**
 * Whether an answer to a repeated request settles what the first one did: a refusal by a rule of ours, not a failed check. A record
 * that blocks the reinstatement is a 500, but it is an answer too: the right was not reinstated, and no repeat can change that. "Not
 * available yet" settles nothing: the server gives it without looking for the first request.
 */
function settles(problem: IIpActionProblem): boolean {
  if (problem.code === IP_REINSTATEMENT_CODES.notAvailable) return false;
  return problem.code === IP_REINSTATEMENT_CODES.blocked || (problem.code !== undefined && problem.status < 500);
}

export function useIpReinstatement({
  rightId,
  stages,
  authenticatedFetch,
  bffBaseUrl,
}: IUseIpReinstatementOptions): IIpReinstatement {
  const [form, setFormState] = React.useState<IIpReinstateForm>(EMPTY_REINSTATE_FORM);
  // One number per question: a new date, "ask again" and a reset each make a new one.
  const [question, setQuestion] = React.useState(0);
  const [answer, setAnswer] = React.useState<IpPreviewState | null>(null);
  const [problem, setProblem] = React.useState<IIpActionProblem | null>(null);
  const [lost, setLost] = React.useState<{ request: IIpReinstateRequest; problem: IIpActionProblem } | null>(null);
  // A send that ends after a reset belongs to the right that was shown before it.
  const resets = React.useRef(0);

  const today = formatDateOnly(new Date());
  const onProblem = reinstatedOnProblem(form, today);
  const askedDate = rightId && form.reinstatedOn !== '' && onProblem === null ? form.reinstatedOn : null;

  const callRef = React.useRef({ authenticatedFetch, bffBaseUrl });
  callRef.current = { authenticatedFetch, bffBaseUrl };

  React.useEffect(() => {
    if (askedDate === null) return undefined;
    let live = true;
    const { authenticatedFetch: fetchFn, bffBaseUrl: base } = callRef.current;
    previewReinstatement(fetchFn, base, rightId, askedDate).then(
      preview => {
        if (live) setAnswer({ kind: 'shown', preview });
      },
      err => {
        if (live) setAnswer({ kind: 'failed', problem: problemOfThrown(err) });
      }
    );
    return () => {
      live = false;
    };
  }, [rightId, askedDate, question]);

  const askAgain = React.useCallback(() => {
    setAnswer(null);
    setQuestion(n => n + 1);
  }, []);

  const setForm = React.useCallback(
    (next: IIpReinstateForm) => {
      setFormState(next);
      if (next.reinstatedOn !== form.reinstatedOn) {
        setProblem(null);
        askAgain();
      }
    },
    [form.reinstatedOn, askAgain]
  );

  const reset = React.useCallback(() => {
    resets.current += 1;
    setFormState(EMPTY_REINSTATE_FORM);
    setProblem(null);
    setLost(null);
    askAgain();
  }, [askAgain]);

  const preview: IpPreviewState = askedDate === null ? { kind: 'none' } : (answer ?? { kind: 'asking' });
  const offered = React.useMemo(() => reinstatementStages(stages), [stages]);
  const request = buildReinstatement(form, preview.kind === 'shown' ? preview.preview : null, offered, today);

  const send = async (toSend: IIpReinstateRequest, repeated: boolean): Promise<boolean> => {
    const sentAt = resets.current;
    setProblem(null);
    const result = await reinstateRight(authenticatedFetch, bffBaseUrl, rightId, toSend);
    if (result.outcome === 'done') return true;
    if (sentAt !== resets.current) return false;
    if (result.outcome === 'unknown' || (repeated && !settles(result.problem))) {
      setLost({ request: toSend, problem: result.problem });
      return false;
    }
    setLost(null);
    setProblem(result.problem);
    if (result.problem.code !== undefined && PREVIEW_IS_OLD.includes(result.problem.code)) askAgain();
    return false;
  };

  return {
    form,
    setForm,
    stages: offered,
    today,
    reinstatedOnProblem: onProblem,
    feeDateProblem: feeDateProblem(form, today),
    preview,
    askAgain,
    canSubmit: request !== null && lost === null,
    problem,
    lost: lost?.problem ?? null,
    submit: async () => (request !== null && lost === null ? send(request, false) : false),
    retry: async () => (lost !== null ? send(lost.request, true) : false),
    reset,
  };
}
