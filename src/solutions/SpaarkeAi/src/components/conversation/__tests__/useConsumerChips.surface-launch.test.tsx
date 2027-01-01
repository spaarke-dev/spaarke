/**
 * useConsumerChips — surface_launch branch (spaarkeai-assistant-enhancements-r1
 * task 013 part 1). When a dispatched capability's terminal result carries
 * `disposition === 'surface_launch'` + a `consumerType`, the controller launches the
 * pre-seeded create surface via the ONE shared `launchSurface` (task 012) — a static
 * registry lookup, ZERO intent detection (ADR-039). For any other disposition the
 * launch MUST NOT fire.
 *
 * The dispatcher + launchSurface are mocked at the `@spaarke/ui-components` boundary
 * (same strategy as ConversationPane.consumer-chips.test) so the test drives only the
 * hook's branch logic, not the real SSE/network path.
 */

import '@testing-library/jest-dom';
import { renderHook, act, render, screen, fireEvent } from '@testing-library/react';
import * as React from 'react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type { DispatchConsumerResult, IChatMessage } from '@spaarke/ui-components';

// ---------------------------------------------------------------------------
// Mock the dispatcher factory + launchSurface at the package boundary.
// ---------------------------------------------------------------------------

const dispatchConsumerMock = jest.fn<Promise<DispatchConsumerResult>, [string, unknown]>();
const launchSurfaceMock = jest.fn<Promise<{ handoffId: string; launched: boolean }>, [unknown]>(() =>
  Promise.resolve({ handoffId: 'h-1', launched: true })
);

jest.mock('@spaarke/ui-components', () => {
  const actual = jest.requireActual('@spaarke/ui-components');
  return {
    ...actual,
    createConsumerDispatcher: () => dispatchConsumerMock,
    launchSurface: (input: unknown) => launchSurfaceMock(input),
  };
});

// eslint-disable-next-line import/first
import { useConsumerChips, type ConsumerChipsDeps } from '../useConsumerChips';

const BFF = 'https://bff.test';

function makeDeps(overrides?: Partial<ConsumerChipsDeps>): ConsumerChipsDeps {
  return {
    bffBaseUrl: BFF,
    getAccessToken: async () => 'tok',
    getSessionId: () => 'session-1',
    dispatch: jest.fn(),
    sessionAttachmentCount: 0,
    enqueueAssistantMessage: jest.fn<void, [IChatMessage]>(),
    inject: jest.fn<void, [IChatMessage]>(),
    ...overrides,
  };
}

/** Let the dispatchConsumer().then(...) microtask chain settle. */
async function flush(): Promise<void> {
  await act(async () => {
    await Promise.resolve();
    await Promise.resolve();
  });
}

beforeEach(() => {
  dispatchConsumerMock.mockReset();
  launchSurfaceMock.mockClear();
});

describe('useConsumerChips surface_launch branch', () => {
  it('launches the pre-seeded surface for a surface_launch result', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'surface_launch',
      consumerType: 'create-matter',
      result: { matter_name: 'Acme v. Beta', matter_description: 'Dispute.', resolvedLookups: {} },
    });

    const { result } = renderHook(() => useConsumerChips(makeDeps()));

    await act(async () => {
      result.current.dispatchBinding('binding-1');
    });
    await flush();

    expect(launchSurfaceMock).toHaveBeenCalledTimes(1);
    const arg = launchSurfaceMock.mock.calls[0][0] as Record<string, unknown>;
    expect(arg).toMatchObject({ consumerType: 'create-matter', bffBaseUrl: BFF });
    // resolvedLookups is lifted OUT of draftValues (never a free-text form field).
    expect(arg.draftValues).toEqual({ matter_name: 'Acme v. Beta', matter_description: 'Dispute.' });
    expect(arg.resolvedLookups).toEqual({});
  });

  it('does NOT launch a surface for a non-surface_launch disposition', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'informational',
      result: { tldr: 'summary' },
    });

    const { result } = renderHook(() => useConsumerChips(makeDeps()));

    await act(async () => {
      result.current.dispatchBinding('binding-1');
    });
    await flush();

    expect(launchSurfaceMock).not.toHaveBeenCalled();
  });

  it('does NOT launch a surface when disposition is surface_launch but consumerType is missing', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'surface_launch',
      result: { matter_name: 'X' },
    });

    const { result } = renderHook(() => useConsumerChips(makeDeps()));

    await act(async () => {
      result.current.dispatchBinding('binding-1');
    });
    await flush();

    expect(launchSurfaceMock).not.toHaveBeenCalled();
  });
});

describe('useConsumerChips when an action could not run', () => {
  const GENERAL = "Sorry — I couldn't run that action. Please try again.";
  const NEEDS_FILE = 'This action needs a file. Add a file to this conversation, then try again.';
  it.each([
    ['attachments-required', NEEDS_FILE],
    ['dispatch.files-required', NEEDS_FILE],
    ['dispatch.files-without-text', 'I found no text in the file. If you just added it, wait a few seconds and try again.'],
    ['dispatch.binding-not-found', "Sorry — that action isn't available."],
    ['dispatch.text-refused', 'This text cannot be used.'],
    ['dispatch.text-not-checked-in-full', 'This text is too long to be checked in full. Use a shorter part of it.'],
    ['dispatch.text-not-checked', 'This text could not be checked right now. Try again shortly.'],
    ['dispatch.internal-error', GENERAL],
    [undefined, GENERAL],
  ])('says what the person can do for %s', async (code, text) => {
    dispatchConsumerMock.mockRejectedValue(Object.assign(new Error('raw text of the server'), { code }));
    const inject = jest.fn<void, [IChatMessage]>();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ inject })));
    await act(async () => {
      result.current.dispatchBinding('binding-1');
    });
    await flush();
    expect(inject.mock.calls.map(([message]) => message.content)).toEqual([text]);
  });
});

describe('useConsumerChips and the chips of an action that failed', () => {
  it.each([
    ['dispatch.text-not-checked', true],
    ['dispatch.text-refused', false],
    ['dispatch.text-not-checked-in-full', false],
    ['dispatch.internal-error', false],
  ])('after %s the chips are on show: %s', async (code, shown) => {
    dispatchConsumerMock
      .mockResolvedValueOnce({
        streamId: 's',
        status: 'complete',
        disposition: 'informational',
        result: { tldr: 'A summary.' },
        chips: [{ label: 'Create a matter', bindingId: 'b-create-matter' }],
      } as unknown as DispatchConsumerResult)
      .mockRejectedValueOnce(Object.assign(new Error('raw text of the server'), { code }));
    const { result } = renderHook(() => useConsumerChips(makeDeps()));
    await act(async () => {
      result.current.dispatchBinding('b-first');
    });
    await flush();
    await act(async () => {
      result.current.dispatchBinding('b-create-matter');
    });
    await flush();

    render(<FluentProvider theme={webLightTheme}>{result.current.consumerChipsSlot}</FluentProvider>);
    expect(screen.queryByTestId('consumer-chip-b-create-matter') !== null).toBe(shown);
  });
});

describe('useConsumerChips local-action chips (UAT R4-6 / R4-11)', () => {
  it('appends "Ask about these files" after a chat-summarize dispatch, alongside server chips', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'informational',
      consumerType: 'chat-summarize',
      result: { tldr: 'A summary.' },
      chips: [{ label: 'Create a matter', bindingId: 'b-create-matter' }],
    } as unknown as DispatchConsumerResult);

    const { result } = renderHook(() => useConsumerChips(makeDeps()));
    await act(async () => {
      result.current.dispatchBinding('b-summarize');
    });
    await flush();

    render(<FluentProvider theme={webLightTheme}>{result.current.consumerChipsSlot}</FluentProvider>);
    // Server chip stays; the local prompt chip is appended (replaces old "Summarize again").
    expect(screen.getByTestId('consumer-chip-b-create-matter')).toBeInTheDocument();
    expect(screen.getByTestId('consumer-chip-local:ask-about-files')).toBeInTheDocument();
  });

  it('prepends Send-as-email + Save-to-document after a draft-correspondence dispatch', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'informational',
      consumerType: 'draft-correspondence',
      // Shape that isCorrespondenceDraft() accepts (body + subject).
      result: { body: 'Dear counsel, …', subject: 'Re: Acme' },
      chips: [{ label: 'Create a matter', bindingId: 'b-create-matter' }],
    } as unknown as DispatchConsumerResult);

    const { result } = renderHook(() => useConsumerChips(makeDeps()));
    await act(async () => {
      result.current.dispatchBinding('b-draft');
    });
    await flush();

    render(<FluentProvider theme={webLightTheme}>{result.current.consumerChipsSlot}</FluentProvider>);
    expect(screen.getByTestId('consumer-chip-local:send-as-email')).toBeInTheDocument();
    expect(screen.getByTestId('consumer-chip-local:save-to-document')).toBeInTheDocument();
    expect(screen.getByTestId('consumer-chip-b-create-matter')).toBeInTheDocument();
  });

  it('routes a local chip to onLocalChipAction WITHOUT re-dispatching', async () => {
    const onLocalChipAction = jest.fn<void, [string]>();
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'informational',
      consumerType: 'chat-summarize',
      result: { tldr: 'A summary.' },
      chips: [],
    } as unknown as DispatchConsumerResult);

    const { result } = renderHook(() => useConsumerChips(makeDeps({ onLocalChipAction, sessionAttachmentCount: 1 })));
    await act(async () => {
      result.current.dispatchBinding('b-summarize');
    });
    await flush();

    render(<FluentProvider theme={webLightTheme}>{result.current.consumerChipsSlot}</FluentProvider>);
    fireEvent.click(screen.getByTestId('consumer-chip-local:ask-about-files'));

    expect(onLocalChipAction).toHaveBeenCalledWith('local:ask-about-files');
    // The initial summarize dispatch fired once; the local chip must NOT trigger a second dispatch.
    expect(dispatchConsumerMock).toHaveBeenCalledTimes(1);
  });
});

describe('useConsumerChips — task 031 DEF-09 sessionIdOverride threading', () => {
  it('dispatchBinding threads args.sessionIdOverride verbatim to dispatchConsumer', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const { result } = renderHook(() => useConsumerChips(makeDeps()));
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-1'] },
        sessionIdOverride: 'doc-session-Z',
      });
    });
    await flush();

    expect(dispatchConsumerMock).toHaveBeenCalledWith(
      'review-binding-1',
      expect.objectContaining({ sessionIdOverride: 'doc-session-Z' })
    );
  });

  it('omitting sessionIdOverride keeps the exact pre-031 call shape (undefined, bound-session behavior)', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'informational',
      result: { tldr: 'summary' },
    });

    const { result } = renderHook(() => useConsumerChips(makeDeps()));
    await act(async () => {
      result.current.dispatchBinding('binding-1');
    });
    await flush();

    expect(dispatchConsumerMock).toHaveBeenCalledWith(
      'binding-1',
      expect.objectContaining({ sessionIdOverride: undefined })
    );
  });
});

describe('useConsumerChips — task 031(d) gating: NDA-REVIEW findings never attach edit controls', () => {
  it('an NDA-REVIEW-shaped result renders a PLAIN confirmation message (no composeEdit metadata, no raw JSON)', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose', // task 030's disposition flip — still dispatched via chips.dispatchBinding
      result: {
        overallRisk: 'medium',
        flaggedSections: [{ quotedText: 'Section 4.2', explanation: 'Broad indemnity.' }],
      },
    });

    const enqueueAssistantMessage = jest.fn<void, [IChatMessage]>();
    const { result } = renderHook(() =>
      useConsumerChips(makeDeps({ enqueueAssistantMessage }))
    );
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-1'] },
        resultLabel: 'NDA',
      });
    });
    await flush();

    expect(enqueueAssistantMessage).toHaveBeenCalledTimes(1);
    const message = enqueueAssistantMessage.mock.calls[0][0];
    // The per-section Assistant outcome summary (ADR-041 — outcome reporting is kept).
    expect(message.content).toContain('finished reviewing');
    expect(message.content).toContain('NDA');
    // Gating (d): NEVER the edit-controls shape (Accept/Reject/Try-another) and NEVER the raw
    // flaggedSections JSON dumped into the transcript.
    expect(message.metadata?.composeEdit).toBeUndefined();
    expect(message.content).not.toContain('flaggedSections');
    expect(message.content).not.toContain('Section 4.2');
  });
});

describe('useConsumerChips — task 070 (UAT2 review-depth selector): the Quick-scan caveat', () => {
  it('reviewDepth:"quick" in the dispatch slots renders a visible "Quick scan — not a full advisory review" caveat', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const enqueueAssistantMessage = jest.fn<void, [IChatMessage]>();
    const { result } = renderHook(() =>
      useConsumerChips(makeDeps({ enqueueAssistantMessage }))
    );
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-1'], reviewDepth: 'quick' },
        resultLabel: 'NDA',
      });
    });
    await flush();

    const message = enqueueAssistantMessage.mock.calls[0][0];
    expect(message.content).toContain('Quick scan — not a full advisory review');
    expect(message.content).toContain('finished reviewing');
  });

  it('reviewDepth:"thorough" (or absent) renders NO caveat — byte-identical to the pre-070 wording', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const enqueueAssistantMessage = jest.fn<void, [IChatMessage]>();
    const { result } = renderHook(() =>
      useConsumerChips(makeDeps({ enqueueAssistantMessage }))
    );
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-1'], reviewDepth: 'thorough' },
        resultLabel: 'NDA',
      });
    });
    await flush();

    const message = enqueueAssistantMessage.mock.calls[0][0];
    expect(message.content).not.toContain('Quick scan');
    expect(message.content).toBe(
      "I've finished reviewing under the **NDA** lens. Open the **Review Summary** and the in-document **Review Notes** in the Compose tab to see the flagged clauses and assessments."
    );
  });

  it('a dispatch with NO reviewDepth slot at all (every pre-070 caller) renders NO caveat', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const enqueueAssistantMessage = jest.fn<void, [IChatMessage]>();
    const { result } = renderHook(() =>
      useConsumerChips(makeDeps({ enqueueAssistantMessage }))
    );
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', { slots: { fileIds: ['file-1'] } });
    });
    await flush();

    const message = enqueueAssistantMessage.mock.calls[0][0];
    expect(message.content).not.toContain('Quick scan');
    expect(message.content).toBe(
      "I've finished reviewing the NDA. Open the **Review Summary** and the in-document **Review Notes** in the Compose tab to see the flagged clauses and assessments."
    );
  });
});

describe('useConsumerChips — UAT round-4 item #9: onQuickReviewComplete (the "Rerun a full analysis" card trigger)', () => {
  it('reviewDepth:"quick" fires onQuickReviewComplete with the SAME fileId + subDomain the dispatch slots carried', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const onQuickReviewComplete = jest.fn<void, [{ fileId: string; subDomain?: string }]>();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ onQuickReviewComplete })));
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-quick-1'], subDomain: 'nda', reviewDepth: 'quick' },
        resultLabel: 'NDA',
      });
    });
    await flush();

    expect(onQuickReviewComplete).toHaveBeenCalledTimes(1);
    expect(onQuickReviewComplete).toHaveBeenCalledWith({ fileId: 'file-quick-1', subDomain: 'nda' });
  });

  it('reviewDepth:"quick" with NO subDomain slot (the direct chip door) fires with subDomain undefined', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const onQuickReviewComplete = jest.fn<void, [{ fileId: string; subDomain?: string }]>();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ onQuickReviewComplete })));
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-quick-2'], reviewDepth: 'quick' },
      });
    });
    await flush();

    expect(onQuickReviewComplete).toHaveBeenCalledWith({ fileId: 'file-quick-2', subDomain: undefined });
  });

  it('reviewDepth:"thorough" does NOT fire onQuickReviewComplete', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const onQuickReviewComplete = jest.fn();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ onQuickReviewComplete })));
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-thorough-1'], subDomain: 'nda', reviewDepth: 'thorough' },
        resultLabel: 'NDA',
      });
    });
    await flush();

    expect(onQuickReviewComplete).not.toHaveBeenCalled();
  });

  it('no reviewDepth slot at all (every pre-070 caller) does NOT fire onQuickReviewComplete', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const onQuickReviewComplete = jest.fn();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ onQuickReviewComplete })));
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', { slots: { fileIds: ['file-1'] } });
    });
    await flush();

    expect(onQuickReviewComplete).not.toHaveBeenCalled();
  });

  it('a non-NDA-review result at reviewDepth:"quick" does NOT fire onQuickReviewComplete (only the isNdaReview branch triggers it)', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'informational',
      result: { tldr: 'A summary.' },
    });

    const onQuickReviewComplete = jest.fn();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ onQuickReviewComplete })));
    await act(async () => {
      result.current.dispatchBinding('summarize-binding', {
        slots: { fileIds: ['file-1'], reviewDepth: 'quick' },
      });
    });
    await flush();

    expect(onQuickReviewComplete).not.toHaveBeenCalled();
  });

  it('fires exactly once per dispatch (once-per-run) even across repeated renders', async () => {
    dispatchConsumerMock.mockResolvedValue({
      streamId: 's',
      status: 'complete',
      disposition: 'compose',
      result: { overallRisk: 'low', flaggedSections: [] },
    });

    const onQuickReviewComplete = jest.fn();
    const { result } = renderHook(() => useConsumerChips(makeDeps({ onQuickReviewComplete })));
    await act(async () => {
      result.current.dispatchBinding('review-binding-1', {
        slots: { fileIds: ['file-once'], reviewDepth: 'quick' },
      });
    });
    await flush();

    expect(onQuickReviewComplete).toHaveBeenCalledTimes(1);
  });
});
