/**
 * ipReinstatementService.ts - the data side of "Reinstate this right" in the "Right actions" dialog (spaarke-ip-module-r1,
 * task 064 slice R2): a right that is closed as lapsed goes back to an active stage, on the office's decision.
 *
 *   - `GET  /api/ip/rights/{id}/reinstatement?reinstatedOn=yyyy-MM-dd` - the preview: the lapsed renewal period the server finds
 *                                                                        for that date, and the right's row version. Writes nothing.
 *   - `POST /api/ip/rights/{id}/reinstate`                             - the reinstatement: {@link IIpReinstateRequest}, exactly.
 *
 * What the person was shown is what is recorded: the request states the period of the preview (`null` for none found) and its row
 * version, and the server refuses when either is no longer so. The row version is a string of digits that can be larger than a
 * JavaScript number holds, so it is never turned into one.
 *
 * The server recognises the same request sent again and answers success when the first one did land. So a request whose answer was
 * lost is sent again unchanged ({@link IpReinstateAnswer} `unknown`).
 *
 * A server can know the routes and answer that reinstating is not available yet (`ip_reinstatement.not_available`). The dialog asks before
 * it offers a reinstatement ({@link canReinstate}).
 *
 * Pure rules and calls only; the state is in `useIpReinstatement.ts`. Nothing here logs or writes through `Xrm.WebApi`.
 *
 * @see src/server/api/Sprk.Bff.Api/Services/Ip/IpStageChange.Reinstatement.cs
 */
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isAuthFailure } from '../../utils/thrownFetchError';
import { parseDueDate } from '../../utils/dateLocal';
import { isDateOnly } from '../CreateIpRightWizard/ipRightRules';
import { EARLIEST_DATAVERSE_DATE, IP_LIFECYCLE, isActiveIpLifecycle } from '../CreateIpRightWizard/ipRightService';
import {
  IP_SAVE_NOT_CONFIRMED,
  IpRightActionError,
  isUncodedServerFailure,
  problemOfThrown,
  rightPathId,
  sendIpRequest,
  type IIpActionProblem,
  type IIpClosedReasonChoice,
  type IIpFailureTitles,
  type IIpRightCurrent,
  type IIpStageChoice,
} from './ipRightActionsService';

// ---------------------------------------------------------------------------
// Codes
// ---------------------------------------------------------------------------

/** The closed reason a reinstatement undoes (`sprk_ipclosedreason_ref.sprk_code`). */
export const IP_LAPSED_REASON_CODE = 'LAPSED';

/** The stage a right waits in while a lapse is expected; a reinstatement never goes there (`sprk_ipstage_ref.sprk_code`). */
export const IP_WILL_LAPSE_STAGE_CODE = 'WILL_LAPSE';

/** The server's stable codes this dialog acts on (`IpRefusalCodes.cs`). */
export const IP_REINSTATEMENT_CODES = {
  required: 'ip_stage.reinstatement_required',
  notAvailable: 'ip_reinstatement.not_available',
  notLapsed: 'ip_reinstatement.not_lapsed',
  periodChanged: 'ip_reinstatement.period_changed',
  alreadyReinstated: 'ip_reinstatement.already_reinstated',
  changeConflict: 'ip_change_conflict',
  notConfirmed: 'ip_reinstatement.not_confirmed',
  blocked: 'ip_reinstatement.blocked_by_existing_record',
} as const;

/** The one text for a server that does not have the two routes yet. */
export const REINSTATEMENT_NOT_AVAILABLE = "Reinstating isn't available on this server yet. Ask an administrator.";

/** The one text for a server that says reinstating is not available yet. */
export const REINSTATEMENT_NOT_YET = 'Reinstating a right is not available yet.';

/** The problem as it is shown: the "not available yet" answer in one plain sentence, anything else as sent. */
function plainProblem(problem: IIpActionProblem): IIpActionProblem {
  return problem.code === IP_REINSTATEMENT_CODES.notAvailable
    ? { status: problem.status, title: REINSTATEMENT_NOT_YET, code: problem.code }
    : problem;
}

// ---------------------------------------------------------------------------
// Which right, which stages
// ---------------------------------------------------------------------------

/** Whether the right is closed as lapsed, by the reason's CODE. A code that was not read is not lapsed: the server decides then. */
export function isLapsedRight(current: IIpRightCurrent, reasons: readonly IIpClosedReasonChoice[]): boolean {
  return (
    current.lifecycle === IP_LIFECYCLE.Closed &&
    current.closedReason.id !== '' &&
    reasons.find(r => r.id === current.closedReason.id)?.code === IP_LAPSED_REASON_CODE
  );
}

/** The stages a reinstatement can go to: active, and not the one for an expected lapse. */
export function reinstatementStages(stages: readonly IIpStageChoice[]): IIpStageChoice[] {
  return stages.filter(s => isActiveIpLifecycle(s.lifecycle) && s.code.toUpperCase() !== IP_WILL_LAPSE_STAGE_CODE);
}

// ---------------------------------------------------------------------------
// The form
// ---------------------------------------------------------------------------

export type IpLapsedFee = 'PAID' | 'NOT_PAID' | 'NOT_APPLICABLE';
export type IpFeeDateKind = 'PAY_BY' | 'FOLLOW_UP';

/** What the reinstate section holds: `''` = not answered; dates as `yyyy-MM-dd`. */
export interface IIpReinstateForm {
  reinstatedOn: string;
  stageId: string;
  fee: IpLapsedFee | '';
  feeDate: string;
  feeDateKind: IpFeeDateKind | '';
}

export const EMPTY_REINSTATE_FORM: IIpReinstateForm = {
  reinstatedOn: '',
  stageId: '',
  fee: '',
  feeDate: '',
  feeDateKind: '',
};

/** Why a date cannot be used, in the user's words; `null` when it can. An empty date is `null` too: nothing was answered yet. */
function dateProblem(value: string, latest: string | null): string | null {
  if (value === '') return null;
  if (!isDateOnly(value)) return 'Enter the date in full.';
  if (value < EARLIEST_DATAVERSE_DATE) return 'The date must be on or after 1 January 1753.';
  if (latest !== null && value > latest) return "The date can't be in the future.";
  return null;
}

/** What is wrong with the date of the office's decision. `today` is the person's own, `yyyy-MM-dd`. */
export function reinstatedOnProblem(form: IIpReinstateForm, today: string): string | null {
  return dateProblem(form.reinstatedOn, today);
}

/** What is wrong with the date of the fee answer. Only a paid date has to be in the past. */
export function feeDateProblem(form: IIpReinstateForm, today: string): string | null {
  if (form.fee === 'PAID') return dateProblem(form.feeDate, today);
  return form.fee === 'NOT_PAID' ? dateProblem(form.feeDate, null) : null;
}

// ---------------------------------------------------------------------------
// The preview
// ---------------------------------------------------------------------------

/** What the server found for one date of the office's decision. */
export interface IIpReinstatementPreview {
  /** The date it was asked for. */
  reinstatedOn: string;
  /** The lapsed renewal period, `null` when none was found. */
  lapsedPeriod: number | null;
  /** Its due date, `yyyy-MM-dd`, or `''`. */
  dueDate: string;
  stillOpen: boolean;
  hasDesignItemRows: boolean;
  /** The right's row version: digits, as the server wrote them. */
  rowVersion: string;
}

const PREVIEW_TITLES: IIpFailureTitles = {
  failed: 'The lapsed period could not be checked',
  notSent: 'The lapsed period could not be checked',
};

/** The answer's body as a preview, or `null` when it is not one. */
function parsePreview(reinstatedOn: string, body: unknown): IIpReinstatementPreview | null {
  if (typeof body !== 'object' || body === null) return null;
  const { lapsedPeriod, lapsedPeriodDueDate, lapsedPeriodOpen, hasDesignItemRows, rowVersion } = body as Record<
    string,
    unknown
  >;
  if (typeof rowVersion !== 'string' || !/^\d+$/.test(rowVersion)) return null;
  if (lapsedPeriod !== null && !(typeof lapsedPeriod === 'number' && Number.isInteger(lapsedPeriod))) return null;
  return {
    reinstatedOn,
    lapsedPeriod,
    dueDate: typeof lapsedPeriodDueDate === 'string' && isDateOnly(lapsedPeriodDueDate) ? lapsedPeriodDueDate : '',
    stillOpen: lapsedPeriodOpen === true,
    hasDesignItemRows: hasDesignItemRows === true,
    rowVersion,
  };
}

/** Asks what a reinstatement on `reinstatedOn` would record. Rejects with an {@link IpRightActionError}. */
export async function previewReinstatement(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  rightId: string,
  reinstatedOn: string
): Promise<IIpReinstatementPreview> {
  const path = `/api/ip/rights/${rightPathId(rightId)}/reinstatement?reinstatedOn=${encodeURIComponent(reinstatedOn)}`;
  let response: Response;
  try {
    response = await sendIpRequest(authenticatedFetch, bffBaseUrl, 'GET', path, undefined, PREVIEW_TITLES);
  } catch (err) {
    const problem = problemOfThrown(err, PREVIEW_TITLES);
    // The route itself is not there: an older server. A right that is not found has a code of ours and says so itself.
    if ((problem.status === 404 || problem.status === 405) && problem.code === undefined) {
      throw new IpRightActionError({ status: problem.status, title: REINSTATEMENT_NOT_AVAILABLE });
    }
    throw problem.code === IP_REINSTATEMENT_CODES.notAvailable ? new IpRightActionError(plainProblem(problem)) : err;
  }
  const preview = parsePreview(reinstatedOn, await response.json().catch(() => null));
  if (!preview) {
    throw new IpRightActionError({
      status: response.status,
      title: PREVIEW_TITLES.failed,
      detail: 'The answer of the server could not be read.',
    });
  }
  return preview;
}

/**
 * Whether a reinstatement of this right may be offered: the answer of the preview for `today`. A preview is a yes, and so is a refusal by
 * the reinstatement's own rules, which the server gives only when reinstating is available. Everything else is a no: "not available yet",
 * an older server, no permission, no answer, or one that cannot be read. Never rejects.
 */
export async function canReinstate(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  rightId: string,
  today: string
): Promise<boolean> {
  try {
    await previewReinstatement(authenticatedFetch, bffBaseUrl, rightId, today);
    return true;
  } catch (err) {
    const { code } = problemOfThrown(err);
    return code !== IP_REINSTATEMENT_CODES.notAvailable && code?.startsWith('ip_reinstatement.') === true;
  }
}

/** What the person reads about the lapse, one sentence each. */
export function describePreview(preview: IIpReinstatementPreview): string[] {
  const lines: string[] = [];
  if (preview.lapsedPeriod === null) {
    lines.push('No lapsed renewal period was found.');
  } else {
    // A plain date is a calendar date: built from its own year, month and day, so no time zone moves it.
    const due = parseDueDate(preview.dueDate)?.toLocaleDateString('en-GB', {
      day: 'numeric',
      month: 'long',
      year: 'numeric',
    });
    lines.push(`Lapsed period: ${preview.lapsedPeriod}${due ? `, due ${due}` : ''}`);
    if (preview.stillOpen)
      lines.push('It is still open. If you reinstate the right, the renewal Task for this period will not come back.');
  }
  if (preview.hasDesignItemRows) lines.push('Renewals of individual designs are not changed by this.');
  return lines;
}

// ---------------------------------------------------------------------------
// The reinstatement
// ---------------------------------------------------------------------------

/** The route's body, exactly. `feeDate` and `feeDateKind` are left out when the fee answer has none. */
export interface IIpReinstateRequest {
  readonly stageId: string;
  readonly reinstatedOn: string;
  readonly fee: IpLapsedFee;
  readonly feeDate?: string;
  readonly feeDateKind?: IpFeeDateKind;
  readonly shownLapsedPeriod: number | null;
  readonly rowVersion: string;
}

/**
 * The request the form and the shown preview make, or `null` while anything is missing or wrong, or when the preview was asked for
 * another date. `stages` are the ones offered ({@link reinstatementStages}).
 */
export function buildReinstatement(
  form: IIpReinstateForm,
  preview: IIpReinstatementPreview | null,
  stages: readonly IIpStageChoice[],
  today: string
): IIpReinstateRequest | null {
  if (!preview || form.reinstatedOn === '' || preview.reinstatedOn !== form.reinstatedOn) return null;
  if (reinstatedOnProblem(form, today) !== null || feeDateProblem(form, today) !== null) return null;
  if (!stages.some(s => s.id === form.stageId)) return null;
  const answers = {
    stageId: form.stageId,
    reinstatedOn: form.reinstatedOn,
    shownLapsedPeriod: preview.lapsedPeriod,
    rowVersion: preview.rowVersion,
  };
  switch (form.fee) {
    case 'PAID':
      return form.feeDate === '' ? null : { ...answers, fee: 'PAID', feeDate: form.feeDate };
    case 'NOT_PAID':
      return form.feeDate === '' || form.feeDateKind === ''
        ? null
        : { ...answers, fee: 'NOT_PAID', feeDate: form.feeDate, feeDateKind: form.feeDateKind };
    case 'NOT_APPLICABLE':
      return { ...answers, fee: 'NOT_APPLICABLE' };
    default:
      return null;
  }
}

/** What came of a reinstatement. `unknown`: no answer that says whether the right was reinstated. */
export type IpReinstateAnswer =
  | { outcome: 'done' }
  | { outcome: 'refused'; problem: IIpActionProblem }
  | { outcome: 'unknown'; problem: IIpActionProblem };

/** Whether the server itself says that it could not confirm the reinstatement. */
export function isNotConfirmed(problem: IIpActionProblem): boolean {
  return problem.code === IP_REINSTATEMENT_CODES.notConfirmed || problem.code === IP_SAVE_NOT_CONFIRMED;
}

/** Whether a failure leaves open if the request landed: no answer, a time-out, a server error without a code of ours, or
 * {@link isNotConfirmed}. */
function isLostAnswer(err: unknown, problem: IIpActionProblem): boolean {
  if (isNotConfirmed(problem)) return true;
  if (problem.code !== undefined) return false;
  // A request without a sign-in was never carried out.
  if (err instanceof IpRightActionError && isAuthFailure(err.thrown)) return false;
  return problem.status === 0 || isUncodedServerFailure(problem);
}

/** `POST /api/ip/rights/{id}/reinstate`. Never rejects for a failed request. */
export async function reinstateRight(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  rightId: string,
  request: IIpReinstateRequest
): Promise<IpReinstateAnswer> {
  const path = `/api/ip/rights/${rightPathId(rightId)}/reinstate`;
  try {
    await sendIpRequest(authenticatedFetch, bffBaseUrl, 'POST', path, request);
    return { outcome: 'done' };
  } catch (err) {
    const problem = problemOfThrown(err);
    return { outcome: isLostAnswer(err, problem) ? 'unknown' : 'refused', problem: plainProblem(problem) };
  }
}
