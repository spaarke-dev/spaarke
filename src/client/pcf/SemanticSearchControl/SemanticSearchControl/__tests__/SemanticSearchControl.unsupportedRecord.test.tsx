/**
 * A record form whose type search does not support (#3635), driven through the real SemanticSearchControl.
 *
 * On DEV a user on a Budget record got "You do not have permission to perform this search": the control sent the
 * table name as the search's entityType and the BFF refused it (403 ENTITY_TYPE_NOT_AUTHORIZABLE). The control now
 * sends no search there and says search is not available; supported forms are unchanged.
 *
 * The hook and the API service run for real; only auth bootstrap and the network are replaced (as in the paging
 * tests).
 */

const mockAuthenticatedFetch = jest.fn();
jest.mock('@spaarke/auth', () => ({
  ...jest.requireActual('../../../../shared/Spaarke.Auth/src/errorGuards'),
  authenticatedFetch: (...args: unknown[]) => mockAuthenticatedFetch(...args),
  getTelemetryConnectionString: jest.fn().mockResolvedValue(null),
}));

const mockInitializeAuth = jest.fn().mockResolvedValue(undefined);
jest.mock('../authInit', () => ({ initializeAuth: () => mockInitializeAuth() }));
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

import * as React from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SemanticSearchControl } from '../SemanticSearchControl';
import type { ISemanticSearchControlProps } from '../types';

const NOT_AVAILABLE = "Document search isn't available for this record type.";
const RECORD_ID = '3a785f76-c773-f011-b4cb-6045bdd8b757';

const raw = (value: unknown) => ({ raw: value });

function makeContext(
  entityTypeName: string,
  configuredScope: 'entity' | 'all'
): ISemanticSearchControlProps['context'] {
  return {
    parameters: {
      apiBaseUrl: raw('https://api.example.com'),
      tenantId: raw('t'),
      clientAppId: raw('c'),
      bffAppId: raw('b'),
      searchScope: raw(configuredScope),
      compactMode: raw(false),
      showViewToggle: raw(true),
    },
    page: { entityId: RECORD_ID, entityTypeName },
    webAPI: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
    userSettings: { userId: 'user-1' },
    mode: { isControlDisabled: false },
  } as unknown as ISemanticSearchControlProps['context'];
}

interface SentBody {
  scope?: string;
  entityType?: string;
  entityId?: string;
}

function sentBodies(): SentBody[] {
  return mockAuthenticatedFetch.mock.calls
    .filter(([url]) => String(url).endsWith('/api/ai/search'))
    .map(([, init]) => JSON.parse((init as RequestInit).body as string));
}

function renderControl(entityTypeName: string, configuredScope: 'entity' | 'all' = 'entity') {
  return render(
    <FluentProvider theme={webLightTheme}>
      <SemanticSearchControl
        context={makeContext(entityTypeName, configuredScope)}
        notifyOutputChanged={jest.fn()}
        onDocumentSelect={jest.fn()}
      />
    </FluentProvider>
  );
}

/** Lets auth bootstrap finish and any search it starts be sent. */
async function settle() {
  await waitFor(() => expect(mockInitializeAuth).toHaveBeenCalled());
  await act(async () => {
    await new Promise(resolve => setTimeout(resolve, 50));
  });
}

describe('SemanticSearchControl - record type search does not support (#3635)', () => {
  beforeEach(() => {
    mockInitializeAuth.mockClear();
    mockAuthenticatedFetch.mockReset();
    mockAuthenticatedFetch.mockImplementation(async (url: string) => {
      if (!String(url).endsWith('/api/ai/search')) return { ok: false, status: 404, json: async () => ({}) };
      return {
        ok: true,
        status: 200,
        json: async () => ({ results: [], metadata: { searchDurationMs: 1, query: '', totalResults: 0 } }),
      };
    });
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  it.each(['sprk_budget', 'sprk_document', 'account', 'contact'])(
    'a %s form says search is not available and sends no search',
    async table => {
      renderControl(table);

      expect(await screen.findByText(NOT_AVAILABLE)).toBeInTheDocument();
      await settle();

      expect(sentBodies()).toEqual([]);
      expect(screen.queryByText(/permission/i)).not.toBeInTheDocument();
      expect(screen.queryByPlaceholderText('Search documents...')).not.toBeInTheDocument();
    }
  );

  it('a Budget form configured for all records searches all records', async () => {
    renderControl('sprk_budget', 'all');
    await settle();

    await waitFor(() => expect(sentBodies().length).toBeGreaterThan(0));
    expect(sentBodies()[0]).toMatchObject({ scope: 'all' });
    expect(sentBodies()[0].entityType).toBeUndefined();
    expect(screen.queryByText(NOT_AVAILABLE)).not.toBeInTheDocument();
  });

  it.each([
    ['sprk_matter', 'matter'],
    ['sprk_project', 'project'],
    ['sprk_invoice', 'invoice'],
    ['sprk_workassignment', 'sprk_workassignment'],
  ])('a %s form still searches within the record as entityType %s', async (table, entityType) => {
    renderControl(table);
    await settle();

    await waitFor(() => expect(sentBodies().length).toBeGreaterThan(0));
    expect(sentBodies()[0]).toMatchObject({ scope: 'entity', entityType, entityId: RECORD_ID });
    expect(screen.queryByText(NOT_AVAILABLE)).not.toBeInTheDocument();
  });
});
