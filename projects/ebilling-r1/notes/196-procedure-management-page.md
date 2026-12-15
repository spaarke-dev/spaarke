# Task 196: Procedure management page — design note (step 1)

> Status 2026-12-14: DRAFT for review by uac-r2 and ontology-r1 (POML step 1 gate). No page code is written until both OK it and the owner has chosen the open items in section 6.
> Facts below are read from origin/master 432693bf2f or later (`ProcedureEndpoints.cs`, `ProcedureService.cs`, `StoredFileEndpoints.cs`, `src/solutions/RuleReview`).

## 1. What the page is

- A Vite code page, `src/solutions/ProceduresPage/`, web resource **`sprk_procedurespage`**, built the way `src/solutions/RuleReview` is: `main.tsx` runs `initAuth` (`@spaarke/auth`) before render, every BFF call uses `authenticatedFetch`, there is a runtime config and theme, and `ensureNavigatorSidePane()` runs at start (SPAARKE-SIDE-PANE-NAVIGATION.md).
- Internal only, for billing administrators. Fluent v9 with semantic tokens (light and dark). Dialogs, grid, badges and upload use `@spaarke/ui-components` (FormModal, ConfirmModal, DataGrid, StatusBadge, FileUpload); no page-local copies.
- **The page never writes Dataverse.** Every Procedure and Procedure Version write is a `ProcedureEndpoints` call. The page has no `Xrm.WebApi` create, update or delete; jest asserts this, as well as each action's method and path.

## 2. Where it opens from

- **Sitemap:** a new SubArea `subarea_eb_procedures` in the Billing area of `sprk_SpaarkeAdministration`, next to `subarea_eb_rulereview`.
- **The Procedure form:** a "Manage in Procedures page" command that calls `Xrm.Navigation.navigateTo` with `data=procedureId%3D{guid}`. Launch parsing copies RuleReview's `services/launch.ts`: a bad or missing id opens the list, and is never an error.
- **Out to Rule Review:** after "Start drafting" (or from "Open rules"), the page opens `sprk_rulereviewpage` with `ruleSetId={RuleSetId}`, the existing DEF-069 launch envelope.

## 3. Screens and the route each action calls

### 3.1 Procedure list

- Columns: Name, Type, Applies to, Firm, Status, latest version (number, status, dates).
- Filters: Status (Active by default, or Retired), Type, Firm.
- Read path: **open item A** (section 6).
- **New Procedure** opens a FormModal → `POST /api/finance/procedures` (`ProcedureCreateRequest`: Name, FirmFacingName, Type, AppliesTo, FirmId, IssuedById, ExternalContactId, InternalContactId, Notes). The firm and contact pickers are lookups through `Xrm.WebApi`, as RuleReview's `firmLookup.ts` does (DATA-ACCESS: "simple lookup").

### 3.2 Procedure detail

- Load with `GET /api/finance/procedures/{id}` → `ProcedureView`, which includes the versions and `RuleSetId`. Every write is followed by a reload from this route, as RuleReview does.
- **Edit** (FormModal) → `PATCH /api/finance/procedures/{id}` (`ProcedureUpdateRequest`; a null member stays unchanged, and `ClearFirm` removes the firm). A 409 `procedure.scope_locked` shows the server text, reloads, and names the locked field.
- **Retire Procedure:** first `GET …/{id}/retire-preview`, shown in a ConfirmModal with Warning plus AffectedText. The text is caller-scoped, and the page adds no number of its own. Then `POST …/{id}/retire` → `ProcedureRetired`. If `CloseComplete=false`, the result shows its Message ("findings close later") and does not claim full success.

### 3.3 Versions (in the detail view)

- Grid columns: number, status (StatusBadge), effective from / to, previous version, document.
- **Add version:** `POST …/{id}/versions` (`EffectiveFrom?`, `EffectiveTo?`). The result says "N rules copied from version M" (`ProcedureVersionCreated.RulesCopied`).
- **Change dates:** `PATCH …/versions/{vid}` (`EffectiveFrom?`, `EffectiveTo?`, `ClearEffectiveTo`). A 409 `procedure.version_overlap` reloads and names the overlapping version.
- **Upload or replace the document:** FileUpload → `PUT …/versions/{vid}/file` (multipart). This is allowed on a Draft only; 409 `procedure_version.not_draft` disables the button after the reload. 413 shows the size limit.
- **Show and open the document:** **open item B** (section 6).
- **Start drafting:** `POST …/versions/{vid}/draft` → 202 `ProcedureVersionDraftAccepted`, then the page opens Rule Review on `RuleSetId`. It shows every 4xx/5xx code the route documents by its server text: `ruleset.source_missing` reads "upload the document first", and `ruleset.already_drafted` offers "Open rules".
- **Publish:** a ConfirmModal with an optional "publish from" date → `POST …/versions/{vid}/publish` → `ProcedureVersionPublished`. The result shows the superseded version, the rules put in force, and `RulesRejected` when it is above 0. A 400 `procedure.publish_invalid` shows its `errors` list.
- **Retire version:** `POST …/versions/{vid}/retire`, behind a ConfirmModal. Its preview is **open item C** (section 6).

## 4. Errors and permissions (acceptance criteria 4 and 5)

- **One result shape:** the `call` / `ApiResult` pattern copied from RuleReview's `ruleSetApi.ts`. `authenticatedFetch` throws on any non-2xx, and the page turns that into `{ ok: false, status, errorCode, message, errors }`. A failure is never shown as success.
- **403** (step 0, `sdap.access.deny.*`, or not a billing admin): the page shows the notice "Billing administrators only" and hides every write button.
  - The page does not decide permission itself. Buttons show only after `GET /procedures/{id}` succeeds; a failed write that answers 403 hides them and shows the notice.
  - On the list, the page shows only what the read returns.
- **409:** reload, then say what changed (the server's message plus the field or version named).
- **400:** field errors inline from `errors`.
- **503 `ebilling.disabled`:** a banner saying the page is unavailable.
- **Network failure:** a Retry button, and no change of state.

## 5. Read-only forms (step 6, after the owner checks the page on dev)

- **What changes:** every field on the `sprk_procedure` main form `{9cfef404-…}` and the `sprk_procedureversion` main form `{1a5ca50d-…}` is set `disabled="true"` in SpaarkeMaster source. Each form gets the "Manage in Procedures page" command.
- **How it reaches dev:** by script on dev with the owner's OK and uac-r2 notices, the way 079 did. It also rides the next SpaarkeMaster release.
- **Order:** the forms stay editable until the page is live and checked, so admins always have one way to edit (POML constraint).

## 6. Open items: the owner chooses (POML escalation trigger 1)

Three actions have no `ProcedureEndpoints` route. Per the POML I do not add a route or write Dataverse without a decision.

**A. The Procedure list.** `ProcedureEndpoints` has no list route.

- **A1 (recommended): `Xrm.WebApi` read** of `sprk_procedure` (one table, `$expand` of its versions, `$filter` on status / type / firm), run as the signed-in user.
  - DATA-ACCESS-DECISION-CRITERIA row "single-entity read … no cross-system coupling" applies. Dataverse enforces the caller's Read: after task 121, the Billing Administrator holds Global Read on Procedures and versions.
  - No BFF change, so no section 10/11 cost.
  - The list is a read only: every write still goes through the BFF.
- **A2: a new `GET /api/finance/procedures`** list route. This needs a section 11 justification, section 10 placement, a publish-size check and a BFF deploy, for a read Dataverse already scopes. It is not recommended.

**B. Showing and opening a version's document.** `ProcedureVersionView` carries no file, and Stored Files are not readable by any role (121 condition 4: no role grant on `sprk_storedfile`). The bytes route `GET /api/finance/files/{fileId}/content` already serves a Procedure source to a caller who can Read its parent; it only needs the file id.

- **B1 (recommended): add `FileId?` and `FileName?` to `ProcedureVersionView`.** This is an additive change to an existing contract, filled from the read `StoredFileService` already has (`MaxRowsPerProcedureVersion`, task 116), with one new unit test.
  - It is a BFF change, so it needs `/conflict-check`, a publish-size check and a BFF deploy through uac-r2.
  - The page then shows the file name and opens it through the content route.
- **B2: the page shows no document;** it says only "uploaded" after a successful PUT, until the next reload. This fails ui-test 1 ("the document shows on the version") and leaves admins unable to check what is drafting.
- **B3: a new route `GET …/versions/{vid}/file`.** This is more surface than B1 for the same data.

**C. A retire-version preview.** The POML asks for "retire version (with its preview)", but only the Procedure has a preview route.

- **C1 (recommended): no new route.** The ConfirmModal states what retiring a version does, from the version's status and dates in `ProcedureView`. For example: "Version 2 (in force from 2026-01-01) stops applying; its rules stop being evaluated for invoices dated after today." The server's answer to the POST is shown as returned.
- **C2: a new version retire-preview route,** like the Procedure's. That is new BFF surface; only worth it if a version retire affects a caller-scoped count, which the service does not compute today.

## 7. Questions for the reviewers

- **uac-r2:**
  - Is A1, a client read of `sprk_procedure` and `sprk_procedureversion` as the signed-in user, acceptable for the admin list? It uses the 121 Global Reads and gives no data beyond the caller's Dataverse Read.
  - B1 serves the file through the existing content route and adds no grant on `sprk_storedfile`.
  - The page is internal only; step 0 and the routes' filters stay as they are.
- **ontology-r1:**
  - The page only calls publish, draft and retire routes that already exist, and changes nothing in the rule-set or Decision Record code. Opening Rule Review uses the DEF-069 launch envelope.
  - Is there anything in the publish result (`Rules`, `RulesRejected`) the page should show differently?

## 7a. Review answers

### uac-r2: OK 2026-12-14, with conditions (binding on the build)

1. **A1:**
   - The list shows only what the `Xrm.WebApi` read returns, with no BFF-sourced extras merged in.
   - A listed row never enables a write button; writes stay gated on `GET /procedures/{id}` and the route answers.
   - Firm and contact pickers through `Xrm.WebApi` are OK.
2. **B1:**
   - `FileId` / `FileName` appear only in `ProcedureVersionView`, which only the gated `GET /procedures/{id}` returns. The content route's parent-Read check and its uniform refusal stay the enforcement, unchanged.
   - No grant on `sprk_storedfile`.
   - Unit tests assert that a version with no file gives null for both fields, and that the read filters on the version id and takes the newest, so it never returns another version's file.
   - The BFF change rides a uac-r2 candidate, with a scoped check of the BFF diff.
3. **C1:** OK.
4. **The read-only forms are UX, not enforcement.** No role or privilege change in 196, and the form lock is never described as a security control. Enforcement is the route checks plus step 0.
5. **A launch `procedureId` is only a hint.** The page loads it through `GET /procedures/{id}`. A 403 and a 404 show the same "not available" state.
6. **Errors:** server messages are shown as returned. No page text reveals whether a Procedure or version the caller cannot read exists.

No two-pass review is needed for the page; tell uac-r2 if the owner's A/B/C choice differs from A1/B1/C1.

### ontology-r1: OK 2026-12-14 on condition (1)

1. **CONDITION: the draft → publish race.** Publish does not check for an in-flight drafting run. Filed as ISS-074 #4284 (confirmed on master). The fix is a server change to the publish write path, which POML escalation trigger 2 sends to the owner. Page side: after Start drafting, Publish stays disabled until StatusUrl reports done. Rule Review opened straight after the 202 shows no proposals, so the page waits for StatusUrl before opening it, or says "drafting not finished".
2. **`RulesRejected`** = rules the admin rejected in review. Shown as neutral information ("N rules you rejected in review were not put in force"), never as a failure.
3. **`Rules`** are ids only. Show counts ("N rules in force, M replacing an earlier version") plus an "Open rules" link. When Rules is 0, say the version is in force with no rules. The superseded version is shown by number and its new end date from the reloaded view.
4. **Errors:**
   - 400 `procedure.publish_invalid`: group the errors by rule; "still Proposed" offers "Open rules".
   - Add 422 `procedure.too_many_rules` and 409 `procedure.ruleset_missing` to section 4.
   - Unknown outcomes on publish and retire ("may or may not") reload and show the state, never a blind Retry.
5. **Publish confirm text:** existing invoices are not re-checked (model 8.2). The C1 retire-version text is derived from the retire code before it is shown, not from this note.

### Owner (A / B / C): 2026-12-14 "Yes, all in 196"

A1, B1 and C1 are chosen. **The ISS-074 (#4284) server fix is built inside task 196**, in the same BFF change as B1. This is the owner's answer to POML escalation trigger 2.

## 7b. ISS-074 design: publish refused while drafting is pending or running

- **No new table, column or store.** The mechanism reuses the drafting job's per-version processing lock in `IIdempotencyService`, the same distributed cache the job and the redraft route already use (task 116, fix rounds 5 and 6).
- **Pending marker:**
  - When `POST …/versions/{vid}/draft` queues a job (202), it also takes a second key, `billing-rule-draft-pending:{vid}`, with owner `draft-pending:{jobId:N}` and a TTL longer than the queue wait plus a run.
  - The job releases that key, with the same owner, when it reaches a terminal outcome: drafted, refused or poisoned. A transient outcome (a retry) keeps it.
  - A dead job's key expires with its TTL.
- **Publish:**
  - `PublishVersionAsync`, or the publish route before it, takes the version's run lock and checks the pending key.
  - If either is held, it refuses with 409 `ruleset.drafting_in_progress` and writes nothing. The page shows "Rules are still being drafted for this version; publish when drafting has finished."
  - If neither is held, publish holds the run lock for its own transaction, so a draft cannot be queued in the middle of it.
- **Fail closed:** if the cache cannot be read, publish refuses with 503 rather than publishing blind.
- **Not covered:** a pending key that outlives its TTL while the job is still queued (a backlog longer than the TTL) reopens the window. The TTL is set generously, and this is a known limit with the TTL named in the PR.
- **Page side:** after the 202, Publish stays disabled and the version shows "Drafting…" until the Procedure's rule set read (`StatusUrl`) reports the drafted marker. Rule Review is opened only once that read reports done, or with a "drafting not finished" notice.
- **Tests:**
  - **Publish refusal:** publish is refused while the pending key is held, while the run lock is held, and on a cache fault (503).
  - **Publish allowed:** publish goes ahead when neither is held.
  - **Job:** it releases the pending key on success, refusal and poison, and keeps it on transient.
  - **Draft route:** a 202 takes the pending key.
- **Review:** the job-handler change goes to uac-r2 before merge (project rule 2026-12-10). ontology-r1 is copied.

## 8. Size

If it grows past one reviewable change, it splits into **196a** (this note), **196b** (the page and the BFF change B1, if chosen) and **196c** (read-only forms and deploy). The owner is told before the split.

### uac-r2 on the ISS-074 design: no objection, with conditions (2026-12-14)

1. **Authorization first.** The route's caller checks run first, so only an authorized caller can see the 409 or the 503.
2. **TTL on the pending key.** It is longer than the job's maximum run plus retries. When it has expired, publish still takes the run lock.
3. **The /draft enqueue fails:** the route releases the key, owner-checked (compare-and-delete).
4. **Publish takes the lock first,** then checks the key, holds the lock through the write, and releases it on every exit.
5. **Tests:**
   - queued → 409;
   - running → 409;
   - terminal → OK;
   - transient → 409;
   - cache fault → 503;
   - expired key with the lock held → 409;
   - unauthorized → the usual refusal.

**Review:** one Opus pass on the lock and cache correctness, plus a scoped check of B1.

### ontology-r1 on the ISS-074 design: meets condition 1 with A–C (2026-12-14)

- **(A) Ordering.**
  - /draft: take the pending key, then check the run lock (if held: release the key and answer 409), then re-read the version, then queue.
  - Publish: take the run lock, then check the key.
  - Test: publish holds the lock → /draft answers 409 and queues nothing.
- **(B) Lock ownership.** Publish takes the run lock under its own owner, so the job cannot take it over. The lock is released in finally, including on the 503 and on cancellation. Both are tested.
- **(C) Page.** The page gates on the job's terminal status, not only the drafted marker: a failed run must not leave "Drafting…" on screen forever.
- **(D, advisory)** The job logs a Warning code when it finds the version no longer Draft (version id and job id).
- **(E, advisory)** On an enqueue fault, the pending key is released.

ontology-r1 asks to see the server and page diff for a second look.

### Owner 2026-12-14: write signal, option A

The adversarial review found that the page showed writes to anyone with ReadProcedure. The page will not guess: the server now returns the caller's write permissions.
- **GET /procedures/{id}** gains `Permissions`: one boolean per write route, computed from that route's own BillingAdminAuthorization declaration. A fault gives false.
- **The list** gets `canCreate` from an existing route if one exists. Otherwise it comes from `GET /api/finance/procedures/permissions`.
- **Page:** each button shows only on its flag. The flags are UX only; the routes still decide.
- **Review:** uac-r2 has been told and reviews the PR before merge.

### uac-r2 on the flags: no objection, with conditions (2026-12-14)

1. **One source of truth.** Each flag calls the same check as its route, including any record-level check. Tests cover:
   - one flag per write route;
   - flag and route agree across the role matrix;
   - a caller with Read only gets all false.
2. **A fault gives false.**
3. **A Procedure the caller can't read** stays the uniform 404, with no flags.
4. **The permissions route** declares its authorization (RouteAuthorizationGuardTests) and returns `{canCreate}` only.
5. **ISS-076 (Rule Review) is fixed the same way, as its own follow-up PR right after 196.** This keeps 196 to one reviewable change, per POML escalation trigger 3. The fix uses the rule set routes' own declarations.

**Review:** the PR gets one Opus pass covering B1, ISS-074 and the flags.
