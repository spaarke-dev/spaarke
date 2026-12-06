# Deploy readiness — tasks 112, 136, 153 (2026-12-06)

> Status report `notes/status-report-2026-12-06.md` §11 step 3.4. This note is read-only: it was assembled from the POMLs, `current-task.md`, TASK-INDEX, the owner checklist, notes 131/152/153 and the SpaarkeMaster solution source. Nothing on dev was checked live for it.
>
> Status values: **DONE-ELSEWHERE** (on dev already, through another deploy), **PARTLY DONE**, **REMAINS**, **OBSOLETE** (superseded by a later decision).

## What changed since the POMLs were written

- **Dev BFF goes only through uac-r2**, on the owner's exact-SHA go. Dev serves 4ade5f9186 (GATE PASS 2026-12-06 14:01Z), which already carries every eBilling server change on master. The POML steps that say "run `Deploy-BffApi.ps1`" or "ask SPA-r3" are stale.
- **Pages go through uac-r2. The SPA goes through spa-r4.** "SPA-r3" in the POMLs is now spa-r4.
- **`Finance__EbillingOutputContainerId` is retired** (task 092, EB-D-148). Outputs are Stored Files in the Finance file store (`billing-exports`).
- **No PDF in R1** (EB-D-254, task 133 cancelled). The PDF and "email with PDF" parts of 136 are obsolete.
- **Pages pre-created on dev 2026-12-04:** `sprk_invoicefiles` and `sprk_recordprocedures` (web resource only; no form or sitemap reference).

## Task 112 — Deploy WP4

Blocked by 079 (🔄).

| # | Step | Status |
|---|---|---|
| 1 | Preconditions | REMAINS: 079 open. Build/test gate = filtered runs + PR CI. |
| 2 | WP4 Dataverse config | PARTLY DONE. The 105 override security config is on dev (2026-10-20, D-142) but not in solution source. The 103 refresh job is code and runs clean on dev. **084f role apply REMAINS.** |
| 3 | BFF deploy | DONE-ELSEWHERE (4ade5f9186). Read back `Ebilling__Enabled` only. |
| 4 | Invoice Review page | DONE-ELSEWHERE (created 2026-11-24). Re-deploy only if a read-back shows a stale build. |
| 5a | CreateInvoiceWizard | DONE-ELSEWHERE (052 ✅). K4 check: no `createRecord("sprk_invoice"…)` anywhere under `src/` (Grep 2026-12-06). |
| 5b | RecordProcedures | PARTLY DONE: web resource on dev. **Form placement on Matter, Project and Work Assignment (plus the Work Assignment Billing tab) REMAINS.** |
| 6 | Navigation + SpaarkeMaster source | REMAINS: Invoice Review sitemap entry; RecordProcedures component; the 105 security config in source; then `Import-SolutionScoped.ps1 -PlanOnly`. |
| 7 | "Invoices to review" view | REMAINS (read + second test user). |
| 8 | Route smoke 401/200/403 | PARTLY DONE: hand runs 2026-11-03/24/30; no recorded matrix. |
| 9 | Access-invariant check after an import | REMAINS, only after a real import; uac-r2 runs it, pass/fail recorded. |
| 10 | End-to-end approve + return, one Decision Record each | PARTLY DONE: submissions done, approve/return with record count not recorded. |
| 11 | NFR-02 timing (10 opens) | REMAINS. |
| 12 | ui-tests 108–111, 052, 084a–g | REMAINS. |
| 13–15 | Evidence note `notes/112-wp4-deploy.md`, index, deviations | REMAINS. |

**Owner gates, in order:** 079 steps 10–11 data go → typed OK for the 084f role apply (uac-r2 notices before/after) → dev form and sitemap edits → any import after PlanOnly with the uac-r2 access check → a tester for the 403 / non-eligible / end-to-end cases.

## Task 136 — Deploy WP5

Blocked by 112. Dependency list is stale (133 cancelled).

| # | Step | Status |
|---|---|---|
| 1 | Preconditions | REMAINS (112). |
| 2–3 | Schema + source sync | Probably none (133 moot). Confirm 130–135 added no schema. |
| 4 | App settings | Output-container setting OBSOLETE. `Ebilling__Enabled` verified earlier. |
| 5 | invoice-firm-notice Action + Binding | DONE-ELSEWHERE (note 131). |
| 6 | BFF | DONE-ELSEWHERE (4ade5f9186). |
| 7 | SPA deploy | PARTLY DONE: portal runs master 1d1f0c481e. Confirm it contains 134 and 135. |
| 8 | Route smoke | REMAINS (firm user + another firm's user). |
| 9 | Firm end-to-end (outcome, report, guidelines, feed, emails, notification) | PARTLY DONE: checklist O open; M2 waits for 112. PDF parts OBSOLETE. |
| 10 | 134/135 ui-tests | REMAINS. |
| 11–13 | Evidence, index, deviations | REMAINS. |

**Owner gates:** 112 done → spa-r4 portal deploy only if the build lacks 134/135 → owner's checklist O run.

## Task 153 — Deploy WP6

Blocked by 136. `notes/153-wp6-deploy.md` already holds the AP mailbox and first Email-to-AP test; write the evidence as a new section there.

| # | Step | Status |
|---|---|---|
| 1 | Preconditions | REMAINS (136). |
| 2 | `Deploy-AllIndexes.ps1` invoices-index (`-DryRun`, real, `-VerifyOnly`) | REMAINS. Live write to the shared search service. |
| 3 | App settings | Output-container setting OBSOLETE. |
| 4 | BFF | DONE-ELSEWHERE. The child-record-creator schema precondition is moot. |
| 5 | Export UI (ApExport page, ribbons, views, `sprk_invoicefiles`) | DONE-ELSEWHERE (2026-11-03; 2026-12-04). Verify grid config rows only. |
| 6 | Source sync | PARTLY DONE: ribbons and `sprk_invoicefiles` in source; export-page sitemap entry missing. |
| 7 | Route smoke 401 / finance 200 / non-finance 403 | PARTLY DONE (2026-11-03 hand tests). |
| 8 | Export batch + Mark Paid | PARTLY DONE (batch ran 2026-11-03; files now in the file store). |
| 9 | NFR-03 search within 5 minutes | REMAINS (needs step 2). |
| 10–13 | ui-tests, evidence, index, deviations | REMAINS. |

**Owner gates:** 136 done → index deploy go (`-DryRun` first) → sitemap import (PlanOnly + uac-r2 access check) → end-to-end export and Mark Paid.

## Work that can start before the gates

These are source-only and need no live write:

1. SpaarkeMaster source: Invoice Review and export-page sitemap entries, the `sprk_recordprocedures` component, the 105 security config. Then `Import-SolutionScoped.ps1 -PlanOnly`.
2. POML corrections for 112/136/153 (deploy owners, retired setting, cancelled 133, SPA-r3 → spa-r4).
3. Read-backs: dev `Ebilling__Enabled`; whether the portal build contains 134/135; the Invoice Review page build date.
