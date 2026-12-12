# Task 044: IP administration code page (FR-27) - final state (2026-12-10)

Rigor FULL, sonnet @ high. Branch `ip-r1/task-044` (worktree `C:\wt\ip044`), cut from `work/spaarke-ip-module-r1` at 9091ccf095. Code only on the branch. Nothing deployed, no live Dataverse write, nothing pushed. The only live contact was the read-only dry run of `scripts/Deploy-IpAdministration.ps1` against DEV (`spaarkedev1`).

## What was built

`src/solutions/IpAdministration/` (web resource `sprk_ipadministration`), scaffolded from RecordProcedures + `_ebilling-shared` (the current small code-page precedent with jest, `useCodePageBootstrap`, `createCodePageAuthInitializer`) rather than SpeAdminApp (large, no tests, older auth wiring). Three tabs:

| Tab | Does |
|---|---|
| Filing types | Table of every active filing type, hidden ones included. Only "Your name", "Your suffix" and "Hidden" are controls; code, IP type, offices, parent rule and Spaarke's name and suffix are text. Save per row sends only the changed firm columns (`PATCH /api/ip/admin/filing-types/{id}`); a blank clears. Local limits (200 chars, suffix letters/digits up to 10) mirror the BFF's; the BFF has the last word and its sentence is shown |
| Numbering | Pattern input, scope radio (firm/client/type), live example (`numberPreview.ts`, a display mirror of `IpNumberPattern`). Save = `PUT /api/ip/admin/numbering`; the BFF's refusal (`Nothing was changed: ...`) is shown as sent. A stored value that does not parse is shown as a warning |
| Renumber | Pick right or family, search by reference number or an earlier number, select a hit, type the new number, confirm in a `ConfirmModal` (ADR-050: Cancel left) that shows old and new and says the old becomes an alias. After Confirm the new number and the alias list are shown. A collision (`ip_number_collision`) is shown and nothing changes |

**Gate:** on load the page calls `GET /api/ip/admin/numbering` (an admin route, which the BFF's `IpAdministratorAuthorizationFilter` gates). 403 shows only "IP administration is for IP administrators" (no tabs, no controls, no list read); any other failure is a retryable error, never an editing screen. The role is not decided in the page (ADR-008).

## Deviation from the POML, and why (decision for the main session)

The goal says "calls only /api/ip/admin routes". Task 027 has no list route (no GET of filing types, no way to find a right or family to renumber), and the wizard lookups (`/api/ip/lookups/filing-types`) need an IP type and an office and leave hidden rows out, so they cannot show what an administrator hides. Options were (a) add admin GET routes to the BFF (new surface: route-guard ledger edits that task 028 and PR 3971 also touch, publish-size and §11 justification) or (b) read the two lists through `Xrm.WebApi` as the signed-in administrator. I took (b): `services/ipAdminReads.ts`, read-only, single-table, host-context reads, which `docs/standards/DATA-ACCESS-DECISION-CRITERIA.md` assigns to `Xrm.WebApi` (same precedent as RecordProcedures `firmChoices.ts`). **Every write is an `/api/ip/admin` call; no BFF code changed.** `noClientWrite.test.ts` scans the page source: no `createRecord/updateRecord/deleteRecord/...`, `retrieve*` only in `ipAdminReads.ts` and `main.tsx`, every BFF URL under `/api/ip/admin`. If the owner prefers (a), the change is `IpAdminReads` swapped for a BFF client; the panels do not change.

Consequence: the lists are bounded by the administrator's Dataverse read access. Needs the IP Administrator role to carry Read on `sprk_ipfilingtype_ref`, `sprk_ipfamily` and `sprk_ipright` (task 027 notes say the roles script gives Write on the filing-type table; verify Read at ui-test time). A record the administrator cannot read is "not found", the same as the renumber route's own 404.

## Behaviour until the open items are resolved

- **#4055 (table auditing on `sprk_ipfilingtype_ref` and `environmentvariablevalue`):** the UI works. A filing-type or numbering change is recorded only by the BFF's `[IP-ADMIN]` log line (actor, id, columns; no names), not a Dataverse audit row. The UI does not claim an audit row for those two; the Renumber tab says "recorded in the audit history", which is true today (right and family tables and the three number columns are audit-enabled).
- **`sprk_IpFamilyNumbering` definition (task 046):** until it ships, GET returns the default pattern and the first PUT creates the definition (task 027). The page needs nothing from it. A first PUT can return 503 if the BFF application user cannot create environment-variable rows: shown as the BFF's sentence ("could not be saved. Try again in a few minutes").

## Tests (jest, 8 files, 44 tests)

ipAdminApi (routes, verbs, bodies: only firm columns, only `/api/ip/admin`, 403 / 400 / 409 / sign-in failures, malformed answers), numberPreview (examples, 10 refused patterns), ipAdminReads (query, quote doubling and encoding, formatted values, incomplete list, read-only adapter), FilingTypesPanel (controls per row, changed-only save, clear, BFF refusal, bad suffix, failed read, filter), NumberingPanel (live example, BFF refusal shown, save, stored problem), RenumberPanel (search, nothing written before Confirm, Cancel, Confirm shows alias, collision, same number), IpAdministrationPage (403 = refusal and no controls and no reads; other failure = retry; admin gets three tabs), noClientWrite (source scan).

Fail-before proof: all of it is new code, so seven mutations were applied to the committed code at once and the suite run (9 failed, 35 passed; code restored with `git checkout`): firm-name column renamed to `sprk_name` (api test), 403 no longer treated as refusal (gate test), renumber without the modal (3 Renumber tests), BFF detail dropped from the failure text (3 tests: filing-type refusal, numbering refusal, collision), example check removed (numbering example test), an `updateRecord` call added to the source (noClientWrite).

## Gates

`npm run build` (css-reset check, tsc-surface-gate, vite build): pass, surface-owned errors 0 (95 shared-lib errors are the repo's pre-existing ignored set); output `dist/sprk_ipadministration.html` 1.18 MB. `npm run lint` (client-lint, package `ip-administration`): ok. jest: 44 / 44. No BFF file touched, so no BFF tests or ArchTests were run for this task. No access or guard entry changed.

## Shared files edited (minimal, additive)

`scripts/quality/client-lint/eslint.client.config.mjs` (+1 package entry `ip-administration`), `.github/workflows/client-lint.yml` (+2 path filters, +1 lockfile in the cache key). Not edited: the wizard names list (`Deploy-WizardCodePages.ps1`, task 042 edits it; the web resource is deployed by `scripts/Deploy-IpAdministration.ps1` instead), `TASK-INDEX.md`, `current-task.md`, the source sitemap (task 046 syncs it from dev).

## Live steps (owner OK needed; nothing done)

1. `npm run build` in `src/solutions/IpAdministration`, then `pwsh scripts/Deploy-IpAdministration.ps1 -Apply` (dry run is the default and was run: it would create the web resource `sprk_ipadministration` and add the area `area_ip_administration` ("IP" > "IP Administration") to the `sprk_SpaarkeAdministration` site map after the 4 existing areas, then a scoped publish; existing areas proved untouched). `-Verify` after. Rollback is in the script header.
2. ui-tests (POML `<ui-tests>`) after deployment: task 048.
3. Assign the IP Administrator role to the testers directly (not to a team) AND add them to the team "Spaarke IP Users" (task 027 owner action 4; task 038, F1-2).

## Known limits (K)

1. The sitemap sub area has no privilege check, so a non-administrator sees the menu entry and then the refusal page. Chosen so the refusal is the one decided by the BFF, not by a Dataverse privilege that could drift from it.
2. The renumber search is a `contains` on the number and alias columns, 25 rows at most ("type more" is shown when full). No search by title.
3. The example uses a fixed sample (client ACME, type P, 12th family, the current year). The BFF may still refuse a pattern that renders over 100 characters; its message is then shown.
4. Opening a record's renumber from its form (a ribbon button passing `id`) is not built; the panel finds records by number.

## Deferred items (main session files them)

1. **Deploy the page and sitemap entry in DEV; ui-tests** (above, task 048; owner OK).
2. **Verify the IP Administrator role has Read on `sprk_ipfilingtype_ref`, `sprk_ipfamily`, `sprk_ipright`** (the page's lists depend on it). Owner: task 046 / roles script owner.
3. **#4055** and the `sprk_IpFamilyNumbering` definition (task 046): known, behaviour above.
4. Optional: a record-form ribbon button that opens Renumber for the open record (limit 4). Not in FR-27.

rework: none task 044

## DEV deploy 2026-12-10 (spaarkedev1 only; owner OK in decisions.md)

- `npm install --legacy-peer-deps --no-audit --no-fund` and `npm run build` in `src/solutions/IpAdministration` (cache cleared; css-reset check ok; tsc-surface-gate: 43 pre-existing shared-lib errors, surface-owned 0; `dist/sprk_ipadministration.html` 1.13 MB).
- `scripts/Deploy-IpAdministration.ps1` dry run: would create web resource `sprk_ipadministration` and add area `area_ip_administration` to `sprk_SpaarkeAdministration`; the 4 existing areas compared untouched. Nothing else.
- `-Apply`: web resource created (`e25d400b-e2f4-f111-a5ed-00224820fd20`) and added to SpaarkeMaster; site map area written (site map `b3e6c66f-f1c3-f111-a05c-0022482913fc`); scoped publish of the web resource, site map and app module `b7e6c66f-f1c3-f111-a05c-0022482913fc`; read-back clean.
- `-Verify`: VERIFY PASS (web resource up to date, area present and opens `sprk_ipadministration`, published copies equal).
- Owner check: open the Spaarke Administration app: a new "IP" area with "IP Administration". An IP administrator sees Filing types, Numbering, Renumber; anyone else sees only the refusal. The Read-privilege check on `sprk_ipfilingtype_ref`, `sprk_ipfamily`, `sprk_ipright` for the IP Administrator role is still open (deferred item 2); the lists stay empty without it. The ui-tests are task 048.
- Rollback: remove the area `area_ip_administration` from the site map, restore the saved site map copy (`C:\tmp\ip-ribbons-backup-2026-12-10\sitemap-b3e6c66f-f1c3-f111-a05c-0022482913fc.xml`; the script also wrote it to `%TEMP%\ip-administration-sitemap-backup`), delete the web resource `sprk_ipadministration`, publish the site map and app module.
