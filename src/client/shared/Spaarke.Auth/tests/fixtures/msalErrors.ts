/**
 * Real MSAL error objects whose constructors differ by msal-browser version.
 *
 * `ServerError` is `(errorCode, errorMessage)` up to 5.6.x and `(errorCode, correlationId, errorMessage, ...)` on later
 * 5.x. NAA builds it from a bridge error's code and description, and `OfficeNaaStrategy` reads the `AADSTS…` text from
 * its `errorMessage`, so a test has to build it the way the loaded msal-browser does.
 */

type ServerErrorCtor = new (...args: string[]) => Error & { errorMessage: string };

/** A `ServerError` carrying `description` as its `errorMessage`, whichever constructor shape the loaded MSAL has. */
export function serverError(errorCode: string, description: string): Error {
  const ServerError = jest.requireActual<typeof import('@azure/msal-browser')>('@azure/msal-browser')
    .ServerError as unknown as ServerErrorCtor;
  const twoArgShape = new ServerError(errorCode, description);
  return twoArgShape.errorMessage.includes(description) ? twoArgShape : new ServerError(errorCode, '', description);
}
