/**
 * SignInPrompt (#4110) — the click that lets the browser open the sign-in popup when silent
 * sign-in has failed for good.
 *
 * Behaviour under test: the click handler calls `signInInteractive()` synchronously (so the
 * click's user activation is still valid), the button is disabled while signing in and after a
 * success, success hands off to `onSignedIn`, and every failure keeps the prompt with a message
 * that says why. The prompt is announced and takes keyboard focus when it appears.
 */
import * as React from "react";
import { render, screen, fireEvent, waitFor, act } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";

jest.mock("@spaarke/auth", () => ({
  getAuthProvider: jest.fn(),
}));
jest.mock("../../../utils/reloadPage", () => ({ reloadPage: jest.fn() }));

import { getAuthProvider } from "@spaarke/auth";
import { reloadPage } from "../../../utils/reloadPage";
import {
  SignInPrompt,
  SIGNING_IN_STATUS,
  SIGN_IN_AGAIN_AFTER_MS,
  SIGN_IN_BUSY_MESSAGE,
  SIGN_IN_FAILED_MESSAGE,
  SIGN_IN_MISMATCH_MESSAGE,
  SIGN_IN_NOT_READY_MESSAGE,
  SIGN_IN_UNVERIFIED_MESSAGE,
  SIGN_IN_WAITING_STATUS,
  SIGN_IN_WINDOW_OPEN_STATUS,
} from "../SignInPrompt";

const mockedGetAuthProvider = getAuthProvider as jest.Mock;
const mockedReload = reloadPage as jest.Mock;
/** The rest of the provider: `releaseHold` ends the hold on automatic popups. */
const releaseHold = jest.fn();
const provider = { holdAutomaticPopups: jest.fn(() => releaseHold), popupInProgress: jest.fn() };

const prompt = (onSignedIn: () => void, ready: boolean) => (
  <FluentProvider theme={webLightTheme}>
    <SignInPrompt ready={ready} onSignedIn={onSignedIn} />
  </FluentProvider>
);

function renderPrompt(onSignedIn: () => void = jest.fn()) {
  render(prompt(onSignedIn, true));
  return onSignedIn;
}

const isDisabled = (el: HTMLElement): boolean =>
  (el as HTMLButtonElement).disabled || el.getAttribute("aria-disabled") === "true";

describe("SignInPrompt", () => {
  let warnSpy: jest.SpyInstance;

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
    mockedGetAuthProvider.mockReset();
    mockedReload.mockReset();
    releaseHold.mockReset();
    provider.holdAutomaticPopups.mockClear();
    provider.popupInProgress.mockReset().mockReturnValue(null);
    warnSpy = jest.spyOn(console, "warn").mockImplementation(() => undefined);
  });

  afterEach(() => {
    warnSpy.mockRestore();
  });

  it("asks the user to sign in, with a Sign in button", () => {
    mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive: jest.fn() });
    renderPrompt();

    expect(screen.getByText("Sign in to Spaarke to use the Console")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Sign in" })).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("moves keyboard focus to the Sign in button and announces progress in a polite live region", async () => {
    mockedGetAuthProvider.mockReturnValue({
      ...provider,
      signInInteractive: jest.fn(() => new Promise<{ ok: boolean }>(() => undefined)),
    });
    renderPrompt();

    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Sign in" }));
    const status = screen.getByRole("status");
    expect(status.getAttribute("aria-live")).toBe("polite");
    expect(status.textContent).toBe("");

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    await waitFor(() => expect(status.textContent).toContain("Complete sign-in in the Microsoft window"));
  });

  it("calls signInInteractive() synchronously inside the click handler (the popup needs the click's user activation)", () => {
    const signInInteractive = jest.fn(() => new Promise<{ ok: boolean }>(() => undefined));
    mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive });
    renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    // No await between the click and this assertion: the call happened in the handler's own turn.
    expect(signInInteractive).toHaveBeenCalledTimes(1);
  });

  it("disables the button (still focusable) while signing in, then hands off to onSignedIn on success and stays disabled", async () => {
    let finish!: (r: { ok: boolean }) => void;
    const signInInteractive = jest.fn(() => new Promise<{ ok: boolean }>(resolve => (finish = resolve)));
    mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const busy = await screen.findByRole("button", { name: /Signing in/ });
    expect(isDisabled(busy)).toBe(true);
    expect((busy as HTMLButtonElement).disabled).toBe(false); // disabledFocusable: it keeps keyboard focus
    fireEvent.click(busy); // a second click while signing in must not open a second popup
    expect(signInInteractive).toHaveBeenCalledTimes(1);

    finish({ ok: true });

    await waitFor(() => expect(onSignedIn).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("alert")).toBeNull();
    // Success: nothing more to click while the reload / re-probe takes over.
    const done = screen.getByRole("button", { name: "Sign in" });
    expect(isDisabled(done)).toBe(true);
    fireEvent.click(done);
    expect(signInInteractive).toHaveBeenCalledTimes(1);
  });

  it("keeps the prompt and shows a short message with a pop-up blocker hint when the sign-in did not complete; Sign in works again", async () => {
    const signInInteractive = jest
      .fn()
      .mockResolvedValueOnce({ ok: false, failure: "failed" })
      .mockResolvedValueOnce({ ok: true });
    mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_FAILED_MESSAGE);
    expect(alert.textContent).toMatch(/allow pop-ups/i);
    expect(onSignedIn).not.toHaveBeenCalled();
    const again = screen.getByRole("button", { name: "Sign in" });
    expect(isDisabled(again)).toBe(false);

    fireEvent.click(again);

    await waitFor(() => expect(onSignedIn).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it.each([
    ["account_mismatch", SIGN_IN_MISMATCH_MESSAGE, /same account/],
    ["user_unverified", SIGN_IN_UNVERIFIED_MESSAGE, /Reload the page/],
    ["busy", SIGN_IN_BUSY_MESSAGE, /busy/],
    ["unsupported", SIGN_IN_FAILED_MESSAGE, /did not complete/],
  ])("a '%s' failure shows its own message", async (failure, message, pattern) => {
    mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive: jest.fn().mockResolvedValue({ ok: false, failure }) });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(message);
    expect(alert.textContent).toMatch(pattern);
    expect(onSignedIn).not.toHaveBeenCalled();
    expect(isDisabled(screen.getByRole("button", { name: "Sign in" }))).toBe(false);
  });

  it("lets background sign-in open one window by itself at most, for as long as the prompt shows", () => {
    mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive: jest.fn() });
    const { unmount } = render(prompt(jest.fn(), true));
    expect(provider.holdAutomaticPopups).toHaveBeenCalledTimes(1);
    expect(provider.holdAutomaticPopups).toHaveBeenCalledWith({ allowFirst: true });
    expect(releaseHold).not.toHaveBeenCalled();

    unmount();

    expect(releaseHold).toHaveBeenCalledTimes(1);
  });

  it("without an auth provider it says so and offers Reload; it turns into Sign in when the provider appears", () => {
    mockedGetAuthProvider.mockImplementation(() => {
      throw new Error("Auth not initialized");
    });
    const { rerender } = render(prompt(jest.fn(), false));
    expect(screen.getByText(SIGN_IN_NOT_READY_MESSAGE)).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Reload" }));
    expect(mockedReload).toHaveBeenCalledTimes(1);

    const signInInteractive = jest.fn(() => new Promise<{ ok: boolean }>(() => undefined));
    mockedGetAuthProvider.mockReset().mockReturnValue({ ...provider, signInInteractive });
    rerender(prompt(jest.fn(), true));

    expect(screen.queryByText(SIGN_IN_NOT_READY_MESSAGE)).toBeNull();
    const button = screen.getByRole("button", { name: "Sign in" });
    expect(document.activeElement).toBe(button);
    fireEvent.click(button);
    expect(signInInteractive).toHaveBeenCalledTimes(1);
    expect(mockedReload).toHaveBeenCalledTimes(1);
  });

  it("shows the failure message (and does not throw) when the sign-in cannot even start", async () => {
    mockedGetAuthProvider.mockReturnValue({
      ...provider,
      signInInteractive: () => {
        throw new Error("Auth not initialized");
      },
    });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_FAILED_MESSAGE);
    expect(onSignedIn).not.toHaveBeenCalled();
  });

  describe("starting again while a sign-in is pending (the user closed or lost the Microsoft window, #3891)", () => {
    type Result = { ok: boolean; failure?: string };
    let attempts: ((r: Result) => void)[];
    let signInInteractive: jest.Mock;

    const button = () => screen.getByRole("button");
    const status = () => screen.getByTestId("sign-in-status").textContent;
    const click = () => fireEvent.click(button());
    const pass = (ms: number) => act(async () => jest.advanceTimersByTimeAsync(ms));
    const answer = (attempt: number, result: Result) =>
      act(async () => {
        attempts[attempt - 1](result);
      });

    beforeEach(() => {
      jest.useFakeTimers();
      attempts = [];
      signInInteractive = jest.fn(() => new Promise<Result>(resolve => attempts.push(resolve)));
      mockedGetAuthProvider.mockReturnValue({ ...provider, signInInteractive });
    });
    afterEach(() => jest.useRealTimers());

    it("the button is usable again a few seconds after the click, and the status says what to do", async () => {
      renderPrompt();
      click();
      expect(status()).toBe(SIGNING_IN_STATUS);
      await pass(SIGN_IN_AGAIN_AFTER_MS - 1);
      expect(isDisabled(button())).toBe(true);

      await pass(1);

      expect(isDisabled(button())).toBe(false);
      expect(button().textContent).toBe("Sign in");
      expect(status()).toBe(SIGN_IN_WAITING_STATUS);
      expect(screen.queryByRole("alert")).toBeNull();

      click();
      expect(signInInteractive).toHaveBeenCalledTimes(2);
      expect(isDisabled(button())).toBe(true); // guarded again: a double click must not open two windows
      expect(status()).toBe(SIGNING_IN_STATUS);
    });

    it("while the window is certainly still open (msal-browser 3/4), the status never offers to open a new one", async () => {
      provider.popupInProgress.mockReturnValue("blocking");
      renderPrompt();
      click();

      await pass(SIGN_IN_AGAIN_AFTER_MS);

      expect(status()).toBe(SIGN_IN_WINDOW_OPEN_STATUS);
      expect(status()).not.toMatch(/open a new one/);
      expect(isDisabled(button())).toBe(false);
    });

    it("the replaced attempt's late failure shows no error; the newer attempt signs in once", async () => {
      const onSignedIn = renderPrompt();
      click();
      await pass(SIGN_IN_AGAIN_AFTER_MS);
      click();

      await answer(1, { ok: false, failure: "failed" });

      expect(screen.queryByRole("alert")).toBeNull();
      expect(status()).toBe(SIGNING_IN_STATUS);
      await answer(2, { ok: true });
      expect(onSignedIn).toHaveBeenCalledTimes(1);
    });

    it.each([
      ["ok", { ok: true }],
      ["failed", { ok: false, failure: "failed" }],
    ])("an attempt that answers '%s' after another signed the user in changes nothing", async (_name, late) => {
      const onSignedIn = renderPrompt();
      click();
      await pass(SIGN_IN_AGAIN_AFTER_MS);
      click();
      await answer(2, { ok: true });

      await answer(1, late);
      await pass(SIGN_IN_AGAIN_AFTER_MS);

      expect(onSignedIn).toHaveBeenCalledTimes(1);
      expect(screen.queryByRole("alert")).toBeNull();
      expect(isDisabled(button())).toBe(true);
    });

    it("the first window is still open (msal-browser 3/4 answer 'busy'): no error, and the first attempt still counts", async () => {
      const onSignedIn = renderPrompt();
      click();
      await pass(SIGN_IN_AGAIN_AFTER_MS);
      click();

      await answer(2, { ok: false, failure: "busy" });

      expect(screen.queryByRole("alert")).toBeNull();
      expect(status()).toBe(SIGN_IN_WINDOW_OPEN_STATUS);
      expect(isDisabled(button())).toBe(false);
      await answer(1, { ok: true });
      expect(onSignedIn).toHaveBeenCalledTimes(1);
    });

    it("...and when that first window is then closed, its failure is shown", async () => {
      renderPrompt();
      click();
      await pass(SIGN_IN_AGAIN_AFTER_MS);
      click();
      await answer(2, { ok: false, failure: "busy" });

      await answer(1, { ok: false, failure: "failed" });

      expect(screen.getByRole("alert").textContent).toContain(SIGN_IN_FAILED_MESSAGE);
      expect(status()).toBe("");
      expect(isDisabled(button())).toBe(false);
    });
  });
});
