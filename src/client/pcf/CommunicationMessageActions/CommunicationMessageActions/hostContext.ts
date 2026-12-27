/**
 * Pure derivation of which action mode this control offers, given the host form's entity and
 * (when placed on `sprk_communication`) the record's channel + thread lookup. Extracted so the
 * mode-selection logic is testable without Xrm/auth/webAPI — mirrors `composerPrefill.ts`'s
 * extraction rationale in `CommunicationActions`. Task 062 / FR-12.
 */
import { THREAD_PRIVACY_PRIVATE } from '@spaarke/communication-components/logic/pcf-host';

/** `sprk_communicationtype` choice int for the Message (ACS Chat) channel — task 002/051. */
export const COMMUNICATION_TYPE_MESSAGE = 100000004;

export type MessageActionsMode = 'thread' | 'respond' | 'notMessage' | 'unsupported';

export interface IResolvedMessageTarget {
  /**
   * `'thread'` — placed on `sprk_communicationthread`: compose a fresh message directly into this
   * thread (no specific parent message). `'respond'` — placed on a Message-typed `sprk_communication`:
   * reply into that message's thread. `'notMessage'` — a `sprk_communication` known to be another type
   * (e.g. an Email): there is nothing to respond to, so the caller renders nothing (#4767).
   * `'unsupported'` — any other placement, or a `sprk_communication` whose type is not known (not loaded
   * yet, or the read failed) — the caller renders a notice.
   */
  mode: MessageActionsMode;
  /** Target `sprk_communicationthread` id to stamp on send (task 062 `SendCommunicationOptions.threadId`). */
  threadId?: string;
  /** Parent `sprk_communication` id for reply continuity (`SendCommunicationOptions.inReplyToMessageId`). */
  inReplyToMessageId?: string;
}

export function resolveMessageTarget(
  hostEntityName: string | undefined,
  hostRecordId: string | undefined,
  communicationType: number | null | undefined,
  threadLookupId: string | null | undefined
): IResolvedMessageTarget {
  if (hostEntityName === 'sprk_communicationthread') {
    return { mode: 'thread', threadId: hostRecordId };
  }

  if (hostEntityName === 'sprk_communication' && communicationType === COMMUNICATION_TYPE_MESSAGE) {
    return {
      mode: 'respond',
      threadId: threadLookupId ?? undefined,
      inReplyToMessageId: hostRecordId,
    };
  }

  if (hostEntityName === 'sprk_communication' && typeof communicationType === 'number') {
    return { mode: 'notMessage' };
  }

  return { mode: 'unsupported' };
}

/** The parts of a send result {@link describeSendOutcome} reads (the shared `SendMessageResult`). */
export interface ISendOutcome {
  attachmentsNotAttached?: ReadonlyArray<{ fileName: string }>;
  recipientsNotReached?: ReadonlyArray<{ address: string; detail: string }>;
}

/**
 * What to tell the sender after a send that returned (#4502). A message can be saved without reaching everyone it was addressed
 * to, or without every file: both are a warning that names them, never a plain "sent".
 */
export function describeSendOutcome(
  mode: MessageActionsMode,
  result: ISendOutcome
): { kind: 'success' | 'warning'; message: string } {
  const notReached = result.recipientsNotReached ?? [];
  const notAttached = result.attachmentsNotAttached ?? [];
  if (notReached.length === 0 && notAttached.length === 0) {
    return { kind: 'success', message: mode === 'respond' ? 'Reply sent.' : 'Message sent.' };
  }

  const parts: string[] = [];
  if (notReached.length > 0) {
    // One reason usually covers every recipient, so each distinct reason is said once.
    const details = Array.from(new Set(notReached.map(r => r.detail).filter(Boolean)));
    parts.push(
      [`The message was saved, but it did not reach ${notReached.map(r => r.address).join(', ')}.`, ...details].join(
        ' '
      )
    );
  }
  if (notAttached.length > 0) {
    parts.push(
      `${notReached.length > 0 ? 'Not' : 'Sent, but not'} attached: ${notAttached.map(a => a.fileName || 'A file').join(', ')}.`
    );
  }
  return { kind: 'warning', message: parts.join(' ') };
}

export interface IInternalOnlySeed {
  /** The target thread is KNOWN Private: the compose box shows "Internal Only" on and disabled. */
  threadIsPrivate: boolean;
  /** Respond to a source that is internal-only: the "Internal Only" switch starts on. */
  startInternalOnly: boolean;
}

/**
 * What this control already knows about the "Internal Only" switch (task 068; owner 2026-10-14). It reads
 * nothing new from Dataverse for this:
 *   - `thread` placement: the thread form's own `sprk_privacystate` value (already loaded on the form; pass
 *     `undefined` when the form does not carry it) decides whether the thread is known Private.
 *   - `respond` placement: the source `sprk_communication`'s `sprk_isinternalonly`, which the control's
 *     existing record read now also selects, decides whether the switch starts on. The thread's privacy is
 *     NOT known here; the BFF floor (task 065) covers it.
 * Anything not known leaves the switch off and unlocked.
 */
export function resolveInternalOnlySeed(
  mode: MessageActionsMode,
  sourceIsInternalOnly: boolean | null | undefined,
  threadPrivacyState: unknown
): IInternalOnlySeed {
  return {
    threadIsPrivate: mode === 'thread' && threadPrivacyState === THREAD_PRIVACY_PRIVATE,
    startInternalOnly: mode === 'respond' && sourceIsInternalOnly === true,
  };
}
