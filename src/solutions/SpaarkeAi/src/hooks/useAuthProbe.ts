/**
 * The Console's auth probe: the shared `useAuthProbe` with the Console's own initialisation.
 *
 * @see @spaarke/ui-components components/SignIn/useAuthProbe.ts
 * @see App.tsx — AppWithAuth
 */
import {
  useAuthProbe as useSharedAuthProbe,
  type AuthProbeState,
} from "@spaarke/ui-components/components/SignIn/useAuthProbe";
import { ensureAuthInitialized } from "../services/authInit";

export {
  AUTH_PROBE_RETRY_DELAYS_MS,
  SIGN_IN_PROMPT_AFTER_MS,
} from "@spaarke/ui-components/components/SignIn/useAuthProbe";

/**
 * How long the page waits for auth initialisation (which runs the first silent sign-in) before it
 * renders anyway (`main.tsx`). Together with SIGN_IN_PROMPT_AFTER_MS this keeps the Sign in
 * button within 15 s when silent sign-in gets no answer (#4627). Initialisation carries on, and the
 * probe's first attempt joins it.
 */
export const AUTH_INIT_RENDER_LIMIT_MS = 4000;

export function useAuthProbe(): AuthProbeState {
  return useSharedAuthProbe({ initialise: ensureAuthInitialized, label: "SpaarkeAi" });
}
