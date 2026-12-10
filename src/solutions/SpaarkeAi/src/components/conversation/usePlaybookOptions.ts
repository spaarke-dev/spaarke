/**
 * usePlaybookOptions — chat-routing-redesign-r1 task 117b playbook_options
 * handlers (FR-49/50/51), extracted from ConversationPane.tsx by
 * ai-architecture-redesign-r1 task 045 (FR-P3-06 thin-host decomposition).
 *
 * On a `playbook_options` SSE event the host appends a structured Assistant
 * message (SprkChatMessageRenderer renders candidate link buttons + an Open
 * Library link). A candidate click runs that playbook as an ordinary chat turn
 * naming it: the hook hands the turn to `sendChatTurn`, which the host wires to
 * its `pendingOutboundMessage` seam; SprkChat then POSTs it to
 * `/api/ai/chat/sessions/{sessionId}/messages` and the agent loop reaches the
 * playbook through its capability tools (ADR-039: no playbook-specific route,
 * no playbookId on the request). The Library link opens the
 * `sprk_playbooklibrary` Code Page modal via Xrm.Navigation (frame-walk
 * resolution).
 *
 * NOTE: no server code emits `playbook_options` today (the emitter was retired
 * with the dispatcher stack, ai-architecture-redesign-r1 task 035 / FR-P2-06),
 * so the picker has no live trigger until something emits candidates. The leg
 * is kept on purpose (spaarke-ai-platform-consolidation-r1 task 010, owner
 * decision 2026-12-08); the old playbook-dispatch click route was deleted and is
 * not called from here.
 *
 * ADR-015: log counts/booleans/status codes only. ADR-028: the send goes through
 * SprkChat's existing authenticated path.
 */

import * as React from "react";
import type { IChatMessage } from "@spaarke/ui-components";
import { getXrm } from "@spaarke/ui-components";
import { isApiError, isAuthFailure } from "@spaarke/auth";

export interface PlaybookOptionsPayloadShape {
  candidates: Array<{
    playbookId: string;
    playbookCode: string;
    displayName: string;
    confidence: number;
    reason: string;
  }>;
  libraryModalCta: boolean;
  sessionAttachmentIds: string[];
  rerankInvoked: boolean;
  rerankReason?: string | null;
}

export interface PlaybookOptionsDeps {
  /** Active chat session id; `null` before a session exists. */
  chatSessionId: string | null;
  /** Single-slot Assistant-message injection. */
  inject: (message: IChatMessage) => void;
  /**
   * Queues one chat turn through the host's send seam (`pendingOutboundMessage`).
   * A synchronous throw or a rejected promise (ApiError, AuthError) is reported to the user.
   */
  sendChatTurn: (message: string) => void | Promise<void>;
}

export interface PlaybookOptionsHandlers {
  handlePlaybookOptions: (payload: PlaybookOptionsPayloadShape) => void;
  handleSelectPlaybook: (playbookId: string, sessionAttachmentIds: string[]) => void;
  handleOpenLibraryModal: (sessionAttachmentIds: string[]) => void;
}

export function usePlaybookOptions(deps: PlaybookOptionsDeps): PlaybookOptionsHandlers {
  const { chatSessionId, inject, sendChatTurn } = deps;

  // playbookId -> displayName from every playbook_options payload received. A click names the
  // playbook by its display name, and the click callback only carries the id.
  const displayNamesRef = React.useRef<Map<string, string>>(new Map());

  const handlePlaybookOptions = React.useCallback(
    (payload: PlaybookOptionsPayloadShape): void => {
      // ADR-015 telemetry: ONLY counts + boolean signals — never payload contents.
      console.log(
        "[ConversationPane] playbook_options received — candidates:%d libraryModalCta:%s rerankInvoked:%s",
        payload.candidates.length,
        payload.libraryModalCta,
        payload.rerankInvoked
      );

      for (const candidate of payload.candidates) {
        displayNamesRef.current.set(candidate.playbookId, candidate.displayName);
      }

      inject({
        role: "Assistant",
        // Fallback text in case the renderer falls back to markdown (defensive).
        content:
          payload.candidates.length > 0
            ? "Which playbook would you like me to use?"
            : "I couldn't find a confident match for your files.",
        timestamp: new Date().toISOString(),
        metadata: {
          responseType: "playbook_options",
          data: {
            candidates: payload.candidates,
            libraryModalCta: payload.libraryModalCta,
            sessionAttachmentIds: payload.sessionAttachmentIds,
            rerankInvoked: payload.rerankInvoked,
            rerankReason: payload.rerankReason ?? null,
          },
        },
      });
    },
    [inject]
  );

  const handleSelectPlaybook = React.useCallback(
    (playbookId: string): void => {
      const reportFailure = (status?: number): void => {
        console.error("[ConversationPane] playbook chat turn failed — status:%s", status ?? "none");
        inject({
          role: "Assistant",
          content: "I couldn't start that playbook. Please try again.",
          timestamp: new Date().toISOString(),
        });
      };

      // No session: a chat turn has nowhere to go. Send nothing and say so.
      if (!chatSessionId) {
        console.warn("[ConversationPane] playbook select ignored — no chat session");
        inject({
          role: "Assistant",
          content: "Start a conversation first, then choose a playbook.",
          timestamp: new Date().toISOString(),
        });
        return;
      }

      const displayName = displayNamesRef.current.get(playbookId);
      if (!displayName) {
        reportFailure();
        return;
      }

      // One ordinary chat turn naming the playbook; the agent loop picks the capability. No retry.
      void (async () => {
        try {
          await sendChatTurn(`Run the ${displayName} playbook`);
        } catch (err) {
          // `@spaarke/auth` throws ApiError for a non-2xx, and AuthError once its 401 retries are spent.
          if (isApiError(err)) {
            reportFailure(err.status);
            return;
          }
          if (isAuthFailure(err)) {
            reportFailure(401);
            return;
          }
          // Log structurally only — error objects can leak headers/URLs.
          console.error(
            "[ConversationPane] playbook chat turn threw:",
            err instanceof Error ? err.name : "unknown"
          );
          reportFailure();
        }
      })();
    },
    [chatSessionId, inject, sendChatTurn]
  );

  /**
   * Open the `sprk_playbooklibrary` Code Page modal (target: 2). Follows the
   * proven Xrm frame-walk + navigateTo pattern (ADR-021/ADR-028 precedent).
   * Also invoked by the `/playbooks` hard slash (browse mode, empty ids).
   */
  const handleOpenLibraryModal = React.useCallback((sessionAttachmentIds: string[]): void => {
    // Shared cross-frame walker (task 081 / C-8).
    const nav: { navigateTo?: (...args: unknown[]) => Promise<unknown> } | null =
      (getXrm('navigation')?.Navigation as { navigateTo?: (...args: unknown[]) => Promise<unknown> } | undefined) ?? null;

    if (!nav?.navigateTo) {
      console.warn(
        "[ConversationPane] Open Library: Xrm.Navigation unavailable — running outside Dataverse host."
      );
      return;
    }

    const parts: string[] = [];
    if (sessionAttachmentIds.length > 0) {
      parts.push(`sessionAttachmentIds=${encodeURIComponent(sessionAttachmentIds.join(","))}`);
    }
    const data = parts.join("&");

    try {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (nav.navigateTo as any)(
        {
          pageType: "webresource",
          webresourceName: "sprk_playbooklibrary",
          data,
        },
        {
          target: 2,
          width: { value: 85, unit: "%" },
          height: { value: 85, unit: "%" },
          title: "Playbook Library",
        }
      ).catch?.((err: unknown) => {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const code = (err as any)?.errorCode;
        // errorCode 2 = user-cancelled (modal closed); ignore.
        if (code !== 2) {
          console.warn("[ConversationPane] Open Library: navigateTo error:", code ?? "unknown");
        }
      });
    } catch (err) {
      console.warn(
        "[ConversationPane] Open Library: navigateTo threw synchronously:",
        err instanceof Error ? err.name : "unknown"
      );
    }
  }, []);

  // Stable controller identity (Step 9.5 review).
  return React.useMemo(
    () => ({ handlePlaybookOptions, handleSelectPlaybook, handleOpenLibraryModal }),
    [handlePlaybookOptions, handleSelectPlaybook, handleOpenLibraryModal]
  );
}
