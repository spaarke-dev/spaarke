/**
 * The Console's real bootstrap order: `main.tsx` itself runs here, with the real `App`, auth probe, sign-in prompt and
 * notifications bootstrap (#3891, #4627).
 *
 * Under test: what the user sees while auth initialisation is slow or fails, and that the notifications client ends up
 * connected. The auth library is a fake with its timing: the provider appears some time after initialisation starts
 * (tenant discovery), and initialisation ends with the first silent sign-in. As in the real shell, whose session provider
 * calls `useAuth()`, the stubbed shell throws when it renders without an auth provider.
 *
 * `main.tsx` uses `import.meta.env`, which Jest's CommonJS transform cannot compile, so the file is read, that one
 * expression is replaced by an empty object, and the result is run.
 */
import * as fs from "fs";
import * as path from "path";
import * as React from "react";
import * as ts from "typescript";
import { act, screen } from "@testing-library/react";

type Provider = Record<
  "getAccessToken" | "signInInteractive" | "holdAutomaticPopups" | "popupInProgress" | "getTenantId",
  jest.Mock
>;
const mockAuth: { provider: Provider | null; initialise: () => Promise<void> } = {
  provider: null,
  initialise: () => Promise.resolve(),
};
const mockNotifications = { handlers: [] as string[], start: jest.fn(), state: "idle" };

const mockGetAuthProvider = (): Provider => {
  if (!mockAuth.provider) throw Object.assign(new Error("Auth not initialized."), { name: "AuthError" });
  return mockAuth.provider;
};

// Each test loads the page's own modules afresh (they keep state for one page load). React and Fluent stay loaded:
// Testing Library must share their React, and reloading them for every test is slow.
jest.mock("react", () => ((globalThis as any).__react ??= jest.requireActual("react")));
jest.mock("react-dom", () => ((globalThis as any).__reactDom ??= jest.requireActual("react-dom")));
jest.mock("@fluentui/react-components", () =>
  ((globalThis as any).__fluent ??= jest.requireActual("@fluentui/react-components"))
);
jest.mock("@fluentui/react-icons", () =>
  ((globalThis as any).__fluentIcons ??= jest.requireActual("@fluentui/react-icons"))
);
/** The page's React root, kept so that a test can take the page down again. */
jest.mock("react-dom/client", () => {
  const kept = ((globalThis as any).__reactDomClient ??= jest.requireActual("react-dom/client"));
  return {
    ...kept,
    createRoot: (el: HTMLElement) => ((globalThis as any).__pageRoot = kept.createRoot(el)),
  };
});

jest.mock("@spaarke/auth", () => ({
  resolveRuntimeConfig: async () => ({ bffBaseUrl: "https://bff.test", tenantId: "t", msalClientId: "c" }),
  getAuthProvider: () => mockGetAuthProvider(),
  buildBffApiUrl: (base: string, p: string) => base + p,
}));
jest.mock("../services/authInit", () => ({
  ensureAuthInitialized: () => mockAuth.initialise(),
  authenticatedFetch: jest.fn(),
}));
jest.mock("../config/runtimeConfig", () => ({
  getBffBaseUrl: () => "https://bff.test",
  setRuntimeConfig: jest.fn(),
}));
jest.mock("../config/publicConfig", () => ({ fetchPublicConfig: async () => undefined }));
jest.mock("@spaarke/notifications", () => ({
  NotificationsClient: class {
    registerHandler(kind: string): () => void {
      mockNotifications.handlers.push(kind);
      return () => undefined;
    }
    start(): Promise<void> {
      return mockNotifications.start();
    }
  },
}));
jest.mock("@spaarke/communication-components", () => ({ setCommunicationArrivalsSubscribe: jest.fn() }));
jest.mock("@spaarke/ai-widgets", () => ({ startOntologyAdminGate: jest.fn() }));
jest.mock("@spaarke/compose-components", () => ({}));
jest.mock(
  "legal-workspace",
  () => ({
    LegalWorkspaceApp: () => null,
    createLegalWorkspaceSectionRegistry: () => ({}),
    setLegalWorkspaceRuntimeConfig: jest.fn(),
  }),
  { virtual: true }
);
jest.mock("@spaarke/ui-components", () => {
  const React = jest.requireActual<typeof import("react")>("react");
  class AppErrorBoundary extends React.Component<{ children: React.ReactNode }, { failed: boolean }> {
    state = { failed: false };
    static getDerivedStateFromError() {
      return { failed: true };
    }
    render() {
      return this.state.failed ? <div data-testid="crashed" /> : this.props.children;
    }
  }
  return {
    AppErrorBoundary,
    AppInsightsService: { initialize: jest.fn() },
    setDefaultWorkspaceRenderer: jest.fn(),
    cleanGuid: (v?: string) => v ?? "",
    getXrm: () => undefined,
    getCurrentUserId: () => "",
    useTheme: () => ({ theme: {} }),
    scaleTheme: (t: unknown) => t,
    useUiScale: () => ({ uiScale: 1 }),
    ThemeToggle: () => null,
    resumeThemeDialogRecord: jest.fn(),
  };
});
jest.mock("../components/workspace/registerComposeWidget", () => ({ registerComposeWidget: jest.fn() }));
jest.mock("../ensureNavigatorPane", () => ({ ensureNavigatorPane: jest.fn() }));
jest.mock("../utils/reloadPage", () => ({ reloadPage: jest.fn() }));
jest.mock("../components/shell/ThreePaneShell", () => ({
  ThreePaneShell: (props: { isAuthenticated?: boolean }) => {
    mockGetAuthProvider(); // what AiSessionProvider's useAuth() does
    return <div data-testid="shell" data-authenticated={String(!!props.isAuthenticated)} />;
  },
}));

/** Run `main.tsx` from the top. */
function runMain(): void {
  const source = fs
    .readFileSync(path.join(__dirname, "../main.tsx"), "utf8")
    .replace(/import\.meta\.env/g, "({} as Record<string, string | undefined>)");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: {
      module: ts.ModuleKind.CommonJS,
      target: ts.ScriptTarget.ES2020,
      jsx: ts.JsxEmit.ReactJSX,
      esModuleInterop: true,
    },
  });
  const load = (id: string): unknown => require(id.startsWith("./") ? `.${id}` : id);
  new Function("require", "exports", outputText)(load, {});
}

const wait = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms));
/** Time passes in short steps: React applies updates when an `act` ends, so one long `act` would hold them all back. */
async function pass(ms: number): Promise<void> {
  for (let left = ms; left > 0; left -= 100) {
    // eslint-disable-next-line no-await-in-loop
    await act(async () => jest.advanceTimersByTimeAsync(Math.min(left, 100)));
  }
}

/**
 * A provider whose silent sign-ins answer in order: `[how long, token]`, the last one repeating. As in the library,
 * calls made while one is running share it, and a token is kept.
 */
function providerWith(...answers: [ms: number, token: string][]): Provider {
  let running: Promise<string> | null = null;
  let cached = "";
  return {
    getAccessToken: jest.fn(() => {
      if (cached) return Promise.resolve(cached);
      running ??= (async () => {
        const [ms, token] = answers.length > 1 ? answers.shift()! : answers[0];
        await wait(ms);
        running = null;
        return (cached = token);
      })();
      return running;
    }),
    signInInteractive: jest.fn(),
    holdAutomaticPopups: jest.fn(() => () => undefined),
    popupInProgress: jest.fn(() => null),
    getTenantId: jest.fn(),
  };
}

/**
 * A provider in a browser that allows pop-ups for the site: a silent sign-in fails after `silentMs`, then a sign-in window
 * opens by itself unless a hold forbids it (the library's `holdAutomaticPopups` rule). `answer` is what the user does in
 * the open window: a token, or "" for closing it.
 */
function providerWithWindows(silentMs: number) {
  const windows = { opened: 0, answer: (_token: string): void => undefined };
  const holds = { all: 0, repeats: 0 };
  let running: Promise<string> | null = null;
  let cached = "";
  const provider: Provider = {
    ...providerWith([0, ""]),
    getAccessToken: jest.fn(() => {
      if (cached) return Promise.resolve(cached);
      running ??= (async () => {
        await wait(silentMs);
        if (holds.all === 0 && (holds.repeats === 0 || windows.opened === 0)) {
          windows.opened++;
          cached = await new Promise<string>(resolve => (windows.answer = resolve));
        }
        running = null;
        return cached;
      })();
      return running;
    }),
    signInInteractive: jest.fn(async () => {
      cached = "tok-click";
      return { ok: true };
    }),
    holdAutomaticPopups: jest.fn((options?: { allowFirst?: boolean }) => {
      const kind = options?.allowFirst ? "repeats" : "all";
      holds[kind]++;
      return () => void holds[kind]--;
    }),
  };
  return { provider, windows };
}

/** Initialisation as `@spaarke/auth` does it: discover the tenant, create the provider, sign in silently once. */
function initialisesAfter(discoveryMs: number, provider: Provider): () => Promise<void> {
  let started: Promise<void> | null = null;
  return () =>
    (started ??= (async () => {
      await wait(discoveryMs);
      mockAuth.provider = provider;
      await provider.getAccessToken();
    })());
}

jest.setTimeout(60_000); // the first test loads Fluent

describe("Console bootstrap (main.tsx)", () => {
  const shell = () => screen.queryByTestId("shell");
  const signIn = () => screen.queryByRole("button", { name: "Sign in" });
  const loading = () => screen.queryByText("Initializing AI Chat...");
  const crashed = () => screen.queryByTestId("crashed");

  beforeEach(() => {
    jest.useFakeTimers();
    jest.resetModules(); // the notifications client and its state live for one page load
    if (typeof globalThis.ResizeObserver === "undefined") {
      (globalThis as { ResizeObserver?: unknown }).ResizeObserver = class {
        observe(): void {}
        unobserve(): void {}
        disconnect(): void {}
      };
    }
    document.body.innerHTML = '<div id="root"></div>';
    mockAuth.provider = null;
    mockNotifications.handlers = [];
    mockNotifications.state = "idle";
    // The real client: negotiate needs a token, and a failed start is not repeated.
    mockNotifications.start.mockReset().mockImplementation(async () => {
      mockNotifications.state = "connecting";
      const token = await mockGetAuthProvider().getAccessToken();
      mockNotifications.state = token ? "connected" : "polling";
      if (!token) throw Object.assign(new Error("No access token could be acquired"), { name: "AuthError" });
    });
    (["info", "warn", "error"] as const).forEach(m => jest.spyOn(console, m).mockImplementation(() => undefined));
  });

  afterEach(() => {
    act(() => (globalThis as any).__pageRoot.unmount());
    jest.clearAllTimers();
    jest.useRealTimers();
    jest.restoreAllMocks();
  });

  it("a fast sign-in: the shell renders signed in and notifications connect once", async () => {
    mockAuth.initialise = initialisesAfter(200, providerWith([300, "tok"]));
    runMain();

    await pass(1000);

    expect(shell()?.dataset.authenticated).toBe("true");
    expect(mockNotifications.state).toBe("connected");
    await pass(30_000);
    expect(mockNotifications.start).toHaveBeenCalledTimes(1);
  });

  it("tenant discovery outlasts the render limit: loading state, no crash, and the shell follows by itself", async () => {
    mockAuth.initialise = initialisesAfter(7000, providerWith([500, "tok"]));
    runMain();

    await pass(6000);
    expect(loading()).toBeTruthy();
    expect(shell()).toBeNull();
    expect(crashed()).toBeNull();

    await pass(2000);
    expect(shell()?.dataset.authenticated).toBe("true");
    expect(loading()).toBeNull();
    expect(mockNotifications.state).toBe("connected");
  });

  it("the first sign-in attempt fails after the render limit, the second succeeds: notifications end up connected", async () => {
    // Attempt 1 is initialisation's own; attempt 2 is the notifications client's, shared with the probe.
    mockAuth.initialise = initialisesAfter(5000, providerWith([5000, ""], [1000, "tok"]));
    runMain();

    await pass(9900);
    expect(mockNotifications.handlers).toContain("communication-arrived"); // registered without waiting for sign-in
    expect(mockNotifications.start).not.toHaveBeenCalled(); // the render limit is long past, the attempt is not over

    await pass(3000);
    expect(crashed()).toBeNull();
    expect(shell()?.dataset.authenticated).toBe("true");
    expect(mockNotifications.state).toBe("connected");
  });

  it("the notifications client itself gets no token, a later attempt does: it is connected then", async () => {
    mockAuth.initialise = initialisesAfter(0, providerWith([2000, ""], [100, ""], [100, "tok"]));
    runMain();

    await pass(2300);
    expect(mockNotifications.state).toBe("polling"); // attempt 2: no token either

    await pass(5000);
    expect(shell()?.dataset.authenticated).toBe("true");
    expect(mockNotifications.state).toBe("connected");
    expect(mockNotifications.start).toHaveBeenCalledTimes(2);
  });

  it("notifications that fail for another reason are not tried again on sign-in", async () => {
    mockNotifications.start.mockImplementation(async () => {
      throw new Error("SignalR is disabled");
    });
    mockAuth.initialise = initialisesAfter(0, providerWith([100, "tok"]));
    runMain();

    await pass(30_000);

    expect(shell()?.dataset.authenticated).toBe("true");
    expect(mockNotifications.start).toHaveBeenCalledTimes(1);
  });

  it.each([
    ["at once", 0],
    ["only after 8 s of tenant discovery", 8000],
  ])(
    "silent sign-in never answers and the provider exists %s: the Sign in button shows within 15 s",
    async (_when, discoveryMs) => {
      mockAuth.initialise = initialisesAfter(discoveryMs, providerWith([10_000, ""]));
      runMain();

      await pass(15_000);

      expect(signIn()).toBeTruthy();
      expect(crashed()).toBeNull();
    }
  );

  describe("the browser allows pop-ups, and silent sign-in fails while the Sign in prompt shows", () => {
    const reloads = () => (jest.requireMock("../utils/reloadPage") as { reloadPage: jest.Mock }).reloadPage;
    let page: ReturnType<typeof providerWithWindows>;

    beforeEach(async () => {
      page = providerWithWindows(10_000);
      mockAuth.initialise = initialisesAfter(5000, page.provider);
      runMain();
      await pass(14_000);
      expect(signIn()).toBeTruthy();
      expect(page.windows.opened).toBe(0);
      await pass(2000);
      expect(page.windows.opened).toBe(1); // by itself, behind the prompt
    });

    it("the user signs in in that window: the shell replaces the prompt, with no click and no reload", async () => {
      expect(signIn()).toBeTruthy();
      await act(async () => page.windows.answer("tok"));
      await pass(1000);

      expect(shell()?.dataset.authenticated).toBe("true");
      expect(signIn()).toBeNull();
      expect(mockNotifications.state).toBe("connected");
      await pass(60_000);
      expect(page.provider.signInInteractive).not.toHaveBeenCalled();
      expect(reloads()).not.toHaveBeenCalled();
      expect(page.windows.opened).toBe(1);
    });

    it("the user closes that window: no error, no other window, and the Sign in button works", async () => {
      await act(async () => page.windows.answer(""));
      await pass(90_000); // every remaining attempt of the probe

      expect(page.windows.opened).toBe(1);
      expect(screen.queryByRole("alert")).toBeNull();
      expect(screen.getByTestId("sign-in-status").textContent).toBe("");
      expect(signIn()?.getAttribute("aria-disabled")).not.toBe("true");

      await act(async () => signIn()!.click());
      expect(page.provider.signInInteractive).toHaveBeenCalledTimes(1);
      expect(reloads()).toHaveBeenCalledTimes(1);
    });
  });

  it("initialisation fails: the page says so and offers Reload, not a Sign in button that cannot work", async () => {
    mockAuth.initialise = () => Promise.reject(new Error("tenant_unresolved"));
    runMain();

    await pass(15_000);
    expect(crashed()).toBeNull();
    expect(shell()).toBeNull();
    expect(loading()).toBeNull();
    expect(screen.getByRole("button", { name: "Reload" })).toBeTruthy();
    expect(screen.getByTestId("sign-in-prompt").textContent).toContain("could not reach the sign-in service");
    expect(signIn()).toBeNull();
  });

  it("initialisation fails once, then works: the shell renders signed in, with notifications", async () => {
    const works = initialisesAfter(100, providerWith([100, "tok"]));
    mockAuth.initialise = jest.fn(works).mockRejectedValueOnce(new Error("network"));
    runMain();

    await pass(3000);

    expect(shell()?.dataset.authenticated).toBe("true");
    expect(mockNotifications.state).toBe("connected");
  });

  it("initialisation never ends: a usable screen within 15 s, not an endless spinner", async () => {
    mockAuth.initialise = () => new Promise<void>(() => undefined);
    runMain();

    await pass(15_000);

    expect(loading()).toBeNull();
    expect(screen.getByRole("button", { name: "Reload" })).toBeTruthy();
  });
});
