# Track A results — live checks on dev

> Owner go: "Yes, start Track A" (2026-12-07, this session). Plan: `track-a-test-records.md`. Each created id is written
> here as it is created. No token is recorded.

## Q1 — dev BFF build (2026-12-07 03:55Z)

- Live `Sprk.Bff.Api.dll` ProductVersion `1.0.0+4ade5f9186…` (candidate 64). `healthz` 200, `healthz/dataverse` 200,
  anonymous `/api/me` 401 (`scripts/Test-BffDevDeployReadback.ps1`).
- `29a17262f6` and `0282d91c57` (076c) are ancestors of `4ade5f9186`: the fix is live.

## 1. 076(c) — Family check re-run (read-only, owner token)

Route is `GET /api/v1/records/{table}/{id}/family` (the plan's `/api/records/{id}/family` is wrong).

| # | Result | Evidence |
|---|---|---|
| 1a | **Pass, but slow.** CMRCL-342387 no longer exists on dev (uniform 404; its 2 work assignments remain with a regarding pair to the deleted id). Used two other non-secure matters. PAT-942404 (`d6569222-…`): 200, 56 members, both work assignments listed with numbers (name, number, type, status, modified on present). LITG-153116 (`ea8dad7e-…`): 200, page of 500, `truncated` true. | Times: PAT-942404 9.7–13.3 s; LITG-153116 11.5–25.8 s. p95 today 24.5 s (10 calls). Filed as **DI-061 / #3862** (child tables queried one at a time, 122–145 serial Dataverse calls per read). |
| 1b | **Pass.** Push preview, source PAT-942404: `sprk_document` → 404, `reasonCode` `field_mapping_profile_missing`; `sprk_event` → 200 preview (`totalRecords` 0, warning "None of this profile's rules is set to be pushed", 8 rules skipped as not Manual Refresh). | Window 04:08:27–04:08:29Z. Dependencies of the two push requests: 8 GETs, no write. |
| 1c | **Pass** (testuser1, 04:18–04:20Z; free since uac-r2's AFTER at ~03:45Z). PAT-908068 (secure) → uniform 404 `sdap.access.deny.record_unavailable`; its children WRK-001014 and document `87df221f-…` → the same 404; a made-up id → the same body. PAT-908068 is the top of its own family (owner view: 7 members), so no family testuser1 can open contains it. PAT-942404 as testuser1: 200, 49 members (owner: 56), no row of the secure family. | Bodies identical apart from the correlation id. testuser1 token from its existing az profile; never printed or stored. |
| 1d | **Pass.** `/family` requests over 45 days: 0 5xx. p95: week of 2026-11-02 8.2 s; 2026-11-23 11.7 s (1 call); today 24.5 s. | App Insights `6a76b012-…`, PowerShell. |

Data note (not a product defect): the deleted matter CMRCL-342387 left two work assignments whose regarding pair names a
row that no longer exists (`8a39fc23-…`, `425fa95a-…`). Read-only observation; nothing changed.

## 2. 036 — one create per W3 server path (owner token)

Profiles on dev (read 04:09Z): active from Matter: Event, Work Assignment, Project, Invoice, Report Card; Project to
Matter. Matter to To Do, Analysis and Document exist only as inactive FMSWP live-check profiles, so 2c, 2e and 2f check
owner and stamp only (POML 036). MAT-000113 (`68190578-…`): owner team "Spaarke Business Unit 1"; Assigned-To set:
attorney1, paralegal1, law firm 1, law firm 2, internal; empty: attorney2, paralegal2, external.

| # | Created row (id) | Result |
|---|---|---|
| 2a | `sprk_event` `98f6de66-4c3b-4477-b451-e4636c76f5a0` "TEST fm-trackA 036-event 20261207-041045", 04:10:47Z | **Pass.** 201. Owner = the Matter's team (type team). `createdby` = BFF identity; `sprk_createdbyperson` = caller. All 5 set Assigned-To columns copied; the 3 empty stay empty. `createdon` = `modifiedon` (no later server update). No index column. |
| 2b | none | **Not runnable on this route:** `CreateEventRequest` has no Assigned-To field, so a typed value cannot be sent. Fill-only (caller wins) stays covered by the service tests. |
| 2c-1 | `sprk_todo` `ef50bcdc-d76b-453c-971c-31be10b22af6` "TEST fm-trackA 036-office-todo 20261207-041149" | **Test input error, not a product result.** Sent `regardingEntityType` "sprk_matter"; the route accepts only "Matter", "Project", "Invoice" and ignores anything else by design (word-add-in-r1 task 064, `TodoSourceAccessFilter` remarks). Created unfiled, owned by the root team "Spaarke". Test row left in place. |
| 2c | `sprk_todo` `be10efd7-c976-421d-aa5a-e62d84ee2fec` "TEST fm-trackA 036-office-todo 20261207-041243" | **Pass.** 201. Filed under MAT-000113 (typed lookup and pair). Owner = the Matter's team. Assigned To blank → caller's contact. Access Permission Standard. Stamp and `createdby` as 2a; `createdon` = `modifiedon`. No mapping (no active profile). |
| 2c-2 | `sprk_todo` `4028d9e4-f902-4ccf-9b69-68592b80eaab` "TEST fm-trackA 036-office-todo-assigned 20261207-041306" | **Pass.** Chosen contact (Jane Smith) kept. Owner and filing as 2c. |
| 2d | none (refused) | **Pass** (testuser1, 04:20:31Z). To Do regarding PAT-908068 → 403 `OFFICE_009` `source_record_inaccessible`; regarding a made-up id → the identical body. No row created (read back by name). |
| 2e | `sprk_document` `430c62cc-36ab-4000-b698-472bb1c211b1` "TEST fm-trackA 036-office-doc 20261207-041413.txt" (job `3ed8cea7-f4f1-f111-a5ed-002248359bb2`) | **Pass.** First try sent `entityType` "sprk_matter" → 400 `OFFICE_002` (the route takes "matter"; no row). Retry 202; job Completed at 04:14:15Z. Audit: the create itself carries `sprk_matter`, `ownerid` (the Matter's team), `sprk_createdbyperson` and Access Permission; later updates touch only the file fields (04:14:14), the summary status, the index columns (04:14:18, `sprk_searchindexname` = `spaarke-files-index`, FR-40) and the AI profile. No update touches the association or the owner. No mapping (no active profile). |
| 2f | `sprk_analysis` `8035ed8a-a472-47ae-863d-ee1725b66d70` "TEST fm-trackA 036-analysis 20261207-041515" | **Pass.** 201 at 04:15:16Z. Owner = the Matter's team (via the document); `sprk_createdbyperson` = caller; `sprk_documentid` set; skill "Action-Oriented" associated (`sprk_analysis_skill`). Playbook leg (031 F1) as testuser1: `sprk_analysis` `4c9323cb-7787-40b6-a95d-bb75be0c9f25` "TEST fm-trackA 036-analysis-playbook 20261207-042057", playbook "Document Profile", on PAT-942404's document CA2177917.pdf → 201 (no 500); owner = team "Spaarke Business Unit 1", `sprk_createdbyperson` = Test User 1. |
| 2g | none created | **Pass, from existing rows (read-only).** `TodoGenerationService` runs daily at 21:00Z on dev. Every generated To Do since 2026-11-24 is team-owned ("Spaarke Business Unit 1", or root team "Spaarke" for one standalone row on 2026-12-05); none is owned by the BFF application user. |
| 2h, 2i | none | Not run, as planned (ebilling-r1; no test injection path for inbound mail). |

App Insights 04:08–04:17Z: `POST /api/v1/events/` 201; `/api/office/todo` 201 ×3; `/api/office/save` 202 and the one 400 above; `/api/ai/analysis/create` 201. No 5xx. Exceptions in the window (`TaskCanceledException`, an `OrganizationServiceFault`) were both seen in the prior 24 h. One `GET …/family` ended 499 (caller gave up; consistent with DI-061).

Test rows created by Track A so far (all on dev, all "TEST fm-trackA" names): event `98f6de66-…`; To Dos `ef50bcdc-…`, `be10efd7-…`, `4028d9e4-…`; document `430c62cc-…` (with its SPE file); analysis `8035ed8a-…`; analysis `4c9323cb-…` (testuser1). Removing them needs the owner's OK.

## 3. 053 — first half (go-live unset)

| # | Result |
|---|---|
| 3a | **Pass.** `scripts/Test-NativeCreateSurfaces.ps1 -Verify -EnvironmentUrl https://spaarkedev1.crm.dynamics.com` at ~04:19Z: PASS on 23 tables, exit 0. |
| 3b | **Held, not run.** The pass is forward-only: a row created before `RecordRepair:Pass:GoLive` is never written. Rows created now would be pre-go-live for good and could never show a repair. They are created only after the owner chooses B1 (go-live set first). |
| 3c | **Baseline recorded (read-only).** `sprk_event` `7300ed8f-8fbf-f111-aaaf-0022482913fc`, created 2026-10-03 21:04:38Z, modified 2026-10-13 16:18:10Z, `versionnumber` 29353138, owned by the BFF application user (type user). A pass must leave it unchanged. |
| 3d–3g | Run after go-live; see "053 — second half" below. |

### 053 pre-enable conditions (2026-12-07, after the owner's "take the most efficient technical approach … get this done correctly")

- **8a — pass.** No `SecureRecord__BusinessUnitName` app setting on spaarke-bff-dev, so the default "Secure Record" applies. It resolves to exactly one unit (`d9ec0b6f-80a0-f111-aaac-000d3a99d1d7`, active, parent "Spaarke").
- **Auditing:** organization `isauditenabled` = true. The 052d audit read itself runs only inside a pass run, windowed from go-live. The first run after go-live has nothing to repair (no row is newer than go-live yet), so it exercises the audit read without writing; its report fields (`reportFailures`, audit faults) are read before the 5 rows are created.
- **8b — pass (uac-r2, report-only `Invoke-SecureChildBackfill.ps1 -Verify`).** 1 run, passComplete. 9 secure records and 36 children examined: 36 already correct, 0 would change, 0 refused, 0 failed; needsF3 0; no `owner_left_to_secure_pass` row.
- **Go-live:** uac-r2 sets `RecordRepair__Pass__GoLive` only on the owner's go in its own session, after candidate 65 passes its gate (two restarts). Pending.

### 053 — second half (go-live set, 2026-12-07)

Go-live: `RecordRepair__Pass__GoLive` = `2026-12-07T06:13:58.7743309+00:00`, set by uac-r2 at 06:14:13Z on the owner's go in its own session, after candidate 65 (`b841ac0897`) passed its gate. BFF restarted at 06:14:38Z; `/healthz` 200.

| # | Result |
|---|---|
| First run | **Pass.** 06:15:00Z tick: `not_configured` (see note below). 06:20:00Z run: `ok`, goLive as above, scanned 0, failed 0, `reportFailures` 0, `reportAuditRowsRead` 0, all 19 table retry sets empty. |
| 3b | **Pass.** 06:23:11–13Z, Dataverse Web API as the owner (delegated, not through the BFF): `sprk_event` `27991eaa-06f2-f111-a5eb-7ced8d1afc2e`, `73ff43ab-06f2-f111-a5ed-00224829aef9`, `76ff43ab-06f2-f111-a5ed-00224829aef9`; `sprk_todo` `cb0ff7ac-06f2-f111-a5ed-002248359bb2`, `bd9ab8ad-06f2-f111-a5ed-3833c5eb8024`; named "TEST fm-trackA 053-import-1..5 20261207-0623", filed under MAT-000113 (`sprk_regardingmatter` + the regarding pair). Baseline: owner = the creator (a user), `createdby` = a person, no Assigned-To value. |
| 3d | **Pass, 7 minutes after create.** 06:25Z tick: nothing (rows inside the settle window). 06:30:00Z run: scanned 5, repaired 5, failed 0, `reportFailures` 0. Each row was "repaired (ownerid)" and re-owned to team "Spaarke Business Unit 1" (family root MAT-000113) at 06:30:05–15Z. **Mapping: none, by design.** Every active Matter→Event rule targets an Assigned-To column. Repair never fills one (`ColumnsRepairNeverMaps`, reason `record_repair.mapped_value_assigns_access`, UAC-r2 condition (b) F1-1: a value there grants access). Matter→To Do has no active profile. **Stamp: not applicable.** The rows are filed straight under a core record; `sprk_regardingmatter` was set at create and the stamp topology (`CoreAncestorResolver.StampSourceColumns`) applies only to rows filed under an intermediate. No search-index column was written. |
| 3e | **Pass.** 06:35:00Z run: scanned 5, repaired 0, noOp 5, failed 0. The 5 rows' `versionnumber` and `modifiedon` were unchanged from after the 06:30Z run. |
| 3f | **Pass.** Row 3c `7300ed8f-…` after three passes: `versionnumber` 29353138, `modifiedon` 2026-10-13 16:18:10Z, owner unchanged. |

Note on the 06:15:00Z tick: the job reads go-live from `IConfiguration` on every run (`RecordRepairPassJob.cs:216`). At 06:15:00Z two job hosts ticked on the same instance: one ran and logged `not_configured`, the other logged "tick skipped, another run holds its lease". The new process's `ScheduledJobHost` started at 06:14:34Z, so the run that saw no setting was the old process, still draining after the restart. This is ordinary App Service restart overlap, not a defect. Nothing is missed, because the pass windows from go-live. Sent to uac-r2.

Rows removed: 06:36:02–09Z, Dataverse Web API delete (owner token), each name checked first. Read-back: no "TEST fm-trackA" event or To Do remains.

## 4. 021 — Matter wizard (2026-12-07 14:27–14:43Z)

Profile "Project to Matter (Attorney Matrix)" (`227f3f93-…`): 8 active One-time rules, all `sprk_assigned*`. Dev BFF: candidate 65.

| # | Row | Result |
|---|---|---|
| 4b | `sprk_matter` `d28ab691-ecdb-46fa-8d7f-ed0e7824a577` MAT-000117 "TEST fm-trackA 021-typed" (owner, in the wizard from PRJ-000044's Matters subgrid, 14:27:43Z) | **Pass.** Owner = team "Spaarke" (the caller's business unit team, FR-09); `createdby` = BFF identity; `sprk_createdbyperson` = the caller; number `MAT-000117` (autonumber); `sprk_searchindexname` empty. All 6 Assigned-To values set on PRJ-000044 copied; the 2 empty stay empty; 6 `sprk_assignedaccess` rows. PRJ-000044 was already filed under MAT-000032 and stays there (the wizard's default "Keep it filed"). |
| 4b' | `sprk_matter` `c7605664-0e69-46e1-9610-703b2e37e7bc` MAT-000118 "TEST fm-trackA 021-files" (owner, from PROJ-12345.01, 14:31:36Z) | **Pass** as 4b, mapping from PROJ-12345.01 (4 set values copied; 4 access rows). The project was filed under MAT-000118 (`PATCH child-records/sprk_project/…` 204 at 14:31:37Z; regarding pair and access inheritance written), and its owner moved from team "Spaarke Business Unit 1" to the matter's team "Spaarke" at 14:35:14Z (record-first, Q9). No file was attached: the wizard's file step takes PDF, DOCX and XLSX for AI prefill and uploads them after the create; it does not copy a project's documents. No upload request reached the BFF. |
| 4a + 4c | `sprk_matter` `1c526de2-68a8-4db6-b923-b0e5e5e792e9` MAT-000119 "TEST fm-trackA 021-typed-people 20261207-1443" (session, owner token, the wizard's own call: `POST /api/v1/child-records/sprk_matter?mappingSourceEntity=sprk_project&mappingSourceId=<PRJ-000044>` with attorney 1, paralegal 1 and law firm 1 chosen) | **Pass.** 201 in 9.0 s. Chosen values kept over the mapped ones: attorney 1 = Jessica Broyles (project: Test User 1), paralegal 1 = Ralph Schroeder (project: Eyal Iffergan), law firm 1 = Jones & Smith PC. Attorney 2, paralegal 2, internal and external copied from the project. 7 `sprk_assignedaccess` rows, one per set column. Owner, creator and number as 4b (MAT-000119). Run through the API because the wizard's Enter Info step on dev shows no attorney, paralegal or law firm field (the service still sends them when set, `matterService.ts:240-249`). |
| 4d | none yet | Needs a PDF or DOCX attached in the wizard's first step (the browser pane cannot upload a file). |

| 4d | `sprk_matter` `10f0849a-25ab-474a-af9a-43d8b07d6701` MAT-000120 "Brightwater and Acme Mutual NDA" (owner, in the wizard, 17:07:39Z, 2 files attached, "Send Notification Email" chosen) | **Pass.** Documents `297d270a-…` exhibit12.pdf and `868e92f4-…` Brightwater Mutual NDA W5 Claude.docx filed under the matter, owned by the matter's team, `sprk_searchindexname` = `spaarke-files-index` set by the server after indexing. Notification email `c13e06c7-…` sent; its `.eml` archived as document `c83e06c7-…`. **Owner finding:** the email step does not list the matter's new documents or offer to attach them. |

**Matter create latency (owner: "goal should be <5 seconds").** MAT-000120's `POST /api/v1/child-records/sprk_matter` took 8,963 ms (MAT-000119: 8,964 ms). Server step log (operation `aa78699043f59d2d66b2d2ce680d8d69`):
- Pre-create, 2,187 ms: Principal 305, TableRules 307, FieldMapping 751, CallerChecks 534, Owner 287. 88 Dataverse calls in all, with repeats: `EntityDefinitions(sprk_matter)` read 4 times, `sprk_mattertype_ref` / `sprk_practicearea_ref` metadata 3 times each, `RetrievePrincipalAccess` 10 times (4 answered 400), `RetrieveUserSetOfPrivileges` 6 times, each lookup row read twice.
- Create (one app-only write), 314 ms.
- PostCreate, 6,378 ms. The inline maker grant (`[ASSIGNED-ACCESS] Inline … 1 of 5 assigned subjects`) is a single `GrantAccess` of **3,757 ms**, plus about 1 s of reads and two `sprk_assignedaccesses` POSTs. Then two Service Bus sends, each building a new sender and AMQP link (about 300 ms each).
- The rest of the wizard run (17:07:37–17:08:27Z): 2 uploads plus 2 document creates about 12 s, 2 indexing calls about 8 s, `POST /api/communications/send` 19.2 s.

Observation (UI): on the Enter Info step, the "PRJ-000044 is filed under MAT-000032. Move it to the new matter?" banner and its two options overlap the "Enter Info" heading at 1440×900.

### Test rows removed (owner: "Yes, delete them", 2026-12-07)

05:23:40–05:24:09Z. Each name was checked before delete. Analyses `8035ed8a-…` and `4c9323cb-…`, event `98f6de66-…` and To Dos `ef50bcdc-…`, `be10efd7-…`, `4028d9e4-…`: Dataverse Web API delete (owner token). Document `430c62cc-…`: `DELETE /api/documents/{id}` through the BFF (200), which removes the SPE file and the row. Read-back: no "TEST fm-trackA" event, To Do, analysis or that document remains. The 5 rows 053 will create after go-live are separate and will be removed the same way.
