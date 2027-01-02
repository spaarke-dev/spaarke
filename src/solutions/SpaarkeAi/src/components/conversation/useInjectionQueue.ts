/**
 * useInjectionQueue — ordered, loss-free Assistant-message injection through
 * SprkChat's single-slot `injectLocalMessage` prop.
 *
 * Extracted from ConversationPane.tsx by ai-architecture-redesign-r1 task 045
 * (FR-P3-06 thin-host decomposition). Semantics preserved verbatim from the
 * task-022b implementation:
 *
 *   - `inject(message)`  — occupies the slot immediately (replace semantics;
 *     the pre-existing direct `setPendingInjection` call sites: interjections,
 *     error lines, playbook-options message, hard-slash results). Does NOT
 *     disturb queued Event-path messages.
 *   - `enqueue(message)` — ordered injection. The Event-path SSE stream can
 *     deliver several renderable events in one network chunk (classification →
 *     output → notice); direct slot writes would clobber one another under
 *     React state batching, so Event-path messages queue and drain one-per-
 *     injection via SprkChat's `onLocalMessageInjected` acknowledgement.
 *   - `handleLocalMessageInjected()` — SprkChat ack; clears the slot back to
 *     null or promotes the next queued message.
 *
 * A message belongs to one chat. `inject` and `enqueue` are bound to the chat that is open when they are obtained, so an
 * operation that holds them writes to the chat it was started in. A message is shown only while its chat is open, and a
 * switch to another chat drops what is still waiting. A chat without a session id yet is the same chat when its id arrives,
 * unless the pane switched to that session (`openChat`). `enqueueInOpenChat` is for a message about whatever chat is open.
 */

import * as React from "react";
import type { IChatMessage } from "@spaarke/ui-components";

export interface InjectionQueue {
  /** Current single-slot injection value for SprkChat's `injectLocalMessage`. */
  pendingInjection: IChatMessage | null;
  /** Replace the slot immediately (legacy direct-set semantics). */
  inject: (message: IChatMessage) => void;
  /** Ordered, loss-free injection (Event-path semantics, task 022b). */
  enqueue: (message: IChatMessage) => void;
  /** Ordered injection of a message about whatever chat is open. */
  enqueueInOpenChat: (message: IChatMessage) => void;
  /** The pane switched to the chat of `sessionId`: it is not the chat that was open, also when that one had no id. */
  openChat: (sessionId: string) => void;
  /** SprkChat `onLocalMessageInjected` acknowledgement handler. */
  handleLocalMessageInjected: () => void;
}

/** One chat of the pane. `id` is filled in when a chat that had none gets its session id. */
interface Chat {
  id: string | null;
}

/** A message and its chat; `null` = whichever chat is open. */
interface Entry {
  message: IChatMessage;
  chat: Chat | null;
}

export function useInjectionQueue(chatSessionId: string | null): InjectionQueue {
  const openChatRef = React.useRef<Chat>({ id: chatSessionId });
  if (openChatRef.current.id !== chatSessionId) {
    if (openChatRef.current.id === null) openChatRef.current.id = chatSessionId;
    else openChatRef.current = { id: chatSessionId };
  }
  const chat = openChatRef.current;

  const [slot, setSlot] = React.useState<Entry | null>(null);
  const queueRef = React.useRef<Entry[]>([]);

  const isOpen = React.useCallback((entry: Entry): boolean => {
    const open = openChatRef.current;
    return entry.chat === null || entry.chat === open || (entry.chat.id !== null && entry.chat.id === open.id);
  }, []);

  const add = React.useCallback(
    (entry: Entry): void => {
      if (!isOpen(entry)) return;
      setSlot((prev) => {
        if (prev === null || !isOpen(prev)) return entry;
        queueRef.current.push(entry);
        return prev;
      });
    },
    [isOpen]
  );

  const inject = React.useCallback(
    (message: IChatMessage): void => {
      if (isOpen({ message, chat })) setSlot({ message, chat });
    },
    [chat, isOpen]
  );

  const enqueue = React.useCallback((message: IChatMessage): void => add({ message, chat }), [add, chat]);

  const enqueueInOpenChat = React.useCallback(
    (message: IChatMessage): void => add({ message, chat: null }),
    [add]
  );

  const openChat = React.useCallback((sessionId: string): void => {
    if (openChatRef.current.id !== sessionId) openChatRef.current = { id: sessionId };
  }, []);

  const handleLocalMessageInjected = React.useCallback((): void => {
    setSlot(() => queueRef.current.shift() ?? null);
  }, []);

  // A switch drops the messages still waiting for the chat before it.
  React.useEffect(() => {
    queueRef.current = queueRef.current.filter(isOpen);
    setSlot((prev) => (prev === null || isOpen(prev) ? prev : (queueRef.current.shift() ?? null)));
  }, [chat, isOpen]);

  const pendingInjection = slot !== null && isOpen(slot) ? slot.message : null;

  // Identity changes only when the slot value or the chat changes.
  return React.useMemo(
    () => ({ pendingInjection, inject, enqueue, enqueueInOpenChat, openChat, handleLocalMessageInjected }),
    [pendingInjection, inject, enqueue, enqueueInOpenChat, openChat, handleLocalMessageInjected]
  );
}
