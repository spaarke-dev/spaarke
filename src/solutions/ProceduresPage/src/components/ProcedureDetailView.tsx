/**
 * One Procedure with its versions (ebilling-r1 task 196, design note 3.2 / 3.3).
 *
 * Loaded with `GET /api/finance/procedures/{id}` and loaded again after every write, so what the admin sees is what the server stored. A
 * 403 and a 404 on that load show the same "not available" state (uac-r2 condition 5). Write buttons show only once the load succeeded and
 * never after a 403 (`procedureControls` / `versionControls`). Every write is exactly one `ProcedureEndpoints` call; a failure goes
 * through `afterWriteFailure` and is never shown as success. Drafting: after the 202 the version shows "Drafting…", Publish stays
 * disabled, and the StatusUrl is polled until the drafted marker shows (`drafting.ts`). A Rate card Procedure also shows each version's
 * rates (`RateCardsPanel`, #4465): import, publish and delete draft, each one `RateCardImportEndpoints` call.
 */

import * as React from 'react';
import { Button, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowLeftRegular, ArrowClockwiseRegular } from '@fluentui/react-icons';
import { ConfirmModal, thinScrollbarStyle } from '@spaarke/ui-components';
import { NoticeBar, PageNotice, ProcedureStatusBadge } from './Notices';
import { ProcedureFormModal } from './ProcedureFormModal';
import { RateCardsPanel } from './RateCardsPanel';
import { PublishModal, RateImportModal, UploadModal, VersionDatesModal } from './VersionModals';
import { VersionsGrid, type VersionAction } from './VersionsGrid';
import {
  APPLIES_TO_LABEL,
  TYPE_LABEL,
  isEbillingDisabled,
  isNotAvailable,
  type ApiFailure,
  type ApiResult,
  type FieldError,
  type ProcedureApi,
  type ProcedureRetirePreview,
  type ProcedureVersionView,
  type ProcedureView,
  type RateCardView,
  type RateRowError,
  type RuleSetRead,
} from '../services/procedureApi';
import {
  NOT_AVAILABLE_TEXT,
  NOT_AVAILABLE_TITLE,
  NO_RATES_CHECK,
  RELOAD_LABEL,
  accessWhileStale,
  afterReload,
  afterWriteFailure,
  deleteRatesMessage,
  describeChanges,
  failedReloadNotice,
  overlapLine,
  procedureControls,
  publishRatesCheck,
  publishRatesMessage,
  publishResultNotice,
  rateCardName,
  ratesImportedNotice,
  retireVersionMessage,
  versionCreatedNotice,
  type DraftingState,
  type Notice,
  type PageAccess,
  type WriteFailureContext,
  type WriteKind,
} from '../services/procedureActions';
import {
  DRAFTING_DID_NOT_FINISH,
  DRAFTING_NOT_FINISHED,
  DRAFTING_PENDING,
  markersAfterReload,
  pollDrafting,
  resolveDraftingStates,
  versionsToWatch,
} from '../services/drafting';
import { createLatestGuard } from '../services/latestGuard';
import { downloadRateTemplate, openVersionFile, type FileActionDeps } from '../services/fileActions';
import { CONTACT_TABLE, FIRM_TABLE, type Lookups } from '../services/lookups';
import {
  buildDatesChange,
  buildNewVersionDates,
  buildUpdateRequest,
  formFromView,
  requestedWindow,
  scopeFieldsChanged,
  type DatesFormValues,
  type ProcedureFormValues,
} from '../services/procedureForm';

const useStyles = makeStyles({
  root: {
    display: 'flex', flexDirection: 'column', height: '100%', boxSizing: 'border-box', gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1,
    overflow: 'auto', ...thinScrollbarStyle,
  },
  header: { display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: tokens.spacingHorizontalS },
  title: { flexGrow: 1, minWidth: 0 },
  facts: {
    display: 'grid', gridTemplateColumns: 'max-content 1fr', columnGap: tokens.spacingHorizontalL, rowGap: tokens.spacingVerticalXS,
    margin: 0,
  },
  term: { color: tokens.colorNeutralForeground3 },
  def: { margin: 0, overflowWrap: 'anywhere', whiteSpace: 'pre-wrap' },
  section: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  sectionTitle: { flexGrow: 1 },
  centered: { display: 'flex', alignItems: 'center', justifyContent: 'center', height: '100%' },
  line: { display: 'block' },
});

type LoadState = { kind: 'loading' } | { kind: 'ok' } | { kind: 'notAvailable' } | { kind: 'failed'; failure: ApiFailure };

type Dialog =
  | { kind: 'none' }
  | { kind: 'edit' }
  | { kind: 'addVersion' }
  | { kind: 'changeDates'; version: ProcedureVersionView }
  | { kind: 'upload'; version: ProcedureVersionView }
  | { kind: 'publish'; version: ProcedureVersionView }
  | { kind: 'retireVersion'; version: ProcedureVersionView }
  | { kind: 'retire'; preview: ProcedureRetirePreview }
  | { kind: 'importRates'; version: ProcedureVersionView }
  | { kind: 'publishRates'; card: RateCardView }
  | { kind: 'deleteRates'; card: RateCardView };

export interface ProcedureDetailViewProps {
  api: ProcedureApi;
  lookups: Lookups;
  fileDeps: FileActionDeps;
  procedureId: string;
  access: PageAccess;
  /** A write was refused 403. */
  onReadOnly: () => void;
  /** 503 `ebilling.disabled`. */
  onDisabled: () => void;
  onBack: () => void;
  /** Opens Rule Review on the rule set; resolves false when it cannot be opened from this frame. */
  openRuleReview: (ruleSetId: string) => Promise<boolean>;
  /** A notice to show when the view opens (e.g. "Procedure created"). */
  initialNotice?: Notice | null;
  /** Test seam: the poll's clock. */
  sleep?: (ms: number) => Promise<void>;
}

const defaultSleep = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms));

export const ProcedureDetailView: React.FC<ProcedureDetailViewProps> = ({
  api, lookups, fileDeps, procedureId, access, onReadOnly, onDisabled, onBack, openRuleReview, initialNotice, sleep = defaultSleep,
}) => {
  const s = useStyles();
  const [view, setView] = React.useState<ProcedureView | null>(null);
  const [load, setLoad] = React.useState<LoadState>({ kind: 'loading' });
  const [notice, setNotice] = React.useState<Notice | null>(initialNotice ?? null);
  const [dialog, setDialog] = React.useState<Dialog>({ kind: 'none' });
  const [dialogNotice, setDialogNotice] = React.useState<Notice | null>(null);
  const [fieldErrors, setFieldErrors] = React.useState<FieldError[]>([]);
  const [rowErrors, setRowErrors] = React.useState<RateRowError[]>([]);
  // The dialog open now, for a template download that ends after its dialog was closed.
  const dialogKindRef = React.useRef<Dialog['kind']>('none');
  dialogKindRef.current = dialog.kind;
  const [busy, setBusy] = React.useState(false);
  const [drafting, setDrafting] = React.useState<Record<string, DraftingState>>({});
  // Mirror of `drafting`, so a reload can decide which pending runs need a poll (drafting.ts versionsToWatch).
  const draftingRef = React.useRef<Record<string, DraftingState>>({});
  const updateDrafting = React.useCallback((fn: (prev: Record<string, DraftingState>) => Record<string, DraftingState>) => {
    draftingRef.current = fn(draftingRef.current);
    setDrafting(draftingRef.current);
  }, []);
  // The versions whose drafting run this page started or watched in this session (resolveDraftingState: "did not finish" applies only to
  // them), and the versions a poll is watching now.
  const startedHere = React.useRef<Set<string>>(new Set());
  const polling = React.useRef<Set<string>>(new Set());
  // Starts a poll for a pending run (set each render below; a reload calls it for runs no poll is watching).
  const watchRef = React.useRef<(versionId: string, readMarker: () => Promise<ApiResult<RuleSetRead>>) => void>(() => undefined);
  const [names, setNames] = React.useState<Record<string, string>>({});
  const viewRef = React.useRef<ProcedureView | null>(null);
  const retryRef = React.useRef<(() => void) | null>(null);
  // The open dialog's retry, apart from the page's: a page notice must never resend what was started in a dialog and then cancelled (#4590).
  const dialogRetryRef = React.useRef<(() => void) | null>(null);
  // One ticket per reload: a reload that was overtaken by a later one is dropped (its state would overwrite the newer read).
  const reloadGuard = React.useRef(createLatestGuard());
  const mounted = React.useRef(true);
  // Read through a function after an await: TypeScript keeps a `mounted.current` check narrowed across the await, but the view can unmount
  // while it waits.
  const isMounted = (): boolean => mounted.current;

  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const applyView = React.useCallback((next: ProcedureView | null) => {
    viewRef.current = next;
    setView(next);
  }, []);

  /** GET /procedures/{id}; returns the view read, or null. Every write is followed by this. */
  const reload = React.useCallback(async (): Promise<ProcedureView | null> => {
    const ticket = reloadGuard.current.next();
    const result = await api.get(procedureId);
    if (!mounted.current) return null;
    // Overtaken by a later reload: that one decides what is shown. A read that succeeded is still returned for the caller's notice.
    if (!reloadGuard.current.isLatest(ticket)) return result.ok ? result.value : null;
    if (result.ok) {
      applyView(result.value);
      setLoad({ kind: 'ok' });
      // Each version's drafting state from the server's draftingInProgress, the marker, and what this page did (drafting.ts).
      const markers = await markersAfterReload(result.value, id => api.readRuleSet(id));
      if (isMounted() && reloadGuard.current.isLatest(ticket)) {
        updateDrafting(prev => resolveDraftingStates(result.value, markers, prev, startedHere.current));
        // A pending run no poll is watching (started elsewhere, or before this page opened): watch it, so "Drafting…" ends with the run.
        const ruleSetId = result.value.ruleSetId;
        if (ruleSetId) {
          for (const versionId of versionsToWatch(draftingRef.current, polling.current)) {
            watchRef.current(versionId, () => api.readRuleSet(ruleSetId));
          }
        }
      }
      return result.value;
    }
    const f = result.failure;
    if (isEbillingDisabled(f)) onDisabled();
    else if (isNotAvailable(f)) {
      applyView(null);
      setLoad({ kind: 'notAvailable' });
    } else setLoad({ kind: 'failed', failure: f });
    return null;
  }, [api, procedureId, applyView, onDisabled, updateDrafting]);

  React.useEffect(() => {
    applyView(null);
    setLoad({ kind: 'loading' });
    void reload();
  }, [reload, applyView]);

  // Names of the firm, issuer and contacts (the view returns ids only). A lookup that fails shows the id.
  React.useEffect(() => {
    if (!view) return;
    let cancelled = false;
    const firms = [view.firmId, view.issuedById].filter((x): x is string => !!x);
    const contacts = [view.externalContactId, view.internalContactId].filter((x): x is string => !!x);
    Promise.all([lookups.names(FIRM_TABLE, firms), lookups.names(CONTACT_TABLE, contacts)])
      .then(([a, b]) => {
        if (!cancelled) setNames({ ...a, ...b });
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [view, lookups]);

  const clearDialogAnswer = () => {
    dialogRetryRef.current = null;
    setDialogNotice(null);
    setFieldErrors([]);
    setRowErrors([]);
  };

  const closeDialog = () => {
    setDialog({ kind: 'none' });
    clearDialogAnswer();
  };

  /** One failed write: the decision of `afterWriteFailure`, then the reload and what changed. */
  const fail = async (kind: WriteKind, failure: ApiFailure, retry: (() => void) | null, context: WriteFailureContext = {}, extraLine?: (after: ProcedureView) => string | null) => {
    const decision = afterWriteFailure(kind, failure, context);
    if (decision.disabled) {
      onDisabled();
      return;
    }
    if (decision.readOnly) onReadOnly();
    const before = viewRef.current;
    let lines = decision.notice.lines;
    let reloaded = true;
    if (decision.reload) {
      const after = await reload();
      reloaded = after !== null;
      if (after) {
        const extra = extraLine?.(after);
        lines = [...lines, ...(extra ? [extra] : []), ...describeChanges(before, after)];
      }
    }
    if (!mounted.current) return;
    // A reload that failed must not be reported as done: the notice then says so and offers Reload, not a resend of the write.
    const shown: Notice = afterReload({ ...decision.notice, lines }, reloaded);
    const action = shown.retry ? (shown.retryLabel === RELOAD_LABEL ? () => void reload() : retry) : null;
    setFieldErrors(decision.fieldErrors);
    // Only the form dialogs show a notice; a confirmation (retire) closes and the notice shows on the page.
    const formDialog = dialog.kind === 'edit' || dialog.kind === 'addVersion' || dialog.kind === 'changeDates' || dialog.kind === 'upload' || dialog.kind === 'publish' || dialog.kind === 'importRates';
    if (decision.keepDialog && formDialog && !decision.readOnly) {
      dialogRetryRef.current = action;
      setDialogNotice(shown);
    } else {
      closeDialog();
      retryRef.current = action;
      setNotice(shown);
    }
  };

  const openRules = async () => {
    const ruleSetId = viewRef.current?.ruleSetId;
    if (!ruleSetId) return;
    const opened = await openRuleReview(ruleSetId).catch(() => false);
    if (!opened && mounted.current) {
      setNotice({ intent: 'warning', title: 'Rule Review could not be opened', lines: ['Open Rule Review from the Billing area and choose this Procedure\'s rule set.'] });
    }
  };

  // ── Writes (each is ONE ProcedureEndpoints call, then a reload) ────────────────────────────────────

  const saveProcedure = async (values: ProcedureFormValues) => {
    const original = viewRef.current;
    if (!original) return;
    const request = buildUpdateRequest(original, values);
    if (!request) {
      closeDialog();
      return;
    }
    setBusy(true);
    const result = await api.update(original.id, request);
    if (result.ok) {
      closeDialog();
      await reload();
      setNotice({ intent: 'success', title: 'Procedure saved', lines: [] });
    } else {
      await fail('update', result.failure, () => void saveProcedure(values), { scopeFieldsChanged: scopeFieldsChanged(request) });
    }
    if (mounted.current) setBusy(false);
  };

  const addVersion = async (values: DatesFormValues) => {
    setBusy(true);
    const result = await api.createVersion(procedureId, buildNewVersionDates(values));
    if (result.ok) {
      closeDialog();
      const after = await reload();
      setNotice(versionCreatedNotice(result.value, after));
    } else {
      await fail('createVersion', result.failure, () => void addVersion(values));
    }
    if (mounted.current) setBusy(false);
  };

  const changeDates = async (version: ProcedureVersionView, values: DatesFormValues) => {
    setBusy(true);
    const change = buildDatesChange(values);
    const result = await api.changeDates(procedureId, version.id, change);
    if (result.ok) {
      closeDialog();
      await reload();
      setNotice({ intent: 'success', title: `Dates of version ${version.versionNumber} saved`, lines: [] });
    } else {
      await fail('changeDates', result.failure, () => void changeDates(version, values), {}, after =>
        result.failure.errorCode === 'procedure.version_overlap' ? overlapLine(after, version.id, requestedWindow(version, change)) : null);
    }
    if (mounted.current) setBusy(false);
  };

  /** A new file makes the version draftable again (EB-D-214): forget this page's drafting state for it; the reload decides. */
  const forgetDrafting = (versionId: string) => {
    startedHere.current.delete(versionId);
    updateDrafting(prev => {
      const next = { ...prev };
      delete next[versionId];
      return next;
    });
  };

  const upload = async (version: ProcedureVersionView, file: File) => {
    setBusy(true);
    const result = await api.putFile(procedureId, version.id, file, file.name);
    if (result.ok) {
      closeDialog();
      forgetDrafting(version.id);
      await reload();
      setNotice({ intent: 'success', title: `Document stored on version ${version.versionNumber}`, lines: [file.name] });
    } else {
      await fail('uploadFile', result.failure, () => void upload(version, file));
    }
    if (mounted.current) setBusy(false);
  };

  /**
   * Polls one pending run (drafting.ts pollDrafting) until it is no longer pending, and says how it ended. At most one poll per version:
   * `polling` is set before the first await, so a reload during the poll does not start another.
   */
  const watchDrafting = async (versionId: string, readMarker: () => Promise<ApiResult<RuleSetRead>>) => {
    if (polling.current.has(versionId)) return;
    polling.current.add(versionId);
    startedHere.current.add(versionId);
    try {
      const outcome = await pollDrafting({
        versionId,
        readProcedure: () => api.get(procedureId),
        readMarker,
        sleep,
        now: () => Date.now(),
        isCancelled: () => !mounted.current,
      });
      if (!isMounted() || outcome.kind === 'cancelled') return;
      polling.current.delete(versionId);
      const number = viewRef.current?.versions.find(v => v.id === versionId)?.versionNumber;
      const label = number === undefined ? 'the version' : `version ${number}`;
      if (outcome.kind === 'drafted') {
        updateDrafting(prev => ({ ...prev, [versionId]: 'drafted' }));
        await reload();
        setNotice({
          intent: 'success',
          title: `Rules drafted for ${label}`,
          lines: ['Review them in Rule Review: accept or reject each rule, then publish the version here.'],
          openRules: true,
        });
        return;
      }
      if (outcome.kind === 'didNotFinish') {
        await reload();
        if (!isMounted()) return;
        updateDrafting(prev => ({ ...prev, [versionId]: 'didNotFinish' }));
        setNotice({ intent: 'warning', title: `Drafting did not finish for ${label}`, lines: [DRAFTING_DID_NOT_FINISH] });
        return;
      }
      updateDrafting(prev => ({ ...prev, [versionId]: 'notFinished' }));
      retryRef.current = () => void reload();
      setNotice({
        intent: 'warning',
        title: 'Drafting has not finished',
        lines: [DRAFTING_NOT_FINISHED],
        failure: outcome.kind === 'readRefused' ? outcome.failure : undefined,
        retry: true,
      });
    } finally {
      polling.current.delete(versionId);
    }
  };
  watchRef.current = (versionId, readMarker) => void watchDrafting(versionId, readMarker);

  const startDrafting = async (version: ProcedureVersionView) => {
    setBusy(true);
    const result = await api.draft(procedureId, version.id);
    if (mounted.current) setBusy(false);
    if (!result.ok) {
      await fail('draft', result.failure, () => void startDrafting(version));
      return;
    }
    const accepted = result.value;
    updateDrafting(prev => ({ ...prev, [version.id]: 'pending' }));
    setNotice({ intent: 'info', title: `Drafting started for version ${version.versionNumber}`, lines: [DRAFTING_PENDING] });
    await watchDrafting(version.id, () => api.readRuleSet(accepted.ruleSetId, accepted.statusUrl));
  };

  const publish = async (version: ProcedureVersionView, effectiveFrom: string | null) => {
    setBusy(true);
    const result = await api.publish(procedureId, version.id, effectiveFrom);
    if (result.ok) {
      closeDialog();
      const after = await reload();
      setNotice(publishResultNotice(result.value, after, viewRef.current?.type));
    } else {
      // Never a blind retry: an unknown outcome reloads and shows the state; Retry is offered only for a refusal made before anything
      // was written (a non-billing-admin 403), as afterWriteFailure decides.
      await fail('publish', result.failure, () => void publish(version, effectiveFrom));
    }
    if (mounted.current) setBusy(false);
  };

  const retireVersion = async (version: ProcedureVersionView) => {
    setBusy(true);
    const result = await api.retireVersion(procedureId, version.id);
    if (result.ok) {
      closeDialog();
      await reload();
      setNotice({ intent: 'success', title: `Version ${version.versionNumber} retired`, lines: [] });
    } else {
      await fail('retireVersion', result.failure, () => void retireVersion(version));
    }
    if (mounted.current) setBusy(false);
  };

  const askRetire = async () => {
    setBusy(true);
    const result = await api.retirePreview(procedureId);
    if (mounted.current) setBusy(false);
    if (result.ok) setDialog({ kind: 'retire', preview: result.value });
    else await fail('retirePreview', result.failure, () => void askRetire());
  };

  const retire = async () => {
    setBusy(true);
    const result = await api.retire(procedureId);
    if (result.ok) {
      closeDialog();
      await reload();
      const r = result.value;
      const lines = [`${r.rulesSwitchedOff} ${r.rulesSwitchedOff === 1 ? 'rule was' : 'rules were'} switched off.`];
      if (r.affectedText) lines.push(r.affectedText);
      setNotice(
        r.closeComplete
          ? { intent: 'success', title: 'Procedure retired', lines }
          : { intent: 'warning', title: 'Procedure retired; some findings are not closed yet', lines: [...lines, ...(r.message ? [r.message] : [])] }
      );
    } else {
      await fail('retire', result.failure, () => void retire());
    }
    if (mounted.current) setBusy(false);
  };

  // ── Rates (#4465) ──────────────────────────────────────────────────────────────────────────────────

  const importRates = async (version: ProcedureVersionView, name: string, file: File) => {
    setBusy(true);
    setRowErrors([]);
    const result = await api.importRateCard(version.id, name, file, file.name);
    if (result.ok) {
      closeDialog();
      // The workbook became the version's document.
      forgetDrafting(version.id);
      await reload();
      setNotice(ratesImportedNotice(result.value));
    } else {
      setRowErrors(result.failure.rowErrors);
      await fail('importRates', result.failure, () => void importRates(version, name, file));
    }
    if (mounted.current) setBusy(false);
  };

  const publishRates = async (card: RateCardView) => {
    setBusy(true);
    const result = await api.publishRateCard(card.id);
    if (result.ok) {
      closeDialog();
      await reload();
      setNotice({ intent: 'success', title: 'Rates published', lines: [`'${rateCardName(card)}' is published.`] });
    } else {
      await fail('publishRates', result.failure, () => void publishRates(card));
    }
    if (mounted.current) setBusy(false);
  };

  const deleteRates = async (card: RateCardView) => {
    setBusy(true);
    const result = await api.deleteRateCard(card.id);
    if (result.ok) {
      closeDialog();
      await reload();
      setNotice({ intent: 'success', title: 'Draft deleted', lines: [`'${rateCardName(card)}' was deleted.`] });
    } else {
      await fail('deleteRates', result.failure, () => void deleteRates(card));
    }
    if (mounted.current) setBusy(false);
  };

  const downloadTemplate = async () => {
    const result = await downloadRateTemplate(api, fileDeps);
    if (result.ok || !mounted.current) return;
    if (isEbillingDisabled(result.failure)) onDisabled();
    else {
      const show = dialogKindRef.current === 'importRates' ? setDialogNotice : setNotice;
      show({ intent: 'error', title: 'The template could not be downloaded', lines: [], failure: result.failure });
    }
  };

  const openRatesDialog = (next: Dialog) => {
    clearDialogAnswer();
    setDialog(next);
  };

  const onVersionAction = (action: VersionAction, version: ProcedureVersionView) => {
    setDialogNotice(null);
    setFieldErrors([]);
    switch (action) {
      case 'changeDates':
      case 'upload':
      case 'publish':
        setDialog({ kind: action, version });
        return;
      case 'retire':
        setDialog({ kind: 'retireVersion', version });
        return;
      case 'startDrafting':
        void startDrafting(version);
        return;
      case 'openRules':
        void openRules();
        return;
      case 'openFile':
        if (version.fileId) {
          void openVersionFile(version.fileId, fileDeps).then(r => {
            if (!r.ok && mounted.current) setNotice({ intent: 'error', title: 'The document could not be opened', lines: [r.message] });
          });
        }
        return;
    }
  };

  // ── Render ─────────────────────────────────────────────────────────────────────────────────────────

  const backButton = (
    <Button icon={<ArrowLeftRegular />} appearance="subtle" onClick={onBack} data-testid="detail-back">
      Procedures
    </Button>
  );

  if (load.kind === 'loading' && !view) {
    return (
      <div className={s.centered} data-testid="detail-loading">
        <Spinner label="Loading the Procedure" />
      </div>
    );
  }

  if (load.kind === 'notAvailable') {
    return (
      <PageNotice testId="procedure-not-available" title={NOT_AVAILABLE_TITLE} actions={backButton}>
        {NOT_AVAILABLE_TEXT}
      </PageNotice>
    );
  }

  if (!view) {
    const failure = load.kind === 'failed' ? load.failure : null;
    return (
      <div className={s.root}>
        <div className={s.header}>{backButton}</div>
        <NoticeBar
          notice={{ intent: 'error', title: 'The Procedure could not be loaded', lines: [], failure: failure ?? undefined, retry: true }}
          onRetry={() => void reload()}
        />
      </div>
    );
  }

  // A reload that failed while the Procedure is shown leaves data from before: stale until a reload succeeds, so no write is offered.
  const stale = load.kind === 'failed';
  const writeAccess = accessWhileStale(access, stale);
  const controls = procedureControls(writeAccess, view);
  // The form dialogs' Retry; the dialog submits what it holds now, dialogRetryAction (set by `fail` only when afterWriteFailure offers Retry).
  const dialogRetry = dialogRetryRef.current ? () => dialogRetryRef.current?.() : undefined;
  // The version as last read, not as it was when the dialog opened.
  const publishCheck =
    dialog.kind === 'publish' ? publishRatesCheck(view, view.versions.find(v => v.id === dialog.version.id) ?? dialog.version) : NO_RATES_CHECK;
  const nameOf = (id: string | null) => (id ? (names[id.toLowerCase()] ?? id) : '—');
  const fact = (term: string, value: React.ReactNode) => (
    <>
      <dt className={s.term}>{term}</dt>
      <dd className={s.def}>{value}</dd>
    </>
  );

  return (
    <div className={s.root} data-testid="procedure-detail">
      <div className={s.header}>
        {backButton}
        <Text as="h1" size={500} weight="semibold" className={s.title} truncate wrap={false}>
          {view.name}
        </Text>
        <ProcedureStatusBadge status={view.status} />
        <Button icon={<ArrowClockwiseRegular />} appearance="subtle" onClick={() => void reload()} aria-label="Reload the Procedure" data-testid="detail-reload" />
        {controls.edit && (
          <Button onClick={() => setDialog({ kind: 'edit' })} disabled={busy} data-testid="procedure-edit">
            Edit
          </Button>
        )}
        {controls.retire && (
          <Button onClick={() => void askRetire()} disabled={busy} data-testid="procedure-retire">
            Retire Procedure
          </Button>
        )}
      </div>

      {stale && <NoticeBar notice={failedReloadNotice(load.failure)} onRetry={() => void reload()} />}

      {notice && (
        <NoticeBar
          notice={notice}
          onDismiss={() => setNotice(null)}
          onOpenRules={view.ruleSetId ? () => void openRules() : undefined}
          onRetry={!busy && retryRef.current ? () => retryRef.current?.() : undefined}
        />
      )}

      <dl className={s.facts}>
        {fact('Type', TYPE_LABEL[view.type] ?? view.type)}
        {fact('Applies to', APPLIES_TO_LABEL[view.appliesTo] ?? view.appliesTo)}
        {fact('Firm', nameOf(view.firmId))}
        {fact('Firm-facing name', view.firmFacingName ?? '—')}
        {fact('Issued by', nameOf(view.issuedById))}
        {fact('External contact', nameOf(view.externalContactId))}
        {fact('Internal contact', nameOf(view.internalContactId))}
        {fact('Notes', view.notes ?? '—')}
      </dl>

      <div className={s.section}>
        <Text as="h2" size={400} weight="semibold" className={s.sectionTitle}>
          Versions
        </Text>
        {controls.addVersion && (
          <Button appearance="primary" onClick={() => setDialog({ kind: 'addVersion' })} disabled={busy} data-testid="version-add">
            Add version
          </Button>
        )}
      </div>
      <VersionsGrid view={view} access={writeAccess} drafting={drafting} busy={busy} onAction={onVersionAction} />

      {view.type === 'RateCard' && (
        <RateCardsPanel
          view={view}
          access={writeAccess}
          drafting={drafting}
          busy={busy}
          onImport={version => openRatesDialog({ kind: 'importRates', version })}
          onPublish={card => openRatesDialog({ kind: 'publishRates', card })}
          onDelete={card => openRatesDialog({ kind: 'deleteRates', card })}
        />
      )}

      <ProcedureFormModal
        open={dialog.kind === 'edit'}
        mode="edit"
        initial={formFromView(view)}
        initialNames={names}
        lookups={lookups}
        busy={busy}
        fieldErrors={fieldErrors}
        notice={dialogNotice}
        onRetry={dialogRetry}
        onClose={closeDialog}
        onSubmit={v => void saveProcedure(v)}
      />
      <VersionDatesModal
        open={dialog.kind === 'addVersion' || dialog.kind === 'changeDates'}
        mode={dialog.kind === 'changeDates' ? 'change' : 'add'}
        version={dialog.kind === 'changeDates' ? dialog.version : null}
        busy={busy}
        fieldErrors={fieldErrors}
        notice={dialogNotice}
        onRetry={dialogRetry}
        onClose={closeDialog}
        onSubmit={v => (dialog.kind === 'changeDates' ? void changeDates(dialog.version, v) : void addVersion(v))}
      />
      <UploadModal
        open={dialog.kind === 'upload'}
        version={dialog.kind === 'upload' ? dialog.version : null}
        busy={busy}
        notice={dialogNotice}
        onRetry={dialogRetry}
        onClose={closeDialog}
        onFileChosen={clearDialogAnswer}
        onUpload={f => dialog.kind === 'upload' && void upload(dialog.version, f)}
      />
      <RateImportModal
        open={dialog.kind === 'importRates'}
        version={dialog.kind === 'importRates' ? dialog.version : null}
        busy={busy}
        rowErrors={rowErrors}
        notice={dialogNotice}
        onRetry={dialogRetry}
        onClose={closeDialog}
        onFileChosen={clearDialogAnswer}
        onImport={(name, file) => dialog.kind === 'importRates' && void importRates(dialog.version, name, file)}
        onDownloadTemplate={() => void downloadTemplate()}
      />
      <PublishModal
        open={dialog.kind === 'publish'}
        rates={publishCheck}
        version={dialog.kind === 'publish' ? dialog.version : null}
        busy={busy}
        fieldErrors={fieldErrors}
        notice={dialogNotice}
        onRetry={dialogRetry}
        onClose={closeDialog}
        onPublish={d => dialog.kind === 'publish' && void publish(dialog.version, d)}
        onOpenRules={view.ruleSetId ? () => void openRules() : undefined}
      />
      <ConfirmModal
        open={dialog.kind === 'retireVersion'}
        title={dialog.kind === 'retireVersion' ? `Retire version ${dialog.version.versionNumber}` : 'Retire version'}
        message={
          dialog.kind === 'retireVersion' ? (
            <span data-testid="retire-version-message">
              {retireVersionMessage(dialog.version).map((line, i) => (
                <span key={i} className={s.line}>
                  {line}
                </span>
              ))}
            </span>
          ) : ''
        }
        confirmLabel="Retire version"
        destructive
        busy={busy}
        onClose={busy ? () => undefined : closeDialog}
        onConfirm={() => dialog.kind === 'retireVersion' && void retireVersion(dialog.version)}
      />
      <ConfirmModal
        open={dialog.kind === 'retire'}
        title="Retire Procedure"
        message={
          dialog.kind === 'retire' ? (
            <span data-testid="retire-preview">
              <span className={s.line}>{dialog.preview.warning}</span>
              {dialog.preview.affectedText && <span className={s.line}>{dialog.preview.affectedText}</span>}
            </span>
          ) : ''
        }
        confirmLabel="Retire Procedure"
        destructive
        busy={busy}
        onClose={busy ? () => undefined : closeDialog}
        onConfirm={() => void retire()}
      />
      <ConfirmModal
        open={dialog.kind === 'publishRates'}
        title="Publish rates"
        message={dialog.kind === 'publishRates' ? <span data-testid="publish-rates-message">{publishRatesMessage(dialog.card)}</span> : ''}
        confirmLabel="Publish rates"
        busy={busy}
        onClose={busy ? () => undefined : closeDialog}
        onConfirm={() => dialog.kind === 'publishRates' && void publishRates(dialog.card)}
      />
      <ConfirmModal
        open={dialog.kind === 'deleteRates'}
        title="Delete draft"
        message={dialog.kind === 'deleteRates' ? <span data-testid="delete-rates-message">{deleteRatesMessage(dialog.card)}</span> : ''}
        confirmLabel="Delete draft"
        destructive
        busy={busy}
        onClose={busy ? () => undefined : closeDialog}
        onConfirm={() => dialog.kind === 'deleteRates' && void deleteRates(dialog.card)}
      />
    </div>
  );
};
