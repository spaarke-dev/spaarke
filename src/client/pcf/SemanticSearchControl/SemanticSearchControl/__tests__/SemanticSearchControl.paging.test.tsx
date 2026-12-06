/**
 * Paging, driven through the real SemanticSearchControl (#3439 review).
 *
 * The hook and the API service run for real; only the edges are replaced: auth bootstrap, the network
 * (`authenticatedFetch`, answered per request from a queue) and the list view (a stub that shows the rows and
 * exposes the lazy-load sentinel the real list view attaches to an IntersectionObserver, which jsdom has none of).
 *
 * What these prove, that the hook tests alone cannot:
 *  - the DEFAULT view (the "associated only" toggle on) wires the sentinel, so a second page is requested at the
 *    server's `nextOffset`;
 *  - an all-records search sends `associatedOnly: false` (the toggle is hidden there) and pages by cursor;
 *  - a failed page keeps the loaded rows, shows an inline retry, and the retry asks for the same page again.
 */

const mockAuthenticatedFetch = jest.fn();
jest.mock('@spaarke/auth', () => ({
  // The real guards (structural, like production) - only the network edge is replaced.
  ...jest.requireActual('../../../../shared/Spaarke.Auth/src/errorGuards'),
  authenticatedFetch: (...args: unknown[]) => mockAuthenticatedFetch(...args),
  getTelemetryConnectionString: jest.fn().mockResolvedValue(null),
}));

jest.mock('../authInit', () => ({ initializeAuth: jest.fn().mockResolvedValue(undefined) }));
jest.mock('../../../shared/utils/environmentVariables', () => ({
  getApiBaseUrl: jest.fn().mockResolvedValue('https://api.example.com'),
  resolveSignInIdentity: jest.fn().mockResolvedValue({ tenantId: 't', clientAppId: 'c', bffAppId: 'b' }),
}));
jest.mock('../services/SearchIndexResolver', () => ({
  resolveSearchIndexNameAsync: jest.fn().mockResolvedValue(null),
}));
jest.mock('@spaarke/ui-components/dist/services/AppInsightsService', () => ({
  AppInsightsService: { trackEvent: jest.fn(), initializeFromRuntime: jest.fn() },
}));
jest.mock('@spaarke/ui-components/dist/components/FindSimilarViewer', () => ({ FindSimilarViewerDialog: () => null }));
jest.mock('@spaarke/ui-components/dist/components/DocumentEmailWizard', () => ({ DocumentEmailWizard: () => null }));
jest.mock('@spaarke/ui-components/dist/components/EmailComposer', () => ({
  createXrmEmailComposeHandlers: () => ({}),
}));

jest.mock('../components', () => {
  const actual = jest.requireActual('../components');
  return {
    ...actual,
    // The real list view attaches `onLoadMoreSentinel` to an IntersectionObserver; this stub shows the rows and
    // renders a button only when the control wired the sentinel, so a click is "the sentinel scrolled into view".
    ListView: (props: { results: { documentId: string; name: string }[]; onLoadMoreSentinel?: () => void }) => (
      <div>
        {props.results.map(r => (
          <div key={r.documentId}>{r.name}</div>
        ))}
        {props.onLoadMoreSentinel && (
          <button type="button" onClick={props.onLoadMoreSentinel}>
            sentinel
          </button>
        )}
      </div>
    ),
  };
});

import * as React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '../../../../shared/Spaarke.Auth/src/errors';
import { SemanticSearchControl } from '../SemanticSearchControl';
import type { ISemanticSearchControlProps } from '../types';

const raw = (value: unknown) => ({ raw: value });

/** On a matter form (entity scope) or not on a form with the configured scope 'all'. */
function makeContext(scope: 'matter' | 'all'): ISemanticSearchControlProps['context'] {
  return {
    parameters: {
      apiBaseUrl: raw('https://api.example.com'),
      tenantId: raw('t'),
      clientAppId: raw('c'),
      bffAppId: raw('b'),
      searchScope: raw(scope === 'all' ? 'all' : 'entity'),
      compactMode: raw(false),
      showViewToggle: raw(true),
    },
    page: scope === 'matter' ? { entityId: 'matter-1', entityTypeName: 'sprk_matter' } : undefined,
    webAPI: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
    userSettings: { userId: 'user-1' },
    mode: { isControlDisabled: false },
  } as unknown as ISemanticSearchControlProps['context'];
}

/** A server page of search results: `names` are the rows, `metadata` the server's paging answer. */
function page(names: string[], metadata: Record<string, unknown>) {
  return {
    results: names.map(name => ({ documentId: `id-${name}`, name, documentType: 'Contract' })),
    metadata: { searchDurationMs: 1, query: '', ...metadata },
  };
}

/** What the next /api/ai/search call returns: a payload, or an Error to throw. */
let searchQueue: ({ payload: unknown } | { error: Error })[] = [];

/** The JSON bodies POSTed to /api/ai/search, in order. */
interface SentBody {
  scope?: string;
  entityType?: string;
  associatedOnly?: boolean;
  options: { offset?: number; cursor?: string };
}

function sentBodies(): SentBody[] {
  return mockAuthenticatedFetch.mock.calls
    .filter(([url]) => String(url).endsWith('/api/ai/search'))
    .map(([, init]) => JSON.parse((init as RequestInit).body as string));
}

function renderControl(scope: 'matter' | 'all') {
  return render(
    <FluentProvider theme={webLightTheme}>
      <SemanticSearchControl
        context={makeContext(scope)}
        notifyOutputChanged={jest.fn()}
        onDocumentSelect={jest.fn()}
      />
    </FluentProvider>
  );
}

describe('SemanticSearchControl - paging (#3439 review)', () => {
  beforeEach(() => {
    searchQueue = [];
    mockAuthenticatedFetch.mockReset();
    mockAuthenticatedFetch.mockImplementation(async (url: string) => {
      if (!String(url).endsWith('/api/ai/search')) return { ok: false, status: 404, json: async () => ({}) };
      const next = searchQueue.shift();
      if (!next) throw new Error('unexpected extra search request');
      if ('error' in next) throw next.error;
      return { ok: true, status: 200, json: async () => next.payload };
    });
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  it('the default associated view loads the next page at the server nextOffset and shows the full total', async () => {
    searchQueue.push({ payload: page(['Doc A', 'Doc B'], { totalResults: 4, nextOffset: 2 }) });
    searchQueue.push({ payload: page(['Doc C', 'Doc D'], { totalResults: 4, nextOffset: null }) });
    renderControl('matter');

    expect(await screen.findByText('Doc A')).toBeInTheDocument();
    // The server's total, not the rows loaded so far.
    expect(await screen.findByText('4 associated documents')).toBeInTheDocument();

    fireEvent.click(await screen.findByRole('button', { name: 'sentinel' }));

    expect(await screen.findByText('Doc D')).toBeInTheDocument();
    const bodies = sentBodies();
    expect(bodies).toHaveLength(2);
    expect(bodies[0]).toEqual(expect.objectContaining({ scope: 'entity', entityType: 'matter', associatedOnly: true }));
    expect(bodies[1].associatedOnly).toBe(true);
    expect(bodies[1].options.offset).toBe(2);
    expect(bodies[1].options).not.toHaveProperty('cursor');
    // The server's next offset was null: nothing more to load, so no sentinel.
    await waitFor(() => expect(screen.queryByRole('button', { name: 'sentinel' })).not.toBeInTheDocument());
    expect(screen.getByText('4 associated documents')).toBeInTheDocument();
  });

  it('an all-records search sends associatedOnly false (the toggle is hidden there) and pages by cursor', async () => {
    searchQueue.push({ payload: page(['Doc A', 'Doc B'], { totalResults: 2, nextCursor: 'cursor-1' }) });
    searchQueue.push({ payload: page(['Doc C'], { totalResults: 1, nextCursor: null }) });
    renderControl('all');

    expect(await screen.findByText('Doc A')).toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: 'sentinel' }));
    expect(await screen.findByText('Doc C')).toBeInTheDocument();

    const bodies = sentBodies();
    expect(bodies).toHaveLength(2);
    expect(bodies[0]).toEqual(expect.objectContaining({ scope: 'all', associatedOnly: false }));
    expect(bodies[0].options.offset).toBe(0);
    expect(bodies[0].options).not.toHaveProperty('cursor');
    expect(bodies[1]).toEqual(expect.objectContaining({ scope: 'all', associatedOnly: false }));
    expect(bodies[1].options).toEqual(expect.objectContaining({ offset: 0, cursor: 'cursor-1' }));
  });

  it('a failed page keeps the loaded rows, shows an inline retry, and the retry asks for the same page again', async () => {
    searchQueue.push({ payload: page(['Doc A', 'Doc B'], { totalResults: 4, nextOffset: 2 }) });
    searchQueue.push({ error: new ApiError('Unavailable', 503, null) });
    searchQueue.push({ payload: page(['Doc C', 'Doc D'], { totalResults: 4, nextOffset: null }) });
    renderControl('matter');

    expect(await screen.findByText('Doc A')).toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: 'sentinel' }));

    // The rows stay; the failure is shown at the end of the list, not instead of it.
    expect(await screen.findByText('More results could not be loaded.')).toBeInTheDocument();
    expect(screen.getByText('Doc A')).toBeInTheDocument();
    expect(screen.getByText('Doc B')).toBeInTheDocument();
    // No automatic retry loop while the failure is showing.
    expect(screen.queryByRole('button', { name: 'sentinel' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('Doc D')).toBeInTheDocument();
    expect(screen.queryByText('More results could not be loaded.')).not.toBeInTheDocument();
    const bodies = sentBodies();
    expect(bodies).toHaveLength(3);
    expect(bodies[1].options.offset).toBe(2);
    expect(bodies[2].options.offset).toBe(2);
  });

  it('a failed first search still offers Retry, which searches again even with an empty query', async () => {
    searchQueue.push({ error: new ApiError('Unavailable', 503, null) });
    searchQueue.push({ payload: page(['Doc A'], { totalResults: 1, nextOffset: null }) });
    renderControl('matter');

    fireEvent.click(await screen.findByRole('button', { name: /try again/i }));

    expect(await screen.findByText('Doc A')).toBeInTheDocument();
    expect(sentBodies()).toHaveLength(2);
  });
});
