/**
 * What the Assistant says when an action could not run. The text is chosen by the code of the error, never taken from it: a code
 * that is not listed here gets the general text.
 */

import { dispatchTextFailure } from "@spaarke/ui-components";

const NEEDS_FILE = "This action needs a file. Add a file to this conversation, then try again.";
const NOT_AVAILABLE = "Sorry — that action isn't available.";

const TEXT_BY_CODE: ReadonlyMap<string, string> = new Map([
  // Refused before a request was sent (`DispatchPreconditionError`).
  ["attachments-required", NEEDS_FILE],
  // Refused by the server (`SessionDispatchOrchestrator.cs`).
  ["dispatch.files-required", NEEDS_FILE],
  [
    "dispatch.files-without-text",
    "I found no text in the file. If you just added it, wait a few seconds and try again.",
  ],
  ["dispatch.binding-not-found", NOT_AVAILABLE],
  ["dispatch.action-kind-unsupported", NOT_AVAILABLE],
  ["dispatch.disposition-not-supported", NOT_AVAILABLE],
]);

export function actionFailureText(error: unknown): string {
  const textFailure = dispatchTextFailure(error);
  if (textFailure) return textFailure;

  const code = (error as { code?: unknown } | null | undefined)?.code;
  const text = typeof code === "string" ? TEXT_BY_CODE.get(code) : undefined;
  return text ?? "Sorry — I couldn't run that action. Please try again.";
}
