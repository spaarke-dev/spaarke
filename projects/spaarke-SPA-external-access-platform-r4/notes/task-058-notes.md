# Task 058: P4 deploy and E2E (notes)

Status: done, 2026-11-29. Rigor STANDARD, prescriptive steps. Evidence: `notes/task-058-e2e-record.md`.

## Deviations from the POML

1. **BFF step done by uac-r2's existing candidate.** R4 did not request a new BFF build. uac-r2's candidate `5fb5cfb389` already carried every P4 squash (checked with `git merge-base --is-ancestor`). The owner gave the go in uac-r2's session, and uac-r2 ran the deploy and the gate. During Step 5, uac-r2 deployed `5d7286a9bb`, which also carries all P4 squashes. The E2E checks ran on `5fb5cfb389`; an R4 smoke on `5d7286a9bb` passed.
2. **No Teams package rebuild.** `src/client/external-spa/appPackage/` is unchanged since R3 (manifest 1.2.0). The tab loads the SPA URL, so the deployed SPA serves Teams with the installed package. The owner approved this with the SPA go.
3. **SPA deployed from a tag, not master HEAD.** The owner approved `b5caaae5c3` (the 048 squash). Master HEAD had moved past the master the dev BFF was built from and added shared-lib changes whose BFF side might not be on dev. Dispatched from tag `external-spa-dev-b5caaae5c3`; the run's headSha was checked.
4. **Log checks through Log Analytics.** App Insights `spe-insights-dev-67e2xz` is workspace-based, so `az monitor app-insights query` returns nothing. The FR-30/FR-31 queries ran against the workspace (`AppTraces`/`AppExceptions`, `AppRoleName` = `spaarke-bff-dev`), owner-approved, counts and redacted templates only.
5. **375px through a same-origin iframe.** The Chrome window could not be resized (maximized), so the check ran in a 375×812 iframe inside the signed-in tab. The real media queries applied.
6. **Accounts.** Partner checks used the owner's CIAM session in Chrome; the workforce check used the owner's workforce session in the built-in browser. No password was typed. The owner chose to record the checks that need other accounts (FR-24 granted, FR-25 to FR-28) as covered by the 040 to 043 tests.

## Decisions

- **FR-24 granted case deferred.** No workforce contact holds a record grant on dev (owner: workforce users see only their service requests and inventions). Creating a grant would be a live data change; not made.
- **Teams dark, high-contrast and the Teams mobile client:** deferred to the owner. Not reachable from the browsers used.
- **D-47 (#3315) confirmed live, not re-filed.** The successful bind line logs the caller oid (87 traces). uac-r2 owns it.

## Found and filed

- **D-49 #3370:** list-item open buttons in record sections are under 44px at phone width (invoice row 36px, event title 40px). The static rule covers `fui-Button` and table rows, not these custom buttons.
- **D-50 #3371:** after a dialog opened from the phone More actions menu closes, focus drops to the page body. `currentFocusTarget` (`components/createAction.tsx`) records the portalled menu item, which is gone on close, and finds no enclosing dialog to fall back to.

Both are R4 code (task 048 known limits); the proposal is to fix them in R4 before 090, on the owner's go.

## Observed, not filed

- On the first SPA load after `5d7286a9bb` went live, one `/notifications` request was blocked as CORS (no `Access-Control-Allow-Origin`). The next load was clean. Most likely a response during the restart; uac-r2 was told.
