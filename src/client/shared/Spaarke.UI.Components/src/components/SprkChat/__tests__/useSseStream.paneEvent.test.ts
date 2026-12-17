/**
 * useSseStream - the BFF's `output_pane` frame reaches the pane-event callback (#4237)
 *
 * The BFF writes a tool's widget as a standard chat frame
 *   {"type":"output_pane","content":null,"data":{"widgetType":"SearchResults","widgetData":{...}}}
 * but `parsePaneEvent` only knew the `{"event":"output_pane","widgetType","payload"}` shape, and `processEvent` has no
 * `output_pane` branch, so the frame was dropped and the Console never opened a search results tab.
 *
 * Covers: the wire frame maps to the same IAiPaneEvent; only a listed widget type is mapped (others stay dropped, as
 * before); the legacy shape still parses; and, through the real fetch loop, the registered callback receives the event
 * for a SearchResults frame and nothing for a turn without one.
 */

import { renderHook, act, waitFor } from '@testing-library/react';
import { useSseStream, parsePaneEvent } from '../hooks/useSseStream';

import { TextEncoder, TextDecoder } from 'util';
(global as any).TextEncoder = TextEncoder;
(global as any).TextDecoder = TextDecoder;

const mockFetch = jest.fn();
(global as any).fetch = mockFetch;

const getToken = () => Promise.resolve('header.e30.sig');

const SEARCH_WIDGET_DATA = {
  query: 'indemnity',
  results: [
    { id: 'doc-1', title: 'Alpha', excerpt: 'x', score: 0.9, documentId: 'doc-1', citationMarker: '[1]' },
    { id: 'doc-2', title: 'Beta', excerpt: 'y', score: 0.7, documentId: 'doc-2', citationMarker: '[2]' },
  ],
};

function wireLine(frame: Record<string, unknown>): string {
  return `data: ${JSON.stringify(frame)}`;
}

describe('parsePaneEvent - BFF chat-frame output_pane (#4237)', () => {
  it('maps a SearchResults output_pane frame to an IAiPaneEvent carrying the widget data', () => {
    const event = parsePaneEvent(
      wireLine({ type: 'output_pane', content: null, data: { widgetType: 'SearchResults', widgetData: SEARCH_WIDGET_DATA } })
    );

    expect(event).toEqual({ event: 'output_pane', widgetType: 'SearchResults', payload: SEARCH_WIDGET_DATA });
  });

  it('maps a SearchResults frame with no hits (the widget shows its empty state)', () => {
    const event = parsePaneEvent(
      wireLine({
        type: 'output_pane',
        content: null,
        data: { widgetType: 'SearchResults', widgetData: { query: 'nothing', results: [] } },
      })
    );

    expect(event).toEqual({
      event: 'output_pane',
      widgetType: 'SearchResults',
      payload: { query: 'nothing', results: [] },
    });
  });

  it('still parses the original {event: output_pane} shape', () => {
    const line = wireLine({ event: 'output_pane', widgetType: 'AnalysisEditor', payload: { a: 1 } });
    expect(parsePaneEvent(line)).toEqual({ event: 'output_pane', widgetType: 'AnalysisEditor', payload: { a: 1 } });
  });

  it('negative: an output_pane frame for a widget type that is not listed stays dropped', () => {
    const frame = { type: 'output_pane', content: null, data: { widgetType: 'ChartViewer', widgetData: { a: 1 } } };
    expect(parsePaneEvent(wireLine(frame))).toBeNull();
  });

  it('negative: a frame with no widget data, or a malformed data block, is dropped (never throws)', () => {
    expect(parsePaneEvent(wireLine({ type: 'output_pane', content: null, data: { widgetType: 'SearchResults' } }))).toBeNull();
    expect(
      parsePaneEvent(wireLine({ type: 'output_pane', content: null, data: { widgetType: 'SearchResults', widgetData: 'x' } }))
    ).toBeNull();
    expect(parsePaneEvent(wireLine({ type: 'output_pane', content: null }))).toBeNull();
    expect(parsePaneEvent(wireLine({ type: 'output_pane', content: null, data: null }))).toBeNull();
  });

  it('negative: other chat frames are not pane events', () => {
    expect(parsePaneEvent(wireLine({ type: 'token', content: 'hi' }))).toBeNull();
    expect(
      parsePaneEvent(wireLine({ type: 'source_pane', content: null, data: { widgetType: 'DocumentViewer', widgetData: {} } }))
    ).toBeNull();
  });
});

function sseBody(frames: Array<Record<string, unknown>>): Response {
  const chunk = new TextEncoder().encode(frames.map(f => `data: ${JSON.stringify(f)}\n\n`).join(''));
  let delivered = false;
  return {
    ok: true,
    status: 200,
    body: {
      getReader: () => ({
        read: () => {
          if (!delivered) {
            delivered = true;
            return Promise.resolve({ done: false, value: chunk });
          }
          return Promise.resolve({ done: true, value: undefined });
        },
        releaseLock: () => {},
      }),
    },
  } as unknown as Response;
}

describe('useSseStream - forwards the BFF output_pane frame to setOnPaneEvent (#4237)', () => {
  beforeEach(() => mockFetch.mockReset());

  it('a turn with a SearchResults frame calls the pane-event callback once with the hits', async () => {
    mockFetch.mockResolvedValueOnce(
      sseBody([
        { type: 'typing_start', content: null },
        { type: 'output_pane', content: null, data: { widgetType: 'SearchResults', widgetData: SEARCH_WIDGET_DATA } },
        { type: 'token', content: 'Found two documents.' },
        { type: 'done', content: null },
      ])
    );
    const onPaneEvent = jest.fn();
    const { result } = renderHook(() => useSseStream());
    act(() => result.current.setOnPaneEvent(onPaneEvent));

    act(() => {
      result.current.startStream('https://api/x', { message: 'find indemnity documents' }, getToken);
    });
    await waitFor(() => expect(result.current.isDone).toBe(true));

    expect(onPaneEvent).toHaveBeenCalledTimes(1);
    expect(onPaneEvent).toHaveBeenCalledWith({
      event: 'output_pane',
      widgetType: 'SearchResults',
      payload: SEARCH_WIDGET_DATA,
    });
    // The chat answer is unchanged by the pane frame.
    expect(result.current.content).toBe('Found two documents.');
  });

  it('a turn without a pane frame does not call the callback', async () => {
    mockFetch.mockResolvedValueOnce(
      sseBody([
        { type: 'token', content: 'Hello.' },
        { type: 'done', content: null },
      ])
    );
    const onPaneEvent = jest.fn();
    const { result } = renderHook(() => useSseStream());
    act(() => result.current.setOnPaneEvent(onPaneEvent));

    act(() => {
      result.current.startStream('https://api/x', { message: 'hi' }, getToken);
    });
    await waitFor(() => expect(result.current.isDone).toBe(true));

    expect(onPaneEvent).not.toHaveBeenCalled();
  });
});
