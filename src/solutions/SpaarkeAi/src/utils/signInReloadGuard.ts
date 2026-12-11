/**
 * Guards the one reload that follows a user-initiated sign-in (#4110) against a reload loop.
 *
 * After a successful sign-in the Console reloads once, so the once-per-load bootstrap (the
 * notifications connection, the Ontology admin gate) starts from the signed-in state. If the
 * reloaded page cannot find the account again (the encryption cookie is not stored when the
 * Console is embedded cross-site, or MSAL's cache is not shared), it asks for sign-in again; a
 * second reload would repeat that forever. The flag lives in `sessionStorage`: it survives the
 * reload, belongs to the tab, and is cleared by any load that authenticates.
 */
const KEY = "spaarke.console.signInReload";

/** True when this page load came from the reload that follows a sign-in. */
export function hasReloadedForSignIn(): boolean {
  try {
    return sessionStorage.getItem(KEY) === "1";
  } catch {
    return true; // storage unusable: the guard cannot work, so never reload
  }
}

/** Record that a reload is about to happen. False when it could not be recorded (then do not reload). */
export function markReloadForSignIn(): boolean {
  try {
    sessionStorage.setItem(KEY, "1");
    return true;
  } catch {
    return false;
  }
}

/** Forget the flag: this load authenticated, so a future sign-in may reload again. */
export function clearReloadForSignIn(): void {
  try {
    sessionStorage.removeItem(KEY);
  } catch {
    /* nothing to clear */
  }
}
