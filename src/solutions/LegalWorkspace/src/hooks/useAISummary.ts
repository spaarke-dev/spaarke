/**
 * useAISummary — fetches the AI summary for one Updates Feed event (#3835).
 *
 * Calls `POST /api/workspace/ai/summary` (WorkspaceAiEndpoints) through the
 * shared `authenticatedFetch`, the same way the rest of LegalWorkspace calls the
 * BFF: the URL is `getBffBaseUrl()` (host only) + the `/api/...` route.
 *
 * Contract:
 *   - Pass the chosen event id, or `null` while no summary is wanted. A new id
 *     (or `retry()`) starts a fresh request; the previous one is aborted.
 *   - The request is aborted when the id changes or the host unmounts, and a
 *     response that arrives after an abort never touches state.
 *   - Errors are mapped to short user-facing text per status; the response body
 *     and the exception message are never shown.
 *
 * The dialog that shows the result stays presentational (`ActivityFeed/AISummaryDialog`).
 */

import { useCallback, useEffect, useState } from "react";
import { authenticatedFetch } from "../services/authInit";
import { getBffBaseUrl } from "../config/runtimeConfig";

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

/** AI Summary result as the dialog shows it (mapped from the BFF `AiSummaryResponse`). */
export interface IAISummaryResult {
  /** AI-generated summary text (the BFF's `analysis`). */
  summary: string;
  /** Suggested next steps, as plain text. */
  suggestedActions: string[];
  /** Confidence score (0-1) from the AI model; null when the response carried none that can be shown. */
  confidence: number | null;
}

export interface IUseAISummaryResult {
  result: IAISummaryResult | null;
  /** True from the moment an id is given until its request settles. */
  isLoading: boolean;
  /** User-friendly message, or null. */
  error: string | null;
  /** Re-run the request for the current id. */
  retry: () => void;
}

// ---------------------------------------------------------------------------
// Error text
// ---------------------------------------------------------------------------

const MSG_NOT_FOUND = "This item could not be found or you don't have access to it.";
const MSG_RATE_LIMITED = "Too many requests. Please try again shortly.";
const MSG_UNAVAILABLE = "The AI service is unavailable. Please try again.";
const MSG_GENERIC = "The AI summary could not be generated. Please try again.";

/**
 * Map a thrown value to friendly text. `authenticatedFetch` throws an `ApiError`
 * carrying the HTTP `status` for every non-2xx answer; a network failure is a
 * `TypeError` from `fetch` and has no status. Read `status` structurally so this
 * does not depend on which copy of `@spaarke/auth` created the error.
 */
function toFriendlyError(err: unknown): string {
  const status =
    typeof err === "object" && err !== null && typeof (err as { status?: unknown }).status === "number"
      ? (err as { status: number }).status
      : undefined;

  if (status === 404) return MSG_NOT_FOUND;
  if (status === 429) return MSG_RATE_LIMITED;
  if (status === 503 || status === 504) return MSG_UNAVAILABLE;
  if (status === undefined && err instanceof TypeError) return MSG_UNAVAILABLE; // network failure
  return MSG_GENERIC;
}

/**
 * Narrow the 200 body to the dialog's shape; null (shown as an error) when it is not a real summary:
 *   - `isFallback === true`: the BFF answers 200 with canned template text when the playbook cannot
 *     produce an analysis. That text says nothing about this record and is never shown;
 *   - `analysis` missing or blank.
 * A confidence that is not a finite number is dropped (no pill), not shown as 0%.
 */
function toResult(body: unknown): IAISummaryResult | null {
  if (typeof body !== "object" || body === null) return null;
  const { analysis, suggestedActions, confidence, isFallback } = body as Record<string, unknown>;
  if (isFallback === true) return null;
  if (typeof analysis !== "string" || analysis.trim().length === 0) return null;
  return {
    summary: analysis,
    suggestedActions: Array.isArray(suggestedActions)
      ? suggestedActions.filter((a): a is string => typeof a === "string" && a.length > 0)
      : [],
    confidence: typeof confidence === "number" && Number.isFinite(confidence) ? Math.min(Math.max(confidence, 0), 1) : null,
  };
}

// ---------------------------------------------------------------------------
// Hook
// ---------------------------------------------------------------------------

interface ISettled {
  /** `${eventId}:${attempt}` the outcome belongs to. */
  key: string;
  result: IAISummaryResult | null;
  error: string | null;
}

export function useAISummary(eventId: string | null): IUseAISummaryResult {
  const [attempt, setAttempt] = useState(0);
  const [settled, setSettled] = useState<ISettled | null>(null);

  const key = eventId === null ? null : `${eventId}:${attempt}`;

  useEffect(() => {
    if (eventId === null) {
      // Dialog closed: forget the last outcome so reopening the same item refetches from a loading state.
      setSettled(null);
      return;
    }
    const settledKey = `${eventId}:${attempt}`;
    const controller = new AbortController();

    // `void`: the body catches every failure itself, so the promise never rejects.
    void (async () => {
      let outcome: Omit<ISettled, "key">;
      try {
        const response = await authenticatedFetch(`${getBffBaseUrl()}/api/workspace/ai/summary`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ entityType: "sprk_event", entityId: eventId }),
          signal: controller.signal,
        });
        const result = toResult(await response.json());
        outcome = result ? { result, error: null } : { result: null, error: MSG_GENERIC };
      } catch (err) {
        outcome = { result: null, error: toFriendlyError(err) };
      }
      // Closed, switched to another item or retried while in flight: drop the answer.
      if (controller.signal.aborted) return;
      setSettled({ key: settledKey, ...outcome });
    })();

    return () => controller.abort();
  }, [eventId, attempt]);

  const retry = useCallback(() => setAttempt((n) => n + 1), []);

  // Derived, not stored: the first render for a new id already reads as loading,
  // and a stale outcome for a previous id/attempt is never shown.
  const current = key !== null && settled !== null && settled.key === key ? settled : null;

  return {
    result: current?.result ?? null,
    isLoading: key !== null && current === null,
    error: current?.error ?? null,
    retry,
  };
}
