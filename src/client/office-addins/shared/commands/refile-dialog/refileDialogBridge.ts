/**
 * The DIALOG side of the Change / Clear filing protocol (task 157b): the page's requests to the pane, over
 * `Office.context.ui.messageParent`, and the pane's answers, from `dialogParentMessageReceived` (DialogApi 1.2).
 *
 * {@link connectRefileDialog} registers the parent-message handler FIRST, then tells the pane `ready` (a message the
 * pane sends before the page listens is lost), and resolves with the pane's `init` and a {@link RefileDialogBridge}.
 * The page itself never signs in and never calls the BFF.
 */

import type { EntitySearchResult, EntityType } from '@shared/taskpane/hooks/useEntitySearch';
import {
  parsePaneMessage,
  type DialogToPaneMessage,
  type RefileApplyResult,
  type RefileDialogInit,
} from '../refileDialogProtocol';

/** What the page asks of the pane. */
export interface RefileDialogBridge {
  /** A picker search, run by the pane. Rejects with a readable Error when the search failed. */
  search(query: string, type: EntityType): Promise<EntitySearchResult[]>;
  /** Move C to `record`. Resolves with the pane's answer. */
  change(record: EntitySearchResult): Promise<RefileApplyResult>;
  /** Clear C's filing (the page confirms first). Resolves with the pane's answer. */
  clear(): Promise<RefileApplyResult>;
  /** Cancel / Close. */
  close(): void;
}

/** The two `Office.context.ui` members a dialog page may use. */
export interface DialogPageUi {
  messageParent(message: string): void;
  addHandlerAsync(
    eventType: Office.EventType | string,
    handler: (arg: unknown) => void,
    callback?: (result: Office.AsyncResult<void>) => void
  ): void;
}

const PARENT_MESSAGE_RECEIVED = 'dialogParentMessageReceived';

type Pending =
  | { kind: 'search'; resolve: (rows: EntitySearchResult[]) => void; reject: (error: Error) => void }
  | { kind: 'apply'; resolve: (result: RefileApplyResult) => void };

/** Connects to the pane. Rejects when the handler cannot be registered (no DialogApi 1.2 in this page). */
export function connectRefileDialog(
  ui: DialogPageUi = Office.context.ui as unknown as DialogPageUi
): Promise<{ init: RefileDialogInit; bridge: RefileDialogBridge }> {
  let nextRequestId = 1;
  const pending = new Map<number, Pending>();

  const post = (message: DialogToPaneMessage): void => ui.messageParent(JSON.stringify(message));

  const bridge: RefileDialogBridge = {
    search(query, type) {
      const requestId = nextRequestId++;
      return new Promise<EntitySearchResult[]>((resolve, reject) => {
        pending.set(requestId, { kind: 'search', resolve, reject });
        post({ type: 'search', requestId, query, entityType: type });
      });
    },
    change(record) {
      const requestId = nextRequestId++;
      return new Promise<RefileApplyResult>(resolve => {
        pending.set(requestId, { kind: 'apply', resolve });
        post({ type: 'change', requestId, record });
      });
    },
    clear() {
      const requestId = nextRequestId++;
      return new Promise<RefileApplyResult>(resolve => {
        pending.set(requestId, { kind: 'apply', resolve });
        post({ type: 'clear', requestId });
      });
    },
    close() {
      post({ type: 'close' });
    },
  };

  return new Promise((resolve, reject) => {
    let initialized = false;

    const onParentMessage = (arg: unknown): void => {
      const message = parsePaneMessage((arg as { message?: unknown } | undefined)?.message);
      if (!message) {
        return;
      }
      if (message.type === 'init') {
        if (!initialized) {
          initialized = true;
          resolve({ init: { currentRecord: message.currentRecord }, bridge });
        }
        return;
      }
      const waiting = pending.get(message.requestId);
      if (!waiting) {
        return;
      }
      pending.delete(message.requestId);
      if (waiting.kind === 'search') {
        if (message.type === 'search-result') {
          waiting.resolve(message.results);
        } else if (message.type === 'search-error') {
          waiting.reject(new Error(message.message));
        }
      } else if (message.type === 'apply-result') {
        waiting.resolve(message.result);
      }
    };

    try {
      ui.addHandlerAsync(PARENT_MESSAGE_RECEIVED, onParentMessage, result => {
        if (result && String(result.status) === 'failed') {
          reject(new Error('This window could not connect to Outlook.'));
          return;
        }
        post({ type: 'ready' });
      });
    } catch {
      reject(new Error('This window could not connect to Outlook.'));
    }
  });
}
