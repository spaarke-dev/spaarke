# Import staging plan: no dead-end blockers

> **Status:** APPROVED by the owner 2026-12-11 ("Approve as recommended"): A8 (flows suppressed on every bulk request; the bypass of custom business logic only where A7 finds non-Microsoft logic, with uac-r2 review), B1/B2/B4 (staged BFF passes designed with uac-r2), B3 (unfiled communications owned by the mapped legacy creator; replaces Q-O2 "reject"), A2 (fallback owner team per batch) and C1 (a Verify correction routes to a Correction batch). The gaps below are now work for the named tasks. Owner directives (project CLAUDE.md §3, 2026-12-11):
> - **No dead ends:** no owner, access or trigger blocker may stop the import. Steps may be staged, if they are documented and automated.
> - **Biggest past failure:** misaligned access on lookup tables and when setting families.
>
> **Rule for every task:** a refusal on the bulk path routes the row to a named, automated stage, or it is caught by a preflight before any row is sent. A refusal is never a dead end, never a mid-batch failure, and never a manual workaround. A row the data itself makes invalid goes to the validation report and a Correction batch (task 038); that is data quality, not a blocker.

## A. Preflight (before any row is sent; the batch can't reach Load until each passes)

| # | Check | Why | Owner task | Status |
|---|---|---|---|---|
| A1 | **Lookup and family access alignment.** From the descriptors' lookup columns (task 030), derive the privileges the migration identity needs:<br>- Read and AppendTo on every lookup target, reference and code tables (`*_ref`) included;<br>- Create and Append on every table it writes;<br>- Write for the family-linking second pass (IP `sprk_firstfilingrightid`, `sprk_parentrightid`, and any other self or cyclic lookup).<br>Compare them with the role as granted in Dataverse, and refuse with a list of the missing privileges. | The owner's named past failure. A privilege gap today surfaces mid-batch as a 403 on row N. | 021 (role scripts from the same derivation) + 034 (validate runs the check against the live role) | **GAP:** add to 021 and 034 |
| A2 | Every legacy user and owner is mapped, or a declared fallback owner exists | The owner route (row 5) must decide every row | 035 | **APPROVED 2026-12-11**: fallback owner team per batch; build in 035 |
| A3 | Legacy record numbers in the platform `MAT-`/`PRJ-`/`EVT-` shape: none, or the platform seed has been moved past the legacy maximum | Row 10 (Q-F3) | 034 detects; runbook step (080) moves the seed, with the owner's OK when it is live | partly covered |
| A4 | Alternate keys Active; landing columns present | Upserts by key | 012 (`EntityKeyIndexStatus` check) | covered |
| A5 | Crosswalk coverage signed off | Docket and event types | 054 | covered |
| A6 | Trigger suppression in place (`MigrationGuard`, Don't Monitor, baseline mode) | No signal, notification or gate fires during the load | 016, 041–045 | covered (design) |
| A7 | **Automation inventory, per target environment** (owner, 2026-12-11: creates that set off automation that slows, blocks or times out the import). Read, for each target table on Create and Update:<br>- every registered SDK message processing step, with its publisher, mode (sync or async) and stage, service endpoint and webhook steps included;<br>- classic workflows;<br>- Power Automate cloud flows with a Dataverse trigger;<br>- duplicate detection rules, the audit setting, rollup and calculated columns.<br>Classify each as Microsoft-published (not bypassable), Spaarke, customer, or another ISV. Refuse to start Load until every non-Microsoft item has a recorded disposition: suppressed for the load, deferred to a post-load pass (B7), or measured harmless in the rehearsal. | Spaarke has no plug-ins (ADR-002), but a customer environment can hold flows, workflows, webhooks or another vendor's plug-ins. Each fires per row; synchronous ones slow every request and can time it out. | 034 (preflight) + 080 (runbook) + 066 (rehearsal measures it) | **GAP:** add to 034 / 066 / 080 |
| A8 | **Load-time suppression defaults** (from research §10):<br>- `SuppressCallbackRegistrationExpanderJob` on every bulk request, so no cloud flow fires per row; it needs no privilege.<br>- `BypassBusinessLogicExecution` (CustomSync and CustomAsync) only when A7 finds non-Microsoft custom logic. It needs `prvBypassCustomBusinessLogic`, which the migration role is barred from today (`migration-role-privileges.md`).<br>- Audit decided per table, preferring the organisation-level switch for a pre-go-live window. | Suppressing flows costs nothing and removes the largest per-row trigger. The bypass privilege is a security decision. | 014 (writer sends the flow suppression), 021 (role), uac-r2 + owner | **APPROVED 2026-12-11**; build in 014/021 with uac-r2 |

## B. Staged follow-on passes (rows the bulk path refuses by design)

| # | Refused on the bulk path | Stage that loads them | Owner task | Status |
|---|---|---|---|---|
| B1 | Secure records and their children (row 6, NEW-11, U9; Q-O3) | **Secure pass:** after the bulk load, the job sends these rows through the BFF single path, so the secure-root inheritance runs where it lives | new (037 follow-on), with a uac-r2 review; a BFF batch route is new surface (§11) | **GAP:** needs design, and uac-r2 (#4107 limits new `ForSystem()` callers) |
| B2 | A project filed under a record (NEW-5) | **Re-file pass:** bulk-load the project unfiled, then file it through the BFF re-file path (`OwnedChildWrite.RefileAsync`) | 037 follow-on, with uac-r2 | **GAP** |
| B3 | Unfiled legacy communications (row 15; Q-O2 "reject") | Proposal: the owner route assigns the **mapped legacy creator** (task 035), which keeps "unfiled communication keeps its creator" true. No holding record. | 035 + row 5 route; uac-r2 | **APPROVED 2026-12-11** (replaces Q-O2 reject); build in 035 + row 5 route with uac-r2 |
| B4 | Reparent on a Delta batch Update (U8, §2.7) | **Re-file pass**, as in B2 | 060 + B2 | **GAP** |
| B5 | Family links that need Write (IP first filing, parent right) | **Second pass:** the pinned two-column updater (task 070, uac-r2 ruling), after both ends exist | 070 | designed |
| B7 | Automation suppressed for the load (A7/A8) that the customer still needs once | **Post-load automation pass:** each suppressed item with the disposition "deferred" runs once over the batch's rows, as one batched job rather than N per-row triggers, before Release. | 062 + runbook 080 | **GAP** |
| B6 | Assigned-To access grants (row 12) and membership junctions (row 13) | **Post-load access pass:** the `AssignedAccessMaterializer` batch entry and a membership reconcile trigger, run by the job before Verify | 061 / 062 | **CHECK:** confirm the tasks automate them |

## C. Gates that must not become dead ends

| # | Gate | Today | Proposal | Owner task |
|---|---|---|---|---|
| C1 | §6 check-only reconcile in Verify finds a correction | The batch fails | The batch goes to a Correction (task 038) with the reconcile's diff as input, instead of a terminal fail. Release stays blocked until the reconcile is clean. | 061 / 038 |
| C2 | Owner route unavailable (5xx) | The row fails | Retry with backoff in the job, then park the batch resumable (task 014 ledger). Never a partial release. | 037 |
| C3 | Four-eyes approval; pre-column batches get 409 STAGER_UNKNOWN | The approval refuses | Documented in the runbook (080); a backfill needs its own OK | 036 / 080 |
