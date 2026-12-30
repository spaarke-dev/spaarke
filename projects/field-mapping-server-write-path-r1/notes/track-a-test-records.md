# Track A — test records to create on dev (plan, written before any live write)

> **Date**: 2026-12-07 · **Status**: PLAN ONLY. Nothing has been written. Each check below runs only after this list is read by the owner.
> **Owner go**: "Yes, start Track A" (2026-12-07), for Track A of `notes/status-report-2026-12-06.md` §5. The go covers creating the rows in this file. It does NOT cover writes to existing rows, or setting `RecordRepair:Pass:GoLive` (see 053 and "Open questions").
> **Environment**: dev Dataverse `https://spaarkedev1.crm.dynamics.com`; dev BFF run by uac-r2 (candidate 64, `4ade5f9186`; ReownWritesEnabled and FlaggedOfficeEdit on). No deploys from this session. `testuser1@spaarke.com` usable again (uac-r2 restored it 03:36Z).
> **Naming**: every record is named `TEST fm-trackA <check> <yyyymmdd-hhmm>` (UTC, minute of creation), e.g. `TEST fm-trackA 036-event 20261207-0415`. Where a table has no free-text name column (a file, a number), the prefix goes in the description or file name. The older prefixes `FMSWP-0xx` in the POMLs are superseded by this one for Track A.
> **Parent rule**: `PAT-176903` is Restricted on dev. Where a Matter parent is needed use `MAT-000113` (Standard). Read it first (read-only) and record which Assigned-To fields are set, because a mapping check needs a non-empty source value (see Q3).
> **Order**: 076(c), 036, 053, 021. Stop at the first 5xx, owner mismatch or row visible to someone who cannot read it, and report with the row ids (POML 036 and 076 escalation).

## How the session creates rows

- API calls: scripted HTTP to the dev BFF with one delegated token per resource (the pattern in `notes/task-040-notes.md` "Live checks on dev (2026-11-07)": owner admin account; a second token for `testuser1`). No token is written into notes.
- Read-back: Dataverse Web API GET (or the dataverse MCP `read_query`), read-only. Owner, stamp and mapped columns are read from the new row; the parent is read for comparison.
- Every created id goes into `notes/track-a-results.md` (to be created at run time) as it is created, not at the end.

---

## 1. 076(c) — Family check re-run (API, read-only)

Source: `tasks/076-w7-deploy-and-live-check.poml` step 3 to 5; `notes/task-076-live-check.md`; `notes/decisions.md:988`; `notes/task-040-notes.md` ("Owner browser checks (2026-11-08)", task 076c).

What (c) is: Push Updates with a family that has a child table with NO mapping profile from the source. On 2026-11-08 the whole preview failed with 404 `No field mapping profile found for source entity 'sprk_matter' and target entity 'sprk_document'`. 076c adds the reason code `field_mapping_profile_missing` to that 404; the panel then lists the table as "nothing set up to push" and previews the rest. Fix is on master (`0282d91c57`) and in dev BFF `29a17262f6` (and so in candidate 64, to be confirmed: Q1).

Records to create: **none**. The check is a `push` preview (`POST /api/v1/field-mappings/push`, preview mode, no apply) plus family reads, against existing rows read-only. A preview sends no write (`task-040-notes.md` check (b)). The apply step is NOT run (it would update an existing child row).

| # | Record (table, name) | Parent / source | How | What is checked | Pass criterion |
|---|---|---|---|---|---|
| 1a | none; use CMRCL-342387 (`375fa95a-3060-f111-ab0b-7c1e521b425f`, 2 pair-filed work assignments) | existing, read | `GET /api/records/{id}/family` as owner | Family lists name, number, type, status, modified on (five columns) | 200; both WAs listed with numbers; p95 recorded |
| 1b | none; use a Matter whose family includes a table with no profile from `sprk_matter` (a `sprk_document`, per the 2026-11-08 failure; candidate PAT-477689 or MAT-000113) | existing, read | `POST /api/v1/field-mappings/push` preview, `childIds` of one no-profile child plus one with a profile | The no-profile child: 404 with `reasonCode` `field_mapping_profile_missing`, panel shows "nothing set up to push". The other child previews normally | The whole preview does not fail; the reason code is present; no write request in the BFF log window |
| 1c | none; family of PAT-908068 (secure, `5d46df87-e762-f111-ab0c-000d3a4d8152`) | existing, read | the same family read as `testuser1` (narrower user, no read on PAT-908068) | Secure branch absent: no count, no placeholder, no hint | Zero rows from the secure branch. If one appears, STOP and tell uac-r2 (POML 076 escalation) |
| 1d | App Insights | `/api/records/*/family` since the 14:40Z 2026-10-30 deploy, and for the check window | `az monitor app-insights query` from PowerShell with `--offset` (memory: Git Bash fails) | 5xx count; p95 | 0 5xx; p95 recorded in `notes/task-076-live-check.md` |

The browser half of (c) (tick rows in the Push Updates panel, "Push field updates") is the owner's click; run the preview only, never confirm the apply (writes an existing row). If the owner wants the panel view, he stops at the preview screen.

---

## 2. 036 — one create per W3 server path (API; owner, mapping, I-1 stamp)

Source: `tasks/036-w3-server-paths-deploy-and-live-check.poml` steps 3 to 7 (its deploy and publish-size steps are already done by other means: the dev BFF is uac-r2's and the paths are live since candidates 46 to 64; no deploy here); `notes/decisions.md` 2026-11-06 "W3 direction" (line 871) and 2026-11-07; `notes/task-030-notes.md` §5; `notes/task-031-notes.md`; `notes/task-034-notes.md`.

Checked on every created row: (1) `ownerid` is a team, not the caller and not the BFF application user; the team is the one the resolver gives for the parent (record-first; a Matter's team, Secure rows the secure team); (2) the I-1 stamp columns are set at create (`createdon` equals the stamp write, no later update by the server); (3) `sprk_createdbyperson` is the caller's person; (4) mapped columns equal the parent's, only where an ACTIVE profile exists for that pair; (5) no index column written by the server (`sprk_searchindexname` empty at create; for a document it is named by the indexer afterwards, FR-40); (6) `createdby` = the BFF application user (not the person).

| # | Record to create (table, name) | Parent / mapping source | How created | What is checked | Pass criterion |
|---|---|---|---|---|---|
| 2a | `sprk_event` `TEST fm-trackA 036-event <t>` | MAT-000113; profile "Matter to Event (Attorney Matrix)" (8 Copy rules; dev 2026-11-30) | `POST /api/v1/events` as owner (FR-19, `EventEndpoints.cs:128`) | Checks 1 to 6; response shape unchanged; typed owner refusal not hit | 201; owner team; stamp; the Matter's set Assigned-To fields copied, empty ones empty; no 5xx |
| 2b | `sprk_event` `TEST fm-trackA 036-event-typed <t>` with a typed Assigned To value that differs from the Matter's | MAT-000113 | same route, payload carries the typed value | Typed value kept over the mapped one (fill-only) | Typed value on the row; other mapped columns filled |
| 2c | `sprk_todo` `TEST fm-trackA 036-office-todo <t>` | MAT-000113 as regarding | `POST /api/office/todo` as owner (030a, `OfficeEndpoints.cs:1602`) | Checks 1 to 6; Assigned To: with a contact chosen, kept; with none, the caller's linked contact; I-16 Access Permission | 201; as 2a. A second To Do with Assigned To blank: the caller's contact. Run only if a Matter-to-To-Do profile exists (Q3); otherwise record owner and stamp only |
| 2d | `sprk_todo` `TEST fm-trackA 036-office-todo-denied <t>` (negative) | a record the caller cannot read (PAT-176903, or PAT-908068 as `testuser1`) | the same route as `testuser1` | The filter's constant deny body (403 `OFFICE_009`, `source_record_inaccessible`); no row | 403, no row created; the body is identical to a not-found id |
| 2e | `sprk_document` `TEST fm-trackA 036-office-doc <t>.txt` (small text file) | MAT-000113 | `POST /api/office/save` as owner, entityType Document, association = the Matter (030b is outside the service by the owner's ruling; the association is in the create) | Association columns set in the create (no separate association update); owner = Matter's team; stamp readable from its lookups; no index column at create; after indexing `sprk_searchindexname` = files index (FR-40) | Row has association at first read; owner team; the save job finishes (Service Bus job, async: poll the job status route); no second update touching the association in the BFF log. No mapping expected (document save is not mapped, D5) |
| 2f | `sprk_analysis` `TEST fm-trackA 036-analysis <t>` | a document on MAT-000113: use the row from 2e once indexed | `POST /api/ai/analysis/create` as owner (FR-19, `AnalysisEndpoints.cs:70`), body per the route's request type (read it at run time) | Checks 1 to 4; scope association runs after create only; with a playbook id: no 500 for an ordinary user (031 F1 regression) | 201; owner; stamp; scopes associated. Mapping only where a profile exists (Q3) |
| 2g | Generated To Do: one `sprk_todo` produced by To Do generation for a Matter-filed source | a Matter-filed source row (an event from 2a) | the existing job trigger (`TodoGenerationService`, system principal). 033 was dropped, so this stays a named exception: it is not routed through the service | Team-owned (not app-owned); stamp present. No mapping expected | Owner is a team. If it is app-owned, record it as a defect against the named exception, not a Track A failure (Q5) |
| 2h | Extracted invoice | MAT-000113 | **Not run here**: 032b-2 (the persister's mapping step) and 032b-3 (its live check) are tracked in ebilling-r1. 032b-1 / 032b-1b are on master with their own tests | — | Recorded "covered by ebilling-r1" |
| 2i | Inbound communication (filed and unfiled) | — | **Not run by default**: needs a real mail in a monitored mailbox or folder (`docs/guides/COMMUNICATION-ADMIN-GUIDE.md:247`) and the POML forbids sending real email. No mapping into inbound rows by the owner's ruling (DI-022). Pinned by the 034 guards | — | Recorded "not run: no documented test injection path" unless the owner names one |
| 2j | Not covered | — | 025 invoice wizard cancelled (ebilling); 033 dropped (owner 2026-11-07); the wizard paths belong to 021 to 029 | — | — |

After 2a to 2g: App Insights for the window, no 5xx on `/api/v1/events`, `/api/office/todo`, `/api/office/save`, `/api/ai/analysis/create` and no exception type new against the prior 24 hours (POML 036 step 7). Then re-run the census for 061 (a separate repo step, no go needed).

---

## 3. 053 — W5 live check: 5 rows outside the product, then the repair pass

Source: `tasks/053-w5-deploy-and-live-import-check.poml` steps 2 to 7; `notes/task-052b-notes.md` (forward-only, config keys); `notes/task-052c-notes.md` (on-demand route); `notes/task-052d-notes.md` (report); `notes/task-052g-notes.md:255-256` (pre-enable conditions); `notes/w5-open-questions.md` Q1.

**This check cannot run as the constraints stand. See B1 below.** `RecordRepair:Pass:GoLive` must stay unset, and with it unset the pass reads and writes nothing (`RecordRepairPassJob.cs:216-227`) and the on-demand route answers 409 `record_repair_run.not_configured` (`task-052c-notes.md` Decision 1, "Go-live unset fails an on-demand run"). The 052d report window is also bounded by go-live. So: no repair, no report, no no-op re-run, with go-live unset. What CAN be done without it is the first half, below, plus the surfaces check.

Half that can run now (creates and reads only):

| # | Record (table, name) | Parent / mapping source | How created | What is checked | Pass criterion |
|---|---|---|---|---|---|
| 3a | `scripts/Test-NativeCreateSurfaces.ps1 -Verify` | dev | script, read-only | The native-UI surfaces (ribbon, quick create off, Assign hidden) | Exit 0 (it passed on 23 tables at 03:11Z; re-run after Regenerate) |
| 3b | 5 rows across at least two mapping-target tables, e.g. 3 x `sprk_event` `TEST fm-trackA 053-import-1..3 <t>` (regarding MAT-000113) and 2 x `sprk_todo` `TEST fm-trackA 053-import-4..5 <t>` | MAT-000113 | Dataverse Web API `POST` with the owner's delegated token as a person, NOT through the BFF (the "outside the product" rows: `createdby` = a person, so it is not in the product principal set, `w5-open-questions.md` Q1) | Baseline read of each row right after create: owner = the creator (user-owned), mapped columns empty, stamp empty. Times recorded | The rows exist, user-owned and unmapped. This is the "before" state the pass would fix |
| 3c | one pre-go-live row | an EXISTING dev row created before any go-live | read only | Before/after read-back: unchanged after any pass | No write. (POML 053 allows an existing pre-go-live row read-only.) |

Half that needs go-live (blocked, only if the owner chooses option B1-a or B1-b):

| # | What | How | Pass criterion |
|---|---|---|---|
| 3d | Repair of the 5 rows within 10 minutes: mapping, standard owner, stamp, no index column written by the server | scheduled tick (every 5 min), or `POST /api/admin/jobs/record-repair-pass/runs` with `{table, createdFrom, createdTo}` (SystemAdmin token, window at most 31 days, not before go-live) | Each row repaired inside 10 min; elapsed per row recorded |
| 3e | Second pass writes nothing | next tick or the on-demand route again | Counters: `noOp` = 5, `repaired` = 0; the importer's own values unchanged |
| 3f | Pre-go-live row untouched after two passes | read back row 3c | Identical |
| 3g | Report read | `GET /api/admin/jobs/record-repair-pass/status` and `/history` (result JSON: `mode`, `table`, `scanned`, `repaired`, `noOp`, `failed`, `needsRetry`; 052d core-pair findings, retry-set sizes, abandoned ids) | Counters present; no new exception class; no `owner_left_to_secure_pass` row left unlisted by the 052g report-mode backfill (8b) |

Pre-enable conditions in the POML constraint (before any go-live): the 052d audit read once, read-only, end to end; the 052g secure-child backfill in report mode; `SecureRecord:BusinessUnitName` resolves to one unit (8a). None has a recorded result in the notes I read (Q2).

---

## 4. 021 — remaining Matter wizard cases (owner clicks, session reads)

Source: `tasks/TASK-INDEX.md:56`; `notes/task-021-notes.md:80` ("Live checks"); `notes/task-021-live.md`; `notes/task-035-notes.md:164-176` (profiles and the 2026-11-30 smoke).

Host: the `sprk_creatematterwizard` code page only (the Console's in-app wizard is not covered until its own SpaarkeAi deploy). Parent with an active profile onto `sprk_matter`: a Project or Account; "Project to Matter (Attorney Matrix)" (`227f3f93-22da-f111-84e8-002248359bb2`, 8 Copy rules) is active on dev. The owner picks a Project he can read (earlier: PRJ-000044 "FMSWP-019 B"; Q4). The owner types the name; the session reads back by Web API within a minute.

| # | Record (table, name) | Parent / mapping source | How created | What is checked | Pass criterion |
|---|---|---|---|---|---|
| 4a | `sprk_matter` `TEST fm-trackA 021-typed <t>` | Project above | Owner in the wizard: type a value into an Assigned-To field that the profile would map (e.g. attorney 1), leave others | Typed value kept over the mapped one; others mapped | Row's attorney 1 = the typed contact; other mapped fields = the Project's |
| 4b | `sprk_matter` `TEST fm-trackA 021-owner-team <t>` | Project above | Owner in the wizard, defaults | Owner = the owning team (FR-09), not the user; `createdby` = BFF app user; `sprk_createdbyperson` = the owner; number from the autonumber (`MAT-nnnnnn`, not `LIT-123456`); no `sprk_searchindexname` | Owner is a team; number `MAT-` format |
| 4c | `sprk_matter` `TEST fm-trackA 021-people <t>` | Project above | Owner in the wizard: choose attorney, paralegal and law firm explicitly | Attorney, paralegal, law firm saved (the 8 lookups) | All chosen lookups on the row; the I-12 L1 grant for the attorney exists (one new `sprk_assignedaccess` row) |
| 4d | `sprk_matter` `TEST fm-trackA 021-files <t>` plus 2 small files named `TEST fm-trackA 021-file-1.txt`, `-2.txt` | Project above | Owner in the wizard: attach the 2 files | Create succeeds; documents uploaded to the matter's container; documents created under the matter; indexing runs and the server (not the client) names the index by content type (no client-written index name) | Matter and 2 `sprk_document` rows linked; their `sprk_searchindexname` set by the server after indexing; success state shown |

All four are new rows; the Project is only read. Side-effect rows (new, ours): one `sprk_assignedaccess` per Matter with an attorney 1 (`task-021-live.md:128` saw 21 after 21 creates). Dark mode is out of scope (theme r3).

---

## Prerequisites / open questions (blockers marked B)

- **B1. 053 cannot run its second half with go-live unset.** Evidence: `RecordRepairPassJob.cs:216-227` (unset: reads and writes nothing, on-demand run fails); `notes/task-052c-notes.md` Decision 1 ("go-live is set" is checked before the lease; 409 `record_repair_run.not_configured`) and line 147; `notes/task-052b-notes.md:23`; current-task.md ("`RecordRepair:Pass:GoLive` stays unset"). The constraint and the check conflict. Options for the owner: (a) set go-live on dev to a near-future instant T0 (set in the dev BFF settings, which uac-r2 owns), create the pre-go-live row before T0 and the 5 rows after, then unset it again afterwards. Side effect to state: while set, the scheduled pass (every 5 min) fills any other row created outside the product after T0 on every registry table, so other sessions' rows can change; keep the window short and set `MaxRowsPerTable` low; the on-demand route with a window of a few minutes limits only the manual runs, not the scheduled tick. (b) Do 3a to 3c only and defer 3d to 3g until the owner's go-live decision (the first half is still evidence for the "before" state). Recommendation: (b) for Track A; (a) only on an explicit owner go in this session.
- **Q1. Is candidate 64 carrying 076c (`29a17262f6` is an ancestor of `4ade5f9186`)?** Read the dev BFF ProductVersion and `git merge-base --is-ancestor`, read-only, before 1b.
- **Q2. Pre-enable conditions have no result in the notes:** the 052d audit read, the 052g report-mode backfill and 8a (`notes/task-053` constraint; `task-052g-notes.md:255-256`). They are read-only, so they can run in Track A. The backfill's invocation is not stated in 052g's notes; grep `Services/RecordCreation` and `scripts/` at run time. If none exists, say so.
- **Q3. Which profiles exist on dev?** Known active: "Matter to Event (Attorney Matrix)" and "Project to Matter (Attorney Matrix)" (`task-035-notes.md:167`). Not found in the notes: Matter to To Do, Matter to Analysis, Matter to Document. POML 036 says do not create profiles (no profile for a table means: check owner and stamp only, say so). Also read MAT-000113's Assigned-To fields first; if they are empty, mapping copies nothing and 2a/2b prove nothing, so choose another Standard Matter with them set and record it.
- **Q4. Which Project does the owner use for 021?** Must be readable by the owner and not Restricted; PRJ-000044 is an existing row used before (read-only use is fine).
- **Q5. 2g trigger.** The notes do not name the "existing job trigger" for To Do generation (`TodoGenerationService`); find it at run time. If it needs a real source (an email or analysis), mark "not run" rather than invent one.
- **Q6. 2e needs a file the Office save will accept and the save job (Service Bus) to be running on dev;** request body per `OfficeEndpoints.cs:193` (`SaveAsync`) at run time. It is rate limited to 10 per minute per user.
- **Q7. Tokens.** Owner admin delegated token for the BFF and Dataverse; a second token for `testuser1` for 1c and 2d. Neither is written into any file.
- **Q8. Inbound (2i) and invoice (2h) are deliberately not run**; the owner may say otherwise.
- Not blockers: no deploy is needed for Track A. No Dataverse schema or ribbon change.

## Writes to existing rows

None planned. Flagged steps that would be, and are NOT in this plan:
- The Push Updates **apply** in 1b / the panel (writes an existing child row; the 2026-11-07 check did this on its own FMSWP rows). Preview only.
- Setting `RecordRepair:Pass:GoLive` (a config write, and it makes the scheduled pass write other rows): needs a separate owner decision (B1).
- 3d to 3g if run: the pass would write the 5 TEST rows only if the window and the table filter name them, but the scheduled tick is not scoped to them.
- Reading MAT-000113, CMRCL-342387, PAT-908068, the Project and the pre-go-live row is read-only; the parent of a create is not modified by the create (the attorney grant is a new `sprk_assignedaccess` row).

## Cleanup (list now; deletion of test rows is a separate owner decision)

- All rows named `TEST fm-trackA *`: events (2a, 2b, 3b), To Dos (2c, 2g, 3b), the document and the analysis (2e, 2f), the 4 Matters and 2 files' documents (021). Find them with a `contains(name, 'TEST fm-trackA')` read per table, and list the ids in `notes/track-a-results.md`.
- Side-effect rows: `sprk_assignedaccess` rows created for attorney grants (names like `sprk_assignedattorney1 -> contact:…`), the document search-index entries (Azure AI Search) for 2e and 4d, and SPE files in the Matter's container.
- Proposed disposition: deactivate (status) at the end of Track A so they leave views; delete only on the owner's word. Older leftovers (FMSWP-019/021/035/075 rows, `notes/task-021-live.md:128`, `notes/task-040-notes.md` Rows to clean up) are on their own cleanup lists and are not touched here.
- If go-live was set (B1-a): unset it again and record the time; confirm the scheduled pass status returns to `not_configured`.
- Record outcomes in `notes/task-076-live-check.md`, `notes/decisions.md` (036), `notes/w5-live-check.md` (053) and the 021 notes; update TASK-INDEX only from the results (main session).
