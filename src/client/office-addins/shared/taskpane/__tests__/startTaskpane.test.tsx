/**
 * #3102: `startTaskpane` is the ONE boot sequence the Outlook and Word entries share. These tests pin the sequence and
 * the seams a host uses, against the real `HostAdapterFactory` and the real React root; only the auth service and API
 * client are doubled. (The Outlook entry's own behaviour — following the selected email — is
 * `outlook/taskpane/__tests__/index.itemChanged.test.tsx`.)
 *
 * Each test loads the module fresh: the adapter registry is module state.
 */
import type { IHostAdapter } from '../../adapters';
import type { StartTaskpaneOptions, TaskpaneMount } from '../startTaskpane';

// Names start with `mock`: jest lets a hoisted factory read them.
const mockCalls: string[] = [];
const mockAuth = { initialize: jest.fn() };
const mockApi = { configure: jest.fn() };
jest.mock('@shared/services', () => ({ authService: mockAuth, apiClient: mockApi }));

type Rtl = typeof import('@testing-library/react');
type Start = typeof import('../startTaskpane');

class FakeAdapter {
  static instances: FakeAdapter[] = [];
  constructor() {
    FakeAdapter.instances.push(this);
  }
  async initialize(): Promise<void> {
    mockCalls.push('adapter.initialize');
  }
}

/** Office reports `host` at ready time. */
function officeReportsHost(host: string) {
  (global.Office.onReady as unknown as jest.Mock).mockImplementation((cb?: (info: unknown) => void) => {
    mockCalls.push('onReady');
    cb?.({ host, platform: 'PC' });
    return Promise.resolve({ host, platform: 'PC' });
  });
}

/** Load the module and the same React Testing Library, so `act` sees one React. */
function load(): { start: Start; rtl: Rtl } {
  jest.resetModules();
  /* eslint-disable @typescript-eslint/no-var-requires -- a fresh registry per test: the adapter registry is module state */
  const rtl = require('@testing-library/react/pure') as Rtl;
  const start = require('../startTaskpane') as Start;
  /* eslint-enable @typescript-eslint/no-var-requires */
  return { start, rtl };
}

const baseOptions = (overrides: Partial<StartTaskpaneOptions> = {}): StartTaskpaneOptions => ({
  hostType: 'word',
  adapter: FakeAdapter as unknown as new () => IHostAdapter,
  officeHost: () => 'Word' as unknown as Office.HostType,
  renderApp: () => {
    mockCalls.push('renderApp');
    return <div data-testid="pane">pane</div>;
  },
  ...overrides,
});

describe('startTaskpane', () => {
  let consoleError: jest.SpyInstance;
  beforeEach(() => {
    mockCalls.length = 0;
    FakeAdapter.instances = [];
    document.body.innerHTML = '<div id="root"></div>';
    mockAuth.initialize.mockImplementation(async () => {
      mockCalls.push('auth.initialize');
    });
    mockApi.configure.mockImplementation(() => {
      mockCalls.push('api.configure');
    });
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    officeReportsHost('Word');
  });

  it('boots in order: Office ready, host hook, auth, API client, adapter, first render, after-mount', async () => {
    const { start, rtl } = load();
    const afterMount = jest.fn(() => void mockCalls.push('afterMount'));

    start.startTaskpane(
      baseOptions({
        afterOfficeReady: () => void mockCalls.push('afterOfficeReady'),
        afterMount,
      })
    );

    await rtl.waitFor(() => expect(afterMount).toHaveBeenCalled());
    expect(mockCalls).toEqual([
      'onReady',
      'afterOfficeReady',
      'auth.initialize',
      'api.configure',
      'adapter.initialize',
      'renderApp',
      'afterMount',
    ]);
    expect(await rtl.screen.findByTestId('pane')).toBeInTheDocument();
  });

  it('hands the host its mount: the injected version and build date (unknown outside a webpack build)', async () => {
    const { start, rtl } = load();
    let seen: { version: string; buildDate: string } | undefined;

    start.startTaskpane(
      baseOptions({
        renderApp: (_adapter, mount) => {
          seen = { version: mount.version, buildDate: mount.buildDate };
          return <div data-testid="pane" />;
        },
      })
    );

    await rtl.screen.findByTestId('pane');
    expect(seen).toEqual({ version: 'unknown', buildDate: 'unknown' });
  });

  it('a host that stubs auth (the browser test harness) skips the real auth initialization; the rest still runs', async () => {
    const { start, rtl } = load();

    start.startTaskpane(baseOptions({ stubAuth: () => true }));

    await rtl.screen.findByTestId('pane');
    expect(mockAuth.initialize).not.toHaveBeenCalled();
    expect(mockApi.configure).toHaveBeenCalledTimes(1);
  });

  it('a stubAuth that declines (returns false) leaves the real auth initialization in place', async () => {
    const { start, rtl } = load();

    start.startTaskpane(baseOptions({ stubAuth: () => false }));

    await rtl.screen.findByTestId('pane');
    expect(mockAuth.initialize).toHaveBeenCalledTimes(1);
  });

  it('hands the factory the host only when Office reports the expected one; otherwise it still detects and fails typed', async () => {
    officeReportsHost('Outlook'); // this pane expects Word
    const { start, rtl } = load();

    start.startTaskpane(baseOptions());

    // The jest Office mock has no `Office.context.host`, so detection throws INVALID_HOST, rendered into the pane.
    await rtl.waitFor(() => expect(document.getElementById('root')?.textContent).toContain('INVALID_HOST'));
    expect(document.getElementById('root')?.textContent).toContain('Host adapter creation');
    expect(rtl.screen.queryByTestId('pane')).not.toBeInTheDocument();
    expect(FakeAdapter.instances).toHaveLength(0);
  });

  it('a failing stage renders its own error with the stage name and never renders the app', async () => {
    mockAuth.initialize.mockRejectedValue(new Error('no network'));
    const { start, rtl } = load();
    const renderApp = jest.fn(() => <div data-testid="pane" />);

    start.startTaskpane(baseOptions({ renderApp }));

    await rtl.waitFor(() => expect(document.getElementById('root')?.textContent).toContain('no network'));
    expect(document.getElementById('root')?.textContent).toContain('Auth service initialization');
    expect(renderApp).not.toHaveBeenCalled();
    expect(mockApi.configure).not.toHaveBeenCalled();
    expect(consoleError).toHaveBeenCalledWith('[Spaarke] Initialization failed:', expect.any(Error));
  });

  it('office.js failed to load (no global Office): the Office.js error pane renders, the host is never read', async () => {
    const office = global.Office;
    // The entries read the host lazily; read eagerly, this would throw before startTaskpane ran and leave a blank pane.
    const officeHost = jest.fn(() => Office.HostType.Word);
    const { start, rtl } = load();
    const renderApp = jest.fn(() => <div data-testid="pane" />);
    delete (global as { Office?: unknown }).Office;
    try {
      start.startTaskpane(baseOptions({ officeHost, renderApp }));

      await rtl.waitFor(() =>
        expect(document.getElementById('root')?.textContent).toContain('Office.js initialization')
      );
      expect(officeHost).not.toHaveBeenCalled();
      expect(renderApp).not.toHaveBeenCalled();
      expect(mockAuth.initialize).not.toHaveBeenCalled();
    } finally {
      global.Office = office;
    }
  });

  it('createAdapter() makes a NEW adapter the same way the first was made; render() replaces the pane', async () => {
    const { start, rtl } = load();
    let mounted: TaskpaneMount | undefined;

    start.startTaskpane(baseOptions({ afterMount: m => void (mounted = m) }));
    await rtl.waitFor(() => expect(mounted).toBeDefined());
    expect(FakeAdapter.instances).toHaveLength(1);

    const next = await mounted!.createAdapter();
    expect(next).toBe(FakeAdapter.instances[1]);
    expect(FakeAdapter.instances).toHaveLength(2);

    await rtl.act(async () => {
      mounted!.render(<div data-testid="second">second</div>);
    });
    expect(await rtl.screen.findByTestId('second')).toBeInTheDocument();
    expect(rtl.screen.queryByTestId('pane')).not.toBeInTheDocument();
  });
});
