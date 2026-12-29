/**
 * deletedChats — tells every Console window of this browser, this one included, that a conversation was deleted.
 *
 * A window that has the conversation open then finds out at once, and not with the next change of its tabs. The message holds the
 * session id only. Without BroadcastChannel nothing is sent.
 */

const CHANNEL_NAME = 'spaarke-deleted-chats';

/** Say that the person deleted session `sessionId`. */
export function announceDeletedChat(sessionId: string): void {
  if (typeof BroadcastChannel === 'undefined') return;
  try {
    // A channel object does not get its own messages, so a listener in this window needs another one.
    const channel = new BroadcastChannel(CHANNEL_NAME);
    channel.postMessage({ sessionId });
    channel.close();
    // eslint-disable-next-line no-restricted-syntax -- the next save of the tabs finds out as well
  } catch {
    /* best-effort: the next save of the tabs finds out as well. */
  }
}

/** Call `listener` with the id of each session that is deleted from here on. Returns the function that ends it. */
export function onChatDeleted(listener: (sessionId: string) => void): () => void {
  if (typeof BroadcastChannel === 'undefined') return () => undefined;
  try {
    const channel = new BroadcastChannel(CHANNEL_NAME);
    channel.onmessage = (event: MessageEvent<{ sessionId?: unknown } | null>): void => {
      const sessionId = event.data?.sessionId;
      if (typeof sessionId === 'string') listener(sessionId);
    };
    return () => channel.close();
  } catch {
    return () => undefined;
  }
}
