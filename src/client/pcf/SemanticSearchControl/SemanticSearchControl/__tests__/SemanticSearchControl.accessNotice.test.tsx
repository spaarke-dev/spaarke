/**
 * The control says so when the server could not confirm which documents the user may open (#3528), driven through the
 * real SemanticSearchControl.
 *
 * Before the fix `metadata.warnings` was read nowhere, so a search whose access check did not run showed "No results
 * found", and a 503 showed "Something went wrong". The hook and the API service run for real; only auth bootstrap, the
 * network and the list view are replaced (as in the paging tests).
 *
 *   - empty + ACCESS_CHECK_UNAVAILABLE        -> the message and a Retry; never "No results found"
 *   - results + ACCESS_CHECK_UNAVAILABLE / PARTIAL_RESULTS -> a banner above the results, results still shown
 *   - 503 with code ACCESS_CHECK_UNAVAILABLE   -> the message, not "Something went wrong", not a permission message
 *   - no warning                               -> unchanged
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
    // The real list view needs an IntersectionObserver, which jsdom has none of; this stub shows the rows.
    ListView: (props: { results: { documentId: string; name: string }[] }) => (
      <div>
        {props.results.map(r => (
          <div key={r.documentId}>{r.name}</div>
        ))}
      </div>
    ),
  };
});

import * as React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '../../../../shared/Spaarke.Auth/src/errors';
import { SemanticSearchControl } from '../SemanticSearchControl';
import type { ISemanticSearchControlProps } from '../types';

const UNAVAILABLE = "We couldn't confirm which documents you can open right now. Try again in a moment.";
const PARTIAL = "Some results may be missing because we couldn't confirm your access to them. Try again in a moment.";

const raw = (value: unknown) => ({ raw: value });

function makeContext(): ISemanticSearchControlProps['context'] {
  return {
    parameters: {
      apiBaseUrl: raw('https://api.example.com'),
      tenantId: raw('t'),
      clientAppId: raw('c'),
      bffAppId: raw('b'),
      searchScope: raw('all'),
      compactMode: raw(false),
      showViewToggle: raw(true),
    },
    page: undefined,
    webAPI: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
    userSettings: { userId: 'user-1' },
    mode: { isControlDisabled: false },
  } as unknown as ISemanticSearchControlProps['context'];
}

/** A server page: `names` are the rows, `warnings` the codes in metadata.warnings (omitted when none). */
function page(names: string[], warnings?: string[]) {
  return {
    results: names.map(name => ({ documentId: `id-${name}`, name, documentType: 'Contract' })),
    metadata: {
      searchDurationMs: 1,
      query: '',
      totalResults: names.length,
      ...(warnings ? { warnings: warnings.map(code => ({ code, message: code })) } : {}),
    },
  };
}

/** What the next /api/ai/search call returns: a payload, or an Error to throw. */
let searchQueue: ({ payload: unknown } | { error: Error })[] = [];

const accessCheckUnavailable503 = () =>
  new ApiError('Service Unavailable', 503, {
    title: 'Service Unavailable',
    status: 503,
    code: 'ACCESS_CHECK_UNAVAILABLE',
    detail: 'Dataverse request timed out.',
  });

function searchCalls(): number {
  return mockAuthenticatedFetch.mock.calls.filter(([url]) => String(url).endsWith('/api/ai/search')).length;
}

function renderControl() {
  return render(
    <FluentProvider theme={webLightTheme}>
      <SemanticSearchControl context={makeContext()} notifyOutputChanged={jest.fn()} onDocumentSelect={jest.fn()} />
    </FluentProvider>
  );
}

describe('SemanticSearchControl - access could not be confirmed (#3528)', () => {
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

  it('empty + ACCESS_CHECK_UNAVAILABLE: says so with a Retry, never "No results found"', async () => {
    searchQueue.push({ payload: page([], ['ACCESS_CHECK_UNAVAILABLE']) });
    renderControl();

    expect(await screen.findByText(UNAVAILABLE)).toBeInTheDocument();
    expect(screen.getByTestId('access-notice-retry')).toBeInTheDocument();
    expect(screen.queryByText('No results found')).not.toBeInTheDocument();
    expect(screen.queryByText(/timed out|timeout/i)).not.toBeInTheDocument();
  });

  it('Retry runs the same search again', async () => {
    searchQueue.push({ payload: page([], ['ACCESS_CHECK_UNAVAILABLE']) });
    searchQueue.push({ payload: page(['Lease.docx']) });
    renderControl();

    fireEvent.click(await screen.findByTestId('access-notice-retry'));

    expect(await screen.findByText('Lease.docx')).toBeInTheDocument();
    expect(searchCalls()).toBe(2);
    expect(screen.queryByText(UNAVAILABLE)).not.toBeInTheDocument();
  });

  it('results + ACCESS_CHECK_UNAVAILABLE: a banner above the results, results still shown', async () => {
    searchQueue.push({ payload: page(['Lease.docx'], ['ACCESS_CHECK_UNAVAILABLE']) });
    renderControl();

    expect(await screen.findByText(PARTIAL)).toBeInTheDocument();
    expect(screen.getByText('Lease.docx')).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE)).not.toBeInTheDocument();
  });

  it('results + PARTIAL_RESULTS: the same banner, results still shown', async () => {
    searchQueue.push({ payload: page(['Lease.docx'], ['PARTIAL_RESULTS']) });
    renderControl();

    expect(await screen.findByText(PARTIAL)).toBeInTheDocument();
    expect(screen.getByText('Lease.docx')).toBeInTheDocument();
  });

  it('503 ACCESS_CHECK_UNAVAILABLE: the message, not "Something went wrong" and not a permission message', async () => {
    searchQueue.push({ error: accessCheckUnavailable503() });
    renderControl();

    expect(await screen.findByText(UNAVAILABLE)).toBeInTheDocument();
    expect(screen.getByTestId('access-notice-retry')).toBeInTheDocument();
    expect(screen.queryByText('Something went wrong')).not.toBeInTheDocument();
    expect(screen.queryByText(/permission/i)).not.toBeInTheDocument();
    expect(screen.queryByText('No results found')).not.toBeInTheDocument();
  });

  it('a 503 without that code is still the generic error', async () => {
    searchQueue.push({ error: new ApiError('Unavailable', 503, null) });
    renderControl();

    expect(await screen.findByText('Something went wrong')).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE)).not.toBeInTheDocument();
  });

  it('no warning: unchanged. An empty page says "No results found" and shows no notice', async () => {
    searchQueue.push({ payload: page([]) });
    renderControl();

    expect(await screen.findByText('No results found')).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE)).not.toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
  });

  it('no warning: results are shown with no banner', async () => {
    searchQueue.push({ payload: page(['Lease.docx']) });
    renderControl();

    expect(await screen.findByText('Lease.docx')).toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
  });

  it('PARTIAL_RESULTS with nothing shown is unchanged ("No results found")', async () => {
    searchQueue.push({ payload: page([], ['PARTIAL_RESULTS']) });
    renderControl();

    expect(await screen.findByText('No results found')).toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
  });
});
