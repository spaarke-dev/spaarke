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
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";

jest.mock("@spaarke/auth", () => ({
  getAuthProvider: jest.fn(),
}));

import { getAuthProvider } from "@spaarke/auth";
import {
  SignInPrompt,
  SIGN_IN_BUSY_MESSAGE,
  SIGN_IN_FAILED_MESSAGE,
  SIGN_IN_MISMATCH_MESSAGE,
  SIGN_IN_UNVERIFIED_MESSAGE,
} from "../SignInPrompt";

const mockedGetAuthProvider = getAuthProvider as jest.Mock;

function renderPrompt(onSignedIn: () => void = jest.fn()) {
  render(
    <FluentProvider theme={webLightTheme}>
      <SignInPrompt onSignedIn={onSignedIn} />
    </FluentProvider>
  );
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
    warnSpy = jest.spyOn(console, "warn").mockImplementation(() => undefined);
  });

  afterEach(() => {
    warnSpy.mockRestore();
  });

  it("asks the user to sign in, with a Sign in button", () => {
    mockedGetAuthProvider.mockReturnValue({ signInInteractive: jest.fn() });
    renderPrompt();

    expect(screen.getByText("Sign in to Spaarke to use the Console")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Sign in" })).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("announces itself (a polite live region) and moves keyboard focus to the Sign in button", () => {
    mockedGetAuthProvider.mockReturnValue({ signInInteractive: jest.fn() });
    renderPrompt();

    const status = screen.getByRole("status");
    expect(status.getAttribute("aria-live")).toBe("polite");
    expect(status.textContent).toContain("Sign in to Spaarke to use the Console");
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Sign in" }));
  });

  it("calls signInInteractive() synchronously inside the click handler (the popup needs the click's user activation)", () => {
    const signInInteractive = jest.fn(() => new Promise<{ ok: boolean }>(() => undefined));
    mockedGetAuthProvider.mockReturnValue({ signInInteractive });
    renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    // No await between the click and this assertion: the call happened in the handler's own turn.
    expect(signInInteractive).toHaveBeenCalledTimes(1);
  });

  it("disables the button (still focusable) while signing in, then hands off to onSignedIn on success and stays disabled", async () => {
    let finish!: (r: { ok: boolean }) => void;
    const signInInteractive = jest.fn(() => new Promise<{ ok: boolean }>(resolve => (finish = resolve)));
    mockedGetAuthProvider.mockReturnValue({ signInInteractive });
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
    mockedGetAuthProvider.mockReturnValue({ signInInteractive });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_FAILED_MESSAGE);
    expect(SIGN_IN_FAILED_MESSAGE).toMatch(/pop-up/i);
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
    mockedGetAuthProvider.mockReturnValue({ signInInteractive: jest.fn().mockResolvedValue({ ok: false, failure }) });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(message);
    expect(message).toMatch(pattern);
    expect(onSignedIn).not.toHaveBeenCalled();
    expect(isDisabled(screen.getByRole("button", { name: "Sign in" }))).toBe(false);
  });

  it("the user-unverified message is the one the owner specified", () => {
    expect(SIGN_IN_UNVERIFIED_MESSAGE).toBe(
      "We couldn't confirm your Dynamics 365 user. Reload the page and try again."
    );
    expect(SIGN_IN_BUSY_MESSAGE).toBe("Sign-in is busy. Try again.");
  });

  it("shows the failure message (and does not throw) when the auth provider is not initialised", async () => {
    mockedGetAuthProvider.mockImplementation(() => {
      throw new Error("Auth not initialized");
    });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_FAILED_MESSAGE);
    expect(onSignedIn).not.toHaveBeenCalled();
  });
});
