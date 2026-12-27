# Task 040 notes: Matter Management app IP areas, forms and views (FR-24)

Branch `ip-r1/task-040`. Authority for the live DEV changes: owner approval 2026-12-10 (`notes/decisions.md`). Environment touched: `spaarkedev1` only.

## What was built

| Piece | Where |
|---|---|
| Form library, namespace `Spaarke.IpRight` v1.0.0 | `src/client/webresources/js/sprk_ipright_form.js` |
| Jest tests (27) | `src/client/shared/Spaarke.UI.Components/src/__tests__/ipRightForm.test.ts` |
| Idempotent deploy script (dry run by default, `-Apply`, `-Verify`; DEV host only) | `scripts/Deploy-IpMatterManagementUi.ps1` |

Behaviour of the library: on load it reads the right's filing type (`sprk_ipfilingtype_ref`: `sprk_formsections`, `sprk_route`) with `Xrm.WebApi.retrieveRecord` (cached per id, a stale read is ignored), shows the `sec_<name>` sections the list names and hides the other `sec_*` sections, re-applies when the filing type changes, and shows `sprk_nationalphaseentrydate` only on route 659490002 (PCT national phase) and 659490004 (regional phase of a PCT). No filing type, a failed read or an empty list shows the base sections (core, numbers, dates, parties); one `console.warn` on failure. It locks every BFF-owned column on every bound control (`RIGHT_READ_ONLY`, `FAMILY_READ_ONLY`, mirrored from `RecordTableRules.Ip.cs`). It makes no write call (tested, including a source scan).

Form specification (all built from live column metadata, so a column the environment lacks is left out and reported PENDING):
- IP Right: one tab, sections `sec_core`, `sec_numbers`, `sec_dates`, `sec_parties` (inventor and owner subgrids), `sec_parent` (parent lookup, child-rights subgrid), `sec_priority` (links subgrid), `sec_patentfacts`, `sec_entitysize`, `sec_pctfacts`. 45 fields on the form, 28 controls disabled.
- IP Family: general, standing renewal instruction (read-only), members subgrid, inventor and owner subgrids. 13 fields, 10 disabled.
- Vocabulary check (criterion 6): every `sec_` name on the right form is a name some filing-type row lists (jest guard reads the seed and the script). All 14 vocabulary names on the 50 DEV filing-type rows: `core, numbers, dates, parties, parent, priority, patentfacts, entitysize, pctfacts` are on the form; `trademarkfacts, classes, designfacts, designitems, designations` are not (see Deferred 1). No name was added to the form that is not on a filing-type row, so nothing needed adding to the rows.
- Views (14, public, stable ids from `New-StableGuid "view/<key>"`): on `sprk_ipright` IP Portfolio, Patents, Utility Models, SPCs, Trademarks, Designs, Family Members; on `sprk_ipfamily` IP Families, Patent Families, Trademark Families, Design Families; subgrid views Links of a Right, Inventors of a Right or Family, Owners of a Right or Family. Each was executed through the Web API after creation (`<set>?savedQuery=<id>`); all 14 run.
- Areas (4, inserted after `area_mattermanagement`): Patents (patent families, patents, utility models, SPCs), Trademarks (families, trademarks), Designs (families, designs), All IP (IP portfolio, all families, family members).

## Live changes made (spaarkedev1, 2026-12-10, apply run 07:22 local)

| # | Component | Id | Change |
|---|---|---|---|
| 1 | Web resource `sprk_ipright_form.js` (JScript) | `63efd448-94f4-f111-a5ed-002248359bb2` | created, added to SpaarkeMaster |
| 2 | 14 savedqueries (list above) | `fe4722f9-319c-072b-48f3-88830ae80962` (portfolio), `751c030f-593b-1066-fac0-90269d4ed83d` (patents), `f395597d-b6e9-43ff-4899-d67a1ccde152`, `0d787c95-5a13-f0f2-dee6-ef97151a29b7`, `5bd26c86-683e-acd7-14f3-5f5264066d2c`, `a356769d-f1d8-b0e8-8b7e-332892b1e67d`, `25276e04-7d9d-eb9f-4449-165ff9a0ca9a` (family members), `fd2c3119-e3a3-0dfe-d371-09b0800641b4`, `caf5a2c1-992e-e561-f009-3290b67e105e`, `55a64780-9e4d-11f7-9f5f-eef4b8d520de`, `e46dbaad-494a-74e4-8991-a5e55280a094`, `e4bfe777-11b0-0220-41fc-6aff225e78bc`, `5688db93-3fe3-92c4-3f0c-d168cfe01c47`, `e44ae833-94ad-adde-c7cb-d3249a7a3e1a` | created, added to SpaarkeMaster |
| 3 | Main form of `sprk_ipright` | `b1f27f03-105e-4f5f-9f94-ad6db9585e95` | formxml replaced (was a bare "Information" form with Name and Owner), renamed "IP Right", added to SpaarkeMaster |
| 4 | Main form of `sprk_ipfamily` | `7aaa0003-2cff-460f-a7aa-9d80fb44d11a` | formxml replaced (same bare form), renamed "IP Family", added to SpaarkeMaster |
| 5 | Site map of Matter Management | `57410a70-ca73-f011-b4cb-6045bdd6a665` | four Area elements added; the other four areas were compared before and after and are byte-identical |
| 6 | Scoped PublishXml | n/a | entities `sprk_ipfamily, sprk_ipinventorlink, sprk_ipownership, sprk_ipright, sprk_iprightlink`, the web resource, the site map, the app module (`729afe6d-ca73-f011-b4cb-6045bdd8b757`). Never tenant-wide |
| 7 | `AddAppComponents` x2 (11 tables, then `sprk_ipright` alone) | app `729afe6d-...` | accepted with 204 and added nothing (the known hazard in `scripts/ebilling/Add-BillingExportToMatterManagementApp.ps1`). Nothing to roll back; manual step below |

No record of any IP table was created or changed. No fixture rows were created. Nothing was deleted. ACME and customer environments were not touched.

### Rollback

1. Areas: PATCH `sitemaps(57410a70-ca73-f011-b4cb-6045bdd6a665)` with `sitemapxml` = `notes/task-040-rollback/sitemap-57410a70-ca73-f011-b4cb-6045bdd6a665.xml` (the exact pre-change copy), then `PublishXml` for that sitemap and the app module only.
2. Forms: PATCH `systemforms(<id>)` with `formxml` = the copies in `notes/task-040-rollback/` (`sprk_ipright-main-form-b1f27f03-...xml`, `sprk_ipfamily-main-form-7aaa0003-...xml`) and `name` = "Information"; publish both entities.
3. Views: DELETE `savedqueries(<id>)` for the 14 ids above (they are new, nothing else uses them; the site map and forms of step 1 and 2 reference them, so roll those back first).
4. Web resource: DELETE `webresourceset(63efd448-94f4-f111-a5ed-002248359bb2)` after the forms no longer register it.
5. Publish the same scoped plan (`New-PublishParameterXml` in `scripts/lib/Publish-SolutionComponents.ps1`).

## Criteria

| # | Result |
|---|---|
| 1 Four areas in dev | Met. Read back from the live site map and the app validates (`ValidateApp`: success, no issues). Not seen in a signed-in browser (see 5). |
| 2 Sections follow the filing type, change on another right | Met in logic (jest, 9 tests) and in data (all 50 filing-type rows read back from DEV; every patent, utility-model and SPC row lists only vocabulary the form carries). Not seen in a browser. |
| 3 Portfolio, per-type and family-member views | Met. All 14 views execute against DEV. Family Members is a flat list ordered by parent with a Parent Right column; the visual tree is Deferred 2. |
| 4 Read-only controls; no write call | Met. Live form XML read back: type, office, filing type, parent, family, reference number, office numbers (application, publication, registration, international) and lifecycle are `disabled="true"`, plus the rest of the BFF-owned list (28 controls on the right form, 10 on the family form), and no non-BFF control is disabled. Library has no write call (tested twice). |
| 5 ui-tests, no console errors | NOT MET. The browser pane has no dev sign-in and I may not enter credentials. The owner needs to open the app once and check the four items in "Owner hand check". Mitigations: 27 jest tests drive the real script against a mocked form; the server accepted and published the form XML; every view executes; `ValidateApp` is clean. |
| 6 Vocabulary | Met, see above. |
| 7 Contract 1.4.0 | Partly met. The rule is in the script and tested (routes 659490002 and 659490004 only). The columns `sprk_allowancedate` and `sprk_nationalphaseentrydate` do not exist in DEV yet (task 050 adds them through `scripts/Set-IpRecordSchema.ps1`, and I was told not to create its schema), so the live form does not carry them. After 050 runs, re-run `scripts/Deploy-IpMatterManagementUi.ps1 -Apply`: it adds both cells from metadata (dry run prints PENDING for them now). |

## Owner hand check (DEV, Matter Management app, after the app-component step)

1. The four areas show in the site map and each sub area opens its list without an error.
2. Open an IP right: only the sections for its filing type show; change the filing type on another right and the sections change; the console shows no error.
3. On a right, the type, office, filing type, parent, family, reference and office numbers and lifecycle are greyed out.
4. A dark-theme pass (ADR-021): the forms use platform colours (no custom colours were authored).
DEV has no IP rows yet, so step 2 to 4 need a right created through the wizard (task 042) or the import (task 070).

## Manual step: add the IP tables to the app (needed before the areas work for users)

`AddAppComponents` does nothing on this environment. In the app designer for Matter Management add as tables (Use existing): `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventorlink`, `sprk_ipinventor`, `sprk_ipownership`, `sprk_ipfilingtype_ref`, `sprk_ipstage_ref`, `sprk_ipclosedreason_ref`, `sprk_iplinktype_ref`, `sprk_countryregion_ref` (choose all forms and views), save, publish. Then `-Verify` (prints PENDING until done). The sitemap URLs name view ids explicitly, so the views open once the tables are in the app.

## For task 046 (SpaarkeMaster source sync)

Pick up from DEV (all authored directly in dev, in SpaarkeMaster): the web resource, the 14 views, the two forms, the site map (four areas), the app module components once added. The script `scripts/Deploy-IpMatterManagementUi.ps1` is the reproducible spec of the content. The two forms' ids are the existing ones; views use the stable ids listed above.

## For task 042 (in-app wizard)

The IP right form cannot save a new right: `sprk_familyid` is a required lookup and is disabled (BFF-owned). The New command on the right lists, the family members subgrid and the child-rights subgrid must go to the wizard, and the subgrid Add / Delete commands for links, inventors and owners write straight to Dataverse (same shape as DEF-19). Decide in 042 whether to hide those commands.

## Deferred items (not filed as issues, per the brief)

1. **Trademark and design form sections.** Failure scenario: a trademark or design right opens on the IP Right form and shows only core, numbers, dates, parties and priority; the filing types also list `trademarkfacts`, `classes`, `designfacts`, `designitems` and `designations`, which have no section yet, so mark form, kind of mark, register, classes and design items are not shown or edited. Owner: task 050 (trademark class and design item tables) adds the sections to the form and the script together; add the sections as `sec_<name>` in `$RightSections` and the vocabulary guard keeps them in step.
2. **Visual family tree.** Failure scenario: Family Members is a flat list ordered by parent; users do not see an indented tree. The Dataverse hierarchy view needs Hierarchy Configuration (maker setting not available through the Web API in dev). Owner: the owner or a maker adds the hierarchical relationship on `sprk_parentrightid` and enables the hierarchy view for `sprk_ipright`; then add the hierarchy view to the Family Members area item.
3. **`AddAppComponents` no-op.** Failure scenario: until the tables are added in the app designer, the new areas' lists and forms may not open in the app. Owner: the operator (manual step above).
4. **Subgrid Add/Delete bypass the BFF.** Failure scenario: a user adds or deletes a link, inventor or owner from a subgrid command and the row is written directly to Dataverse, bypassing the BFF write rules (DEF-19 shape). Owner: task 042 or the IP security roles (046/031).
5. **Contract 1.4.0 date fields on the live form.** Failure scenario: Allowance Date and National Phase Entry Date are not on the live form until their columns exist. Owner: task 050 creates the columns, then re-run the deploy script.
6. **No browser UI test done** (criterion 5). Owner: the owner hand check above, or a session with a signed-in browser.
7. **Subgrid views show the lookup name, not the person's personal columns** (by design, no PII on the views). No action; listed so a reviewer does not report it.

## Verification

- Jest: `ipRightForm.test.ts` 27 passed.
- Deploy script: dry run, `-Apply`, then `-Verify` (views, forms, site map, publish state all pass; app components PENDING by design) and a second dry run that writes nothing except the app-component retry.
- ArchTests (full run): 3135 tests, 4 failed on the first run. Three are the known failures (ISS-039 seed, Core User linking ratchet, 022b). The fourth, "Schema scripts: every verify-mode script ... shared helper", was caused by the deploy script reading `solutioncomponents` itself; fixed by using `scripts/common/DataverseSolutionMembership.ps1`, and that guard now passes (4/4). The script was re-verified and re-dry-run after the change (VERIFY PASS, nothing to write).
