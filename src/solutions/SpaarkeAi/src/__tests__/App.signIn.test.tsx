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
jest.mock("../services/authInit", () => ({ ensureAuthInitialized: jest.fn(async () => undefined) }));
jest.mock("../services/notificationsBootstrap", () => ({ connectNotifications: jest.fn() }));

import { getAuthProvider } from "@spaarke/auth";
import { App } from "../App";
import { AUTH_PROBE_RETRY_DELAYS_MS, SIGN_IN_PROMPT_AFTER_MS } from "../hooks/useAuthProbe";
import { reloadPage } from "../utils/reloadPage";
import { connectNotifications } from "../services/notificationsBootstrap";
import { SIGN_IN_FAILED_MESSAGE, SIGN_IN_MISMATCH_MESSAGE } from "../components/auth/SignInPrompt";
import { hasReloadedForSignIn } from "../utils/signInReloadGuard";

const mockedGetAuthProvider = getAuthProvider as jest.Mock;
const mockedReload = reloadPage as jest.Mock;

const popupState = { holdAutomaticPopups: () => () => undefined, popupInProgress: () => null };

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
  let failure: string;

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
    (connectNotifications as jest.Mock).mockClear();
    token = "";
    failure = "failed";
    sessionStorage.clear();
    signInInteractive = jest.fn(async () => ({ ok: false, failure }));
    mockedGetAuthProvider.mockReturnValue({
      getAccessToken: jest.fn(async () => token),
      signInInteractive,
      ...popupState,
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
      return { ok: true };
    });
    const first = render(<App />);
    await exhaustProbe();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(mockedReload).toHaveBeenCalledTimes(1));
    expect(signInInteractive).toHaveBeenCalledTimes(1);
    expect(hasReloadedForSignIn()).toBe(true); // recorded BEFORE the reload, so the next load can tell

    // The reload: a fresh mount whose probe now finds the cached token.
    first.unmount();
    render(<App />);
    await waitFor(() => expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true"));
    expect(screen.queryByTestId("sign-in-prompt")).toBeNull();
    expect(hasReloadedForSignIn()).toBe(false); // a load that authenticates clears the guard
  });

  it("a load that came from the sign-in reload and still needs sign-in does NOT reload again: it re-probes in place and the shell renders", async () => {
    sessionStorage.setItem("spaarke.console.signInReload", String(Date.now())); // this load is the post-sign-in reload
    signInInteractive.mockImplementation(async () => {
      token = "tok-from-popup"; // cached by the provider; the page could not find it silently on its own
      return { ok: true };
    });
    render(<App />);
    await exhaustProbe();
    expect(screen.getByTestId("sign-in-prompt")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true"));
    expect(mockedReload).not.toHaveBeenCalled();
    expect(screen.queryByTestId("sign-in-prompt")).toBeNull();
    expect(hasReloadedForSignIn()).toBe(false);
    expect(connectNotifications).toHaveBeenCalledTimes(1); // no reload to do it
  });

  it("a flag left over from an abandoned attempt long ago does not stop a new sign-in from reloading", async () => {
    sessionStorage.setItem("spaarke.console.signInReload", String(Date.now() - 60 * 60 * 1000)); // an hour old
    signInInteractive.mockResolvedValue({ ok: true });
    render(<App />);
    await exhaustProbe();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(mockedReload).toHaveBeenCalledTimes(1));
    expect(hasReloadedForSignIn()).toBe(true); // refreshed for this attempt
  });

  it("when sessionStorage is unusable the reload cannot be guarded, so it re-probes in place instead of reloading", async () => {
    const setItem = jest.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("blocked");
    });
    try {
      signInInteractive.mockImplementation(async () => {
        token = "tok-from-popup";
        return { ok: true };
      });
      render(<App />);
      await exhaustProbe();

      fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

      await waitFor(() => expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true"));
      expect(mockedReload).not.toHaveBeenCalled();
    } finally {
      setItem.mockRestore();
    }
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
    failure = "account_mismatch";
    render(<App />);
    await exhaustProbe();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_MISMATCH_MESSAGE);
    expect(mockedReload).not.toHaveBeenCalled();
  });

  describe("while silent attempts are still running behind the prompt (#4627)", () => {
    /** Every silent attempt waits here until released, like an ssoSilent that gets no answer. */
    let release: (t: string) => void;
    const pass = (ms: number) => act(async () => jest.advanceTimersByTimeAsync(ms));

    beforeEach(() => {
      const attempt = new Promise<string>(resolve => (release = resolve));
      mockedGetAuthProvider.mockReturnValue({ getAccessToken: jest.fn(() => attempt), signInInteractive, ...popupState });
    });

    it("the prompt replaces the shell before the first attempt has even ended; a late silent success brings the shell back", async () => {
      render(<App />);
      await pass(SIGN_IN_PROMPT_AFTER_MS);
      expect(screen.getByRole("button", { name: "Sign in" })).toBeTruthy();
      expect(screen.queryByTestId("shell")).toBeNull();

      await act(async () => release("tok-silent"));

      expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true");
      expect(screen.queryByTestId("sign-in-prompt")).toBeNull();
      expect(mockedReload).not.toHaveBeenCalled();
    });

    it("a click whose token also ends the running attempt reloads once, and keeps the guard for the reloaded page", async () => {
      signInInteractive.mockImplementation(async () => {
        release("tok-from-popup"); // @spaarke/auth hands the click's result to everyone waiting
        return { ok: true };
      });
      render(<App />);
      await pass(SIGN_IN_PROMPT_AFTER_MS);

      fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
      await pass(0);

      expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true");
      expect(mockedReload).toHaveBeenCalledTimes(1);
      expect(hasReloadedForSignIn()).toBe(true);
    });

    it("...and on a load that already came from that reload it stays in place instead of reloading again", async () => {
      sessionStorage.setItem("spaarke.console.signInReload", String(Date.now()));
      signInInteractive.mockImplementation(async () => {
        release("tok-from-popup");
        return { ok: true };
      });
      render(<App />);
      await pass(SIGN_IN_PROMPT_AFTER_MS);

      fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
      await pass(0);

      expect(mockedReload).not.toHaveBeenCalled();
      expect(screen.getByTestId("shell").getAttribute("data-authenticated")).toBe("true");
      expect(hasReloadedForSignIn()).toBe(false);
    });
  });
});
