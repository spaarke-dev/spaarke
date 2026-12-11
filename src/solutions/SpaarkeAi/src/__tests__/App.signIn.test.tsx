/**
 * App sign-in gate (#4110). When silent sign-in fails for good (incognito, third-party cookies
 * blocked, no cached MSAL account) the mount-time probe runs out of retries. Before the fix the
 * shell then sat on "Initializing…" forever, with no action a browser would let open the
 * sign-in popup. Now the Console shows the Sign in prompt in place of the shell.
 *
 * ThreePaneShell is stubbed (its own tests cover it); what matters here is which of the shell
 * and the prompt the app shows, and what the click does.
 */
import * as React from "react";
import { render, screen, fireEvent, act, waitFor } from "@testing-library/react";

jest.mock("@spaarke/auth", () => ({
  getAuthProvider: jest.fn(),
}));
jest.mock("../components/shell/ThreePaneShell", () => ({
  ThreePaneShell: (props: { isAuthenticated?: boolean }) => (
    <div data-testid="shell" data-authenticated={String(!!props.isAuthenticated)} />
  ),
}));
jest.mock("../ensureNavigatorPane", () => ({ ensureNavigatorPane: jest.fn() }));
jest.mock("../config/runtimeConfig", () => ({ getBffBaseUrl: () => "https://bff.test" }));
jest.mock("../utils/reloadPage", () => ({ reloadPage: jest.fn() }));

import { getAuthProvider } from "@spaarke/auth";
import { App } from "../App";
import { AUTH_PROBE_RETRY_DELAYS_MS } from "../hooks/useAuthProbe";
import { reloadPage } from "../utils/reloadPage";
import { SIGN_IN_FAILED_MESSAGE, SIGN_IN_MISMATCH_MESSAGE } from "../components/auth/SignInPrompt";

const mockedGetAuthProvider = getAuthProvider as jest.Mock;
const mockedReload = reloadPage as jest.Mock;

/** Run the probe to exhaustion: every attempt returns no token. */
async function exhaustProbe(): Promise<void> {
  for (const delay of AUTH_PROBE_RETRY_DELAYS_MS) {
    // eslint-disable-next-line no-await-in-loop
    await act(async () => {
      await jest.advanceTimersByTimeAsync(delay);
    });
  }
}

describe("App — Sign in gate when silent sign-in fails (#4110)", () => {
  let warnSpy: jest.SpyInstance;
  let token: string;
  let signInInteractive: jest.Mock;
  let lastFailure: string | null;

  beforeEach(() => {
    // Fluent v9 MessageBar (useMessageBarReflow) needs ResizeObserver, which jsdom lacks.
    if (typeof globalThis.ResizeObserver === "undefined") {
      class ResizeObserverStub {
        observe(): void {}
        unobserve(): void {}
        disconnect(): void {}
      }
      (globalThis as { ResizeObserver?: unknown }).ResizeObserver = ResizeObserverStub;
    }
    jest.useFakeTimers();
    mockedReload.mockReset();
    token = "";
    lastFailure = null;
    signInInteractive = jest.fn(async () => false);
    mockedGetAuthProvider.mockReturnValue({
      getAccessToken: jest.fn(async () => token),
      signInInteractive,
      getLastSignInFailure: jest.fn(() => lastFailure),
    });
    warnSpy = jest.spyOn(console, "warn").mockImplementation(() => undefined);
  });

  afterEach(() => {
    warnSpy.mockRestore();
    jest.useRealTimers();
  });

  it("renders the shell, not the prompt, while the probe is still retrying", async () => {
    render(<App />);
    await act(async () => {
      await jest.advanceTimersByTimeAsync(AUTH_PROBE_RETRY_DELAYS_MS[0]);
    });

    expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("false");
    expect(screen.queryByTestId("sign-in-prompt")).toBeNull();
  });

  it("renders the shell with no prompt when a token is acquired", async () => {
    token = "tok";
    render(<App />);

    await waitFor(() => expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true"));
    expect(screen.queryByTestId("sign-in-prompt")).toBeNull();
  });

  it("once the probe is exhausted, shows the Sign in prompt in place of the shell", async () => {
    render(<App />);
    await exhaustProbe();

    expect(screen.getByTestId("sign-in-prompt")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Sign in" })).toBeTruthy();
    expect(screen.queryByTestId("shell")).toBeNull();
  });

  it("clicking Sign in calls signInInteractive; on success the page reloads and the Console then loads signed in", async () => {
    signInInteractive.mockImplementation(async () => {
      token = "tok-from-popup"; // the popup cached a token: the next page load acquires it silently
      return true;
    });
    const first = render(<App />);
    await exhaustProbe();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(mockedReload).toHaveBeenCalledTimes(1));
    expect(signInInteractive).toHaveBeenCalledTimes(1);

    // The reload: a fresh mount whose probe now finds the cached token.
    first.unmount();
    render(<App />);
    await waitFor(() => expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true"));
    expect(screen.queryByTestId("sign-in-prompt")).toBeNull();
  });

  it("on failure keeps the prompt, shows the message, and does not reload", async () => {
    render(<App />);
    await exhaustProbe();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_FAILED_MESSAGE);
    expect(screen.getByTestId("sign-in-prompt")).toBeTruthy();
    expect(screen.queryByTestId("shell")).toBeNull();
    expect(mockedReload).not.toHaveBeenCalled();
  });

  it("on an account mismatch says to sign in with the same account as Dynamics", async () => {
    lastFailure = "account_mismatch";
    render(<App />);
    await exhaustProbe();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_MISMATCH_MESSAGE);
    expect(mockedReload).not.toHaveBeenCalled();
  });
});
