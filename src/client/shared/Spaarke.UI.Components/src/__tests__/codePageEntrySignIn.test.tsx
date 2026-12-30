/**
 * Start-up of the two code pages with a step between sign-in and mounting (#4113): the tenant id must be in place before
 * the App mounts, because its click handlers read it synchronously, and the App must still open when the user continues without
 * signing in. Runs the real `main.tsx` files; the App and `@spaarke/auth` are doubles.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor } from '@testing-library/react';

jest.setTimeout(60_000); // the first import of a page's entry file is slow
// DocumentUploadWizard is built with the automatic JSX runtime; this suite compiles JSX to `React.createElement`.
(globalThis as { React?: unknown }).React = React;

const mockOrder: string[] = [];
const mockApp = (): React.ReactElement => {
  React.useState(() => mockOrder.push('app'));
  return <span>the app</span>;
};
const mockConfig = { bffBaseUrl: 'https://bff.test', bffOAuthScope: 'scope', msalClientId: 'client', tenantId: '' };
const mockProvider = {
  getAccessToken: jest.fn(),
  getTenantId: jest.fn(async () => 'tenant-from-token'),
  holdAutomaticPopups: () => () => undefined,
  popupInProgress: () => null,
  stopWaitingForPopup: () => undefined,
};
let mockReady = false;
const mockInitAuth = jest.fn();
jest.mock(
  '@spaarke/auth',
  () => ({
    resolveRuntimeConfig: async () => ({ ...mockConfig }),
    initAuth: (c: unknown) => mockInitAuth(c),
    ensureAuthFromRuntimeConfig: jest.fn(),
    authenticatedFetch: jest.fn(),
    getAuthProvider: () => {
      if (!mockReady) throw new Error('not initialised');
      return mockProvider;
    },
  }),
  { virtual: true }
);

const mockSetRuntimeConfig = jest.fn();
const mockTrackEvent = jest.fn();
const LW = '../../../../../solutions/LegalWorkspace/src';
const DU = '../../../../../solutions/DocumentUploadWizard/src';
jest.mock('../../../../../solutions/LegalWorkspace/src/App', () => ({ App: mockApp }));
jest.mock('../../../../../solutions/LegalWorkspace/src/config/runtimeConfig', () => ({
  setRuntimeConfig: (c: { tenantId: string }) => {
    mockOrder.push(`tenant:${c.tenantId}`);
    mockSetRuntimeConfig(c);
  },
}));
jest.mock('../../../../../solutions/LegalWorkspace/src/config/publicConfig', () => ({
  fetchPublicConfig: async () => undefined,
}));
jest.mock('../../../../../solutions/LegalWorkspace/src/services/authInit', () => ({
  ensureAuthInitialized: () => mockInitAuth({}),
}));
jest.mock('../../../../../solutions/LegalWorkspace/src/services/telemetry', () => ({
  initTelemetry: async () => undefined,
  trackEvent: (...a: unknown[]) => mockTrackEvent(...a),
  trackMetric: jest.fn(),
}));
jest.mock('../../../../../solutions/DocumentUploadWizard/src/App', () => ({ App: mockApp }));
jest.mock('../../../../../solutions/DocumentUploadWizard/src/launchParams', () => ({
  resolveUploadLaunchParams: () => ({}),
}));

const globals = window as unknown as { __SPAARKE_TENANT_ID__?: string };

/** Runs the page's entry file once more; React and Fluent stay the shared copies the tests use. */
async function start(entry: string): Promise<void> {
  document.body.innerHTML = '<div id="root"></div>';
  await act(async () => {
    jest.isolateModules(() => {
      jest.doMock('react', () => React);
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      require(entry);
    });
  });
}

beforeEach(() => {
  mockOrder.length = 0;
  mockReady = false;
  jest.clearAllMocks();
  delete globals.__SPAARKE_TENANT_ID__;
  mockInitAuth.mockImplementation(async () => void (mockReady = true));
  mockProvider.getAccessToken.mockResolvedValue('tok');
  (['info', 'warn', 'error'] as const).forEach(m => jest.spyOn(console, m).mockImplementation(() => undefined));
});
afterEach(() => jest.restoreAllMocks());

it('LegalWorkspace: the tenant from the sign-in is stored before the App mounts', async () => {
  await start(`${LW}/main`);
  await waitFor(() => expect(screen.getByText('the app')).toBeTruthy());
  expect(mockOrder.slice(0, 3)).toEqual(['tenant:', 'tenant:tenant-from-token', 'app']);
  expect(mockTrackEvent).toHaveBeenCalledWith(
    'TenantIdResolution',
    expect.objectContaining({ source: 'msal-fallback', bootstrapPhase: 'eager-auth' })
  );
});

it('LegalWorkspace: when auth cannot start, "Continue" opens the App and reports the failure', async () => {
  mockInitAuth.mockImplementation(() => Promise.reject(new Error('no auth')));
  await start(`${LW}/main`);
  const go = await screen.findByRole('button', { name: 'Continue without signing in' });
  expect(mockOrder).not.toContain('app');
  await act(async () => void fireEvent.click(go));
  expect(screen.getByText('the app')).toBeTruthy();
  expect(mockTrackEvent).toHaveBeenCalledWith(
    'TenantIdResolution',
    expect.objectContaining({ source: 'auth-init-failed', msalAvailable: 'false' })
  );
});

it('DocumentUploadWizard: signs in with the resolved config and sets the tenant global before the App mounts', async () => {
  mockProvider.getTenantId.mockImplementation(async () => {
    expect(mockOrder).not.toContain('app');
    return 'tenant-from-token';
  });
  await start(`${DU}/main`);
  await waitFor(() => expect(screen.getByText('the app')).toBeTruthy());
  expect(globals.__SPAARKE_TENANT_ID__).toBe('tenant-from-token');
  expect(mockInitAuth.mock.calls[0][0]).toEqual({
    clientId: 'client',
    bffApiScope: 'scope',
    bffBaseUrl: 'https://bff.test',
    tenantId: '',
  });
});
