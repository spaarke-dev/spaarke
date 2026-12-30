/**
 * CommunicationTimelineApp — form-bound viewer for the shared
 * `<CommunicationTimeline/>` polling message timeline (task 060) on the OOB
 * `sprk_communication` / `sprk_communicationthread` forms (task 061, FR-11).
 *
 * Two host placements (ADR-006 — form-bound via placement, not a bound field;
 * mirrors `CommunicationMessageActions`):
 *   - `sprk_communicationthread` — the record IS the thread; render it directly.
 *   - `sprk_communication` — render the thread its `sprk_communicationthread`
 *     lookup (`_sprk_communicationthread_value`) points at.
 *
 * The shared `<CommunicationTimeline/>` component owns rendering the message
 * list, unread indicator, AND the compose/send box internally — it polls the
 * BFF thread-read + unread-count endpoints (task 050) and calls
 * `/api/communications/send` (task 051) on send, all via the injected
 * `authenticatedFetch`/`bffBaseUrl` (ADR-028). This host component's ONLY job
 * is resolving `threadId` from the placement + wiring auth and the attachment
 * handlers — no compose/send
 * logic lives here (unlike `CommunicationMessageActions`, which hosts
 * `<TimelineComposeBox/>` directly for its own dedicated compose accessory).
 *
 * Deferred wiring (R1 scope — task 061 spec §5, HARD RULE 5): the shared
 * component's `onQuoteIntoEmail` / `onSearchRecipients` / `associations`
 * props are NOT wired here. They require a host-owned dialog (email-quoting
 * target, recipient-directory search, entity-association stamping) that is
 * out of scope for this form-bound viewer — a future task adds that wiring.
 */

import * as React from 'react';
import { authenticatedFetch } from '@spaarke/auth';
import { CommunicationTimeline, type CommunicationTimelineProps, cleanGuid, getXrm } from '@spaarke/ui-components';
import { createXrmEmailComposeHandlers } from '@spaarke/ui-components/dist/components/EmailComposer';
import {
  usePublicFeatureFlag,
  MESSAGE_ATTACHMENTS_FEATURE_FLAG,
} from '@spaarke/ui-components/dist/services/publicFeatureFlags';
import { IInputs } from './generated/ManifestTypes';
import {
  usePcfAuthBootstrap,
  createHostContext,
  PcfShellFrame,
  resolveThreadId,
  resolveThreadIsPrivate,
  type IHostFormPage,
  type PcfShellNotice,
  readPcfManifestSettings,
} from '@spaarke/communication-components/logic/pcf-host';
import { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId } from '../../shared/utils/environmentVariables';

/** The environment-variable readers the shared auth bootstrap resolves its settings with. */
const PCF_ENV = { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId };
// getXrm is never passed as a value (the Xrm capability guard follows every getXrm value to its uses).
const getClientUrl = (): unknown => getXrm('clientUrl')?.Utility?.getGlobalContext().getClientUrl();

// React 16 type seam: the shared lib's .d.ts is emitted against newer React
// types, whose FC return type is incompatible with React 16's JSX element
// type. Cast at the boundary (same pattern as CommunicationMessageActions/
// CommunicationActions/RegardingResolver). Runtime is unaffected — the
// compiled module is identical.
const CommunicationTimelineR16 = CommunicationTimeline as unknown as React.ComponentType<CommunicationTimelineProps>;

const SPRK_COMMUNICATION = 'sprk_communication';
const POLL_INTERVAL_MS = 5000;

// Host-form readers (#2866). getXrm stays in this file, so the capability guard follows every use.
const hostPage = (): IHostFormPage | undefined => getXrm('page')?.Page as IHostFormPage | undefined;
const { getHostRecordId, getHostEntityName, getHostAttributeValue } = createHostContext({
  readEntityId: () => hostPage()?.data?.entity?.getId?.(),
  readEntityName: () => hostPage()?.data?.entity?.getEntityName?.(),
  readAttributeValue: name => hostPage()?.getAttribute?.(name)?.getValue?.(),
  cleanGuid,
});

export interface ICommunicationTimelineAppProps {
  context: ComponentFramework.Context<IInputs>;
  version: string;
}

export const CommunicationTimelineApp: React.FC<ICommunicationTimelineAppProps> = ({ context, version }) => {
  const { showVersionFooter, ...manifestAuth } = readPcfManifestSettings(context.parameters);

  const hostEntityName = React.useMemo(() => getHostEntityName(), []);
  const hostRecordId = React.useMemo(() => getHostRecordId(), []);
  const webApi = context.webAPI;

  // Record fields only apply to the sprk_communication placement (the thread
  // placement needs no record read — hostRecordId IS the target thread id).
  const [recordLoaded, setRecordLoaded] = React.useState(hostEntityName !== SPRK_COMMUNICATION);
  const [threadLookupId, setThreadLookupId] = React.useState<string | null>(null);

  // Bootstrap @spaarke/auth once (identical pattern to CommunicationMessageActions).
  const { authReady, authError, bffBaseUrl } = usePcfAuthBootstrap({
    controlLabel: 'The communication timeline is',
    webApi,
    ...manifestAuth,
    env: PCF_ENV,
    getClientUrl,
  });

  // Attach: the same upload and document-picker handlers the email composers get in PCFs.
  const composeHandlers = React.useMemo(
    () => createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl }),
    [bffBaseUrl]
  );
  // Gates attaching to a Message reply only (#4687); an email reply always could.
  const messageAttachmentsEnabled = usePublicFeatureFlag(bffBaseUrl, MESSAGE_ATTACHMENTS_FEATURE_FLAG);

  // Load the sprk_communication record's thread lookup when placed on that entity.
  React.useEffect(() => {
    if (hostEntityName !== SPRK_COMMUNICATION || !hostRecordId) return;
    let cancelled = false;
    void (async () => {
      try {
        // `_sprk_communicationthread_value` is the OData annotation for the
        // `sprk_communicationthread` lookup's GUID (verified as-built name —
        // see communicationTimelineApi.ts file header).
        const rec = await context.webAPI.retrieveRecord(
          SPRK_COMMUNICATION,
          hostRecordId,
          '?$select=_sprk_communicationthread_value'
        );
        if (cancelled) return;
        setThreadLookupId((rec._sprk_communicationthread_value as string | undefined) ?? null);
      } catch (err) {
        console.warn('[CommunicationTimeline] record retrieve failed:', err);
      } finally {
        if (!cancelled) setRecordLoaded(true);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [hostEntityName, hostRecordId, context.webAPI]);

  const threadId = React.useMemo(
    () => resolveThreadId(hostEntityName, hostRecordId, threadLookupId),
    [hostEntityName, hostRecordId, threadLookupId]
  );

  // "Internal Only" (task 068): a thread the host form says is Private locks the compose box's switch on.
  // Read from the already-loaded form, never from Dataverse; unknown -> unlocked (the BFF floor covers it).
  const threadIsPrivate = React.useMemo(
    () =>
      resolveThreadIsPrivate(
        hostEntityName,
        hostEntityName === 'sprk_communicationthread' ? getHostAttributeValue('sprk_privacystate') : undefined
      ),
    [hostEntityName]
  );

  // The frame (loading / error / unavailable notice, version footer) is shared with the other PCFs (#3096).
  let notice: PcfShellNotice | undefined;
  if (authError) {
    notice = { kind: 'error', message: authError };
  } else if (!authReady || (hostEntityName === SPRK_COMMUNICATION && !recordLoaded)) {
    notice = { kind: 'loading', label: 'Loading conversation…' };
  } else if (!threadId) {
    notice = {
      kind: 'info',
      message:
        'Timeline unavailable — place this control on the sprk_communicationthread form, or on a sprk_communication record with a thread.',
    };
  }

  return (
    <PcfShellFrame notice={notice} version={showVersionFooter ? version : undefined} fillContent>
      {threadId && (
        <CommunicationTimelineR16
          threadId={threadId}
          threadIsPrivate={threadIsPrivate}
          authenticatedFetch={authenticatedFetch}
          bffBaseUrl={bffBaseUrl}
          pollIntervalMs={POLL_INTERVAL_MS}
          onUploadLocalAttachment={composeHandlers.onUploadLocalAttachment}
          onLookupRecord={composeHandlers.onLookupRecord}
          messageAttachmentsEnabled={messageAttachmentsEnabled}
          // onQuoteIntoEmail / onSearchRecipients / associations intentionally
          // NOT wired — deferred to a host-owned dialog (out of R1 scope; see
          // file header + task 061 spec §5, HARD RULE 5).
        />
      )}
    </PcfShellFrame>
  );
};
