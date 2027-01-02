/**
 * SprkChat - Citations Integration Tests
 *
 * Integration tests verifying the full SSE -> frontend pipeline for citations:
 * - Citations passed to last assistant message
 * - Citation markers [N] in message text rendered as CitationMarker components
 * - Unmatched markers left as plain text
 * - Citations only shown for assistant messages
 * - Combined flow: both suggestions and citations in same response
 *
 * @see ADR-012 - Shared Component Library
 * @see ADR-021 - Fluent UI v9
 * @see ADR-022 - React 16 APIs only
 */

import * as React from 'react';
import { screen, waitFor, act } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SprkChat } from '../SprkChat';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';

// ---------------------------------------------------------------------------
// Polyfills for jsdom (TextEncoder, TextDecoder, ReadableStream)
// ---------------------------------------------------------------------------

import { TextEncoder, TextDecoder } from 'util';
(global as any).TextEncoder = TextEncoder;
(global as any).TextDecoder = TextDecoder;

/**
 * Custom ReadableStream polyfill that delivers chunks asynchronously.
 *
 * The delay between chunks is NOT required for correctness: SprkChat renders
 * the final content even when it arrives in the same React batch as
 * `setIsStreaming(false)` (#1906 — covered by the single-read tests at the end
 * of this file, which bypass this polyfill).
 */
if (typeof globalThis.ReadableStream === 'undefined') {
  (globalThis as any).ReadableStream = class ReadableStream {
    private _source: any;
    constructor(source: any) {
      this._source = source;
    }
    getReader() {
      const chunks: Uint8Array[] = [];
      let closed = false;
      const controller = {
        enqueue: (chunk: Uint8Array) => chunks.push(chunk),
        close: () => {
          closed = true;
        },
      };
      this._source.start(controller);
      let index = 0;
      return {
        read: async () => {
          if (index < chunks.length) {
            // Small async delay between chunks to allow React state batching
            if (index > 0) {
              await new Promise(r => setTimeout(r, 5));
            }
            return { done: false, value: chunks[index++] };
          }
          return { done: true, value: undefined };
        },
        cancel: async () => {},
      };
    }
  };
}

// ---------------------------------------------------------------------------
// Mock fetch
// ---------------------------------------------------------------------------

const mockFetch = jest.fn();
(global as any).fetch = mockFetch;

function createFetchResponse(body: unknown, status = 200): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    text: jest.fn().mockResolvedValue(JSON.stringify(body)),
    json: jest.fn().mockResolvedValue(body),
    headers: new Headers(),
  } as unknown as Response;
}

/**
 * Create an SSE streaming response that delivers events in two chunks:
 * 1. Token events (content-bearing)
 * 2. Metadata events (citations, suggestions, done) - completes the stream
 */
function createSseStreamResponse(events: Array<Record<string, unknown>>, status = 200): Response {
  const encoder = new TextEncoder();

  // Split events into tokens vs rest (citations, suggestions, done)
  const tokenEvents = events.filter(e => e.type === 'token');
  const otherEvents = events.filter(e => e.type !== 'token');

  const tokenChunk = encoder.encode(tokenEvents.map(evt => `data: ${JSON.stringify(evt)}\n\n`).join(''));
  const otherChunk = encoder.encode(otherEvents.map(evt => `data: ${JSON.stringify(evt)}\n\n`).join(''));

  const fullText = events.map(evt => `data: ${JSON.stringify(evt)}\n\n`).join('');

  const stream = new (globalThis as any).ReadableStream({
    start(controller: any) {
      // Deliver tokens first, then metadata+done in a separate chunk
      if (tokenChunk.length > 0) {
        controller.enqueue(tokenChunk);
      }
      if (otherChunk.length > 0) {
        controller.enqueue(otherChunk);
      }
      controller.close();
    },
  });

  return {
    ok: status >= 200 && status < 300,
    status,
    body: stream,
    text: jest.fn().mockResolvedValue(fullText),
    headers: new Headers(),
  } as unknown as Response;
}

const SESSION_RESPONSE = {
  sessionId: 'session-123',
  createdAt: '2026-02-23T10:00:00Z',
};

const PLAYBOOKS_RESPONSE = { playbooks: [] };

// Auth v2 (D-AUTH-1): SprkChat takes authenticatedFetch + getAccessToken instead
// of a snapshotted accessToken string. Both are wired to the mocked global fetch.
const mockAuthenticatedFetch = (url: string, init?: RequestInit) =>
  mockFetch(url, {
    ...init,
    headers: {
      ...(init?.headers ?? {}),
      Authorization: 'Bearer test-access-token',
    },
  });
const mockGetAccessToken = () => Promise.resolve('test-access-token');

const defaultProps = {
  playbookId: 'test-playbook-id',
  apiBaseUrl: 'https://api.example.com',
  authenticatedFetch: mockAuthenticatedFetch,
  getAccessToken: mockGetAccessToken,
};

// ---------------------------------------------------------------------------
// Fetch router: route mock responses by URL pattern
// ---------------------------------------------------------------------------

let pendingSseResponses: Response[] = [];

function setupFetchRouter() {
  pendingSseResponses = [];
  mockFetch.mockImplementation((url: string, _options?: any) => {
    if (typeof url === 'string' && url.includes('/playbooks')) {
      return Promise.resolve(createFetchResponse(PLAYBOOKS_RESPONSE));
    }
    if (typeof url === 'string' && url.includes('/sessions') && !url.includes('/messages')) {
      return Promise.resolve(createFetchResponse(SESSION_RESPONSE));
    }
    if (typeof url === 'string' && url.includes('/messages')) {
      const response = pendingSseResponses.shift();
      if (response) {
        return Promise.resolve(response);
      }
      return Promise.resolve(createFetchResponse({ error: 'No mock SSE response queued' }, 500));
    }
    return Promise.resolve(createFetchResponse({ error: 'Unmocked URL' }, 404));
  });
}

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

describe('SprkChat - Citations Integration', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    setupFetchRouter();
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  /**
   * Helper: render SprkChat and wait for session to be established.
   * Waits for the textarea to become enabled, which confirms:
   * - Session is created (session !== null)
   * - Session loading is complete (isSessionLoading === false)
   * - Not currently streaming (isStreaming === false)
   */
  async function renderChatWithSession() {
    const user = userEvent.setup();

    await act(async () => {
      renderWithProviders(<SprkChat {...defaultProps} />);
    });

    // Wait for session to be created - textarea disabled reflects: isStreaming || !session || isSessionLoading
    await waitFor(() => {
      const textarea = screen.getByTestId('chat-input-textarea');
      const nativeTextarea = textarea.querySelector('textarea') || textarea;
      expect(nativeTextarea).not.toBeDisabled();
    });

    return user;
  }

  /**
   * Helper: type a message, queue an SSE response, and click send.
   */
  async function sendMessageAndStream(
    user: ReturnType<typeof userEvent.setup>,
    messageText: string,
    sseEvents: Array<Record<string, unknown>>
  ) {
    pendingSseResponses.push(createSseStreamResponse(sseEvents));

    const textarea = screen.getByTestId('chat-input-textarea');
    const nativeTextarea = textarea.querySelector('textarea') || textarea;
    await user.type(nativeTextarea, messageText);
    await user.click(screen.getByTestId('chat-send-button'));
  }

  // ─────────────────────────────────────────────────────────────────────
  // Test 1: sseFlow_CitationsEvent_RendersClickableMarkers
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_CitationsEvent_RendersClickableMarkers', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      {
        type: 'token',
        content: 'The policy states [1] and the memo confirms [2].',
      },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Policy Handbook',
              page: 42,
              excerpt: 'Employees must comply',
              chunkId: 'c-1',
            },
            {
              id: 2,
              sourceName: 'Internal Memo',
              page: 3,
              excerpt: 'As confirmed by management',
              chunkId: 'c-2',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'What does the policy say?', sseEvents);

    // Wait for citation markers to be rendered
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    expect(screen.getByTestId('citation-marker-2')).toBeInTheDocument();

    // Markers should display [N] text
    expect(screen.getByTestId('citation-marker-1').textContent).toContain('[1]');
    expect(screen.getByTestId('citation-marker-2').textContent).toContain('[2]');
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 1b: sseFlow_CitationsEvent_FiresOnCitationsCallback (task 072,
  // FR-35 Doc Q&A stretch — the observation hook Compose bridges to
  // drive the ephemeral highlight). Proves the SAME citation data already
  // rendered above (marker [1]/[2]) is ALSO delivered to the host via the
  // new `onCitations` prop, and that it carries the `excerpt` text a host
  // needs to locate the cited span in an open document.
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_CitationsEvent_FiresOnCitationsCallback', async () => {
    const onCitations = jest.fn();
    const user = userEvent.setup();

    await act(async () => {
      renderWithProviders(<SprkChat {...defaultProps} onCitations={onCitations} />);
    });
    await waitFor(() => {
      const textarea = screen.getByTestId('chat-input-textarea');
      const nativeTextarea = textarea.querySelector('textarea') || textarea;
      expect(nativeTextarea).not.toBeDisabled();
    });

    const sseEvents = [
      { type: 'token', content: 'The cap is stated here [1].' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            { id: 1, sourceName: 'Contract.docx', excerpt: 'the indemnification cap is $500,000', chunkId: 'c-1' },
          ],
        },
      },
      { type: 'done', content: null },
    ];
    pendingSseResponses.push(createSseStreamResponse(sseEvents));

    const textarea = screen.getByTestId('chat-input-textarea');
    const nativeTextarea = textarea.querySelector('textarea') || textarea;
    await user.type(nativeTextarea, "What's the indemnification cap?");
    await user.click(screen.getByTestId('chat-send-button'));

    await waitFor(() => {
      expect(onCitations).toHaveBeenCalled();
    });
    const [delivered] = onCitations.mock.calls[onCitations.mock.calls.length - 1];
    expect(delivered).toEqual([
      expect.objectContaining({
        id: 1,
        source: 'Contract.docx',
        excerpt: 'the indemnification cap is $500,000',
      }),
    ]);
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 1c: sseFlow_NoCitations_DoesNotFireOnCitations — the grounded-output
  // negative case (task 072): an uncited answer must NOT drive any downstream
  // "grounded answer" reaction.
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_NoCitations_DoesNotFireOnCitations', async () => {
    const onCitations = jest.fn();
    const user = userEvent.setup();

    await act(async () => {
      renderWithProviders(<SprkChat {...defaultProps} onCitations={onCitations} />);
    });
    await waitFor(() => {
      const textarea = screen.getByTestId('chat-input-textarea');
      const nativeTextarea = textarea.querySelector('textarea') || textarea;
      expect(nativeTextarea).not.toBeDisabled();
    });

    const sseEvents = [
      { type: 'token', content: 'A plain, uncited answer.' },
      { type: 'done', content: null },
    ];
    pendingSseResponses.push(createSseStreamResponse(sseEvents));

    const textarea = screen.getByTestId('chat-input-textarea');
    const nativeTextarea = textarea.querySelector('textarea') || textarea;
    await user.type(nativeTextarea, 'Say something uncited.');
    await user.click(screen.getByTestId('chat-send-button'));

    await waitFor(() => {
      expect(screen.getByText(/A plain, uncited answer\./)).toBeInTheDocument();
    });
    expect(onCitations).not.toHaveBeenCalled();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 2: sseFlow_CitationClick_OpensPopover
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_CitationClick_OpensPopover', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'According to [1], the rule applies.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Company Rules',
              page: 10,
              excerpt: 'All employees must follow rule 5.',
              chunkId: 'cr-1',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Tell me about the rules', sseEvents);

    // Wait for citation marker
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // Click the citation marker to open the popover
    await user.click(screen.getByTestId('citation-marker-1'));

    // Popover should open with citation details
    await waitFor(() => {
      expect(screen.getByTestId('citation-popover-1')).toBeInTheDocument();
    });

    // Verify popover content
    expect(screen.getByText('Company Rules')).toBeInTheDocument();
    expect(screen.getByText('Page 10')).toBeInTheDocument();
    expect(screen.getByText('All employees must follow rule 5.')).toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 3: sseFlow_MultipleCitations_AllRendered
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_MultipleCitations_AllRendered', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'Sources [1], [2], and [3] all confirm this.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Doc A',
              page: 1,
              excerpt: 'Excerpt A',
              chunkId: 'a-1',
            },
            {
              id: 2,
              sourceName: 'Doc B',
              page: 2,
              excerpt: 'Excerpt B',
              chunkId: 'b-1',
            },
            {
              id: 3,
              sourceName: 'Doc C',
              page: 3,
              excerpt: 'Excerpt C',
              chunkId: 'c-1',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Show multiple sources', sseEvents);

    // Wait for all citation markers
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
        expect(screen.getByTestId('citation-marker-2')).toBeInTheDocument();
        expect(screen.getByTestId('citation-marker-3')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 4: sseFlow_UnmatchedMarkers_LeftAsPlainText
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_UnmatchedMarkers_LeftAsPlainText', async () => {
    const user = await renderChatWithSession();

    // Response contains [1] and [5], but only citation [1] is provided
    const sseEvents = [
      { type: 'token', content: 'See [1] and also [5] for details.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Known Doc',
              page: 1,
              excerpt: 'Known excerpt',
              chunkId: 'k-1',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Reference test', sseEvents);

    // Wait for citation marker [1]
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // [5] should NOT be rendered as a CitationMarker (no matching citation data)
    expect(screen.queryByTestId('citation-marker-5')).not.toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 5: sseFlow_NoCitations_NoMarkersRendered
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_NoCitations_NoMarkersRendered', async () => {
    const user = await renderChatWithSession();

    // Response with [1] in text but no citations event
    const sseEvents = [
      {
        type: 'token',
        content: 'Something with [1] in text but no citations.',
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'No citations test', sseEvents);

    // Wait for message to render
    await waitFor(
      () => {
        expect(screen.getByText('Something with [1] in text but no citations.')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // No citation markers should be rendered
    expect(screen.queryByTestId('citation-marker-1')).not.toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 6: sseFlow_PopoverShowsSourceAndExcerpt
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_PopoverShowsSourceAndExcerpt', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'Reference [1] here.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Annual Financial Report 2025',
              page: 15,
              excerpt: 'Revenue increased by 12% year-over-year driven by strong sales.',
              chunkId: 'fin-1',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Financial data', sseEvents);

    // Wait for marker
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // Click to open popover
    await user.click(screen.getByTestId('citation-marker-1'));

    await waitFor(() => {
      expect(screen.getByTestId('citation-popover-1')).toBeInTheDocument();
    });

    // Verify all popover fields
    expect(screen.getByText('Annual Financial Report 2025')).toBeInTheDocument();
    expect(screen.getByText('Page 15')).toBeInTheDocument();
    expect(screen.getByText('Revenue increased by 12% year-over-year driven by strong sales.')).toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 7: sseFlow_CitationWithoutPage_NoPageShown
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_CitationWithoutPage_NoPageShown', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'See [1] for details.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Web Article',
              page: null,
              excerpt: 'Online content excerpt',
              chunkId: 'web-1',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Web source test', sseEvents);

    // Wait for marker
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // Click to open popover
    await user.click(screen.getByTestId('citation-marker-1'));

    await waitFor(() => {
      expect(screen.getByTestId('citation-popover-1')).toBeInTheDocument();
    });

    // Source should appear, page should NOT
    expect(screen.getByText('Web Article')).toBeInTheDocument();
    expect(screen.queryByText(/^Page\s/)).not.toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 8: sseFlow_WebCitation_ShowsGlobeIconAndExternalBadge
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_WebCitation_ShowsGlobeIconAndExternalBadge', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'According to [1], the ruling was clear.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Smith v. Jones Case Analysis',
              page: null,
              excerpt: 'The court ruled in favor.',
              chunkId: 'https://www.example.com/smith-v-jones',
              sourceType: 'web',
              url: 'https://www.example.com/smith-v-jones',
              snippet: 'The court ruled in favor of the plaintiff based on established precedent.',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'What was the ruling?', sseEvents);

    // Wait for citation marker
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // Click to open popover
    await user.click(screen.getByTestId('citation-marker-1'));

    await waitFor(() => {
      expect(screen.getByTestId('citation-popover-1')).toBeInTheDocument();
    });

    // Verify web citation popover content
    expect(screen.getByText('Smith v. Jones Case Analysis')).toBeInTheDocument();
    expect(screen.getByTestId('citation-external-badge-1')).toBeInTheDocument();
    expect(screen.getByText('External Source')).toBeInTheDocument();
    expect(
      screen.getByText('The court ruled in favor of the plaintiff based on established precedent.')
    ).toBeInTheDocument();

    // Verify clickable URL link
    const link = screen.getByTestId('citation-link-1');
    expect(link).toBeInTheDocument();
    expect(link.getAttribute('href')).toBe('https://www.example.com/smith-v-jones');
    expect(link.getAttribute('target')).toBe('_blank');
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 9: sseFlow_MixedCitations_DocumentAndWebRenderCorrectly
  // ─────────────────────────────────────────────────────────────────────

  it('sseFlow_MixedCitations_DocumentAndWebRenderCorrectly', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'Internal policy [1] and external research [2] agree.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Company Policy Handbook',
              page: 12,
              excerpt: 'All employees must comply with regulation.',
              chunkId: 'policy-chunk-1',
            },
            {
              id: 2,
              sourceName: 'Legal Research Database',
              page: null,
              excerpt: 'Recent regulatory changes.',
              chunkId: 'https://www.example.com/legal-research',
              sourceType: 'web',
              url: 'https://www.example.com/legal-research',
              snippet: 'Recent regulatory changes impact compliance requirements.',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Compare internal and external', sseEvents);

    // Wait for both citation markers
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
        expect(screen.getByTestId('citation-marker-2')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // Click document citation [1] — should show document icon and page
    await user.click(screen.getByTestId('citation-marker-1'));
    await waitFor(() => {
      expect(screen.getByTestId('citation-popover-1')).toBeInTheDocument();
    });
    expect(screen.getByText('Company Policy Handbook')).toBeInTheDocument();
    expect(screen.getByText('Page 12')).toBeInTheDocument();
    // No External Source badge for document citations
    expect(screen.queryByTestId('citation-external-badge-1')).not.toBeInTheDocument();
  });

  describe('a plain-words lead', () => {
    // A name that markdown would turn into a link, in a note followed by markdown.
    const note = '"www.example.com.pdf" [a](b) was not read.';
    const lead = `${note}\n\n`;
    const rest = 'The **answer**.';

    async function expectPlainNoteAndMarkdownRest() {
      await waitFor(() => expect(screen.getByText('answer').tagName).toBe('STRONG'));
      expect(screen.getByText(note)).toBeInTheDocument();
      expect(document.querySelector('[role="listitem"] a')).toBeNull();
    }

    it('shows the streamed note as written when the answer is finished', async () => {
      const user = await renderChatWithSession();

      await sendMessageAndStream(user, 'Summarize', [
        { type: 'token', content: lead, data: { plainWords: true } },
        { type: 'token', content: rest },
        { type: 'done', content: null },
      ]);

      await expectPlainNoteAndMarkdownRest();
    });

    it('keeps a marker in the note as text when the answer has citations', async () => {
      const user = await renderChatWithSession();

      await sendMessageAndStream(user, 'Summarize', [
        { type: 'token', content: '"Lease[1].pdf" was not read.\n\n', data: { plainWords: true } },
        { type: 'token', content: 'The rent is due monthly [1].' },
        {
          type: 'citations',
          content: null,
          data: { citations: [{ id: 1, sourceName: 'Other.pdf', page: 1, excerpt: 'Rent.', chunkId: 'c1' }] },
        },
        { type: 'done', content: null },
      ]);

      await waitFor(() => expect(screen.getAllByTestId('citation-marker-1')).toHaveLength(1));
      expect(screen.getByText(/"Lease\[1\]\.pdf" was not read\./)).toBeInTheDocument();
    });

    it('shows the note of a reopened conversation as written', async () => {
      mockFetch.mockImplementation((url: string) =>
        Promise.resolve(
          createFetchResponse(
            url.includes('/history')
              ? {
                  sessionId: 'session-123',
                  messages: [
                    {
                      role: 'Assistant',
                      content: lead + rest,
                      timestamp: '2026-10-15T00:00:00Z',
                      plainLength: lead.length,
                    },
                  ],
                }
              : url.includes('/playbooks')
                ? PLAYBOOKS_RESPONSE
                : SESSION_RESPONSE
          )
        )
      );

      await act(async () => {
        renderWithProviders(<SprkChat {...defaultProps} sessionId="session-123" />);
      });

      await expectPlainNoteAndMarkdownRest();
    });
  });
});

// ---------------------------------------------------------------------------
// Combined Flow Tests
// ---------------------------------------------------------------------------

describe('SprkChat - Combined Suggestions and Citations Flow', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    setupFetchRouter();
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  /**
   * Helper: render SprkChat and wait for session to be established.
   */
  async function renderChatWithSession() {
    const user = userEvent.setup();

    await act(async () => {
      renderWithProviders(<SprkChat {...defaultProps} />);
    });

    // Wait for session to be created - textarea disabled reflects: isStreaming || !session || isSessionLoading
    await waitFor(() => {
      const textarea = screen.getByTestId('chat-input-textarea');
      const nativeTextarea = textarea.querySelector('textarea') || textarea;
      expect(nativeTextarea).not.toBeDisabled();
    });

    return user;
  }

  /**
   * Helper: type a message, queue an SSE response, and click send.
   */
  async function sendMessageAndStream(
    user: ReturnType<typeof userEvent.setup>,
    messageText: string,
    sseEvents: Array<Record<string, unknown>>
  ) {
    pendingSseResponses.push(createSseStreamResponse(sseEvents));

    const textarea = screen.getByTestId('chat-input-textarea');
    const nativeTextarea = textarea.querySelector('textarea') || textarea;
    await user.type(nativeTextarea, messageText);
    await user.click(screen.getByTestId('chat-send-button'));
  }

  // ─────────────────────────────────────────────────────────────────────
  // Test 1: combinedFlow_BothEventsPresent_BothFeaturesWork
  // ─────────────────────────────────────────────────────────────────────

  it('combinedFlow_BothEventsPresent_BothFeaturesWork', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'The document [1] states the policy.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Policy Guide',
              page: 5,
              excerpt: 'Policy excerpt',
              chunkId: 'pg-1',
            },
          ],
        },
      },
      {
        type: 'suggestions',
        content: null,
        data: {
          suggestions: [
            { kind: 'question', label: 'Explain the policy', targetBindingId: null, actionId: null },
            { kind: 'question', label: 'Show related documents', targetBindingId: null, actionId: null },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Tell me about the policy', sseEvents);

    // Both citations and suggestions should be present
    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
        expect(screen.getByTestId('sprkchat-suggestions')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // Verify citations
    expect(screen.getByTestId('citation-marker-1').textContent).toContain('[1]');

    // Verify suggestions
    expect(screen.getByTestId('suggestion-chip-0')).toBeInTheDocument();
    expect(screen.getByTestId('suggestion-chip-1')).toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 2: combinedFlow_SuggestionsOnly_NoCitationsRendered
  // ─────────────────────────────────────────────────────────────────────

  it('combinedFlow_SuggestionsOnly_NoCitationsRendered', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'Here is a general answer.' },
      {
        type: 'suggestions',
        content: null,
        data: {
          suggestions: [
            { kind: 'question', label: 'Tell me more', targetBindingId: null, actionId: null },
            { kind: 'question', label: 'What else?', targetBindingId: null, actionId: null },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'General question', sseEvents);

    await waitFor(
      () => {
        expect(screen.getByTestId('sprkchat-suggestions')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // No citation markers
    expect(screen.queryByTestId('citation-marker-1')).not.toBeInTheDocument();

    // Suggestions should work
    expect(screen.getByTestId('suggestion-chip-0')).toBeInTheDocument();
  });

  // ─────────────────────────────────────────────────────────────────────
  // Test 3: combinedFlow_CitationsOnly_NoSuggestionsShown
  // ─────────────────────────────────────────────────────────────────────

  it('combinedFlow_CitationsOnly_NoSuggestionsShown', async () => {
    const user = await renderChatWithSession();

    const sseEvents = [
      { type: 'token', content: 'The data from [1] shows this.' },
      {
        type: 'citations',
        content: null,
        data: {
          citations: [
            {
              id: 1,
              sourceName: 'Data Report',
              page: 22,
              excerpt: 'Statistical analysis',
              chunkId: 'dr-1',
            },
          ],
        },
      },
      { type: 'done', content: null },
    ];

    await sendMessageAndStream(user, 'Show me data', sseEvents);

    await waitFor(
      () => {
        expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
      },
      { timeout: 3000 }
    );

    // No suggestions
    expect(screen.queryByTestId('sprkchat-suggestions')).not.toBeInTheDocument();

    // Citation should work
    expect(screen.getByTestId('citation-marker-1').textContent).toContain('[1]');
  });
});

// ---------------------------------------------------------------------------
// Single-read delivery (#1906): the final tokens and the terminal event arrive
// in ONE network read, so React commits the last setContent together with
// setIsStreaming(false). The reply must still render in full. Do not add delays
// or flush React between events here — that hides the bug these tests guard.
// ---------------------------------------------------------------------------

function createSingleReadSseResponse(events: Array<Record<string, unknown>>): Response {
  const text = events.map(evt => `data: ${JSON.stringify(evt)}\n\n`).join('');
  const chunk = new TextEncoder().encode(text);
  let delivered = false;
  return {
    ok: true,
    status: 200,
    body: {
      getReader: () => ({
        read: async () => {
          if (delivered) return { done: true, value: undefined };
          delivered = true;
          return { done: false, value: chunk };
        },
        releaseLock: () => {},
        cancel: async () => {},
      }),
    },
    text: jest.fn().mockResolvedValue(text),
    headers: new Headers(),
  } as unknown as Response;
}

describe('SprkChat - final content delivered in a single read', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    setupFetchRouter();
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  async function sendWithSingleRead(events: Array<Record<string, unknown>>) {
    const user = userEvent.setup();
    await act(async () => {
      renderWithProviders(<SprkChat {...defaultProps} />);
    });
    await waitFor(() => {
      const textarea = screen.getByTestId('chat-input-textarea');
      expect(textarea.querySelector('textarea') || textarea).not.toBeDisabled();
    });

    pendingSseResponses.push(createSingleReadSseResponse(events));
    const textarea = screen.getByTestId('chat-input-textarea');
    await user.type(textarea.querySelector('textarea') || textarea, 'Question');
    await user.click(screen.getByTestId('chat-send-button'));
  }

  it('singleRead_TokensCitationsAndDone_RendersFullTextAndMarker', async () => {
    await sendWithSingleRead([
      { type: 'token', content: 'According to ' },
      { type: 'token', content: '[1], the rule applies.' },
      {
        type: 'citations',
        content: null,
        data: { citations: [{ id: 1, sourceName: 'Company Rules', page: 10, excerpt: 'Rule 5.', chunkId: 'cr-1' }] },
      },
      { type: 'done', content: null },
    ]);

    await waitFor(() => {
      expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
    });
    expect(screen.getByText(/the rule applies\./)).toBeInTheDocument();
  });

  it('singleRead_StreamClosesWithoutDone_RendersFullText', async () => {
    await sendWithSingleRead([{ type: 'token', content: 'An answer with no done event.' }]);

    await waitFor(() => {
      expect(screen.getByText('An answer with no done event.')).toBeInTheDocument();
    });
  });

  it('citations_StayOnTheirReplyAfterTheNextTurn', async () => {
    await sendWithSingleRead([
      { type: 'token', content: 'Cited answer [1].' },
      {
        type: 'citations',
        content: null,
        data: { citations: [{ id: 1, sourceName: 'Doc A', page: 1, excerpt: 'A', chunkId: 'a-1' }] },
      },
      { type: 'done', content: null },
    ]);
    await waitFor(() => expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument());

    // Second turn without citations: the first reply's marker must survive.
    pendingSseResponses.push(
      createSingleReadSseResponse([
        { type: 'token', content: 'Second, uncited answer.' },
        { type: 'done', content: null },
      ])
    );
    const user = userEvent.setup();
    const textarea = screen.getByTestId('chat-input-textarea');
    await waitFor(() => expect(textarea.querySelector('textarea') || textarea).not.toBeDisabled());
    await user.type(textarea.querySelector('textarea') || textarea, 'Follow-up');
    await user.click(screen.getByTestId('chat-send-button'));

    await waitFor(() => expect(screen.getByText('Second, uncited answer.')).toBeInTheDocument());
    expect(screen.getByTestId('citation-marker-1')).toBeInTheDocument();
  });

  it('singleRead_ErrorAfterPartialContent_KeepsPartialTextAndShowsError', async () => {
    await sendWithSingleRead([
      { type: 'token', content: 'Partial answer before failure.' },
      { type: 'error', content: 'Upstream model failed' },
    ]);

    await waitFor(() => {
      expect(screen.getByText(/Upstream model failed/)).toBeInTheDocument();
    });
    expect(screen.getByText('Partial answer before failure.')).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// A host-injected message that arrives while a reply is streaming must not be
// overwritten by the stream (#1906 review, F2).
// ---------------------------------------------------------------------------

describe('SprkChat - injection during a streaming reply', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    setupFetchRouter();
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  it('injectedMessage_DuringStream_IsKeptAndReplyStaysInItsOwnBubble', async () => {
    // Stream: first token, then wait for `release` before the rest + done.
    let release: () => void = () => {};
    const gate = new Promise<void>(r => (release = r));
    const encoder = new TextEncoder();
    const sse = (events: Array<Record<string, unknown>>) =>
      encoder.encode(events.map(e => `data: ${JSON.stringify(e)}\n\n`).join(''));
    const frames = [
      sse([{ type: 'token', content: 'Reply part one. ' }]),
      sse([
        { type: 'token', content: 'Reply part two.' },
        { type: 'done', content: null },
      ]),
    ];
    let i = 0;
    pendingSseResponses.push({
      ok: true,
      status: 200,
      body: {
        getReader: () => ({
          read: async () => {
            if (i === 1) await gate;
            return i < frames.length ? { done: false, value: frames[i++] } : { done: true, value: undefined };
          },
          releaseLock: () => {},
        }),
      },
      headers: new Headers(),
    } as unknown as Response);

    const user = userEvent.setup();
    let view: ReturnType<typeof renderWithProviders>;
    await act(async () => {
      view = renderWithProviders(<SprkChat {...defaultProps} />);
    });
    const textarea = screen.getByTestId('chat-input-textarea');
    await waitFor(() => expect(textarea.querySelector('textarea') || textarea).not.toBeDisabled());
    await user.type(textarea.querySelector('textarea') || textarea, 'Summarize');
    await user.click(screen.getByTestId('chat-send-button'));
    await waitFor(() => expect(screen.getByText(/Reply part one\./)).toBeInTheDocument());

    const injected = {
      role: 'Assistant' as const,
      content: 'Injected status line.',
      timestamp: '2026-10-15T00:00:00Z',
    };
    await act(async () => {
      view!.rerender(<SprkChat {...defaultProps} injectLocalMessage={injected} />);
    });
    await act(async () => {
      release();
    });

    await waitFor(() => expect(screen.getByText('Reply part one. Reply part two.')).toBeInTheDocument());
    expect(screen.getByText('Injected status line.')).toBeInTheDocument();
  });
});
