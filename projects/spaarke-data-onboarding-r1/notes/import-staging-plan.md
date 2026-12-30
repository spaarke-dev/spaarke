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
| A7 | **Automation inventory, per target environment** (owner, 2026-12-11: creates that set off automation that slows, blocks or times out the import). Read, for each target table on Create and Update:<br>- every registered SDK message processing step, with its publisher, mode (sync or async) and stage, service endpoint and webhook steps included;<br>- classic workflows;<br>- Power Automate cloud flows with a Dataverse trigger;<br>- duplicate detection rules, the audit setting, rollup and calculated columns.<br>Classify each as Microsoft-published (not bypassable), Spaarke, customer, or another ISV. Refuse to start Load until every non-Microsoft item has a recorded disposition: suppressed for the load, deferred to a post-load pass (B7), or measured harmless in the rehearsal. | Spaarke has no plug-ins (ADR-002), but a customer environment can hold flows, workflows, webhooks or another vendor's plug-ins. Each fires per row; synchronous ones slow every request and can time it out. | 034 (preflight) + 080 (runbook) + 066 (rehearsal measures it) | 034 built (slice 9): `environment.automations`; 037 refuses; 066 and 080 open. An item can be deferred or harmless, not suppressed |
| A8 | **Load-time suppression defaults** (from research §10):<br>- `SuppressCallbackRegistrationExpanderJob` on every bulk request, so no cloud flow fires per row; it needs no privilege.<br>- `BypassBusinessLogicExecution` (CustomSync and CustomAsync) only when A7 finds non-Microsoft custom logic. It needs `prvBypassCustomBusinessLogic`, which the migration role is barred from today (`migration-role-privileges.md`).<br>- Audit decided per table, preferring the organisation-level switch for a pre-go-live window. | Suppressing flows costs nothing and removes the largest per-row trigger. The bypass privilege is a security decision. | 014 (writer sends the flow suppression), 021 (role), uac-r2 + owner | **APPROVED 2026-12-11**. Flow suppression: built in the bulk writer with 034 slice 9; every later pass sends it too and is a line of `LoadWriters`. The bypass: not built |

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
| B8 | **Documents that come from an email or a message.** Marked by any email column, a source or document type the schema names Email or Message, any relationship type, or a named communication (`EmailDocumentLinkCheck`, 015 slice 4d-3). Who may see one depends on its communication, which no source row may name. | **Email document stage:** the communications load first, in an earlier chunk; the communication column gets its own supplier rule; the communication counts among the document's parents. Until it exists, preflight counts these documents and tells the planner, and the load leaves them out and lists them. | shape to uac-r2 before 4f; 034 and 037 report them | **GAP, PRIORITY** (uac-r2, 2026-12-23: filed emails are common in exports of document systems, so most customers need it) |
| B9 | **Documents under another document** (`sprk_parentdocument`), such as attachments | With B8, parents before children. Left out and listed until then. | with B8 | **GAP** |

**Field mappings (D-ON-27, 2026-12-24):** the load fills them in its one write. A row that a stage above loads gets them in that stage. Verify (061) checks every row of the batch, and nothing is released while a mapped field that could be filled is missing (015-slice-4d4-design.md §0a, rule 10). Mapping a project when it is re-filed (B2) needs its own design to uac-r2. The B6 access jobs run after the last stage that can change the people assigned to a matter or project.

An `.eml` or `.msg` file with none of B8's marks loads as an ordinary document, as a hand upload does (uac-r2 ruling, 2026-12-23).

**Load order (uac-r2, 2026-12-22):** parents load before children, in separate chunks, because a row is judged against its parent as stored before the chunk. After a re-file of a parent, the reconciliation job restamps its children.

## C. Gates that must not become dead ends

| # | Gate | Today | Proposal | Owner task |
|---|---|---|---|---|
| C1 | §6 check-only reconcile in Verify finds a correction | The batch fails | The batch goes to a Correction (task 038) with the reconcile's diff as input, instead of a terminal fail. Release stays blocked until the reconcile is clean. | 061 / 038 |
| C2 | Owner route unavailable (5xx) | The row fails | Retry with backoff in the job, then park the batch resumable (task 014 ledger). Never a partial release. | 037 |
| C3 | Four-eyes approval; pre-column batches get 409 STAGER_UNKNOWN | The approval refuses | Documented in the runbook (080); a backfill needs its own OK | 036 / 080 |

## D. uac-r2 conditions (2026-12-11; binding; the diffs go to uac-r2, two review passes for D1 and D3)

**D1. Staged BFF passes (B1, B2, B4).**
- **No new HTTP route.** Prefer an ADR-004 `IJobHandler` (a Service Bus message carrying the batch id). If a route is unavoidable: an app-only token with a dedicated app role checked by a named policy (it must pass `RouteAuthorizationGuardTests`), plus an ArchTest pinning the one caller.
- **The message carries ONLY the batch id and row keys.** The BFF reads row content from the server-owned staging store of a Released batch it recorded, never column values from the message.
- **Principal:** a new `RecordCreationPrincipal.ForImport(batchId, approverSystemUserId)`, not `ForSystem()`. It applies the FULL caller-path refusals: server-owned, autonumber, creator, and `RefuseAppOnlyWrite`'s access, owner and creator sets. It closes #4107 for this principal; cite #4107 in the PR.
- **Ownership and re-files:** ownership through `RecordOwnershipResolver`; re-files through `OwnedChildWrite.RefileAsync` unchanged, so secure-root inheritance, the floor and the intersection rules all run.
- **Idempotency and audit:** each write is idempotent by (batch, source system, source id) and audited with the batch id.
- **Cloud flows:** a pass that writes loaded rows sends `WriteRequestParameters.SuppressFlows` on every write and is a line of `LoadWriters.All` in the same change. `LoadWriterCensusTests` does not see a pass outside an onboarding namespace, so it is extended to that pass too.

**D2. Unfiled legacy communications (B3).** Ownership is team ownership (D-11), never user ownership.
- `sprk_createdbyperson` = the mapped legacy creator.
- The owner = that creator's BU team, through the resolver's existing creator-BU rule. The creator is a requester input (`RecordRequester`), never an owner override.
- An unmapped creator, an external creator, or one whose BU can't be resolved → the batch fallback team (A2), flagged, never guessed.
- A communication with a parent goes through the normal path, not B3.

**D3. `prvBypassCustomBusinessLogic` (A8): accepted as a time-boxed grant.**
- Only on the import app user's migration role; never a human principal or the BFF app user.
- Added at the start of the load window and removed at the end, with a read-back each time, recorded in the run log.
- Only when A7 finds non-Microsoft custom logic on a table the load writes; that logic is listed in the run log.
- `SuppressCallbackRegistrationExpanderJob` everywhere.
- The runbook says the bypass also skips any customer-side ISV logic, which the customer's admin must accept.

**D4. Access-alignment preflight (A1), additions.**
- **Depth:** no Global. The migration role stays within the customer's child-BU tree (Deep at most), and the import user's BU is that child BU, so it never reaches the Secure Record BU (NFR-05). A lookup target owned in the Secure BU → that row is staged to the D1 pass.
- **Negative proofs:** the import user is not in the Secure Record BU and not in any Secure Record Owners team. The role holds no Share and no Delete on any table, and no privilege on the access tables (grants, No Access, external record access). **Assign (corrected by uac-r2 2026-12-11):** only on the user- or team-owned tables the bulk path writes, at the same depth as Create (Deep at most). A Create that sets `ownerid` to a team needs `prvAssign`, and the new owner needs Read. Never Assign on a table the import doesn't write, or on the access tables.
- **Exact set:** the role's privileges EQUAL the descriptor-derived set (including Assign on the written owner tables), plus the D3 bypass only when gated. Any extra privilege refuses (pattern H7b S31).
- **Teardown:** after the load, the migration role is removed from the user (or the user disabled), with a read-back.
- **Owner-team Read:** for every team the owner route can pick for a table (BU default teams and the A2 fallback team), prove the team holds a role with Read on that table.
- **DEV proof, once, in task 034's dry run:** a create with a team owner is refused without Assign and succeeds with it. Record counts and codes only (no ids), then delete the test rows. It is a live DEV action and needs the owner's OK when it runs.

## Post-load reconcile capacity (uac-r2 measurement, DEV, 2026-12-22)

A load test wrote 53,600 `sprk_event` rows. The External-team pass of the share job (`ExternalTeamShareSynchronizer.ListModifiedSinceAsync`) reads at most 500 changed rows per table every 2 minutes, oldest first, with no filter for bulk-written rows: about 15,000 rows an hour per table. It stayed at that limit for 24 runs (about 46 minutes). While it drains, a real change in the same table waits its turn for its external-access update. The access-permission reconcile job has a separate limit of 500 writes per run.

**Against our targets:** NFR-01 loads Mid (2.4 to 2.8 million rows) in 8 hours or less. A single table of 1 million rows would take about 67 hours to drain at 15,000 an hour. The per-table split is not measured, so this is arithmetic, not a forecast. Reported to uac-r2 as too slow for Mid.

Required before slice 4f and any customer load:
1. The pacing trial (with the access-permission job) measures this list per table and states how long a real change would wait.
2. Either the load rate stays below what the pass drains, or the import runs before the customer's outside users are switched on.
3. Runbook: the import is not finished until the pass reports fewer than 500 rows for every imported table.
