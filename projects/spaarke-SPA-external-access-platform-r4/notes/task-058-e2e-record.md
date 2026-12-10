# Task 058: P4 deploy and E2E record (dev)

## Step 1: Phase 4 merges (checked 2026-11-29 against origin/master `e3daf2e20b`)

| Task | PR / squash | BFF change | SPA change | In dev BFF `5fb5cfb389`? |
|---|---|---|---|---|
| 040 Workforce-contact tabs (FR-24) | #3160 `516460c273` | Yes | Yes | Yes |
| 041 Licensed first sign-in (FR-25) | #3180 `1e64e94168` | Yes | Yes | Yes |
| 042 Email-missing text + email rule (FR-26, FR-27) | #3203 `d86c1ebeda` | Yes | Yes | Yes |
| 043 Binder faults → 503 + SPA retry (FR-28) | #3267 `c438119bca` | Yes | Yes | Yes |
| 044 + 047 Test warm-up; foreign-environment 403 at Warning (FR-29, FR-31c) | #3311 `4f9e371445` | Yes (047) | Test only (044) | Yes |
| 045 Contact store log labels + gate tenant (FR-30) | #3322 `f0f1e810bd` | Yes | No | Yes |
| 046 acme fault (FR-31a/b) | Closed, no fix needed: #2578 fixed by #2791 (2026-11-13); acme already skipped on dev | — | — | n/a |
| 048 Phone layout ≤ 480px (FR-32) | #3333 `b5caaae5c3` | No | Yes | Yes |

Each "Yes" in the last column is `git merge-base --is-ancestor <squash> 5fb5cfb389` = 0.

## Step 2: dev BFF (uac-r2)

- Candidate `5fb5cfb389` = uac-r2's spike `d95045cd84` (`af8a5547ef` + master `837969e9fd`) + mcp-r2's file probe. It carries `4f9e371445` and `f0f1e810bd`; the other P4 squashes were already in the BFF it replaced (`b84fa5f061`).
- Owner go "Go BFF deploy 5fb5cfb389", given in uac-r2's session.
- LIVE (uac-r2): since 03:34:05Z 2026-11-29; DLL SHA-256 equals the build; `/healthz` 200.
- **GATE PASS** (uac-r2, 04:06Z): 57 requests; 0 5xx apart from the known `/healthz/catalog` 503 (×1); 0 external requests in the window; `/healthz` 200.
- Rollback target: `b84fa5f061` (the BFF it replaced; uac-r2 holds the snapshot).

## Step 3: owner approval

- SPA: owner go 2026-11-29, "Yes, deploy b5caaae5c3".
  - Why not master HEAD `e3daf2e20b`: it is past the master the dev BFF was built from (`837969e9fd`) and adds shared-lib changes (SprkModal busy-focus return, iframe focus return, ebilling DEF-072 in Create Invoice) whose BFF side may not be on dev.
  - Since the live SPA `c438119bca` it adds: 048 (phone layout), 044's test change, and shared ui-components commits merged before it (Worklist invoice review, BFF child-write adapter, theme storage, SprkModal browse-nav focus ISS-055).
  - Rollback (stated and approved): re-run `deploy-external-spa.yml` (dev) from tag `external-spa-dev-c438119bca`.
- Teams package: **not rebuilt** (approved with the SPA go). `src/client/external-spa/appPackage/` is unchanged since R3 task 076 (manifest 1.2.0, run 39489551799, 2026-10-20). The tab loads the SPA URL, so it serves the new build with the installed package. Rollback: none needed.

## Step 4: SPA deploy

- Tag `external-spa-dev-b5caaae5c3` → `b5caaae5c3`, pushed 2026-11-29.
- Run 46281195427 (`deploy-external-spa.yml`, dev, ref `external-spa-dev-b5caaae5c3`, headSha `b5caaae5c3`), dispatched 15:56:29Z: **success**, done 15:57:57Z (job "Build and deploy external-spa (dev)").
- **Served build check** (2026-11-29, after the run):
  - `/` answers 200; one script, `/assets/app.js`, 1,629,271 bytes, SHA-256 starts `4A7F5FDA2687AFD9`.
  - 048 markers present: the breakpoint `"(max-width: 480px)"` with the `@media` key and the `44px` target constant, the `matchMedia` hook, and `account-name`.
  - Earlier markers still present: "Show new messages" (034), `threadId` (035).
- Live now: SPA `b5caaae5c3`, BFF `5fb5cfb389`. Rollback: SPA tag `external-spa-dev-c438119bca`.

## Step 5: E2E on dev (2026-11-29)

Method:
- Owner choice "Drive my Chrome": Claude in Chrome in a separate window, with the owner's existing CIAM session. Sign-in went through with no prompt and no password typed.
- Log checks: read-only Log Analytics count queries, owner-approved, with the commands shown before they ran. They returned counts and redacted templates only (every GUID replaced by `<g>`).
- App Insights `spe-insights-dev-67e2xz` is workspace-based. `az monitor app-insights query` returns nothing for it, so the queries ran against workspace `74b7349a-…`, tables `AppTraces`/`AppExceptions`, `AppRoleName` = `spaarke-bff-dev`. Window: 03:34:05Z (BFF live) to the time of the query.

### Results

| FR | Check | Result | Evidence |
|---|---|---|---|
| FR-24 | Partner unchanged | **Pass** | CIAM partner: Projects, Matters, Work Assignments, Documents and Invoices tabs; 7 projects; a record opens with "Your access: Collaborate". Page load: 5 `/api/v1/external/*` calls, all 200; 0 console errors. |
| FR-24 | Ungranted workforce contact sees no record tabs | **Pass** | Owner's workforce account, signed in to the built-in browser ("Legal Service Request Portal"): tabs Quick Start, Policy Library, Service Requests, with no Projects, Matters, Work Assignments, Documents or Invoices tab. The widget library offers none of the five either (it lists My Requests, Inventions, Policy Library, Service Requests, Messages). Page load: `/me`, `/me/entitlements`, `/notifications`, all 200; 0 console errors. Owner (2026-11-29): no access to projects, matters or documents is set up for workforce users on dev; they see only their service requests and inventions. The library dialog's footer Close, header × and Esc all close it. |
| FR-24 | Granted workforce contact sees only granted records | **Deferred: no data on dev; covered by tests** | No workforce contact holds a record grant on dev (owner), so the granted path cannot be shown without creating one, a live data change that was not made. Covered by task 040's must-fire and must-not-fire tests (BFF entitlement rule and SPA tabs). Owner: re-test on dev when the first workforce grant is set up. |
| FR-25 | Licensed first sign-in skips the form; non-licensed sees it | **Covered by tests** (owner choice "Record rest as tests") | No licensed first-sign-in or non-licensed account available on dev. Task 041: `tests/integration/auth/ExternalAccess/LicensedFirstSignInHintTests.cs` (11 cases; must-fire licensed → hint true, 403 kept, no writes; must-not-fire disabled, other email, failed read, UPN only, two emails; through the real host `GET /me`) and `workforce-home-auth.test.ts` (6 gate cases: the hint opens the link step with no form; `false`/`"true"`/`1` show the form). |
| FR-26 | Email-missing text | **Covered by tests** (owner choice) | No account without an email claim. Task 042: `workforce-home-auth.test.ts` (`registration_email_missing` shows the FR-26 text, no codes or claim names, no form) and `tests/integration/regression/Issue2449_RegistrationEmailRuleTests.cs` (host: `preferred_username` only → POST 403 `registration_email_missing`, no writes). |
| FR-27 | Prefill email equals the registration email | **Covered by tests** (owner choice) | No fresh registration on dev. Task 042: `Issue2449_RegistrationEmailRuleTests.cs` claim-shape table (prefill equals `TokenEmail` for each shape; never the UPN) and the host test (`GET /me` then `POST /registration`: the prefilled email is the registered contact's email); SPA: an empty, blank, null or missing email opens the email-missing screen with nothing posted (4 cases). |
| FR-28 | Binder fault → 503, SPA retries, then message | **Covered by tests** | No fault can be induced on dev without a live change; task 043's must-fire and must-not-fire tests (BFF and SPA). |
| FR-28 | Not-invited caller still gets 403 | **Covered by tests** (owner choice) | No uninvited account on dev. Task 043: `tests/integration/auth/ExternalAccess/BinderFaultStatusTests.cs` must-not-fire cases (not-invited, removed, registration_required and the other 403s, CIAM not-invited and not-found stay 403); SPA `me-client.binderFaultRetry.test.tsx` and `workforce-home-auth.test.ts` (a 403 is never retried and shows the denied state). |
| FR-30 | No tenant or oid in failed-read logs | **Pass**, with D-47 confirmed live | 359 `[ID-BIND]`/`[FLS-READ]` traces, all Information. Text containing `@` or `eyJ`: 0. All 87 traces containing a GUID come from one template, the **successful** bind line `[ID-BIND] … caller oid=<g> resolved to contact <g> via ResolveByOid (ciam)` (`ContactIdentityBinder.cs:2547`), whose properties are `Oid` and `ContactId`. No failed-read line carries a GUID. The success line breaks NFR-04 and is already filed as D-47 (#3315, owner uac-r2); this is live evidence for it. |
| FR-31 | acme `0x80072560` faults 0 in 30 min, or at Warning | **Pass** | `union AppTraces, AppExceptions` matching `0x80072560` since 03:34:05Z: 0 rows (more than 13 hours). |
| FR-32 | 375px: one column, no horizontal scroll | **Pass** | A same-origin 375×812 iframe in the signed-in tab (the window could not be resized), so the real media queries ran. Phone query matched. `scrollWidth` = viewport (371) on the shell, on a project record, on an event record over the project, on a document record, and in light and dark. The grids (workspace grid, record Documents grid) scroll inside their own frames (`overflow-x: auto`); the page does not. |
| FR-32 | Real record sections | **Pass** | Project record: Information, Documents, Invoices, Messages and Events all render one column. No Information value overflows (long description wraps). Section toggles 44×44. Toolbar shows Refresh and More actions inline; event: Refresh, Edit event, More actions; document: Refresh, Download, More actions. |
| FR-32 | Targets ≥ 44px | **Fail (minor)**, D-49 | Shell 24/31 controls ≥ 44px; the 7 below are record-number links in 44px grid rows (048 known limit: Link is not covered; the row is). In the record sections, the invoice row button is 36px high and the event "Open event" buttons are 40px high. |
| FR-32 | More actions dialogs: focus stays in the dialog | **Pass** in the dialog, **Fail** on close (D-50) | Change status and Delete open from More actions at phone width. Focus starts inside, Tab stays inside, Cancel is on the left, every control is 44px, and Delete is an `alertdialog`. **After Cancel, focus goes to the page body**, not back to the record (it happens for both). Delete was never confirmed. History is not offered to this partner on any record type checked (project, event, document). Closing a child record returns focus to its opener (correct). |
| FR-32 | Teams dark theme, high-contrast, Teams mobile client | **Deferred** (owner choice; owner holds the check) | Not reachable from the browsers used. The app's own dark and light themes were checked at 375px. The layout is width-driven and uses tokens only, and `App.teamsHost.test.tsx` passes (task 048). Needs the owner's Teams client (phone) and an OS high-contrast setting. |

### Findings

- **D-50: focus is lost after a child dialog opened from More actions.** `useChildDialog` records the focused element when the dialog opens (`components/createAction.tsx:128-131`). From the phone overflow menu that element is a menu item, and Fluent portals the menu outside the record dialog, so `closest('[role=dialog]')` is null. On close the menu item is gone and there is no dialog to fall back to, so focus drops to the body, and a keyboard or screen-reader user loses their place in the record. At desktop width the opener is a toolbar button inside the dialog, so that path is not affected. This confirms 048's known limit ("no test covers focus on that path").
- **D-49: list-item open buttons in record sections are under 44px at phone width** (invoice row 36px, event title 40px). The app-wide static rule covers `fui-Button` and table rows; these are custom-styled buttons.
- **D-47 (existing, #3315):** confirmed live, as above.

### BFF change during Step 5

- uac-r2 announced, 2026-11-29: deploying dev BFF `5d7286a9bb` (base master `134627f542`), replacing `5fb5cfb389`; rollback `5fb5cfb389`; SPA untouched.
- Every P4 squash, 040 to 048, is an ancestor of `5d7286a9bb` (`git merge-base --is-ancestor` = 0 for all seven), so P4 stays on dev.
- uac-r2 LIVE: dev BFF `5d7286a9bb`; its 30-minute gate runs from 03:53Z (uac-r2 owns the result).
- R4 smoke after LIVE (workforce account, built-in browser): on the first load, one `/notifications` request was blocked as CORS (no `Access-Control-Allow-Origin`), most likely a response during the restart. The next load had `/me`, `/me/entitlements` and `/notifications` all at 200, with the same tabs as before. uac-r2 was told.
- **GATE PASS** (uac-r2): `5d7286a9bb`, 30 minutes from 03:53Z, 0 5xx, external requests 2 of 2 `/notifications` at 200 with no failures recorded. That fits the one CORS failure being a response during the restart.
- The Step 5 checks above, the workforce check included, ran against `5fb5cfb389`. FR-30/FR-31 counts cover 03:34:05Z to the time of the query on that build.

## Step 6: summary (2026-11-29)

**Environment at the end of Step 5:** BFF `5d7286a9bb` (uac-r2; carries every P4 squash; the checks ran on `5fb5cfb389`), SPA `b5caaae5c3` (run 46281195427), Teams package 1.2.0 (unchanged, not rebuilt).

| Acceptance criterion | Result |
|---|---|
| Dev BFF runs the owner-approved SHA with the P4 BFF changes, gate PASS, 0 new 5xx | Met: `5fb5cfb389`, owner go in uac-r2's session, gate PASS 04:06Z. uac-r2 has since deployed `5d7286a9bb`, which also carries P4. |
| Dev SWA serves this branch's build; Teams package built and installed | SWA met (run 46281195427, headSha `b5caaae5c3`, served bytes checked). Teams package not rebuilt, by owner approval: the package is unchanged since 1.2.0 and the tab loads the SPA URL. |
| Each P4 check passes with evidence, or is deferred with reason and owner | Met. Pass: FR-24 partner, FR-24 ungranted workforce, FR-30, FR-31, FR-32 layout and sections. Covered by tests (owner choice, no accounts on dev): FR-24 granted, FR-25, FR-26, FR-27, FR-28 (503 and not-invited). Deferred to the owner: Teams dark, high-contrast and the Teams mobile client. Failed and filed: D-49 #3370, D-50 #3371. |
| Negative: ungranted workforce sees no record tabs; non-licensed sees the form; not-invited gets 403 | Ungranted: shown on dev. Non-licensed and not-invited: covered by 041's and 043's must-not-fire tests (no such accounts on dev). |
| Rollbacks stated and approved before each deploy | Met: SPA rollback tag `external-spa-dev-c438119bca`; BFF rollback held by uac-r2. |
| No token, email, UPN, tenant or object id in the record | Met: counts and redacted templates only; no screenshots kept. |

### Housekeeping

- The test iframe was removed. The theme was switched to light for one check, then back to dark (the toggle reloads the page).
- No data was changed. No form was submitted. Change status and Delete were opened and cancelled.
