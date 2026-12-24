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

/**
 * How long the flag counts. The reload it guards happens within seconds; a flag older than this
 * is left over from an abandoned attempt and must not stop a later sign-in from reloading.
 */
export const SIGN_IN_RELOAD_FLAG_TTL_MS = 2 * 60 * 1000;

/** True when this page load came from the reload that follows a sign-in. */
export function hasReloadedForSignIn(now: number = Date.now()): boolean {
  try {
    const at = Number(sessionStorage.getItem(KEY));
    return Number.isFinite(at) && at > 0 && now - at < SIGN_IN_RELOAD_FLAG_TTL_MS;
  } catch {
    return true; // storage unusable: the guard cannot work, so never reload
  }
}

/** Record that a reload is about to happen. False when it could not be recorded (then do not reload). */
export function markReloadForSignIn(now: number = Date.now()): boolean {
  try {
    sessionStorage.setItem(KEY, String(now));
    return true;
  } catch {
    return false;
  }
}

/** Forget the flag: this load authenticated, so a future sign-in may reload again. */
export function clearReloadForSignIn(): void {
  try {
    sessionStorage.removeItem(KEY);
    // eslint-disable-next-line no-restricted-syntax -- storage unusable: no flag was stored, so nothing to clear
  } catch {
    /* nothing to clear */
  }
}
