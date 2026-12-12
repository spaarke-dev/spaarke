# Task 011 notes — Send to Index indexes without re-profiling

## What changed

- `useDocumentActions.sendToIndex` now makes one `POST /api/ai/rag/send-to-index` (body `DocumentIds` canonicalized with `cleanGuid`, `TenantId`). It no longer calls `/api/documents/{id}/analyze`; `analyzeDocument` is removed (no other user).
- Result handling: every document `success` with `chunksIndexed > 0` clears `actionError`. Any `success: false`, `chunksIndexed` 0, or requested document missing from the response sets "`The document was` / `N of M documents were` / `All M documents were` not indexed: <first ErrorMessage, else 'No searchable content was produced.'>". A 403 and any thrown `ApiError`/`AuthError` keep the existing `failureMessage` wording.
- New optional hook option `getTenantId?: () => string | null | undefined` (ADR-012: every other in-repo caller — Compose, DocumentPreviewDialog — never calls `sendToIndex` and passes nothing). Resolved at click time. Empty result: nothing is posted; message "...: Could not determine your tenant. Refresh the page and try again."
- SemanticSearch `App.tsx` passes `getTenantId: resolveTenantIdSync` (from `@spaarke/auth`; reads the authority built from the resolved runtime config's `sprk_TenantId` at `initAuth`, then the token `tid`, then the host chain).
- BFF untouched (no Placement Justification or publish-size delta applies; ADR-008 filter and Write check unchanged). `/analyze` and `AppOnlyDocumentAnalysisJobHandler` untouched.

## Deviations / judgment calls

- Tenant id: the POML says "resolved runtime config, mirroring FindView.tsx:421" (which reads the MSAL account). SemanticSearch has no MSAL account handle, and `apiBase.ts` caches only the BFF URL; adding a tenant cache there would force every App test's `apiBase` mock to change. `resolveTenantIdSync` is the library's click-handler helper and is built from the same runtime config, so I used it. No escalation: SemanticSearch can supply a tenant id and the route accepts it.
- `App.documentActionError.test.tsx` now stubs `resolveTenantIdSync` (the real one returns '' with auth uninitialized, which would stop the send before the fetch the test asserts on).
- An empty `documentIds` array returns without a request (the route would 400); not in the POML, one line.
- Error text for a failed/zero-chunk result shows the server `ErrorMessage` when present; those strings are server-authored per-document messages, not user data. The hook adds no logging (ADR-015).

## Verification

See the final report for jest and build results. Live check (UI tests in the POML) is not run: needs the SemanticSearch deploy in task 016.

rework: none task 011
