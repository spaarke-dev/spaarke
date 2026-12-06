# eBilling R1 — status report, 2026-12-06

> Purpose: the working baseline for finishing R1 and for defining the next project (eBilling R2).
> Update by writing a new dated report (`status-report-YYYY-MM-DD.md`), not by editing this one.
> Sources: `tasks/TASK-INDEX.md`, `notes/defer-issues.md`, open GitHub issues labelled `ebilling-r1`, `current-task.md`.

## 1. Summary

- **192 of 204 tasks are done; 2 were cancelled by owner decision; 10 remain.**
- The invoice loop is built and merged to master, and most of it runs on dev.
- What remains is the last three deploy waves (WP4, WP5 and WP6 records and rollouts), end-to-end and accuracy evaluation, UAT with the owner, and wrap-up.
- Dev on this date:
  - **BFF:** `4ade5f9186` (master `1d8f6e0a59`), passed uac-r2's gate.
  - **External portal:** master `1d1f0c481e`.
  - **Console:** deploys itself on each master push.

## 2. What R1 was meant to deliver

One complete outside-counsel invoice loop:

1. **Intake:** a firm submits a PDF invoice in the external portal, or a staff member creates one internally.
2. **Extraction:** AI reads the invoice (Azure Content Understanding).
3. **Coding:** an AI Action assigns UTBMS codes.
4. **Rule checks:** the invoice is checked against published billing rules (11 rule types, on the rules system shared with ontology-r1), including one rule type that can reject.
5. **Invoice Review page:** line decisions, corrections, adjustments, approval, and Reject / Return / Override.
6. **Firm feedback:** invoice detail and the Billing Guidelines view in the portal, an AI-drafted notice, and notifications.
7. **AP export:** export to Sent to AP, then Paid, plus an invoice index.

Finance attachment classification also moves to Action + Binding. Scope and binding rules: `spec.md` (authoritative), `CLAUDE.md` §1–2.

## 3. What is built

### Merged to master and on dev

- **Schema:** invoice, invoice line (on `sprk_billingevent`), submission, timekeeper, codes, approver roles, settings, corrections, and the Finance file store (Azure Blob, EB-D-148).
- **Rules:**
  - the 11 billing rule types on the shared Signals system;
  - the Reject consequence and its confidence gate;
  - the Rule Review page and menu (task 079, plan A).
- **Submission:**
  - firm submission in the external portal (owner check Q passed 2026-11-24);
  - the Create Invoice wizard (Console and record-form launch);
  - submission from email.
- **AI:** extraction and UTBMS coding through `IInvoiceAi` and `IActionRunner`; the AI firm notice (`INVOICE-FIRM-NOTICE`).
- **Invoice Review:**
  - the page and the Console modal with next/previous browsing (task 195);
  - line decisions, corrections recorded as data (D-64), adjustments, approval, Reject / Return / Override;
  - Decision Records.
- **Firm feedback:** invoice outcome, printable on-screen report, Billing Guidelines view, notifications (task 132).
- **AP export, Mark Paid and the eligible-approver refresh job.**
- **Recent (2026-12-03/04):**
  - #3631: Retry on the wizard's record list.
  - #3632: the firm-records picker checks each record type against the workforce role.
  - #3630: the portal's per-record "can submit invoice" flag.

### Merged to master, not yet rolled out on dev

- **Procedures on a matter, project or work assignment** (tasks 084, 084a–084h). The page `sprk_recordprocedures` exists on dev (created 2026-12-04, unreferenced). Placing it on forms, the role privileges and the access check belong to task 112.
- **Invoice form Files section** (151e). The page `sprk_invoicefiles` exists on dev (unreferenced). The form import belongs to task 153.

### Cancelled by owner decision

- **133**, the adjustment report as a PDF (EB-D-254). It was replaced by the printable on-screen report and the findings table in the notice email.
- **087**, a secure business-unit snapshot writer (EB-D-148).

## 4. Remaining R1 tasks (10)

| Task | What | State | Waiting on |
|---|---|---|---|
| 079 | Deploy WP3 | In progress: dev writes and source sync done | Owner: step 9 (signed-in check), steps 10–11 (a signed-in billing admin creates a Procedure; no admin screen exists), step 12 (UI tests) |
| 161 | Calibration report | In progress: harness, offline baseline and report done | Owner OK for live runs S1/S2; scoring is a Python script this session does not run |
| 112 | Deploy WP4 (Invoice Review, Create Invoice, first Record Procedures rollout) | Not started; much of the code is already on dev | Owner go; role privileges (084f) need the owner's typed OK and uac-r2 notices |
| 136 | Deploy WP5 (firm feedback, notices, notifications) | Not started as a task; most WP5 code is already on dev | Evidence, route checks, source sync |
| 153 | Deploy WP6 (AP export, invoice index, Files section) | Not started | Form import with the Files section; index verify; export checks |
| 160 | End-to-end and Action seam tests | Not started | Nothing; agent work |
| 162 | Accuracy and performance evaluation; tuning | Not started | 161 live runs; owner decision on DEF-051 |
| 163 | UAT and dev rollout | Not started | All of the above; the owner runs UAT |
| 121 | Procedure-table role grants | Blocked | uac-r2 task 191 |
| 190 | Wrap-up | Not started | Last |

## 5. Delivered, closing after the owner's checks

| Issue | What | Checklist |
|---|---|---|
| #3124 | Invoice Review next/previous in the dialog (DEF-070) | AA |
| #3363 | Create Invoice: project record list failed (ISS-060) | AC |
| #3364 | Create Invoice: side-pane lookup, added firm becomes Billing firm (DEF-073) | AC |
| #3336 | Add a law firm inside Create Invoice (DEF-072) | AC |
| #3367 | Invoice Review layout like a standard record (DEF-074) | AD |
| #3365 | Create Invoice: two title bars from a record form (ISS-061) | AE |
| #3366 | Create Invoice: close the wizard while it processes (ISS-062) | AE |

Also ready on dev: AF (right pane), AG (firm step wording), AH (portal record list and the "can submit" flag).

## 6. Open owner decisions

- **K1:** does filling a record's second law-firm slot also make that firm the Billing firm?
- **K2:** backfill the Billing firm on records that have none?
- **ISS-028 (#2879):** mark correction rows writer-only in the record table rules, or keep them as they are and guard them?
- **DEF-051 (#2547):** dates read day-for-month at high confidence get past the reliability gate. Decide in 162.
- **079 step 10:** a script signed in on the owner's own device, or wait for an admin screen?
- **Held dev writes:**
  - the iss051 code backfill (checklist T);
  - the 117 Apply;
  - the ISS-042 dev apply;
  - a full run of `Deploy-EbillingFormsViews.ps1` (DEF-046).
- **ACME demo with eBilling on:** the ordered steps are with provisioning-r1; each live step needs the owner's OK there.

## 7. Deferred to the next round (`next-round`)

| Item | Issue |
|---|---|
| Submission: other file types, supporting files, several invoices (owner E2E feedback; DEF-067 in notes) | #2770 |
| Uploaded invoices are not indexed (DEF-047) | #2351 |
| No writer fills the firm reason shown to partners (DEF-060) | #2637 |
| Only the billing recorder writes billing action codes to the Decision Record (DEF-058) | #2634 |
| Record-scoped billing rule sets (ISS-039) | #2897 |
| Procedure assign and dry-run routes: one answer for a named firm (ISS-019) | #2782 |
| External callers: rows more than 5 links deep are withheld (DEF-067) | #2667 |
| No operator path re-runs Set firm rules (DEF-054) | #2601 |
| Orphaned email after a from-email re-attempt race (DEF-050) | #2390 |
| Commit gate and undo keyed to the submission's own file ids (DEF-049) | #2373 |
| Field-secure the submission's document column (DEF-048) | #2372 |
| A line-decision repeat cannot finish its Decision Record after the invoice leaves In Review (DEF-056) | #2614 |
| AddedFee "not allowed" and "after N days" need fee kind and due date from extraction (DEF-032; ebilling-r2) | in notes |

## 8. Open issues outside R1's own build

| Issue | What | Owner |
|---|---|---|
| #1957 | Invoice status can change outside the lifecycle service (standard Activate / Deactivate) | eBilling |
| #1923 | Spend snapshot ignores cost type and approved amounts (DEF-004) | eBilling / ontology-r1 |
| #2641 | Dormant spend snapshot job sums billing events without the approve-record rule (DEF-062) | eBilling |
| #2454 | Sweep for invoices left Approved without a Decision Record (103 known limit) | eBilling |
| #1929 | UTBMS 2013 revised code lists not seeded (DEF-005) | eBilling |
| #1920 | Attachment-classification job is never queued | AI platform / Finance |
| #2011 | Actions cannot run on gpt-5.4-mini at low reasoning effort (DEF-020) | AI platform |
| #1986, #1987 | Binding mirror out of date; `/healthz/catalog` unhealthy on dev | AI platform |
| #2010 | SpaarkeMaster contact key unmapped (DEF-019) | identity work |
| #2651 | Readers field-security profile on business units created later (DEF-066) | uac-r2 / provisioning |
| #2849 | BFF deploy should verify AI Search indexes (ISS-023) | deploy tooling |
| #2901 | Rule set visibility native write hardening (ISS-040): closes with a SpaarkeMaster release | eBilling |
| #2772 | Invoice family regarding pair (ISS-017): option (a) decided | field-mapping-r1 |
| #2644 | Signals: unresolvable Secure Record team | ontology-r1 |
| #2885 | Rule Review test cannot start without a built shared library (ISS-033) | ontology-r1 |
| #1968, #1973, #1975 | Older SPE / guard items, mostly resolved by task 124 and task 026; confirm and close | eBilling |
| #1829 | External SPA create invoice (+New) | invoice intake project |
| #2274 | Refuse app-only writes of rule-set firm-visibility columns (DEF-039) | eBilling, with the first consumer |
| #2375, #2668, #3392 | Smaller items labelled `someday` | various |

Customer-environment hand-offs to provisioning-r1: model deployments and the Content Understanding region (DEF-001); the file store in the customer stamp (DEF-034).

## 9. Out of R1 scope by design (candidates for the next project)

- **R1 exclusions:**
  - invoice-to-record matching and mismatch detection (D-62, D-65);
  - the tuning platform (D-61, D-64; spaarkeai-tuning-and-feedback-r1 consumes our correction records);
  - firm access to guideline documents (D-63, D-66);
  - LEDES intake;
  - mailbox and Outlook channels;
  - multi-portion approval;
  - accruals, tax, VAT, PO, GL and cost centre (fast followers).
- **Planned for e-billing R2:** agreements (`sprk_agreement`) as a fourth core record.
- **Plus:** the next-round items in §7, and #2770 in particular.

## 10. How this report is used

1. **Finish R1:** work the action list (§11) in order; each closed item is recorded in `TASK-INDEX.md` / `defer-issues.md` and the next dated report.
2. **Define R2:** at wrap-up (task 190), §7 and §9, plus whatever UAT files, become the input to the next project's `design.md`.

## 11. Action list to complete R1

Who: **O** = owner, **C** = Claude (this session), **P** = a peer session (uac-r2 deploys the BFF and pages, spa-r4 the portal, provisioning-r1 ACME). Phases 1–3 can run in parallel; phases 4–8 run in order.

### Phase 1 — Close what is delivered (O, then C)

| # | Action | Who | Done when |
|---|---|---|---|
| 1.1 | Run checklist sections AA, AC, AD, AE, AF, AG and AH on dev | O | Each item ticked or a failure noted |
| 1.2 | Close #3124, #3363, #3364, #3336, #3367, #3365, #3366 and their notes entries; file anything that failed | C | Issues closed, `defer-issues.md` in step |

### Phase 2 — Owner decisions (O; one sitting)

| # | Decision | Feeds |
|---|---|---|
| 2.1 | K1 and K2 (Billing firm on the second slot; backfill) | Possible small fix PR |
| 2.2 | ISS-028: correction rows writer-only, or keep and guard | Fix PR or R2 |
| 2.3 | 079 step 10: script on your own sign-in, or wait for an admin screen | Phase 4 |
| 2.4 | Held dev writes: T backfill, 117 Apply, ISS-042 apply, full forms-and-views run (each needs a typed OK here and uac-r2 notices) | Phase 4 |
| 2.5 | 161 live runs S1/S2 OK, and who runs the Python scoring | Phase 5 |

### Phase 3 — Agent work that needs nothing from the owner (C)

| # | Action | Output |
|---|---|---|
| 3.1 | Task 160: coverage matrix of required behaviours against existing tests; add only the missing ones | `notes/160-coverage-matrix.md`, one PR |
| 3.2 | Triage every eBilling-owned issue in §8 into fix in R1, move to R2, or close as resolved. Proposed: fix in R1 #1957 (status changed outside the lifecycle service), #1923 and #2641 (spend counting), #2454 (Approved without a Decision Record sweep). Confirm and close the resolved #1968, #1973, #1975 and ISS-009. Move #1929 to R2 | Triage table for the owner's OK |
| 3.3 | Task 163 first half: UAT script mapping every Success Criterion to a script step or existing evidence | `notes/uat-script.md` |
| 3.4 | Deploy readiness for 112, 136 and 153: what is already on dev, what each still needs, the exact owner gates | One plan note per task |

### Phase 4 — Deploy waves (C plans, P deploys, O gives each go)

| # | Action | Gates |
|---|---|---|
| 4.1 | Finish 079: step 9 signed-in check, steps 10–11 per 2.3, step 12 UI tests | Owner sign-in |
| 4.2 | 112: Record Procedures on the Matter, Project and Work Assignment forms; 084f role privileges; the post-import access check; route smoke; E2E review run | Owner typed OK for the role change; uac-r2 notices; owner go for the import |
| 4.3 | 136: verify WP5 on dev, route checks, source sync, evidence | Owner go for any import |
| 4.4 | 153: Invoice form import with the Files section; invoice index verify; export, Mark Paid and NFR-03 checks | Owner go for the import |

### Phase 5 — Evaluation (C, O)

| # | Action | Gates |
|---|---|---|
| 5.1 | 161 live runs S1/S2 and the calibration report | 2.5 |
| 5.2 | 162: baseline and tuned results per NFR; DEF-051 decision; any missed target gets an owner decision | Owner decisions |

### Phase 6 — UAT (O, C)

| # | Action | Done when |
|---|---|---|
| 6.1 | Owner runs the UAT script; Claude records results and files every issue | `notes/uat-results.md` with sign-off |
| 6.2 | `Ebilling__Enabled` true on dev; flag-off check passes | Recorded in 163's notes |

### Phase 7 — Blocked item

| # | Action | Note |
|---|---|---|
| 7.1 | 121 role grants after uac-r2 191 | If 191 has not landed by UAT, move 121 to R2 (owner decision) |

### Phase 8 — Wrap-up and the next project

| # | Action | Output |
|---|---|---|
| 8.1 | Task 190: test-diet gate, final drift check, archive | Project closed |
| 8.2 | Next project: §7, §9, the triage results from 3.2 and the UAT findings become the input to eBilling R2's `design.md` | `projects/ebilling-r2/design.md` draft |
