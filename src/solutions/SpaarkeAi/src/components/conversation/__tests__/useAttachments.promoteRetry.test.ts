/**
 * useAttachments — the `/documents` promote retry for a server failure.
 *
 * The promote paths retry a 5xx once ("4xx won't succeed on retry"), but that rule lived only in the
 * `!response.ok` branch. `@spaarke/auth`'s authenticatedFetch THROWS ApiError for a non-OK response, so
 * a 503 landed in the catch, which retried network errors only: the chip was failed at once and the
 * carried-over file got "couldn't attach" without a second attempt. The fetch here throws the REAL
 * ApiError (the `@spaarke/auth` jest stub re-exports the real class).
 */
import { act, renderHook, waitFor } from "@testing-library/react";
import { ApiError } from "@spaarke/auth";
import type { AttachmentChip, ChatAttachment } from "@spaarke/ui-components";
import { useAttachments, type AttachmentsDeps } from "../useAttachments";
import type { EventBatchMachine } from "../useEventBatch";

const FILENAME = "brief.txt";

const chip = (): AttachmentChip =>
  ({ id: "chip-1", filename: FILENAME, sizeBytes: 5, mimeType: "text/plain", status: "ready" }) as AttachmentChip;

const attachment = (): ChatAttachment => ({ filename: FILENAME, contentType: "text/plain", textContent: "hello" });

function makeEventBatch() {
  return {
    noteChipsChanged: jest.fn(),
    noteChipRemoved: jest.fn(),
    markEventFilePromotionFailed: jest.fn(),
    queueDocumentUploadedEvent: jest.fn(),
    noteOutboundMessage: jest.fn(),
    fireForPromotedFile: jest.fn(),
  };
}

function setup(fetchImpl: jest.Mock, overrides: Partial<AttachmentsDeps> = {}) {
  const eventBatch = makeEventBatch();
  const inject = jest.fn();
  const initial: AttachmentsDeps = {
    bffBaseUrl: "https://bff.example.com",
    chatSessionId: "session-1",
    hasActiveWorkspaceDocument: false,
    hasPriorMessages: false,
    authenticatedFetch: fetchImpl,
    dispatch: jest.fn(),
    inject,
    eventBatch: eventBatch as unknown as EventBatchMachine,
    ...overrides,
  };
  const hook = renderHook((deps: AttachmentsDeps) => useAttachments(deps), { initialProps: initial });
  return { hook, eventBatch, inject, initial };
}

const accepted = () =>
  ({ ok: true, status: 202, json: async () => ({ documentId: "doc-1" }) }) as unknown as Response;

beforeEach(() => {
  jest.spyOn(console, "error").mockImplementation(() => undefined);
  jest.spyOn(console, "log").mockImplementation(() => undefined);
});

afterEach(() => {
  jest.restoreAllMocks();
});

describe("auto-promote of a ready chip", () => {
  const attach = (hook: ReturnType<typeof setup>["hook"], names: string[] = [FILENAME]) =>
    act(() => {
      names.forEach((filename) => hook.result.current.handleAttachmentReady({ ...attachment(), filename }));
      hook.result.current.handleAttachmentsChanged(names.map((filename, i) => ({ ...chip(), id: `chip-${i + 1}`, filename })));
    });
  const saidNotAdded = (text: string) =>
    expect.objectContaining({ content: expect.stringContaining(text) });

  it("a thrown 503 is retried once and the second attempt adds the file", async () => {
    const fetchImpl = jest
      .fn()
      .mockRejectedValueOnce(new ApiError("HTTP 503", 503, null))
      .mockResolvedValueOnce(accepted());
    const { hook, eventBatch, inject } = setup(fetchImpl);

    attach(hook);

    await waitFor(() => expect(eventBatch.queueDocumentUploadedEvent).toHaveBeenCalledWith("chip-1", "doc-1"), {
      timeout: 4000,
    });
    expect(fetchImpl).toHaveBeenCalledTimes(2);
    expect(eventBatch.markEventFilePromotionFailed).not.toHaveBeenCalled();
    expect(inject).not.toHaveBeenCalledWith(saidNotAdded("couldn't add"));
  });

  it("a file that fails twice settles its batch and the user is told; it is not sent again", async () => {
    const fetchImpl = jest.fn(async (_url: string, init: { body: FormData }) => {
      if ((init.body.get("file") as File).name === FILENAME) throw new ApiError("HTTP 500", 500, null);
      return accepted();
    });
    const { hook, eventBatch, inject } = setup(fetchImpl as unknown as jest.Mock);

    attach(hook, [FILENAME, "other.txt"]);

    await waitFor(() => expect(inject).toHaveBeenCalledWith(saidNotAdded(`couldn't add "${FILENAME}" to`)), {
      timeout: 4000,
    });
    expect(eventBatch.markEventFilePromotionFailed).toHaveBeenCalledWith("chip-1");
    expect(eventBatch.queueDocumentUploadedEvent).toHaveBeenCalledWith("chip-2", "doc-1");
    // The count is state: it can be rendered after the calls above.
    await waitFor(() => expect(hook.result.current.promotedCount).toBe(1));
    expect(hook.result.current.isPromoting).toBe(false);

    // Another file is attached: only that one is sent.
    fetchImpl.mockClear();
    act(() => {
      hook.result.current.handleAttachmentReady({ ...attachment(), filename: "third.txt" });
      hook.result.current.handleAttachmentsChanged([
        chip(),
        { ...chip(), id: "chip-2", filename: "other.txt" },
        { ...chip(), id: "chip-3", filename: "third.txt" },
      ]);
    });
    await waitFor(() => expect(eventBatch.queueDocumentUploadedEvent).toHaveBeenCalledWith("chip-3", "doc-1"));
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it("a file removed before the second attempt is not sent again and nothing is said", async () => {
    const fetchImpl = jest.fn().mockRejectedValue(new ApiError("HTTP 503", 503, null));
    const { hook, inject } = setup(fetchImpl);
    attach(hook);
    await waitFor(() => expect(fetchImpl).toHaveBeenCalledTimes(1));

    act(() => {
      hook.result.current.handleAttachmentRemoved(chip(), 0);
      hook.result.current.handleAttachmentsChanged([]);
    });

    await waitFor(() => expect(hook.result.current.isPromoting).toBe(false), { timeout: 3000 });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    expect(inject).not.toHaveBeenCalledWith(saidNotAdded("couldn't add"));
  });

  it("a failure is not told in a conversation the user opened meanwhile", async () => {
    let fail: (reason: Error) => void = () => undefined;
    const fetchImpl = jest.fn(() => new Promise<Response>((_resolve, reject) => (fail = reject)));
    const { hook, eventBatch, inject, initial } = setup(fetchImpl);
    attach(hook);
    await waitFor(() => expect(fetchImpl).toHaveBeenCalledTimes(1));

    act(() => hook.result.current.handleAttachmentsChanged([]));
    hook.rerender({ ...initial, chatSessionId: "session-2" });
    act(() => fail(new ApiError("Unsupported file", 400, null)));

    await waitFor(() => expect(eventBatch.markEventFilePromotionFailed).toHaveBeenCalledWith("chip-1"));
    await waitFor(() => expect(hook.result.current.isPromoting).toBe(false));
    expect(inject).not.toHaveBeenCalledWith(saidNotAdded("couldn't add"));
  });

  it("a thrown 400 is permanent — the chip is failed without a retry, and a full conversation is named", async () => {
    const fetchImpl = jest
      .fn()
      .mockRejectedValueOnce(new ApiError("Bad Request", 400, { errorCode: "summarize.too-many-files" }));
    const { hook, eventBatch, inject } = setup(fetchImpl);

    attach(hook);

    await waitFor(() => expect(inject).toHaveBeenCalledWith(saidNotAdded("as many files as it can")), { timeout: 3000 });
    expect(eventBatch.markEventFilePromotionFailed).toHaveBeenCalledWith("chip-1");
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });
});

describe("carry-over promote into a new session", () => {
  async function carryOver(fetchImpl: jest.Mock) {
    const { hook, inject, initial } = setup(fetchImpl, { hasPriorMessages: true });
    act(() => {
      hook.result.current.handleAttachmentReady(attachment());
      hook.result.current.handleAttachmentsChanged([chip()]);
    });
    act(() => {
      hook.result.current.prepareFilesForNewSession();
    });
    hook.rerender({ ...initial, hasPriorMessages: false, chatSessionId: "session-2" });
    return { inject };
  }

  it("a thrown 503 is retried once and the second attempt attaches the file", async () => {
    const fetchImpl = jest
      .fn()
      .mockRejectedValueOnce(new ApiError("HTTP 503", 503, null))
      .mockResolvedValueOnce(accepted());
    const { inject } = await carryOver(fetchImpl);

    await waitFor(() => expect(fetchImpl).toHaveBeenCalledTimes(2), { timeout: 4000 });
    await waitFor(() =>
      expect(inject).toHaveBeenCalledWith(
        expect.objectContaining({ content: expect.stringContaining(`Started a new session with "${FILENAME}"`) })
      )
    );
  });

  it("a thrown 400 is not retried", async () => {
    const fetchImpl = jest.fn().mockRejectedValueOnce(new ApiError("Unsupported file", 400, null));
    const { inject } = await carryOver(fetchImpl);

    await waitFor(() =>
      expect(inject).toHaveBeenCalledWith(
        expect.objectContaining({ content: expect.stringContaining("couldn't attach") })
      )
    );
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });
});
