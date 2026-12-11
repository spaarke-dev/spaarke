/**
 * SignInPrompt (#4110) — the click that lets the browser open the sign-in popup when silent
 * sign-in has failed for good.
 *
 * Behaviour under test: the click handler calls `signInInteractive()` synchronously (so the
 * click's user activation is still valid), the button is disabled while signing in, success
 * hands off to `onSignedIn`, and a failure keeps the prompt with a message that says why.
 */
import * as React from "react";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";

jest.mock("@spaarke/auth", () => ({
  getAuthProvider: jest.fn(),
}));

import { getAuthProvider } from "@spaarke/auth";
import { SignInPrompt, SIGN_IN_FAILED_MESSAGE, SIGN_IN_MISMATCH_MESSAGE } from "../SignInPrompt";

const mockedGetAuthProvider = getAuthProvider as jest.Mock;

function renderPrompt(onSignedIn: () => void = jest.fn()) {
  render(
    <FluentProvider theme={webLightTheme}>
      <SignInPrompt onSignedIn={onSignedIn} />
    </FluentProvider>
  );
  return onSignedIn;
}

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
    mockedGetAuthProvider.mockReturnValue({ signInInteractive: jest.fn(), getLastSignInFailure: jest.fn() });
    renderPrompt();

    expect(screen.getByText("Sign in to Spaarke to use the Console")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Sign in" })).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("calls signInInteractive() synchronously inside the click handler (the popup needs the click's user activation)", () => {
    const signInInteractive = jest.fn(() => new Promise<boolean>(() => undefined));
    mockedGetAuthProvider.mockReturnValue({ signInInteractive, getLastSignInFailure: jest.fn() });
    renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    // No await between the click and this assertion: the call happened in the handler's own turn.
    expect(signInInteractive).toHaveBeenCalledTimes(1);
  });

  it("disables the button while signing in, then hands off to onSignedIn on success", async () => {
    let finish!: (ok: boolean) => void;
    const signInInteractive = jest.fn(() => new Promise<boolean>(resolve => (finish = resolve)));
    mockedGetAuthProvider.mockReturnValue({ signInInteractive, getLastSignInFailure: jest.fn() });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const busy = await screen.findByRole("button", { name: /Signing in/ });
    expect((busy as HTMLButtonElement).disabled || busy.getAttribute("aria-disabled") === "true").toBe(true);
    fireEvent.click(busy); // a second click while signing in must not open a second popup
    expect(signInInteractive).toHaveBeenCalledTimes(1);

    finish(true);

    await waitFor(() => expect(onSignedIn).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("keeps the prompt and shows a short message when the sign-in did not complete; Sign in works again", async () => {
    const signInInteractive = jest.fn().mockResolvedValueOnce(false).mockResolvedValueOnce(true);
    mockedGetAuthProvider.mockReturnValue({ signInInteractive, getLastSignInFailure: jest.fn(() => "failed") });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_FAILED_MESSAGE);
    expect(onSignedIn).not.toHaveBeenCalled();
    const again = screen.getByRole("button", { name: "Sign in" });
    expect((again as HTMLButtonElement).disabled).toBe(false);

    fireEvent.click(again);

    await waitFor(() => expect(onSignedIn).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("tells the user to use the same account as Dynamics when the account did not match", async () => {
    mockedGetAuthProvider.mockReturnValue({
      signInInteractive: jest.fn().mockResolvedValue(false),
      getLastSignInFailure: jest.fn(() => "account_mismatch"),
    });
    const onSignedIn = renderPrompt();

    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));

    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(SIGN_IN_MISMATCH_MESSAGE);
    expect(onSignedIn).not.toHaveBeenCalled();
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
