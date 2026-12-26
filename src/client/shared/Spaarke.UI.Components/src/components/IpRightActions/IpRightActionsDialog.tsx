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
 * A right that is closed as lapsed (by the closed reason's code) has "Reinstate" as its first section instead of "Change stage"
 * (task 064 slice R2): reinstate it -> `POST /api/ip/rights/{id}/reinstate` (`useIpReinstatement.ts`, `ReinstateSection.tsx`), or
 * correct its closed reason, which is the stage change limited to another closing reason. The reinstatement is offered only when the
 * server's preview says that it is available (`canReinstate`); otherwise that right has the correction alone, under "Change stage".
 *
 * The BFF is the judge: a refusal (400/403/404/409/500) is shown verbatim (ProblemDetails title and detail) in the dialog's error
 * area and the dialog stays open; a 409 offers to reload the right. A success closes the dialog; the launcher refreshes the form
 * (`sprk_wizard_commands.js` `openIpRightActionsFromForm`, the wizards' convention).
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
  type IIpFilingTypeOption,
  type IIpOffice,
  type IIpParentOption,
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
  fetchIpRightStageChoices,
  keyFieldsProblem,
  problemOfThrown,
  readIpRightForActions,
  type IIpActionProblem,
  type IIpClosedReasonChoice,
  type IIpDatesForm,
  type IIpKeyFieldsForm,
  type IIpRightCurrent,
  type IIpStageChoice,
  type IIpStageForm,
} from './ipRightActionsService';
import { DatesSection, KeyFieldsSection, StageSection, type IIpList } from './IpRightActionsSections';
import { IP_LAPSED_REASON_CODE, IP_REINSTATEMENT_CODES, canReinstate, isLapsedRight } from './ipReinstatementService';
import { LapsedChoice, ReinstateSection, ReinstatementProblem, type IpLapsedChoice } from './ReinstateSection';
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
});

// ---------------------------------------------------------------------------
// A list that loads from a key and never shows an answer meant for another key
// ---------------------------------------------------------------------------

const NO_ITEMS: never[] = [];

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
  /** The right is closed as lapsed, and the server says that it can be reinstated. */
  reinstatable: boolean;
}

/**
 * Reads the right, its stages and the closed reasons, as the caller, and for a right closed as lapsed whether it can be reinstated.
 * Rejects only when the right cannot be read.
 */
async function loadRight(
  dataService: IDataService,
  id: string,
  askReinstatable: (id: string) => Promise<boolean>
): Promise<ILoaded> {
  const current = await readIpRightForActions(dataService, id);
  const [stages, reasons] = await Promise.allSettled([
    current.ipType === null ? Promise.resolve([]) : fetchIpRightStageChoices(dataService, current.ipType),
    fetchIpClosedReasonChoices(dataService),
  ]);
  const reasonRows = reasons.status === 'fulfilled' ? reasons.value : [];
  return {
    current,
    reinstatable: isLapsedRight(current, reasonRows) && (await askReinstatable(current.id)),
    stages: stages.status === 'fulfilled' ? stages.value : [],
    stagesError: stages.status === 'rejected' ? messageOf(stages.reason, 'The stages could not be loaded') : null,
    reasons: reasonRows,
    reasonsError:
      reasons.status === 'rejected' ? messageOf(reasons.reason, 'The closed reasons could not be loaded') : null,
  };
}

const NO_STAGES: IIpStageChoice[] = [];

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

  const [stageForm, setStageForm] = React.useState<IIpStageForm>({ stageId: '', closedReasonId: '' });
  const [datesForm, setDatesForm] = React.useState<IIpDatesForm>({
    sprk_filingdate: '',
    sprk_nationalphaseentrydate: '',
  });
  const [keysForm, setKeysForm] = React.useState<IIpKeyFieldsForm | null>(null);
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
      setDatesForm(currentDates(right));
      setKeysForm(currentKeyFields(right));
      setLapsedChoice(next.reinstatable ? 'reinstate' : 'correct');
      resetReinstatement();
    },
    [resetReinstatement]
  );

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

  // ── The body the current section would send (null = nothing to send) ───────────────────────────────────────────────
  const stageBody = current && loaded ? buildStageChange(current, stageForm, stageChoices) : null;
  const datesBody = current ? buildBaseDateChange(current, datesForm) : null;
  const keysBody = current && keysForm ? buildKeyFieldChange(current, keysForm) : null;
  const body = tab === 'stage' ? stageBody : tab === 'dates' ? datesBody : keysBody;

  const selectTab = React.useCallback((next: IpRightActionsTab) => {
    setTab(next);
    setProblem(null);
  }, []);

  const apply = React.useCallback(async () => {
    if (!current || busy) return;
    setBusy(true);
    setProblem(null);
    try {
      if (tab === 'stage' && stageBody) await changeIpRightStage(authenticatedFetch, bffBaseUrl, current.id, stageBody);
      else if (tab === 'dates' && datesBody)
        await changeIpRightBaseDates(authenticatedFetch, bffBaseUrl, current.id, datesBody);
      else if (tab === 'keys' && keysBody)
        await changeIpRightKeyFields(authenticatedFetch, bffBaseUrl, current.id, keysBody);
      else return;
    } catch (err) {
      setProblem(problemOfThrown(err));
      return;
    } finally {
      setBusy(false);
    }
    onChanged?.();
    onClose();
  }, [current, busy, tab, stageBody, datesBody, keysBody, authenticatedFetch, bffBaseUrl, onChanged, onClose]);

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
    // The right may have been reinstated: what is behind the dialog has to be read again.
    if (outcomeUnknown) onChanged?.();
    onClose();
  }, [busy, outcomeUnknown, onChanged, onClose]);

  // ── Body ────────────────────────────────────────────────────────────────────────────────────────────────────────────
  const errorArea = problem && (
    <MessageBar intent="error" className={styles.messageBar} role="alert">
      <MessageBarBody>
        <MessageBarTitle>{problem.title}</MessageBarTitle>
        {problem.detail}
        {problem.status === 409 && (
          <div>The right changed since this dialog read it. Reload to see its current values.</div>
        )}
      </MessageBarBody>
      {(problem.status === 409 || lapsedNow || (problem.code === 'ip_base_date_required' && tab === 'stage')) && (
        <MessageBarActions>
          {lapsedNow && <Button onClick={() => showReinstatement(lapsedNow)}>Reinstate this right</Button>}
          {problem.status === 409 && <Button onClick={reload}>Reload</Button>}
          {problem.code === 'ip_base_date_required' && tab === 'stage' && (
            <Button onClick={() => selectTab('dates')}>Set dates</Button>
          )}
        </MessageBarActions>
      )}
    </MessageBar>
  );

  let content: React.ReactNode;
  if (loadError) {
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
          // While it is not known whether the right was reinstated, its other values may be old.
          disabled={busy || reinstatement.lost !== null}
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
            disabled={busy || reinstatement.lost !== null}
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
            disabled={busy}
          />
        )}
        {tab === 'dates' && (
          <DatesSection
            current={current}
            form={datesForm}
            onChange={setDatesForm}
            problem={datesProblem(datesForm)}
            disabled={busy}
          />
        )}
        {tab === 'keys' && (
          <KeyFieldsSection
            current={current}
            offices={offices}
            filingTypes={filingTypes}
            parents={parents}
            form={keysForm}
            onChange={setKeysForm}
            problem={keyFieldsProblem(keysForm)}
            disabled={busy}
          />
        )}
      </>
    );
  }

  const applyDisabled = reinstating ? !reinstatement.canSubmit : !current || body === null;
  const applyLabel = tab === 'stage' && lapsed ? LAPSED_APPLY_LABELS[lapsedChoice] : APPLY_LABELS[tab];

  if (embedded) {
    if (!open) return null;
    return (
      <div className={styles.embeddedRoot} aria-label="Right actions">
        <div className={mergeClasses(styles.embeddedBody, styles.body)}>{content}</div>
        <div className={styles.footer}>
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
        </div>
      </div>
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
