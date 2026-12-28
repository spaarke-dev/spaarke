/**
 * CommunicationMessageActionsApp — Compose / Send / Respond accessory for the Message channel,
 * on the OOB `sprk_communication` / `sprk_communicationthread` forms (task 062, FR-12).
 *
 * §11 Component Justification (NEW control, not an extension of `CommunicationActions`):
 * (1) Existing — `CommunicationActions` already implements Reply/Forward/Send/SaveDraft/
 *     Save-to-SharePoint for Email via `<SendEmailPage/>`, and explicitly renders a "read-only"
 *     notice for every non-Email channel (`isEmail` gate) — a hard product decision from email-r4,
 *     not an oversight. (2) Extension — technically possible, but would require replacing the
 *     entire action set (no drafts/forward/SPE-archive concepts exist for a chat message) AND the
 *     composer component itself (`<TimelineComposeBox/>`, not `<SendEmailPage/>`/`EmailComposer`'s
 *     reply/forward/draft modes) inside an already-large, shipped, production email control — net
 *     new code sharing almost nothing but the outer shell, adding branching risk to a live control.
 *     (3) Cost-of-doing-nothing — FR-12 (compose/send/respond for Message, no Code Page/FCC swap)
 *     fails without SOME accessory; a small dedicated control isolates the message-specific action
 *     set/composer cleanly while reusing the SAME composer sub-component (`<TimelineComposeBox/>`,
 *     task 060) and the SAME `@spaarke/auth` boundary pattern as `CommunicationActions`.
 *
 * Two host placements (ADR-006 — form-bound via placement, not a bound field; see manifest note):
 *   - `sprk_communicationthread` — "Compose" a fresh message directly into this thread.
 *   - `sprk_communication` (Message-typed only) — "Respond": replies into that message's thread
 *     (`sprk_communicationthread` lookup) with `inReplyToMessageId` = the current record id.
 * Both dispatch through the SAME `sendCommunication()` (task 051/062, `communicationType: 'message'`)
 * — no new send contract, no client-side ACS SDK (NFR-04).
 */

import * as React from 'react';
import { makeStyles, tokens, Text } from '@fluentui/react-components';
import { authenticatedFetch } from '@spaarke/auth';
import {
  TimelineComposeBox,
  sendCommunication,
  type ITimelineComposeBoxProps,
  type ITimelineSendPayload,
  cleanGuid,
  getXrm,
} from '@spaarke/ui-components';
import { createXrmEmailComposeHandlers } from '@spaarke/ui-components/dist/components/EmailComposer';
import {
  usePublicFeatureFlag,
  MESSAGE_ATTACHMENTS_FEATURE_FLAG,
} from '@spaarke/ui-components/dist/services/publicFeatureFlags';
import { IInputs } from './generated/ManifestTypes';
import {
  usePcfAuthBootstrap,
  createHostContext,
  PcfNotice,
  PcfShellFrame,
  PcfVersionText,
  type IHostFormPage,
  type PcfShellNotice,
  readPcfManifestSettings,
} from '@spaarke/communication-components/logic/pcf-host';
import {
  describeSendOutcome,
  resolveMessageTarget,
  resolveInternalOnlySeed,
  type IResolvedMessageTarget,
} from './hostContext';
import { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId } from '../../shared/utils/environmentVariables';

/** The environment-variable readers the shared auth bootstrap resolves its settings with. */
const PCF_ENV = { getMsalClientId, getBffApiAppId, getApiBaseUrl, getTenantId };
// getXrm is never passed as a value (the Xrm capability guard follows every getXrm value to its uses).
const getClientUrl = (): unknown => getXrm('clientUrl')?.Utility?.getGlobalContext().getClientUrl();

// React 16 type seam: the shared lib's .d.ts is emitted against React 19 types, whose FC return
// type is incompatible with React 16's JSX element type. Cast at the boundary (same pattern as
// CommunicationActions/RegardingResolver). Runtime is unaffected — the compiled module is identical.
const TimelineComposeBoxR16 = TimelineComposeBox as unknown as React.ComponentType<ITimelineComposeBoxProps>;

const SPRK_COMMUNICATION = 'sprk_communication';

// The loading / error / unavailable frame and the version text are shared with the other PCFs (#3096).
const useStyles = makeStyles({
  headerRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    paddingInline: tokens.spacingHorizontalM,
    paddingTop: tokens.spacingVerticalXS,
  },
});

// Host-form readers (#2866). getXrm stays in this file, so the capability guard follows every use.
const hostPage = (): IHostFormPage | undefined => getXrm('page')?.Page as IHostFormPage | undefined;
const { getHostRecordId, getHostEntityName, getHostAttributeValue } = createHostContext({
  readEntityId: () => hostPage()?.data?.entity?.getId?.(),
  readEntityName: () => hostPage()?.data?.entity?.getEntityName?.(),
  readAttributeValue: name => hostPage()?.getAttribute?.(name)?.getValue?.(),
  cleanGuid,
});

async function refreshHostForm(): Promise<void> {
  // Shared cross-frame walker (task 081 / C-8).
  // `any` view: typed XrmContext does not declare the members used below.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const xrm = getXrm('page') as any;
  try {
    const refresh = xrm?.Page?.data?.refresh;
    if (typeof refresh === 'function') {
      const r = refresh.call(xrm.Page.data, false);
      if (r && typeof r.then === 'function') await r;
    }
  } catch (err) {
    console.warn('[CommunicationMessageActions] form refresh failed:', err);
  }
}

export interface ICommunicationMessageActionsAppProps {
  context: ComponentFramework.Context<IInputs>;
  readOnly: boolean;
  version: string;
}

export const CommunicationMessageActionsApp: React.FC<ICommunicationMessageActionsAppProps> = ({
  context,
  readOnly,
  version,
}) => {
  const s = useStyles();

  const { showVersionFooter, ...manifestAuth } = readPcfManifestSettings(context.parameters);

  const hostEntityName = React.useMemo(() => getHostEntityName(), []);
  // A new record has no id until it is saved, so read it again on each render until there is one, then keep it.
  const hostRecordIdRef = React.useRef<string | undefined>(undefined);
  if (!hostRecordIdRef.current) hostRecordIdRef.current = getHostRecordId();
  const hostRecordId = hostRecordIdRef.current;
  const webApi = context.webAPI;

  const [status, setStatus] = React.useState<ReturnType<typeof describeSendOutcome> | null>(null);
  const [isSending, setIsSending] = React.useState(false);

  // Record fields only apply to the sprk_communication placement (the thread placement needs no
  // record read — hostRecordId IS the target thread id).
  const [recordLoaded, setRecordLoaded] = React.useState(hostEntityName !== SPRK_COMMUNICATION);
  const [communicationType, setCommunicationType] = React.useState<number | null>(null);
  const [threadLookupId, setThreadLookupId] = React.useState<string | null>(null);
  const [fromEmail, setFromEmail] = React.useState<string | undefined>(undefined);
  // The source message's `sprk_isinternalonly` (respond placement) - selected by the SAME record read as the
  // channel + thread lookup above, not a new read. Starts the "Internal Only" switch on (task 068).
  const [sourceIsInternalOnly, setSourceIsInternalOnly] = React.useState(false);

  // Bootstrap @spaarke/auth once (identical pattern to CommunicationActions).
  const { authReady, authError, bffBaseUrl } = usePcfAuthBootstrap({
    controlLabel: 'Message actions are',
    webApi,
    ...manifestAuth,
    env: PCF_ENV,
    getClientUrl,
  });

  // Attach: the upload and document-picker handlers the email composer gets in PCFs, passed only once the BFF reports
  // `messageAttachments: true` on its anonymous `GET /api/config` (absent, failed or not yet loaded: no attach control).
  const composeHandlers = React.useMemo(
    () => createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl }),
    [bffBaseUrl]
  );
  const attachmentsEnabled = usePublicFeatureFlag(bffBaseUrl, MESSAGE_ATTACHMENTS_FEATURE_FLAG);

  // Load the sprk_communication record's channel + thread lookup when placed on that entity.
  React.useEffect(() => {
    if (hostEntityName !== SPRK_COMMUNICATION || !hostRecordId) return;
    let cancelled = false;
    void (async () => {
      try {
        // `_sprk_communicationthread_value` is the OData annotation for the `sprk_communicationthread`
        // lookup's GUID (verified as-built name — see communicationTimelineApi.ts file header).
        const rec = await context.webAPI.retrieveRecord(
          SPRK_COMMUNICATION,
          hostRecordId,
          '?$select=sprk_communicationtype,sprk_from,sprk_isinternalonly,_sprk_communicationthread_value'
        );
        if (cancelled) return;
        // context.webAPI.retrieveRecord returns option-set columns as a raw number (no {Value} wrapper —
        // that shape only applies to Xrm.WebApi.execute/FetchXML annotations, not this API).
        const typeValue =
          typeof rec.sprk_communicationtype === 'number' ? (rec.sprk_communicationtype as number) : null;
        setCommunicationType(typeValue);
        setThreadLookupId((rec._sprk_communicationthread_value as string | undefined) ?? null);
        setFromEmail((rec.sprk_from as string | undefined) ?? undefined);
        setSourceIsInternalOnly(rec.sprk_isinternalonly === true);
      } catch (err) {
        console.warn('[CommunicationMessageActions] record retrieve failed:', err);
      } finally {
        if (!cancelled) setRecordLoaded(true);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [hostEntityName, hostRecordId, context.webAPI]);

  const target: IResolvedMessageTarget = React.useMemo(
    () => resolveMessageTarget(hostEntityName, hostRecordId, communicationType, threadLookupId),
    [hostEntityName, hostRecordId, communicationType, threadLookupId]
  );

  // "Internal Only" switch seed (task 068): thread placement -> locked on when the thread form says Private;
  // respond placement -> starts on when the source message is internal-only. Nothing else is read.
  const internalOnlySeed = React.useMemo(
    () =>
      resolveInternalOnlySeed(
        target.mode,
        sourceIsInternalOnly,
        target.mode === 'thread' ? getHostAttributeValue('sprk_privacystate') : undefined
      ),
    [target.mode, sourceIsInternalOnly]
  );
  const composePrefill = React.useMemo(
    () => (internalOnlySeed.startInternalOnly ? { isInternalOnly: true } : undefined),
    [internalOnlySeed.startInternalOnly]
  );

  // Errors are surfaced by TimelineComposeBox's OWN inline error text (it catches whatever this
  // callback rethrows) — mirrors CommunicationTimeline.tsx's own handleSend (task 060), which
  // rethrows for the same reason rather than duplicating a second error banner here.
  const handleSend = React.useCallback(
    async (payload: ITimelineSendPayload) => {
      setIsSending(true);
      setStatus(null);
      try {
        const result = await sendCommunication(
          {
            to: payload.to,
            cc: payload.cc,
            bcc: payload.bcc,
            subject: payload.subject,
            body: payload.body,
            bodyFormat: payload.bodyFormat === 'PlainText' ? 'text' : 'html',
            attachmentDocumentIds: payload.attachmentDocumentIds,
            isInternalOnly: payload.isInternalOnly,
            communicationType: 'message',
            threadId: target.threadId,
            inReplyToMessageId: target.inReplyToMessageId,
          },
          { authenticatedFetch, bffBaseUrl }
        );
        setStatus(describeSendOutcome(target.mode, result));
        await refreshHostForm();
        // The box keeps the files this names as not attached; the notice above tells the user which ones.
        return result;
      } finally {
        setIsSending(false);
      }
    },
    [target.threadId, target.inReplyToMessageId, target.mode, bffBaseUrl]
  );

  // Nothing to respond to (#4767): users open emails on the same form as Messages, and a new record is not a message yet.
  // Before the notices: a sign-in error of a control that has nothing to offer here would only distract.
  if (target.mode === 'notMessage' || (hostEntityName === SPRK_COMMUNICATION && !hostRecordId)) return null;

  let notice: PcfShellNotice | undefined;
  if (authError) {
    notice = { kind: 'error', message: authError };
  } else if (!authReady || (hostEntityName === SPRK_COMMUNICATION && !recordLoaded)) {
    notice = { kind: 'loading', label: 'Preparing message actions…' };
  } else if (target.mode === 'unsupported' && hostEntityName === SPRK_COMMUNICATION) {
    notice = {
      kind: 'error',
      message:
        'Message actions are unavailable because the type of this communication is not known. Try refreshing the page.',
    };
  } else if (target.mode === 'unsupported') {
    notice = {
      kind: 'info',
      message:
        'Message actions are unavailable — place this control on the sprk_communicationthread form, or on a Message-typed sprk_communication record.',
    };
  }

  return (
    <PcfShellFrame notice={notice}>
      <div className={s.headerRow}>
        <Text weight="semibold" size={200}>
          {target.mode === 'respond' ? 'Respond' : 'Compose message'}
        </Text>
        {showVersionFooter && <PcfVersionText version={version} />}
      </div>

      {status && <PcfNotice notice={status} />}

      <TimelineComposeBoxR16
        defaultTo={fromEmail ? [fromEmail] : undefined}
        prefill={composePrefill}
        threadIsPrivate={internalOnlySeed.threadIsPrivate}
        isSending={isSending}
        onSend={handleSend}
        disabled={readOnly}
        // Only the thread's audience can read a message posted into it (#4522), so naming recipients would mislead.
        hideRecipients={!!target.threadId}
        onUploadLocalAttachment={attachmentsEnabled ? composeHandlers.onUploadLocalAttachment : undefined}
        onLookupRecord={attachmentsEnabled ? composeHandlers.onLookupRecord : undefined}
        allowEmptyBodyWithAttachments
        discardUploadsAfterSend
        hostShowsNotAttached
      />
    </PcfShellFrame>
  );
};
