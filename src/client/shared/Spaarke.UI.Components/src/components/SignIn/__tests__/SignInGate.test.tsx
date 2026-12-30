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

import { mountPageWithSignIn, SignInGate, type SignInGateProps } from '../SignInGate';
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

it('mountPageWithSignIn mounts the page behind the gate, in StrictMode', async () => {
  document.body.innerHTML = '<div id="root"></div>';
  await act(async () => mountPageWithSignIn('Test', Page));
  await waitFor(() => expect(document.getElementById('root')?.textContent).toBe('the page'));
});
