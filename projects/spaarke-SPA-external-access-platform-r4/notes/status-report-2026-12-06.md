# External Access R4: status report and completion plan (2026-12-06)

> This is the plan for finishing R4's follow-up work. It is dated and is not rewritten: the next report gets its own file. Live state is in `current-task.md`; issue detail is in `notes/defer-issues.md`.

## 1. Where R4 stands

- **Project.** Archived on 2026-12-02 (wrap-up PR #3579). On 2026-12-03 the owner ruled that every open issue is **fixed, not deferred**. Work since then has been owner-directed follow-ups, with no POMLs.
- **Dev environment.** Everything R4 has merged is live on dev.
  - BFF: candidate 64 (`4ade5f9186`), uac-r2 GATE PASS on 2026-12-06.
  - SPA: `1d1f0c481e`, from tag `external-spa-dev-1d1f0c481e`. The rollback tag is `external-spa-dev-rollback-f610f1e252`.
  - Since that SPA build, master has changed the SPA in two ways: a test-only change (#3787), and the shared wizard success screen from #3671 (intake wizards).
- **Retests that passed.** D-57 (#3734): the owner reported a pass as Tony Howe on 2026-12-06 (the request documents show, open and download). **Confirmed by uac-r2 at 18:57:01Z:** "2 of 2 own service request(s)" admitted; 5 rows shown, as the owner saw; no 5xx.
- **Portal slowness (owner, 2026-12-06): no R4 regression.**
  - uac-r2 measured the session at 18:30–19:05Z: notifications 2.0 s (post-#2845 baseline ≈ 2.7 s), `/me` 2.2 s, module fetch 0.93 s.
  - The cost is in BFF access resolution, which repeats reads within one request. uac-r2 owns it as #3811.
  - D-57's two request reads take under 100 ms each. D-55 (#3713) and the no-preview download (#3733) passed in earlier rounds.

### Closed since the owner triage of 2026-12-03

| Item | Closed by |
|---|---|
| D-41 #3159, D-54 #3576 (per-record `/me` flags: invite, issued grants, submit invoice) | spa-r4, PR #3630 (live) |
| D-4, D-5, D-7, D-8, D-29, D-30, D-42, D-48 | spa-r4, PRs #3599, #3603, #3604, #3605, #3621 (live) |
| D-55 #3713, no-preview download | spa-r4, PRs #3720, #3733 (live) |
| D-57 #3734, request documents in the Documents tab | spa-r4, PR #3743 (live, retest passed) |
| #2534 (auth doc, R3 ISS-031) | spa-r4 (closed) |
| D-52 #3433, D-40 #3154, D-46 #3313, D-2 #2687, D-3 #2688 | unified-access-control-r2 (closed) |
| D-16, D-26, D-31, D-35, D-36, D-37 (shared DataGrid) | code-reuse-r1, PRs #3612, #3627 (closed) |
| D-1 #2686 | field-mapping-r1 (closed) |
| D-14 #2809 | ontology-platform-r1 (closed) |
| D-51 #3426 | customer-provisioning-r1, PR #3598 (closed; reaches a stamp only with an L2 Worker deploy) |

## 2. Open work owned by R4 (6 issues)

| # | Item | What is left | Who acts | Next step |
|---|---|---|---|---|
| 1 | **D-58 #3744**: a request's Documents section can offer Delete that answers 403 | The request documents list's `canDelete` must apply the delete route's own check: Read on every parent, not only the request. uac-r2 said it belongs with D-52 #3433, which uac-r2 closed with #3606 without covering this list. | spa-r4 implements; uac-r2 gates; BFF deploy via uac-r2 | **Started** (uac-r2 confirmed spa-r4 owns it) |
| 2 | **D-56 #3719**: flaky `OutsideCounselDashboard.truncated` test. **DONE 2026-12-06: PR #3815 merged (713b442d4e).** | State leaks between cases (no `afterEach(cleanup)`; the mocks are only partly reset). Test-only. | spa-r4 | Fix now |
| 3 | **D-25 #2960**: move the record Invoices section, Events list and invoice Files onto the shared DataGrid | Unblocked: code-reuse-r1's DataGrid PRs merged on 2026-12-03/04. Each list needs a grid configuration, an apply script, BFF id admission, and the SPA switched to `rowSource`/`rowActions`, as D-27/task 023 did for Documents. | spa-r4; uac-r2 gates the BFF id admission; the owner approves applying the grid configurations on dev | Start now (about 2 days) |
| 3b | **D-59 #3813** (new 2026-12-06): every list tab takes about 3 s | spa-r4 measured it in the browser as Tony Howe. Three BFF calls (grid configuration → metadata → fetch, about 1 s each) run in series on every visit, and nothing is cached on the client. The fix is a session cache for configuration and metadata in the SPA's grid client: a revisit drops to about 1 s. Parallelizing inside the shared DataGrid is a later shared-lib change. The per-call server cost is uac-r2's #3811. | spa-r4; SPA deploy on the owner's go | **Started** |
| 4 | **D-38 #3149**: three low-priority live browser checks. **Check 1 PASSED 2026-12-06** (spa-r4, simulated in the browser pane): with every grid-settings storage read and write throwing `SecurityError`, the Matters grid loaded (3 rows), Z-to-A sort worked for the session, and there were no errors. Note: with ALL site data blocked, sign-in itself cannot work (MSAL needs storage), so FR-19 is about the settings store only. | Browser storage blocked (FR-19), a remote image in a message thread (FR-22), Windows contrast theme | **Owner** chooses which to run | Owner action A3 |
| 5 | **#1840** (R3 ISS-008): remove the dead `sprk_communication_send` web resource | First confirm on dev that nothing references it (a read-only query, shown to the owner first). Then remove it from the solution source and from dev. | spa-r4 prepares; **owner** approves the read and the live removal | Owner action A4 |
| 6 | **#1737** (R3 DEF-002): Policy Questions incident alerting | Blocked on #1562 (customer-provisioning-r1, Model 1 mailbox), which waits on the owner's mailbox decision | **Owner** decides #1562; then spa-r4 implements | Owner action A5 |

**Open design question (no issue):** on a document listed only through a service request, the Information section shows empty Project, Matter and Work Assignment rows. The options are to hide them, to show the service request instead, or to leave it as is. Owner action A2.

## 3. R4 items handed to other projects and still open

| Issue | Item | Owner | What R4 needs |
|---|---|---|---|
| #2800 (D-13) | Retire the external to-do BFF routes | uac-r2 | **Unblocked.** spa-r4 confirmed that the live SPA (`1d1f0c481e`) calls none of the 8 to-do routes. uac-r2 deletes them this week, after #1548 and #3789. Nothing for R4 to do. |
| #3153 (D-39) | One entitlement code gates five record tabs | uac-r2 | Not started; ETA next week. uac-r2 sends the per-tab entitlement shape in `/me` first. **spa-r4 does not start the SPA side before then.** |
| #2854 (D-19) | Assignee picker omits workforce contacts with standing access | uac-r2 | Fails closed. No R4 action. |
| #2270, #2278 | Foreign-environment contacts / backfill of the contact owner BU | uac-r2 | Provisioning and data side. No R4 action. |
| #3264 (D-43) | Sign-in answers 403 on a Dataverse exception | uac-r2 | uac-r2's next round. It answers 503 `sdap.access.deny.contact_lookup_failed`, an existing binder code, so the SPA's retry already covers it. No SPA change. |
| #3265, #3315 (D-44, D-47) | Identifier logging | uac-r2 | Log-only. No R4 action. |
| #2860 (D-20) | `QueryAsync` turns a malformed 2xx into an empty list | uac-r2 | Audit in uac-r2's next round. No R4 action. |

## 4. Requests from other projects that need R4

| From | Request | State |
|---|---|---|
| ebilling-r1 | Deploy the portal so section AH (Submit invoice list, "can submit") can be tested | Not needed: #3630 has been live since SPA `1d1f0c481e`. The owner chooses whether to deploy master anyway (A1). |
| word-add-in-r1 | Task 158 backfill files inbound email documents onto records, so external users would see them in record lists and, through `sprk_relatedservicerequest`, in the Documents tab | spa-r4 named what the dry-run report must show. The **owner's OK** is given in the spa-r4 session after the dry run (A6); uac-r2 OKs access separately. |

## 5. Plan to complete

| Step | Work | Depends on | Done when |
|---|---|---|---|
| 1 | D-56 test fix | none | PR merged; the file passes 5 runs in a row |
| 2 | D-58 per-row `canDelete` on the request documents list | uac-r2 confirms spa-r4 owns it | uac-r2 gate PASS; merged; live on dev via uac-r2; owner retest |
| 3 | D-25 shared grid for Invoices, Events and invoice Files | none for code; the owner's OK to apply the configurations on dev | merged; configurations applied on dev; SPA deployed; owner retest |
| 4 | #1840 dead web resource | owner OKs the read (A4) | reference check shown; removal PR merged; removed from dev on the owner's go |
| 5 | D-39 SPA tab gating | uac-r2's shape | merged and live |
| 6 | #1737 incident alerting | #1562 (owner's mailbox decision) | merged and live |
| 7 | D-38 browser checks | owner's choice (A3) | the chosen checks run and the results are recorded |
| 8 | Close-out | steps 1–7 | every R4-labelled issue is closed; final notes PR merged |

Each code step follows the standing rules: must-fire and must-not-fire tests, an adversarial review per change set, the owner's "merge when green", BFF deploys only through uac-r2 with the owner's go per SHA, and SPA deploys only from a tag with the owner's go and a rollback tag.

## 6. Owner action list

| # | Decide or do | Options | Recommendation |
|---|---|---|---|
| A1 | Portal deploy from master `d1ebd55e17` (adds only #3671's intake success screen and a test change) | skip / deploy now | Skip; it goes out with the next R4 SPA change |
| A2 | Information section of a request-only document: empty Project, Matter and WA rows | hide the empty rows / show the service request / leave as is | Show the service request (and hide the empty rows) |
| A3 | D-38 browser checks: check 1 is done (passed). Decide on 2 and 3 | (1) storage blocked: Chrome site-data block, or a simulation in the pane; (2) send one internal email with a remote image into a portal thread; (3) Windows contrast theme on | Run (1) as a simulation, which spa-r4 can do itself; close (2) and (3) as covered by unit tests, or run them when convenient |
| A4 | #1840: allow a read-only dev query for references to `sprk_communication_send`, then its removal | yes / no | Yes |
| A5 | #1562 Model 1 mailbox decision (provisioning-r1); unblocks #1737 | decide in the provisioning-r1 session | Decide when convenient; it is the only blocker for #1737 |
| A6 | word-add-in-r1 backfill: OK after the dry-run report | OK / hold | Decide on the report; spa-r4 will summarise what external users would see |
| A7 | **Done 2026-12-06 (merged bdf344060b).** Merge notes PR #3745 (D-57 live, retest passed, this report) | merge / hold | Merge (docs only) |
| A8 | **Done 2026-12-06** (uac-r2 confirmed at 18:57:01Z). **D-57 telemetry check.** uac-r2's logs show no Documents-tab fetch after 17:20Z, and the earlier fetches (16:21–16:22Z) found "0 of 0 own service requests". As Tony Howe, hard-refresh (Ctrl+F5) the workspace **Documents tab**, then send the UTC minute, the row count, and whether the RQST-0019 documents are listed there (not only inside the request) | do it once | Needed: it confirms D-57 really works in the tab, or shows a bug |

## 6b. Owner decisions on 2026-12-06

- **D-25: Events and invoice Files use option (c).** The shared grid loads its metadata from the BFF metadata route, which serves only module entities. So for these two record-route lists, the SPA host supplies the column definitions. They are typed against the route DTOs and reuse the SPA's existing status and priority labels. No shared-lib or BFF metadata change.
  - Rejected: (a), a BFF metadata route for `sprk_event` / `sprk_storedfile`. It adds surface, and the DTO wire names differ from the Dataverse names.
  - Rejected: (b), a shared-grid option. No consumer outside R4 needs it yet.
  - Possible later improvement: the events route sends the status and priority labels (FormattedValue), so the labels follow Dataverse. That is a uac-r2-reviewed BFF change, not started.
- The record Invoices list is moved and in review (branch `work/spa-r4-d25-shared-grid-lists`).
- **D-25, 2026-12-11: Events moves to full width and keeps every column (replaces the entry below).** The re-check measured the right column at only 295–300 px (1280×720) and 321–326 px (1440×900), so even Event, Status, Due and Delete (345 px) did not fit, and the grid has no column picker to bring hidden columns back. Owner chose to move the Events section below the two record columns, full width, with all eight columns. Rejected: Event, Due and Delete only; keeping Events as the stacked list.
- **Superseded 2026-12-11: D-25: the record Events grid shows fewer default columns.** The Events section sits in the record's right column (about 385 px at 1440×900, 359 px at 1280×720), and the eight columns need about 870 px. By default it shows Event, Status, Due and the Delete action, so nothing needs sideways scrolling. Type, Priority, Assigned to, Description and Added are hidden by default, and stay available where the grid lets a user show them again.
  - Rejected: Events at full width below the two columns (my recommendation), and keeping Events on its old stacked list.
- **D-58 PR #3854:** uac-r2 gate passed with no findings (2026-12-06).

## 7. Work started on 2026-12-06

- D-56 #3719, the flaky test (implementer, branch `work/spa-r4-d56-dashboard-flake`).
- D-58 #3744, the per-row `canDelete` (implementer, branch `work/spa-r4-d58-row-candelete`). uac-r2 confirmed spa-r4 owns it and will gate it.
- D-25 #2960, the shared grid for Invoices, Events and invoice Files (implementer, branch `work/spa-r4-d25-shared-grid-lists`). No live step until the owner's go.
