/**
 * IpRightActionsDialog.tsx — the "Right actions" dialog of an IP right (spaarke-ip-module-r1, right-actions slice; owner
 * approval 2026-12-20).
 *
 * After create, a right's stage, base dates and key fields are fixed on every generic update path. This ONE dialog changes them
 * through their typed BFF routes, one section at a time:
 *
 *   - Change stage       -> `PATCH /api/ip/rights/{id}/stage`            (a closing stage asks for its closed reason)
 *   - Set dates          -> `PATCH /api/ip/rights/{id}/base-date`        (filing date, national-phase entry date: set or clear)
 *   - Change key fields  -> `PATCH /api/ip/sprk_ipright/{id}/key-fields` (office, filing type, parent, numbers, the four facts)
 *
 * A right on a PCT phase route has the filing date of its PCT application, and a validation or a unitary patent that of its European
 * patent: a date the person can read there is shown and not edited (Set dates), and shown as what a filing type or parent change brings
 * (Change key fields). In Set dates, a right that holds another date or none takes it only while "Save this as the filing date of this
 * right" is ticked, as it is at first. A filing type change after which the date comes from elsewhere (the right itself, a PCT application, a European
 * patent), on a right with a filing date, otherwise asks for the filing date for the new type; on a PCT phase route, and for a right
 * that is not in an active stage, it can also be left without one. A PCT application or European patent the person can't read is not
 * mentioned: the server's refusal is all they see.
 *
 * A right that is closed as lapsed (by the closed reason's code) has "Reinstate" as its first section instead of "Change stage"
 * (task 064 slice R2): reinstate it -> `POST /api/ip/rights/{id}/reinstate` (`useIpReinstatement.ts`, `ReinstateSection.tsx`), or
 * correct its closed reason, which is the stage change limited to another closing reason. The reinstatement is offered only when the
 * server's preview says that it is available (`canReinstate`); otherwise that right has the correction alone, under "Change stage".
 *
 * The BFF is the judge: a refusal (400/403/404/409/500) is shown verbatim (ProblemDetails title and detail) in the dialog's error
 * area and the dialog stays open; a 409 that says the right changed offers to reload it, and so does the refusal of a filing date that the
 * dialog showed as that of the PCT application or European patent. A change that got no answer may have been saved: the dialog says so and offers to reload.
 * So does a change after which the server did not settle the right's owner, in the server's words. A
 * success closes the dialog; the launcher refreshes the form (`sprk_wizard_commands.js` `openIpRightActionsFromForm`, the wizards'
 * convention). A key-field change that was saved with notices keeps the dialog open: it shows each message, verbatim, as a warning until
 * the person closes it.
 *
 * Two render modes, as the wizards: non-embedded inside `FormModal` (the `SprkModal` light-edit preset, ADR-050; the in-app
 * form-level host), and embedded (the code page under the platform dialog chrome): the same body and footer without an envelope.
 *
 * No write through `Xrm.WebApi` (ADR-002, FR-07): the data service is read only, and a test pins it.
 *
 * @see ipRightActionsService.ts, IpRightActionsSections.tsx, ipReinstatementService.ts
 */
import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Tab,
  TabList,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';

import { SprkModal } from '../SprkModal/SprkModal';
import { FormModal } from '../SprkModal/presets/FormModal';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import type { IDataService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { formatDateOnly } from '../../utils/dateLocal';
import {
  IP_LIFECYCLE,
  fetchIpAllowedParents,
  fetchIpFilingTypes,
  fetchIpOffices,
  IP_DATE_SOURCE_NAMES,
  readIpParentFilingDate,
  type IIpFilingTypeOption,
  type IIpOffice,
  type IIpParentOption,
  type IpFilingDateSource,
} from '../CreateIpRightWizard/ipRightService';
import {
  NO_RIGHT_NAMED,
  bareGuidOrEmpty,
  buildBaseDateChange,
  buildKeyFieldChange,
  buildStageChange,
  changeIpRightBaseDates,
  changeIpRightKeyFields,
  changeIpRightStage,
  currentDates,
  currentKeyFields,
  datesProblem,
  fetchIpClosedReasonChoices,
  fetchIpDateSourceTypes,
  fetchIpRightStageChoices,
  filingDateWithType,
  filingDateWithTypeProblem,
  keyFieldsProblem,
  dateParentAfterChange,
  problemOfThrown,
  readIpRightForActions,
  type IIpActionProblem,
  type IIpClosedReasonChoice,
  type IIpDatesForm,
  type IIpFollowedRight,
  type IpDateSourceTypes,
  type IIpKeyFieldsForm,
  type IIpRightCurrent,
  type IIpStageChoice,
  type IIpStageForm,
  type IpBaseDateColumn,
} from './ipRightActionsService';
import { DatesSection, KeyFieldsSection, StageSection, type IIpList } from './IpRightActionsSections';
import { IP_LAPSED_REASON_CODE, IP_REINSTATEMENT_CODES, canReinstate, isLapsedRight } from './ipReinstatementService';
import { LapsedChoice, ReinstateSection, ReinstatementProblem, type IpLapsedChoice } from './ReinstateSection';
import { FollowedRights } from './FollowedRights';
import { useIpReinstatement } from './useIpReinstatement';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface IIpRightActionsDialogProps {
  open: boolean;
  /** Called on Cancel, on ×, and after a change succeeds. */
  onClose: () => void;
  /** The right (a GUID; braces and case are normalised). Anything else, `''` included, shows that no right was named and sends nothing. */
  rightId: string;
  /** Reads only (the right, its stages, the closed reasons). Never written to. */
  dataService: IDataService;
  /** `@spaarke/auth`'s fetch (or any fetch with the same shape); a function, never a token (ADR-028). */
  authenticatedFetch: ResponseFetchFn;
  bffBaseUrl: string;
  /** The code page under platform dialog chrome: no envelope. */
  embedded?: boolean;
  /** The host's `--sprk-ui-scale`, forwarded to the modal (non-embedded only). */
  uiScale?: number;
  /** Called before `onClose` after a change succeeds, and when the dialog is closed while it is not known whether one did. */
  onChanged?: () => void;
}

export type IpRightActionsTab = 'stage' | 'dates' | 'keys';

const TAB_LABELS: Record<IpRightActionsTab, string> = {
  stage: 'Change stage',
  dates: 'Set dates',
  keys: 'Change key fields',
};
const APPLY_LABELS: Record<IpRightActionsTab, string> = {
  stage: 'Change stage',
  dates: 'Save dates',
  keys: 'Save key fields',
};
/** The first section's words for a right that is closed as lapsed and can be reinstated. */
const LAPSED_TAB_LABEL = 'Reinstate';
const LAPSED_APPLY_LABELS: Record<IpLapsedChoice, string> = { reinstate: 'Reinstate', correct: 'Save closed reason' };

// ---------------------------------------------------------------------------
// Styles (embedded mode mirrors WizardShell's embedded root and footer)
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  embeddedRoot: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1,
  },
  embeddedBody: {
    flex: '1 1 auto',
    overflowY: 'auto',
    ...thinScrollbarStyle,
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
  body: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL },
  heading: { color: tokens.colorNeutralForeground1, fontWeight: tokens.fontWeightSemibold },
  loading: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
  },
  messageBar: { flexShrink: 0 },
  closeSaved: { marginInlineStart: 'auto' },
});

// ---------------------------------------------------------------------------
// A list that loads from a key and never shows an answer meant for another key
// ---------------------------------------------------------------------------

const NO_ITEMS: never[] = [];
const NO_TYPES: IpDateSourceTypes = new Map();

function messageOf(err: unknown, what: string): string {
  const detail = err instanceof Error && err.message ? err.message : '';
  return detail ? `${what}: ${detail}` : `${what}.`;
}

function useKeyedList<T>(key: string | null, load: () => Promise<T[]>, what: string): IIpList<T> {
  const [state, setState] = React.useState<IIpList<T>>({ items: NO_ITEMS, loading: key !== null, error: null });
  const loadRef = React.useRef(load);
  loadRef.current = load;

  React.useEffect(() => {
    if (key === null) {
      setState({ items: NO_ITEMS, loading: false, error: null });
      return undefined;
    }
    let live = true;
    setState({ items: NO_ITEMS, loading: true, error: null });
    loadRef.current().then(
      items => {
        if (live) setState({ items, loading: false, error: null });
      },
      err => {
        if (live) setState({ items: NO_ITEMS, loading: false, error: messageOf(err, what) });
      }
    );
    return () => {
      live = false;
    };
  }, [key, what]);
  return state;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

interface ILoaded {
  current: IIpRightCurrent;
  stages: IIpStageChoice[];
  stagesError: string | null;
  reasons: IIpClosedReasonChoice[];
  reasonsError: string | null;
  /** The filing types whose rights take their filing date from the parent, and why they could not be read. */
  dateTypes: IpDateSourceTypes;
  dateTypesError: string | null;
  /** The filing date recorded on the right's PCT application or European patent, when the person can read it. */
  parentFilingDate: string | null;
  /** The right is closed as lapsed, and the server says that it can be reinstated. */
  reinstatable: boolean;
}

/**
 * Reads the right, its stages, the closed reasons and the filing types whose date comes from the parent, as the caller; for a right on
 * such a type the date of its PCT application or European patent, and for a right closed as lapsed whether it can be reinstated. Rejects
 * only when the right cannot be read.
 */
async function loadRight(
  dataService: IDataService,
  id: string,
  askReinstatable: (id: string) => Promise<boolean>
): Promise<ILoaded> {
  const current = await readIpRightForActions(dataService, id);
  const [stages, reasons, dateTypes] = await Promise.allSettled([
    current.ipType === null ? Promise.resolve([]) : fetchIpRightStageChoices(dataService, current.ipType),
    fetchIpClosedReasonChoices(dataService),
    fetchIpDateSourceTypes(dataService),
  ]);
  const sourceTypes = dateTypes.status === 'fulfilled' ? dateTypes.value : NO_TYPES;
  const dateSource = sourceTypes.get(current.filingType.id);
  const reasonRows = reasons.status === 'fulfilled' ? reasons.value : [];
  return {
    current,
    dateTypes: sourceTypes,
    dateTypesError:
      dateTypes.status === 'rejected'
        ? messageOf(dateTypes.reason, 'The routes of the filing types could not be loaded')
        : null,
    parentFilingDate: dateSource ? await readIpParentFilingDate(dataService, current.parent.id, dateSource) : null,
    reinstatable: isLapsedRight(current, reasonRows) && (await askReinstatable(current.id)),
    stages: stages.status === 'fulfilled' ? stages.value : [],
    stagesError: stages.status === 'rejected' ? messageOf(stages.reason, 'The stages could not be loaded') : null,
    reasons: reasonRows,
    reasonsError:
      reasons.status === 'rejected' ? messageOf(reasons.reason, 'The closed reasons could not be loaded') : null,
  };
}

const NO_STAGES: IIpStageChoice[] = [];

/** The 409 codes of the three routes that mean the right changed since it was read. Any other code is about the right as it is. */
const CHANGED_SINCE_READ = ['ip_change_conflict'];

/** The refusals of a filing date that is not the PCT application's, or not the European patent's. */
const NOT_THE_PARENT_DATE = ['ip_filing_date_not_pct', 'ip_filing_date_not_european'];

const IpRightActionsDialog: React.FC<IIpRightActionsDialogProps> = ({
  open,
  onClose,
  rightId,
  dataService,
  authenticatedFetch,
  bffBaseUrl,
  embedded,
  uiScale,
  onChanged,
}) => {
  const styles = useStyles();
  const [tab, setTab] = React.useState<IpRightActionsTab>('stage');
  const [loaded, setLoaded] = React.useState<ILoaded | null>(null);
  const [loadError, setLoadError] = React.useState<string | null>(null);
  const [loadCount, setLoadCount] = React.useState(0);
  const [busy, setBusy] = React.useState(false);
  const [problem, setProblem] = React.useState<IIpActionProblem | null>(null);
  /** The change that was sent last had the filing date that the dialog showed as the parent's. */
  const [sentParentDate, setSentParentDate] = React.useState(false);
  /** It is not known whether a change of this right was saved, so what is behind the dialog may be old. */
  const maybeSaved = React.useRef(false);
  /** What the server said about the saved change; while there is any, the dialog shows only that. */
  const [notices, setNotices] = React.useState<readonly string[]>(NO_ITEMS);
  /** What the rights that take this right's date hold after it was saved, as the server said; shown with the notices. */
  const [followed, setFollowed] = React.useState<readonly IIpFollowedRight[]>(NO_ITEMS);

  const [stageForm, setStageForm] = React.useState<IIpStageForm>({ stageId: '', closedReasonId: '' });
  const [datesForm, setDatesForm] = React.useState<IIpDatesForm>({
    sprk_filingdate: '',
    sprk_nationalphaseentrydate: '',
  });
  /** The unchanged dates to send again. */
  const [datesAgain, setDatesAgain] = React.useState<readonly IpBaseDateColumn[]>(NO_ITEMS);
  const [keysForm, setKeysForm] = React.useState<IIpKeyFieldsForm | null>(null);
  /** The filing date entered for a new filing type; `null` = no filing date yet. */
  const [typeFilingDate, setTypeFilingDate] = React.useState<string | null>('');
  const [lapsedChoice, setLapsedChoice] = React.useState<IpLapsedChoice>('reinstate');
  const reinstatement = useIpReinstatement({
    rightId: loaded?.current.id ?? '',
    stages: loaded?.stages ?? NO_STAGES,
    authenticatedFetch,
    bffBaseUrl,
  });
  const resetReinstatement = reinstatement.reset;
  // A ref: a host that passes a new fetch on each render must not make the right load again.
  const askRef = React.useRef<(id: string) => Promise<boolean>>(async () => false);
  askRef.current = id => canReinstate(authenticatedFetch, bffBaseUrl, id, formatDateOnly(new Date()));

  /** Shows a right as it was just read: every section starts from its values. */
  const show = React.useCallback(
    (next: ILoaded) => {
      const right = next.current;
      setLoaded(next);
      // A lapsed right's own reason is not offered as its correction, so none is chosen.
      setStageForm({
        stageId: right.stage.id,
        closedReasonId: isLapsedRight(right, next.reasons) ? '' : right.closedReason.id,
      });
      // The parent's date is the right's filing date: for a right that holds another one, saving it starts ticked (`DatesSection`).
      setDatesForm({
        ...currentDates(right),
        ...(next.parentFilingDate ? { sprk_filingdate: next.parentFilingDate } : {}),
      });
      setDatesAgain(NO_ITEMS);
      setKeysForm(currentKeyFields(right));
      setTypeFilingDate('');
      setLapsedChoice(next.reinstatable ? 'reinstate' : 'correct');
      resetReinstatement();
    },
    [resetReinstatement]
  );

  // Not in the effect below: a host that rebuilds its data service must not take the notices away.
  React.useEffect(() => {
    setNotices(NO_ITEMS);
    setFollowed(NO_ITEMS);
    // What the server said about one right is not about the next one.
    setProblem(null);
    setSentParentDate(false);
    maybeSaved.current = false;
  }, [open, rightId]);

  // ── Load the right, its stages and the closed reasons (as the caller); again after a 409 "Reload" ──────────────────────
  React.useEffect(() => {
    if (!open) return undefined;
    // uac-r2: the id goes into the PATCH paths, so only a GUID is accepted (a path-like id never reaches a URL).
    const id = bareGuidOrEmpty(rightId);
    if (!id) {
      setLoaded(null);
      setLoadError(NO_RIGHT_NAMED);
      return undefined;
    }
    // An object, not a `let`: the cleanup flips it while the reads below are awaited.
    const run = { live: true };
    setLoaded(null);
    setLoadError(null);
    void (async () => {
      let next: ILoaded;
      try {
        next = await loadRight(dataService, id, askRef.current);
      } catch (err) {
        if (run.live) setLoadError(messageOf(err, 'The right could not be read'));
        return;
      }
      if (run.live) show(next);
    })();
    return () => {
      run.live = false;
    };
  }, [open, rightId, dataService, loadCount, show]);

  const current = loaded?.current ?? null;

  // ── A right closed as lapsed: its first section reinstates it when that is available, or corrects its closed reason ─────
  const lapsed = current !== null && loaded !== null && isLapsedRight(current, loaded.reasons);
  const reinstatable = loaded?.reinstatable === true;
  const reinstating = reinstatable && tab === 'stage' && lapsedChoice === 'reinstate';
  const stageChoices = lapsed
    ? loaded.stages.filter(s => s.lifecycle === IP_LIFECYCLE.Closed)
    : (loaded?.stages ?? NO_STAGES);

  // The stage change was refused because the right is closed as lapsed: read it again, and offer the reinstatement when it is
  // and that is available.
  const [lapsedNow, setLapsedNow] = React.useState<ILoaded | null>(null);
  const refusedAsLapsed = problem?.code === IP_REINSTATEMENT_CODES.required;
  const currentId = current?.id ?? '';
  React.useEffect(() => {
    setLapsedNow(null);
    if (!refusedAsLapsed || !currentId) return undefined;
    let live = true;
    loadRight(dataService, currentId, askRef.current).then(
      next => {
        if (live && next.reinstatable) setLapsedNow(next);
      },
      // Not read: the refusal stays on screen without the offer.
      () => undefined
    );
    return () => {
      live = false;
    };
  }, [refusedAsLapsed, currentId, dataService]);

  // ── The BFF lookups for the key fields (the create wizard's lists) ─────────────────────────────────────────────────
  const ipType = current?.ipType ?? null;
  const offices = useKeyedList<IIpOffice>(
    ipType === null ? null : `offices:${ipType}`,
    () => fetchIpOffices(authenticatedFetch, bffBaseUrl, ipType as number),
    'The offices could not be loaded'
  );
  const officeCode = offices.items.find(o => o.id === keysForm?.sprk_officeid)?.code ?? null;
  const filingTypes = useKeyedList<IIpFilingTypeOption>(
    ipType === null || officeCode === null ? null : `filing-types:${ipType}:${officeCode}`,
    () => fetchIpFilingTypes(authenticatedFetch, bffBaseUrl, ipType as number, officeCode as string),
    'The filing types could not be loaded'
  );
  const filingType = filingTypes.items.find(f => f.id === keysForm?.sprk_filingtypeid);
  const familyId = current?.family.id ?? '';
  const parentOffice = filingType?.parentSameOffice ? (officeCode ?? undefined) : undefined;
  const parents = useKeyedList<IIpParentOption>(
    !filingType || filingType.parentRule === 'none' || !familyId
      ? null
      : `parents:${filingType.code}:${familyId}:${parentOffice ?? ''}`,
    () =>
      fetchIpAllowedParents(
        authenticatedFetch,
        bffBaseUrl,
        (filingType as IIpFilingTypeOption).code,
        familyId,
        parentOffice
      ),
    'The parent rights could not be loaded'
  );

  // ── The filing date a filing type or parent change brings, or asks for ─────────────────────────────────────────────
  const dateTypes = loaded?.dateTypes ?? NO_TYPES;
  const dateParentId = current && keysForm ? dateParentAfterChange(current, keysForm, dateTypes) : '';
  const newSource = keysForm ? dateTypes.get(keysForm.sprk_filingtypeid) : undefined;
  const parentDateKey = dateParentId && newSource ? `${newSource}|${dateParentId}` : null;
  const parentDateRead = useKeyedList<{ key: string; date: string | null }>(
    parentDateKey,
    async () => [
      {
        key: parentDateKey as string,
        date: await readIpParentFilingDate(dataService, dateParentId, newSource as IpFilingDateSource),
      },
    ],
    'The parent right could not be read'
  );
  // An answer for another parent, or for the other kind of source, is no answer for this one.
  const parentDate = parentDateRead.items.find(answer => answer.key === parentDateKey);
  const filingDateNeed =
    current && keysForm
      ? filingDateWithType(current, keysForm, dateTypes, {
          loading: parentDate === undefined,
          date: parentDate?.date ?? null,
        })
      : ({ kind: 'none' } as const);

  // ── The body the current section would send (null = nothing to send) ───────────────────────────────────────────────
  const stageBody = current && loaded ? buildStageChange(current, stageForm, stageChoices) : null;
  const datesBody = current ? buildBaseDateChange(current, datesForm, datesAgain) : null;
  const keysBody = current && keysForm ? buildKeyFieldChange(current, keysForm, filingDateNeed, typeFilingDate) : null;
  const body = tab === 'stage' ? stageBody : tab === 'dates' ? datesBody : keysBody;

  const selectTab = React.useCallback((next: IpRightActionsTab) => {
    setTab(next);
    setProblem(null);
  }, []);

  const apply = React.useCallback(async () => {
    if (!current || busy) return;
    setBusy(true);
    setProblem(null);
    setSentParentDate(tab === 'dates' && loaded?.parentFilingDate != null && datesBody?.sprk_filingdate != null);
    let said: string[] = [];
    let rights: IIpFollowedRight[] = [];
    try {
      if (tab === 'stage' && stageBody) await changeIpRightStage(authenticatedFetch, bffBaseUrl, current.id, stageBody);
      else if (tab === 'dates' && datesBody)
        ({ notices: said, rights } = await changeIpRightBaseDates(
          authenticatedFetch,
          bffBaseUrl,
          current.id,
          datesBody
        ));
      else if (tab === 'keys' && keysBody)
        said = await changeIpRightKeyFields(authenticatedFetch, bffBaseUrl, current.id, keysBody);
      else return;
    } catch (err) {
      const failed = problemOfThrown(err);
      if (failed.mayBeSaved) maybeSaved.current = true;
      setProblem(failed);
      return;
    } finally {
      setBusy(false);
    }
    maybeSaved.current = false;
    onChanged?.();
    if (said.length > 0 || rights.length > 0) {
      setNotices(said);
      setFollowed(rights);
    } else onClose();
  }, [current, loaded, busy, tab, stageBody, datesBody, keysBody, authenticatedFetch, bffBaseUrl, onChanged, onClose]);

  /** Sends a reinstatement (the form's, or the one whose answer was lost); its refusal is the reinstatement's own state. */
  const sendReinstatement = async (send: () => Promise<boolean>) => {
    if (busy) return;
    setBusy(true);
    let reinstated = false;
    try {
      reinstated = await send();
    } finally {
      setBusy(false);
    }
    if (!reinstated) return;
    onChanged?.();
    onClose();
  };
  const submit = () => void (reinstating ? sendReinstatement(reinstatement.submit) : apply());

  const showReinstatement = (next: ILoaded) => {
    setProblem(null);
    show(next);
  };

  const reload = React.useCallback(() => {
    setProblem(null);
    setLoadCount(n => n + 1);
  }, []);

  const outcomeUnknown = reinstatement.lost !== null;
  const guardedClose = React.useCallback(() => {
    if (busy) return;
    // The right may have been reinstated or changed: what is behind the dialog has to be read again.
    if (outcomeUnknown || maybeSaved.current) onChanged?.();
    onClose();
  }, [busy, outcomeUnknown, onChanged, onClose]);

  const staleRead = problem?.status === 409 && (!problem.code || CHANGED_SINCE_READ.includes(problem.code));
  const staleParentDate = sentParentDate && NOT_THE_PARENT_DATE.includes(problem?.code ?? '');
  // Until the right is read again nothing else can be sent, and the message stays: the values shown here may be old.
  const saveUnconfirmed = problem?.mayBeSaved === true;
  const canReload = staleRead || staleParentDate || saveUnconfirmed;
  const locked = busy || saveUnconfirmed;
  const dateSource = current ? (dateTypes.get(current.filingType.id) ?? null) : null;

  // ── Body ────────────────────────────────────────────────────────────────────────────────────────────────────────────
  const errorArea = problem && (
    <MessageBar intent="error" className={styles.messageBar} role="alert">
      <MessageBarBody>
        <MessageBarTitle>{problem.title}</MessageBarTitle>
        {problem.detail}
        {staleRead && <div>The right changed since this dialog read it. Reload to see its current values.</div>}
        {staleParentDate && dateSource && (
          <div>
            The filing date of {IP_DATE_SOURCE_NAMES[dateSource]} changed since this dialog read it. Reload to see its
            current date.
          </div>
        )}
      </MessageBarBody>
      {(canReload || lapsedNow || (problem.code === 'ip_base_date_required' && tab === 'stage')) && (
        <MessageBarActions>
          {lapsedNow && <Button onClick={() => showReinstatement(lapsedNow)}>Reinstate this right</Button>}
          {canReload && <Button onClick={reload}>Reload</Button>}
          {problem.code === 'ip_base_date_required' && tab === 'stage' && (
            <Button onClick={() => selectTab('dates')}>Set dates</Button>
          )}
        </MessageBarActions>
      )}
    </MessageBar>
  );

  const saved = notices.length > 0 || followed.length > 0;
  let content: React.ReactNode;
  if (saved) {
    content = (
      <>
        <Text className={styles.heading}>{current?.name || 'IP right'}</Text>
        <Text>The change was saved.</Text>
        {notices.map((message, i) => (
          <MessageBar key={i} intent="warning" layout="multiline" className={styles.messageBar} role="alert">
            <MessageBarBody>{message}</MessageBarBody>
          </MessageBar>
        ))}
        {followed.length > 0 && <FollowedRights rights={followed} dataService={dataService} />}
      </>
    );
  } else if (loadError) {
    content = (
      <MessageBar intent="error" className={styles.messageBar}>
        <MessageBarBody>{loadError}</MessageBarBody>
      </MessageBar>
    );
  } else if (!loaded || !current || !keysForm) {
    content = (
      <div className={styles.loading}>
        <Spinner size="tiny" />
        <span>Loading the right…</span>
      </div>
    );
  } else {
    content = (
      <>
        <Text className={styles.heading}>{current.name || 'IP right'}</Text>
        <TabList
          selectedValue={tab}
          onTabSelect={(_, data) => selectTab(data.value as IpRightActionsTab)}
          // While it is not known whether the right was reinstated or changed, its other values may be old.
          disabled={locked || reinstatement.lost !== null}
        >
          {(Object.keys(TAB_LABELS) as IpRightActionsTab[]).map(t => (
            <Tab key={t} value={t}>
              {t === 'stage' && reinstatable ? LAPSED_TAB_LABEL : TAB_LABELS[t]}
            </Tab>
          ))}
        </TabList>
        {reinstating ? (
          <ReinstatementProblem
            reinstatement={reinstatement}
            busy={busy}
            onRetry={() => void sendReinstatement(reinstatement.retry)}
            onReload={reload}
            onSetDates={() => selectTab('dates')}
          />
        ) : (
          errorArea
        )}
        {tab === 'stage' && reinstatable && (
          <LapsedChoice
            value={lapsedChoice}
            onChange={next => {
              setLapsedChoice(next);
              setProblem(null);
            }}
            disabled={locked || reinstatement.lost !== null}
          />
        )}
        {reinstating && (
          <ReinstateSection
            reinstatement={reinstatement}
            onReload={reload}
            stagesError={loaded.stagesError}
            disabled={busy || reinstatement.lost !== null}
          />
        )}
        {tab === 'stage' && !reinstating && (
          <StageSection
            current={current}
            stages={{ items: stageChoices, loading: false, error: loaded.stagesError }}
            reasons={{
              items: lapsed ? loaded.reasons.filter(r => r.code !== IP_LAPSED_REASON_CODE) : loaded.reasons,
              loading: false,
              error: loaded.reasonsError,
            }}
            form={stageForm}
            onChange={setStageForm}
            disabled={locked}
          />
        )}
        {tab === 'dates' && (
          <DatesSection
            current={current}
            form={datesForm}
            onChange={setDatesForm}
            again={datesAgain}
            onAgainChange={setDatesAgain}
            problem={datesProblem(datesForm)}
            disabled={locked}
            source={dateSource}
            dateTypesError={loaded.dateTypesError}
            parentFilingDate={loaded.parentFilingDate}
          />
        )}
        {tab === 'keys' && (
          <KeyFieldsSection
            current={current}
            offices={offices}
            filingTypes={filingTypes}
            parents={parents}
            form={keysForm}
            onChange={next => {
              // A date belongs to the filing type it was given for.
              if (next.sprk_filingtypeid !== keysForm.sprk_filingtypeid) setTypeFilingDate('');
              setKeysForm(next);
            }}
            problem={keyFieldsProblem(keysForm) ?? filingDateWithTypeProblem(filingDateNeed, typeFilingDate)}
            disabled={locked}
            dateTypesError={loaded.dateTypesError}
            filingDateNeed={filingDateNeed}
            filingDate={typeFilingDate}
            onFilingDateChange={setTypeFilingDate}
          />
        )}
      </>
    );
  }

  const applyDisabled = saveUnconfirmed || (reinstating ? !reinstatement.canSubmit : !current || body === null);
  const applyLabel = tab === 'stage' && lapsed ? LAPSED_APPLY_LABELS[lapsedChoice] : APPLY_LABELS[tab];

  const closeSaved = (
    <Button className={styles.closeSaved} appearance="primary" onClick={guardedClose}>
      Close
    </Button>
  );

  if (embedded) {
    if (!open) return null;
    return (
      <div className={styles.embeddedRoot} aria-label="Right actions">
        <div className={mergeClasses(styles.embeddedBody, styles.body)}>{content}</div>
        <div className={styles.footer}>
          {saved ? (
            closeSaved
          ) : (
            <>
              <Button appearance="secondary" onClick={guardedClose} disabled={busy}>
                Cancel
              </Button>
              <Button
                appearance="primary"
                onClick={submit}
                disabled={busy || applyDisabled}
                icon={busy ? <Spinner size="tiny" /> : undefined}
              >
                {applyLabel}
              </Button>
            </>
          )}
        </div>
      </div>
    );
  }

  if (saved) {
    return (
      <SprkModal
        open={open}
        onClose={guardedClose}
        title="Right actions"
        size="md"
        dismiss="explicit"
        uiScale={uiScale}
        footer={closeSaved}
      >
        <div className={styles.body}>{content}</div>
      </SprkModal>
    );
  }

  return (
    <FormModal
      open={open}
      onClose={guardedClose}
      onSubmit={submit}
      title="Right actions"
      submitLabel={applyLabel}
      submitDisabled={applyDisabled}
      busy={busy}
      uiScale={uiScale}
    >
      {content}
    </FormModal>
  );
};

export default IpRightActionsDialog;
export { IpRightActionsDialog };
