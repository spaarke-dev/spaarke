# SC-7 issue checklist (task 090)

> Checked 2026-12-02 against GitHub and `origin/master` (`1f8d474460`). Spec SC-7: each issue is closed only with
> evidence of the shipped behaviour (task, PR/commit, test or E2E record).

## SC-7 issues

| Issue | FR | Task | Evidence | State |
|---|---|---|---|---|
| #2155 | FR-26 | 042 | PR #3203; email-missing screen text; RegistrationPage tests | Closed 2026-11-26 |
| #2192 | FR-25 | 041 | PR #3180; licensed first sign-in opens on the link step; P4 E2E (task 058) | Closed 2026-11-30 |
| #2269 | FR-28 | 043 | PR #3267; binder faults answer a retryable 503, and the SPA retries 3 times (1/2/4 s) then shows a message with Retry | Closed 2026-11-26 |
| #2271 | FR-09 | 002 | PR #2681 (`c53452bb0c`); the delete-lock 409 carries ProblemDetails `status`/`title` (`DocumentOperationsEndpoints.cs`); `tests/integration/regression/Issue2271_DeleteLockedDocumentProblemDetailsTests.cs` | Closed 2026-12-02 (task 090) |
| #2275 | FR-29 | 044 | PR #3311 (`4f9e371445`); `no-mock-identity.test.tsx` `beforeAll` warm-up. Other files' load timeouts: D-29 #2964 | Closed 2026-12-02 (task 090) |
| #2445 | FR-23 → FR-35–37 | 014, 015, 016 (036 superseded) | PRs #2852, #2869, #2872, #2886; owner retest on dev passed 2026-12-02 (`notes/task-016-notes.md`) | Closed 2026-12-02 |
| #2446 | FR-20 | 033 | PR #3048; Money columns sort numerically | Closed 2026-11-30 |
| #2447 | FR-20 | 033 | PR #3048, then #3055 (D-34): export writes the text each cell shows | Closed 2026-11-30 |
| #2449 | FR-27 | 042 | PR #3203; one email rule for the profile form and registration; `tests/integration/regression/Issue2449_RegistrationEmailRuleTests.cs` | Closed 2026-11-26 |
| #2452 | FR-21 | 034 | PR #3033; Messages refresh and new-message indicator; P3 E2E (task 038) | Closed 2026-11-30 |
| #2453 | FR-22 | 035 | PR #3048; message threads (shared sanitizer, no remote images); P3 E2E | Closed 2026-11-30 |
| #2466 | FR-32 | 048 (+ D-49/D-50) | PRs #3333, #3397; phone layout checked at 375px on dev (task 058; D-49/D-50 dev check) | Closed 2026-11-30 |
| #2489 | FR-19 | 032 (+ 038) | PRs #3033, #3113; grid widths/sort saved per browser, Clear all; P3 E2E | Closed 2026-11-30 |
| #2490 | FR-16 | 023a/b/c | PRs #2941, #2971; Documents on the shared DataGrid for every record type; P2 E2E (task 028) | Closed 2026-11-30 |
| #2499 | FR-30 | 045 | PR #3322 (`f0f1e810bd`); fixed log labels, faithful test double, gate reads the stored tenant (ontology agreed, `notes/task-045-notes.md`); `tests/integration/regression/Issue2499_ContactStoreLogLabelTests.cs` | Closed 2026-12-02 (task 090) |
| #2508 | FR-24 | 040 | PR #3160; workforce-contact tabs scoped by grants, hidden with none; P4 E2E | Closed 2026-11-30 |
| #2578 | FR-31 | 046, 047 | Owner-approved acme data fix (task 046); PR #3311 (foreign-environment 403 at Warning with cooldown); 0 acme faults in 13+ h (task 058) | Closed 2026-11-28 |
| #1828 | DEF-003 / FR-14 | 022 | PR #2929; inline PDF/image preview through a revoked blob URL; P2 E2E | Closed 2026-11-30 |
| #2163 | — | — | Closed as a duplicate of #2578 (comment on the issue) | Closed 2026-11-08 (not planned, duplicate) |

No SC-7 issue is open.

## Hand-offs decided in design §7.2 / spec Out of scope

| Issue | Home | State |
|---|---|---|
| #2270 | unified-access-control-r2 (owner chose option (a), 2026-11-10) | Open |
| #2278 | unified-access-control-r2 | Open |
| #1840 | Deferred (owner, 2026-11-08) | Open |
| #1737 | Deferred; blocked on #1562 | Open |
| #2534 | spaarke-auth-system-of-record-r1 | Open |

## Open R4-labelled issues (defer log)

After the archive, these have no active owner unless they move. Proposed homes are listed in
`notes/task-090-notes.md` for the owner to decide; this table records the result.

| Issue | Entry | Area |
|---|---|---|
| #2686 | D-1 | BFF external event create: resolver fields |
| #2687 | D-2 | BFF external event create: Location header |
| #2688 | D-3 | Test gap: documents-list canCreate ceiling |
| #2693 | D-4 | SPA Copy link omits `?customer=` |
| #2699 | D-5 | SPA test files not type-checked |
| #2704 | D-8 | SprkModal child dialog left aria-hidden |
| #2707 | D-7 | SprkModal presets: no focus return |
| #2800 | D-13 | Retire the external to-do BFF routes |
| #2809 | D-14 | Task event-type GUID duplicated in the BFF |
| #2823 | D-16 | Shared DataGrid: silent failed command / bulk delete |
| #2854 | D-19 | Assignee picker omits standing-access workforce contacts |
| #2960 | D-25 | Move more record lists onto the shared grid |
| #2961 | D-26 | Shared grid row actions not named for screen readers |
| #2964 | D-29 | SPA test files time out in a full run |
| #2975 | D-30 | Remaining hand-rolled empty states |
| #3008 | D-31 | DataGrid column minimums cut labels |
| #3046 | D-35 | DataGrid currency defaults to USD |
| #3050 | D-36 | DataGrid OData label annotations (model-driven) |
| #3129 | D-37 | DataGrid export ignores the on-screen sort |
| #3149 | D-38 | Three low-priority browser checks |
| #3153 | D-39 | One entitlement code gates five tabs |
| #3154 | D-40 | Linked licensed user gets no contact grants |
| #3159 | D-41 | Workforce contacts submitting invoices (ebilling decides) |
| #3201 | D-42 | Email-missing screen: no account link for a licensed user |
| #3313 | D-46 | Contact store: thrown read logs full exception text |
| #3331 | D-48 | Local mock mode redirects to sign-in |
| #3426 | D-51 | Provisioning does not seed the Documents grid configuration |
| #3433 | D-52 | Per-row Delete for Dataverse-decided callers |
