/**
 * The Console's sign-in screen: the shared `SignInPrompt` with the Console's name and its reload seam.
 *
 * @see @spaarke/ui-components components/SignIn/SignInPrompt.tsx
 * @see App.tsx — AppWithAuth renders this in place of the shell
 */
import * as React from "react";
import {
  SignInPrompt as SharedSignInPrompt,
  type SignInPromptProps,
} from "@spaarke/ui-components/components/SignIn/SignInPrompt";
import { reloadPage } from "../../utils/reloadPage";

export * from "@spaarke/ui-components/components/SignIn/signInMessages";

export function SignInPrompt({ ready, onSignedIn }: Pick<SignInPromptProps, "ready" | "onSignedIn">): React.JSX.Element {
  return (
    <SharedSignInPrompt
      ready={ready}
      onSignedIn={onSignedIn}
      pageName="the Console"
      onReload={reloadPage}
      label="SpaarkeAi"
    />
  );
}
