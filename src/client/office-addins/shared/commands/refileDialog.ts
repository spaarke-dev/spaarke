/**
 * The Outlook Change / Clear filing dialog — the PANE side (spaarkeai-word-add-in-r1 task 157b; design 144 §3.7, owner
 * 2026-12-04: "can this be presented in a popup/modal type UX rather then an entire new navigation?").
 *
 * {@link openRefileDialog} opens the dialog page (`refile-dialog.html`, served per host like Quick Save's page) over the
 * host window with Quick Save's options ({@link DIALOG_OPTIONS}: compact, `displayInIframe`), passes the host theme in
 * the URL (a dialog page cannot read the Office theme), and then SERVES the page over the
 * {@link ./refileDialogProtocol} messages: the page has no sign-in of its own, so the pane runs its record searches and
 * the filing PATCH (`communicationFilingService`) and answers with `messageChild`.
 *
 * Host support (decided by capability — NFR-10): `messageChild` needs DialogApi 1.2. Without it there is no Change at
 * all ({@link canChangeFilingInDialog} false; the pane shows `CHANGE_NEEDS_NEWER_OUTLOOK_TEXT`) — no second sign-in
 * path, no Quick Save style reopen loop (157-brief "Split" decision).
 *
 * Lifetime: the returned promise settles exactly once.
 * - A successful Change / Clear settles at once (`changed` / `cleared`) so the pane can re-read the identity. With nothing
 *   left behind the pane closes the dialog; with `documentsLeftBehind > 0` the dialog stays open to say so until the user
 *   closes it.
 * - An unfinished move (the move was saved but its confirm failed, or the server answered 409 `refile_unfinished`) ENDS
 *   the dialog (fix round 4): the promise settles `unfinished` and the dialog closes, because C has moved and every later
 *   pick would build its body from a stale `currentRecord`. The pane re-reads the filing, so the next Change starts from
 *   the real one.
 * - A refusal or an error is shown IN the dialog (nothing was written, so the user may pick again); the promise settles
 *   when the dialog closes, with the last such outcome, or `cancelled` when nothing was attempted. Nothing changes on
 *   screen for those.
 * - No DialogApi 1.2, a dialog that cannot open, or a page that never reports ready → `unavailable`.
 */

import { cleanGuid } from '@spaarke/ui-components/guid';
import type { EntitySearchResult, EntityType } from '@shared/taskpane/hooks/useEntitySearch';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';
import { readHostThemeKind } from '@shared/taskpane/services/hostThemeKind';
import {
  changeCommunicationFiling,
  clearCommunicationFiling,
  confirmCommunicationFiling,
  type CommunicationFilingOutcome,
} from '@shared/taskpane/services/communicationFilingService';
import { DIALOG_OPTIONS } from './quickSaveDialog';
import {
  isRefileTargetAllowed,
  parseDialogMessage,
  REFILE_TARGET_NOT_ALLOWED_TEXT,
  type DialogToPaneMessage,
  type PaneToDialogMessage,
  type RefileApplyResult,
} from './refileDialogProtocol';

export * from './refileDialogProtocol';

/** Where each host serves the dialog page (webpack.config.js emits both from one entry). */
export const REFILE_DIALOG_PAGE_PATHS = {
  outlook: '/outlook/refile-dialog.html',
  word: '/word/refile-dialog.html',
} as const;

/** How long the pane waits for the page's `ready` (the page loads React + Fluent before it listens). */
export const REFILE_READY_WAIT_MS = 20_000;

const MESSAGE_RECEIVED = 'dialogMessageReceived';
const EVENT_RECEIVED = 'dialogEventReceived';
/** `dialogEventReceived` code: the user closed the dialog (Office.js "12006"). */
const DIALOG_CLOSED_BY_USER = 12006;

/** What the dialog came to. */
export type RefileOutcome =
  | { kind: 'changed'; record: ResolvedRelatedRecord; documentsLeftBehind: number }
  | { kind: 'cleared'; documentsLeftBehind: number }
  | { kind: 'cancelled' }
  | { kind: 'unfinished' }
  | { kind: 'refused'; detail: string }
  | { kind: 'error'; message: string }
  | { kind: 'unavailable' };

export interface RefileDialogRequest {
  /** C's id (`communicationId` on the identity answer). */
  communicationId: string;
  /** Where C is filed now; `null` → not filed (the dialog offers no Clear). */
  currentRecord: ResolvedRelatedRecord | null;
  /** {@link REFILE_DIALOG_PAGE_PATHS} for this host. */
  pagePath: string;
  apiBaseUrl: string;
  getAccessToken: () => Promise<string>;
  /** The pane's record search (SaveFlow's `relatedSearch`: `access=file`, throws a readable Error). */
  search: (query: string, type: EntityType) => Promise<EntitySearchResult[]>;
}

/**
 * Runtime gate (157-brief decision): Change / Clear is offered only where the dialog can be served over `messageChild`,
 * i.e. DialogApi 1.2 (the Outlook manifests declare no DialogApi requirement). Never throws.
 */
export function canChangeFilingInDialog(): boolean {
  try {
    return (
      typeof Office !== 'undefined' &&
      typeof Office.context?.ui?.displayDialogAsync === 'function' &&
      Office.context.requirements.isSetSupported('DialogApi', '1.2')
    );
  } catch {
    return false;
  }
}

/** The picked row as the identity answer's record shape (as `fileDocumentToRecord` builds it). */
function resolvedFrom(record: EntitySearchResult): ResolvedRelatedRecord {
  return {
    entityType: record.logicalName,
    id: cleanGuid(record.id),
    name: record.name,
    displayName: record.name,
    number: record.displayInfo ?? null,
  };
}

function failureOutcome(outcome: Exclude<CommunicationFilingOutcome, { ok: true }>): {
  result: RefileApplyResult;
  outcome: RefileOutcome;
} {
  switch (outcome.reason) {
    case 'refused':
      return {
        result: { status: 'refused', detail: outcome.detail },
        outcome: { kind: 'refused', detail: outcome.detail },
      };
    case 'unfinished':
      return { result: { status: 'unfinished' }, outcome: { kind: 'unfinished' } };
    default:
      return {
        result: { status: 'error', message: outcome.message },
        outcome: { kind: 'error', message: outcome.message },
      };
  }
}

/** Opens the dialog and serves it. Always resolves (never rejects). */
export function openRefileDialog(request: RefileDialogRequest): Promise<RefileOutcome> {
  if (!canChangeFilingInDialog()) {
    return Promise.resolve({ kind: 'unavailable' });
  }

  return new Promise<RefileOutcome>(resolve => {
    let dialog: Office.Dialog | null = null;
    let ready = false;
    let settled = false;
    let applying = false;
    /** Fix round 1 (finding 4): the dialog was closed while a Change / Clear ran; that run settles the promise. */
    let closedWhileApplying = false;
    /** A successful change or clear has been made: the dialog only says so now. */
    let done = false;
    let lastFailure: RefileOutcome | null = null;
    let readyTimer: ReturnType<typeof setTimeout> | null = null;

    function settle(outcome: RefileOutcome): void {
      if (!settled) {
        settled = true;
        resolve(outcome);
      }
    }

    function closeDialog(): void {
      if (readyTimer) {
        clearTimeout(readyTimer);
        readyTimer = null;
      }
      const current = dialog;
      dialog = null;
      try {
        current?.close?.();
      } catch {
        // Already closed.
      }
    }

    function send(message: PaneToDialogMessage): void {
      try {
        dialog?.messageChild(JSON.stringify(message));
      } catch (error) {
        console.warn('[Spaarke] Change filing: could not answer the dialog', error);
      }
    }

    async function apply(message: Extract<DialogToPaneMessage, { type: 'change' | 'clear' }>): Promise<void> {
      if (applying || done || settled) {
        send({
          type: 'apply-result',
          requestId: message.requestId,
          result: { status: 'error', message: 'A change is already being made.' },
        });
        return;
      }
      const filing = {
        apiBaseUrl: request.apiBaseUrl,
        getAccessToken: request.getAccessToken,
        communicationId: request.communicationId,
      };
      const current = request.currentRecord;
      // Fix round 1 (K3): a Change only to a record type the dialog offers (`refileTargetTypesFor`), whatever the page sent.
      if (message.type === 'change' && !isRefileTargetAllowed(current, message.record)) {
        send({
          type: 'apply-result',
          requestId: message.requestId,
          result: { status: 'error', message: REFILE_TARGET_NOT_ALLOWED_TEXT },
        });
        return;
      }
      const run: (() => Promise<CommunicationFilingOutcome>) | null =
        message.type === 'change'
          ? () =>
              changeCommunicationFiling(
                filing,
                { entityType: message.record.logicalName, id: message.record.id },
                current
              )
          : current
            ? () => clearCommunicationFiling(filing, current)
            : null;
      if (!run) {
        send({
          type: 'apply-result',
          requestId: message.requestId,
          result: { status: 'error', message: 'This email is not filed to a record.' },
        });
        return;
      }

      applying = true;
      let answer: CommunicationFilingOutcome;
      try {
        if (message.type === 'change') {
          answer = await run();
          // Task 157c (157-brief, "Change confirms the email"): a successful move is followed by the status-only PATCH,
          // and only then is it a change. A status step that fails after the saved move is unfinished, never success.
          if (answer.ok) {
            const moved = answer;
            const confirmed = await confirmCommunicationFiling(filing);
            answer = confirmed.ok
              ? { ok: true, documentsLeftBehind: Math.max(moved.documentsLeftBehind, confirmed.documentsLeftBehind) }
              : { ok: false, reason: 'unfinished' };
          }
        } else {
          // Fix round 3 (D-R4, supersedes round 1's D-R2 and round 2b's restore): Clear never confirms — the clear PATCH
          // alone, whatever C's status. A Resolved C's following documents are unfiled with it (task 158's mirror); a C
          // that is not Resolved never had documents follow it, so there is nothing to unfile and they keep their own
          // filing. The outcome is the clear's own: cleared, refused{detail} (403), unfinished (409 refile_unfinished,
          // the pane re-reads), or error.
          answer = await run();
        }
      } finally {
        applying = false;
      }

      if (answer.ok) {
        done = true;
        const left = answer.documentsLeftBehind;
        const success: { result: RefileApplyResult; outcome: RefileOutcome } =
          message.type === 'change'
            ? {
                result: { status: 'changed', record: resolvedFrom(message.record), documentsLeftBehind: left },
                outcome: { kind: 'changed', record: resolvedFrom(message.record), documentsLeftBehind: left },
              }
            : {
                result: { status: 'cleared', documentsLeftBehind: left },
                outcome: { kind: 'cleared', documentsLeftBehind: left },
              };
        settle(success.outcome);
        if (closedWhileApplying) {
          return;
        }
        if (left > 0) {
          send({ type: 'apply-result', requestId: message.requestId, result: success.result });
        } else {
          closeDialog();
        }
        return;
      }

      const failure = failureOutcome(answer);
      if (failure.outcome.kind === 'unfinished') {
        // Fix round 4: C has moved (or may have), so `request.currentRecord` is stale from here on - a further pick would
        // build its body relative to the old filing and could leave C on two records. End the dialog; the pane re-reads.
        settle(failure.outcome);
        if (!closedWhileApplying) {
          closeDialog();
        }
        return;
      }
      lastFailure = failure.outcome;
      if (closedWhileApplying) {
        // Fix round 1 (finding 4): the dialog was closed while this ran; its close waited for this real outcome.
        settle(failure.outcome);
        return;
      }
      send({ type: 'apply-result', requestId: message.requestId, result: failure.result });
    }

    async function onPageMessage(raw: unknown): Promise<void> {
      const message = parseDialogMessage(raw);
      if (!message) {
        return;
      }
      switch (message.type) {
        case 'ready':
          ready = true;
          if (readyTimer) {
            clearTimeout(readyTimer);
            readyTimer = null;
          }
          send({ type: 'init', currentRecord: request.currentRecord });
          break;
        case 'close':
          closeDialog();
          if (applying) {
            // Fix round 1 (finding 4): a Change / Clear is in flight — settle with its real outcome when it ends.
            closedWhileApplying = true;
            break;
          }
          settle(lastFailure ?? { kind: 'cancelled' });
          break;
        case 'search':
          try {
            const results = await request.search(message.query, message.entityType);
            send({ type: 'search-result', requestId: message.requestId, results });
          } catch (error) {
            send({
              type: 'search-error',
              requestId: message.requestId,
              message: error instanceof Error && error.message ? error.message : "Couldn't search. Try again.",
            });
          }
          break;
        case 'change':
        case 'clear':
          await apply(message);
          break;
      }
    }

    const params = new URLSearchParams();
    const theme = readHostThemeKind();
    if (theme) {
      params.set('theme', theme);
    }
    const query = params.toString();
    const url = `${window.location.origin}${request.pagePath}${query ? `?${query}` : ''}`;

    try {
      Office.context.ui.displayDialogAsync(url, { ...DIALOG_OPTIONS }, result => {
        const opened = String(result?.status) === 'succeeded' && result.value ? result.value : null;
        if (!opened) {
          settle({ kind: 'unavailable' });
          return;
        }
        dialog = opened;
        opened.addEventHandler(MESSAGE_RECEIVED as unknown as Office.EventType, (arg: unknown) => {
          if (dialog === opened) {
            void onPageMessage((arg as { message?: unknown } | undefined)?.message);
          }
        });
        opened.addEventHandler(EVENT_RECEIVED as unknown as Office.EventType, (arg: unknown) => {
          if (dialog !== opened) {
            return;
          }
          dialog = null;
          if (readyTimer) {
            clearTimeout(readyTimer);
            readyTimer = null;
          }
          if (applying) {
            // Fix round 1 (finding 4): the host's X while a Change / Clear is in flight. The request still completes, so
            // the promise settles with ITS outcome when it ends (a success re-reads the filing), never `cancelled`.
            closedWhileApplying = true;
            return;
          }
          const code = (arg as { error?: unknown } | undefined)?.error;
          // The user closed it → nothing more happens. The page failed to load before it ever listened → unavailable.
          settle(
            ready || code === DIALOG_CLOSED_BY_USER ? (lastFailure ?? { kind: 'cancelled' }) : { kind: 'unavailable' }
          );
        });
        readyTimer = setTimeout(() => {
          readyTimer = null;
          if (!ready) {
            closeDialog();
            settle({ kind: 'unavailable' });
          }
        }, REFILE_READY_WAIT_MS);
      });
    } catch {
      settle({ kind: 'unavailable' });
    }
  });
}
