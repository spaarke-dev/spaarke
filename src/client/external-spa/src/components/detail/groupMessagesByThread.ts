/**
 * groupMessagesByThread — the record Messages list as threads (R4 task 035, FR-22, #2453).
 *
 * Pure: no fetch, no React. The ONLY grouping key is the server-supplied `threadId` on each message (the model-driven app's
 * own thread, projected by `ExternalMessageEndpoints.ToExternalDto`; UAC-r2 approved, 2026-11-24). Messages that share a
 * `threadId` form one thread; a message with no `threadId` stands alone. Nothing else is ever compared: not the subject, the
 * sender, the direction, `inReplyTo` or the time (a guess is not the model-driven app's thread; spec FR-22).
 *
 * ORDER (#4236, as the model-driven app's conversation panel). The read answers oldest to newest. A thread takes the place of
 * its LATEST message and the list is turned round, so the most recently active thread (or standalone message) is FIRST; the
 * messages inside a thread keep the read's order (oldest first).
 *
 * HEADING. The heading comes from the messages the reader sees: the subject of the thread's oldest message in this answer,
 * else "Conversation" (never a later message's subject). It is worked out anew from each answer.
 *
 * Why not the shared `CommunicationTimeline.buildTimeline`: its input is the internal plane's message shape (it also threads by
 * `inReplyTo`, which FR-22 forbids here), and it lives beside the internal fetch layer; this is the one small function the
 * external plane needs.
 */
import type { ExternalMessage } from '../../api/messages-client';

/** One entry of the grouped list: a thread (`threadId` set, one or more messages) or a message that stands alone. */
export interface MessageGroup {
  /** The server's thread key, or `null` for a message with no thread. */
  threadId: string | null;
  /** What the thread is called on screen (see HEADING above). */
  heading: string;
  /** The thread's messages, oldest first (the read's order). Exactly one for a standalone message. */
  messages: ExternalMessage[];
}

/** The heading of a thread whose oldest message has no subject. */
export const UNNAMED_THREAD = 'Conversation';
/** What the server stores as the subject of a message sent without one (a portal post, for example): not a subject. */
const NO_SUBJECT = '(no subject)';

function headingOf(messages: readonly ExternalMessage[]): string {
  const subject = messages[0]?.sprk_subject?.trim();
  return subject && subject.toLowerCase() !== NO_SUBJECT ? subject : UNNAMED_THREAD;
}

/** A usable key: a non-blank string. Anything else (absent, null, blank, not a string) is "no thread". */
function threadKeyOf(message: ExternalMessage): string | null {
  const key: unknown = message.threadId;
  return typeof key === 'string' && key.trim() !== '' ? key : null;
}

/** Groups `messages` (oldest to newest, as the read returns them) by `threadId`. See the file comment for the order. */
export function groupMessagesByThread(messages: readonly ExternalMessage[]): MessageGroup[] {
  const members = new Map<string, ExternalMessage[]>();
  const lastIndex = new Map<string, number>();
  messages.forEach((message, index) => {
    const key = threadKeyOf(message);
    if (key === null) return;
    const list = members.get(key);
    if (list) list.push(message);
    else members.set(key, [message]);
    lastIndex.set(key, index);
  });

  const groups: MessageGroup[] = [];
  messages.forEach((message, index) => {
    const key = threadKeyOf(message);
    if (key === null) {
      groups.push({ threadId: null, heading: headingOf([message]), messages: [message] });
    } else if (lastIndex.get(key) === index) {
      const own = members.get(key) ?? [message];
      groups.push({ threadId: key, heading: headingOf(own), messages: own });
    }
  });
  return groups.reverse();
}

/**
 * The threads to open after a read (#4236). `shown` is what was on screen before it. Nothing on screen (the first read): the
 * most recently active thread. Otherwise every thread that holds a message that was not on screen, so a new or just-sent
 * message is never left inside a closed thread.
 */
export function threadsToOpen(messages: readonly ExternalMessage[], shown: readonly ExternalMessage[]): string[] {
  if (shown.length === 0) {
    const newest = groupMessagesByThread(messages).find(g => g.threadId !== null);
    return newest?.threadId ? [newest.threadId] : [];
  }
  const before = new Set(shown.map(m => m.sprk_communicationid));
  const keys = messages.filter(m => !before.has(m.sprk_communicationid)).map(threadKeyOf);
  return [...new Set(keys.filter((k): k is string => k !== null))];
}
