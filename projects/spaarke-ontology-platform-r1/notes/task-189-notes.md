# Task 189 — Office add-in email: templates and AI draft

Post-close follow-up (owner 2026-12-06, issue #3806, D-220). PR [#3827](https://github.com/spaarke-dev/spaarke/pull/3827),
merged to master 2026-12-07T02:17Z as `538434d248`; issue #3806 closed by the merge.

## What shipped

- **BFF route `GET /api/communications/templates`** (`Api/CommunicationTemplateEndpoints.cs`). It lists templates with a query run
  as the caller (`IImpersonatedCommunicationQuery`, caller resolved by `ICallerSystemUserResolver`), never an app-only read.
  Response `{ templates: [{ id, name }], truncated }`: it asks for 501 rows and returns at most 500.
  - 403 `CALLER_NOT_RESOLVED` (no caller, or a home-directory workforce token) and 403 `TEMPLATE_LIST_FORBIDDEN` (Dataverse refused).
  - 503 `TEMPLATE_LIST_UNAVAILABLE` for a transport fault, a timeout, an Azure.Identity failure or a failed caller lookup, with no
    Dataverse text in the body. A client abort rethrows.
  - Route ledger: HandlerDecision, CallerScopedOnly.
- **`CallerSystemUserResolver`** answers `Unresolved("workforce-home-plane")` for a home-directory token, the same scheme-based test as
  `CallerPrincipalResolver` and `ModuleEntitlementResolver`. It fails closed for every consumer.
- **Shared client `createBffEmailComposeHandlers`** (list, render, draft). `createXrmEmailComposeHandlers` reuses it, and
  `wrappers/SendEmailPane.tsx` re-exports it for the add-in alias. Only the two 403 codes, or a missing or unreadable body, give an
  empty list; anything else says "Could not load templates." `EmailComposer` shows the truncation notice and a
  "Could not apply the template." bar when a render fails.
- **Add-in `EmailView`** passes all three handlers. `paneEmailService` raises its send banners only for the send route, so a failed list,
  render or draft never reads as a failed send.
- **Merge fields.** The pane makes the filed record the first association, and the composer sends `associations[0]` as regarding on a
  render. `EmailView.test.tsx` pins both cases (record present and absent) at `2c2745b80c`; the filed case fails when the composer drops
  the association.

## Review and gates

- Two independent reviews. Fix-now items fixed with tests that fail before and pass after: lookup fault mapped to 503, a strict
  app-only query mock, the truncation off-by-one, and a silent render failure.
- uac-r2 access gate PASS on `04bcfe36e9`, one accepted known limit: the tests prove the query runs as the caller, not Dataverse's own
  row filtering (same as every impersonated route). The later commit is test-only.
- word-add-in-r1 reviewed the add-in files: no changes; asked for the regarding pin, added.
- Publish size +3,694 B zipped against a fresh master build. CI 23 pass, 0 fail.

## Filed

- #3841: the global exception handler returns MSAL/Graph error text in response bodies (pre-existing, found in review).

## Pending

- Dev BFF deploy rides uac-r2's candidate 65 (requested 2026-12-07).
- Office add-in: already live. `deploy-office-addins.yml` publishes `spaarke-office-addins` on every master push touching the add-in, so the merge deployed it (02:17Z). Until candidate 65 is live on the dev BFF, the template picker shows "Could not load templates."
