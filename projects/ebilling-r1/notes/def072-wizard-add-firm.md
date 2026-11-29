# DEF-072 (#3336): add a law firm from inside the Create Invoice wizard (owner option b)

> Status: design, for uac-r2 review before build. Owner chose option (b) on 2026-11-28 in the ebilling-r1 session: "Option b", meaning the user can link a firm inside the wizard, and uac-r2 reviews.

## 1. Problem

Create Invoice (internal) accepts only a firm already assigned to the record (D-106). With no firm on the record, the wizard lets the user pick the file and fill in the details, and then fails at submit with `NO_FIRM_LINKED` (`internalInvoiceSubmission.ts`). The owner wants the user to be able to add the firm right there.

## 2. What already exists (no new server surface)

Task 095g (EB-D-224, uac-r2 APPROVED 367e5b2876; built to uac-r2's six conditions) added:

- `GET /api/finance/firms`: one page of the active law firms a record can be given (internal callers only).
- `POST /api/finance/core-records/{entityType}/{entityId}/firms` with body `{ "add": "<guid>" }`. The server checks the caller as the user, writes as the app through the one server-side writer, records a ledger entry, fails closed and gives the uniform NFR-01 answer. It refuses Restricted, secure and limited records, inactive or non-law firms, and firms on the record's No Access list.

The Outlook add-in's Invoice tab already uses both, add-only (`src/client/office-addins/shared/taskpane/services/invoiceSubmissionService.ts`: `listLawFirms`, `addFirmToRecord`). The answer texts per code are in `notes/095g-assign-firm.md`.

DEF-072 (b) is client-only: it reuses these two routes exactly as the add-in does.

## 3. Behaviour

1. **When the wizard knows the record has no firm:**
   - After the user picks a record and presses Next on the Record step.
   - For a locked launch, at mount.
   The wizard reads the record's firms with the existing §8 `GET .../core-records/{type}/{id}/firms`. With none, it shows the no-firm state **before** the upload, instead of failing at submit.
2. **The no-firm state:**
   - A warning: "No law firm is assigned to this record. An invoice can only be submitted from a firm assigned to the record."
   - One action, **"Add a law firm…"**.
   - Without the seam (section 4), only the warning and what to do: "Assign the firm on the record, then try again". This is option (a)'s state, used as the fallback.
3. **Add a law firm:**
   - An inline picker over `GET /api/finance/firms`, searchable and paged with lazy scroll (ADR-051).
   - Before the add, a plain statement of the access effect, always shown: "Adding <firm> to <record> gives the firm's people access to this record, the same as assigning it on the record." The user must press **Add firm** to go on.
   - The body is exactly `{ "add": firmId }`. **The wizard never sends `remove` or `confirmRevoke`, so it can never take a firm away or replace one** (the same rule as the add-in).
4. **After the add:**
   - The wizard re-reads the record's firms and continues to the upload.
   - With exactly one firm, there is no firm step. With several, the existing firm step applies.
5. **Refusals:**
   - The wizard shows the 095g text for the code: restricted/secure/limited record, inactive or non-law firm, No Access list, `record_changed`, 503.
   - For the uniform 404 (no permission, or not found) it shows "You can't add a firm to this record. Ask someone who can edit the record." The no-firm state stays.
   - Never a reason code to a firm-facing surface. This wizard is internal only.
6. **Not changed:** the submit still refuses with `NO_FIRM_LINKED` if the record lost its firm in between. The server stays the only judge.

## 4. Placement (root §11)

- `InvoiceSubmissionWizard` (shared, `@spaarke/ui-components`) gets one optional seam prop, `recordFirms?: { listLawFirms(query, page); addFirm(record, firmId) }`.
  - **Existing:** `loadFirms` (it reads only); the add-in's `addFirmToRecord` (Office add-in package, not importable by ui-components, ADR-012).
  - **Extension:** the seam extends the wizard's injected-client pattern (`loadRecords`, `loadFirms`, `submit`); no new service.
  - **Cost of doing nothing:** a record with no firm fails only at submit, after the upload and the details (owner UAT 2026-11-28).
- `internalInvoiceSubmission.ts` implements the seam on the two 095g routes. The external SPA host does not pass it, so a firm user never sees the add.
- No BFF, Dataverse or schema change. No new endpoint, DI registration or package.

## 5. Tests (planned)

- Must-fire:
  - The no-firm state shows before the upload (locked and unlocked launch).
  - An add sends exactly `{add}`, re-reads the firms and continues.
  - The access statement shows before the add, and the add is not sent without the press.
  - Each refusal shows its text and keeps the no-firm state.
- Must-not-fire:
  - With no seam, there is no add button.
  - A record with a firm shows no no-firm state.
  - A correction launch shows nothing (its firm is the invoice's own).
  - The body never carries `remove` or `confirmRevoke` (asserted on every call).

## 6. Questions for uac-r2

1. Is the in-wizard add acceptable under EB-D-224's conditions as they stand, given the same route, add-only, an internal-only surface, and the access effect stated before the add?
2. Is any wording required for the access statement beyond the text in section 3.3?

## 7. uac-r2 review (2026-11-28): APPROVED with four conditions

Q1: yes, acceptable under EB-D-224 as it stands. The wizard is a new caller of 095g's routes, not new surface; the server makes every decision. Hiding the seam from the external SPA is UX only; the server's uniform 404 for external callers is the boundary.

The conditions, which replace the matching text in section 3:

1. **The add is offered only when the record has zero firms.** No "add a second firm" from the wizard; that needs its own review.
2. **The access statement (replaces 3.3's text):** "Adding <firm> to <record> will give the firm's people access to this record, the same as assigning it on the record. This happens now and stays even if you don't finish the invoice." The second sentence is required: the add is a real grant, made at once, and cancelling the wizard does not undo it.
3. **After the add, only the server's own words about access:**
   - the 200's `notice` is shown as returned; with `notice` null, nothing is said about access;
   - `access.state = "pending"` shows 095g's "Saved. Spaarke is still updating who can see this record." with Retry, and the wizard still continues (the firm is assigned either way);
   - if the 200 carries no `firms`, the wizard re-reads them with the section 8 GET.
4. **One text for every 404 cause** (unknown record, unknown firm, no Read or AppendTo on the firm): "You can't add this firm to this record. Ask someone who can edit the record." (replaces 3.5's 404 text).

Added tests (must-fire): the "stays even if you don't finish" sentence shows before the add; the pending state shows Retry and still continues. "The body never carries `remove` or `confirmRevoke`" stays asserted on every call.

Gate: uac-r2 checks the PR head before merge (client only: the seam, the request body, the texts, the external host not passing the seam). One adversarial pass.

## 8. Build and review round (2026-11-28)

Built at f2bb94b961. One Opus adversarial pass found no Critical and five Warnings; all F-class items are fixed in 308f50b9cc:

- **Back while the add waits** (F1). The panel used to drop the answer when Back unmounted it, and the step then offered the add again. The wizard now sends the add and applies its answer itself. A panel shown again stays locked until that answer arrives.
- **Offer on a record that has a firm** (F1, condition 1).
  - The adapter reads the record's firms right before the POST. If another firm is there, it refuses and nothing is sent. The same firm again is allowed, so Retry of a pending pass still works.
  - An unconfirmed add (no answer, or a 5xx) now says the firms may have changed, so the wizard reads them again.
- **Notice hidden when the re-read fails** (F1, condition 3). The server's notice and the pending Retry now show in every gate state.
- **Focus** (F1).
  - "Add firm" is `disabledFocusable` while an add waits, so a refusal keeps focus on it.
  - Cancel gives focus back to "Add a law firm…".
- **Stale reads** (F1). An add that is applied bumps a sequence, so an older read never brings back the no-firm state.
- **The submit**. With no firm named, the submit reads the firms fresh.
- **`ebilling.disabled`**. On the firms read it says "Invoice submission is not available."
- **ADR-051** (F4). A panel test with a stubbed IntersectionObserver covers pages 2 and 3.

Known limits (K):
- A firm added between the adapter's re-read and the POST is not caught on the client. The 095g route has no "record must have no firm" check. This was named to uac-r2.
- The firms are read on each record pick on the Record step, not after Next.
- The panel parallels the add-in's `AddFirmPanel` (it is not shared). Moving both to ui-components is possible later, because the add-in already imports `@spaarke/ui-components/guid`.
