/** Give the page a signed-in person (their Dataverse user id), or none. */
export function signInAs(personId: string | null): void {
  const page = window as unknown as { Xrm?: unknown };
  if (personId === null) delete page.Xrm;
  else page.Xrm = { Utility: { getGlobalContext: () => ({ userSettings: { userId: personId } }) } };
}
