/**
 * useAttachments — attachment-chip lifecycle mirror + promotion queue for the
 * ConversationPane host. Extracted from ConversationPane.tsx by
 * ai-architecture-redesign-r1 task 045 (FR-P3-06 thin-host decomposition).
 *
 * Owns (semantics preserved verbatim):
 *   - The read-only chip mirror keyed off SprkChat's `onAttachmentsChanged`
 *     (SprkChat's `useChatFileAttachment` still owns the chip lifecycle).
 *   - Debounced inline file-confirmation messages on ready transitions
 *     (R5 task 020 / D2-11) + `context.files_staged` PaneEventBus dispatch.
 *   - Held-file capture (`onAttachmentReady`) + the R7 12.3a AUTO-PROMOTE
 *     effect: sequential `/documents` promotion with retry (max 2 attempts,
 *     1 s backoff; G-P1 Defect-2/3 hardening — parallel POSTs raced the
 *     session-manifest read-modify-write server-side).
 *   - The per-file remove cascade (`onAttachmentRemoved`).
 *   - `sessionAttachmentCount` — manifest-promoted ∪ composer-ready (G-P1
 *     round-2 fix: the composer strip empties on stream completion while the
 *     session manifest still holds the files; attachment-requiring chips gate
 *     on the SESSION count).
 *   - `handleBeforeSendMessage` — outbound tracking + the once-per-turn
 *     multi-file combined-summary interjection (R5 FR-03).
 *
 * ADR-015: logs carry chip ids/filenames/status codes only — never extracted
 * text or raw error messages. ADR-028: `authenticatedFetch` for one-shot BFF
 * calls. ADR-039: NO client-side intent detection — natural language flows to
 * the agent turn unchanged; the deterministic interjection is presentation.
 */

import * as React from "react";
import type { AttachmentChip, ChatAttachment, IChatMessage } from "@spaarke/ui-components";
import type { ContextPaneEvent } from "@spaarke/ai-widgets";
import { isApiError } from "@spaarke/auth";
import type { EventBatchMachine } from "./useEventBatch";
import {
  routeSummarizeIntent,
  buildFileConfirmationMessage,
  buildMultiFileSummarizeInterjection,
  makeLocalAssistantMessage,
  makeFileStatusMessage,
  escapeMarkdown,
} from "./summarizeRouting";

const READY_CONFIRMATION_DEBOUNCE_MS = 250;
const MAX_PROMOTE_ATTEMPTS = 2;
const PROMOTE_RETRY_DELAY_MS = 1000;

/** Tells the user which of the attached files are not in the conversation. */
export function buildFilesNotAddedMessage(filenames: string[], noRoom: boolean): string {
  const names = filenames.map((name) => `"${escapeMarkdown(name)}"`).join(", ");
  return noRoom
    ? `I couldn't add ${names} — this conversation already holds as many files as it can.`
    : `I couldn't add ${names} to this conversation. You can try attaching ${filenames.length === 1 ? "it" : "them"} again.`;
}

const TOO_MANY_FILES_CODE = "summarize.too-many-files";

/** A thrown `ApiError` with a 5xx status — the server-side failures a promote retry can outlast. */
function isRetryableHttpFailure(err: unknown): boolean {
  return isApiError(err) && err.status >= 500;
}

export interface AttachmentsDeps {
  bffBaseUrl: string;
  chatSessionId: string | null;
  /** Whether the host has an active workspace document context. */
  hasActiveWorkspaceDocument: boolean;
  /**
   * ai-advanced-capabilities-analysis-hub-r1 task 024 (spec FR-08): true when the chat already
   * has prior messages at the moment a file attaches — i.e. a "live" chat, not a brand-new empty
   * one. Gates the new-session vs add-to-current-session prompt: a fresh/empty chat has nothing
   * to preserve, so the file just attaches normally (no prompt).
   */
  hasPriorMessages: boolean;
  authenticatedFetch: (input: string, init?: RequestInit) => Promise<Response>;
  /** PaneEventBus dispatch (context channel `files_staged`). */
  dispatch: (channel: "context", event: ContextPaneEvent) => void;
  /** Single-slot injection (ready confirmations + interjections). */
  inject: (message: IChatMessage) => void;
  /** The Event-path batching machine (membership/settlement seams). */
  eventBatch: EventBatchMachine;
  /**
   * Wave 3 Part 1 (UAT-R3 Test #1 real repro): invoked with the server session-file id the instant a
   * chat attachment is promoted to a `ChatSessionFile` via `POST /documents` (the 202's `documentId`).
   * The host caches it as the session's ACTIVE source document (most-recent-upload-wins) so "Open in
   * Compose" opens THAT uploaded file — even when it was never mounted in Compose — instead of seeding
   * the assistant message prose. Mirrors the server-side `session.ActiveDocument` set on the same
   * upload (Wave 2). Optional — omitted by callers that don't track an active source document.
   */
  onSessionFileUploaded?: (info: { sessionFileId: string; fileName: string }) => void;
}

/**
 * task 024 (spec FR-08): file(s) attached to a LIVE chat (prior messages already exist) that are
 * awaiting an explicit new-session vs add-to-current-session decision. `filenames` covers the
 * whole in-flight attach gesture — a second file dropped before the first is decided EXTENDS the
 * same batch/dialog rather than opening a second prompt.
 */
export interface PendingFileSessionChoice {
  filenames: string[];
}

export interface AttachmentsController {
  attachmentChips: AttachmentChip[];
  /** Visible chip count (extracting + ready + error) — "files attached" intent. */
  uploadedFileCount: number;
  /** Manifest-promoted ∪ composer-ready — the Click-precondition count. */
  sessionAttachmentCount: number;
  /** Count of chips promoted to server-side session files ("N indexed"). */
  promotedCount: number;
  /**
   * True while any ready chip's `/documents` promotion POST is in flight. The
   * composer lock (#2b, UAT 2026-07-18) gates on this so a typed instruction
   * can't be sent during the upload/classify window and silently dropped —
   * SprkChat's own `extracting`/`streaming` locks cover the client-extract and
   * agent-turn windows, but the promotion POST sits between them uncovered.
   */
  isPromoting: boolean;
  handleAttachmentsChanged: (chips: AttachmentChip[]) => void;
  handleAttachmentRemoved: (chip: AttachmentChip, index: number) => void;
  handleAttachmentReady: (attachment: ChatAttachment) => void;
  handleBeforeSendMessage: (messageText: string) => void;
  /** Session-created reset for all per-session refs + promotion state. */
  resetForSession: () => void;
  /** task 024: non-null while file(s) attached to a live chat await a new-session/add-to-current choice. */
  pendingFileSessionChoice: PendingFileSessionChoice | null;
  /** "Add to current session" — resumes normal auto-promotion for the pending file(s) into THIS session. */
  chooseAddToCurrentSession: () => void;
  /**
   * "New session" — queues the pending file(s) for carry-over into whatever session becomes
   * current next. Does NOT itself start a new session (no new client-side session/fork logic per
   * task constraint) — the caller (ConversationPane) switches sessions via its existing
   * `handleNewSession` seam immediately after calling this.
   */
  prepareFilesForNewSession: () => void;
  /** Dismiss without deciding — the file(s) stay attached but unpromoted (no silent default). */
  dismissFileSessionChoice: () => void;
}

export function useAttachments(deps: AttachmentsDeps): AttachmentsController {
  const {
    bffBaseUrl,
    chatSessionId,
    hasActiveWorkspaceDocument,
    hasPriorMessages,
    authenticatedFetch,
    dispatch,
    inject,
    eventBatch,
    onSessionFileUploaded,
  } = deps;
  // Destructured stable methods (each is a stable useCallback inside
  // useEventBatch) so dependency arrays below key on the functions, not the
  // controller object identity (Step 9.5 review — restores the monolith's
  // effect-timing fidelity).
  const {
    noteChipsChanged,
    noteChipRemoved,
    markEventFilePromotionFailed,
    queueDocumentUploadedEvent,
    noteOutboundMessage,
    fireForPromotedFile,
  } = eventBatch;

  const [attachmentChips, setAttachmentChips] = React.useState<AttachmentChip[]>([]);
  const [promotedChipIds, setPromotedChipIds] = React.useState<ReadonlySet<string>>(
    () => new Set<string>()
  );
  // #2b (UAT 2026-07-18): rendered mirror of `pendingPromotionIdsRef` so the host
  // can lock the composer while a promotion POST is in flight (see `isPromoting`).
  const [isPromoting, setIsPromoting] = React.useState(false);

  // Held original Files (keyed by filename) so the auto-promote effect can
  // POST multipart binary. SprkChat forwards the original `File` reference
  // through `ChatAttachment.file`; TXT/MD fall back to a synthetic File.
  const heldFilesRef = React.useRef<Map<string, File>>(new Map());

  // Once-per-id tracking for ready-transition side effects.
  const dispatchedReadyIdsRef = React.useRef<Set<string>>(new Set());
  const confirmedReadyIdsRef = React.useRef<Set<string>>(new Set());

  // Ready-batch debounce — one consolidated "I have your N files" message.
  const readyConfirmationTimerRef = React.useRef<ReturnType<typeof setTimeout> | null>(null);
  const pendingConfirmFilenamesRef = React.useRef<string[]>([]);

  // Once-per-turn guard for the multi-file combined-summary interjection.
  const emittedSummarizeInterjectionKeysRef = React.useRef<Set<string>>(new Set());

  // Promotion concurrency + attempt bookkeeping (R7 12.3a + 2026-07-04 hardening).
  const pendingPromotionIdsRef = React.useRef<Set<string>>(new Set());
  /** Chips whose file could not be added. The user was told, so they are not sent again; a file attached again is a new chip. */
  const failedPromotionIdsRef = React.useRef<Set<string>>(new Set());
  /** The conversation on screen, which can change while a file is sent. */
  const shownSessionIdRef = React.useRef(chatSessionId);
  React.useEffect(() => {
    shownSessionIdRef.current = chatSessionId;
  }, [chatSessionId]);

  // ── task 024 (spec FR-08): new-session vs add-to-current prompt ──────────
  //
  // A chip whose id is in `excludedFromAutoPromoteChipIdsRef` is skipped by the auto-promote
  // effect below until the user decides. It stays in the set forever once the decision is
  // "new session" (that file is carried over separately, never promoted into THIS session); it
  // is REMOVED from the set on "add to current" (the normal auto-promote effect then picks it up
  // on its next run). `pendingFileSessionChoiceQueueRef` mirrors the pending batch into render
  // state so ConversationPane can show the dialog.
  const excludedFromAutoPromoteChipIdsRef = React.useRef<Set<string>>(new Set());
  const [pendingChoiceQueue, setPendingChoiceQueue] = React.useState<
    Array<{ id: string; filename: string }>
  >([]);
  // Ref mirror of `pendingChoiceQueue`, read (never mutated-with-side-effects) inside the choice
  // resolvers below — keeps those resolvers free of side effects INSIDE a setState updater
  // callback (React 18/19 StrictMode may double-invoke updater functions to surface impurity).
  const pendingChoiceQueueRef = React.useRef<Array<{ id: string; filename: string }>>([]);

  // Carry-over: file(s) queued by `prepareFilesForNewSession` for promotion into whichever
  // session becomes current next. MUST survive `resetForSession()` (the session-created reset
  // fires as PART OF the switch this queue is waiting for) — never added to that method's clear
  // list. `newSessionCarryoverArmedRef` + `carryoverFromSessionIdRef` let the effect below detect
  // the moment the switch actually completes (chatSessionId becomes non-null and different from
  // the session that was current when "new session" was chosen).
  const carryOverQueueRef = React.useRef<Array<{ filename: string; file: File }>>([]);
  const newSessionCarryoverArmedRef = React.useRef<boolean>(false);
  const carryoverFromSessionIdRef = React.useRef<string | null>(null);

  const uploadedFileCount = attachmentChips.length;

  const sessionAttachmentCount = React.useMemo(() => {
    const ids = new Set<string>(promotedChipIds);
    for (const chip of attachmentChips) {
      if (chip.status === "ready") ids.add(chip.id);
    }
    return ids.size;
  }, [attachmentChips, promotedChipIds]);

  // Cleanup the debounce timer on unmount.
  React.useEffect(() => {
    return () => {
      if (readyConfirmationTimerRef.current !== null) {
        clearTimeout(readyConfirmationTimerRef.current);
      }
    };
  }, []);

  // A ref, so that a switch to another chat does not give the callback below a new identity, which would take the
  // chips already attached as new ones. The injector is taken when a confirmation is armed: it is said in that chat.
  const injectRef = React.useRef(inject);
  injectRef.current = inject;

  /** SprkChat `onAttachmentsChanged` — mirror + ready-transition side effects. */
  const handleAttachmentsChanged = React.useCallback(
    (chips: AttachmentChip[]) => {
      setAttachmentChips(chips);

      // Detect ready transitions (once per id; the chip array alone can't
      // express transitions — a chip is 'ready' on its FIRST ready render).
      const readyChipsThisTick: AttachmentChip[] = [];
      for (const chip of chips) {
        if (chip.status !== "ready") continue;
        if (dispatchedReadyIdsRef.current.has(chip.id)) continue;
        readyChipsThisTick.push(chip);
        dispatchedReadyIdsRef.current.add(chip.id);
      }

      // Prune per-id refs for removed chips so re-add re-fires.
      const currentIds = new Set(chips.map((c) => c.id));
      for (const id of Array.from(dispatchedReadyIdsRef.current)) {
        if (!currentIds.has(id)) dispatchedReadyIdsRef.current.delete(id);
      }
      for (const id of Array.from(confirmedReadyIdsRef.current)) {
        if (!currentIds.has(id)) confirmedReadyIdsRef.current.delete(id);
      }

      // Event-path gesture membership (count-complete batching, task 022b).
      noteChipsChanged(chips);

      // task 024 (spec FR-08): a file attached to a LIVE chat (prior messages already exist)
      // needs an explicit new-session vs add-to-current decision before it may auto-promote.
      // Exclude it from the auto-promote effect below and add it to the pending-choice batch —
      // a second file arriving before the first is decided EXTENDS the same batch/dialog rather
      // than opening a second prompt (see PendingFileSessionChoice doc).
      if (readyChipsThisTick.length > 0 && hasPriorMessages) {
        const newlyPending: Array<{ id: string; filename: string }> = [];
        for (const chip of readyChipsThisTick) {
          excludedFromAutoPromoteChipIdsRef.current.add(chip.id);
          newlyPending.push({ id: chip.id, filename: chip.filename });
        }
        const nextQueue = [...pendingChoiceQueueRef.current, ...newlyPending];
        pendingChoiceQueueRef.current = nextQueue;
        setPendingChoiceQueue(nextQueue);
      }

      // Side effect 1: debounced inline confirmation message.
      if (readyChipsThisTick.length > 0) {
        for (const chip of readyChipsThisTick) {
          if (confirmedReadyIdsRef.current.has(chip.id)) continue;
          confirmedReadyIdsRef.current.add(chip.id);
          pendingConfirmFilenamesRef.current.push(chip.filename);
        }
        if (readyConfirmationTimerRef.current !== null) {
          clearTimeout(readyConfirmationTimerRef.current);
        }
        const sayInThisChat = injectRef.current;
        readyConfirmationTimerRef.current = setTimeout(() => {
          const filenames = pendingConfirmFilenamesRef.current;
          pendingConfirmFilenamesRef.current = [];
          readyConfirmationTimerRef.current = null;
          const body = buildFileConfirmationMessage(filenames);
          if (body !== null) {
            // P1-5: compact, collapsed-by-default file entry (was a full chat bubble).
            sayInThisChat(makeFileStatusMessage(body, filenames.length === 1 ? "File attached" : `${filenames.length} files attached`));
          }
        }, READY_CONFIRMATION_DEBOUNCE_MS);
      }

      // Side effect 2: `context.files_staged` dispatch (R5 task 016; ADR-030
      // typed cast at the dispatch boundary).
      if (readyChipsThisTick.length > 0) {
        const payload: ContextPaneEvent = {
          type: "files_staged",
          stagedFileIds: readyChipsThisTick.map((c) => c.id),
        };
        dispatch("context", payload);
      }
    },
    [dispatch, noteChipsChanged, hasPriorMessages]
  );

  /**
   * SprkChat `onAttachmentRemoved` — per-file dismiss cascade. Per-file
   * manifest/index cleanup endpoints do not exist yet (R5 task 020 deferral);
   * session-end cleanup (R5 task 007 HostedService) reconciles. Logged so the
   * gap stays observable.
   */
  const handleAttachmentRemoved = React.useCallback(
    (chip: AttachmentChip, _index: number) => {
      dispatchedReadyIdsRef.current.delete(chip.id);
      confirmedReadyIdsRef.current.delete(chip.id);
      noteChipRemoved(chip.id);
      heldFilesRef.current.delete(chip.filename);
      setPromotedChipIds((prev) => {
        if (!prev.has(chip.id)) return prev;
        const next = new Set(prev);
        next.delete(chip.id);
        return next;
      });

      if (chatSessionId !== null) {
        // eslint-disable-next-line no-console
        console.info(
          "[ConversationPane] file-chip dismissed; awaiting per-file cleanup endpoint",
          { sessionId: chatSessionId, fileId: chip.id, filename: chip.filename }
        );
      }
    },
    [chatSessionId, noteChipRemoved]
  );

  /**
   * SprkChat `onAttachmentReady` — capture the original `File` (preferred
   * path: `ChatAttachment.file`; fallback: synthetic File from textContent,
   * which works for TXT/MD but not PDF/DOCX) so the auto-promote effect can
   * POST multipart binary.
   */
  const handleAttachmentReady = React.useCallback((attachment: ChatAttachment) => {
    try {
      const heldFile: File =
        attachment.file ??
        new File([attachment.textContent], attachment.filename, {
          type: attachment.contentType || "text/plain",
        });
      heldFilesRef.current.set(attachment.filename, heldFile);
    } catch {
      // Defensive: File construction failed — the promotion step surfaces a
      // descriptive error; the user can fall back to the upload prompt flow.
    }
  }, []);

  /**
   * Auto-promote ready chips (R7 Wave 12.3 Phase 12.3a): promote each ready
   * chip once, as soon as a session id exists and a held File is available.
   * Sequential (never parallel) per the G-P1 manifest-race hardening.
   */
  React.useEffect(() => {
    if (chatSessionId === null) return;

    const skipReasons = attachmentChips.map((c) => {
      if (c.status !== "ready") return { id: c.id, name: c.filename, skip: `status=${c.status}` };
      if (promotedChipIds.has(c.id)) return { id: c.id, name: c.filename, skip: "already-promoted" };
      if (pendingPromotionIdsRef.current.has(c.id)) return { id: c.id, name: c.filename, skip: "pending" };
      if (failedPromotionIdsRef.current.has(c.id)) return { id: c.id, name: c.filename, skip: "failed" };
      if (!heldFilesRef.current.has(c.filename)) return { id: c.id, name: c.filename, skip: "no-heldFile" };
      // task 024: awaiting (or resolved to "new session", which carries the file over separately —
      // see prepareFilesForNewSession) the live-chat new-session/add-to-current decision.
      if (excludedFromAutoPromoteChipIdsRef.current.has(c.id)) {
        return { id: c.id, name: c.filename, skip: "awaiting-session-choice" };
      }
      return { id: c.id, name: c.filename, skip: null as string | null };
    });
    const eligible = skipReasons.filter((r) => r.skip === null);
    if (attachmentChips.length > 0) {
      // ADR-015 tier-1 safe — filenames + statuses only.
      console.log(
        "[ConversationPane] auto-promote scan: chips=%d eligible=%d skipped=%o",
        attachmentChips.length,
        eligible.length,
        skipReasons.filter((r) => r.skip !== null).map((r) => ({ file: r.name, why: r.skip }))
      );
    }
    if (eligible.length === 0) return;

    const documentsUrl = `${bffBaseUrl.replace(/\/$/, "")}/api/ai/chat/sessions/${encodeURIComponent(chatSessionId)}/documents`;

    // Mark all eligible chips pending UP FRONT so an overlapping effect run
    // cannot double-start one.
    const queue: Array<{ chipId: string; chipFilename: string }> = [];
    for (const { id: chipId, name: chipFilename } of eligible) {
      if (!heldFilesRef.current.has(chipFilename)) continue; // defensive re-check
      pendingPromotionIdsRef.current.add(chipId);
      queue.push({ chipId, chipFilename });
    }

    const notAdded: string[] = [];
    let noRoom = false;

    // One attempt; "retry" when the failure is one a second attempt can outlast.
    const attemptPromotion = async (
      chipId: string,
      chipFilename: string,
      heldFile: File,
      attemptNumber: number
    ): Promise<"added" | "retry" | "failed"> => {
      let response: Response;
      try {
        console.log(
          "[ConversationPane] /documents promote attempt %d/%d — filename:%s heldFileSize:%d heldFileType:%s",
          attemptNumber,
          MAX_PROMOTE_ATTEMPTS,
          chipFilename,
          heldFile.size,
          heldFile.type
        );
        const form = new FormData();
        form.append("file", heldFile, heldFile.name);
        response = await authenticatedFetch(documentsUrl, { method: "POST", body: form });
      } catch (err) {
        // ADR-015: error name + classification only, never the message.
        const errName = err instanceof Error ? err.name : "unknown";
        const errKind = err instanceof TypeError ? "network-or-cors" : errName;
        console.error(
          "[ConversationPane] /documents promote threw — attempt:%d filename:%s errName:%s errKind:%s",
          attemptNumber,
          chipFilename,
          errName,
          errKind
        );
        if (isApiError(err) && err.problemDetails?.errorCode === TOO_MANY_FILES_CODE) noRoom = true;
        // authenticatedFetch THROWS ApiError for a non-OK response, so a 5xx is retried here (4xx won't
        // succeed on retry).
        return errKind === "network-or-cors" || isRetryableHttpFailure(err) ? "retry" : "failed";
      }
      if (!response.ok) {
        console.error(
          "[ConversationPane] /documents promote failed — attempt:%d status:%d filename:%s",
          attemptNumber,
          response.status,
          chipFilename
        );
        return response.status >= 500 || response.status === 0 ? "retry" : "failed";
      }
      console.log(
        "[ConversationPane] /documents promote OK — attempt:%d filename:%s",
        attemptNumber,
        chipFilename
      );
      // The file is in the conversation it was sent to. The user has opened another one: nothing to keep or announce there.
      if (shownSessionIdRef.current !== chatSessionId) return "added";
      setPromotedChipIds((prev) => {
        if (prev.has(chipId)) return prev;
        const next = new Set(prev);
        next.add(chipId);
        return next;
      });
      // The 202 body's documentId is the session-file id the Event
      // endpoint's `fileIds` contract requires. Tolerant parse: a missing
      // body skips the Event leg (promotion itself succeeded).
      try {
        const uploadJson = (await response.json()) as { documentId?: string };
        const documentId =
          typeof uploadJson?.documentId === "string" && uploadJson.documentId.length > 0
            ? uploadJson.documentId
            : null;
        if (shownSessionIdRef.current !== chatSessionId) return "added";
        if (documentId !== null) {
          queueDocumentUploadedEvent(chipId, documentId);
          // Wave 3 Part 1 (Test #1 real repro): mirror the server-side session.ActiveDocument set on
          // this same upload — cache the just-promoted file as the active source document so "Open in
          // Compose" opens THAT file (compose.upload) even when it was never mounted in Compose.
          onSessionFileUploaded?.({ sessionFileId: documentId, fileName: chipFilename });
        } else {
          markEventFilePromotionFailed(chipId);
        }
      } catch {
        markEventFilePromotionFailed(chipId);
      }
      return "added";
    };

    const promoteOne = async (chipId: string, chipFilename: string): Promise<void> => {
      try {
        const heldFile = heldFilesRef.current.get(chipFilename);
        if (!heldFile) return;
        for (let attemptNumber = 1; attemptNumber <= MAX_PROMOTE_ATTEMPTS; attemptNumber++) {
          const outcome = await attemptPromotion(chipId, chipFilename, heldFile, attemptNumber);
          if (outcome === "added") return;
          if (outcome === "failed") break;
          if (attemptNumber < MAX_PROMOTE_ATTEMPTS) {
            await new Promise((resolve) => setTimeout(resolve, PROMOTE_RETRY_DELAY_MS));
          }
          // Removed by the user, or the conversation was changed: nothing to send or to tell.
          if (heldFilesRef.current.get(chipFilename) !== heldFile) return;
        }
        // Settle the chip out of the Event gesture batch, so the other files of the batch do not wait for it.
        failedPromotionIdsRef.current.add(chipId);
        markEventFilePromotionFailed(chipId);
        if (heldFilesRef.current.get(chipFilename) === heldFile) notAdded.push(chipFilename);
      } finally {
        pendingPromotionIdsRef.current.delete(chipId);
      }
    };

    setIsPromoting(true);
    void (async () => {
      try {
        for (const item of queue) {
          await promoteOne(item.chipId, item.chipFilename);
        }
        // Said only in the conversation the files were sent to.
        if (notAdded.length > 0 && shownSessionIdRef.current === chatSessionId) inject(makeLocalAssistantMessage(buildFilesNotAddedMessage(notAdded, noRoom)));
      } finally {
        // Clear only when no promotions remain in flight (a later effect run may
        // have started its own batch that this one must not prematurely unlock).
        if (pendingPromotionIdsRef.current.size === 0) setIsPromoting(false);
      }
    })();
  }, [
    chatSessionId,
    attachmentChips,
    promotedChipIds,
    authenticatedFetch,
    bffBaseUrl,
    inject,
    queueDocumentUploadedEvent,
    markEventFilePromotionFailed,
    onSessionFileUploaded,
    // task 024: `excludedFromAutoPromoteChipIdsRef` is a ref (mutating it alone doesn't re-run this
    // effect) — `pendingChoiceQueue` is the state proxy for "a choice was just resolved," so a chip
    // un-excluded by `chooseAddToCurrentSession` is re-evaluated for eligibility on the same tick.
    pendingChoiceQueue,
  ]);

  /**
   * task 024 (spec FR-08) — promote a carried-over file (held from the PRIOR session, chosen via
   * "new session") into the NEW session. No chip exists for this file in the new session's own
   * strip (SprkChat remounted with zero attachments), so this mirrors `promoteOne` above minus
   * the chip-id bookkeeping, and settles the Event-path gesture via `fireForPromotedFile` — the
   * SAME synthetic-batch seam `spaarkeai-compose-r2`'s manual Browse ingest ceremony uses for a
   * file promoted outside the attachment strip. `sameUpload`: an earlier file of this carry-over started the upload.
   * Resolves true when the file was handed to the Event path.
   */
  const promoteCarryOverFile = React.useCallback(
    async (targetSessionId: string, filename: string, file: File, sameUpload: boolean): Promise<boolean> => {
      const documentsUrl = `${bffBaseUrl.replace(/\/$/, "")}/api/ai/chat/sessions/${encodeURIComponent(targetSessionId)}/documents`;
      for (let attemptNumber = 1; attemptNumber <= MAX_PROMOTE_ATTEMPTS; attemptNumber++) {
        try {
          const form = new FormData();
          form.append("file", file, file.name);
          const response = await authenticatedFetch(documentsUrl, { method: "POST", body: form });
          if (!response.ok) {
            console.error(
              "[ConversationPane] carry-over /documents promote failed — attempt:%d status:%d filename:%s",
              attemptNumber,
              response.status,
              filename
            );
            const shouldRetry =
              attemptNumber < MAX_PROMOTE_ATTEMPTS && (response.status >= 500 || response.status === 0);
            if (shouldRetry) {
              await new Promise((resolve) => setTimeout(resolve, PROMOTE_RETRY_DELAY_MS));
              continue;
            }
            inject(
              makeLocalAssistantMessage(
                `I started a new session but couldn't attach "${escapeMarkdown(filename)}" — you can try attaching it again here.`
              )
            );
            return false;
          }
          const uploadJson = (await response.json()) as { documentId?: string };
          const documentId =
            typeof uploadJson?.documentId === "string" && uploadJson.documentId.length > 0
              ? uploadJson.documentId
              : null;
          if (shownSessionIdRef.current !== targetSessionId) return false;
          inject(makeFileStatusMessage(`Started a new session with "${filename}".`, "File attached"));
          if (documentId === null) return false;
          onSessionFileUploaded?.({ sessionFileId: documentId, fileName: filename });
          fireForPromotedFile(documentId, { sameUpload });
          return true;
        } catch (err) {
          const errName = err instanceof Error ? err.name : "unknown";
          const errKind = err instanceof TypeError ? "network-or-cors" : errName;
          console.error(
            "[ConversationPane] carry-over /documents promote threw — attempt:%d filename:%s errKind:%s",
            attemptNumber,
            filename,
            errKind
          );
          // authenticatedFetch THROWS ApiError for a non-OK response — retry a thrown 5xx as above.
          const shouldRetry =
            attemptNumber < MAX_PROMOTE_ATTEMPTS && (errKind === "network-or-cors" || isRetryableHttpFailure(err));
          if (shouldRetry) {
            await new Promise((resolve) => setTimeout(resolve, PROMOTE_RETRY_DELAY_MS));
            continue;
          }
          inject(
            makeLocalAssistantMessage(
              `I started a new session but couldn't attach "${escapeMarkdown(filename)}" — you can try attaching it again here.`
            )
          );
          return false;
        }
      }
      return false;
    },
    [authenticatedFetch, bffBaseUrl, inject, onSessionFileUploaded, fireForPromotedFile]
  );

  // Fires once the session switch a "new session" choice triggered actually completes —
  // `chatSessionId` becomes non-null and differs from the session that was current when the
  // choice was made. `carryOverQueueRef`/`newSessionCarryoverArmedRef`/`carryoverFromSessionIdRef`
  // deliberately are NOT cleared by `resetForSession` (the session-created reset fires as PART OF
  // this switch) — see their declarations above.
  React.useEffect(() => {
    if (!newSessionCarryoverArmedRef.current) return;
    if (chatSessionId === null) return;
    if (chatSessionId === carryoverFromSessionIdRef.current) return;

    const queue = carryOverQueueRef.current;
    carryOverQueueRef.current = [];
    newSessionCarryoverArmedRef.current = false;
    carryoverFromSessionIdRef.current = null;
    const targetSessionId = chatSessionId;

    void (async () => {
      // Sequential (never parallel) — mirrors the G-P1 manifest-race hardening in the main
      // auto-promote effect above. The files are one upload: the first one handed on starts it.
      let started = false;
      for (const item of queue) {
        if (await promoteCarryOverFile(targetSessionId, item.filename, item.file, started)) started = true;
      }
    })();
  }, [chatSessionId, promoteCarryOverFile]);

  /** task 024: "Add to current session" — resumes normal auto-promotion for the pending batch. */
  const chooseAddToCurrentSession = React.useCallback((): void => {
    for (const { id } of pendingChoiceQueueRef.current) {
      excludedFromAutoPromoteChipIdsRef.current.delete(id);
    }
    pendingChoiceQueueRef.current = [];
    setPendingChoiceQueue([]);
  }, []);

  /**
   * task 024: "New session" — queues the pending batch's held files for carry-over and arms the
   * session-switch detector. Does NOT start a new session itself (ConversationPane's existing
   * `handleNewSession` seam does that, immediately after calling this) — no new client-side
   * session or fork logic is introduced here.
   */
  const prepareFilesForNewSession = React.useCallback((): void => {
    const pending = pendingChoiceQueueRef.current;
    for (const { filename } of pending) {
      const file = heldFilesRef.current.get(filename);
      if (file) carryOverQueueRef.current.push({ filename, file });
    }
    if (pending.length > 0) {
      newSessionCarryoverArmedRef.current = true;
      carryoverFromSessionIdRef.current = chatSessionId;
    }
    pendingChoiceQueueRef.current = [];
    setPendingChoiceQueue([]);
  }, [chatSessionId]);

  /** task 024: dismiss without deciding — no silent default; the file(s) stay attached, unpromoted. */
  const dismissFileSessionChoice = React.useCallback((): void => {
    console.info(
      "[ConversationPane] file-session prompt dismissed without a decision — pending file(s) stay attached but unpromoted"
    );
    pendingChoiceQueueRef.current = [];
    setPendingChoiceQueue([]);
  }, []);

  /**
   * SprkChat `onBeforeSendMessage` — synchronous BEFORE-send hook. Tracks the
   * outbound message (typed-command twin + playbook-options originalMessage)
   * and emits the once-per-turn multi-file combined-summary interjection.
   *
   * ADR-039 (task 023 / FR-P1-04): NO client-side intent detection here —
   * natural language flows to the agent turn unchanged; chips dispatch by
   * binding_id (Click); uploads fire Event-path rules server-side.
   */
  const handleBeforeSendMessage = React.useCallback(
    (messageText: string): void => {
      noteOutboundMessage(messageText);

      const decision = routeSummarizeIntent(messageText, {
        uploadedFileCount,
        hasActiveWorkspaceDocument,
      });

      // Only the session-files branch with a multi-file payload emits the
      // combined-summary interjection (single-file uses the per-file affordance).
      if (decision.kind !== "session-files") return;
      if (uploadedFileCount < 2) return;

      const readyIds = attachmentChips
        .filter((c) => c.status === "ready")
        .map((c) => c.id)
        .sort()
        .join("|");
      const turnKey = `${messageText.trim().toLowerCase()}::${readyIds}`;
      if (emittedSummarizeInterjectionKeysRef.current.has(turnKey)) return;
      emittedSummarizeInterjectionKeysRef.current.add(turnKey);

      const interjectionBody = buildMultiFileSummarizeInterjection(uploadedFileCount);
      if (interjectionBody === null) return;

      inject(makeLocalAssistantMessage(interjectionBody));
    },
    [noteOutboundMessage, uploadedFileCount, hasActiveWorkspaceDocument, attachmentChips, inject]
  );

  /**
   * Session-created reset (R5 task 020 / 036 semantics preserved).
   *
   * task 024: `excludedFromAutoPromoteChipIdsRef` + `pendingChoiceQueue` are session-scoped (the
   * new session's chip ids will differ) and ARE cleared here. `carryOverQueueRef` /
   * `newSessionCarryoverArmedRef` / `carryoverFromSessionIdRef` are DELIBERATELY NOT cleared —
   * this reset fires as PART OF the very session-switch the carry-over effect is waiting to
   * detect; clearing them here would silently drop the "new session" file(s).
   */
  const resetForSession = React.useCallback((): void => {
    emittedSummarizeInterjectionKeysRef.current.clear();
    dispatchedReadyIdsRef.current.clear();
    confirmedReadyIdsRef.current.clear();
    pendingConfirmFilenamesRef.current = [];
    heldFilesRef.current.clear();
    failedPromotionIdsRef.current.clear();
    setPromotedChipIds(new Set());
    setIsPromoting(false);
    excludedFromAutoPromoteChipIdsRef.current.clear();
    pendingChoiceQueueRef.current = [];
    setPendingChoiceQueue([]);
    if (readyConfirmationTimerRef.current !== null) {
      clearTimeout(readyConfirmationTimerRef.current);
      readyConfirmationTimerRef.current = null;
    }
  }, []);

  // task 024: derive the render-facing PendingFileSessionChoice from the internal queue.
  const pendingFileSessionChoice = React.useMemo<PendingFileSessionChoice | null>(
    () => (pendingChoiceQueue.length > 0 ? { filenames: pendingChoiceQueue.map((c) => c.filename) } : null),
    [pendingChoiceQueue]
  );

  // Stable controller identity (Step 9.5 review) — changes only when the
  // underlying state values change.
  const promotedCount = promotedChipIds.size;
  return React.useMemo(
    () => ({
      attachmentChips,
      uploadedFileCount,
      sessionAttachmentCount,
      promotedCount,
      isPromoting,
      handleAttachmentsChanged,
      handleAttachmentRemoved,
      handleAttachmentReady,
      handleBeforeSendMessage,
      resetForSession,
      pendingFileSessionChoice,
      chooseAddToCurrentSession,
      prepareFilesForNewSession,
      dismissFileSessionChoice,
    }),
    [
      attachmentChips,
      uploadedFileCount,
      sessionAttachmentCount,
      promotedCount,
      isPromoting,
      handleAttachmentsChanged,
      handleAttachmentRemoved,
      handleAttachmentReady,
      handleBeforeSendMessage,
      resetForSession,
      pendingFileSessionChoice,
      chooseAddToCurrentSession,
      prepareFilesForNewSession,
      dismissFileSessionChoice,
    ]
  );
}
