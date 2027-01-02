/**
 * SignInGate (#4113): a page mounts only once there is a token, or the user chose to continue without one.
 * The probe's retries and the prompt's click handling are covered by the Console's own tests of the same code.
 */
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';

const mockProvider = {
  getAccessToken: jest.fn(),
  signInInteractive: jest.fn(),
  holdAutomaticPopups: jest.fn(() => jest.fn()),
  popupInProgress: jest.fn(() => null),
  stopWaitingForPopup: jest.fn(),
};
let mockHasProvider = false;
const mockEnsureAuth = jest.fn();
jest.mock('@spaarke/auth', () => ({
  getAuthProvider: () => {
    if (!mockHasProvider) throw new Error('not initialised');
    return mockProvider;
  },
  ensureAuthFromRuntimeConfig: () => mockEnsureAuth(),
}));

import { DECLINED_POPUP_HOLD_MS, mountPageWithSignIn, SignInGate, type SignInGateProps } from '../SignInGate';
import { AUTH_PROBE_RETRY_DELAYS_MS, SIGN_IN_PROMPT_AFTER_MS } from '../useAuthProbe';

const mounted = jest.fn();
function Page(): React.ReactElement {
  React.useEffect(() => mounted(), []);
  return <span>the page</span>;
}
const gate = (props: Partial<SignInGateProps> = {}) => (
  <SignInGate label="Test" {...props}>
    <Page />
  </SignInGate>
);
const signInButton = () => screen.findByRole('button', { name: 'Sign in' });

beforeEach(() => {
  globalThis.ResizeObserver ??= class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  } as never;
  jest.clearAllMocks();
  mockHasProvider = false;
  mockEnsureAuth.mockReset().mockImplementation(async () => void (mockHasProvider = true));
  mockProvider.getAccessToken.mockReset().mockResolvedValue('tok');
  mockProvider.signInInteractive.mockReset();
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

it('opens the page without the sign-in screen when silent sign-in works', async () => {
  render(gate());
  expect(screen.getByText('Initializing...')).toBeTruthy();
  expect(mounted).not.toHaveBeenCalled();
  expect(await screen.findByText('the page')).toBeTruthy();
  expect(mockProvider.holdAutomaticPopups).not.toHaveBeenCalled(); // the prompt never mounted
  expect(mockEnsureAuth).toHaveBeenCalledTimes(1);
});

it('shows the sign-in screen after ONE attempt without a token, and does not mount the page', async () => {
  mockProvider.getAccessToken.mockResolvedValue('');
  render(gate({ pageName: 'Reporting' }));
  await signInButton();
  expect(screen.getByText('Sign in to Spaarke to use Reporting')).toBeTruthy();
  expect(mockProvider.getAccessToken).toHaveBeenCalledTimes(1);
  expect(mounted).not.toHaveBeenCalled();
});

it('opens the page in place after a successful sign-in click', async () => {
  mockProvider.getAccessToken.mockResolvedValue('');
  mockProvider.signInInteractive.mockImplementation(async () => {
    mockProvider.getAccessToken.mockResolvedValue('tok');
    return { ok: true };
  });
  render(gate());
  fireEvent.click(await signInButton());
  expect(await screen.findByText('the page')).toBeTruthy();
  expect(mounted).toHaveBeenCalledTimes(1);
});

it('keeps the screen after a failed sign-in, and the button works again', async () => {
  mockProvider.getAccessToken.mockResolvedValue('');
  mockProvider.signInInteractive.mockResolvedValue({ ok: false, failure: 'account_mismatch' });
  render(gate());
  fireEvent.click(await signInButton());
  expect(await screen.findByRole('alert')).toBeTruthy();
  fireEvent.click(await signInButton());
  await waitFor(() => expect(mockProvider.signInInteractive).toHaveBeenCalledTimes(2));
  expect(mounted).not.toHaveBeenCalled();
});

it('opens the page without a token on "Continue without signing in", and stops trying', async () => {
  jest.useFakeTimers();
  mockProvider.getAccessToken.mockResolvedValue('');
  render(gate());
  await act(async () => void (await jest.advanceTimersByTimeAsync(200)));
  fireEvent.click(screen.getByRole('button', { name: 'Continue without signing in' }));
  await act(async () => undefined);
  expect(screen.getByText('the page')).toBeTruthy();
  const attempts = mockProvider.getAccessToken.mock.calls.length;
  await act(async () => void (await jest.advanceTimersByTimeAsync(60_000)));
  expect(mockProvider.getAccessToken).toHaveBeenCalledTimes(attempts);
  expect(mockProvider.signInInteractive).not.toHaveBeenCalled();
});

it('opens the page by itself when a later attempt behind the screen gets a token', async () => {
  jest.useFakeTimers();
  mockProvider.getAccessToken.mockResolvedValueOnce('').mockResolvedValue('tok');
  render(gate());
  await act(async () => void (await jest.advanceTimersByTimeAsync(200)));
  expect(screen.getByRole('button', { name: 'Sign in' })).toBeTruthy();
  await act(async () => void (await jest.advanceTimersByTimeAsync(AUTH_PROBE_RETRY_DELAYS_MS[0])));
  expect(screen.getByText('the page')).toBeTruthy();
});

it('shows the screen while an attempt gets no answer', async () => {
  jest.useFakeTimers();
  mockProvider.getAccessToken.mockReturnValue(new Promise(() => undefined));
  render(gate());
  await act(async () => void (await jest.advanceTimersByTimeAsync(SIGN_IN_PROMPT_AFTER_MS - 1)));
  expect(screen.queryByRole('button')).toBeNull();
  await act(async () => void (await jest.advanceTimersByTimeAsync(1)));
  expect(screen.getByRole('button', { name: 'Sign in' })).toBeTruthy();
});

it('offers Reload and Continue when auth cannot be initialised', async () => {
  const initialise = jest.fn().mockRejectedValue(new Error('no config'));
  render(gate({ initialise }));
  expect(await screen.findByRole('button', { name: 'Reload' })).toBeTruthy();
  expect(mockEnsureAuth).not.toHaveBeenCalled(); // the page's own initialisation is used instead
  fireEvent.click(screen.getByRole('button', { name: 'Continue without signing in' }));
  expect(await screen.findByText('the page')).toBeTruthy();
});

it('finishes beforeOpen before the page mounts, once', async () => {
  let finish: () => void = () => undefined;
  const beforeOpen = jest.fn(() => new Promise<void>(resolve => (finish = resolve)));
  render(gate({ beforeOpen }));
  await waitFor(() => expect(beforeOpen).toHaveBeenCalledTimes(1));
  expect(mounted).not.toHaveBeenCalled();
  await act(async () => finish());
  expect(screen.getByText('the page')).toBeTruthy();
  expect(beforeOpen).toHaveBeenCalledTimes(1);
});

it('still opens the page when beforeOpen fails', async () => {
  render(gate({ beforeOpen: () => Promise.reject(new Error('tenant')) }));
  expect(await screen.findByText('the page')).toBeTruthy();
});

it('on "Continue", stops waiting for a sign-in window and lets none open while the click still could', async () => {
  jest.useFakeTimers();
  const order: string[] = [];
  const releases: jest.Mock[] = [];
  mockProvider.holdAutomaticPopups.mockImplementation(((options?: unknown) => {
    order.push(options ? 'hold repeats' : 'hold all');
    const release = jest.fn();
    releases.push(release);
    return release;
  }) as never);
  mockProvider.stopWaitingForPopup.mockImplementation(() => void order.push('stop waiting'));
  mounted.mockImplementation(() => void order.push('page'));
  mockProvider.getAccessToken.mockResolvedValue('');
  mockProvider.signInInteractive.mockReturnValue(new Promise(() => undefined)); // the user left the window
  render(gate());
  await act(async () => void (await jest.advanceTimersByTimeAsync(200)));
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
  fireEvent.click(screen.getByRole('button', { name: 'Continue without signing in' }));
  await act(async () => undefined);

  expect(order).toEqual(['hold repeats', 'stop waiting', 'hold all', 'page']);
  expect(releases[0]).toHaveBeenCalledTimes(1); // the screen's own hold ends with the screen
  await act(async () => void (await jest.advanceTimersByTimeAsync(DECLINED_POPUP_HOLD_MS - 1)));
  expect(releases[1]).not.toHaveBeenCalled();
  await act(async () => void (await jest.advanceTimersByTimeAsync(1)));
  expect(releases[1]).toHaveBeenCalledTimes(1);
  mounted.mockReset();
});

it('does not run beforeOpen again when a token arrives after "Continue"', async () => {
  jest.useFakeTimers();
  mockProvider.getAccessToken.mockResolvedValueOnce('').mockResolvedValue('tok');
  let finish: () => void = () => undefined;
  const beforeOpen = jest.fn(() => new Promise<void>(resolve => (finish = resolve)));
  render(gate({ beforeOpen }));
  await act(async () => void (await jest.advanceTimersByTimeAsync(200)));
  fireEvent.click(screen.getByRole('button', { name: 'Continue without signing in' }));
  await act(async () => void (await jest.advanceTimersByTimeAsync(AUTH_PROBE_RETRY_DELAYS_MS[0])));
  expect(mockProvider.getAccessToken).toHaveBeenCalledTimes(2); // the token did arrive
  expect(beforeOpen).toHaveBeenCalledTimes(1);
  await act(async () => finish());
  expect(mounted).toHaveBeenCalledTimes(1);
});

it('opens the page when the user comes back from a sign-in window that outlasted every attempt', async () => {
  jest.useFakeTimers();
  mockProvider.getAccessToken.mockResolvedValue('');
  render(gate());
  await act(async () => void (await jest.advanceTimersByTimeAsync(60_000)));
  expect(mockProvider.getAccessToken).toHaveBeenCalledTimes(AUTH_PROBE_RETRY_DELAYS_MS.length + 1);
  expect(screen.getByRole('button', { name: 'Sign in' })).toBeTruthy();

  mockProvider.getAccessToken.mockResolvedValue('tok');
  await act(async () => void window.dispatchEvent(new Event('focus')));
  expect(screen.getByText('the page')).toBeTruthy();
});

it('keeps the screen, and its focus, when the user comes back without having signed in', async () => {
  jest.useFakeTimers();
  mockProvider.getAccessToken.mockResolvedValue('');
  render(gate());
  await act(async () => void (await jest.advanceTimersByTimeAsync(60_000)));
  const button = screen.getByRole('button', { name: 'Sign in' });
  await act(async () => void window.dispatchEvent(new Event('focus')));
  await act(async () => void (await jest.advanceTimersByTimeAsync(60_000)));
  expect(screen.getByRole('button', { name: 'Sign in' })).toBe(button);
  expect(document.activeElement).toBe(button);
  expect(mockProvider.getAccessToken).toHaveBeenCalledTimes(2 * (AUTH_PROBE_RETRY_DELAYS_MS.length + 1));
});

it('mountPageWithSignIn mounts the page behind the gate, in StrictMode', async () => {
  document.body.innerHTML = '<div id="root"></div>';
  await act(async () => mountPageWithSignIn('Test', Page));
  await waitFor(() => expect(document.getElementById('root')?.textContent).toBe('the page'));
  expect(mounted).toHaveBeenCalledTimes(2); // StrictMode runs effects twice in development
});
