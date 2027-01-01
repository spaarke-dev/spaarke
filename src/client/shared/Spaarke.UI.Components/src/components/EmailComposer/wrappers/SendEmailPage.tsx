/**
 * SendEmailPage.tsx — semantic wrapper for the Code Page caller (task 021, FR-12).
 *
 * Locks `mount='page'` (full-page entity-form chrome). `mode` is REQUIRED here —
 * the Communication Code Page (W4, task 041) drives it from the URL parameter
 * (`?mode=view|reply|forward|draft|compose`). Maps `onClose` → engine `onCancel`
 * and `onSent(result)` → `props.onSent?.(communicationId)`.
 *
 * Thin by contract (ADR-045, design §5.1.1): no business logic — the host Code
 * Page reads the `sprk_communication` record (view/reply/forward/draft) and
 * passes `communicationId` in; the engine never fetches (ADR-012).
 *
 * No `@spaarke/auth` import (ADR-028) — `authenticatedFetch` is injected via props.
 */
import * as React from 'react';

import { EmailComposer } from '../EmailComposer';
import type {
  EmailComposerMode,
  IAttachmentItem,
  IRecordLookupTarget,
  IPickedRecord,
  IRecipient,
  IEmailComposerProps,
} from '../EmailComposer.types';
import type { AuthenticatedFetchFn } from '../../../services/EntityCreationService';
import type { ICommunicationAssociation } from '../../../services/communicationApi';
import type { ILookupItem } from '../../../types/LookupTypes';

/**
 * Props of the Page wrapper. Besides the URL-driven fields it carries the Send Email dialog's feature handlers
 * (task 188, D-219 Q3): the template picker needs BOTH `onListEmailTemplates` and `onRenderEmailTemplate`; the AI
 * sparkle needs `onDraftWithAi`; a locally picked file is send-eligible only with `onUploadLocalAttachment`.
 * Omitted -> the feature is hidden. Typed from the engine's own props so the contract has ONE definition; hosts
 * take all four from `createXrmEmailComposeHandlers`.
 */
export interface ISendEmailPageProps extends Pick<
  IEmailComposerProps,
  'onListEmailTemplates' | 'onRenderEmailTemplate' | 'onDraftWithAi' | 'onUploadLocalAttachment'
> {
  /** REQUIRED — driven by the Code Page URL parameter. */
  mode: EmailComposerMode;
  /** Required for view/reply/forward/draft modes. */
  communicationId?: string;
  initialTo?: string[];
  initialCc?: string[];
  initialSubject?: string;
  initialBody?: string;
  /**
   * The quoted thread that stands in `initialBody` on a reply/forward. Forwarded verbatim to the engine, which finds the
   * quote in the body by it and keeps it below an AI draft. See `IEmailComposerProps.initialQuotedThread`.
   */
  initialQuotedThread?: string;
  /**
   * Source-communication attachments offered for inclusion on reply/replyAll/forward
   * (task 104). Forwarded verbatim to the engine, which applies the per-mode
   * attach-file default (forward → on, reply → off).
   */
  initialAttachments?: IAttachmentItem[];
  associations?: ICommunicationAssociation[];
  /**
   * The source communication of a reply/forward is known internal-only (task 068): the "Internal Only"
   * switch starts on. Forwarded verbatim to the engine; ignored for compose.
   */
  sourceIsInternalOnly?: boolean;
  /**
   * Recipient directory lookup, forwarded verbatim to the engine's `RecipientField`
   * (To/Cc/Bcc typeahead). Mirrors `searchUsersAndContacts(dataService, query)`;
   * hosts pre-bind it to a host-context `Xrm.WebApi` contact/user search. Optional —
   * when omitted the fields stay free-text-only (autocomplete is additive).
   */
  onSearchRecipients?: (query: string) => Promise<ILookupItem[]>;
  /**
   * Advanced OOB recipient lookup (owner UAT 2026-07-24) — clicking a To/Cc/Bcc label box
   * opens the host people picker and appends resolved recipients. Optional/additive.
   */
  onLookupRecipients?: (field: 'to' | 'cc' | 'bcc') => Promise<IRecipient[] | null>;
  /**
   * Record-lookup targets + host lookup for the attachments "look up a record" tool
   * (owner UAT round 5, RegardingResolver pattern). Forwarded to the engine. A document
   * pick attaches; any other record type is linked in the body. Optional/additive.
   */
  recordLookupCatalog?: IRecordLookupTarget[];
  onLookupRecord?: (entityType: string) => Promise<IPickedRecord | null>;
  /**
   * Add-a-relationship (owner UAT 2026-07-24, connector toolbar icon). The host runs the OOB
   * lookup across the regarding catalog and writes the association; the picked record shows in
   * "Related to". Optional/additive.
   */
  onAddRelationship?: () => Promise<IPickedRecord | null>;
  authenticatedFetch: AuthenticatedFetchFn;
  bffBaseUrl: string;
  onSent?: (communicationId: string) => void;
  /** Close the Code Page (e.g. navigate away) — mapped to engine `onCancel`. */
  onClose?: () => void;
}

export function SendEmailPage(props: ISendEmailPageProps) {
  const { onClose, onSent, ...composerProps } = props;

  return (
    <EmailComposer
      {...composerProps}
      mount="page"
      onCancel={onClose}
      onSent={onSent ? result => onSent(result.communicationId) : undefined}
    />
  );
}
