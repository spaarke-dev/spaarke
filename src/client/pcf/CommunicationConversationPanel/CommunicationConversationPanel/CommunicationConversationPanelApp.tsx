/**
 * CommunicationConversationPanelApp — Surface 1 host (task 030 / FR-13).
 *
 * Resolves the host record's `(entityType, id)` straight from the Xrm page
 * context (the record IS the regarding target — NO second regarding mechanism,
 * NFR-06 / ADR-024), bootstraps `@spaarke/auth` (the ONLY fetch path, ADR-028),
 * reads the record's conversations through the shared `useRegardingPoll` hook (backs off when idle, pauses when hidden or under a modal),
 * and hands the bounded `buildPreviewModel` result to `<ConversationPreview/>`.
 * The header "Open" affordance opens `<ConversationModal/>`, which mounts the
 * shared `<ConversationWorkspace/>` record-filtered to this record.
 *
 * Mirrors the sibling `CommunicationTimelineRegardingApp`'s context/auth wiring;
 * the presentation (bounded preview + counter + modal launch) is this control's
 * own. Fluent v9 semantic tokens only (ADR-021).
 */

import * as React from 'react';
import { authenticatedFetch } from '@spaarke/auth';
import { useRegardingPoll, cleanGuid, type IRegardingReadResultDto, getXrm } from '@spaarke/ui-components';
import { IInputs } from './generated/ManifestTypes';
import {
  usePcfAuthBootstrap,
  createHostContext,
  PcfShellFrame,
  resolveRegardingContext,
  type IHostFormPage,
  type PcfShellNotice,
  readPcfManifestSettings,
} from '@spaarke/communication-components/logic/pcf-host';
import { buildPreviewModel } from './previewModel';
import { ConversationPreview } from './ConversationPreview';
import { ConversationModal } from './ConversationModal';
import { useConversationPanelOpenRequest } from './useConversationPanelOpenRequest';
import { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId } from '../../shared/utils/environmentVariables';

/** The environment-variable readers the shared auth bootstrap resolves its settings with. */
const PCF_ENV = { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId };
// getXrm is never passed as a value (the Xrm capability guard follows every getXrm value to its uses).
const getClientUrl = (): unknown => getXrm('clientUrl')?.Utility?.getGlobalContext().getClientUrl();

// Host-form readers (#2866). getXrm stays in this file, so the capability guard follows every use.
const hostPage = (): IHostFormPage | undefined => getXrm('page')?.Page as IHostFormPage | undefined;
const { getHostRecordId, getHostEntityName } = createHostContext({
  readEntityId: () => hostPage()?.data?.entity?.getId?.(),
  readEntityName: () => hostPage()?.data?.entity?.getEntityName?.(),
  cleanGuid,
});

/**
 * Round-7 item 11: detects the `sprk_openconversation=1` deep-link param the
 * CommunicationArrived notification appends, so clicking the MDA bell lands on the
 * record AND auto-opens this Messages modal (not a single message — far more
 * useful). The PCF runs in an iframe, so the record-form URL lives on the TOP
 * window; we read top → parent → self, each in its own try (cross-frame access can
 * throw). Best-effort: if the MDA stripped the param, this returns false and the
 * panel simply doesn't auto-open (graceful degradation — the click still landed on
 * the record).
 */
function shouldAutoOpenConversation(): boolean {
  const searches: (() => string | undefined)[] = [
    () => window.top?.location?.search,
    () => window.parent?.location?.search,
    () => window.location.search,
  ];
  for (const get of searches) {
    try {
      const search = get();
      if (search && new URLSearchParams(search).get('sprk_openconversation') === '1') return true;
    } catch {
      /* cross-frame access denied — try the next scope */
    }
  }
  return false;
}

/** OOB record open via the sanctioned Layout 1 (`Xrm.Navigation.navigateTo`, target 2, 85% × 85%). */
function openRecordViaXrm(entityType: string, id: string): void {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('navigation');
  try {
    void xrm?.Navigation?.navigateTo?.(
      { pageType: 'entityrecord', entityName: entityType, entityId: cleanGuid(id) },
      { target: 2, position: 1, width: { value: 85, unit: '%' }, height: { value: 85, unit: '%' } }
    );
  } catch {
    /* ignore — non-Xrm host (e.g. test harness) */
  }
}

export interface ICommunicationConversationPanelAppProps {
  context: ComponentFramework.Context<IInputs>;
  version: string;
}

export const CommunicationConversationPanelApp: React.FC<ICommunicationConversationPanelAppProps> = ({
  context,
  version,
}) => {
  const { showVersionFooter, ...manifestAuth } = readPcfManifestSettings(context.parameters);
  const title = (context.parameters.title?.raw ?? '').trim() || 'MESSAGES';

  const hostEntityName = React.useMemo(() => getHostEntityName(), []);
  const hostRecordId = React.useMemo(() => getHostRecordId(), []);
  const webApi = context.webAPI;
  const currentUserSystemUserId = React.useMemo(
    () => cleanGuid(context.userSettings?.userId ?? ''),
    [context.userSettings]
  );

  // Bootstrap @spaarke/auth once (identical pattern to the sibling control).
  const { authReady, authError, bffBaseUrl } = usePcfAuthBootstrap({
    controlLabel: 'The conversation panel is',
    webApi,
    ...manifestAuth,
    env: PCF_ENV,
    getClientUrl,
  });

  const regardingContext = React.useMemo(
    () => resolveRegardingContext(hostEntityName, hostRecordId),
    [hostEntityName, hostRecordId]
  );

  const [result, setResult] = React.useState<IRegardingReadResultDto | null>(null);
  const [readError, setReadError] = React.useState<string | null>(null);
  const [modalOpen, setModalOpen] = React.useState(false);
  // Round-8.4 item 8: which thread the modal opens ON. Undefined → default (most-recent) select; set when the user
  // double-clicks a specific message row in the compact preview.
  const [targetThreadId, setTargetThreadId] = React.useState<string | undefined>(undefined);

  const openModalDefault = React.useCallback(() => {
    setTargetThreadId(undefined);
    setModalOpen(true);
  }, []);
  const openModalOnThread = React.useCallback((threadId: string) => {
    setTargetThreadId(threadId);
    setModalOpen(true);
  }, []);

  // Round-7 item 11: auto-open the Messages modal once when arrived via the
  // notification deep-link (`sprk_openconversation=1`). The record IS the target
  // (the PCF is on the navigated-to form), so the param's presence alone is the
  // signal — no id match needed. Guarded so it fires at most once per mount (a
  // manual close must not be undone by a re-render).
  const autoOpenedRef = React.useRef(false);
  React.useEffect(() => {
    if (autoOpenedRef.current || !authReady || !regardingContext) return;
    if (shouldAutoOpenConversation()) {
      autoOpenedRef.current = true;
      setModalOpen(true);
    }
  }, [authReady, regardingContext]);

  // #2908: the communications grid on the same form asks for this modal ("+ New Message"). Taken only when the modal
  // can open (see useConversationPanelOpenRequest); a request taken while auth loads opens it once auth is ready.
  const openRequestHost = React.useMemo(
    () => (hostEntityName && hostRecordId ? { entityType: hostEntityName, id: hostRecordId } : undefined),
    [hostEntityName, hostRecordId]
  );
  const reportOpenRequestFailed = React.useCallback((reason: string) => {
    // The nearest frame that can open an alert (the typed XrmContext does not declare openAlertDialog).
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const xrm: any = getXrm((x: any) => typeof x.Navigation?.openAlertDialog === 'function');
    void xrm?.Navigation?.openAlertDialog?.({ title: 'Messages', text: `Messages could not be opened. ${reason}` });
  }, []);
  useConversationPanelOpenRequest({
    host: openRequestHost,
    canOpen: !!regardingContext && !authError,
    ready: authReady && !!regardingContext,
    failure: authError,
    onOpen: openModalDefault,
    onFailed: reportOpenRequestFailed,
  });

  // Session-local "New" affordance (UAT §A3): there is no persisted per-user
  // last-seen watermark for threads (documented KNOWN LIMITATION in
  // communicationThreadListApi.ts — getThreadUnreadCount needs a `since`
  // cursor this compact preview does not own). Rather than mis-label every
  // thread as "New" on every cold load (calling the unread endpoint with no
  // `since` returns the whole readable count, not a true delta) or inventing
  // a second persisted-watermark mechanism, this establishes an in-memory
  // baseline of each thread's message count on the FIRST successful read
  // after mount, then flags a thread "New" once its count grows past that
  // baseline (or a thread appears that wasn't in the baseline) — i.e. "new
  // since I started looking at this record's preview." Resets on remount;
  // never persisted. Deliberately local to this PCF, not a shared mechanism.
  const baselineThreadCountsRef = React.useRef<Record<string, number> | null>(null);
  const [newThreadIds, setNewThreadIds] = React.useState<ReadonlySet<string>>(() => new Set());

  React.useEffect(() => {
    if (!result) return;
    const currentCounts: Record<string, number> = {};
    for (const t of result.threads) currentCounts[t.threadId] = t.count;

    if (baselineThreadCountsRef.current === null) {
      baselineThreadCountsRef.current = currentCounts;
      return;
    }

    setNewThreadIds(prev => {
      let changed = false;
      const next = new Set(prev);
      for (const [threadId, count] of Object.entries(currentCounts)) {
        const baseline = baselineThreadCountsRef.current?.[threadId];
        if ((baseline === undefined || count > baseline) && !next.has(threadId)) {
          next.add(threadId);
          changed = true;
        }
      }
      return changed ? next : prev;
    });
  }, [result]);

  // Read the record's conversations through the shared poll: 5 s while the list changes, ~30 s when idle, none while the
  // tab is hidden, under a Dataverse dialog or while this panel's own conversation modal is open. The in-page modal is
  // passed as `paused`: its focus stays in this document, so the hook's dialog-frame signal cannot see it. The panel
  // renders from the raw read (`onResult`), so the mapped-groups callback is a no-op.
  const handlePollIdle = React.useCallback(() => undefined, []);
  const handlePollResult = React.useCallback((data: IRegardingReadResultDto) => {
    setResult(data);
    setReadError(null);
  }, []);
  const handlePollError = React.useCallback((err: unknown) => {
    setReadError(err instanceof Error ? err.message : 'Failed to load conversations.');
  }, []);
  useRegardingPoll({
    entityType: regardingContext?.entityType ?? '',
    id: regardingContext?.id ?? '',
    authenticatedFetch,
    bffBaseUrl,
    enabled: authReady && !!regardingContext,
    // Only while the modal is actually shown: it renders after the first read, so a modal asked for earlier (the
    // notification deep link, a grid request during auth, a failed first read) must not stop the read it waits for.
    paused: modalOpen && result !== null,
    onLoading: handlePollIdle,
    onGroups: handlePollIdle,
    onResult: handlePollResult,
    onError: handlePollError,
  });

  const previewModel = React.useMemo(() => (result ? buildPreviewModel(result) : null), [result]);
  const threadNames = React.useMemo<Record<string, string>>(() => {
    const map: Record<string, string> = {};
    for (const t of result?.threads ?? []) {
      if (t.name && t.name.trim().length > 0) map[t.threadId] = t.name;
    }
    return map;
  }, [result]);

  // Anti-pattern #5 (MODAL-DECISION-CRITERIA): close the Fluent v9 dialog BEFORE
  // launching the OOB navigateTo modal — never nest modals from different chrome
  // families.
  const handleOpenRecord = React.useCallback((entityType: string, id: string) => {
    setModalOpen(false);
    openRecordViaXrm(entityType, id);
  }, []);

  // The frame (loading / error / unavailable notice) is shared with the other PCFs (#3096). The preview draws its own
  // version text, so the frame gets none.
  let notice: PcfShellNotice | undefined;
  if (authError) {
    notice = { kind: 'error', message: authError };
  } else if (!regardingContext) {
    notice = {
      kind: 'info',
      message:
        'Conversation panel unavailable — place this control on a supported record form (Matter, Project, Invoice, Service Request, Work Assignment, Event, Budget, Analysis, Organization, Account, or Contact).',
    };
  } else if (!authReady) {
    notice = { kind: 'loading', label: 'Loading conversations…' };
  } else if (readError && !previewModel) {
    notice = { kind: 'error', message: readError };
  } else if (!previewModel) {
    notice = { kind: 'loading', label: 'Loading conversations…' };
  }

  return (
    <PcfShellFrame notice={notice}>
      {regardingContext && previewModel && (
        <>
          <ConversationPreview
            model={previewModel}
            version={version}
            showVersionFooter={showVersionFooter}
            title={title}
            newThreadIds={newThreadIds}
            onOpen={openModalDefault}
            onOpenThread={openModalOnThread}
          />
          {modalOpen && (
            <ConversationModal
              open={modalOpen}
              onClose={() => setModalOpen(false)}
              entityType={regardingContext.entityType}
              id={regardingContext.id}
              authenticatedFetch={authenticatedFetch}
              bffBaseUrl={bffBaseUrl}
              currentUserSystemUserId={currentUserSystemUserId}
              threadNames={threadNames}
              onOpenRecord={handleOpenRecord}
              initialThreadId={targetThreadId}
            />
          )}
        </>
      )}
    </PcfShellFrame>
  );
};
