/**
 * useAISummary — the Updates Feed "AI Summary" data hook (#3835).
 *
 * LegalWorkspace has no Jest setup of its own; its source is bundled into this solution (the Console), so
 * it is tested from here (same route as `activityFeedAISummaryDialog.test.tsx`).
 *
 * Pins: a 200 is mapped to the dialog's shape (`analysis` -> `summary`, `confidence` kept); each failure shows
 * friendly text and never the raw response; a response that lands after an abort (closed, another item,
 * unmount) never touches state; retry refetches.
 *
 * Classification (ADR-038 §7): MAINTAIN — the client side of the POST /api/workspace/ai/summary contract.
 */
import { act, renderHook, waitFor } from "@testing-library/react";

const mockAuthenticatedFetch = jest.fn();
jest.mock("../../../../../LegalWorkspace/src/services/authInit", () => ({
  authenticatedFetch: (...args: unknown[]) => mockAuthenticatedFetch(...args),
}));
jest.mock("../../../../../LegalWorkspace/src/config/runtimeConfig", () => ({
  getBffBaseUrl: () => "https://bff.example",
}));

import { useAISummary } from "../../../../../LegalWorkspace/src/hooks/useAISummary";

/** What `authenticatedFetch` throws for a non-2xx answer: an ApiError with the HTTP status. */
function apiError(status: number, message = "RAW SERVER TEXT: stack trace at Foo.Bar()") {
  return Object.assign(new Error(message), { name: "ApiError", status });
}

function okResponse(body: unknown) {
  return { ok: true, status: 200, json: async () => body };
}

const BODY = {
  analysis: "The invoice is 30 days overdue.",
  suggestedActions: ["Reply to the vendor", "Escalate to finance"],
  confidence: 0.82,
  generatedAt: "2026-12-06T10:00:00Z",
};

beforeEach(() => {
  mockAuthenticatedFetch.mockReset();
});

describe("useAISummary", () => {
  it("does nothing while no event is chosen", () => {
    const { result } = renderHook(() => useAISummary(null));
    expect(result.current).toMatchObject({ result: null, isLoading: false, error: null });
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
  });

  it("POSTs the event to the summary endpoint and maps the 200 response", async () => {
    mockAuthenticatedFetch.mockResolvedValue(okResponse(BODY));
    const { result } = renderHook(() => useAISummary("evt-1"));

    // The first render for a chosen id already reads as loading (no empty flash).
    expect(result.current.isLoading).toBe(true);

    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.error).toBeNull();
    expect(result.current.result).toEqual({
      summary: BODY.analysis,
      suggestedActions: BODY.suggestedActions,
      confidence: 0.82,
    });

    const [url, init] = mockAuthenticatedFetch.mock.calls[0];
    expect(url).toBe("https://bff.example/api/workspace/ai/summary");
    expect(init.method).toBe("POST");
    expect(JSON.parse(init.body)).toEqual({ entityType: "sprk_event", entityId: "evt-1" });
  });

  it.each([
    [404, "This item could not be found or you don't have access to it."],
    [429, "Too many requests. Please try again shortly."],
    [503, "The AI service is unavailable. Please try again."],
    [504, "The AI service is unavailable. Please try again."],
    [400, "The AI summary could not be generated. Please try again."],
  ])("shows friendly text for HTTP %i and never the raw response", async (status, message) => {
    mockAuthenticatedFetch.mockRejectedValue(apiError(status));
    const { result } = renderHook(() => useAISummary("evt-1"));

    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.error).toBe(message);
    expect(result.current.error).not.toContain("RAW SERVER TEXT");
    expect(result.current.result).toBeNull();
  });

  it("treats a network failure as the service being unavailable", async () => {
    mockAuthenticatedFetch.mockRejectedValue(new TypeError("Failed to fetch"));
    const { result } = renderHook(() => useAISummary("evt-1"));

    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.error).toBe("The AI service is unavailable. Please try again.");
  });

  it("treats a 200 flagged isFallback as an error and never exposes the canned text", async () => {
    mockAuthenticatedFetch.mockResolvedValue(
      okResponse({ ...BODY, analysis: "CANNED TEMPLATE TEXT", confidence: 0.5, isFallback: true })
    );
    const { result } = renderHook(() => useAISummary("evt-1"));

    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.result).toBeNull();
    expect(result.current.error).toBe("The AI summary could not be generated. Please try again.");
    expect(result.current.error).not.toContain("CANNED");
  });

  it("accepts isFallback: false and a response without the flag as real summaries", async () => {
    mockAuthenticatedFetch.mockResolvedValueOnce(okResponse({ ...BODY, isFallback: false }));
    const first = renderHook(() => useAISummary("evt-1"));
    await waitFor(() => expect(first.result.current.result?.summary).toBe(BODY.analysis));

    mockAuthenticatedFetch.mockResolvedValueOnce(okResponse(BODY));
    const second = renderHook(() => useAISummary("evt-2"));
    await waitFor(() => expect(second.result.current.result?.summary).toBe(BODY.analysis));
  });

  it.each([[""], ["   \n\t "], [undefined], [null]])(
    "treats a missing or blank analysis (%j) as an error",
    async (analysis) => {
      mockAuthenticatedFetch.mockResolvedValue(okResponse({ ...BODY, analysis }));
      const { result } = renderHook(() => useAISummary("evt-1"));

      await waitFor(() => expect(result.current.isLoading).toBe(false));
      expect(result.current.result).toBeNull();
      expect(result.current.error).toBe("The AI summary could not be generated. Please try again.");
    }
  );

  it.each([[undefined], [null], ["0.9"], [Number.NaN], [Infinity]])(
    "drops a confidence that is not a finite number (%s) instead of showing 0%%",
    async (confidence) => {
      mockAuthenticatedFetch.mockResolvedValue(okResponse({ ...BODY, confidence }));
      const { result } = renderHook(() => useAISummary("evt-1"));

      await waitFor(() => expect(result.current.isLoading).toBe(false));
      expect(result.current.error).toBeNull();
      expect(result.current.result?.summary).toBe(BODY.analysis);
      expect(result.current.result?.confidence).toBeNull();
    }
  );

  it("clamps an out-of-range confidence to 0..1", async () => {
    mockAuthenticatedFetch.mockResolvedValue(okResponse({ ...BODY, confidence: 7 }));
    const { result } = renderHook(() => useAISummary("evt-1"));

    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.result?.confidence).toBe(1);
  });

  it("reports an unusable 200 body as an error, not an empty result", async () => {
    mockAuthenticatedFetch.mockResolvedValue(okResponse({ nope: true }));
    const { result } = renderHook(() => useAISummary("evt-1"));

    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.result).toBeNull();
    expect(result.current.error).toBe("The AI summary could not be generated. Please try again.");
  });

  it("ignores a response that arrives after the item changed", async () => {
    let resolveFirst!: (v: unknown) => void;
    mockAuthenticatedFetch.mockImplementationOnce(
      () => new Promise((resolve) => { resolveFirst = resolve; })
    );
    mockAuthenticatedFetch.mockResolvedValueOnce(okResponse({ ...BODY, analysis: "Second item." }));

    const { result, rerender } = renderHook(({ id }) => useAISummary(id), { initialProps: { id: "evt-1" } });
    const firstSignal: AbortSignal = mockAuthenticatedFetch.mock.calls[0][1].signal;

    rerender({ id: "evt-2" });
    expect(firstSignal.aborted).toBe(true);
    await waitFor(() => expect(result.current.result?.summary).toBe("Second item."));

    // The first request answers late: it must not replace the second item's result.
    await act(async () => {
      resolveFirst(okResponse({ ...BODY, analysis: "STALE first item." }));
    });
    expect(result.current.result?.summary).toBe("Second item.");
  });

  it("aborts on close and ignores the late answer", async () => {
    let resolveFirst!: (v: unknown) => void;
    mockAuthenticatedFetch.mockImplementationOnce(
      () => new Promise((resolve) => { resolveFirst = resolve; })
    );
    const { result, rerender } = renderHook(({ id }) => useAISummary(id), {
      initialProps: { id: "evt-1" as string | null },
    });
    const signal: AbortSignal = mockAuthenticatedFetch.mock.calls[0][1].signal;

    rerender({ id: null });
    expect(signal.aborted).toBe(true);

    await act(async () => {
      resolveFirst(okResponse(BODY));
    });
    expect(result.current).toMatchObject({ result: null, isLoading: false, error: null });
  });

  it("does not set state after an abort rejection or unmount", async () => {
    const errorSpy = jest.spyOn(console, "error").mockImplementation(() => undefined);
    let rejectFirst!: (e: unknown) => void;
    mockAuthenticatedFetch.mockImplementationOnce(
      () => new Promise((_resolve, reject) => { rejectFirst = reject; })
    );
    const { unmount } = renderHook(() => useAISummary("evt-1"));
    const signal: AbortSignal = mockAuthenticatedFetch.mock.calls[0][1].signal;

    unmount();
    expect(signal.aborted).toBe(true);
    await act(async () => {
      rejectFirst(Object.assign(new Error("aborted"), { name: "AbortError" }));
    });
    expect(errorSpy).not.toHaveBeenCalled();
    errorSpy.mockRestore();
  });

  it("refetches on retry", async () => {
    mockAuthenticatedFetch.mockRejectedValueOnce(apiError(503));
    mockAuthenticatedFetch.mockResolvedValueOnce(okResponse(BODY));
    const { result } = renderHook(() => useAISummary("evt-1"));

    await waitFor(() => expect(result.current.error).not.toBeNull());

    act(() => result.current.retry());
    expect(result.current.isLoading).toBe(true);
    expect(result.current.error).toBeNull();

    await waitFor(() => expect(result.current.result?.summary).toBe(BODY.analysis));
    expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(2);
  });

  it("reopening the same item refetches from a loading state", async () => {
    mockAuthenticatedFetch.mockResolvedValue(okResponse(BODY));
    const { result, rerender } = renderHook(({ id }) => useAISummary(id), {
      initialProps: { id: "evt-1" as string | null },
    });
    await waitFor(() => expect(result.current.result).not.toBeNull());

    rerender({ id: null });
    await waitFor(() => expect(result.current.result).toBeNull());
    rerender({ id: "evt-1" });

    expect(result.current.isLoading).toBe(true);
    expect(result.current.result).toBeNull();
    await waitFor(() => expect(result.current.result).not.toBeNull());
    expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(2);
  });
});
