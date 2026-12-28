/**
 * TimelineComposeBox.tsx
 *
 * The timeline's compose/send box (task 060, FR-10, §11). REUSES
 * `<EmailComposer/>`'s `RecipientField` / `BodyEditor` sub-components rather
 * than re-implementing recipient normalization or rich-text/plain-text
 * authoring.
 *
 * State is local `useState` (not a `useReducer` engine like `<EmailComposer/>`)
 * — this box is a small, single-purpose reply form, not a multi-mode
 * compose/view/reply/forward/draft engine; a full reducer would be scope
 * creep here (root CLAUDE.md §11).
 *
 * Attachments run the pipeline the conversation compose bar runs
 * (`useAttachmentDraft`): a picked file is uploaded by the host and only its
 * document id is sent, so a host that wires no attach handler gets no attach
 * control at all (#3931 — files used to be accepted here and silently dropped).
 *
 * Task 060 (FR-10) — Subject + structured To/Cc/Bcc. Subject is now a
 * required field (mirrors `<EmailComposer/>`'s own `Field label="Subject"
 * required`) so this form can never hand the send path an empty subject that
 * falls back to the server default "(No Subject)"
 * (`CommunicationService.cs`/`ThreadResolver.cs`). Cc/Bcc reuse `RecipientField`
 * exactly like `<EmailComposer/>` renders them (always visible, not
 * collapsible — one canonical recipient-input layout, not a second one).
 * Resolved recipients (directory match via `onSearchRecipients`) carry
 * `IRecipient.entityType` ('contact'/'systemuser') through to the caller;
 * free-text (unresolved) recipients are still accepted — the participant
 * index (task 050) resolves each address server-side via
 * `QueryContactByEmailAsync`, so sending the exact directory-resolved email
 * (rather than a hand-typed one that may not match) is what lets a resolved
 * pick land as a typed junction row instead of an unresolved-address row.
 */
import * as React from 'react';
import { Button, Field, Input, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import { RecipientField, BodyEditor, InternalOnlySwitch, toPlainText } from '../../EmailComposer';
import { AttachmentDraftSection } from '../../EmailComposer/subcomponents/AttachmentDraftSection';
import { describeNotAttached, useAttachmentDraft, type INotAttachedFile } from '../../EmailComposer/useAttachmentDraft';
import { SendCommunicationError, type IAttachmentNotAttached } from '../../../services/communicationApi';
import type { IRecipient, IPickedRecord, IUploadedLocalAttachment, EmailComposerBodyFormat } from '../../EmailComposer';
import type { ILookupItem } from '../../../types/LookupTypes';
import type { CommunicationTimelinePrefill } from '../CommunicationTimeline.types';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ITimelineSendPayload {
  /** To recipient emails; empty when the box hides its recipients (`hideRecipients`). */
  to: string[];
  /** Cc recipient emails (task 060, FR-10). Omitted/undefined when empty — mirrors `sendCommunication()`'s optional `cc`. */
  cc?: string[];
  /** Bcc recipient emails (task 060, FR-10). Omitted/undefined when empty — mirrors `sendCommunication()`'s optional `bcc`. */
  bcc?: string[];
  /**
   * Subject/topic (task 060, FR-10) — required (never empty at this point;
   * `handleSend` blocks the call otherwise). Populates `sprk_subject` and
   * drives the server-derived `sprk_name` ("Message: {subject}"/"Email:
   * {subject}") — the meaningful name source for CC-1 thread naming.
   */
  subject: string;
  body: string;
  bodyFormat: EmailComposerBodyFormat;
  attachmentDocumentIds: string[];
  /**
   * "Internal Only" switch (task 068; owner 2026-10-14) - always an explicit boolean, never omitted. `true` when
   * the user switched it on, or when the host marked the target thread Private (`threadIsPrivate`).
   */
  isInternalOnly: boolean;
}

/** What a host's `onSend` may report back about a message that was sent. */
export interface ITimelineSendResult {
  /** The files the message was sent without: they stay in the box, marked, so the user can send them again. */
  attachmentsNotAttached?: IAttachmentNotAttached[];
}

export interface ITimelineComposeBoxProps {
  /** Reply-to seed (e.g. the thread's most recent sender), overridden by `prefill.to` when present. */
  defaultTo?: string[];
  /** Prop-driven prefill (task 063 quoting seam) — updates the live draft without re-mounting. */
  prefill?: CommunicationTimelinePrefill;
  isSending: boolean;
  /** Sends the message. Rejects when it was not sent (the box then keeps everything and shows the reason). */
  onSend: (payload: ITimelineSendPayload) => Promise<ITimelineSendResult | void>;
  onSearchRecipients?: (query: string) => Promise<ILookupItem[]>;
  disabled?: boolean;
  /**
   * The target thread is KNOWN to be Private: the "Internal Only" switch shows on and disabled, and every send
   * carries `isInternalOnly: true`. Pass it only when the host already holds the thread's privacy (the BFF floor,
   * task 065, covers a Private/unknown thread regardless) - never read it from Dataverse just for this.
   */
  threadIsPrivate?: boolean;
  /**
   * The message goes into a conversation, whose audience alone decides who can read it (#4522): To/Cc/Bcc are replaced
   * by a line saying so, none is required, and the payload carries no recipients. Default: the fields show.
   */
  hideRecipients?: boolean;
  /**
   * Attach files from the user's computer (the contract of `ConversationViewProps.onUploadLocalAttachment`). Absent: the
   * option is not offered; with neither this nor `onLookupRecord` there is no attach control.
   */
  onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>;
  /** Attach an existing Spaarke document (the contract of `ConversationViewProps.onLookupRecord`). Absent: not offered. */
  onLookupRecord?: (entityType: string) => Promise<IPickedRecord | null>;
  /**
   * Allow a message with no text when it carries at least one ready file. Only for a host that sends Messages: the
   * server refuses an email without a body.
   */
  allowEmptyBodyWithAttachments?: boolean;
  /**
   * Remove a local file's temporary upload once it is attached. Only for a host that sends Messages, whose files the
   * server copies: a sent email names the uploaded document itself, so by default it is kept.
   */
  discardUploadsAfterSend?: boolean;
  /** The host itself tells the user which files were not attached: the box then only marks them in its list. */
  hostShowsNotAttached?: boolean;
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  wrapper: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderTopWidth: tokens.strokeWidthThin,
    borderTopStyle: 'solid',
    borderTopColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  actionsRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'flex-end',
    gap: tokens.spacingHorizontalS,
  },
  // The "Internal Only" switch sits at the start of the actions row; Send stays at the end.
  internalOnly: {
    marginInlineEnd: 'auto',
  },
  errorText: {
    color: tokens.colorPaletteRedForeground1,
  },
  audienceNote: {
    color: tokens.colorNeutralForeground2,
  },
});

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

function toRecipients(emails: string[] | undefined): IRecipient[] {
  return (emails ?? []).filter(e => e && e.trim().length > 0).map(e => ({ email: e.trim(), resolved: false }));
}

/** True when an editor body shows nothing: the rich-text editor leaves empty paragraphs behind when text is deleted. */
function isBlankBody(body: string, format: EmailComposerBodyFormat): boolean {
  return !/<img\b/i.test(body) && toPlainText(body, format).trim().length === 0;
}

export const TimelineComposeBox: React.FC<ITimelineComposeBoxProps> = ({
  defaultTo,
  prefill,
  isSending,
  onSend,
  onSearchRecipients,
  disabled,
  threadIsPrivate,
  hideRecipients,
  onUploadLocalAttachment,
  onLookupRecord,
  allowEmptyBodyWithAttachments,
  discardUploadsAfterSend,
  hostShowsNotAttached,
}) => {
  const styles = useStyles();

  const [to, setTo] = React.useState<IRecipient[]>(() => toRecipients(prefill?.to ?? defaultTo));
  const toEditedRef = React.useRef(false);
  const handleToChange = React.useCallback((next: IRecipient[]) => {
    toEditedRef.current = true;
    setTo(next);
  }, []);
  const [cc, setCc] = React.useState<IRecipient[]>([]);
  const [bcc, setBcc] = React.useState<IRecipient[]>([]);
  const [subject, setSubject] = React.useState(prefill?.subject ?? '');
  const [body, setBody] = React.useState(prefill?.body ?? '');
  const [bodyFormat, setBodyFormat] = React.useState<EmailComposerBodyFormat>(prefill?.bodyFormat ?? 'HTML');
  // "Internal Only" (task 068): off by default; the host's `prefill.isInternalOnly` starts it on (reply to an
  // internal item). It returns to that starting value after each send - a new message is off unless the host
  // says otherwise. A Private thread (`threadIsPrivate`) overrides it: shown on + disabled, sent as true.
  const [internalOnly, setInternalOnly] = React.useState<boolean>(prefill?.isInternalOnly ?? false);
  const [error, setError] = React.useState<string | undefined>();

  const rootRef = React.useRef<HTMLDivElement>(null);
  const attachmentDraft = useAttachmentDraft({
    onUploadLocalAttachment,
    onLookupRecord,
    uploadsAfterSend: discardUploadsAfterSend ? 'discard' : 'keep',
    getRoot: () => rootRef.current,
    logTag: 'TimelineComposeBox',
  });
  const { getReadyItems, uploading, send: sendWithAttachments } = attachmentDraft;
  // The files the last send went out without; one the user has since removed is no longer named.
  const [notAttached, setNotAttached] = React.useState<INotAttachedFile[]>([]);
  const notAttachedShown = notAttached.filter(f => !f.itemId || attachmentDraft.notAttachedIds.has(f.itemId));

  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Re-seed the draft when the host pushes a new prefill (task 063 quoting) — without unmounting.
  const prefillSubject = prefill?.subject;
  const prefillBody = prefill?.body;
  const prefillFormat = prefill?.bodyFormat;
  const prefillToKey = prefill?.to?.join(',');
  const prefillInternalOnly = prefill?.isInternalOnly;
  React.useEffect(() => {
    if (prefillSubject !== undefined) setSubject(prefillSubject);
    if (prefillBody !== undefined) setBody(prefillBody);
    if (prefillFormat !== undefined) setBodyFormat(prefillFormat);
    if (prefillToKey !== undefined) setTo(toRecipients(prefill?.to));
    if (prefillInternalOnly !== undefined) setInternalOnly(prefillInternalOnly);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [prefillSubject, prefillBody, prefillFormat, prefillToKey, prefillInternalOnly]);

  const defaultToKey = defaultTo?.join(',');
  React.useEffect(() => {
    // Only apply the heuristic reply-to seed when the host hasn't already supplied an explicit prefill.
    if (prefill?.to !== undefined) return;
    // Nor once the user has started: a message from someone else must not redirect a half-written email.
    const started =
      toEditedRef.current ||
      subject !== (prefill?.subject ?? '') ||
      !isBlankBody(body, bodyFormat) ||
      cc.length + bcc.length + attachmentDraft.items.length > 0;
    if (started) return;
    if (defaultTo && defaultTo.length > 0) setTo(toRecipients(defaultTo));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [defaultToKey]);

  const canSend =
    (hideRecipients === true || to.length > 0) &&
    subject.trim().length > 0 &&
    (body.trim().length > 0 || (allowEmptyBodyWithAttachments === true && attachmentDraft.readyItems.length > 0)) &&
    !uploading &&
    !isSending &&
    !disabled;

  const handleSend = React.useCallback(async () => {
    if (uploading) return; // Send is disabled until every picked file has its document
    if (!hideRecipients && to.length === 0) {
      setError('At least one recipient is required.');
      return;
    }
    if (!subject.trim()) {
      setError('Subject is required.');
      return;
    }
    const attachmentOnlyAllowed = allowEmptyBodyWithAttachments === true && getReadyItems().length > 0;
    if (!body.trim() && !attachmentOnlyAllowed) {
      setError('Message body is required.');
      return;
    }
    setError(undefined);
    setNotAttached([]);

    try {
      const reported = await sendWithAttachments(attachmentDocumentIds =>
        onSend({
          to: hideRecipients ? [] : to.map(r => r.email),
          cc: !hideRecipients && cc.length > 0 ? cc.map(r => r.email) : undefined,
          bcc: !hideRecipients && bcc.length > 0 ? bcc.map(r => r.email) : undefined,
          subject: subject.trim(),
          // An attachment-only message goes out with an empty body, so the server writes its "Attached: ..." line.
          body: attachmentOnlyAllowed && isBlankBody(body, bodyFormat) ? '' : body,
          bodyFormat,
          attachmentDocumentIds,
          isInternalOnly: threadIsPrivate === true || internalOnly,
        })
      );
      if (!mountedRef.current) return;
      setNotAttached(reported);
      setBody('');
      setInternalOnly(prefillInternalOnly ?? false);
      // `to`/`cc`/`bcc`/`subject` are intentionally NOT cleared after send —
      // mirrors the existing `to` behavior (a reply box keeps its recipients
      // and topic for the next message in the same conversation).
    } catch (err) {
      if (!mountedRef.current) return;
      // A refused send arrives as SendCommunicationError: its `detail` is the server's sentence for
      // the user, its `message` the developer form "sendCommunication failed (status): …".
      setError(
        err instanceof SendCommunicationError
          ? err.detail
          : err instanceof Error
            ? err.message
            : 'Failed to send message.'
      );
    }
  }, [
    to,
    cc,
    bcc,
    subject,
    body,
    bodyFormat,
    internalOnly,
    threadIsPrivate,
    prefillInternalOnly,
    hideRecipients,
    allowEmptyBodyWithAttachments,
    uploading,
    getReadyItems,
    sendWithAttachments,
    onSend,
  ]);

  return (
    <div className={styles.wrapper} role="region" aria-label="Compose message" ref={rootRef} tabIndex={-1}>
      {hideRecipients ? (
        <Text size={200} className={styles.audienceNote}>
          {threadIsPrivate === true || internalOnly
            ? 'This message goes to the people in your organization in this conversation.'
            : 'This message goes to everyone in this conversation.'}
        </Text>
      ) : (
        <div role="region" aria-label="Recipients">
          <RecipientField
            label="To"
            required
            value={to}
            onChange={handleToChange}
            onSearch={onSearchRecipients}
            disabled={disabled || isSending}
          />
          <RecipientField
            label="Cc"
            value={cc}
            onChange={setCc}
            onSearch={onSearchRecipients}
            disabled={disabled || isSending}
          />
          <RecipientField
            label="Bcc"
            value={bcc}
            onChange={setBcc}
            onSearch={onSearchRecipients}
            disabled={disabled || isSending}
          />
        </div>
      )}
      <Field label="Subject" required>
        <Input
          value={subject}
          onChange={e => setSubject(e.target.value)}
          placeholder="Subject"
          disabled={disabled || isSending}
        />
      </Field>
      <BodyEditor
        value={body}
        format={bodyFormat}
        onChange={setBody}
        onFormatChange={setBodyFormat}
        readOnly={disabled || isSending}
        minHeight={120}
      />
      <AttachmentDraftSection draft={attachmentDraft} disabled={disabled === true || isSending} />
      {error && (
        <Text role="alert" className={styles.errorText}>
          {error}
        </Text>
      )}
      {!hostShowsNotAttached && notAttachedShown.length > 0 && (
        <Text role="alert" className={styles.errorText}>
          {describeNotAttached(notAttachedShown)}
        </Text>
      )}
      <div className={styles.actionsRow}>
        <div className={styles.internalOnly}>
          <InternalOnlySwitch
            checked={internalOnly}
            locked={threadIsPrivate === true}
            disabled={disabled || isSending}
            onChange={setInternalOnly}
          />
        </div>
        {isSending && <Spinner size="tiny" label="Sending..." />}
        <Button appearance="primary" onClick={() => void handleSend()} disabled={!canSend}>
          Send
        </Button>
      </div>
    </div>
  );
};

TimelineComposeBox.displayName = 'TimelineComposeBox';
