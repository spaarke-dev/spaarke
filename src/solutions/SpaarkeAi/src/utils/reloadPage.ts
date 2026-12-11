/**
 * Reload the page. A one-line seam so a test can replace it: jsdom cannot stub
 * `window.location.reload`.
 *
 * Used after a user-initiated sign-in (components/auth/SignInPrompt.tsx, #4110): the token is
 * cached by then, but the page's once-per-load bootstrap ran before there was one, so the
 * Console starts over from the signed-in state.
 */
export function reloadPage(): void {
  window.location.reload();
}
